using System;
using System.Collections.Generic;
using System.Linq;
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

        private static Material _material;
        private static Texture2D _readback;

        // Reused by every draw, on the main thread.
        private static readonly CommandBuffer CommandBuffer = new() { name = "PLUME object ids" };
        private static readonly List<Renderer> Drawn = new();
        private static readonly List<Material> Materials = new();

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
        /// the matrices and color as ObjectId's does.
        /// </summary>
        /// <param name="view">World to view matrix, looking along -Z.</param>
        /// <param name="projection">Projection matrix, in OpenGL convention.</param>
        /// <param name="color">The color of each renderer, by its index.</param>
        public static void Draw(RenderTexture target, Matrix4x4 view, Matrix4x4 projection,
            IReadOnlyList<Renderer> renderers, Func<int, Vector4> color, Material material, int pass)
        {
            var cmd = CommandBuffer;
            cmd.Clear();
            cmd.SetRenderTarget(target);
            cmd.ClearRenderTarget(true, true, Color.clear);
            cmd.SetGlobalMatrix(ViewProjectionProperty, GL.GetGPUProjectionMatrix(projection, true) * view);

            for (var i = 0; i < renderers.Count; i++)
            {
                cmd.SetGlobalVector(ObjectIdProperty, color(i));
                cmd.SetGlobalMatrix(ObjectToWorldProperty, DrawMatrix(renderers[i]));

                // One submesh per material, as the renderer draws them.
                renderers[i].GetSharedMaterials(Materials);
                var subMeshCount = Mathf.Max(1, Materials.Count);
                for (var subMesh = 0; subMesh < subMeshCount; subMesh++)
                    cmd.DrawRenderer(renderers[i], material, subMesh, pass);
            }

            Graphics.ExecuteCommandBuffer(cmd);
        }

        /// <summary>The matrix a renderer is drawn with: a skinned mesh is skinned relative to its root bone.</summary>
        public static Matrix4x4 DrawMatrix(Renderer r)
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
