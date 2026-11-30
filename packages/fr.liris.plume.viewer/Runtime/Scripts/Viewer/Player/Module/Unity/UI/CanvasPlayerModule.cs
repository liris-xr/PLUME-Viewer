using System.Collections.Generic;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.UI;
using UnityEngine;
using CanvasScaler = UnityEngine.UI.CanvasScaler;
#if HDRP_ENABLED
using PLUME.Viewer.Player.Module.Unity.HDRP;
#endif
using RenderMode = UnityEngine.RenderMode;

namespace PLUME.Viewer.Player.Module.Unity.UI
{
    /// <summary>
    /// Replays canvases. Screen space canvases were drawn over the recorded application's screen: they are drawn by
    /// the main preview camera instead, into the preview, rather than over the viewer's own interface.
    /// </summary>
    public class CanvasPlayerModule : PlayerModule
    {
        // Just beyond the preview camera's near plane, so that overlay canvases are drawn in front of the scene.
        private const float OverlayPlaneOffset = 0.01f;

        private readonly Dictionary<Canvas, RecordedCanvas> _recordedCanvases = new();
        private readonly List<Canvas> _destroyedCanvases = new();

        // Recorded layer of the overlay canvases moved to the layer drawn after post-processing.
        private readonly Dictionary<Canvas, int> _recordedLayers = new();

        // Layer drawn after the preview's post-processing in this frame, -1 when the pipeline has none.
        private int _afterPostProcessLayer = -1;

        // Layer that no object of the record uses, -1 when they all are, found once per record.
        private Record _unusedLayerRecord;
        private int _unusedLayer = -1;
#if HDRP_ENABLED
        private readonly HDRPOverlayUIPass _hdrpOverlayUIPass = new();
#endif

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case CanvasCreate canvasCreate:
                {
                    ctx.GetOrCreateComponentByIdentifier<Canvas>(canvasCreate.Component);
                    break;
                }
                case CanvasDestroy canvasDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(canvasDestroy.Component);
                    break;
                }
                case CanvasUpdate canvasUpdate:
                {
                    var c = ctx.GetOrCreateComponentByIdentifier<Canvas>(canvasUpdate.Component);

                    if (c == null)
                        break;

                    // A new canvas defaults to the overlay mode, as in Unity.
                    _recordedCanvases.TryGetValue(c, out var recorded);

                    if (canvasUpdate.HasEnabled)
                        c.enabled = canvasUpdate.Enabled;

                    if (canvasUpdate.HasRenderMode)
                        recorded.RenderMode = canvasUpdate.RenderMode.ToEngineType();

                    if (canvasUpdate.HasScaleFactor)
                        c.scaleFactor = canvasUpdate.ScaleFactor;

                    if (canvasUpdate.HasReferencePixelsPerUnit)
                        c.referencePixelsPerUnit = canvasUpdate.ReferencePixelsPerUnit;

                    if (canvasUpdate.HasOverridePixelPerfect)
                        c.overridePixelPerfect = canvasUpdate.OverridePixelPerfect;

                    if (canvasUpdate.HasVertexColorAlwaysGammaSpace)
                        c.vertexColorAlwaysGammaSpace = canvasUpdate.VertexColorAlwaysGammaSpace;

                    if (canvasUpdate.HasPixelPerfect)
                        c.pixelPerfect = canvasUpdate.PixelPerfect;

                    if (canvasUpdate.HasPlaneDistance)
                        recorded.PlaneDistance = canvasUpdate.PlaneDistance;

                    if (canvasUpdate.HasOverrideSorting)
                        recorded.OverrideSorting = canvasUpdate.OverrideSorting;

                    if (canvasUpdate.HasSortingOrder)
                        recorded.SortingOrder = canvasUpdate.SortingOrder;

                    if (canvasUpdate.HasTargetDisplay)
                        c.targetDisplay = canvasUpdate.TargetDisplay;

                    if (canvasUpdate.HasSortingLayerId)
                        c.sortingLayerID = canvasUpdate.SortingLayerId;

                    if (canvasUpdate.HasAdditionalShaderChannels)
                        c.additionalShaderChannels = (AdditionalCanvasShaderChannels) canvasUpdate.AdditionalShaderChannels;

                    if (canvasUpdate.HasSortingLayerName)
                        c.sortingLayerName = canvasUpdate.SortingLayerName;

                    if (canvasUpdate.HasUpdateRectTransformForStandalone)
                        c.updateRectTransformForStandalone =
                            canvasUpdate.UpdateRectTransformForStandalone.ToEngineType();

                    if (canvasUpdate.WorldCamera != null)
                        recorded.WorldCamera = ctx.GetOrCreateComponentByIdentifier<Camera>(canvasUpdate.WorldCamera);

                    if (canvasUpdate.HasNormalizedSortingGridSize)
                        c.normalizedSortingGridSize = canvasUpdate.NormalizedSortingGridSize;

                    // Applied in LateUpdate, once the frame's hierarchy is replayed: a canvas created before being parented
                    // is a root canvas until then, and would be resized as one.
                    _recordedCanvases[c] = recorded;
                    break;
                }
            }
        }

        public override void Reset()
        {
            _recordedCanvases.Clear();
            _recordedLayers.Clear();
        }

        // The preview camera copies the recorded main camera (near plane, culling mask) whenever the main camera
        // changes, and canvases change root when reparented: followed every frame rather than tracked.
        private void LateUpdate()
        {
            var preview = GetPreviewCamera();
            if (preview == null)
                return;

#if HDRP_ENABLED
            var unusedLayer = GetUnusedLayer();
            _afterPostProcessLayer = unusedLayer >= 0 && _hdrpOverlayUIPass.TryDraw(transform, preview, unusedLayer)
                ? unusedLayer
                : -1;
#endif

            _destroyedCanvases.Clear();

            foreach (var (canvas, recorded) in _recordedCanvases)
            {
                if (canvas == null)
                {
                    _destroyedCanvases.Add(canvas);
                    continue;
                }

                // Only a root canvas has a render mode of its own.
                if (canvas.isRootCanvas)
                    Apply(canvas, recorded, preview);

                // Ignored by Unity while the canvas is a root one: applied once it is nested (e.g. a dropdown's list,
                // created then parented, drawn over the rest of the UI).
                if (canvas.overrideSorting != recorded.OverrideSorting)
                    canvas.overrideSorting = recorded.OverrideSorting;

                if (canvas.sortingOrder != recorded.SortingOrder)
                    canvas.sortingOrder = recorded.SortingOrder;

                if (GetRootRenderMode(canvas, recorded) != RenderMode.WorldSpace)
                    FollowPreviewCamera(canvas, recorded, preview);
            }

            foreach (var canvas in _destroyedCanvases)
            {
                _recordedCanvases.Remove(canvas);
                _recordedLayers.Remove(canvas);
            }
        }

        /// <summary>
        /// The highest user layer that no recorded object is ever on: the overlay canvases moved to it are then the
        /// only objects drawn after post-processing. -1 when the record uses them all, in which case the overlay
        /// canvases are drawn with the scene (and its post-processing).
        /// </summary>
        private int GetUnusedLayer()
        {
            var record = Player.Instance == null ? null : Player.Instance.Record;

            if (record == null || ReferenceEquals(record, _unusedLayerRecord))
                return record == null ? -1 : _unusedLayer;

            var usedLayers = 0u;
            foreach (var frame in record.Frames)
            {
                foreach (var sample in frame.Data)
                {
                    if (sample.Payload is GameObjectUpdate { HasLayer: true } gameObjectUpdate)
                        usedLayers |= 1u << gameObjectUpdate.Layer;
                }
            }

            _unusedLayerRecord = record;
            _unusedLayer = -1;

            // Layers 0 to 7 are Unity's built-in ones.
            for (var layer = 31; layer >= 8; layer--)
            {
                if ((usedLayers & (1u << layer)) == 0)
                {
                    _unusedLayer = layer;
                    break;
                }
            }

            return _unusedLayer;
        }

        // A nested canvas is drawn as its root canvas is.
        private RenderMode GetRootRenderMode(Canvas canvas, RecordedCanvas recorded)
        {
            return !canvas.isRootCanvas && _recordedCanvases.TryGetValue(canvas.rootCanvas, out var root)
                ? root.RenderMode
                : recorded.RenderMode;
        }

        private static Camera GetPreviewCamera()
        {
            var player = Player.Instance;
            return player == null ? null : player.GetMainCamera().GetCamera();
        }

        // Written only on change: setting a canvas's render mode or camera rebuilds it.
        private static void Apply(Canvas canvas, RecordedCanvas recorded, Camera preview)
        {
            var worldSpace = recorded.RenderMode == RenderMode.WorldSpace;
            var renderMode = worldSpace ? RenderMode.WorldSpace : RenderMode.ScreenSpaceCamera;
            var worldCamera = worldSpace ? recorded.WorldCamera : preview;

            if (canvas.renderMode != renderMode)
                canvas.renderMode = renderMode;

            if (canvas.worldCamera != worldCamera)
                canvas.worldCamera = worldCamera;
        }

        private void FollowPreviewCamera(Canvas canvas, RecordedCanvas recorded, Camera preview)
        {
            if (canvas.isRootCanvas)
            {
                var planeDistance = recorded.RenderMode == RenderMode.ScreenSpaceOverlay
                    ? preview.nearClipPlane + OverlayPlaneOffset
                    : recorded.PlaneDistance;

                if (canvas.planeDistance != planeDistance)
                    canvas.planeDistance = planeDistance;

                // A CanvasScaler scaling with the screen size reads the window's size (Canvas.renderingDisplaySize),
                // not the preview's. Set after its Update, which only writes the scale factor again when its own value
                // changes.
                if (canvas.TryGetComponent<CanvasScaler>(out var scaler) && scaler.isActiveAndEnabled &&
                    scaler.uiScaleMode == CanvasScaler.ScaleMode.ScaleWithScreenSize)
                {
                    var scaleFactor = GetScaleFactor(scaler, new Vector2(preview.pixelWidth, preview.pixelHeight));
                    if (canvas.scaleFactor != scaleFactor)
                        canvas.scaleFactor = scaleFactor;
                }
            }

            var go = canvas.gameObject;

            // Overlay canvases are drawn after post-processing, as on the recorded screen, when the pipeline can: on
            // their own layer, out of the preview camera's own passes.
            if (_afterPostProcessLayer >= 0 &&
                GetRootRenderMode(canvas, recorded) == RenderMode.ScreenSpaceOverlay)
            {
                if (go.layer != _afterPostProcessLayer)
                {
                    _recordedLayers[canvas] = go.layer;
                    go.layer = _afterPostProcessLayer;
                }

                preview.cullingMask &= ~(1 << _afterPostProcessLayer);
                return;
            }

            if (_recordedLayers.Remove(canvas, out var recordedLayer))
                go.layer = recordedLayer;

            // Unlike overlay canvases, camera canvases are culled by layer, and the recorded main camera may not see
            // the UI layer (e.g. drawn by a dedicated UI camera).
            preview.cullingMask |= 1 << go.layer;
        }

        /// <summary>
        /// The scale factor a CanvasScaler in the <see cref="CanvasScaler.ScaleMode.ScaleWithScreenSize"/> mode gives
        /// for a screen of the given size (same computation as CanvasScaler.HandleScaleWithScreenSize).
        /// </summary>
        private static float GetScaleFactor(CanvasScaler scaler, Vector2 screenSize)
        {
            var reference = scaler.referenceResolution;

            switch (scaler.screenMatchMode)
            {
                case CanvasScaler.ScreenMatchMode.Expand:
                    return Mathf.Min(screenSize.x / reference.x, screenSize.y / reference.y);
                case CanvasScaler.ScreenMatchMode.Shrink:
                    return Mathf.Max(screenSize.x / reference.x, screenSize.y / reference.y);
                default:
                    // Averaged in log space so that doubling one dimension and halving the other cancel out.
                    var logWidth = Mathf.Log(screenSize.x / reference.x, 2);
                    var logHeight = Mathf.Log(screenSize.y / reference.y, 2);
                    return Mathf.Pow(2, Mathf.Lerp(logWidth, logHeight, scaler.matchWidthOrHeight));
            }
        }

        private struct RecordedCanvas
        {
            public RenderMode RenderMode;
            public Camera WorldCamera;
            public float PlaneDistance;
            public bool OverrideSorting;
            public int SortingOrder;
        }
    }
}