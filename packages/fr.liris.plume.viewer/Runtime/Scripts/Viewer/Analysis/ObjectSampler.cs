using System;
using System.Collections.Generic;
using System.Linq;
using Liris.SymbolicFormulas;

namespace PLUME.Viewer
{
    /// <summary>
    /// One value per object, the object as a whole: added to an object at a time (see
    /// <see cref="SpatialValues.Add{T}(RecordedObject{T}, double)"/>), e.g. one more interaction; through a projection
    /// or a region, a receiver gets the strongest weight among its points reached, the same rule for every projection
    /// and region. It needs no mesh of its own, e.g. for an interactable whose renderers are its children.
    /// </summary>
    public sealed class ObjectSampler : Sampler
    {
        internal override ValueStore CreateStore() => new ObjectValues();
    }

    /// <summary>
    /// The values of a <see cref="SpatialValues"/> per object, on the CPU, by the record identifier of the object. The
    /// strongest weights a projection reads back late are added before any read (see <see cref="Defer"/>).
    /// </summary>
    internal sealed class ObjectValues : ValueStore
    {
        private Dictionary<Guid, float> _values = new();
        private int _changes;

        // Adds what a projection has yet to read back, before the values are read.
        private Action _pending;

        /// <summary>The value of each object added to, by its record identifier.</summary>
        internal IReadOnlyDictionary<Guid, float> Values
        {
            get
            {
                Resolve();
                return _values;
            }
        }

        internal override int DrawVersion => _changes;

        internal override bool IsEmpty(IReadOnlyList<float> numbers) => Values.Count == 0;

        /// <summary>Adds to the value of a GameObject, by its record identifier: a NaN leaves it without a value.
        /// </summary>
        internal void Add(Guid gameObject, float value)
        {
            _values[gameObject] = _values.GetValueOrDefault(gameObject) + value;
            _changes++;
        }

        /// <summary>Has <paramref name="resolve"/> add what it holds back before the values are next read, e.g. the
        /// strongest weights of a projection, read back in batches; null once it did.</summary>
        internal void Defer(Action resolve) => _pending = resolve;

        internal override float? ValueOf(Guid gameObject) =>
            Values.TryGetValue(gameObject, out var value) ? value : null;

        internal override void Apply(SymbolicFormula formula) =>
            Replace(Values.Keys, id => formula.Evaluate(_values[id]));

        internal override void Apply(ValueStore other, SymbolicFormula formula)
        {
            if (other is not ObjectValues objects)
                throw new ArgumentException("Only values per object combine with values per object.",
                    nameof(other));
            Replace(Values.Keys.Union(objects.Values.Keys),
                id => formula.Evaluate(_values.GetValueOrDefault(id), objects._values.GetValueOrDefault(id)));
        }

        internal override List<float> Read() => Values.Values.ToList();

        internal override void ReadAsync(Action<List<float>> read) => read(Read());

        internal override ValueTable TableOf(Func<Guid, string> nameOf, string valueColumn) =>
            new(new[] { "Object", "ID", valueColumn },
                Values.OrderByDescending(entry => entry.Value)
                    .Select(entry => (IReadOnlyList<object>)new object[]
                        { nameOf(entry.Key), entry.Key.ToString("N"), entry.Value })
                    .ToList());

        internal override IEnumerable<(string Suffix, Action<string> Write)> ExportFiles(Func<ValueTable> table)
        {
            yield return (".csv", path => System.IO.File.WriteAllText(path, table().ToCsv()));
        }

        private void Resolve()
        {
            var pending = _pending;
            _pending = null;
            pending?.Invoke();
        }

        private void Replace(IEnumerable<Guid> ids, Func<Guid, float> valueOf)
        {
            _values = ids.ToList().ToDictionary(id => id, valueOf);
            _changes++;
        }

        public override void Dispose()
        {
        }
    }
}
