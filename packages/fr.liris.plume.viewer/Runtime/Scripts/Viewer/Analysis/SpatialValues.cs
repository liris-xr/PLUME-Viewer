using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// A result of values at places, at its sample points (see <see cref="SamplePoints"/>): one value per object, the
    /// object as a whole, e.g. how many times each was interacted with (see <see cref="Add"/>), or values over the
    /// meshes of objects, e.g. how long each point of a receiver was looked at (see <see cref="ValuesOf"/>). Viewports
    /// draw them as a heatmap (see <see cref="HeatmapDrawing"/>); its card shows the values per object as a table,
    /// exported as CSV, and exports those over meshes as point clouds (see <see cref="MeshHeatmapExport"/>).
    /// </summary>
    public class SpatialValues : AnalysisModuleResult, IHeatmapSource, IDisposable
    {
        private static readonly int MinValueProperty = Shader.PropertyToID("samples_min_value");
        private static readonly int MaxValueProperty = Shader.PropertyToID("samples_max_value");

        private readonly string _totalName;

        // The value of each object, by its record identifier, and their highest; their values above 0 in increasing
        // order once asked for.
        private readonly Dictionary<Guid, float> _objectValues = new();
        private float _objectsMaxValue;
        private List<float> _sortedObjectValues;

        // The values on the mesh of each object, by the record identifiers of both (see ValuesOf).
        private readonly Dictionary<int, MeshHeatmapValues> _meshValues = new();

        // The lowest and highest values on the meshes, the bits of floats in uints for the kernels' atomics.
        private readonly ComputeBuffer _minValueBuffer;
        private readonly ComputeBuffer _maxValueBuffer;

        // The range last read, and the one being read, of the version last asked for.
        private Vector2? _range;
        private Vector2 _rangeRead;
        private int _rangeReadVersion = -1;
        private int _rangeReadsPending;

        // The highest value read at once, and the version it is of.
        private float _maxValue;
        private int _maxValueVersion = -1;

        // The values above 0 in increasing order, once read back; the values read so far meanwhile.
        private List<float> _sortedValues;
        private List<float> _valuesRead;
        private int _valuesReadsPending;

        /// <param name="valueName">What the values measure, e.g. "Interactions".</param>
        /// <param name="unit">Of the values, e.g. "interactions".</param>
        /// <param name="totalName">What the values per object add up to, a relative value being a share of it, e.g.
        /// "all interactions".</param>
        /// <param name="samplePoints">Where the values are: on each object as a whole, or at points of the meshes.
        /// </param>
        public SpatialValues(string valueName, string unit, string totalName,
            HeatmapSamplePoints samplePoints = HeatmapSamplePoints.Objects)
        {
            ValueName = valueName;
            Unit = unit;
            _totalName = totalName;
            SamplePoints = samplePoints;
            if (samplePoints == HeatmapSamplePoints.Objects)
                return;

            _minValueBuffer = new ComputeBuffer(1, Marshal.SizeOf(typeof(uint)));
            _maxValueBuffer = new ComputeBuffer(1, Marshal.SizeOf(typeof(uint)));
            _minValueBuffer.SetData(new[] { uint.MaxValue });
            _maxValueBuffer.SetData(new[] { uint.MinValue });
        }

        public string ValueName { get; }
        public string Unit { get; }
        public HeatmapSamplePoints SamplePoints { get; }

        private bool PerObject => SamplePoints == HeatmapSamplePoints.Objects;

        /// <summary>What a relative value is a share of, and its total in <see cref="Unit"/>: the sum of the values per
        /// object; 0, none, over meshes, unless a result tells it, e.g. the duration analysed.</summary>
        public virtual (string Name, float Value) Total => (_totalName, ObjectValuesSum);

        /// <summary>The sum of the values per object.</summary>
        protected float ObjectValuesSum { get; private set; }

        /// <summary>Adds to the value of a GameObject, by its record identifier, e.g. 1 for one more interaction.
        /// </summary>
        /// <exception cref="InvalidOperationException">The values are over meshes, not per object.</exception>
        public void Add(Guid gameObject, float value)
        {
            if (!PerObject)
                throw new InvalidOperationException("These values are over meshes, not per object.");

            var sum = _objectValues[gameObject] = _objectValues.GetValueOrDefault(gameObject) + value;
            _objectsMaxValue = Mathf.Max(_objectsMaxValue, sum);
            ObjectValuesSum += value;
            _sortedObjectValues = null;
            NotifyValuesAdded();
        }

        /// <summary>The value of a GameObject, by its record identifier; 0 for one without.</summary>
        public float ValueOf(Guid gameObject) => _objectValues.GetValueOrDefault(gameObject);

        /// <summary>The values on each mesh, by the hash of the record identifiers of its object and itself.</summary>
        internal IReadOnlyDictionary<int, MeshHeatmapValues> MeshValues => _meshValues;

        /// <summary>
        /// The values on the mesh of a renderer of <paramref name="replay"/> (e.g. the generation's or the one a
        /// viewport shows), those of its object and mesh in the record, whichever replays them: null for a renderer
        /// without a mesh, or one the record does not identify.
        /// </summary>
        /// <param name="create">Samples the mesh when it has no values yet, e.g. at its vertices with
        /// <see cref="VertexSampler.Of"/>, for a kernel to add to; null to only look them up.</param>
        /// <exception cref="InvalidOperationException">Sampling a mesh for values per object.</exception>
        public MeshHeatmapValues ValuesOf(PlayerContext replay, Renderer renderer,
            Func<Mesh, SurfaceSampler> create = null)
        {
            if (create != null && PerObject)
                throw new InvalidOperationException("These values are per object, not over meshes.");

            var mesh = renderer switch
            {
                SkinnedMeshRenderer smr => smr.sharedMesh,
                _ => renderer.TryGetComponent<MeshFilter>(out var meshFilter) ? meshFilter.sharedMesh : null
            };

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

            values = new MeshHeatmapValues(create(mesh));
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
            if (ValuesOf(replay, renderer, VertexSampler.Of) is not { } meshValues)
                return;

            if (values.Length != meshValues.Sampler.VertexCount)
                throw new ArgumentException($"'{renderer.name}' has {meshValues.Sampler.VertexCount} vertices, not " +
                                            $"{values.Length} values.", nameof(values));

            meshValues.ValuesBuffer.SetData(values);
            // As the kernels' atomics keep it. Mathf.Min gives the values' minimum over the cleared minimum, a NaN.
            _minValueBuffer.SetData(new[] { Mathf.Min(Read(_minValueBuffer), values.Min()) });
            _maxValueBuffer.SetData(new[] { Mathf.Max(Read(_maxValueBuffer), values.Max()) });
            NotifyValuesAdded();
        }

        /// <summary>
        /// Binds the range of the values over meshes to a kernel adding to them, which keeps it with InterlockedMin and
        /// InterlockedMax of their bits into <c>samples_min_value</c> and <c>samples_max_value</c> (see
        /// <c>TriangleGridSampler.compute</c>); a kernel tracking no minimum leaves it at 0.
        /// </summary>
        public void BindRange(ComputeShader shader, int kernel)
        {
            shader.SetBuffer(kernel, MinValueProperty, _minValueBuffer);
            shader.SetBuffer(kernel, MaxValueProperty, _maxValueBuffer);
        }

        /// <summary>
        /// The highest value, e.g. for the result's card, 0 while there are none. Over meshes, that of
        /// <see cref="Range"/> once read for these values, else read at once (stalling the frame), once for each
        /// <see cref="AnalysisModuleResult.Version"/>.
        /// </summary>
        public float MaxValue
        {
            get
            {
                if (PerObject)
                    return _objectsMaxValue;

                if (_rangeReadsPending == 0 && _rangeReadVersion == Version && _range is { } range)
                    return range.y;

                if (_maxValueVersion != Version)
                    (_maxValue, _maxValueVersion) = (Read(_maxValueBuffer), Version);
                return _maxValue;
            }
        }

        public override bool IsEmpty => !(MaxValue > 0);

        private static float Read(ComputeBuffer value)
        {
            var read = new float[1];
            value.GetData(read);
            return read[0];
        }

        /// <summary>
        /// The range of the values. Per object, from 0, the value of the objects without. Over meshes, read a few
        /// frames late once asked for (a synchronous read stalls the frame): null until then. Read again once values
        /// were added, one read at a time, the last range read meanwhile.
        /// </summary>
        public Vector2? Range
        {
            get
            {
                if (PerObject)
                    return new Vector2(0, _objectsMaxValue);

                if (_rangeReadsPending == 0 && _rangeReadVersion != Version)
                {
                    _rangeReadVersion = Version;
                    _rangeReadsPending = 2;
                    AsyncGPUReadback.Request(_minValueBuffer, request => OnRangeRead(request, 0));
                    AsyncGPUReadback.Request(_maxValueBuffer, request => OnRangeRead(request, 1));
                }

                return _range;
            }
        }

        private void OnRangeRead(AsyncGPUReadbackRequest request, int end)
        {
            if (!request.hasError)
            {
                var value = request.GetData<float>()[0];
                // NaN, from the cleared bits, until a kernel tracking the minimum adds a value.
                _rangeRead[end] = float.IsNaN(value) ? 0 : value;
            }

            if (--_rangeReadsPending == 0)
                _range = _rangeRead;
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
                if (PerObject)
                    return _sortedObjectValues ??=
                        _objectValues.Values.Where(value => value > 0).OrderBy(value => value).ToList();

                if (Progress != null || _sortedValues != null || _valuesRead != null)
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
        public override ValueTable TableOf(Func<Guid, string> nameOf) => !PerObject
            ? null
            : new ValueTable(new[] { "Object", "ID", $"{ValueName} ({Unit})" },
                _objectValues.OrderByDescending(entry => entry.Value)
                    .Select(entry => (IReadOnlyList<object>)new object[]
                        { nameOf(entry.Key), entry.Key.ToString("N"), entry.Value })
                    .ToList());

        public void Dispose()
        {
            foreach (var meshValues in _meshValues.Values)
                meshValues.Dispose();

            _minValueBuffer?.Release();
            _maxValueBuffer?.Release();
        }
    }
}
