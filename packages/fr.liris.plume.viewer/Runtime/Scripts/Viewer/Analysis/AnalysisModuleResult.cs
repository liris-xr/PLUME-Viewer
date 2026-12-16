using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// What one generation of an analysis produced: its data sets in public readonly fields, e.g. a
    /// <see cref="SpatialValues"/>, labelled by their field's name and <see cref="UnitAttribute"/> (a field
    /// <c>GazeDuration</c> with <c>[Unit("s")]</c> reads "Gaze duration (s)"), and anything else its viewers need.
    /// </summary>
    public abstract class AnalysisModuleResult
    {
        private readonly List<string> _warnings = new();

        /// <summary>The time range analysed, set as its generation starts.</summary>
        public TimeRange TimeRange { get; internal set; }

        /// <summary>What to know of the result before using it, e.g. why it is empty, for the user: told by its
        /// analysis as it generates, and shown by its card, its views and the files exported of it.</summary>
        public IReadOnlyList<string> Warnings => _warnings;

        /// <summary>The <see cref="Warnings"/>, one per line.</summary>
        public string WarningsText => string.Join("\n", _warnings);

        /// <summary>Changes whenever values are added to the result as it is generated: its views draw it again.
        /// </summary>
        public int Version { get; private set; }

        /// <summary>How much of it is generated, from 0 to 1, while it is; null once complete.</summary>
        public float? Progress { get; internal set; }

        /// <summary>The values computed, shown on the result's card with Copy and Export CSV; null for none. A result
        /// no viewport can show (see <see cref="AnalysisResultView.CanShow"/>) is its values only.</summary>
        /// <param name="nameOf">The name the hierarchy shows of an object, as the card names it.</param>
        public virtual ValueTable TableOf(Func<Guid, string> nameOf) => Shown == this ? null : Shown.TableOf(nameOf);

        /// <summary>Whether it was generated without any value, e.g. no heat anywhere: it is kept, with a warning of
        /// its analysis. By default, whether its data sets are all empty.</summary>
        public virtual bool IsEmpty => Shown != this && DataSets.All(dataSet => dataSet.Values.IsEmpty);

        /// <summary>Its data sets, its public <see cref="SpatialValues"/> fields, in the order declared.</summary>
        internal IEnumerable<(FieldInfo Field, SpatialValues Values)> DataSets => GetType()
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Where(field => typeof(SpatialValues).IsAssignableFrom(field.FieldType))
            .Select(field => (field, (SpatialValues)field.GetValue(this)))
            .Where(dataSet => dataSet.Item2 != null);

        /// <summary>What its viewports show: its first data set, else itself, e.g. a <see cref="SpatialValues"/>.
        /// </summary>
        internal AnalysisModuleResult Shown => DataSets.Select(dataSet => dataSet.Values).FirstOrDefault() ?? this;

        /// <summary>Whether a result of this type has data sets (see <see cref="DataSets"/>).</summary>
        internal static bool HasDataSets(Type resultType) => resultType
            .GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Any(field => typeof(SpatialValues).IsAssignableFrom(field.FieldType));

        /// <summary>
        /// Ends its generation, as <see cref="Analysis{TParameters,TResult}.Generate"/> returned it: its time range and
        /// parameters kept, each data set named after its field and given its unit and time range, then completed,
        /// its warnings told on the result.
        /// </summary>
        internal void Complete(TimeRange timeRange, AnalysisParameters parameters)
        {
            TimeRange = timeRange;
            GeneratedWith = parameters;
            foreach (var (field, values) in DataSets.ToList())
            {
                values.ValueName = AnalysisParameter.LabelOf(field.Name);
                values.Unit = field.GetCustomAttribute<UnitAttribute>()?.Unit;
                values.TimeRange = timeRange;
                foreach (var warning in values.Warnings)
                    Warn(warning);
                values.Complete();
            }

            (this as SpatialValues)?.Complete();
        }

        /// <summary>Releases it and its data sets, e.g. once deleted.</summary>
        internal void Release()
        {
            foreach (var (_, values) in DataSets.ToList())
                values.Dispose();
            (this as IDisposable)?.Dispose();
        }

        /// <summary>Adds to its <see cref="Warnings"/>, as its analysis generates it: shown on its card.</summary>
        public void Warn(string warning) => _warnings.Add(warning);

        /// <summary>The copy of the parameters it was generated with, set by the viewer as its generation ends; its
        /// card is built from them.</summary>
        internal AnalysisParameters GeneratedWith { get; set; }

        /// <summary>Tells the views of the result that values were added to it.</summary>
        internal void NotifyValuesAdded() => Version++;
    }
}
