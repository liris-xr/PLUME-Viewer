using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Debug = UnityEngine.Debug;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    /// <summary>
    /// The heatmap of where the eye gaze lands. Each frame, the sample points of the receivers seen in a square frustum
    /// around the gaze, twice the foveal angle wide, get φ(min(r, 1)·nSigmas): the standard normal density at r, their
    /// distance to the gaze on the frustum's image as a fraction of its half width.
    /// </summary>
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
        protected override string LegendName => "Gaze duration";

        protected override string ExportFolder => "EyeGazeHeatmaps";

        protected override string SamplingAdvice => "Lower the density (samples/m²) or use smaller receiver meshes.";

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

        /// <summary>Generates a heatmap: run with <see cref="AnalysisModuleWithResults{T}.Generate"/>.</summary>
        public IEnumerator GenerateHeatmap(Record record, RecordAssetBundle assets,
            EyeGazeAnalysisModuleParameters parameters, Action<EyeGazeAnalysisResult> finishCallback)
        {
            var inputsFailure = CheckProjectionInputs(record, parameters.StartTime, parameters.EndTime,
                parameters.ReceiversIdentifiers, parameters.SamplePoints);

            if (inputsFailure == null && parameters.XrCameraIdentifier == Guid.Empty)
                inputsFailure = "Choose the XR camera to generate.";

            // From the whole record: a value holds until the next sample, which can be before the time range.
            var eyeGazePositionSamples = EyeGazeSamples.Of(record?.InputActions,
                parameters.GazePositionAction, InputAction.ValueOneofCase.Vector3);
            var eyeGazeRotationSamples = EyeGazeSamples.Of(record?.InputActions,
                parameters.GazeRotationAction, InputAction.ValueOneofCase.Quaternion);

            inputsFailure ??= EyeGazeDiagnostics.DescribeMissingSamples(record.InputActions, eyeGazePositionSamples,
                parameters.GazePositionAction, eyeGazeRotationSamples, parameters.GazeRotationAction);

            if (inputsFailure != null)
            {
                FailGeneration(inputsFailure);
                yield break;
            }

            UnsampleableMeshes.Clear();
            SkippedSkinnedReceivers.Clear();

            var result = new EyeGazeAnalysisResult(parameters);
            PendingResult = result;

            GenerationContext = PlayerContext.CreatePlayerContext(record, assets);
            GenerationPlayerModules ??= player.CreatePlayerModules();

            SetVisibleResult(result);

            ProjectionCamera.projectionMatrix = Matrix4x4.Perspective(
                parameters.FovealVisionOpticalAxisAngle * 2, 1.0f,
                ProjectionCamera.nearClipPlane, ProjectionCamera.farClipPlane);

            var projectionKernel = PrepareProjectionShader(result, parameters.NSigmas);

            var stopwatch = Stopwatch.StartNew();

            var inputActionSamples = record.InputActions.GetInTimeRange(parameters.StartTime, parameters.EndTime);

            Debug.Log($"[EyeGaze] {inputActionSamples.Count()} input action samples in " +
                      $"[{parameters.StartTime}, {parameters.EndTime}]; in the record, " +
                      $"{eyeGazePositionSamples.Count()} are of position action '{parameters.GazePositionAction}', " +
                      $"{eyeGazeRotationSamples.Count()} are of rotation action '{parameters.GazeRotationAction}'");

            var placer = new EyeGazePlacer(record, parameters.XrCameraIdentifier, parameters.ChosenFrame,
                parameters.UseHeadPose);
            var cameraNeverFound = true;
            var receiversNeverResolved = new HashSet<Guid>(parameters.ReceiversIdentifiers);
            var unresolvedChildLookups = 0;

            yield return ReplayHeldFrames(record, parameters.StartTime, parameters.EndTime, (time, held) =>
            {
                // Judged and counted for the time held, as the gaze frame field counts it, whether or not it is
                // projected.
                var eyeGazePosition = EyeGazeSamples.At(eyeGazePositionSamples, time);
                var eyeGazeRotation = EyeGazeSamples.At(eyeGazeRotationSamples, time);
                var gazeAdmitted = placer.Admits(eyeGazePosition, eyeGazeRotation, time, held);

                var replayCameraId = GenerationContext.GetReplayInstanceId(parameters.XrCameraIdentifier);
                var receivers = ResolveReceivers(parameters.ReceiversIdentifiers,
                    parameters.IncludeReceiversChildren, receiversNeverResolved, ref unresolvedChildLookups);

                if (replayCameraId.HasValue)
                {
                    cameraNeverFound = false;

                    var xrCamera = receivers.Length > 0
                        ? GenerationContext.FindGameObjectByInstanceId(replayCameraId.Value)
                        : null;

                    // No gaze to project before the first sample, while tracking is lost, or when left out.
                    if (xrCamera != null && gazeAdmitted)
                    {
                        var gaze = placer.Place(eyeGazePosition, eyeGazeRotation, xrCamera.transform);
                        projectionCameraTransform.SetPositionAndRotation(gaze.position, gaze.rotation);
                        Project(GenerationContext, receivers, result, projectionKernel, parameters.SamplesPerSquareMeter,
                            held);
                    }
                }
            });

            GenerationProgress = 1;

            if (cameraNeverFound)
            {
                FailGeneration($"The XR camera isn't in the scene {Between(parameters.StartTime, parameters.EndTime)}" +
                               ". Choose another camera or widen the time range.");
                yield break;
            }

            if (placer.Tally.WithGaze > 0 && placer.Tally.Used == 0)
            {
                FailGeneration($"No usable gaze {Between(parameters.StartTime, parameters.EndTime)}. Most of it is " +
                               $"excluded because {placer.Tally.MainReason}.\n" +
                               string.Join("\n",placer.Tally.DescribeExclusionsByLine()));
                yield break;
            }

            result.GazeFrame = placer.Report;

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
                                 "and got no heatmap" + (result.MeshValues.Count == 0
                                     ? ", so the heatmap is empty."
                                     : ". See the earlier warnings for which ones."));

            if (!(result.MaxValue > 0))
                WarnGeneration("Nothing was projected onto the receivers: check the receivers.");

            Debug.Log($"[EyeGaze] Generated {result.MeshValues.Count} mesh heatmap(s) in " +
                      $"{stopwatch.ElapsedMilliseconds} ms.");

            PendingResult = null;
            finishCallback(result);
        }
    }
}
