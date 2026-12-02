using System;
using System.Linq;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Restricts the GameObjects and components a picker offers. Constraints compose with <see cref="And"/>.
    /// </summary>
    public sealed class ObjectConstraint
    {
        private readonly Predicate<RecordEntity> _accepts;

        public ObjectConstraint(Predicate<RecordEntity> accepts)
        {
            _accepts = accepts;
        }

        public bool Accepts(RecordEntity entity)
        {
            return _accepts(entity);
        }

        public bool Accepts(RecordObjectInfo gameObject)
        {
            return _accepts(new RecordEntity(gameObject));
        }

        public ObjectConstraint And(ObjectConstraint other)
        {
            return new ObjectConstraint(entity => Accepts(entity) && other.Accepts(entity));
        }

        /// <summary>
        /// Components of the recorded types (e.g. "XRBaseInteractor") and the GameObjects that have one.
        /// </summary>
        public static ObjectConstraint WithAnyComponent(params string[] componentTypes)
        {
            return new ObjectConstraint(entity => entity.Component != null
                ? componentTypes.Contains(entity.Component.Type)
                : componentTypes.Any(entity.GameObject.HasComponent));
        }
    }
}
