using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// Shows the <see cref="DepthVisualizer"/> over a preview, kept up to date like an <see cref="EyeGazeOverlay"/>:
    /// the depth its camera rendered the frame before, in colors.
    /// </summary>
    public sealed class DepthOverlay : IDisposable
    {
        // shortcut: the auto range is read from a point-sampled copy this size, so it can miss small or thin
        // surfaces; reduce the full texture on the GPU if that matters.
        private const int RangeSampleWidth = 128;
        private const int RangeSampleHeight = 72;

        private readonly VisualElement _preview;
        private readonly Func<Camera> _camera;
        private readonly VisualElement _overlay = new() { pickingMode = PickingMode.Ignore };
        private readonly PreviewDepth _depth = new();
        private RenderTexture _target;
        private RenderTexture _rangeSample;
        private bool _rangeReadPending;
        private Vector2 _autoRange = new(0, 1);
        private float _cameraFar;

        /// <param name="preview">Element showing the preview camera's render, stretched to it.</param>
        /// <param name="camera">Camera rendering the preview.</param>
        public DepthOverlay(VisualElement preview, Func<Camera> camera)
        {
            _preview = preview;
            _camera = camera;
            _overlay.style.position = Position.Absolute;
            _overlay.style.left = _overlay.style.top = _overlay.style.right = _overlay.style.bottom = 0;
            // Under the preview's indicators and the other overlays.
            preview.Insert(0, _overlay);
            Application.onBeforeRender += Render;
        }

        public void Dispose()
        {
            Application.onBeforeRender -= Render;
            _overlay.RemoveFromHierarchy();
            _depth.Dispose();
            Release(ref _target);
            Release(ref _rangeSample);
        }

        private void Render()
        {
            var visualizer = DepthVisualizer.Instance;
            var camera = _camera();
            // Not while the preview is gone or hidden (e.g. in another tab): its depth is then not copied either.
            var shown = _preview.panel != null && _preview.layout.width > 0 && camera != null &&
                        visualizer != null && visualizer.IsShown;
            _overlay.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
            _depth.Track(shown ? camera : null);

            if (!shown)
                return;

            var depth = _depth.Texture;

            if (_target == null || _target.width != depth.width || _target.height != depth.height)
            {
                Release(ref _target);
                _target = new RenderTexture(depth.width, depth.height, 0, RenderTextureFormat.ARGB32)
                    { hideFlags = HideFlags.HideAndDontSave };
                _overlay.style.backgroundImage = Background.FromRenderTexture(_target);
            }

            _cameraFar = camera.farClipPlane;
            var range = visualizer.autoRange ? _autoRange : new Vector2(visualizer.near, visualizer.far);
            visualizer.DrawOverlay(_target, depth, range, _cameraFar);
            _overlay.MarkDirtyRepaint();

            if (visualizer.autoRange && !_rangeReadPending)
                ReadRange(depth);
        }

        // The nearest and farthest surfaces in view, a few frames late: a synchronous read stalls the frame.
        private void ReadRange(RenderTexture depth)
        {
            if (_rangeSample == null)
                _rangeSample = new RenderTexture(RangeSampleWidth, RangeSampleHeight, 0, RenderTextureFormat.RFloat)
                    { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };

            Graphics.Blit(depth, _rangeSample);
            _rangeReadPending = true;
            AsyncGPUReadback.Request(_rangeSample, 0, OnRangeRead);
        }

        private void OnRangeRead(AsyncGPUReadbackRequest request)
        {
            _rangeReadPending = false;
            if (request.hasError || _rangeSample == null)
                return;

            var min = float.MaxValue;
            var max = float.MinValue;
            foreach (var depth in request.GetData<float>())
            {
                // Not the sky, nor what the copy may hold before the camera first rendered.
                if (depth <= 0 || depth >= _cameraFar * 0.999f || float.IsNaN(depth))
                    continue;

                min = Mathf.Min(min, depth);
                max = Mathf.Max(max, depth);
            }

            if (min <= max)
                _autoRange = new Vector2(min, max);
        }

        private static void Release(ref RenderTexture texture)
        {
            if (texture == null)
                return;

            texture.Release();
            UnityEngine.Object.Destroy(texture);
            texture = null;
        }
    }
}
