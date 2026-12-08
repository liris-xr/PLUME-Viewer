using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Trajectory;
using UnityEngine.UIElements;

namespace PLUME.Tests
{
    // How results are named, renamed and searched, and what their viewports say of them.
    public class ResultNamesTests
    {
        private static readonly ResultDescription Position =
            new("Position Heatmap", 2, "Main → PB Ground", 0, 19_700_000_000);

        [TestCase(0ul, "0:00")]
        [TestCase(19_700_000_000ul, "0:19.7")]
        [TestCase(59_960_000_000ul, "1:00")]
        [TestCase(65_250_000_000ul, "1:05.3")]
        [TestCase(3_723_400_000_000ul, "1:02:03.4")]
        public void TimesAreCompact(ulong nanoseconds, string expected)
        {
            Assert.That(ResultDescription.CompactTime(nanoseconds), Is.EqualTo(expected));
        }

        [Test]
        public void TheDefaultNameIsTheAnalysisAndNumber_TheSummaryWhatItIsGeneratedFrom()
        {
            Assert.That(Position.DefaultName, Is.EqualTo("Position Heatmap 2"));
            Assert.That(Position.Summary, Is.EqualTo("Main → PB Ground · 0:00–0:19.7"));
            Assert.That(new ResultDescription("Trajectory", 1, "", 0, 0).Summary, Is.EqualTo("0:00–0:00"));
        }

        [Test]
        public void TheCaptionIsTheNameAndSummary_AndAnEmptyNameRestoresTheDefaultOne()
        {
            var view = new AnalysisResultView(new TrajectoryAnalysisModuleResult(), Position);
            Assert.That(view.Name, Is.EqualTo("Position Heatmap 2"));
            Assert.That(view.Caption, Is.EqualTo("Position Heatmap 2 · Main → PB Ground · 0:00–0:19.7"));

            view.CustomName = "  Participant 3  ";
            Assert.That(view.Name, Is.EqualTo("Participant 3"));
            Assert.That(view.Caption, Is.EqualTo("Participant 3 · Main → PB Ground · 0:00–0:19.7"));

            view.CustomName = " ";
            Assert.That(view.CustomName, Is.Null);
            Assert.That(view.Name, Is.EqualTo("Position Heatmap 2"));
        }

        [Test]
        public void TheShortNameIsTheNameCutShort()
        {
            var view = new AnalysisResultView(new TrajectoryAnalysisModuleResult(), Position);
            Assert.That(view.ShortName, Is.EqualTo("Position Heatmap 2"));

            view.CustomName = "Participant 3";
            Assert.That(view.ShortName, Is.EqualTo("Participant 3"));

            view.CustomName = "Participant 3, second session in the lab";
            Assert.That(view.ShortName, Is.EqualTo("Participant 3, second s…"));
            Assert.That(view.ShortName.Length, Is.EqualTo(24));
        }

        [TestCase("", true)]
        [TestCase("ground main", true)]
        [TestCase("POSITION heatmap 2", true)]
        [TestCase("0:19.7", true)]
        [TestCase("Participant", true)]
        [TestCase("gaze", false)]
        public void ResultsAreSearchedByNameAndParameters(string search, bool expected)
        {
            var view = new AnalysisResultView(new TrajectoryAnalysisModuleResult(), Position)
                { CustomName = "Participant 3" };
            Assert.That(ResultPickerField.Matches(view, search), Is.EqualTo(expected));
        }

        [Test]
        public void HidingAViewClearsItsCaptionAndToolbarControl()
        {
            var view = new CaptionedView();
            var host = new ViewportViewHost(new ViewportViews(new IViewportView[] { view }), new VisualElement(),
                new VisualElement(), null);
            try
            {
                host.Show(view, null);
                Assert.That(host.Slots.Caption, Is.EqualTo("Captioned"));
                Assert.That(host.Slots.ToolbarControl?.Label, Is.EqualTo("Width"));
                host.Slots.ToolbarControl?.Changed(0.5f);
                Assert.That(view.Width, Is.EqualTo(0.5f));

                host.Show(null, null);
                Assert.That(host.Slots.Caption, Is.Null);
                Assert.That(host.Slots.ToolbarControl, Is.Null);
            }
            finally
            {
                host.Dispose();
            }
        }

        private sealed class CaptionedView : IViewportView
        {
            public float Width;
            public string Id => "test/captioned";
            public string Name => "Captioned";
            public string Category => ViewportViews.Analysis;

            public IViewportViewInstance Show(ViewportSlots slots, string savedState)
            {
                slots.Caption = Name;
                slots.ToolbarControl = ToolbarControlSpec.Numeric("Width", 0, 1, "m", Width, v => Width = v);
                return new Instance();
            }

            private sealed class Instance : IViewportViewInstance
            {
                public void Update(in ViewportFrame frame)
                {
                }

                public string SaveState() => null;

                public void Dispose()
                {
                }
            }
        }

        [Test]
        public void AToggleControlCallsBackWithItsState()
        {
            bool? set = null;
            var toggle = ToolbarControlSpec.Toggle("Markers", true, on => set = on);
            Assert.That(toggle.Kind, Is.EqualTo(ToolbarControlKind.Toggle));
            Assert.That(toggle.Value, Is.EqualTo(1));
            toggle.Changed(0);
            Assert.That(set, Is.False);
        }
    }
}
