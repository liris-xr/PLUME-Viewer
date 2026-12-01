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

        // Preview aspect ratios offered after the recorded one, as width:height.
        private static readonly Vector2Int[] AspectPresets =
        {
            new(16, 9), new(16, 10), new(4, 3), new(21, 9), new(1, 1), new(9, 16)
        };

        // Height of the preview texture for landscape aspect ratios, width for portrait ones.
        private const int PreviewResolution = 1080;

        private Vector2Int _previewAspect;

        private void Awake()
        {
            _mainWindowUI = GetComponent<MainWindowUI>();
            player.OnFinishLoading += OnPlayerFinishLoading;
        }

        private void OnDestroy()
        {
            ViewerSelection.changed -= OnSelectionChanged;

            if (player == null)
                return;

            player.OnFinishLoading -= OnPlayerFinishLoading;
        }

        // Outlines the selected object in the preview, found by its GUID so that it stays outlined after a jump in
        // time, which replays it again.
        private void OnSelectionChanged(Guid gameObject)
        {
            if (gameObject == Guid.Empty)
                PreviewHighlight.Selection.Hide();
            else
                PreviewHighlight.Selection.Show(_mainWindowUI.PreviewRender,
                    () => ReplayObjects.IsAvailable ? ReplayObjects.FindGameObject(gameObject) : null);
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
            ViewerSelection.changed += OnSelectionChanged;
            
            _mainWindowUI.PreviewRenderAspectRatio.RegisterCallback<FocusInEvent>(OnPreviewRenderFocused);
            _mainWindowUI.PreviewRenderAspectRatio.RegisterCallback<FocusOutEvent>(OnPreviewRenderUnfocused);

            _mainWindowUI.PreviewRender.RegisterCallback<MouseEnterEvent>(OnPreviewRenderMouseEnter);
            _mainWindowUI.PreviewRender.RegisterCallback<MouseLeaveEvent>(OnPreviewRenderMouseLeave);

            _mainWindowUI.PreviewRenderAspectRatio.RegisterCallback<NavigationMoveEvent>(OnPreviewRenderNavigationMove);
            _mainWindowUI.PreviewRenderAspectRatio.RegisterCallback<KeyDownEvent>(OnPreviewRenderKeyDown);
            _mainWindowUI.PreviewRender.style.backgroundImage =
                Background.FromRenderTexture(player.PreviewRenderTexture);

            _mainWindowUI.Timeline.RegisterCallback<KeyDownEvent>(OnPlayPauseKeyDown);
            _mainWindowUI.PlayPauseButton.RegisterCallback<KeyDownEvent>(OnPlayPauseKeyDown);

            _mainWindowUI.PlayPauseButton.toggled += OnTogglePlayPause;
            _mainWindowUI.TimeIndicator.timeChanged += OnTimeIndicatorChanged;
            _mainWindowUI.TimeScale.dragged += OnTimeScaleDragged;
            _mainWindowUI.TimeScale.clicked += OnTimeScaleClicked;
            _mainWindowUI.StopButton.clicked += OnClickStop;
            _mainWindowUI.DecreaseSpeedButton.clicked += OnClickDecreaseSpeed;
            _mainWindowUI.IncreaseSpeedButton.clicked += OnClickIncreaseSpeed;
            _mainWindowUI.ToggleMaximizePreviewButton.toggled += OnClickToggleMaximizePreview;

            _mainWindowUI.CameraEnumField.SetValueWithoutNotify(player.GetCurrentPreviewCamera().GetCameraType());
            _mainWindowUI.CameraEnumField.RegisterValueChangedCallback(OnCameraSelectionChanged);

            RefreshResetViewButton();
            _mainWindowUI.ResetViewButton.clicked += OnClickResetView;

            var aspectChoices = new System.Collections.Generic.List<string> { "Recorded (unknown)" };
            foreach (var preset in AspectPresets)
                aspectChoices.Add($"{preset.x}:{preset.y}");
            _mainWindowUI.AspectDropdown.choices = aspectChoices;
            _mainWindowUI.AspectDropdown.index = 0;
        }

        private void Update()
        {
            if (_mainWindowUI.AspectDropdown == null)
                return;

            // The recorded size is known once the main camera is replayed, and changes with the recorded window.
            var hasRecordedSize = player.GetMainCamera().TryGetRecordedPixelSize(out var recordedSize);
            var recordedLabel = hasRecordedSize
                ? $"Recorded ({recordedSize.x}×{recordedSize.y})"
                : "Recorded (unknown)";
            var choices = _mainWindowUI.AspectDropdown.choices;

            if (choices.Count > 0 && choices[0] != recordedLabel)
            {
                var index = _mainWindowUI.AspectDropdown.index;
                choices[0] = recordedLabel;
                _mainWindowUI.AspectDropdown.choices = choices;
                if (index == 0)
                    _mainWindowUI.AspectDropdown.SetValueWithoutNotify(recordedLabel);
            }

            var selected = _mainWindowUI.AspectDropdown.index;
            var aspect = selected > 0 && selected <= AspectPresets.Length
                ? AspectPresets[selected - 1]
                : hasRecordedSize ? recordedSize : AspectPresets[0];

            if (aspect == _previewAspect)
                return;

            _previewAspect = aspect;
            _mainWindowUI.PreviewRenderAspectRatio.SetAspectRatio(aspect.x, aspect.y);

            var ratio = aspect.x / (float)aspect.y;
            if (ratio >= 1)
                player.SetPreviewSize(Mathf.RoundToInt(PreviewResolution * ratio), PreviewResolution);
            else
                player.SetPreviewSize(PreviewResolution, Mathf.RoundToInt(PreviewResolution / ratio));
        }

        private void OnClickResetView()
        {
            var cam = player.GetCurrentPreviewCamera();

            if (cam != null)
            {
                cam.ResetView();
            }
        }

        private void RefreshResetViewButton()
        {
            _mainWindowUI.ResetViewButton.SetEnabled(player.GetCurrentPreviewCamera().GetCameraType() !=
                                                     PreviewCameraType.Main);
        }

        private void OnCameraSelectionChanged(ChangeEvent<Enum> evt)
        {
            var cameraType = (PreviewCameraType)evt.newValue;

            switch (cameraType)
            {
                case PreviewCameraType.Free:
                    player.SetCurrentPreviewCamera(player.GetFreeCamera());
                    break;
                case PreviewCameraType.TopView:
                    player.SetCurrentPreviewCamera(player.GetTopViewCamera());
                    break;
                case PreviewCameraType.Main:
                    player.SetCurrentPreviewCamera(player.GetMainCamera());
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }

            RefreshResetViewButton();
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

        private void OnPlayPauseKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Space)
            {
                player.TogglePlaying();
                _mainWindowUI.RefreshPlayPauseButton();
            }
        }

        private void OnPreviewRenderKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape)
            {
                _mainWindowUI.PreviewRenderAspectRatio.Blur();
                _mainWindowUI.Timeline.Focus();
            }
        }

        private void OnPreviewRenderNavigationMove(NavigationMoveEvent evt)
        {
            // Prevent navigation keys to change focus to another pane (WASD, arrows, joystick, ...)
#pragma warning disable CS0618 // PreventDefault kept for Unity 2022 compat; StopPropagation semantics differ
            evt.PreventDefault();
#pragma warning restore CS0618
        }

        private void OnPreviewRenderMouseEnter(MouseEnterEvent evt)
        {
            if (player.GetTopViewCamera() != null)
            {
                player.GetTopViewCamera().ZoomDisabled = false;
            }
        }

        private void OnPreviewRenderMouseLeave(MouseLeaveEvent evt)
        {
            if (player.GetTopViewCamera() != null)
            {
                player.GetTopViewCamera().ZoomDisabled = true;
            }
        }

        private void OnPreviewRenderFocused(FocusInEvent evt)
        {
            if (player.GetFreeCamera() != null)
            {
                player.GetFreeCamera().InputDisabled = false;
            }

            if (player.GetTopViewCamera() != null)
            {
                player.GetTopViewCamera().InputDisabled = false;
            }
        }

        private void OnPreviewRenderUnfocused(FocusOutEvent evt)
        {
            if (player.GetFreeCamera() != null)
            {
                player.GetFreeCamera().InputDisabled = true;
            }

            if (player.GetTopViewCamera() != null)
            {
                player.GetTopViewCamera().InputDisabled = true;
                player.GetTopViewCamera().ZoomDisabled = true;
            }
        }

        private void OnClickToggleMaximizePreview(bool state)
        {
            if (state)
                _mainWindowUI.CollapseSidePanels();
            else
                _mainWindowUI.InflateSidePanels();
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
            _mainWindowUI.StopButton.SetEnabled(!isGenerating);
            _mainWindowUI.DecreaseSpeedButton.SetEnabled(!isGenerating);
            _mainWindowUI.IncreaseSpeedButton.SetEnabled(!isGenerating);

            _mainWindowUI.PreviewRender.Q<Label>("generating-label").style.display =
                isGenerating ? DisplayStyle.Flex : DisplayStyle.None;

            _mainWindowUI.PreviewRender.Q<Label>("free-camera-instructions").style.display =
                player.GetCurrentPreviewCamera() is FreeCamera ? DisplayStyle.Flex : DisplayStyle.None;
            _mainWindowUI.PreviewRender.Q<Label>("top-view-camera-instructions").style.display =
                player.GetCurrentPreviewCamera() is TopViewCamera ? DisplayStyle.Flex : DisplayStyle.None;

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