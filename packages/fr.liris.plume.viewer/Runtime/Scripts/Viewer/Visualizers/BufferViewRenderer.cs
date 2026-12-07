using System;
using System.Collections.Generic;
using System.Reflection;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>How the depth spreads over the color map.</summary>
    public enum DepthScale
    {
        /// <summary>The inverse of the depth, as depth maps of the literature: detail near the camera, whose
        /// surfaces get the last color.</summary>
        Inverse,

        /// <summary>The depth: distances read directly, the nearest surfaces in the first color.</summary>
        Linear
    }

    /// <summary>What a preview shows, as a draw mode of Unity's scene view: its render, or a buffer of it.</summary>
    public enum BufferView
    {
        [InspectorName("RGB")] Rgb,
        Depth,
        Normals,
        [InspectorName("World position")] WorldPosition,
        [InspectorName("Object ID")] ObjectId,
        [InspectorName("Triangle ID")] TriangleId,
        Barycentrics,
        [InspectorName("Local position")] LocalPosition
    }

    /// <summary>The view of a preview and its settings, saved with the layout.</summary>
    [Serializable]
    public sealed class BufferViewSettings : ISerializationCallbackReceiver
    {
        [NonSerialized] public BufferView view = BufferView.Rgb;
        [NonSerialized] public Colormap colormap = Colormap.Viridis;

        // Saved by name, which a reordered enum keeps; an unknown one is read as the default.
        [SerializeField] private string viewName;
        [SerializeField] private string colormapName;
        public DepthScale scale = DepthScale.Inverse;
        public bool autoRange = true;
        public float near = 0.1f;
        public float far = 20f;
        public bool viewSpaceNormals;
        public float cellSize = 1f;
        public bool metricStripes;
        public float opacity = 1f;

        /// <summary>The buffer of the camera the view is drawn from, null when it draws the surfaces again or is
        /// the render itself.</summary>
        public PreviewBufferKind? CameraBuffer => view switch
        {
            BufferView.Depth or BufferView.WorldPosition => PreviewBufferKind.Depth,
            BufferView.Normals => PreviewBufferKind.Normals,
            _ => null
        };

        /// <summary>The colors of <see cref="colormap"/>, from the first to the last, in a texture one texel high.
        /// </summary>
        public Texture2D ColormapTexture => ColormapField.Texture(colormap);

        /// <summary>The name of <paramref name="view"/> as the View field shows it, e.g. "World position".</summary>
        public static string Name(BufferView view) => typeof(BufferView).GetField(view.ToString())
            .GetCustomAttribute<InspectorNameAttribute>()?.displayName ?? view.ToString();

        public void OnBeforeSerialize()
        {
            viewName = view.ToString();
            colormapName = colormap.ToString();
        }

        public void OnAfterDeserialize()
        {
            view = ParseName(viewName, BufferView.Rgb);
            colormap = ParseName(colormapName, Colormap.Viridis);
        }

        // By name only: Enum.TryParse would also take a number.
        private static T ParseName<T>(string name, T fallback) where T : struct, Enum =>
            name != null && Enum.IsDefined(typeof(T), name) ? (T)Enum.Parse(typeof(T), name) : fallback;
    }

    /// <summary>
    /// Draws the buffer view of a viewport, which a <see cref="BufferViewInstance"/> shows over it. From the camera's
    /// own buffers: the depth, in the colors of a color map, from <see cref="BufferViewSettings.near"/> to
    /// <see cref="BufferViewSettings.far"/> or the nearest and farthest surfaces in view; the shading normals; the world
    /// positions, in a grid of cells. Or, by drawing the surfaces as <see cref="ObjectIdRenderer"/> does, the address by
    /// which the heatmaps attach heat to a surface: its object, its triangle, the barycentric coordinates in it, each in
    /// colors, and the position in the object's mesh. Triangles, barycentric coordinates and positions stay on the
    /// surface a skinned mesh deforms.
    /// </summary>
    public sealed class BufferViewRenderer : IDisposable
    {
        private static readonly int LinearDepth = Shader.PropertyToID("_PlumeLinearDepth");
        private static readonly int ColormapProperty = Shader.PropertyToID("_PlumeColormap");
        private static readonly int ColorParams = Shader.PropertyToID("_PlumeColorParams");
        private static readonly int InverseDepth = Shader.PropertyToID("_PlumeInverseDepth");
        private static readonly int InverseProjection = Shader.PropertyToID("_PlumeInverseProjection");
        private static readonly int CameraToWorld = Shader.PropertyToID("_PlumeCameraToWorld");
        private static readonly int CellParams = Shader.PropertyToID("_PlumeCellParams");
        private static readonly int Normals = Shader.PropertyToID("_PlumeNormals");
        private static readonly int NormalsRotation = Shader.PropertyToID("_PlumeNormalsRotation");
        private static readonly int Opacity = Shader.PropertyToID("_PlumeOpacity");
        private static readonly int ObjectIdProperty = Shader.PropertyToID("_PlumeObjectId");
        private static readonly int BoundsMinProperty = Shader.PropertyToID("_PlumeBoundsMin");
        private static readonly int BoundsSizeProperty = Shader.PropertyToID("_PlumeBoundsSize");
        private static readonly int RestPositionsProperty = Shader.PropertyToID("_PlumeRestPositions");
        private static readonly int RestLayoutProperty = Shader.PropertyToID("_PlumeRestLayout");

        // Passes of PreviewDepth, PreviewNormals and SurfaceIds.
        private const int DepthColorsPass = 2;
        private const int WorldPositionPass = 3;
        private const int NormalsColorsPass = 4;
        private const int NoSurfacePass = 4;
        private const int TriangleIndexPass = 5;
        private const int RawPass = 6;
        private static readonly int RawModeProperty = Shader.PropertyToID("_PlumeRawMode");

        private readonly BufferViewSettings _settings;
        private Material _depthMaterial;
        private Material _normalsMaterial;
        private Material _idsMaterial;
        private readonly List<Renderer> _seen = new();

        // What the address view drew last, and what was drawn to describe a point, as it was then.
        private readonly List<Component> _drawn = new();
        private readonly List<Component> _described = new();

        // The object's and the triangle's ids at the point described, read back a frame or so late.
        private RenderTexture _describedIds;
        private bool _describing;

        // The vertex buffer holding the bind pose's positions of each skinned mesh, null when it cannot be read.
        // shortcut: kept for the session; release a mesh's when the replay destroys it if records get many meshes.
        private readonly Dictionary<Mesh, GraphicsBuffer> _restPositions = new();
        private GraphicsBuffer _noRestPositions;

        public BufferViewRenderer(BufferViewSettings settings)
        {
            _settings = settings;
        }

        public void Dispose()
        {
            CoreUtils.Destroy(_depthMaterial);
            CoreUtils.Destroy(_normalsMaterial);
            CoreUtils.Destroy(_idsMaterial);
            _noRestPositions?.Release();
            if (_describedIds != null)
                _describedIds.Release();
            CoreUtils.Destroy(_describedIds);
            foreach (var buffer in _restPositions.Values)
                buffer?.Release();
        }

        /// <summary>
        /// Where a depth falls on the color map, 0 its first color, 1 its last, from the depth
        /// <paramref name="range"/>.x to .y, as the depth view's shader places it.
        /// </summary>
        public static float ColormapPosition(float depth, Vector2 range, DepthScale scale)
        {
            var near = Mathf.Max(range.x, 1e-4f);
            var far = Mathf.Max(range.y, near + 1e-4f);
            return scale == DepthScale.Inverse
                ? Mathf.Clamp01((1 / depth - 1 / far) / (1 / near - 1 / far))
                : Mathf.Clamp01((depth - near) / (far - near));
        }

        /// <summary>
        /// Records in <paramref name="cmd"/> drawing the view of <paramref name="buffer"/>, the camera's buffer
        /// <see cref="CameraBuffer"/> names, on <paramref name="target"/>, of its size. The depth is in the colors of
        /// <see cref="colormap"/> from the depth <paramref name="range"/>.x to .y; where it reaches the far plane of
        /// <paramref name="camera"/>, no surface, e.g. the sky, in the farthest color. To execute at once: the settings
        /// are the materials'.
        /// </summary>
        public void DrawCameraBuffer(CommandBuffer cmd, RenderTexture target, RenderTexture buffer, Camera camera,
            Vector2 range)
        {
            cmd.SetRenderTarget(target);

            if (_settings.view == BufferView.Normals)
            {
                if (_normalsMaterial == null)
                    _normalsMaterial = CreateMaterial("Shaders/PreviewNormals");

                _normalsMaterial.SetTexture(Normals, buffer);
                // The view matrix's rotation, a rigid transform's.
                _normalsMaterial.SetMatrix(NormalsRotation,
                    _settings.viewSpaceNormals ? camera.worldToCameraMatrix : Matrix4x4.identity);
                _normalsMaterial.SetFloat(Opacity, _settings.opacity);
                cmd.DrawProcedural(Matrix4x4.identity, _normalsMaterial, NormalsColorsPass, MeshTopology.Triangles, 3);
                return;
            }

            if (_depthMaterial == null)
                _depthMaterial = CreateMaterial("Shaders/PreviewDepth");

            _depthMaterial.SetTexture(LinearDepth, buffer);
            if (_settings.view == BufferView.WorldPosition)
            {
                _depthMaterial.SetMatrix(InverseProjection, camera.projectionMatrix.inverse);
                _depthMaterial.SetMatrix(CameraToWorld, camera.cameraToWorldMatrix);
                _depthMaterial.SetVector(CellParams, new Vector4(Mathf.Max(_settings.cellSize, 1e-4f),
                    camera.farClipPlane, _settings.opacity, camera.orthographic ? 1 : 0));
                cmd.DrawProcedural(Matrix4x4.identity, _depthMaterial, WorldPositionPass, MeshTopology.Triangles, 3);
                return;
            }

            _depthMaterial.SetTexture(ColormapProperty, _settings.ColormapTexture);
            _depthMaterial.SetVector(ColorParams, new Vector4(range.x, range.y, camera.farClipPlane, _settings.opacity));
            _depthMaterial.SetFloat(InverseDepth, _settings.scale == DepthScale.Inverse ? 1 : 0);
            cmd.DrawProcedural(Matrix4x4.identity, _depthMaterial, DepthColorsPass, MeshTopology.Triangles, 3);
        }

        /// <summary>Draws the address view of what <paramref name="camera"/> sees on <paramref name="target"/>,
        /// cleared, with a depth buffer.</summary>
        public void DrawIds(RenderTexture target, Camera camera)
        {
            CollectDrawn(camera);

            // In the order of SurfaceIds' passes.
            var pass = _settings.view - BufferView.ObjectId;
            ObjectIdRenderer.Draw(target, camera.worldToCameraMatrix, camera.projectionMatrix, _drawn,
                _ => Vector4.zero, _idsMaterial, pass, SetUp);

            // Where no surface was drawn, the depth the clear left.
            var cmd = new CommandBuffer { name = "PLUME no surface" };
            cmd.SetRenderTarget(target);
            cmd.SetGlobalVector(ObjectIdProperty, new Vector4(0, _settings.opacity));
            cmd.DrawProcedural(Matrix4x4.identity, _idsMaterial, NoSurfacePass, MeshTopology.Triangles, 3);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
        }

        /// <summary>
        /// Draws the address view of what <paramref name="camera"/> sees on <paramref name="target"/>, a float target
        /// cleared to 0, as data, with 1 in A where there is a surface: the object's id and the triangle's index for
        /// the id views, the barycentric coordinates, or the position in the mesh.
        /// </summary>
        /// <returns>The components drawn, the id of each its index + 1.</returns>
        public List<Component> DrawRaw(RenderTexture target, Camera camera)
        {
            CollectDrawn(camera);
            var mode = _settings.view switch
            {
                BufferView.Barycentrics => 1,
                BufferView.LocalPosition => 2,
                _ => 0
            };
            Shader.SetGlobalFloat(RawModeProperty, mode);
            ObjectIdRenderer.Draw(target, camera.worldToCameraMatrix, camera.projectionMatrix, _drawn,
                index => new Vector4(index + 1, 0), _idsMaterial, RawPass, SetUpPositions);
            return new List<Component>(_drawn);
        }

        // The renderers, terrains and graphics the camera sees, in _drawn.
        private void CollectDrawn(Camera camera)
        {
            if (_idsMaterial == null)
            {
                _idsMaterial = CreateMaterial("Shaders/SurfaceIds");
                _noRestPositions = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 3, sizeof(float));
            }

            ObjectIdRenderer.Cull(ReplayObjects.Renderers, ReplayObjects.LodGroups, camera.worldToCameraMatrix,
                camera.projectionMatrix, r => ObjectIdRenderer.IsDrawn(r, camera), _seen);
            _drawn.Clear();
            _drawn.AddRange(_seen);
            foreach (var terrain in ReplayObjects.Terrains)
            {
                if (ObjectIdRenderer.IsDrawn(terrain, camera.cullingMask))
                    _drawn.Add(terrain);
            }

            foreach (var graphic in ReplayObjects.Graphics)
            {
                if (ObjectIdRenderer.IsDrawn(graphic, camera))
                    _drawn.Add(graphic);
            }
        }

        /// <summary>
        /// Gives <paramref name="described"/>, a frame or so later, the object at <paramref name="viewportPoint"/> of
        /// <paramref name="camera"/>, (0, 0) at bottom left, among those the address view drew last, and its triangle
        /// in the triangle view, for a tooltip. Read back without stalling the frame; nothing while a description is
        /// pending.
        /// </summary>
        public void Describe(Camera camera, Vector2 viewportPoint, Action<string> described)
        {
            if (_describing || _idsMaterial == null)
                return;

            if (_describedIds == null)
                _describedIds = new RenderTexture(2, 1, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                    { hideFlags = HideFlags.HideAndDontSave };

            _described.Clear();
            _described.AddRange(_drawn);
            var triangles = _settings.view == BufferView.TriangleId;
            var projection = ObjectIdRenderer.PixelProjection(camera, viewportPoint);
            var pixel = RenderTexture.GetTemporary(
                new RenderTextureDescriptor(1, 1, RenderTextureFormat.ARGB32, 24) { sRGB = false });
            ObjectIdRenderer.Draw(pixel, camera.worldToCameraMatrix, projection, _described,
                index => ObjectIdRenderer.EncodeId(index + 1), ObjectIdRenderer.IdMaterial, 0);
            Graphics.CopyTexture(pixel, 0, 0, 0, 0, 1, 1, _describedIds, 0, 0, 0, 0);
            if (triangles)
            {
                ObjectIdRenderer.Draw(pixel, camera.worldToCameraMatrix, projection, _described, _ => Vector4.zero,
                    _idsMaterial, TriangleIndexPass);
                Graphics.CopyTexture(pixel, 0, 0, 0, 0, 1, 1, _describedIds, 0, 0, 1, 0);
            }

            RenderTexture.ReleaseTemporary(pixel);
            _describing = true;
            AsyncGPUReadback.Request(_describedIds, 0, request =>
            {
                _describing = false;
                if (!request.hasError && ReplayObjects.IsAvailable)
                    described(Description(request.GetData<Color32>(), triangles));
            });
        }

        private string Description(Unity.Collections.NativeArray<Color32> ids, bool triangles)
        {
            var index = ObjectIdRenderer.DecodeId(ids[0]) - 1;
            var drawn = index >= 0 && index < _described.Count ? _described[index] : null;
            if (drawn == null)
                return "No surface";

            var guid = ReplayObjects.GetRecordIdentifier(drawn.gameObject);
            var name = ReplayObjects.Catalog.TryGet(guid, out var info) ? info.Name : drawn.gameObject.name;
            var triangle = ObjectIdRenderer.DecodeId(ids[1]);
            return triangles && triangle > 0 ? $"{name} · triangle {triangle - 1}" : name;
        }

        // The object's seed, the same in every session; for its positions, its mesh's bounds and the bind pose of a
        // skinned mesh, whose drawn positions are skinned.
        private void SetUp(CommandBuffer cmd, Component drawn)
        {
            var seed = ReplayObjects.GetRecordIdentifier(drawn.gameObject).GetHashCode() & 0xFFFFFF;
            cmd.SetGlobalVector(ObjectIdProperty, new Vector4(seed, _settings.opacity));
            if (_settings.view == BufferView.LocalPosition)
                SetUpPositions(cmd, drawn);
        }

        // For the passes reading the mesh's positions: the raw one, whatever the view, and the position view's.
        private void SetUpPositions(CommandBuffer cmd, Component drawn)
        {
            Mesh mesh = null;
            var bounds = drawn switch
            {
                Terrain terrain => terrain.terrainData.bounds,
                Graphic graphic => new Bounds(graphic.rectTransform.rect.center, graphic.rectTransform.rect.size),
                SkinnedMeshRenderer { sharedMesh: { } skinned } => (mesh = skinned).bounds,
                MeshRenderer when drawn.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null =>
                    filter.sharedMesh.bounds,
                _ => ((Renderer)drawn).localBounds
            };
            cmd.SetGlobalVector(BoundsMinProperty, bounds.min);
            cmd.SetGlobalVector(BoundsSizeProperty, Vector3.Max(bounds.size, Vector3.one * 1e-6f));

            var rest = mesh != null ? RestPositions(mesh) : null;
            cmd.SetGlobalBuffer(RestPositionsProperty, rest ?? _noRestPositions);
            cmd.SetGlobalVector(RestLayoutProperty, new Vector4(
                rest == null ? 0 : mesh.GetVertexBufferStride(mesh.GetVertexAttributeStream(VertexAttribute.Position)),
                rest == null ? 0 : mesh.GetVertexAttributeOffset(VertexAttribute.Position),
                rest == null ? 0 : 1, _settings.metricStripes ? 1 : 0));
        }

        // Read by vertex index: skinning keeps the order of the vertices.
        private GraphicsBuffer RestPositions(Mesh mesh)
        {
            if (_restPositions.TryGetValue(mesh, out var buffer))
                return buffer;

            if (mesh.HasVertexAttribute(VertexAttribute.Position) &&
                mesh.GetVertexAttributeFormat(VertexAttribute.Position) == VertexAttributeFormat.Float32)
            {
                mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
                buffer = mesh.GetVertexBuffer(mesh.GetVertexAttributeStream(VertexAttribute.Position));
            }

            return _restPositions[mesh] = buffer;
        }

        private static Material CreateMaterial(string path) =>
            new(Resources.Load<Shader>(path)) { hideFlags = HideFlags.HideAndDontSave };
    }
}
