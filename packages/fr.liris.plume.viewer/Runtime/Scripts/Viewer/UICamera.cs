using UnityEngine;
#if HDRP_ENABLED
using UnityEngine.Rendering.HighDefinition;
#endif
#if URP_ENABLED
using UnityEngine.Rendering.Universal;
#endif

namespace PLUME.Viewer
{
    /// <summary>
    /// The camera presenting the UI on the screen, which renders nothing else.
    /// </summary>
    /// <remarks>
    /// The scriptable render pipelines draw the screen's UI in the frame of a camera rendering to the screen, and the
    /// previews render into textures: this camera is that screen camera. Its image is entirely under the UI, so it
    /// renders no objects and, as far as each pipeline allows, none of its other work (lighting, reflection probes,
    /// shadows, volumes, post-processing): wasted time otherwise, and HDRP's probes would compete with the previews' for
    /// its reflection probe atlas, which flickers. A camera holds the data of every pipeline present and each reads its
    /// own, so all are set once, whichever pipeline renders now or later (e.g. URP for heatmaps).
    /// </remarks>
    [RequireComponent(typeof(Camera))]
    public class UICamera : MonoBehaviour
    {
        private void Awake()
        {
            var uiCamera = GetComponent<Camera>();
            uiCamera.cullingMask = 0;
            uiCamera.clearFlags = CameraClearFlags.SolidColor;

#if HDRP_ENABLED
            if (TryGetComponent<HDAdditionalCameraData>(out var hdCamera))
            {
                hdCamera.clearColorMode = HDAdditionalCameraData.ClearColorMode.Color;
                hdCamera.probeLayerMask = 0;
                hdCamera.volumeLayerMask = 0;

                hdCamera.customRenderingSettings = true;
                var overridden = hdCamera.renderingPathCustomFrameSettingsOverrideMask;
                var frameSettings = hdCamera.renderingPathCustomFrameSettings;
                foreach (FrameSettingsField field in System.Enum.GetValues(typeof(FrameSettingsField)))
                {
                    if (field == FrameSettingsField.None)
                        continue;

                    overridden.mask[(uint)field] = true;
                    frameSettings.SetEnabled(field, false);
                }

                hdCamera.renderingPathCustomFrameSettingsOverrideMask = overridden;
                hdCamera.renderingPathCustomFrameSettings = frameSettings;
            }
#endif

#if URP_ENABLED
            if (TryGetComponent<UniversalAdditionalCameraData>(out var urpCamera))
            {
                urpCamera.renderPostProcessing = false;
                urpCamera.renderShadows = false;
                urpCamera.requiresDepthOption = CameraOverrideOption.Off;
                urpCamera.requiresColorOption = CameraOverrideOption.Off;
                urpCamera.antialiasing = AntialiasingMode.None;
                urpCamera.volumeLayerMask = 0;
            }
#endif
        }
    }
}
