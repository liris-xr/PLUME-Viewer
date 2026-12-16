using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Position;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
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
                parent.AddComponent<MeshRenderer>();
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
    internal sealed class LookDownAnalysis : AnalysisModule<LookResult, WordParameters>
    {
        internal static readonly Matrix4x4 Lens = Matrix4x4.Perspective(60, 1, 0.3f, 1000);
        internal static readonly Pose PointOfView = new(Vector3.up, Quaternion.Euler(90, 0, 0));

        private HeatmapProjection _projection;

        public override string Title => "Look down";

        protected internal override string OptionsPath => "word_options";

        private HeatmapProjection Projection => _projection ??= new HeatmapProjection(gameObject);

        protected internal override void SetUpOptions(VisualElement options)
        {
        }

        protected internal override WordParameters ReadParameters() => new() { Word = Title };

        protected internal override string MissingInput(WordParameters parameters) =>
            base.MissingInput(parameters) ?? Projection.CheckSupport(HeatmapSamplePoints.UniformOverSurfaces);

        protected override LookResult NewResult(WordParameters parameters) => new();

        protected override IEnumerator Fill(LookResult result, WordParameters parameters)
        {
            Projection.Begin(result, Queries, new[] { RecordQueriesTests.Parent }, false, Lens);
            yield return Queries.HeldFrames(frame => Projection.Add(frame, PointOfView, frame.Held / 1e9f));
            Projection.End();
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
        private GameObject _host;
        private MeshValuesResult _result;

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
            _host = new GameObject("Analysis");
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

            // Released once the analysis is destroyed, which edit mode does not tell it.
            if (_host.TryGetComponent<Camera>(out var camera))
                camera.targetTexture.Release();

            Object.DestroyImmediate(_host);
            Object.DestroyImmediate(_modules);
            Object.DestroyImmediate(_plane);
            _record.Dispose();
            File.Delete(_path);
        }

        // The result generated over the record's first second, completed.
        private TResult Generate<TResult, TParameters>(AnalysisModule<TResult, TParameters> analysis,
            TParameters parameters) where TResult : MeshValuesResult where TParameters : IAnalysisParameters
        {
            TResult result = null;
            analysis.GeneratingResultChanged += () => result ??= analysis.GeneratingResult;
            RecordQueriesTests.Run(analysis.RunGeneration(analysis.GenerationOf(parameters,
                new RecordQueries(_record, null, _modules.transform, 0, 1_000_000_000))));

            Assert.That(analysis.LastGenerationCompleted, Is.True, analysis.GenerationMessage?.Text);
            _result = result;
            return result;
        }

        // A position heatmap of the parent, its point of view offset from it.
        private PositionHeatmapAnalysisResult Position(Vector3 casterOffset) =>
            Generate(_host.AddComponent<PositionHeatmapAnalysisModule>(), new PositionHeatmapAnalysisModuleParameters
            {
                CasterIdentifier = RecordQueriesTests.Parent, CasterOffset = casterOffset,
                ReceiversIdentifiers = new[] { RecordQueriesTests.Parent }, NSigmas = 4, SamplesPerSquareMeter = 1000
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
            var result = Generate(_host.AddComponent<LookDownAnalysis>(), new WordParameters { Word = "Look down" });

            Assert.That(result.MaxValue, Is.EqualTo(1).Within(0.05));
            Assert.That(result.Warnings, Is.Empty);
        }

        // Adds the first frame only, held 10 ns, from the look down analysis' point of view.
        private void AddFirstFrame(LookResult result, float amount)
        {
            _result = result;
            var projection = new HeatmapProjection(_host);
            var queries = new RecordQueries(_record, null, _modules.transform, 0, 1_000_000_000);
            var added = false;

            projection.Begin(result, queries, new[] { RecordQueriesTests.Parent }, false, LookDownAnalysis.Lens);
            RecordQueriesTests.Run(queries.HeldFrames(frame =>
            {
                if (added)
                    return;
                projection.Add(frame, LookDownAnalysis.PointOfView, amount);
                added = true;
            }));
            projection.End();
            queries.Dispose();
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
