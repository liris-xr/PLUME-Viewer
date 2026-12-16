using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using Quaternion = UnityEngine.Quaternion;

namespace PLUME.Viewer.Analyses.Trajectory
{
    public class TrajectoryAnalysis : Analysis<TrajectoryParameters,
        TrajectoryResult>
    {
        public override string Title => "Trajectory";

        protected override int Order => 3;

        public override async Task<TrajectoryResult> Generate(
            TrajectoryParameters parameters)
        {
            var trajectory = new PathOverTime(parameters.TeleportSegments);
            var range = parameters.Range;
            var teleportationIndices = new List<int>();
            var markersIndices = new List<int>();
            var points = new List<TrajectorySegmentPoint>();
            var teleportationToleranceSq = parameters.TeleportTolerance * parameters.TeleportTolerance;

            // Each marker shown is at the first point at or after its time.
            var markers = parameters.Markers == null
                ? new List<MarkerSample>()
                : parameters.Record.Markers.Where(marker => marker.Time >= range.Start && marker.Time <= range.End &&
                                                           parameters.Markers.Contains(marker.Label)).ToList();
            var nextMarker = 0;

            void AddPoint(double time, Pose pose)
            {
                // TODO: if frame contains a teleportation sample, add a new segment, instead of using a threshold

                Quaternion? rotation = parameters.IncludeRotations ? pose.rotation : null;
                var point = new TrajectorySegmentPoint(time, pose.position, rotation, null);

                if (points.Count > 0 && (points[^1].Position - point.Position).sqrMagnitude >= teleportationToleranceSq)
                    teleportationIndices.Add(points.Count);

                for (; nextMarker < markers.Count && markers[nextMarker].Time <= point.Time; nextMarker++)
                {
                    point.Marker = markers[nextMarker].Label;
                    markersIndices.Add(points.Count);
                }

                points.Add(point);
            }

            // Where the object is in the last frame held, null while it is not there.
            Pose? lastPose = null;
            await foreach (var frame in parameters.Record.ReplayFramesAsync(range))
            {
                lastPose = frame.PoseOf(parameters.Object);
                // The frame holding the range's start is its first point, at the start.
                if (lastPose is { } pose)
                    AddPoint(Math.Max(frame.Time, range.Start), pose);
            }

            // And the last frame held holds the range's end, its last point.
            if (lastPose is { } endPose)
                AddPoint(range.End, endPose);

            // Simplify trajectory but make sure that we keep the points with markers and teleportation intact
            var pointsToKeep = new List<int>();
            LineUtility.Simplify(points.Select(point => point.Position).ToList(), parameters.Decimation,
                pointsToKeep);

            foreach (var teleportationIndex in teleportationIndices)
            {
                pointsToKeep.Add(teleportationIndex);

                if (teleportationIndex > 0)
                {
                    pointsToKeep.Add(teleportationIndex - 1);
                }
            }

            pointsToKeep.AddRange(markersIndices);
            // Once each: a point kept for several reasons would be drawn, and labelled, several times.
            pointsToKeep = pointsToKeep.Distinct().OrderBy(index => index).ToList();

            var nSegments = teleportationIndices.Count + 1;
            var segments = new List<TrajectorySegmentPoint>[nSegments];

            for (var segmentIdx = 0; segmentIdx < nSegments; ++segmentIdx)
            {
                int startIdx;
                int endIdx;

                if (nSegments == 1)
                {
                    startIdx = 0;
                    endIdx = points.Count - 1;
                }
                else if (segmentIdx == 0)
                {
                    startIdx = 0;
                    endIdx = teleportationIndices[segmentIdx] - 1;
                }
                else if (segmentIdx == nSegments - 1)
                {
                    startIdx = teleportationIndices[segmentIdx - 1];
                    endIdx = points.Count - 1;
                }
                else
                {
                    startIdx = teleportationIndices[segmentIdx - 1];
                    endIdx = teleportationIndices[segmentIdx] - 1;
                }

                segments[segmentIdx] = pointsToKeep.Where(i => i >= startIdx && i <= endIdx).Select(idx => points[idx])
                    .ToList();
            }

            foreach (var segment in segments)
            {
                trajectory.Break();
                foreach (var point in segment)
                    trajectory.Add(new PathPoint(point.Time, point.Position, point.Rotation, point.Marker));
            }

            return new TrajectoryResult(trajectory);
        }

        // The segments with points: an empty trajectory has none.
        protected override void Describe(TrajectoryResult result, ResultCard card) =>
            card.AddRow("Segments", $"{result.Trajectory.Segments.Count(segment => segment.Count > 0)}");
    }
}