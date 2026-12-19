using System;
using System.Collections.Generic;
using Liris.SymbolicFormulas;
using PLUME.Viewer.Player;
using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>
    /// One quantity over space: a number per object, or per sample of its receivers, where its sampler keeps them (see
    /// <see cref="Sampler"/>), e.g. the seconds each point of the scene was pointed at. Values are plain numbers,
    /// in the unit of what is added, never normalised. Filled while generating: through a projection or a region in the
    /// frame replayed (see <see cref="Add(Frame, Projection, double)"/>), then transformed point by point (see
    /// <see cref="Apply(Func{SymbolicFloat, SymbolicFloat})"/>); a sample without a value, e.g. divided by 0 or given
    /// a NaN, has no value, not 0. Values may be negative, e.g. differences. Reduced to a number (see <see cref="Max"/>,
    /// <see cref="Sum"/>, <see cref="Mean"/>, <see cref="Percentile"/>, <see cref="CountAbove"/>). A data set of a result (see <see cref="DataSet"/>): viewports draw it as a heatmap
    /// (see <see cref="HeatmapDrawing"/>); its card shows the values per object as a table, exported as CSV, and those
    /// over meshes are exported as point clouds (see <see cref="ResultExport"/>).
    /// </summary>
    /// <example>
    /// <code>
    /// var pointingDuration = new SpatialValues(new TriangleGridSampler { Density = 1000 }, receivers);
    /// await foreach (var frame in Record.ReplayFramesAsync(parameters.Range))
    /// {
    ///     var controller = frame.Find(parameters.Controller);
    ///     if (controller == null)
    ///         continue;
    ///     var ray = Projection.Orthographic(controller.position, controller.forward, controller.up, height: 0.1f);
    ///     pointingDuration.Add(frame, ray, sample => frame.Duration * Falloff.Gaussian(Length(sample.ProjectedPosition)));
    /// }
    /// </code>
    /// </example>
    public sealed class SpatialValues : DataSet, IDisposable
    {
        // The receivers of a set made for them; null for one an analysis adds to itself.
        private readonly IReadOnlyList<RecordedObject<Renderer>> _receivers;

        // The values that are numbers in increasing order, and their sum, as last read, and the version read; the
        // version being read without waiting, -1 for none.
        private float[] _numbers;
        private double _sum;
        private int _numbersVersion = -1;
        private int _readingVersion = -1;

        // Called back with the values read, made once: the views ask for them every frame.
        private readonly Action<List<float>> _onRead;

        private bool _complete;

        /// <summary>
        /// Values kept where <paramref name="sampler"/> places them: per object (see <see cref="ObjectSampler"/>), or
        /// at samples of the meshes of <paramref name="receivers"/> (see <see cref="SurfaceSampler"/>), all 0. Both
        /// take the same operations. Receivers only decide where values are kept: everything replayed still blocks
        /// projections.
        /// </summary>
        /// <param name="sampler">Where the values are kept, e.g. <c>new TriangleGridSampler { Density = 1000 }</c>;
        /// the sets made with the same surface sampler instance, or with Poisson disk samplers of the same spacing, share
        /// their samples, and only they combine.</param>
        /// <param name="receivers">What a projection or a region adds to; null for values an analysis adds to an
        /// object at a time.</param>
        /// <exception cref="AddonException">This GPU cannot add values at the sampler's points.</exception>
        public SpatialValues(Sampler sampler, IReadOnlyList<RecordedObject<Renderer>> receivers = null)
        {
            Sampler = sampler ?? throw new ArgumentNullException(nameof(sampler));
            _receivers = receivers;
            Store = sampler.CreateStore();
            _onRead = OnRead;
        }

        /// <summary>What the values measure, e.g. "Gaze duration": its <see cref="DataSet.Name"/>.</summary>
        public string ValueName => Name;

        /// <summary>Where the values are kept, as given.</summary>
        public Sampler Sampler { get; }

        /// <summary>The record identifiers of the objects its analysis' parameters ignore (their <c>Ignored</c>
        /// field), e.g. a vignette in front of the camera: its views draw neither them nor their children, set as the
        /// generation ends.</summary>
        internal IReadOnlyCollection<Guid> Hidden { get; set; } = Array.Empty<Guid>();

        /// <summary>The values, per object or at samples.</summary>
        internal ValueStore Store { get; }

        /// <summary>What a relative value is a share of, and its total in <see cref="Unit"/>: the sum of the values per
        /// object; over meshes, the duration analysed for seconds, else 0, none.</summary>
        public (string Name, float Value) Total =>
            Store is ObjectValues ? ($"all {ValueName?.ToLowerInvariant()}", Sum())
            : Unit == "s" ? ("the duration analysed", (float)TimeRange.Duration)
            : (null, 0);

        /// <summary>Adds to the value of a recorded object, e.g. 1 for one more interaction.</summary>
        /// <exception cref="InvalidOperationException">The values are over meshes, not per object, or the result is
        /// complete.</exception>
        public void Add<T>(RecordedObject<T> recordedObject, double value) where T : UnityEngine.Object =>
            Add(recordedObject.Guid, value);

        // Adds to the value of a GameObject, by its record identifier.
        internal void Add(Guid gameObject, double value)
        {
            CheckOpen();
            if (Store is not ObjectValues objects)
                throw new InvalidOperationException("These values are over meshes: add to them through a projection " +
                                                    "or a region.");

            objects.Add(gameObject, (float)value);
            NotifyValuesAdded();
        }

        /// <summary>
        /// Adds <paramref name="amount"/> to the first visible surfaces of the receivers that
        /// <paramref name="projection"/> reaches in <paramref name="frame"/>, e.g. <c>frame.Duration</c> for seconds.
        /// </summary>
        /// <exception cref="InvalidOperationException">The frame is not one an analysis replays, or has passed, or the
        /// result is complete.</exception>
        public void Add(Frame frame, Projection projection, double amount) => Add(frame, projection, _ => amount);

        /// <summary>
        /// Adds a formula of each sample to the first visible surfaces of the receivers that
        /// <paramref name="projection"/> reaches in <paramref name="frame"/>: everything replayed blocks it, but the objects
        /// the frame hides (see <see cref="Frame.Hide{T}(RecordedObject{T})"/>). The formula runs once, recording a
        /// program evaluated on the GPU at each sample; the C# values it captures, e.g. <c>frame.Duration</c>, are
        /// read once. With an <see cref="ObjectSampler"/>, each receiver gets the strongest weight among its points.
        /// </summary>
        /// <example><c>values.Add(frame, ray, sample =&gt; frame.Duration * Falloff.Gaussian(Length(sample.ProjectedPosition)))</c></example>
        /// <exception cref="ArgumentException">The formula is too long or failed while being read.</exception>
        /// <exception cref="InvalidOperationException">The frame is not one an analysis replays, or has passed, or the
        /// result is complete.</exception>
        public void Add(Frame frame, Projection projection, Func<ProjectionSample, SymbolicFloat> amount)
        {
            if (projection == null)
                throw new ArgumentNullException(nameof(projection));
            AddThrough(frame, projection, null, amount);
        }

        /// <summary>Adds <paramref name="amount"/> to every sample of the receivers in <paramref name="region"/>, in
        /// <paramref name="frame"/>, walls not blocking, e.g. 1 once per grab.</summary>
        /// <exception cref="InvalidOperationException">The frame is not one an analysis replays, or has passed, or the
        /// result is complete.</exception>
        public void Add(Frame frame, Region region, double amount) => Add(frame, region, _ => amount);

        /// <summary>
        /// Adds a formula of each sample to every sample of the receivers in <paramref name="region"/>, in
        /// <paramref name="frame"/>, walls not blocking. See
        /// <see cref="Add(Frame, Projection, Func{ProjectionSample, SymbolicFloat})"/> for how the formula runs.
        /// </summary>
        /// <example><c>values.Add(frame, Region.Sphere(hand, 0.3f), sample =&gt; frame.Duration * (1 - Distance(sample.WorldPosition, hand) / 0.3f))</c></example>
        /// <exception cref="ArgumentException">The formula is too long or failed while being read.</exception>
        /// <exception cref="InvalidOperationException">The frame is not one an analysis replays, or has passed, or the
        /// result is complete.</exception>
        public void Add(Frame frame, Region region, Func<RegionSample, SymbolicFloat> amount)
        {
            if (region == null)
                throw new ArgumentNullException(nameof(region));
            AddThrough(frame, null, region, amount);
        }

        /// <summary>Adds <paramref name="other"/>'s values point by point; a receiver either lacks reads as 0.
        /// </summary>
        /// <exception cref="ArgumentException">The other set has another sampler.</exception>
        /// <exception cref="InvalidOperationException">The result is complete.</exception>
        public void Add(SpatialValues other) => Apply(other, (value, otherValue) => value + otherValue);

        /// <summary>Divides by <paramref name="other"/>'s values point by point, e.g. sums by durations for means;
        /// dividing by 0 gives no value.</summary>
        /// <exception cref="ArgumentException">The other set has another sampler.</exception>
        /// <exception cref="InvalidOperationException">The result is complete.</exception>
        public void Divide(SpatialValues other) => Apply(other, (value, otherValue) => value / otherValue);

        /// <summary>Multiplies every value by <paramref name="factor"/>.</summary>
        /// <exception cref="InvalidOperationException">The result is complete.</exception>
        public void Multiply(double factor) => Apply(value => value * factor);

        /// <summary>Divides every value by <paramref name="divisor"/>: by 0, no value is left.</summary>
        /// <exception cref="InvalidOperationException">The result is complete.</exception>
        public void Divide(double divisor) => Apply(value => value / divisor);

        /// <summary>Replaces each value by a formula of it, in one parallel pass, e.g. <c>v =&gt; Min(v, 10)</c>.
        /// </summary>
        /// <exception cref="ArgumentException">The formula is too long or failed while being read.</exception>
        /// <exception cref="InvalidOperationException">The result is complete.</exception>
        public void Apply(Func<SymbolicFloat, SymbolicFloat> formula)
        {
            CheckOpen();
            using var compiled = SymbolicFormula.Compile(formula);
            Store.Apply(compiled);
            NotifyValuesAdded();
        }

        /// <summary>
        /// Replaces each value by a formula of it and of <paramref name="other"/>'s value at the same object or
        /// sample, in one parallel pass; an object or a receiver either lacks reads as 0.
        /// </summary>
        /// <exception cref="ArgumentException">The other set is of another kind or sampler, or the formula is too long
        /// or failed while being read.</exception>
        /// <exception cref="InvalidOperationException">This result is complete.</exception>
        public void Apply(SpatialValues other, Func<SymbolicFloat, SymbolicFloat, SymbolicFloat> formula)
        {
            CheckOpen();
            if (other == null)
                throw new ArgumentNullException(nameof(other));
            using var compiled = SymbolicFormula.Compile(formula);
            Store.Apply(other.Store, compiled);
            NotifyValuesAdded();
        }

        /// <summary>The value of a recorded object; 0 for one without, or over meshes.</summary>
        public float ValueOf<T>(RecordedObject<T> recordedObject) where T : UnityEngine.Object =>
            ValueOf(recordedObject.Guid);

        // The value of a GameObject, by its record identifier; 0 for one without.
        internal float ValueOf(Guid gameObject) => Store.ValueOf(gameObject) ?? 0;

        // The reductions below are of the values that are numbers: per object, those of the objects added to; over
        // meshes, every sample of the receivers reached, 0 where nothing was added. They read the values back once
        // per change, the frame waiting for the GPU over meshes; a result's values are read once, as it completes.

        /// <summary>The highest value; 0 while there are none.</summary>
        public float Max()
        {
            var numbers = Numbers();
            return numbers.Length > 0 ? numbers[^1] : 0;
        }

        /// <summary>The sum of the values.</summary>
        public float Sum()
        {
            Numbers();
            return (float)_sum;
        }

        /// <summary>The mean of the values; 0 while there are none.</summary>
        public float Mean()
        {
            var numbers = Numbers();
            return numbers.Length > 0 ? (float)(_sum / numbers.Length) : 0;
        }

        /// <summary>The value at <paramref name="percent"/>, from 0 the lowest to 100 the highest, the nearest rank; 0
        /// while there are none.</summary>
        public float Percentile(double percent)
        {
            var numbers = Numbers();
            return numbers.Length > 0 ? numbers[NearestRank(percent, numbers.Length)] : 0;
        }

        /// <summary>How many values are above <paramref name="threshold"/>, e.g. the points looked at more than 1 s.
        /// </summary>
        public int CountAbove(double threshold)
        {
            var numbers = Numbers();
            return numbers.Length - FirstIndex(numbers, value => value > threshold);
        }

        /// <summary>The index of the first of <paramref name="sorted"/>, in increasing order, that is
        /// <paramref name="past"/> a bound, by bisection; their count for none.</summary>
        internal static int FirstIndex(IReadOnlyList<float> sorted, Func<float, bool> past)
        {
            int low = 0, high = sorted.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (past(sorted[middle]))
                    high = middle;
                else
                    low = middle + 1;
            }

            return low;
        }

        /// <summary>The index of the value at <paramref name="percent"/> among <paramref name="count"/> in increasing
        /// order, the nearest rank.</summary>
        internal static int NearestRank(double percent, int count) =>
            Math.Clamp((int)Math.Ceiling(Math.Clamp(percent, 0, 100) / 100 * count) - 1, 0, count - 1);

        /// <summary>Ends the generation of the values: any later change throws. Reads them back once, for the card and
        /// the views.</summary>
        internal override void Complete()
        {
            _complete = true;
            Numbers();
        }

        /// <summary>Per object, whether no object got a value; over meshes, where every sample starts at 0, whether
        /// every value is 0. Negative values are values.</summary>
        public override bool IsEmpty => Store.IsEmpty(Numbers());

        /// <summary>
        /// The values that are numbers in increasing order, as last read, e.g. for a view's range and percentiles,
        /// never waiting: read again a few frames late once values were added, one read at a time; null until first
        /// read.
        /// </summary>
        internal IReadOnlyList<float> SortedValues
        {
            get
            {
                if (_numbersVersion != Version && _readingVersion < 0)
                {
                    _readingVersion = Version;
                    Store.ReadAsync(_onRead);
                }

                return _numbers;
            }
        }

        private void OnRead(List<float> values)
        {
            var version = _readingVersion;
            _readingVersion = -1;
            if (values != null && version > _numbersVersion)
                SetNumbers(version, values);
        }

        /// <summary>
        /// Sets the values at the vertices of the mesh of a renderer of <paramref name="replay"/>, once per renderer:
        /// a renderer without a mesh, or one the record does not identify, gets none.
        /// </summary>
        /// <param name="values">One per vertex of the mesh.</param>
        /// <exception cref="ArgumentException">Not one value per vertex.</exception>
        /// <exception cref="InvalidOperationException">The values are per object.</exception>
        internal void SetVertexValues(PlayerContext replay, Renderer renderer, float[] values)
        {
            if (Store is not SampleValues samples)
                throw new InvalidOperationException("These values are per object, not over meshes.");
            if (samples.ValuesOf(replay, renderer, new VertexSampler()) is not { } meshValues)
                return;

            if (values.Length != meshValues.Sampler.VertexCount)
                throw new ArgumentException($"'{renderer.name}' has {meshValues.Sampler.VertexCount} vertices, not " +
                                            $"{values.Length} values.", nameof(values));

            meshValues.ValuesBuffer.SetData(values);
            NotifyValuesAdded();
        }

        /// <summary>The value of each object, highest first, by its name and its record identifier; none over meshes,
        /// exported as point clouds instead.</summary>
        internal override ValueTable TableOf(Func<Guid, string> nameOf) =>
            Store.TableOf(nameOf, $"{ValueName} ({Unit})");

        // Adds through a projection or a region in a frame an analysis replays, the amount recorded into the formula
        // the generation keeps for its program: recorded every frame, only its constants change.
        private void AddThrough<TSample>(Frame frame, Projection projection, Region region,
            Func<TSample, SymbolicFloat> amount) where TSample : SymbolicInputs, new()
        {
            if (amount == null)
                throw new ArgumentNullException(nameof(amount));
            CheckOpen();
            if (_receivers == null)
                throw new InvalidOperationException("Only values made for receivers are added to through a " +
                                                    "projection or a region.");
            if (frame == null)
                throw new ArgumentNullException(nameof(frame));
            frame.CheckValid();
            var generation = frame.Generation ?? throw new InvalidOperationException(
                "Add values in a frame an analysis replays: one of the loop over Record.ReplayFramesAsync.");

            SymbolicFormula compiled;
            try
            {
                compiled = generation.Projection.Amounts.Compile(amount);
            }
            catch (ArgumentException e)
            {
                // Its errors worded for the Add calls.
                throw new ArgumentException(AmountError(e.Message), e);
            }

            generation.Projection.Add(frame, this, _receivers, projection, region, compiled);
        }

        /// <summary>A formula error of Symbolic Formulas, as an Add call's amount: "The amount formula is too long: 70
        /// operations, at most 64. Simplify it or split it into several Add calls."</summary>
        internal static string AmountError(string formulaError)
        {
            const string subject = "The formula";
            if (!formulaError.StartsWith(subject, StringComparison.Ordinal))
                return formulaError;

            var message = "The amount formula" + formulaError.Substring(subject.Length);
            return message.StartsWith("The amount formula is too long", StringComparison.Ordinal)
                ? message.Replace("Simplify it.", "Simplify it or split it into several Add calls.")
                : message;
        }

        // The values that are numbers in increasing order, read for this version.
        private float[] Numbers()
        {
            if (_numbersVersion != Version)
                SetNumbers(Version, Store.Read());
            return _numbers;
        }

        private void SetNumbers(int version, List<float> values)
        {
            values.RemoveAll(float.IsNaN);
            values.Sort();
            _numbers = values.ToArray();
            _sum = 0;
            foreach (var value in _numbers)
                _sum += value;
            _numbersVersion = version;
        }

        private void CheckOpen()
        {
            if (_complete)
                throw new InvalidOperationException("This result is complete: its values can no longer change.");
        }

        /// <summary>Per object, its table as CSV; over meshes, a point cloud per mesh (see <see cref="ResultExport"/>).
        /// </summary>
        internal override IEnumerable<(string Suffix, Action<string> Write)> ExportFiles(Func<Guid, string> nameOf) =>
            Store.ExportFiles(() => TableOf(nameOf));

        internal override IViewportViewInstance Show(AnalysisResult result, ViewportSlots slots, string savedState,
            string kind) => new HeatmapViewInstance(this, slots, savedState, kind, result);

        internal override void Release() => Dispose();

        public void Dispose() => Store.Dispose();
    }

    /// <summary>
    /// The values of a <see cref="SpatialValues"/>, of one kind: per object (see <see cref="ObjectValues"/>) or at
    /// samples of meshes (see <see cref="SampleValues"/>), behind the same operations.
    /// </summary>
    internal abstract class ValueStore : IDisposable
    {
        /// <summary>Changes whenever the draws of the values must be recorded again.</summary>
        internal abstract int DrawVersion { get; }

        /// <summary>Whether it holds no value, from <paramref name="numbers"/>, its values that are numbers in
        /// increasing order.</summary>
        internal abstract bool IsEmpty(IReadOnlyList<float> numbers);

        /// <summary>The value of a whole GameObject, by its record identifier; null for none.</summary>
        internal virtual float? ValueOf(Guid gameObject) => null;

        /// <summary>The values on the mesh of a renderer; null for none.</summary>
        /// <param name="create">Samples the mesh with this sampler when it has no values yet; null to only look them
        /// up.</param>
        internal virtual MeshHeatmapValues ValuesOf(PlayerContext replay, Renderer renderer,
            SurfaceSampler create = null) => null;

        /// <summary>Replaces each value by a formula of it.</summary>
        internal abstract void Apply(SymbolicFormula formula);

        /// <summary>Replaces each value by a formula of it and of <paramref name="other"/>'s at the same place.
        /// </summary>
        /// <exception cref="ArgumentException">The other values are of another kind or sampler.</exception>
        internal abstract void Apply(ValueStore other, SymbolicFormula formula);

        /// <summary>Every value, NaN included, the frame waiting for the GPU.</summary>
        internal abstract List<float> Read();

        /// <summary>Every value, NaN included, given to <paramref name="read"/> once read without waiting; null when
        /// the read failed.</summary>
        internal abstract void ReadAsync(Action<List<float>> read);

        /// <summary>The values as a table, the values in <paramref name="valueColumn"/>; null for none.</summary>
        internal abstract ValueTable TableOf(Func<Guid, string> nameOf, string valueColumn);

        /// <summary>The files of its export, see <see cref="DataSet.ExportFiles"/>.</summary>
        internal abstract IEnumerable<(string Suffix, Action<string> Write)> ExportFiles(Func<ValueTable> table);

        public abstract void Dispose();
    }
}
