using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace PLUME.Viewer
{
    /// <summary>
    /// The user's choice of how to read each gaze source of a record that doesn't tell it (see
    /// <see cref="GazeReading.With"/>): the frame chosen, or the head pose accepted; and whether the objects on its XR
    /// camera catch the gaze (see <see cref="GazeSource.CameraObjectsSeen"/>). Kept per source, by its XR camera
    /// and actions, so that a choice made in one panel follows the source into every panel reading it, whatever the
    /// others read. A result keeps the source it was generated with.
    /// </summary>
    internal static class GazeChoices
    {
        private static readonly ConditionalWeakTable<Record,
                Dictionary<(Guid Camera, string Position, string Rotation), (EyeGazeCoordinateSystem? Frame, bool
                    HeadPoseAccepted, bool CameraObjectsSeen)>>
            PerRecord = new();

        /// <summary>The choice made for a source of the record, none by default.</summary>
        public static (EyeGazeCoordinateSystem? Frame, bool HeadPoseAccepted, bool CameraObjectsSeen) Of(Record record,
            (Guid Camera, string Position, string Rotation) source) =>
            PerRecord.GetValue(record, _ => new()).GetValueOrDefault(source);

        public static void Set(Record record, (Guid Camera, string Position, string Rotation) source,
            (EyeGazeCoordinateSystem? Frame, bool HeadPoseAccepted, bool CameraObjectsSeen) choice) =>
            PerRecord.GetValue(record, _ => new())[source] = choice;
    }
}
