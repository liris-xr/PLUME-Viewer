using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    public abstract class AnalysisModuleUI<T> : MonoBehaviour where T : AnalysisModule
    {
        public T module;

        public AnalysisModulesListUI modulesListUI;

        /// <summary>Foldout titled with the module's name, wrapping its results in the Analysis Results panel.
        /// </summary>
        public VisualTreeAsset containerTemplate;

        /// <summary>The module's inputs and generate button, shown in its parameter window.</summary>
        public VisualTreeAsset optionsTemplate;

        protected VisualElement Container;
        protected VisualElement Options;

        protected void Awake()
        {
            Container = containerTemplate.Instantiate();
            Options = optionsTemplate.Instantiate();
            var section = Container.Q<Foldout>();
            section.text = GetTitle();
            section.value = true;
        }

        protected void Start()
        {
            modulesListUI.Add(GetTitle(), Container, Options);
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

        // Above the results, the generation running in the module, if any.
        private VisualElement _generation;
        private ProgressBar _generationProgress;

        // Why the last generation did not finish, or what to know of its result, above the generate button.
        private HelpBox _generationMessage;

        protected new void Awake()
        {
            base.Awake();
            Results = Container.Q<VisualElement>("content");

            // Of the module and its legend, above the results rather than in the first one.
            if (module is IHeatmapLegend heatmap)
            {
                var colormap = new ColormapField("Color map:", heatmap.Colormap);
                colormap.AddToClassList("results-display");
                colormap.RegisterValueChangedCallback(evt => heatmap.Colormap = evt.newValue);
                Results.parent.Insert(0, colormap);
            }

            _generation = new VisualElement();
            _generation.AddToClassList("results-generation");
            _generationProgress = new ProgressBar { title = "Generating…", highValue = 1 };
            _generation.Add(_generationProgress);
            _generation.Add(new Button(module.CancelGeneration) { text = "Cancel" });
            Results.parent.Insert(0, _generation);

            GenerateButton = Options.Q<Button>("generate-btn");
            GeneratingPanel = Options.Q("generating");
            CancelButton = GeneratingPanel?.Q<Button>("cancel-btn");
            GenerationProgressBar = GeneratingPanel?.Q<ProgressBar>("progress-bar");
            TimeRange = Options.Q<TimeRangeElement>("time-range");
            ProjectionReceiversField = Options.Q<ObjectPickerField>("projection-receivers");

            _generationMessage = new HelpBox { name = "generation-message" };
            _generationMessage.style.display = DisplayStyle.None;
            GenerateButton.parent.Insert(GenerateButton.parent.IndexOf(GenerateButton), _generationMessage);

            // The message is about the inputs it was generated with.
            Options.RegisterCallback<ChangeEvent<string>>(OnInputChanged);
            Options.RegisterCallback<ChangeEvent<bool>>(OnInputChanged);
            Options.RegisterCallback<ChangeEvent<float>>(OnInputChanged);
            Options.RegisterCallback<ChangeEvent<Enum>>(OnInputChanged);
            Options.RegisterCallback<ChangeEvent<Vector3>>(OnInputChanged);
        }

        private void OnInputChanged(EventBase evt)
        {
            // Labels notify the changes of their text too.
            if (evt.target is not Label)
                module.ClearGenerationMessage();
        }

        /// <summary>Shows why the last generation did not finish, or what to know of its result, or nothing for null.
        /// </summary>
        public void SetGenerationMessage((string Text, HelpBoxMessageType Type)? message)
        {
            _generationMessage.style.display = message == null ? DisplayStyle.None : DisplayStyle.Flex;
            if (message == null)
                return;

            _generationMessage.text = message.Value.Text;
            _generationMessage.messageType = message.Value.Type;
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

        /// <summary>Shows the generation running, if any, with its progress; the module's section is shown while it
        /// generates or has results.</summary>
        public void RefreshGeneration()
        {
            var generating = module.IsGenerating;
            _generation.style.display = generating ? DisplayStyle.Flex : DisplayStyle.None;
            if (generating)
                _generationProgress.value = module.GenerationProgress;

            Container.style.display =
                generating || module.GetResultsCount() > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        public void RefreshResults()
        {
            Container.Q<Foldout>().text = $"{GetTitle()} ({module.GetResultsCount()})";
            RefreshGeneration();
            Results.Clear();

            var resultIdx = 0;
            foreach (var result in module.GetResults())
            {
                var resultEntry = resultEntryTemplate.Instantiate();
                var (startTime, endTime, outcome) = SummaryOf(result);
                resultEntry.Q<Label>("result-summary").text =
                    $"#{++resultIdx} · {TimeFieldElement.Format(startTime, true)} – {TimeFieldElement.Format(endTime, true)}";
                resultEntry.Q<Label>("result-outcome").text = outcome;
                resultEntry.Q<Button>("delete-btn").clicked += () => clickedDeleteResult?.Invoke(result);

                var showButton = resultEntry.Q<ToggleButton>("show-btn");
                showButton.SetStateWithoutNotify(IsShown(result));
                showButton.toggled += state => toggledResultVisibility?.Invoke(result, state);

                BindResultEntry(resultEntry, result);
                if (result.Warnings.Count > 0)
                    resultEntry.Q("result-notes").Add(new HelpBox(string.Join("\n", result.Warnings),
                        HelpBoxMessageType.Warning));
                if (result is IHeatmapResult heatmap)
                {
                    var opacity = new Slider("Opacity:", 0, 1) { showInputField = true, value = heatmap.Opacity };
                    opacity.RegisterValueChangedCallback(evt => heatmap.Opacity = evt.newValue);
                    resultEntry.Q(className: "result-entry").Add(opacity);
                }

                Results.Add(resultEntry);
            }
        }

        protected abstract bool IsShown(TV result);

        /// <summary>The time range of a result and its outcome, e.g. "Peak presence time: 19.2 s", atop its entry.
        /// </summary>
        protected abstract (ulong StartTime, ulong EndTime, string Outcome) SummaryOf(TV result);

        /// <summary>Shows the source line and the parameters of the result in its entry, and binds the buttons of its
        /// own.</summary>
        protected abstract void BindResultEntry(VisualElement resultEntry, TV result);

        /// <summary>Shows <paramref name="objects"/>, GameObjects or components, by the names the hierarchy shows,
        /// with their paths, component types and ids in the tooltip.</summary>
        protected void ShowObjects(Label label, IEnumerable<Guid> objects)
        {
            var catalog = RecordObjectCatalog.For(player.Record);
            var entities = objects.Select(guid => (Guid: guid, Entity: catalog.TryGetEntity(guid, out var e) ? e : null))
                .ToList();
            label.text = string.Join(", ", entities.Select(o => NameOf(o.Guid, o.Entity)));
            label.tooltip = string.Join("\n", entities.Select(o => o.Entity == null
                ? $"Missing object (ID: {o.Guid:N})"
                : o.Entity.Component == null
                    ? $"{o.Entity.GameObject.Path} (ID: {o.Guid:N})"
                    : $"{o.Entity.GameObject.Path} ({o.Entity.Type}) (ID: {o.Guid:N})"));
        }

        /// <summary>
        /// <paramref name="objects"/> in a few words, for a source line: their names up to two, else their count,
        /// e.g. "22 receivers"; their details are in the parameters.
        /// </summary>
        protected string Brief(IReadOnlyCollection<Guid> objects, string plural)
        {
            if (objects.Count > 2)
                return $"{objects.Count} {plural}";

            var catalog = RecordObjectCatalog.For(player.Record);
            return string.Join(", ", objects.Select(guid => NameOf(guid, catalog.TryGetEntity(guid, out var e) ? e : null)));
        }

        private static string NameOf(Guid guid, RecordEntity entity) =>
            entity?.GameObject.Name ?? guid.ToString("N");

        protected static string YesNo(bool value) => value ? "Yes" : "No";
    }
}