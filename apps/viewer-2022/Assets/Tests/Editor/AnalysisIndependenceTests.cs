using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Viewer;
using PLUME.Viewer.Analyses.EyeGaze;
using PLUME.Viewer.Analyses.GazeFixations;
using PLUME.Viewer.Analyses.Position;
using PLUME.Viewer.Player;
using PLUME.Viewer.Samples.ControllerPointing;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // Gives the XR camera of AnalysisIndependenceTests' record its camera, as the camera player module gives a recorded
    // one.
    internal sealed class XRCameraPlayerModule : PlayerModule
    {
        public const uint Id = 5;

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
        }

        public override void OnFramePlayed(PlayerContext ctx)
        {
            var xrCamera = ctx.GetOrCreateTransformByIdentifier(new ComponentIdentifier { Id = Id }).gameObject;
            if (!xrCamera.TryGetComponent<Camera>(out _))
                xrCamera.AddComponent<Camera>();
        }
    }

    // An analysis replays its own copy of the record: what the viewer shows of its main replay, the time it is at, the
    // objects hidden in the hierarchy or by a visualizer, its viewports and what their views set globally, never
    // changes a result. Over the first second of RecordQueriesTests' record: its parent, at the origin and scaled by 2,
    // and its child, from 2 m to 8 m along x, each with a plane of 1 m by 1 m facing up; its late object, the controller
    // and the position heatmap's caster, 1 m above the parent pointing down from 20 ns on; the gaze looking down at the
    // parent for half a second, then at the child.
    public class AnalysisIndependenceTests
    {
        private const string GazePosition = "Gaze position";
        private const string GazeRotation = "Gaze rotation";
        private const ulong Second = 1_000_000_000;

        private static readonly Guid XRCamera = Guid.NewGuid();

        private string _path;
        private Record _record;
        private GameObject _modules;
        private Mesh _plane;
        private readonly List<AnalysisResult> _results = new();

        [SetUp]
        public void SetUp()
        {
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            _record = RecordQueriesTests.WriteRecord(_path);
            // The renderers of the parent and of the child, and the XR camera.
            _record.Ids.Declare(new ComponentDeclaration
                { Id = 10, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = 1 } });
            _record.Ids.Declare(new ComponentDeclaration
                { Id = 11, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = 2 } });
            var xrCameraTransform = Guid.NewGuid().ToString();
            _record.Ids.Declare(new GameObjectDeclaration
                { Id = XRCameraPlayerModule.Id, Guid = XRCamera.ToString(), TransformGuid = xrCameraTransform });
            _record.Ids.Declare(new ComponentDeclaration
            {
                Id = XRCameraPlayerModule.Id, Guid = xrCameraTransform,
                GameObject = new GameObjectIdentifier { Id = XRCameraPlayerModule.Id }
            });

            var down = Quaternion.Euler(90, 0, 0);
            for (ulong time = 0; time <= Second; time += Second / 100)
                Gaze(time, time < Second / 2 ? new Vector3(0.25f, 1, 0.1f) : new Vector3(8, 1, 0.1f), down);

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
            _modules.AddComponent<ControllerAbovePlanePlayerModule>().plane = _plane;
            var childPlane = _modules.AddComponent<RecordedPlanesPlayerModule>();
            childPlane.plane = _plane;
            childPlane.renderers = new uint[] { 11 };
            _modules.AddComponent<XRCameraPlayerModule>();
        }

        [TearDown]
        public void TearDown()
        {
            // The values' readable copies of the mesh are destroyed at the end of the frame, which edit mode does not
            // allow: once per copy, which the results of a Poisson disk sampling share.
            LogAssert.ignoreFailingMessages = true;
            foreach (var result in _results)
                result.Release();
            LogAssert.ignoreFailingMessages = false;
            _results.Clear();
            Object.DestroyImmediate(_modules);
            Object.DestroyImmediate(_plane);
            _record.Dispose();
            File.Delete(_path);
        }

        // Looking from there, in the world, from that time on.
        private void Gaze(ulong time, Vector3 position, Quaternion rotation)
        {
            _record.AddInputActionSample(new RawSample<InputAction>(time, new InputAction
            {
                Name = GazePosition, Phase = InputActionPhase.Performed,
                Vector3 = new PLUME.Sample.Common.Vector3 { X = position.x, Y = position.y, Z = position.z }
            }));
            _record.AddInputActionSample(new RawSample<InputAction>(time, new InputAction
            {
                Name = GazeRotation, Phase = InputActionPhase.Performed,
                Quaternion = new PLUME.Sample.Common.Quaternion
                    { X = rotation.x, Y = rotation.y, Z = rotation.z, W = rotation.w }
            }));
        }

        private GazeSource Gaze() =>
            new(_record, XRCamera, GazePosition, GazeRotation, EyeGazeCoordinateSystem.World);

        // Generates the analysis while the viewer shows nothing, then while it shows something else: the outcome is the
        // same, to the bit. Both results are kept until the test ends, so that a Poisson disk sampling, random, is the
        // one of the first generation in the second too, as for any generations while a result uses it.
        private void AssertIndependentOfTheViewer<TParameters, TResult>(Func<Analysis<TParameters, TResult>> analysis,
            Func<TParameters> parameters, Func<TResult, object> outcome)
            where TParameters : AnalysisParameters, new() where TResult : AnalysisResult
        {
            var alone = Generate(analysis(), parameters(), null);
            Assert.That(alone.IsEmpty, Is.False, "an outcome to compare");

            TResult shown;
            using (var viewer = new ViewerShowingSomethingElse(_record, _modules))
                shown = Generate(analysis(), parameters(), viewer.Frame);

            Assert.That(outcome(shown), Is.EqualTo(outcome(alone)));
        }

        private TResult Generate<TParameters, TResult>(Analysis<TParameters, TResult> analysis, TParameters parameters,
            Action viewerFrame) where TParameters : AnalysisParameters, new() where TResult : AnalysisResult
        {
            var result = RecordQueriesTests.Generate(analysis, parameters, _record, _modules, 0, Second, viewerFrame);
            _results.Add(result);
            return result;
        }

        // The planes of the parent and of the child.
        private static RecordedObjectSet<Renderer> Planes => RecordedObjectSet.Only(
            new RecordedObject<Renderer>(RecordQueriesTests.Parent),
            new RecordedObject<Renderer>(RecordQueriesTests.Child));

        // Every value, in the order of the samples, or of the objects.
        private static List<float> Values(SpatialValues values) => values.Store.Read();

        [Test]
        public void APositionHeatmapOverATriangleGrid_IsIndependentOfTheViewer() =>
            AssertIndependentOfTheViewer(() => new PositionHeatmap(), () => new PositionHeatmapParameters
            {
                Caster = new RecordedObject<Transform>(RecordQueriesTests.Late), Radius = 1, Receivers = Planes,
                Sampling = SurfaceSampling.TriangleGrid
            }, result => Values(result.PresenceDuration));

        [Test]
        public void APositionHeatmapOverPoissonDisks_IsIndependentOfTheViewer() =>
            AssertIndependentOfTheViewer(() => new PositionHeatmap(), () => new PositionHeatmapParameters
            {
                Caster = new RecordedObject<Transform>(RecordQueriesTests.Late), Radius = 1, Receivers = Planes,
                Sampling = SurfaceSampling.PoissonDisk, Spacing = 0.05f
            }, result => Values(result.PresenceDuration));

        [Test]
        public void AnEyeGazeHeatmapPerObject_IsIndependentOfTheViewer() =>
            AssertIndependentOfTheViewer(() => new EyeGazeHeatmap(), () => new EyeGazeHeatmapParameters
                { Gaze = Gaze(), Granularity = EyeGazeGranularity.Object },
                result => Values(result.GazeDuration));

        [Test]
        public void AnEyeGazeHeatmapPerSurface_IsIndependentOfTheViewer() =>
            AssertIndependentOfTheViewer(() => new EyeGazeHeatmap(), () => new EyeGazeHeatmapParameters
                { Gaze = Gaze(), Granularity = EyeGazeGranularity.Surface, Receivers = Planes },
                result => Values(result.GazeDuration));

        [Test]
        public void AScanpath_IsIndependentOfTheViewer() =>
            AssertIndependentOfTheViewer(() => new ScanpathAnalysis(), () => new ScanpathParameters { Gaze = Gaze() },
                result => result.Fixations.ToCsv());

        [Test]
        public void TheControllerPointingSample_IsIndependentOfTheViewer([Values] PointingMode mode) =>
            AssertIndependentOfTheViewer(() => new ControllerPointing(), () => new ControllerPointingParameters
            {
                Controllers = new[] { new RecordedObject<Transform>(RecordQueriesTests.Late) }, Mode = mode,
                Receivers = Planes
            }, result => Values(result.PointingDuration));

        // The viewer showing its main replay paused elsewhere, then seeking back and forth at every frame: its parent
        // and child hidden in the hierarchy and by a visualizer, a viewport of another camera and aspect ratio
        // rendering it, the global shader properties its views set, its render settings all other than a
        // generation's.
        private sealed class ViewerShowingSomethingElse : IDisposable
        {
            // The shader properties the viewports' views and picks set globally, read by the analyses' draws too.
            private static readonly string[] Matrices = { "_PlumeViewProjection", "_PlumeView" };

            private static readonly string[] Vectors =
                { "_PlumeObjectId", "_PlumeRestLayout", "_PlumeEye", "_PlumeBoundsMin", "_PlumeBoundsSize" };

            private static readonly string[] Floats = { "_PlumeCull", "_PlumeFirstTriangle", "_PlumeRawMode" };

            private readonly Replay _main;
            private readonly Camera _viewport;
            private readonly bool _fog;
            private readonly Color _ambientLight;
            private int _frames;

            public ViewerShowingSomethingElse(Record record, GameObject modules)
            {
                _main = new Replay(record, null, modules.transform, true);
                ReplayTests.Seek(_main, 10);
                HiddenObjects.SetHidden(_main.Context, RecordQueriesTests.Parent, true);
                HiddenObjects.SetHiddenBy(this,
                    new HashSet<int> { _main.Context.GetReplayInstanceId(RecordQueriesTests.Child).Value });

                _viewport = new GameObject("Viewport").AddComponent<Camera>();
                _viewport.targetTexture = new RenderTexture(64, 128, 24);
                _viewport.transform.SetPositionAndRotation(new Vector3(0, 5, -5), Quaternion.Euler(45, 0, 0));
                _viewport.fieldOfView = 30;

                _fog = RenderSettings.fog;
                _ambientLight = RenderSettings.ambientLight;
                RenderSettings.fog = true;
                RenderSettings.ambientLight = Color.red;
            }

            // One frame of the viewer: its replay played, its views' global state set, its viewport rendered.
            public void Frame()
            {
                ReplayTests.Seek(_main, _frames++ % 2 == 0 ? 30UL : 10UL);
                foreach (var name in Matrices)
                    Shader.SetGlobalMatrix(name, Matrix4x4.Scale(Vector3.one * 3));
                foreach (var name in Vectors)
                    Shader.SetGlobalVector(name, new Vector4(7, 7, 7, 7));
                // Front faces culled, for one.
                foreach (var name in Floats)
                    Shader.SetGlobalFloat(name, 1);
                _viewport.Render();
            }

            public void Dispose()
            {
                RenderSettings.fog = _fog;
                RenderSettings.ambientLight = _ambientLight;
                var texture = _viewport.targetTexture;
                _viewport.targetTexture = null;
                Object.DestroyImmediate(texture);
                Object.DestroyImmediate(_viewport.gameObject);
                HiddenObjects.SetHiddenBy(this, null);
                HiddenObjects.SetHidden(_main.Context, RecordQueriesTests.Parent, false);
                _main.Dispose();
            }
        }
    }
}
