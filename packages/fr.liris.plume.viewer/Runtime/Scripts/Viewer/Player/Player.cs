using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PLUME.Viewer.Player
{
    [DisallowMultipleComponent]
    public class Player : MonoBehaviour
    {
        public static Player Instance { get; private set; }

        public TypeRegistryProvider typeRegistryProvider;

        public bool loop;

        private float _playSpeed = 1;

        public PlayerModule[] PlayerModules { get; private set; }

        // Copied for the replays of the analyses.
        public Transform playerModulesRoot;

        /// <summary>The record opened, while it loads and once ready: see <see cref="Open"/>.</summary>
        public RecordSession Session { get; private set; }

        public Record Record => Session?.Record;
        public bool IsRecordLoaded => Record != null;
        public RecordAssetBundle RecordAssetBundle => Session?.Assets;

        /// <summary>Path of the record replayed, its converted copy for an older one; null until it is opened.</summary>
        public string RecordPath => Session?.RecordPath;

        private Replay _mainReplay;
        private bool _isPlaying;

        // Requests in the same frame (e.g. dragging the timeline) are coalesced: only the latest one is applied.
        private ulong? _pendingSeekTime;

        // The frames to play or to seek to are not decoded yet: the replay waits for them.
        private bool _waitingForFrames;

        // The viewer's scene, loaded again by OpenRecord: this object is moved out of it.
        private string _scenePath;

        public event Action OnFinishLoading = delegate { };

        public FreeCamera freeCamera;
        public TopViewCamera topViewCamera;
        public MainCamera mainCamera;

        // The rig of the scene's cameras, and the clones of other previews.
        private PreviewCameraRig _primaryRig;
        private bool _primaryRigAcquired;
        private readonly List<PreviewCameraRig> _clonedRigs = new();

        /// <summary>Rig of the preview last used (hovered or focused), whose camera
        /// <see cref="GetCurrentPreviewCamera"/> is.</summary>
        public PreviewCameraRig ActivePreviewRig { get; private set; }

        /// <summary>The views the viewports can show, and the viewports open.</summary>
        public ViewportViews Views { get; } = new(BufferViewportView.All());

        /// <summary>The analysis layers the viewports show over their render, of the results of this session.
        /// </summary>
        public AnalysisLayers Layers => _layers ??= new AnalysisLayers(Views);

        private AnalysisLayers _layers;

        /// <summary>The objects hidden from the viewports, by the user or the visualizers.</summary>
        public HiddenObjects HiddenObjects { get; private set; }

        /// <summary>The visualizers, which the results' cards open visualizers of data with; null until the main
        /// window is set up.</summary>
        internal VisualizerHost Visualizers { get; set; }

        public Action<IHierarchyUpdateEvent> mainContextUpdatedHierarchy;

        /// <summary>Whether an analysis is generating a result: one at a time, the playback paused meanwhile.</summary>
        public bool IsAnalysisGenerating { get; internal set; }

        /// <summary>Where the results' views go in the layers as the user adds them, and the viewport showing them.
        /// </summary>
        public ResultPlacement ResultPlacement => _resultPlacement ??= new ResultPlacement(Layers, Views);

        private ResultPlacement _resultPlacement;

        [RuntimeInitializeOnLoadMethod]
        public static void OnInitialize()
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        }

        private void Awake()
        {
            if (Instance != null && !ReferenceEquals(Instance, this))
            {
                Debug.LogWarning("Player already exists. Removing new instance.");
                Destroy(gameObject);
                // Destroy is deferred to the end of the frame, so the rest of Awake must be skipped explicitly,
                // otherwise this instance also becomes the active one.
                return;
            }

            Instance = this;
            HiddenObjects = new HiddenObjects(GetMainPlayerContext);
            _scenePath = gameObject.scene.path;
            transform.parent = null;
            DontDestroyOnLoad(gameObject);
            AudioListener.pause = true;

            freeCamera.transform.position = new Vector3(-2.24f, 1.84f, 0.58f);
            freeCamera.transform.rotation = Quaternion.Euler(25f, -140f, 0f);
            topViewCamera.transform.position = new Vector3(0, 3.25f, -4);
            topViewCamera.GetCamera().orthographicSize = 7;
            _primaryRig = new PreviewCameraRig(freeCamera, topViewCamera, mainCamera, false);
            _primaryRig.SetCurrent(PreviewCameraType.Main);
            ActivePreviewRig = _primaryRig;

            // Its own: the player of the record opened before may not be destroyed yet.
            PlayerModules = playerModulesRoot.GetComponentsInChildren<PlayerModule>();
        }

        /// <summary>Opens the record asked for, see <see cref="RecordSession"/>, and replays it once ready.</summary>
        /// <param name="prompts">Asks the user for the files and whether to convert an older record.</param>
        public void Open(IRecordPrompts prompts)
        {
            Session = RecordSession.Open(prompts, typeRegistryProvider.GetTypeRegistry(),
                GetComponentInChildren<BuiltinAssets>(true), session =>
                {
                    // Once both are loaded: the replay resolves the record's ids to the bundle's assets.
                    _mainReplay = new Replay(session.Record, session.Assets, playerModulesRoot, true);
                    // Forwarded rather than subscribed directly: subscribing would copy the delegate as it stands at
                    // load time, so later subscribers would never be called and unsubscribing would not take effect.
                    _mainReplay.Context.updatedHierarchy += evt => mainContextUpdatedHierarchy?.Invoke(evt);
                    OnFinishLoading();
                });
        }

        /// <summary>
        /// Starts over to open another record, or none to close the one open: the player and its scene are loaded
        /// again, the player's destruction undoing whatever was loaded.
        /// </summary>
        /// <param name="path">The record to open, its bundle next to it or else asked for; null for none.</param>
        public void OpenRecord(string path)
        {
            RecordSession.OpenNext(path);
            // Destroyed at the end of the frame, after the new player's Awake: which must not find this one.
            Instance = null;
            Destroy(gameObject);
            SceneManager.LoadScene(_scenePath);
        }

        /// <summary>Cameras for a new preview: the scene's while no other preview uses them, clones otherwise.
        /// </summary>
        public PreviewCameraRig AcquirePreviewRig()
        {
            if (!_primaryRigAcquired)
            {
                _primaryRigAcquired = true;
                return _primaryRig;
            }

            T Clone<T>(T camera) where T : PreviewCamera
            {
                return Instantiate(camera.gameObject, camera.transform.parent).GetComponent<T>();
            }

            var rig = new PreviewCameraRig(Clone(freeCamera), Clone(topViewCamera), Clone(mainCamera), true);
            _clonedRigs.Add(rig);
            return rig;
        }

        /// <summary>Stops the cameras of a closed preview.</summary>
        public void ReleasePreviewRig(PreviewCameraRig rig)
        {
            if (rig == _primaryRig)
            {
                _primaryRigAcquired = false;
                rig.Disable();
            }
            else if (_clonedRigs.Remove(rig))
            {
                rig.Dispose();
            }

            if (ActivePreviewRig == rig)
                ActivePreviewRig = _primaryRig;
        }

        public void SetActivePreviewRig(PreviewCameraRig rig)
        {
            ActivePreviewRig = rig;
        }

        /// <summary>The camera of the active preview, or the recorded main camera when no preview is shown.</summary>
        public PreviewCamera GetCurrentPreviewCamera()
        {
            return ActivePreviewRig.Current != null ? ActivePreviewRig.Current : mainCamera;
        }

        private void Update()
        {
            ApplyPendingSeek();
        }

        // Before rendering: Unity also switches the active scene itself, e.g. when it unloads it.
        private void LateUpdate()
        {
            PlayerContext.GetActiveContext()?.ApplyRenderSettingsToActiveScene();
        }

        private void FixedUpdate()
        {
            ApplyPendingSeek();

            if (_isPlaying && _pendingSeekTime == null)
            {
                if (_mainReplay.Time >= Record.Duration && _mainReplay.IsTimePlayed)
                {
                    if (loop)
                        JumpToTime(0);
                    else
                        PausePlaying();
                }
                else
                {
                    var duration = (ulong)(Time.fixedDeltaTime * _playSpeed * 1_000_000_000);
                    var endTime = Math.Min(_mainReplay.Time + duration, Record.Duration);
                    _waitingForFrames = !_mainReplay.TryPlayUntil(endTime);
                }
            }

            // Muted at another speed than 1x rather than pitched: the clips are synced again once heard.
            AudioListener.pause = !_isPlaying || _waitingForFrames || !Mathf.Approximately(_playSpeed, 1);

            if (IsAnalysisGenerating && _isPlaying)
            {
                PausePlaying();
            }
        }

        public void OnDestroy()
        {
            if (ReferenceEquals(Instance, this))
                Instance = null;

            // Unassigned when this instance lost the singleton race and aborted its Awake.
            _primaryRig?.Dispose();
            HiddenObjects?.Dispose();

            foreach (var rig in _clonedRigs)
                rig.Dispose();

            // Forgotten with its scenes, e.g. when starting over to open another record: the next player's replay
            // would otherwise deactivate them, unloaded by then.
            _mainReplay?.Dispose();

            // Unassigned when this instance lost the singleton race, its window then opening no record.
            Session?.Dispose();
        }

        public bool TogglePlaying()
        {
            return _isPlaying ? PausePlaying() : StartPlaying();
        }

        public bool StartPlaying()
        {
            if (_isPlaying) return false;

            _isPlaying = true;
            AudioListener.pause = !Mathf.Approximately(_playSpeed, 1);

            return true;
        }

        public bool PausePlaying()
        {
            if (!_isPlaying) return false;

            _isPlaying = false;
            _waitingForFrames = false;
            AudioListener.pause = true;

            return true;
        }

        /// <summary>Moves the replay to <paramref name="time"/> before the next frame is played.</summary>
        public void JumpToTime(ulong time)
        {
            _pendingSeekTime = time;
        }

        private void ApplyPendingSeek()
        {
            // Kept until the record and its bundle are loaded.
            if (_pendingSeekTime is not { } time || _mainReplay == null)
                return;

            // Kept pending, the replay showing the current time, until the frames to play are decoded.
            _waitingForFrames = !_mainReplay.TrySeek(time);
            if (!_waitingForFrames)
                _pendingSeekTime = null;
        }

        public void SetPlaySpeed(float playSpeed)
        {
            _playSpeed = Mathf.Max(0, playSpeed);
        }

        public float GetPlaySpeed()
        {
            return _playSpeed;
        }

        public bool IsPlaying()
        {
            return _isPlaying;
        }

        /// <summary>Whether the replay waits for frames to be decoded, to play them or to seek to them.</summary>
        public bool IsBuffering()
        {
            return _waitingForFrames;
        }

        /// <summary>The replayed time, or the time the replay is about to jump to.</summary>
        public ulong GetCurrentPlayTimeInNanoseconds()
        {
            return _pendingSeekTime ?? _mainReplay?.Time ?? 0;
        }

        /// <summary>The time the replayed scene shows: the previous one until a jump is done.</summary>
        internal ulong GetReplayedTimeInNanoseconds()
        {
            return _mainReplay?.Time ?? 0;
        }

        public PlayerContext GetMainPlayerContext()
        {
            return _mainReplay?.Context;
        }

        /// <summary>The replayed main camera of the record, e.g. for its recorded size.</summary>
        public MainCamera GetMainCamera()
        {
            return mainCamera;
        }

        /// <summary>The main replay's module of type <typeparamref name="T"/>, or null.</summary>
        public T GetPlayerModule<T>() where T : PlayerModule
        {
            foreach (var playerModule in PlayerModules)
            {
                if (playerModule is T module)
                    return module;
            }

            return null;
        }
    }
}