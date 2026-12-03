using System.Collections.Generic;
using PLUME.Sample;
using PLUME.Sample.Unity;
using UnityEngine;

namespace PLUME.Viewer.Player.Module.Unity
{
    public class CameraPlayerModule : PlayerModule
    {
        // Size of each camera's output in the recorded application. Not applied to the replayed cameras, which render
        // for the viewer: the preview reproduces it (see MainCamera).
        private readonly Dictionary<Camera, Vector2Int> _recordedPixelSizes = new();

        // Whether each replayed camera was enabled in the recorded application, enabled for records without it. The
        // replayed cameras themselves never render: they only place the preview, and rendering them would draw the
        // scene once more, unseen, sharing HDRP's reflection and shadow atlases with the preview.
        private readonly Dictionary<Camera, bool> _recordedEnabled = new();

        /// <summary>The cameras this module replays: the replays of the analyses have modules of their own.</summary>
        public IReadOnlyCollection<Camera> ReplayedCameras => _recordedEnabled.Keys;

        public bool TryGetRecordedPixelSize(Camera camera, out Vector2Int size)
        {
            return _recordedPixelSizes.TryGetValue(camera, out size);
        }

        public bool WasEnabled(Camera camera) => _recordedEnabled.TryGetValue(camera, out var enabled) && enabled;

        /// <summary>Incremented when a replayed camera changes, e.g. for the preview to copy it again.</summary>
        public static int Changes { get; private set; }

        internal static void NotifyChanged() => Changes++;

        // The replayed cameras are destroyed with their scenes.
        public override void Reset()
        {
            _recordedPixelSizes.Clear();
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

                    if (cameraUpdate.PixelRect != null)
                    {
                        var pixelRect = cameraUpdate.PixelRect.ToEngineType();
                        _recordedPixelSizes[cam] = new Vector2Int(Mathf.RoundToInt(pixelRect.width),
                            Mathf.RoundToInt(pixelRect.height));
                    }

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

                    // if (cameraUpdate.HasRenderingPath)
                    //     cam.renderingPath = cameraUpdate.RenderingPath.ToEngineType();
                    //
                    // if (cameraUpdate.HasAllowHdr)
                    //     cam.allowHDR = cameraUpdate.AllowHdr;
                    //
                    // if (cameraUpdate.HasAllowMsaa)
                    //     cam.allowMSAA = cameraUpdate.AllowMsaa;
                    //
                    // if (cameraUpdate.HasAllowDynamicResolution)
                    //     cam.allowDynamicResolution = cameraUpdate.AllowDynamicResolution;
                    //
                    // if (cameraUpdate.HasForceIntoRenderTexture)
                    //     cam.forceIntoRenderTexture = cameraUpdate.ForceIntoRenderTexture;

                    if (cameraUpdate.HasOrthographicSize)
                        cam.orthographicSize = cameraUpdate.OrthographicSize;

                    if (cameraUpdate.HasOrthographic)
                        cam.orthographic = cameraUpdate.Orthographic;
                    
                    if (cameraUpdate.HasCullingMask)
                        cam.cullingMask = cameraUpdate.CullingMask;

                    // if (cameraUpdate.HasOpaqueSortMode)
                    //     cam.opaqueSortMode = cameraUpdate.OpaqueSortMode.ToEngineType();
                    //
                    // if (cameraUpdate.HasTransparencySortMode)
                    //     cam.transparencySortMode = cameraUpdate.TransparencySortMode.ToEngineType();
                    //
                    // if (cameraUpdate.TransparencySortAxis != null)
                    //     cam.transparencySortAxis = cameraUpdate.TransparencySortAxis.ToEngineType();
                    //
                    // if (cameraUpdate.HasDepth)
                    //     cam.depth = cameraUpdate.Depth;
                    //
                    // if (cameraUpdate.HasAspect)
                    //     cam.aspect = cameraUpdate.Aspect;
                    //
                    //
                    // if (cameraUpdate.HasEventMask)
                    //     cam.eventMask = cameraUpdate.EventMask;
                    //
                    // if (cameraUpdate.HasLayerCullSpherical)
                    //     cam.layerCullSpherical = cameraUpdate.LayerCullSpherical;

                    // if (cameraUpdate.HasCameraType)
                    //     cam.cameraType = (CameraType) cameraUpdate.CameraType;

                    // if (cameraUpdate.LayerCullDistances != null)
                    //     cam.layerCullDistances = cameraUpdate.LayerCullDistances.Distances.ToEngineType();
                    //
                    // if (cameraUpdate.HasUseOcclusionCulling)
                    //     cam.useOcclusionCulling = cameraUpdate.UseOcclusionCulling;
                    //
                    // if (cameraUpdate.CullingMatrix != null)
                    //     cam.cullingMatrix = cameraUpdate.CullingMatrix.ToEngineType();
                    //
                    // if (cameraUpdate.BackgroundColor != null)
                    //     cam.backgroundColor = cameraUpdate.BackgroundColor.ToEngineType();
                    //
                    // if (cameraUpdate.HasClearFlags)
                    //     cam.clearFlags = (CameraClearFlags) cameraUpdate.ClearFlags;
                    //
                    // if (cameraUpdate.HasDepthTextureMode)
                    //     cam.depthTextureMode = (DepthTextureMode) cameraUpdate.DepthTextureMode;
                    //
                    // if (cameraUpdate.HasClearStencilAfterLightingPass)
                    //     cam.clearStencilAfterLightingPass = cameraUpdate.ClearStencilAfterLightingPass;
                    //
                    // if (cameraUpdate.Rect != null)
                    //     cam.rect = cameraUpdate.Rect.ToEngineType();
                    //
                    // if (cameraUpdate.PixelRect != null)
                    //     cam.pixelRect = cameraUpdate.PixelRect.ToEngineType();
                    //
                    // if (cameraUpdate.HasTargetDisplay)
                    //     cam.targetDisplay = cameraUpdate.TargetDisplay;

                    // if (cameraUpdate.WorldToCameraMatrix != null)
                    //     cam.worldToCameraMatrix = cameraUpdate.WorldToCameraMatrix.ToEngineType();
                    //
                    // if (cameraUpdate.ProjectionMatrix != null)
                    //     cam.projectionMatrix = cameraUpdate.ProjectionMatrix.ToEngineType();
                    //
                    // if (cameraUpdate.NonJitteredProjectionMatrix != null)
                    //     cam.nonJitteredProjectionMatrix = cameraUpdate.NonJitteredProjectionMatrix.ToEngineType();
                    //
                    // if (cameraUpdate.HasUseJitteredProjectionMatrixForTransparentRendering)
                    //     cam.useJitteredProjectionMatrixForTransparentRendering =
                    //         cameraUpdate.UseJitteredProjectionMatrixForTransparentRendering;

                    // if (cameraUpdate.HasStereoSeparation)
                    //     cam.stereoSeparation = cameraUpdate.StereoSeparation;
                    //
                    // if (cameraUpdate.HasStereoConvergence)
                    //     cam.stereoConvergence = cameraUpdate.StereoConvergence;
                    //
                    // if (cameraUpdate.HasStereoTargetEye)
                    //     cam.stereoTargetEye = cameraUpdate.StereoTargetEye.ToEngineType();

                    break;
            }
        }
    }
}