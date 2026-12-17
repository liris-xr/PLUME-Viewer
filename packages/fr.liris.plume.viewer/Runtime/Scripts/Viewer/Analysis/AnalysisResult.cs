using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace PLUME.Viewer
{
    /// <summary>
    /// What one generation of an analysis produced: its data sets in public readonly fields (see <see cref="DataSet"/>:
    /// a <see cref="SpatialValues"/>, a <see cref="ValueTable"/> or a <see cref="PathOverTime"/>), each named after its
    /// field and labelled by its <see cref="UnitAttribute"/> (a field <c>GazeDuration</c> with <c>[Unit("s")]</c> reads
    /// "Gaze duration (s)"), and anything else its viewers need. Every data set is shown, on its card and in the
    /// viewports, and exported.
    /// </summary>
    public abstract class AnalysisResult
    {
        private readonly List<string> _warnings = new();

        /// <summary>The time range analysed, set as its generation starts.</summary>
        public TimeRange TimeRange { get; internal set; }

        /// <summary>What to know of the result before using it, e.g. why it is empty, for the user: told by its
        /// analysis as it generates, and shown by its card, its views and the files exported of it.</summary>
        public IReadOnlyList<string> Warnings => _warnings;

        /// <summary>The <see cref="Warnings"/>, one per line.</summary>
        public string WarningsText => string.Join("\n", _warnings);

        /// <summary>How much of it is generated, from 0 to 1, while it is; null once complete.</summary>
        public float? Progress { get; internal set; }

        /// <summary>Whether it was generated without any value, e.g. no heat anywhere: it is kept, with a warning of
        /// its analysis. By default, whether it has data sets and they are all empty: values of 0 are values.
        /// </summary>
        public virtual bool IsEmpty => DataSets is { Count: > 0 } dataSets && dataSets.All(dataSet => dataSet.IsEmpty);

        /// <summary>Its data sets, its public <see cref="DataSet"/> fields set, in the order declared.</summary>
        internal IReadOnlyList<DataSet> DataSets => DataSetFields(GetType())
            .Select(field => (DataSet)field.GetValue(this)).Where(dataSet => dataSet != null).ToList();

        /// <summary>Its data sets the viewports show, in the order declared (see <see cref="DataSet.Show"/>).
        /// </summary>
        internal IReadOnlyList<DataSet> ShownDataSets =>
            DataSets.Where(dataSet => DataSet.IsShown(dataSet.GetType())).ToList();

        /// <summary>Whether a result of this type has a data set the viewports show.</summary>
        internal static bool HasShownDataSets(Type resultType) =>
            DataSetFields(resultType).Any(field => DataSet.IsShown(field.FieldType));

        private static IEnumerable<FieldInfo> DataSetFields(Type resultType) => resultType
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Where(field => typeof(DataSet).IsAssignableFrom(field.FieldType));

        /// <summary>
        /// Ends its generation, as <see cref="Analysis{TParameters,TResult}.Generate"/> returned it: its time range and
        /// parameters kept, each data set named after its field and given its unit and time range, then completed,
        /// its warnings told on the result.
        /// </summary>
        internal void Complete(TimeRange timeRange, AnalysisParameters parameters)
        {
            TimeRange = timeRange;
            GeneratedWith = parameters;
            // The objects its parameters ignore (their Ignored field), which its heatmaps' views leave out, but not
            // the others its generation hid, e.g. a position heatmap's caster.
            var ignored = (parameters?.GetType().GetField("Ignored")?.GetValue(parameters) as IEnumerable)
                ?.OfType<IRecordedObject>().Select(recordedObject => recordedObject.Guid).ToArray();
            foreach (var field in DataSetFields(GetType()))
            {
                if (field.GetValue(this) is not DataSet dataSet)
                    continue;

                if (dataSet is SpatialValues spatial && ignored != null)
                    spatial.Hidden = ignored;

                dataSet.Name = AnalysisParameter.LabelOf(field.Name);
                dataSet.Unit = field.GetCustomAttribute<UnitAttribute>()?.Unit;
                dataSet.TimeRange = timeRange;
                foreach (var warning in dataSet.Warnings)
                    Warn(warning);
                dataSet.Complete();
            }
        }

        /// <summary>Releases it and its data sets, e.g. once deleted.</summary>
        internal void Release()
        {
            foreach (var dataSet in DataSets)
                dataSet.Release();
            (this as IDisposable)?.Dispose();
        }

        /// <summary>Adds to its <see cref="Warnings"/>, as its analysis generates it: shown on its card.</summary>
        public void Warn(string warning) => _warnings.Add(warning);

        /// <summary>The copy of the parameters it was generated with, set by the viewer as its generation ends; its
        /// card is built from them.</summary>
        internal AnalysisParameters GeneratedWith { get; set; }
    }
}
