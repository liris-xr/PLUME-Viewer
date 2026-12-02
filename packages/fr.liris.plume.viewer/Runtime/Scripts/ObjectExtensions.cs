using System.Collections.Generic;
using UnityEngine;

namespace PLUME
{
    public static class ObjectExtensions
    {
        /// <summary>The object of an instance id, or null if there is none.</summary>
        // Through the public API, which the compiler checks on every Unity version, unlike the internal
        // Object.FindObjectFromInstanceID called by reflection before: Unity 6.3 changed its parameter to an EntityId,
        // which reflection only reported when replaying.
        public static Object FindObjectFromInstanceID(int instanceId)
        {
#if UNITY_6000_3_OR_NEWER
            return Resources.EntityIdToObject(instanceId);
#else
            return Resources.InstanceIDToObject(instanceId);
#endif
        }

        public static List<GameObject> GetObjectsInLayer(LayerMask layerMask, bool includeInactive = false)
        {
            var ret = new List<GameObject>();
            foreach (var t in Object.FindObjectsByType<Transform>(
                         includeInactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude,
                         FindObjectsSortMode.None))
            {
                var isIncludedInLayerMask = layerMask.value == (layerMask.value | (1 << t.gameObject.layer));

                if (isIncludedInLayerMask)
                {
                    ret.Add(t.gameObject);
                }
            }

            return ret;
        }
    }
}