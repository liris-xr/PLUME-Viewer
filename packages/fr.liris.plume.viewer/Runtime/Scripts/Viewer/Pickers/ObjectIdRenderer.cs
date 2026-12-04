using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Player.Module.Unity;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Draws renderers seen by a camera in flat colors: to find the renderer under a pixel, each in a color identifying
    /// it, or to draw the silhouette of some of them. Works with any render pipeline and without colliders or
    /// readable meshes.
    /// </summary>
    public static class ObjectIdRenderer
    {
        private static readonly int ObjectIdProperty = Shader.PropertyToID("_PlumeObjectId");
        private static readonly int ObjectToWorldProperty = Shader.PropertyToID("_PlumeObjectToWorld");
        private static readonly int ViewProjectionProperty = Shader.PropertyToID("_PlumeViewProjection");
        private static readonly int FirstTriangleProperty = Shader.PropertyToID("_PlumeFirstTriangle");

        private static Material _material;
        private static Texture2D _readback;
        private static Texture2D _pixelReadback;
        private static readonly Renderer[] Single = new Renderer[1];

        // Reused by every draw, on the main thread.
        private static readonly CommandBuffer CommandBuffer = new() { name = "PLUME object ids" };
        private static readonly List<Renderer> Drawn = new();
        private static readonly List<Material> Materials = new();
        private static readonly HashSet<Renderer> LodHidden = new();
        private static readonly Plane[] Frustum = new Plane[6];

        // GetLODs copies them: read again only when the replay changes them.
        private static readonly Dictionary<LODGroup, LOD[]> Lods = new();
        private static int _lodsChanges = -1;

        // shortcut: occluders only need the terrain's shape, a few cm of error; raise it if thin occluders leak.
        private const int TerrainMeshResolution = 129;
        private static readonly Dictionary<TerrainData, (Mesh Mesh, Vector3 Size)> TerrainMeshes = new();

        static ObjectIdRenderer()
        {
            TerrainCallbacks.heightmapChanged += (terrain, _, _) =>
            {
                if (terrain.terrainData != null && TerrainMeshes.Remove(terrain.terrainData, out var cached))
                    Object.Destroy(cached.Mesh);
            };
        }

        /// <param name="viewportPoint">Point in the viewport of <paramref name="camera"/>, (0, 0) at bottom
        /// left.</param>
        /// <returns>The frontmost renderer at that point, or null.</returns>
        public static Renderer Pick(Camera camera, Vector2 viewportPoint, IEnumerable<Renderer> renderers)
        {
            return PickAll(camera, viewportPoint, renderers, 1).FirstOrDefault();
        }

        /// <returns>The renderers at that point, front to back, at most <paramref name="max"/>: each is found by
        /// drawing those not found yet.</returns>
        public static List<Renderer> PickAll(Camera camera, Vector2 viewportPoint, IEnumerable<Renderer> renderers,
            int max)
        {
            var ray = camera.ViewportPointToRay(viewportPoint);
            var candidates = renderers.Where(r => IsDrawn(r, camera) && r.bounds.IntersectRay(ray)).ToList();
            var hits = new List<Renderer>();
            var matrix = ViewportRectMatrix(new Rect(viewportPoint, Vector2.zero), camera.pixelWidth,
                camera.pixelHeight);

            while (hits.Count < max && candidates.Count > 0)
            {
                var ids = ReadIds(camera, matrix, candidates, 1, 1);

                if (ids.Count == 0)
                    break;

                var hit = candidates[ids.First()];
                hits.Add(hit);
                candidates.Remove(hit);
            }

            return hits;
        }

        /// <param name="viewportRect">Rectangle of the viewport of <paramref name="camera"/>, (0, 0) at bottom
        /// left.</param>
        /// <returns>The renderers seen in the rectangle, in no particular order.</returns>
        public static List<Renderer> PickRect(Camera camera, Rect viewportRect, IEnumerable<Renderer> renderers)
        {
            var candidates = renderers.Where(r => IsDrawn(r, camera)).ToList();
            var width = Mathf.Max(1, Mathf.RoundToInt(viewportRect.width * camera.pixelWidth));
            var height = Mathf.Max(1, Mathf.RoundToInt(viewportRect.height * camera.pixelHeight));
            var ids = ReadIds(camera, ViewportRectMatrix(viewportRect, camera.pixelWidth, camera.pixelHeight),
                candidates, width, height);
            return ids.Select(index => candidates[index]).ToList();
        }

        // Draws each candidate in a color identifying it, then reads back the indices of those drawn.
        private static HashSet<int> ReadIds(Camera camera, Matrix4x4 projectionOffset, List<Renderer> candidates,
            int width, int height)
        {
            var ids = new HashSet<int>();

            if (candidates.Count == 0)
                return ids;

            var target = RenderTexture.GetTemporary(
                new RenderTextureDescriptor(width, height, RenderTextureFormat.ARGB32, 24) { sRGB = false });
            Draw(target, camera, projectionOffset, candidates, index => EncodeId(index + 1));

            if (_readback == null || _readback.width != width || _readback.height != height)
            {
                if (_readback != null)
                    Object.Destroy(_readback);

                _readback = new Texture2D(width, height, TextureFormat.RGBA32, false, true)
                    { hideFlags = HideFlags.HideAndDontSave };
            }

            var previousActive = RenderTexture.active;
            RenderTexture.active = target;
            _readback.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            RenderTexture.active = previousActive;
            RenderTexture.ReleaseTemporary(target);

            foreach (var pixel in _readback.GetPixels32())
            {
                var id = pixel.r | pixel.g << 8 | pixel.b << 16;

                if (id > 0 && id <= candidates.Count)
                    ids.Add(id - 1);
            }

            return ids;
        }

        /// <returns>The color in which a pass of <paramref name="material"/>, drawn as by Draw, draws
        /// <paramref name="renderer"/> at that point of the viewport of <paramref name="camera"/>, (0, 0) at bottom
        /// left; clear where it is not.</returns>
        public static Color32 ReadPixel(Camera camera, Vector2 viewportPoint, Renderer renderer, Material material,
            int pass, Action<CommandBuffer, Component> setUp = null)
        {
            var target = RenderTexture.GetTemporary(
                new RenderTextureDescriptor(1, 1, RenderTextureFormat.ARGB32, 24) { sRGB = false });
            Single[0] = renderer;
            Draw(target, camera.worldToCameraMatrix,
                ViewportRectMatrix(new Rect(viewportPoint, Vector2.zero), camera.pixelWidth, camera.pixelHeight) *
                camera.projectionMatrix, Single, _ => Vector4.zero, material, pass, setUp: setUp);

            if (_pixelReadback == null)
                _pixelReadback = new Texture2D(1, 1, TextureFormat.RGBA32, false, true)
                    { hideFlags = HideFlags.HideAndDontSave };

            var previousActive = RenderTexture.active;
            RenderTexture.active = target;
            _pixelReadback.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
            RenderTexture.active = previousActive;
            RenderTexture.ReleaseTemporary(target);
            return _pixelReadback.GetPixel(0, 0);
        }

        /// <summary>Draws the silhouette of <paramref name="renderers"/> seen by the camera, in white.</summary>
        public static void DrawSilhouette(RenderTexture target, Camera camera, IEnumerable<Renderer> renderers)
        {
            Drawn.Clear();

            foreach (var r in renderers)
            {
                if (IsDrawn(r, camera))
                    Drawn.Add(r);
            }

            Draw(target, camera, Matrix4x4.identity, Drawn, _ => Vector4.one);
        }

        /// <summary>Whether the camera can render it: an object it does not show must not be picked.</summary>
        public static bool IsDrawn(Renderer r, Camera camera)
        {
            return r != null && r.enabled && r.gameObject.activeInHierarchy &&
                   (camera.cullingMask & (1 << r.gameObject.layer)) != 0;
        }

        /// <summary>
        /// Fills <paramref name="seen"/> with the renderers accepted by <paramref name="isDrawn"/> that a viewpoint
        /// can see: in its frustum, and at the level of their LOD group it shows.
        /// </summary>
        /// <param name="view">World to view matrix, looking along -Z.</param>
        /// <param name="projection">Projection matrix, in OpenGL convention.</param>
        public static void Cull(IEnumerable<Renderer> renderers, IEnumerable<LODGroup> lodGroups, Matrix4x4 view,
            Matrix4x4 projection, Predicate<Renderer> isDrawn, List<Renderer> seen)
        {
            LodHidden.Clear();
            Vector3 eye = view.inverse.GetColumn(3);
            foreach (var lodGroup in lodGroups)
                AddHiddenLods(lodGroup, eye, projection);

            GeometryUtility.CalculateFrustumPlanes(projection * view, Frustum);
            seen.Clear();
            foreach (var r in renderers)
            {
                if (isDrawn(r) && !LodHidden.Contains(r) && GeometryUtility.TestPlanesAABB(Frustum, r.bounds))
                    seen.Add(r);
            }
        }

        // Unity's rule: the first level whose screen relative transition height the group's height on screen reaches,
        // none past the last one.
        private static void AddHiddenLods(LODGroup lodGroup, Vector3 eye, Matrix4x4 projection)
        {
            // A disabled group shows all of its levels.
            if (lodGroup == null || !lodGroup.enabled || !lodGroup.gameObject.activeInHierarchy)
                return;

            var t = lodGroup.transform;
            var scale = t.lossyScale;
            var size = lodGroup.size * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            // m11 is 1 / tan(fov / 2) in perspective, 1 / size in orthographic, where m33 is 1.
            var distance = projection.m33 == 1
                ? 1
                : Mathf.Max(Vector3.Distance(eye, t.TransformPoint(lodGroup.localReferencePoint)), 1e-6f);
            var height = size * 0.5f * Mathf.Abs(projection.m11) / distance * QualitySettings.lodBias;

            if (_lodsChanges != LODGroupPlayerModule.LodsChanges)
            {
                Lods.Clear();
                _lodsChanges = LODGroupPlayerModule.LodsChanges;
            }

            if (!Lods.TryGetValue(lodGroup, out var lods))
                Lods[lodGroup] = lods = lodGroup.GetLODs();
            var shown = lods.Length;
            for (var i = 0; i < lods.Length && shown == lods.Length; i++)
            {
                if (height >= lods[i].screenRelativeTransitionHeight)
                    shown = i;
            }

            for (var i = 0; i < lods.Length; i++)
            {
                if (i == shown)
                    continue;

                foreach (var r in lods[i].renderers)
                {
                    if (r != null)
                        LodHidden.Add(r);
                }
            }

            // A renderer shared with the shown level stays shown.
            if (shown < lods.Length)
            {
                foreach (var r in lods[shown].renderers)
                    LodHidden.Remove(r);
            }
        }

        // The terrains the culling mask shows, as occluders in the given color.
        private static void DrawTerrains(CommandBuffer cmd, IEnumerable<Terrain> terrains, int cullingMask,
            Vector4 color, Material material, int pass, Action<CommandBuffer, Component> setUp)
        {
            cmd.SetGlobalVector(ObjectIdProperty, color);
            cmd.SetGlobalFloat(FirstTriangleProperty, 0);

            foreach (var terrain in terrains)
            {
                if (terrain == null || !terrain.drawHeightmap || terrain.terrainData == null ||
                    (cullingMask & (1 << terrain.gameObject.layer)) == 0)
                    continue;

                cmd.SetGlobalMatrix(ObjectToWorldProperty, Matrix4x4.Translate(terrain.GetPosition()));
                setUp?.Invoke(cmd, terrain);
                cmd.DrawMesh(TerrainMesh(terrain.terrainData), Matrix4x4.identity, material, 0, pass);
            }
        }

        // The heightmap as a mesh in the terrain's space, downsampled, built again when the heightmap or size change.
        private static Mesh TerrainMesh(TerrainData data)
        {
            if (TerrainMeshes.TryGetValue(data, out var cached) && cached.Mesh != null && cached.Size == data.size)
                return cached.Mesh;

            if (cached.Mesh != null)
                Object.Destroy(cached.Mesh);

            var resolution = data.heightmapResolution;
            var n = Mathf.Min(resolution, TerrainMeshResolution);
            var size = data.size;
            var vertices = new Vector3[n * n];
            var triangles = new int[(n - 1) * (n - 1) * 6];

            for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++)
            {
                var height = data.GetHeight(x * (resolution - 1) / (n - 1), z * (resolution - 1) / (n - 1));
                vertices[z * n + x] = new Vector3(x * size.x / (n - 1), height, z * size.z / (n - 1));
            }

            var index = 0;
            for (var z = 0; z < n - 1; z++)
            for (var x = 0; x < n - 1; x++)
            {
                // Clockwise seen from above, the side Unity draws.
                var corner = z * n + x;
                triangles[index++] = corner;
                triangles[index++] = corner + n;
                triangles[index++] = corner + 1;
                triangles[index++] = corner + 1;
                triangles[index++] = corner + n;
                triangles[index++] = corner + n + 1;
            }

            var mesh = new Mesh { name = "PLUME terrain occluder", hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            TerrainMeshes[data] = (mesh, size);
            return mesh;
        }

        private static void Draw(RenderTexture target, Camera camera, Matrix4x4 projectionOffset,
            IReadOnlyList<Renderer> renderers, Func<int, Vector4> color)
        {
            if (_material == null)
                _material = new Material(Resources.Load<Shader>("Shaders/ObjectId"))
                    { hideFlags = HideFlags.HideAndDontSave };

            Draw(target, camera.worldToCameraMatrix, projectionOffset * camera.projectionMatrix, renderers, color,
                _material, 0);
        }

        /// <summary>
        /// Clears the target and draws the renderers with a pass of <paramref name="material"/>, whose shader reads
        /// the matrices and color as ObjectId's does, and the index of the first triangle of the submesh drawn in its
        /// mesh as SurfaceIds's does.
        /// </summary>
        /// <param name="view">World to view matrix, looking along -Z.</param>
        /// <param name="projection">Projection matrix, in OpenGL convention.</param>
        /// <param name="color">The color of each renderer, by its index.</param>
        /// <param name="terrains">Drawn after the renderers as occluders, in the color 0, by
        /// <see cref="DrawTerrains"/>.</param>
        /// <param name="setUp">Sets more properties of a renderer or terrain, before it is drawn.</param>
        /// <param name="background">The color where nothing is drawn.</param>
        public static void Draw(RenderTexture target, Matrix4x4 view, Matrix4x4 projection,
            IReadOnlyList<Renderer> renderers, Func<int, Vector4> color, Material material, int pass,
            IEnumerable<Terrain> terrains = null, int terrainCullingMask = ~0,
            Action<CommandBuffer, Component> setUp = null, Color background = default)
        {
            var cmd = CommandBuffer;
            cmd.Clear();
            cmd.SetRenderTarget(target);
            cmd.ClearRenderTarget(true, true, background);
            cmd.SetGlobalMatrix(ViewProjectionProperty, GL.GetGPUProjectionMatrix(projection, true) * view);

            for (var i = 0; i < renderers.Count; i++)
            {
                cmd.SetGlobalVector(ObjectIdProperty, color(i));
                cmd.SetGlobalMatrix(ObjectToWorldProperty, DrawMatrix(renderers[i]));
                setUp?.Invoke(cmd, renderers[i]);

                // One submesh per material, as the renderer draws them.
                renderers[i].GetSharedMaterials(Materials);
                var subMeshCount = Mathf.Max(1, Materials.Count);
                var mesh = SharedMesh(renderers[i]);
                for (var subMesh = 0; subMesh < subMeshCount; subMesh++)
                {
                    // shortcut: assumes the submeshes before are triangles, as Unity's mesh importers make them.
                    cmd.SetGlobalFloat(FirstTriangleProperty, mesh != null && mesh.subMeshCount > 0
                        ? mesh.GetIndexStart(Mathf.Min(subMesh, mesh.subMeshCount - 1)) / 3
                        : 0);
                    cmd.DrawRenderer(renderers[i], material, subMesh, pass);
                }
            }

            if (terrains != null)
                DrawTerrains(cmd, terrains, terrainCullingMask, Vector4.zero, material, pass, setUp);

            Graphics.ExecuteCommandBuffer(cmd);
        }

        private static Mesh SharedMesh(Renderer r)
        {
            return r switch
            {
                SkinnedMeshRenderer skinned => skinned.sharedMesh,
                MeshRenderer when r.TryGetComponent<MeshFilter>(out var filter) => filter.sharedMesh,
                _ => null
            };
        }

        // A skinned mesh is skinned relative to its root bone, with whose matrix it is drawn.
        private static Matrix4x4 DrawMatrix(Renderer r)
        {
            return r is SkinnedMeshRenderer { rootBone: { } rootBone }
                ? rootBone.localToWorldMatrix
                : r.localToWorldMatrix;
        }

        // Zooms the projection on the rectangle, so that it covers the whole target; an empty rectangle is the pixel
        // at its position.
        private static Matrix4x4 ViewportRectMatrix(Rect viewportRect, int pixelWidth, int pixelHeight)
        {
            var size = new Vector2(Mathf.Max(viewportRect.width, 1f / pixelWidth),
                Mathf.Max(viewportRect.height, 1f / pixelHeight));
            var center = viewportRect.width > 0 ? viewportRect.center : viewportRect.position;
            var matrix = Matrix4x4.identity;
            matrix.m00 = 1 / size.x;
            matrix.m11 = 1 / size.y;
            matrix.m03 = -(center.x * 2 - 1) / size.x;
            matrix.m13 = -(center.y * 2 - 1) / size.y;
            return matrix;
        }

        private static Vector4 EncodeId(int id)
        {
            return new Vector4(id & 0xFF, (id >> 8) & 0xFF, (id >> 16) & 0xFF, 255) / 255f;
        }
    }
}
