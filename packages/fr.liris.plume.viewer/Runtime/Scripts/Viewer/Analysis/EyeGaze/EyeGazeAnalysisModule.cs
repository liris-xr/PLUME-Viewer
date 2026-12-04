using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Debug = UnityEngine.Debug;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    public class EyeGazeAnalysisModule : MeshHeatmapAnalysisModule<EyeGazeAnalysisResult>
    {
        /**
         * Angle in degrees between the optical axis of the eye and the fovea boundary (5° in total when considering both sides).
         * The fovea is a small region in the retina where visual acuity is the highest. 2.5° is made to correspond to
         * nSigmas standard deviations of the projected normal distribution.
         */
        public float fovealVisionOpticalAxisAngle = 2.5f;

        public Transform projectionCameraTransform;

        protected override string LogTag => "[EyeGaze]";

        protected override string ExportFolder => "EyeGazeHeatmaps";

        protected override string SamplingAdvice => "Lower the samples per m² or use a smaller receiver mesh.";

        protected override void Awake()
        {
            SetupProjectionCamera(segmentedObjectDepthTextureResolution, fovealVisionOpticalAxisAngle * 2, 0.3f,
                1000.0f);
            base.Awake();
        }

        private void SetupProjectionCamera(int res, float fieldOfView, float nearClipPlane, float farClipPlane)
        {
            var segmentedObjectDepthTexture = new RenderTexture(res, res, 24, GraphicsFormat.R32G32B32A32_SFloat, 1);
            segmentedObjectDepthTexture.anisoLevel = 0;
            segmentedObjectDepthTexture.useMipMap = false;
            segmentedObjectDepthTexture.Create();

            var eyeGazeMatrix = Matrix4x4.Perspective(fieldOfView, 1.0f, nearClipPlane, farClipPlane);
            ProjectionCamera = projectionCameraTransform.gameObject.AddComponent<Camera>();
            ProjectionCamera.enabled = false;
            ProjectionCamera.orthographic = false;
            ProjectionCamera.nearClipPlane = nearClipPlane;
            ProjectionCamera.farClipPlane = farClipPlane;
            ProjectionCamera.aspect = 1;
            ProjectionCamera.projectionMatrix = eyeGazeMatrix;
            ProjectionCamera.targetTexture = segmentedObjectDepthTexture;
        }

        // TODO: refactoring needed
        public IEnumerator GenerateHeatmap(Record record, RecordAssetBundle assets,
            EyeGazeAnalysisModuleParameters parameters, Action<EyeGazeAnalysisResult> finishCallback)
        {
            if (parameters.EndTime < parameters.StartTime)
            {
                throw new Exception(
                    $"{nameof(parameters.StartTime)} should be less or equal to {nameof(parameters.EndTime)}.");
            }

            if (player.GetModuleGenerating() != null)
            {
                Debug.LogWarning($"Cannot start generating {GetType().Name}: {player.GetModuleGenerating().GetType().Name} " +
                                 "is already generating. Wait for it to finish or cancel it first.");
                yield break;
            }

            GenerationProgress = 0;
            IsGenerating = true;
            player.SetModuleGenerating(this);

            ComputeBuffer samplesMinValueBuffer = null;
            ComputeBuffer samplesMaxValueBuffer = null;
            int projectionKernel;

            try
            {
                samplesMinValueBuffer = new ComputeBuffer(1, Marshal.SizeOf(typeof(uint)));
                samplesMaxValueBuffer = new ComputeBuffer(1, Marshal.SizeOf(typeof(uint)));
                samplesMinValueBuffer.SetData(new[] { uint.MaxValue });
                samplesMaxValueBuffer.SetData(new[] { uint.MinValue });

                projectionKernel = projectionShader.FindKernel("project_std_normal_distribution");

                GenerationContext = PlayerContext.CreatePlayerContext(record, assets);
                GenerationPlayerModules ??= player.CreatePlayerModules();
            }
            catch (Exception e)
            {
                Debug.LogError("[EyeGaze] Setup failed, generation aborted. Could not allocate the value buffers, find " +
                               $"the 'project_std_normal_distribution' kernel in '{projectionShader?.name}', or " +
                               $"create the playback context.\n{e}");
                CancelGenerate();
                samplesMinValueBuffer?.Release();
                samplesMaxValueBuffer?.Release();
                yield break;
            }

            // key: mesh record id, value: sampled mesh containing values
            var meshSamplerResults = new Dictionary<int, MeshSamplerResult>();
            UnsampleableMeshes.Clear();
            SkippedSkinnedReceivers.Clear();

            var result = new EyeGazeAnalysisResult(parameters, samplesMinValueBuffer, samplesMaxValueBuffer,
                meshSamplerResults);

            SetVisibleResult(result);

            ProjectionCamera.projectionMatrix = Matrix4x4.Perspective(
                parameters.FovealVisionOpticalAxisAngle * 2, 1.0f,
                ProjectionCamera.nearClipPlane, ProjectionCamera.farClipPlane);

            PrepareProjectionShader(samplesMinValueBuffer, samplesMaxValueBuffer, projectionKernel, parameters.NSigmas);

            Exception failure = null;

            var skippedFrames = record.FramesToReplayBefore(parameters.StartTime);
            yield return skippedFrames.WaitUntilDecoded();

            try
            {
                GenerationContext.PlayFrames(GenerationPlayerModules, skippedFrames);
            }
            catch (Exception e)
            {
                failure = e;
            }

            if (failure != null)
            {
                AbortGeneration(result, failure, "replaying the frames before the start time");
                yield break;
            }

            var stopwatch = Stopwatch.StartNew();
            var lastYieldTime = stopwatch.ElapsedMilliseconds;

            var frames = record.Frames.GetInTimeRange(parameters.StartTime, parameters.EndTime);

            var nFrames = frames.Count;

            var inputActionSamples = record.InputActions.GetInTimeRange(parameters.StartTime, parameters.EndTime);
            // From the whole record: a value holds until the next sample, which can be before the time range.
            // Filtered on the value type too: a path pointing at an action of another type leaves the field read below unset.
            var eyeGazePositionSamples =
                record.InputActions.Where(s => s.Payload.BindingPaths.Contains(parameters.GazePositionBindingPath) &&
                                               s.Payload.ValueCase == InputAction.ValueOneofCase.Vector3);
            var eyeGazeRotationSamples =
                record.InputActions.Where(s => s.Payload.BindingPaths.Contains(parameters.GazeRotationBindingPath) &&
                                               s.Payload.ValueCase == InputAction.ValueOneofCase.Quaternion);

            Debug.Log($"[EyeGaze] {inputActionSamples.Count()} input action samples in " +
                      $"[{parameters.StartTime}, {parameters.EndTime}]; in the record, " +
                      $"{eyeGazePositionSamples.Count()} match position binding '{parameters.GazePositionBindingPath}', " +
                      $"{eyeGazeRotationSamples.Count()} match rotation binding '{parameters.GazeRotationBindingPath}'");

            if (!eyeGazePositionSamples.Any())
                Debug.LogWarning("[EyeGaze] No gaze position samples. " +
                                 EyeGazeDiagnostics.DescribeBindingMismatch(inputActionSamples,
                                     parameters.GazePositionBindingPath, InputAction.ValueOneofCase.Vector3));

            if (!eyeGazeRotationSamples.Any())
                Debug.LogWarning("[EyeGaze] No gaze rotation samples. " +
                                 EyeGazeDiagnostics.DescribeBindingMismatch(inputActionSamples,
                                     parameters.GazeRotationBindingPath, InputAction.ValueOneofCase.Quaternion));

            var cameraNeverFound = true;
            var receiversNeverResolved = new HashSet<Guid>(parameters.ReceiversIdentifiers);
            var unresolvedChildLookups = 0;

            for (var frameIdx = 0; frameIdx < nFrames; ++frameIdx)
            {
                var frame = frames[frameIdx];

                var time = stopwatch.ElapsedMilliseconds;

                // Yield every 33ms (~30fps) to avoid freezing the game
                if (time - lastYieldTime > 33)
                {
                    lastYieldTime = time;
                    yield return null;
                }

                while (!frame.IsDecoded())
                    yield return null;

                try
                {
                    GenerationContext.PlayFrame(GenerationPlayerModules, frame);

                    var replayCameraId = GenerationContext.GetReplayInstanceId(parameters.XrCameraIdentifier);
                    var receivers = ResolveReceivers(parameters.ReceiversIdentifiers,
                        parameters.IncludeReceiversChildren, receiversNeverResolved, ref unresolvedChildLookups);

                    if (replayCameraId.HasValue)
                    {
                        cameraNeverFound = false;

                        var xrCamera = receivers.Length > 0
                            ? GenerationContext.FindGameObjectByInstanceId(replayCameraId.Value)
                            : null;

                        if (xrCamera != null)
                        {
                            var eyeGazePosition = EyeGazeSamples.At(eyeGazePositionSamples, frame.Timestamp)
                                ?.Vector3.ToEngineType();
                            var eyeGazeRotation = EyeGazeSamples.At(eyeGazeRotationSamples, frame.Timestamp)
                                ?.Quaternion.ToEngineType();

                            PlaceProjectionCamera(xrCamera, parameters.CoordinateSystem, eyeGazePosition,
                                eyeGazeRotation);
                            Project(GenerationContext, receivers, meshSamplerResults, projectionKernel,
                                parameters.SamplesPerSquareMeter);
                        }

                        GenerationProgress = (float)frameIdx / nFrames;
                    }
                }
                catch (Exception e)
                {
                    failure = e;
                }

                if (failure != null)
                {
                    AbortGeneration(result, failure, $"replaying the frame at {frame.Timestamp} ns");
                    yield break;
                }
            }

            GenerationProgress = 1;

            CancelGenerate();

            if (cameraNeverFound)
                Debug.LogWarning($"[EyeGaze] The XR camera {parameters.XrCameraIdentifier} never appeared in " +
                                 $"[{parameters.StartTime}, {parameters.EndTime}] over {nFrames} frames, so nothing " +
                                 "was projected. Check the XR camera identifier and the time range.");

            if (receiversNeverResolved.Count > 0)
                Debug.LogWarning($"[EyeGaze] {receiversNeverResolved.Count} of " +
                                 $"{parameters.ReceiversIdentifiers.Length} projection receivers never appeared in " +
                                 $"[{parameters.StartTime}, {parameters.EndTime}] and received no gaze: " +
                                 string.Join(", ", receiversNeverResolved));

            if (unresolvedChildLookups > 0)
                Debug.LogWarning($"[EyeGaze] {unresolvedChildLookups} receiver lookup(s) resolved to something that " +
                                 "is not a GameObject, so their children were skipped. The receiver identifiers are " +
                                 "probably transform, component or asset identifiers rather than GameObject ones.");

            if (UnsampleableMeshes.Count > 0)
                Debug.LogWarning($"[EyeGaze] {UnsampleableMeshes.Count} receiver mesh(es) could not be sampled " +
                                 "and got no heatmap" + (meshSamplerResults.Count == 0
                                     ? ", so the heatmap is empty."
                                     : ". See the earlier warnings for which ones."));

            Debug.Log($"[EyeGaze] Generated {meshSamplerResults.Count} sampled mesh(es) over {nFrames} frames in " +
                      $"{stopwatch.ElapsedMilliseconds} ms.");

            finishCallback(result);
        }

        // At the eye, looking along the gaze.
        private void PlaceProjectionCamera(
            GameObject xrCamera,
            EyeGazeCoordinateSystem coordinateSystem,
            Vector3? eyeGazePosition,
            Quaternion? eyeGazeRotation)
        {
            switch (coordinateSystem)
            {
                case EyeGazeCoordinateSystem.TrackingSpace:
                {
                    var offsetTransform = projectionCameraTransform.parent;

                    var xrCameraOffset = xrCamera.transform.parent;

                    if (xrCameraOffset != null)
                    {
                        offsetTransform.position = xrCameraOffset.position;
                        offsetTransform.rotation = xrCameraOffset.rotation;

                        if (eyeGazeRotation != null && eyeGazePosition != null)
                        {
                            var p = eyeGazePosition.Value;
                            var q = eyeGazeRotation.Value;
                            var rotation = new Quaternion(q.x, q.y, q.z, q.w);
                            offsetTransform.position = xrCameraOffset.position;
                            offsetTransform.rotation = xrCameraOffset.rotation;
                            projectionCameraTransform.localPosition = p;
                            projectionCameraTransform.localRotation = rotation;
                        }
                    }

                    break;
                }
                case EyeGazeCoordinateSystem.World:
                {
                    var offsetTransform = projectionCameraTransform.parent;

                    var xrCameraOffset = xrCamera.transform.parent;

                    if (xrCameraOffset != null)
                    {
                        offsetTransform.position = xrCameraOffset.position;
                        offsetTransform.rotation = xrCameraOffset.rotation;

                        if (eyeGazeRotation != null && eyeGazePosition != null)
                        {
                            var p = eyeGazePosition.Value;
                            var q = eyeGazeRotation.Value;
                            var rotation = new Quaternion(q.x, q.y, q.z, q.w);
                            offsetTransform.position = xrCameraOffset.position;
                            offsetTransform.rotation = xrCameraOffset.rotation;
                            projectionCameraTransform.localPosition = p;
                            projectionCameraTransform.localRotation = rotation;
                        }
                    }

                    break;
                }
                case EyeGazeCoordinateSystem.Camera:
                {
                    var offsetTransform = projectionCameraTransform.parent;

                    offsetTransform.position = xrCamera.transform.position;
                    offsetTransform.rotation = xrCamera.transform.rotation;
                    projectionCameraTransform.localPosition = Vector3.zero;
                    projectionCameraTransform.localRotation = Quaternion.identity;

                    if (eyeGazeRotation != null && eyeGazePosition != null)
                    {
                        var p = eyeGazePosition.Value;
                        var q = eyeGazeRotation.Value;
                        var rotation = new Quaternion(q.x, -q.y, -q.z, -q.w);
                        // Invert Z orientation, this could probably be done by modifying the quaternion and its conjugate directly
                        var dir = Quaternion.LookRotation(rotation * -Vector3.forward);
                        projectionCameraTransform.localPosition = p;
                        projectionCameraTransform.localRotation = dir;
                    }

                    break;
                }
                default:
                    throw new ArgumentOutOfRangeException(nameof(coordinateSystem), coordinateSystem, null);
            }
        }
    }
}
