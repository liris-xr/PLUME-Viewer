using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PLUME.Viewer;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Tests
{
    // The analysis layers: results of different analyses stacked, shown in the viewports showing their layer; and what
    // becomes of a result once generated, as asked after Generate.
    public class AnalysisLayersTests
    {
        // Where the tests keep the After Generate preference, not to change the user's.
        internal const string PrefsKey = "PLUME.Tests.AfterGenerate";

        private ViewportViews _views;
        private AnalysisLayers _layers;
        private ResultPlacement _placement;
        private FakeLayerView _heatmap;
        private FakeLayerView _scanpath;
        private FakeLayerView _position;
        private readonly List<ViewportViewModel> _viewports = new();

        [SetUp]
        public void SetUp()
        {
            _views = new ViewportViews(Array.Empty<IViewportView>());
            _layers = new AnalysisLayers(_views);
            _placement = new ResultPlacement(_layers, _views, PrefsKey);
            // Of three analyses.
            _heatmap = new FakeLayerView("analysis/gaze", "Eye Gaze Heatmap 1");
            _scanpath = new FakeLayerView("visualizer/scanpath", "Scanpath 1");
            _position = new FakeLayerView("analysis/position", "Position Heatmap 1");
            foreach (var view in new[] { _heatmap, _scanpath, _position })
                _views.Add(view);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var viewport in _viewports)
                viewport.Dispose();
            _viewports.Clear();
            PlayerPrefs.DeleteKey(PrefsKey);
        }

        private ViewportViewModel Viewport()
        {
            var viewport = TestViewport.Create(_views, _layers);
            _viewports.Add(viewport);
            return viewport;
        }

        private static IEnumerable<IViewportView> ViewsOf(AnalysisLayer layer) =>
            layer.Entries.Select(entry => entry.View);

        [Test]
        public void ALayer_StacksResultsOfDifferentAnalyses_EachOnTopOnce()
        {
            var changes = 0;
            _layers.Changed += () => changes++;

            var gaze = _layers.Add("Gaze");
            _layers.AddEntry(gaze, _heatmap);
            _layers.AddEntry(gaze, _scanpath);
            _layers.AddEntry(gaze, _heatmap);
            var other = _layers.Add("Gaze");
            _layers.AddEntry(other, _heatmap);

            Assert.That(ViewsOf(gaze), Is.EqualTo(new[] { _heatmap, _scanpath }), "the heatmap at the bottom");
            Assert.That(ViewsOf(other), Is.EqualTo(new[] { _heatmap }), "in several layers");
            Assert.That(_layers.All.Select(layer => layer.Name), Is.EqualTo(new[] { "Gaze", "Gaze (2)" }));
            Assert.That(gaze.Entries.All(entry => entry.Visible), Is.True);
            Assert.That(changes, Is.EqualTo(5), "not for the entry already there");
        }

        [Test]
        public void EntriesAreMoved_ShownAndHidden_AndRemoved()
        {
            var layer = _layers.Add("Mixed");
            foreach (var view in new[] { _position, _heatmap, _scanpath })
                _layers.AddEntry(layer, view);

            _layers.MoveEntry(layer, _scanpath, 0);
            Assert.That(ViewsOf(layer), Is.EqualTo(new[] { _scanpath, _position, _heatmap }));
            _layers.MoveEntry(layer, _scanpath, 10);
            Assert.That(ViewsOf(layer), Is.EqualTo(new[] { _position, _heatmap, _scanpath }), "clamped to the top");

            _layers.SetVisible(layer, _heatmap, false);
            Assert.That(layer.Entries.Select(entry => entry.Visible), Is.EqualTo(new[] { true, false, true }));

            _layers.RemoveEntry(layer, _position);
            Assert.That(ViewsOf(layer), Is.EqualTo(new[] { _heatmap, _scanpath }));
        }

        [Test]
        public void LayersAreRenamedUniquely_AndRemovedWithoutTheirResults()
        {
            var first = _layers.Add();
            var second = _layers.Add("");
            _layers.AddEntry(second, _position);

            Assert.That((first.Name, second.Name), Is.EqualTo(("Layer 1", "Layer 2")));
            _layers.Rename(second, " Layer 1 ");
            Assert.That(second.Name, Is.EqualTo("Layer 1 (2)"));
            _layers.Rename(second, " ");
            Assert.That(second.Name, Is.EqualTo("Layer 1 (2)"), "an empty name keeps it");

            _layers.Remove(second);

            Assert.That(_layers.All, Is.EqualTo(new[] { first }));
            Assert.That(_views.All, Does.Contain(_position), "the result stays");
        }

        [Test]
        public void AResultDeleted_LeavesEveryLayer_AndTheViewportsShowingThem_BeforeItIsReleased()
        {
            var layers = new[] { _layers.Add("A"), _layers.Add("B") };
            foreach (var layer in layers)
            {
                _layers.AddEntry(layer, _heatmap);
                _layers.AddEntry(layer, _scanpath);
            }

            var viewports = layers.Select(layer =>
            {
                var viewport = Viewport();
                viewport.ShowLayer(layer);
                return viewport;
            }).ToList();
            Assert.That(viewports.Select(viewport => viewport.ShownViews().Count), Is.All.EqualTo(2));

            _views.Remove(_heatmap);

            Assert.That(layers.Select(layer => ViewsOf(layer).Single()), Is.All.SameAs(_scanpath));
            Assert.That(viewports.Select(viewport => viewport.ShownViews().Single()), Is.All.SameAs(_scanpath));
        }

        [Test]
        public void ANewResultsLayer_ShowsInTheFirstViewportShowingTheRenderAndNoLayer_UnlessOneShowsIt()
        {
            var buffers = Viewport();
            buffers.ChooseKind(ViewKind.Buffers);
            var other = _layers.Add("Other");
            var showingOther = Viewport();
            showingOther.ShowLayer(other);
            var first = Viewport();
            var second = Viewport();

            var added = _placement.Add(_heatmap, Array.Empty<AnalysisLayer>(), "Gaze");

            Assert.That(added.Single().Name, Is.EqualTo("Gaze"));
            Assert.That(first.Layer, Is.SameAs(added.Single()));
            Assert.That((buffers.Layer, showingOther.Layer, second.Layer),
                Is.EqualTo(((AnalysisLayer)null, other, (AnalysisLayer)null)));

            _placement.Add(_scanpath, added, null);

            Assert.That(second.Layer, Is.Null, "its layer already shown");
            Assert.That(first.ShownViews(), Is.EqualTo(new[] { _heatmap, _scanpath }));
        }

        [Test]
        public void TheDialog_AddsTheResultToTheLayersTicked_AndToANewOneNamedAfterIt()
        {
            var gaze = _layers.Add("Gaze");
            _layers.AddEntry(gaze, _heatmap);
            var position = _layers.Add("Position");
            var dialog = new AddToLayersDialog(_placement, _scanpath, () => Assert.Fail("discarded"));
            var root = new VisualElement();
            dialog.Show(root);

            Assert.That(dialog.LayerToggles.Select(choice => (choice.Layer, choice.Toggle.value)),
                Is.EqualTo(new[] { (gaze, false), (position, false) }));
            Assert.That((dialog.NewLayer.value, dialog.NewLayerName.value), Is.EqualTo((true, "Scanpath 1")));

            dialog.LayerToggles[0].Toggle.value = true;
            dialog.Add();

            Assert.That(ViewsOf(gaze), Is.EqualTo(new IViewportView[] { _heatmap, _scanpath }));
            Assert.That(ViewsOf(position), Is.Empty);
            Assert.That(_layers.All.Select(layer => layer.Name), Is.EqualTo(new[] { "Gaze", "Position", "Scanpath 1" }));
            Assert.That(ViewsOf(_layers.All[2]), Is.EqualTo(new[] { _scanpath }));
            Assert.That(root.childCount, Is.Zero, "closed");
            Assert.That(_placement.AfterGenerate, Is.EqualTo(AfterGenerate.Ask), "asked again");
        }

        [Test]
        public void TheDialog_OffersAddingOnlyOnceALayerIsTicked()
        {
            var gaze = _layers.Add("Gaze");
            var dialog = new AddToLayersDialog(_placement, _position, () => { });

            dialog.NewLayer.value = false;
            dialog.Add();
            Assert.That(ViewsOf(gaze), Is.Empty, "nothing ticked");

            dialog.LayerToggles.Single().Toggle.value = true;
            dialog.Add();
            Assert.That(ViewsOf(gaze), Is.EqualTo(new[] { _position }));
            Assert.That(_layers.All, Has.Count.EqualTo(1), "no new layer");
        }

        [Test]
        public void TheDialog_DiscardsTheResult_AddingItNowhere([Values] bool dontAskAgain)
        {
            var discarded = 0;
            var dialog = new AddToLayersDialog(_placement, _position, () => discarded++);
            dialog.DontAskAgain.value = dontAskAgain;

            dialog.Discard();

            Assert.That(discarded, Is.EqualTo(1));
            Assert.That(_layers.All, Is.Empty);
            Assert.That(_placement.AfterGenerate, Is.EqualTo(dontAskAgain ? AfterGenerate.NewLayer : AfterGenerate.Ask));
        }

        [Test]
        public void DontAskAgain_KeepsAddingToANewLayer_UntilChangedBack()
        {
            var dialog = new AddToLayersDialog(_placement, _position, () => { });
            dialog.DontAskAgain.value = true;

            dialog.Add();

            Assert.That(_placement.AfterGenerate, Is.EqualTo(AfterGenerate.NewLayer));
            Assert.That(new ResultPlacement(_layers, _views, PrefsKey).AfterGenerate, Is.EqualTo(AfterGenerate.NewLayer),
                "kept between sessions");
            _placement.AfterGenerate = AfterGenerate.Ask;
            Assert.That(new ResultPlacement(_layers, _views, PrefsKey).AfterGenerate, Is.EqualTo(AfterGenerate.Ask));
        }

        [Test]
        public void TheAnalysisLayerField_OffersNoneThenEachLayer()
        {
            _layers.Add("Gaze");
            _layers.Add("Position");

            Assert.That(Viewer.Viewport.LayerChoices(_layers.All), Is.EqualTo(new[] { "None", "Gaze", "Position" }));
        }
    }
}
