using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.UIElements;
using Debug = UnityEngine.Debug;

namespace PLUME.Viewer.Analysis.Position
{
    public class PositionHeatmapAnalysisModule : MeshHeatmapAnalysisModule<PositionHeatmapAnalysisResult,
        PositionHeatmapAnalysisModuleParameters>
    {
        // The objects the viewer's scenes suggested by default, those of the record they were set up for: other
        // records do not have them, the hints falling back to the main camera, or to nothing.
        private const string DefaultProjectionCasterId = "33b60d91957b471caf8b05fbcfd37d5d";
        private const string DefaultProjectionReceiversIds = "eff8c3343341490e902a0c4a24ea12c0";

        /**
         * Radius that will match the nSigmas.
         * For nSigmas=4 this means that approximately 99.99% of the projected values will land in the radius around the position.
         */
        public float radius = 0.5f;

        private ObjectPickerField _projectionCasterField;
        private Vector3Field _projectionCasterOffsetField;
        private ObjectPickerField _projectionReceiversField;
        private Toggle _includeReceiversChildrenToggle;

        public override string Title => ViewerDockPanels.PositionHeatmap;

        protected internal override string OptionsPath => "UI/Uxml/Analysis/Position/position_heatmap_options";

        internal override int Order => 0;

        protected override string LogTag => "[PositionHeatmap]";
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
            PositionHeatmapAnalysisModuleParameters parameters)
        {
            var inputsFailure = parameters.MissingInput(record) ??
                                CheckProjectionSupport(HeatmapSamplePoints.UniformOverSurfaces);

            if (inputsFailure != null)
            {
                FailGeneration(inputsFailure);
                yield break;
            }

            UnsampleableMeshes.Clear();
            SkippedSkinnedReceivers.Clear();

            var result = new PositionHeatmapAnalysisResult(parameters);
            BeginResult(result);

            OpenReplay(record, assets);

            var projectionKernel = PrepareProjectionShader(result, nSigmas);

            var stopwatch = Stopwatch.StartNew();

            var projectionCasterNeverFound = true;
            var receiversNeverResolved = new HashSet<Guid>(parameters.ReceiversIdentifiers);
            var unresolvedChildLookups = 0;

            yield return ReplayHeldFrames(record, parameters.StartTime, parameters.EndTime, (_, held) =>
            {
                var replayProjectionCasterId =
                    GenerationReplay.Context.GetReplayInstanceId(parameters.CasterIdentifier);
                var receivers = ResolveReceivers(parameters.ReceiversIdentifiers,
                    parameters.IncludeReceiversChildren, receiversNeverResolved, ref unresolvedChildLookups);

                if (replayProjectionCasterId.HasValue)
                {
                    projectionCasterNeverFound = false;

                    var projectionCaster = receivers.Length > 0
                        ? GenerationReplay.Context.FindTransformOf(replayProjectionCasterId.Value)
                        : null;

                    if (projectionCaster != null)
                    {
                        ProjectionCamera.transform.SetPositionAndRotation(
                            projectionCaster.position + parameters.CasterOffset, Quaternion.Euler(90, 0, 0));
                        Project(GenerationReplay.Context, receivers, result, projectionKernel, samplesPerSquareMeter,
                            held);
                    }
                }
            });

            GenerationProgress = 1;

            if (projectionCasterNeverFound)
            {
                FailGeneration($"The caster isn't in the scene {Between(parameters.StartTime, parameters.EndTime)}. " +
                               "Choose another object or widen the time range.");
                yield break;
            }

            WarnOfSkipped(result, parameters.ReceiversIdentifiers.Length, receiversNeverResolved,
                unresolvedChildLookups, "The caster may never be above them: check the caster and its offset.");

            Debug.Log($"[PositionHeatmap] Generated {result.MeshValues.Count} mesh heatmap(s) " +
                      $"in {stopwatch.ElapsedMilliseconds} ms.");
        }

        protected internal override void SetUpOptions(VisualElement options)
        {
            _projectionCasterField = options.Q<ObjectPickerField>("projection-caster");
            _projectionCasterOffsetField = options.Q<Vector3Field>("projection-caster-offset");
            _projectionReceiversField = options.Q<ObjectPickerField>("projection-receivers");
            _includeReceiversChildrenToggle = options.Q<Toggle>("include-receivers-children");

            _projectionCasterField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(DefaultProjectionCasterId),
                ObjectHints.Tagged("MainCamera"));
            _projectionReceiversField.Hint = ObjectHints.Guids(DefaultProjectionReceiversIds);
        }

        protected internal override PositionHeatmapAnalysisModuleParameters ReadParameters(ulong startTime,
            ulong endTime) => new()
        {
            CasterIdentifier = _projectionCasterField.References.FirstOrDefault(),
            CasterOffset = _projectionCasterOffsetField.value,
            ReceiversIdentifiers = _projectionReceiversField.References.ToArray(),
            StartTime = startTime,
            EndTime = endTime,
            IncludeReceiversChildren = _includeReceiversChildrenToggle.value
        };

        protected internal override string MissingInput(PositionHeatmapAnalysisModuleParameters parameters) =>
            base.MissingInput(parameters) ?? CheckProjectionSupport(HeatmapSamplePoints.UniformOverSurfaces);

        protected internal override IEnumerator GenerationOf(PositionHeatmapAnalysisModuleParameters parameters) =>
            GenerateHeatmap(player.Record, player.RecordAssetBundle, parameters);

        protected internal override ResultCard CardOf(PositionHeatmapAnalysisResult result,
            Func<Guid, string> nameOf) => result.Parameters.Describe(result.MaxValue, nameOf);
    }
}
