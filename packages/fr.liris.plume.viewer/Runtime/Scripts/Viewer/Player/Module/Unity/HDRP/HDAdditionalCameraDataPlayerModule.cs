#if HDRP_ENABLED
using System;
using System.Collections.Generic;
using PLUME.Sample;
using PLUME.Sample.Unity.HDRP;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace PLUME.Viewer.Player.Module.Unity.HDRP
{
    public class HDAdditionalCameraDataPlayerModule : PlayerModule
    {
        // The cameras rendering with recorded frame settings, which already account for their custom rendering
        // settings: the recorded flag must not turn them off.
        private readonly HashSet<HDAdditionalCameraData> _withRecordedFrameSettings = new();

        public override void Reset()
        {
            _withRecordedFrameSettings.Clear();
        }

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case HDAdditionalCameraDataCreate camDataCreate:
                {
                    ctx.GetOrCreateComponentByIdentifier<HDAdditionalCameraData>(camDataCreate.Component);
                    break;
                }
                case HDAdditionalCameraDataDestroy camDataDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(camDataDestroy.Component);
                    break;
                }
                case HDAdditionalCameraDataUpdate camDataUpdate:
                {
                    var replayCamData =
                        ctx.GetOrCreateComponentByIdentifier<HDAdditionalCameraData>(camDataUpdate.Component);
                    if (replayCamData == null)
                        break;

                    CameraPlayerModule.NotifyChanged();

                    if (camDataUpdate.HasEnabled)
                        replayCamData.enabled = camDataUpdate.Enabled;

                    if (camDataUpdate.HasClearColorMode)
                    {
                        replayCamData.clearColorMode = camDataUpdate.ClearColorMode.ToEngineType();
                    }

                    if (camDataUpdate.BackgroundColorHdr != null)
                    {
                        replayCamData.backgroundColorHDR = camDataUpdate.BackgroundColorHdr.ToEngineType();
                    }

                    if (camDataUpdate.HasClearDepth)
                    {
                        replayCamData.clearDepth = camDataUpdate.ClearDepth;
                    }

                    if (camDataUpdate.HasVolumeLayerMask)
                    {
                        replayCamData.volumeLayerMask = camDataUpdate.VolumeLayerMask;
                    }

                    if (camDataUpdate.VolumeAnchorOverride != null)
                    {
                        replayCamData.volumeAnchorOverride =
                            ctx.GetOrCreateTransformByIdentifier(camDataUpdate.VolumeAnchorOverride);
                    }

                    if (camDataUpdate.HasAntialiasing)
                    {
                        replayCamData.antialiasing = camDataUpdate.Antialiasing.ToEngineType();
                    }

                    if (camDataUpdate.HasSmaaQuality)
                    {
                        replayCamData.SMAAQuality = camDataUpdate.SmaaQuality.ToEngineType();
                    }

                    if (camDataUpdate.HasTaaQuality)
                    {
                        replayCamData.TAAQuality = camDataUpdate.TaaQuality.ToEngineType();
                    }

                    if (camDataUpdate.HasDithering)
                    {
                        replayCamData.dithering = camDataUpdate.Dithering;
                    }

                    if (camDataUpdate.HasStopNans)
                    {
                        replayCamData.stopNaNs = camDataUpdate.StopNans;
                    }

                    if (camDataUpdate.HasCustomRenderingSettings &&
                        !_withRecordedFrameSettings.Contains(replayCamData))
                    {
                        replayCamData.customRenderingSettings = camDataUpdate.CustomRenderingSettings;
                    }

                    if (camDataUpdate.FrameSettings != null)
                    {
                        ApplyFrameSettings(replayCamData, camDataUpdate.FrameSettings);
                        _withRecordedFrameSettings.Add(replayCamData);
                    }

                    if (camDataUpdate.HasXrRendering)
                    {
                        replayCamData.xrRendering = camDataUpdate.XrRendering;
                    }

                    // FocusDistance / Iso / ShutterSpeed / Aperture are physical camera properties that live on
                    // UnityEngine.Camera itself (HDAdditionalLightData.physicalParameters is obsolete since
                    // HDRP migrated these to Camera, see HDAdditionalCameraData.cs), not on HDAdditionalCameraData.
                    // HDAdditionalCameraData is always co-located with a Camera on the same GameObject.
                    if (camDataUpdate.HasFocusDistance || camDataUpdate.HasIso ||
                        camDataUpdate.HasShutterSpeed || camDataUpdate.HasAperture)
                    {
                        var go = ctx.GetOrCreateGameObjectByIdentifier(ctx.Ids.GetGameObject(camDataUpdate.Component));
                        var cam = go.GetComponent<Camera>();
                        if (cam == null)
                        {
                            cam = go.AddComponent<Camera>();
                        }

                        if (camDataUpdate.HasFocusDistance)
                        {
                            cam.focusDistance = camDataUpdate.FocusDistance;
                        }

                        if (camDataUpdate.HasIso)
                        {
                            cam.iso = camDataUpdate.Iso;
                        }

                        if (camDataUpdate.HasShutterSpeed)
                        {
                            cam.shutterSpeed = camDataUpdate.ShutterSpeed;
                        }

                        if (camDataUpdate.HasAperture)
                        {
                            cam.aperture = camDataUpdate.Aperture;
                        }
                    }

                    break;
                }
            }
        }

        // Renders the camera with the frame settings it was recorded with, rather than the viewer's defaults: every
        // field the viewer's HDRP knows is overridden. Fields of other HDRP versions are skipped.
        private static void ApplyFrameSettings(HDAdditionalCameraData cameraData, HDFrameSettings recorded)
        {
            ref var frameSettings = ref cameraData.renderingPathCustomFrameSettings;
            var overrideMask = cameraData.renderingPathCustomFrameSettingsOverrideMask;

            foreach (FrameSettingsField field in Enum.GetValues(typeof(FrameSettingsField)))
            {
                var bit = (int)field;
                if (bit is < 0 or >= 128)
                    continue;

                var word = bit < 64 ? recorded.EnabledLow : recorded.EnabledHigh;
                frameSettings.SetEnabled(field, (word >> (bit % 64) & 1) != 0);
                overrideMask.mask[(uint)bit] = true;
            }

            cameraData.renderingPathCustomFrameSettingsOverrideMask = overrideMask;
            cameraData.customRenderingSettings = true;
        }
    }
}
#endif
