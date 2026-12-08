using System;
using System.Collections.Generic;
using UnityEngine;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// The data a buffer view shows, rather than its colors, as 32-bit floats, rows from the bottom: e.g. the depth in
    /// metres, or the ids of the objects seen. Made by <see cref="BuffersOverlay.ReadRaw"/>, for an EXR file.
    /// </summary>
    public sealed class RawView
    {
        /// <summary>Largest integer a float holds exactly, 2^24: ids are refused beyond.</summary>
        public const float MaxExactInteger = 16777216f;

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
