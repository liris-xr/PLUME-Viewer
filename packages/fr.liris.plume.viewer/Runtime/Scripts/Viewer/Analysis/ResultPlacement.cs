using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>What becomes of a result once generated, without asking.</summary>
    public enum AfterGenerate
    {
        /// <summary>Ask which layers to add it to, or to discard it.</summary>
        Ask,

        /// <summary>Add it to a new layer of its own.</summary>
        NewLayer
    }

    /// <summary>
    /// Where the views of results go as the user adds them to the analysis layers, owned by the player: on top of the
    /// layers chosen and of a new layer, if named; then shown by a viewport, unless one shows one of those layers
    /// already. Keeps what the user prefers for each new result (<see cref="AfterGenerate"/>) between sessions.
    /// </summary>
    public sealed class ResultPlacement
    {
        private const string DefaultPrefsKey = "PLUME.Viewer.AfterGenerate";

        private readonly AnalysisLayers _layers;
        private readonly ViewportViews _views;
        private readonly string _prefsKey;

        public ResultPlacement(AnalysisLayers layers, ViewportViews views) : this(layers, views, DefaultPrefsKey)
        {
        }

        /// <param name="prefsKey">Where <see cref="AfterGenerate"/> is kept, e.g. one of a test.</param>
        internal ResultPlacement(AnalysisLayers layers, ViewportViews views, string prefsKey)
        {
            _layers = layers;
            _views = views;
            _prefsKey = prefsKey;
        }

        /// <summary>Raised once <see cref="AfterGenerate"/> changed.</summary>
        public event Action Changed;

        /// <summary>The layers there are, which the results are added to.</summary>
        public IReadOnlyList<AnalysisLayer> Layers => _layers.All;

        /// <summary>What becomes of a result once generated, kept between sessions.</summary>
        public AfterGenerate AfterGenerate
        {
            get => PlayerPrefs.GetInt(_prefsKey, 0) == (int)AfterGenerate.NewLayer
                ? AfterGenerate.NewLayer
                : AfterGenerate.Ask;
            set
            {
                PlayerPrefs.SetInt(_prefsKey, (int)value);
                Changed?.Invoke();
            }
        }

        /// <summary>
        /// Adds a result's view on top of the layers chosen for it and of a new layer, if named; then, unless a
        /// viewport shows one of them, the first viewport showing its render and no layer shows the first of them.
        /// </summary>
        /// <param name="newLayer">The name of a new layer to add it to, or null for none.</param>
        /// <returns>The layers it was added to, the new one last.</returns>
        public IReadOnlyList<AnalysisLayer> Add(IViewportView view, IEnumerable<AnalysisLayer> layers, string newLayer)
        {
            var chosen = _layers.AddResult(view, layers, newLayer);
            var viewports = _views.Viewports;
            if (chosen.Count > 0 && !viewports.Any(viewport => chosen.Contains(viewport.Layer)) &&
                viewports.FirstOrDefault(viewport => viewport.Kind == ViewKind.Rgb && viewport.Layer == null) is
                    { } free)
                free.ShowLayer(chosen[0]);

            return chosen;
        }
    }
}
