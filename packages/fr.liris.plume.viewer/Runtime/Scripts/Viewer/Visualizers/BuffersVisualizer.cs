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

    /// <summary>What the <see cref="BuffersVisualizer"/> shows, as a draw mode of Unity's scene view.</summary>
    public enum BufferView
    {
        Depth,
        [InspectorName("Object ID")] ObjectId,
        [InspectorName("Triangle ID")] TriangleId,
        Barycentrics
    }

    /// <summary>
    /// A buffer of what each preview camera sees, drawn over every preview by a <see cref="BuffersOverlay"/>: the
    /// depth the camera rendered, in the colors of a color map, from <see cref="near"/> to <see cref="far"/> or the
    /// nearest and farthest surfaces in view; or the parts of the address of the surface each pixel shows, as the
    /// heatmaps attach heat to surfaces: its object, in a color of its own, the triangle of the mesh
    /// <see cref="ObjectIdRenderer"/> draws, in a color of its own, or the barycentric coordinates in it, as RGB.
    /// Triangles and barycentric coordinates stay on the surface a skinned mesh deforms.
    /// </summary>
    public class BuffersVisualizer : Visualizer
    {
        private static readonly int LinearDepth = Shader.PropertyToID("_PlumeLinearDepth");
        private static readonly int Colormap = Shader.PropertyToID("_PlumeColormap");
        private static readonly int ColorParams = Shader.PropertyToID("_PlumeColorParams");
        private static readonly int ObjectIdProperty = Shader.PropertyToID("_PlumeObjectId");

        // Passes of SurfaceIds.
        private const int TriangleIndexPass = 3;
        private static readonly Color Sky = new(0.12f, 0.12f, 0.12f);

        /// <summary>The visualizer the previews show, null when there is none.</summary>
        public static BuffersVisualizer Instance { get; private set; }

        [NonSerialized] public BufferView view = BufferView.Depth;
        [NonSerialized] public DepthColormap colormap = DepthColormap.Viridis;
        [NonSerialized] public bool autoRange = true;
        [NonSerialized] public float near = 0.1f;
        [NonSerialized] public float far = 20f;
        [NonSerialized] public float opacity = 1f;

        /// <summary>Whether the view is drawn from the camera's own buffers, rather than by drawing the surfaces again.
        /// </summary>
        public bool ReadsCameraBuffers => view == BufferView.Depth;

        public bool IsShown => isEnabled && player.IsRecordLoaded && ReplayObjects.IsAvailable &&
                               (!ReadsCameraBuffers || PreviewDepth.Unavailability == null);

        /// <summary>The colors of <see cref="colormap"/>, nearest first, in a texture one texel high.</summary>
        public Texture2D ColormapTexture =>
            Resources.Load<Texture2D>($"Textures/Colormaps/{colormap.ToString().ToLowerInvariant()}");

        private Material _depthMaterial;
        private Material _idsMaterial;
        private readonly List<Renderer> _seen = new();

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;

            Destroy(_depthMaterial);
            Destroy(_idsMaterial);
        }

        /// <summary>
        /// Records in <paramref name="cmd"/> drawing <paramref name="depth"/>, linear eye depth, in the colors of
        /// <see cref="colormap"/> on <paramref name="target"/>, of its size, from the depth <paramref name="range"/>.x
        /// to .y. Where the depth reaches <paramref name="cameraFar"/>, no surface, e.g. the sky, in the farthest color.
        /// To execute at once: the settings are the material's.
        /// </summary>
        public void DrawDepth(CommandBuffer cmd, RenderTexture target, RenderTexture depth, Vector2 range,
            float cameraFar)
        {
            if (_depthMaterial == null)
                _depthMaterial = CreateMaterial("Shaders/PreviewDepth");

            _depthMaterial.SetTexture(LinearDepth, depth);
            _depthMaterial.SetTexture(Colormap, ColormapTexture);
            _depthMaterial.SetVector(ColorParams, new Vector4(range.x, range.y, cameraFar, opacity));

            cmd.SetRenderTarget(target);
            cmd.DrawProcedural(Matrix4x4.identity, _depthMaterial, 2, MeshTopology.Triangles, 3);
        }

        /// <summary>Draws the address view of what <paramref name="camera"/> sees on <paramref name="target"/>,
        /// cleared, with a depth buffer.</summary>
        public void DrawIds(RenderTexture target, Camera camera)
        {
            if (_idsMaterial == null)
                _idsMaterial = CreateMaterial("Shaders/SurfaceIds");

            ObjectIdRenderer.Cull(ReplayObjects.Renderers, ReplayObjects.LodGroups, camera.worldToCameraMatrix,
                camera.projectionMatrix, r => ObjectIdRenderer.IsDrawn(r, camera), _seen);
            var sky = view == BufferView.ObjectId ? Sky : Color.clear;
            if (QualitySettings.activeColorSpace == ColorSpace.Linear)
                sky = sky.linear;
            sky.a *= opacity;

            ObjectIdRenderer.Draw(target, camera.worldToCameraMatrix, camera.projectionMatrix, _seen,
                _ => Vector4.zero, _idsMaterial, (int)view - (int)BufferView.ObjectId, ReplayObjects.Terrains,
                camera.cullingMask, SetUp, sky);
        }

        /// <summary>The object at <paramref name="viewportPoint"/> of <paramref name="camera"/>, (0, 0) at bottom left,
        /// and its triangle in the triangle view, for a tooltip.</summary>
        // shortcut: picks with synchronous reads of a pixel, a stall a few times a second while hovering; read the
        // drawn ids back asynchronously if it shows.
        public string Describe(Camera camera, Vector2 viewportPoint)
        {
            var r = ObjectIdRenderer.Pick(camera, viewportPoint, ReplayObjects.Renderers);
            if (r == null)
                return "Sky (no object)";

            var guid = ReplayObjects.GetRecordIdentifier(r.gameObject);
            var name = ReplayObjects.Catalog.TryGet(guid, out var info) ? info.Name : r.gameObject.name;
            if (view != BufferView.TriangleId)
                return name;

            var pixel = ObjectIdRenderer.ReadPixel(camera, viewportPoint, r, _idsMaterial, TriangleIndexPass);
            var index = pixel.r | pixel.g << 8 | pixel.b << 16;
            return index > 0 ? $"{name} · triangle {index - 1}" : name;
        }

        // The object's seed, the same in every session.
        private void SetUp(CommandBuffer cmd, Component drawn)
        {
            var seed = ReplayObjects.GetRecordIdentifier(drawn.gameObject).GetHashCode() & 0xFFFFFF;
            cmd.SetGlobalVector(ObjectIdProperty, new Vector4(seed, opacity));
        }

        private static Material CreateMaterial(string path) =>
            new(Resources.Load<Shader>(path)) { hideFlags = HideFlags.HideAndDontSave };
    }
}
