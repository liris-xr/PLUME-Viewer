using System.Collections.Generic;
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

        [Test]
        public void ActionSamplesReferringToADescription_GetItsNameAndType_ItsBindingsOnTheFirstOnly()
        {
            var descriptions = new Dictionary<uint, (InputActionDescription, bool)>
            {
                [1] = (new InputActionDescription
                {
                    Id = 1, Name = "XRI Head/Eye Gaze Position", Type = InputActionType.Value,
                    BindingPaths = { "<EyeGaze>/pose/position" }
                }, false)
            };
            var first = new InputAction { Action = 1 };
            var second = new InputAction { Action = 1 };
            var old = new InputAction { Name = "Move", BindingPaths = { "<Gamepad>/leftStick" } };

            foreach (var sample in new[] { first, second, old })
                RecordLoader.Describe(sample, descriptions);

            Assert.AreEqual(("XRI Head/Eye Gaze Position", InputActionType.Value), (first.Name, first.Type));
            Assert.AreEqual(new[] { "<EyeGaze>/pose/position" }, first.BindingPaths);
            Assert.AreEqual("XRI Head/Eye Gaze Position", second.Name);
            Assert.IsEmpty(second.BindingPaths);
            Assert.AreEqual(("Move", "<Gamepad>/leftStick"), (old.Name, old.BindingPaths[0]));
        }
    }
}
