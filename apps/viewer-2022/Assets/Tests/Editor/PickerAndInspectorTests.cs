using System;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Inspector;
using PLUME.Viewer.Pickers;
using UnityEngine;

namespace PLUME.Tests
{
    public class PickerAndInspectorTests
    {
        [Test]
        public void GuidListRoundTripsAndSkipsInvalidEntries()
        {
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();

            var parsed = GuidList.Parse($" {a:N} , not-a-guid,,{b:D}");

            Assert.AreEqual(new[] { a, b }, parsed);
            Assert.AreEqual(new[] { a, b }, GuidList.Parse(GuidList.Format(parsed)));
            Assert.IsEmpty(GuidList.Parse(null));
        }

        [Test]
        public void DisplayNameSplitsWordsLikeTheUnityInspector()
        {
            Assert.AreEqual("Local Position", ComponentProperties.DisplayName("localPosition"));
            Assert.AreEqual("Enabled", ComponentProperties.DisplayName("enabled"));
            Assert.AreEqual("Use GUI Layout", ComponentProperties.DisplayName("useGUILayout"));
            Assert.AreEqual("World Position", ComponentProperties.DisplayName("World Position"));
        }

        [Test]
        public void ComponentIconsFollowTheComponentKind()
        {
            Assert.AreEqual(Icons.ForComponent("MeshRenderer"), Icons.ForComponent("LineRenderer"));
            Assert.AreEqual(Icons.ForComponent("BoxCollider"), Icons.ForComponent("CharacterController"));
            Assert.AreEqual(Icons.ForComponent("XRBaseInteractor"), Icons.ForComponent("XRBaseInteractable"));
            Assert.AreNotEqual(Icons.ForComponent("MeshRenderer"), Icons.ForComponent("CanvasRenderer"));
            Assert.AreNotEqual(Icons.ForComponent("Camera"), Icons.ForComponent("Light"));
            Assert.AreEqual(Icons.ForComponent("SomeUnknownScript"), Icons.ForComponent("AnotherScript"));
        }

        [Test]
        public void FormatIsShortAndCultureInvariant()
        {
            Assert.AreEqual("(1.5, 0, -2.125)", ComponentProperties.Format(new Vector3(1.5f, 0, -2.125f)));
            Assert.AreEqual("0.333", ComponentProperties.Format(1 / 3f));
            Assert.AreEqual("true", ComponentProperties.Format(true));
            Assert.AreEqual("None", ComponentProperties.Format(null));
        }
    }
}
