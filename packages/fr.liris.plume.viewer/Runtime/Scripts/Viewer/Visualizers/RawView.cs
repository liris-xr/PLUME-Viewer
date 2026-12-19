using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// The data a buffer view shows, rather than its colors, as 32-bit floats, rows from the bottom: e.g. the depth in
    /// metres, or the ids of the objects seen. Made by <see cref="Read"/>, for an EXR file.
    /// </summary>
    public sealed class RawView
    {
        /// <summary>Largest integer a float holds exactly, 2^24: ids are refused beyond.</summary>
        public const float MaxExactInteger = 16777216f;

        /// <summary>
        /// Reads <paramref name="source"/>, which shows <paramref name="view"/> of <paramref name="camera"/>, a frame
        /// or so later and without stalling: the render's linear colors, the depth, the normals, the world positions,
        /// the ids, the barycentric coordinates or the positions in the meshes. Given to <paramref name="failed"/>
        /// instead when it fails.
        /// </summary>
        /// <param name="objects">The components the ids stand for, for the id views.</param>
        /// <param name="read">Called once read, after <paramref name="readBack"/>.</param>
        /// <param name="readBack">Called once the source was read back, e.g. to release it, even on a failure.
        /// </param>
        public static void Read(Texture source, BufferView view, Camera camera, IReadOnlyList<Component> objects,
            Action<RawView> read, Action<string> failed, Action readBack = null)
        {
            // Captured now: the camera may move meanwhile.
            var far = camera.farClipPlane;
            var projection = camera.projectionMatrix;
            var cameraToWorld = camera.cameraToWorldMatrix;
            var orthographic = camera.orthographic;

            var depth = view is BufferView.Depth or BufferView.WorldPosition or BufferView.ViewPosition;
            AsyncGPUReadback.Request(source, 0, depth ? TextureFormat.RFloat : TextureFormat.RGBAFloat, request =>
            {
                readBack?.Invoke();
                if (request.hasError)
                {
                    failed("Reading the view back from the GPU failed.");
                    return;
                }

                var pixels = request.GetData<float>().ToArray();
                var raw = new RawView { Width = request.width, Height = request.height };

                try
                {
                    switch (view)
                    {
                        case BufferView.Rgb:
                            (raw.Pixels, raw.Channels) = (pixels, 4);
                            raw.Meaning = new[] { "RGBA: the render's linear colors, after the camera's post-processing" };
                            break;
                        case BufferView.Depth:
                            (raw.Pixels, raw.Channels) = (Depth(pixels, far), 1);
                            raw.Meaning = new[]
                                { "Y: depth along the camera's view axis, in metres; +inf where there is no surface" };
                            break;
                        case BufferView.WorldPosition:
                            raw.Pixels = WorldPositions(pixels, raw.Width, raw.Height, projection, cameraToWorld,
                                orthographic, far);
                            raw.Channels = 3;
                            raw.Meaning = new[] { "RGB: world position XYZ, in metres; NaN where there is no surface" };
                            break;
                        case BufferView.ViewPosition:
                            raw.Pixels = WorldPositions(pixels, raw.Width, raw.Height, projection,
                                BufferViewRenderer.ViewPositionAxes, orthographic, far);
                            raw.Channels = 3;
                            raw.Meaning = new[]
                            {
                                "RGB: position XYZ in the camera's view, in metres, X right, Y up, Z the depth; NaN " +
                                "where there is no surface"
                            };
                            break;
                        case BufferView.Normals:
                            (raw.Pixels, raw.Channels) = (Masked(pixels, 3), 3);
                            raw.Meaning = new[]
                            {
                                "RGB: world space shading normal XYZ, normal maps included, unit length; NaN where " +
                                "there is no surface"
                            };
                            break;
                        case BufferView.Barycentrics:
                            (raw.Pixels, raw.Channels) = (Masked(pixels, 3), 3);
                            raw.Meaning = new[]
                            {
                                "RGB: barycentric coordinates in the triangle, of its vertices 0, 1 and 2, summing " +
                                "to 1; NaN where there is no surface"
                            };
                            break;
                        case BufferView.LocalPosition:
                            (raw.Pixels, raw.Channels) = (Masked(pixels, 3), 3);
                            raw.Meaning = new[]
                            {
                                "RGB: position XYZ in the object's mesh, in its units (metres unless the mesh is " +
                                "scaled), a skinned mesh's in its bind pose; NaN where there is no surface"
                            };
                            break;
                        default:
                            (raw.Pixels, raw.Channels, raw.Objects) = (Ids(pixels), 2, objects);
                            raw.Meaning = new[]
                            {
                                "R: object id, an index into this file's objects; 0 where there is no surface",
                                "G: triangle index in the object's mesh, its submeshes' triangles counted in order; " +
                                "0 where there is no surface (where R is 0)",
                                "B: unused, written as 1 by Unity's EXR encoder"
                            };
                            break;
                    }
                }
                catch (OverflowException e)
                {
                    failed(e.Message);
                    return;
                }

                read(raw);
            });
        }

        public int Width;
        public int Height;

        /// <summary>The channels of each pixel, one after the other.</summary>
        public float[] Pixels;

        /// <summary>Values per pixel: 1, 2, 3 or 4.</summary>
        public int Channels;

        /// <summary>What each channel holds and in which unit, by the EXR file's channel names.</summary>
        public string[] Meaning;

        /// <summary>Components drawn, the object id of each its index + 1, for the id views; null otherwise.
        /// </summary>
        public IReadOnlyList<Component> Objects;

        /// <summary>
        /// The depth in metres from its buffer, 1 channel: +inf where the camera sees no surface, which the buffer holds
        /// at the <paramref name="far"/> plane, as <c>DepthRange</c> takes it.
        /// </summary>
        public static float[] Depth(float[] depth, float far)
        {
            var sky = far * 0.999f;
            var metres = new float[depth.Length];
            for (var i = 0; i < depth.Length; i++)
                metres[i] = depth[i] >= sky ? float.PositiveInfinity : depth[i];
            return metres;
        }

        /// <summary>
        /// The world position of each pixel, 3 channels, from its depth along the view axis: NaN where there is no
        /// surface. The matrices are the camera's in OpenGL convention, as <see cref="Camera.projectionMatrix"/> and
        /// <see cref="Camera.cameraToWorldMatrix"/>.
        /// </summary>
        public static float[] WorldPositions(float[] depth, int width, int height, Matrix4x4 projection,
            Matrix4x4 cameraToWorld, bool orthographic, float far)
        {
            var inverse = projection.inverse;
            var sky = far * 0.999f;
            var positions = new float[width * height * 3];

            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = y * width + x;
                var d = depth[i];
                Vector3 world;

                if (d >= sky)
                {
                    world = new Vector3(float.NaN, float.NaN, float.NaN);
                }
                else
                {
                    // On the near plane, then along the pixel's ray to the depth: the view looks along -Z.
                    var near = inverse.MultiplyPoint(new Vector3((x + 0.5f) / width * 2 - 1,
                        (y + 0.5f) / height * 2 - 1, -1));
                    var view = orthographic ? new Vector3(near.x, near.y, -d) : near * (d / -near.z);
                    world = cameraToWorld.MultiplyPoint(view);
                }

                positions[i * 3] = world.x;
                positions[i * 3 + 1] = world.y;
                positions[i * 3 + 2] = world.z;
            }

            return positions;
        }

        /// <summary>The first <paramref name="channels"/> of RGBA pixels, NaN where A is 0, i.e. no surface.</summary>
        public static float[] Masked(float[] rgba, int channels)
        {
            var count = rgba.Length / 4;
            var result = new float[count * channels];
            for (var i = 0; i < count; i++)
            for (var c = 0; c < channels; c++)
                result[i * channels + c] = rgba[i * 4 + 3] > 0 ? rgba[i * 4 + c] : float.NaN;
            return result;
        }

        /// <summary>
        /// The object id and the triangle index of RGBA pixels, 2 channels, 0 and 0 where there is no surface.
        /// </summary>
        /// <exception cref="OverflowException">An id or index a float does not hold exactly, from 2^24.</exception>
        public static float[] Ids(float[] rgba)
        {
            var count = rgba.Length / 4;
            var ids = new float[count * 2];
            for (var i = 0; i < count; i++)
            {
                for (var c = 0; c < 2; c++)
                {
                    var value = rgba[i * 4 + c];
                    if (value >= MaxExactInteger)
                        throw new OverflowException(
                            $"An {(c == 0 ? "object id" : "triangle index")} reaches 2^24, beyond what a 32-bit " +
                            "float holds exactly: the ids can't be exported.");
                    ids[i * 2 + c] = value;
                }
            }

            return ids;
        }
    }
}
