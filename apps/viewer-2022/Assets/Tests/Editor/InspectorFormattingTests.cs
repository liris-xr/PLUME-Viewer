using NUnit.Framework;
using PLUME.Viewer.Inspector;
using UnityEngine;

namespace PLUME.Tests
{
    public class InspectorFormattingTests
    {
        [TestCase("localPosition", "Local Position")]
        [TestCase("allowHDR", "Allow HDR")]
        [TestCase("useGUILayout", "Use GUI Layout")]
        [TestCase("cookieSize2D", "Cookie Size 2D")]
        [TestCase("spotIESCutoffPercent01", "Spot IES Cutoff Percent 01")]
        public void DisplayName_SplitsWordsAcronymsAndDigits(string member, string expected)
        {
            Assert.AreEqual(expected, ComponentProperties.DisplayName(member));
        }

        [Test]
        public void Format_ShowsHugeAndTinyFloatsInScientificNotation()
        {
            Assert.AreEqual("1.5e+11", ComponentProperties.Format(150000000000f));
            Assert.AreEqual("1e-4", ComponentProperties.Format(0.0001f));
            Assert.AreEqual("0.3", ComponentProperties.Format(0.3f));
        }

        [Test]
        public void Format_ShowsMasksAsLayers()
        {
            Assert.AreEqual("Everything", ComponentProperties.Format(-1, isMask: true));
            Assert.AreEqual("Nothing", ComponentProperties.Format(0, isMask: true));
            Assert.AreEqual("0, 3", ComponentProperties.Format(9, isMask: true));
            Assert.AreEqual("9", ComponentProperties.Format(9));
        }

        [Test]
        public void Format_ShowsRectAndRotationReadably()
        {
            Assert.AreEqual("x 0  y 0  w 1  h 1", ComponentProperties.Format(new Rect(0, 0, 1, 1)));
            Assert.AreEqual("(90°, 0°, 0°)", ComponentProperties.Format(Quaternion.Euler(90, 0, 0)));
        }
    }
}
