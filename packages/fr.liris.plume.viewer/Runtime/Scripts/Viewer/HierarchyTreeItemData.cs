using System;
using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>
    /// A row of the hierarchy: a recorded scene, or a replayed GameObject whose name and state are read when the row
    /// is shown, so that renaming or (de)activating it only needs the visible rows to be refreshed.
    /// </summary>
    internal readonly struct HierarchyTreeItemData
    {
        public readonly Guid GameObjectGuid;
        public readonly GameObject GameObject;
        public readonly string SceneName;

        public bool IsScene => SceneName != null;

        private HierarchyTreeItemData(Guid gameObjectGuid, GameObject gameObject, string sceneName)
        {
            GameObjectGuid = gameObjectGuid;
            GameObject = gameObject;
            SceneName = sceneName;
        }

        public static HierarchyTreeItemData ForScene(string sceneName)
        {
            return new HierarchyTreeItemData(Guid.Empty, null, sceneName);
        }

        public static HierarchyTreeItemData ForGameObject(Guid gameObjectGuid, GameObject gameObject)
        {
            return new HierarchyTreeItemData(gameObjectGuid, gameObject, null);
        }
    }
}
