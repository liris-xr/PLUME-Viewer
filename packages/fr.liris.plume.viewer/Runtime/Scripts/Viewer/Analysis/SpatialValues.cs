using System;
using System.Collections.Generic;
using System.Linq;
using Liris.SymbolicFormulas;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer
{
    /// <summary>
    /// One quantity over space: a number per sample of its receivers, where its sampler keeps them (see
    /// <see cref="SurfaceSampler"/>), e.g. the seconds each point of the scene was pointed at. Values are plain numbers,
    /// in the unit of what is added, never normalised. Filled while generating: through a projection or a region in the
    /// frame replayed (see <see cref="Add(Frame, Projection, double)"/>), then transformed point by point (see
    /// <see cref="Apply(Func{SymbolicFloat, SymbolicFloat})"/>); a sample without a value, e.g. divided by 0 or given
    /// a NaN, has no value, not 0. A data set of a result (see <see cref="DataSet"/>): viewports draw it as a heatmap
    /// (see <see cref="HeatmapDrawing"/>); its card shows the values per object as a table, exported as CSV, and those
    /// over meshes are exported as point clouds (see <see cref="ResultExport"/>).
    /// </summary>
    /// <example>
    /// <code>
    /// var pointingDuration = new SpatialValues(receivers, new TriangleGridSampler { Density = 1000 });
    /// await foreach (var frame in parameters.Record.ReplayFramesAsync(parameters.Range))
    /// {
    ///     var controller = frame.Find(parameters.Controller);
    ///     if (controller == null)
    ///         continue;
    ///     var ray = Projection.Orthographic(controller.position, controller.forward, controller.up, height: 0.1f);
    ///     pointingDuration.Add(frame, ray, sample => frame.Duration * Falloff.Gaussian(Length(sample.ProjectedPosition)));
    /// }
    /// </code>
    /// </example>
    public class SpatialValues : DataSet, IHeatmapSource, IDisposable
    {
        private const string OperationsShaderPath = "Shaders/SpatialValues";
        private const int GroupSize = 256;
        private const int MaxGroups = 65535;

        private static readonly int ValuesProperty = Shader.PropertyToID("values");
        private static readonly int OthersProperty = Shader.PropertyToID("others");
        private static readonly int StartProperty = Shader.PropertyToID("start");
        private static readonly int CountProperty = Shader.PropertyToID("count");
        private static readonly int RangeProperty = Shader.PropertyToID("value_range");

        private static ComputeShader operations;

        private readonly string _totalName;

        // The receivers of a set made for them; null for one an analysis adds to itself.
        private readonly IReadOnlyList<RecordedObject<Renderer>> _receivers;

        // The values per object, null over meshes.
        private ObjectSampler _objects;

        // The values on the mesh of each object, by the record identifiers of both (see ValuesOf).
        private readonly Dictionary<int, MeshHeatmapValues> _meshValues = new();

        // The lowest and highest values over the meshes, as ordered bits (see FromOrderedBits), computed for a version.
        private GraphicsBuffer _rangeBuffer;
        private int _rangeComputedVersion = -1;

        // The range last read, and the one being read, of the version last asked for.
        private Vector2? _range;
        private int _rangeReadVersion = -1;
        private bool _rangeReadPending;

        // The values above 0 in increasing order, once read back; the values read so far meanwhile.
        private List<float> _sortedValues;
        private List<float> _valuesRead;
        private int _valuesReadsPending;

        private bool _complete;

        /// <summary>
        /// Values on <paramref name="receivers"/>, all 0, kept where <paramref name="sampler"/> places them. Receivers
        /// only decide where values are kept: everything replayed still blocks projections.
        /// </summary>
        /// <param name="sampler">Where the values are kept on each receiver, e.g.
        /// <c>new TriangleGridSampler { Density = 1000 }</c>; the sets made with the same instance share their samples,
        /// and only they combine.</param>
        /// <exception cref="AddonException">This GPU cannot add values at the sampler's points.</exception>
        public SpatialValues(IReadOnlyList<RecordedObject<Renderer>> receivers, SurfaceSampler sampler)
        {
            _receivers = receivers ?? throw new ArgumentNullException(nameof(receivers));
            Sampler = sampler ?? throw new ArgumentNullException(nameof(sampler));
            SamplePoints = sampler switch
            {
                ObjectSampler => HeatmapSamplePoints.Objects,
                VertexSampler => HeatmapSamplePoints.MeshVertices,
                _ => HeatmapSamplePoints.UniformOverSurfaces
            };
            if (sampler is ObjectSampler)
                _objects = new ObjectSampler();
            else if (SurfaceSampler.CheckSupport(SamplePoints) is { } unsupported)
                throw new AddonException(unsupported);
        }

        /// <summary>Values per object, without receivers: added to an object at a time (see
        /// <see cref="Add{T}(RecordedObject{T}, double)"/>), e.g. the time each object was within reach.</summary>
        public SpatialValues(ObjectSampler sampler) : this(Array.Empty<RecordedObject<Renderer>>(), sampler)
        {
        }

        /// <param name="valueName">What the values measure, e.g. "Interactions".</param>
        /// <param name="unit">Of the values, e.g. "interactions".</param>
        /// <param name="totalName">What the values per object add up to, a relative value being a share of it, e.g.
        /// "all interactions".</param>
        /// <param name="samplePoints">Where the values are: on each object as a whole, or at points of the meshes.
        /// </param>
        public SpatialValues(string valueName, string unit, string totalName,
            HeatmapSamplePoints samplePoints = HeatmapSamplePoints.Objects)
        {
            Name = valueName;
            Unit = unit;
            _totalName = totalName;
            SamplePoints = samplePoints;
            Sampler = samplePoints switch
            {
                HeatmapSamplePoints.Objects => _objects = new ObjectSampler(),
                HeatmapSamplePoints.MeshVertices => new VertexSampler(),
                _ => new TriangleGridSampler()
            };
        }

        /// <summary>What the values measure, e.g. "Gaze duration": its <see cref="DataSet.Name"/>.</summary>
        public string ValueName => Name;
        public HeatmapSamplePoints SamplePoints { get; }

        /// <summary>The template the values are kept with on each receiver.</summary>
        internal SurfaceSampler Sampler { get; }

        /// <summary>Whether the values are one per object (see <see cref="ObjectSampler"/>).</summary>
        internal bool PerObject => _objects != null;

        /// <summary>What a relative value is a share of, and its total in <see cref="Unit"/>: the sum of the values per
        /// object; over meshes, the duration analysed for seconds, else 0, none.</summary>
        public virtual (string Name, float Value) Total =>
            _objects != null ? (_totalName ?? $"all {ValueName?.ToLowerInvariant()}", ObjectValuesSum)
            : Unit == "s" ? ("the duration analysed", (float)TimeRange.Duration)
            : (_totalName, 0);

        /// <summary>The sum of the values per object.</summary>
        protected float ObjectValuesSum => _objects?.Sum ?? 0;

        /// <summary>Adds to the value of a recorded object, e.g. 1 for one more interaction.</summary>
        /// <exception cref="InvalidOperationException">The values are over meshes, not per object, or the result is
        /// complete.</exception>
        public void Add<T>(RecordedObject<T> recordedObject, double value) where T : UnityEngine.Object =>
            Add(recordedObject.Guid, value);

        // Adds to the value of a GameObject, by its record identifier.
        internal void Add(Guid gameObject, double value)
        {
            CheckOpen();
            if (_objects == null)
                throw new InvalidOperationException("These values are over meshes, not per object.");

            AddToObject(gameObject, (float)value);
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
            AddThrough(frame, projection, null, CompileAmount(amount));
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
            AddThrough(frame, null, region, CompileAmount(amount));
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

            if (_objects != null)
            {
                ReplaceObjects(_objects.Values.Keys, id => compiled.Evaluate(_objects.ValueOf(id)));
                return;
            }

            var (shader, kernel) = Kernel("apply");
            compiled.Bind(shader, kernel, "formula");
            foreach (var values in _meshValues.Values)
                Dispatch(shader, kernel, values.ValuesBuffer, null);
            NotifyValuesAdded();
        }

        /// <summary>
        /// Replaces each value by a formula of it and of <paramref name="other"/>'s value at the same sample, in one
        /// parallel pass; a receiver either lacks reads as 0.
        /// </summary>
        /// <exception cref="ArgumentException">The other set has another sampler, or the formula is too long or
        /// failed while being read.</exception>
        /// <exception cref="InvalidOperationException">This result is complete.</exception>
        public void Apply(SpatialValues other, Func<SymbolicFloat, SymbolicFloat, SymbolicFloat> formula)
        {
            CheckOpen();
            if (other == null)
                throw new ArgumentNullException(nameof(other));
            if (other.Sampler != Sampler)
                throw new ArgumentException("Only values of the same sampler combine: make both sets with the " +
                                            "same sampler instance.", nameof(other));
            using var compiled = SymbolicFormula.Compile(formula);

            if (_objects != null)
            {
                ReplaceObjects(_objects.Values.Keys.Union(other._objects.Values.Keys),
                    id => compiled.Evaluate(_objects.ValueOf(id), other._objects.ValueOf(id)));
                return;
            }

            // A receiver only the other has gets values, from 0.
            foreach (var (key, otherValues) in other._meshValues)
            {
                if (!_meshValues.ContainsKey(key))
                    _meshValues.Add(key, new MeshHeatmapValues(otherValues.Sampler.Retain())
                        { Name = otherValues.Name });
            }

            var (shader, kernel) = Kernel("apply_other");
            compiled.Bind(shader, kernel, "formula");
            foreach (var (key, values) in _meshValues)
            {
                if (other._meshValues.TryGetValue(key, out var otherValues))
                {
                    Dispatch(shader, kernel, values.ValuesBuffer, otherValues.ValuesBuffer);
                    continue;
                }

                using var zeros = values.Sampler.NewValues();
                Dispatch(shader, kernel, values.ValuesBuffer, zeros);
            }

            NotifyValuesAdded();
        }

        /// <summary>The highest value, among those that are numbers; 0 while there are none. Waits for the GPU.
        /// </summary>
        public float Max()
        {
            if (_objects != null)
                return _objects.Values.Values.Where(value => !float.IsNaN(value)).DefaultIfEmpty(0).Max();

            var range = new uint[2];
            ComputeRange().GetData(range);
            var max = FromOrderedBits(range[1]);
            return float.IsNaN(max) ? 0 : max;
        }

        /// <summary>Ends the generation of the values: any later change throws.</summary>
        internal override void Complete() => _complete = true;

        /// <summary>The value of a recorded object; 0 for one without.</summary>
        public float ValueOf<T>(RecordedObject<T> recordedObject) where T : UnityEngine.Object =>
            ValueOf(recordedObject.Guid);

        // The value of a GameObject, by its record identifier; 0 for one without.
        internal float ValueOf(Guid gameObject) => _objects?.ValueOf(gameObject) ?? 0;

        /// <summary>The values on each mesh, by the hash of the record identifiers of its object and itself.</summary>
        internal IReadOnlyDictionary<int, MeshHeatmapValues> MeshValues => _meshValues;

        /// <summary>
        /// The values on the mesh of a renderer of <paramref name="replay"/> (e.g. the generation's or the one a
        /// viewport shows), those of its object and mesh in the record, whichever replays them: null for a renderer
        /// without a mesh, or one the record does not identify.
        /// </summary>
        /// <param name="create">Samples the mesh with this sampler when it has no values yet, for a kernel to add to;
        /// null to only look them up.</param>
        /// <exception cref="InvalidOperationException">Sampling a mesh for values per object.</exception>
        /// <exception cref="MeshSamplingException">The mesh cannot be sampled.</exception>
        internal MeshHeatmapValues ValuesOf(PlayerContext replay, Renderer renderer, SurfaceSampler create = null)
        {
            if (create != null && _objects != null)
                throw new InvalidOperationException("These values are per object, not over meshes.");

            var mesh = RendererGeometry.MeshOf(renderer);
            if (mesh == null)
                return null;

            var gameObjectIdentifier = replay.GetRecordIdentifier(renderer.gameObject.GetInstanceID());
            var meshIdentifier = replay.GetRecordIdentifier(mesh.GetInstanceID());

            if (gameObjectIdentifier == Guid.Empty || meshIdentifier == Guid.Empty)
                return null;

            // Two GameObjects might have the same sharedMesh. We add the gameObjectIdentifier as a discriminator.
            var key = HashCode.Combine(gameObjectIdentifier, meshIdentifier);
            if (_meshValues.TryGetValue(key, out var values) || create == null)
                return values;

            values = new MeshHeatmapValues(create.SampleFor(key, mesh, renderer.transform.lossyScale));
            values.Name = renderer.gameObject.name + "_" + (uint)key;
            _meshValues.Add(key, values);
            return values;
        }

        /// <summary>
        /// Sets the values at the vertices of the mesh of a renderer of <paramref name="replay"/>, once per renderer:
        /// a renderer without a mesh, or one the record does not identify, gets none (see <see cref="ValuesOf"/>).
        /// </summary>
        /// <param name="values">One per vertex of the mesh.</param>
        /// <exception cref="ArgumentException">Not one value per vertex.</exception>
        /// <exception cref="InvalidOperationException">The values are per object.</exception>
        public void SetVertexValues(PlayerContext replay, Renderer renderer, float[] values)
        {
            if (ValuesOf(replay, renderer, new VertexSampler()) is not { } meshValues)
                return;

            if (values.Length != meshValues.Sampler.VertexCount)
                throw new ArgumentException($"'{renderer.name}' has {meshValues.Sampler.VertexCount} vertices, not " +
                                            $"{values.Length} values.", nameof(values));

            meshValues.ValuesBuffer.SetData(values);
            NotifyValuesAdded();
        }

        /// <summary>
        /// The highest value, e.g. for the result's card, 0 while there are none. Over meshes, that of
        /// <see cref="Range"/> once read for these values, else read at once (stalling the frame).
        /// </summary>
        public float MaxValue => _objects == null && !_rangeReadPending && _rangeReadVersion == Version &&
                                 _range is { } range
            ? range.y
            : Max();

        /// <summary>Per object, whether no object got a value; over meshes, where every sample starts at 0, whether
        /// every value is 0 (waits for the GPU). Negative values are values.</summary>
        public override bool IsEmpty
        {
            get
            {
                if (_objects != null)
                    return _objects.Values.Count == 0;

                var range = new uint[2];
                ComputeRange().GetData(range);
                return !(FromOrderedBits(range[0]) < 0) && !(FromOrderedBits(range[1]) > 0);
            }
        }

        /// <summary>
        /// The range of the values that are numbers. Per object, from 0, the value of the objects without. Over
        /// meshes, read a few frames late once asked for (a synchronous read stalls the frame): null until then. Read
        /// again once values were added, one read at a time, the last range read meanwhile.
        /// </summary>
        public Vector2? Range
        {
            get
            {
                if (_objects != null)
                    return new Vector2(0, Max());

                if (!_rangeReadPending && _rangeReadVersion != Version)
                {
                    _rangeReadVersion = Version;
                    _rangeReadPending = true;
                    AsyncGPUReadback.Request(ComputeRange(), OnRangeRead);
                }

                return _range;
            }
        }

        private void OnRangeRead(AsyncGPUReadbackRequest request)
        {
            _rangeReadPending = false;
            if (request.hasError)
                return;

            var range = request.GetData<uint>();
            // NaN, the cleared bits, while there are no values.
            var (min, max) = (FromOrderedBits(range[0]), FromOrderedBits(range[1]));
            _range = new Vector2(float.IsNaN(min) ? 0 : min, float.IsNaN(max) ? 0 : max);
        }

        /// <summary>
        /// The values above 0 in increasing order, e.g. for percentiles. Over meshes, read a few frames late (a
        /// synchronous read stalls the frame) once asked for: null until then, and while the result is generated, as
        /// reading every value would slow the generation down.
        /// </summary>
        public IReadOnlyList<float> SortedValues
        {
            get
            {
                if (_objects != null)
                    return _objects.SortedValues;

                if (_sortedValues != null || _valuesRead != null)
                    return _sortedValues;

                _valuesRead = new List<float>();
                _valuesReadsPending = _meshValues.Count;
                if (_valuesReadsPending == 0)
                    _sortedValues = _valuesRead;
                foreach (var values in _meshValues.Values)
                    AsyncGPUReadback.Request(values.ValuesBuffer, OnValuesRead);
                return _sortedValues;
            }
        }

        private void OnValuesRead(AsyncGPUReadbackRequest request)
        {
            if (!request.hasError)
            {
                foreach (var value in request.GetData<float>())
                {
                    if (value > 0)
                        _valuesRead.Add(value);
                }
            }

            if (--_valuesReadsPending > 0)
                return;

            _valuesRead.Sort();
            _sortedValues = _valuesRead;
        }

        /// <summary>The value of each object, highest first, by its name and its record identifier; none over meshes,
        /// exported as point clouds instead.</summary>
        internal override ValueTable TableOf(Func<Guid, string> nameOf) => _objects == null
            ? null
            : new ValueTable(new[] { "Object", "ID", $"{ValueName} ({Unit})" },
                _objects.Values.OrderByDescending(entry => entry.Value)
                    .Select(entry => (IReadOnlyList<object>)new object[]
                        { nameOf(entry.Key), entry.Key.ToString("N"), entry.Value })
                    .ToList());

        /// <summary>Adds to the value of a GameObject, by its record identifier.</summary>
        internal void AddToObject(Guid gameObject, float value)
        {
            _objects.Add(gameObject, value);
            NotifyValuesAdded();
        }

        /// <summary>
        /// The float whose bits <c>ordered_bits</c> made (SpatialValues.compute, VertexSampler.compute): the bits of a
        /// float as a uint that keeps the floats' order, so that atomic minimums and maximums of uints work on them;
        /// NaN for 0 and 0xFFFFFFFF, the cleared bits.
        /// </summary>
        internal static float FromOrderedBits(uint bits) =>
            BitConverter.Int32BitsToSingle(unchecked((int)((bits & 0x80000000) != 0 ? bits & 0x7FFFFFFF : ~bits)));

        // Adds through a projection or a region in a frame an analysis replays.
        private void AddThrough(Frame frame, Projection projection, Region region, SymbolicFormula amount)
        {
            using (amount)
            {
                CheckOpen();
                if (_receivers == null)
                    throw new InvalidOperationException("Only values made for receivers are added to through a " +
                                                        "projection or a region.");
                if (frame == null)
                    throw new ArgumentNullException(nameof(frame));
                frame.CheckValid();
                var generation = frame.Generation ?? throw new InvalidOperationException(
                    "Add values in a frame an analysis replays: one of the loop over Record.ReplayFramesAsync.");
                generation.Projection.Add(frame, this, _receivers, projection, region, amount);
            }
        }

        // Compiles an amount, its errors worded for the Add calls.
        private static SymbolicFormula CompileAmount<TSample>(Func<TSample, SymbolicFloat> amount)
            where TSample : SymbolicInputs, new()
        {
            if (amount == null)
                throw new ArgumentNullException(nameof(amount));

            try
            {
                return SymbolicFormula.Compile(amount);
            }
            catch (ArgumentException e)
            {
                throw new ArgumentException(AmountError(e.Message), e);
            }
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

        private void ReplaceObjects(IEnumerable<Guid> ids, Func<Guid, float> valueOf)
        {
            var replaced = new ObjectSampler();
            foreach (var id in ids.ToList())
                replaced.Add(id, valueOf(id));
            _objects = replaced;
            NotifyValuesAdded();
        }

        private void CheckOpen()
        {
            if (_complete)
                throw new InvalidOperationException("This result is complete: its values can no longer change.");
        }

        private static (ComputeShader Shader, int Kernel) Kernel(string name)
        {
            if (operations == null)
                operations = Resources.Load<ComputeShader>(OperationsShaderPath);
            return (operations, operations.FindKernel(name));
        }

        // Runs a kernel of SpatialValues.compute over each value of a receiver.
        private static void Dispatch(ComputeShader shader, int kernel, GraphicsBuffer values, GraphicsBuffer others)
        {
            shader.SetBuffer(kernel, ValuesProperty, values);
            if (others != null)
                shader.SetBuffer(kernel, OthersProperty, others);
            shader.SetInt(CountProperty, values.count);
            for (var start = 0; start < values.count; start += MaxGroups * GroupSize)
            {
                shader.SetInt(StartProperty, start);
                shader.Dispatch(kernel, Math.Min(MaxGroups, (values.count - start + GroupSize - 1) / GroupSize), 1, 1);
            }
        }

        // The range over the meshes, as ordered bits, computed once per version.
        private GraphicsBuffer ComputeRange()
        {
            _rangeBuffer ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, sizeof(uint));
            if (_rangeComputedVersion == Version)
                return _rangeBuffer;

            _rangeComputedVersion = Version;
            _rangeBuffer.SetData(new[] { uint.MaxValue, 0u });
            var (shader, kernel) = Kernel("range");
            shader.SetBuffer(kernel, RangeProperty, _rangeBuffer);
            foreach (var values in _meshValues.Values)
                Dispatch(shader, kernel, values.ValuesBuffer, null);
            return _rangeBuffer;
        }

        /// <summary>Per object, its table as CSV; over meshes, a point cloud per mesh (see <see cref="ResultExport"/>).
        /// </summary>
        internal override IEnumerable<(string Suffix, Action<string> Write)> ExportFiles(Func<Guid, string> nameOf)
        {
            if (_objects != null)
            {
                yield return (".csv", path => System.IO.File.WriteAllText(path, TableOf(nameOf).ToCsv()));
                yield break;
            }

            foreach (var (key, values) in _meshValues)
                yield return ($"_{Pickers.FileDialog.SafeName(values.Name, ((uint)key).ToString())}.ply",
                    path => ResultExport.WritePointCloud(values, path));
        }

        internal override IViewportViewInstance Show(AnalysisResult result, ViewportSlots slots, string savedState,
            string kind) => new HeatmapViewInstance(this, slots, savedState, kind, result);

        internal override void Release() => Dispose();

        public void Dispose()
        {
            foreach (var meshValues in _meshValues.Values)
                meshValues.Dispose();

            _rangeBuffer?.Release();
        }
    }
}
