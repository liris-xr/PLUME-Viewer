using System;

namespace PLUME.Viewer.Pickers
{
    /// <summary>A recorded GameObject or component, identified by its own GUID.</summary>
    public sealed class RecordEntity
    {
        public const string GameObjectType = "GameObject";

        public Guid Guid => Component?.Guid ?? GameObject.Guid;

        /// <summary>The GameObject, or the one of the component.</summary>
        public RecordObjectInfo GameObject { get; }

        /// <summary>The component, or null for a GameObject.</summary>
        public RecordComponentInfo Component { get; }

        /// <summary>"GameObject" or the component type, e.g. "Camera".</summary>
        public string Type => Component?.Type ?? GameObjectType;

        public RecordEntity(RecordObjectInfo gameObject)
        {
            GameObject = gameObject;
        }

        public RecordEntity(RecordComponentInfo component)
        {
            GameObject = component.GameObject;
            Component = component;
        }
    }
}
