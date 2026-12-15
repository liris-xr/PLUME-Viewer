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

        /// <summary>Entry of the results list, with an index and a delete button.</summary>
        public VisualTreeAsset resultEntryTemplate;

        public Button GenerateButton { get; private set; }

        /// <summary>Shown instead of the generate button while generating, null for modules generating at once.
        /// </summary>
        public VisualElement GeneratingPanel { get; private set; }

        public Button CancelButton { get; private set; }
        public ProgressBar GenerationProgressBar { get; private set; }
        public TimeRangeElement TimeRange { get; private set; }

        /// <summary>Objects the heatmap is projected on, null for modules without: generating needs one.</summary>
        public ObjectPickerField ProjectionReceiversField { get; private set; }

        // The module's results, drawn as cards, or a label while there are none.
        private AnalysisResults<TV> _results;
        private VisualElement _cards;
        private Label _noResults;

        // Why the last generation did not finish, or what to know of its result, above the generate button.
        private HelpBox _generationMessage;

        // The viewports each result card says the result is shown in.
        private readonly List<(Label Label, AnalysisResultView View)> _shownIn = new();

        protected new void Awake()
        {
            base.Awake();

            var title = new Label("Results");
            title.AddToClassList("module-section__title");
            Panel.Add(title);
            _noResults = new Label("No results yet. Generate one above.");
            _noResults.AddToClassList("gray-label");
            Panel.Add(_noResults);

            _cards = new VisualElement();
            Panel.Add(_cards);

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
            _results = new AnalysisResults<TV>(module, player.Views, (result, number) =>
            {
                var (startTime, endTime, source, _) = SummaryOf(result);
                return new ResultDescription(GetTitle(), number, source, startTime, endTime);
            });
            _results.Changed += DrawResults;
            player.Views.Changed += RefreshShownIn;
            DrawResults();
        }

        protected void OnDestroy()
        {
            player.Views.Changed -= RefreshShownIn;
            _results?.Dispose();
        }

        public void RefreshTimeRangeLimits()
        {
            TimeRange.LowLimit = 0u;
            TimeRange.HighLimit = player.Record.Duration;
        }

        // The card of each result, from the results' state.
        private void DrawResults()
        {
            var hasResults = _results.All.Count > 0;
            _noResults.style.display = hasResults ? DisplayStyle.None : DisplayStyle.Flex;
            _cards.style.display = hasResults ? DisplayStyle.Flex : DisplayStyle.None;
            _cards.Clear();
            _shownIn.Clear();

            foreach (var result in _results.All)
            {
                var resultEntry = resultEntryTemplate.Instantiate();
                var view = _results.ViewOf(result);
                resultEntry.Q(className: "result-header").Insert(0,
                    new ResultNameField(view.Name, name => _results.Rename(result, name)));
                resultEntry.Q<Label>("result-outcome").text = SummaryOf(result).Outcome;
                resultEntry.Q("result-time-range").Q<Label>("value").text = view.Description.TimeRange;
                resultEntry.Q<Button>("delete-btn").clicked += () => _results.Delete(result);

                if (AnalysisResultView.CanShow(result))
                    AddShowIn(resultEntry, view);

                BindResultEntry(resultEntry, result);
                if (result.Table is { } table)
                {
                    var parameters = resultEntry.Q("result-parameters");
                    parameters.parent.Insert(parameters.parent.IndexOf(parameters),
                        new ValueTableElement(table, () => ExportTable(result, table)));
                }

                if (result.Warnings.Count > 0)
                    resultEntry.Q("result-notes").Add(new HelpBox(result.WarningsText,
                        HelpBoxMessageType.Warning));
                if (_results.ExportOf(result) is { } export)
                    resultEntry.Q("result-notes").Add(ExportNote(export));

                _cards.Add(resultEntry);
            }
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
                menu.DropDown(showIn);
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
            var name = _results.ViewOf(result).Name;
            FileDialog.ChooseFolder(Panel.panel.visualTree, $"Export {name}", folder => existing(folder, name),
                folder => _results.Export(result, folder, () =>
                {
                    var count = write(folder, name);
                    return $"Exported {count} file{(count == 1 ? "" : "s")} to";
                }), null);
        }

        // Asks where to save a result's values, named after it, and saves them there as CSV.
        private void ExportTable(TV result, ValueTable table)
        {
            var name = _results.ViewOf(result).Name;
            FileDialog.Save(Panel.panel.visualTree, $"Export {name}", FileDialog.SafeName(name, "values"),
                new[] { "csv" }, path => _results.Export(result, path, () =>
                {
                    System.IO.File.WriteAllText(path, table.ToCsv());
                    return "Exported to";
                }), null);
        }

        // "Exported 12 files to" and the folder or file, selectable to copy it; or why the export failed.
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

        /// <summary>The time range of a result, what it is generated from, e.g. "Main → Ground" (see
        /// <see cref="Brief"/>), and its outcome, e.g. "Peak presence time: 19.2 s", atop its entry.</summary>
        protected abstract (ulong StartTime, ulong EndTime, string Source, string Outcome) SummaryOf(TV result);

        /// <summary>Shows the parameters of the result in its entry, but its time range, and binds the buttons of its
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
        /// <paramref name="objects"/> in a few words, for a caption: their names up to two, else their count,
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