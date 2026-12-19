using System;
using System.Collections.Generic;
using System.Linq;

namespace PLUME.Viewer
{
    /// <summary>
    /// What the card of a result tells, built by the viewer from the parameters it was generated with: what it is
    /// generated from, which names it in pickers and captions, the rows its analysis adds (see
    /// <see cref="Analysis{TParameters,TResult}.Describe"/>), then the parameters, folded, after its time range.
    /// </summary>
    public sealed class ResultCard
    {
        private readonly List<(string Label, string Value, string Tooltip)> _rows = new();

        // The rows its parameters tell of the generation, after its analysis', e.g. the frame its gaze was read in.
        private readonly List<(string Label, string Value, string Tooltip)> _generationRows = new();

        internal ResultCard(string source, IReadOnlyList<ResultParameter> parameters)
        {
            Source = source;
            Parameters = parameters;
        }

        /// <summary>What it is generated from, e.g. "Main → PB Ground": its required objects, in the order declared.
        /// </summary>
        public string Source { get; }

        /// <summary>Its parameters that count, but its time ranges, in the order the card shows them.
        /// </summary>
        public IReadOnlyList<ResultParameter> Parameters { get; }

        /// <summary>Adds a row above the parameters, e.g. <c>AddRow("Peak presence time", "19.2 s")</c>.</summary>
        /// <param name="tooltip">What the value measures, or null.</param>
        public void AddRow(string label, string value, string tooltip = null) => _rows.Add((label, value, tooltip));

        /// <summary>The rows added, one per line, e.g. "Peak presence time: 19.2 s".</summary>
        internal string Outcome =>
            string.Join("\n", _rows.Concat(_generationRows).Select(row => $"{row.Label}: {row.Value}"));

        /// <summary>What the rows measure, one per line, or null.</summary>
        internal string OutcomeTooltip => _rows.Any(row => row.Tooltip != null)
            ? string.Join("\n", _rows.Where(row => row.Tooltip != null).Select(row => row.Tooltip))
            : null;

        /// <summary>The card of a result generated with these parameters, before its analysis adds its rows.</summary>
        /// <param name="nameOf">The name the hierarchy shows of an object.</param>
        internal static ResultCard Of(AnalysisParameters parameters, Func<Guid, string> nameOf)
        {
            var relevant = AnalysisParameter.Of(parameters.GetType())
                .Where(parameter => parameter.IsRelevant(parameters)).ToList();
            var source = relevant.Where(parameter => parameter.IsRequired &&
                                                     (parameter.RecordedType != null ||
                                                      parameter.Type == typeof(GazeSource)))
                .Select(parameter => SourceOf(parameter, parameter.Field.GetValue(parameters), nameOf))
                .Where(text => text.Length > 0);
            var card = new ResultCard(string.Join(" → ", source), RowsOf(parameters).ToList());
            foreach (var gaze in parameters.GazeSources)
                if (gaze.Served != null && GazeSourceField.Describe(gaze.Reading) is { } reading)
                    card._generationRows.Add(("Gaze relative to", reading, null));
            return card;
        }

        // The rows of the parameters that count but the time ranges: a gaze source in the rows it names itself by, a
        // group on in "On" then its own rows.
        private static IEnumerable<ResultParameter> RowsOf(AnalysisParameters parameters) =>
            AnalysisParameter.Of(parameters.GetType())
                .Where(parameter => parameter.IsRelevant(parameters) && parameter.Type != typeof(TimeRange))
                .SelectMany(parameter => parameter.Field.GetValue(parameters) switch
                {
                    GazeSource gaze => gaze.Rows,
                    AnalysisParameters group => RowsOf(group).Prepend(new ResultParameter(parameter.Label, "On")),
                    _ => new[] { parameter.RowOf(parameters) }
                });

        // A required object or objects in a few words: their names up to two, else their count, e.g. "22 receivers".
        private static string SourceOf(AnalysisParameter parameter, object value, Func<Guid, string> nameOf)
        {
            string Brief(IEnumerable<Guid> guids)
            {
                var list = guids.ToList();
                return list.Count > 2 ? $"{list.Count} {parameter.Noun}" : string.Join(", ", list.Select(nameOf));
            }

            return value switch
            {
                IRecordedObject recorded => nameOf(recorded.Guid),
                GazeSource gaze => nameOf(gaze.Camera.Guid),
                IRecordedObjectSet { Scope: RecordedObjectScope.Only } set => Brief(set.Guids),
                IRecordedObjectSet { Scope: RecordedObjectScope.AllExcept } set when set.Guids.Any() =>
                    $"all {parameter.Noun} except {Brief(set.Guids)}",
                IRecordedObjectSet => $"all {parameter.Noun}",
                Array array => Brief(array.Cast<IRecordedObject>().Select(recorded => recorded.Guid)),
                _ => ""
            };
        }
    }

    /// <summary>A parameter of a result, as its card shows it: a label, and a value as text or as the objects it names.
    /// </summary>
    public readonly struct ResultParameter
    {
        public string Label { get; }

        /// <summary>The value, null when it is <see cref="Objects"/>.</summary>
        public string Text { get; }

        /// <summary>The objects, GameObjects or components, shown by the names the hierarchy shows; null when the value
        /// is <see cref="Text"/>.</summary>
        public IReadOnlyList<Guid> Objects { get; }

        /// <summary>Whether <see cref="Text"/> stands for no value, e.g. "None": shown in italic.</summary>
        public bool IsPlaceholder { get; }

        public ResultParameter(string label, string text, bool isPlaceholder = false)
        {
            Label = label;
            Text = text;
            Objects = null;
            IsPlaceholder = isPlaceholder;
        }

        public ResultParameter(string label, IReadOnlyList<Guid> objects)
        {
            Label = label;
            Text = null;
            Objects = objects;
            IsPlaceholder = false;
        }

        /// <summary>A yes or no.</summary>
        public ResultParameter(string label, bool value) : this(label, value ? "Yes" : "No")
        {
        }
    }
}
