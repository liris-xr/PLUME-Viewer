using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// Shows the <see cref="DepthVisualizer"/> over a preview: the depth its camera rendered, in colors, drawn once the
    /// camera rendered the frame, with a legend of the color map's range.
    /// </summary>
    public sealed class DepthOverlay : IDisposable
    {
        private static readonly int LinearDepth = Shader.PropertyToID("_PlumeLinearDepth");
        private static readonly int DepthRange = Shader.PropertyToID("_PlumeDepthRange");
        private static readonly int DepthRangeParams = Shader.PropertyToID("_PlumeDepthRangeParams");
        private const int ReduceGroupSize = 16;

        private readonly VisualElement _preview;
        private readonly Func<Camera> _camera;
        private readonly VisualElement _overlay = new() { pickingMode = PickingMode.Ignore };
        private readonly ColormapLegend _legend;
        private readonly PreviewDepth _depth = new();
        private readonly ComputeShader _reduce = Resources.Load<ComputeShader>("Shaders/DepthRange");
        private readonly GraphicsBuffer _range = new(GraphicsBuffer.Target.Structured, 2, sizeof(uint));
        private readonly uint[] _rangeClear = { 0x7F7FFFFF, 0 };
        private Camera _shownCamera;
        private RenderTexture _target;
        private bool _rangeReadPending;
        private Vector2 _autoRange = new(0, 1);

        /// <param name="preview">Element showing the preview camera's render, stretched to it.</param>
        /// <param name="camera">Camera rendering the preview.</param>
        /// <param name="legend">Shows the color map's range while the depth is shown.</param>
        public DepthOverlay(VisualElement preview, Func<Camera> camera, ColormapLegend legend)
        {
            _preview = preview;
            _camera = camera;
            _legend = legend;
            _overlay.style.position = Position.Absolute;
            _overlay.style.left = _overlay.style.top = _overlay.style.right = _overlay.style.bottom = 0;

            // Under the preview's indicators and the other overlays.
            preview.Insert(0, _overlay);
            Application.onBeforeRender += Update;
            // Drawn once the camera rendered, from the depth of the same frame: by the render pipeline's hook, or
            // the built-in one's.
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
            Camera.onPostRender += OnPostRender;
        }

        public void Dispose()
        {
            Application.onBeforeRender -= Update;
            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
            Camera.onPostRender -= OnPostRender;
            _overlay.RemoveFromHierarchy();
            _depth.Dispose();
            _range.Release();

            if (_target == null)
                return;

            _target.Release();
            CoreUtils.Destroy(_target);
            _target = null;
        }

        // Before the camera renders: follows it, so that its depth is copied as it renders.
        private void Update()
        {
            var visualizer = DepthVisualizer.Instance;
            var camera = _camera();
            // Not while the preview is gone or hidden (e.g. in another tab): its depth is then not copied either.
            var shown = _preview.panel != null && _preview.layout.width > 0 && camera != null &&
                        visualizer != null && visualizer.IsShown;
            _overlay.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
            _shownCamera = shown ? camera : null;
            _depth.Track(_shownCamera);

            if (!shown)
            {
                _legend.Hide();
                return;
            }

            var range = Range(visualizer);
            _legend.Show("Depth", visualizer.ColormapTexture, range.x, range.y, "m");
        }

        private void OnEndCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (camera != _shownCamera)
                return;

            var cmd = Compose();
            context.ExecuteCommandBuffer(cmd);
            context.Submit();
            cmd.Release();
        }

        private void OnPostRender(Camera camera)
        {
            if (camera != _shownCamera)
                return;

            var cmd = Compose();
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
        }

        // Colors the depth the camera just rendered, and reduces it to its range when the range is automatic.
        private CommandBuffer Compose()
        {
            var visualizer = DepthVisualizer.Instance;
            var depth = _depth.Texture;
            var cmd = new CommandBuffer { name = "PLUME depth visualizer" };

            if (_target == null || _target.width != depth.width || _target.height != depth.height)
            {
                if (_target != null)
                {
                    _target.Release();
                    CoreUtils.Destroy(_target);
                }

                _target = new RenderTexture(depth.width, depth.height, 0, RenderTextureFormat.ARGB32);
                _overlay.style.backgroundImage = Background.FromRenderTexture(_target);
            }

            if (visualizer.autoRange && !_rangeReadPending)
            {
                cmd.SetBufferData(_range, _rangeClear);
                cmd.SetComputeTextureParam(_reduce, 0, LinearDepth, depth);
                cmd.SetComputeBufferParam(_reduce, 0, DepthRange, _range);
                cmd.SetComputeVectorParam(_reduce, DepthRangeParams,
                    new Vector4(depth.width, depth.height, _shownCamera.farClipPlane * 0.999f));
                cmd.DispatchCompute(_reduce, 0, (depth.width + ReduceGroupSize - 1) / ReduceGroupSize,
                    (depth.height + ReduceGroupSize - 1) / ReduceGroupSize, 1);
                // Read a few frames late: a synchronous read stalls the frame.
                cmd.RequestAsyncReadback(_range, OnRangeRead);
                _rangeReadPending = true;
            }

            visualizer.DrawOverlay(cmd, _target, depth, Range(visualizer), _shownCamera.farClipPlane);
            _overlay.MarkDirtyRepaint();
            return cmd;
        }

        private Vector2 Range(DepthVisualizer visualizer)
        {
            return visualizer.autoRange ? _autoRange : new Vector2(visualizer.near, visualizer.far);
        }

        private void OnRangeRead(AsyncGPUReadbackRequest request)
        {
            _rangeReadPending = false;
            if (request.hasError)
                return;

            // The bits of the floats, as the reduction compares them.
            var range = request.GetData<float>();
            // None when the camera sees only sky.
            if (range[0] <= range[1])
                _autoRange = new Vector2(range[0], range[1]);
        }
    }
}
