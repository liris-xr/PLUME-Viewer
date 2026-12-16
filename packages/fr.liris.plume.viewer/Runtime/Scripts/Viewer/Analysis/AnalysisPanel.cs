using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    /// <summary>The panel of an analysis, whatever its results and parameters: see
    /// <see cref="AnalysisPanel{TResult,TParameters}"/>.</summary>
    internal abstract class AnalysisPanel : IDisposable
    {
        // The sections of the options, titled as the Unity inspector's headers.
        private const string StyleSheetPath = "UI/Styles/analysis_module_container";

        protected AnalysisPanel()
        {
            Root.styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            Root.AddToClassList("analysis-panel");
        }

        /// <summary>The content of its dock panel.</summary>
        public VisualElement Root { get; } = new() { focusable = true };

        /// <summary>Its analysis' title, the kind of its dock panel.</summary>
        public abstract string Title { get; }

        /// <summary>Sets the time range and the options up for the record loaded, of this duration in nanoseconds.
        /// </summary>
        public abstract void Open(ulong duration);

        /// <summary>Offers Generate or tells what it waits for, or shows the progress of the generation: every fixed
        /// frame, once open.</summary>
        public abstract void Refresh();

        /// <summary>Generates a result with the parameters the options are set to, as Generate does.</summary>
        public abstract void Generate();

        public abstract void Dispose();
    }

    /// <summary>
    /// The panel of an analysis: its options, read as its parameters, with the time range, gating and starting its
    /// generation, then a card per result, drawn from what its parameters describe. Every analysis has the same.
    /// </summary>
    internal sealed class AnalysisPanel<TResult, TParameters> : AnalysisPanel
        where TResult : AnalysisModuleResult where TParameters : IAnalysisParameters
    {
        // What the options of every analysis are shown in: the time range, Generate, the progress and Cancel.
        private const string TemplatePath = "UI/Uxml/Analysis/analysis_panel";

        // The card of every analysis' results, its parameters drawn as rows.
        private const string ResultCardTemplatePath = "UI/Uxml/Analysis/result_card";

        private readonly AnalysisModule<TResult, TParameters> _analysis;
        private readonly Player.Player _player;

        private readonly VisualElement _options;
        private readonly TimeRangeElement _timeRange;
        private readonly VisualTreeAsset _resultCardTemplate;
        private readonly Button _generateButton;

        // Shown instead of the generate button while generating.
        private readonly VisualElement _generatingPanel;
        private readonly Button _cancelButton;
        private readonly ProgressBar _generationProgressBar;

        // The analysis' results, drawn as cards, or a label while there are none.
        private readonly AnalysisResults<TResult> _results;
        private readonly VisualElement _cards;
        private readonly Label _noResults;

        // Why the last generation did not finish, or what to know of its result, above the generate button.
        private readonly HelpBox _generationMessage;

        // The viewports each result card says the result is shown in.
        private readonly List<(Label Label, AnalysisResultView View)> _shownIn = new();

        public AnalysisPanel(AnalysisModule<TResult, TParameters> analysis)
        {
            _analysis = analysis;
            _player = analysis.player;

            var options = Resources.Load<VisualTreeAsset>(analysis.OptionsPath) ??
                          throw new InvalidOperationException(
                              $"{analysis.Title}: no options UXML at the Resources path '{analysis.OptionsPath}'.");
            var template = Resources.Load<VisualTreeAsset>(TemplatePath).Instantiate();
            _options = options.Instantiate();
            template.Q("options").Add(_options);
            Root.Add(template);

            _resultCardTemplate = Resources.Load<VisualTreeAsset>(ResultCardTemplatePath);
            var title = new Label("Results");
            title.AddToClassList("module-section__title");
            Root.Add(title);
            _noResults = new Label("No results yet. Generate one above.");
            _noResults.AddToClassList("gray-label");
            Root.Add(_noResults);

            _cards = new VisualElement();
            Root.Add(_cards);

            _generateButton = template.Q<Button>("generate-btn");
            _generatingPanel = template.Q("generating");
            _cancelButton = _generatingPanel.Q<Button>("cancel-btn");
            _generationProgressBar = _generatingPanel.Q<ProgressBar>("progress-bar");
            _timeRange = template.Q<TimeRangeElement>("time-range");

            _generationMessage = new HelpBox { name = "generation-message" };
            _generationMessage.style.display = DisplayStyle.None;
            _generateButton.parent.Insert(_generateButton.parent.IndexOf(_generateButton), _generationMessage);

            // The message is about the inputs it was generated with.
            template.RegisterCallback<ChangeEvent<string>>(OnInputChanged);
            template.RegisterCallback<ChangeEvent<bool>>(OnInputChanged);
            template.RegisterCallback<ChangeEvent<float>>(OnInputChanged);
            template.RegisterCallback<ChangeEvent<Enum>>(OnInputChanged);
            template.RegisterCallback<ChangeEvent<Vector3>>(OnInputChanged);

            _generateButton.clicked += Generate;
            _cancelButton.clicked += analysis.CancelGeneration;

            _results = new AnalysisResults<TResult>(analysis, _player.Views, (result, number) =>
            {
                var card = analysis.CardOf(result, NameOf);
                return new ResultDescription(analysis.Title, number, card.Source, card.StartTime, card.EndTime);
            });
            _results.Changed += DrawResults;
            _player.Views.Changed += RefreshShownIn;
            DrawResults();
        }

        public override string Title => _analysis.Title;

        public override void Open(ulong duration)
        {
            _timeRange.LowLimit = 0u;
            _timeRange.HighLimit = duration;
            _timeRange.Reset();
            _analysis.SetUpOptions(_options);
        }

        public override void Dispose()
        {
            _player.Views.Changed -= RefreshShownIn;
            _results.Dispose();
        }

        private void OnInputChanged(EventBase evt)
        {
            // Labels notify the changes of their text too.
            if (evt.target is not Label)
                _analysis.ClearGenerationMessage();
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

        // Generating is offered while no analysis generates, and once the inputs are complete, the first missing one
        // named above the button; the generation of this analysis shows its progress instead, and can be cancelled.
        public override void Refresh()
        {
            var generating = _analysis.IsGenerating;
            var otherAnalysisGenerating = _player.GetModuleGenerating() != null &&
                                          _player.GetModuleGenerating() != _analysis;
            var missingInput = generating ? null : _analysis.MissingInput(ReadParameters());
            _generateButton.SetEnabled(!generating && !otherAnalysisGenerating && missingInput == null);
            SetGenerationMessage(generating ? null
                : missingInput != null ? (missingInput, HelpBoxMessageType.Error)
                : _analysis.GenerationMessage);

            _generateButton.style.display = generating ? DisplayStyle.None : DisplayStyle.Flex;
            _generatingPanel.style.display = generating ? DisplayStyle.Flex : DisplayStyle.None;
            _cancelButton.SetEnabled(generating);

            if (generating)
                _generationProgressBar.value = _analysis.GenerationProgress;

            _analysis.RefreshOptions(_timeRange.StartTime, _timeRange.EndTime);
        }

        public override void Generate() => _analysis.Generate(_analysis.GenerationOf(ReadParameters()));

        // The parameters the options are set to, the time range's included.
        private TParameters ReadParameters() => _analysis.ReadParameters(_timeRange.StartTime, _timeRange.EndTime);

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
                var card = _analysis.CardOf(result, NameOf);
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

                // Values on meshes export as point clouds, the button hidden for the other results.
                if (result is MeshValuesResult meshValues)
                {
                    var exportButton = resultEntry.Q<Button>("export-btn");
                    exportButton.style.display = DisplayStyle.Flex;
                    exportButton.clicked += () => ExportToFolder(result,
                        (folder, name) => MeshHeatmapExport.Existing(meshValues, folder, name),
                        (folder, name) => MeshHeatmapExport.Write(meshValues, folder, name));
                }

                var parameters = resultEntry.Q("result-parameters");
                AddParameter(parameters, new ResultParameter("Time range", view.Description.TimeRange));
                foreach (var parameter in card.Parameters)
                    AddParameter(parameters, parameter);

                if (result.Table is { } table)
                    parameters.parent.Insert(parameters.parent.IndexOf(parameters),
                        new ValueTableElement(table, () => ExportTable(result, table)));

                var notes = resultEntry.Q("result-notes");
                _analysis.AddNotes(notes, result);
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
                foreach (var viewport in _player.Views.Viewports)
                    menu.AddItem(viewport.Name, viewport.View == view, () => viewport.Show(view));
                menu.AddSeparator();
                menu.AddItem("New Viewport", false, () => _player.Views.OpenNewViewport(view));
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
                var viewports = _player.Views.Viewports.Where(viewport => viewport.View == view)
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
        private void ExportToFolder(TResult result, Func<string, string, int> existing,
            Func<string, string, int> write)
        {
            var name = _results.ViewOf(result).Name;
            FileDialog.ChooseFolder(Root.panel.visualTree, $"Export {name}", folder => existing(folder, name),
                folder => _results.Export(result, folder, () =>
                {
                    var count = write(folder, name);
                    return $"Exported {count} file{(count == 1 ? "" : "s")} to";
                }), null);
        }

        // Asks where to save a result's values, named after it, and saves them there as CSV.
        private void ExportTable(TResult result, ValueTable table)
        {
            var name = _results.ViewOf(result).Name;
            FileDialog.Save(Root.panel.visualTree, $"Export {name}", FileDialog.SafeName(name, "values"),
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
            var catalog = RecordObjectCatalog.For(_player.Record);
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
            NameOf(guid, RecordObjectCatalog.For(_player.Record).TryGetEntity(guid, out var entity) ? entity : null);

        private static string NameOf(Guid guid, RecordEntity entity) =>
            entity?.GameObject.Name ?? guid.ToString("N");
    }
}
