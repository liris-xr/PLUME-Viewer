using System;
using UnityEngine;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    /// <summary>
    /// A spot the gaze landed on, kept on what it landed on to be placed in any frame by one rule (see
    /// <see cref="PlaceIn(Frame)"/>): on a point of an object's surface as the surface moves and deforms, else where
    /// the object is; static in the world for unidentified geometry or a spot in the world; at infinity for the sky, a
    /// direction the same from any eye.
    /// </summary>
    public readonly struct AnchoredSpot
    {
        internal AnchoredSpot(FixationTarget target, RecordedObject<GameObject> obj, Vector3 local,
            Vector3 normal = default, SurfacePoint? surface = null, Vector3 surfaceOffset = default)
        {
            Target = target;
            Object = obj;
            Local = local;
            Normal = normal;
            Surface = surface;
            SurfaceOffset = surfaceOffset;
        }

        public FixationTarget Target { get; }

        /// <summary>The object it is on; empty unless <see cref="Target"/> is an object.</summary>
        public RecordedObject<GameObject> Object { get; }

        /// <summary>In metres in the object's frame (in the world for unidentified geometry or a spot in the world);
        /// for the sky, the direction it lies in.</summary>
        public Vector3 Local { get; }

        /// <summary>The normal of the surface there, towards the eye, in the frame of <see cref="Local"/>; for the sky,
        /// towards the eye.</summary>
        public Vector3 Normal { get; }

        /// <summary>The point of its object's surface it follows as the surface moves and deforms, e.g. on a skinned
        /// hand; null when it landed on no mesh renderer of the object.</summary>
        public SurfacePoint? Surface { get; }

        /// <summary>From <see cref="Surface"/> to the spot, in metres along the object's axes.</summary>
        public Vector3 SurfaceOffset { get; }

        /// <summary>
        /// Where it is in a frame, and the normal of its surface there, in the world: on its object's surface as the
        /// frame has it, or where the object is when the surface cannot be located there (see
        /// <see cref="Frame.Locate"/>); for the sky, its direction, at infinity from any eye; null while its object is
        /// gone, whether or not its surface could be located.
        /// </summary>
        public (Vector3 Position, Vector3 Normal)? PlaceIn(Frame frame)
        {
            // Not through PlaceIn(poseOf, locate): no delegate made per call.
            if (Target != FixationTarget.Object)
                return PlaceOn(default, null);
            if (frame.PoseOf(Object) is not { } pose)
                return null;
            return PlaceOn(pose, Surface is { } surface ? frame.Locate(surface) : null);
        }

        /// <summary>As <see cref="PlaceIn(Frame)"/>, the frame told by its queries.</summary>
        /// <param name="poseOf">The world pose of a recorded object, null while it is gone.</param>
        /// <param name="locate">Where a point of a surface is, null when it cannot be located; none when null.</param>
        public (Vector3 Position, Vector3 Normal)? PlaceIn(Func<RecordedObject<GameObject>, Pose?> poseOf,
            Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate = null)
        {
            if (Target != FixationTarget.Object)
                return PlaceOn(default, null);
            return poseOf(Object) is { } pose ? PlaceOn(pose, Located(locate)) : null;
        }

        /// <summary>From an eye towards it in a frame told by its queries (see <see cref="PlaceIn(Frame)"/>); for the
        /// sky, its direction; null while its object is gone.</summary>
        internal Vector3? From(Vector3 eye, Func<RecordedObject<GameObject>, Pose?> poseOf,
            Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate)
        {
            if (Target != FixationTarget.Object)
                return From(eye);
            return poseOf(Object) is { } pose ? From(eye, pose, locate) : null;
        }

        /// <summary>From an eye towards it, its object posed so; for the sky, its direction.</summary>
        internal Vector3 From(Vector3 eye, Pose objectPose = default,
            Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate = null) =>
            Target == FixationTarget.Sky ? Local : (PlaceOn(objectPose, Located(locate)).Position - eye).normalized;

        /// <summary>
        /// The rule: where it is, its object posed so and its surface point located so, each ignored unless it is on
        /// an object: at its surface point when located, else where its object places it.
        /// </summary>
        internal (Vector3 Position, Vector3 Normal) PlaceOn(Pose objectPose,
            (Vector3 Position, Vector3 Normal)? surfaceLocated)
        {
            if (Target != FixationTarget.Object)
                return (Local, Normal);
            if (surfaceLocated is { } located)
                return (located.Position + objectPose.rotation * SurfaceOffset, located.Normal);
            return (objectPose.position + objectPose.rotation * Local, objectPose.rotation * Normal);
        }

        // Where its surface point is, null without one or when it cannot be located.
        private (Vector3 Position, Vector3 Normal)? Located(
            Func<SurfacePoint, (Vector3 Position, Vector3 Normal)?> locate) =>
            Surface is { } surface ? locate?.Invoke(surface) : null;
    }
}
