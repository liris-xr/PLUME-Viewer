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
    /// and the view: the render, a buffer or an analysis' result (see <see cref="IViewportView"/>). What it shows is
    /// its <see cref="ViewModel"/>'s, which it draws and forwards the user's choices to. The viewport last hovered or
    /// focused is the active one, whose camera the pickers and analyses use.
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
        private static readonly string[] EyeChoices = { "Left", "Right", "Both" };
        private const int BothEyes = 2;
        private readonly DropdownField _eyeField;

        // While both eyes are shown: the right eye's viewport beside this one, which shows the left eye, and the state
        // of this one it last mirrored. The right eye's has no toolbar of its own: it mirrors this one.
        private Viewport _rightEye;
        private string _mirroredState;
        // Set in the right eye's viewport.
        private readonly Viewport _leftEye;
        private readonly VisualElement _renderContainer;

        private readonly DropdownField _aspectField;
        // Below this width, the view's toolbar control moves into its settings popover.
        private const float NarrowWidth = 600;

        private readonly DropdownField _viewField;
        private readonly DropdownField _bufferField;
        private readonly ResultPickerField _resultField;
        private readonly ToolbarControlField _toolbarControl = new();
        private readonly Button _viewSettingsButton;

        private readonly HelpBox _message = new() { pickingMode = PickingMode.Ignore };
        private (string Text, string Tooltip, HelpBoxMessageType Type)? _shownMessage;

        private readonly ViewportViewHost _host;

        // The pointer over the render, in its viewport coordinates, null when not over it.
        private Vector2? _pointer;

        private readonly Button _alignButton;
        private readonly Button _screenshotButton;
        private const string ScreenshotTooltip = "Save a screenshot of this viewport";
        private readonly ToggleButton _maximizeButton;
        private readonly VisualElement _bufferingIndicator;
        private readonly VisualElement _bufferingSpinner;
        private readonly Label _generatingLabel;

        // How far the data of the view shown is generated, with a way to cancel it.
        private readonly VisualElement _progress = new();
        private readonly VisualElement _progressFill = new() { pickingMode = PickingMode.Ignore };
        private readonly Label _progressLabel = new() { pickingMode = PickingMode.Ignore };
        private const float SpinnerDegreesPerSecond = 360;
        private readonly Func<bool> _isMaximized;
        private readonly PreviewHighlight _selection;

        // The settings popover open, of the view's settings and of its toolbar control while narrow; null while closed.
        private VisualElement _settingsPopover;
        private VisualElement _settingsShown;
        private int _settingsGeneration;
        private ToolbarControlField _popoverControl;
        private bool _narrow;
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
            : this(player, state, toggleMaximize, isMaximized, stateChanged, null)
        {
        }

        /// <param name="leftEye">The viewport this one shows the right eye beside, mirroring it; null for a viewport
        /// of its own.</param>
        private Viewport(Player.Player player, string state,
            Action toggleMaximize, Func<bool> isMaximized, Action stateChanged, Viewport leftEye)
        {
            _player = player;
            _leftEye = leftEye;
            _views = player.Views;
            _isMaximized = isMaximized;
            Root = Resources.Load<VisualTreeAsset>("UI/Uxml/preview").Instantiate();
            Root.AddToClassList("preview-panel");
            _aspectRatio = Root.Q<AspectRatioContainerElement>("aspect-ratio");
            Render = Root.Q("render");
            _renderContainer = Root.Q("render-container");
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
            // Not for the texts the fields show, notified too.
            _bufferField.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == _bufferField)
                    ChooseBuffer(_bufferField.index);
            });
            // The results' field beside the buffers', one shown at a time, then the view's control.
            _resultField = new ResultPickerField("Result:", _views) { name = "result-choice" };
            _bufferField.parent.Insert(_bufferField.parent.IndexOf(_bufferField) + 1, _resultField);
            _resultField.parent.Insert(_resultField.parent.IndexOf(_resultField) + 1, _toolbarControl);
            _resultField.tooltip = "The result shown: click to search the results of every analysis.";
            _resultField.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == _resultField && _views.Find(evt.newValue) is { } result)
                    ViewModel.Show(result);
            });
            _viewSettingsButton.clicked += ShowViewSettings;
            _screenshotButton = Root.Q<Button>("screenshot");
            // Of the eye last hovered while both are shown.
            _screenshotButton.clicked += () =>
                (_rightEye != null && Active == _rightEye ? _rightEye : this).TakeScreenshot();

            // The layers render before every frame, also while the viewer tears the rig down.
            Camera LayersCamera() => Rig != null && Rig.Current != null ? Rig.Current.GetCamera() : null;
            Layers = new ViewportLayers(Render, Rig.Texture, LayersCamera, _progress, _message);
            _message.AddToClassList("viewport-message");
            _progress.AddToClassList("viewport-progress");
            _progressFill.AddToClassList("viewport-progress__fill");
            _progressLabel.AddToClassList("viewport-progress__label");
            var cancelGeneration = new Button(() => _host.Slots.Progress?.Cancel?.Invoke())
                { text = "Cancel", tooltip = "Cancel the generation, as its analysis panel does" };
            cancelGeneration.AddToClassList("viewport-progress__cancel");
            _progress.Add(_progressFill);
            _progress.Add(_progressLabel);
            _progress.Add(cancelGeneration);

            // The right eye's render is shown in the left eye's viewport, without its own root.
            (leftEye == null ? Root : _renderContainer).RegisterCallback<PointerEnterEvent>(_ => Activate());
            Render.RegisterCallback<FocusInEvent>(_ => Activate());
            Render.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            Render.RegisterCallback<PointerLeaveEvent>(_ => _pointer = null);
            Render.AddManipulator(new PreviewNavigation(Rig, (leftEye ?? this).SwitchToFreeCamera));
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
            ViewModel = new ViewportViewModel(_views, _host, state, listed: leftEye == null);
            _aspectField.index = Mathf.Clamp(ViewModel.Aspect, 0, AspectPresets.Length);
            ViewModel.Aspect = _aspectField.index;
            _aspectField.RegisterValueChangedCallback(_ => ViewModel.Aspect = _aspectField.index);
            ViewModel.StateChanged += stateChanged;
            PlayerLoopHelper.AddAction(PlayerLoopTiming.PostLateUpdate, new ViewUpdates(this));

            // Views are renamed, added and removed, and the view shown changes.
            _views.Changed += RefreshViewControls;
            RefreshViewControls();

            if (leftEye != null)
            {
                Root.Q("preview-toolbar").style.display = DisplayStyle.None;
                Rig.Main.Eye = Camera.StereoscopicEye.Right;
                return;
            }

            Active ??= this;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Active = null;

        /// <summary>Called every frame.</summary>
        public void Update(bool generating, bool buffering)
        {
            if (_leftEye == null)
                RefreshEyes();

            if (_rightEye != null)
            {
                // The view, its settings and aspect, as chosen in this viewport's toolbar.
                var state = ViewModel.SaveState();
                if (state != _mirroredState)
                    _rightEye.ViewModel.Mirror(_mirroredState = state);
                _rightEye.Update(generating, buffering);
            }

            // A viewport in a tab not shown renders nothing, for no cost; nor one a view covers.
            var visible = IsVisible;
            var camera = Rig.Current.GetCamera();
            var renders = visible && Layers.CameraRenders;

            if (camera.enabled != renders)
                camera.enabled = renders;

            if (!visible)
                return;

            _maximizeButton.SetStateWithoutNotify(_isMaximized());
            var progress = _host.Slots.Progress;
            _progress.style.display = progress != null ? DisplayStyle.Flex : DisplayStyle.None;
            _generatingLabel.style.display = generating && progress == null ? DisplayStyle.Flex : DisplayStyle.None;
            if (progress is { } shown)
            {
                _progressFill.style.width = Length.Percent(shown.Value * 100);
                _progressLabel.text = ViewModel.GeneratingText;
            }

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
            CloseRightEye();
            _disposed = true;
            ViewerSelection.changed -= OnSelectionChanged;
            _selection.Hide();
            CloseViewSettings();
            _views.Changed -= RefreshViewControls;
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
            // What the view drew for this frame.
            Layers.Annotations.Draw(camera, Layers.CameraRenders ? null : _host.Slots.Layer);
            Layers.Show(_host.Slots, ViewModel.ShowsNoView, _host.View?.Name);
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

            var view = _host.View;
            // The right eye's root is not shown, its render is.
            ViewportScreenshot.Take(Layers, Render.panel.visualTree, _player.RecordPath,
                _player.GetCurrentPlayTimeInNanoseconds(), view?.Name ?? ViewportViewModel.KindNames[(int)ViewKind.Rgb],
                view?.Warnings.ToArray() ?? Array.Empty<string>(), RawUnavailability, ReadRaw);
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
            _resultField.style.display = kind == ViewKind.Analysis ? DisplayStyle.Flex : DisplayStyle.None;
            if (kind == ViewKind.Buffers)
            {
                var buffers = ViewModel.ViewsOf(ViewKind.Buffers);
                _bufferField.choices = buffers.Select(view => view.Name).ToList();
                _bufferField.SetValueWithoutNotify(_host.View?.Name ?? "None");
                _bufferField.SetEnabled(buffers.Count > 0);
            }
            else if (kind == ViewKind.Analysis)
            {
                _resultField.SetValueWithoutNotify(_host.View?.Id);
            }

            RefreshViewSlots();
        }

        // What the view's slots ask of the viewport, and what the viewport says of the view.
        private void RefreshViewSlots()
        {
            var slots = _host.Slots;
            var narrow = Root.layout.width < NarrowWidth;
            _toolbarControl.Show(narrow ? null : slots.ToolbarControl);
            _popoverControl?.Show(narrow ? slots.ToolbarControl : null);
            _viewSettingsButton.SetEnabled(slots.Settings != null || narrow && slots.ToolbarControl != null);
            Layers.Show(slots, ViewModel.ShowsNoView, _host.View?.Name);

            // Of a view hidden, or whose settings changed; or now offering its control in its toolbar instead.
            if (_settingsShown != slots.Settings || _settingsGeneration != _host.Generation || _narrow != narrow)
                CloseViewSettings();
            _narrow = narrow;

            var message = ViewModel.Message;
            _message.style.display = message != null ? DisplayStyle.Flex : DisplayStyle.None;
            if (message is { } shown && !Equals(_shownMessage, message))
            {
                _shownMessage = shown;
                (_message.text, _message.tooltip) = (shown.Text, shown.Tooltip);
                _message.pickingMode = shown.Tooltip != null ? PickingMode.Position : PickingMode.Ignore;
                _message.messageType = shown.Type;
            }
        }

        private void ShowViewSettings()
        {
            CloseViewSettings();
            var slots = _host.Slots;
            if (_host.View == null || slots.Settings == null && slots.ToolbarControl == null)
                return;

            var content = new VisualElement();
            _popoverControl = new ToolbarControlField();
            _popoverControl.Show(_narrow ? slots.ToolbarControl : null);
            content.Add(_popoverControl);
            if (slots.Settings != null)
                content.Add(slots.Settings);

            _settingsShown = slots.Settings;
            _settingsGeneration = _host.Generation;
            _settingsPopover = ViewSettingsPopover.Show(_viewSettingsButton, _host.View.Name, content);
        }

        private void CloseViewSettings()
        {
            _settingsPopover?.RemoveFromHierarchy();
            _settingsPopover = null;
            _settingsShown = null;
            _popoverControl = null;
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
            Rig.Main.Eye = !offered ? null
                : _eyeField.index == 1 ? Camera.StereoscopicEye.Right
                : Camera.StereoscopicEye.Left;

            var both = offered && _eyeField.index == BothEyes;
            if (both == (_rightEye != null))
                return;

            if (both)
            {
                // A full viewport of its own, its render beside this one's: its view, layers and picking.
                _mirroredState = ViewModel.SaveState();
                _rightEye = new Viewport(_player, _mirroredState, () => { }, () => false, () => { }, this);
                _renderContainer.parent.Add(_rightEye._renderContainer);
            }
            else
            {
                CloseRightEye();
            }
        }

        private void CloseRightEye()
        {
            if (_rightEye == null)
                return;

            if (Active == _rightEye)
                Activate();
            _rightEye._renderContainer.RemoveFromHierarchy();
            _rightEye.Dispose();
            _rightEye = null;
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

            _aspectField.SetEnabled(!ShowsEye);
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
