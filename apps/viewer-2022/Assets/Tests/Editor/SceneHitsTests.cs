using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using PLUME.Viewer.Player.Module.Unity.UI;
using PLUME.Viewer.Visualizers;
using PLUME.Viewer;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using CanvasUpdate = PLUME.Sample.Unity.UI.CanvasUpdate;
using Frame = PLUME.Viewer.Frame;
using Object = UnityEngine.Object;
using RecordedRenderMode = PLUME.Sample.Unity.UI.RenderMode;

namespace PLUME.Tests
{
    // Gives objects a plane facing up, as the mesh player modules give a recorded mesh: its renderer is one of the
    // replay's components, by the identifier the record declares for it.
    internal sealed class RecordedPlanesPlayerModule : PlayerModule
    {
        public Mesh plane;
        public uint[] renderers;
        public PipelineSmokeTests.Hiding hiding;

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
        }

        public override void OnFramePlayed(PlayerContext ctx)
        {
            foreach (var id in renderers)
            {
                var r = ctx.GetOrCreateComponentByIdentifier<MeshRenderer>(new ComponentIdentifier { Id = id });
                if (r.TryGetComponent<MeshFilter>(out _))
                    continue;

                r.gameObject.AddComponent<MeshFilter>().sharedMesh = plane;
                PipelineSmokeTests.Hide(r, hiding);
            }
        }
    }

    // What a point of view, e.g. the gaze, hits, read back from the GPU, on RecordQueriesTests' record: its parent, at
    // the origin and scaled by 2, and its child, moving 1 along x in the parent every frame, each get a plane of 1 m by
    // 1 m facing up.
    public class SceneHitsTests
    {
        private const string GazePosition = "Gaze position";
        private const string GazeRotation = "Gaze rotation";

        private static readonly Quaternion Down = Quaternion.Euler(90, 0, 0);
        private static readonly Guid Panel = Guid.NewGuid();
        private static readonly Guid XRCamera = Guid.NewGuid();
        private static readonly Guid Vignette = Guid.NewGuid();
        private static readonly Matrix4x4 Lens = GazeSource.Lens(2.5f, 0.3f);

        private string _path;
        private Record _record;
        private GameObject _modules;
        private Mesh _plane;
        private VisibilityBuffer _hits;
        private readonly List<RecordQueries> _queries = new();

        // The viewer's, as the player owns them.
        private HiddenObjects _hiddenObjects;

        [SetUp]
        public void SetUp()
        {
            _hiddenObjects = new HiddenObjects(() => null);
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            _record = RecordQueriesTests.WriteRecord(_path);
            // The renderers of the parent and of the child.
            _record.Ids.Declare(new ComponentDeclaration
                { Id = 10, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = 1 } });
            _record.Ids.Declare(new ComponentDeclaration
                { Id = 11, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = 2 } });
            // The gaze's XR camera, and a vignette with a renderer of its own, drawn in the tests that ask for it.
            foreach (var (id, guid) in new[] { (5u, XRCamera), (6u, Vignette) })
            {
                var transform = Guid.NewGuid().ToString();
                _record.Ids.Declare(new GameObjectDeclaration
                    { Id = id, Guid = guid.ToString(), TransformGuid = transform });
                _record.Ids.Declare(new ComponentDeclaration
                    { Id = id, Guid = transform, GameObject = new GameObjectIdentifier { Id = id } });
            }

            _record.Ids.Declare(new ComponentDeclaration
                { Id = 16, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = 6 } });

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
            var planes = _modules.AddComponent<RecordedPlanesPlayerModule>();
            planes.plane = _plane;
            planes.renderers = new uint[] { 10, 11 };
            _hits = new VisibilityBuffer(GazeSource.Resolution);
        }

        [TearDown]
        public void TearDown()
        {
            _hiddenObjects.Dispose();
            _hits.Dispose();

            foreach (var queries in _queries)
                queries.Dispose();
            _queries.Clear();
            Object.DestroyImmediate(_modules);
            Object.DestroyImmediate(_plane);
            _record.Dispose();
            File.Delete(_path);
        }

        private RecordQueries Queries(ulong start, ulong end)
        {
            var queries = new RecordQueries(_record, null, _modules.transform, TimeRange.FromNanoseconds(start, end));
            _queries.Add(queries);
            return queries;
        }

        // Looking from there, in the world, from that time on: from the eye tracker's update that long before.
        private void Gaze(ulong time, Vector3 position, Quaternion rotation, ulong deviceUpdateAge = 0)
        {
            _record.AddInputActionSample(new RawSample<InputAction>(time, new InputAction
            {
                Name = GazePosition, Phase = InputActionPhase.Performed, DeviceUpdateAge = deviceUpdateAge,
                Vector3 = new PLUME.Sample.Common.Vector3 { X = position.x, Y = position.y, Z = position.z }
            }));
            _record.AddInputActionSample(new RawSample<InputAction>(time, new InputAction
            {
                Name = GazeRotation, Phase = InputActionPhase.Performed, DeviceUpdateAge = deviceUpdateAge,
                Quaternion = new PLUME.Sample.Common.Quaternion
                    { X = rotation.x, Y = rotation.y, Z = rotation.z, W = rotation.w }
            }));
        }

        // What the gaze hits at each frame held in [start, end], in order: its XR camera an object of its own, with a
        // camera drawing those layers from that near plane, each frame set up first; read once all are drawn when
        // later.
        private List<PickHit?> GazeHits(ulong start, ulong end, Action<Viewer.Frame> setUp = null, float near = 0.3f,
            int cullingMask = ~0, bool cameraObjectsSeen = false, bool later = false)
        {
            var gaze = new GazeSource(_record, XRCamera, GazePosition, GazeRotation, EyeGazeCoordinateSystem.World,
                cameraObjectsSeen: cameraObjectsSeen);
            var hits = new List<Task<PickHit?>>();
            var queries = Queries(start, end);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
            {
                var xrCamera = frame.Context.GetOrCreateTransformByIdentifier(new ComponentIdentifier { Id = 5 })
                    .gameObject;
                if (!xrCamera.TryGetComponent<Camera>(out var camera))
                    camera = xrCamera.AddComponent<Camera>();
                camera.nearClipPlane = near;
                camera.cullingMask = cullingMask;
                setUp?.Invoke(frame);
                hits.Add(gaze.At(frame) is not { } eye ? Task.FromResult<PickHit?>(null)
                    : later ? gaze.PickAsync(frame, eye.Pose)
                    : Task.FromResult(gaze.Pick(frame, eye.Pose)));
            }));
            AsyncGPUReadback.WaitAllRequests();
            Assert.That(hits.All(hit => hit.IsCompleted), "every pick read");
            return hits.Select(hit => hit.Result).ToList();
        }

        [Test]
        public void TheGazeServed_IsWhatTheResultTells_SampleBySample()
        {
            Gaze(5, Vector3.up, Down);
            Gaze(12, Vector3.up, Down);
            Gaze(25, new Vector3(8, 1, 0), Down);
            var gaze = new GazeSource(_record, RecordQueriesTests.Child, GazePosition, GazeRotation,
                EyeGazeCoordinateSystem.World).Serving();
            var served = new List<GazeSample>();

            var queries = Queries(10, 35);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
            {
                var xrCamera = frame.ObjectOf(RecordQueriesTests.ChildObject);
                if (!xrCamera.TryGetComponent<Camera>(out _))
                    xrCamera.AddComponent<Camera>();
                served.AddRange(gaze.SamplesIn(frame));
            }));

            // Those sampled in the range, each held until the next or its frame's end; before each frame's first, the
            // one held from before: the whole range, 25 ns.
            Assert.That(served.Select(sample => sample.Time),
                Is.EqualTo(new[] { TimeRange.ToSeconds(12), TimeRange.ToSeconds(25) }));
            // The one at 12 reports the gaze held since 5 again: kept, told.
            Assert.That(served.Select(sample => sample.Repeats), Is.EqualTo(new[] { true, false }));
            Assert.That(gaze.Served.Used, Is.EqualTo(25));
            Assert.That(gaze.Served.Total, Is.EqualTo(25));
            Assert.That(gaze.Unusable(TimeRange.FromNanoseconds(10, 35)), Is.Null);
        }

        [Test]
        public void TheGazeReportedAgain_IsLeftOut_EachSampleAtItsDeviceUpdate()
        {
            Gaze(5, Vector3.up, Down);
            // The update at 5 reported again, e.g. as the head is updated before rendering.
            Gaze(12, Vector3.up, Down, deviceUpdateAge: 7);
            Gaze(25, new Vector3(8, 1, 0), Down);
            // A new update at 28, of the same gaze, reported at 30.
            Gaze(30, new Vector3(8, 1, 0), Down, deviceUpdateAge: 2);
            var gaze = new GazeSource(_record, RecordQueriesTests.Child, GazePosition, GazeRotation,
                EyeGazeCoordinateSystem.World).Serving();
            var served = new List<GazeSample>();

            var queries = Queries(10, 35);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
            {
                var xrCamera = frame.ObjectOf(RecordQueriesTests.ChildObject);
                if (!xrCamera.TryGetComponent<Camera>(out _))
                    xrCamera.AddComponent<Camera>();
                served.AddRange(gaze.SamplesIn(frame));
            }));

            Assert.That(served.Select(sample => sample.Time),
                Is.EqualTo(new[] { TimeRange.ToSeconds(25), TimeRange.ToSeconds(28) }));
            Assert.That(served.Select(sample => sample.Repeats), Is.All.False);
            // The update at 5, held from before the range and through the re-report: the whole range still.
            Assert.That((gaze.Served.Used, gaze.Served.Total), Is.EqualTo((25UL, 25UL)));
        }

        // As the eye gaze heatmap's report tells it frame by frame: here, 12 ns of 35 before the first sample.
        [Test]
        public void TheGazeServedSampleBySample_TellsTheTimeBeforeTheFirstSample_LeftOut()
        {
            Gaze(12, Vector3.up, Down);
            var gaze = new GazeSource(_record, RecordQueriesTests.Child, GazePosition, GazeRotation,
                EyeGazeCoordinateSystem.World).Serving();

            var queries = Queries(0, 35);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
            {
                var xrCamera = frame.ObjectOf(RecordQueriesTests.ChildObject);
                if (!xrCamera.TryGetComponent<Camera>(out _))
                    xrCamera.AddComponent<Camera>();
                gaze.SamplesIn(frame);
            }));

            Assert.That((gaze.Served.Used, gaze.Served.Total), Is.EqualTo((23UL, 35UL)));
            StringAssert.StartsWith("34% excluded: no gaze sampled yet", gaze.Served.DescribeExclusions());
        }

        // Casts a ray in the frame held, on the layers of the mask.
        private delegate void Cast(Ray ray, int layerMask = ~0);

        // What the rays each frame held in [start, end] casts hit, in order, read while it is held.
        private List<PickHit?> Raycasts(ulong start, ulong end, Action<Viewer.Frame, Cast> cast)
        {
            var hits = new List<PickHit?>();
            var queries = Queries(start, end);
            RecordQueriesTests.Run(queries,
                queries.HeldFrames(frame => cast(frame, (ray, layerMask) => hits.Add(frame.Pick(ray, layerMask)))));
            return hits;
        }

        [Test]
        public void TheGaze_HitsTheObjectAtItsCentre_OrNothing()
        {
            var hits = new List<PickHit?>();

            // At the frame at 0, 1 m above the parent's plane.
            var queries = Queries(0, 5);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
            {
                _hits.Draw(frame.Context, ~0, new Pose(Vector3.up, Down), Lens, hits.Add);
                _hits.Draw(frame.Context, ~0, new Pose(Vector3.up, Quaternion.Euler(-90, 0, 0)), Lens, hits.Add);
            }));
            AsyncGPUReadback.WaitAllRequests();

            Assert.That(hits.Count, Is.EqualTo(2));
            var down = hits[0].Value;
            Assert.That(down.Object.Guid, Is.EqualTo(RecordQueriesTests.Parent));
            Assert.That(down.Renderer.name, Is.EqualTo("Parent"));
            Assert.That(down.Distance, Is.EqualTo(1).Within(1e-3));
            Assert.That(Vector3.Distance(down.Point, Vector3.zero), Is.LessThan(1e-3));
            Assert.That(Vector3.Distance(down.Normal, Vector3.up), Is.LessThan(1e-3));
            Assert.That(hits[1], Is.Null);
        }

        [Test]
        public void TheGazeAtEachFrameHeld_HitsTheObjectAtItsCentreThen()
        {
            // Down on the parent's plane from 5, on the child's from 25, where the frame at 30 has the child, 8 along
            // x: the frames at 10 and 20 on the parent, the one at 30 on the child.
            Gaze(5, Vector3.up, Down);
            Gaze(25, new Vector3(8, 1, 0), Down);

            var hits = GazeHits(10, 35);

            Assert.That(hits.Select(hit => hit?.Object.Guid), Is.EqualTo(new Guid?[]
                { RecordQueriesTests.Parent, RecordQueriesTests.Parent, RecordQueriesTests.Child }));
            Assert.That(hits[0]?.Distance, Is.EqualTo(1).Within(1e-3));
        }

        // Each frame's picks read once the replay moved on, as the detection of fixations reads them.
        [Test]
        public void TheGazesPicksReadLater_HitWhatItsPicksHit()
        {
            Gaze(5, Vector3.up, Down);
            Gaze(25, new Vector3(8, 1, 0), Down);

            var later = GazeHits(10, 35, later: true);

            Assert.That(later.Select(hit => (hit?.Object, hit?.Point, hit?.Normal, hit?.Distance, hit?.SurfacePoint)),
                Is.EqualTo(GazeHits(10, 35)
                    .Select(hit => (hit?.Object, hit?.Point, hit?.Normal, hit?.Distance, hit?.SurfacePoint))));
            Assert.That(later.All(hit => hit?.SurfacePoint != null), "the point of the surface hit, for the fixations");
            Assert.That(later.Select(hit => hit?.Object.Guid), Is.EqualTo(new Guid?[]
                { RecordQueriesTests.Parent, RecordQueriesTests.Parent, RecordQueriesTests.Child }));
        }

        [Test]
        public void TheGaze_HitsFromItsCamerasNearPlaneOn([Values(0.1f, 0.25f)] float near)
        {
            // Down from 1 m above the parent's plane through the child's, 0.2 m under the eye: once dropped by the
            // 0.3 m near plane the gaze had, behind a near plane of 0.1 m, in front of one of 0.25 m.
            Gaze(5, new Vector3(0.25f, 1, 0.1f), Down);

            var hits = GazeHits(10, 15, frame =>
                frame.ObjectOf(RecordQueriesTests.ChildObject).transform.position = new Vector3(0, 0.8f, 0), near);

            Assert.That(hits.Single()?.Renderer.name, Is.EqualTo(near < 0.2f ? "Child" : "Parent"));
        }

        [Test]
        public void TheGaze_HitsOnlyWhatItsCameraDraws()
        {
            // Down from 1 m above the parent's plane through the child's, 0.5 m above it on a layer the XR camera does
            // not draw.
            Gaze(5, new Vector3(0.25f, 1, 0.1f), Down);

            var hits = GazeHits(10, 15, frame =>
            {
                var child = frame.ObjectOf(RecordQueriesTests.ChildObject);
                child.transform.position = new Vector3(0, 0.5f, 0);
                child.layer = 3;
            }, cullingMask: ~(1 << 3));

            Assert.That(hits.Single()?.Renderer.name, Is.EqualTo("Parent"));
        }

        [Test]
        public void TheGaze_SeesThroughAnObjectHiddenInTheFrame()
        {
            // Down on the parent's plane, with nothing under it.
            Gaze(5, Vector3.up, Down);

            var hits = GazeHits(10, 15, frame => frame.Hide(RecordQueriesTests.ParentObject));

            Assert.That(hits.Single(), Is.Null);
        }

        [Test]
        public void TheGaze_SeesThroughTheObjectsOnItsCamera_UnlessTheyCatchIt([Values] bool cameraObjectsSeen)
        {
            // Down on the vignette's plane, under the XR camera 0.5 m above the parent's.
            Gaze(5, new Vector3(0.25f, 1, 0.1f), Down);
            _modules.GetComponent<RecordedPlanesPlayerModule>().renderers = new uint[] { 10, 11, 16 };

            var hits = GazeHits(10, 15, frame => PutVignette(frame, onCamera: true),
                cameraObjectsSeen: cameraObjectsSeen);

            Assert.That(hits.Single()?.Object.Guid,
                Is.EqualTo(cameraObjectsSeen ? Vignette : RecordQueriesTests.Parent));
        }

        [Test]
        public void AnObjectTakenOffTheCamera_CatchesTheGazeFromThatFrame()
        {
            // Down on the vignette's plane, 0.5 m above the parent's, on the XR camera until the frame at 20.
            Gaze(5, new Vector3(0.25f, 1, 0.1f), Down);
            _modules.GetComponent<RecordedPlanesPlayerModule>().renderers = new uint[] { 10, 11, 16 };

            var hits = GazeHits(10, 25, frame => PutVignette(frame, onCamera: frame.Timestamp < 20));

            Assert.That(hits.Select(hit => hit?.Object.Guid),
                Is.EqualTo(new Guid?[] { RecordQueriesTests.Parent, Vignette }));
        }

        // The vignette 0.5 m above the parent's plane, under the XR camera or not.
        private static void PutVignette(Viewer.Frame frame, bool onCamera)
        {
            var vignette = frame.ObjectOf(new RecordedObject<GameObject>(Vignette)).transform;
            vignette.SetParent(onCamera ? frame.ObjectOf(new RecordedObject<GameObject>(XRCamera)).transform : null);
            vignette.position = new Vector3(0, 0.5f, 0);
        }

        [Test]
        public void TheVisualizersGaze_PassesThroughTheObjectsIgnored_AndTheirChildren()
        {
            var hits = new List<PickHit?>();

            // Down on the child's plane, 0.5 m above the parent's: ignoring the child, then the parent and so its child.
            var queries = Queries(10, 15);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
            {
                frame.ObjectOf(RecordQueriesTests.ChildObject).transform.position = new Vector3(0, 0.5f, 0);
                var pose = new Pose(new Vector3(0.25f, 1, 0.1f), Down);
                _hits.Draw(frame.Context, ~0, pose, Lens, hits.Add,
                    VisibilityBuffer.HiddenOf(frame.Context, new[] { RecordQueriesTests.Child }));
                _hits.Draw(frame.Context, ~0, pose, Lens, hits.Add,
                    VisibilityBuffer.HiddenOf(frame.Context, new[] { RecordQueriesTests.Parent }));
            }));
            AsyncGPUReadback.WaitAllRequests();

            Assert.That(hits.Count, Is.EqualTo(2));
            Assert.That(hits[0]?.Renderer.name, Is.EqualTo("Parent"));
            Assert.That(hits[1], Is.Null);
        }

        // A gaze grazing past a small object onto what is behind it, as the eye tracker's inaccuracy has it, looks at
        // that object.
        [TestCase(0.5f, true)]
        [TestCase(2f, false)]
        public void APickWithATolerance_HitsAnObjectInFrontWithinIt_AlongTheRay(float degrees, bool onChild)
        {
            var hits = new List<(Task<PickHit?> Tolerant, Task<PickHit?> Exact, Vector3 Origin)>();

            // Down from 0.5 m above the child's plane, 0.5 m above the parent's, past its edge along x then along z.
            var queries = Queries(10, 15);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
            {
                var child = frame.ObjectOf(RecordQueriesTests.ChildObject);
                child.transform.position = new Vector3(-0.3f, 0.5f, -0.3f);
                var corner = child.GetComponent<Renderer>().bounds.max;
                var past = 0.5f * Mathf.Tan(degrees * Mathf.Deg2Rad);
                foreach (var edge in new[] { new Vector3(corner.x, 0.5f, -0.3f), new Vector3(-0.3f, 0.5f, corner.z) })
                {
                    var origin = edge + new Vector3(edge.x == corner.x ? past : 0, 0.5f, edge.z == corner.z ? past : 0);
                    var ray = new Ray(origin, Vector3.down);
                    hits.Add((frame.PickAsync(ray, ~0, 1), frame.PickAsync(ray), origin));
                }
            }));
            AsyncGPUReadback.WaitAllRequests();

            Assert.That(hits, Has.Count.EqualTo(2));
            foreach (var (tolerant, exact, origin) in hits)
            {
                Assert.That(exact.Result?.Renderer.name, Is.EqualTo("Parent"), "the ray alone");
                var hit = tolerant.Result!.Value;
                Assert.That(hit.Renderer.name, Is.EqualTo(onChild ? "Child" : "Parent"));
                if (onChild)
                    Assert.That(hit.Point, Is.EqualTo(origin + 0.5f * Vector3.down).Using(Vector3EqualityComparer(1e-3f)),
                        "along the ray, at its distance");
                else
                    Assert.That(hit.Point, Is.EqualTo(exact.Result.Value.Point).Using(Vector3EqualityComparer(1e-3f)));
            }
        }

        private static IEqualityComparer<Vector3> Vector3EqualityComparer(float tolerance) =>
            new UnityEngine.TestTools.Utils.Vector3EqualityComparer(tolerance);

        [Test]
        public void ACone_HitsItsCentre_UnlessAnObjectIsInFrontWithinIt_ByATenthOfItsDistance()
        {
            // 7 by 7 texels: x the distance, y the id; the far one 2 m away, id 1, everywhere.
            Vector4[] Cone(params (int X, int Y, float Distance, int Id)[] texels)
            {
                var cone = Enumerable.Repeat(new Vector4(2, 1, 0, 0), 49).ToArray();
                foreach (var (x, y, distance, id) in texels)
                    cone[y * 7 + x] = new Vector4(distance, id, 0, 0);
                return cone;
            }

            Assert.That(VisibilityBuffer.ConeTexel(Cone(), 7), Is.EqualTo((3, 3)));
            Assert.That(VisibilityBuffer.ConeTexel(Cone((6, 3, 1, 2), (5, 3, 1.5f, 2)), 7), Is.EqualTo((5, 3)),
                "the nearer one's texel nearest the centre");
            Assert.That(VisibilityBuffer.ConeTexel(Cone((5, 3, 1.85f, 2)), 7), Is.EqualTo((3, 3)), "touching");
            Assert.That(VisibilityBuffer.ConeTexel(Cone((6, 6, 1, 2)), 7), Is.EqualTo((3, 3)), "outside the cone");
            var sky = new Vector4[49];
            sky[3] = new Vector4(5, 1, 0, 0);
            Assert.That(VisibilityBuffer.ConeTexel(sky, 7), Is.EqualTo((3, 0)), "the sky at its centre");
        }

        // The viewports draw and pick what VisibilityBuffer collects, as the user's hidden objects leave it.
        [Test]
        public void AnObjectTheUserHid_IsLeftOutOfTheViewports_WithItsChildren_NotOutOfTheAnalyses()
        {
            var shown = new List<PickHit?>();
            var analysed = new List<PickHit?>();
            var hiddenByParent = false;

            // Down on the child's plane, 0.5 m above the parent's.
            var queries = Queries(10, 15);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
            {
                var child = frame.ObjectOf(RecordQueriesTests.ChildObject);
                child.transform.position = new Vector3(0, 0.5f, 0);
                _hiddenObjects.SetHidden(frame.Context, RecordQueriesTests.Parent, true);
                hiddenByParent = !_hiddenObjects.IsHidden(frame.Context, RecordQueriesTests.Child) &&
                                 _hiddenObjects.IsHiddenByParent(frame.Context, child);
                var pose = new Pose(new Vector3(0.25f, 1, 0.1f), Down);
                _hits.Draw(frame.Context, ~0, pose, Lens, shown.Add, _hiddenObjects.Of(frame.Context));
                analysed.Add(frame.Pick(new Ray(pose.position, Vector3.down)));
            }));
            AsyncGPUReadback.WaitAllRequests();

            Assert.That(hiddenByParent, Is.True, "the child hidden with its parent");
            Assert.That(shown.Single(), Is.Null, "the parent and its child left out");
            Assert.That(analysed.Single()?.Renderer.name, Is.EqualTo("Child"), "both still seen by the analyses");
        }

        [Test]
        public void AnObjectTheUserHidAlone_LeavesItsChildrenInTheViewports()
        {
            var shown = new List<PickHit?>();
            var hiddenByParent = true;

            // Down on the child's plane, moved 5 m away from its parent, then on the parent's.
            var queries = Queries(10, 15);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
            {
                var child = frame.ObjectOf(RecordQueriesTests.ChildObject);
                child.transform.position = new Vector3(5, 0, 0);
                _hiddenObjects.SetHidden(frame.Context, RecordQueriesTests.Parent, true, withChildren: false);
                hiddenByParent = _hiddenObjects.IsHiddenByParent(frame.Context, child);
                foreach (var x in new[] { 5.25f, 0.25f })
                    _hits.Draw(frame.Context, ~0, new Pose(new Vector3(x, 1, 0.1f), Down), Lens, shown.Add,
                        _hiddenObjects.Of(frame.Context));
            }));
            AsyncGPUReadback.WaitAllRequests();

            Assert.That(hiddenByParent, Is.False);
            Assert.That(shown.Count, Is.EqualTo(2));
            Assert.That(shown[0]?.Renderer.name, Is.EqualTo("Child"), "its child still shown");
            Assert.That(shown[1], Is.Null, "the parent left out");
        }

        // Terrains and UI graphics are drawn by neither renderers nor the same pass: left out all the same, whoever hid
        // them, the user or a visualizer in its frame.
        [TestCase(false)]
        [TestCase(true)]
        public void AnObjectHidden_LeavesItsTerrainAndUIOutOfTheViewports_NotOutOfTheAnalyses(bool byVisualizer)
        {
            var hidden = new List<Component>();
            var shown = new List<PickHit?>();
            var analysed = new List<PickHit?>();
            var terrainObject = PanelAndTerrain((frame, terrain) =>
            {
                if (byVisualizer)
                    HideByVisualizer(frame, Panel, terrain);
                else
                {
                    _hiddenObjects.SetHidden(frame.Context, Panel, true);
                    _hiddenObjects.SetHidden(frame.Context, terrain, true);
                }

                hidden.AddRange(_hiddenObjects.GraphicsOf(frame.Context));
                hidden.AddRange(_hiddenObjects.TerrainsOf(frame.Context));
                // On the panel over the parent's plane, then on the terrain alone.
                foreach (var origin in new[] { new Vector3(0.25f, 1, 0.1f), new Vector3(5, 1, 5) })
                {
                    _hits.Draw(frame.Context, ~0, new Pose(origin, Down), Lens, shown.Add,
                        _hiddenObjects.Of(frame.Context));
                    analysed.Add(frame.Pick(new Ray(origin, Vector3.down)));
                }
            });

            Assert.That(hidden.Select(component => component.GetType()),
                Is.EquivalentTo(new[] { typeof(Image), typeof(Terrain) }), "what the viewports' renders leave out");
            Assert.That(shown.Count, Is.EqualTo(2));
            Assert.That(shown[0]?.Renderer.name, Is.EqualTo("Parent"), "through the panel");
            Assert.That(shown[1], Is.Null, "through the terrain");
            Assert.That(analysed.Select(hit => hit?.Object.Guid),
                Is.EqualTo(new Guid?[] { Panel, terrainObject }), "both still seen by the analyses");
        }

        [Test]
        public void AnObjectHiddenByTheUserAndAVisualizer_IsShownOnceBothShowIt()
        {
            var steps = new List<(int Graphics, int Terrains, bool PanelPicked, bool TerrainHiddenByParent)>();
            PanelAndTerrain((frame, terrainObject) =>
            {
                var replay = frame.Context;
                var image = frame.Find(new RecordedObject<Image>(Panel));
                var terrain = frame.Find(new RecordedObject<GameObject>(terrainObject));

                void Step() => steps.Add((_hiddenObjects.GraphicsOf(replay).Count,
                    _hiddenObjects.TerrainsOf(replay).Count, _hiddenObjects.Of(replay)?.Invoke(image) != true,
                    _hiddenObjects.IsHiddenByParent(replay, terrain)));

                _hiddenObjects.SetHidden(replay, Panel, true);
                HideByVisualizer(frame, Panel, terrainObject);
                Step();
                _hiddenObjects.SetHidden(replay, Panel, false);
                Step();
                _hiddenObjects.SetHidden(replay, Panel, true);
                _hiddenObjects.SetHiddenBy(this, null);
                Step();
                _hiddenObjects.SetHidden(replay, Panel, false);
                Step();
            });

            Assert.That(steps, Is.EqualTo(new[]
            {
                (1, 1, false, false),
                (1, 1, false, false), // the user shows the panel: the visualizer still hides it
                (1, 0, false, false), // the visualizer turned off: the user still hides the panel
                (0, 0, true, false),
            }));
        }

        // The GameObjects the test's visualizer hides, listed from its frame as VisualizerHost lists them.
        private readonly HashSet<int> _hiddenByVisualizer = new();

        // Hides the objects in a visualizer's frame of the same replay, as VisualizerHost does, until the test ends.
        private void HideByVisualizer(Frame frame, params Guid[] gameObjects)
        {
            var visualizerFrame = new Frame(frame.Context, frame.Timestamp, 0, true,
                hiddenInViewports: _hiddenByVisualizer);
            foreach (var gameObject in gameObjects)
                visualizerFrame.HideInViewports(new RecordedObject<GameObject>(gameObject));
            visualizerFrame.Pass();
            _hiddenObjects.SetHiddenBy(this, _hiddenByVisualizer);
        }

        // Runs one frame of a panel 0.5 m above the parent's plane, on a canvas nested in a world space one, and a
        // terrain 0.5 m below, 100 m wide, on objects of their own; inFrame is given the terrain's object, returned.
        private Guid PanelAndTerrain(Action<Frame, Guid> inFrame)
        {
            var terrainObject = Guid.NewGuid();
            foreach (var (id, guid) in new[] { (4u, Panel), (7u, terrainObject) })
            {
                var transform = Guid.NewGuid().ToString();
                _record.Ids.Declare(new GameObjectDeclaration
                    { Id = id, Guid = guid.ToString(), TransformGuid = transform });
                _record.Ids.Declare(new ComponentDeclaration
                    { Id = id, Guid = transform, GameObject = new GameObjectIdentifier { Id = id } });
            }

            foreach (var (id, gameObject) in new[] { (13u, 4u), (14u, 4u), (17u, 7u) })
                _record.Ids.Declare(new ComponentDeclaration
                {
                    Id = id, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = gameObject }
                });
            var canvases = _modules.AddComponent<CanvasPlayerModule>();
            var terrainData = new TerrainData { heightmapResolution = 33, size = new Vector3(100, 1, 100) };
            var rootCanvas = new GameObject("Root canvas", typeof(RectTransform), typeof(Canvas));
            rootCanvas.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;

            try
            {
                var queries = Queries(10, 15);
                RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
                {
                    var panel = frame.Context.GetOrCreateRectTransformByIdentifier(new ComponentIdentifier { Id = 4 });
                    canvases.PlaySample(frame.Context, new RawSample<CanvasUpdate>(0, new CanvasUpdate
                    {
                        Component = new ComponentIdentifier { Id = 13 }, RenderMode = RecordedRenderMode.WorldSpace
                    }));
                    frame.Context.GetOrCreateComponentByIdentifier<Image>(new ComponentIdentifier { Id = 14 });
                    panel.SetParent(rootCanvas.transform, false);
                    panel.sizeDelta = Vector2.one;
                    panel.SetPositionAndRotation(new Vector3(0, 0.5f, 0), Down);
                    var terrain = frame.Context.GetOrCreateComponentByIdentifier<Terrain>(
                        new ComponentIdentifier { Id = 17 });
                    terrain.terrainData = terrainData;
                    terrain.transform.position = new Vector3(-50, -0.5f, -50);
                    inFrame(frame, terrainObject);
                }));
                AsyncGPUReadback.WaitAllRequests();
            }
            finally
            {
                _hiddenObjects.SetHiddenBy(this, null);
                Object.DestroyImmediate(terrainData);
                Object.DestroyImmediate(rootCanvas);
            }

            return terrainObject;
        }

        [Test]
        public void TheVisualizersStatus_NamesTheObjectTheGazeHits()
        {
            var table = new PickHit(RecordQueriesTests.ParentObject, null, Vector3.zero, Vector3.up, 1.5f);
            string NameOf(Guid gameObject) => gameObject == RecordQueriesTests.Parent ? "Table" : "?";

            Assert.That(EyeGazeVisualizer.StatusOf(table, NameOf), Is.EqualTo("Looking at: Table"));
            Assert.That(EyeGazeVisualizer.StatusOf(null, NameOf),
                Is.EqualTo("The gaze hits no surface within 1000 m."));
        }

        [Test]
        public void ARay_HitsTheFirstSurfaceAlongIt_OrNothing()
        {
            // The child's plane 0.5 m above the parent's: a ray down at 45° through both, one up, and one down from
            // between them.
            var hits = Raycasts(0, 5, (frame, cast) =>
            {
                frame.ObjectOf(RecordQueriesTests.ChildObject).transform.position = new Vector3(0, 0.5f, 0);
                cast(new Ray(new Vector3(0.25f, 1.5f, -1.25f), new Vector3(0, -1, 1)));
                cast(new Ray(new Vector3(0.25f, 1.5f, -1.25f), Vector3.up));
                cast(new Ray(new Vector3(0.25f, 0.25f, 0.1f), Vector3.down));
            });

            var slanted = hits[0].Value;
            Assert.That(slanted.Object.Guid, Is.EqualTo(RecordQueriesTests.Child));
            Assert.That(slanted.Renderer.name, Is.EqualTo("Child"));
            Assert.That(slanted.Distance, Is.EqualTo(Mathf.Sqrt(2)).Within(1e-3));
            Assert.That(Vector3.Distance(slanted.Point, new Vector3(0.25f, 0.5f, -0.25f)), Is.LessThan(1e-3));
            Assert.That(Vector3.Distance(slanted.Normal, Vector3.up), Is.LessThan(1e-3));
            Assert.That(hits[1], Is.Null);
            Assert.That(hits[2]?.Renderer.name, Is.EqualTo("Parent"));
            Assert.That(hits[2]?.Distance, Is.EqualTo(0.25f).Within(1e-3));
        }

        [Test]
        public void ARay_GivesThePointOfTheSurfaceHit_AsItsTriangleAndBarycentricCoordinates()
        {
            // Down on the child's plane, scaled by 2 at 2 along x at the frame at 0: at (0.125, 0, 0.05) in its mesh,
            // in its second triangle, of the vertices 0, 2 and 3, as the address views show it.
            var hits = Raycasts(0, 5, (_, cast) => cast(new Ray(new Vector3(2.25f, 1, 0.1f), Vector3.down)));

            var surface = hits.Single()!.Value.SurfacePoint!.Value;
            Assert.That(surface.Renderer, Is.EqualTo(new RecordedObject<Renderer>(RecordQueriesTests.Child)));
            Assert.That(surface.Sample.TriangleIndex, Is.EqualTo(1));
            var b = surface.Sample.BarycentricCoordinate;
            Assert.That(Vector3.Distance(b, new Vector3(0.375f, 0.55f, 0.075f)), Is.LessThan(1e-3));
            // In Unity's convention, RaycastHit's: weighting the triangle's corners in index order.
            var corners = _plane.triangles.Skip(3).Take(3).Select(index => _plane.vertices[index]).ToArray();
            Assert.That(Vector3.Distance(b.x * corners[0] + b.y * corners[1] + b.z * corners[2],
                new Vector3(0.125f, 0, 0.05f)), Is.LessThan(1e-3));
        }

        [Test]
        public void APointPicked_IsLocatedOnItsSurface_AsItsObjectMoves_OrNotOnceItsTriangleIsGone()
        {
            // Down on the child's plane at the frame at 0, the child at 2 along x, located there and at the frame at
            // 10, the child at 4; with a triangle its mesh does not have, as once the record changed it.
            SurfacePoint? picked = null;
            var located = new List<(Vector3 Position, Vector3 Normal)?>();
            var queries = Queries(0, 15);
            RecordQueriesTests.Run(queries, queries.HeldFrames(frame =>
            {
                picked ??= frame.Pick(new Ray(new Vector3(2.25f, 1, 0.1f), Vector3.down))?.SurfacePoint;
                located.Add(frame.Locate(picked!.Value));
                located.Add(frame.Locate(new SurfacePoint(picked.Value.Renderer, new MeshSample(2, Vector3.right))));
            }));

            Assert.That(located, Has.Count.EqualTo(4));
            Assert.That(Vector3.Distance(located[0]!.Value.Position, new Vector3(2.25f, 0, 0.1f)), Is.LessThan(1e-3));
            Assert.That(located[1], Is.Null);
            Assert.That(Vector3.Distance(located[2]!.Value.Position, new Vector3(4.25f, 0, 0.1f)), Is.LessThan(1e-3));
            Assert.That(Vector3.Distance(located[2]!.Value.Normal, Vector3.up), Is.LessThan(1e-3));
            Assert.That(located[3], Is.Null);
        }

        [Test]
        public void ARay_HitsOnlyTheLayersOfItsMask()
        {
            // The child's plane 0.5 m above the parent's, on layer 3: a ray down through both, on every layer, then on
            // every layer but 3.
            var hits = Raycasts(0, 5, (frame, cast) =>
            {
                var child = frame.ObjectOf(RecordQueriesTests.ChildObject);
                child.transform.position = new Vector3(0, 0.5f, 0);
                child.layer = 3;
                var down = new Ray(new Vector3(0.25f, 1, 0.1f), Vector3.down);
                cast(down);
                cast(down, ~(1 << 3));
            });

            Assert.That(hits.Select(hit => hit?.Renderer.name), Is.EqualTo(new[] { "Child", "Parent" }));
        }

        [Test]
        public void ARay_HitsTheSceneOfTheFrameItIsCastIn()
        {
            // Down at 4 along x, where the child is from the frame at 10 on.
            var hits = Raycasts(0, 15, (_, cast) => cast(new Ray(new Vector3(4.25f, 1, 0.1f), Vector3.down)));

            Assert.That(hits.Select(hit => hit?.Object.Guid),
                Is.EqualTo(new Guid?[] { null, RecordQueriesTests.Child }));
        }

        [Test]
        public void ARay_SeesThroughAnObjectHiddenBeforeIt()
        {
            // Down on the child's plane, 0.5 m above the parent's, then on the parent's once the child is hidden.
            var hits = Raycasts(0, 5, (frame, cast) =>
            {
                frame.ObjectOf(RecordQueriesTests.ChildObject).transform.position = new Vector3(0, 0.5f, 0);
                var down = new Ray(new Vector3(0.25f, 1, 0.1f), Vector3.down);
                cast(down);
                frame.Hide(RecordQueriesTests.ChildObject);
                cast(down);
            });

            Assert.That(hits.Select(hit => hit?.Renderer.name), Is.EqualTo(new[] { "Child", "Parent" }));
        }

        [Test]
        public void ARay_HitsWhatUnityDraws_AndOnlyThat([Values] PipelineSmokeTests.Hiding hiding)
        {
            _modules.GetComponent<RecordedPlanesPlayerModule>().hiding = hiding;
            var drawn = false;

            var hits = Raycasts(0, 5, (frame, cast) =>
            {
                drawn = ObjectIdRenderer.IsDrawn(RendererOf(frame, RecordQueriesTests.ParentObject), ~0);
                cast(new Ray(new Vector3(0.25f, 1, 0.1f), Vector3.down));
            });

            Assert.That(hits.Single() != null, Is.EqualTo(drawn));
        }

        [Test]
        public void ARay_HitsTheFinestLevelOfALodGroup_AsTheGroupsObject()
        {
            // A LOD group on the parent: the child's plane, at 2 along x, its finest level, the parent's its coarsest.
            _record.Ids.Declare(new ComponentDeclaration
                { Id = 12, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = 1 } });

            var hits = Raycasts(0, 5, (frame, cast) =>
            {
                frame.Context.GetOrCreateComponentByIdentifier<LODGroup>(new ComponentIdentifier { Id = 12 }).SetLODs(
                    new[]
                    {
                        new UnityEngine.LOD(0.5f, new[] { RendererOf(frame, RecordQueriesTests.ChildObject) }),
                        new UnityEngine.LOD(0.01f, new[] { RendererOf(frame, RecordQueriesTests.ParentObject) })
                    });
                cast(new Ray(new Vector3(2.25f, 1, 0.1f), Vector3.down));
                cast(new Ray(new Vector3(0.25f, 1, 0.1f), Vector3.down));
            });

            Assert.That(hits[0]?.Object.Guid, Is.EqualTo(RecordQueriesTests.Parent));
            Assert.That(hits[0]?.Renderer.name, Is.EqualTo("Child"));
            Assert.That(hits[1], Is.Null);
        }

        [Test]
        public void ARay_HitsTheUIOfTheCanvasesInTheScene_NotThoseOverTheScreen(
            [Values(RecordedRenderMode.WorldSpace, RecordedRenderMode.ScreenSpaceCamera,
                RecordedRenderMode.ScreenSpaceOverlay)]
            RecordedRenderMode recorded)
        {
            // A panel of 1 m by 1 m, 0.5 m above the parent's plane, facing up, on a canvas recorded in that mode, as
            // an analysis' replay plays it: one of a camera, the child's, at the transform the camera gave it.
            var transform = Guid.NewGuid().ToString();
            _record.Ids.Declare(new GameObjectDeclaration
                { Id = 4, Guid = Panel.ToString(), TransformGuid = transform });
            _record.Ids.Declare(new ComponentDeclaration
                { Id = 4, Guid = transform, GameObject = new GameObjectIdentifier { Id = 4 } });
            foreach (var (id, gameObject) in new[] { (13u, 4u), (14u, 4u), (15u, 2u) })
                _record.Ids.Declare(new ComponentDeclaration
                {
                    Id = id, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = gameObject }
                });
            var canvases = _modules.AddComponent<CanvasPlayerModule>();

            var hits = Raycasts(0, 5, (frame, cast) =>
            {
                var panel = frame.Context.GetOrCreateRectTransformByIdentifier(new ComponentIdentifier { Id = 4 });
                canvases.PlaySample(frame.Context, new RawSample<CanvasUpdate>(0, new CanvasUpdate
                {
                    Component = new ComponentIdentifier { Id = 13 }, RenderMode = recorded,
                    WorldCamera = new ComponentIdentifier { Id = 15 }
                }));
                frame.Context.GetOrCreateComponentByIdentifier<Image>(new ComponentIdentifier { Id = 14 });
                panel.sizeDelta = Vector2.one;
                panel.SetPositionAndRotation(new Vector3(0, 0.5f, 0), Down);
                cast(new Ray(new Vector3(0.25f, 1, 0.1f), Vector3.down));
            });

            var hit = hits.Single().Value;
            if (recorded == RecordedRenderMode.ScreenSpaceOverlay)
            {
                Assert.That(hit.Renderer.name, Is.EqualTo("Parent"));
                return;
            }

            Assert.That(hit.Object.Guid, Is.EqualTo(Panel));
            Assert.That(hit.Renderer, Is.Null);
            Assert.That(hit.SurfacePoint, Is.Null, "no mesh");
            Assert.That(hit.Distance, Is.EqualTo(0.5f).Within(1e-3));
            Assert.That(Vector3.Distance(hit.Normal, Vector3.up), Is.LessThan(1e-3));
        }

        private static Renderer RendererOf(Viewer.Frame frame, RecordedObject<GameObject> recordedObject) =>
            frame.ObjectOf(recordedObject).GetComponent<MeshRenderer>();
    }
}
