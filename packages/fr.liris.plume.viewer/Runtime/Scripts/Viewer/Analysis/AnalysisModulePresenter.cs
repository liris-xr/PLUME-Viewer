using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    public abstract class AnalysisModuleWithResultsPresenter<TU, TV, TW> : MonoBehaviour
        where TU : AnalysisModuleWithResults<TV>
        where TV : AnalysisModuleResult
        where TW : AnalysisModuleWithResultsUI<TU, TV>
    {
        public TU module;
        public TW ui;
    }
}