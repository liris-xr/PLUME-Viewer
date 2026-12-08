using System;
using System.Globalization;

namespace PLUME.Viewer.Analysis.Trajectory
{
    public struct TrajectoryAnalysisModuleParameters : IAnalysisParameters
    {
        public Guid ObjectIdentifier;
        public ulong StartTime;
        public ulong EndTime;
        public bool IncludeRotations;
        public float TeleportationTolerance;
        public bool TeleportationSegments;
        public float DecimationTolerance;
        public string[] VisibleMarkers;

        public string MissingInput(Record record) =>
            AnalysisParameters.MissingRecordOrTimeRange(record, StartTime, EndTime)
            ?? (ObjectIdentifier == Guid.Empty ? "Choose an object to generate." : null);

        /// <summary>The card of the result generated with these parameters.</summary>
        /// <param name="segments">How many segments it has.</param>
        /// <param name="nameOf">The name the hierarchy shows of an object.</param>
        public ResultCard Describe(int segments, Func<Guid, string> nameOf)
        {
            var markers = string.Join(", ", VisibleMarkers);
            return new ResultCard(StartTime, EndTime, ResultCard.Brief(new[] { ObjectIdentifier }, "objects", nameOf),
                $"Segments: {segments}", null,
                new[]
                {
                    new ResultParameter("Object", new[] { ObjectIdentifier }),
                    markers.Length > 0
                        ? new ResultParameter("Markers", markers)
                        : new ResultParameter("Markers", "None", true),
                    new ResultParameter("Include rotations", IncludeRotations),
                    new ResultParameter("Teleport tolerance (m)",
                        TeleportationTolerance.ToString(CultureInfo.InvariantCulture)),
                    new ResultParameter("Teleport segments", TeleportationSegments),
                    new ResultParameter("Decimation tolerance (m)",
                        DecimationTolerance.ToString(CultureInfo.InvariantCulture))
                });
        }
    }
}
