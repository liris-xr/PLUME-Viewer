using System;
using System.Collections;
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

    /// <summary>
    /// The panel of an analysis with results: its options, read as its parameters, gating and starting its
    /// generation, then a card per result, drawn from what its parameters describe.
    /// </summary>
    /// <typeparam name="TP">The parameters of a generation, read from the options.</typeparam>
    public abstract class AnalysisModuleWithResultsUI<TU, TV, TP> : AnalysisModuleUI<TU>
        where TU : AnalysisModuleWithResults<TV> where TV : AnalysisModuleResult where TP : IAnalysisParameters
    {
        // The card of every analysis' results, its parameters drawn as rows.
        private const string ResultCardTemplatePath = "UI/Uxml/Analysis/result_card";

        public Player.Player player;

        private VisualTreeAsset _resultCardTemplate;
        private Button _generateButton;

        // Shown instead of the generate button while generating, null for modules generating at once.
        private VisualElement _generatingPanel;
        private Button _cancelButton;
        private ProgressBar _generationProgressBar;

        protected TimeRangeElement TimeRange { get; private set; }

        /// <summary>Objects the heatmap is projected on, null for modules without: generating needs one.</summary>
        protected ObjectPickerField ProjectionReceiversField { get; private set; }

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

            _resultCardTemplate = Resources.Load<VisualTreeAsset>(ResultCardTemplatePath);
            var title = new Label("Results");
            title.AddToClassList("module-section__title");
            Panel.Add(title);
            _noResults = new Label("No results yet. Generate one above.");
            _noResults.AddToClassList("gray-label");
            Panel.Add(_noResults);

            _cards = new VisualElement();
            Panel.Add(_cards);

            _generateButton = Options.Q<Button>("generate-btn");
            _generatingPanel = Options.Q("generating");
            _cancelButton = _generatingPanel?.Q<Button>("cancel-btn");
            _generationProgressBar = _generatingPanel?.Q<ProgressBar>("progress-bar");
            TimeRange = Options.Q<TimeRangeElement>("time-range");
            ProjectionReceiversField = Options.Q<ObjectPickerField>("projection-receivers");

            _generationMessage = new HelpBox { name = "generation-message" };
            _generationMessage.style.display = DisplayStyle.None;
            _generateButton.parent.Insert(_generateButton.parent.IndexOf(_generateButton), _generationMessage);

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

        // Shows why the last generation did not finish, or what to know of its result, or nothing for null.
        private void SetGenerationMessage((string Text, HelpBoxMessageType Type)? message)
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
            TimeRange.LowLimit = 0u;
            TimeRange.HighLimit = player.Record.Duration;
            TimeRange.Reset();
            _generateButton.clicked += () => module.Generate(GenerationOf(ReadParameters()));
            _cancelButton.clicked += module.CancelGeneration;

            _results = new AnalysisResults<TV>(module, player.Views, (result, number) =>
            {
                var card = CardOf(result, NameOf);
                return new ResultDescription(GetTitle(), number, card.Source, card.StartTime, card.EndTime);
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

        // Generating is offered while no module generates, and once the inputs are complete, the first missing one
        // named above the button; the generation of this module shows its progress instead, and can be cancelled.
        protected virtual void FixedUpdate()
        {
            var generating = module.IsGenerating;
            var otherModuleGenerating = player.GetModuleGenerating() != null && player.GetModuleGenerating() != module;
            var missingInput = generating ? null : MissingInput(ReadParameters());
            _generateButton.SetEnabled(!generating && !otherModuleGenerating && missingInput == null);
            SetGenerationMessage(generating ? null
                : missingInput != null ? (missingInput, HelpBoxMessageType.Error)
                : module.GenerationMessage);

            if (_generatingPanel == null)
                return;

            _generateButton.style.display = generating ? DisplayStyle.None : DisplayStyle.Flex;
            _generatingPanel.style.display = generating ? DisplayStyle.Flex : DisplayStyle.None;
            _cancelButton.SetEnabled(generating);

            if (generating)
                _generationProgressBar.value = module.GenerationProgress;
        }

        /// <summary>The parameters the options are set to, the time range's included.</summary>
        protected abstract TP ReadParameters();

        /// <summary>The generation of a result with these parameters, e.g. the module's GenerateHeatmap.</summary>
        protected abstract IEnumerator GenerationOf(TP parameters);

        /// <summary>
        /// The first input missing to generate, as what to do, for the user, or null: generating waits for it, the
        /// button telling why. That of the parameters (see <see cref="IAnalysisParameters.MissingInput"/>), which the
        /// module checks again once generating; an analysis adds what only its options or its module tell.
        /// </summary>
        protected virtual string MissingInput(TP parameters) => parameters.MissingInput(player.Record);

        /// <summary>What the card of a result tells, as the parameters it was generated with describe it.</summary>
        /// <param name="nameOf">The name the hierarchy shows of an object.</param>
        protected abstract ResultCard CardOf(TV result, Func<Guid, string> nameOf);

        /// <summary>Adds to the notes of a result's card what only this analysis tells, before its warnings.</summary>
        protected virtual void AddNotes(VisualElement notes, TV result)
        {
        }

        // The card of each result, from the results' state and what its parameters describe.
        private void DrawResults()
        {
            var hasResults = _results.All.Count > 0;
            _noResults.style.display = hasResults ? DisplayStyle.None : DisplayStyle.Flex;
            _cards.style.display = hasResults ? DisplayStyle.Flex : DisplayStyle.None;
            _cards.Clear();
            _shownIn.Clear();

            foreach (var result in _results.All)
            {
                var card = CardOf(result, NameOf);
                var resultEntry = _resultCardTemplate.Instantiate();
                var view = _results.ViewOf(result);
                resultEntry.Q(className: "result-header").Insert(0,
                    new ResultNameField(view.Name, name => _results.Rename(result, name)));
                var outcome = resultEntry.Q<Label>("result-outcome");
                outcome.text = card.Outcome;
                outcome.tooltip = card.OutcomeTooltip;
                resultEntry.Q<Button>("delete-btn").clicked += () => _results.Delete(result);

                if (AnalysisResultView.CanShow(result))
                    AddShowIn(resultEntry, view);

                // Heatmaps on meshes export their values, the button hidden for the other results.
                if (result is MeshHeatmapResult heatmap)
                {
                    var exportButton = resultEntry.Q<Button>("export-btn");
                    exportButton.style.display = DisplayStyle.Flex;
                    exportButton.clicked += () => ExportToFolder(result,
                        (folder, name) => MeshHeatmapExport.Existing(heatmap, folder, name),
                        (folder, name) => MeshHeatmapExport.Write(heatmap, folder, name));
                }

                var parameters = resultEntry.Q("result-parameters");
                AddParameter(parameters, new ResultParameter("Time range", view.Description.TimeRange));
                foreach (var parameter in card.Parameters)
                    AddParameter(parameters, parameter);

                if (result.Table is { } table)
                    parameters.parent.Insert(parameters.parent.IndexOf(parameters),
                        new ValueTableElement(table, () => ExportTable(result, table)));

                var notes = resultEntry.Q("result-notes");
                AddNotes(notes, result);
                if (result.Warnings.Count > 0)
                    notes.Add(new HelpBox(result.WarningsText, HelpBoxMessageType.Warning));
                if (_results.ExportOf(result) is { } export)
                    notes.Add(ExportNote(export));

                _cards.Add(resultEntry);
            }
        }

        // A row of a card's parameters: its label, then its value, objects by their names.
        private void AddParameter(VisualElement parameters, ResultParameter parameter)
        {
            var row = new VisualElement();
            row.AddToClassList("result-field");
            var label = new Label(parameter.Label);
            label.AddToClassList("result-field__label");
            row.Add(label);
            var value = new Label();
            value.AddToClassList("result-field__value");
            if (parameter.Objects != null)
                ShowObjects(value, parameter.Objects);
            else
                value.text = parameter.Text;
            if (parameter.IsPlaceholder)
                value.style.unityFontStyleAndWeight = FontStyle.Italic;
            row.Add(value);
            parameters.Add(row);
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
        private void ExportToFolder(TV result, Func<string, string, int> existing, Func<string, string, int> write)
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

        /// <summary>Shows <paramref name="objects"/>, GameObjects or components, by the names the hierarchy shows,
        /// with their paths, component types and ids in the tooltip.</summary>
        private void ShowObjects(Label label, IEnumerable<Guid> objects)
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

        private string NameOf(Guid guid) =>
            NameOf(guid, RecordObjectCatalog.For(player.Record).TryGetEntity(guid, out var entity) ? entity : null);

        private static string NameOf(Guid guid, RecordEntity entity) =>
            entity?.GameObject.Name ?? guid.ToString("N");
    }
}