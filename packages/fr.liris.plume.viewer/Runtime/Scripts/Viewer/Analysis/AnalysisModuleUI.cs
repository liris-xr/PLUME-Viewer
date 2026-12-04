using System;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    public abstract class AnalysisModuleUI<T> : MonoBehaviour where T : AnalysisModule
    {
        public T module;

        public AnalysisModulesListUI modulesListUI;

        /// <summary>
        /// Visual element that will wrap a module inside a foldout element with a title.
        /// </summary>
        public VisualTreeAsset containerTemplate;

        public VisualTreeAsset optionsTemplate;

        protected VisualElement Container;
        protected VisualElement Options;

        protected void Awake()
        {
            Container = containerTemplate.Instantiate();
            Options = optionsTemplate.Instantiate();
            var titleLabel = Container.Q<Toggle>().Q<Label>();
            var optionsContainer = Container.Q<VisualElement>("options-container");
            optionsContainer.Add(Options);
            titleLabel.text = GetTitle();

            var resultsFoldout = Container.Q<Foldout>("results-foldout");
            resultsFoldout.style.display = DisplayStyle.None;
            var resultsEmptyLabel = Container.Q<Label>("no-results-label");
            resultsEmptyLabel.style.display = DisplayStyle.None;
        }

        protected void Start()
        {
            modulesListUI.Add(GetRootElement());
        }

        public VisualElement GetRootElement()
        {
            return Container;
        }

        public abstract string GetTitle();
    }

    public abstract class AnalysisModuleWithResultsUI<TU, TV> : AnalysisModuleUI<TU>
        where TU : AnalysisModuleWithResults<TV> where TV : AnalysisModuleResult
    {
        public Player.Player player;

        /// <summary>Entry of the results list, with an index, a delete button and a show button.</summary>
        public VisualTreeAsset resultEntryTemplate;

        public Action<TV> clickedDeleteResult;
        public Action<TV, bool> toggledResultVisibility;

        public Button GenerateButton { get; private set; }

        /// <summary>Shown instead of the generate button while generating, null for modules generating at once.
        /// </summary>
        public VisualElement GeneratingPanel { get; private set; }

        public Button CancelButton { get; private set; }
        public ProgressBar GenerationProgressBar { get; private set; }
        public TimeRangeElement TimeRange { get; private set; }

        /// <summary>Objects the heatmap is projected on, null for modules without: generating needs one.</summary>
        public ObjectPickerField ProjectionReceiversField { get; private set; }

        protected VisualElement Results;
        protected Label ResultsEmptyLabel;
        protected Foldout ResultsFoldout;

        protected new void Awake()
        {
            base.Awake();
            Results = Container.Q<VisualElement>("results-container");
            ResultsFoldout = Container.Q<Foldout>("results-foldout");
            ResultsFoldout.style.display = DisplayStyle.Flex;
            ResultsEmptyLabel = Container.Q<Label>("no-results-label");
            ResultsEmptyLabel.style.display = DisplayStyle.Flex;

            GenerateButton = Options.Q<Button>("generate-btn");
            GeneratingPanel = Options.Q("generating");
            CancelButton = GeneratingPanel?.Q<Button>("cancel-btn");
            GenerationProgressBar = GeneratingPanel?.Q<ProgressBar>("progress-bar");
            TimeRange = Options.Q<TimeRangeElement>("time-range");
            ProjectionReceiversField = Options.Q<ObjectPickerField>("projection-receivers");
        }

        protected new void Start()
        {
            base.Start();
            RefreshResults();
        }

        public void RefreshTimeRangeLimits()
        {
            TimeRange.LowLimit = 0u;
            TimeRange.HighLimit = player.Record.Duration;
        }

        public void RefreshResults()
        {
            var hasResults = module.GetResultsCount() > 0;
            ResultsEmptyLabel.style.display = hasResults ? DisplayStyle.None : DisplayStyle.Flex;
            ResultsFoldout.style.display = hasResults ? DisplayStyle.Flex : DisplayStyle.None;

            Results.Clear();

            var resultIdx = 0;
            foreach (var result in module.GetResults())
            {
                var resultEntry = resultEntryTemplate.Instantiate();
                resultEntry.Q<Label>("result-index").text = $"#{++resultIdx}";
                resultEntry.Q<Button>("delete-btn").clicked += () => clickedDeleteResult?.Invoke(result);

                var showButton = resultEntry.Q<ToggleButton>("show-btn");
                showButton.SetStateWithoutNotify(IsShown(result));
                showButton.toggled += state => toggledResultVisibility?.Invoke(result, state);

                BindResultEntry(resultEntry, result);
                Results.Add(resultEntry);
            }
        }

        protected abstract bool IsShown(TV result);

        /// <summary>Shows the parameters of the result in its entry, and binds the buttons of its own.</summary>
        protected abstract void BindResultEntry(VisualElement resultEntry, TV result);

        protected static string FormatTime(ulong nanoseconds)
        {
            return TimeSpan.FromMilliseconds(nanoseconds / 1_000_000.0).ToString(@"hh\:mm\:ss\.fff");
        }
    }
}