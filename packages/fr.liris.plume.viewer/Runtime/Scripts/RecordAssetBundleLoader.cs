using System;
using System.IO;
using System.IO.Compression;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace PLUME.Viewer.Player
{
    public class BundleLoader : IDisposable
    {
        private readonly string _bundlePath;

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

        public async UniTask<RecordAssetBundle> LoadAsync()
        {
            var tempDirectory = _tempDirectory;
            Directory.CreateDirectory(tempDirectory);

            await UniTask.RunOnThreadPool(() => ZipFile.ExtractToDirectory(_bundlePath, tempDirectory));
            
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
            var assetBundle = _assetBundleCreateRequest.assetBundle;

            if (assetBundle == null)
            {
                _loadingStatus = LoadingStatus.NotLoading;
                throw new InvalidDataException(
                    $"Failed to load the asset bundle from {assetBundlePath}. The bundle is either corrupt, was " +
                    $"built with a different Unity version than this viewer ({Application.unityVersion}), or a " +
                    "bundle of the same name is still loaded.");
            }

            // Assets are loaded when the record uses them: the bundle also holds assets that the viewer cannot
            // load, whose scripts it lacks (e.g. timelines).
            _loadingStatus = LoadingStatus.Done;

            return new RecordAssetBundle(assetBundle, _builtinAssets, diffusionProfileHashManifest);
        }

        /// <summary>Unloads the bundles and deletes their extracted files.</summary>
        public void Dispose()
        {
            // Unloaded first: Windows does not delete files that are still open.
            foreach (var request in new[] { _assetBundleCreateRequest, _sceneBundleCreateRequest })
            {
                if (request is { isDone: true } && request.assetBundle != null)
                    request.assetBundle.Unload(true);
            }

            try
            {
                if (Directory.Exists(_tempDirectory))
                    Directory.Delete(_tempDirectory, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"Failed to delete the extracted bundle {_tempDirectory}: {e.Message}");
            }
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