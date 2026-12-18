using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>The panel of an analysis, whatever its parameters and results: see
    /// <see cref="AnalysisPanel{TParameters,TResult}"/>.</summary>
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

        /// <summary>Sets the options up for the record loaded, of this full range: the parameters left empty take
        /// it.</summary>
        public abstract void Open(TimeRange fullRange);

        /// <summary>Offers Generate or tells what it waits for, or shows the progress of the generation: every fixed
        /// frame, once open.</summary>
        public abstract void Refresh();

        /// <summary>Generates a result with the parameters the options are set to, as Generate does.</summary>
        public abstract void Generate();

        /// <summary>Cancels the generation running, if any, and releases the results.</summary>
        public abstract void Dispose();
    }

    /// <summary>
    /// The panel of an analysis: a field per parameter, gating and starting its generation, then a card per result,
    /// its parameters as rows. Every analysis has the same. It runs the generations: one at a time, going on at each
    /// frame, its record queries made over the parameters' time range.
    /// </summary>
    internal sealed class AnalysisPanel<TParameters, TResult> : AnalysisPanel
        where TParameters : AnalysisParameters, new() where TResult : AnalysisResult
    {
        // What the options of every analysis are shown in, with Generate, the progress and Cancel.
        private const string TemplatePath = "UI/Uxml/Analysis/analysis_panel";

        // The card of every analysis' results, its parameters drawn as rows.
        private const string ResultCardTemplatePath = "UI/Uxml/Analysis/result_card";

        private readonly Analysis<TParameters, TResult> _analysis;
        private readonly Player.Player _player;

        private readonly TParameters _parameters = new();
        private readonly VisualElement _template;
        private readonly VisualTreeAsset _resultCardTemplate;
        private readonly Button _generateButton;

        // Shown instead of the generate button while generating.
        private readonly VisualElement _generatingPanel;
        private readonly Button _cancelButton;
        private readonly ProgressBar _generationProgressBar;

        // The analysis' results, drawn as cards, or a label while there are none.
        private readonly AnalysisResults<TParameters, TResult> _results;
        private readonly VisualElement _cards;
        private readonly Label _noResults;

        // Why the last generation did not finish, or what to know of its result, above the generate button.
        private readonly HelpBox _generationMessage;

        // The viewports each result card says the result is shown in.
        private readonly List<(Label Label, AnalysisResultView View, string DataSetName)> _shownIn = new();

        // Made once the record is loaded, for the parameters left empty to take it (see Open).
        private ParametersForm _options;

        // What generating waits for, as of the version of the parameters it was worked out for.
        private int? _missingChecked;
        private string _missingInput;
        private string _missingShown;

        public AnalysisPanel(Analysis<TParameters, TResult> analysis)
        {
            _analysis = analysis;
            _player = analysis.player;

            var template = _template = Resources.Load<VisualTreeAsset>(TemplatePath).Instantiate();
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

            _generationMessage = new HelpBox { name = "generation-message" };
            _generationMessage.style.display = DisplayStyle.None;
            _generateButton.parent.Insert(_generateButton.parent.IndexOf(_generateButton), _generationMessage);

            // The message is about the inputs it was generated with.
            template.RegisterCallback<ChangeEvent<string>>(OnInputChanged);
            template.RegisterCallback<ChangeEvent<bool>>(OnInputChanged);
            template.RegisterCallback<ChangeEvent<float>>(OnInputChanged);
            template.RegisterCallback<ChangeEvent<Enum>>(OnInputChanged);
            template.RegisterCallback<ChangeEvent<Vector3>>(OnInputChanged);
            template.RegisterCallback<ChangeEvent<TimeRange>>(OnInputChanged);

            _generateButton.clicked += Generate;
            _cancelButton.clicked += analysis.CancelGeneration;

            // Without a result while it is generated.
            _results = new AnalysisResults<TParameters, TResult>(analysis, _player.Views, (result, number) =>
                new ResultDescription(analysis.Title, number, result == null ? "" : CardOf(result).Source,
                    result?.TimeRange ?? default));
            _results.Changed += DrawResults;
            _player.Views.Changed += RefreshShownIn;
            DrawResults();
        }

        public override string Title => _analysis.Title;

        public override void Open(TimeRange fullRange)
        {
            _parameters.FillEmpty(_player.Record);
            _options = new ParametersForm(_parameters);
            _template.Q("options").Add(_options.Root);
            _analysis.SetUpOptions(_options.Root);
        }

        public override void Dispose()
        {
            _player.Views.Changed -= RefreshShownIn;
            foreach (var result in _results.All)
                CloseVisualizers(result);
            _results.Dispose();
            _analysis.CancelGeneration();
        }

        private void OnInputChanged(EventBase evt)
        {
            // Labels notify the changes of their text too.
            if (evt.target is not Label)
                _analysis.ClearGenerationMessage();
        }

        // Why the last generation did not finish, or null.
        private (string Text, HelpBoxMessageType Type)? GenerationMessage => _analysis.Status switch
        {
            AnalysisStatus.Cancelled =>
                ("Generation cancelled. Earlier results are unchanged.", HelpBoxMessageType.Info),
            AnalysisStatus.Failed => (_analysis.Error, HelpBoxMessageType.Error),
            _ => null
        };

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
        // named above the button but the gaze choice, which its field tells; the generation of this analysis shows its
        // progress instead, and can be cancelled.
        public override void Refresh()
        {
            _options.Refresh();
            var generating = _analysis.Status == AnalysisStatus.Generating;
            var otherAnalysisGenerating = _player.IsAnalysisGenerating && !generating;
            // Worked out again once the parameters are edited only: it reads them all, which allocates.
            if (_missingChecked != _options.Version)
            {
                _missingChecked = _options.Version;
                _missingInput = _parameters.MissingInput();
                _missingShown = _missingInput == null ? null : _parameters.MissingInput(gazeChoice: false);
            }

            var missingInput = generating ? null : _missingInput;
            _generateButton.SetEnabled(!generating && !otherAnalysisGenerating && missingInput == null);
            var missingShown = generating ? null : _missingShown;
            SetGenerationMessage(generating ? null
                : missingShown != null ? (missingShown, HelpBoxMessageType.Error)
                : GenerationMessage);

            _generateButton.style.display = generating ? DisplayStyle.None : DisplayStyle.Flex;
            _generatingPanel.style.display = generating ? DisplayStyle.Flex : DisplayStyle.None;
            _cancelButton.SetEnabled(generating);

            if (generating)
                _generationProgressBar.value = _analysis.Progress;

            _analysis.RefreshOptions(_parameters);
        }

        // With a copy of the parameters, which the fields no longer change, over their time range: one generation at
        // a time, as the replay of its frames takes the scene.
        public override void Generate()
        {
            _options.Refresh();
            if (_player.IsAnalysisGenerating)
                return;

            var parameters = (TParameters)_parameters.Copy();
            _ = _analysis.Run(parameters, new RecordQueries(_player.Record, _player.RecordAssetBundle,
                _player.playerModulesRoot, parameters.RangeIn(_player.Record),
                progress => _analysis.Progress = progress));
        }

        // The card of a result: from the parameters it was generated with, then what its analysis adds.
        private ResultCard CardOf(TResult result)
        {
            var card = result.GeneratedWith == null
                ? new ResultCard("", Array.Empty<ResultParameter>())
                : ResultCard.Of(result.GeneratedWith, NameOf);
            _analysis.Describe(result, card);
            return card;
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
                var card = CardOf(result);
                var resultEntry = _resultCardTemplate.Instantiate();
                var view = _results.ViewOf(result);
                resultEntry.Q(className: "result-header").Insert(0,
                    new ResultNameField(view.Name, name => _results.Rename(result, name)));
                var outcome = resultEntry.Q<Label>("result-outcome");
                outcome.text = card.Outcome;
                outcome.tooltip = card.OutcomeTooltip;
                resultEntry.Q<Button>("delete-btn").clicked += () =>
                {
                    CloseVisualizers(result);
                    _results.Delete(result);
                };

                var dataSets = result.DataSets;
                if (AnalysisResultView.CanShow(result))
                {
                    var views = _results.ViewsOf(result);
                    for (var i = 0; i < views.Count; i++)
                        AddShowIn(resultEntry, views[i], i, views.Count > 1 ? result.ShownDataSets[i].Name : null);
                }

                AddVisualize(resultEntry, result, view.Name);

                // Every data set is exported into a folder, the button hidden for results without any.
                if (dataSets.Count > 0)
                {
                    var exportButton = resultEntry.Q<Button>("export-btn");
                    exportButton.style.display = DisplayStyle.Flex;
                    exportButton.clicked += () => ExportToFolder(result,
                        (folder, name) => ResultExport.Existing(result, folder, name, NameOf),
                        (folder, name) => ResultExport.Write(result, folder, name, NameOf));
                }

                var parameters = resultEntry.Q("result-parameters");
                AddParameter(parameters, new ResultParameter("Time range", view.Description.TimeRangeText));
                foreach (var parameter in card.Parameters)
                    AddParameter(parameters, parameter);

                // The table of each data set that has one, titled by its name when there are several.
                foreach (var dataSet in dataSets)
                {
                    if (dataSet.TableOf(NameOf) is not { } table)
                        continue;

                    var tableName = dataSets.Count > 1 ? dataSet.Name : null;
                    if (tableName != null)
                    {
                        var title = new Label(tableName);
                        title.AddToClassList("value-table__title");
                        parameters.parent.Insert(parameters.parent.IndexOf(parameters), title);
                    }

                    parameters.parent.Insert(parameters.parent.IndexOf(parameters),
                        new ValueTableElement(table, () => ExportTable(result, table, tableName)));
                }

                var notes = resultEntry.Q("result-notes");
                _analysis.AddNotes(notes, result);
                // The gaze each gaze source served, part of the result's provenance.
                foreach (var gaze in result.GeneratedWith?.GazeSources ?? Enumerable.Empty<GazeSource>())
                {
                    var exclusions = new EyeGazeExclusionsBox();
                    exclusions.Show(gaze.Served);
                    notes.Add(exclusions);
                }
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

        // A menu of the viewports to show a view of the result in, a new one beside them last, and where it is shown;
        // named after its data set when the result has several.
        private void AddShowIn(VisualElement resultEntry, AnalysisResultView view, int index, string dataSetName)
        {
            var showIn = new Button
            {
                text = dataSetName == null ? "Show in ▾" : $"Show {dataSetName} in ▾",
                tooltip = dataSetName == null ? "Show this result in a viewport" : $"Show {dataSetName} in a viewport"
            };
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
            resultEntry.Q("result-controls").Insert(index, showIn);

            var shownIn = new Label();
            shownIn.AddToClassList("result-shown-in");
            var outcome = resultEntry.Q<Label>("result-outcome");
            outcome.parent.Insert(outcome.parent.IndexOf(outcome) + 1 + index, shownIn);
            _shownIn.Add((shownIn, view, dataSetName));
            RefreshShownIn();
        }

        private void RefreshShownIn()
        {
            foreach (var (label, view, dataSetName) in _shownIn)
            {
                var viewports = _player.Views.Viewports.Where(viewport => viewport.View == view)
                    .Select(viewport => viewport.Name).ToList();
                var prefix = dataSetName == null ? "" : $"{dataSetName}: ";
                label.text = prefix + (viewports.Count > 0 ? $"Shown in: {string.Join(", ", viewports)}" : "Not shown");
                label.EnableInClassList("result-shown-in--none", viewports.Count == 0);
            }
        }

        // A menu of the data visualizers drawing the result or one of its data sets (see Visualizer{TParameters,
        // TData}), each opened in the Visualizers panel; none without any.
        private void AddVisualize(VisualElement resultEntry, TResult result, string resultName)
        {
            var visualizers = _player.Visualizers;
            if (visualizers == null)
                return;

            var choices = new object[] { result }.Concat(result.DataSets)
                .SelectMany(data => visualizers.VisualizersOf(data).Select(visualizer => (data, visualizer)))
                .ToList();
            if (choices.Count == 0)
                return;

            var visualize = new Button { text = "Visualize ▾", tooltip = "Draw this result with a visualizer" };
            visualize.AddToClassList("result-controls__show-in");
            visualize.clicked += () =>
            {
                var menu = new PopupMenu();
                foreach (var (data, (title, type)) in choices)
                {
                    var dataSetName = (data as DataSet)?.Name;
                    menu.AddItem(dataSetName == null ? title : $"{title} · {dataSetName}", false, () =>
                        visualizers.Open(type, data, dataSetName == null ? resultName : $"{resultName} · {dataSetName}"));
                }

                menu.DropDown(visualize);
            };
            var controls = resultEntry.Q("result-controls");
            controls.Insert(controls.IndexOf(resultEntry.Q("export-btn")), visualize);
        }

        // Closes the data visualizers of the result and of its data sets, e.g. once it is deleted.
        private void CloseVisualizers(TResult result)
        {
            _player.Visualizers?.Close(result);
            foreach (var dataSet in result.DataSets)
                _player.Visualizers?.Close(dataSet);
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

        // Asks where to save a table of a result, named after it and its data set, if any, and saves it there as CSV.
        private void ExportTable(TResult result, ValueTable table, string dataSetName)
        {
            var name = _results.ViewOf(result).Name + (dataSetName == null ? "" : $" {dataSetName}");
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
