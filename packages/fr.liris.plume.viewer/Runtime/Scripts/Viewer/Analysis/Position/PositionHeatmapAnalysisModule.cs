using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using PLUME.Sample;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Debug = UnityEngine.Debug;

namespace PLUME.Viewer.Analysis.Position
{
    public class PositionHeatmapAnalysisModule : MeshHeatmapAnalysisModule<PositionHeatmapAnalysisResult>
    {
        /**
         * Radius that will match the nSigmas.
         * For nSigmas=4 this means that approximately 99.99% of the projected values will land in the radius around the position.
         */
        public float radius = 0.5f;

        protected override string LogTag => "[PositionHeatmap]";

        protected override string ExportFolder => "PositionHeatmaps";

        protected override void Awake()
        {
            SetupProjectionCamera(segmentedObjectDepthTextureResolution, radius * 2, 0.3f, 1000.0f);
            base.Awake();
        }

        private void SetupProjectionCamera(int res, float size, float nearClipPlane, float farClipPlane)
        {
            var segmentedObjectDepthTexture = new RenderTexture(res, res, 24, GraphicsFormat.R32G32B32A32_SFloat, 1);
            segmentedObjectDepthTexture.anisoLevel = 0;
            segmentedObjectDepthTexture.useMipMap = false;
            segmentedObjectDepthTexture.Create();

            var half = size / 2;
            var orthographicMatrix = Matrix4x4.Ortho(-half, half, -half, half, nearClipPlane, farClipPlane);
            ProjectionCamera = gameObject.AddComponent<Camera>();
            ProjectionCamera.enabled = false;
            ProjectionCamera.orthographic = true;
            ProjectionCamera.orthographicSize = size;
            ProjectionCamera.nearClipPlane = nearClipPlane;
            ProjectionCamera.farClipPlane = farClipPlane;
            ProjectionCamera.aspect = 1;
            ProjectionCamera.projectionMatrix = orthographicMatrix;
            ProjectionCamera.targetTexture = segmentedObjectDepthTexture;
        }

        /// <summary>Generates a heatmap: run with <see cref="AnalysisModuleWithResults{T}.Generate"/>.</summary>
        public IEnumerator GenerateHeatmap(Record record, RecordAssetBundle assets,
            PositionHeatmapAnalysisModuleParameters parameters,
            Action<PositionHeatmapAnalysisResult> finishCallback)
        {
            const string kernelName = "project_std_normal_distribution";
            var inputsFailure = CheckProjectionInputs(record, parameters.StartTime, parameters.EndTime,
                parameters.ReceiversIdentifiers, projectionShader, kernelName);

            if (inputsFailure == null && parameters.CasterIdentifier == Guid.Empty)
                inputsFailure = "No projection caster selected.";

            if (inputsFailure != null)
            {
                FailGeneration(inputsFailure);
                yield break;
            }

            // key: mesh record id, value: sampled mesh containing values
            var meshSamplerResults = new Dictionary<int, MeshSamplerResult>();
            UnsampleableMeshes.Clear();
            SkippedSkinnedReceivers.Clear();

            var samplesMinValueBuffer = new ComputeBuffer(1, Marshal.SizeOf(typeof(uint)));
            var samplesMaxValueBuffer = new ComputeBuffer(1, Marshal.SizeOf(typeof(uint)));
            var result = new PositionHeatmapAnalysisResult(parameters, samplesMinValueBuffer, samplesMaxValueBuffer,
                meshSamplerResults);
            PendingResult = result;

            samplesMinValueBuffer.SetData(new[] { uint.MaxValue });
            samplesMaxValueBuffer.SetData(new[] { uint.MinValue });

            var projectionKernel = projectionShader.FindKernel(kernelName);

            GenerationContext = PlayerContext.CreatePlayerContext(record, assets);
            GenerationPlayerModules ??= player.CreatePlayerModules();

            SetVisibleResult(result);

            PrepareProjectionShader(samplesMinValueBuffer, samplesMaxValueBuffer, projectionKernel, nSigmas);

            var skippedFrames = record.FramesToReplayBefore(parameters.StartTime);
            yield return skippedFrames.WaitUntilDecoded();
            GenerationContext.PlayFrames(GenerationPlayerModules, skippedFrames);

            var stopwatch = Stopwatch.StartNew();
            var lastYieldTime = stopwatch.ElapsedMilliseconds;

            var frames = record.Frames.GetInTimeRange(parameters.StartTime, parameters.EndTime);
            var nFrames = frames.Count;

            var projectionCasterNeverFound = true;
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

                GenerationContext.PlayFrame(GenerationPlayerModules, frame);

                var replayProjectionCasterId = GenerationContext.GetReplayInstanceId(parameters.CasterIdentifier);
                var receivers = ResolveReceivers(parameters.ReceiversIdentifiers,
                    parameters.IncludeReceiversChildren, receiversNeverResolved, ref unresolvedChildLookups);

                if (replayProjectionCasterId.HasValue)
                {
                    projectionCasterNeverFound = false;

                    var projectionCaster = receivers.Length > 0
                        ? GenerationContext.FindTransformOf(replayProjectionCasterId.Value)
                        : null;

                    if (projectionCaster != null)
                    {
                        ProjectionCamera.transform.SetPositionAndRotation(
                            projectionCaster.position + parameters.CasterOffset, Quaternion.Euler(90, 0, 0));
                        Project(GenerationContext, receivers, meshSamplerResults, projectionKernel,
                            samplesPerSquareMeter);
                    }

                    GenerationProgress = (float)frameIdx / nFrames;
                }
            }

            GenerationProgress = 1;

            if (projectionCasterNeverFound)
            {
                FailGeneration("The projection caster never appears in this time range.");
                yield break;
            }

            if (receiversNeverResolved.Count > 0)
                Debug.LogWarning($"[PositionHeatmap] {receiversNeverResolved.Count} of " +
                                 $"{parameters.ReceiversIdentifiers.Length} projection receivers never appeared in " +
                                 $"[{parameters.StartTime}, {parameters.EndTime}] and received nothing: " +
                                 string.Join(", ", receiversNeverResolved));

            if (unresolvedChildLookups > 0)
                Debug.LogWarning($"[PositionHeatmap] {unresolvedChildLookups} receiver lookup(s) resolved to " +
                                 "something that is not a GameObject, so their children were skipped. The receiver " +
                                 "identifiers are probably transform, component or asset identifiers rather than " +
                                 "GameObject ones.");

            if (UnsampleableMeshes.Count > 0)
                Debug.LogWarning($"[PositionHeatmap] {UnsampleableMeshes.Count} receiver mesh(es) could not be " +
                                 "sampled and got no heatmap" + (meshSamplerResults.Count == 0
                                     ? ", so the heatmap is empty."
                                     : ". See the earlier warnings for which ones."));

            Debug.Log($"[PositionHeatmap] Generated {meshSamplerResults.Count} mesh heatmap(s) over {nFrames} frames " +
                      $"in {stopwatch.ElapsedMilliseconds} ms.");

            PendingResult = null;
            finishCallback(result);
        }
    }
}
