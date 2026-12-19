using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player.Module.Unity;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>The main window: the loading panel, which asks the record session's questions, then the viewer.
    /// </summary>
    [RequireComponent(typeof(MainWindowUI))]
    public class MainWindowPresenter : MonoBehaviour, Player.IRecordPrompts
    {
        public bool playOnFinishLoading;
        
        public Player.Player player;

        public GameObject analysisModulesUI;
        public GameObject analysisModules;

        private MainWindowUI _mainWindowUI;

        private bool _loading = true;
        private UniTaskCompletionSource<bool> _conversionAnswer;

        // Seconds the replay waits for frames before the previews show it.
        private const float BufferingIndicatorDelay = 1;
        private float? _bufferingSince;
        private bool _showedLoadingError;
        private bool _showedNoRecord;
        private AnalysisPanels _analyses;
        private VisualizerHost _visualizers;
        private ViewerDockPanels _panels;
        private Shortcut[] _playbackShortcuts;
        private MainMenu _menu;
        private VisualElement _panelRoot;
        private ProgressBar _progressBar;

        // Saved per version of the default layout: a new panel kind must not be missing from an older save.
        private const string LayoutPrefsKey = "PLUME.Viewer.Layout.3";

        /// <summary>Playback speeds offered, slowest first.</summary>
        public static readonly float[] SpeedPresets = { 0.1f, 0.25f, 0.5f, 0.75f, 1, 1.5f, 2, 4 };

        // Arrow keys move the time by these, Shift for the longer one.
        private const ulong ShortTimeStep = 100_000_000;
        private const ulong LongTimeStep = 1_000_000_000;

        private void Awake()
        {
            _mainWindowUI = GetComponent<MainWindowUI>();
            player.OnFinishLoading += OnPlayerFinishLoading;
        }

        private void OnDestroy()
        {
            _panels?.Dispose();
            _analyses?.Dispose();
            _visualizers?.Dispose();
            _menu?.Dispose();

            // The panel outlives the scene, loaded again to open another record.
            _panelRoot?.UnregisterCallback<KeyDownEvent>(OnPlaybackKeyDown);

            if (player == null)
                return;

            player.OnFinishLoading -= OnPlayerFinishLoading;
        }

        // The label is built here rather than declared in the UXML so that reporting a failure never depends on the
        // viewer panel having been set up.
        private void ShowLoadingError(string message)
        {
            ShowLoadingMessage("loading-error", "Failed to load the record.\n\n" + message);
        }

        // In place of the progress, with a button to open a record, e.g. another one after a failure.
        private void ShowLoadingMessage(string name, string text)
        {
            _mainWindowUI.ViewerPanel.style.display = DisplayStyle.None;
            _mainWindowUI.LoadingPanel.style.display = DisplayStyle.Flex;

            var progressBar = _mainWindowUI.LoadingPanel.Q<ProgressBar>("progress-bar");

            if (progressBar != null)
                progressBar.style.display = DisplayStyle.None;

            // Under the logo, where the progress was.
            var content = _mainWindowUI.LoadingPanel.Q("content") ?? _mainWindowUI.LoadingPanel;
            var label = new Label { name = name, text = text };
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.marginTop = 30;
            content.Add(label);

            var openButton = new Button(_menu.ShowOpenDialog) { text = "Open record…" };
            openButton.AddToClassList("dialog__btn--primary");
            openButton.style.alignSelf = Align.Center;
            openButton.style.marginTop = 12;
            openButton.style.paddingLeft = openButton.style.paddingRight = 14;
            openButton.style.paddingTop = openButton.style.paddingBottom = 4;
            content.Add(openButton);
        }

        private void ShowConversionDialog(string convertedPath)
        {
            _mainWindowUI.ConversionDialogText.text =
                "This record was made by an earlier version of the PLUME Recorder. To replay it, the viewer converts " +
                $"it to the current format, into a new file next to it:\n<b>{Path.GetFileName(convertedPath)}</b>\n\n" +
                "The original record is kept unchanged. Converting a large record can take a few minutes.";
            _mainWindowUI.ConversionDialog.style.display = DisplayStyle.Flex;
            _mainWindowUI.ConvertButton.Focus();
        }

        private void AnswerConversionRequest(bool convert)
        {
            _mainWindowUI.ConversionDialog.style.display = DisplayStyle.None;
            _conversionAnswer?.TrySetResult(convert);
        }

        public UniTask<string> AskForFileAsync(string title, string extension, string folder,
            CancellationToken cancellation)
        {
            var answer = new UniTaskCompletionSource<string>();
            FileDialog.Show(_mainWindowUI.LoadingPanel.panel.visualTree, title, extension, folder,
                path => answer.TrySetResult(path), () => answer.TrySetResult(null), cancellation);
            return answer.Task.AttachExternalCancellation(cancellation);
        }

        public UniTask<bool> AskToConvertAsync(string convertedPath, CancellationToken cancellation)
        {
            _conversionAnswer = new UniTaskCompletionSource<bool>();
            ShowConversionDialog(convertedPath);
            return _conversionAnswer.Task.AttachExternalCancellation(cancellation);
        }

        private void OnPlayerFinishLoading()
        {
            if (!playOnFinishLoading)
                return;

            player.StartPlaying();
            _mainWindowUI.RefreshPlayPauseButton();
        }

        private void Start()
        {
            // A Player that lost the singleton race aborts its Awake and is destroyed at the end of the frame, but this
            // Start still runs against it in the meantime, with no preview camera and no render texture set up.
            if (!ReferenceEquals(player, Player.Player.Instance))
            {
                Debug.LogWarning($"'{name}' references a Player that is not the active instance and is about to be " +
                                 "destroyed; the main window is left uninitialised.");
                enabled = false;
                return;
            }

            _mainWindowUI.CloseButton.clicked += Application.Quit;
            _mainWindowUI.ConvertButton.clicked += () => AnswerConversionRequest(true);
            _mainWindowUI.CancelConversionButton.clicked += () => AnswerConversionRequest(false);

            _analyses = new AnalysisPanels(player);
            _visualizers = new VisualizerHost(player, _mainWindowUI.VisualizersContainer.Q("visualizers"));
            player.Visualizers = _visualizers;
            _panels = new ViewerDockPanels(_mainWindowUI, player, _analyses);
            _mainWindowUI.Dock.Initialize(_panels, ViewerDockPanels.DefaultLayout, LayoutPrefsKey);
            _playbackShortcuts = CreatePlaybackShortcuts();
            _menu = new MainMenu(_mainWindowUI, player, _playbackShortcuts);

            // Wherever the focus is, e.g. in a preview after clicking it: key events bubble up to the panel's root.
            _panelRoot = _mainWindowUI.ViewerPanel.panel.visualTree;
            _panelRoot.RegisterCallback<KeyDownEvent>(OnPlaybackKeyDown);
            PopupFieldMenus.Install(_panelRoot);

            _mainWindowUI.PlayPauseButton.toggled += OnTogglePlayPause;
            _mainWindowUI.TimeIndicator.timeChanged += evt => JumpToClamped(evt.newValue);
            _mainWindowUI.TimeScale.dragged += JumpToClamped;
            _mainWindowUI.TimeScale.clicked += JumpToClamped;
            _mainWindowUI.GoToStartButton.clicked += () => player.JumpToTime(0);
            _mainWindowUI.PreviousMarkerButton.clicked += () => JumpToMarker(PreviousMarkerTime());
            _mainWindowUI.NextMarkerButton.clicked += () => JumpToMarker(NextMarkerTime());
            _mainWindowUI.SpeedButton.clicked += ShowSpeedMenu;

            // Once the window is set up: the record session asks its questions over it.
            player.Open(this);
        }

        // Once the replay played this frame.
        private void LateUpdate() => _visualizers?.Update();

        private void Update()
        {
            if (_panels == null)
                return;

            var generating = player.IsAnalysisGenerating;

            // Shown after a second of waiting only: shorter waits would flash it.
            _bufferingSince = player.IsBuffering() ? _bufferingSince ?? Time.unscaledTime : null;
            var buffering = Time.unscaledTime - _bufferingSince >= BufferingIndicatorDelay;

            foreach (var preview in _panels.Previews)
                preview.Update(generating, buffering);
        }

        private void JumpToClamped(ulong time)
        {
            player.JumpToTime(Math.Clamp(time, 0, player.Record.Duration));
        }

        // Playback shortcuts, wherever the focus is: not while typing, flying a preview camera (its keys overlap) or
        // generating.
        private void OnPlaybackKeyDown(KeyDownEvent evt)
        {
            if (IsInTextField(evt.target) || _mainWindowUI.ViewerPanel.resolvedStyle.display == DisplayStyle.None ||
                player.IsAnalysisGenerating || Mouse.current?.rightButton.isPressed == true)
                return;

            Shortcut.Run(_playbackShortcuts, evt);
        }

        private Shortcut[] CreatePlaybackShortcuts()
        {
            static bool Plain(KeyDownEvent evt, KeyCode key) =>
                evt.keyCode == key && evt.modifiers == EventModifiers.None;

            // Lists and trees move their selection with the arrows.
            bool Arrow(KeyDownEvent evt, EventModifiers modifiers) =>
                evt.keyCode is KeyCode.LeftArrow or KeyCode.RightArrow && evt.modifiers == modifiers &&
                !IsInCollection(evt.target);

            void Step(KeyDownEvent evt)
            {
                var time = player.GetCurrentPlayTimeInNanoseconds();
                var step = evt.shiftKey ? LongTimeStep : ShortTimeStep;
                player.JumpToTime(evt.keyCode == KeyCode.RightArrow
                    ? Math.Min(time + step, player.Record.Duration)
                    : time - Math.Min(time, step));
            }

            return new[]
            {
                // The play button itself is pressed by Space when focused.
                new Shortcut("Space", "Play or pause",
                    evt => Plain(evt, KeyCode.Space) && evt.target != _mainWindowUI.PlayPauseButton, _ =>
                    {
                        OnTogglePlayPause(!player.IsPlaying());
                        _mainWindowUI.RefreshPlayPauseButton();
                    }),
                new Shortcut("Home", "Go to the start", evt => Plain(evt, KeyCode.Home), _ => player.JumpToTime(0)),
                new Shortcut("End", "Go to the end", evt => Plain(evt, KeyCode.End),
                    _ => player.JumpToTime(player.Record.Duration)),
                new Shortcut("← / →", "Step back or forward 0.1 s", evt => Arrow(evt, EventModifiers.None), Step),
                new Shortcut("Shift+← / →", "Step back or forward 1 s", evt => Arrow(evt, EventModifiers.Shift),
                    Step),
                new Shortcut("Page Up / Page Down", "Go to the previous or next marker",
                    evt => Plain(evt, KeyCode.PageUp) || Plain(evt, KeyCode.PageDown),
                    evt => JumpToMarker(evt.keyCode == KeyCode.PageUp ? PreviousMarkerTime() : NextMarkerTime())),
                // By the character typed, for keyboards where brackets need AltGr.
                new Shortcut("[ / ]", "Play slower or faster", evt => evt.character is '[' or ']',
                    evt => SetPlaySpeed(StepSpeed(player.GetPlaySpeed(), evt.character == ']' ? 1 : -1))),
                new Shortcut("Ctrl+G", "Go to a time", evt => evt.keyCode == KeyCode.G && evt.actionKey,
                    _ => _mainWindowUI.TimeIndicator.FocusAndSelectAll())
            };
        }

        private static bool IsInCollection(IEventHandler target)
        {
            for (var element = target as VisualElement; element != null; element = element.parent)
            {
                if (element is BaseVerticalCollectionView)
                    return true;
            }

            return false;
        }

        /// <summary>The next preset speed, slower (-1) or faster (1), from any speed.</summary>
        public static float StepSpeed(float speed, int direction)
        {
            return direction > 0
                ? SpeedPresets.Where(preset => preset > speed + 1e-4f).DefaultIfEmpty(SpeedPresets[^1]).First()
                : SpeedPresets.Where(preset => preset < speed - 1e-4f).DefaultIfEmpty(SpeedPresets[0]).Last();
        }

        private void SetPlaySpeed(float speed)
        {
            player.SetPlaySpeed(speed);
            _mainWindowUI.RefreshSpeed();
        }

        private void ShowSpeedMenu()
        {
            var menu = new PopupMenu();

            foreach (var preset in SpeedPresets)
            {
                menu.AddItem(preset.ToString("0.##", CultureInfo.InvariantCulture) + "×",
                    Mathf.Approximately(preset, player.GetPlaySpeed()), () => SetPlaySpeed(preset));
            }

            // Next to the speeds, which the audio depends on: it is only heard at 1x.
            if (player.GetPlayerModule<AudioPlayerModule>() is { } audio)
            {
                menu.AddSeparator();
                var hearFrom = menu.AddSubmenu("Hear from");
                hearFrom.AddItem("Recorded listener", audio.hearFrom == HearFrom.RecordedListener,
                    () => audio.hearFrom = HearFrom.RecordedListener);
                hearFrom.AddItem("Viewport camera", audio.hearFrom == HearFrom.ViewportCamera,
                    () => audio.hearFrom = HearFrom.ViewportCamera);
            }

            menu.DropDown(_mainWindowUI.SpeedButton);
        }

        private ulong? PreviousMarkerTime()
        {
            return player.Record.MarkerSamples.TimeBefore(player.GetCurrentPlayTimeInNanoseconds());
        }

        private ulong? NextMarkerTime()
        {
            return player.Record.MarkerSamples.TimeAfter(player.GetCurrentPlayTimeInNanoseconds());
        }

        private void JumpToMarker(ulong? time)
        {
            if (time.HasValue)
                player.JumpToTime(time.Value);
        }

        private static bool IsInTextField(IEventHandler target)
        {
            for (var element = target as VisualElement; element != null; element = element.parent)
            {
                if (element.ClassListContains(TextField.ussClassName) ||
                    element.ClassListContains("unity-base-text-field"))
                    return true;
            }

            return false;
        }

        private void OnTogglePlayPause(bool state)
        {
            // At the end, playing again starts over.
            if (state && player.GetCurrentPlayTimeInNanoseconds() >= player.Record.Duration)
                player.JumpToTime(0);

            if (state && !player.IsPlaying())
                player.StartPlaying();
            else if (!state && player.IsPlaying())
                player.PausePlaying();
        }

        private void ShowViewerPanel()
        {
            // Indexed in the background now, for the object pickers to be ready when first opened.
            RecordObjectCatalog.For(player.Record);

            _mainWindowUI.ViewerPanel.style.display = DisplayStyle.Flex;
            _mainWindowUI.LoadingPanel.style.display = DisplayStyle.None;
            _menu.CloseMenus();

            _mainWindowUI.RefreshTimelineScale();
            _mainWindowUI.RefreshDuration();
            _mainWindowUI.RefreshTimelineTimeIndicator();
            _mainWindowUI.RefreshTimelineCursor();
            _mainWindowUI.RefreshPlayPauseButton();
            _mainWindowUI.RefreshSpeed();

            _mainWindowUI.RefreshMarkers();
            _mainWindowUI.RefreshPhysiologicalTracks();

            // By default, show the first minute of the record in the timeline
            _mainWindowUI.Timeline.ShowTimePeriod(new TimeRange(0, 60));
            _mainWindowUI.Timeline.Focus();

            analysisModulesUI.SetActive(true);
            analysisModules.SetActive(true);
        }

        public void FixedUpdate()
        {
            var session = player.Session;

            // Checked before anything else: loading can also fail once the record is in, while OnFinishLoading runs.
            if (session.Error != null)
            {
                if (!_showedLoadingError)
                {
                    _showedLoadingError = true;
                    ShowLoadingError(session.Error);
                }

                return;
            }

            if (_loading)
            {
                if (!player.IsRecordLoaded)
                {
                    _mainWindowUI.ViewerPanel.style.display = DisplayStyle.None;
                    _mainWindowUI.LoadingPanel.style.display = DisplayStyle.Flex;

                    if (session.IsWaitingForRecord && !_showedNoRecord)
                    {
                        _showedNoRecord = true;
                        ShowLoadingMessage("no-record", "No record open.");
                    }

                    _progressBar ??= _mainWindowUI.LoadingPanel.Q<ProgressBar>("progress-bar");
                    (_progressBar.title, _progressBar.value) = session.Progress;
                }
                else
                {
                    ShowViewerPanel();
                    _loading = false;
                }
            }

            if (_loading)
                return;

            // An analysis module replays the record to generate its results: no playing meanwhile.
            _mainWindowUI.PlaybackControls.SetEnabled(!player.IsAnalysisGenerating);

            if (!_mainWindowUI.IsTimeIndicatorFocused())
            {
                _mainWindowUI.RefreshTimelineTimeIndicator();
            }

            _mainWindowUI.GoToStartButton.SetEnabled(player.GetCurrentPlayTimeInNanoseconds() > 0);
            _mainWindowUI.PreviousMarkerButton.SetEnabled(PreviousMarkerTime().HasValue);
            _mainWindowUI.NextMarkerButton.SetEnabled(NextMarkerTime().HasValue);
            _mainWindowUI.RefreshPlayPauseButton();

            _mainWindowUI.RefreshTimelineCursor();
            _mainWindowUI.RefreshDecodedRanges();

            _analyses.Refresh();
            _visualizers.Refresh();
        }
    }
}