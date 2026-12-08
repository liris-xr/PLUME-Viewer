using System;
using System.Collections.Generic;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// A buffer view shown in one viewport, over its render. A view of the camera's own buffers is drawn once the
    /// camera rendered the frame, from the buffers of the same frame, with a legend of its colors; an address view is
    /// drawn again before the camera renders (see <see cref="ViewportRedraw"/>), with a tooltip naming what is under
    /// the pointer.
    /// </summary>
    public sealed class BufferViewInstance : IViewportViewInstance, IRawExport
    {
        private static readonly int LinearDepth = Shader.PropertyToID("_PlumeLinearDepth");
        private static readonly int DepthRange = Shader.PropertyToID("_PlumeDepthRange");
        private static readonly int DepthRangeParams = Shader.PropertyToID("_PlumeDepthRangeParams");
        private const int ReduceGroupSize = 16;

        // Describes again what is under a still pointer, which the replay may move, this often.
        private const float DescribeInterval = 0.25f;
        private static readonly Vector2 TooltipOffset = new(14, 18);

        private readonly ViewportSlots _slots;
        private readonly BufferViewSettings _settings;
        private readonly BufferViewRenderer _renderer;
        private readonly VisualElement _image = new() { pickingMode = PickingMode.Ignore };
        private readonly LayerComposite _composite;
        private readonly Label _tooltip = new() { pickingMode = PickingMode.Ignore };
        private readonly PreviewBuffer _buffer = new();
        private readonly ComputeShader _reduce = Resources.Load<ComputeShader>("Shaders/DepthRange");
        private readonly GraphicsBuffer _range = new(GraphicsBuffer.Target.Structured, 2, sizeof(uint));
        private readonly uint[] _rangeClear = { 0x7F7FFFFF, 0 };
        private Camera _camera;
        private Camera _shownCamera;
        private RenderTexture _target;
        private bool _rangeReadPending;
        private Vector2 _autoRange = new(0, 1);
        private Vector2? _describedPointer;
        private float _describeTime = float.NegativeInfinity;

        // Changes with the settings: the address view is drawn again.
        private int _settingsVersion;

        /// <param name="settings">The view's settings, its buffer included.</param>
        public BufferViewInstance(BufferViewSettings settings, ViewportSlots slots)
        {
            _settings = settings;
            _slots = slots;
            _renderer = new BufferViewRenderer(settings);
            _image.style.position = _tooltip.style.position = Position.Absolute;
            _image.style.left = _image.style.top = _image.style.right = _image.style.bottom = 0;
            _tooltip.AddToClassList("preview-tooltip");
            slots.Overlay.Add(_image);
            slots.Overlay.Add(_tooltip);
            slots.Settings = CreateSettings();
            // Only the render shows outlines, which would hide the view's colors.
            slots.HidesOutline = true;

            // Drawn once the camera rendered, from the depth of the same frame: by the render pipeline's hook, or
            // the built-in one's.
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
            Camera.onPostRender += OnPostRender;
            // After them: mixes what they drew.
            _composite = new LayerComposite(_image);
        }

        public string RawUnavailability =>
            _settings.CameraBuffer != null && (_shownCamera == null || _buffer.Texture == null)
                ? PreviewBuffer.Unavailability ?? "The view isn't shown."
                : _camera == null ? "No camera renders the viewport." : null;

        public string SaveState() => JsonUtility.ToJson(_settings);

        public void ReadRaw(Action<RawView> read, Action<string> failed)
        {
            if (RawUnavailability is { } unavailability)
            {
                failed(unavailability);
                return;
            }

            if (_settings.CameraBuffer != null)
            {
                RawView.Read(_buffer.Texture, _settings.view, _camera, null, read, failed);
                return;
            }

            // Not multisampled, nor filtered: ids are read exact.
            var drawn = new RenderTexture(_camera.pixelWidth, _camera.pixelHeight, 24, RenderTextureFormat.ARGBFloat)
                { filterMode = FilterMode.Point };
            var objects = _renderer.DrawRaw(drawn, _camera);
            RawView.Read(drawn, _settings.view, _camera, objects, read, failed, () =>
            {
                drawn.Release();
                CoreUtils.Destroy(drawn);
            });
        }

        // Before the camera renders: follows it, so that its buffers are copied as it renders, or draws an address
        // view.
        public void Update(in ViewportFrame frame)
        {
            _camera = frame.Camera;
            var cameraBuffer = _settings.CameraBuffer;
            var unavailability = cameraBuffer != null ? PreviewBuffer.Unavailability : null;
            _slots.Message = unavailability != null ? (unavailability, HelpBoxMessageType.Warning) : null;
            var shown = _camera != null && ReplayObjects.IsAvailable && unavailability == null;
            _image.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
            var readsBuffers = shown && cameraBuffer != null;
            _shownCamera = readsBuffers ? _camera : null;
            _slots.CoversRender = shown && !readsBuffers && _settings.opacity >= 1;
            _buffer.Track(_shownCamera, cameraBuffer ?? PreviewBufferKind.Depth);
            _slots.Legend = shown && _settings.view == BufferView.Depth ? DepthLegend() : null;

            if (!shown || readsBuffers)
            {
                // A camera's buffer is drawn once it rendered, in the target of the size of its buffer.
                _composite.Show(_target, _camera, false);
                _tooltip.style.display = DisplayStyle.None;
                return;
            }

            var target = Target(_camera.pixelWidth, _camera.pixelHeight);
            _renderer.DrawIds(target, _camera, frame.ReplayVersion, _settingsVersion);
            _composite.Show(target, _camera, _slots.CoversRender);
            _image.MarkDirtyRepaint();
            PlaceTooltip(frame.Pointer);
        }

        public void Dispose()
        {
            _composite.Dispose();
            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
            Camera.onPostRender -= OnPostRender;
            _buffer.Dispose();
            _renderer.Dispose();
            _range.Release();

            if (_target == null)
                return;

            _target.Release();
            CoreUtils.Destroy(_target);
            _target = null;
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

        // The target shown, of that size, with a depth buffer for the address views and no multisampling. Ids are
        // discrete: shown pixel for pixel when scaled, never blended with their neighbors'.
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
            _image.MarkDirtyRepaint();
            return cmd;
        }

        // In metres whatever the scale, the nearest at the first color in linear scale, at the last in inverse scale:
        // the bar shows the color map from its first color.
        private LegendSpec DepthLegend()
        {
            var range = Range();
            var inverse = _settings.scale == DepthScale.Inverse;
            return new LegendSpec("Depth", _settings.ColormapTexture, inverse ? range.y : range.x,
                inverse ? range.x : range.y, "m", DepthTicks(range, _settings.scale));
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

        // At the pointer, in viewport coordinates: describes what is under it again once it moved, or after a while.
        private void PlaceTooltip(Vector2? pointer)
        {
            if (pointer is not { } point)
            {
                _tooltip.style.display = DisplayStyle.None;
                return;
            }

            if (pointer != _describedPointer || Time.unscaledTime - _describeTime >= DescribeInterval)
            {
                _describedPointer = pointer;
                _describeTime = Time.unscaledTime;
                _renderer.Describe(_camera, point, text => _tooltip.text = text);
            }

            // None until the first description arrives.
            var size = _slots.Overlay.layout.size;
            _tooltip.style.display = string.IsNullOrEmpty(_tooltip.text) ? DisplayStyle.None : DisplayStyle.Flex;
            _tooltip.style.left = point.x * size.x + TooltipOffset.x;
            _tooltip.style.top = (1 - point.y) * size.y + TooltipOffset.y;
        }

        // The opacity and the view's key setting, the depth's others under Advanced, applied as they change.
        private VisualElement CreateSettings()
        {
            var fields = new VisualElement();

            if (_settings.CameraBuffer != null && PreviewBuffer.Unavailability is { } unavailability)
                fields.Add(new HelpBox(unavailability, HelpBoxMessageType.Warning));

            void Add<T>(VisualElement parent, BaseField<T> field, T value, Action<T> set, string tooltip = null)
            {
                field.SetValueWithoutNotify(value);
                field.tooltip = tooltip;
                field.RegisterValueChangedCallback(evt =>
                {
                    set(evt.newValue);
                    _settingsVersion++;
                    _slots.NotifyStateChanged();
                });
                parent.Add(field);
            }

            Add(fields, new Slider("Opacity:", 0, 1) { showInputField = true }, _settings.opacity,
                v => _settings.opacity = v, "Blends the view over the render.");

            switch (_settings.view)
            {
                case BufferView.Depth:
                    Add(fields, new ColormapField("Color map:"), _settings.colormap, v => _settings.colormap = v);

                    var advanced = new Foldout { text = "Advanced", value = false };
                    fields.Add(advanced);
                    Add(advanced, new EnumField("Scale:", DepthScale.Inverse), _settings.scale,
                        v => _settings.scale = (DepthScale)v,
                        "Inverse: detail near the camera (common in depth papers); Linear: read distances directly.");
                    var near = new FloatField("Near (m):");
                    var far = new FloatField("Far (m):");
                    Add(advanced, new DropdownField("Range:", new List<string> { "Auto", "Manual" }, 0),
                        _settings.autoRange ? "Auto" : "Manual", v =>
                        {
                            _settings.autoRange = v == "Auto";
                            near.SetEnabled(!_settings.autoRange);
                            far.SetEnabled(!_settings.autoRange);
                        }, "Auto: from the nearest to the farthest surface in view.");
                    Add(advanced, near, _settings.near, v => _settings.near = v);
                    Add(advanced, far, _settings.far, v => _settings.far = v);
                    near.SetEnabled(!_settings.autoRange);
                    far.SetEnabled(!_settings.autoRange);
                    break;
                case BufferView.Normals:
                    Add(fields, new DropdownField("Space:", new List<string> { "World", "View" }, 0),
                        _settings.viewSpaceNormals ? "View" : "World", v => _settings.viewSpaceNormals = v == "View",
                        "Shading normals as the camera rendered them, normal maps included: in world space, or in " +
                        "the camera's (+Z towards it).");
                    break;
                case BufferView.WorldPosition:
                    Add(fields, new FloatField("Cell size (m):"), _settings.cellSize, v => _settings.cellSize = v,
                        "The colors repeat every cell, as a grid over the world.");
                    break;
                case BufferView.LocalPosition:
                    Add(fields, new Toggle("Metric stripes:"), _settings.metricStripes,
                        v => _settings.metricStripes = v,
                        "Stripes every 10 cm of the object's space, rather than its bounds from black to white.");
                    break;
            }

            return fields;
        }
    }
}
