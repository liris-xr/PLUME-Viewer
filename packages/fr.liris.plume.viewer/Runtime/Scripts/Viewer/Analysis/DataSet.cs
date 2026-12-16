using System;
using System.Collections.Generic;

namespace PLUME.Viewer
{
    /// <summary>
    /// One data set of a result, in a public readonly field of it, named after the field: values over space (see
    /// <see cref="SpatialValues"/>), a table (see <see cref="ValueTable"/>) or a path over time (see
    /// <see cref="PathOverTime"/>). Each kind has its own view in the viewports, its table on the result's card and its
    /// files once exported; every data set of a result is shown and exported.
    /// </summary>
    public abstract class DataSet
    {
        private readonly List<string> _warnings = new();

        // The kinds are the viewer's: each has its view and its export.
        private protected DataSet()
        {
        }

        /// <summary>What it measures, e.g. "Gaze duration": from the result's field holding it.</summary>
        public string Name { get; internal set; }

        /// <summary>Of its values, e.g. "s": from the <see cref="UnitAttribute"/> of the result's field holding it;
        /// null for none.</summary>
        public string Unit { get; internal set; }

        /// <summary>The time range analysed, set as its result completes.</summary>
        public TimeRange TimeRange { get; internal set; }

        /// <summary>Changes whenever values are added to it: its views draw it again.</summary>
        public int Version { get; private set; }

        /// <summary>Whether it holds no value, e.g. no point of a path. A value of 0 is a value.</summary>
        public abstract bool IsEmpty { get; }

        /// <summary>What to know of it, told on its result as it completes.</summary>
        internal IReadOnlyList<string> Warnings => _warnings;

        internal void Warn(string warning) => _warnings.Add(warning);

        /// <summary>Tells its views that values were added to it.</summary>
        internal void NotifyValuesAdded() => Version++;

        /// <summary>Ends its generation, as its result completes: any later change throws, where it can change.
        /// </summary>
        internal virtual void Complete()
        {
        }

        /// <summary>Releases what it holds, e.g. GPU buffers, once its result is deleted.</summary>
        internal virtual void Release()
        {
        }

        /// <summary>Its values as a table on its result's card, copied or exported as CSV; null for none, e.g. values
        /// over meshes.</summary>
        /// <param name="nameOf">The name the hierarchy shows of an object, as the card names it.</param>
        internal abstract ValueTable TableOf(Func<Guid, string> nameOf);

        /// <summary>Its files once exported, each by the end of its name after the data set's, e.g. ".csv" or
        /// "_Door_12.ply", and how to write it at a path.</summary>
        internal abstract IEnumerable<(string Suffix, Action<string> Write)> ExportFiles(Func<Guid, string> nameOf);

        /// <summary>Starts showing it in one viewport, or null when the viewports do not show its kind, e.g. a table.
        /// </summary>
        /// <param name="result">Its result, telling its warnings in the view.</param>
        /// <param name="kind">What its view's settings are remembered by, e.g. the type of its result.</param>
        internal virtual IViewportViewInstance Show(AnalysisResult result, ViewportSlots slots, string savedState,
            string kind) => null;

        /// <summary>Whether the viewports show the data sets of this type (see <see cref="Show"/>).</summary>
        internal static bool IsShown(Type dataSetType) =>
            typeof(DataSet).IsAssignableFrom(dataSetType) && !typeof(ValueTable).IsAssignableFrom(dataSetType);
    }
}
