using System;
using System.Collections.Generic;
using System.Linq;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// What the card of a result tells: its outcome, then the parameters it was generated with, folded, after the
    /// result's time range. What it is generated from names it in pickers and captions.
    /// </summary>
    public sealed class ResultCard
    {
        /// <summary>What it is generated from, e.g. "Main → PB Ground" (see <see cref="Brief"/>).</summary>
        public string Source { get; }

        /// <summary>E.g. "Peak presence time: 19.2 s".</summary>
        public string Outcome { get; }

        /// <summary>What the outcome measures, or null.</summary>
        public string OutcomeTooltip { get; }

        /// <summary>Its parameters, but its time range, in the order the card shows them.</summary>
        public IReadOnlyList<ResultParameter> Parameters { get; }

        public ResultCard(string source, string outcome, string outcomeTooltip,
            IReadOnlyList<ResultParameter> parameters)
        {
            Source = source;
            Outcome = outcome;
            OutcomeTooltip = outcomeTooltip;
            Parameters = parameters;
        }

        /// <param name="parameters">Those it was generated with, as rows (see <see cref="RowsOf"/>).</param>
        public ResultCard(string source, string outcome, string outcomeTooltip, AnalysisParameters parameters)
            : this(source, outcome, outcomeTooltip, RowsOf(parameters))
        {
        }

        /// <summary>A row per parameter that counts, in the order declared: its label, its unit, its value.</summary>
        public static IReadOnlyList<ResultParameter> RowsOf(AnalysisParameters parameters) =>
            AnalysisParameter.Of(parameters.GetType()).Where(parameter => parameter.IsRelevant(parameters))
                .Select(parameter => parameter.RowOf(parameters)).ToList();

        /// <summary>
        /// <paramref name="objects"/> in a few words, for <see cref="Source"/>: their names up to two, else their
        /// count, e.g. "22 receivers"; their details are in the parameters.
        /// </summary>
        /// <param name="nameOf">The name the hierarchy shows of an object.</param>
        public static string Brief<T>(IReadOnlyCollection<RecordedObject<T>> objects, string plural,
            Func<Guid, string> nameOf) where T : UnityEngine.Object =>
            objects.Count > 2
                ? $"{objects.Count} {plural}"
                : string.Join(", ", objects.Select(recordedObject => nameOf(recordedObject.Guid)));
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
