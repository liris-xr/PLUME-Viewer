using System;
using System.Collections;
using System.Linq;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.Position
{
    /// <summary>
    /// The heatmap of where an object stays: projected from above it, looking down over a square of twice
    /// <see cref="radius"/> (see <see cref="HeatmapProjection"/>).
    /// </summary>
    public class PositionHeatmapAnalysisModule : AnalysisModule<PositionHeatmapAnalysisResult,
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
        private FloatField _nSigmasField;
        private FloatField _samplesPerSquareMeterField;

        private HeatmapProjection _projection;

        public override string Title => "Position Heatmap";

        protected override string OptionsPath => "position_heatmap_options";

        protected override int Order => 0;

        // Made on first use: edit mode, e.g. in tests, calls no Awake.
        private HeatmapProjection Projection => _projection ??= new HeatmapProjection(gameObject);

        protected override PositionHeatmapAnalysisResult NewResult(
            PositionHeatmapAnalysisModuleParameters parameters) => new(parameters);

        protected override IEnumerator Fill(PositionHeatmapAnalysisResult result,
            PositionHeatmapAnalysisModuleParameters parameters)
        {
            Projection.Begin(result, Queries, parameters.ReceiversIdentifiers, parameters.IncludeReceiversChildren,
                Matrix4x4.Ortho(-radius, radius, -radius, radius, 0.3f, 1000));
            // From above the caster, looking down, for the seconds each frame is held.
            yield return Queries.HeldFrames(frame => Projection.Add(frame,
                frame.PoseOf(parameters.CasterIdentifier) is { } caster
                    ? new Pose(caster.Position + parameters.CasterOffset, Quaternion.Euler(90, 0, 0))
                    : null,
                frame.Held / 1e9f));
            Projection.End();

            if (Queries.Missing("caster", parameters.CasterIdentifier) is { } missing)
                FailGeneration(missing);
        }

        protected override void SetUpOptions(VisualElement options)
        {
            _projectionCasterField = options.Q<ObjectPickerField>("projection-caster");
            _projectionCasterOffsetField = options.Q<Vector3Field>("projection-caster-offset");
            _projectionReceiversField = options.Q<ObjectPickerField>("projection-receivers");
            _includeReceiversChildrenToggle = options.Q<Toggle>("include-receivers-children");
            _nSigmasField = options.Q<FloatField>("n-sigmas");
            _samplesPerSquareMeterField = options.Q<FloatField>("samples-per-sqm");

            _projectionCasterField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(DefaultProjectionCasterId),
                ObjectHints.Tagged("MainCamera"));
            _projectionReceiversField.Hint = ObjectHints.Guids(DefaultProjectionReceiversIds);
        }

        protected override PositionHeatmapAnalysisModuleParameters ReadParameters() => new()
        {
            CasterIdentifier = _projectionCasterField.References.FirstOrDefault(),
            CasterOffset = _projectionCasterOffsetField.value,
            ReceiversIdentifiers = _projectionReceiversField.References.ToArray(),
            IncludeReceiversChildren = _includeReceiversChildrenToggle.value,
            NSigmas = _nSigmasField.value,
            SamplesPerSquareMeter = _samplesPerSquareMeterField.value
        };

        protected override string MissingInput(PositionHeatmapAnalysisModuleParameters parameters) =>
            base.MissingInput(parameters) ?? Projection.CheckSupport(HeatmapSamplePoints.UniformOverSurfaces);

        protected override string EmptyWarning(PositionHeatmapAnalysisModuleParameters parameters) =>
            "No heat on any receiver. The caster may never be above them: check the caster and its offset.";

        protected override ResultCard CardOf(PositionHeatmapAnalysisResult result,
            Func<Guid, string> nameOf) => result.Parameters.Describe(result.MaxValue, nameOf);

        protected override void OnDestroy()
        {
            base.OnDestroy();
            _projection?.Dispose();
        }
    }
}
