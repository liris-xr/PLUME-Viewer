using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace PLUME.Tests
{
    // What a viewport shows and says of it, without its UI: the views here draw nothing and the frames have no camera.
    public class ViewportViewModelTests
    {
        // A view whose instance saves its settings, says its message and fails if told to.
        private sealed class FakeView : IViewportView
        {
            public string Settings;
            public (string Text, HelpBoxMessageType Type)? Message;
            public bool ThrowOnUpdate;

            // The settings it was last shown with.
            public string ShownSettings;

            public FakeView(string id, string name, string category) => (Id, Name, Category) = (id, name, category);

            public string Id { get; }
            public string Name { get; }
            public string Category { get; }
            public string Caption => Name;
            public IReadOnlyList<string> Warnings => Array.Empty<string>();

            public IViewportViewInstance Show(ViewportSlots slots, string savedState)
            {
                ShownSettings = Settings = savedState;
                slots.Message = Message;
                return new Instance(this);
            }

            private sealed class Instance : IViewportViewInstance
            {
                private readonly FakeView _view;

                public Instance(FakeView view) => _view = view;

                public void Update(in ViewportFrame frame)
                {
                    if (_view.ThrowOnUpdate)
                        throw new InvalidOperationException("update failed");
                }

                public string SaveState() => _view.Settings;

                public void Dispose()
                {
                }
            }
        }

        private static readonly ResultDescription Position =
            new("Position Heatmap", 3, "Main → PB Ground", new TimeRange(0, 19.7));

        private ViewportViews _views;
        private FakeView _depth;
        private FakeView _normals;
        private readonly List<ViewportViewModel> _viewports = new();

        [SetUp]
        public void SetUp()
        {
            _depth = new FakeView(BufferViewportView.IdOf(BufferView.Depth), "Depth", ViewportViews.Buffers);
            _normals = new FakeView(BufferViewportView.IdOf(BufferView.Normals), "Normals", ViewportViews.Buffers);
            _views = new ViewportViews(new IViewportView[] { _depth, _normals });
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var viewport in _viewports)
                viewport.Dispose();
            _viewports.Clear();
        }

        private ViewportViewModel Viewport(string state = null)
        {
            var host = new ViewportViewHost(_views, new VisualElement(), new Annotations(), null);
            var viewport = new ViewportViewModel(_views, host, state);
            _viewports.Add(viewport);
            return viewport;
        }

        private FakeView Result(string name)
        {
            var result = new FakeView($"analysis/{name}", name, ViewportViews.Analysis);
            _views.Add(result);
            return result;
        }

        private static ViewportFrame Frame => new(null, 0, Vector2Int.zero, 0, null);

        [Test]
        public void GoingBackToBuffers_RestoresTheLastBufferWithItsSettings()
        {
            var viewport = Viewport();
            viewport.ChooseKind(ViewKind.Buffers);
            Assert.That(viewport.View, Is.SameAs(_depth), "first the kind's first view");

            viewport.Show(_normals);
            _normals.Settings = "half opacity";
            viewport.ChooseKind(ViewKind.Rgb);
            Assert.That(viewport.View, Is.Null);

            viewport.ChooseKind(ViewKind.Buffers);

            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Buffers));
            Assert.That(viewport.View, Is.SameAs(_normals));
            Assert.That(_normals.ShownSettings, Is.EqualTo("half opacity"));
        }

        [Test]
        public void AViewThatThrows_FallsBackToTheRenderWithTheError()
        {
            var broken = Result("Broken");
            broken.ThrowOnUpdate = true;
            var viewport = Viewport();
            var saves = 0;
            viewport.StateChanged += () => saves++;
            viewport.Show(broken);
            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Analysis));
            LogAssert.Expect(LogType.Exception, new Regex("update failed"));

            viewport.Update(Frame);

            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Rgb));
            Assert.That(viewport.View, Is.Null);
            Assert.That(viewport.ShowsNoView, Is.False, "the camera renders again");
            Assert.That(viewport.Title, Is.EqualTo("Viewport"));
            Assert.That(viewport.Message, Is.EqualTo((
                "Broken failed while updating and was closed. Details in the Console.", (string)null,
                HelpBoxMessageType.Error)));
            Assert.That(saves, Is.EqualTo(2), "the layout saved with the view, then with the render");
        }

        [Test]
        public void AResultBeingGenerated_TitlesItsTabWithItsProgress()
        {
            var view = new AnalysisResultView(null, Position, progress: () => 0.45f);
            _views.Add(view);
            var viewport = Viewport();
            var titles = new List<string>();
            viewport.TitleChanged += () => titles.Add(viewport.Title);

            viewport.Show(view);
            viewport.Update(Frame);

            Assert.That(viewport.Title, Is.EqualTo("Position Heatmap 3 · 45 %"));
            Assert.That(viewport.TitleTooltip,
                Is.EqualTo("Viewport · Position Heatmap 3 · Main → PB Ground · 0:00–0:19.7"));
            Assert.That(viewport.GeneratingText, Is.EqualTo("Generating Position Heatmap 3 · 45 %"));

            view.Result = new FillingResult();
            viewport.Update(Frame);

            Assert.That(viewport.GeneratingText, Is.Null);
            CollectionAssert.AreEqual(
                new[] { "Position Heatmap 3", "Position Heatmap 3 · 45 %", "Position Heatmap 3" }, titles);
        }

        [Test]
        public void ARenamedResult_TitlesItsTabWithItsNameCutShort_AndInFullInItsTooltip()
        {
            var view = new AnalysisResultView(new FillingResult(), Position);
            _views.Add(view);
            var viewport = Viewport();
            viewport.Show(view);
            var titleChanges = 0;
            viewport.TitleChanged += () => titleChanges++;

            view.CustomName = "Participant 3, second session in the lab";
            _views.NotifyChanged();

            Assert.That(titleChanges, Is.EqualTo(1));
            Assert.That(viewport.Title, Is.EqualTo("Participant 3, second s…"));
            Assert.That(viewport.Title.Length, Is.EqualTo(24));
            Assert.That(viewport.TitleTooltip, Is.EqualTo(
                "Viewport · Participant 3, second session in the lab · Main → PB Ground · 0:00–0:19.7"));
        }

        [Test]
        public void ABufferTitlesItsTabAfterItsViewport_NumberedWhileSeveralAreOpen()
        {
            var first = Viewport();
            var second = Viewport();
            second.ChooseKind(ViewKind.Buffers);

            Assert.That(first.Title, Is.EqualTo("Viewport 1"));
            Assert.That(second.Title, Is.EqualTo("Viewport 2 · Depth"));
            Assert.That(second.TitleTooltip, Is.EqualTo("Viewport 2 · Depth"));

            var titleChanges = 0;
            second.TitleChanged += () => titleChanges++;
            _viewports.Remove(first);
            first.Dispose();

            Assert.That(second.Title, Is.EqualTo("Viewport · Depth"));
            Assert.That(titleChanges, Is.EqualTo(1));
        }

        [Test]
        public void TheMessage_IsWhyTheViewFailed_ElseWhyNoneIsShown_ElseTheViewsOwn()
        {
            var warned = Result("Warned");
            warned.Message = ("Hello", HelpBoxMessageType.Warning);
            var viewport = Viewport();

            viewport.Show(warned);
            Assert.That(viewport.Message, Is.EqualTo(("Hello", (string)null, HelpBoxMessageType.Warning)));

            warned.ThrowOnUpdate = true;
            LogAssert.Expect(LogType.Exception, new Regex("update failed"));
            viewport.Update(Frame);
            Assert.That(viewport.Message?.Type, Is.EqualTo(HelpBoxMessageType.Error));

            _views.Remove(warned);
            viewport.ChooseKind(ViewKind.Analysis);
            Assert.That(viewport.Message, Is.EqualTo((
                "No result to show. Generate one from Window ▸ Analysis.", (string)null, HelpBoxMessageType.Info)));
        }

        [TestCase("a\nb\nc", "a\nb\nc", null)]
        [TestCase("a\nb\nc\nd\ne", "a\nb\nand 3 more", "a\nb\nc\nd\ne")]
        public void AMessageOfManyLines_ShowsTheFirstAndHowManyMore_AllInItsTooltip(string message, string text,
            string tooltip)
        {
            var warned = Result("Warned");
            warned.Message = (message, HelpBoxMessageType.Warning);
            var viewport = Viewport();

            viewport.Show(warned);

            Assert.That(viewport.Message, Is.EqualTo((text, tooltip, HelpBoxMessageType.Warning)));
        }

        [Test]
        public void TheAnalysisKindWithoutResults_SaysHowToGenerateOne()
        {
            var viewport = Viewport();

            viewport.ChooseKind(ViewKind.Analysis);

            Assert.That(viewport.ShowsNoView, Is.True);
            Assert.That(viewport.ViewCategory, Is.EqualTo(ViewportViews.Analysis));
            Assert.That(viewport.Title, Is.EqualTo("Viewport · Analysis"));
            Assert.That(viewport.Message?.Text, Is.EqualTo("No result to show. Generate one from Window ▸ Analysis."));
        }

        [Test]
        public void AResultRemoved_SaysWhy_AndToChooseAnother_OrToGenerateOne()
        {
            var cancelled = Result("Position Heatmap 3");
            var other = Result("Position Heatmap 4");
            var viewport = Viewport();

            viewport.Show(cancelled);
            _views.Remove(cancelled, "Position Heatmap 3 was cancelled.");
            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Analysis));
            Assert.That(viewport.Message?.Text,
                Is.EqualTo("Position Heatmap 3 was cancelled. Choose another in Result."));

            viewport.Show(other);
            _views.Remove(other);
            Assert.That(viewport.Message?.Text, Is.EqualTo("Result deleted. Generate one from Window ▸ Analysis."));
        }

        [Test]
        public void ABufferRemoved_SaysToChooseAnother()
        {
            var viewport = Viewport();
            viewport.ChooseKind(ViewKind.Buffers);

            _views.Remove(_depth);

            Assert.That(viewport.ShowsNoView, Is.True);
            Assert.That(viewport.Message?.Text, Is.EqualTo("Buffer deleted. Choose another in Buffer."));
        }

        [Test]
        public void ALayoutSaved_OpensOnItsView_WithItsSettingsAndAspectRatio()
        {
            var viewport = Viewport();
            viewport.Aspect = 2;
            viewport.Show(_normals);
            _normals.Settings = "half opacity";

            var restored = Viewport(viewport.SaveState());

            Assert.That(restored.Aspect, Is.EqualTo(2));
            Assert.That(restored.Kind, Is.EqualTo(ViewKind.Buffers));
            Assert.That(restored.View, Is.SameAs(_normals));
            Assert.That(_normals.ShownSettings, Is.EqualTo("half opacity"));
        }

        [Test]
        public void ALayoutWhoseResultIsGone_ShowsTheAnalysisEmptyState_WithoutAFailure(
            [Values("analysis/gone", "")] string viewId)
        {
            Result("Position Heatmap 4");

            var viewport = Viewport(
                $"{{\"aspect\":0,\"viewKind\":\"Analysis\",\"viewId\":\"{viewId}\",\"viewState\":\"x\"}}");

            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Analysis));
            Assert.That(viewport.View, Is.Null);
            Assert.That(viewport.Message, Is.EqualTo((
                "No result shown. Choose one in Result.", (string)null, HelpBoxMessageType.Info)));
        }

        [Test]
        public void ALayoutSavedBeforeTheViews_ShowsItsBufferWithItsSettings()
        {
            var viewport = Viewport(
                "{\"aspect\":2,\"view\":{\"viewName\":\"Depth\",\"colormapName\":\"Magma\",\"opacity\":0.5}," +
                "\"viewKind\":\"Buffers\"}");

            Assert.That(viewport.Aspect, Is.EqualTo(2));
            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Buffers));
            Assert.That(viewport.View, Is.SameAs(_depth));
            var settings = JsonUtility.FromJson<BufferViewSettings>(_depth.ShownSettings);
            Assert.That(settings.opacity, Is.EqualTo(0.5f));
            Assert.That(settings.colormap, Is.EqualTo(Colormap.Magma));
        }

        [Test]
        public void ALayoutSavingItsBufferAsANumber_ShowsThatBuffer()
        {
            var viewport = Viewport("{\"aspect\":0,\"view\":{\"view\":" + (int)BufferView.Normals + "}}");

            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Buffers));
            Assert.That(viewport.View, Is.SameAs(_normals));
        }

        [Test]
        public void ALayoutSavedBeforeTheView_ShowsTheRender([Values(null, "3", "Free;3")] string state)
        {
            var viewport = Viewport(state);

            Assert.That(viewport.Aspect, Is.EqualTo(state == null ? 0 : 3));
            Assert.That(viewport.Kind, Is.EqualTo(ViewKind.Rgb));
            Assert.That(viewport.View, Is.Null);
            Assert.That(viewport.Title, Is.EqualTo("Viewport"));
        }

        // As the right eye's viewport beside the left eye's.
        [Test]
        public void AMirror_ShowsTheOthersViewWithItsSettings_ThenItsRender_WithoutBeingListed()
        {
            var left = Viewport();
            left.Show(_normals);
            _normals.Settings = "half opacity";
            var host = new ViewportViewHost(_views, new VisualElement(), new Annotations(), null);
            var right = new ViewportViewModel(_views, host, null, listed: false);
            _viewports.Add(right);

            right.Mirror(left.SaveState());

            Assert.That(_views.Viewports, Is.EqualTo(new IViewport[] { left }));
            Assert.That(right.View, Is.SameAs(_normals));
            Assert.That(_normals.ShownSettings, Is.EqualTo("half opacity"));

            left.ChooseKind(ViewKind.Rgb);
            right.Mirror(left.SaveState());

            Assert.That(right.Kind, Is.EqualTo(ViewKind.Rgb));
            Assert.That(right.View, Is.Null);
        }
    }
}
