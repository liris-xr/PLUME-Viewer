using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// One value per object, the object as a whole (see <see cref="HeatmapSamplePoints.Objects"/>): a receiver gets the
    /// strongest weight among its points that a projection or a region reaches, the same rule for every projection and
    /// region. A set made with it also keeps the values itself, on the CPU, by object: adding to an object, e.g. one
    /// more interaction, and reading their highest, their sum and their order. It needs no mesh of its own, e.g. for
    /// an interactable whose renderers are its children.
    /// </summary>
    public sealed class ObjectSampler : SurfaceSampler
    {
        // The value of each object, by its record identifier; their values above 0 in increasing order once asked for.
        private readonly Dictionary<Guid, float> _values = new();
        private List<float> _sortedValues;

        /// <summary>The value of each object added to, by its record identifier.</summary>
        internal IReadOnlyDictionary<Guid, float> Values => _values;

        /// <summary>The highest value an object reached, 0 while there are none.</summary>
        internal float Max { get; private set; }

        /// <summary>The sum of the values.</summary>
        internal float Sum { get; private set; }

        /// <summary>The values above 0 in increasing order, e.g. for percentiles.</summary>
        internal IReadOnlyList<float> SortedValues =>
            _sortedValues ??= _values.Values.Where(value => value > 0).OrderBy(value => value).ToList();

        /// <summary>Adds to the value of a GameObject, by its record identifier: a NaN leaves it without a value,
        /// out of <see cref="Max"/> and <see cref="Sum"/>.</summary>
        internal void Add(Guid gameObject, double value)
        {
            var sum = _values[gameObject] = _values.GetValueOrDefault(gameObject) + (float)value;
            _sortedValues = null;
            if (float.IsNaN(sum))
                return;

            Max = Mathf.Max(Max, sum);
            Sum += (float)value;
        }

        /// <summary>The value of a GameObject, by its record identifier; 0 for one without.</summary>
        internal float ValueOf(Guid gameObject) => _values.GetValueOrDefault(gameObject);

        // Its values are per object, never at samples of a mesh.
        private protected override void Initialize(Mesh mesh, Vector3 worldScale) => throw NoSamples();

        internal override void Project(GraphicsBuffer values, RendererGeometry geometry) => throw NoSamples();

        internal override void SetValues(Material material, int subMesh, GraphicsBuffer values) => throw NoSamples();

        internal override Vector3[] ReadPositions() => throw NoSamples();

        private static InvalidOperationException NoSamples() =>
            new("An object sampler keeps one value per object, at no sample of its mesh.");
    }
}
