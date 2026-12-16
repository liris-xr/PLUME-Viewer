using System;
using System.IO;
using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Viewer.Player;
using PLUME.Viewer.Samples.ControllerPointing;
using PLUME.Viewer;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // Gives the parent of RecordQueriesTests' record a plane facing up, its renderer one the record declares, and holds
    // the late object 1 m above it, pointing down.
    internal sealed class ControllerAbovePlanePlayerModule : PlayerModule
    {
        private static readonly Guid PlaneMesh = Guid.NewGuid();

        public Mesh plane;

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
        }

        public override void OnFramePlayed(PlayerContext ctx)
        {
            var parent = ctx.GetOrCreateComponentByIdentifier<MeshRenderer>(new ComponentIdentifier { Id = 10 });
            if (!parent.TryGetComponent<MeshFilter>(out _))
            {
                parent.gameObject.AddComponent<MeshFilter>().sharedMesh = plane;
                ctx.TryAddIdentifierCorrespondence(PlaneMesh, plane.GetInstanceID());
            }

            var late = ctx.GetReplayInstanceId(RecordQueriesTests.Late);
            var controller = late.HasValue ? ctx.FindTransformOf(late.Value) : null;
            if (controller != null)
                controller.SetPositionAndRotation(new Vector3(0.25f, 1, 0.1f), Quaternion.Euler(90, 0, 0));
        }
    }

    // The package's controller pointing sample (see ProximitySampleTests) over the first second of RecordQueriesTests'
    // record, its late object the controller from 20 ns on.
    public class ControllerPointingSampleTests
    {
        private string _path;
        private Record _record;
        private GameObject _modules;
        private Mesh _plane;
        private ControllerPointingResult _result;

        [SetUp]
        public void SetUp()
        {
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            _record = RecordQueriesTests.WriteRecord(_path);
            // The parent's renderer.
            _record.Ids.Declare(new ComponentDeclaration
                { Id = 10, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = 1 } });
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
        }

        [TearDown]
        public void TearDown()
        {
            if (_result != null)
            {
                // The values' readable copies of the mesh are destroyed at the end of the frame, which edit mode does
                // not allow.
                for (var i = 0; i < ((SampleValues)_result.PointingDuration.Store).MeshValues.Count; i++)
                    LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
                _result.Release();
            }

            Object.DestroyImmediate(_modules);
            Object.DestroyImmediate(_plane);
            _record.Dispose();
            File.Delete(_path);
        }

        private ControllerPointingResult Generate(PointingMode mode) => _result = RecordQueriesTests.Generate(
            new ControllerPointing(), new ControllerPointingParameters
            {
                Controllers = new[] { new RecordedObject<Transform>(RecordQueriesTests.Late) },
                Mode = mode,
                Receivers = RecordedObjectSet.Only(new RecordedObject<Renderer>(RecordQueriesTests.Parent))
            }, _record, _modules, 0, 1_000_000_000);

        [Test]
        public void PerSurface_ThePlanePointedAt_GetsHeat()
        {
            Assert.That(Generate(PointingMode.Surface).IsEmpty, Is.False);
        }

        [Test]
        public void PerObject_TheObjectPointedAt_GetsTheTimeItIsPointedAt()
        {
            // The texture and material of the rays, destroyed with the generation's queries, which edit mode does not
            // allow.
            LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);
            LogAssert.Expect(LogType.Error, ReplayTests.EditModeDestroy);

            var result = Generate(PointingMode.Object);

            Assert.That(result.PointingDuration.ValueOf(RecordQueriesTests.Parent), Is.EqualTo(1).Within(1e-6),
                "from 20 ns to 1 s");
        }
    }
}
