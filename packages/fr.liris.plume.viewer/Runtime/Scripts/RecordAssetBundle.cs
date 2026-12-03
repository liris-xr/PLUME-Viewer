using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;
using Object = UnityEngine.Object;

namespace PLUME
{
    /// <summary>
    /// Name-to-hash manifest for the diffusion profiles packed in the bundle, written by the recorder next to the
    /// bundle files. HDRP derives a profile's hash from its asset GUID in the editor and bakes it into materials;
    /// when a profile is loaded from a bundle in the editor, HDRP re-derives the hash from the (nonexistent)
    /// AssetDatabase path and zeroes it, breaking the material match. The viewer restores hashes from this manifest.
    /// </summary>
    [Serializable]
    public class DiffusionProfileHashManifest
    {
        public System.Collections.Generic.List<DiffusionProfileHashEntry> entries = new();
    }

    [Serializable]
    public class DiffusionProfileHashEntry
    {
        public string name;

        // Bundle path, missing from the manifests of older records.
        public string path;

        // 0 when unknown.
        public uint hash;
    }

    public class RecordAssetBundle
    {
        private readonly AssetBundle _assetBundle;
        private readonly DiffusionProfileHashManifest _diffusionProfileHashManifest;

        // Loading an asset searches the bundle every time, and a record references the same assets in many samples.
        // Unresolved assets are cached too.
        private readonly System.Collections.Generic.Dictionary<(string, Type), Object> _assetsByPath = new();

        // Loading a sub-asset loads every sub-asset of its file: without this cache, a model of N meshes is loaded N
        // times (minutes for a scene exported as a single FBX).
        private readonly System.Collections.Generic.Dictionary<(string, Type),
            System.Collections.Generic.Dictionary<string, Object>> _subAssetsByName = new();

        public RecordAssetBundle(AssetBundle assetBundle,
            DiffusionProfileHashManifest diffusionProfileHashManifest = null)
        {
            _assetBundle = assetBundle;
            _diffusionProfileHashManifest = diffusionProfileHashManifest;
        }

        /// <summary>
        /// Loads every <see cref="DiffusionProfileSettings"/> packed in the record's asset bundle. The recorder
        /// adds them explicitly (HDRP references them by GUID/hash, so the bundle dependency walk misses them), and
        /// the viewer must register them at runtime or subsurface materials fall back to the neutral profile and
        /// render red. Returns an empty array for non-HDRP records, whose bundles contain no diffusion profiles.
        /// When running in the editor, HDRP zeroes the hash of bundle-loaded profiles on load
        /// (no AssetDatabase path to derive it from), so the recorded hashes are restored from the bundle's
        /// manifest before returning; without them, materials cannot match the profiles and skin renders red.
        /// </summary>
        public DiffusionProfileSettings[] LoadAllDiffusionProfiles()
        {
            if (_assetBundle == null)
                return Array.Empty<DiffusionProfileSettings>();

            // Loading every asset of a type deserializes every scripted asset of the bundle, logging a warning for
            // each one whose script the viewer lacks (e.g. timelines): the profiles are loaded by path when known.
            var entries = _diffusionProfileHashManifest?.entries;
            var profiles = entries != null && entries.TrueForAll(entry => !string.IsNullOrEmpty(entry.path))
                ? entries.Select(entry => _assetBundle.LoadAsset<DiffusionProfileSettings>(entry.path))
                    .Where(profile => profile != null).ToArray()
                : _assetBundle.LoadAllAssets<DiffusionProfileSettings>();

            RestoreDiffusionProfileHashes(profiles);
            return profiles;
        }

        private void RestoreDiffusionProfileHashes(DiffusionProfileSettings[] profiles)
        {
            if (_diffusionProfileHashManifest == null || _diffusionProfileHashManifest.entries.Count == 0)
                return;

            var profileField = typeof(DiffusionProfileSettings).GetField("profile",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic);

            foreach (var settings in profiles)
            {
                var entry = _diffusionProfileHashManifest.entries.Find(e => e.name == settings.name);
                if (entry == null)
                {
                    Debug.LogWarning($"No diffusion profile hash manifest entry for '{settings.name}'; " +
                                     "subsurface materials using it will not match it.");
                    continue;
                }

                // Unknown when the bundle was built, as the recorder then warned.
                if (entry.hash == 0)
                    continue;

                var diffusionProfile = profileField?.GetValue(settings);
                var hashField = diffusionProfile?.GetType().GetField("hash",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic);
                if (hashField == null)
                {
                    Debug.LogWarning("Could not reflect DiffusionProfile.hash in Unity " + Application.unityVersion +
                                     "; no diffusion profile hash was restored, so subsurface materials (skin in " +
                                     "particular) will not match their profile and render red.");
                    return;
                }

                hashField.SetValue(diffusionProfile, entry.hash);
            }
        }

        /// <param name="address">
        /// The asset's address in the bundle, if known: it loads just that asset, even among sub-assets of its file
        /// sharing its type and name. The bundle path is the fallback, e.g. for bundles built before addresses.
        /// </param>
        public T GetOrDefaultAsset<T>(string assetBundlePath, string address = null) where T : Object
        {
            // Null whenever the record has no asset, e.g. left the corresponding message field unset.
            if (string.IsNullOrEmpty(assetBundlePath))
                return null;

            var key = (address ?? assetBundlePath, typeof(T));
            if (!_assetsByPath.TryGetValue(key, out var asset))
            {
                // Built-in assets are not in the bundle.
                if (address != null && assetBundlePath.StartsWith("Custom:", StringComparison.Ordinal))
                    asset = _assetBundle.LoadAsset<T>(address);
                if (asset == null)
                    asset = LoadAsset<T>(assetBundlePath);
                _assetsByPath[key] = asset;
            }

            return asset as T;
        }

        private Object LoadAsset<T>(string assetBundlePath) where T : Object
        {
            var splitAssetIdentifier = assetBundlePath.Split(":", 4);

            if (splitAssetIdentifier.Length < 4)
            {
                Debug.LogWarning("Asset not loaded: its bundle path " +
                                 $"'{assetBundlePath}' has {splitAssetIdentifier.Length} of the 4 expected " +
                                 "'source:type:path:name' parts.");
                return null;
            }

            var assetSource = splitAssetIdentifier[0];
            var assetTypeName = splitAssetIdentifier[1];
            var assetPath = splitAssetIdentifier[2];
            var assetName = splitAssetIdentifier[3];

            var assetType = Type.GetType(assetTypeName) ?? typeof(T);

            return assetSource switch
            {
                "Custom" => LoadCustomAsset(assetType, assetPath, assetName),
                "Builtin" => LoadBuiltinAsset(assetType, assetPath, assetName),
                _ => null
            };
        }

        private Object LoadCustomAsset(Type assetType, string assetPath, string assetName)
        {
            if (!_subAssetsByName.TryGetValue((assetPath, assetType), out var subAssets))
            {
                subAssets = ByName(_assetBundle.LoadAssetWithSubAssets(assetPath, assetType));
                _subAssetsByName[(assetPath, assetType)] = subAssets;
            }

            return subAssets.TryGetValue(assetName, out var subAsset) ? subAsset : null;
        }

        // The first of the sub-assets sharing a name, as before.
        private static Dictionary<string, Object> ByName(Object[] assets)
        {
            var byName = new Dictionary<string, Object>();
            foreach (var asset in assets)
                byName.TryAdd(asset.name, asset);
            return byName;
        }

        /// <summary>
        /// Loads the files of assets in the background, so that replaying them does not load them on the main thread:
        /// e.g. tens of seconds for a scene exported as a single FBX of thousands of meshes.
        /// </summary>
        /// <param name="progress">Called with the fraction of the files loaded.</param>
        public async UniTask PreloadAsync(IEnumerable<string> assetBundlePaths, Action<float> progress,
            CancellationToken cancellationToken)
        {
            var files = new HashSet<(string, Type)>();
            foreach (var assetBundlePath in assetBundlePaths)
            {
                // Builtin assets are not in the bundle.
                var parts = assetBundlePath.Split(":", 4);
                if (parts.Length == 4 && parts[0] == "Custom" && Type.GetType(parts[1]) is { } type)
                    files.Add((parts[2], type));
            }

            files.ExceptWith(_subAssetsByName.Keys);

            var loaded = 0;
            foreach (var file in files)
            {
                var request = _assetBundle.LoadAssetWithSubAssetsAsync(file.Item1, file.Item2);
                await request.WithCancellation(cancellationToken);
                _subAssetsByName.TryAdd(file, ByName(request.allAssets));
                progress(++loaded / (float)files.Count);
            }

            progress(1);
        }

        private static Object LoadBuiltinAsset(Type assetType, string assetPath, string assetName)
        {
            // Instance first: this runs once per builtin asset referenced by the record, and a scene-wide search per
            // asset is what the singleton exists to avoid. The search remains as a fallback in case no Awake ran yet.
            var builtinAssets = BuiltinAssets.Instance;

            if (builtinAssets == null)
                builtinAssets = Object.FindAnyObjectByType<BuiltinAssets>();

            if (builtinAssets == null)
            {
                Debug.LogWarning($"Cannot load the builtin asset '{assetName}' ({assetType.Name}) from '{assetPath}': " +
                                 "no BuiltinAssets component exists in the loaded scenes.");
                return null;
            }

            // TODO: embed resources in the asset bundle

            if (assetType == typeof(Material))
            {
                return assetName switch
                {
                    "Default-Skybox" => builtinAssets.defaultSkybox,
                    "Default-Material" => builtinAssets.defaultMaterial,
                    "Default-Diffuse" => builtinAssets.defaultDiffuse,
                    "Default-Terrain-Standard" => builtinAssets.defaultTerrainStandard,
                    "Default-Line" => builtinAssets.defaultLine,
                    _ => null
                };
            }

            if (assetType == typeof(Mesh))
            {
                return assetName switch
                {
                    "Cube" => builtinAssets.cube,
                    "Sphere" => builtinAssets.sphere,
                    "Plane" => builtinAssets.plane,
                    "Capsule" => builtinAssets.capsule,
                    "Cylinder" => builtinAssets.cylinder,
                    "Quad" => builtinAssets.quad,
                    _ => null
                };
            }

            if (assetType == typeof(Sprite))
            {
                return assetName switch
                {
                    "Background" => builtinAssets.background,
                    "Checkmark" => builtinAssets.checkmark,
                    "DropdownArrow" => builtinAssets.dropdownArrow,
                    "InputFieldBackground" => builtinAssets.inputFieldBackground,
                    "Knob" => builtinAssets.knob,
                    "UISprite" => builtinAssets.uiSprite,
                    "UIMask" => builtinAssets.uiMask,
                    _ => null
                };
            }

            if (assetType == typeof(Font))
            {
                return assetName switch
                {
                    "LegacyRuntime" => builtinAssets.legacyRuntime,
                    _ => null
                };
            }

            return null;
        }
    }
}