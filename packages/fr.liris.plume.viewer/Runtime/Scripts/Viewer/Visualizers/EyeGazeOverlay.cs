using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// Shows the <see cref="EyeGazeVisualizer"/> over a preview, kept up to date like a
    /// <see cref="Pickers.PreviewHighlight"/>: its footprint and ray drawn over the render and, when the preview looks
    /// through the XR camera, a circle of the foveal angle around the gaze.
    /// </summary>
    public sealed class EyeGazeOverlay : IDisposable
    {
        private const float CursorBorderWidth = 2f;

        private readonly VisualElement _preview;
        private readonly Func<Camera> _camera;
        private readonly VisualElement _overlay = new() { pickingMode = PickingMode.Ignore };
        private readonly VisualElement _cursor = new() { pickingMode = PickingMode.Ignore };
        private RenderTexture _target;

        /// <param name="preview">Element showing the preview camera's render, stretched to it.</param>
        /// <param name="camera">Camera rendering the preview.</param>
        public EyeGazeOverlay(VisualElement preview, Func<Camera> camera)
        {
            _preview = preview;
            _camera = camera;
            _overlay.style.position = _cursor.style.position = Position.Absolute;
            _overlay.style.left = _overlay.style.top = _overlay.style.right = _overlay.style.bottom = 0;
            _cursor.style.borderTopWidth = _cursor.style.borderBottomWidth =
                _cursor.style.borderLeftWidth = _cursor.style.borderRightWidth = CursorBorderWidth;
            _cursor.style.borderTopColor = _cursor.style.borderBottomColor =
                _cursor.style.borderLeftColor = _cursor.style.borderRightColor = Color.white;
            _overlay.Add(_cursor);
            // Under the preview's indicators.
            preview.Insert(0, _overlay);
            // As a highlight: once the camera has moved and before it renders, whatever the render pipeline.
            Application.onBeforeRender += Render;
        }

        /// <summary>The element showing the gaze over the render.</summary>
        public VisualElement Layer => _overlay;

        /// <summary>The circle of the foveal angle, in <see cref="Layer"/>, its border the circle drawn.</summary>
        public VisualElement Cursor => _cursor;

        public void Dispose()
        {
            Application.onBeforeRender -= Render;
            _overlay.RemoveFromHierarchy();

            if (_target == null)
                return;

            _target.Release();
            UnityEngine.Object.Destroy(_target);
            _target = null;
        }

        private void Render()
        {
            var visualizer = EyeGazeVisualizer.Instance;
            var camera = _camera();
            // Not while the preview is gone or hidden (e.g. in another tab), nor while no gaze is shown.
            var shown = _preview.panel != null && _preview.layout.width > 0 && camera != null &&
                        visualizer != null && visualizer.Gaze != null;
            _overlay.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;

            if (!shown)
                return;

            // At the size shown, not the camera's: scaled down, the 1-pixel ray breaks into dots or vanishes.
            // shortcut: in points, not pixels (Unity 2022 has no scaledPixelsPerPoint), a bit soft on scaled panels.
            var width = Mathf.Max(1, Mathf.RoundToInt(_preview.layout.width));
            var height = Mathf.Max(1, Mathf.RoundToInt(_preview.layout.height));

            if (_target == null || _target.width != width || _target.height != height)
            {
                if (_target != null)
                {
                    _target.Release();
                    UnityEngine.Object.Destroy(_target);
                }

                _target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                _overlay.style.backgroundImage = Background.FromRenderTexture(_target);
            }

            visualizer.DrawOverlay(_target, camera);
            _overlay.MarkDirtyRepaint();
            PlaceCursor(visualizer, camera);
        }

        // Around where the gaze lands, its radius the foveal angle on the camera's vertical field of view.
        private void PlaceCursor(EyeGazeVisualizer visualizer, Camera camera)
        {
            var gaze = visualizer.Gaze.Value;
            var xrCamera = visualizer.XrCamera;
            var point = camera.WorldToViewportPoint(
                gaze.position + gaze.forward * (visualizer.HitDistance ?? EyeGazeVisualizer.Far));
            var looksThrough = Vector3.Distance(camera.transform.position, xrCamera.position) < 0.001f &&
                               Quaternion.Angle(camera.transform.rotation, xrCamera.rotation) < 0.1f;

            var cursorShown = looksThrough && point.z > 0;
            _cursor.style.display = cursorShown ? DisplayStyle.Flex : DisplayStyle.None;

            if (!cursorShown)
                return;

            var size = _preview.layout.size;
            // m11 is 1 / tan(half the vertical field of view), whatever the camera's projection settings.
            var radius = Mathf.Tan(visualizer.halfAngleDeg * Mathf.Deg2Rad) * camera.projectionMatrix.m11 *
                         size.y / 2;
            _cursor.style.width = _cursor.style.height = radius * 2;
            _cursor.style.borderTopLeftRadius = _cursor.style.borderTopRightRadius =
                _cursor.style.borderBottomLeftRadius = _cursor.style.borderBottomRightRadius = radius;
            _cursor.style.left = point.x * size.x - radius;
            _cursor.style.top = (1 - point.y) * size.y - radius;
        }
    }
}
