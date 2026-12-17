using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Viewer.Analyses.Position;
using Liris.SymbolicFormulas;
using PLUME.Viewer.Player;
using PLUME.Viewer;
using UnityEngine;
using UnityEngine.TestTools;
using static Liris.SymbolicFormulas.SymbolicMath;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // Gives the replayed parent of RecordQueriesTests' record a plane facing up, as the mesh player modules give a
    // recorded mesh: identified in the record, or not. Its renderer is one of the replay's components, as a recorded
    // one is.
    internal sealed class PlanePlayerModule : PlayerModule
    {
        public static readonly Guid PlaneMesh = Guid.NewGuid();

        // The parent's renderer, as the record declares it.
        private const uint RendererId = 20;

        public Mesh plane;
        public bool identified = true;

        // A plane skinned to "Bone", a bone under the parent at its place: its root bone, or none.
        public bool skinned;
        public bool rootBone;

        // A plane that gains a vertex at every frame after the first: its vertices then no longer match the values
        // made on it.
        public bool growing;

        // A line renderer in place of the plane, which Unity rebuilds at every frame.
        public bool line;

        // A renderer disabled, as a recorded one can be: no camera draws it.
        public bool disabled;

        // The parent's scale in place of the record's, unless zero.
        public Vector3 scale;

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
        }

        public override void OnFramePlayed(PlayerContext ctx)
        {
            var parent = ctx.FindTransformOf(ctx.GetReplayInstanceId(RecordQueriesTests.Parent).Value).gameObject;
            if (scale != Vector3.zero)
                parent.transform.localScale = scale;

            if (parent.TryGetComponent<Renderer>(out _))
            {
                if (growing)
                    plane.vertices = plane.vertices.Append(Vector3.zero).ToArray();
                return;
            }

            if (line)
            {
                parent.AddComponent<LineRenderer>();
            }
            else if (skinned)
            {
                var bone = new GameObject("Bone").transform;
                bone.SetParent(parent.transform, false);
                plane.boneWeights = Enumerable.Repeat(new BoneWeight { weight0 = 1 }, plane.vertexCount).ToArray();
                plane.bindposes = new[] { Matrix4x4.identity };
                var skinnedMeshRenderer = parent.AddComponent<SkinnedMeshRenderer>();
                skinnedMeshRenderer.bones = new[] { bone };
                skinnedMeshRenderer.rootBone = rootBone ? bone : null;
                skinnedMeshRenderer.sharedMesh = plane;
            }
            else
            {
                parent.AddComponent<MeshFilter>().sharedMesh = plane;
                parent.AddComponent<MeshRenderer>().enabled = !disabled;
            }

            ctx.Ids.Declare(new ComponentDeclaration
                { Id = RendererId, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = 1 } });
            ctx.GetOrCreateComponentByIdentifier(new ComponentIdentifier { Id = RendererId }, typeof(Renderer));

            if (identified)
                ctx.TryAddIdentifierCorrespondence(PlaneMesh, plane.GetInstanceID());
        }
    }

    internal sealed class LookParameters : AnalysisParameters
    {
        public Record Record;
        public TimeRange Range;
    }

    internal sealed class LookResult : AnalysisResult
    {
        [Unit("s")]
        public readonly SpatialValues LookDuration;

        public LookResult(SpatialValues lookDuration) => LookDuration = lookDuration;
    }

    // A projection heatmap as an addon writes one: it replays the frames and adds each on the parent from its point of
    // view, here 1 m above the origin looking down through a perspective lens, for the seconds the frame is held.
    internal sealed class LookDownAnalysis : Analysis<LookParameters, LookResult>
    {
        internal static readonly Matrix4x4 Lens = Matrix4x4.Perspective(60, 1, 0.3f, 1000);
        internal static readonly Pose PointOfView = new(Vector3.up, Quaternion.Euler(90, 0, 0));
        internal static readonly Projection LookingDown = Projection.FromLens(PointOfView, Lens);

        public override string Title => "Look down";

        // The amount the built-in heatmaps add: amount times the Gaussian falloff of 4 sigmas from the centre of the
        // image, at its edge beyond it.
        internal static Func<ProjectionSample, SymbolicFloat> Amount(double amount) =>
            sample => amount * Falloff.Gaussian(Saturate(Length(sample.ProjectedPosition)));

        // Values on the parent's mesh.
        internal static SpatialValues OnParent(SurfaceSampler sampler = null) => new(
            sampler ?? new TriangleGridSampler(), new[] { new RecordedObject<Renderer>(RecordQueriesTests.Parent) });

        public override async Task<LookResult> Generate(LookParameters parameters)
        {
            var lookDuration = OnParent();
            await foreach (var frame in parameters.Record.ReplayFramesAsync(parameters.Range))
                lookDuration.Add(frame, LookingDown, Amount(frame.Duration));
            return new LookResult(lookDuration);
        }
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
                for (var i = 0; i < ((SampleValues)_result.Store).MeshValues.Count; i++)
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
            TParameters parameters) where TParameters : AnalysisParameters, new() where TResult : AnalysisResult
        {
            var result = RecordQueriesTests.Generate(analysis, parameters, _record, _modules, 0, 1_000_000_000);
            _result = (SpatialValues)result.DataSets[0];
            return result;
        }

        private static RecordedObjectSet<Renderer> ParentRenderer =>
            RecordedObjectSet.Only(new RecordedObject<Renderer>(RecordQueriesTests.Parent));

        // A position heatmap over the parent, of the late object at the origin from 20 on, its point of view offset
        // from it: not of the parent, which the heatmap hides as its caster.
        private PositionHeatmapResult Position(Vector3 casterOffset) =>
            Generate(new PositionHeatmap(), new PositionHeatmapParameters
            {
                Caster = new RecordedObject<Transform>(RecordQueriesTests.Late), CasterOffset = casterOffset,
                Receivers = ParentRenderer
            });

        [Test]
        public void APlaneUnderTheCasterForOneSecond_GetsAboutOneAtItsCentre()
        {
            var result = Position(Vector3.up);

            Assert.That(result.PresenceDuration.Max(), Is.EqualTo(1).Within(0.05));
            Assert.That(result.Warnings, Is.Empty);
        }

        [Test]
        public void AnAddonsPointOfView_ProjectsHeat()
        {
            var result = Generate(new LookDownAnalysis(), new LookParameters());

            Assert.That(result.LookDuration.Max(), Is.EqualTo(1).Within(0.05));
            Assert.That(result.Warnings, Is.Empty);
        }

        // Adds the first frame only, held 10 ns, from the look down analysis' point of view.
        private void AddFirstFrame(SpatialValues values, float amount) => AddFirstFrame(values,
            frame => values.Add(frame, LookDownAnalysis.LookingDown, LookDownAnalysis.Amount(amount)));

        // Adds the first frame only, as add does, as a generation replaying the record.
        private void AddFirstFrame(SpatialValues values, Action<Viewer.Frame> add)
        {
            _result = values;
            using var queries = new RecordQueries(_record, null, _modules.transform, new TimeRange(0, 1));
            var added = false;

            _record.Generation = queries;
            try
            {
                RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
                {
                    if (added)
                        return;
                    add(frame);
                    added = true;
                }));
            }
            finally
            {
                _record.Generation = null;
            }
        }

        // The values at the vertices of the plane once the first frame is added, for 1.
        private (Vector3 Position, float Value)[] FirstFrameVertexValues()
        {
            var result = LookDownAnalysis.OnParent(new VertexSampler());
            AddFirstFrame(result, 1);
            var points = ((SampleValues)result.Store).MeshValues.Values.Single().ReadPoints();

            LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
            result.Dispose();
            _result = null;
            return points;
        }

        [Test]
        public void OneFrameAdded_GetsItsAmountAtTheCentre()
        {
            var result = LookDownAnalysis.OnParent();

            // The amount added, not the time held, is what the centre gets.
            AddFirstFrame(result, 0.5f);

            Assert.That(result.Max(), Is.EqualTo(0.5).Within(5).Percent);
            Assert.That(result.Warnings, Is.Empty);
        }

        [Test]
        public void OneFrameAddedAtTheVertices_GivesTheCentreVertexItsAmount()
        {
            // A vertex at the centre of the plane, under the point of view, which does not see the corners.
            _plane.vertices = _plane.vertices.Append(Vector3.zero).ToArray();
            _plane.triangles = new[] { 0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4 };
            var result = LookDownAnalysis.OnParent(new VertexSampler());

            AddFirstFrame(result, 0.5f);

            Assert.That(result.Max(), Is.EqualTo(0.5).Within(1e-6));
            Assert.That(result.Warnings, Is.Empty);
        }

        [Test]
        public void AReceiverTheCameraDoesNotDraw_IsNotProjectedOn()
        {
            _planes.disabled = true;
            var result = LookDownAnalysis.OnParent();

            AddFirstFrame(result, 0.5f);

            Assert.That(((SampleValues)result.Store).MeshValues, Is.Empty);
        }

        // Gives the child, no receiver, a recorded plane as large as the parent's, at that height above it at the first
        // frame, then 2 m further along x at each frame, as the child.
        private Mesh AddWall(float height, PipelineSmokeTests.Hiding hiding)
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
            walls.hiding = hiding;
            return wall;
        }

        // The child's plane half a metre above or below the parent's, hidden in the frame or not.
        [TestCase(0.5f, PipelineSmokeTests.Hiding.None, false, ExpectedResult = true)]
        [TestCase(-0.5f, PipelineSmokeTests.Hiding.None, false, ExpectedResult = false)]
        [TestCase(0.5f, PipelineSmokeTests.Hiding.None, true, ExpectedResult = false)]
        public bool AnObjectThatIsNoReceiver_HidesTheReceiverBehindIt(float height, PipelineSmokeTests.Hiding hiding,
            bool hiddenInFrame)
        {
            var wall = AddWall(height, hiding);
            var result = LookDownAnalysis.OnParent();

            AddFirstFrame(result, frame =>
            {
                if (hiddenInFrame)
                    frame.Hide(RecordQueriesTests.ChildObject);
                result.Add(frame, LookDownAnalysis.LookingDown, LookDownAnalysis.Amount(0.5f));
            });

            Object.DestroyImmediate(wall);
            return result.IsEmpty;
        }

        [Test]
        public void AReceiverHiddenInTheFrame_GetsNoValue()
        {
            var result = LookDownAnalysis.OnParent();

            AddFirstFrame(result, frame =>
            {
                frame.Hide(RecordQueriesTests.ParentObject);
                result.Add(frame, LookDownAnalysis.LookingDown, LookDownAnalysis.Amount(0.5f));
            });

            Assert.That(((SampleValues)result.Store).MeshValues, Is.Empty);
        }

        [Test]
        public void APositionHeatmap_IsNotShadowedByItsCaster()
        {
            // The child's plane half a metre above the parent's at the first frame, the caster's point of view above
            // them then, and above the child's plane only afterwards.
            var wall = AddWall(0.5f, PipelineSmokeTests.Hiding.None);

            var result = Generate(new PositionHeatmap(), new PositionHeatmapParameters
            {
                Caster = new RecordedObject<Transform>(RecordQueriesTests.Child), CasterOffset = new Vector3(-2, 1, 0),
                Receivers = ParentRenderer
            });

            Object.DestroyImmediate(wall);
            Assert.That(result.IsEmpty, Is.False);
        }

        [Test]
        public void APositionHeatmap_LeavesOutTheObjectsItIgnores_FromItsValuesAndItsViews()
        {
            // The plane under the caster, both a receiver and ignored.
            var result = Generate(new PositionHeatmap(), new PositionHeatmapParameters
            {
                Caster = new RecordedObject<Transform>(RecordQueriesTests.Late), CasterOffset = Vector3.up,
                Receivers = ParentRenderer,
                Ignored = new[] { RecordQueriesTests.ParentObject }
            });

            Assert.That(((SampleValues)result.PresenceDuration.Store).MeshValues, Is.Empty);
            // Its views draw it neither, e.g. a vignette in front of the camera would cover them.
            Assert.That(result.PresenceDuration.Hidden, Has.Member(RecordQueriesTests.ParentObject.Guid));
            // Its caster, hidden from its projections only, is still drawn in its views.
            Assert.That(result.PresenceDuration.Hidden, Has.No.Member(RecordQueriesTests.Late));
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
                "'Parent' got no values: its mesh has no identifier in the record, e.g. one combined by static batching.",
                NoHeat
            }));
        }

        // Makes the plane a grid of 9 by 9 vertices 0.1 above the parent, under the point of view.
        private void UseGrid()
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            for (var row = 0; row < 9; row++)
            for (var column = 0; column < 9; column++)
            {
                vertices.Add(new Vector3(column / 8f - 0.5f, 0.1f, row / 8f - 0.5f));
                if (row == 8 || column == 8)
                    continue;

                var corner = row * 9 + column;
                triangles.AddRange(new[] { corner, corner + 9, corner + 10, corner, corner + 10, corner + 1 });
            }

            _plane.SetVertices(vertices);
            _plane.SetTriangles(triangles, 0);
        }

        // What a point of the world in view of the look down analysis gets for 1, as SurfaceSamples.cginc adds it: the
        // falloff at its distance from the centre of the image, none at the edge of its 4 sigmas.
        private static float ExpectedValue(Vector3 world)
        {
            var pointOfView = LookDownAnalysis.PointOfView;
            var view = Matrix4x4.Scale(new Vector3(1, 1, -1)) *
                       Matrix4x4.TRS(pointOfView.position, pointOfView.rotation, Vector3.one).inverse;
            var clip = LookDownAnalysis.Lens * view * new Vector4(world.x, world.y, world.z, 1);
            var image = new Vector2(clip.x, clip.y) / clip.w;
            if (Mathf.Abs(image.x) > 1 || Mathf.Abs(image.y) > 1)
                return 0;

            var u = Mathf.Min(image.magnitude, 1) * 4;
            var falloff = Mathf.Exp(-0.5f * u * u);
            return falloff / Mathf.Sqrt(2 * Mathf.PI) <= 0.0009f ? 0 : falloff;
        }

        [Test]
        public void AMeshReceiver_GetsAtEachVertexTheFalloffAtItsPlaceInTheImage()
        {
            UseGrid();

            var values = FirstFrameVertexValues();

            // The parent at the origin, scaled by 2.
            Assert.That(values.Count(point => point.Value > 0), Is.GreaterThan(1));
            Assert.That(values.Select(point => point.Value),
                Is.EqualTo(values.Select(point => ExpectedValue(point.Position * 2))).Within(1e-4));
        }

        [Test]
        public void ALineRendererReceiver_IsWarnedOf_AsUnityRebuildsItAtEveryFrame()
        {
            _planes.line = true;

            var result = Position(Vector3.up);

            Assert.That(result.Warnings, Is.EqualTo(new[]
            {
                "'Parent' got no values: its LineRenderer is rebuilt at every frame, so values cannot stay on it.",
                NoHeat
            }));
        }

        // The grid's depth changes with the parent's scale: a pose or a draw that scales it twice puts it at another
        // depth, which hides it.
        [TestCase(false, 2, 2, 2)]
        [TestCase(true, 2, 2, 2)]
        [TestCase(false, 1, 0.5f, 0.5f)]
        [TestCase(true, 1, 0.5f, 0.5f)]
        public void AScaledSkinnedReceiver_GetsTheValuesOfThePlaneNotSkinned(bool rootBone, float x, float y, float z)
        {
            UseGrid();
            _planes.scale = new Vector3(x, y, z);
            _planes.rootBone = rootBone;

            var notSkinned = FirstFrameVertexValues();
            _planes.skinned = true;
            var skinned = FirstFrameVertexValues();

            Assert.That(notSkinned.Count(point => point.Value > 0), Is.GreaterThan(1));
            Assert.That(skinned.Select(point => point.Value),
                Is.EqualTo(notSkinned.Select(point => point.Value)).Within(1e-5));
        }

        [Test]
        public void ASkinnedReceiver_IsProjectedOnInItsPoseAtTheAdd()
        {
            // A vertex at the centre of the plane, under the point of view once its bone is back at its place.
            _plane.vertices = _plane.vertices.Append(Vector3.zero).ToArray();
            _plane.triangles = new[] { 0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4 };
            _planes.skinned = true;
            var result = LookDownAnalysis.OnParent(new VertexSampler());

            AddFirstFrame(result, frame =>
            {
                // Drawn once with the bone moved: a pose left from that draw has no vertex at the centre.
                var bone = frame.ObjectOf(RecordQueriesTests.Parent).transform.Find("Bone");
                bone.localPosition = new Vector3(0.1f, 0, 0);
                result.Add(frame, LookDownAnalysis.LookingDown, LookDownAnalysis.Amount(0));
                bone.localPosition = Vector3.zero;
                result.Add(frame, LookDownAnalysis.LookingDown, LookDownAnalysis.Amount(0.5f));
            });

            Assert.That(result.Max(), Is.EqualTo(0.5).Within(1e-6));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AReceiverWhoseVerticesNoLongerMatch_IsSkipped_AndWarnedOfOnce(bool skinned)
        {
            _planes.skinned = skinned;
            _planes.growing = true;
            var skipped = new List<string>();
            void Collect(string message, string stackTrace, LogType type)
            {
                if (type == LogType.Warning && message.Contains("was skipped for the rest of the generation"))
                    skipped.Add(message);
            }

            // Unity stops drawing a skinned mesh changed under its renderer, and says so.
            LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived += Collect;
            // From the first frame on, before the plane changes.
            LookResult result;
            try
            {
                result = Generate(new LookDownAnalysis(), new LookParameters());
            }
            finally
            {
                Application.logMessageReceived -= Collect;
            }

            Assert.That(skipped, Has.Count.EqualTo(1));
            StringAssert.Contains("'Parent' was skipped for the rest of the generation: its vertices no longer match",
                skipped[0]);
            // Projected on at the first frame only, held 10 ns.
            Assert.That(result.LookDuration.Max(), Is.GreaterThan(0).And.LessThan(1e-6));
        }
    }
}
