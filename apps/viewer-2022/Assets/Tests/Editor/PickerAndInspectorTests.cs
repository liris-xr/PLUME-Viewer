using System;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Inspector;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.UIElements;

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
        public void QueryMatchesWordsTypesAndTagsLikeTheUnityHierarchy()
        {
            var types = new[] { "Transform", "Light", "HDAdditionalLightData" };

            Assert.IsTrue(ObjectQuery.Parse("").IsEmpty);
            Assert.IsTrue(ObjectQuery.Parse("sun").Matches("directional light sun", types, "Untagged"));
            Assert.IsFalse(ObjectQuery.Parse("moon").Matches("directional light sun", types, "Untagged"));
            Assert.IsTrue(ObjectQuery.Parse("t:light").Matches("x", types, null));
            Assert.IsTrue(ObjectQuery.Parse("t:Light sun").Matches("directional light sun", types, null));
            Assert.IsFalse(ObjectQuery.Parse("t:Camera").Matches("x", types, null));
            Assert.IsTrue(ObjectQuery.Parse("tag:player").Matches("x", types, "Player"));
            Assert.IsFalse(ObjectQuery.Parse("tag:Player").Matches("x", types, "Untagged"));
        }

        [Test]
        public void ColumnFilterKeepsRowsContainingTheTextAndHavingAChosenValue()
        {
            var filter = new ColumnFilter();
            Assert.IsFalse(filter.IsActive);
            Assert.IsTrue(filter.Accepts(new[] { "Camera" }));

            filter.Text = "cam";
            Assert.IsTrue(filter.Accepts(new[] { "Transform", "Camera" }));
            Assert.IsFalse(filter.Accepts(new[] { "Light" }));

            filter.Text = "";
            filter.Chosen.Add("Light");
            Assert.IsTrue(filter.Accepts(new[] { "Light", "LensFlare" }));
            Assert.IsFalse(filter.Accepts(new[] { "Lights" }));

            filter.Clear();
            Assert.IsFalse(filter.IsActive);
        }

        [Test]
        public void TimeSpanFilterKeepsWhatExistsAtSomeTimeOfTheSpan()
        {
            var filter = new TimeSpanFilter { Start = 10, End = 20 };

            Assert.IsTrue(filter.Accepts(new TimeRange(0, 100)));
            Assert.IsTrue(filter.Accepts(new TimeRange(15, 15)));
            Assert.IsTrue(filter.Accepts(new TimeRange(20, 30)));
            Assert.IsFalse(filter.Accepts(new TimeRange(0, 9)));
            Assert.IsFalse(filter.Accepts(new TimeRange(21, 30)));

            filter.End = null;
            Assert.IsTrue(filter.Accepts(new TimeRange(50, 60)));

            filter.Clear();
            Assert.IsFalse(filter.IsActive);
        }

        [Test]
        public void PickerFieldAcceptsDroppedObjectsItCanReference()
        {
            var withCamera = new RecordObjectInfo(Guid.NewGuid());
            var camera = new RecordComponentInfo(Guid.NewGuid(), "Camera", withCamera);
            var light = new RecordComponentInfo(Guid.NewGuid(), "Light", withCamera);
            withCamera.ComponentList.Add(camera);
            withCamera.ComponentList.Add(light);
            var withoutCamera = new RecordObjectInfo(Guid.NewGuid());

            var gameObjects = new ObjectPickerField { RequiredComponents = new[] { "Camera" } };
            Assert.IsTrue(gameObjects.CanAccept(new RecordEntity(withCamera)));
            // A component stands for its GameObject, which has a camera.
            Assert.IsTrue(gameObjects.CanAccept(new RecordEntity(light)));
            Assert.IsFalse(gameObjects.CanAccept(new RecordEntity(withoutCamera)));
            Assert.IsFalse(gameObjects.CanAccept("not an object"));
            gameObjects.Accept(new RecordEntity(light));
            CollectionAssert.AreEqual(new[] { withCamera.Guid }, gameObjects.References);

            var cameras = new ObjectPickerField
                { RequiredComponents = new[] { "Camera" }, Reference = ObjectReference.Component, Multiple = true };
            Assert.IsFalse(cameras.CanAccept(new RecordEntity(light)));
            // A GameObject gives its component of the required type, once.
            cameras.Accept(new RecordEntity(withCamera));
            cameras.Accept(new RecordEntity(camera));
            CollectionAssert.AreEqual(new[] { camera.Guid }, cameras.References);
        }

        [Test]
        public void PickerFieldSaysWhenTheRecordHasNoneOfItsRequiredComponents()
        {
            var recorded = new[] { "Transform", "Camera" };

            Assert.AreEqual("No Camra in this record", ObjectPickerField.NoneRecorded(new[] { "Camra" }, recorded));
            Assert.AreEqual("No Camra or Lihgt in this record",
                ObjectPickerField.NoneRecorded(new[] { "Camra", "Lihgt" }, recorded));
            Assert.IsNull(ObjectPickerField.NoneRecorded(new[] { "Camra", "Camera" }, recorded));
            Assert.IsNull(ObjectPickerField.NoneRecorded(Array.Empty<string>(), recorded));
            Assert.IsNull(ObjectPickerField.NoneRecorded(new[] { "Camra" }, null), "The record is not indexed yet.");
        }

        [Test]
        public void FieldsAreMadeFromUxmlWithTheirAttributes()
        {
            var options = Resources.Load<VisualTreeAsset>("addon_field_options").CloneTree();

            var camera = options.Q<ObjectPickerField>("camera");
            Assert.AreEqual("Camera:", camera.label);
            CollectionAssert.AreEqual(new[] { "Camera" }, camera.RequiredComponents);
            Assert.AreEqual(ObjectReference.Component, camera.Reference);
            Assert.AreEqual("Result:", options.Q<ResultPickerField>("result").label);
            var colormap = options.Q<ColormapField>("colormap");
            Assert.AreEqual("Color map:", colormap.label);
            Assert.AreEqual(Colormap.Turbo, colormap.value);
        }

        [Test]
        public void ResultFieldListsTheResultsWhileInAPanel()
        {
            var views = new ViewportViews(Array.Empty<IViewportView>());
            var first = new AnalysisResultView(new FillingResult(), new ResultDescription("Test", 1, "", default));
            var second = new AnalysisResultView(new FillingResult(), new ResultDescription("Test", 2, "", default));
            views.Add(first);
            var field = new ResultPickerField("Result:", views) { value = second.Id };
            string Shown() => field.Q<PickerBox>().Q<Label>().text;
            // Made from UXML, it lists the player's results: there is no player here.
            var fromUxml = Resources.Load<VisualTreeAsset>("addon_field_options").CloneTree()
                .Q<ResultPickerField>("result");

            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            var document = new GameObject("Panel").AddComponent<UIDocument>();
            try
            {
                document.panelSettings = settings;
                document.rootVisualElement.Add(fromUxml);
                Assert.IsFalse(fromUxml.enabledSelf);
                Assert.IsFalse(field.enabledSelf, "Not listed until in a panel.");

                document.rootVisualElement.Add(field);
                Assert.IsTrue(field.enabledSelf);
                Assert.AreEqual("None", Shown());
                Assert.IsNull(field.Picked);

                views.Add(second);
                Assert.AreEqual("Test 2", Shown(), "A result added since is listed.");
                Assert.AreSame(second.Result, field.Picked);

                field.RemoveFromHierarchy();
                views.Remove(first);
                views.Remove(second);
                Assert.IsTrue(field.enabledSelf, "Out of the panel, it no longer follows the views.");
                Assert.AreEqual("Test 2", Shown());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(document.gameObject);
                UnityEngine.Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void SelectionTogglesAndAddsLikeTheUnityEditor()
        {
            Guid a = Guid.NewGuid(), b = Guid.NewGuid();
            var changes = 0;
            Action<Guid> onChanged = _ => changes++;
            ViewerSelection.changed += onChanged;

            try
            {
                ViewerSelection.Select(a);
                ViewerSelection.Select(a);
                Assert.AreEqual(1, changes, "Selecting the same object again changes nothing.");

                ViewerSelection.Toggle(b);
                CollectionAssert.AreEqual(new[] { a, b }, ViewerSelection.Objects);
                Assert.AreEqual(b, ViewerSelection.GameObject, "The object selected last is the active one.");

                ViewerSelection.Add(new[] { a });
                CollectionAssert.AreEqual(new[] { b, a }, ViewerSelection.Objects);

                ViewerSelection.Toggle(a);
                CollectionAssert.AreEqual(new[] { b }, ViewerSelection.Objects);

                ViewerSelection.Select(Guid.Empty);
                Assert.IsEmpty(ViewerSelection.Objects);
                Assert.AreEqual(Guid.Empty, ViewerSelection.GameObject);
            }
            finally
            {
                ViewerSelection.changed -= onChanged;
                ViewerSelection.Select(Guid.Empty);
            }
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
