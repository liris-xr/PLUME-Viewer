#if HDRP_ENABLED
using UnityEngine.Rendering.HighDefinition;
using HDClearColorMode = PLUME.Sample.Unity.HDRP.HDClearColorMode;
using HDCameraAntialiasingMode = PLUME.Sample.Unity.HDRP.HDCameraAntialiasingMode;
using HDSMAAQualityLevel = PLUME.Sample.Unity.HDRP.HDSMAAQualityLevel;
using HDTAAQualityLevel = PLUME.Sample.Unity.HDRP.HDTAAQualityLevel;
using DecalScaleModePayload = PLUME.Sample.Unity.HDRP.DecalScaleMode;
using FogBlendingModePayload = PLUME.Sample.Unity.HDRP.LocalVolumetricFogBlendingMode;
using FogMaskModePayload = PLUME.Sample.Unity.HDRP.LocalVolumetricFogMaskMode;
using FogFalloffModePayload = PLUME.Sample.Unity.HDRP.LocalVolumetricFogFalloffMode;
using ProbeModePayload = PLUME.Sample.Unity.HDRP.ProbeMode;
using InfluenceShapePayload = PLUME.Sample.Unity.HDRP.InfluenceShape;
using ProxyShapePayload = PLUME.Sample.Unity.HDRP.ProxyShape;

namespace PLUME.Viewer.Player.Module.Unity.HDRP
{
    public static class HDRPPayloadExtensions
    {
        public static HDAdditionalCameraData.ClearColorMode ToEngineType(this HDClearColorMode clearColorMode)
        {
            return clearColorMode switch
            {
                HDClearColorMode.Sky => HDAdditionalCameraData.ClearColorMode.Sky,
                HDClearColorMode.Color => HDAdditionalCameraData.ClearColorMode.Color,
                HDClearColorMode.None => HDAdditionalCameraData.ClearColorMode.None,
                _ => PayloadExtensions.UnspecifiedEnumValue<HDAdditionalCameraData.ClearColorMode>(clearColorMode)
            };
        }

        public static HDAdditionalCameraData.AntialiasingMode ToEngineType(
            this HDCameraAntialiasingMode antialiasingMode)
        {
            return antialiasingMode switch
            {
                HDCameraAntialiasingMode.None => HDAdditionalCameraData.AntialiasingMode.None,
                HDCameraAntialiasingMode.FastApproximate => HDAdditionalCameraData.AntialiasingMode
                    .FastApproximateAntialiasing,
                HDCameraAntialiasingMode.Temporal => HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing,
                HDCameraAntialiasingMode.SubpixelMorphological => HDAdditionalCameraData.AntialiasingMode
                    .SubpixelMorphologicalAntiAliasing,
                _ => PayloadExtensions.UnspecifiedEnumValue<HDAdditionalCameraData.AntialiasingMode>(antialiasingMode)
            };
        }

        public static HDAdditionalCameraData.SMAAQualityLevel ToEngineType(this HDSMAAQualityLevel smaaQualityLevel)
        {
            return smaaQualityLevel switch
            {
                HDSMAAQualityLevel.Low => HDAdditionalCameraData.SMAAQualityLevel.Low,
                HDSMAAQualityLevel.Medium => HDAdditionalCameraData.SMAAQualityLevel.Medium,
                HDSMAAQualityLevel.High => HDAdditionalCameraData.SMAAQualityLevel.High,
                _ => PayloadExtensions.UnspecifiedEnumValue<HDAdditionalCameraData.SMAAQualityLevel>(smaaQualityLevel)
            };
        }

        public static HDAdditionalCameraData.TAAQualityLevel ToEngineType(this HDTAAQualityLevel taaQualityLevel)
        {
            return taaQualityLevel switch
            {
                HDTAAQualityLevel.Low => HDAdditionalCameraData.TAAQualityLevel.Low,
                HDTAAQualityLevel.Medium => HDAdditionalCameraData.TAAQualityLevel.Medium,
                HDTAAQualityLevel.High => HDAdditionalCameraData.TAAQualityLevel.High,
                _ => PayloadExtensions.UnspecifiedEnumValue<HDAdditionalCameraData.TAAQualityLevel>(taaQualityLevel)
            };
        }

        public static DecalScaleMode ToEngineType(this DecalScaleModePayload scaleMode)
        {
            return scaleMode switch
            {
                DecalScaleModePayload.ScaleInvariant => DecalScaleMode.ScaleInvariant,
                DecalScaleModePayload.InheritFromHierarchy => DecalScaleMode.InheritFromHierarchy,
                _ => PayloadExtensions.UnspecifiedEnumValue<DecalScaleMode>(scaleMode)
            };
        }

        public static LocalVolumetricFogBlendingMode ToEngineType(this FogBlendingModePayload blendingMode)
        {
            return blendingMode switch
            {
                FogBlendingModePayload.Overwrite => LocalVolumetricFogBlendingMode.Overwrite,
                FogBlendingModePayload.Additive => LocalVolumetricFogBlendingMode.Additive,
                FogBlendingModePayload.Multiply => LocalVolumetricFogBlendingMode.Multiply,
                FogBlendingModePayload.Min => LocalVolumetricFogBlendingMode.Min,
                FogBlendingModePayload.Max => LocalVolumetricFogBlendingMode.Max,
                _ => PayloadExtensions.UnspecifiedEnumValue<LocalVolumetricFogBlendingMode>(blendingMode)
            };
        }

        public static LocalVolumetricFogMaskMode ToEngineType(this FogMaskModePayload maskMode)
        {
            return maskMode switch
            {
                FogMaskModePayload.Texture => LocalVolumetricFogMaskMode.Texture,
                FogMaskModePayload.Material => LocalVolumetricFogMaskMode.Material,
                _ => PayloadExtensions.UnspecifiedEnumValue<LocalVolumetricFogMaskMode>(maskMode)
            };
        }

        public static LocalVolumetricFogFalloffMode ToEngineType(this FogFalloffModePayload falloffMode)
        {
            return falloffMode switch
            {
                FogFalloffModePayload.Linear => LocalVolumetricFogFalloffMode.Linear,
                FogFalloffModePayload.Exponential => LocalVolumetricFogFalloffMode.Exponential,
                _ => PayloadExtensions.UnspecifiedEnumValue<LocalVolumetricFogFalloffMode>(falloffMode)
            };
        }

        public static ProbeSettings.Mode ToEngineType(this ProbeModePayload mode)
        {
            return mode switch
            {
                ProbeModePayload.Baked => ProbeSettings.Mode.Baked,
                ProbeModePayload.Realtime => ProbeSettings.Mode.Realtime,
                ProbeModePayload.Custom => ProbeSettings.Mode.Custom,
                _ => PayloadExtensions.UnspecifiedEnumValue<ProbeSettings.Mode>(mode)
            };
        }

        public static InfluenceShape ToEngineType(this InfluenceShapePayload shape)
        {
            return shape switch
            {
                InfluenceShapePayload.Box => InfluenceShape.Box,
                InfluenceShapePayload.Sphere => InfluenceShape.Sphere,
                _ => PayloadExtensions.UnspecifiedEnumValue<InfluenceShape>(shape)
            };
        }

        public static ProxyShape ToEngineType(this ProxyShapePayload shape)
        {
            return shape switch
            {
                ProxyShapePayload.Box => ProxyShape.Box,
                ProxyShapePayload.Sphere => ProxyShape.Sphere,
                ProxyShapePayload.Infinite => ProxyShape.Infinite,
                _ => PayloadExtensions.UnspecifiedEnumValue<ProxyShape>(shape)
            };
        }
    }
}
#endif
