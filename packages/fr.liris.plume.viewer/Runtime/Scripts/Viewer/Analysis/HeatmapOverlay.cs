using System;
using UnityEngine;
#if HDRP_ENABLED
using UnityEngine.Rendering.HighDefinition;
#endif
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// Blends the heatmap shown over a preview at its opacity, between none and full: the preview camera renders the
    /// replay as recorded, and a copy of it, with its own history, the heatmap, shown over it at that opacity. At full
    /// opacity the preview camera renders the heatmap itself, see <see cref="HeatmapMaterials"/>.
    /// </summary>
    public sealed class HeatmapOverlay : IDisposable
    {
        private readonly VisualElement _preview;
        private readonly Func<Camera> _camera;
        private readonly VisualElement _overlay = new() { pickingMode = PickingMode.Ignore };
        private Camera _heatmapCamera;
        private RenderTexture _target;

        /// <param name="preview">Element showing the preview camera's render, stretched to it.</param>
        /// <param name="camera">Camera rendering the preview.</param>
        public HeatmapOverlay(VisualElement preview, Func<Camera> camera)
        {
            _preview = preview;
            _camera = camera;
            _overlay.style.position = UnityEngine.UIElements.Position.Absolute;
            _overlay.style.left = _overlay.style.top = _overlay.style.right = _overlay.style.bottom = 0;
            _overlay.style.display = DisplayStyle.None;
            // Under the other overlays.
            preview.Insert(0, _overlay);
            Application.onBeforeRender += Update;
        }

        /// <summary>The element showing the heatmap over the render, at its opacity.</summary>
        public VisualElement Layer => _overlay;

        public void Dispose()
        {
            Application.onBeforeRender -= Update;
            _overlay.RemoveFromHierarchy();
            if (_heatmapCamera != null)
                Object.Destroy(_heatmapCamera.gameObject);
            if (_target == null)
                return;

            _target.Release();
            Object.Destroy(_target);
        }

        // Before the preview camera renders, the same frame.
        private void Update()
        {
            var camera = _camera();
            var opacity = HeatmapMaterials.Opacity;
            var blended = HeatmapMaterials.IsShown && opacity > 0 && opacity < 1 && camera != null &&
                          camera.enabled && camera.targetTexture != null && _preview.panel != null;
            _overlay.style.display = blended ? DisplayStyle.Flex : DisplayStyle.None;
            if (!blended)
                return;

            if (_heatmapCamera == null)
            {
                var go = new GameObject("PLUME heatmap camera") { hideFlags = HideFlags.HideAndDontSave };
                _heatmapCamera = go.AddComponent<Camera>();
                _heatmapCamera.enabled = false;
            }

            _heatmapCamera.CopyFrom(camera);
#if HDRP_ENABLED
            if (camera.TryGetComponent<HDAdditionalCameraData>(out var data))
            {
                if (!_heatmapCamera.TryGetComponent<HDAdditionalCameraData>(out var heatmapData))
                    heatmapData = _heatmapCamera.gameObject.AddComponent<HDAdditionalCameraData>();
                data.CopyTo(heatmapData);
            }
#endif
            _heatmapCamera.targetTexture = Target(camera.targetTexture);
            HeatmapMaterials.Render(_heatmapCamera, camera);
            _overlay.style.opacity = opacity;
        }

        // A texture like the preview camera's.
        private RenderTexture Target(RenderTexture like)
        {
            if (_target != null && _target.width == like.width && _target.height == like.height)
                return _target;

            if (_target != null)
            {
                _target.Release();
                Object.Destroy(_target);
            }

            _target = new RenderTexture(like.descriptor) { hideFlags = HideFlags.HideAndDontSave };
            _overlay.style.backgroundImage = Background.FromRenderTexture(_target);
            return _target;
        }
    }
}
