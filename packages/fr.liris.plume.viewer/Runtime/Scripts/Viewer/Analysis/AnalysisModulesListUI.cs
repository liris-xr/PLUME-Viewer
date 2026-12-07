using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// The Analysis Results panel, listing the results of the analyses by type, and the parameter window of each
    /// analysis, opened from the Analysis menu.
    /// </summary>
    public class AnalysisModulesListUI : MonoBehaviour
    {
        // The options' sections are styled as in a module's foldout.
        private const string OptionsStyleSheetPath = "UI/Styles/analysis_module_container";

        public MainWindowUI mainWindowUI;

        private sealed class Entry
        {
            public string Title;
            public VisualElement Results;
            public FloatingWindow Window;
        }

        private readonly List<Entry> _entries = new();

        /// <summary>The analyses, in the order added, with what opens their parameter window.</summary>
        public IEnumerable<(string Title, Action Open)> Analyses =>
            _entries.Select(entry => (entry.Title, (Action)(() => entry.Window.Show(mainWindowUI.ViewerPanel))));

        /// <param name="results">The analysis' section of the panel, hidden while it has nothing to show.</param>
        /// <param name="options">Its inputs and generate button, in its parameter window.</param>
        public void Add(string title, VisualElement results, VisualElement options)
        {
            var window = new FloatingWindow(title, options);
            window.styleSheets.Add(Resources.Load<StyleSheet>(OptionsStyleSheetPath));
            window.AddToClassList("analysis-window");

            _entries.Add(new Entry { Title = title, Results = results, Window = window });
            mainWindowUI.AnalysisContainer.Q("analysis-modules").Add(results);
        }

        private void Update()
        {
            var empty = _entries.All(entry => entry.Results.style.display == DisplayStyle.None);
            mainWindowUI.AnalysisContainer.Q("no-results").style.display = empty ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}
