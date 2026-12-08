using System;
using System.Collections.Generic;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// Shows the buffer view a preview's <see cref="BufferViewSettings"/> choose over it, nothing for its render
    /// (<see cref="BufferView.Rgb"/>). A view of the camera's own buffers is drawn once the camera rendered the frame,
    /// from the buffers of the same frame, with a legend of its colors; an address view is drawn before the camera
    /// renders, as a highlight, with a tooltip naming what is under the pointer.
    /// </summary>
    public sealed class BuffersOverlay : IDisposable
    {
        private static readonly int LinearDepth = Shader.PropertyToID("_PlumeLinearDepth");
        private static readonly int DepthRange = Shader.PropertyToID("_PlumeDepthRange");
        private static readonly int DepthRangeParams = Shader.PropertyToID("_PlumeDepthRangeParams");
        private const int ReduceGroupSize = 16;

        // Describes again what is under a still pointer, which the replay may move, this often.
        private const float DescribeInterval = 0.25f;
        private static readonly Vector2 TooltipOffset = new(14, 18);

        private readonly VisualElement _preview;
        private readonly Func<Camera> _camera;
        private readonly BufferViewSettings _settings;
        private readonly BufferViewRenderer _renderer;
        private readonly VisualElement _overlay = new() { pickingMode = PickingMode.Ignore };
        private readonly Label _tooltip = new() { pickingMode = PickingMode.Ignore };
        private readonly ColormapLegend _legend;
        private readonly PreviewBuffer _buffer = new();
        private readonly ComputeShader _reduce = Resources.Load<ComputeShader>("Shaders/DepthRange");
        private readonly GraphicsBuffer _range = new(GraphicsBuffer.Target.Structured, 2, sizeof(uint));
        private readonly uint[] _rangeClear = { 0x7F7FFFFF, 0 };
        private Camera _shownCamera;
        private RenderTexture _target;
        private bool _rangeReadPending;
        private Vector2 _autoRange = new(0, 1);
        private Vector2? _pointer;
        private float _describeTime = float.NegativeInfinity;

        /// <param name="preview">Element showing the preview camera's render, stretched to it.</param>
        /// <param name="camera">Camera rendering the preview.</param>
        /// <param name="legend">Shows the color map's range while the depth is shown.</param>
        /// <param name="settings">The view shown and its settings, read every frame.</param>
        public BuffersOverlay(VisualElement preview, Func<Camera> camera, ColormapLegend legend,
            BufferViewSettings settings)
        {
            _preview = preview;
            _camera = camera;
            _legend = legend;
            _settings = settings;
            _renderer = new BufferViewRenderer(settings);
            _overlay.style.position = _tooltip.style.position = Position.Absolute;
            _overlay.style.left = _overlay.style.top = _overlay.style.right = _overlay.style.bottom = 0;
            _tooltip.AddToClassList("preview-tooltip");
            _overlay.Add(_tooltip);

            // Under the preview's indicators and the other overlays.
            preview.Insert(0, _overlay);
            preview.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            preview.RegisterCallback<PointerLeaveEvent>(OnPointerLeave);
            Application.onBeforeRender += Update;
            // Drawn once the camera rendered, from the depth of the same frame: by the render pipeline's hook, or
            // the built-in one's.
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
            Camera.onPostRender += OnPostRender;
        }

        /// <summary>Whether an opaque address view covers the camera's whole render, which the camera can then skip.
        /// The views of the camera's own buffers (depth, normals, world positions) need its render to fill them.
        /// </summary>
        public bool CoversCamera { get; private set; }

        /// <summary>The element showing the view over the render.</summary>
        public VisualElement Layer => _overlay;

        /// <summary>Why <see cref="ReadRaw"/> can't read the view's data now, null when it can.</summary>
        public string RawUnavailability =>
            _settings.CameraBuffer != null && (_shownCamera == null || _buffer.Texture == null)
                ? PreviewBuffer.Unavailability ?? "The view isn't shown."
                : null;

        /// <summary>
        /// Reads the data of the view shown, a frame or so later and without stalling, at the camera's resolution:
        /// the render's linear colors, the depth, the normals, the world positions, the ids, the barycentric
        /// coordinates or the positions in the meshes. Given to <paramref name="failed"/> instead when it fails.
        /// </summary>
        public void ReadRaw(Action<RawView> read, Action<string> failed)
        {
            var camera = _camera();
            var unavailability = camera == null ? "No camera renders the viewport." : RawUnavailability;
            if (unavailability != null)
            {
                failed(unavailability);
                return;
            }

            var view = _settings.view;
            var far = camera.farClipPlane;
            var projection = camera.projectionMatrix;
            var cameraToWorld = camera.cameraToWorldMatrix;
            var orthographic = camera.orthographic;
            List<Component> objects = null;
            RenderTexture drawn = null;
            Texture source;

            switch (view)
            {
                case BufferView.Rgb:
                    source = camera.targetTexture;
                    break;
                case BufferView.Depth or BufferView.WorldPosition or BufferView.Normals:
                    source = _buffer.Texture;
                    break;
                default:
                    // Not multisampled, nor filtered: ids are read exact.
                    drawn = new RenderTexture(camera.pixelWidth, camera.pixelHeight, 24,
                        RenderTextureFormat.ARGBFloat) { filterMode = FilterMode.Point };
                    objects = _renderer.DrawRaw(drawn, camera);
                    source = drawn;
                    break;
            }

            var depth = view is BufferView.Depth or BufferView.WorldPosition;
            AsyncGPUReadback.Request(source, 0, depth ? TextureFormat.RFloat : TextureFormat.RGBAFloat, request =>
            {
                if (drawn != null)
                {
                    drawn.Release();
                    CoreUtils.Destroy(drawn);
                }

                if (request.hasError)
                {
                    failed("Reading the view back from the GPU failed.");
                    return;
                }

                var pixels = request.GetData<float>().ToArray();
                var raw = new RawView { Width = request.width, Height = request.height };

                try
                {
                    switch (view)
                    {
                        case BufferView.Rgb:
                            (raw.Pixels, raw.Channels) = (pixels, 4);
                            raw.Meaning = new[] { "RGBA: the render's linear colors, after the camera's post-processing" };
                            break;
                        case BufferView.Depth:
                            (raw.Pixels, raw.Channels) = (RawView.Depth(pixels, far), 1);
                            raw.Meaning = new[]
                                { "Y: depth along the camera's view axis, in metres; +inf where there is no surface" };
                            break;
                        case BufferView.WorldPosition:
                            raw.Pixels = RawView.WorldPositions(pixels, raw.Width, raw.Height, projection,
                                cameraToWorld, orthographic, far);
                            raw.Channels = 3;
                            raw.Meaning = new[] { "RGB: world position XYZ, in metres; NaN where there is no surface" };
                            break;
                        case BufferView.Normals:
                            (raw.Pixels, raw.Channels) = (RawView.Masked(pixels, 3), 3);
                            raw.Meaning = new[]
                            {
                                "RGB: world space shading normal XYZ, normal maps included, unit length; NaN where " +
                                "there is no surface"
                            };
                            break;
                        case BufferView.Barycentrics:
                            (raw.Pixels, raw.Channels) = (RawView.Masked(pixels, 3), 3);
                            raw.Meaning = new[]
                            {
                                "RGB: barycentric coordinates in the triangle, of its vertices 0, 1 and 2, summing " +
                                "to 1; NaN where there is no surface"
                            };
                            break;
                        case BufferView.LocalPosition:
                            (raw.Pixels, raw.Channels) = (RawView.Masked(pixels, 3), 3);
                            raw.Meaning = new[]
                            {
                                "RGB: position XYZ in the object's mesh, in its units (metres unless the mesh is " +
                                "scaled), a skinned mesh's in its bind pose; NaN where there is no surface"
                            };
                            break;
                        default:
                            (raw.Pixels, raw.Channels, raw.Objects) = (RawView.Ids(pixels), 2, objects);
                            raw.Meaning = new[]
                            {
                                "R: object id, an index into this file's objects; 0 where there is no surface",
                                "G: triangle index in the object's mesh, its submeshes' triangles counted in order; " +
                                "0 where there is no surface (where R is 0)",
                                "B: unused, written as 1 by Unity's EXR encoder"
                            };
                            break;
                    }
                }
                catch (OverflowException e)
                {
                    failed(e.Message);
                    return;
                }

                read(raw);
            });
        }

        public void Dispose()
        {
            Application.onBeforeRender -= Update;
            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
            Camera.onPostRender -= OnPostRender;
            _preview.UnregisterCallback<PointerMoveEvent>(OnPointerMove);
            _preview.UnregisterCallback<PointerLeaveEvent>(OnPointerLeave);
            _overlay.RemoveFromHierarchy();
            _buffer.Dispose();
            _renderer.Dispose();
            _range.Release();

            if (_target == null)
                return;

            _target.Release();
            CoreUtils.Destroy(_target);
            _target = null;
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            _pointer = _preview.WorldToLocal(evt.position);
            _describeTime = float.NegativeInfinity;
        }

        private void OnPointerLeave(PointerLeaveEvent evt)
        {
            _pointer = null;
        }

        // Before the camera renders: follows it, so that its buffers are copied as it renders, or draws an address
        // view.
        private void Update()
        {
            var camera = _camera();
            var cameraBuffer = _settings.CameraBuffer;
            // Not while the preview is gone or hidden (e.g. in another tab): its buffers are then not copied either.
            var shown = _preview.panel != null && _preview.layout.width > 0 && camera != null &&
                        _settings.view != BufferView.Rgb && ReplayObjects.IsAvailable &&
                        (cameraBuffer == null || PreviewBuffer.Unavailability == null);
            _overlay.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
            var buffer = shown ? cameraBuffer : null;
            var readsBuffers = buffer != null;
            _shownCamera = readsBuffers ? camera : null;
            CoversCamera = shown && !readsBuffers && _settings.opacity >= 1;
            _buffer.Track(_shownCamera, buffer ?? PreviewBufferKind.Depth);

            if (shown && _settings.view == BufferView.Depth)
                ShowDepthLegend();
            else
                _legend.Hide();

            if (!shown || readsBuffers)
            {
                _tooltip.style.display = DisplayStyle.None;
                return;
            }

            _renderer.DrawIds(Target(camera.pixelWidth, camera.pixelHeight), camera);
            _overlay.MarkDirtyRepaint();
            PlaceTooltip(camera);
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

        // The target the overlay shows, of that size, with a depth buffer for the address views and no multisampling.
        // Ids are discrete: shown pixel for pixel when scaled, never blended with their neighbors'.
        private RenderTexture Target(int width, int height)
        {
            if (_target == null || _target.width != width || _target.height != height)
            {
                if (_target != null)
                {
                    _target.Release();
                    CoreUtils.Destroy(_target);
                }

                _target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                _overlay.style.backgroundImage = Background.FromRenderTexture(_target);
            }

            var filter = _settings.view is BufferView.ObjectId or BufferView.TriangleId
                ? FilterMode.Point
                : FilterMode.Bilinear;
            if (_target.filterMode != filter)
                _target.filterMode = filter;

            return _target;
        }

        // Colors the buffer the camera just rendered, and reduces the depth to its range when the range is automatic.
        private CommandBuffer Compose()
        {
            var depth = _buffer.Texture;
            var cmd = new CommandBuffer { name = "PLUME buffer view" };
            var target = Target(depth.width, depth.height);

            if (_settings.view == BufferView.Depth && _settings.autoRange && !_rangeReadPending)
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

            _renderer.DrawCameraBuffer(cmd, target, depth, _shownCamera, Range());
            _overlay.MarkDirtyRepaint();
            return cmd;
        }

        // In metres whatever the scale, the nearest at the first color in linear scale, at the last in inverse scale:
        // the bar shows the color map from its first color.
        private void ShowDepthLegend()
        {
            var range = Range();
            var inverse = _settings.scale == DepthScale.Inverse;
            _legend.Show("Depth", _settings.ColormapTexture, inverse ? range.y : range.x, inverse ? range.x : range.y,
                "m", DepthTicks(range, _settings.scale));
        }

        /// <summary>
        /// A few round depths between the ends of <paramref name="range"/>, each at its position on the color map, 0
        /// its first color, 1 its last: evenly spaced in linear scale, closer to the far end in inverse scale. None too
        /// close to the ends or to each other to read.
        /// </summary>
        public static List<(float Position, float Value)> DepthTicks(Vector2 range, DepthScale scale)
        {
            const float minGap = 0.2f;
            var ticks = new List<(float Position, float Value)>();
            if (!(range.y > range.x) || range.x < 0)
                return ticks;

            // Linear: multiples of a round step, about four over the range; inverse: round values of each decade,
            // which the scale spreads.
            var values = new List<float>();
            if (scale == DepthScale.Linear)
            {
                var step = RoundStep((range.y - range.x) / 4);
                for (var value = Mathf.Ceil(range.x / step) * step; value < range.y; value += step)
                    values.Add(value);
            }
            else
            {
                for (var decade = Mathf.Pow(10, Mathf.Floor(Mathf.Log10(Mathf.Max(range.x, 1e-3f))));
                     decade < range.y; decade *= 10)
                {
                    foreach (var mantissa in new[] { 1f, 1.5f, 2f, 3f, 5f, 7f })
                        values.Add(mantissa * decade);
                }
            }

            foreach (var value in values)
            {
                if (value <= range.x || value >= range.y)
                    continue;

                var position = BufferViewRenderer.ColormapPosition(value, range, scale);
                if (position < minGap / 2 || position > 1 - minGap / 2 ||
                    ticks.Exists(tick => Mathf.Abs(tick.Position - position) < minGap))
                    continue;

                ticks.Add((position, value));
            }

            return ticks;
        }

        // 1, 2 or 5 times a power of ten, the nearest above.
        private static float RoundStep(float rough)
        {
            var decade = Mathf.Pow(10, Mathf.Floor(Mathf.Log10(rough)));
            var mantissa = rough / decade;
            return decade * (mantissa <= 1 ? 1 : mantissa <= 2 ? 2 : mantissa <= 5 ? 5 : 10);
        }

        private Vector2 Range()
        {
            return _settings.autoRange ? _autoRange : new Vector2(_settings.near, _settings.far);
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

        private void PlaceTooltip(Camera camera)
        {
            if (_pointer is not { } pointer)
            {
                _tooltip.style.display = DisplayStyle.None;
                return;
            }

            if (Time.unscaledTime - _describeTime >= DescribeInterval)
            {
                _describeTime = Time.unscaledTime;
                var size = _preview.layout.size;
                _renderer.Describe(camera, new Vector2(pointer.x / size.x, 1 - pointer.y / size.y),
                    text => _tooltip.text = text);
            }

            // None until the first description arrives.
            _tooltip.style.display = string.IsNullOrEmpty(_tooltip.text) ? DisplayStyle.None : DisplayStyle.Flex;
            _tooltip.style.left = pointer.x + TooltipOffset.x;
            _tooltip.style.top = pointer.y + TooltipOffset.y;
        }
    }
}
