using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Player
{
    /// <summary>
    /// The recorded render pipeline assets as this viewer can render them. A build only keeps the resources of the
    /// render pipeline features its own assets use (e.g. HDRP's volumetric clouds): a recorded asset using a feature
    /// whose resources the build lacks renders without that feature, rather than failing to create its pipeline, which
    /// Unity then retries every frame, rendering nothing.
    /// </summary>
    public static class RecordRenderPipelines
    {
        private static readonly Dictionary<RenderPipelineAsset, RenderPipelineAsset> Renderables = new();

#if UNITY_6000_0_OR_NEWER
        private delegate void TurnOff(ref RenderPipelineSettings settings);

        // The features whose resources builds strip, as HDRP and its core do (IRenderPipelineGraphicsSettingsStripper):
        // their internal resources types, by assembly-qualified name.
        private static readonly (string Name, string Resources, Func<RenderPipelineSettings, bool> Uses, TurnOff TurnOff)[]
            StrippableFeatures =
            {
                ("volumetric clouds",
                    "UnityEngine.Rendering.HighDefinition.VolumetricCloudsRuntimeResources, Unity.RenderPipelines.HighDefinition.Runtime",
                    s => s.supportVolumetricClouds, (ref RenderPipelineSettings s) => s.supportVolumetricClouds = false),
                ("water",
                    "UnityEngine.Rendering.HighDefinition.WaterSystemRuntimeResources, Unity.RenderPipelines.HighDefinition.Runtime",
                    s => s.supportWater, (ref RenderPipelineSettings s) => s.supportWater = false),
                ("ray tracing",
                    "UnityEngine.Rendering.HighDefinition.HDRPRayTracingResources, Unity.RenderPipelines.HighDefinition.Runtime",
                    s => s.supportRayTracing, (ref RenderPipelineSettings s) => s.supportRayTracing = false),
                ("adaptive probe volumes",
                    "UnityEngine.Rendering.ProbeVolumeRuntimeResources, Unity.RenderPipelines.Core.Runtime",
                    s => s.lightProbeSystem == RenderPipelineSettings.LightProbeSystem.AdaptiveProbeVolumes,
                    (ref RenderPipelineSettings s) => s.lightProbeSystem = RenderPipelineSettings.LightProbeSystem.LegacyLightProbes)
            };
#endif

        /// <summary>The asset rendering the record: the recorded one, without the features this build lacks.</summary>
        public static RenderPipelineAsset Renderable(RenderPipelineAsset asset)
        {
            if (asset == null)
                return null;

            if (!Renderables.TryGetValue(asset, out var renderable))
                Renderables[asset] = renderable = WithoutMissingFeatures(asset);
            return renderable;
        }

        private static RenderPipelineAsset WithoutMissingFeatures(RenderPipelineAsset asset)
        {
#if UNITY_6000_0_OR_NEWER
            if (asset is not HDRenderPipelineAsset hdrp)
                return asset;

            var settings = hdrp.currentPlatformRenderPipelineSettings;
            var missing = new List<string>();
            foreach (var feature in StrippableFeatures)
            {
                if (!feature.Uses(settings) || HasResources(feature.Resources))
                    continue;

                feature.TurnOff(ref settings);
                missing.Add(feature.Name);
            }

            if (missing.Count == 0)
                return asset;

            Debug.LogWarning($"The record's render pipeline ({asset.name}) uses {string.Join(", ", missing)}, which " +
                             "this viewer build does not include: the record is rendered without.");
            var renderable = Object.Instantiate(hdrp);
            renderable.name = asset.name;
            renderable.currentPlatformRenderPipelineSettings = settings;
            return renderable;
#else
            // HDRP 14 builds keep every runtime resource and turn ray tracing off themselves when its resources are
            // missing; the shaders they strip for the features the viewer's HDRP asset lacks are kept by enabling those
            // features in it (volumetric clouds, water).
            return asset;
#endif
        }

#if UNITY_6000_0_OR_NEWER
        // Resources unknown to this render pipeline version are assumed available.
        private static bool HasResources(string typeName)
        {
            var type = Type.GetType(typeName);
            if (type == null)
                return true;

            var tryGet = typeof(GraphicsSettings).GetMethod(nameof(GraphicsSettings.TryGetRenderPipelineSettings))!
                .MakeGenericMethod(type);
            return (bool)tryGet.Invoke(null, new object[] { null });
        }
#endif
    }
}
