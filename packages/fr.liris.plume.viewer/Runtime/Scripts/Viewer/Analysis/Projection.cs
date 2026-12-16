using System;
using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// Where values are added from a point, as through a lens: the first visible surface of the scene from its origin
    /// in its frustum gets them, everything replayed in the frame blocking (see <see cref="Frame.Hide{T}"/>), e.g. a
    /// controller's ray or the eye gaze (see <see cref="SpatialValues.Add(Frame, Projection, Func{ProjectionSample, Liris.SymbolicFormulas.SymbolicFloat})"/>).
    /// Its parameters are the graphics standard's, as Unity's <see cref="Camera"/>.
    /// </summary>
    public sealed class Projection
    {
        // A far plane at infinity cannot be a matrix's: the whole scene is taken to be within it.
        // shortcut: 1 km, as the projections did so far; derive it from the scene's bounds if larger scenes appear.
        private const float SceneFar = 1000;

        private Projection(Vector3 origin, Vector3 direction, Vector3 up, Matrix4x4 lens)
        {
            if (direction == Vector3.zero)
                throw new ArgumentException("The direction is zero: give where the projection casts.",
                    nameof(direction));
            if (Vector3.Cross(direction, up) == Vector3.zero)
                throw new ArgumentException("The up vector is zero or parallel to the direction: give one that " +
                                            "orients the image.", nameof(up));

            Pose = new Pose(origin, Quaternion.LookRotation(direction, up));
            Lens = lens;
        }

        /// <summary>Where it is, looking along its forward.</summary>
        internal Pose Pose { get; }

        /// <summary>How it projects, in OpenGL convention: <see cref="Camera.projectionMatrix"/>'s.</summary>
        internal Matrix4x4 Lens { get; }

        /// <summary>
        /// A projection with perspective, as a camera's: from <paramref name="origin"/>, casting along
        /// <paramref name="direction"/>, its image upright along <paramref name="up"/> (made perpendicular to the
        /// direction, as <see cref="Quaternion.LookRotation(Vector3, Vector3)"/> does).
        /// </summary>
        /// <param name="fieldOfView">The full vertical angle, in degrees, strictly between 0 and 180.</param>
        /// <param name="aspect">The width of the image over its height.</param>
        /// <param name="near">The distance from the origin, in metres, where it starts; above 0.</param>
        /// <param name="far">The distance where it ends; the whole scene by default.</param>
        /// <exception cref="ArgumentException">The direction is zero, or the up vector zero or parallel to it.
        /// </exception>
        /// <exception cref="ArgumentOutOfRangeException">The field of view, aspect, near or far is out of range.
        /// </exception>
        public static Projection Perspective(Vector3 origin, Vector3 direction, Vector3 up, float fieldOfView,
            float aspect = 1, float near = 0.01f, float far = float.PositiveInfinity)
        {
            if (!(fieldOfView > 0 && fieldOfView < 180))
                throw new ArgumentOutOfRangeException(nameof(fieldOfView), fieldOfView,
                    "The field of view is the full vertical angle in degrees, strictly between 0 and 180.");
            if (!(near > 0))
                throw new ArgumentOutOfRangeException(nameof(near), near, "A perspective's near plane is above 0.");
            CheckAspectAndFar(aspect, near, ref far);
            return new Projection(origin, direction, up, Matrix4x4.Perspective(fieldOfView, aspect, near, far));
        }

        /// <summary>
        /// A projection without perspective, a beam of parallel rays: from <paramref name="origin"/>, casting along
        /// <paramref name="direction"/>, its image upright along <paramref name="up"/> (made perpendicular to the
        /// direction, as <see cref="Quaternion.LookRotation(Vector3, Vector3)"/> does), centred on the origin.
        /// </summary>
        /// <param name="height">The full height of the image, in metres (not Unity's half-height
        /// <c>orthographicSize</c>).</param>
        /// <param name="aspect">The width of the image over its height.</param>
        /// <param name="near">The distance from the origin, in metres, where it starts.</param>
        /// <param name="far">The distance where it ends; the whole scene by default.</param>
        /// <exception cref="ArgumentException">The direction is zero, or the up vector zero or parallel to it.
        /// </exception>
        /// <exception cref="ArgumentOutOfRangeException">The height, aspect, near or far is out of range.</exception>
        public static Projection Orthographic(Vector3 origin, Vector3 direction, Vector3 up, float height,
            float aspect = 1, float near = 0, float far = float.PositiveInfinity)
        {
            if (!(height > 0))
                throw new ArgumentOutOfRangeException(nameof(height), height, "The height is above 0.");
            if (!(near >= 0))
                throw new ArgumentOutOfRangeException(nameof(near), near, "The near plane is at 0 or beyond.");
            CheckAspectAndFar(aspect, near, ref far);
            var halfHeight = height / 2;
            var halfWidth = halfHeight * aspect;
            return new Projection(origin, direction, up,
                Matrix4x4.Ortho(-halfWidth, halfWidth, -halfHeight, halfHeight, near, far));
        }

        /// <summary>A projection from a lens matrix, as the analyses built them so far.</summary>
        internal static Projection FromLens(Pose pose, Matrix4x4 lens) =>
            new(pose.position, pose.forward, pose.up, lens);

        private static void CheckAspectAndFar(float aspect, float near, ref float far)
        {
            if (!(aspect > 0) || float.IsInfinity(aspect))
                throw new ArgumentOutOfRangeException(nameof(aspect), aspect, "The aspect is above 0.");
            if (float.IsPositiveInfinity(far))
                far = Mathf.Max(SceneFar, near * 2);
            if (!(far > near))
                throw new ArgumentOutOfRangeException(nameof(far), far, "The far plane is beyond the near one.");
        }
    }
}
