using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    public abstract class AnalysisModuleUI<T> : MonoBehaviour where T : AnalysisModule
    {
        // The sections of the options, titled as the Unity inspector's headers.
        private const string PanelStyleSheetPath = "UI/Styles/analysis_module_container";

        public T module;

        public AnalysisModulesListUI modulesListUI;

        /// <summary>The module's inputs and generate button, atop its panel.</summary>
        public VisualTreeAsset optionsTemplate;

        /// <summary>The content of the module's panel.</summary>
        protected VisualElement Panel;

        protected VisualElement Options;

        protected void Awake()
        {
            Options = optionsTemplate.Instantiate();
            Panel = new VisualElement();
            Panel.styleSheets.Add(Resources.Load<StyleSheet>(PanelStyleSheetPath));
            Panel.AddToClassList("analysis-panel");
            Panel.Add(Options);
        }

        protected void Start()
        {
            modulesListUI.Add(GetTitle(), Panel);
        }

        /// <summary>The module's name, that of its panel kind.</summary>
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

        // The result cards, or a label while there are none.
        private VisualElement _results;
        private Label _noResults;

        // Why the last generation did not finish, or what to know of its result, above the generate button.
        private HelpBox _generationMessage;

        // The viewports each result card says the result is shown in.
        private readonly List<(Label Label, AnalysisResultView View)> _shownIn = new();

        // The results as the viewports list them.
        private readonly Dictionary<TV, AnalysisResultView> _views = new();

        // The result generated when the results were last refreshed, and the views of this analysis it replaced in
        // viewports, shown again if it is discarded.
        private TV _generating;
        private readonly List<(Viewport Viewport, IViewportView Replaced)> _replacedByGenerating = new();

        // Where each result was last exported, or why it was not, told on its card.
        private readonly Dictionary<TV, (string Text, string Folder, bool Failed)> _exports = new();

        protected new void Awake()
        {
            base.Awake();

            var title = new Label("Results");
            title.AddToClassList("module-section__title");
            Panel.Add(title);
            _noResults = new Label("No results yet. Generate one above.");
            _noResults.AddToClassList("gray-label");
            Panel.Add(_noResults);

            _results = new VisualElement();
            Panel.Add(_results);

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
            player.Views.Changed += RefreshShownIn;
            module.GeneratingResultChanged += RefreshResults;
            RefreshResults();
        }

        protected void OnDestroy()
        {
            player.Views.Changed -= RefreshShownIn;
            module.GeneratingResultChanged -= RefreshResults;
            foreach (var view in _views.Values)
                player.Views.Remove(view);
            _views.Clear();
        }

        public void RefreshTimeRangeLimits()
        {
            TimeRange.LowLimit = 0u;
            TimeRange.HighLimit = player.Record.Duration;
        }

        public void RefreshResults()
        {
            var hasResults = module.GetResultsCount() > 0;
            _noResults.style.display = hasResults ? DisplayStyle.None : DisplayStyle.Flex;
            _results.style.display = hasResults ? DisplayStyle.Flex : DisplayStyle.None;
            _results.Clear();
            _shownIn.Clear();

            var listed = new HashSet<TV>();
            var added = new List<AnalysisResultView>();
            var resultIdx = 0;
            foreach (var result in module.GetResults())
            {
                listed.Add(result);
                var resultEntry = resultEntryTemplate.Instantiate();
                var (startTime, endTime, outcome) = SummaryOf(result);
                resultEntry.Q<Label>("result-summary").text =
                    $"#{++resultIdx} · {TimeFieldElement.Format(startTime, true)} – {TimeFieldElement.Format(endTime, true)}";
                resultEntry.Q<Label>("result-outcome").text = outcome;
                resultEntry.Q<Button>("delete-btn").clicked += () => clickedDeleteResult?.Invoke(result);

                // Of the results shown in the scene, for every viewport at once.
                if (resultEntry.Q<ToggleButton>("show-btn") is { } showButton)
                {
                    showButton.SetStateWithoutNotify(IsShown(result));
                    showButton.toggled += state => toggledResultVisibility?.Invoke(result, state);
                }

                AddShowIn(resultEntry, ViewOf(result, $"{GetTitle()} #{resultIdx}", added));

                BindResultEntry(resultEntry, result);
                if (result.Warnings.Count > 0)
                    resultEntry.Q("result-notes").Add(new HelpBox(string.Join("\n", result.Warnings),
                        HelpBoxMessageType.Warning));
                if (_exports.TryGetValue(result, out var export))
                    resultEntry.Q("result-notes").Add(ExportNote(export));

                _results.Add(resultEntry);
            }

            // Listed by the viewports, without a card until it is complete.
            var generating = module.GeneratingResult;
            if (generating != null && listed.Add(generating))
            {
                ViewOf(generating, $"{GetTitle()} #{resultIdx + 1}", added);
            }

            // The viewports showing a deleted or discarded result hide it.
            foreach (var deleted in _views.Keys.Where(result => !listed.Contains(result)).ToList())
            {
                player.Views.Remove(_views[deleted], deleted == _generating
                    ? module.GenerationMessage?.Text ?? "Generation cancelled."
                    : null);
                _views.Remove(deleted);
                _exports.Remove(deleted);
            }

            if (_generating != null && _generating != generating)
                EndGenerating(listed.Contains(_generating));
            _generating = generating;

            foreach (var view in added)
                ShowNew(view);

            // Numbered again.
            player.Views.NotifyChanged();
        }

        // The view of a result, listed by the viewports once the result is; in added when it is new.
        private AnalysisResultView ViewOf(TV result, string name, List<AnalysisResultView> added)
        {
            if (_views.TryGetValue(result, out var view))
            {
                view.Name = name;
                return view;
            }

            view = _views[result] = new AnalysisResultView(result, name, module.CancelGeneration);
            player.Views.Add(view);
            added.Add(view);
            return view;
        }

        // A result just generated, or starting to be, shows in place of the results of this analysis shown, else in a
        // new viewport.
        private void ShowNew(AnalysisResultView view)
        {
            _replacedByGenerating.Clear();
            foreach (var viewport in player.Views.Viewports.ToList())
            {
                if (viewport.View is not AnalysisResultView { Result: TV } shown || shown == view)
                    continue;

                if (view.Result == module.GeneratingResult)
                    _replacedByGenerating.Add((viewport, shown));
                viewport.Show(view);
            }

            if (player.Views.Viewports.All(viewport => viewport.View != view))
                player.Views.OpenNewViewport(view);
        }

        // The viewports a discarded result was shown in instead of other results show them again, if they show
        // nothing else since.
        private void EndGenerating(bool completed)
        {
            if (!completed)
            {
                foreach (var (viewport, replaced) in _replacedByGenerating)
                {
                    if (player.Views.Viewports.Contains(viewport) && viewport.View == null &&
                        player.Views.All.Contains(replaced))
                        viewport.Show(replaced);
                }
            }

            _replacedByGenerating.Clear();
        }

        // A menu of the viewports to show the result in, a new one beside them last, and where it is shown.
        private void AddShowIn(VisualElement resultEntry, AnalysisResultView view)
        {
            var showIn = new Button { text = "Show in ▾", tooltip = "Show this result in a viewport" };
            showIn.AddToClassList("result-controls__show-in");
            showIn.clicked += () =>
            {
                var menu = new PopupMenu();
                foreach (var viewport in player.Views.Viewports)
                    menu.AddItem(viewport.Name, viewport.View == view, () => viewport.Show(view));
                menu.AddSeparator();
                menu.AddItem("New Viewport", false, () => player.Views.OpenNewViewport(view));
                menu.Show(showIn, new Vector2(showIn.worldBound.xMin, showIn.worldBound.yMax));
            };
            resultEntry.Q("result-controls").Insert(0, showIn);

            var shownIn = new Label();
            shownIn.AddToClassList("result-shown-in");
            var outcome = resultEntry.Q<Label>("result-outcome");
            outcome.parent.Insert(outcome.parent.IndexOf(outcome) + 1, shownIn);
            _shownIn.Add((shownIn, view));
            RefreshShownIn();
        }

        private void RefreshShownIn()
        {
            foreach (var (label, view) in _shownIn)
            {
                var viewports = player.Views.Viewports.Where(viewport => viewport.View == view)
                    .Select(viewport => viewport.Name).ToList();
                label.text = viewports.Count > 0 ? $"Shown in: {string.Join(", ", viewports)}" : "Not shown";
                label.EnableInClassList("result-shown-in--none", viewports.Count == 0);
            }
        }

        /// <summary>
        /// Asks for a folder and exports a result's files straight into it, named after the result, asking once
        /// before replacing files there; then tells on the result's card where they are, or why they are not.
        /// </summary>
        /// <param name="existing">How many files exporting into a folder, under a result's name, would replace.
        /// </param>
        /// <param name="write">Writes the files into a folder, under a result's name, and returns how many.</param>
        protected void ExportToFolder(TV result, Func<string, string, int> existing, Func<string, string, int> write)
        {
            var name = _views[result].Name;
            FileDialog.ChooseFolder(Panel.panel.visualTree, $"Export {name}", folder => existing(folder, name),
                folder =>
                {
                    try
                    {
                        var count = write(folder, name);
                        _exports[result] = ($"Exported {count} file{(count == 1 ? "" : "s")} to", folder, false);
                        Debug.Log($"Exported {name} to {folder}");
                    }
                    catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
                    {
                        _exports[result] = ($"Export failed: {e.Message}", null, true);
                        Debug.LogError($"{name} can't be exported to {folder}: {e.Message}");
                    }

                    RefreshResults();
                }, null);
        }

        // "Exported 12 files to" and the folder, selectable to copy it; or why the export failed.
        private static VisualElement ExportNote((string Text, string Folder, bool Failed) export)
        {
            if (export.Failed)
                return new HelpBox(export.Text, HelpBoxMessageType.Error);

            var note = new VisualElement();
            note.AddToClassList("result-export");
            note.Add(new Label(export.Text));
            var folder = new TextField { value = export.Folder, isReadOnly = true, tooltip = "Select to copy" };
            folder.AddToClassList("result-export__folder");
            note.Add(folder);
            return note;
        }

        /// <summary>Whether a result is shown in the scene, by the modules whose cards have a show button.</summary>
        protected virtual bool IsShown(TV result) => false;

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