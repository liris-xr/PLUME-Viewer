using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer
{
    /// <summary>
    /// What a visualizer draws in every viewport (its <see cref="Visualizer.Draw"/>), kept until its next update.
    /// Lines, points, discs, cones, labels and rings are the viewports' annotations (see <see cref="Annotations"/>),
    /// antialiased, over whatever the viewport shows: lines, points, discs and cones hidden or dimmed behind the
    /// render's geometry, labels and rings over it. Meshes, the visualizer's own objects and custom parts are drawn into its
    /// layer's image, over the render, in the order added, under the lines and discs.
    /// </summary>
    public sealed class Drawing
    {
        private readonly List<(Vector3[] Points, Color[] Colors, float Width, bool Dotted)> _lines = new();

        private readonly List<(Vector3[] Points, Color[] Colors, float Pixels, Color Outline, Occlusion Occlusion)>
            _screenLines = new();

        private readonly List<(Vector3 Center, Vector3 Normal, float Radius, Color Fill, Color Outline,
            Occlusion Occlusion)> _discs = new();

        private readonly List<(Vector3 Apex, Vector3 BaseCentre, float Radius, Color Color, Occlusion Occlusion)>
            _cones = new();

        private readonly List<(Vector3 Point, string Text, string Details)> _labels = new();
        private readonly List<(Vector3 Center, float AngularRadius)> _rings = new();
        private readonly List<Action<DrawTarget>> _imageParts = new();

        // The lines' copies of their points and colors, reused from one update to the next: a visualizer drawing as
        // much every frame allocates nothing.
        private readonly Arrays<Vector3> _points = new();
        private readonly Arrays<Color> _colors = new();

        /// <summary>A line through <paramref name="points"/>, <paramref name="width"/> metres wide, in one color (in
        /// sRGB, its alpha its opacity), hidden behind the render's geometry.</summary>
        public void Line(IReadOnlyList<Vector3> points, Color color, float width = 0.01f, bool dotted = false)
        {
            _lines.Add((_points.Copy(points), _colors.Filled(points.Count, color), width, dotted));
        }

        /// <summary>A line through <paramref name="points"/> in the color of each.</summary>
        /// <exception cref="ArgumentException">Not one color per point.</exception>
        public void Line(IReadOnlyList<Vector3> points, IReadOnlyList<Color> colors, float width = 0.01f,
            bool dotted = false)
        {
            if (colors.Count != points.Count)
                throw new ArgumentException("One color per point.", nameof(colors));

            _lines.Add((_points.Copy(points), _colors.Copy(colors), width, dotted));
        }

        /// <summary>A round marker at <paramref name="position"/>, <paramref name="size"/> metres wide.</summary>
        public void Point(Vector3 position, Color color, float size = 0.02f) =>
            _lines.Add((_points.Filled(1, position), _colors.Filled(1, color), size, false));

        /// <summary>A line through <paramref name="points"/>, <paramref name="pixels"/> wide on screen whatever its
        /// distance, in one color (in sRGB, its alpha its opacity), with an <paramref name="outline"/> on each side,
        /// none when clear, e.g. black for it to stand out on any background.</summary>
        public void ScreenLine(IReadOnlyList<Vector3> points, Color color, float pixels = 2, Color outline = default,
            Occlusion occlusion = Occlusion.Dimmed)
        {
            _screenLines.Add((_points.Copy(points), _colors.Filled(points.Count, color), pixels, outline, occlusion));
        }

        /// <summary>A line through <paramref name="points"/> in the color of each, <paramref name="pixels"/> wide on
        /// screen.</summary>
        /// <exception cref="ArgumentException">Not one color per point.</exception>
        public void ScreenLine(IReadOnlyList<Vector3> points, IReadOnlyList<Color> colors, float pixels = 2,
            Color outline = default, Occlusion occlusion = Occlusion.Dimmed)
        {
            if (colors.Count != points.Count)
                throw new ArgumentException("One color per point.", nameof(colors));

            _screenLines.Add((_points.Copy(points), _colors.Copy(colors), pixels, outline, occlusion));
        }

        /// <summary>A disc of <paramref name="radius"/> metres around <paramref name="center"/>, facing
        /// <paramref name="normal"/>, e.g. lying on a surface: filled with <paramref name="fill"/> (in sRGB, its alpha
        /// its opacity, clear for a ring), with an <paramref name="outline"/> outside it, none when clear.</summary>
        public void Disc(Vector3 center, Vector3 normal, float radius, Color fill, Color outline = default,
            Occlusion occlusion = Occlusion.Dimmed) =>
            _discs.Add((center, normal, radius, fill, outline, occlusion));

        /// <summary>A cone from <paramref name="apex"/> to a base of <paramref name="radius"/> metres around
        /// <paramref name="baseCentre"/>, filled with <paramref name="color"/> (in sRGB, its alpha its opacity), e.g.
        /// a field of view: from its apex, widening to its base, drawn round, facing the camera.</summary>
        public void Cone(Vector3 apex, Vector3 baseCentre, float radius, Color color,
            Occlusion occlusion = Occlusion.Dimmed) => _cones.Add((apex, baseCentre, radius, color, occlusion));

        /// <summary><paramref name="text"/> above <paramref name="position"/>; moved aside where it would overlap
        /// another label. Hovered, it shows <paramref name="details"/> under it, unless null.</summary>
        public void Label(Vector3 position, string text, string details = null) =>
            _labels.Add((position, text, details));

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
            _screenLines.Clear();
            _discs.Clear();
            _cones.Clear();
            _labels.Clear();
            _rings.Clear();
            _imageParts.Clear();
            _points.Reuse();
            _colors.Reuse();
        }

        /// <summary>Adds the cones, lines, points, discs, labels and rings to a viewport's annotations, for this frame.
        /// </summary>
        internal void Annotate(Annotations annotations)
        {
            // First: under the lines, e.g. a ray along a cone.
            foreach (var (apex, baseCentre, radius, color, occlusion) in _cones)
                annotations.AddCone(apex, baseCentre, radius, color, occlusion);
            foreach (var (points, colors, width, dotted) in _lines)
                annotations.AddLine(points, colors, width, dotted);
            foreach (var (points, colors, pixels, outline, occlusion) in _screenLines)
                annotations.AddScreenLine(points, colors, pixels, outline, occlusion);
            foreach (var (center, normal, radius, fill, outline, occlusion) in _discs)
                annotations.AddDisc(center, normal, radius, fill, outline, occlusion);
            foreach (var (point, text, details) in _labels)
                annotations.AddLabel(point, text, details);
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

        // Arrays handed out since the last Reuse, then handed out again, by length.
        private sealed class Arrays<T>
        {
            private readonly Dictionary<int, Stack<T[]>> _free = new();
            private readonly List<T[]> _used = new();

            public T[] Copy(IReadOnlyList<T> list)
            {
                var array = Get(list.Count);
                for (var i = 0; i < array.Length; i++)
                    array[i] = list[i];
                return array;
            }

            public T[] Filled(int length, T value)
            {
                var array = Get(length);
                Array.Fill(array, value);
                return array;
            }

            public void Reuse()
            {
                foreach (var array in _used)
                {
                    if (!_free.TryGetValue(array.Length, out var free))
                        _free[array.Length] = free = new Stack<T[]>();
                    free.Push(array);
                }

                _used.Clear();
            }

            private T[] Get(int length)
            {
                var array = _free.TryGetValue(length, out var free) && free.Count > 0 ? free.Pop() : new T[length];
                _used.Add(array);
                return array;
            }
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
