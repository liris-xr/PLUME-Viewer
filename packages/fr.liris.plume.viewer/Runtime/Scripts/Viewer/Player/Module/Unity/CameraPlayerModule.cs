using System.Collections.Generic;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using UnityEngine;

namespace PLUME.Viewer.Player.Module.Unity
{
    public class CameraPlayerModule : PlayerModule
    {
        // What tells the size of each camera's output in the recorded application (see RenderedSize). Not applied to
        // the replayed cameras, which render for the viewer: the preview reproduces it (see MainCamera).
        private readonly Dictionary<Camera, RecordedOutput> _recordedOutputs = new();

        // The size of the XR display's eye texture, zero without an XR display.
        private Vector2Int _eyeTextureSize;

        private class RecordedOutput
        {
            public Vector2Int PixelSize;
            public bool RendersToTexture;
            // Unity's default, for records without it.
            public CameraStereoTargetEyeMask Eyes = CameraStereoTargetEyeMask.Both;
            // What each eye of the XR display saw through the camera, null or empty while it rendered to none.
            public CameraEyeViews EyeViews;
        }

        // Whether each replayed camera was enabled in the recorded application, enabled for records without it. The
        // replayed cameras themselves never render: they only place the preview, and rendering them would draw the
        // scene once more, unseen, sharing HDRP's reflection and shadow atlases with the preview.
        private readonly Dictionary<Camera, bool> _recordedEnabled = new();

        /// <summary>The cameras this module replays: the replays of the analyses have modules of their own.</summary>
        public Dictionary<Camera, bool>.KeyCollection ReplayedCameras => _recordedEnabled.Keys;

        /// <summary>The size the camera rendered at in the recorded application (see <see cref="RenderedSize"/>).
        /// </summary>
        public bool TryGetRecordedPixelSize(Camera camera, out Vector2Int size)
        {
            size = _recordedOutputs.TryGetValue(camera, out var output)
                ? RenderedSize(output.PixelSize, output.RendersToTexture, output.Eyes, _eyeTextureSize)
                : default;
            return size.x > 0 && size.y > 0;
        }

        /// <summary>
        /// The size a recorded camera rendered at, from the most specific source the record has. A camera rendering to
        /// a texture: its pixel rect, which Unity measures in that texture. Else a camera rendering to the XR display
        /// (with a stereo target eye while an XR display runs, whose eye texture the XR settings record): the eye
        /// texture's size, its pixel rect being the desktop mirror's under a scriptable render pipeline. Else its pixel
        /// rect, in its window.
        /// </summary>
        /// <param name="eyeTextureSize">The XR display's eye texture size, zero without an XR display.</param>
        internal static Vector2Int RenderedSize(Vector2Int pixelSize, bool rendersToTexture,
            CameraStereoTargetEyeMask eyes, Vector2Int eyeTextureSize)
        {
            var rendersToXrDisplay = !rendersToTexture && eyes != CameraStereoTargetEyeMask.None &&
                                     eyeTextureSize.x > 0 && eyeTextureSize.y > 0;
            return rendersToXrDisplay ? eyeTextureSize : pixelSize;
        }

        /// <summary>
        /// What an eye of the XR display saw through the camera, for a camera rendering to it (with a stereo target
        /// eye) whose eyes' views were recorded.
        /// </summary>
        /// <param name="cameraToEye">From the camera's view space to the eye's: the eye's
        /// <see cref="Camera.worldToCameraMatrix"/> is this times the camera's.</param>
        /// <param name="projection">The eye's projection, as <see cref="Camera.projectionMatrix"/>, usually
        /// asymmetric.</param>
        public bool TryGetEyeView(Camera camera, Camera.StereoscopicEye eye, out Matrix4x4 cameraToEye,
            out Matrix4x4 projection)
        {
            (cameraToEye, projection) = (default, default);
            if (!_recordedOutputs.TryGetValue(camera, out var output) || output.EyeViews == null ||
                output.Eyes == CameraStereoTargetEyeMask.None)
                return false;

            var view = eye == Camera.StereoscopicEye.Left ? output.EyeViews.Left : output.EyeViews.Right;
            if (view?.CameraToEyeMatrix == null || view.ProjectionMatrix == null)
                return false;

            cameraToEye = view.CameraToEyeMatrix.ToEngineType();
            projection = view.ProjectionMatrix.ToEngineType();
            return true;
        }

        public bool WasEnabled(Camera camera) => _recordedEnabled.TryGetValue(camera, out var enabled) && enabled;

        /// <summary>Incremented when a replayed camera changes, e.g. for the preview to copy it again.</summary>
        public static int Changes { get; private set; }

        internal static void NotifyChanged() => Changes++;

        // The replayed cameras are destroyed with their scenes.
        public override void ResetReplay()
        {
            _recordedOutputs.Clear();
            _eyeTextureSize = default;
            _recordedEnabled.Clear();
        }

        private Camera GetOrCreateCamera(PlayerContext ctx, ComponentIdentifier id)
        {
            var cam = ctx.GetOrCreateComponentByIdentifier<Camera>(id);
            if (cam != null && _recordedEnabled.TryAdd(cam, true))
                cam.enabled = false;
            return cam;
        }

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case XRSettingsUpdate xrSettings:
                    _eyeTextureSize = new Vector2Int((int)xrSettings.EyeTextureWidth, (int)xrSettings.EyeTextureHeight);
                    break;
                case CameraCreate cameraCreate:
                    GetOrCreateCamera(ctx, cameraCreate.Component);
                    break;
                case CameraDestroy cameraDestroy:
                    ctx.TryDestroyComponentByIdentifier(cameraDestroy.Component);
                    break;
                case CameraUpdate cameraUpdate:
                    var cam = GetOrCreateCamera(ctx, cameraUpdate.Component);

                    if (cam == null)
                        break;

                    NotifyChanged();

                    if (cameraUpdate.HasEnabled)
                        _recordedEnabled[cam] = cameraUpdate.Enabled;

                    if (!_recordedOutputs.TryGetValue(cam, out var output))
                        _recordedOutputs[cam] = output = new RecordedOutput();

                    if (cameraUpdate.PixelRect != null)
                    {
                        var pixelRect = cameraUpdate.PixelRect.ToEngineType();
                        output.PixelSize = new Vector2Int(Mathf.RoundToInt(pixelRect.width),
                            Mathf.RoundToInt(pixelRect.height));
                    }

                    if (cameraUpdate.TargetTexture != null)
                        output.RendersToTexture = cameraUpdate.TargetTexture.Id != 0;

                    if (cameraUpdate.HasStereoTargetEye)
                        output.Eyes = cameraUpdate.StereoTargetEye;

                    // Recorded empty once the camera renders to no XR display.
                    if (cameraUpdate.EyeViews != null)
                        output.EyeViews = cameraUpdate.EyeViews;

                    if (cameraUpdate.HasNearClipPlane)
                        cam.nearClipPlane = cameraUpdate.NearClipPlane;

                    if (cameraUpdate.HasFarClipPlane)
                        cam.farClipPlane = cameraUpdate.FarClipPlane;

                    // Before the field of view: a physical camera derives it from its focal length and sensor.
                    if (cameraUpdate.HasUsePhysicalProperties)
                        cam.usePhysicalProperties = cameraUpdate.UsePhysicalProperties;

                    if (cameraUpdate.SensorSize != null)
                        cam.sensorSize = cameraUpdate.SensorSize.ToEngineType();

                    if (cameraUpdate.LensShift != null)
                        cam.lensShift = cameraUpdate.LensShift.ToEngineType();

                    if (cameraUpdate.HasGateFit)
                        cam.gateFit = cameraUpdate.GateFit.ToEngineType();

                    if (cameraUpdate.HasFocalLength)
                        cam.focalLength = cameraUpdate.FocalLength;

                    if (cameraUpdate.HasFieldOfView)
                        cam.fieldOfView = cameraUpdate.FieldOfView;

                    if (cameraUpdate.HasOrthographicSize)
                        cam.orthographicSize = cameraUpdate.OrthographicSize;

                    if (cameraUpdate.HasOrthographic)
                        cam.orthographic = cameraUpdate.Orthographic;
                    
                    if (cameraUpdate.HasCullingMask)
                        cam.cullingMask = cameraUpdate.CullingMask;

                    break;
            }
        }
    }
}