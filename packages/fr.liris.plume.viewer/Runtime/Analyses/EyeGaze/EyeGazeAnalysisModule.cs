using System;
using System.Collections;
using System.Linq;
using PLUME.Sample;
using PLUME.Viewer.Gaze;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    /// <summary>
    /// The heatmap of where the eye gaze lands, at a granularity (see <see cref="EyeGazeGranularity"/>). Per vertex or
    /// per surface, each frame, the sample points of the receivers seen in a square frustum around the gaze, twice the
    /// foveal angle wide, get φ(min(r, 1)·nSigmas): the standard normal density at r, their distance to the gaze on the
    /// frustum's image as a fraction of its half width (see <see cref="HeatmapProjection"/>), in an
    /// <see cref="EyeGazeAnalysisResult"/>. Per object, the object the centre of the gaze hits gets the time the frame
    /// is held (see <see cref="GazeHits"/>), in an <see cref="EyeGazeObjectsResult"/>.
    /// </summary>
    public class EyeGazeAnalysisModule : AnalysisModule<AnalysisModuleResult, EyeGazeAnalysisModuleParameters>
    {
        // The objects the viewer suggested by default, those of the record it was set up for: other records do not
        // have them, the hints falling back to the main camera, or to nothing.
        private const string DefaultXrCameraId = "33b60d91957b471caf8b05fbcfd37d5d";
        private const string DefaultProjectionReceiversIds =
            "eff8c3343341490e902a0c4a24ea12c0,b507c89f32e34f53a8467bda16b67400,c9515f9fa25549bcbe001fd97a3627b7," +
            "9cba7a46d6b145d79c53dc9a802c0e3f,0b85fe0febdd4abe9f5600ad30902015,222c32f08ecb4bd2a350caf86392a9af," +
            "724845965db1492a8546b3ee69f9acce,3d0ffc7f53c94a25bd32f90c295d9022,e802dd7ca0fb412eb28a4509cebf8bf4," +
            "6ae3ea8c98a14585b5070799a7a57da3,d431ae4868ee41aaa29a6addff6a7a77,4b1765337c844d619a4e23d0a5cacf62," +
            "2425bf36288a4265879cda31cad50e1d,ac6c22c54c624599b2ef9a527d79c0b9,7a5e7664a16f4914819e946b97404d7b," +
            "6b5cb1fb4c414623a751015d281fb0d4,a424c73c158b40a0a559fa30656bf047,d1c19d282f47433ca0edcd56b7062616," +
            "eb852e276a8f4de5844efb64c8eed496,fa7fab7c9195438083b63222bc19195d,207e8dcd1e754079b269c4451dd8d854," +
            "9721437ede2d4716b78110475638f34e,0982134598f84dc09929cf81170a76d8,40298d078b87450085ad6a589b04e005";

        /**
         * Angle in degrees between the optical axis of the eye and the fovea boundary (5° in total when considering both sides).
         * The fovea is a small region in the retina where visual acuity is the highest. 2.5° is made to correspond to
         * nSigmas standard deviations of the projected normal distribution.
         */
        private const float DefaultFovealVisionOpticalAxisAngle = 2.5f;
        private const float DefaultNSigmas = 4f;
        private const float DefaultSamplesPerSquareMeter = 1000f;

        private ObjectPickerField _xrCameraField;
        private InputActionField _gazePositionActionField;
        private InputActionField _gazeRotationActionField;
        private EyeGazeFrameField _gazeFrameField;
        private ObjectPickerField _projectionReceiversField;
        private Toggle _includeReceiversChildrenToggle;
        private FloatField _fovealAngleField;
        private FloatField _nSigmasField;
        private EnumField _granularityField;
        private FloatField _samplesPerSquareMeterField;

        // What only the vertex and surface granularities read.
        private VisualElement _receiversSection;
        private VisualElement _projectionSettings;

        private Record _sourceRecord;

        private HeatmapProjection _projection;
        private GazeHits _hits;

        public override string Title => "Eye Gaze Heatmap";

        protected override string OptionsPath => "eye_gaze_heatmap_options";

        protected override int Order => 1;

        // Made on first use: edit mode, e.g. in tests, calls no Awake.
        private HeatmapProjection Projection => _projection ??= new HeatmapProjection(gameObject);
        private GazeHits Hits => _hits ??= new GazeHits();

        protected override AnalysisModuleResult NewResult(EyeGazeAnalysisModuleParameters parameters) =>
            parameters.Granularity == EyeGazeGranularity.Object
                ? new EyeGazeObjectsResult(parameters)
                : new EyeGazeAnalysisResult(parameters);

        protected override IEnumerator Fill(AnalysisModuleResult result, EyeGazeAnalysisModuleParameters parameters)
        {
            var gaze = new GazeOverTime(Record, parameters.XrCameraIdentifier, parameters.GazePositionAction,
                parameters.GazeRotationAction, parameters.ChosenFrame, parameters.UseHeadPose);
            var lens = GazeOverTime.Lens(parameters.FovealVisionOpticalAxisAngle);
            // No gaze to project or to hit anything before the first sample, while tracking is lost, or when left out.
            if (result is EyeGazeObjectsResult objects)
            {
                yield return Hits.AddTimePerObject(Queries, gaze, lens, objects);
            }
            else
            {
                Projection.Begin((EyeGazeAnalysisResult)result, Queries, parameters.ReceiversIdentifiers,
                    parameters.IncludeReceiversChildren, lens);
                yield return Queries.HeldFrames(frame => Projection.Add(frame, gaze.At(frame).Pose, frame.Held / 1e9f));
                Projection.End();
            }

            if (Queries.Missing("XR camera", parameters.XrCameraIdentifier) is { } missing)
                FailGeneration(missing);

            var report = gaze.Report(result.StartTime, result.EndTime);
            if (report.Tally.WithGaze > 0 && report.Tally.Used == 0)
                FailGeneration($"No usable gaze {RecordQueries.Between(result.StartTime, result.EndTime)}. Most of " +
                               $"it is excluded because {report.Tally.MainReason}.\n" +
                               string.Join("\n", report.Tally.DescribeExclusionsByLine()));

            ((IEyeGazeResult)result).GazeFrame = report;
        }

        protected override void SetUpOptions(VisualElement options)
        {
            _xrCameraField = options.Q<ObjectPickerField>("xr-camera");
            _gazePositionActionField = options.Q<InputActionField>("gaze-position-action");
            _gazeRotationActionField = options.Q<InputActionField>("gaze-rotation-action");
            _projectionReceiversField = options.Q<ObjectPickerField>("projection-receivers");
            _includeReceiversChildrenToggle = options.Q<Toggle>("include-receivers-children");
            _gazeFrameField = options.Q<EyeGazeFrameField>("gaze-frame");
            _fovealAngleField = options.Q<FloatField>("foveal-angle");
            _nSigmasField = options.Q<FloatField>("n-sigmas");
            _granularityField = options.Q<EnumField>("granularity");
            _samplesPerSquareMeterField = options.Q<FloatField>("samples-per-sqm");
            _receiversSection = options.Q("receivers-section");
            _projectionSettings = options.Q("projection-settings");

            _granularityField.RegisterValueChangedCallback(_ => ShowGranularitySettings());
            ShowGranularitySettings();

            _xrCameraField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(DefaultXrCameraId),
                ObjectHints.Tagged("MainCamera"));
            _projectionReceiversField.Hint = ObjectHints.Guids(DefaultProjectionReceiversIds);
            _gazePositionActionField.Hint = InputActionHints.BoundTo("<EyeGaze>/pose/position");
            _gazeRotationActionField.Hint = InputActionHints.BoundTo("<EyeGaze>/pose/rotation");
            _fovealAngleField.value = DefaultFovealVisionOpticalAxisAngle;
            _nSigmasField.value = DefaultNSigmas;
            _samplesPerSquareMeterField.value = DefaultSamplesPerSquareMeter;
        }

        protected override void RefreshOptions(ulong startTime, ulong endTime)
        {
            if (Record == null)
                return;

            // One gaze source per record, shared with the other gaze modules.
            if (_sourceRecord != Record)
            {
                _sourceRecord = Record;
                EyeGazeSourceSettings.For(Record).Bind(_xrCameraField, _gazePositionActionField,
                    _gazeRotationActionField, _gazeFrameField, _fovealAngleField, _nSigmasField);
            }

            _gazeFrameField.Refresh(Record, _xrCameraField.References.FirstOrDefault(),
                _gazePositionActionField.ActionName, _gazeRotationActionField.ActionName, startTime, endTime);
        }

        // Per object, no receivers, foveal angle nor spread; the density is that of the points uniform over surfaces.
        private void ShowGranularitySettings()
        {
            var granularity = (EyeGazeGranularity)_granularityField.value;
            var projected = granularity == EyeGazeGranularity.Object ? DisplayStyle.None : DisplayStyle.Flex;
            _receiversSection.style.display = projected;
            _projectionSettings.style.display = projected;
            _samplesPerSquareMeterField.style.display =
                granularity == EyeGazeGranularity.Surface ? DisplayStyle.Flex : DisplayStyle.None;
        }

        protected override EyeGazeAnalysisModuleParameters ReadParameters() =>
            new()
            {
                XrCameraIdentifier = _xrCameraField.References.FirstOrDefault(),
                ReceiversIdentifiers = _projectionReceiversField.References.ToArray(),
                IncludeReceiversChildren = _includeReceiversChildrenToggle.value,
                ChosenFrame = _gazeFrameField.ChosenFrame,
                UseHeadPose = _gazeFrameField.UseHeadPose,
                FovealVisionOpticalAxisAngle = _fovealAngleField.value,
                NSigmas = _nSigmasField.value,
                Granularity = (EyeGazeGranularity)_granularityField.value,
                SamplesPerSquareMeter = _samplesPerSquareMeterField.value,
                GazePositionAction = _gazePositionActionField.ActionName,
                GazeRotationAction = _gazeRotationActionField.ActionName
            };

        // The gaze frame is the user's to choose when the record does not tell it.
        protected override string MissingInput(EyeGazeAnalysisModuleParameters parameters) =>
            base.MissingInput(parameters) ?? _gazeFrameField.MissingInput ??
            (parameters.Granularity == EyeGazeGranularity.Object
                ? null
                : Projection.CheckSupport(parameters.SamplePoints));

        protected override string EmptyWarning(EyeGazeAnalysisModuleParameters parameters) =>
            parameters.Granularity == EyeGazeGranularity.Object
                ? "The gaze hits no object in this time range."
                : "No heat on any receiver. The gaze never hits these receivers.";

        protected override ResultCard CardOf(AnalysisModuleResult result, Func<Guid, string> nameOf)
        {
            var gaze = (IEyeGazeResult)result;
            return gaze.Parameters.Describe(gaze.MaxValue, gaze.GazeFrame, nameOf);
        }

        // The gaze used, part of the result's provenance.
        protected override void AddNotes(VisualElement notes, AnalysisModuleResult result)
        {
            var exclusions = new EyeGazeExclusionsBox();
            exclusions.Show(((IEyeGazeResult)result).GazeFrame?.Tally);
            notes.Add(exclusions);
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            _projection?.Dispose();
            _hits?.Dispose();
        }
    }
}
