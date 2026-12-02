#if HDRP_16_OR_NEWER
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace PLUME.Viewer.Player.Module.Unity.HDRP
{
    /// <summary>
    /// Makes the reflection probe atlas of the replayed render pipeline hold every probe of the scene at once.
    /// </summary>
    /// <remarks>
    /// A recorded app sizes its atlas for what its own camera sees, but the viewer can show any part of the scene, from
    /// any number of cameras (previews, top view, free camera...), and HDRP only keeps the probes used by the cameras
    /// of the current and previous frame. When the atlas is too small, the probes that get no slot sample another part
    /// of it, and the cameras evict each other's probes from frame to frame: reflections flicker. Fitting every probe
    /// holds for any viewpoint. The atlas is only ever enlarged, and only on render pipeline assets loaded from the
    /// record, never on the viewer's own.
    /// </remarks>
    internal static class ReflectionProbeAtlas
    {
        // Ordered by area. Non-square resolutions are width << 16 | height.
        private static readonly ReflectionProbeTextureCacheResolution[] Resolutions =
        {
            ReflectionProbeTextureCacheResolution.Resolution512x512,
            ReflectionProbeTextureCacheResolution.Resolution1024x512,
            ReflectionProbeTextureCacheResolution.Resolution1024x1024,
            ReflectionProbeTextureCacheResolution.Resolution2048x1024,
            ReflectionProbeTextureCacheResolution.Resolution2048x2048,
            ReflectionProbeTextureCacheResolution.Resolution4096x2048,
            ReflectionProbeTextureCacheResolution.Resolution4096x4096,
            ReflectionProbeTextureCacheResolution.Resolution8192x4096,
            ReflectionProbeTextureCacheResolution.Resolution8192x8192,
            ReflectionProbeTextureCacheResolution.Resolution16384x8192,
            ReflectionProbeTextureCacheResolution.Resolution16384x16384
        };

        /// <summary>Enlarges the atlas of the active pipeline if the given probes do not fit in it.</summary>
        public static void Fit(IEnumerable<HDProbe> probes)
        {
            if (GraphicsSettings.currentRenderPipeline is not HDRenderPipelineAsset asset || IsViewerAsset(asset))
                return;

            long area = 0;
            foreach (var probe in probes)
            {
                if (probe.isActiveAndEnabled && probe.type == ProbeSettings.ProbeType.ReflectionProbe &&
                    probe.texture != null)
                {
                    long size = SizeInAtlas(Mathf.Min(probe.texture.width, (int)probe.cubeResolution));
                    area += size * size;
                }
            }

            var settings = asset.currentPlatformRenderPipelineSettings;
            var current = settings.lightLoopSettings.reflectionProbeTexCacheSize;
            if (area <= Area(current))
                return;

            var fitting = Resolutions[^1];
            foreach (var resolution in Resolutions)
            {
                if (Area(resolution) >= area)
                {
                    fitting = resolution;
                    break;
                }
            }

            if (area > Area(fitting))
                Debug.LogWarning("The scene's reflection probes do not fit in the largest reflection probe atlas: " +
                                 "some may be missing or flicker.");

            settings.lightLoopSettings.reflectionProbeTexCacheSize = fitting;
            asset.currentPlatformRenderPipelineSettings = settings;
            RecreatePipeline(asset);
        }

        /// <summary>The side of a probe's square tile in the atlas, as HDRP computes it.</summary>
        /// <remarks>
        /// Mirrors ReflectionProbeTextureCache.GetReflectionProbeSizeInAtlas, which is internal: the octahedral map of
        /// a cube is 4 times its size below 512 px and 2 times above, with at least 32 px for the last mip's border.
        /// </remarks>
        public static int SizeInAtlas(int cubeSize)
        {
            cubeSize = Mathf.Max(cubeSize, 32);
            return cubeSize < 512 ? cubeSize * 4 : cubeSize * 2;
        }

        public static long Area(ReflectionProbeTextureCacheResolution resolution)
        {
            var value = (int)resolution;
            var width = value >> 16 == 0 ? value : value >> 16;
            return (long)width * (value & 0xFFFF);
        }

        // In the editor, the viewer's own assets are project assets, with a path: changes to them would be saved. The
        // record's are loaded from its bundle, in memory only, without a path.
        private static bool IsViewerAsset(Object asset)
        {
#if UNITY_EDITOR
            return !string.IsNullOrEmpty(UnityEditor.AssetDatabase.GetAssetPath(asset));
#else
            return false;
#endif
        }

        // HDRP sizes the atlas when it creates the pipeline.
        private static void RecreatePipeline(RenderPipelineAsset asset)
        {
            if (QualitySettings.renderPipeline == asset)
            {
                QualitySettings.renderPipeline = null;
                QualitySettings.renderPipeline = asset;
            }
            else
            {
                GraphicsSettings.defaultRenderPipeline = null;
                GraphicsSettings.defaultRenderPipeline = asset;
            }
        }
    }
}
#endif
