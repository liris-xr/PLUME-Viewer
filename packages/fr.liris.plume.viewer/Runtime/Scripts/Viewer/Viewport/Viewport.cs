using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// A viewport of the replay, with cameras of its own: the main window can show several, from different points of
    /// view. Its toolbar chooses the camera (the recorded main camera, a free camera or a top view), the aspect ratio
    /// and the view: the render, over which an analysis layer is chosen, or a buffer (see <see cref="IViewportView"/>).
    /// What it shows is its <see cref="ViewModel"/>'s, which it draws and forwards the user's choices to. The viewport
    /// last hovered or focused is the active one, whose camera the pickers and analyses use.
    /// </summary>
    public sealed class Viewport : IDisposable
    {
        /// <summary>The viewport last hovered or focused, or null when none is open.</summary>
        public static Viewport Active { get; private set; }

        // Aspect ratios offered after the recorded one, as width:height.
        private static readonly Vector2Int[] AspectPresets =
        {
            new(16, 9), new(16, 10), new(4, 3), new(21, 9), new(1, 1), new(9, 16)
        };

        // Height of the texture for landscape aspect ratios, width for portrait ones.
        private const int Resolution = 1080;

        public VisualElement Root { get; }

        /// <summary>Shows the render, stretched to it: a point of it is a point of the camera's viewport.</summary>
        public VisualElement Render { get; }

        public PreviewCameraRig Rig { get; }

        /// <summary>What it draws over the render, in the order its screenshots draw it too.</summary>
        public ViewportLayers Layers { get; }

        /// <summary>What it shows: the kind of views, the view, and what its tab and message say.</summary>
        public ViewportViewModel ViewModel { get; }

        private readonly Player.Player _player;
        private readonly ViewportViews _views;
        private readonly AspectRatioContainerElement _aspectRatio;
        // Offered in this order, the recorded point of view first.
        private static readonly (PreviewCameraType Type, string Name)[] CameraChoices =
        {
            (PreviewCameraType.Main, "Main"), (PreviewCameraType.Free, "Free"), (PreviewCameraType.TopView, "Top View")
        };

        private readonly DropdownField _cameraField;

        // Offered while the main camera rendered to an XR display whose eyes' views were recorded.
        private static readonly string[] EyeChoices = { "None", "Left", "Right" };
        private readonly DropdownField _eyeField;

        private readonly DropdownField _aspectField;
        // Below this width, the view's toolbar control moves into its settings popover.
        private const float NarrowWidth = 600;

        private readonly DropdownField _viewField;
        private readonly DropdownField _bufferField;
        private readonly DropdownField _layerField;
        private readonly AnalysisLayers _analysisLayers;
        private readonly ToolbarControlField _toolbarControl = new();
        private readonly Button _viewSettingsButton;

        private readonly HelpBox _message = new() { pickingMode = PickingMode.Ignore };
        private (string Text, string Tooltip, HelpBoxMessageType Type)? _shownMessage;

        private readonly ViewportViewHost _host;
        private readonly ViewportLayerStack _stack;

        // The pointer over the render, in its viewport coordinates, null when not over it.
        private Vector2? _pointer;

        private readonly Button _alignButton;
        private readonly Button _screenshotButton;
        private const string ScreenshotTooltip = "Save a screenshot of this viewport";
        private readonly ToggleButton _maximizeButton;
        private readonly VisualElement _bufferingIndicator;
        private readonly VisualElement _bufferingSpinner;
        private readonly Label _generatingLabel;
        private const float SpinnerDegreesPerSecond = 360;
        private readonly Func<bool> _isMaximized;
        private readonly PreviewHighlight _selection;

        // The settings popover open, of the views' settings and of their toolbar controls but the toolbar's; null while
        // closed. With the slots of each view, and the settings they held then: closed once one no longer holds them.
        private VisualElement _settingsPopover;
        private readonly List<(ViewportSlots Slots, VisualElement Settings, ToolbarControlField Control)>
            _settingsShown = new();
        private bool _narrow;

        // The slots whose control the toolbar shows, null for none.
        private ViewportSlots _toolbarSlots;
        private Vector2Int _aspect;

        // The recorded size the aspect choices name, null while unknown.
        private Vector2Int? _labelledRecordedSize;

        // Whether the free camera was placed in this viewport: it starts from the main camera's view, then stays where
        // it was left.
        private bool _freeCameraPlaced;

        private bool _disposed;

        /// <param name="state">The <see cref="ViewportViewModel.SaveState"/> of a saved layout, or null.</param>
        /// <param name="toggleMaximize">Maximizes the viewport in the main window, or restores it.</param>
        /// <param name="stateChanged">Called when the aspect ratio, the view or its settings are changed, to save
        /// them.</param>
        public Viewport(Player.Player player, string state,
            Action toggleMaximize, Func<bool> isMaximized, Action stateChanged)
        {
            _player = player;
            _views = player.Views;
            _analysisLayers = player.Layers;
            _isMaximized = isMaximized;
            Root = Resources.Load<VisualTreeAsset>("UI/Uxml/preview").Instantiate();
            Root.AddToClassList("preview-panel");
            _aspectRatio = Root.Q<AspectRatioContainerElement>("aspect-ratio");
            Render = Root.Q("render");
            _cameraField = Root.Q<DropdownField>("camera-selection");
            _aspectField = Root.Q<DropdownField>("aspect-selection");
            _viewSettingsButton = Root.Q<Button>("view-settings");
            _alignButton = Root.Q<Button>("align-to-main");
            _maximizeButton = Root.Q<ToggleButton>("toggle-maximize-preview-btn");
            _bufferingIndicator = Render.Q("buffering-indicator");
            _bufferingSpinner = _bufferingIndicator.Q("buffering-spinner");
            _generatingLabel = Render.Q<Label>("generating-label");

            Rig = player.AcquirePreviewRig();
            Rig.SetCurrent(PreviewCameraType.Main);

            _cameraField.choices = CameraChoices.Select(choice => choice.Name).ToList();
            _cameraField.index = 0;
            _cameraField.RegisterValueChangedCallback(_ => SetCamera(CameraChoices[_cameraField.index].Type));
            _eyeField = Root.Q<DropdownField>("eye-selection");
            _eyeField.choices = EyeChoices.ToList();
            _eyeField.index = 0;
            _alignButton.clicked += () => Rig.Free.ResetView();
            _maximizeButton.toggled += _ => toggleMaximize();

            var aspectChoices = new List<string> { "Recorded (unknown)" };
            foreach (var preset in AspectPresets)
                aspectChoices.Add($"{preset.x}:{preset.y}");
            _aspectField.choices = aspectChoices;

            // Dropdowns of the views' names, as the camera's: fitted to them, which an enum field is not always.
            _viewField = Root.Q<DropdownField>("view-selection");
            _viewField.choices = ViewportViewModel.KindNames.ToList();
            _viewField.RegisterValueChangedCallback(_ => ViewModel.ChooseKind((ViewKind)_viewField.index));
            _bufferField = Root.Q<DropdownField>("buffer-choice");
            _layerField = Root.Q<DropdownField>("layer-choice");
            // Not for the texts the fields show, notified too.
            _bufferField.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == _bufferField)
                    ChooseBuffer(_bufferField.index);
            });
            _layerField.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == _layerField)
                    ViewModel.ShowLayer(_layerField.index > 0 ? _analysisLayers.All[_layerField.index - 1] : null);
            });
            // The views' control after the fields choosing them.
            _layerField.parent.Insert(_layerField.parent.IndexOf(_layerField) + 1, _toolbarControl);
            _viewSettingsButton.clicked += ShowViewSettings;
            _screenshotButton = Root.Q<Button>("screenshot");
            _screenshotButton.clicked += TakeScreenshot;

            // The layers render before every frame, also while the viewer tears the rig down.
            Camera LayersCamera() => Rig != null && Rig.Current != null ? Rig.Current.GetCamera() : null;
            Layers = new ViewportLayers(Render, Rig.Texture, LayersCamera, _message);
            _message.AddToClassList("viewport-message");

            Root.RegisterCallback<PointerEnterEvent>(_ => Activate());
            Render.RegisterCallback<FocusInEvent>(_ => Activate());
            Render.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            Render.RegisterCallback<PointerLeaveEvent>(_ => _pointer = null);
            Render.AddManipulator(new PreviewNavigation(Rig, SwitchToFreeCamera));
            Render.AddManipulator(new PreviewSelection(() => Rig.Current.GetCamera()));
            _aspectRatio.RegisterCallback<NavigationMoveEvent>(OnNavigationMove);
            _aspectRatio.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape)
                    _aspectRatio.Blur();
            });

            _selection = PreviewHighlight.ForSelection(() => Rig.Current.GetCamera(), () => Layers.OutlineHidden);
            ViewerSelection.changed += OnSelectionChanged;
            OnSelectionChanged(ViewerSelection.GameObject);
            RefreshCameraControls();

            _host = new ViewportViewHost(_views, Layers.Overlay, Layers.Annotations, stateChanged);
            _stack = new ViewportLayerStack(_views, Layers.Overlay, Layers.Annotations, stateChanged);
            ViewModel = new ViewportViewModel(_views, _analysisLayers, _host, _stack, state);
            _aspectField.index = Mathf.Clamp(ViewModel.Aspect, 0, AspectPresets.Length);
            ViewModel.Aspect = _aspectField.index;
            _aspectField.RegisterValueChangedCallback(_ => ViewModel.Aspect = _aspectField.index);
            ViewModel.StateChanged += stateChanged;
            PlayerLoopHelper.AddAction(PlayerLoopTiming.PostLateUpdate, new ViewUpdates(this));

            // Views are renamed, added and removed, and the view shown changes; layers too.
            _views.Changed += RefreshViewControls;
            _analysisLayers.Changed += RefreshViewControls;
            RefreshViewControls();

            Active ??= this;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Active = null;

        /// <summary>Called every frame.</summary>
        public void Update(bool generating, bool buffering)
        {
            RefreshEyes();


            // A viewport in a tab not shown renders nothing, for no cost; nor one a view covers.
            var visible = IsVisible;
            var camera = Rig.Current.GetCamera();
            var renders = visible && Layers.CameraRenders;

            if (camera.enabled != renders)
                camera.enabled = renders;

            if (!visible)
                return;

            _maximizeButton.SetStateWithoutNotify(_isMaximized());
            _generatingLabel.style.display = generating ? DisplayStyle.Flex : DisplayStyle.None;

            _bufferingIndicator.style.display = buffering ? DisplayStyle.Flex : DisplayStyle.None;
            if (buffering)
                _bufferingSpinner.style.rotate = new Rotate(new Angle(Time.unscaledTime * SpinnerDegreesPerSecond % 360));
            UpdateAspect();

            var tooltip = RawUnavailability is { } reason
                ? $"{ScreenshotTooltip}\nEXR unavailable: {reason}"
                : ScreenshotTooltip;
            if (_screenshotButton.tooltip != tooltip)
                _screenshotButton.tooltip = tooltip;

            RefreshViewSlots();
        }

        public void Dispose()
        {
            _disposed = true;
            ViewerSelection.changed -= OnSelectionChanged;
            _selection.Hide();
            CloseViewSettings();
            _views.Changed -= RefreshViewControls;
            _analysisLayers.Changed -= RefreshViewControls;
            ViewModel.Dispose();
            Layers.Dispose();
            _player.ReleasePreviewRig(Rig);

            if (Active == this)
                Active = null;
        }

        /// <summary>Makes another viewport active when the active one is closed.</summary>
        public static void ActivateIfNone(Viewport viewport)
        {
            if (Active == null && viewport != null)
                viewport.Activate();
        }

        private bool IsVisible => Render.panel != null && Render.layout.width > 0;

        private void Activate()
        {
            Active = this;
            _player.SetActivePreviewRig(Rig);
        }

        /// <summary>
        /// Updates the view once a frame, while the viewport is visible: after every LateUpdate, the camera then placed
        /// for the frame, e.g. following the recorded one; and before the renderers are gathered to render, for the
        /// meshes a view draws for its camera to be drawn in every render pipeline, which
        /// <see cref="Application.onBeforeRender"/> is too late for in URP.
        /// </summary>
        private sealed class ViewUpdates : IPlayerLoopItem
        {
            private readonly Viewport _viewport;

            public ViewUpdates(Viewport viewport) => _viewport = viewport;

            public bool MoveNext()
            {
                if (_viewport._disposed)
                    return false;

                _viewport.UpdateView();
                return true;
            }
        }

        /// <param name="hidden">Updates it even while not visible, e.g. for a screenshot.</param>
        private void UpdateView(bool hidden = false)
        {
            var camera = Rig.Current != null ? Rig.Current.GetCamera() : null;
            if (!IsVisible && !hidden || camera == null)
                return;

            var replay = _player.GetMainPlayerContext();
            var replayVersion = replay?.SamplesVersion ?? 0;
            ViewModel.Update(new ViewportFrame(camera, _player.GetCurrentPlayTimeInNanoseconds(),
                new Vector2Int(camera.pixelWidth, camera.pixelHeight), replayVersion, _pointer, replay));
            // What the views drew for this frame, over the layer covering the render, if any.
            Layers.Show(ViewModel.Drawn, ViewModel.ShowsNoView);
            Layers.Annotations.Draw(camera, Layers.CoveringLayer);
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            var size = Render.layout.size;
            var point = Render.WorldToLocal(evt.position);
            _pointer = size.x > 0 && size.y > 0 ? new Vector2(point.x / size.x, 1 - point.y / size.y) : null;
        }

        private void SetCamera(PreviewCameraType type)
        {
            if (type == PreviewCameraType.Free && !_freeCameraPlaced)
            {
                Rig.Free.ResetView();
                _freeCameraPlaced = true;
            }

            Rig.SetCurrent(type);
            _cameraField.SetValueWithoutNotify(CameraChoices.First(choice => choice.Type == type).Name);
            RefreshCameraControls();
        }

        // The recorded main camera does not move: navigating continues from its view with the free camera.
        private void SwitchToFreeCamera()
        {
            Rig.Free.ResetView();
            _freeCameraPlaced = true;
            SetCamera(PreviewCameraType.Free);
        }

        // Why the data of the view can't be exported now, null when it can: the view's, or the render's.
        private string RawUnavailability => _host.HasRawExport ? _host.RawUnavailability : null;

        // The view's data, or the render's linear colors for a view without.
        private void ReadRaw(Action<RawView> read, Action<string> failed)
        {
            var camera = Rig.Current.GetCamera();
            if (_host.HasRawExport)
                _host.ReadRaw(read, failed);
            else
                RawView.Read(camera.targetTexture, BufferView.Rgb, camera, null, read, failed);
        }

        /// <summary>Saves a screenshot of the viewport where the user chooses, as its camera button does.</summary>
        public void TakeScreenshot()
        {
            // In a tab not shown, it neither updates nor renders: drawn now, not as it was last shown.
            if (!IsVisible && Rig.Current != null)
            {
                UpdateView(true);
                if (Layers.CameraRenders)
                    Rig.Current.GetCamera().Render();
            }

            var shown = ViewModel.Shown.Select(view => view.View).ToList();
            var name = ViewModel.ShowsLayer ? ViewModel.Layer.Name
                : _host.View?.Name ?? ViewportViewModel.KindNames[(int)ViewKind.Rgb];
            ViewportScreenshot.Take(Layers, Root.panel.visualTree, _player.RecordPath,
                _player.GetCurrentPlayTimeInNanoseconds(), name,
                shown.SelectMany(view => view.Warnings).ToArray(), RawUnavailability, ReadRaw);
        }

        private void ChooseBuffer(int index)
        {
            var buffers = ViewModel.ViewsOf(ViewKind.Buffers);
            if (index >= 0 && index < buffers.Count)
                ViewModel.Show(buffers[index]);
        }

        private void RefreshViewControls()
        {
            var kind = ViewModel.Kind;
            _viewField.SetValueWithoutNotify(ViewportViewModel.KindNames[(int)kind]);
            _bufferField.style.display = kind == ViewKind.Buffers ? DisplayStyle.Flex : DisplayStyle.None;
            // Over the render only: a buffer shows the scene as it is.
            _layerField.style.display = kind == ViewKind.Rgb ? DisplayStyle.Flex : DisplayStyle.None;
            if (kind == ViewKind.Buffers)
            {
                var buffers = ViewModel.ViewsOf(ViewKind.Buffers);
                _bufferField.choices = buffers.Select(view => view.Name).ToList();
                _bufferField.SetValueWithoutNotify(_host.View?.Name ?? "None");
                _bufferField.SetEnabled(buffers.Count > 0);
            }
            else
            {
                _layerField.choices = LayerChoices(_analysisLayers.All);
                _layerField.SetValueWithoutNotify(ViewModel.Layer?.Name ?? NoLayer);
            }

            RefreshViewSlots();
        }

        private const string NoLayer = "None";

        /// <summary>What the Analysis Layer field offers: none, then each layer by name.</summary>
        internal static List<string> LayerChoices(IReadOnlyList<AnalysisLayer> layers) =>
            new[] { NoLayer }.Concat(layers.Select(layer => layer.Name)).ToList();

        // What the views' slots ask of the viewport, and what the viewport says of the views.
        private void RefreshViewSlots()
        {
            var drawn = ViewModel.Drawn;
            var narrow = Root.layout.width < NarrowWidth;

            // The toolbar shows the top view's control; the settings, every other's, and the views' settings.
            _toolbarSlots = null;
            var hasSettings = false;
            var controls = 0;
            for (var i = drawn.Count - 1; i >= 0; i--)
            {
                var slots = drawn[i].Slots;
                hasSettings |= slots.Settings != null;
                if (slots.ToolbarControl == null)
                    continue;

                controls++;
                _toolbarSlots ??= slots;
            }

            if (narrow)
                _toolbarSlots = null;
            _toolbarControl.Show(_toolbarSlots?.ToolbarControl);
            _viewSettingsButton.SetEnabled(hasSettings || controls > (_toolbarSlots != null ? 1 : 0));
            Layers.Show(drawn, ViewModel.ShowsNoView);

            // Of a view hidden, or whose settings changed; or now offering its control in its toolbar instead.
            var stale = _narrow != narrow;
            foreach (var (slots, settings, control) in _settingsShown)
            {
                stale |= slots.Settings != settings;
                control.Show(slots == _toolbarSlots ? null : slots.ToolbarControl);
            }

            if (stale)
                CloseViewSettings();
            _narrow = narrow;

            var message = ViewModel.Message;
            _message.style.display = message != null ? DisplayStyle.Flex : DisplayStyle.None;
            if (message is { } shown && (_shownMessage is not { } last || !last.Equals(shown)))
            {
                _shownMessage = shown;
                (_message.text, _message.tooltip) = (shown.Text, shown.Tooltip);
                _message.pickingMode = shown.Tooltip != null ? PickingMode.Position : PickingMode.Ignore;
                _message.messageType = shown.Type;
            }
        }

        // Each view's settings, the top view's first, titled by its name when there are several.
        private void ShowViewSettings()
        {
            CloseViewSettings();
            var shown = ViewModel.Shown.Where(view => view.Slots.Settings != null ||
                                                      view.Slots.ToolbarControl != null && view.Slots != _toolbarSlots)
                .Reverse().ToList();
            if (shown.Count == 0)
                return;

            var content = new VisualElement();
            foreach (var (view, slots) in shown)
            {
                if (shown.Count > 1)
                {
                    var viewTitle = new Label(view.Name);
                    viewTitle.AddToClassList("module-section__title");
                    content.Add(viewTitle);
                }

                var control = new ToolbarControlField();
                control.Show(slots == _toolbarSlots ? null : slots.ToolbarControl);
                content.Add(control);
                if (slots.Settings != null)
                    content.Add(slots.Settings);
                _settingsShown.Add((slots, slots.Settings, control));
            }

            var title = ViewModel.ShowsLayer ? ViewModel.Layer.Name : shown[0].View.Name;
            _settingsPopover = ViewSettingsPopover.Show(_viewSettingsButton, title, content);
        }

        private void CloseViewSettings()
        {
            _settingsPopover?.RemoveFromHierarchy();
            _settingsPopover = null;
            _settingsShown.Clear();
        }

        private void RefreshCameraControls()
        {
            // Only the free camera can be aligned to the main one.
            var free = Rig.Current.GetCameraType() == PreviewCameraType.Free;
            _alignButton.style.display = free ? DisplayStyle.Flex : DisplayStyle.None;
        }

        // The eye the main camera shows, chosen while it has the eyes' views of the recorded XR display.
        private void RefreshEyes()
        {
            var offered = Rig.Current == Rig.Main && Rig.Main.HasEyeViews;
            _eyeField.style.display = offered ? DisplayStyle.Flex : DisplayStyle.None;
            // None: the camera itself, as any other, at the viewport's aspect.
            Rig.Main.Eye = !offered || _eyeField.index == 0 ? null
                : _eyeField.index == 1 ? Camera.StereoscopicEye.Left
                : Camera.StereoscopicEye.Right;
        }

        // Shown at its texture's size, which its projection is for.
        private bool ShowsEye => Rig.Current == Rig.Main && Rig.Main.Eye != null;

        private static void OnNavigationMove(NavigationMoveEvent evt)
        {
            // Navigation keys (WASD, arrows, joystick) move the camera, not the focus to another panel.
#pragma warning disable CS0618 // PreventDefault kept for Unity 2022 compat; StopPropagation semantics differ
            evt.PreventDefault();
#pragma warning restore CS0618
        }

        // The recorded size is known once the main camera is replayed, and changes with the recorded window.
        private void UpdateAspect()
        {
            var hasRecordedSize = _player.GetMainCamera().TryGetRecordedPixelSize(out var recordedSize);
            Vector2Int? labelledSize = hasRecordedSize ? recordedSize : null;

            if (labelledSize != _labelledRecordedSize)
            {
                _labelledRecordedSize = labelledSize;
                var recordedLabel = hasRecordedSize
                    ? $"Recorded ({recordedSize.x}×{recordedSize.y})"
                    : "Recorded (unknown)";
                var choices = _aspectField.choices;
                var index = _aspectField.index;
                choices[0] = recordedLabel;
                _aspectField.choices = choices;

                if (index == 0)
                    _aspectField.SetValueWithoutNotify(recordedLabel);
            }

            // An eye is seen at its texture's size: no aspect to choose.
            _aspectField.style.display = ShowsEye ? DisplayStyle.None : DisplayStyle.Flex;
            var selected = ShowsEye ? 0 : _aspectField.index;
            var aspect = selected > 0 && selected <= AspectPresets.Length
                ? AspectPresets[selected - 1]
                : hasRecordedSize ? recordedSize : AspectPresets[0];

            if (aspect == _aspect)
                return;

            _aspect = aspect;
            _aspectRatio.SetAspectRatio(aspect.x, aspect.y);

            var ratio = aspect.x / (float)aspect.y;
            if (ratio >= 1)
                Rig.SetSize(Mathf.RoundToInt(Resolution * ratio), Resolution);
            else
                Rig.SetSize(Resolution, Mathf.RoundToInt(Resolution / ratio));
        }

        // Outlines the selected object, found by its GUID so that it stays outlined after a jump in time, which
        // replays it again.
        private void OnSelectionChanged(Guid gameObject)
        {
            if (gameObject == Guid.Empty)
                _selection.Hide();
            else
                _selection.Show(Render, () => ReplayObjects.IsAvailable
                ? ViewerSelection.Objects.Select(ReplayObjects.FindGameObject)
                : Enumerable.Empty<GameObject>());
        }
    }
}
