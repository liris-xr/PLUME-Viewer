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
        private static readonly int TexelSizeProperty = Shader.PropertyToID("mesh_color_texel_size");
        private static readonly int ScaleDisplayProperty = Shader.PropertyToID("mesh_color_scale");
        private static readonly int ScaleProperty = Shader.PropertyToID("scale");
        private static readonly int ValueCountProperty = Shader.PropertyToID("n_values");
        private static readonly int SamplesValueProperty = Shader.PropertyToID("samples_value_buffer");
        private static readonly int LevelProperty = Shader.PropertyToID("level");
        private static readonly int DisplayTrianglesProperty = Shader.PropertyToID("display_triangles");
        private static readonly int WeldedVerticesProperty = Shader.PropertyToID("welded_vertices");
        private static readonly int SideEdgesProperty = Shader.PropertyToID("side_edges");
        private static readonly int EdgesProperty = Shader.PropertyToID("edges");
        private static readonly int EdgeIncidentsProperty = Shader.PropertyToID("edge_incidents");
        private static readonly int VertexFirstIncidentProperty = Shader.PropertyToID("vertex_first_incident");
        private static readonly int VertexIncidentsProperty = Shader.PropertyToID("vertex_incidents");
        private static readonly int SharedValuesProperty = Shader.PropertyToID("shared_values");
        private static readonly int SharedVertexCountProperty = Shader.PropertyToID("n_shared_vertices");
        private static readonly int EdgeCountProperty = Shader.PropertyToID("n_edges");

        // The largest magnitude is found from 0.
        private static readonly uint[] ZeroScale = { 0 };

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
        }

        // A side shared by triangles, as MeshColorBake.compute reads it.
        [StructLayout(LayoutKind.Sequential)]
        private struct Edge
        {
            public uint FirstValue;
            public uint Resolution;
            public uint Low;
            public uint High;
            public uint FirstIncident;
            public uint IncidentCount;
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

        // The finest texels' median spacing in the rest pose, which every triangle's level is chosen from.
        private readonly float _texelSize;

        // What the triangles share, for the bake (see MeshColorBake.compute): the vertices welded by position, each
        // triangle's sides as edges, the edges, and the triangles at each edge and vertex.
        private readonly GraphicsBuffer _welded;
        private readonly GraphicsBuffer _sideEdges;
        private readonly GraphicsBuffer _edges;
        private readonly GraphicsBuffer _edgeIncidents;
        private readonly GraphicsBuffer _vertexFirstIncident;
        private readonly GraphicsBuffer _vertexIncidents;
        private readonly int _sharedVertexCount;
        private readonly int _edgeCount;
        private readonly int _edgePointCount;

        /// <param name="vertices">The rest pose.</param>
        /// <param name="resolutions">The finest resolution of each triangle, a power of two: the triangles sharing a
        /// side agree on it at the lower of theirs, which the other's divides.</param>
        /// <exception cref="ArgumentException">A resolution is not a power of two.</exception>
        /// <exception cref="MeshSamplingException">The patches do not fit in a texture.</exception>
        internal MeshColorLayout(Vector3[] vertices, int[] triangles, int[] resolutions, string meshName)
        {
            foreach (var resolution in resolutions)
            {
                if (resolution < 1 || !Mathf.IsPowerOfTwo(resolution))
                    throw new ArgumentException($"A triangle's resolution, {resolution}, is not a power of two.",
                        nameof(resolutions));
            }

            var maxSize = Math.Min(SystemInfo.maxTextureSize, 16384);
            _packing = Pack(resolutions, maxSize) ?? throw new MeshSamplingException(
                $"Mesh '{meshName}' needs more texels to show its values than a {maxSize}² texture holds.");

            var count = resolutions.Length;
            var display = new Triangle[count];
            var texelSizes = new float[count];
            for (var t = 0; t < count; t++)
            {
                Vector3 v0 = vertices[triangles[3 * t]], v1 = vertices[triangles[3 * t + 1]],
                    v2 = vertices[triangles[3 * t + 2]];
                var (origin, d0, d1) = Duals(v0, v1, v2);
                var longest = Mathf.Max((v1 - v0).magnitude, Mathf.Max((v2 - v1).magnitude, (v0 - v2).magnitude));
                texelSizes[t] = longest / resolutions[t];
                display[t] = new Triangle
                {
                    Origin = origin, D0 = d0, D1 = d1, FirstPatch = (uint)_packing.FirstPatch[t],
                    Levels = (uint)_packing.Levels[t]
                };
            }

            Array.Sort(texelSizes);
            _texelSize = Mathf.Max(count > 0 ? texelSizes[count / 2] : 1, 1e-12f);

            // Vertices at the same rest position are one: triangles split by UV seams or hard edges still share sides.
            var weldedIds = new Dictionary<Vector3, int>();
            var welded = new uint[vertices.Length];
            for (var v = 0; v < vertices.Length; v++)
            {
                if (!weldedIds.TryGetValue(vertices[v], out var id))
                    weldedIds.Add(vertices[v], id = weldedIds.Count);
                welded[v] = (uint)id;
            }

            _sharedVertexCount = weldedIds.Count;

            // Each side, from (corner a, corner b): 0 from the third corner to the first, 1 from the third to the
            // second, 2 from the second to the first, as MeshColorBake.compute numbers them.
            var sideCorners = new[] { (2, 0), (2, 1), (1, 0) };
            var edgeIds = new Dictionary<(uint, uint), int>();
            var edgeList = new List<Edge>();
            var edgeTriangles = new List<List<uint>>();
            var sideEdges = new uint[3 * count];
            var vertexTriangles = new List<uint>[_sharedVertexCount];
            for (var t = 0; t < count; t++)
            {
                for (var corner = 0; corner < 3; corner++)
                {
                    var vertex = welded[triangles[3 * t + corner]];
                    (vertexTriangles[vertex] ??= new List<uint>()).Add((uint)t << 2 | (uint)corner);
                }

                for (var side = 0; side < 3; side++)
                {
                    var a = welded[triangles[3 * t + sideCorners[side].Item1]];
                    var b = welded[triangles[3 * t + sideCorners[side].Item2]];
                    var key = (Math.Min(a, b), Math.Max(a, b));
                    if (!edgeIds.TryGetValue(key, out var edge))
                    {
                        edgeIds.Add(key, edge = edgeList.Count);
                        edgeList.Add(new Edge { Low = key.Item1, High = key.Item2, Resolution = uint.MaxValue });
                        edgeTriangles.Add(new List<uint>());
                    }

                    var shared = edgeList[edge];
                    shared.Resolution = Math.Min(shared.Resolution, (uint)resolutions[t]);
                    edgeList[edge] = shared;
                    edgeTriangles[edge].Add((uint)t << 2 | (uint)side);
                    sideEdges[3 * t + side] = (uint)edge;
                }
            }

            var edgeIncidents = new List<uint>(3 * count);
            var edgeValues = 0L;
            for (var e = 0; e < edgeList.Count; e++)
            {
                var shared = edgeList[e];
                shared.FirstValue = (uint)edgeValues;
                shared.FirstIncident = (uint)edgeIncidents.Count;
                shared.IncidentCount = (uint)edgeTriangles[e].Count;
                edgeValues += shared.Resolution - 1;
                edgeIncidents.AddRange(edgeTriangles[e]);
                edgeList[e] = shared;
            }

            var vertexFirst = new uint[_sharedVertexCount + 1];
            var vertexIncidents = new List<uint>(3 * count);
            for (var v = 0; v < _sharedVertexCount; v++)
            {
                vertexFirst[v] = (uint)vertexIncidents.Count;
                if (vertexTriangles[v] != null)
                    vertexIncidents.AddRange(vertexTriangles[v]);
            }

            vertexFirst[_sharedVertexCount] = (uint)vertexIncidents.Count;
            _edgeCount = edgeList.Count;
            _edgePointCount = (int)edgeValues;
            _welded = Upload(welded, sizeof(uint));
            _sideEdges = Upload(sideEdges, 3 * sizeof(uint), count);
            _edges = Upload(edgeList.ToArray(), Marshal.SizeOf<Edge>());
            _edgeIncidents = Upload(edgeIncidents.ToArray(), sizeof(uint));
            _vertexFirstIncident = Upload(vertexFirst, sizeof(uint));
            _vertexIncidents = Upload(vertexIncidents.ToArray(), sizeof(uint));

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

        // A buffer of the data, at least one element: an empty one cannot be bound.
        private static GraphicsBuffer Upload<T>(T[] data, int stride, int count = -1) where T : struct
        {
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Math.Max(1, count < 0 ? data.Length : count),
                stride);
            if (data.Length > 0)
                buffer.SetData(data);
            return buffer;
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
        /// Bakes <paramref name="values"/> of <paramref name="sampler"/>'s samples into <paramref name="baked"/>,
        /// making its texture (see <see cref="NewTexture"/>) and scale the first time: the largest magnitude, the values
        /// shared at the vertices and along the sides, the finest level, each coarser one from the one before. On the
        /// GPU, without waiting.
        /// </summary>
        /// <param name="source">The sampler's kernels' suffix in <c>MeshColorBake.compute</c>, e.g. "grid".</param>
        internal void Bake(SurfaceSampler sampler, string source, GraphicsBuffer values, BakedValues baked)
        {
            var shader = BakeShader;
            if (baked.Texture == null)
                baked.Texture = NewTexture();
            baked.Scale ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));

            // The largest magnitude, which every texel is divided by.
            baked.Scale.SetData(ZeroScale);
            var maxAbs = shader.FindKernel("max_abs");
            shader.SetBuffer(maxAbs, SamplesValueProperty, values);
            shader.SetBuffer(maxAbs, ScaleProperty, baked.Scale);
            shader.SetInt(ValueCountProperty, values.count);
            Dispatch(maxAbs, values.count);
            var finish = shader.FindKernel("finish_scale");
            shader.SetBuffer(finish, ScaleProperty, baked.Scale);
            shader.Dispatch(finish, 1, 1, 1);

            var texelCount = Width * Height;
            using var texels = new GraphicsBuffer(GraphicsBuffer.Target.Structured, texelCount, sizeof(float));
            using var shared = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                Math.Max(1, _sharedVertexCount + _edgePointCount), sizeof(float));
            shader.SetInt(TexelsWidthProperty, Width);
            shader.SetInt(TexelCountProperty, texelCount);
            shader.SetInt(SharedVertexCountProperty, _sharedVertexCount);
            shader.SetInt(EdgeCountProperty, _edgeCount);

            // Texels outside the patches are read with no weight by filtering at a lattice point: 0, not garbage.
            var clear = shader.FindKernel("clear");
            shader.SetBuffer(clear, TexelsProperty, texels);
            Dispatch(clear, texelCount);

            var vertices = shader.FindKernel("shared_vertices_" + source);
            Bind(sampler, values, baked, vertices, texels, shared);
            Dispatch(vertices, _sharedVertexCount);
            var edges = shader.FindKernel("shared_edges_" + source);
            Bind(sampler, values, baked, edges, texels, shared);
            shader.SetInt(PointCountProperty, _edgePointCount);
            Dispatch(edges, _edgePointCount);

            var finest = shader.FindKernel("bake_" + source);
            var downsample = shader.FindKernel("downsample");
            for (var level = 0; level < _levels.Length; level++)
            {
                var levelKernel = level == 0 ? finest : downsample;
                var (start, count, points) = _levels[level];
                Bind(sampler, values, baked, levelKernel, texels, shared);
                shader.SetInt(LevelProperty, level);
                shader.SetInt(WorkStartProperty, start);
                shader.SetInt(WorkCountProperty, count);
                shader.SetInt(PointCountProperty, points);
                Dispatch(levelKernel, points);
            }

            var copy = shader.FindKernel("to_texture");
            shader.SetBuffer(copy, TexelsProperty, texels);
            shader.SetTexture(copy, TextureOutProperty, baked.Texture);
            Dispatch(copy, texelCount);
        }

        // What a kernel of the patches reads: the sampler's mesh and samples, the layout, what is shared, the scale.
        private void Bind(SurfaceSampler sampler, GraphicsBuffer values, BakedValues baked, int kernel,
            GraphicsBuffer texels, GraphicsBuffer shared)
        {
            var shader = BakeShader;
            sampler.BindBake(shader, kernel, values);
            shader.SetBuffer(kernel, PatchesProperty, _patches);
            shader.SetBuffer(kernel, WorkProperty, _work);
            shader.SetBuffer(kernel, TexelsProperty, texels);
            shader.SetBuffer(kernel, ScaleProperty, baked.Scale);
            shader.SetBuffer(kernel, DisplayTrianglesProperty, _triangles);
            shader.SetBuffer(kernel, WeldedVerticesProperty, _welded);
            shader.SetBuffer(kernel, SideEdgesProperty, _sideEdges);
            shader.SetBuffer(kernel, EdgesProperty, _edges);
            shader.SetBuffer(kernel, EdgeIncidentsProperty, _edgeIncidents);
            shader.SetBuffer(kernel, VertexFirstIncidentProperty, _vertexFirstIncident);
            shader.SetBuffer(kernel, VertexIncidentsProperty, _vertexIncidents);
            shader.SetBuffer(kernel, SharedValuesProperty, shared);
        }

        /// <summary>Binds the layout and values baked with it to a material of <c>MeshHeatmap.shader</c>.</summary>
        internal void Bind(Material material, BakedValues baked)
        {
            material.SetBuffer(TrianglesDisplayProperty, _triangles);
            material.SetBuffer(PatchesDisplayProperty, _patches);
            material.SetTexture(TextureDisplayProperty, baked.Texture);
            material.SetBuffer(ScaleDisplayProperty, baked.Scale);
            material.SetVector(TextureSizeProperty, new Vector4(1f / Width, 1f / Height, Width, Height));
            material.SetFloat(TexelSizeProperty, _texelSize);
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

        /// <summary>The buffers only the bake reads, for measures.</summary>
        internal long BakeBytes => Bytes(_work) + Bytes(_welded) + Bytes(_sideEdges) + Bytes(_edges) +
                                  Bytes(_edgeIncidents) + Bytes(_vertexFirstIncident) + Bytes(_vertexIncidents);

        private static long Bytes(GraphicsBuffer buffer) => buffer.count * (long)buffer.stride;

        public void Dispose()
        {
            _triangles.Dispose();
            _patches.Dispose();
            _work.Dispose();
            _welded.Dispose();
            _sideEdges.Dispose();
            _edges.Dispose();
            _edgeIncidents.Dispose();
            _vertexFirstIncident.Dispose();
            _vertexIncidents.Dispose();
        }
    }

    /// <summary>A set's values on a mesh baked for display (see <see cref="SurfaceSampler.Bake"/>): a texture of the
    /// mesh's <see cref="MeshColorLayout"/>, or a value per vertex.</summary>
    internal sealed class BakedValues : IDisposable
    {
        public RenderTexture Texture;

        /// <summary>The largest magnitude of the values, as float bits, which <see cref="Texture"/> holds them
        /// divided by: 16 bits then hold any range, with their relative precision.</summary>
        public GraphicsBuffer Scale;

        public GraphicsBuffer VertexValues;

        /// <summary>The version of the set baked, -1 for none.</summary>
        public int Version = -1;

        public void Dispose()
        {
            VertexValues?.Dispose();
            Scale?.Dispose();
            if (Texture == null)
                return;
            Texture.Release();
            CoreUtils.Destroy(Texture);
        }
    }
}
