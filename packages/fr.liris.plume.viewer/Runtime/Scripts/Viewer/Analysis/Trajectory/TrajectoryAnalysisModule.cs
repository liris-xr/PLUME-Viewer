using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using PLUME.Sample;
using PLUME.Sample.Common;
using PLUME.Viewer.Player;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Quaternion = UnityEngine.Quaternion;

namespace PLUME.Viewer.Analysis.Trajectory
{
    public class TrajectoryAnalysisModule : AnalysisModuleWithResults<TrajectoryAnalysisModuleResult>
    {
        private PlayerContext _generationContext;

        // Its own: the modules keep state that the main replay must not share.
        private PlayerModule[] _playerModules;

        /// <summary>Generates a trajectory: run with <see cref="AnalysisModuleWithResults{T}.Generate"/>.</summary>
        public IEnumerator GenerateTrajectory(Record record, RecordAssetBundle recordAssetBundle,
            TrajectoryAnalysisModuleParameters parameters, Action<TrajectoryAnalysisModuleResult> finishCallback)
        {
            var inputsFailure = record == null ? "Open a record to generate."
                : parameters.EndTime < parameters.StartTime
                    ? "The time range ends before it starts. Move the end after the start."
                : parameters.ObjectIdentifier == Guid.Empty ? "Choose an object to generate."
                : null;

            if (inputsFailure != null)
            {
                FailGeneration(inputsFailure);
                yield break;
            }

            var result = new TrajectoryAnalysisModuleResult(parameters);
            BeginResult(result);

            _generationContext = PlayerContext.CreatePlayerContext(record, recordAssetBundle);
            _playerModules ??= player.CreatePlayerModules();

            var skippedFrames = record.FramesToReplayBefore(parameters.StartTime);
            yield return skippedFrames.WaitUntilDecoded();
            _generationContext.PlayFrames(_playerModules, skippedFrames);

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

            // The time sliced in this viewer frame, restarted after each yield, as the mesh heatmaps'.
            var slice = Stopwatch.StartNew();

            var objectNeverFound = true;
            var unresolvedLookups = 0;

            for(var frameIdx = 0; frameIdx < nFrames; ++frameIdx)
            {
                var frame = frames[frameIdx];

                if (slice.ElapsedMilliseconds > 33)
                {
                    yield return null;
                    slice.Restart();
                }

                while (!frame.IsDecoded())
                {
                    yield return null;
                    slice.Restart();
                }

                _generationContext.PlayFrame(_playerModules, frame);

                var replayId = _generationContext.GetReplayInstanceId(parameters.ObjectIdentifier);

                // Object to generate the trajectory for is not present in the frame
                if (!replayId.HasValue)
                    continue;

                objectNeverFound = false;

                // A Transform, or a GameObject for references made before, e.g. pasted.
                var t = _generationContext.FindTransformOf(replayId.Value);

                // Identifiers of transforms, components and assets share the same map, so the id may not resolve to a
                // Transform.
                if (t == null)
                {
                    unresolvedLookups++;
                    continue;
                }

                // TODO: if frame contains a teleportation sample, add a new segment, instead of using a threshold

                Quaternion? rotation = parameters.IncludeRotations ? t.rotation : null;
                var point = new TrajectorySegmentPoint(frame.Timestamp, t.position, rotation, null);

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
            }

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
            finishCallback(result);
        }

        protected override void OnGenerationEnded(bool completed)
        {
            if (_generationContext == null)
                return;

            PlayerContext.Destroy(_generationContext, _playerModules);
            _generationContext = null;
        }
    }
}