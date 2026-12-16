using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using PLUME.Sample;
using PLUME.Sample.Common;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;
using Debug = UnityEngine.Debug;
using Quaternion = UnityEngine.Quaternion;

namespace PLUME.Viewer.Analysis.Trajectory
{
    public class TrajectoryAnalysisModule : AnalysisModule<TrajectoryAnalysisModuleResult,
        TrajectoryAnalysisModuleParameters>
    {
        // The object the viewer's scenes suggested by default, that of the record they were set up for: other
        // records do not have it, the hint falling back to the main camera.
        private const string DefaultObjectId = "33b60d91957b471caf8b05fbcfd37d5d";
        // Marker labels shown by default, separated by commas.
        private const string DefaultMarkers = "";
        private const float DefaultTeleportationTolerance = 0.1f;
        private const bool DefaultTeleportationSegments = true;
        private const float DefaultDecimationTolerance = 0.01f;
        private const bool DefaultIncludeRotations = false;

        private ObjectPickerField _objectField;
        private MarkerPickerField _markersField;
        private Toggle _teleportationSegments;
        private FloatField _teleportationToleranceField;
        private FloatField _decimationToleranceField;
        private Toggle _includeRotations;

        public override string Title => "Trajectory";

        protected internal override string OptionsPath => "UI/Uxml/Analysis/Trajectory/trajectory_options";

        internal override int Order => 3;

        /// <summary>Generates a trajectory: run with <see cref="AnalysisModuleWithResults{T}.Generate"/>.</summary>
        public IEnumerator GenerateTrajectory(Record record, RecordAssetBundle recordAssetBundle,
            TrajectoryAnalysisModuleParameters parameters)
        {
            var inputsFailure = parameters.MissingInput(record);

            if (inputsFailure != null)
            {
                FailGeneration(inputsFailure);
                yield break;
            }

            var result = new TrajectoryAnalysisModuleResult(parameters);
            BeginResult(result);

            OpenReplay(record, recordAssetBundle);

            // Frames in the time range
            var frames = record.Frames.GetInTimeRange(parameters.StartTime, parameters.EndTime);
            var nFrames = frames.Count;

            var teleportationIndices = new List<int>();
            var markersIndices = new List<int>();
            var points = new List<TrajectorySegmentPoint>();
            var teleportationToleranceSq = parameters.TeleportationTolerance * parameters.TeleportationTolerance;

            // Each marker shown is at the first point at or after its time.
            var markers = parameters.VisibleMarkers == null
                ? new List<RawSample<Marker>>()
                : record.Markers.GetInTimeRange(parameters.StartTime, parameters.EndTime)
                    .Where(sample => parameters.VisibleMarkers.Contains(sample.Payload.Label)).ToList();
            var nextMarker = 0;

            var objectNeverFound = true;
            var unresolvedLookups = 0;

            yield return GenerationReplay.PlayThrough(frames.Select(frame => frame.Timestamp).ToList(), frameIdx =>
            {
                var replayId = GenerationReplay.Context.GetReplayInstanceId(parameters.ObjectIdentifier);

                // Object to generate the trajectory for is not present in the frame
                if (!replayId.HasValue)
                    return;

                objectNeverFound = false;

                // A Transform, or a GameObject for references made before, e.g. pasted.
                var t = GenerationReplay.Context.FindTransformOf(replayId.Value);

                // Identifiers of transforms, components and assets share the same map, so the id may not resolve to a
                // Transform.
                if (t == null)
                {
                    unresolvedLookups++;
                    return;
                }

                // TODO: if frame contains a teleportation sample, add a new segment, instead of using a threshold

                Quaternion? rotation = parameters.IncludeRotations ? t.rotation : null;
                var point = new TrajectorySegmentPoint(frames[frameIdx].Timestamp, t.position, rotation, null);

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
                result.NotifyValuesAdded();

                GenerationProgress = (float) frameIdx / nFrames;
            });

            GenerationProgress = 1;

            if (objectNeverFound)
            {
                FailGeneration($"The object isn't in the scene {Between(parameters.StartTime, parameters.EndTime)}. " +
                               "Choose another object or widen the time range.");
                yield break;
            }

            if (unresolvedLookups > 0)
                Debug.LogWarning($"[Trajectory] {unresolvedLookups} of {nFrames} frames were skipped because " +
                                 $"{parameters.ObjectIdentifier} resolved to something that is neither a Transform nor " +
                                 "a GameObject, e.g. another component or an asset.");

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
            result.NotifyValuesAdded();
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
            _markersField.value = string.Join("\n", DefaultMarkers.Split(',').Select(marker => marker.Trim()));
            _teleportationToleranceField.value = DefaultTeleportationTolerance;
            _teleportationSegments.value = DefaultTeleportationSegments;
            _decimationToleranceField.value = DefaultDecimationTolerance;
            _includeRotations.value = DefaultIncludeRotations;
        }

        protected internal override TrajectoryAnalysisModuleParameters ReadParameters(ulong startTime,
            ulong endTime) => new()
        {
            ObjectIdentifier = _objectField.References.FirstOrDefault(),
            VisibleMarkers = _markersField.Labels.ToArray(),
            IncludeRotations = _includeRotations.value,
            TeleportationSegments = _teleportationSegments.value,
            TeleportationTolerance = _teleportationToleranceField.value,
            DecimationTolerance = _decimationToleranceField.value,
            StartTime = startTime,
            EndTime = endTime
        };

        protected internal override IEnumerator GenerationOf(TrajectoryAnalysisModuleParameters parameters) =>
            GenerateTrajectory(player.Record, player.RecordAssetBundle, parameters);

        protected internal override ResultCard CardOf(TrajectoryAnalysisModuleResult result,
            Func<Guid, string> nameOf) => result.GenerationParameters.Describe(result.Segments.Count, nameOf);
    }
}