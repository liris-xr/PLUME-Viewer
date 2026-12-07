using System.Linq;
using NUnit.Framework;
using PLUME.Sample.Unity;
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
            Assert.AreEqual("Layers 0, 3", ComponentProperties.Format(9, isMask: true));
            Assert.AreEqual("Layer 0", ComponentProperties.Format(1u, isMask: true));
            Assert.AreEqual("9", ComponentProperties.Format(9));
        }

        [TestCase("field_of_view", "fieldOfView")]
        [TestCase("allow_hdr", "allowHDR")]
        [TestCase("pixel_rect", "pixelRect")]
        [TestCase("culling_matrix", null)]
        public void MemberFor_MatchesTheCamelCaseNameWhateverTheAcronymCase(string field, string expected)
        {
            var members = new[] { "fieldOfView", "allowHDR", "pixelRect", "pixelWidth" };
            Assert.AreEqual(expected, ComponentProperties.MemberFor(CameraUpdate.Descriptor.FindFieldByName(field),
                members));
        }

        [Test]
        public void RecordedFields_SkipTheComponentAndFlattenSharedProperties()
        {
            var paths = ComponentProperties.RecordedFields(BoxColliderUpdate.Descriptor)
                .Select(path => string.Join(".", path.Select(field => field.Name))).ToArray();

            CollectionAssert.DoesNotContain(paths, "component");
            CollectionAssert.IsSubsetOf(new[] { "collider.enabled", "collider.is_trigger", "center", "size" }, paths);
        }

        private static readonly CopyContext Context = new("Main Camera", "XR Origin/Main Camera", "Camera",
            System.Guid.Parse("199b9d0d8912472986dffd0aa33a3080"), 19_725_000_000);

        private static readonly CopiedValue[] Values =
        {
            new("Field Of View", "fieldOfView", "50.5", true),
            new("Sensor Size", "sensorSize", "36, 24", true),
            new("Aperture", "aperture", "16", false)
        };

        [Test]
        public void FormatExact_KeepsFullPrecision()
        {
            Assert.AreEqual("0.1, 5.5, -11", ComponentProperties.FormatExact(new Vector3(0.1f, 5.5f, -11)));
            var third = 1 / 3f;
            Assert.AreEqual(third, float.Parse(ComponentProperties.FormatExact(third),
                System.Globalization.CultureInfo.InvariantCulture));
            Assert.AreEqual("", ComponentProperties.FormatExact(ComponentProperties.NotRecordedYet));
        }

        [Test]
        public void ToTsv_GivesTheContextThenOneRowPerValue()
        {
            var expected =
                "# Main Camera / Camera\tt=00:00:19.725\ttime_ns=19725000000\tpath=XR Origin/Main Camera\t" +
                "guid=199b9d0d8912472986dffd0aa33a3080\n" +
                "name\tmember\tvalue\trecorded\n" +
                "Field Of View\tfieldOfView\t50.5\tyes\n" +
                "Sensor Size\tsensorSize\t36, 24\tyes\n" +
                "Aperture\taperture\t16\tno";
            Assert.AreEqual(expected, ComponentProperties.ToTsv(Context, Values));
        }

        [Test]
        public void ToJson_SeparatesRecordedValuesAndKeepsNumbersAsNumbers()
        {
            var expected =
                "{\"object\":\"Main Camera\",\"path\":\"XR Origin/Main Camera\",\"component\":\"Camera\"," +
                "\"guid\":\"199b9d0d8912472986dffd0aa33a3080\",\"time_ns\":19725000000," +
                "\"recorded\":{\"fieldOfView\":50.5,\"sensorSize\":\"36, 24\"},\"other\":{\"aperture\":16}}";
            Assert.AreEqual(expected, ComponentProperties.ToJson(Context, Values));
        }

        [Test]
        public void Parts_SplitBoundsMatricesAndLongListsOnly()
        {
            var bounds = ComponentProperties.Parts(new Bounds(Vector3.one, Vector3.one * 4)).Value;
            Assert.IsFalse(bounds.Folded);
            Assert.AreEqual(new Vector3(2, 2, 2), bounds.Parts[1].Value);
            Assert.AreEqual("extents", bounds.Parts[1].Key);

            Assert.AreEqual("(3)", ComponentProperties.Parts(new object[] { 1, 2, 3 }).Value.Summary);
            Assert.AreEqual(4, ComponentProperties.Parts(Matrix4x4.identity).Value.Parts.Length);
            Assert.IsNull(ComponentProperties.Parts(new object[] { 1, 2 }));
            Assert.IsNull(ComponentProperties.Parts(Vector3.one));
            Assert.IsNull(ComponentProperties.Parts(new Rect(0, 0, 1, 1)));
        }

        [System.Flags]
        private enum Views
        {
            Game = 1,
            SceneView = 2,
            Preview = 4
        }

        [Test]
        public void AsEnum_NamesDefinedValues()
        {
            var value = ComponentProperties.AsEnum(1, typeof(CameraClearFlags));
            Assert.AreEqual(CameraClearFlags.Skybox, value);
            Assert.AreEqual("Skybox", ComponentProperties.Format(value));
            Assert.AreEqual("Skybox", ComponentProperties.FormatCopiedValue(value));
            Assert.AreEqual("Skybox (1)", ComponentProperties.FormatExact(value));
        }

        [Test]
        public void AsEnum_CombinesFlags()
        {
            Assert.AreEqual("Game, SceneView", ComponentProperties.Format(ComponentProperties.AsEnum(3, typeof(Views))));
            Assert.AreEqual(9u, ComponentProperties.AsEnum(9u, typeof(Views)));
        }

        [Test]
        public void AsEnum_KeepsUndefinedValuesAndUnresolvedMembersAsNumbers()
        {
            Assert.AreEqual(7, ComponentProperties.AsEnum(7, typeof(CameraClearFlags)));
            Assert.AreEqual("7", ComponentProperties.Format(ComponentProperties.AsEnum(7, typeof(CameraClearFlags))));
            Assert.AreEqual(3, ComponentProperties.AsEnum(3, null));
            Assert.AreEqual(3, ComponentProperties.AsEnum(3, typeof(float)));
            Assert.AreEqual(-1, ComponentProperties.AsEnum(-1, typeof(Views)));
        }

        [Test]
        public void Format_ShowsRectAndRotationReadably()
        {
            Assert.AreEqual("x 0  y 0  w 1  h 1", ComponentProperties.Format(new Rect(0, 0, 1, 1)));
            Assert.AreEqual("(90°, 0°, 0°)", ComponentProperties.Format(Quaternion.Euler(90, 0, 0)));
        }
    }
}
