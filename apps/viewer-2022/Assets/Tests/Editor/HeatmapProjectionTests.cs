using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Position;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // Gives the replayed parent of RecordQueriesTests' record a plane facing up, as the mesh player modules give a
    // recorded mesh: identified in the record, or not.
    internal sealed class PlanePlayerModule : PlayerModule
    {
        public static readonly Guid PlaneMesh = Guid.NewGuid();

        public Mesh plane;
        public bool identified = true;

        // A skinned plane gains a vertex at every frame after the first: its baked pose then no longer matches the
        // values made on it.
        public bool skinned;

        // A renderer disabled, as a recorded one can be: no camera draws it.
        public bool disabled;

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
        }

        public override void OnFramePlayed(PlayerContext ctx)
        {
            var parent = ctx.FindTransformOf(ctx.GetReplayInstanceId(RecordQueriesTests.Parent).Value).gameObject;

            if (parent.TryGetComponent<Renderer>(out _))
            {
                if (skinned)
                    plane.vertices = plane.vertices.Append(Vector3.zero).ToArray();
                return;
            }

            if (skinned)
            {
                parent.AddComponent<SkinnedMeshRenderer>().sharedMesh = plane;
            }
            else
            {
                parent.AddComponent<MeshFilter>().sharedMesh = plane;
                parent.AddComponent<MeshRenderer>().enabled = !disabled;
            }

            if (identified)
                ctx.TryAddIdentifierCorrespondence(PlaneMesh, plane.GetInstanceID());
        }
    }

    internal sealed class LookResult : MeshHeatmapResult
    {
        public LookResult(HeatmapSamplePoints samplePoints = HeatmapSamplePoints.UniformOverSurfaces)
            : base("Look time", samplePoints, 4, 1000)
        {
        }
    }

    // A projection heatmap as an addon writes one: it replays the frames and adds each from its point of view, here 1 m
    // above the origin looking down through a perspective lens, for the seconds the frame is held.
    internal sealed class LookDownAnalysis : Analysis<NoParameters, LookResult>
    {
        internal static readonly Matrix4x4 Lens = Matrix4x4.Perspective(60, 1, 0.3f, 1000);
        internal static readonly Pose PointOfView = new(Vector3.up, Quaternion.Euler(90, 0, 0));

        public override string Title => "Look down";

        protected internal override string MissingInput(NoParameters parameters) =>
            base.MissingInput(parameters) ?? HeatmapProjection.CheckSupport(HeatmapSamplePoints.UniformOverSurfaces);

        protected override LookResult NewResult(NoParameters parameters) => new();

        protected override async Task Fill(LookResult result, NoParameters parameters)
        {
            using var projection = new HeatmapProjection();
            projection.Begin(result, parameters.Queries, new[] { RecordQueriesTests.Parent }, false, Lens);
            await parameters.Queries.HeldFrames(frame => projection.Add(frame, PointOfView, frame.Held / 1e9f));
            projection.End();
        }

        protected internal override ResultCard CardOf(LookResult result, Func<Guid, string> nameOf) =>
            new("", "", null, Array.Empty<ResultParameter>());
    }

    // Projection heatmaps over a second of RecordQueriesTests' record, whose parent, at the origin and scaled by 2, a
    // player module gives a plane of 1 m by 1 m facing up: projected on the GPU, as their analyses generate them.
    public class HeatmapProjectionTests
    {
        private const string NoHeat =
            "No heat on any receiver. The caster may never be above them: check the caster and its offset.";

        private string _path;
        private Record _record;
        private GameObject _modules;
        private PlanePlayerModule _planes;
        private Mesh _plane;
        private SpatialValues _result;

        [SetUp]
        public void SetUp()
        {
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            _record = RecordQueriesTests.WriteRecord(_path);
            _modules = RecordQueriesTests.Modules();
            _plane = new Mesh
            {
                vertices = new[]
                {
                    new Vector3(-0.5f, 0, -0.5f), new Vector3(-0.5f, 0, 0.5f), new Vector3(0.5f, 0, 0.5f),
                    new Vector3(0.5f, 0, -0.5f)
                },
                triangles = new[] { 0, 1, 2, 0, 2, 3 }
            };
            _planes = _modules.AddComponent<PlanePlayerModule>();
            _planes.plane = _plane;
        }

        [TearDown]
        public void TearDown()
        {
            if (_result != null)
            {
                // The values' readable copies of the mesh are destroyed at the end of the frame, which edit mode does
                // not allow.
                for (var i = 0; i < _result.MeshValues.Count; i++)
                    LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
                _result.Dispose();
            }

            Object.DestroyImmediate(_modules);
            Object.DestroyImmediate(_plane);
            _record.Dispose();
            File.Delete(_path);
        }

        // The result generated over the record's first second.
        private TResult Generate<TParameters, TResult>(Analysis<TParameters, TResult> analysis,
            TParameters parameters) where TParameters : AnalysisParameters, new() where TResult : SpatialValues
        {
            var result = RecordQueriesTests.Generate(analysis, parameters, _record, _modules, 0, 1_000_000_000);
            _result = result;
            return result;
        }

        // A position heatmap of the parent, its point of view offset from it.
        private PositionHeatmapAnalysisResult Position(Vector3 casterOffset) =>
            Generate(new PositionHeatmapAnalysisModule(), new PositionHeatmapAnalysisModuleParameters
            {
                Caster = RecordQueriesTests.Parent, CasterOffset = casterOffset,
                Receivers = new[] { RecordQueriesTests.Parent }, IncludeChildren = false
            });

        [Test]
        public void APlaneUnderTheCasterForOneSecond_GetsAboutOneAtItsCentre()
        {
            var result = Position(Vector3.up);

            Assert.That(result.MaxValue, Is.EqualTo(1).Within(0.05));
            Assert.That(result.Warnings, Is.Empty);
        }

        [Test]
        public void AnAddonsPointOfView_ProjectsHeat()
        {
            var result = Generate(new LookDownAnalysis(), new NoParameters());

            Assert.That(result.MaxValue, Is.EqualTo(1).Within(0.05));
            Assert.That(result.Warnings, Is.Empty);
        }

        // Adds the first frame only, held 10 ns, from the look down analysis' point of view.
        private void AddFirstFrame(LookResult result, float amount)
        {
            _result = result;
            using var projection = new HeatmapProjection();
            using var queries = new RecordQueries(_record, null, _modules.transform, 0, 1_000_000_000);
            var added = false;

            projection.Begin(result, queries, new[] { RecordQueriesTests.Parent }, false, LookDownAnalysis.Lens);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
            {
                if (added)
                    return;
                projection.Add(frame, LookDownAnalysis.PointOfView, amount);
                added = true;
            }));
            projection.End();
        }

        [Test]
        public void OneFrameAdded_GetsItsAmountAtTheCentre()
        {
            var result = new LookResult();

            // The amount added, not the time held, is what the centre gets.
            AddFirstFrame(result, 0.5f);

            Assert.That(result.MaxValue, Is.EqualTo(0.5).Within(5).Percent);
            Assert.That(result.Warnings, Is.Empty);
        }

        [Test]
        public void OneFrameAddedAtTheVertices_GivesTheCentreVertexItsAmount()
        {
            // A vertex at the centre of the plane, under the point of view, which does not see the corners.
            _plane.vertices = _plane.vertices.Append(Vector3.zero).ToArray();
            _plane.triangles = new[] { 0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4 };
            var result = new LookResult(HeatmapSamplePoints.MeshVertices);

            AddFirstFrame(result, 0.5f);

            Assert.That(result.MaxValue, Is.EqualTo(0.5).Within(1e-6));
            Assert.That(result.Warnings, Is.Empty);
        }

        [Test]
        public void AReceiverTheCameraDoesNotDraw_IsNotProjectedOn()
        {
            _planes.disabled = true;
            var result = new LookResult();

            AddFirstFrame(result, 0.5f);

            Assert.That(result.MeshValues, Is.Empty);
        }

        // The child, no receiver, gets a recorded plane as large as the parent's, half a metre above or below it.
        [TestCase(0.5f, ExpectedResult = true)]
        [TestCase(-0.5f, ExpectedResult = false)]
        public bool AnObjectThatIsNoReceiver_HidesTheReceiverBehindIt(float height)
        {
            _record.Ids.Declare(new ComponentDeclaration
                { Id = 10, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = 2 } });
            // In the child's space: at 2 along x in the parent, scaled by 2.
            var wall = new Mesh
            {
                vertices = _plane.vertices.Select(v => v + new Vector3(-1, height / 2, 0)).ToArray(),
                triangles = _plane.triangles
            };
            var walls = _modules.AddComponent<RecordedPlanesPlayerModule>();
            walls.plane = wall;
            walls.renderers = new uint[] { 10 };
            var result = new LookResult();

            AddFirstFrame(result, 0.5f);

            Object.DestroyImmediate(wall);
            return result.IsEmpty;
        }

        [Test]
        public void APointOfViewThatSeesNoReceiver_LeavesNoHeat_WithAWarning()
        {
            // Under the plane, looking away from it.
            var result = Position(Vector3.down);

            Assert.That(result.IsEmpty, Is.True);
            Assert.That(result.Warnings, Is.EqualTo(new[] { NoHeat }));
        }

        [Test]
        public void AReceiverOfAMeshTheRecordDoesNotIdentify_IsWarnedOfOnce()
        {
            _planes.identified = false;

            var result = Position(Vector3.up);

            Assert.That(result.Warnings, Is.EqualTo(new[]
            {
                "'Parent' got no heat: its mesh has no identifier in the record, e.g. one combined by static batching.",
                NoHeat
            }));
        }

        [Test]
        public void ASkinnedReceiverWhosePoseNoLongerMatches_IsSkipped_AndWarnedOfOnce()
        {
            _planes.skinned = true;
            var skipped = new List<string>();
            void Collect(string message, string stackTrace, LogType type)
            {
                if (type == LogType.Warning && message.Contains("Skinned receiver"))
                    skipped.Add(message);
            }

            // Unity stops drawing a skinned mesh changed under its renderer, and says so; and edit mode does not allow
            // destroying its baked pose at the end of the frame.
            LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived += Collect;
            PositionHeatmapAnalysisResult result;
            try
            {
                result = Position(Vector3.up);
            }
            finally
            {
                Application.logMessageReceived -= Collect;
            }

            Assert.That(skipped, Has.Count.EqualTo(1));
            StringAssert.Contains("'Parent' was skipped for the rest of the generation: its baked pose does not match",
                skipped[0]);
            // Projected on at the first frame only, held 10 ns.
            Assert.That(result.MaxValue, Is.GreaterThan(0).And.LessThan(1e-6));
        }
    }
}
