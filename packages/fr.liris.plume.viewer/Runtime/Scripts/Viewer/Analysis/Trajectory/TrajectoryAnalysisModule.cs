using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using PLUME.Sample;
using PLUME.Sample.Common;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;
using Quaternion = UnityEngine.Quaternion;

namespace PLUME.Viewer.Analysis.Trajectory
{
    public class TrajectoryAnalysisModule : AnalysisModule<TrajectoryAnalysisModuleResult,
        TrajectoryAnalysisModuleParameters>
    {
        // The object the viewer's scenes suggested by default, that of the record they were set up for: other
        // records do not have it, the hint falling back to the main camera. The other defaults are the options'.
        private const string DefaultObjectId = "33b60d91957b471caf8b05fbcfd37d5d";

        private ObjectPickerField _objectField;
        private MarkerPickerField _markersField;
        private Toggle _teleportationSegments;
        private FloatField _teleportationToleranceField;
        private FloatField _decimationToleranceField;
        private Toggle _includeRotations;

        public override string Title => "Trajectory";

        protected internal override string OptionsPath => "UI/Uxml/Analysis/Trajectory/trajectory_options";

        internal override int Order => 3;

        protected override TrajectoryAnalysisModuleResult NewResult(TrajectoryAnalysisModuleParameters parameters) =>
            new(parameters);

        protected override IEnumerator Fill(TrajectoryAnalysisModuleResult result,
            TrajectoryAnalysisModuleParameters parameters)
        {
            var teleportationIndices = new List<int>();
            var markersIndices = new List<int>();
            var points = new List<TrajectorySegmentPoint>();
            var teleportationToleranceSq = parameters.TeleportationTolerance * parameters.TeleportationTolerance;

            // Each marker shown is at the first point at or after its time.
            var markers = parameters.VisibleMarkers == null
                ? new List<RawSample<Marker>>()
                : Queries.Markers().Where(sample => parameters.VisibleMarkers.Contains(sample.Payload.Label)).ToList();
            var nextMarker = 0;

            void AddPoint(ulong time, ObjectPose pose)
            {
                // TODO: if frame contains a teleportation sample, add a new segment, instead of using a threshold

                Quaternion? rotation = parameters.IncludeRotations ? pose.Rotation : null;
                var point = new TrajectorySegmentPoint(time, pose.Position, rotation, null);

                if (points.Count > 0 && (points[^1].Position - point.Position).sqrMagnitude >= teleportationToleranceSq)
                {
                    teleportationIndices.Add(points.Count);
                    result.Segments.Add(new List<TrajectorySegmentPoint>());
                }

                for (; nextMarker < markers.Count && markers[nextMarker].Timestamp <= point.Time; nextMarker++)
                {
                    point.Marker = markers[nextMarker].Payload;
                    markersIndices.Add(points.Count);
                }

                points.Add(point);
                result.Segments[^1].Add(point);
            }

            // Where the object is in the last frame held, null while it is not there.
            ObjectPose? lastPose = null;
            yield return Queries.HeldFrames(frame =>
            {
                lastPose = frame.PoseOf(parameters.ObjectIdentifier);
                // The frame holding the range's start is its first point, at the start.
                if (lastPose is { } pose)
                    AddPoint(Math.Max(frame.Timestamp, result.StartTime), pose);
            });

            // And the last frame held holds the range's end, its last point.
            if (lastPose is { } endPose)
                AddPoint(result.EndTime, endPose);

            if (Queries.Missing("object", parameters.ObjectIdentifier) is { } missing)
                FailGeneration(missing);

            // Simplify trajectory but make sure that we keep the points with markers and teleportation intact
            var pointsToKeep = new List<int>();
            LineUtility.Simplify(points.Select(point => point.Position).ToList(), parameters.DecimationTolerance,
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

            result.Segments.Clear();
            result.Segments.AddRange(segments);
        }

        protected internal override void SetUpOptions(VisualElement options)
        {
            _objectField = options.Q<ObjectPickerField>("object-id");
            _markersField = options.Q<MarkerPickerField>("markers");
            _teleportationSegments = options.Q<Toggle>("teleportation-segments");
            _teleportationToleranceField = options.Q<FloatField>("teleportation-tolerance");
            _decimationToleranceField = options.Q<FloatField>("decimation-tolerance");
            _includeRotations = options.Q<Toggle>("include-rotations");

            _objectField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(DefaultObjectId),
                ObjectHints.Tagged("MainCamera"));
        }

        protected internal override TrajectoryAnalysisModuleParameters ReadParameters() => new()
        {
            ObjectIdentifier = _objectField.References.FirstOrDefault(),
            VisibleMarkers = _markersField.Labels.ToArray(),
            IncludeRotations = _includeRotations.value,
            TeleportationSegments = _teleportationSegments.value,
            TeleportationTolerance = _teleportationToleranceField.value,
            DecimationTolerance = _decimationToleranceField.value
        };

        // The segments with points: an empty trajectory has none.
        protected internal override ResultCard CardOf(TrajectoryAnalysisModuleResult result,
            Func<Guid, string> nameOf) =>
            result.GenerationParameters.Describe(result.Segments.Count(segment => segment.Count > 0), nameOf);
    }
}