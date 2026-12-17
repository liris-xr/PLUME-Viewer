namespace PLUME.Viewer
{
    /// <summary>How a gaze source is read over its whole record (see <see cref="GazeReading"/>).</summary>
    internal enum GazeReadingState
    {
        /// <summary>The record has no gaze of the source.</summary>
        NoGaze,

        /// <summary>The record tells the frame: the gaze is read in it.</summary>
        FrameRecorded,

        /// <summary>The record doesn't tell the frame: no gaze is read until the user chooses it.</summary>
        FrameNeeded,

        /// <summary>The record doesn't tell the frame: the gaze is read in the one the user chose.</summary>
        FrameChosen,

        /// <summary>The only gaze is the head pose: none is read until the user accepts it.</summary>
        HeadPoseNeeded,

        /// <summary>The only gaze is the head pose, read as the gaze at the user's request.</summary>
        HeadPoseAccepted
    }

    /// <summary>
    /// How a gaze source is read, decided once for its whole record, from what the record tells of where the gaze
    /// comes from, then from the user's choice: in which frame, and why. Only whether each sample is usable varies
    /// over time.
    /// </summary>
    internal readonly struct GazeReading
    {
        public GazeReading(GazeReadingState state, string reason,
            EyeGazeCoordinateSystem frame = EyeGazeCoordinateSystem.TrackingSpace)
        {
            State = state;
            Reason = reason;
            Frame = frame;
        }

        public GazeReadingState State { get; }

        /// <summary>Why the gaze is read this way, for the user, e.g. "OpenXR eye gaze in the rig's tracking space",
        /// or "the record doesn't say where the gaze comes from"; null without gaze.</summary>
        public string Reason { get; }

        /// <summary>The frame the gaze poses are relative to, once read.</summary>
        public EyeGazeCoordinateSystem Frame { get; }

        /// <summary>Whether the gaze is read: in the frame recorded or chosen, or the head pose accepted.</summary>
        public bool IsRead => State is GazeReadingState.FrameRecorded or GazeReadingState.FrameChosen
            or GazeReadingState.HeadPoseAccepted;

        /// <summary>This reading once the user's choice applies: their frame when the record doesn't tell one, the
        /// head pose when it is the only gaze and they accept it.</summary>
        public GazeReading With(EyeGazeCoordinateSystem? frameChoice, bool headPoseAccepted) => State switch
        {
            GazeReadingState.FrameNeeded when frameChoice is { } frame =>
                new GazeReading(GazeReadingState.FrameChosen, Reason, frame),
            GazeReadingState.HeadPoseNeeded when headPoseAccepted =>
                new GazeReading(GazeReadingState.HeadPoseAccepted, Reason),
            _ => this
        };
    }
}
