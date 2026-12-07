using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    /// <summary>Puts the analyses in their panels of the main window, one dock panel kind each.</summary>
    public class AnalysisModulesListUI : MonoBehaviour
    {
        public MainWindowUI mainWindowUI;

        /// <param name="kind">The analysis' panel kind, e.g. <see cref="ViewerDockPanels.PositionHeatmap"/>.</param>
        /// <param name="content">Its options, generate button and results.</param>
        public void Add(string kind, VisualElement content)
        {
            mainWindowUI.AnalysisPanel(kind).Add(content);
        }
    }
}
