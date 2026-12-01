using System;
using System.Collections.Generic;
using System.Linq;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Suggests the objects a picker field starts with, among those of the record. A suggestion the record does not
    /// have is dropped, so that a field left to a hint shows nothing rather than an unknown object.
    /// </summary>
    public delegate IEnumerable<RecordObjectInfo> ObjectHint(RecordObjectCatalog catalog);

    public static class ObjectHints
    {
        /// <summary>The objects of GUIDs separated by commas, e.g. a default known for a given application.</summary>
        public static ObjectHint Guids(string commaSeparatedGuids)
        {
            return catalog => GuidList.Parse(commaSeparatedGuids)
                .Select(guid => catalog.TryGet(guid, out var info) ? info : null)
                .Where(info => info != null);
        }

        /// <summary>The first object with one of these names, compared ignoring case.</summary>
        public static ObjectHint Named(params string[] names)
        {
            return catalog => catalog.Objects
                .Where(info => names.Contains(info.Name, StringComparer.OrdinalIgnoreCase))
                .Take(1);
        }

        /// <summary>The first object last recorded with this tag, e.g. "MainCamera".</summary>
        public static ObjectHint Tagged(string tag)
        {
            return catalog => catalog.Objects.Where(info => info.Tag == tag).Take(1);
        }

        /// <summary>The suggestion of the first hint suggesting anything.</summary>
        public static ObjectHint FirstOf(params ObjectHint[] hints)
        {
            return catalog => hints.Select(hint => hint(catalog).ToList()).FirstOrDefault(infos => infos.Count > 0) ??
                              Enumerable.Empty<RecordObjectInfo>();
        }
    }
}
