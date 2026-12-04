using System;
using System.Collections.Generic;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>Perceptually uniform color maps, from matplotlib's published tables, and Google's turbo.</summary>
    public enum DepthColormap
    {
        Viridis,
        Inferno,
        Magma,
        Plasma,
        Turbo
    }

    /// <summary>How the depth spreads over the color map.</summary>
    public enum DepthScale
    {
        /// <summary>The inverse of the depth, as depth maps of the literature: detail near the camera, whose
        /// surfaces get the last color.</summary>
        Inverse,

        /// <summary>The depth: distances read directly, the nearest surfaces in the first color.</summary>
        Linear
    }

    /// <summary>What the <see cref="BuffersVisualizer"/> shows, as a draw mode of Unity's scene view.</summary>
    public enum BufferView
    {
        Depth,
        Normals,
        [InspectorName("World position")] WorldPosition,
        [InspectorName("Object ID")] ObjectId,
        [InspectorName("Triangle ID")] TriangleId,
        Barycentrics,
        [InspectorName("Local position")] LocalPosition
    }

    /// <summary>
    /// A buffer of what each preview camera sees, drawn over every preview by a <see cref="BuffersOverlay"/>. From the
    /// camera's own buffers: the depth, in the colors of a color map, from <see cref="near"/> to <see cref="far"/> or
    /// the nearest and farthest surfaces in view; the shading normals; the world positions, in a grid of cells. Or, by
    /// drawing the surfaces as <see cref="ObjectIdRenderer"/> does, the address by which the heatmaps attach heat to a
    /// surface: its object, its triangle, the barycentric coordinates in it, each in colors, and the position in the
    /// object's mesh. Triangles, barycentric coordinates and positions stay on the surface a skinned mesh deforms.
    /// </summary>
    public class BuffersVisualizer : Visualizer
    {
        private static readonly int LinearDepth = Shader.PropertyToID("_PlumeLinearDepth");
        private static readonly int Colormap = Shader.PropertyToID("_PlumeColormap");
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

        /// <summary>The visualizer the previews show, null when there is none.</summary>
        public static BuffersVisualizer Instance { get; private set; }

        [NonSerialized] public BufferView view = BufferView.Depth;
        [NonSerialized] public DepthColormap colormap = DepthColormap.Viridis;
        [NonSerialized] public DepthScale scale = DepthScale.Inverse;
        [NonSerialized] public bool autoRange = true;
        [NonSerialized] public float near = 0.1f;
        [NonSerialized] public float far = 20f;
        [NonSerialized] public bool viewSpaceNormals;
        [NonSerialized] public float cellSize = 1f;
        [NonSerialized] public bool metricStripes;
        [NonSerialized] public float opacity = 1f;

        /// <summary>The buffer of the camera the view is drawn from, null when it draws the surfaces again.</summary>
        public PreviewBufferKind? CameraBuffer => view switch
        {
            BufferView.Depth or BufferView.WorldPosition => PreviewBufferKind.Depth,
            BufferView.Normals => PreviewBufferKind.Normals,
            _ => null
        };

        public bool IsShown => isEnabled && player.IsRecordLoaded && ReplayObjects.IsAvailable &&
                               (CameraBuffer == null || PreviewBuffer.Unavailability == null);

        /// <summary>The colors of <see cref="colormap"/>, from the first to the last, in a texture one texel high.
        /// </summary>
        public Texture2D ColormapTexture =>
            Resources.Load<Texture2D>($"Textures/Colormaps/{colormap.ToString().ToLowerInvariant()}");

        private Material _depthMaterial;
        private Material _normalsMaterial;
        private Material _idsMaterial;
        private readonly List<Renderer> _seen = new();

        // The vertex buffer holding the bind pose's positions of each skinned mesh, null when it cannot be read.
        // shortcut: kept for the session; release a mesh's when the replay destroys it if records get many meshes.
        private readonly Dictionary<Mesh, GraphicsBuffer> _restPositions = new();
        private GraphicsBuffer _noRestPositions;

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;

            Destroy(_depthMaterial);
            Destroy(_normalsMaterial);
            Destroy(_idsMaterial);
            _noRestPositions?.Release();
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

            if (view == BufferView.Normals)
            {
                if (_normalsMaterial == null)
                    _normalsMaterial = CreateMaterial("Shaders/PreviewNormals");

                _normalsMaterial.SetTexture(Normals, buffer);
                // The view matrix's rotation, a rigid transform's.
                _normalsMaterial.SetMatrix(NormalsRotation,
                    viewSpaceNormals ? camera.worldToCameraMatrix : Matrix4x4.identity);
                _normalsMaterial.SetFloat(Opacity, opacity);
                cmd.DrawProcedural(Matrix4x4.identity, _normalsMaterial, NormalsColorsPass, MeshTopology.Triangles, 3);
                return;
            }

            if (_depthMaterial == null)
                _depthMaterial = CreateMaterial("Shaders/PreviewDepth");

            _depthMaterial.SetTexture(LinearDepth, buffer);
            if (view == BufferView.WorldPosition)
            {
                _depthMaterial.SetMatrix(InverseProjection, camera.projectionMatrix.inverse);
                _depthMaterial.SetMatrix(CameraToWorld, camera.cameraToWorldMatrix);
                _depthMaterial.SetVector(CellParams, new Vector4(Mathf.Max(cellSize, 1e-4f), camera.farClipPlane,
                    opacity, camera.orthographic ? 1 : 0));
                cmd.DrawProcedural(Matrix4x4.identity, _depthMaterial, WorldPositionPass, MeshTopology.Triangles, 3);
                return;
            }

            _depthMaterial.SetTexture(Colormap, ColormapTexture);
            _depthMaterial.SetVector(ColorParams, new Vector4(range.x, range.y, camera.farClipPlane, opacity));
            _depthMaterial.SetFloat(InverseDepth, scale == DepthScale.Inverse ? 1 : 0);
            cmd.DrawProcedural(Matrix4x4.identity, _depthMaterial, DepthColorsPass, MeshTopology.Triangles, 3);
        }

        /// <summary>Draws the address view of what <paramref name="camera"/> sees on <paramref name="target"/>,
        /// cleared, with a depth buffer.</summary>
        public void DrawIds(RenderTexture target, Camera camera)
        {
            if (_idsMaterial == null)
            {
                _idsMaterial = CreateMaterial("Shaders/SurfaceIds");
                _noRestPositions = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 3, sizeof(float));
            }

            ObjectIdRenderer.Cull(ReplayObjects.Renderers, ReplayObjects.LodGroups, camera.worldToCameraMatrix,
                camera.projectionMatrix, r => ObjectIdRenderer.IsDrawn(r, camera), _seen);
            // In the order of SurfaceIds' passes.
            var pass = view - BufferView.ObjectId;
            ObjectIdRenderer.Draw(target, camera.worldToCameraMatrix, camera.projectionMatrix, _seen,
                _ => Vector4.zero, _idsMaterial, pass, ReplayObjects.Terrains, camera.cullingMask, SetUp);

            // Where no surface was drawn, the depth the clear left.
            var cmd = new CommandBuffer { name = "PLUME no surface" };
            cmd.SetRenderTarget(target);
            cmd.SetGlobalVector(ObjectIdProperty, new Vector4(0, opacity));
            cmd.DrawProcedural(Matrix4x4.identity, _idsMaterial, NoSurfacePass, MeshTopology.Triangles, 3);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
        }

        /// <summary>The object at <paramref name="viewportPoint"/> of <paramref name="camera"/>, (0, 0) at bottom left,
        /// and its triangle in the triangle view, for a tooltip.</summary>
        // shortcut: picks with synchronous reads of a pixel, a stall a few times a second while hovering; read the
        // drawn ids back asynchronously if it shows.
        public string Describe(Camera camera, Vector2 viewportPoint)
        {
            var r = ObjectIdRenderer.Pick(camera, viewportPoint, ReplayObjects.Renderers);
            if (r == null)
                return "No surface";

            var guid = ReplayObjects.GetRecordIdentifier(r.gameObject);
            var name = ReplayObjects.Catalog.TryGet(guid, out var info) ? info.Name : r.gameObject.name;
            if (view != BufferView.TriangleId)
                return name;

            var pixel = ObjectIdRenderer.ReadPixel(camera, viewportPoint, r, _idsMaterial, TriangleIndexPass);
            var index = pixel.r | pixel.g << 8 | pixel.b << 16;
            return index > 0 ? $"{name} · triangle {index - 1}" : name;
        }

        // The object's seed, the same in every session; for its positions, its mesh's bounds and the bind pose of a
        // skinned mesh, whose drawn positions are skinned.
        private void SetUp(CommandBuffer cmd, Component drawn)
        {
            var seed = ReplayObjects.GetRecordIdentifier(drawn.gameObject).GetHashCode() & 0xFFFFFF;
            cmd.SetGlobalVector(ObjectIdProperty, new Vector4(seed, opacity));
            if (view != BufferView.LocalPosition)
                return;

            Mesh mesh = null;
            var bounds = drawn switch
            {
                Terrain terrain => terrain.terrainData.bounds,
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
                rest == null ? 0 : 1, metricStripes ? 1 : 0));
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
