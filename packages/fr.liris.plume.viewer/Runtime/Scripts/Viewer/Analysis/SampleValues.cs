using System;
using System.Collections.Generic;
using Liris.SymbolicFormulas;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer
{
    /// <summary>
    /// The values of a <see cref="SpatialValues"/> at the samples of its receivers' meshes, on the GPU: one buffer per
    /// mesh, made at the first value reaching it (see <see cref="ValuesOf"/>), every sample starting at 0.
    /// </summary>
    internal sealed class SampleValues : ValueStore
    {
        private const string OperationsShaderPath = "Shaders/SpatialValues";
        private const int GroupSize = 256;
        private const int MaxGroups = 65535;

        private static readonly int ValuesProperty = Shader.PropertyToID("values");
        private static readonly int OthersProperty = Shader.PropertyToID("others");
        private static readonly int StartProperty = Shader.PropertyToID("start");
        private static readonly int CountProperty = Shader.PropertyToID("count");

        private static ComputeShader operations;

        // The values on the mesh of each object, by the record identifiers of both (see ValuesOf).
        private readonly Dictionary<int, MeshHeatmapValues> _meshValues = new();

        internal SampleValues(SurfaceSampler sampler) => Sampler = sampler;

        /// <summary>The template the values are kept with on each receiver.</summary>
        internal SurfaceSampler Sampler { get; }

        /// <summary>The values on each mesh, by the hash of the record identifiers of its object and itself.</summary>
        internal IReadOnlyDictionary<int, MeshHeatmapValues> MeshValues => _meshValues;

        // A mesh gets its values once first set or added to: the draws read them from its buffer.
        internal override int DrawVersion => _meshValues.Count;

        /// <summary>Whether every value is 0, as every sample starts.</summary>
        internal override bool IsEmpty(IReadOnlyList<float> numbers) =>
            numbers.Count == 0 || (numbers[0] == 0 && numbers[numbers.Count - 1] == 0);

        /// <summary>
        /// The values on the mesh of a renderer of <paramref name="replay"/> (e.g. the generation's or the one a
        /// viewport shows), those of its object and mesh in the record, whichever replays them: null for a renderer
        /// without a mesh, or one the record does not identify.
        /// </summary>
        /// <param name="create">Samples the mesh with this sampler when it has no values yet, for a kernel to add to;
        /// null to only look them up.</param>
        /// <exception cref="MeshSamplingException">The mesh cannot be sampled.</exception>
        internal override MeshHeatmapValues ValuesOf(PlayerContext replay, Renderer renderer,
            SurfaceSampler create = null)
        {
            if (!TryKey(replay, renderer, out var key, out var mesh))
                return null;
            if (_meshValues.TryGetValue(key, out var values) || create == null)
                return values;

            values = new MeshHeatmapValues(create.SampleFor(key, mesh, renderer.transform.lossyScale));
            values.Name = renderer.gameObject.name + "_" + (uint)key;
            _meshValues.Add(key, values);
            return values;
        }

        /// <summary>
        /// Samples together the meshes of the renderers that have no values yet, as <see cref="ValuesOf"/> would one
        /// after the other: a sampler sampling on the GPU pays its passes once for all.
        /// </summary>
        /// <exception cref="MeshSamplingException">A mesh cannot be sampled: none is.</exception>
        internal void CreateAll(PlayerContext replay, IReadOnlyList<Renderer> renderers)
        {
            var created = new List<(int Key, Mesh Mesh, Vector3 WorldScale)>();
            var names = new List<string>();
            foreach (var renderer in renderers)
            {
                if (!TryKey(replay, renderer, out var key, out var mesh) || _meshValues.ContainsKey(key) ||
                    created.Exists(receiver => receiver.Key == key))
                    continue;
                created.Add((key, mesh, renderer.transform.lossyScale));
                names.Add(renderer.gameObject.name + "_" + (uint)key);
            }

            var samplers = Sampler.SampleAll(created);
            for (var i = 0; i < created.Count; i++)
                _meshValues.Add(created[i].Key, new MeshHeatmapValues(samplers[i]) { Name = names[i] });
        }

        // The key of a renderer's values: those of its object and mesh in the record; false for a renderer without a
        // mesh, or one the record does not identify.
        private static bool TryKey(PlayerContext replay, Renderer renderer, out int key, out Mesh mesh)
        {
            key = 0;
            mesh = RendererGeometry.MeshOf(renderer);
            if (mesh == null)
                return false;

            var gameObjectIdentifier = replay.GetRecordIdentifier(renderer.gameObject.GetInstanceID());
            var meshIdentifier = replay.GetRecordIdentifier(mesh.GetInstanceID());

            if (gameObjectIdentifier == Guid.Empty || meshIdentifier == Guid.Empty)
                return false;

            // Two GameObjects might have the same sharedMesh. We add the gameObjectIdentifier as a discriminator.
            key = HashCode.Combine(gameObjectIdentifier, meshIdentifier);
            return true;
        }

        internal override void Apply(SymbolicFormula formula)
        {
            var (shader, kernel) = Kernel("apply");
            formula.Bind(shader, kernel, "formula");
            foreach (var values in _meshValues.Values)
                Dispatch(shader, kernel, values.ValuesBuffer, null);
        }

        internal override void Apply(ValueStore other, SymbolicFormula formula)
        {
            if (other is not SampleValues samples || !samples.Sampler.SharesSamples(Sampler))
                throw new ArgumentException("Only values at the same samples combine: make both sets with the " +
                                            "same sampler instance, or Poisson disk samplers of the same spacing.",
                    nameof(other));

            // Shared samples are kept while a set uses them: a receiver of both has the same in each.
            foreach (var (key, otherValues) in samples._meshValues)
            {
                if (_meshValues.TryGetValue(key, out var values) && values.Sampler != otherValues.Sampler)
                    throw new ArgumentException($"'{values.Name}' has other samples in each set.", nameof(other));
            }

            // A receiver only the other has gets values, from 0.
            foreach (var (key, otherValues) in samples._meshValues)
            {
                if (!_meshValues.ContainsKey(key))
                    _meshValues.Add(key, new MeshHeatmapValues(otherValues.Sampler.Retain())
                        { Name = otherValues.Name });
            }

            var (shader, kernel) = Kernel("apply_other");
            formula.Bind(shader, kernel, "formula");
            foreach (var (key, values) in _meshValues)
            {
                if (samples._meshValues.TryGetValue(key, out var otherValues))
                {
                    Dispatch(shader, kernel, values.ValuesBuffer, otherValues.ValuesBuffer);
                    continue;
                }

                using var zeros = values.Sampler.NewValues();
                Dispatch(shader, kernel, values.ValuesBuffer, zeros);
            }
        }

        // One read of every buffer, the frame waiting for the GPU.
        internal override List<float> Read()
        {
            var read = new List<float>();
            foreach (var values in _meshValues.Values)
            {
                var buffer = new float[values.ValuesBuffer.count];
                values.ValuesBuffer.GetData(buffer);
                read.AddRange(buffer);
            }

            return read;
        }

        internal override void ReadAsync(Action<List<float>> read)
        {
            var values = new List<float>();
            var pending = _meshValues.Count;
            var failed = false;
            if (pending == 0)
            {
                read(values);
                return;
            }

            foreach (var meshValues in _meshValues.Values)
            {
                AsyncGPUReadback.Request(meshValues.ValuesBuffer, request =>
                {
                    failed |= request.hasError;
                    if (!request.hasError)
                        values.AddRange(request.GetData<float>());
                    if (--pending == 0)
                        read(failed ? null : values);
                });
            }
        }

        /// <summary>None: the values over meshes are exported as point clouds.</summary>
        internal override ValueTable TableOf(Func<Guid, string> nameOf, string valueColumn) => null;

        internal override IEnumerable<(string Suffix, Action<string> Write)> ExportFiles(Func<ValueTable> table)
        {
            foreach (var (key, values) in _meshValues)
                yield return ($"_{Pickers.FileDialog.SafeName(values.Name, ((uint)key).ToString())}.ply",
                    path => ResultExport.WritePointCloud(values, path));
        }

        /// <summary>Sets every value to 0, on the GPU: an array of zeros to upload would be as large as the values.
        /// </summary>
        internal static void Clear(GraphicsBuffer values)
        {
            var (shader, kernel) = Kernel("clear");
            Dispatch(shader, kernel, values, null);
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

        public override void Dispose()
        {
            foreach (var meshValues in _meshValues.Values)
                meshValues.Dispose();
        }
    }
}
