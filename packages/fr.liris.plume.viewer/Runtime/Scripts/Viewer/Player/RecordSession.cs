using System;
using System.IO;
using System.Threading;
using Cysharp.Threading.Tasks;
using Google.Protobuf.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Player
{
    /// <summary>
    /// What a <see cref="RecordSession"/> asks the user while opening a record: the loading panel's dialogs, or answers
    /// scripted by a test.
    /// </summary>
    public interface IRecordPrompts
    {
        /// <summary>The file the user picks, e.g. the record, or null when cancelled.</summary>
        /// <param name="extension">Extension of the files offered, e.g. "plm" for records.</param>
        /// <param name="folder">Folder shown first, or null for the last one a file was picked in.</param>
        UniTask<string> AskForFileAsync(string title, string extension, string folder, CancellationToken cancellation);

        /// <summary>Whether the user accepts converting the record, in the format before record-scoped ids, into a copy
        /// at <paramref name="convertedPath"/>.</summary>
        UniTask<bool> AskToConvertAsync(string convertedPath, CancellationToken cancellation);
    }

    /// <summary>
    /// A record opened with its asset bundle, from asking for the files to being ready to replay, and undone once
    /// disposed. Opening asks for the record and its bundle, loads the bundle while an older record is converted, then
    /// loads the record and its first frame's assets, and switches to the record's render pipeline and diffusion
    /// profiles. Undoing closes the record, restores the viewer's render pipeline and unloads the bundle, deleting its
    /// extracted files. One session at a time: every record's bundle has the same internal files, which Unity loads
    /// once, so a session loads its bundle once the session opened before is undone.
    /// </summary>
    public sealed class RecordSession : IDisposable
    {
        // The undo of the session opened last, which the next one waits for.
        private static UniTask _lastUndone = UniTask.CompletedTask;

        // Set when the viewer starts over to open another record, or none: the one given on the command line is not
        // opened again.
        private static bool _startedOver;
        private static string _nextRecordPath;

        private readonly IRecordPrompts _prompts;
        private readonly TypeRegistry _registry;
        private readonly BuiltinAssets _builtinAssets;

        // Loading keeps running on the player loop after the session is disposed (stopping play mode while a record
        // loads, for instance), so every continuation is bound to the session's lifetime.
        private readonly CancellationTokenSource _lifetime = new();

        private readonly UniTask _previousUndone;
        private readonly UniTaskCompletionSource _undone = new();

        private BundleLoader _bundleLoader;
        private RecordLoader _recordLoader;

        // Loaded, and disposed with the session even when the bundle fails to load.
        private Record _record;

        private float _assetsLoadingProgress;
        private float? _conversionProgress;

        // Restored on dispose: in the editor, a render pipeline switched in play mode stays switched afterwards.
        private RenderPipelineAsset _viewerRenderPipeline;
        private bool _renderPipelineSwitched;

        // Global volume that registers the record's bundled diffusion profiles with HDRP at runtime.
        private Volume _diffusionProfileVolume;

        /// <summary>The record, once it and its bundle are loaded; null until then.</summary>
        public Record Record { get; private set; }

        /// <summary>The record's asset bundle, set with <see cref="Record"/>.</summary>
        public RecordAssetBundle Assets { get; private set; }

        /// <summary>Path of the record replayed, its converted copy for an older one; null until it is opened.</summary>
        public string RecordPath { get; private set; }

        /// <summary>
        /// Message of the failure that aborted loading, naming the step that failed, or null while loading is still
        /// viable.
        /// </summary>
        public string Error { get; private set; }

        /// <summary>Whether no record is opened: the user cancelled picking one, or the viewer started over for none
        /// (see <see cref="OpenNext"/>).</summary>
        public bool IsWaitingForRecord { get; private set; }

        /// <summary>The step under way as the loading panel shows it, e.g. "Loading record... 45.00 %", and its
        /// progress, from 0 to 1.</summary>
        public (string Step, float Value) Progress
        {
            get
            {
                if (_conversionProgress is { } conversion)
                    return ($"Converting the record to the current format... {conversion:P}", conversion);

                var bundleProgress = _bundleLoader?.GetLoadingProgress() ?? 0;
                if (bundleProgress < 1)
                    return ("Loading asset bundle...", bundleProgress);

                // None before the record is opened, e.g. while it is converted. Its first frame's assets are loaded
                // meanwhile, and after if they take longer.
                var recordProgress = _recordLoader?.Progress ?? 0;
                return recordProgress < 1
                    ? ($"Loading record... {recordProgress:P}", recordProgress)
                    : ($"Loading assets... {_assetsLoadingProgress:P}", _assetsLoadingProgress);
            }
        }

        /// <summary>Completes once the session is undone, and every session opened before it.</summary>
        internal UniTask Undone => _undone.Task;

        private RecordSession(IRecordPrompts prompts, TypeRegistry registry, BuiltinAssets builtinAssets)
        {
            _prompts = prompts;
            _registry = registry;
            _builtinAssets = builtinAssets;
            _previousUndone = _lastUndone;
            _lastUndone = _undone.Task;
        }

        /// <summary>
        /// Opens the record asked for: the one given to <see cref="OpenNext"/> as the viewer started over, none
        /// included, else the one named on the command line, else the one the user picks.
        /// </summary>
        /// <param name="ready">Called once the session is ready: what it raises fails the session.</param>
        public static RecordSession Open(IRecordPrompts prompts, TypeRegistry registry, BuiltinAssets builtinAssets,
            Action<RecordSession> ready)
        {
            // Closed: no record until one is opened.
            if (_startedOver && _nextRecordPath == null)
                return new RecordSession(prompts, registry, builtinAssets) { IsWaitingForRecord = true };

            return Open(_startedOver ? _nextRecordPath : GivenRecordPath(), prompts, registry, builtinAssets, ready);
        }

        /// <param name="recordPath">The record to open, its bundle next to it or else asked for; null to ask for the
        /// record.</param>
        /// <param name="builtinAssets">Unity's built-in assets, which the record references but the bundle lacks.
        /// </param>
        /// <param name="ready">Called once the session is ready: what it raises fails the session.</param>
        internal static RecordSession Open(string recordPath, IRecordPrompts prompts, TypeRegistry registry,
            BuiltinAssets builtinAssets, Action<RecordSession> ready = null)
        {
            var session = new RecordSession(prompts, registry, builtinAssets);
            session.LoadAsync(recordPath, ready).Forget();
            return session;
        }

        /// <summary>Has the next session open <paramref name="path"/>, or none when null, as the viewer starts over.
        /// </summary>
        public static void OpenNext(string path)
        {
            _startedOver = true;
            _nextRecordPath = path;
        }

        /// <summary>
        /// Failures are reported through <see cref="Error"/> rather than thrown: an unhandled one would leave the
        /// loading panel waiting forever on a load that is never going to complete.
        /// </summary>
        private async UniTaskVoid LoadAsync(string givenPath, Action<RecordSession> ready)
        {
            var lifetime = _lifetime.Token;

            // Declared outside the try so the failure report can name the files being loaded, whichever step failed.
            var recordPath = "<not resolved>";
            var bundlePath = "<not resolved>";
            var stage = "resolving the record and bundle paths";

            try
            {
                // Cancelling the bundle asks for the record again.
                while (true)
                {
                    recordPath = givenPath ?? await _prompts.AskForFileAsync("Open record", "plm", null, lifetime);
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
                await _previousUndone.AttachExternalCancellation(lifetime);

                stage = "opening the record and bundle files";
                _bundleLoader = new BundleLoader(bundlePath, _builtinAssets);
                // Also awaited by the bundle's unloading, which observes its failure if the loading ends before.
                var bundleLoading = _bundleLoader.LoadAsync();

                stage = "converting the record to the current format";
                recordPath = await ConvertIfLegacyAsync(recordPath, lifetime);

                _recordLoader = new RecordLoader(recordPath, _registry);
                RecordPath = recordPath;

                var recordLoading = _recordLoader.LoadAsync().ContinueWith(record =>
                {
                    _record = record;

                    if (lifetime.IsCancellationRequested)
                        record.Dispose();
                });

                // Once the bundle is loaded: a bundle failing to load fails the loading as before.
                var assetsLoading = LoadAssetsAsync(bundleLoading, lifetime);

                stage = "reading the record and its asset bundle";
                var (_, assets) = await UniTask.WhenAll(recordLoading.AsAsyncUnitUniTask(), assetsLoading)
                    .AttachExternalCancellation(lifetime);

                if (lifetime.IsCancellationRequested)
                    return;

                // Before the session is ready, rather than by whoever it is handed to: the replay may start right away,
                // and must find the record's pipeline.
                stage = "applying the record's graphics settings";
                SwitchToRecordRenderPipeline(_record, assets);
                RegisterRecordDiffusionProfiles(assets);

                stage = "reading the gaze choices kept with the record";
                GazeChoices.Load(_record, recordPath);

                Record = _record;
                Assets = assets;

                stage = "starting the replay";
                ready?.Invoke(this);
            }
            catch (OperationCanceledException)
            {
                // The session was disposed while loading.
            }
            catch (Exception e)
            {
                Debug.LogError($"Failed while {stage}.\n" +
                               $"Record: {recordPath}\n" +
                               $"Bundle: {bundlePath}\n" +
                               $"Unity: {Application.unityVersion}\n" +
                               $"{e.GetType().Name}: {e.Message}\n{e}");
                Error = $"{e.Message}\n\nFailed while {stage}.\nRecord: {recordPath}\nBundle: {bundlePath}";
            }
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
                : await _prompts.AskForFileAsync("Open asset bundle", "zip", recordDirectory, lifetime);
        }

        // A record in the format before record-scoped ids is replayed from a converted copy, made once if the user
        // accepts: the original record is left as it is.
        private async UniTask<string> ConvertIfLegacyAsync(string recordPath, CancellationToken lifetime)
        {
            var legacy = await UniTask.RunOnThreadPool(() => LegacyRecordConverter.IsLegacy(recordPath, _registry),
                cancellationToken: lifetime);
            if (!legacy)
                return recordPath;

            var convertedPath = LegacyRecordConverter.ConvertedPath(recordPath);
            if (File.Exists(convertedPath))
                return convertedPath;

            if (!await _prompts.AskToConvertAsync(convertedPath, lifetime))
                throw new InvalidDataException("The record is in a format older than this viewer's, and was not " +
                                               "converted.");

            _conversionProgress = 0;
            await UniTask.RunOnThreadPool(() => LegacyRecordConverter.Convert(recordPath, convertedPath, _registry,
                progress => _conversionProgress = progress, lifetime), cancellationToken: lifetime);
            _conversionProgress = null;
            return convertedPath;
        }

        // The bundle, once its first frame's assets are loaded too: in the background while the rest of the record is
        // decoded, as replaying them would load them on the main thread, freezing the viewer (e.g. tens of seconds for
        // a scene exported as a single FBX). The assets of later frames are still loaded when they are played.
        private async UniTask<RecordAssetBundle> LoadAssetsAsync(UniTask<RecordAssetBundle> bundleLoading,
            CancellationToken lifetime)
        {
            var assets = await bundleLoading;

            await UniTask.WaitUntil(() => _recordLoader.FirstFrameAssets != null ||
                                          _recordLoader.Status == RecordLoader.LoadingStatus.Done,
                cancellationToken: lifetime);

            await assets.PreloadAsync(_recordLoader.FirstFrameAssets ?? Array.Empty<string>(),
                progress => _assetsLoadingProgress = progress, lifetime);
            return assets;
        }

        private void SwitchToRecordRenderPipeline(Record record, RecordAssetBundle assets)
        {
            var renderPipelineAssetPath =
                record.Ids.GetAssetBundlePath(record.graphicsSettings.DefaultRenderPipelineAsset);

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
            else if (RecordRenderPipelines.Renderable(assets.GetOrDefaultAsset<RenderPipelineAsset>(
                         renderPipelineAssetPath)) is { } recordRenderPipeline &&
                     recordRenderPipeline != GraphicsSettings.defaultRenderPipeline)
            {
                // E.g. a URP project, whose quality levels usually have no asset of their own.
                _viewerRenderPipeline = GraphicsSettings.defaultRenderPipeline;
                _renderPipelineSwitched = true;
                GraphicsSettings.defaultRenderPipeline = recordRenderPipeline;
            }
        }

        /// <summary>
        /// Registers the record's diffusion profiles with HDRP so subsurface-scattering materials (notably skin)
        /// scatter correctly instead of falling back to the neutral profile and rendering bright red. The recorder
        /// packs the profiles into the bundle explicitly (HDRP references them by GUID/hash, which the bundle
        /// dependency walk misses); here they are put on a dedicated global volume whose <c>DiffusionProfileList</c>
        /// HDRP accumulates into the active stack. No-op for URP records, whose bundles contain no profiles.
        /// </summary>
        private void RegisterRecordDiffusionProfiles(RecordAssetBundle assets)
        {
            // Not looked for in another pipeline's record: without the profiles' manifest (older records), that loads
            // every asset of the bundle, and Unity warns of each one whose script the viewer lacks (e.g. XRI's).
            var renderPipelineAssetPath =
                _record.Ids.GetAssetBundlePath(_record.graphicsSettings.DefaultRenderPipelineAsset);
            if (!string.IsNullOrEmpty(renderPipelineAssetPath) && assets.GetOrDefaultAsset<RenderPipelineAsset>(
                    renderPipelineAssetPath) is { } and not HDRenderPipelineAsset)
                return;

            var profiles = assets.LoadAllDiffusionProfiles();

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

            // Kept across scene loads like the player, until the session is undone.
            var go = new GameObject("Record Diffusion Profiles");
            Object.DontDestroyOnLoad(go);

            _diffusionProfileVolume = go.AddComponent<Volume>();
            _diffusionProfileVolume.isGlobal = true;
            _diffusionProfileVolume.priority = float.MaxValue;

            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            var list = profile.Add<DiffusionProfileList>();
            list.diffusionProfiles.value = profiles;
            list.diffusionProfiles.overrideState = true;
            _diffusionProfileVolume.profile = profile;
        }

        /// <summary>
        /// Undoes the session: stops loading, closes the record, restores the viewer's render pipeline and unloads the
        /// bundle, once loaded if it is still loading, deleting its extracted files. The next session loads its bundle
        /// once this completes.
        /// </summary>
        public void Dispose()
        {
            _lifetime.Cancel();

            _record?.Dispose();
            _recordLoader?.Dispose();
            UnloadBundleAsync().Forget();

            if (_renderPipelineSwitched)
                GraphicsSettings.defaultRenderPipeline = _viewerRenderPipeline;

            if (_diffusionProfileVolume != null)
            {
                // The runtime volume profile is created via CreateInstance and is not destroyed with its GameObject.
                if (_diffusionProfileVolume.profile != null)
                    Object.Destroy(_diffusionProfileVolume.profile);
                Object.Destroy(_diffusionProfileVolume.gameObject);
            }
        }

        private async UniTaskVoid UnloadBundleAsync()
        {
            try
            {
                // After the session before, e.g. still loading when this one, opened for no record, is disposed.
                await _previousUndone;

                if (_bundleLoader != null)
                    await _bundleLoader.UnloadAsync();
            }
            finally
            {
                _undone.TrySetResult();
            }
        }
    }
}
