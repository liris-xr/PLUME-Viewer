using System;
using System.Linq;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Restricts the objects a picker offers, with a description telling the user why others are not offered.
    /// Constraints compose with <see cref="And"/>.
    /// </summary>
    public sealed class ObjectConstraint
    {
        public string Description { get; }

        private readonly Predicate<RecordObjectInfo> _accepts;

        public ObjectConstraint(string description, Predicate<RecordObjectInfo> accepts)
        {
            Description = description;
            _accepts = accepts;
        }

        public bool Accepts(RecordObjectInfo info)
        {
            return _accepts(info);
        }

        public ObjectConstraint And(ObjectConstraint other)
        {
            return new ObjectConstraint($"{Description}, {other.Description}",
                info => Accepts(info) && other.Accepts(info));
        }

        /// <summary>Objects with at least one of the recorded component types, e.g. "XRBaseInteractor".</summary>
        public static ObjectConstraint WithAnyComponent(params string[] componentTypes)
        {
            return new ObjectConstraint($"with a {string.Join(" or ", componentTypes)} component",
                info => componentTypes.Any(info.HasComponent));
        }
    }
}
