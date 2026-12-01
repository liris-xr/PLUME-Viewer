using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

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

        /// <param name="viewportPoint">Point in the viewport of <paramref name="camera"/>, (0, 0) at bottom
        /// left.</param>
        /// <returns>The frontmost renderer at that point, or null.</returns>
        public static Renderer Pick(Camera camera, Vector2 viewportPoint, IEnumerable<Renderer> renderers)
        {
            var ray = camera.ViewportPointToRay(viewportPoint);
            var candidates = new List<Renderer>();

            foreach (var r in renderers)
            {
                if (IsDrawn(r, camera) && r.bounds.IntersectRay(ray))
                    candidates.Add(r);
            }

            if (candidates.Count == 0)
                return null;

            if (_readback == null)
                _readback = new Texture2D(1, 1, TextureFormat.RGBA32, false, true)
                    { hideFlags = HideFlags.HideAndDontSave };

            var target = RenderTexture.GetTemporary(
                new RenderTextureDescriptor(1, 1, RenderTextureFormat.ARGB32, 24) { sRGB = false });

            Draw(target, camera, PixelMatrix(viewportPoint, camera.pixelWidth, camera.pixelHeight), candidates,
                index => EncodeId(index + 1));

            var previousActive = RenderTexture.active;
            RenderTexture.active = target;
            _readback.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
            RenderTexture.active = previousActive;
            RenderTexture.ReleaseTemporary(target);

            var pixel = _readback.GetPixels32()[0];
            var id = pixel.r | pixel.g << 8 | pixel.b << 16;
            return id > 0 && id <= candidates.Count ? candidates[id - 1] : null;
        }

        /// <summary>Draws the silhouette of <paramref name="renderers"/> seen by the camera, in white.</summary>
        public static void DrawSilhouette(RenderTexture target, Camera camera, IEnumerable<Renderer> renderers)
        {
            var drawn = new List<Renderer>();

            foreach (var r in renderers)
            {
                if (IsDrawn(r, camera))
                    drawn.Add(r);
            }

            Draw(target, camera, Matrix4x4.identity, drawn, _ => Vector4.one);
        }

        // Only what the camera can render: an object it does not show must not be picked.
        private static bool IsDrawn(Renderer r, Camera camera)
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

            using var cmd = new CommandBuffer { name = "PLUME object ids" };
            cmd.SetRenderTarget(target);
            cmd.ClearRenderTarget(true, true, Color.clear);
            cmd.SetGlobalMatrix(ViewProjectionProperty,
                GL.GetGPUProjectionMatrix(projectionOffset * camera.projectionMatrix, true) *
                camera.worldToCameraMatrix);

            for (var i = 0; i < renderers.Count; i++)
            {
                cmd.SetGlobalVector(ObjectIdProperty, color(i));
                cmd.SetGlobalMatrix(ObjectToWorldProperty, DrawMatrix(renderers[i]));

                // One submesh per material, as the renderer draws them.
                for (var subMesh = 0; subMesh < Mathf.Max(1, renderers[i].sharedMaterials.Length); subMesh++)
                    cmd.DrawRenderer(renderers[i], _material, subMesh, 0);
            }

            Graphics.ExecuteCommandBuffer(cmd);
        }

        // A skinned mesh is skinned relative to its root bone, with whose matrix it is drawn.
        private static Matrix4x4 DrawMatrix(Renderer r)
        {
            return r is SkinnedMeshRenderer { rootBone: { } rootBone }
                ? rootBone.localToWorldMatrix
                : r.localToWorldMatrix;
        }

        // Zooms the projection on the pixel at the point, so that it covers the whole 1x1 target.
        private static Matrix4x4 PixelMatrix(Vector2 viewportPoint, int width, int height)
        {
            var matrix = Matrix4x4.identity;
            matrix.m00 = width;
            matrix.m11 = height;
            matrix.m03 = -width * (viewportPoint.x * 2 - 1);
            matrix.m13 = -height * (viewportPoint.y * 2 - 1);
            return matrix;
        }

        private static Vector4 EncodeId(int id)
        {
            return new Vector4(id & 0xFF, (id >> 8) & 0xFF, (id >> 16) & 0xFF, 255) / 255f;
        }
    }
}
