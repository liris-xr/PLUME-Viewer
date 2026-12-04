using System;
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

    /// <summary>
    /// The depth each preview camera sees, in the colors of a color map, drawn over every preview by a
    /// <see cref="DepthOverlay"/>: from <see cref="near"/> to <see cref="far"/>, or the nearest and farthest surfaces
    /// in view.
    /// </summary>
    public class DepthVisualizer : Visualizer
    {
        private static readonly int LinearDepth = Shader.PropertyToID("_PlumeLinearDepth");
        private static readonly int Colormap = Shader.PropertyToID("_PlumeColormap");
        private static readonly int ColorParams = Shader.PropertyToID("_PlumeColorParams");

        /// <summary>The visualizer the previews show, null when there is none.</summary>
        public static DepthVisualizer Instance { get; private set; }

        [NonSerialized] public DepthColormap colormap = DepthColormap.Viridis;
        [NonSerialized] public bool autoRange = true;
        [NonSerialized] public float near = 0.1f;
        [NonSerialized] public float far = 20f;
        [NonSerialized] public float opacity = 1f;

        public bool IsShown => isEnabled && player.IsRecordLoaded && PreviewDepth.Unavailability == null;

        /// <summary>The colors of <see cref="colormap"/>, nearest first, in a texture one texel high.</summary>
        public Texture2D ColormapTexture =>
            Resources.Load<Texture2D>($"Textures/Colormaps/{colormap.ToString().ToLowerInvariant()}");

        private Material _material;

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;

            Destroy(_material);
        }

        /// <summary>
        /// Records in <paramref name="cmd"/> drawing <paramref name="depth"/>, linear eye depth, in the colors of
        /// <see cref="colormap"/> on <paramref name="target"/>, of its size, from the depth <paramref name="range"/>.x
        /// to .y. Where the depth reaches <paramref name="cameraFar"/>, no surface, e.g. the sky, in the farthest color.
        /// To execute at once: the settings are the material's.
        /// </summary>
        public void DrawOverlay(CommandBuffer cmd, RenderTexture target, RenderTexture depth, Vector2 range,
            float cameraFar)
        {
            if (_material == null)
                _material = new Material(Resources.Load<Shader>("Shaders/PreviewDepth"))
                    { hideFlags = HideFlags.HideAndDontSave };

            _material.SetTexture(LinearDepth, depth);
            _material.SetTexture(Colormap, ColormapTexture);
            _material.SetVector(ColorParams, new Vector4(range.x, range.y, cameraFar, opacity));

            cmd.SetRenderTarget(target);
            cmd.DrawProcedural(Matrix4x4.identity, _material, 2, MeshTopology.Triangles, 3);
        }
    }
}
