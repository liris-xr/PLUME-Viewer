using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.EyeGaze;
using PLUME.Viewer.Analysis.Interaction;
using PLUME.Viewer.Analysis.Position;
using PLUME.Viewer.Analysis.Trajectory;

namespace PLUME.Tests
{
    // What each analysis' parameters tell is missing to generate, and how they describe the card of their result.
    public class AnalysisParametersTests
    {
        private static readonly Guid Main = new("00000000000000000000000000000001");
        private static readonly Guid Ground = new("00000000000000000000000000000002");
        private static readonly Guid Wall = new("00000000000000000000000000000003");
        private static readonly Guid Roof = new("00000000000000000000000000000004");

        private static readonly Dictionary<Guid, string> Names = new()
        {
            [Main] = "Main", [Ground] = "Ground", [Wall] = "Wall", [Roof] = "Roof"
        };

        private const string GazePosition = "XRI Head/Eye Gaze Position";
        private const string GazeRotation = "XRI Head/Eye Gaze Rotation";
        private const string NoRecord = "Open a record to generate.";
        private const string ReversedRange = "The time range ends before it starts. Move the end after the start.";

        private CultureInfo _culture;

        [SetUp]
        public void SetUp()
        {
            _culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        }

        [TearDown]
        public void TearDown() => Thread.CurrentThread.CurrentCulture = _culture;

        private static string NameOf(Guid guid) => Names[guid];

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

        private static PositionHeatmapAnalysisModuleParameters Position(Guid caster, Guid[] receivers,
            ulong startTime = 0, ulong endTime = 10) => new()
        {
            CasterIdentifier = caster, ReceiversIdentifiers = receivers, StartTime = startTime, EndTime = endTime
        };

        private static EyeGazeAnalysisModuleParameters EyeGaze(Guid camera, Guid[] receivers,
            string positionAction = GazePosition, string rotationAction = GazeRotation, ulong startTime = 0,
            ulong endTime = 10) => new()
        {
            XrCameraIdentifier = camera, ReceiversIdentifiers = receivers, GazePositionAction = positionAction,
            GazeRotationAction = rotationAction, StartTime = startTime, EndTime = endTime,
            FovealVisionOpticalAxisAngle = 2.5f, NSigmas = 4, SamplePoints = HeatmapSamplePoints.UniformOverSurfaces,
            SamplesPerSquareMeter = 1000
        };

        private static InteractionAnalysisModuleParameters Interaction(Guid[] interactors, Guid[] interactables,
            ulong startTime = 0, ulong endTime = 10) => new()
        {
            InteractorsIds = interactors, InteractablesIds = interactables, InteractionType = InteractionType.Select,
            StartTime = startTime, EndTime = endTime
        };

        private static TrajectoryAnalysisModuleParameters Trajectory(Guid target, string[] markers,
            ulong startTime = 0, ulong endTime = 10) => new()
        {
            ObjectIdentifier = target, VisibleMarkers = markers, IncludeRotations = true,
            TeleportationTolerance = 0.1f, TeleportationSegments = false, DecimationTolerance = 0.01f,
            StartTime = startTime, EndTime = endTime
        };

        private static IEnumerable<TestCaseData> MissingInputs()
        {
            var record = GazeRecord();
            var receivers = new[] { Ground };

            TestCaseData Case(string name, IAnalysisParameters parameters, Record from, string missing) =>
                new TestCaseData(parameters, from).Returns(missing).SetName($"MissingInput_{name}");

            yield return Case("Position_NoRecord", Position(Main, receivers), null, NoRecord);
            yield return Case("Position_ReversedRange", Position(Main, receivers, 10, 5), record, ReversedRange);
            yield return Case("Position_NoCaster", Position(Guid.Empty, receivers), record,
                "Choose a caster to generate.");
            yield return Case("Position_NoReceivers", Position(Main, new Guid[0]), record,
                "Add at least one receiver to generate.");
            yield return Case("Position_Complete", Position(Main, receivers), record, null);

            yield return Case("EyeGaze_NoRecord", EyeGaze(Main, receivers), null, NoRecord);
            yield return Case("EyeGaze_ReversedRange", EyeGaze(Main, receivers, startTime: 10, endTime: 5), record,
                ReversedRange);
            yield return Case("EyeGaze_NoCamera", EyeGaze(Guid.Empty, receivers), record,
                "Choose the XR camera to generate.");
            yield return Case("EyeGaze_PositionActionNotRecorded", EyeGaze(Main, receivers, "Missing"), record,
                "No gaze position samples for this action. \"Missing\" isn't in this record. Vector3 actions in " +
                $"this record: {GazePosition}.");
            yield return Case("EyeGaze_RotationActionOfPositions",
                EyeGaze(Main, receivers, rotationAction: GazePosition), record,
                $"No gaze rotation samples for this action. \"{GazePosition}\" records Vector3 values, and this " +
                "needs Quaternion. Are position and rotation swapped? Quaternion actions in this record: " +
                $"{GazeRotation}.");
            yield return Case("EyeGaze_NoReceivers", EyeGaze(Main, new Guid[0]), record,
                "Add at least one receiver to generate.");
            yield return Case("EyeGaze_Complete", EyeGaze(Main, receivers), record, null);

            yield return Case("Interaction_NoRecord", Interaction(new[] { Main }, new Guid[0]), null, NoRecord);
            yield return Case("Interaction_ReversedRange", Interaction(new[] { Main }, new Guid[0], 10, 5), record,
                ReversedRange);
            yield return Case("Interaction_NoInteractors", Interaction(new Guid[0], receivers), record,
                "Add at least one interactor to generate.");
            yield return Case("Interaction_CompleteWithoutInteractables", Interaction(new[] { Main }, new Guid[0]),
                record, null);

            yield return Case("Trajectory_NoRecord", Trajectory(Main, new string[0]), null, NoRecord);
            yield return Case("Trajectory_ReversedRange", Trajectory(Main, new string[0], 10, 5), record,
                ReversedRange);
            yield return Case("Trajectory_NoObject", Trajectory(Guid.Empty, new string[0]), record,
                "Choose an object to generate.");
            yield return Case("Trajectory_Complete", Trajectory(Main, new string[0]), record, null);
        }

        [TestCaseSource(nameof(MissingInputs))]
        public string ParametersTellTheFirstInputMissing(IAnalysisParameters parameters, Record record) =>
            parameters.MissingInput(record);

        // "Label: value", objects by their names in brackets, a placeholder between underscores.
        private static string[] Rows(ResultCard card) => card.Parameters.Select(parameter =>
            $"{parameter.Label}: " + (parameter.Objects != null
                ? $"[{string.Join(", ", parameter.Objects.Select(NameOf))}]"
                : parameter.IsPlaceholder ? $"_{parameter.Text}_" : parameter.Text)).ToArray();

        [Test]
        public void PositionHeatmap_DescribesItsCasterOffsetReceiversAndPeak()
        {
            var parameters = Position(Main, new[] { Ground, Wall }, 0, 19_700_000_000);
            parameters.CasterOffset = new UnityEngine.Vector3(0, 1, 0);
            parameters.IncludeReceiversChildren = true;

            var card = parameters.Describe(19.25f, NameOf);

            Assert.That((card.StartTime, card.EndTime), Is.EqualTo((0ul, 19_700_000_000ul)));
            Assert.That(card.Source, Is.EqualTo("Main → Ground, Wall"));
            Assert.That(card.Outcome, Is.EqualTo("Peak presence time: 19.25 s"));
            Assert.That(card.OutcomeTooltip, Does.StartWith("Accumulated presence time"));
            CollectionAssert.AreEqual(new[]
            {
                "Caster: [Main]",
                $"Caster offset: {new UnityEngine.Vector3(0, 1, 0)}",
                "Receivers: [Ground, Wall]",
                "Include children: Yes"
            }, Rows(card));
        }

        [Test]
        public void EyeGazeHeatmap_DescribesItsGazeSourceReceiversAndSettings_ManyReceiversByTheirCount()
        {
            var parameters = EyeGaze(Main, new[] { Ground, Wall, Roof });

            var card = parameters.Describe(3.5f, null, NameOf);

            Assert.That(card.Source, Is.EqualTo("Main → 3 receivers"));
            Assert.That(card.Outcome, Is.EqualTo("Peak gaze duration: 3.5 s"));
            Assert.That(card.OutcomeTooltip, Does.StartWith("Accumulated gaze duration"));
            CollectionAssert.AreEqual(new[]
            {
                "XR camera: [Main]",
                $"Position action: {GazePosition}",
                $"Rotation action: {GazeRotation}",
                "Gaze relative to: ",
                "Receivers: [Ground, Wall, Roof]",
                "Include children: No",
                "Foveal angle (°): 2.5°",
                "Spread (σ): 4",
                "Sample points: Uniform over surfaces (1000/m²)"
            }, Rows(card));
        }

        [Test]
        public void EyeGazeHeatmap_DescribesTheFrameItsGazeWasReadIn_AndMeshVertices()
        {
            var parameters = EyeGaze(Main, new[] { Ground });
            parameters.SamplePoints = HeatmapSamplePoints.MeshVertices;
            var frame = new EyeGazeFrameReport(EyeGazeCoordinateSystem.World, EyeGazeFrameProvenance.ChosenByUser,
                null);

            var rows = Rows(parameters.Describe(1, frame, NameOf));

            Assert.That(rows, Has.Member("Gaze relative to: World, chosen by the user"));
            Assert.That(rows, Has.Member("Sample points: Mesh vertices"));
        }

        [Test]
        public void InteractionHeatmap_WithoutInteractables_DescribesAllOfThem()
        {
            var card = Interaction(new[] { Main }, new Guid[0]).Describe(7, NameOf);

            Assert.That(card.Source, Is.EqualTo("Main → all interactables"));
            Assert.That(card.Outcome, Is.EqualTo("Max interactions: 7"));
            Assert.That(card.OutcomeTooltip, Is.Null);
            CollectionAssert.AreEqual(new[] { "Interactors: [Main]", "Interactables: All", "Interaction: Select" },
                Rows(card));
        }

        [Test]
        public void InteractionHeatmap_DescribesItsInteractables()
        {
            var card = Interaction(new[] { Main }, new[] { Ground }).Describe(7, NameOf);

            Assert.That(card.Source, Is.EqualTo("Main → Ground"));
            Assert.That(Rows(card), Has.Member("Interactables: [Ground]"));
        }

        [Test]
        public void Trajectory_DescribesItsObjectMarkersAndTolerances()
        {
            var card = Trajectory(Main, new[] { "Start", "End" }).Describe(2, NameOf);

            Assert.That(card.Source, Is.EqualTo("Main"));
            Assert.That(card.Outcome, Is.EqualTo("Segments: 2"));
            CollectionAssert.AreEqual(new[]
            {
                "Object: [Main]",
                "Markers: Start, End",
                "Include rotations: Yes",
                "Teleport tolerance (m): 0.1",
                "Teleport segments: No",
                "Decimation tolerance (m): 0.01"
            }, Rows(card));
        }

        [Test]
        public void Trajectory_WithoutMarkers_SaysNoneAsAPlaceholder()
        {
            var rows = Rows(Trajectory(Main, new string[0]).Describe(1, NameOf));

            Assert.That(rows, Has.Member("Markers: _None_"));
        }
    }
}
