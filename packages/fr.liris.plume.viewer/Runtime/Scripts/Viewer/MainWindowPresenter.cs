using System;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    // TODO: refactor by splitting into multiple classes
    [RequireComponent(typeof(MainWindowUI))]
    public class MainWindowPresenter : MonoBehaviour
    {
        public bool playOnFinishLoading;
        
        public Player.Player player;

        public GameObject analysisModulesUI;
        public GameObject analysisModules;

        private MainWindowUI _mainWindowUI;

        private bool _loading = true;
        private bool _showedLoadingError;
        private ViewerDockPanels _panels;

        // Saved per version of the default layout: a new panel kind must not be missing from an older save.
        private const string LayoutPrefsKey = "PLUME.Viewer.Layout.2";

        private void Awake()
        {
            _mainWindowUI = GetComponent<MainWindowUI>();
            player.OnFinishLoading += OnPlayerFinishLoading;
        }

        private void OnDestroy()
        {
            if (player == null)
                return;

            player.OnFinishLoading -= OnPlayerFinishLoading;
        }

        // The label is built here rather than declared in the UXML so that reporting a failure never depends on the
        // viewer panel having been set up.
        private void ShowLoadingError(string message)
        {
            _mainWindowUI.ViewerPanel.style.display = DisplayStyle.None;
            _mainWindowUI.LoadingPanel.style.display = DisplayStyle.Flex;

            var progressBar = _mainWindowUI.LoadingPanel.Q<ProgressBar>("progress-bar");

            if (progressBar != null)
                progressBar.style.display = DisplayStyle.None;

            var errorLabel = new Label { name = "loading-error", text = "Failed to load the record.\n\n" + message };
            errorLabel.style.whiteSpace = WhiteSpace.Normal;
            errorLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            _mainWindowUI.LoadingPanel.Add(errorLabel);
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

            _panels = new ViewerDockPanels(_mainWindowUI, player);
            _mainWindowUI.Dock.Initialize(_panels, ViewerDockPanels.DefaultLayout, LayoutPrefsKey);

            // Wherever the focus is, e.g. in a preview after clicking it: key events bubble up to the panel's root.
            _mainWindowUI.ViewerPanel.panel.visualTree.RegisterCallback<KeyDownEvent>(OnPlayPauseKeyDown);

            _mainWindowUI.PlayPauseButton.toggled += OnTogglePlayPause;
            _mainWindowUI.TimeIndicator.timeChanged += OnTimeIndicatorChanged;
            _mainWindowUI.TimeScale.dragged += OnTimeScaleDragged;
            _mainWindowUI.TimeScale.clicked += OnTimeScaleClicked;
            _mainWindowUI.GoToStartButton.clicked += OnClickStop;
            _mainWindowUI.GoToEndButton.clicked += () => player.JumpToTime(player.Record.Duration);
            _mainWindowUI.DecreaseSpeedButton.clicked += OnClickDecreaseSpeed;
            _mainWindowUI.IncreaseSpeedButton.clicked += OnClickIncreaseSpeed;
        }

        private void Update()
        {
            if (_panels == null)
                return;

            var generating = player.GetModuleGenerating() != null;

            foreach (var preview in _panels.Previews)
                preview.Update(generating);
        }

        private void OnTimeIndicatorChanged(ChangeEvent<ulong> evt)
        {
            player.JumpToTime(Math.Clamp(evt.newValue, 0, player.Record.Duration));
        }

        private void OnTimeScaleDragged(ulong time)
        {
            player.JumpToTime(Math.Clamp(time, 0, player.Record.Duration));
        }

        private void OnTimeScaleClicked(ulong time)
        {
            player.JumpToTime(Math.Clamp(time, 0, player.Record.Duration));
        }

        // Space plays or pauses, unless typed in a text field; Shift+Space maximizes a panel.
        private void OnPlayPauseKeyDown(KeyDownEvent evt)
        {
            // The play button itself is pressed by Space when focused.
            if (evt.keyCode != KeyCode.Space || evt.modifiers != EventModifiers.None || IsInTextField(evt.target) ||
                evt.target == _mainWindowUI.PlayPauseButton ||
                _mainWindowUI.ViewerPanel.resolvedStyle.display == DisplayStyle.None)
                return;

            player.TogglePlaying();
            _mainWindowUI.RefreshPlayPauseButton();
            evt.StopPropagation();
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

        private void OnClickDecreaseSpeed()
        {
            player.SetPlaySpeed(Mathf.Max(0.25f, player.GetPlaySpeed() - 0.25f));
            _mainWindowUI.RefreshSpeed();
        }

        private void OnClickIncreaseSpeed()
        {
            player.SetPlaySpeed(Mathf.Min(5, player.GetPlaySpeed() + 0.25f));
            _mainWindowUI.RefreshSpeed();
        }

        private void OnTogglePlayPause(bool state)
        {
            if (state && !player.IsPlaying())
                player.StartPlaying();
            else if (!state && player.IsPlaying())
                player.PausePlaying();
        }

        private void OnClickStop()
        {
            player.StopPlaying();
            _mainWindowUI.RefreshPlayPauseButton();
        }

        private void ShowViewerPanel()
        {
            // Indexed in the background now, for the object pickers to be ready when first opened.
            RecordObjectCatalog.For(player.Record);

            _mainWindowUI.ViewerPanel.style.display = DisplayStyle.Flex;
            _mainWindowUI.LoadingPanel.style.display = DisplayStyle.None;

            _mainWindowUI.RefreshTimelineScale();
            _mainWindowUI.RefreshTimelineTimeIndicator();
            _mainWindowUI.RefreshTimelineCursor();
            _mainWindowUI.RefreshPlayPauseButton();
            _mainWindowUI.RefreshSpeed();

            _mainWindowUI.RefreshMarkers();
            _mainWindowUI.RefreshPhysiologicalTracks();

            // By default, show 30s of the record in the timeline
            _mainWindowUI.Timeline.ShowTimePeriod(0, 60_000_000_000);
            _mainWindowUI.Timeline.Focus();

            analysisModulesUI.SetActive(true);
            analysisModules.SetActive(true);
        }

        public void FixedUpdate()
        {
            // Checked before anything else: loading can also fail once the record is in, while OnFinishLoading runs.
            if (player.LoadingError != null)
            {
                if (!_showedLoadingError)
                {
                    _showedLoadingError = true;
                    ShowLoadingError(player.LoadingError);
                }

                return;
            }

            if (_loading)
            {
                var isLoading = !player.IsRecordAssetBundleLoaded || !player.IsRecordLoaded;

                if (isLoading)
                {
                    _mainWindowUI.ViewerPanel.style.display = DisplayStyle.None;
                    _mainWindowUI.LoadingPanel.style.display = DisplayStyle.Flex;

                    if (!player.IsRecordAssetBundleLoaded)
                    {
                        _mainWindowUI.LoadingPanel.Q<ProgressBar>("progress-bar").value =
                            player.GetRecordAssetBundleLoadingProgress();
                        _mainWindowUI.LoadingPanel.Q<ProgressBar>("progress-bar").title = "Loading asset bundle...";
                    }
                    else if (!player.IsRecordLoaded)
                    {
                        _mainWindowUI.LoadingPanel.Q<ProgressBar>("progress-bar").value =
                            player.GetRecordLoadingProgress();
                        _mainWindowUI.LoadingPanel.Q<ProgressBar>("progress-bar").title =
                            $"Loading record... {player.GetRecordLoadingProgress():P}";
                    }
                }
                else
                {
                    ShowViewerPanel();
                    _loading = false;
                }
            }

            var isGenerating = player.GetModuleGenerating() != null;
            _mainWindowUI.PlayPauseButton.SetEnabled(!isGenerating);
            _mainWindowUI.GoToStartButton.SetEnabled(!isGenerating);
            _mainWindowUI.GoToEndButton.SetEnabled(!isGenerating);
            _mainWindowUI.DecreaseSpeedButton.SetEnabled(!isGenerating);
            _mainWindowUI.IncreaseSpeedButton.SetEnabled(!isGenerating);

            if (!_mainWindowUI.IsTimeIndicatorFocused())
            {
                _mainWindowUI.RefreshTimelineTimeIndicator();
            }

            if (player.IsPlaying() != _mainWindowUI.PlayPauseButton.GetState())
            {
                _mainWindowUI.RefreshPlayPauseButton();
            }

            _mainWindowUI.RefreshTimelineCursor();
        }
    }
}