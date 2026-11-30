#if HDRP_ENABLED
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace PLUME.Viewer.Player.Module.Unity.HDRP
{
    /// <summary>
    /// Draws a layer after HDRP's post-processing, for one camera. Overlay canvases are drawn on the screen after the
    /// cameras, untouched by their tonemapping or color grading: replayed through the preview camera, they keep their
    /// colors only when drawn after its post-processing.
    /// </summary>
    public sealed class HDRPOverlayUIPass
    {
        private CustomPassVolume _volume;
        private DrawRenderersCustomPass _pass;

        /// <summary>
        /// Draws <paramref name="layer"/> after the post-processing of <paramref name="camera"/>.
        /// </summary>
        /// <returns>Whether the layer is drawn: false when HDRP is not the active pipeline (e.g. a built-in pipeline
        /// record).</returns>
        public bool TryDraw(Transform owner, Camera camera, int layer)
        {
            if (GraphicsSettings.currentRenderPipeline is not HDRenderPipelineAsset)
            {
                if (_volume != null)
                    _volume.enabled = false;
                return false;
            }

            if (_volume == null)
            {
                var go = new GameObject("Overlay UI Pass");
                go.transform.SetParent(owner, false);
                _volume = go.AddComponent<CustomPassVolume>();
                _volume.isGlobal = true;
                _volume.injectionPoint = CustomPassInjectionPoint.AfterPostProcess;

                _pass = (DrawRenderersCustomPass)_volume.AddPassOfType(typeof(DrawRenderersCustomPass));
                _pass.name = "Overlay UI";
                _pass.renderQueueType = CustomPass.RenderQueueType.All;
                _pass.sortingCriteria = SortingCriteria.CommonTransparent;
                _pass.clearFlags = ClearFlag.None;
                // On top of the scene, as on the recorded screen.
                _pass.depthCompareFunction = CompareFunction.Always;
            }

            _pass.layerMask = 1 << layer;
            _volume.enabled = true;
            _volume.targetCamera = camera;
            return true;
        }
    }
}
#endif
