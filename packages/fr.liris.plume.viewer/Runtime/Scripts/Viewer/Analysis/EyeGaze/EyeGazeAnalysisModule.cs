using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.UIElements;
using Debug = UnityEngine.Debug;

namespace PLUME.Viewer.Analysis.EyeGaze
{
    /// <summary>
    /// The heatmap of where the eye gaze lands. Each frame, the sample points of the receivers seen in a square frustum
    /// around the gaze, twice the foveal angle wide, get φ(min(r, 1)·nSigmas): the standard normal density at r, their
    /// distance to the gaze on the frustum's image as a fraction of its half width.
    /// </summary>
    public class EyeGazeAnalysisModule : MeshHeatmapAnalysisModule<EyeGazeAnalysisResult,
        EyeGazeAnalysisModuleParameters>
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
        private const float DefaultFovealVisionOpticalAxisAngle = 2.5f;
        private const float DefaultNSigmas = 4f;
        private const float DefaultSamplesPerSquareMeter = 1000f;

        /**
         * Angle in degrees between the optical axis of the eye and the fovea boundary (5° in total when considering both sides).
         * The fovea is a small region in the retina where visual acuity is the highest. 2.5° is made to correspond to
         * nSigmas standard deviations of the projected normal distribution.
         */
        public float fovealVisionOpticalAxisAngle = 2.5f;

        private ObjectPickerField _xrCameraField;
        private InputActionField _gazePositionActionField;
        private InputActionField _gazeRotationActionField;
        private EyeGazeFrameField _gazeFrameField;
        private ObjectPickerField _projectionReceiversField;
        private Toggle _includeReceiversChildrenToggle;
        private FloatField _fovealAngleField;
        private FloatField _nSigmasField;
        private EnumField _samplePointsField;
        private FloatField _samplesPerSquareMeterField;

        private Record _sourceRecord;

        public override string Title => "Eye Gaze Heatmap";

        protected internal override string OptionsPath => "UI/Uxml/Analysis/EyeGaze/eye_gaze_heatmap_options";

        internal override int Order => 1;

        protected override string LogTag => "[EyeGaze]";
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
            ProjectionCamera = gameObject.AddComponent<Camera>();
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
            EyeGazeAnalysisModuleParameters parameters)
        {
            var inputsFailure = parameters.MissingInput(record) ?? CheckProjectionSupport(parameters.SamplePoints);

            if (inputsFailure != null)
            {
                FailGeneration(inputsFailure);
                yield break;
            }

            // From the whole record: a value holds until the next sample, which can be before the time range.
            var eyeGazePositionSamples = EyeGazeSamples.Of(record.InputActions,
                parameters.GazePositionAction, InputAction.ValueOneofCase.Vector3);
            var eyeGazeRotationSamples = EyeGazeSamples.Of(record.InputActions,
                parameters.GazeRotationAction, InputAction.ValueOneofCase.Quaternion);

            UnsampleableMeshes.Clear();
            SkippedSkinnedReceivers.Clear();

            var result = new EyeGazeAnalysisResult(parameters);
            BeginResult(result);

            OpenReplay(record, assets);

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

                var replayCameraId = GenerationReplay.Context.GetReplayInstanceId(parameters.XrCameraIdentifier);
                var receivers = ResolveReceivers(parameters.ReceiversIdentifiers,
                    parameters.IncludeReceiversChildren, receiversNeverResolved, ref unresolvedChildLookups);

                if (replayCameraId.HasValue)
                {
                    cameraNeverFound = false;

                    var xrCamera = receivers.Length > 0
                        ? GenerationReplay.Context.FindGameObjectByInstanceId(replayCameraId.Value)
                        : null;

                    // No gaze to project before the first sample, while tracking is lost, or when left out.
                    if (xrCamera != null && gazeAdmitted)
                    {
                        var gaze = placer.Place(eyeGazePosition, eyeGazeRotation, xrCamera.transform);
                        ProjectionCamera.transform.SetPositionAndRotation(gaze.position, gaze.rotation);
                        Project(GenerationReplay.Context, receivers, result, projectionKernel,
                            parameters.SamplesPerSquareMeter, held);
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

            WarnOfSkipped(result, parameters.ReceiversIdentifiers.Length, receiversNeverResolved,
                unresolvedChildLookups, "The gaze never hits these receivers.");

            Debug.Log($"[EyeGaze] Generated {result.MeshValues.Count} mesh heatmap(s) in " +
                      $"{stopwatch.ElapsedMilliseconds} ms.");
        }

        protected internal override void SetUpOptions(VisualElement options)
        {
            _xrCameraField = options.Q<ObjectPickerField>("xr-camera");
            _gazePositionActionField = options.Q<InputActionField>("gaze-position-action");
            _gazeRotationActionField = options.Q<InputActionField>("gaze-rotation-action");
            _projectionReceiversField = options.Q<ObjectPickerField>("projection-receivers");
            _includeReceiversChildrenToggle = options.Q<Toggle>("include-receivers-children");
            _gazeFrameField = options.Q<EyeGazeFrameField>("gaze-frame");
            _fovealAngleField = options.Q<FloatField>("foveal-angle");
            _nSigmasField = options.Q<FloatField>("n-sigmas");
            _samplePointsField = options.Q<EnumField>("sample-points");
            _samplesPerSquareMeterField = options.Q<FloatField>("samples-per-sqm");

            // The density is that of the points uniform over surfaces.
            _samplePointsField.RegisterValueChangedCallback(_ => ShowDensityField());
            ShowDensityField();

            _xrCameraField.Hint = ObjectHints.FirstOf(ObjectHints.Guids(DefaultXrCameraId),
                ObjectHints.Tagged("MainCamera"));
            _projectionReceiversField.Hint = ObjectHints.Guids(DefaultProjectionReceiversIds);
            _gazePositionActionField.Hint = InputActionHints.BoundTo("<EyeGaze>/pose/position");
            _gazeRotationActionField.Hint = InputActionHints.BoundTo("<EyeGaze>/pose/rotation");
            _fovealAngleField.value = DefaultFovealVisionOpticalAxisAngle;
            _nSigmasField.value = DefaultNSigmas;
            _samplesPerSquareMeterField.value = DefaultSamplesPerSquareMeter;
        }

        protected internal override void RefreshOptions(ulong startTime, ulong endTime)
        {
            if (!player.IsRecordLoaded)
                return;

            // One gaze source per record, shared with the other gaze modules.
            if (_sourceRecord != player.Record)
            {
                _sourceRecord = player.Record;
                EyeGazeSourceSettings.For(player.Record).Bind(_xrCameraField, _gazePositionActionField,
                    _gazeRotationActionField, _gazeFrameField);
            }

            _gazeFrameField.Refresh(player.Record, _xrCameraField.References.FirstOrDefault(),
                _gazePositionActionField.ActionName, _gazeRotationActionField.ActionName, startTime, endTime);
        }

        private void ShowDensityField()
        {
            _samplesPerSquareMeterField.style.display =
                (HeatmapSamplePoints)_samplePointsField.value == HeatmapSamplePoints.UniformOverSurfaces
                    ? DisplayStyle.Flex
                    : DisplayStyle.None;
        }

        protected internal override EyeGazeAnalysisModuleParameters ReadParameters(ulong startTime, ulong endTime) =>
            new()
            {
                XrCameraIdentifier = _xrCameraField.References.FirstOrDefault(),
                ReceiversIdentifiers = _projectionReceiversField.References.ToArray(),
                IncludeReceiversChildren = _includeReceiversChildrenToggle.value,
                StartTime = startTime,
                EndTime = endTime,
                ChosenFrame = _gazeFrameField.ChosenFrame,
                UseHeadPose = _gazeFrameField.UseHeadPose,
                FovealVisionOpticalAxisAngle = _fovealAngleField.value,
                NSigmas = _nSigmasField.value,
                SamplePoints = (HeatmapSamplePoints)_samplePointsField.value,
                SamplesPerSquareMeter = _samplesPerSquareMeterField.value,
                GazePositionAction = _gazePositionActionField.ActionName,
                GazeRotationAction = _gazeRotationActionField.ActionName
            };

        // The gaze frame is the user's to choose when the record does not tell it.
        protected internal override string MissingInput(EyeGazeAnalysisModuleParameters parameters) =>
            base.MissingInput(parameters) ?? _gazeFrameField.MissingInput ??
            CheckProjectionSupport(parameters.SamplePoints);

        protected internal override IEnumerator GenerationOf(EyeGazeAnalysisModuleParameters parameters) =>
            GenerateHeatmap(player.Record, player.RecordAssetBundle, parameters);

        protected internal override ResultCard CardOf(EyeGazeAnalysisResult result, Func<Guid, string> nameOf) =>
            result.Parameters.Describe(result.MaxValue, result.GazeFrame, nameOf);

        // The gaze used, part of the result's provenance.
        protected internal override void AddNotes(VisualElement notes, EyeGazeAnalysisResult result)
        {
            var exclusions = new EyeGazeExclusionsBox();
            exclusions.Show(result.GazeFrame?.Tally);
            notes.Add(exclusions);
        }
    }
}
