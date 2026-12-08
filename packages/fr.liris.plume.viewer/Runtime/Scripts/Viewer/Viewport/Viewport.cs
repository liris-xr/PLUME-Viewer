using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cysharp.Threading.Tasks;
using PLUME.UI.Element;
using PLUME.Viewer.Analysis;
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
    /// and the view: the render, a buffer or an analysis' result (see <see cref="IViewportView"/>). The viewport last
    /// hovered or focused is the active one, whose camera the pickers and analyses use.
    /// </summary>
    public sealed class Viewport : IViewport, IDisposable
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

        private readonly Player.Player _player;
        private readonly ViewportViews _views;
        private readonly AspectRatioContainerElement _aspectRatio;
        // Offered in this order, the recorded point of view first.
        private static readonly (PreviewCameraType Type, string Name)[] CameraChoices =
        {
            (PreviewCameraType.Main, "Main"), (PreviewCameraType.Free, "Free"), (PreviewCameraType.TopView, "Top View")
        };

        // The kinds of views, in the View field's order, the render first. The views of the others are chosen in the
        // field beside it.
        private enum ViewKind
        {
            Rgb,
            Buffers,
            Analysis
        }

        private static readonly string[] ViewKindNames = { "RGB", "Buffers", "Analysis" };

        // The categories of views of each kind, and the label of the field choosing one, none for the render.
        private static readonly string[] ViewKindCategories = { null, ViewportViews.Buffers, ViewportViews.Analysis };
        private static readonly string[] ViewChoiceLabels = { null, "Buffer", "Result" };

        private readonly DropdownField _cameraField;
        private readonly DropdownField _aspectField;
        // Below this width, the view's toolbar control moves into its settings popover.
        private const float NarrowWidth = 600;

        private readonly DropdownField _viewField;
        private readonly DropdownField _bufferField;
        private readonly ResultPickerField _resultField = new("Result:") { name = "result-choice" };
        private readonly ToolbarControlField _toolbarControl = new();
        private readonly Button _viewSettingsButton;

        // Covers the render while a kind of views shows none.
        private readonly VisualElement _emptyView = new() { pickingMode = PickingMode.Ignore };
        private readonly HelpBox _message = new() { pickingMode = PickingMode.Ignore };
        private (string Text, HelpBoxMessageType Type)? _shownMessage;

        // A message of more lines shows the first ones and how many more, all of them in its tooltip.
        private const int MessageLinesShown = 3;

        private readonly Label _caption = new() { pickingMode = PickingMode.Ignore };
        private readonly Action _stateChanged;
        private readonly ViewportViewHost _host;

        // The layer the views draw on, over the render.
        private readonly VisualElement _overlay = new() { pickingMode = PickingMode.Ignore };
        private ViewKind _viewKind;

        // The view each kind last showed, and the display settings each view last had, kept while another is shown.
        private readonly Dictionary<ViewKind, IViewportView> _lastShown = new();
        private readonly Dictionary<string, string> _viewStates = new();

        // The pointer over the render, in its viewport coordinates, null when not over it.
        private Vector2? _pointer;

        // The title and tooltip its tab was last given.
        private (string Title, string Tooltip) _tab;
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
        private readonly EyeGazeOverlay _eyeGaze;
        private readonly ColormapLegend _viewLegend = new();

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

        /// <param name="state">The <see cref="SaveState"/> of a saved layout, or null.</param>
        /// <param name="toggleMaximize">Maximizes the viewport in the main window, or restores it.</param>
        /// <param name="stateChanged">Called when the aspect ratio or the view is changed, to save it.</param>
        public Viewport(Player.Player player, string state,
            Action toggleMaximize, Func<bool> isMaximized, Action stateChanged)
        {
            var saved = ParseState(state);
            _player = player;
            _views = player.Views;
            _isMaximized = isMaximized;
            _stateChanged = stateChanged;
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
            Render.style.backgroundImage = Background.FromRenderTexture(Rig.Texture);

            _cameraField.choices = CameraChoices.Select(choice => choice.Name).ToList();
            _cameraField.index = 0;
            _cameraField.RegisterValueChangedCallback(_ => SetCamera(CameraChoices[_cameraField.index].Type));
            _alignButton.clicked += () => Rig.Free.ResetView();
            _maximizeButton.toggled += _ => toggleMaximize();

            var aspectChoices = new List<string> { "Recorded (unknown)" };
            foreach (var preset in AspectPresets)
                aspectChoices.Add($"{preset.x}:{preset.y}");
            _aspectField.choices = aspectChoices;
            _aspectField.index = Mathf.Clamp(saved.Aspect, 0, AspectPresets.Length);
            _aspectField.RegisterValueChangedCallback(_ => stateChanged());

            // Dropdowns of the views' names, as the camera's: fitted to them, which an enum field is not always.
            _viewField = Root.Q<DropdownField>("view-selection");
            _viewField.choices = ViewKindNames.ToList();
            _viewField.RegisterValueChangedCallback(_ => SetViewKind((ViewKind)_viewField.index));
            _bufferField = Root.Q<DropdownField>("buffer-choice");
            // Not for the texts the fields show, notified too.
            _bufferField.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == _bufferField)
                    ChooseView(_bufferField.index);
            });
            // The results' field beside the buffers', one shown at a time, then the view's control.
            _bufferField.parent.Insert(_bufferField.parent.IndexOf(_bufferField) + 1, _resultField);
            _resultField.parent.Insert(_resultField.parent.IndexOf(_resultField) + 1, _toolbarControl);
            _resultField.tooltip = "The result shown: click to search the results of every analysis.";
            _resultField.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == _resultField)
                    SetView(ViewKind.Analysis, _views.Find(evt.newValue));
            });
            _viewSettingsButton.clicked += ShowViewSettings;
            _screenshotButton = Root.Q<Button>("screenshot");
            _screenshotButton.clicked += TakeScreenshot;

            // Under the viewport's indicators: the views' layer, then the cover of no view. Atop them, from the top: how
            // far the view is generated, its caption, then the viewport's message.
            _overlay.AddToClassList("viewport-overlay");
            _emptyView.AddToClassList("preview-empty-analysis");
            Render.Insert(0, _emptyView);
            Render.Insert(0, _overlay);
            var top = new VisualElement { pickingMode = PickingMode.Ignore };
            top.AddToClassList("viewport-top");
            _caption.AddToClassList("viewport-caption");
            _message.AddToClassList("viewport-message");
            top.Add(_progress);
            top.Add(_caption);
            top.Add(_message);
            Render.Add(top);
            _progress.AddToClassList("viewport-progress");
            _progressFill.AddToClassList("viewport-progress__fill");
            _progressLabel.AddToClassList("viewport-progress__label");
            var cancelGeneration = new Button(() => _host.Slots.Progress?.Cancel?.Invoke())
                { text = "Cancel", tooltip = "Cancel the generation, as its analysis panel does" };
            cancelGeneration.AddToClassList("viewport-progress__cancel");
            _progress.Add(_progressFill);
            _progress.Add(_progressLabel);
            _progress.Add(cancelGeneration);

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

            _selection = PreviewHighlight.ForSelection(() => Rig.Current.GetCamera());
            // The overlays render before every frame, also while the viewer tears the rig down.
            Camera OverlayCamera() => Rig != null && Rig.Current != null ? Rig.Current.GetCamera() : null;
            _eyeGaze = new EyeGazeOverlay(Render, OverlayCamera);
            // The legend of the view's color map, in one corner of the viewport: in the bars around the render when it
            // is letterboxed.
            var legends = new VisualElement { pickingMode = PickingMode.Ignore };
            legends.AddToClassList("colormap-legends");
            legends.Add(_viewLegend);
            Root.Q("render-container").Add(legends);
            ViewerSelection.changed += OnSelectionChanged;
            OnSelectionChanged(ViewerSelection.GameObject);
            RefreshCameraControls();

            _host = new ViewportViewHost(_views, _overlay, stateChanged);
            _host.Closed += OnViewClosed;
            RestoreView(saved);
            PlayerLoopHelper.AddAction(PlayerLoopTiming.PostLateUpdate, new ViewUpdates(this));

            _views.Add(this);
            _tab = (Title, TitleTooltip);
            _views.Changed += OnViewsChanged;
            RefreshViewControls();

            Active ??= this;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Active = null;

        [Serializable]
        private sealed class State
        {
            public int aspect;

            // By name; null in the layouts saved before the kinds.
            public string viewKind;

            // Those of the view shown, null for none.
            public string viewId;
            public string viewState;
        }

        // The layouts saved before the views: the buffer shown or last shown, and its settings.
        [Serializable]
        private sealed class BufferState
        {
            public BufferViewSettings view;
        }

        // The view and color map of the states that saved them as numbers.
        [Serializable]
        private sealed class NumberedState
        {
            public NumberedView view = new();
        }

        [Serializable]
        private sealed class NumberedView
        {
            public int view = -1;
            public int colormap = -1;
        }

        /// <summary>Its name, numbered while several are open, e.g. "Viewport 2".</summary>
        public string Name => _views.Viewports.Count > 1
            ? $"Viewport {_views.Viewports.ToList().IndexOf(this) + 1}"
            : "Viewport";

        /// <summary>The title of its tab, short: its name, followed by the buffer it shows, e.g. "Viewport 2 · Depth";
        /// the short name of the result it shows instead, e.g. "Position Heatmap 3 · 45 %" while generated.</summary>
        public string Title => _viewKind == ViewKind.Rgb
            ? Name
            : _host.View is AnalysisResultView result
                ? $"{result.ShortName}{ProgressText(" · ")}"
                : $"{Name} · {_host.View?.Name ?? ViewKindNames[(int)_viewKind]}{ProgressText(" · ")}";

        /// <summary>The tooltip of its tab: its name, and what it shows in full, e.g. "Viewport 2 · Position Heatmap 3 ·
        /// Main → PB Ground · 0:00–0:19.7".</summary>
        public string TitleTooltip => _host.View is AnalysisResultView result ? $"{Name} · {result.Caption}" : Title;

        // How far the data of the view shown is generated, after the separator, e.g. " · 45 %"; empty once complete.
        private string ProgressText(string separator) => _host.Slots.Progress is { } progress
            ? $"{separator}{Mathf.FloorToInt(progress.Value * 100)} %"
            : "";

        /// <summary>The view shown, null for the render or none.</summary>
        public IViewportView View => _host.View;

        /// <summary>The category of the views of the kind chosen in its View field, e.g.
        /// <see cref="ViewportViews.Analysis"/>; null for the render.</summary>
        public string ViewCategory => ViewKindCategories[(int)_viewKind];

        /// <summary>State saved with the layout: the aspect ratio and the view with its display settings. A viewport
        /// always opens on the main camera.</summary>
        public string SaveState()
        {
            return JsonUtility.ToJson(new State
            {
                aspect = _aspectField.index, viewKind = _viewKind.ToString(), viewId = _host.View?.Id,
                viewState = _host.SaveState()
            });
        }

        /// <summary>
        /// Reads a <see cref="SaveState"/>, also those saved before the views, with the buffer's settings as the
        /// view's (by names or numbers), and those saved before the view, as the aspect ratio index alone or after the
        /// camera ("camera;aspect"), which open on the render.
        /// </summary>
        internal static (int Aspect, string ViewKind, string ViewId, string ViewState) ParseState(string state)
        {
            if (state == null || !state.StartsWith("{"))
            {
                var parts = (state ?? "").Split(';');
                return (int.TryParse(parts[^1], out var aspect) ? aspect : 0, nameof(ViewKind.Rgb), null, null);
            }

            var parsed = JsonUtility.FromJson<State>(state);
            var buffer = JsonUtility.FromJson<BufferState>(state).view;
            // Saved empty for none.
            var viewId = string.IsNullOrEmpty(parsed.viewId) ? null : parsed.viewId;
            if (viewId != null || buffer == null)
                return (parsed.aspect, parsed.viewKind, viewId, parsed.viewState);

            var numbered = JsonUtility.FromJson<NumberedState>(state).view;
            if (Enum.IsDefined(typeof(BufferView), numbered.view))
                buffer.view = (BufferView)numbered.view;
            if (Enum.IsDefined(typeof(Colormap), numbered.colormap))
                buffer.colormap = (Colormap)numbered.colormap;

            var kind = parsed.viewKind ?? (buffer.view == BufferView.Rgb ? nameof(ViewKind.Rgb) : nameof(ViewKind.Buffers));
            return buffer.view == BufferView.Rgb
                ? (parsed.aspect, kind, null, null)
                : (parsed.aspect, kind, BufferViewportView.IdOf(buffer.view), JsonUtility.ToJson(buffer));
        }

        // The view saved, its kind's field showing nothing when it no longer exists, e.g. a result of an earlier
        // session; the render for an unknown kind.
        private void RestoreView((int Aspect, string ViewKind, string ViewId, string ViewState) saved)
        {
            _viewKind = Enum.TryParse(saved.ViewKind, out ViewKind kind) && Enum.IsDefined(typeof(ViewKind), kind)
                ? kind
                : ViewKind.Rgb;
            if (saved.ViewId == null)
                return;

            _viewStates[saved.ViewId] = saved.ViewState;
            var view = _views.Find(saved.ViewId);
            if (view != null)
                _lastShown[KindOf(view)] = view;

            if (_viewKind != ViewKind.Rgb)
                _host.Restore(saved.ViewId, saved.ViewState);
        }

        /// <summary>Called every frame.</summary>
        public void Update(bool generating, bool buffering)
        {
            // A viewport in a tab not shown renders nothing, for no cost; nor one a view covers.
            var visible = IsVisible;
            var camera = Rig.Current.GetCamera();
            var renders = visible && !_host.Slots.CoversRender && !ShowsNoView;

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
                _progressLabel.text = $"Generating {_host.View.Name}{ProgressText(" · ")}";
            }

            if ((Title, TitleTooltip) != _tab)
                TitleChanged();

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
            _eyeGaze.Dispose();
            CloseViewSettings();
            _host.Closed -= OnViewClosed;
            _host.Dispose();
            _views.Changed -= OnViewsChanged;
            _views.Remove(this);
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

        /// <summary>Shows <paramref name="view"/>, as chosen in the field of its kind.</summary>
        public void Show(IViewportView view)
        {
            SetView(KindOf(view), view);
        }

        private bool IsVisible => Render.panel != null && Render.layout.width > 0;

        // Whether a kind of views shows none, e.g. the Analysis view without results: the camera then renders nothing.
        private bool ShowsNoView => _viewKind != ViewKind.Rgb && _host.View == null;

        private static ViewKind KindOf(IViewportView view) =>
            (ViewKind)Math.Max(0, Array.IndexOf(ViewKindCategories, view.Category));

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

        private void UpdateView()
        {
            var camera = Rig.Current != null ? Rig.Current.GetCamera() : null;
            if (!IsVisible || camera == null)
                return;

            var replayVersion = _player.GetMainPlayerContext()?.SamplesVersion ?? 0;
            _host.Update(new ViewportFrame(camera, _player.GetCurrentPlayTimeInNanoseconds(),
                new Vector2Int(camera.pixelWidth, camera.pixelHeight), replayVersion, _pointer));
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
        // Captured at once, the image and the view's data, then saved where chosen once read back: the replay may move
        // meanwhile.
        public void TakeScreenshot()
        {
            var view = _host.View?.Name ?? ViewKindNames[(int)ViewKind.Rgb];
            var warnings = (_host.View as AnalysisResultView)?.Result.Warnings.ToArray() ?? Array.Empty<string>();
            var time = _player.GetCurrentPlayTimeInNanoseconds();
            var record = _player.RecordPath;
            Texture2D image = null;
            RawView raw = null;
            string imageError = null;
            var rawError = RawUnavailability;
            string path = null;
            var done = false;

            void SaveWhenReady()
            {
                var data = Path.GetExtension(path ?? "").Equals("." + ViewportScreenshot.DataFormat,
                    StringComparison.OrdinalIgnoreCase);
                var reading = data ? raw == null && rawError == null : image == null && imageError == null;
                if (done || path == null || reading)
                    return;

                done = true;
                try
                {
                    if (data && raw != null)
                        ViewportScreenshot.WriteData(raw, path, record, time, view, warnings);
                    else if (!data && image != null)
                        ViewportScreenshot.WriteImage(image, path);
                    else
                        throw new IOException(data ? rawError : imageError);

                    Debug.Log($"Saved the screenshot of the viewport to {path}");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Debug.LogError($"The screenshot of the viewport can't be saved to {path}: {e.Message}");
                }
                finally
                {
                    UnityEngine.Object.Destroy(image);
                }
            }

            // In the order the viewport draws them.
            var layers = _overlay.Children().Append(_eyeGaze.Layer).ToList();
            ViewportScreenshot.CaptureImage(Rig.Texture, Render, layers, _eyeGaze.Cursor, _host.Slots.Caption, captured =>
                {
                    image = captured;
                    if (done)
                        UnityEngine.Object.Destroy(image);
                    SaveWhenReady();
                }, error =>
                {
                    imageError = error;
                    SaveWhenReady();
                });

            if (rawError == null)
                ReadRaw(read =>
                {
                    raw = read;
                    SaveWhenReady();
                }, error =>
                {
                    rawError = error;
                    SaveWhenReady();
                });

            var formats = rawError == null
                ? new[] { "png", "jpg", ViewportScreenshot.DataFormat }
                : new[] { "png", "jpg" };
            var name = ViewportScreenshot.DefaultName(record, time, view);
            FileDialog.Save(Root.panel.visualTree, "Save screenshot", name, formats, chosen =>
                {
                    path = chosen;
                    SaveWhenReady();
                }, () =>
                {
                    done = true;
                    UnityEngine.Object.Destroy(image);
                });
        }

        // The views a kind offers in the field beside it, none for the render.
        private List<IViewportView> ViewsOf(ViewKind kind) => kind == ViewKind.Rgb
            ? new List<IViewportView>()
            : _views.InCategory(ViewKindCategories[(int)kind]).ToList();

        private void ChooseView(int index)
        {
            var views = ViewsOf(_viewKind);
            if (index >= 0 && index < views.Count)
                SetView(_viewKind, views[index]);
        }

        // A kind shows the view it last showed, else its first one.
        private void SetViewKind(ViewKind kind)
        {
            var views = ViewsOf(kind);
            SetView(kind, _lastShown.TryGetValue(kind, out var last) && views.Contains(last)
                ? last
                : views.FirstOrDefault());
        }

        private void SetView(ViewKind kind, IViewportView view)
        {
            _viewKind = kind;
            if (view == null || view != _host.View)
            {
                if (_host.View != null)
                    _viewStates[_host.View.Id] = _host.SaveState();
                _host.Show(view, view != null && _viewStates.TryGetValue(view.Id, out var state) ? state : null);
            }

            if (view != null)
                _lastShown[kind] = view;

            ViewChanged();
        }

        // A view that threw is replaced by the render; one removed by its kind's empty state.
        private void OnViewClosed()
        {
            if (_host.Failure != null)
                _viewKind = ViewKind.Rgb;

            ViewChanged();
        }

        private void ViewChanged()
        {
            RefreshViewControls();
            TitleChanged();
            _views.NotifyChanged();
        }

        private void TitleChanged()
        {
            _tab = (Title, TitleTooltip);
            _stateChanged();
        }

        // Views are renamed, added and removed; viewports numbered again as they open and close.
        private void OnViewsChanged()
        {
            RefreshViewControls();
            if ((Title, TitleTooltip) != _tab)
                TitleChanged();
        }

        private void RefreshViewControls()
        {
            _viewField.SetValueWithoutNotify(ViewKindNames[(int)_viewKind]);
            _bufferField.style.display = _viewKind == ViewKind.Buffers ? DisplayStyle.Flex : DisplayStyle.None;
            _resultField.style.display = _viewKind == ViewKind.Analysis ? DisplayStyle.Flex : DisplayStyle.None;
            if (_viewKind == ViewKind.Buffers)
            {
                var buffers = ViewsOf(ViewKind.Buffers);
                _bufferField.choices = buffers.Select(view => view.Name).ToList();
                _bufferField.SetValueWithoutNotify(_host.View?.Name ?? "None");
                _bufferField.SetEnabled(buffers.Count > 0);
            }
            else if (_viewKind == ViewKind.Analysis)
            {
                _resultField.SetResults(ViewsOf(ViewKind.Analysis));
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
            Render.EnableInClassList(PreviewHighlight.HiddenClass, slots.HidesOutline || ShowsNoView);

            if (slots.Legend is { } legend)
                _viewLegend.Show(legend, _host.View.Name);
            else
                _viewLegend.Hide();

            _caption.style.display = slots.Caption != null ? DisplayStyle.Flex : DisplayStyle.None;
            _caption.text = slots.Caption;

            // Of a view hidden, or whose settings changed; or now offering its control in its toolbar instead.
            if (_settingsShown != slots.Settings || _settingsGeneration != _host.Generation || _narrow != narrow)
                CloseViewSettings();
            _narrow = narrow;

            var message = _host.Failure != null ? (_host.Failure, HelpBoxMessageType.Error)
                : ShowsNoView ? (EmptyViewText(), HelpBoxMessageType.Info)
                : slots.Message;
            _message.style.display = message != null ? DisplayStyle.Flex : DisplayStyle.None;
            if (message is { } shown && !Equals(_shownMessage, message))
            {
                _shownMessage = shown;
                (_message.text, _message.tooltip) = Abridged(shown.Text);
                _message.pickingMode = _message.tooltip != null ? PickingMode.Position : PickingMode.Ignore;
                _message.messageType = shown.Type;
            }

            _emptyView.style.display = ShowsNoView ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>A message of more lines than shown cut after the first ones, with how many more, whole in its
        /// tooltip; null without a cut.</summary>
        internal static (string Text, string Tooltip) Abridged(string message)
        {
            var lines = message.Split('\n');
            if (lines.Length <= MessageLinesShown)
                return (message, null);

            var kept = MessageLinesShown - 1;
            return ($"{string.Join("\n", lines.Take(kept))}\nand {lines.Length - kept} more", message);
        }

        private string EmptyViewText()
        {
            var label = ViewChoiceLabels[(int)_viewKind];
            var noResults = _viewKind == ViewKind.Analysis && ViewsOf(ViewKind.Analysis).Count == 0;
            if (_host.WasRemoved)
                return $"{_host.RemovalReason ?? $"{label} deleted."} " +
                       (noResults ? "Generate one from Window ▸ Analysis." : $"Choose another in {label}.");
            if (!noResults)
                return $"No {label.ToLowerInvariant()} shown. Choose one in {label}.";
            return "No result to show. Generate one from Window ▸ Analysis.";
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

            var selected = _aspectField.index;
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
