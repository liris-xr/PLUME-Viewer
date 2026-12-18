using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer
{
    /// <summary>
    /// Where the values of a receiver's mesh are baked for display, those of the grid or of points: a Mesh Color Texture
    /// (Yuksel, "Mesh Color Textures", HPG 2017), a patch per triangle and level in one texture, each a lattice of
    /// texels over the triangle (see <c>MeshColors.cginc</c>), so that the display costs a filtered texture read and
    /// gets hardware bilinear filtering and levels for far views, with no seam inside a patch nor bleeding between
    /// patches. Independent of the mesh's UVs (often tiled, overlapping, mirrored or missing): the display finds a
    /// fragment's triangle by its primitive id and its weights in it by its position in the rest pose, so the mesh is
    /// neither changed nor given an attribute, and the bake follows it as it deforms. Made once per sampled mesh from
    /// its geometry; a set's values are baked into a texture of their own (see <see cref="Bake"/>).
    /// </summary>
    internal sealed class MeshColorLayout : IDisposable
    {
        internal const string Kernels = "Shaders/MeshColorBake";
        private const int GroupSize = 64;

        private static readonly int PatchesProperty = Shader.PropertyToID("patches");
        private static readonly int WorkProperty = Shader.PropertyToID("work");
        private static readonly int WorkStartProperty = Shader.PropertyToID("work_start");
        private static readonly int WorkCountProperty = Shader.PropertyToID("work_count");
        private static readonly int PointCountProperty = Shader.PropertyToID("point_count");
        private static readonly int TexelsProperty = Shader.PropertyToID("texels");
        private static readonly int TexelsWidthProperty = Shader.PropertyToID("texels_width");
        private static readonly int TexelCountProperty = Shader.PropertyToID("texel_count");
        private static readonly int TextureOutProperty = Shader.PropertyToID("texture_out");
        private static readonly int TrianglesDisplayProperty = Shader.PropertyToID("mesh_color_triangles");
        private static readonly int PatchesDisplayProperty = Shader.PropertyToID("mesh_color_patches");
        private static readonly int TextureDisplayProperty = Shader.PropertyToID("mesh_color_texture");
        private static readonly int TextureSizeProperty = Shader.PropertyToID("mesh_color_texture_size");

        private static ComputeShader _shader;

        /// <summary>A patch: its origin, x | y &lt;&lt; 16, and its resolution, | 1 &lt;&lt; 31 when flipped.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct Patch
        {
            public uint Origin;
            public uint Resolution;

            public int R => (int)(Resolution & 0x7FFFFFFFu);
            public bool Flipped => Resolution >> 31 != 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Triangle
        {
            public Vector3 Origin;
            public Vector3 D0;
            public Vector3 D1;
            public uint FirstPatch;
            public uint Levels;
            public float TexelSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WorkItem
        {
            public uint Patch;
            public uint Triangle;
            public uint FirstPoint;
        }

        /// <summary>The patches of each triangle, from its finest level: those of triangle t start at
        /// <c>FirstPatch[t]</c>, one per level.</summary>
        internal readonly struct Packing
        {
            public readonly Patch[] Patches;
            public readonly int[] FirstPatch;
            public readonly int[] Levels;
            public readonly int Width;
            public readonly int Height;

            public Packing(Patch[] patches, int[] firstPatch, int[] levels, int width, int height)
            {
                Patches = patches;
                FirstPatch = firstPatch;
                Levels = levels;
                Width = width;
                Height = height;
            }
        }

        private readonly Packing _packing;
        private readonly GraphicsBuffer _triangles;
        private readonly GraphicsBuffer _patches;
        private readonly GraphicsBuffer _work;

        // Each level's work items and lattice points.
        private readonly (int Start, int Count, int Points)[] _levels;

        /// <param name="vertices">The rest pose.</param>
        /// <param name="resolutions">The finest resolution of each triangle, at least 1.</param>
        /// <exception cref="MeshSamplingException">The patches do not fit in a texture.</exception>
        internal MeshColorLayout(Vector3[] vertices, int[] triangles, int[] resolutions, string meshName)
        {
            var maxSize = Math.Min(SystemInfo.maxTextureSize, 16384);
            _packing = Pack(resolutions, maxSize) ?? throw new MeshSamplingException(
                $"Mesh '{meshName}' needs more texels to show its values than a {maxSize}² texture holds.");

            var count = resolutions.Length;
            var display = new Triangle[count];
            for (var t = 0; t < count; t++)
            {
                Vector3 v0 = vertices[triangles[3 * t]], v1 = vertices[triangles[3 * t + 1]],
                    v2 = vertices[triangles[3 * t + 2]];
                var (origin, d0, d1) = Duals(v0, v1, v2);
                var longest = Mathf.Max((v1 - v0).magnitude, Mathf.Max((v2 - v1).magnitude, (v0 - v2).magnitude));
                display[t] = new Triangle
                {
                    Origin = origin, D0 = d0, D1 = d1, FirstPatch = (uint)_packing.FirstPatch[t],
                    Levels = (uint)_packing.Levels[t], TexelSize = Mathf.Max(longest / resolutions[t], 1e-12f)
                };
            }

            // Each level's lattice points, patch by patch: a thread per point.
            var maxLevels = 0;
            foreach (var levels in _packing.Levels)
                maxLevels = Math.Max(maxLevels, levels);
            var work = new List<WorkItem>(_packing.Patches.Length);
            _levels = new (int, int, int)[maxLevels];
            for (var level = 0; level < maxLevels; level++)
            {
                var start = work.Count;
                var points = 0L;
                for (var t = 0; t < count; t++)
                {
                    if (level >= _packing.Levels[t])
                        continue;
                    var patch = _packing.FirstPatch[t] + level;
                    work.Add(new WorkItem { Patch = (uint)patch, Triangle = (uint)t, FirstPoint = (uint)points });
                    points += LatticePoints(_packing.Patches[patch].R);
                }

                _levels[level] = (start, work.Count - start, (int)points);
            }

            _triangles = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, Marshal.SizeOf<Triangle>());
            _triangles.SetData(display);
            _patches = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _packing.Patches.Length,
                Marshal.SizeOf<Patch>());
            _patches.SetData(_packing.Patches);
            _work = new GraphicsBuffer(GraphicsBuffer.Target.Structured, work.Count, Marshal.SizeOf<WorkItem>());
            _work.SetData(work);
        }

        internal int Width => _packing.Width;
        internal int Height => _packing.Height;

        /// <summary>The texel of the lattice point (x, y) of a triangle's patch at a level, x + y at most its
        /// resolution + 1, as <c>mesh_color_texel</c>.</summary>
        internal Vector2Int Texel(int triangle, int level, int x, int y)
        {
            var patch = PatchOf(triangle, level);
            var origin = new Vector2Int((int)(patch.Origin & 0xFFFF), (int)(patch.Origin >> 16));
            return patch.Flipped ? origin + new Vector2Int(patch.R + 3 - x, patch.R - y) : origin + new Vector2Int(x, y);
        }

        internal Patch PatchOf(int triangle, int level) => _packing.Patches[_packing.FirstPatch[triangle] + level];

        internal int LevelsOf(int triangle) => _packing.Levels[triangle];

        /// <summary>A texture for values baked with this layout, to destroy.</summary>
        internal RenderTexture NewTexture()
        {
            var texture = new RenderTexture(Width, Height, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear)
            {
                name = "PLUME mesh colors", enableRandomWrite = true, useMipMap = false,
                filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            texture.Create();
            return texture;
        }

        /// <summary>The compute shader of the bake, its kernels named as <c>MeshColorBake.compute</c>'s.</summary>
        internal static ComputeShader BakeShader =>
            _shader != null ? _shader : _shader = Resources.Load<ComputeShader>(Kernels);

        /// <summary>
        /// Bakes values into <paramref name="texture"/> (see <see cref="NewTexture"/>): the finest level by
        /// <paramref name="kernel"/> of <see cref="BakeShader"/>, the sampler's, its sources already bound; each coarser one
        /// from the one before. On the GPU, without waiting.
        /// </summary>
        internal void Bake(int kernel, RenderTexture texture)
        {
            var shader = BakeShader;
            var texelCount = Width * Height;
            using var texels = new GraphicsBuffer(GraphicsBuffer.Target.Structured, texelCount, sizeof(float));
            shader.SetInt(TexelsWidthProperty, Width);
            shader.SetInt(TexelCountProperty, texelCount);

            // Texels outside the patches are read with no weight by filtering at a lattice point: 0, not garbage.
            var clear = shader.FindKernel("clear");
            shader.SetBuffer(clear, TexelsProperty, texels);
            Dispatch(clear, texelCount);

            var downsample = shader.FindKernel("downsample");
            for (var level = 0; level < _levels.Length; level++)
            {
                var levelKernel = level == 0 ? kernel : downsample;
                var (start, count, points) = _levels[level];
                shader.SetBuffer(levelKernel, PatchesProperty, _patches);
                shader.SetBuffer(levelKernel, WorkProperty, _work);
                shader.SetBuffer(levelKernel, TexelsProperty, texels);
                shader.SetInt(WorkStartProperty, start);
                shader.SetInt(WorkCountProperty, count);
                shader.SetInt(PointCountProperty, points);
                Dispatch(levelKernel, points);
            }

            var copy = shader.FindKernel("to_texture");
            shader.SetBuffer(copy, TexelsProperty, texels);
            shader.SetTexture(copy, TextureOutProperty, texture);
            Dispatch(copy, texelCount);
        }

        /// <summary>Binds the layout and a texture baked with it to a material of <c>MeshHeatmap.shader</c>.</summary>
        internal void Bind(Material material, Texture texture)
        {
            material.SetBuffer(TrianglesDisplayProperty, _triangles);
            material.SetBuffer(PatchesDisplayProperty, _patches);
            material.SetTexture(TextureDisplayProperty, texture);
            material.SetVector(TextureSizeProperty, new Vector4(1f / Width, 1f / Height, Width, Height));
        }

        private static void Dispatch(int kernel, int threads) =>
            BakeShader.SplitDispatch(kernel, (threads + GroupSize - 1) / GroupSize, 1);

        /// <summary>
        /// Packs the patches of triangles of these finest resolutions in a texture at most
        /// <paramref name="maxSize"/> texels wide and high, or null when they do not fit: each level of a triangle
        /// halves its resolution, rounded up, down to 1; two triangles of the same resolution share a rectangle, the
        /// second flipped (see <c>MeshColors.cginc</c>); rectangles from the tallest, row after row.
        /// </summary>
        internal static Packing? Pack(IReadOnlyList<int> resolutions, int maxSize)
        {
            var count = resolutions.Count;
            var firstPatch = new int[count];
            var levels = new int[count];
            var total = 0;
            for (var t = 0; t < count; t++)
            {
                if (resolutions[t] < 1)
                    throw new ArgumentOutOfRangeException(nameof(resolutions), "A triangle's resolution is at least 1.");
                firstPatch[t] = total;
                levels[t] = LevelCount(resolutions[t]);
                total += levels[t];
            }

            var order = new int[count];
            for (var t = 0; t < count; t++)
                order[t] = t;
            Array.Sort(order, (a, b) => resolutions[a] != resolutions[b]
                ? resolutions[b].CompareTo(resolutions[a])
                : a.CompareTo(b));

            // A rectangle per pair of triangles (or a lone one) and level.
            var rects = new List<(int Width, int Height, int A, int B, int Level, int R)>(total);
            for (var i = 0; i < count;)
            {
                var a = order[i];
                var b = i + 1 < count && resolutions[order[i + 1]] == resolutions[a] ? order[i + 1] : -1;
                var r = resolutions[a];
                for (var level = 0; level < levels[a]; level++, r = (r + 1) / 2)
                    rects.Add((b >= 0 ? r + 4 : r + 1, r + 1, a, b, level, r));
                i += b >= 0 ? 2 : 1;
            }

            rects.Sort((p, q) => p.Height != q.Height ? q.Height.CompareTo(p.Height)
                : p.Width != q.Width ? q.Width.CompareTo(p.Width)
                : p.A != q.A ? p.A.CompareTo(q.A)
                : p.Level.CompareTo(q.Level));

            var area = 0L;
            var widest = 1;
            foreach (var rect in rects)
            {
                area += (long)rect.Width * rect.Height;
                widest = Math.Max(widest, rect.Width);
            }

            if (widest > maxSize || rects.Count > 0 && rects[0].Height > maxSize)
                return null;

            var width = Math.Max(widest, Mathf.NextPowerOfTwo((int)Math.Min(Math.Ceiling(Math.Sqrt(area)), maxSize)));
            var origins = new (int X, int Y)[rects.Count];
            int height;
            while (true)
            {
                // Rows as tall as their first, the tallest.
                int x = 0, y = 0, rowHeight = 0;
                for (var i = 0; i < rects.Count; i++)
                {
                    if (x + rects[i].Width > width)
                    {
                        y += rowHeight;
                        x = 0;
                        rowHeight = 0;
                    }

                    origins[i] = (x, y);
                    x += rects[i].Width;
                    rowHeight = Math.Max(rowHeight, rects[i].Height);
                }

                height = Math.Max(1, y + rowHeight);
                if (height <= maxSize)
                    break;
                if (width >= maxSize)
                    return null;
                width = Math.Min(width * 2, maxSize);
            }

            var patches = new Patch[total];
            for (var i = 0; i < rects.Count; i++)
            {
                var rect = rects[i];
                var origin = (uint)origins[i].X | (uint)origins[i].Y << 16;
                patches[firstPatch[rect.A] + rect.Level] = new Patch { Origin = origin, Resolution = (uint)rect.R };
                if (rect.B >= 0)
                    patches[firstPatch[rect.B] + rect.Level] =
                        new Patch { Origin = origin, Resolution = (uint)rect.R | 1u << 31 };
            }

            return new Packing(patches, firstPatch, levels, width, height);
        }

        /// <summary>The levels of a triangle of that finest resolution: halved, rounded up, down to 1.</summary>
        internal static int LevelCount(int resolution)
        {
            var levels = 1;
            for (; resolution > 1; resolution = (resolution + 1) / 2)
                levels++;
            return levels;
        }

        private static long LatticePoints(int resolution) => (long)(resolution + 1) * (resolution + 2) / 2;

        /// <summary>
        /// The third corner, and the vectors giving the weights of the first two at a point p of the triangle's plane,
        /// (dot(d0, p - origin), dot(d1, p - origin)): the dual basis of the sides from the third corner. Zero for a
        /// degenerate triangle.
        /// </summary>
        internal static (Vector3 Origin, Vector3 D0, Vector3 D1) Duals(Vector3 v0, Vector3 v1, Vector3 v2)
        {
            double e0X = v0.x - v2.x, e0Y = v0.y - v2.y, e0Z = v0.z - v2.z;
            double e1X = v1.x - v2.x, e1Y = v1.y - v2.y, e1Z = v1.z - v2.z;
            var a = e0X * e0X + e0Y * e0Y + e0Z * e0Z;
            var b = e0X * e1X + e0Y * e1Y + e0Z * e1Z;
            var c = e1X * e1X + e1Y * e1Y + e1Z * e1Z;
            var det = a * c - b * b;
            if (!(det > 1e-12 * a * c))
                return (v2, Vector3.zero, Vector3.zero);

            return (v2,
                new Vector3((float)((c * e0X - b * e1X) / det), (float)((c * e0Y - b * e1Y) / det),
                    (float)((c * e0Z - b * e1Z) / det)),
                new Vector3((float)((a * e1X - b * e0X) / det), (float)((a * e1Y - b * e0Y) / det),
                    (float)((a * e1Z - b * e0Z) / det)));
        }

        /// <summary>The texels and buffers of the display, for measures.</summary>
        internal long DisplayBytes => (long)Width * Height * 2 + _triangles.count * (long)_triangles.stride +
                                     _patches.count * (long)_patches.stride;

        public void Dispose()
        {
            _triangles.Dispose();
            _patches.Dispose();
            _work.Dispose();
        }
    }

    /// <summary>A set's values on a mesh baked for display (see <see cref="SurfaceSampler.Bake"/>): a texture of the
    /// mesh's <see cref="MeshColorLayout"/>, or a value per vertex.</summary>
    internal sealed class BakedValues : IDisposable
    {
        public RenderTexture Texture;
        public GraphicsBuffer VertexValues;

        /// <summary>The version of the set baked, -1 for none.</summary>
        public int Version = -1;

        public void Dispose()
        {
            VertexValues?.Dispose();
            if (Texture == null)
                return;
            Texture.Release();
            CoreUtils.Destroy(Texture);
        }
    }
}
