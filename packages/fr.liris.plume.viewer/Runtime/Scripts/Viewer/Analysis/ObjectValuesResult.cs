using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// A result of one value per object, e.g. how many times each was interacted with: viewports color each object by
    /// the value of the nearest one up from it as a heatmap, and its card shows the values as a table, exported as CSV.
    /// An analysis adds the values by the record identifiers of the GameObjects (see <see cref="Add"/>).
    /// </summary>
    public class ObjectValuesResult : AnalysisModuleResult, IHeatmapSource
    {
        private readonly Dictionary<Guid, float> _values = new();
        private readonly string _totalName;
        private float _sum;
        private List<float> _sortedValues;

        /// <param name="valueName">What the values measure, e.g. "Interactions".</param>
        /// <param name="unit">Of the values, e.g. "interactions".</param>
        /// <param name="totalName">What the values add up to, a relative value being a share of it, e.g. "all
        /// interactions".</param>
        public ObjectValuesResult(string valueName, string unit, string totalName)
        {
            ValueName = valueName;
            Unit = unit;
            _totalName = totalName;
        }

        public string ValueName { get; }
        public string Unit { get; }
        public (string Name, float Value) Total => (_totalName, _sum);

        /// <summary>The highest value, 0 while there are none.</summary>
        public float MaxValue { get; private set; }

        public override bool IsEmpty => !(MaxValue > 0);

        /// <summary>From 0, the value of the objects without.</summary>
        public Vector2? Range => new Vector2(0, MaxValue);

        public IReadOnlyList<float> SortedValues => _sortedValues ??=
            _values.Values.Where(value => value > 0).OrderBy(value => value).ToList();

        // The values of the objects are recorded with their draws.
        public int MaterialsVersion => Version;

        /// <summary>Adds to the value of a GameObject, by its record identifier, e.g. 1 for one more interaction.
        /// </summary>
        public void Add(Guid gameObject, float value)
        {
            var sum = _values[gameObject] = _values.GetValueOrDefault(gameObject) + value;
            MaxValue = Mathf.Max(MaxValue, sum);
            _sum += value;
            _sortedValues = null;
            NotifyValuesAdded();
        }

        public float ValueOf(Component drawn) => ValueOf(Player.Player.Instance.GetMainPlayerContext(), drawn);

        /// <summary>The value of the nearest object up from one <paramref name="replay"/> draws, itself included: an
        /// object with a value inside another shows its own.</summary>
        internal float ValueOf(PlayerContext replay, Component drawn)
        {
            for (var t = drawn.transform; t != null; t = t.parent)
            {
                var id = replay.GetRecordIdentifier(t.gameObject.GetInstanceID());
                if (id != Guid.Empty && _values.TryGetValue(id, out var value) && value > 0)
                    return value;
            }

            return 0;
        }

        // One value for the whole object.
        public Material MaterialOf(Component drawn, int subMesh) => null;

        /// <summary>The value of each object, highest first, by the name the hierarchy shows and its record
        /// identifier.</summary>
        public override ValueTable Table => new(new[] { "Object", "ID", $"{ValueName} ({Unit})" },
            _values.OrderByDescending(entry => entry.Value)
                .Select(entry => (IReadOnlyList<object>)new object[]
                    { NameOf(entry.Key), entry.Key.ToString("N"), entry.Value })
                .ToList());

        // The record's name of an object, or its identifier without a record.
        private static string NameOf(Guid gameObject) =>
            ReplayObjects.IsAvailable && ReplayObjects.Catalog.TryGetEntity(gameObject, out var entity)
                ? entity.GameObject.Name
                : gameObject.ToString("N");
    }
}
