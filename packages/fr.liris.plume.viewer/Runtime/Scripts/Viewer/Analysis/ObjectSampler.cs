using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// One value per object, the object as a whole (see <see cref="HeatmapSamplePoints.Objects"/>), and every operation
    /// on them: adding to an object, e.g. one more interaction, and reading their highest, their sum and their order.
    /// Unlike the samplers of a receiver's mesh (see <see cref="SurfaceSampler"/>), it needs no mesh, e.g. for an
    /// interactable whose renderers are its children, and keeps the values itself, on the CPU.
    /// </summary>
    internal sealed class ObjectSampler
    {
        // The value of each object, by its record identifier; their values above 0 in increasing order once asked for.
        private readonly Dictionary<Guid, float> _values = new();
        private List<float> _sortedValues;

        /// <summary>The value of each object added to, by its record identifier.</summary>
        public IReadOnlyDictionary<Guid, float> Values => _values;

        /// <summary>The highest value an object reached, 0 while there are none.</summary>
        public float Max { get; private set; }

        /// <summary>The sum of the values.</summary>
        public float Sum { get; private set; }

        /// <summary>The values above 0 in increasing order, e.g. for percentiles.</summary>
        public IReadOnlyList<float> SortedValues =>
            _sortedValues ??= _values.Values.Where(value => value > 0).OrderBy(value => value).ToList();

        /// <summary>Adds to the value of a GameObject, by its record identifier.</summary>
        public void Add(Guid gameObject, double value)
        {
            var sum = _values[gameObject] = _values.GetValueOrDefault(gameObject) + (float)value;
            Max = Mathf.Max(Max, sum);
            Sum += (float)value;
            _sortedValues = null;
        }

        /// <summary>The value of a GameObject, by its record identifier; 0 for one without.</summary>
        public float ValueOf(Guid gameObject) => _values.GetValueOrDefault(gameObject);
    }
}
