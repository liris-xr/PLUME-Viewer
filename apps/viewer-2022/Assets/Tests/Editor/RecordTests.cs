using Google.Protobuf;
using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.XRITK;
using PLUME.Viewer;

namespace PLUME.Tests
{
    public class RecordTests
    {
        private static bool IsObjectSample(IMessage message) =>
            Record.IsObjectSample(message.Descriptor, message.ToByteArray());

        [Test]
        public void ObjectSamplesDescribeObjectsAndInteractions()
        {
            Assert.IsTrue(IsObjectSample(new GameObjectCreate()));
            Assert.IsTrue(IsObjectSample(new GameObjectUpdate()));
            Assert.IsTrue(IsObjectSample(new GameObjectDestroy()));
            Assert.IsTrue(IsObjectSample(new CameraCreate()));
            Assert.IsTrue(IsObjectSample(new TransformUpdate { ParentTransform = new ComponentIdentifier() }));
            Assert.IsTrue(IsObjectSample(new XRITKInteraction()));

            Assert.IsFalse(IsObjectSample(new TransformUpdate()));
            Assert.IsFalse(IsObjectSample(new CameraUpdate()));
        }
    }
}
