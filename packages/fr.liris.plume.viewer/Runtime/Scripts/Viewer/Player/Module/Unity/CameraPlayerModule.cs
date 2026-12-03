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
        public override void ResetReplay()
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