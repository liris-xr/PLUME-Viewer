using System;
using System.IO;
using System.IO.Compression;
using Cysharp.Threading.Tasks;
using Unity.IO.LowLevel.Unsafe;
using UnityEngine;

namespace PLUME.Viewer.Player
{
    public class BundleLoader
    {
        private readonly string _bundlePath;

        private UniTask _loading = UniTask.CompletedTask;
        private UniTask? _unloading;

        // Unique per load: another viewer instance, or a previous load still unloading, may use its own.
        private readonly string _tempDirectory =
            Path.Combine(Path.GetTempPath(), "plume_bundle_" + Guid.NewGuid().ToString("N"));

        private AssetBundleCreateRequest _assetBundleCreateRequest;
        private AssetBundleCreateRequest _sceneBundleCreateRequest;

        private LoadingStatus _loadingStatus;

        private readonly BuiltinAssets _builtinAssets;

        /// <param name="builtinAssets">Unity's built-in assets, which the record references but the bundle lacks.
        /// </param>
        public BundleLoader(string bundlePath, BuiltinAssets builtinAssets)
        {
            _loadingStatus = LoadingStatus.NotLoading;
            _bundlePath = bundlePath;
            _builtinAssets = builtinAssets;

            if (!bundlePath.EndsWith(".zip"))
                throw new System.Exception("Bundle path should be a zip file");
        }

        /// <exception cref="OperationCanceledException">Unloaded while loading.</exception>
        public UniTask<RecordAssetBundle> LoadAsync()
        {
            var loading = LoadBundlesAsync().Preserve();
            _loading = loading.AsUniTask();
            return loading;
        }

        private async UniTask<RecordAssetBundle> LoadBundlesAsync()
        {
            var tempDirectory = _tempDirectory;
            Directory.CreateDirectory(tempDirectory);

            await UniTask.RunOnThreadPool(() => ZipFile.ExtractToDirectory(_bundlePath, tempDirectory));
            ThrowIfUnloaded();

            var assetBundlePath = Path.Combine(tempDirectory, "plume_assets");
            var sceneBundlePath = Path.Combine(tempDirectory, "plume_scenes");

            // Optional name->hash manifest for diffusion profiles (see RecordAssetBundle.DiffusionProfileHashes).
            // Absent in bundles built before the manifest was introduced.
            DiffusionProfileHashManifest diffusionProfileHashManifest = null;
            var manifestPath = Path.Combine(tempDirectory, "plume_diffusion_hashes.json");
            if (File.Exists(manifestPath))
                diffusionProfileHashManifest =
                    JsonUtility.FromJson<DiffusionProfileHashManifest>(File.ReadAllText(manifestPath));
            
            // Never reused from a previous load by name: two records' bundles share their names.
            if (!File.Exists(assetBundlePath))
                throw new FileNotFoundException(
                    $"The bundle archive {_bundlePath} does not contain an asset bundle.", assetBundlePath);

            _loadingStatus = LoadingStatus.Loading;
            _assetBundleCreateRequest = AssetBundle.LoadFromFileAsync(assetBundlePath);
            // The scene bundle is loaded so that its contents are registered with Unity, but the viewer builds
            // replay scenes itself and never reads assets back out of it.
            _sceneBundleCreateRequest = AssetBundle.LoadFromFileAsync(sceneBundlePath);
            await _assetBundleCreateRequest;
            await _sceneBundleCreateRequest;
            ThrowIfUnloaded();
            var assetBundle = _assetBundleCreateRequest.assetBundle;

            if (assetBundle == null)
            {
                _loadingStatus = LoadingStatus.NotLoading;
                throw new InvalidDataException(
                    $"Failed to load the asset bundle from {assetBundlePath}. The bundle is either corrupt or was " +
                    $"built with a different Unity version than this viewer ({Application.unityVersion}).");
            }

            // Assets are loaded when the record uses them: the bundle also holds assets that the viewer cannot
            // load, whose scripts it lacks (e.g. timelines).
            _loadingStatus = LoadingStatus.Done;

            return new RecordAssetBundle(assetBundle, _builtinAssets, diffusionProfileHashManifest);
        }

        /// <summary>
        /// Unloads the bundles, once loaded if they are still loading, and deletes their extracted files. Every
        /// record's bundle has the same internal files, which Unity loads once: another bundle loads once this
        /// completes.
        /// </summary>
        public UniTask UnloadAsync()
        {
            _unloading ??= ReleaseAsync().Preserve();
            return _unloading.Value;
        }

        private async UniTask ReleaseAsync()
        {
            try
            {
                await _loading;
            }
            catch (Exception)
            {
                // Reported by the caller of LoadAsync: whatever loaded before the failure is unloaded all the same.
            }

            // Unloaded first: Windows does not delete files that are still open.
            foreach (var request in new[] { _assetBundleCreateRequest, _sceneBundleCreateRequest })
            {
                if (request != null && request.assetBundle != null)
                    request.assetBundle.Unload(true);
            }

            try
            {
                if (!Directory.Exists(_tempDirectory))
                    return;

                // Unity keeps the files it read open for a while, e.g. those of assets still loading when unloaded.
                foreach (var file in Directory.GetFiles(_tempDirectory))
                    AsyncReadManager.CloseCachedFileAsync(file).Complete();
                Directory.Delete(_tempDirectory, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"Failed to delete the extracted bundle {_tempDirectory}: {e.Message}");
            }
        }

        private void ThrowIfUnloaded()
        {
            if (_unloading != null)
                throw new OperationCanceledException("The bundle was unloaded while loading.");
        }

        public float GetLoadingProgress()
        {
            return _loadingStatus switch
            {
                LoadingStatus.Done => 1,
                LoadingStatus.NotLoading => 0,
                _ => (_assetBundleCreateRequest.progress + _sceneBundleCreateRequest.progress) / 2
            };
        }

        public enum LoadingStatus
        {
            NotLoading,
            Loading,
            Done
        }
    }
}