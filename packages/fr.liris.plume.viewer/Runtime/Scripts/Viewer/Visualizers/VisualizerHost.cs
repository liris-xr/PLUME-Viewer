using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PLUME.UI.Element;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// The visualizers of the viewer: every public <see cref="Visualizer"/> of the assemblies loaded, the viewer's and
    /// its addons', with no list to add them to, each in a foldout of the Visualizers panel (turned on there, its
    /// options, its status) and a layer of every viewport, stacked in the panel's order. A visualizer of data (see
    /// <see cref="Visualizer{TParameters,TData}"/>) is opened with a result instead, one per data it draws (see
    /// <see cref="Open"/>), as a view an analysis layer stacks: drawn only in the viewports showing it, running while
    /// one does, its options in their settings. It calls them, each call inside try/catch: a visualizer that throws is
    /// turned off with its message, the viewer goes on.
    /// </summary>
    internal sealed class VisualizerHost : IDisposable
    {
        private const string ContainerTemplatePath = "UI/Uxml/Analysis/module_container";
        private const string StyleSheetPath = "UI/Styles/analysis_module_container";

        private static readonly int OpacityProperty = Shader.PropertyToID("_PlumeOpacity");

        // Hidden/PLUME/ViewportComposite's pass drawing a layer over the image at its opacity.
        private const int LayerPass = 0;

        private readonly Player.Player _player;
        private readonly List<Layer> _layers;
        private readonly Material _composite;

        // The visualizers of data, by the type of data each draws, and their titles.
        private readonly List<(Type Type, Type Data, string Title)> _ofData;

        // The viewports' cameras, as they ask for the layers: only their renders leave out what is hidden.
        private readonly HashSet<Camera> _viewportCameras = new();

        // The replayed renderers left out of the render under way, shown again once it ends.
        private readonly List<Renderer> _leftOut = new();

        // The replayed terrains left out of the render under way, with what they drew, drawn again once it ends.
        private readonly List<(Terrain Terrain, bool Heightmap, bool TreesAndFoliage)> _leftOutTerrains = new();

        // The replayed UI graphics hidden, culled for the renders of the frame, with their culling before.
        private readonly List<(CanvasRenderer Renderer, bool Cull)> _culled = new();

        // See StartedLayers.
        private readonly List<Layer> _started = new();

        // Made once: a predicate passed every frame.
        private static readonly Predicate<Camera> IsDestroyed = camera => camera == null;

        /// <param name="list">Where the foldouts are added, in the Visualizers panel.</param>
        public VisualizerHost(Player.Player player, VisualElement list) : this(player, list, Find(), FindOfData())
        {
        }

        /// <param name="types">The visualizers to create, subclasses of <see cref="Visualizer"/>.</param>
        /// <param name="ofData">The visualizers of data to offer for results (see <see cref="VisualizersOf"/>).
        /// </param>
        internal VisualizerHost(Player.Player player, VisualElement list, IEnumerable<Type> types,
            IEnumerable<Type> ofData = null)
        {
            _player = player;
            // Created once for their titles; those opened are created again, one per data.
            _ofData = (ofData ?? Enumerable.Empty<Type>())
                .Select(type => (Type: type, Data: DataTypeOf(type), Title: Create(type)?.Title))
                .Where(entry => entry.Title != null).ToList();
            _layers = types.Select(Create).Where(visualizer => visualizer != null)
                .OrderBy(visualizer => visualizer.Order).ThenBy(visualizer => visualizer.Title, StringComparer.Ordinal)
                .Select(visualizer => new Layer(visualizer)).ToList();
            foreach (var layer in _layers)
                list.Add(layer.Root);

            _composite = new Material(Resources.Load<Shader>("Shaders/ViewportComposite"))
                { hideFlags = HideFlags.HideAndDontSave };
            _composite.SetFloat(OpacityProperty, 1);
            Annotations.EveryViewport += Annotate;
            // Around each render: by the render pipeline's hooks, or the built-in one's.
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
            Camera.onPreCull += LeaveOutHidden;
            Camera.onPostRender += ShowLeftOut;
            // The canvases draw the UI graphics by batches they build once for all the renders of the frame, as they
            // update: the graphics the user hid are culled then, after their culling by masks, restored once rendered.
            _ = UnityEngine.UI.CanvasUpdateRegistry.instance;
            Canvas.willRenderCanvases += CullHidden;
            RenderPipelineManager.endContextRendering += OnEndContextRendering;
        }

        /// <summary>
        /// Every fixed frame: once the record is loaded, sets the options up for it, reads them, starts the visualizers
        /// turned on and stops those turned off, and shows what each tells.
        /// </summary>
        public void Refresh()
        {
            if (!_player.IsRecordLoaded)
                return;

            var record = _player.Record;
            foreach (var layer in _layers)
            {
                // Turned on again after an error: tried again.
                if (layer.Failed && layer.Enabled.value)
                {
                    layer.Failed = false;
                    layer.Error.style.display = DisplayStyle.None;
                }

                if (layer.Failed)
                    continue;

                if (layer.Visualizer.Record != record)
                {
                    layer.Visualizer.Record = record;
                    Call(layer, static on => on.Visualizer.SetUpOptions(on.Options));
                }

                Call(layer, static on => on.Form?.Refresh());
                Call(layer, static on => on.Visualizer.RefreshOptions());
                if (layer.Failed)
                    continue;

                if (layer.Enabled.value && !layer.Started)
                {
                    layer.Started = true;
                    layer.Updated = null;
                    Call(layer, layer.Visualizer.OnStart);
                }
                else if (!layer.Enabled.value && layer.Started)
                {
                    Stop(layer);
                }

                // A slot kept while on, hidden but laid out without a status, for playback not to shift the panel.
                // But the gaze choice it waits for, which the gaze field tells.
                var status = layer.Started ? MissingInput(layer, gazeChoice: false) ?? Status(layer) : null;
                layer.Status.text = status ?? "";
                layer.Status.style.display = layer.Started ? DisplayStyle.Flex : DisplayStyle.None;
                layer.Status.style.visibility = status != null ? Visibility.Visible : Visibility.Hidden;
            }
        }

        /// <summary>
        /// Every frame, once the replay played: updates each visualizer on whose replay frame or options changed since
        /// its last update, its drawing started anew; one waiting for an input draws nothing.
        /// </summary>
        public void Update()
        {
            // The built-in render pipeline tells no end of the frame's renders: before the visualizers see the replay.
            ShowCulled();
            if (!_player.IsRecordLoaded)
                return;

            // The scene's time, not the play time: during a jump, the play time is already the new one while the scene
            // still shows the old one, and a frame read then would pair the new time with the old scene, kept once the
            // jump is done as the time doesn't change again.
            var time = _player.GetReplayedTimeInNanoseconds();
            foreach (var layer in StartedLayers())
            {
                var missing = MissingInput(layer);
                if (!layer.Started)
                    continue;

                if (missing != null)
                {
                    layer.Visualizer.Draw.Clear();
                    HiddenObjects.SetHiddenBy(layer, null);
                    layer.Updated = null;
                    continue;
                }

                // shortcut: updated at each new play time, not each new recorded frame; key on the frame's timestamp
                // if updates at playback show up in profiles.
                var options = Snapshot(layer.Visualizer.Options);
                if (layer.Updated is { } updated && updated.Time == time && SameValues(updated.Options, options))
                    continue;

                layer.Updated = (time, options);
                layer.Visualizer.Draw.Clear();
                var frame = CurrentFrame(time, layer.Hidden);
                Call(layer, frame, static (on, played) => on.Visualizer.OnReplayUpdate(played));
                // Stopped by an error, it hides nothing.
                if (layer.Started)
                    HiddenObjects.SetHiddenBy(layer, layer.Hidden);
                frame.Pass();
            }
        }

        /// <summary>The visualizers of data that draw <paramref name="data"/>, e.g. a result or one of its data sets,
        /// by title.</summary>
        internal IReadOnlyList<(string Title, Type Type)> VisualizersOf(object data) => _ofData
            .Where(entry => entry.Data.IsInstanceOfType(data)).Select(entry => (entry.Title, entry.Type)).ToList();

        /// <summary>
        /// Opens the visualizers of data drawing a result or one of its data sets (see <see cref="VisualizersOf"/>),
        /// each as a view an analysis layer can stack, named after the result, e.g. "Scanpath 1", followed by the
        /// visualizer's title unless the result's name starts with it, e.g. "Participant 3 · Scanpath".
        /// </summary>
        /// <param name="resultName">The result's name, which the user may change.</param>
        internal IReadOnlyList<IViewportView> Open(AnalysisResult result, Func<string> resultName)
        {
            var views = new List<IViewportView>();
            foreach (var data in new object[] { result }.Concat(result.DataSets))
            {
                foreach (var (title, type) in VisualizersOf(data))
                {
                    if (Create(type) is not { } visualizer)
                        continue;

                    visualizer.Bind(data);
                    var layer = new Layer(visualizer, title) { Data = data };
                    _layers.Add(layer);
                    views.Add(new VisualizerView(this, layer, title, resultName));
                }
            }

            return views;
        }

        /// <summary>Closes the visualizers of data drawing <paramref name="data"/>, e.g. once its result is deleted.
        /// </summary>
        internal void Close(object data)
        {
            foreach (var layer in _layers.Where(layer => layer.Data == data).ToList())
            {
                if (layer.Started)
                    Stop(layer);
                layer.Root.RemoveFromHierarchy();
                _layers.Remove(layer);
            }
        }

        /// <summary>Stops the visualizers on, e.g. once the viewer closes.</summary>
        public void Dispose()
        {
            Annotations.EveryViewport -= Annotate;
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
            Camera.onPreCull -= LeaveOutHidden;
            Camera.onPostRender -= ShowLeftOut;
            Canvas.willRenderCanvases -= CullHidden;
            RenderPipelineManager.endContextRendering -= OnEndContextRendering;
            ShowLeftOut(null);
            ShowCulled();
            foreach (var layer in _layers.Where(layer => layer.Started))
                Stop(layer);
            Object.Destroy(_composite);
        }

        /// <summary>
        /// The public visualizers, not abstract, of the viewer and the assemblies loaded that reference it: each
        /// built-in visualizer's own, and the addons'. An internal one, e.g. of a test, is left out, and so is one of data
        /// (see <see cref="FindOfData"/>), shown with its data only.
        /// </summary>
        internal static IEnumerable<Type> Find() => Visualizers().Where(type => DataTypeOf(type) == null);

        /// <summary>The public visualizers of data (see <see cref="Visualizer{TParameters,TData}"/>), as
        /// <see cref="Find"/> finds the others.</summary>
        internal static IEnumerable<Type> FindOfData() => Visualizers().Where(type => DataTypeOf(type) != null);

        private static IEnumerable<Type> Visualizers()
        {
            var viewer = typeof(VisualizerHost).Assembly;
            var viewerName = viewer.GetName().Name;
            // The viewer's own too, e.g. the Eye Gaze visualizer, as it doesn't reference itself.
            return AppDomain.CurrentDomain.GetAssemblies()
                .Where(assembly => !assembly.IsDynamic && (assembly == viewer ||
                                   assembly.GetReferencedAssemblies().Any(name => name.Name == viewerName)))
                .SelectMany(assembly => assembly.GetExportedTypes())
                .Where(type => !type.IsAbstract && !type.ContainsGenericParameters &&
                               typeof(Visualizer).IsAssignableFrom(type));
        }

        // The type of data a visualizer of data draws, its TData; null for another visualizer.
        private static Type DataTypeOf(Type type)
        {
            for (var t = type; t != null; t = t.BaseType)
                if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Visualizer<,>))
                    return t.GetGenericArguments()[1];
            return null;
        }

        // Its instance, or null when its constructor throws: the others are still shown.
        private static Visualizer Create(Type type)
        {
            try
            {
                return (Visualizer)Activator.CreateInstance(type);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{type.Name}: the visualizer could not be created and is left out.\n{e}");
                return null;
            }
        }

        // Over each viewport: what each visualizer on draws, from the bottom layer, its image parts into its own image.
        // Not those of data, drawn by the viewports showing them.
        private void Annotate(Annotations annotations, Camera camera)
        {
            _viewportCameras.RemoveWhere(IsDestroyed);
            _viewportCameras.Add(camera);

            var started = StartedLayers();
            var drawsImage = false;
            foreach (var layer in started)
            {
                if (layer.Data != null)
                    continue;

                Call(layer, annotations, static (on, drawn) => on.Visualizer.Draw.Annotate(drawn));
                drawsImage |= layer.Visualizer.Draw.HasImage || layer.Visualizer.ObjectRenderers().Any();
            }

            if (drawsImage)
                DrawImage(annotations, camera, started.ToList());
        }

        // Apart from Annotate, called every frame: the closure is only allocated while a visualizer draws an image.
        // The layers are a copy, as the image is drawn later, once the layers started may have changed.
        private void DrawImage(Annotations annotations, Camera camera, List<Layer> layers) =>
            annotations.DrawImage(image => Compose(image, camera, annotations, layers));

        // Each layer drawn into an image of its own, cleared, as a part can clear it: the bottom one into the image
        // itself, the others then over it.
        // shortcut: over another layer, a layer's alpha counts squared (the composite pass blends alpha as a color);
        // give that pass a separate alpha blend once two layers draw images together.
        private void Compose(RenderTexture image, Camera camera, Annotations annotations, IEnumerable<Layer> layers)
        {
            var cmd = new CommandBuffer { name = "PLUME visualizer layers" };
            cmd.SetRenderTarget(image);
            cmd.ClearRenderTarget(true, true, Color.clear);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();

            var bottom = true;
            foreach (var layer in layers.Where(layer => layer.Started && layer.Data == null))
            {
                var renderers = layer.Visualizer.ObjectRenderers().ToList();
                if (!layer.Visualizer.Draw.HasImage && renderers.Count == 0)
                    continue;

                var own = bottom ? image : RenderTexture.GetTemporary(image.width, image.height, 24, image.format);
                DrawObjects(own, camera, renderers);
                Call(layer, new DrawTarget(camera, own, annotations),
                    static (on, drawTarget) => on.Visualizer.Draw.DrawImage(drawTarget));
                if (!bottom)
                {
                    Graphics.Blit(own, image, _composite, LayerPass);
                    RenderTexture.ReleaseTemporary(own);
                }

                bottom = false;
            }
        }

        // Clears the image, then draws the visualizer's objects as the camera sees them, in front of the render.
        // shortcut: mesh renderers only, with their materials outside a render pipeline's pass (no lighting); a skinned
        // mesh or a particle system would need its own draw.
        private static void DrawObjects(RenderTexture target, Camera camera, IEnumerable<MeshRenderer> renderers)
        {
            var cmd = new CommandBuffer { name = "PLUME visualizer objects" };
            cmd.SetRenderTarget(target);
            cmd.ClearRenderTarget(true, true, Color.clear);
            cmd.SetViewProjectionMatrices(camera.worldToCameraMatrix, camera.projectionMatrix);
            foreach (var r in renderers)
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy ||
                    !r.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null)
                    continue;

                var materials = r.sharedMaterials;
                for (var i = 0; i < filter.sharedMesh.subMeshCount && materials.Length > 0; i++)
                    cmd.DrawMesh(filter.sharedMesh, r.localToWorldMatrix, materials[Math.Min(i, materials.Length - 1)],
                        i);
            }

            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
        }

        // The main replay at the play time, held until its next recorded frame. Exact: its picks wait for the GPU.
        // The objects it hides are listed in hidden.
        private Frame CurrentFrame(ulong time, HashSet<int> hidden)
        {
            var record = _player.Record;
            var next = Math.Max(record.Frames.TimeAfter(time) ?? record.Duration, time);
            return new Frame(_player.GetMainPlayerContext(), time, next - time, true, hidden: hidden);
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera) => LeaveOutHidden(camera);

        private void OnEndCameraRendering(ScriptableRenderContext context, Camera camera) => ShowLeftOut(camera);

        // Leaves what the visualizers on and the user hid (see HiddenObjects) out of a viewport's render only: Unity
        // draws every renderer and terrain on, so they are turned off for the render and back on as it ends, unseen by
        // the replays, the gaze and the analyses.
        private void LeaveOutHidden(Camera camera)
        {
            if (!_viewportCameras.Contains(camera))
                return;

            if (_player.GetMainPlayerContext() is { } replay)
            {
                var hidden = HiddenObjects.RenderersOf(replay);
                for (var i = 0; i < hidden.Count; i++)
                    LeaveOut(hidden[i]);

                var terrains = HiddenObjects.TerrainsOf(replay);
                for (var i = 0; i < terrains.Count; i++)
                {
                    var terrain = terrains[i];
                    if (terrain == null || !terrain.drawHeightmap && !terrain.drawTreesAndFoliage)
                        continue;

                    _leftOutTerrains.Add((terrain, terrain.drawHeightmap, terrain.drawTreesAndFoliage));
                    terrain.drawHeightmap = false;
                    terrain.drawTreesAndFoliage = false;
                }
            }
        }

        private void LeaveOut(Renderer r)
        {
            if (r == null || r.forceRenderingOff)
                return;

            r.forceRenderingOff = true;
            _leftOut.Add(r);
        }

        private void ShowLeftOut(Camera camera)
        {
            foreach (var r in _leftOut)
            {
                if (r != null)
                    r.forceRenderingOff = false;
            }
            _leftOut.Clear();

            foreach (var (terrain, heightmap, treesAndFoliage) in _leftOutTerrains)
            {
                if (terrain == null)
                    continue;

                terrain.drawHeightmap = heightmap;
                terrain.drawTreesAndFoliage = treesAndFoliage;
            }
            _leftOutTerrains.Clear();
        }

        // Culls the UI graphics the visualizers on and the user hid for the renders of the frame: all of them, the
        // viewports' only in fact.
        private void CullHidden()
        {
            ShowCulled();
            if (_player.GetMainPlayerContext() is not { } replay)
                return;

            var graphics = HiddenObjects.GraphicsOf(replay);
            for (var i = 0; i < graphics.Count; i++)
            {
                if (graphics[i] == null)
                    continue;

                var canvasRenderer = graphics[i].canvasRenderer;
                _culled.Add((canvasRenderer, canvasRenderer.cull));
                canvasRenderer.cull = true;
            }
        }

        private void OnEndContextRendering(ScriptableRenderContext context, List<Camera> cameras) => ShowCulled();

        private void ShowCulled()
        {
            foreach (var (canvasRenderer, cull) in _culled)
            {
                if (canvasRenderer != null)
                    canvasRenderer.cull = cull;
            }
            _culled.Clear();
        }

        // What the visualizer waits for before it draws: the value its options reject, or else "Choose the XR camera
        // to show.", or null; gazeChoice as for AnalysisParameters.Validate.
        private string MissingInput(Layer layer, bool gazeChoice = true)
        {
            string missing = null;
            Call(layer, () =>
            {
                var options = layer.Visualizer.Options;
                if (options == null)
                    return;

                var empty = AnalysisParameter.Of(options.GetType()).FirstOrDefault(p => p.IsMissing(options));
                missing = ParametersForm.ToShow(options.Validate(gazeChoice)?.Message) ??
                          (empty != null ? $"Choose the {empty.Noun} to show." : null);
            });
            return missing;
        }

        private string Status(Layer layer)
        {
            string status = null;
            Call(layer, () => status = layer.Visualizer.Status);
            return status;
        }

        // The layers on, in a list reused every frame: a visualizer's code may turn one off while it is gone through.
        private List<Layer> StartedLayers()
        {
            _started.Clear();
            foreach (var layer in _layers)
            {
                if (layer.Started)
                    _started.Add(layer);
            }

            return _started;
        }

        // The calls of every frame pass what they need rather than capture it, not to allocate a closure each time.
        private void Call(Layer layer, Action<Layer> call) => Call(layer, call, static (on, action) => action(on));

        private void Call(Layer layer, Action call) => Call(layer, call, static (_, action) => action());

        // Calls the visualizer's code: once it throws, the visualizer is turned off with the message, its drawing and
        // objects released.
        private void Call<T>(Layer layer, T state, Action<Layer, T> call)
        {
            try
            {
                call(layer, state);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{layer.Visualizer.GetType().Name}: the visualizer failed and was turned off.\n{e}");
                layer.Error.text = $"Turned off after an error: {e.Message}";
                layer.Error.style.display = DisplayStyle.Flex;
                layer.Status.style.display = DisplayStyle.None;
                layer.Failed = true;
                layer.Enabled.SetValueWithoutNotify(false);
                if (layer.Started)
                    Stop(layer);
            }
        }

        private void Stop(Layer layer)
        {
            layer.Started = false;
            layer.Updated = null;
            try
            {
                layer.Visualizer.OnStop();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{layer.Visualizer.GetType().Name}: the visualizer failed to stop.\n{e}");
            }

            layer.Visualizer.Draw.Clear();
            layer.Visualizer.DestroyObjects();
            HiddenObjects.SetHiddenBy(layer, null);
        }

        // Every value of the options, its private fields too (e.g. set by a control of its own), or null for none.
        private static object[] Snapshot(AnalysisParameters options) => options?.GetType()
            .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(field => field.GetValue(options)).ToArray();

        private static bool SameValues(object[] a, object[] b) =>
            StructuralComparisons.StructuralEqualityComparer.Equals(a, b);

        /// <summary>
        /// A visualizer of data as a view an analysis layer stacks: started while a viewport shows it, its drawing added
        /// to the annotations of each, its options in their settings, the same in each.
        /// </summary>
        // shortcut: its marks only, not its image parts nor its objects (no visualizer of data has any); draw them into
        // the viewport's image once one does.
        internal sealed class VisualizerView : IViewportView
        {
            private readonly VisualizerHost _host;
            private readonly Layer _layer;
            private readonly Func<string> _resultName;
            private int _shownIn;

            // Asked every frame: made again once the result's name changed only.
            private string _namedAfter;
            private string _name;

            internal VisualizerView(VisualizerHost host, Layer layer, string title, Func<string> resultName)
            {
                _host = host;
                _layer = layer;
                _resultName = resultName;
                Title = title;
                Id = $"visualizer/{Guid.NewGuid():N}";
            }

            /// <summary>The visualizer's, e.g. "Scanpath".</summary>
            public string Title { get; }

            public string Id { get; }

            public string Name
            {
                get
                {
                    var resultName = _resultName();
                    if (resultName != _namedAfter)
                        (_namedAfter, _name) = (resultName, resultName.StartsWith(Title, StringComparison.Ordinal)
                            ? resultName
                            : $"{resultName} · {Title}");
                    return _name;
                }
            }

            public string Category => ViewportViews.Visualizers;
            public string Caption => Name;
            public IReadOnlyList<string> Warnings => Array.Empty<string>();

            public IViewportViewInstance Show(ViewportSlots slots, string savedState) => new Instance(this, slots);

            private sealed class Instance : IViewportViewInstance
            {
                private readonly VisualizerView _view;
                private readonly ViewportSlots _slots;

                public Instance(VisualizerView view, ViewportSlots slots)
                {
                    _view = view;
                    _slots = slots;
                    // Started by the host's next refresh, stopped once no viewport shows it.
                    if (_view._shownIn++ == 0)
                        _view._layer.Enabled.value = true;
                    slots.Settings = view._layer.Form != null ? view._layer.Options : null;
                }

                public void Update(in ViewportFrame frame)
                {
                    var layer = _view._layer;
                    _slots.Caption = _view.Caption;
                    var status = layer.Status.text;
                    _slots.Message = layer.Failed ? (layer.Error.text, HelpBoxMessageType.Error)
                        : layer.Started && status.Length > 0 ? (status, HelpBoxMessageType.Info)
                        : null;
                    if (layer.Started)
                        _view._host.Call(layer, _slots.Annotations,
                            static (on, drawn) => on.Visualizer.Draw.Annotate(drawn));
                }

                public string SaveState() => null;

                public void Dispose()
                {
                    if (--_view._shownIn == 0)
                        _view._layer.Enabled.value = false;
                }
            }
        }

        // A visualizer's foldout and the state of its layer.
        internal sealed class Layer
        {
            public readonly Visualizer Visualizer;
            public readonly VisualElement Root;
            public readonly Toggle Enabled = new("Enabled:");
            public readonly HelpBox Status = new("", HelpBoxMessageType.Info);
            public readonly HelpBox Error = new("", HelpBoxMessageType.Error);
            public readonly VisualElement Options;
            public readonly ParametersForm Form;
            public bool Started;

            // Turned off by an error, until it is turned on again.
            public bool Failed;

            // The GameObjects it hides in its frame, by instance id, the set reused from frame to frame.
            public readonly HashSet<int> Hidden = new();

            // The play time and the options it was last updated with, null for none since it started.
            public (ulong Time, object[] Options)? Updated;

            // What a visualizer of data draws, null for another.
            public object Data;

            /// <param name="title">Its foldout's, the visualizer's title by default.</param>
            public Layer(Visualizer visualizer, string title = null)
            {
                Visualizer = visualizer;
                Root = Resources.Load<VisualTreeAsset>(ContainerTemplatePath).Instantiate();
                Root.styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
                Root.Q<Toggle>().Q<Label>().AsWritten().text = title ?? visualizer.Title;

                Error.style.display = DisplayStyle.None;
                try
                {
                    Form = visualizer.Options != null ? new ParametersForm(visualizer.Options, true) : null;
                }
                catch (Exception e)
                {
                    // Its options can't be shown: it can't be turned on.
                    Debug.LogWarning($"{visualizer.GetType().Name}: the visualizer's options failed.\n{e}");
                    Error.text = $"Its options failed: {e.Message}";
                    Error.style.display = DisplayStyle.Flex;
                    Enabled.SetEnabled(false);
                }

                Options = Form?.Root ?? new VisualElement();

                var content = Root.Q<VisualElement>("content");
                content.Add(Enabled);
                content.Add(Error);
                content.Add(Status);
                content.Add(Options);
            }
        }
    }
}
