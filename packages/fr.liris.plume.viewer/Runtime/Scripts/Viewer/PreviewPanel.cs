using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    /// A preview of the replay, with cameras of its own: the main window can show several, from different points of
    /// view. Its toolbar chooses the camera (the recorded main camera, a free camera or a top view), the aspect ratio
    /// and the view: the render, or one of its buffers. The preview last hovered or focused is the active one, whose
    /// camera the pickers and analyses use.
    /// </summary>
    public sealed class PreviewPanel : IDisposable
    {
        /// <summary>The preview last hovered or focused, or null when none is open.</summary>
        public static PreviewPanel Active { get; private set; }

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
        private readonly AspectRatioContainerElement _aspectRatio;
        // Offered in this order, the recorded point of view first.
        private static readonly (PreviewCameraType Type, string Name)[] CameraChoices =
        {
            (PreviewCameraType.Main, "Main"), (PreviewCameraType.Free, "Free"), (PreviewCameraType.TopView, "Top View")
        };

        // The kinds of views, in the View field's order, the render first. The buffers and analyses' results are
        // chosen in the field beside it.
        private enum ViewKind
        {
            Rgb,
            Buffers,
            Analysis
        }

        private static readonly string[] ViewKindNames = { "RGB", "Buffers", "Analysis" };

        private static readonly BufferView[] Buffers =
            Enum.GetValues(typeof(BufferView)).Cast<BufferView>().Where(view => view != BufferView.Rgb).ToArray();

        private readonly DropdownField _cameraField;
        private readonly DropdownField _aspectField;
        private readonly DropdownField _viewField;
        private readonly DropdownField _viewChoiceField;
        private readonly Button _viewSettingsButton;
        private readonly Label _emptyAnalysis;
        private readonly Action _stateChanged;
        private readonly BufferViewSettings _view;
        private ViewKind _viewKind;

        // The buffer the Buffers view shows, kept while another view is shown.
        private BufferView _buffer = BufferView.Depth;

        // The result the Analysis view shows, or null, and its display while that view is shown.
        private IViewportResult _result;
        private IViewportDisplay _display;

        // The title its tab was last given.
        private string _title;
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
        private readonly EyeGazeOverlay _eyeGaze;
        private readonly BuffersOverlay _buffers;
        private readonly HeatmapOverlay _heatmap;
        private readonly ColormapLegend _heatmapLegend = new();
        private Vector2Int _aspect;

        // The recorded size the aspect choices name, null while unknown.
        private Vector2Int? _labelledRecordedSize;

        // Whether the free camera was placed in this preview: it starts from the main camera's view, then stays where
        // it was left.
        private bool _freeCameraPlaced;

        /// <param name="state">The <see cref="SaveState"/> of a saved layout, or null.</param>
        /// <param name="toggleMaximize">Maximizes the preview in the main window, or restores it.</param>
        /// <param name="stateChanged">Called when the aspect ratio or the view is changed, to save it.</param>
        public PreviewPanel(Player.Player player, string state,
            Action toggleMaximize, Func<bool> isMaximized, Action stateChanged)
        {
            var saved = ParseState(state);
            _player = player;
            _view = saved.view;
            _viewKind = ParseViewKind(saved);
            if (_view.view != BufferView.Rgb)
                _buffer = _view.view;
            _view.view = _viewKind == ViewKind.Buffers ? _buffer : BufferView.Rgb;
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
            _aspectField.index = Mathf.Clamp(saved.aspect, 0, AspectPresets.Length);
            _aspectField.RegisterValueChangedCallback(_ => stateChanged());

            // Dropdowns of the views' names, as the camera's: fitted to them, which an enum field is not always.
            _viewField = Root.Q<DropdownField>("view-selection");
            _viewField.choices = ViewKindNames.ToList();
            _viewField.RegisterValueChangedCallback(_ => SetViewKind((ViewKind)_viewField.index));
            _viewChoiceField = Root.Q<DropdownField>("view-choice");
            // Whole: by default the field cuts a choice at " #", as a menu item's shortcut, e.g. a result's number.
            _viewChoiceField.formatSelectedValueCallback = value => value;
            // Not for its label, whose text changes with the view, notified too.
            _viewChoiceField.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == _viewChoiceField)
                    ChooseView(_viewChoiceField.index);
            });
            _emptyAnalysis = new Label { pickingMode = PickingMode.Ignore };
            _emptyAnalysis.AddToClassList("preview-empty-analysis");
            Render.Insert(0, _emptyAnalysis);
            _viewSettingsButton.clicked += ShowViewSettings;
            _screenshotButton = Root.Q<Button>("screenshot");
            _screenshotButton.clicked += TakeScreenshot;

            Root.RegisterCallback<PointerEnterEvent>(_ => Activate());
            Render.RegisterCallback<FocusInEvent>(_ => Activate());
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
            // The legend of each color map shown, in one corner of the viewport, the analysis's first: in the bars
            // around the render when it is letterboxed.
            var buffersLegend = new ColormapLegend();
            var legends = new VisualElement { pickingMode = PickingMode.Ignore };
            legends.AddToClassList("colormap-legends");
            legends.Add(_heatmapLegend);
            legends.Add(buffersLegend);
            Root.Q("render-container").Add(legends);
            _buffers = new BuffersOverlay(Render, OverlayCamera, buffersLegend, _view);
            _heatmap = new HeatmapOverlay(Render, OverlayCamera);
            ViewerSelection.changed += OnSelectionChanged;
            OnSelectionChanged(ViewerSelection.GameObject);
            RefreshCameraControls();

            ViewportResults.Add(this);
            _title = Title;
            ViewportResults.changed += OnViewportResultsChanged;
            RefreshViewControls();

            Active ??= this;
        }

        [Serializable]
        private sealed class State
        {
            public int aspect;
            public BufferViewSettings view = new();

            // By name, as the view's buffer; null in the layouts saved before the kinds.
            public string viewKind;
        }

        /// <summary>Its name, numbered while several are open, e.g. "Viewport 2".</summary>
        public string Name => ViewportResults.Viewports.Count > 1
            ? $"Viewport {ViewportResults.Viewports.ToList().IndexOf(this) + 1}"
            : "Viewport";

        /// <summary>The title of its tab: its name, followed by what it shows unless the render, e.g.
        /// "Viewport · Depth" or "Viewport · Position Heatmap #2".</summary>
        public string Title => _viewKind == ViewKind.Rgb
            ? Name
            : $"{Name} · {(ViewChoice() is { Chosen: >= 0 } choice ? choice.Choices[choice.Chosen] : ViewKindNames[(int)_viewKind])}";

        /// <summary>The result its Analysis view shows, or null.</summary>
        public IViewportResult Result => _result;

        /// <summary>State saved with the layout: the aspect ratio and the view with its settings, not the result
        /// shown, which does not outlive the record. A preview always opens on the main camera.</summary>
        public string SaveState()
        {
            return JsonUtility.ToJson(new State
                { aspect = _aspectField.index, view = _view, viewKind = _viewKind.ToString() });
        }

        // A layout saved before the kinds shows the render, or the buffer it saved.
        private static ViewKind ParseViewKind(State saved) =>
            saved.viewKind != null && Enum.IsDefined(typeof(ViewKind), saved.viewKind)
                ? (ViewKind)Enum.Parse(typeof(ViewKind), saved.viewKind)
                : saved.view.view == BufferView.Rgb ? ViewKind.Rgb : ViewKind.Buffers;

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

        // Also the states saved before the view, as the aspect ratio index alone or after the camera
        // ("camera;aspect"), which open on the render, and those with the view and color map as numbers.
        private static State ParseState(string state)
        {
            if (state != null && state.StartsWith("{"))
            {
                var parsed = JsonUtility.FromJson<State>(state);
                var numbered = JsonUtility.FromJson<NumberedState>(state).view;
                if (Enum.IsDefined(typeof(BufferView), numbered.view))
                    parsed.view.view = (BufferView)numbered.view;
                if (Enum.IsDefined(typeof(Colormap), numbered.colormap))
                    parsed.view.colormap = (Colormap)numbered.colormap;
                return parsed;
            }

            var parts = (state ?? "").Split(';');
            return new State { aspect = int.TryParse(parts[^1], out var aspect) ? aspect : 0 };
        }

        /// <summary>Called every frame.</summary>
        public void Update(bool generating, bool buffering)
        {
            // A preview in a tab not shown renders nothing, for no cost; nor one a buffer covers.
            var visible = Render.panel != null && Render.layout.width > 0;
            var camera = Rig.Current.GetCamera();
            var renders = visible && !_buffers.CoversCamera && !ShowsNoResult;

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

            var tooltip = _buffers.RawUnavailability is { } reason
                ? $"{ScreenshotTooltip}\nEXR unavailable: {reason}"
                : ScreenshotTooltip;
            if (_screenshotButton.tooltip != tooltip)
                _screenshotButton.tooltip = tooltip;

            if (_player.GetVisibleHeatmapModule() is IHeatmapLegend heatmap &&
                heatmap.TryGetLegend(out var name, out var gradient, out var range, out var unit))
                _heatmapLegend.Show(name, gradient, range.x, range.y, unit);
            else
                _heatmapLegend.Hide();
        }

        public void Dispose()
        {
            ViewerSelection.changed -= OnSelectionChanged;
            _selection.Hide();
            _eyeGaze.Dispose();
            _buffers.Dispose();
            _heatmap.Dispose();
            _display?.Dispose();
            ViewportResults.changed -= OnViewportResultsChanged;
            ViewportResults.Remove(this);
            _player.ReleasePreviewRig(Rig);

            if (Active == this)
                Active = null;
        }

        /// <summary>Makes another preview active when the active one is closed.</summary>
        public static void ActivateIfNone(PreviewPanel preview)
        {
            if (Active == null && preview != null)
                preview.Activate();
        }

        private void Activate()
        {
            Active = this;
            _player.SetActivePreviewRig(Rig);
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

        /// <summary>Saves a screenshot of the viewport where the user chooses, as its camera button does.</summary>
        // Captured at once, the image and the view's data, then saved where chosen once read back: the replay may move
        // meanwhile.
        public void TakeScreenshot()
        {
            var view = _view.view;
            var time = _player.GetCurrentPlayTimeInNanoseconds();
            var record = _player.RecordPath;
            Texture2D image = null;
            RawView raw = null;
            string imageError = null;
            var rawError = _buffers.RawUnavailability;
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
                        ViewportScreenshot.WriteData(raw, path, record, time, view);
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

            // In the order the preview draws them.
            var layers = new[] { _heatmap.Layer, _buffers.Layer, _eyeGaze.Layer };
            ViewportScreenshot.CaptureImage(Rig.Texture, Render, layers, _eyeGaze.Cursor, captured =>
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
                _buffers.ReadRaw(read =>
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

        /// <summary>Shows <paramref name="result"/> in the Analysis view, as chosen in its Result field.</summary>
        public void Show(IViewportResult result)
        {
            SetView(ViewKind.Analysis, result);
        }

        // Whether the Analysis view shows no result: the camera then renders nothing.
        private bool ShowsNoResult => _viewKind == ViewKind.Analysis && _result == null;

        // The choice a view offers beside it, null for the render's: its label, its choices and the index of the one
        // chosen, -1 for none.
        private (string Label, List<string> Choices, int Chosen)? ViewChoice()
        {
            switch (_viewKind)
            {
                case ViewKind.Buffers:
                    return ("Buffer:", Buffers.Select(BufferViewSettings.Name).ToList(),
                        Array.IndexOf(Buffers, _buffer));
                case ViewKind.Analysis:
                    var results = ViewportResults.Results.ToList();
                    return ("Result:", results.Select(entry => entry.Name).ToList(),
                        results.FindIndex(entry => entry.Result == _result));
                default:
                    return null;
            }
        }

        private void ChooseView(int index)
        {
            if (index < 0)
                return;

            if (_viewKind == ViewKind.Buffers)
                _buffer = Buffers[index];

            SetView(_viewKind, _viewKind == ViewKind.Analysis ? ViewportResults.Results.ElementAt(index).Result : null);
        }

        // The Analysis view shows the result it showed, else the first one.
        private void SetViewKind(ViewKind kind)
        {
            SetView(kind, kind == ViewKind.Analysis ? _result ?? ViewportResults.Results.FirstOrDefault().Result : null);
        }

        private void SetView(ViewKind kind, IViewportResult result)
        {
            _viewKind = kind;
            _view.view = kind == ViewKind.Buffers ? _buffer : BufferView.Rgb;

            if (result != _result)
            {
                _display?.Dispose();
                _result = result;
                _display = result?.CreateDisplay();
            }

            RefreshViewControls();
            TitleChanged();
            ViewportResults.NotifyChanged();
        }

        private void TitleChanged()
        {
            _title = Title;
            _stateChanged();
        }

        // A result deleted is no longer shown; the viewports are numbered again as they open and close.
        private void OnViewportResultsChanged()
        {
            if (_result != null && ViewportResults.NameOf(_result) == null)
                SetView(_viewKind, null);

            RefreshViewControls();
            if (Title != _title)
                TitleChanged();
        }

        // A buffer has settings, and a result its display settings. Only the render shows outlines, which would hide
        // the colors of the others.
        private void RefreshViewControls()
        {
            _viewField.SetValueWithoutNotify(ViewKindNames[(int)_viewKind]);
            var choice = ViewChoice();
            _viewChoiceField.style.display = choice == null ? DisplayStyle.None : DisplayStyle.Flex;
            if (choice is { } shown)
            {
                _viewChoiceField.label = shown.Label;
                _viewChoiceField.choices = shown.Choices;
                _viewChoiceField.SetValueWithoutNotify(shown.Chosen >= 0 ? shown.Choices[shown.Chosen] : "None");
                _viewChoiceField.SetEnabled(shown.Choices.Count > 0);
            }

            _viewSettingsButton.SetEnabled(_viewKind == ViewKind.Buffers || _display != null);
            Render.EnableInClassList(PreviewHighlight.HiddenClass, _viewKind != ViewKind.Rgb);
            _emptyAnalysis.style.display = ShowsNoResult ? DisplayStyle.Flex : DisplayStyle.None;
            _emptyAnalysis.text = ViewportResults.Results.Any()
                ? "No result shown. Choose one in Result."
                : "No result to show. Generate one from Window ▸ Analysis.";
        }

        private void ShowViewSettings()
        {
            if (_viewKind == ViewKind.Buffers)
                ViewSettingsPopover.Show(_viewSettingsButton, _view, _stateChanged);
            else if (_display != null)
                ViewSettingsPopover.Show(_viewSettingsButton, ViewportResults.NameOf(_result),
                    _display.CreateSettings() ?? new Label("This result has no display settings."));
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
