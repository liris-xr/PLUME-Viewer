using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Player
{
    /// <summary>
    /// Resolves the types that samples name by their full name (e.g. a renderer or a volume component type).
    /// </summary>
    public static class RecordTypes
    {
        private static readonly Dictionary<(Type, string), Type> Cache = new();

        /// <summary>
        /// The type deriving from <typeparamref name="TBase"/> named <paramref name="fullName"/>, or null when this
        /// viewer lacks it, which is warned once per type.
        /// </summary>
        public static Type Find<TBase>(string fullName)
        {
            if (Cache.TryGetValue((typeof(TBase), fullName), out var type))
                return type;

            type = CoreUtils.GetAllTypesDerivedFrom<TBase>().FirstOrDefault(t => t.FullName == fullName);
            Cache[(typeof(TBase), fullName)] = type;

            if (type == null)
                Debug.LogWarning($"The recorded {typeof(TBase).Name} type '{fullName}' is not in this viewer: " +
                                 "its samples are not replayed.");
            return type;
        }
    }
}
