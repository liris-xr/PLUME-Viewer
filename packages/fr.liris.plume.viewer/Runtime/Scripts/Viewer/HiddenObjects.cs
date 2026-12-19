using System;
using System.Collections.Generic;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace PLUME.Viewer
{
    /// <summary>
    /// The GameObjects hidden from the viewports, owned by the player: those the user hid, with their children or
    /// alone, e.g. by the eye of their row in the hierarchy, like the scene visibility of the Unity editor, and those
    /// each visualizer on hid (see <see cref="Frame.HideInViewports{T}(RecordedObject{T})"/>): a state of the viewer,
    /// not of the replay. The objects stay as they are, active and replayed, inspected, and seen by the analyses, which
    /// hide objects in their own frames (see <see cref="Frame.Hide{T}(RecordedObject{T})"/>); only the viewports'
    /// renders and picks leave them out, whatever draws them: renderers, terrains or UI graphics. Those the user hid
    /// are identified by their record GUID, which outlives the replayed objects, e.g. those a jump back in time
    /// replays again, and forgotten once another record is replayed.
    /// </summary>
    public sealed class HiddenObjects : IDisposable
    {
        private readonly Func<PlayerContext> _mainReplay;

        // Whether each object the user hid is hidden with its children.
        private readonly Dictionary<Guid, bool> _hidden = new();

        // The record they were hidden in.
        private Record _record;

        // The GameObjects each visualizer on hid in its last frame, by instance id, its children listed.
        private readonly Dictionary<object, HashSet<int>> _hiddenByVisualizers = new();

        // The GameObjects hidden, by instance id, those the user hid among them, and what of the replay draws on them:
        // resolved again only once the objects hidden, the replay's hierarchy or its components changed.
        private readonly HashSet<int> _hiddenIds = new();
        private readonly HashSet<int> _hiddenByUserIds = new();
        private readonly List<Renderer> _hiddenRenderers = new();
        private readonly List<Terrain> _hiddenTerrains = new();
        private readonly List<Graphic> _hiddenGraphics = new();
        private (PlayerContext Replay, int Version, int Hierarchy, int Components) _resolved;

        // The children of an object hidden, listed into the same list each time.
        private static readonly List<Transform> Children = new();

        // Made once: a predicate passed every frame.
        private readonly Predicate<Component> _isHiddenComponent;

        // The viewports' cameras, as they draw their annotations: only their renders leave out what is hidden.
        private readonly HashSet<Camera> _viewportCameras = new();
        private static readonly Predicate<Camera> IsDestroyed = camera => camera == null;

        // The replayed renderers left out of the render under way, shown again once it ends.
        private readonly List<Renderer> _leftOut = new();

        // The replayed terrains left out of the render under way, with what they drew, drawn again once it ends.
        private readonly List<(Terrain Terrain, bool Heightmap, bool TreesAndFoliage)> _leftOutTerrains = new();

        // The replayed UI graphics hidden, culled for the renders of the frame, with their culling before.
        private readonly List<(CanvasRenderer Renderer, bool Cull)> _culled = new();

        /// <param name="mainReplay">The replay the viewports show, null while there is none.</param>
        public HiddenObjects(Func<PlayerContext> mainReplay)
        {
            _mainReplay = mainReplay;
            _isHiddenComponent = component => _hiddenIds.Contains(component.gameObject.GetInstanceID());
            Annotations.EveryViewport += OnViewportAnnotated;
            // Around each render: by the render pipeline's hooks, or the built-in one's.
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
            Camera.onPreCull += LeaveOutHidden;
            Camera.onPostRender += ShowLeftOut;
            // The canvases draw the UI graphics by batches they build once for all the renders of the frame, as they
            // update: the graphics hidden are culled then, after their culling by masks, restored once rendered.
            _ = CanvasUpdateRegistry.instance;
            Canvas.willRenderCanvases += CullHidden;
            RenderPipelineManager.endContextRendering += OnEndContextRendering;
        }

        /// <summary>Changes whenever an object is hidden or shown again.</summary>
        public int Version { get; private set; }

        /// <summary>Raised once the user hides an object or shows it again.</summary>
        public event Action Changed;

        /// <summary>Whether the user hid the GameObject itself, not only one of its parents.</summary>
        public bool IsHidden(PlayerContext replay, Guid gameObject) => HiddenIn(replay.Record).ContainsKey(gameObject);

        /// <summary>Hides the GameObject from the viewports, with its children or alone, or shows it again.</summary>
        public void SetHidden(PlayerContext replay, Guid gameObject, bool hidden, bool withChildren = true)
        {
            var objects = HiddenIn(replay.Record);
            var unchanged = hidden
                ? objects.TryGetValue(gameObject, out var hiddenWithChildren) && hiddenWithChildren == withChildren
                : !objects.ContainsKey(gameObject);
            if (gameObject == Guid.Empty || unchanged)
                return;

            if (hidden)
                objects[gameObject] = withChildren;
            else
                objects.Remove(gameObject);
            Version++;
            Changed?.Invoke();
        }

        /// <summary>
        /// Hides the GameObjects a visualizer hid from the viewports, by instance id with their children (see
        /// <see cref="Frame.HideInViewports{T}(RecordedObject{T})"/>), in place of those it hid before, or none (null),
        /// e.g. once it is turned off. Kept as a copy: the visualizer's set may be reused for its next frame.
        /// </summary>
        /// <param name="visualizer">What identifies the visualizer, e.g. its layer.</param>
        internal void SetHiddenBy(object visualizer, HashSet<int> gameObjects)
        {
            if (gameObjects == null)
            {
                if (_hiddenByVisualizers.Remove(visualizer, out var shown) && shown.Count > 0)
                    Version++;
                return;
            }

            if (!_hiddenByVisualizers.TryGetValue(visualizer, out var hidden))
                _hiddenByVisualizers[visualizer] = hidden = new HashSet<int>();
            if (hidden.Count == gameObjects.Count && ContainsAll(hidden, gameObjects))
                return;

            hidden.Clear();
            AddAll(gameObjects, hidden);
            Version++;
        }

        /// <summary>Whether a parent of the GameObject, hidden by the user with its children, hides it while it isn't
        /// hidden itself.</summary>
        public bool IsHiddenByParent(PlayerContext replay, GameObject go) =>
            Resolve(replay) && _hiddenByUserIds.Contains(go.GetInstanceID()) &&
            !IsHidden(replay, replay.GetRecordIdentifier(go.GetInstanceID()));

        /// <summary>Whether a component of <paramref name="replay"/> is hidden, on a GameObject hidden or a child of
        /// one hidden with its children, as <see cref="VisibilityBuffer.Collect"/> takes it; null while none is.
        /// </summary>
        public Predicate<Component> Of(PlayerContext replay) => Resolve(replay) ? _isHiddenComponent : null;

        /// <summary>The terrains of <paramref name="replay"/> hidden, see <see cref="Of"/>.</summary>
        internal IReadOnlyList<Terrain> TerrainsOf(PlayerContext replay)
        {
            Resolve(replay);
            return _hiddenTerrains;
        }

        /// <summary>The UI graphics of <paramref name="replay"/> hidden, see <see cref="Of"/>.</summary>
        internal IReadOnlyList<Graphic> GraphicsOf(PlayerContext replay)
        {
            Resolve(replay);
            return _hiddenGraphics;
        }

        /// <summary>Restores the culling of the UI graphics culled for the frame's renders. The built-in render pipeline
        /// tells no end of the frame's renders: called every frame before the replay is read.</summary>
        internal void ShowCulled()
        {
            foreach (var (canvasRenderer, cull) in _culled)
            {
                if (canvasRenderer != null)
                    canvasRenderer.cull = cull;
            }
            _culled.Clear();
        }

        public void Dispose()
        {
            Annotations.EveryViewport -= OnViewportAnnotated;
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
            Camera.onPreCull -= LeaveOutHidden;
            Camera.onPostRender -= ShowLeftOut;
            Canvas.willRenderCanvases -= CullHidden;
            RenderPipelineManager.endContextRendering -= OnEndContextRendering;
            ShowLeftOut(null);
            ShowCulled();
        }

        // The objects hidden in the record: those of the record replayed before are forgotten.
        private Dictionary<Guid, bool> HiddenIn(Record record)
        {
            if (record != _record)
            {
                _record = record;
                _hidden.Clear();
                Version++;
            }

            return _hidden;
        }

        // Whether any GameObject is hidden, by the user in the replay or by a visualizer, resolved again once it may
        // have changed.
        private bool Resolve(PlayerContext replay)
        {
            var hidden = HiddenIn(replay.Record);
            var key = (replay, Version, replay.HierarchyVersion, replay.ComponentsVersion);
            if (key == _resolved)
                return _hiddenIds.Count > 0;

            _resolved = key;
            _hiddenByUserIds.Clear();
            _hiddenRenderers.Clear();
            _hiddenTerrains.Clear();
            _hiddenGraphics.Clear();
            foreach (var (guid, withChildren) in hidden)
            {
                var instanceId = replay.GetReplayInstanceId(guid);
                var go = instanceId.HasValue ? replay.FindGameObjectByInstanceId(instanceId.Value) : null;
                if (go == null)
                    continue;

                if (!withChildren)
                {
                    _hiddenByUserIds.Add(go.GetInstanceID());
                    continue;
                }

                go.GetComponentsInChildren(true, Children);
                foreach (var t in Children)
                    _hiddenByUserIds.Add(t.gameObject.GetInstanceID());
            }

            _hiddenIds.Clear();
            AddAll(_hiddenByUserIds, _hiddenIds);
            foreach (var byVisualizer in _hiddenByVisualizers.Values)
                AddAll(byVisualizer, _hiddenIds);
            if (_hiddenIds.Count == 0)
                return false;

            AddHidden(VisibilityBuffer.RenderersOf(replay), _hiddenRenderers);
            AddHidden(VisibilityBuffer.TerrainsOf(replay), _hiddenTerrains);
            AddHidden(VisibilityBuffer.GraphicsOf(replay), _hiddenGraphics);
            return true;
        }

        private void OnViewportAnnotated(Annotations annotations, Camera camera)
        {
            _viewportCameras.RemoveWhere(IsDestroyed);
            _viewportCameras.Add(camera);
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera) => LeaveOutHidden(camera);

        private void OnEndCameraRendering(ScriptableRenderContext context, Camera camera) => ShowLeftOut(camera);

        // Leaves what is hidden out of a viewport's render only: Unity draws every renderer and terrain on, so they are
        // turned off for the render and back on as it ends, unseen by the replays, the gaze and the analyses.
        private void LeaveOutHidden(Camera camera)
        {
            if (!_viewportCameras.Contains(camera) || _mainReplay() is not { } replay)
                return;

            Resolve(replay);
            for (var i = 0; i < _hiddenRenderers.Count; i++)
                LeaveOut(_hiddenRenderers[i]);

            for (var i = 0; i < _hiddenTerrains.Count; i++)
            {
                var terrain = _hiddenTerrains[i];
                if (terrain == null || !terrain.drawHeightmap && !terrain.drawTreesAndFoliage)
                    continue;

                _leftOutTerrains.Add((terrain, terrain.drawHeightmap, terrain.drawTreesAndFoliage));
                terrain.drawHeightmap = false;
                terrain.drawTreesAndFoliage = false;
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

        // Culls the UI graphics hidden for the renders of the frame: all of them, the viewports' only in fact.
        private void CullHidden()
        {
            ShowCulled();
            if (_mainReplay() is not { } replay)
                return;

            var graphics = GraphicsOf(replay);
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

        // Rather than HashSet's set operations, which go through another set as an IEnumerable: a boxed enumerator.
        private static bool ContainsAll(HashSet<int> set, HashSet<int> ids)
        {
            foreach (var id in ids)
            {
                if (!set.Contains(id))
                    return false;
            }

            return true;
        }

        private static void AddAll(HashSet<int> ids, HashSet<int> set)
        {
            foreach (var id in ids)
                set.Add(id);
        }

        private void AddHidden<T>(IReadOnlyList<T> components, List<T> hidden) where T : Component
        {
            for (var i = 0; i < components.Count; i++)
            {
                if (components[i] != null && _hiddenIds.Contains(components[i].gameObject.GetInstanceID()))
                    hidden.Add(components[i]);
            }
        }
    }
}
