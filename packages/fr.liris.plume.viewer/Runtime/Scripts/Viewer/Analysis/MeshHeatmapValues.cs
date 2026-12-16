using System;
using System.Linq;
using JetBrains.Annotations;
using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// The values a mesh heatmap accumulates on the mesh of one receiver, one per sample of its sampler (see
    /// <see cref="SurfaceSampler"/>), which projects, shows and exports them.
    /// </summary>
    public sealed class MeshHeatmapValues : IDisposable
    {
        [CanBeNull] public string Name;

        /// <summary>Where the values are on the mesh.</summary>
        internal readonly SurfaceSampler Sampler;

        /// <summary>The value at each sample, a float.</summary>
        public readonly ComputeBuffer ValuesBuffer;

        /// <summary>Zero values at the samples of <paramref name="sampler"/>, which they then own.</summary>
        internal MeshHeatmapValues(SurfaceSampler sampler)
        {
            Sampler = sampler;
            ValuesBuffer = sampler.NewValues();
        }

        /// <summary>Reads the values back with their positions in the mesh's space, for exports.</summary>
        public (Vector3 Position, float Value)[] ReadPoints()
        {
            var values = new float[ValuesBuffer.count];
            ValuesBuffer.GetData(values);
            return Sampler.ReadPositions().Select((position, i) => (position, values[i])).ToArray();
        }

        // Results don't share samples yet: each values' sampler goes with them.
        public void Dispose()
        {
            ValuesBuffer.Dispose();
            Sampler.Dispose();
        }
    }
}
