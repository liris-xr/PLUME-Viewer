using System;
using System.Linq;
using System.Reflection;
using PLUME.Viewer.Analysis;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Player
{
    /// <summary>
    /// The global render state that replays change (render, lightmap and quality settings), shared by every player
    /// context: saved when another context becomes active (e.g. an analysis replay), restored when it is active again.
    /// </summary>
    internal class GlobalRenderState
    {
        private static readonly PropertyInfo[] RenderSettingsProperties = typeof(RenderSettings)
            .GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(property => property.CanRead && property.CanWrite &&
                               property.GetCustomAttribute<ObsoleteAttribute>() == null)
            .ToArray();

        private readonly object[] _renderSettings;
        private readonly LightmapData[] _lightmaps;
        private readonly LightmapsMode _lightmapsMode;
        private readonly LightProbes _lightProbes;
        private readonly int _qualityLevel;
        private readonly RenderPipelineAsset _qualityRenderPipeline;

        public GlobalRenderState()
        {
            _renderSettings = RenderSettingsProperties.Select(property => property.GetValue(null)).ToArray();
            _lightmaps = LightmapSettings.lightmaps;
            _lightmapsMode = LightmapSettings.lightmapsMode;
            _lightProbes = LightmapSettings.lightProbes;
            _qualityLevel = QualitySettings.GetQualityLevel();
            _qualityRenderPipeline = QualitySettings.renderPipeline;
        }

        public void Restore()
        {
            for (var i = 0; i < RenderSettingsProperties.Length; i++)
                RenderSettingsProperties[i].SetValue(null, _renderSettings[i]);

            LightmapSettings.lightmapsMode = _lightmapsMode;
            LightmapSettings.lightmaps = _lightmaps;
            if (LightmapSettings.lightProbes != _lightProbes)
            {
                LightmapSettings.lightProbes = _lightProbes;
                LightProbes.Tetrahedralize();
            }

            // Owned by the heatmap while it is active, as in QualitySettingsPlayerModule.
            if (HeatmapPipelineSwitcher.IsActive)
                return;

            if (QualitySettings.GetQualityLevel() != _qualityLevel)
                QualitySettings.SetQualityLevel(_qualityLevel, true);
            if (QualitySettings.renderPipeline != _qualityRenderPipeline)
                QualitySettings.renderPipeline = _qualityRenderPipeline;
        }
    }
}
