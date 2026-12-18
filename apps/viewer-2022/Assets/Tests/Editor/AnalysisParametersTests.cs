using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Viewer.Analyses.EyeGaze;
using PLUME.Viewer.Analyses.Interaction;
using PLUME.Viewer.Analyses.Position;
using PLUME.Viewer.Analyses.Trajectory;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Visualizers;
using PLUME.Viewer;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Tests
{
    internal enum Footprint
    {
        Disc,
        Square
    }

    // A parameter of each type the panel has a field for, as an addon declares them.
    internal sealed class KitParameters : AnalysisParameters
    {
        [Header("Source")]
        [Hint(Tag = "MainCamera")]
        public RecordedObject<Transform> Head;

        public RecordedObjectSet<Camera> Cameras = RecordedObjectSet<Camera>.All;

        [Header("Settings")]
        [Unit("m")]
        [Tooltip("How far from the head.")]
        public float Reach = 1;

        [UnityEngine.Range(0, 1)]
        public float Opacity = 0.5f;

        public int Count = 3;
        public double Weight = 2.5;
        public bool Smooth;

        [RelevantIf(nameof(Smooth))]
        [Unit("s")]
        public float Smoothing = 0.2f;

        public Footprint Footprint = Footprint.Square;
        public Vector3 Offset = Vector3.up;
        public Colormap Colors = Colormap.Turbo;

        [AllowEmpty]
        public string[] Markers = { };
    }

    // A rule between two parameters, and a value rejected.
    internal sealed class SpanParameters : AnalysisParameters
    {
        public float Min;
        public float Max = 1;

        protected override void OnValidate()
        {
            if (Min < 0)
                throw new ParameterException(nameof(Min), "The minimum can't be negative.");
            Max = Mathf.Max(Max, Min);
        }
    }

    // Waiting for its source, as a gaze source tells it.
    internal sealed class SourceParameters : AnalysisParameters
    {
        public float Source = -1;

        protected override void OnValidate()
        {
            if (Source < 0)
                throw new ParameterException(nameof(Source), "Choose the source to generate.");
        }
    }

    // Laid out by a UXML of the tests' Resources.
    [ParametersLayout("parameters_layout_test")]
    internal sealed class LaidOutParameters : AnalysisParameters
    {
        public bool ShowDetail;
        public bool Second = true;

        [RelevantIf(nameof(Second))]
        public float First = 1;

        [AllowEmpty]
        public string Note = "hello";

        public float Last = 3;
    }

    // A group of parameters.
    internal sealed class SmoothingParameters : AnalysisParameters
    {
        [Unit("s")]
        public float Window = 0.2f;
    }

    // A group always on, and one switched on and off.
    internal sealed class GroupedParameters : AnalysisParameters
    {
        public SmoothingParameters Filter = new();

        [AllowEmpty]
        public SmoothingParameters Smoothing;
    }

    // The parameters of an analysis as its panel's fields and its results' cards show them, made from their fields.
    public class AnalysisParametersTests
    {
        private static readonly Guid Main = new("00000000000000000000000000000001");
        private static readonly Guid Ground = new("00000000000000000000000000000002");
        private static readonly Guid Wall = new("00000000000000000000000000000003");

        private static readonly Dictionary<Guid, string> Names = new()
        {
            [Main] = "Main", [Ground] = "Ground", [Wall] = "Wall"
        };

        private static RecordedObjectSet<Renderer> Renderers(params Guid[] guids) =>
            RecordedObjectSet.Only(guids.Select(guid => new RecordedObject<Renderer>(guid)).ToArray());

        // The card of a result as the viewer builds it: from the parameters, then the rows its analysis adds.
        private static ResultCard CardOf<TParameters, TResult>(Analysis<TParameters, TResult> analysis, TResult result,
            TParameters parameters) where TParameters : AnalysisParameters, new() where TResult : AnalysisResult
        {
            var card = ResultCard.Of(parameters, NameOf);
            analysis.Describe(result, card);
            return card;
        }

        private static SpatialValues NoValues() =>
            new(new TriangleGridSampler());

        private static RecordedObject<GameObject>[] Objects(params Guid[] guids) =>
            guids.Select(guid => new RecordedObject<GameObject>(guid)).ToArray();

        private const string GazePosition = "XRI Head/Eye Gaze Position";
        private const string GazeRotation = "XRI Head/Eye Gaze Rotation";

        private CultureInfo _culture;

        [SetUp]
        public void SetUp()
        {
            _culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        }

        [TearDown]
        public void TearDown()
        {
            Thread.CurrentThread.CurrentCulture = _culture;
        }

        private static string NameOf(Guid guid) => Names[guid];

        // "Label: value", objects by their names in brackets, a placeholder between underscores.
        private static string[] Rows(IEnumerable<ResultParameter> rows) => rows.Select(parameter =>
            $"{parameter.Label}: " + (parameter.Objects != null
                ? $"[{string.Join(", ", parameter.Objects.Select(NameOf))}]"
                : parameter.IsPlaceholder ? $"_{parameter.Text}_" : parameter.Text)).ToArray();

        private static DisplayStyle Display(ParametersForm form, string parameter) =>
            form.Root.Q<ParameterField>(parameter).style.display.value;

        [TestCase("XRCamera", "XR camera")]
        [TestCase("IncludeChildren", "Include children")]
        [TestCase("Reach", "Reach")]
        [TestCase("UseXR", "Use XR")]
        [TestCase("AValue", "A value")]
        public void ALabel_IsTheFieldsName_AcronymsKept(string name, string label) =>
            Assert.That(AnalysisParameter.LabelOf(name), Is.EqualTo(label));

        [Test]
        public void EachParameter_GetsTheFieldOfItsType_LabelledAndStartingAtItsInitializer()
        {
            var root = new ParametersForm(new KitParameters()).Root;

            var head = root.Q<ObjectPickerField>("Head");
            Assert.That((head.label, head.Multiple, head.EmptyText), Is.EqualTo(("Head:", false, "required")));
            // Its subtypes too, as the record names them.
            Assert.That(head.RequiredComponents, Is.EquivalentTo(new[] { "Transform", "RectTransform" }));
            Assert.That(root.Q<ParameterField>("Head").Q<Label>(className: "module-section__title").text,
                Is.EqualTo("Source"));
            var cameras = root.Q<ParameterField>("Cameras");
            Assert.That(cameras.Q<EnumField>().value, Is.EqualTo(RecordedObjectScope.All));
            var cameraPicker = cameras.Q<ObjectPickerField>();
            Assert.That((cameraPicker.Multiple, cameraPicker.style.display.value), Is.EqualTo((true, DisplayStyle.None)));
            Assert.That(cameraPicker.RequiredComponents, Is.EqualTo(new[] { "Camera" }));

            var reach = root.Q<FloatField>("Reach");
            Assert.That((reach.label, reach.value, reach.tooltip), Is.EqualTo(("Reach (m):", 1f, "How far from the head.")));
            var opacity = root.Q<Slider>("Opacity");
            Assert.That((opacity.lowValue, opacity.highValue, opacity.value), Is.EqualTo((0f, 1f, 0.5f)));
            Assert.That(root.Q<IntegerField>("Count").value, Is.EqualTo(3));
            Assert.That(root.Q<DoubleField>("Weight").value, Is.EqualTo(2.5));
            Assert.That(root.Q<Toggle>("Smooth").value, Is.False);
            Assert.That(root.Q<EnumField>("Footprint").value, Is.EqualTo(Footprint.Square));
            Assert.That(root.Q<Vector3Field>("Offset").value, Is.EqualTo(Vector3.up));
            Assert.That(root.Q<ColormapField>("Colors").value, Is.EqualTo(Colormap.Turbo));
            Assert.That(root.Q<MarkerPickerField>("Markers").label, Is.EqualTo("Markers:"));
        }

        [Test]
        public void ARequiredValueLeftEmpty_WaitsWithChooseThe_UnlessItMayBeEmpty()
        {
            var kit = new KitParameters();
            Assert.That(kit.MissingInput(), Is.EqualTo("Choose the head to generate."));
            kit.Head = new RecordedObject<Transform>(Main);
            Assert.That(kit.MissingInput(), Is.Null, "All cameras, and markers may be empty.");
            kit.Cameras = RecordedObjectSet.Only<Camera>();
            Assert.That(kit.MissingInput(), Is.EqualTo("Choose the cameras to generate."));
            kit.Cameras = RecordedObjectSet.AllExcept<Camera>();
            Assert.That(kit.MissingInput(), Is.Null);

            var gaze = new EyeGazeHeatmapParameters();
            Assert.That(gaze.MissingInput(), Is.EqualTo("Choose the gaze to generate."));
            gaze.Gaze = new GazeSource(GazeRecord(), Guid.Empty, GazePosition, GazeRotation);
            Assert.That(gaze.MissingInput(), Is.EqualTo("Choose the XR camera to generate."));
            gaze.Gaze = new GazeSource(GazeRecord(), Main, GazePosition, GazeRotation);
            gaze.Receivers = RecordedObjectSet.Only<Renderer>();
            Assert.That(gaze.MissingInput(), Is.EqualTo("Choose the receivers to generate."));
            gaze.Granularity = EyeGazeGranularity.Object;
            Assert.That(gaze.MissingInput(), Is.Null, "Per object, every object hit counts: no receivers.");
        }

        [Test]
        public void AnEdit_IsReadIntoTheParameters_ThenOnValidateFixesTheValuesThatDependOnIt()
        {
            var parameters = new SpanParameters();
            var form = new ParametersForm(parameters);

            form.Root.Q<FloatField>("Min").value = 2;
            form.Refresh();

            Assert.That((parameters.Min, parameters.Max), Is.EqualTo((2f, 2f)));
            Assert.That(form.Root.Q<FloatField>("Max").value, Is.EqualTo(2));
        }

        [Test]
        public void AValueOnValidateRejects_IsToldUnderItsField_AndWaitedFor()
        {
            var parameters = new SpanParameters();
            var form = new ParametersForm(parameters);
            var rejection = form.Root.Q<ParameterField>("Min").Q<HelpBox>();

            form.Root.Q<FloatField>("Min").value = -1;
            form.Refresh();

            Assert.That((rejection.text, rejection.style.display.value),
                Is.EqualTo(("The minimum can't be negative.", DisplayStyle.Flex)));
            Assert.That(parameters.MissingInput(), Is.EqualTo("The minimum can't be negative."));

            form.Root.Q<FloatField>("Min").value = 0;
            form.Refresh();

            Assert.That(rejection.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(parameters.MissingInput(), Is.Null);
        }

        [Test]
        public void WhatAVisualizerWaitsFor_IsToldToShow_NotToGenerate()
        {
            Assert.That(new ParametersForm(new SourceParameters()).Root.Q<HelpBox>().text,
                Is.EqualTo("Choose the source to generate."));
            Assert.That(new ParametersForm(new SourceParameters(), true).Root.Q<HelpBox>().text,
                Is.EqualTo("Choose the source to show."));
        }

        [Test]
        public void AParameterThatDoesNotCount_IsHidden_AndLeftOutOfTheCard()
        {
            var parameters = new KitParameters { Head = new RecordedObject<Transform>(Main) };
            var form = new ParametersForm(parameters);

            Assert.That(Display(form, "Smoothing"), Is.EqualTo(DisplayStyle.None));
            Assert.That(Rows(ResultCard.Of(parameters, NameOf).Parameters), Has.None.StartsWith("Smoothing"));

            form.Root.Q<Toggle>("Smooth").value = true;
            form.Refresh();

            Assert.That(Display(form, "Smoothing"), Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Rows(ResultCard.Of(parameters, NameOf).Parameters), Has.Member("Smoothing (s): 0.2"));
        }

        [Test]
        public void TheCard_HasARowPerParameter_ItsUnitAfterItsLabel_EmptyOnesAsPlaceholders()
        {
            var rows = Rows(ResultCard.Of(new KitParameters { Head = new RecordedObject<Transform>(Main), Markers = new[] { "Start", "End" } }, NameOf).Parameters);

            Assert.That(rows, Is.EqualTo(new[]
            {
                "Head: [Main]",
                "Cameras: _All_",
                "Reach (m): 1",
                "Opacity: 0.5",
                "Count: 3",
                "Weight: 2.5",
                "Smooth: No",
                "Footprint: Square",
                $"Offset: {Vector3.up}",
                "Colors: Turbo",
                "Markers: Start, End"
            }));
        }

        [Test]
        public void ALayout_PlacesTheFields_ThoseNotPlacedAfter_AndTellsANameOfNoParameter()
        {
            var parameters = new LaidOutParameters();
            var form = new ParametersForm(parameters);

            Assert.That(form.Root.Query<ParameterField>().ToList().Select(field => field.name), Is.EqualTo(new[]
            {
                "Second", "Note", "First", "Missing", "ShowDetail", "Last"
            }));
            Assert.That(form.Root.Q<ParameterField>("Missing").Q<HelpBox>().text,
                Is.EqualTo("Unknown parameter 'Missing' in ParametersLayout."));

            // The layout's own field of a parameter is bound to it.
            var note = form.Root.Q<TextField>("Note");
            Assert.That((note.label, note.value), Is.EqualTo(("Own:", "hello")));
            note.value = "bye";
            form.Refresh();
            Assert.That(parameters.Note, Is.EqualTo("bye"));
        }

        [Test]
        public void ALayoutsGroup_DisplaysWhileItsBoolIsTrue_ItsParametersWhileTheyCountToo()
        {
            var form = new ParametersForm(new LaidOutParameters());
            var group = form.Root.Q<ParameterGroup>();

            Assert.That(group.style.display.value, Is.EqualTo(DisplayStyle.None));

            form.Root.Q<Toggle>("ShowDetail").value = true;
            form.Refresh();

            Assert.That(group.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Display(form, "First"), Is.EqualTo(DisplayStyle.Flex));

            form.Root.Q<Toggle>("Second").value = false;
            form.Refresh();

            Assert.That(group.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Display(form, "First"), Is.EqualTo(DisplayStyle.None));
        }

        [Test]
        public void AnOptionalGroup_IsOffUntilTickedInItsTitle_ThenReadsItsFields_AndComesBackAsItWas()
        {
            var parameters = new GroupedParameters();
            var form = new ParametersForm(parameters);
            var smoothing = form.Root.Q<ParameterField>("Smoothing");
            var on = smoothing.Q<Toggle>();

            Assert.That((on.text, on.value), Is.EqualTo(("Smoothing", false)));
            Assert.That(parameters.Smoothing, Is.Null);
            Assert.That(smoothing.Q<FloatField>("Window"), Is.Null);
            Assert.That(Rows(ResultCard.Of(parameters, NameOf).Parameters), Has.Member("Smoothing: _Off_"));

            on.value = true;
            form.Refresh();
            smoothing.Q<FloatField>("Window").value = 0.5f;
            form.Refresh();

            Assert.That(parameters.Smoothing.Window, Is.EqualTo(0.5f));
            Assert.That(Rows(ResultCard.Of(parameters, NameOf).Parameters).Skip(2),
                Is.EqualTo(new[] { "Smoothing: On", "Window (s): 0.5" }));

            on.value = false;
            form.Refresh();
            Assert.That(parameters.Smoothing, Is.Null);

            on.value = true;
            form.Refresh();
            Assert.That(parameters.Smoothing.Window, Is.EqualTo(0.5f));
        }

        [Test]
        public void AGroupAlwaysOn_IsASectionTitledByItsName_WithoutACheckbox()
        {
            var parameters = new GroupedParameters();
            var filter = new ParametersForm(parameters).Root.Q<ParameterField>("Filter");

            Assert.That(filter.Q<Toggle>(), Is.Null);
            Assert.That(filter.Q<Label>(className: "module-section__title").text, Is.EqualTo("Filter"));
            Assert.That(filter.Q<FloatField>("Window").value, Is.EqualTo(0.2f));
            Assert.That(Rows(ResultCard.Of(parameters, NameOf).Parameters).Take(2),
                Is.EqualTo(new[] { "Filter: On", "Window (s): 0.2" }));
        }

        [Test]
        public void AGeneration_RunsWithACopyOfTheGroups_ThatThePanelNoLongerChanges()
        {
            var parameters = new GroupedParameters { Smoothing = new SmoothingParameters() };

            var copy = (GroupedParameters)parameters.Copy();
            parameters.Filter.Window = 1;
            parameters.Smoothing.Window = 1;

            Assert.That((copy.Filter.Window, copy.Smoothing.Window), Is.EqualTo((0.2f, 0.2f)));
        }

        // A record of nothing but a gaze position and rotation.
        private static Record GazeRecord()
        {
            var record = new Record(null);
            record.AddInputActionSample(new RawSample<InputAction>(1, new InputAction
            {
                Name = GazePosition, Vector3 = new PLUME.Sample.Common.Vector3 { Z = 1 }
            }));
            record.AddInputActionSample(new RawSample<InputAction>(1, new InputAction
            {
                Name = GazeRotation, Quaternion = new PLUME.Sample.Common.Quaternion { W = 1 }
            }));
            return record;
        }

        [Test]
        public void EyeGaze_TellsAnActionNotRecorded_AndOneOfTheWrongType()
        {
            string Missing(string position, string rotation) =>
                new GazeSource(GazeRecord(), Main, position, rotation).Missing;

            Assert.That(Missing("Missing", GazeRotation), Is.EqualTo(
                "No gaze position samples for this action. \"Missing\" isn't in this record. Vector3 actions in " +
                $"this record: {GazePosition}."));
            Assert.That(Missing(GazePosition, GazePosition), Is.EqualTo(
                $"No gaze rotation samples for this action. \"{GazePosition}\" records Vector3 values, and this " +
                "needs Quaternion. Are position and rotation swapped? Quaternion actions in this record: " +
                $"{GazeRotation}."));
            Assert.That(Missing(GazePosition, GazeRotation), Is.Null);
        }

        private static EyeGazeHeatmapParameters EyeGaze(EyeGazeGranularity granularity) => new()
        {
            Gaze = new GazeSource(GazeRecord(), Main, GazePosition, GazeRotation),
            Receivers = Renderers(Ground, Wall, Main), Granularity = granularity
        };

        [Test]
        public void PositionHeatmap_DescribesItsCasterReceiversAndPeak_ItsRadiusAmongItsParameters()
        {
            var analysis = new PositionHeatmap();
            var parameters = new PositionHeatmapParameters
            {
                Caster = new RecordedObject<Transform>(Main), CasterOffset = Vector3.up,
                Receivers = Renderers(Ground, Wall)
            };
            var result = new PositionHeatmapResult(NoValues());

            try
            {
                var card = CardOf(analysis, result, parameters);

                Assert.That(card.Source, Is.EqualTo("Main → Ground, Wall"));
                Assert.That(card.OutcomeTooltip, Does.StartWith("Accumulated presence duration"));
                Assert.That(Rows(card.Parameters), Is.EqualTo(new[]
                {
                    "Caster: [Main]",
                    $"Caster offset (m): {Vector3.up}",
                    "Receivers: [Ground, Wall]",
                    "Ignored: _None_",
                    "Radius (m): 0.5",
                    "Spread (σ): 4",
                    "Sampling: TriangleGrid",
                    "Density (samples/m²): 1000"
                }));
            }
            finally
            {
                result.Release();
            }
        }

        [Test]
        public void EyeGazeHeatmap_DescribesItsGazeSourceReceiversAndSettings_ThenTheFrameItsGazeWasReadIn()
        {
            var analysis = new EyeGazeHeatmap();
            var result = new EyeGazeHeatmapResult(NoValues());
            // Generated from a record of one frame, in the frame the user chose.
            var record = GazeRecord();
            record.AddFrame(new PLUME.Sample.FrameSample(1, 1, false, false, null, 1));
            var parameters = EyeGaze(EyeGazeGranularity.Surface);
            parameters.Gaze = new GazeSource(record, Main, GazePosition, GazeRotation, EyeGazeCoordinateSystem.World)
                .Serving();

            try
            {
                var card = CardOf(analysis, result, parameters);

                Assert.That(card.Source, Is.EqualTo("Main → 3 receivers"));
                Assert.That(card.OutcomeTooltip, Does.StartWith("Accumulated gaze duration"));
                Assert.That(Rows(card.Parameters), Is.EqualTo(new[]
                {
                    "XR camera: [Main]",
                    $"Position action: {GazePosition}",
                    $"Rotation action: {GazeRotation}",
                    "Granularity: Surface",
                    "Receivers: [Ground, Wall, Main]",
                    "Ignored: _None_",
                    "Fixations: _Off_",
                    "Foveal angle (°): 2.5",
                    "Spread (σ): 4",
                    "Density (samples/m²): 1000"
                }));
                Assert.That(card.Outcome, Does.EndWith("Gaze relative to: World, chosen by the user"));
            }
            finally
            {
                result.Release();
            }
        }

        [Test]
        public void EyeGazeHeatmapPerObject_LeavesOutWhatOnlyProjectingReads_InItsPanelAndOnItsCard()
        {
            var parameters = EyeGaze(EyeGazeGranularity.Object);
            var form = new ParametersForm(parameters);

            var card = ResultCard.Of(parameters, NameOf);

            Assert.That(card.Source, Is.EqualTo("Main"));
            Assert.That(Rows(card.Parameters), Is.EqualTo(new[]
            {
                "XR camera: [Main]",
                $"Position action: {GazePosition}",
                $"Rotation action: {GazeRotation}",
                "Granularity: Object",
                "Ignored: _None_",
                "Fixations: _Off_"
            }));
            foreach (var hidden in new[] { "Receivers", "FovealAngle", "Spread", "Density" })
                Assert.That(Display(form, hidden), Is.EqualTo(DisplayStyle.None), hidden);
            Assert.That(form.Root.Q<ParameterGroup>().style.display.value, Is.EqualTo(DisplayStyle.None));
        }

        [Test]
        public void EyeGazeHeatmapWithFixations_ReadsTheirRules_InsteadOfTheFovealLens()
        {
            var analysis = new EyeGazeHeatmap();
            var parameters = EyeGaze(EyeGazeGranularity.Surface);
            var form = new ParametersForm(parameters);

            form.Root.Q<ParameterField>("Fixations").Q<Toggle>().value = true;
            form.Refresh();

            Assert.That(parameters.Fixations, Is.Not.Null);
            foreach (var hidden in new[] { "FovealAngle", "Spread" })
                Assert.That(Display(form, hidden), Is.EqualTo(DisplayStyle.None), hidden);
            Assert.That(Display(form, "Density"), Is.EqualTo(DisplayStyle.Flex));
            Assert.That(Rows(ResultCard.Of(parameters, NameOf).Parameters).Skip(5), Is.EqualTo(new[]
            {
                "Ignored: _None_",
                "Fixations: On",
                "Dispersion (°): 1",
                "Min duration (s): 0.1",
                "Max gap (s): 0.075",
                "Max outliers: 1",
                "Merge gap (s): 0.075",
                "Merge angle (°): 1",
                "Saccade velocity (°/s): 70",
                "Velocity window (s): 0.03",
                "Pursuit min duration (s): 0.1",
                "Pursuit min velocity (°/s): 2",
                "Pursuit max velocity (°/s): 30",
                "Pursuit noise guard (σ): 3",
                "Object tolerance (°): 1",
                "Density (samples/m²): 1000"
            }));

            var result = new EyeGazeHeatmapResult(NoValues(), new ValueTable(new[] { "Object" },
                Array.Empty<IReadOnlyList<object>>()));
            try
            {
                var card = CardOf(analysis, result, parameters);
                Assert.That(card.Outcome, Does.StartWith("Peak fixation time: "));
                Assert.That(result.GazeDuration, Is.Null);
            }
            finally
            {
                result.Release();
            }
        }

        [Test]
        public void EyeGazeHeatmapPerVertex_HidesTheDensity_OfPointsOverSurfaces()
        {
            var form = new ParametersForm(EyeGaze(EyeGazeGranularity.Vertex));

            Assert.That(Display(form, "Density"), Is.EqualTo(DisplayStyle.None));
            Assert.That(Display(form, "Spread"), Is.EqualTo(DisplayStyle.Flex));
        }

        [Test]
        public void InteractionHeatmap_WithoutInteractables_DescribesAllOfThem()
        {
            var analysis = new InteractionHeatmap();
            var parameters = new InteractionHeatmapParameters { Interactors = Objects(Main) };

            var card = CardOf(analysis, new InteractionHeatmapResult(new SpatialValues(new ObjectSampler())),
                parameters);

            Assert.That(card.Source, Is.EqualTo("Main → all interactables"));
            Assert.That(card.Outcome, Is.EqualTo("Max interactions: 0"));
            Assert.That(Rows(card.Parameters),
                Is.EqualTo(new[] { "Interactors: [Main]", "Interactables: _All_", "Interaction: Select" }));
        }

        [Test]
        public void InteractionHeatmap_WithSomeInteractablesOrAllExceptSome_DescribesThem()
        {
            var parameters = new InteractionHeatmapParameters
            {
                Interactors = Objects(Main), Interactables = RecordedObjectSet.AllExcept(Objects(Wall))
            };

            var card = ResultCard.Of(parameters, NameOf);

            Assert.That(card.Source, Is.EqualTo("Main → all interactables except Wall"));
            Assert.That(Rows(card.Parameters), Has.Member("Interactables (all except): [Wall]"));
            Assert.That(parameters.Interactables.Contains(Objects(Ground)[0]), Is.True);
            Assert.That(parameters.Interactables.Contains(Objects(Wall)[0]), Is.False);

            parameters.Interactables = RecordedObjectSet.Only(Objects(Wall));
            Assert.That(ResultCard.Of(parameters, NameOf).Source, Is.EqualTo("Main → Wall"));
            Assert.That(parameters.Interactables.Contains(Objects(Ground)[0]), Is.False);
        }

        [Test]
        public void ASetsScope_ShowsItsObjectsPicker_UnlessAllAreChosen()
        {
            var parameters = new KitParameters();
            var form = new ParametersForm(parameters);
            var cameras = form.Root.Q<ParameterField>("Cameras");

            cameras.Q<EnumField>().value = RecordedObjectScope.Only;
            form.Refresh();

            Assert.That(parameters.Cameras.Scope, Is.EqualTo(RecordedObjectScope.Only));
            Assert.That(cameras.Q<ObjectPickerField>().style.display.value, Is.EqualTo(DisplayStyle.Flex));
        }

        [Test]
        public void Trajectory_DescribesItsObjectMarkersAndTolerances()
        {
            var card = ResultCard.Of(new TrajectoryParameters
            {
                Object = new RecordedObject<Transform>(Main), IncludeRotations = true, TeleportSegments = false
            }, NameOf);

            Assert.That(card.Source, Is.EqualTo("Main"));
            Assert.That(Rows(card.Parameters), Is.EqualTo(new[]
            {
                "Object: [Main]",
                "Include rotations: Yes",
                "Markers: _None_",
                "Teleport tolerance (m): 0.1",
                "Teleport segments: No",
                "Decimation (m): 0.01"
            }));
        }
    }
}
