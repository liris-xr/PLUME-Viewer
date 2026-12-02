using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.XRITK;

namespace PLUME.Tests
{
    public class RecordTests
    {
        [Test]
        public void ObjectSamplesDescribeObjectsAndInteractions()
        {
            Assert.IsTrue(Record.IsObjectSample(new GameObjectCreate()));
            Assert.IsTrue(Record.IsObjectSample(new GameObjectUpdate()));
            Assert.IsTrue(Record.IsObjectSample(new GameObjectDestroy()));
            Assert.IsTrue(Record.IsObjectSample(new CameraCreate()));
            Assert.IsTrue(Record.IsObjectSample(new TransformUpdate { ParentTransform = new ComponentIdentifier() }));
            Assert.IsTrue(Record.IsObjectSample(new XRITKInteraction()));

            Assert.IsFalse(Record.IsObjectSample(new TransformUpdate()));
            Assert.IsFalse(Record.IsObjectSample(new CameraUpdate()));
        }
    }
}
