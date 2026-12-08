using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;
using Application = UnityEngine.Application;
using Cysharp.Threading.Tasks;

namespace PLUME.Viewer.Player
{
    // TODO: decouple the player from the record loading process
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

        private RecordLoader _recordLoader;
        public Record Record { get; private set; }
        public bool IsRecordLoaded => Record != null;

        private BundleLoader _bundleLoader;

        // Restored on destroy: in the editor, a render pipeline switched in play mode stays switched afterwards.
        private RenderPipelineAsset _viewerRenderPipeline;
        private bool _renderPipelineSwitched;
        public RecordAssetBundle RecordAssetBundle { get; private set; }
        public bool IsRecordAssetBundleLoaded => RecordAssetBundle != null;

        private float _assetsLoadingProgress;

        private PlayerContext _mainPlayerContext;
        private bool _isPlaying;

        // Everything up to this time is played, unless nothing is played yet: the next playback window then starts
        // at this time inclusive instead of exclusive, so that the samples at time 0 are played once.
        private ulong _currentTimeNanoseconds;
        private bool _nothingPlayed = true;

        // Requests in the same frame (e.g. dragging the timeline) are coalesced: only the latest one is applied.
        private ulong? _pendingSeekTime;

        // The frames to play or to seek to are not decoded yet: the replay waits for them.
        private bool _waitingForFrames;

        // Global volume that registers the record's bundled diffusion profiles with HDRP at runtime.
        private Volume _diffusionProfileVolume;

        /// <summary>Message of the failure that aborted loading, or null while loading is still viable.</summary>
        public string LoadingError { get; private set; }

        /// <summary>Path of the record replayed, its converted copy for an older one; null until it is opened.</summary>
        public string RecordPath { get; private set; }

        /// <summary>
        /// The record being opened, in the format before record-scoped ids, and the path of its converted copy, while
        /// the user is asked whether to convert it: see <see cref="AnswerConversionRequest"/>.
        /// </summary>
        public (string RecordPath, string ConvertedPath)? ConversionRequest { get; private set; }

        /// <summary>The progress of the record's conversion, null when it is not converted.</summary>
        public float? ConversionProgress { get; private set; }

        private UniTaskCompletionSource<bool> _conversionAnswer;

        /// <summary>
        /// The file the user is asked for, e.g. the record, while no command line argument names it: see
        /// <see cref="AnswerFileRequest"/>.
        /// </summary>
        public (string Title, string Extension, string Folder)? FileRequest { get; private set; }

        private UniTaskCompletionSource<string> _fileAnswer;

        /// <summary>Whether the user cancelled picking a record or closed it, the viewer then waiting for
        /// <see cref="OpenRecord"/>.
        /// </summary>
        public bool IsWaitingForRecord { get; private set; }

        // Set when starting over to open another record, or none: the one given on the command line is not opened
        // again.
        private static bool _startedOver;
        private static string _nextRecordPath;

        // The viewer's scene, loaded again by OpenRecord: this object is moved out of it.
        private string _scenePath;

        // Completed by the player that opened another record once destroyed and its bundle unloaded: every record's
        // bundle has the same internal files, which Unity loads once. The next player loads its bundle after.
        private static UniTask _previousBundleUnloaded = UniTask.CompletedTask;
        private UniTaskCompletionSource _bundleUnloaded;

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

        public Action<IHierarchyUpdateEvent> mainContextUpdatedHierarchy;

        private AnalysisModule _generatingModule;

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
                // otherwise this instance also prompts for a record and loads it.
                return;
            }

            Instance = this;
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

            Load().Forget();
        }

        // Called before OnFinishLoading is raised, rather than subscribed to it: its handlers may start the replay,
        // which must find the record's pipeline whatever the order they subscribed in.
        private void ApplyRecordGraphicsSettings()
        {
            var renderPipelineAssetPath =
                Record.Ids.GetAssetBundlePath(Record.graphicsSettings.DefaultRenderPipelineAsset);

            // A record without a default render pipeline asset was made with the built-in pipeline (or with a
            // pipeline assigned per quality level only, replayed by the quality settings). A scriptable pipeline
            // record whose asset is not in the bundle (e.g. only the quality level's asset was exported) keeps
            // the viewer's pipeline: switching to the built-in one would render all its materials magenta.
            if (string.IsNullOrEmpty(renderPipelineAssetPath))
            {
                _viewerRenderPipeline = GraphicsSettings.defaultRenderPipeline;
                _renderPipelineSwitched = true;
                GraphicsSettings.defaultRenderPipeline = null;
            }
            else if (RecordRenderPipelines.Renderable(RecordAssetBundle.GetOrDefaultAsset<RenderPipelineAsset>(
                         renderPipelineAssetPath)) is { } recordRenderPipeline &&
                     recordRenderPipeline != GraphicsSettings.defaultRenderPipeline)
            {
                // E.g. a URP project, whose quality levels usually have no asset of their own.
                _viewerRenderPipeline = GraphicsSettings.defaultRenderPipeline;
                _renderPipelineSwitched = true;
                GraphicsSettings.defaultRenderPipeline = recordRenderPipeline;
            }

            RegisterRecordDiffusionProfiles();
        }

        /// <summary>
        /// Failures are reported through <see cref="LoadingError"/> rather than thrown: an unhandled one would leave the
        /// loading panel waiting forever on a load that is never going to complete.
        /// </summary>
        private async UniTaskVoid Load()
        {
            // Loading keeps running on the player loop after this component is destroyed (stopping play mode while a
            // record loads, for instance), so every continuation below is bound to the component's lifetime.
            var lifetime = this.GetCancellationTokenOnDestroy();

            // Declared outside the try so the failure report can name the files being loaded, whichever step failed.
            var recordPath = "<not resolved>";
            var bundlePath = "<not resolved>";
            var stage = "resolving the record and bundle paths";

            try
            {
                var givenPath = _startedOver ? _nextRecordPath : GivenRecordPath();

                // Closed: no record until one is opened.
                if (_startedOver && givenPath == null)
                {
                    IsWaitingForRecord = true;
                    return;
                }

                // Cancelling the bundle asks for the record again.
                while (true)
                {
                    recordPath = givenPath ?? await AskForFileAsync("Open record", "plm", null, lifetime);
                    givenPath = null;

                    if (recordPath == null)
                    {
                        IsWaitingForRecord = true;
                        return;
                    }

                    bundlePath = await GetBundlePathAsync(recordPath, lifetime);

                    if (bundlePath != null)
                        break;
                }

                stage = "unloading the record opened before";
                await _previousBundleUnloaded.AttachExternalCancellation(lifetime);

                stage = "opening the record and bundle files";
                _bundleLoader = new BundleLoader(bundlePath, GetComponentInChildren<BuiltinAssets>(true));

                var assetBundleLoadTask = _bundleLoader.LoadAsync().ContinueWith(recordAssetBundle =>
                {
                    if (lifetime.IsCancellationRequested)
                        return;

                    RecordAssetBundle = recordAssetBundle;
                });

                stage = "converting the record to the current format";
                recordPath = await ConvertIfLegacyAsync(recordPath, lifetime);

                _recordLoader = new RecordLoader(recordPath, typeRegistryProvider.GetTypeRegistry());
                RecordPath = recordPath;

                // Set once its first frame's assets are loaded too: the record is replayed as soon as it is set.
                Record record = null;
                var recordLoadTask = _recordLoader.LoadAsync().ContinueWith(loaded => { record = loaded; });

                // Once the bundle is loaded: a bundle failing to load fails the loading as before.
                var assetsLoadTask = assetBundleLoadTask.ContinueWith(() => PreloadFirstFrameAssetsAsync(lifetime));

                stage = "reading the record and its asset bundle";
                await UniTask.WhenAll(recordLoadTask, assetsLoadTask).AttachExternalCancellation(lifetime);

                if (lifetime.IsCancellationRequested)
                    return;

                Record = record;

                // Once both are loaded: the context resolves the record's ids to the bundle's assets.
                _mainPlayerContext = PlayerContext.CreatePlayerContext(Record, RecordAssetBundle);
                // Forwarded rather than subscribed directly: subscribing would copy the delegate as it stands at
                // load time, so later subscribers would never be called and unsubscribing would not take effect.
                _mainPlayerContext.updatedHierarchy += evt => mainContextUpdatedHierarchy?.Invoke(evt);

                stage = "applying the record's graphics settings";
                ApplyRecordGraphicsSettings();
                OnFinishLoading();
            }
            catch (OperationCanceledException)
            {
                // The component was destroyed while loading.
            }
            catch (Exception e)
            {
                Debug.LogError($"Failed while {stage}.\n" +
                               $"Record: {recordPath}\n" +
                               $"Bundle: {bundlePath}\n" +
                               $"Unity: {Application.unityVersion}\n" +
                               $"{e.GetType().Name}: {e.Message}\n{e}");
                LoadingError = $"{e.Message}\n\nFailed while {stage}.\nRecord: {recordPath}\nBundle: {bundlePath}";
            }
        }

        /// <summary>Answers <see cref="FileRequest"/> with the file picked, or null when cancelled.</summary>
        public void AnswerFileRequest(string path)
        {
            _fileAnswer?.TrySetResult(path);
        }

        /// <summary>Converts the record or not, as asked by <see cref="ConversionRequest"/>.</summary>
        public void AnswerConversionRequest(bool convert)
        {
            _conversionAnswer?.TrySetResult(convert);
        }

        // A record in the format before record-scoped ids is replayed from a converted copy, made once if the user
        // accepts: the original record is left as it is.
        private async UniTask<string> ConvertIfLegacyAsync(string recordPath, CancellationToken lifetime)
        {
            var registry = typeRegistryProvider.GetTypeRegistry();
            var legacy = await UniTask.RunOnThreadPool(() => LegacyRecordConverter.IsLegacy(recordPath, registry),
                cancellationToken: lifetime);
            if (!legacy)
                return recordPath;

            var convertedPath = LegacyRecordConverter.ConvertedPath(recordPath);
            if (File.Exists(convertedPath))
                return convertedPath;

            _conversionAnswer = new UniTaskCompletionSource<bool>();
            ConversionRequest = (recordPath, convertedPath);
            var accepted = await _conversionAnswer.Task.AttachExternalCancellation(lifetime);
            ConversionRequest = null;

            if (!accepted)
                throw new InvalidDataException("The record is in a format older than this viewer's, and was not " +
                                               "converted.");

            ConversionProgress = 0;
            await UniTask.RunOnThreadPool(() => LegacyRecordConverter.Convert(recordPath, convertedPath, registry,
                progress => ConversionProgress = progress, lifetime), cancellationToken: lifetime);
            ConversionProgress = null;
            return convertedPath;
        }

        /// <summary>
        /// Registers the record's diffusion profiles with HDRP so subsurface-scattering materials (notably skin)
        /// scatter correctly instead of falling back to the neutral profile and rendering bright red. The recorder
        /// packs the profiles into the bundle explicitly (HDRP references them by GUID/hash, which the bundle
        /// dependency walk misses); here they are put on a dedicated global volume whose <c>DiffusionProfileList</c>
        /// HDRP accumulates into the active stack. No-op for URP records, whose bundles contain no profiles.
        /// </summary>
        private void RegisterRecordDiffusionProfiles()
        {
            var profiles = RecordAssetBundle.LoadAllDiffusionProfiles();

            if (profiles == null || profiles.Length == 0)
                return;

            // DIFFUSION_PROFILE_COUNT (16) minus the slot reserved for the neutral profile.
            const int maxProfiles = 15;
            if (profiles.Length > maxProfiles)
            {
                Debug.LogWarning($"Record has {profiles.Length} diffusion profiles but HDRP only registers " +
                                 $"{maxProfiles}. Some subsurface materials may render incorrectly.");
                var truncated = new DiffusionProfileSettings[maxProfiles];
                Array.Copy(profiles, truncated, maxProfiles);
                profiles = truncated;
            }

            var go = new GameObject("Record Diffusion Profiles");
            go.transform.parent = transform;

            _diffusionProfileVolume = go.AddComponent<Volume>();
            _diffusionProfileVolume.isGlobal = true;
            _diffusionProfileVolume.priority = float.MaxValue;

            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            var list = profile.Add<DiffusionProfileList>();
            list.diffusionProfiles.value = profiles;
            list.diffusionProfiles.overrideState = true;
            _diffusionProfileVolume.profile = profile;
        }

        /// <summary>The record named on the command line, or by PLUME_RECORD_PATH in development builds, if any.
        /// </summary>
        private static string GivenRecordPath()
        {
            var arguments = Environment.GetCommandLineArgs();

            if (arguments.Length > 0)
            {
                var lastArgument = arguments[^1];

                if (lastArgument.EndsWith(".plm") && File.Exists(lastArgument))
                {
                    return lastArgument;
                }
            }

            // Lets scripts and tests open a record without the file dialog, e.g. in the editor. Not in release builds,
            // which would otherwise open whatever record a parent process names.
            var environmentPath = Debug.isDebugBuild ? Environment.GetEnvironmentVariable("PLUME_RECORD_PATH") : null;

            if (!string.IsNullOrEmpty(environmentPath) && File.Exists(environmentPath))
            {
                Debug.Log($"Opening the record given by PLUME_RECORD_PATH: {environmentPath}");
                return environmentPath;
            }

            return null;
        }

        /// <summary>The bundle next to the record, else the one the user picks, or null when cancelled.</summary>
        private async UniTask<string> GetBundlePathAsync(string recordFilePath, CancellationToken lifetime)
        {
            var recordDirectory = Path.GetDirectoryName(recordFilePath) ??
                                  throw new DirectoryNotFoundException("The record file has no directory.");
            var path = Path.Combine(recordDirectory, "plume_bundle.zip");

            return File.Exists(path)
                ? path
                : await AskForFileAsync("Open asset bundle", "zip", recordDirectory, lifetime);
        }

        /// <summary>
        /// Starts over to open another record, or none to close the one open: the player and its scene are loaded
        /// again, the player's destruction undoing whatever was loaded.
        /// </summary>
        /// <param name="path">The record to open, its bundle next to it or else asked for; null for none.</param>
        public void OpenRecord(string path)
        {
            _startedOver = true;
            _nextRecordPath = path;
            _bundleUnloaded = new UniTaskCompletionSource();
            _previousBundleUnloaded = _bundleUnloaded.Task;
            // Destroyed at the end of the frame, after the new player's Awake: which must not find this one.
            Instance = null;
            Destroy(gameObject);
            SceneManager.LoadScene(_scenePath);
        }

        /// <summary>The file the user picks, or null when cancelled.</summary>
        private async UniTask<string> AskForFileAsync(string title, string extension, string folder,
            CancellationToken lifetime)
        {
            _fileAnswer = new UniTaskCompletionSource<string>();
            FileRequest = (title, extension, folder);

            try
            {
                return await _fileAnswer.Task.AttachExternalCancellation(lifetime);
            }
            finally
            {
                FileRequest = null;
            }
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

        private void FixedUpdate()
        {
            ApplyPendingSeek();

            if (_isPlaying && _pendingSeekTime == null)
            {
                if (_currentTimeNanoseconds >= Record.Duration && !_nothingPlayed)
                {
                    if (loop)
                        JumpToTime(0);
                    else
                        PausePlaying();
                }
                else
                {
                    var duration = (ulong)(Time.fixedDeltaTime * _playSpeed * 1_000_000_000);
                    var endTime = Math.Min(_currentTimeNanoseconds + duration, Record.Duration);
                    _waitingForFrames = !Record.AreFramesDecoded(NextFrameTime, endTime);
                    if (!_waitingForFrames)
                        PlayUntil(endTime);
                }
            }

            AudioListener.pause = !_isPlaying || _waitingForFrames;

            if (GetModuleGenerating() != null && _isPlaying)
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

            foreach (var rig in _clonedRigs)
                rig.Dispose();

            // Forgotten with its scenes, e.g. when starting over to open another record: the next player's context
            // would otherwise deactivate them, unloaded by then.
            if (_mainPlayerContext != null)
                PlayerContext.Destroy(_mainPlayerContext);

            Record?.Dispose();
            _recordLoader?.Dispose();
            UnloadBundleAsync().Forget();

            if (_renderPipelineSwitched)
                GraphicsSettings.defaultRenderPipeline = _viewerRenderPipeline;

            // The runtime volume profile is created via CreateInstance and is not destroyed with its GameObject.
            if (_diffusionProfileVolume != null && _diffusionProfileVolume.profile != null)
                Destroy(_diffusionProfileVolume.profile);
        }

        private async UniTaskVoid UnloadBundleAsync()
        {
            try
            {
                if (_bundleLoader != null)
                    await _bundleLoader.UnloadAsync();
            }
            finally
            {
                _bundleUnloaded?.TrySetResult();
            }
        }

        public bool TogglePlaying()
        {
            return _isPlaying ? PausePlaying() : StartPlaying();
        }

        public bool StartPlaying()
        {
            if (_isPlaying) return false;

            _isPlaying = true;
            AudioListener.pause = false;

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
            if (_pendingSeekTime is not { } time || _mainPlayerContext == null || Record == null)
                return;

            // Replayed from the last keyframe at or before the time, which creates every object again, when the time
            // is behind or past that keyframe: the frames in between are not played.
            var keyframeTime = Record.KeyframeTimeAtOrBefore(time);
            var replayFromKeyframe = time < _currentTimeNanoseconds || keyframeTime > _currentTimeNanoseconds;

            // Kept pending, the replay showing the current time, until the frames to play are decoded.
            _waitingForFrames = !Record.AreFramesDecoded(replayFromKeyframe ? keyframeTime : NextFrameTime, time);
            if (_waitingForFrames)
                return;

            _pendingSeekTime = null;
            if (replayFromKeyframe)
                ReplayFromKeyframe(keyframeTime);
            PlayUntil(time);
        }

        // Over the objects replayed so far: those the keyframe does not hold are destroyed once it is played.
        private void ReplayFromKeyframe(ulong keyframeTime)
        {
            foreach (var playerModule in PlayerModules) playerModule.ResetReplay();
            _mainPlayerContext.ReplayFromKeyframe();

            _currentTimeNanoseconds = keyframeTime;
            _nothingPlayed = true;
        }

        // The first time not played yet: the current time itself while nothing is played.
        private ulong NextFrameTime => _nothingPlayed ? _currentTimeNanoseconds : _currentTimeNanoseconds + 1;

        private void PlayUntil(ulong endTime)
        {
            if (endTime < _currentTimeNanoseconds || endTime == _currentTimeNanoseconds && !_nothingPlayed)
                return;

            var frames = Record.Frames.GetInTimeRange(NextFrameTime, endTime);
            var otherSamples = Record.OtherSamples.GetInTimeRange(NextFrameTime, endTime);

            _mainPlayerContext.Play(PlayerModules, frames, otherSamples);

            _currentTimeNanoseconds = endTime;
            _nothingPlayed = false;
        }

        /// <summary>
        /// Copies of the player modules for a replay of its own (e.g. an analysis): the modules keep state (created
        /// materials, simulations...) that must not be shared with the main replay. The copies are inactive, so they
        /// only play the samples they are given.
        /// </summary>
        public PlayerModule[] CreatePlayerModules()
        {
            var holder = new GameObject("Player modules copy");
            holder.SetActive(false);
            holder.transform.SetParent(transform, false);
            return Instantiate(playerModulesRoot.gameObject, holder.transform).GetComponentsInChildren<PlayerModule>(true);
        }

        public float GetRecordLoadingProgress()
        {
            // None before the record is opened, e.g. while it is converted.
            return _recordLoader?.Progress ?? 0;
        }

        public float GetRecordAssetBundleLoadingProgress()
        {
            return _bundleLoader?.GetLoadingProgress() ?? 0;
        }

        /// <summary>The fraction of the first frame's assets loaded, see <see cref="PreloadFirstFrameAssetsAsync"/>.
        /// </summary>
        public float GetAssetsLoadingProgress()
        {
            return _assetsLoadingProgress;
        }

        // The first frame's assets, loaded in the background while the rest of the record is decoded: replaying them
        // would load them on the main thread, freezing the viewer (e.g. tens of seconds for a scene exported as a
        // single FBX). The assets of later frames are still loaded when they are played.
        private async UniTask PreloadFirstFrameAssetsAsync(CancellationToken lifetime)
        {
            await UniTask.WaitUntil(() => _recordLoader.FirstFrameAssets != null ||
                                          _recordLoader.Status == RecordLoader.LoadingStatus.Done,
                cancellationToken: lifetime);

            await RecordAssetBundle.PreloadAsync(_recordLoader.FirstFrameAssets ?? Array.Empty<string>(),
                progress => _assetsLoadingProgress = progress, lifetime);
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
            return _pendingSeekTime ?? _currentTimeNanoseconds;
        }

        public PlayerContext GetMainPlayerContext()
        {
            return _mainPlayerContext;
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

        public void SetModuleGenerating(AnalysisModule module)
        {
            _generatingModule = module;
        }

        public AnalysisModule GetModuleGenerating()
        {
            return _generatingModule;
        }
    }
}