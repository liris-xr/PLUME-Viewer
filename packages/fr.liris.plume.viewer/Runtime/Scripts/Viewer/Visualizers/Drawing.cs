using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// What a visualizer draws in every viewport (its <see cref="Visualizer.Draw"/>), kept until its next update. Lines,
    /// points, labels and rings are the viewports' annotations (see <see cref="Annotations"/>): lines in the render,
    /// hidden by its geometry, labels and rings over it. Meshes, the visualizer's own objects and custom parts are drawn
    /// into its layer's image, over the render, in the order added.
    /// </summary>
    public sealed class Drawing
    {
        private readonly List<(Vector3[] Points, Color[] Colors, float Width, bool Dotted)> _lines = new();
        private readonly List<(Vector3 Point, string Text)> _labels = new();
        private readonly List<(Vector3 Center, float AngularRadius)> _rings = new();
        private readonly List<Action<DrawTarget>> _imageParts = new();

        /// <summary>A line through <paramref name="points"/>, a ribbon <paramref name="width"/> metres wide facing the
        /// camera, in one color (in sRGB, its alpha its opacity).</summary>
        public void Line(IReadOnlyList<Vector3> points, Color color, float width = 0.01f, bool dotted = false)
        {
            var colors = new Color[points.Count];
            Array.Fill(colors, color);
            Line(points, colors, width, dotted);
        }

        /// <summary>A line through <paramref name="points"/> in the color of each.</summary>
        /// <exception cref="ArgumentException">Not one color per point.</exception>
        public void Line(IReadOnlyList<Vector3> points, IReadOnlyList<Color> colors, float width = 0.01f,
            bool dotted = false)
        {
            if (colors.Count != points.Count)
                throw new ArgumentException("One color per point.", nameof(colors));

            _lines.Add((ToArray(points), ToArray(colors), width, dotted));
        }

        /// <summary>A square marker at <paramref name="position"/>, <paramref name="size"/> metres wide, facing the
        /// camera.</summary>
        public void Point(Vector3 position, Color color, float size = 0.02f) =>
            _lines.Add((new[] { position }, new[] { color }, size, false));

        /// <summary><paramref name="text"/> above <paramref name="position"/>.</summary>
        public void Label(Vector3 position, string text) => _labels.Add((position, text));

        /// <summary>A white ring around <paramref name="center"/>, its radius the angle
        /// <paramref name="angularRadius"/>, in degrees, as each camera sees it at the centre of its view.</summary>
        public void Ring(Vector3 center, float angularRadius) => _rings.Add((center, angularRadius));

        /// <summary><paramref name="mesh"/> placed by <paramref name="matrix"/>, drawn with a pass of
        /// <paramref name="material"/> into the layer's image, in front of the render (no depth test against it).
        /// </summary>
        public void Mesh(Mesh mesh, Matrix4x4 matrix, Material material, int pass = 0,
            MaterialPropertyBlock properties = null) => _imageParts.Add(target =>
        {
            var cmd = new CommandBuffer { name = "PLUME visualizer mesh" };
            cmd.SetRenderTarget(target.Image);
            cmd.SetViewProjectionMatrices(target.Camera.worldToCameraMatrix, target.Camera.projectionMatrix);
            cmd.DrawMesh(mesh, matrix, material, 0, pass, properties);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
        });

        /// <summary>
        /// A part drawn by the visualizer itself, for each viewport, every frame: into its layer's own image, after
        /// the parts added before it (clearing the image clears them), the image then drawn over the layers below; it
        /// may also add rings and labels for that viewport's camera. Camera-dependent work, e.g. what a camera sees,
        /// goes here.
        /// </summary>
        public void Custom(Action<DrawTarget> draw) => _imageParts.Add(draw);

        /// <summary>Whether it draws into its layer's image.</summary>
        internal bool HasImage => _imageParts.Count > 0;

        /// <summary>Forgets everything drawn.</summary>
        internal void Clear()
        {
            _lines.Clear();
            _labels.Clear();
            _rings.Clear();
            _imageParts.Clear();
        }

        /// <summary>Adds the lines, points, labels and rings to a viewport's annotations, for this frame.</summary>
        internal void Annotate(Annotations annotations)
        {
            foreach (var (points, colors, width, dotted) in _lines)
                annotations.AddLine(points, colors, width, dotted);
            foreach (var (point, text) in _labels)
                annotations.AddLabel(point, text);
            foreach (var (center, angularRadius) in _rings)
                annotations.AddRing(center, angularRadius);
        }

        /// <summary>Draws the meshes and custom parts, in the order added, into <paramref name="target"/>'s image.
        /// </summary>
        internal void DrawImage(DrawTarget target)
        {
            foreach (var part in _imageParts)
                part(target);
        }

        private static T[] ToArray<T>(IReadOnlyList<T> list)
        {
            var array = new T[list.Count];
            for (var i = 0; i < array.Length; i++)
                array[i] = list[i];
            return array;
        }
    }

    /// <summary>Where a custom part of a <see cref="Drawing"/> draws, for one viewport.</summary>
    public readonly struct DrawTarget
    {
        internal DrawTarget(Camera camera, RenderTexture image, Annotations annotations)
        {
            Camera = camera;
            Image = image;
            Annotations = annotations;
        }

        /// <summary>The viewport's camera, about to render.</summary>
        public Camera Camera { get; }

        /// <summary>The layer's image, the size the render is shown at, its alpha its opacity.</summary>
        public RenderTexture Image { get; }

        /// <summary>The viewport's annotations, for this frame.</summary>
        public Annotations Annotations { get; }
    }
}
