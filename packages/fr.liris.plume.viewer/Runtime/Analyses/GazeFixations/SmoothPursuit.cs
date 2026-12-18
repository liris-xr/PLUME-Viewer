using System.Collections.Generic;
using UnityEngine;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    /// <summary>Where a gaze sample lands, kept on what it hits to be placed in any frame (see
    /// <see cref="PlaceIn"/>).</summary>
    public readonly struct PursuitPoint
    {
        internal PursuitPoint(double time, FixationTarget target, RecordedObject<GameObject> obj, Vector3 local,
            SurfacePoint? surface, Vector3 eye, Vector3 gaze)
        {
            Time = time;
            Target = target;
            Object = obj;
            Local = local;
            Surface = surface;
            Eye = eye;
            Gaze = gaze;
        }

        /// <summary>In seconds from the record's start.</summary>
        public double Time { get; }

        public FixationTarget Target { get; }

        /// <summary>The object hit; empty unless <see cref="Target"/> is an object.</summary>
        public RecordedObject<GameObject> Object { get; }

        /// <summary>Where it lands, in metres in the object's frame (in the world for unidentified geometry or a spot
        /// in the world); for the sky, the gaze's direction.</summary>
        public Vector3 Local { get; }

        /// <summary>The point of the object's surface hit; null when it hit no mesh renderer of the object.</summary>
        public SurfacePoint? Surface { get; }

        /// <summary>The eye, in the world.</summary>
        public Vector3 Eye { get; }

        /// <summary>The gaze's direction, in the world.</summary>
        public Vector3 Gaze { get; }

        /// <summary>Where it is in a frame: on its object's surface as the frame has it, or where the object is when
        /// the surface cannot be located there (see <see cref="Frame.Locate"/>); for the sky, 1 m along the gaze from
        /// the eye; null while its object is gone.</summary>
        public Vector3? PlaceIn(Frame frame)
        {
            switch (Target)
            {
                case FixationTarget.Sky:
                    return Eye + Local;
                case FixationTarget.Unidentified:
                case FixationTarget.World:
                    return Local;
            }

            if (frame.PoseOf(Object) is not { } pose)
                return null;
            if (Surface is { } surface && frame.Locate(surface) is { } located)
                return located.Position;
            return pose.position + pose.rotation * Local;
        }
    }

    /// <summary>Gaze samples in a row that move steadily in the world as the eye follows a target, neither a fixation
    /// nor a saccade (see <see cref="GazeFixationDetector"/>): a spot of an object that moves, the gaze held on it, or
    /// something moving over what the gaze looks at.</summary>
    public sealed class SmoothPursuit
    {
        internal SmoothPursuit(double start, double end, FixationTarget target, RecordedObject<GameObject> obj,
            IReadOnlyList<PursuitPoint> path, float meanVelocity)
        {
            Start = start;
            End = end;
            Target = target;
            Object = obj;
            Path = path;
            MeanVelocity = meanVelocity;
        }

        /// <summary>Its first sample's time, in seconds from the record's start.</summary>
        public double Start { get; }

        /// <summary>Its last sample's time, in seconds from the record's start.</summary>
        public double End { get; }

        /// <summary>In seconds.</summary>
        public double Duration => End - Start;

        /// <summary>What most of its samples hit.</summary>
        public FixationTarget Target { get; }

        /// <summary>The object most of its samples hit, followed or moved over by the gaze; empty unless
        /// <see cref="Target"/> is an object.</summary>
        public RecordedObject<GameObject> Object { get; }

        /// <summary>Where the gaze went, from its first sample to its last, its points at least 1° apart.</summary>
        public IReadOnlyList<PursuitPoint> Path { get; }

        /// <summary>The speed of the gaze, in degrees per second, from the eye: of the spot it follows in the world, or
        /// over what it looks at.</summary>
        public float MeanVelocity { get; }

        /// <summary>How far the gaze went, in degrees, from the eye.</summary>
        public float AngularLength => MeanVelocity * (float)Duration;

        /// <summary>Its object's name, as the hierarchy named it when first hit, "(sky)" or "(unidentified)"; null
        /// unless found by <see cref="GazeFixationDetector.DetectAsync"/>.</summary>
        public string Name { get; internal set; }
    }
}
