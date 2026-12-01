using System;
using System.Collections.Generic;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// What the record tells about one of its GameObjects, over the whole record.
    /// </summary>
    public sealed class RecordObjectInfo
    {
        public Guid Guid { get; }

        /// <summary>Last recorded name.</summary>
        public string Name { get; internal set; } = "";

        /// <summary>Every name recorded for the object, renamed or not, in the order they were first given.</summary>
        public IReadOnlyList<string> Names => NameList;

        /// <summary>Names of the ancestors and of the object, from the last recorded parents.</summary>
        public string Path { get; internal set; } = "";

        /// <summary>Last recorded tag, or null when never recorded.</summary>
        public string Tag { get; internal set; }

        /// <summary>Recorded name of the scene of its root, or null when never recorded.</summary>
        public string SceneName { get; internal set; }

        /// <summary>Time of its first appearance in the record, in nanoseconds.</summary>
        public ulong FirstSeenTime { get; internal set; } = ulong.MaxValue;

        /// <summary>Time of its last destruction, or the record duration when it lives until the end.</summary>
        public ulong LastSeenTime { get; internal set; }

        /// <summary>Recorded components (e.g. a "Camera", an "XRBaseInteractor"), Transform excepted.</summary>
        public IReadOnlyList<RecordComponentInfo> Components => ComponentList;

        internal readonly List<RecordComponentInfo> ComponentList = new();
        internal readonly List<string> NameList = new();
        internal Guid ParentGuid;
        internal ulong LastDestroyTime;
        internal ulong LastCreateTime;

        // Lower case name, path and GUID, matched by the search.
        internal string SearchKey = "";

        internal RecordObjectInfo(Guid guid)
        {
            Guid = guid;
        }

        public bool HasComponent(string componentType)
        {
            return TryGetComponent(componentType, out _);
        }

        public bool TryGetComponent(string componentType, out RecordComponentInfo component)
        {
            foreach (var candidate in ComponentList)
            {
                if (candidate.Type != componentType) continue;

                component = candidate;
                return true;
            }

            component = null;
            return false;
        }
    }

    /// <summary>A recorded component, identified by its own GUID.</summary>
    public sealed class RecordComponentInfo
    {
        public Guid Guid { get; }
        public string Type { get; }
        public RecordObjectInfo GameObject { get; }

        internal RecordComponentInfo(Guid guid, string type, RecordObjectInfo gameObject)
        {
            Guid = guid;
            Type = type;
            GameObject = gameObject;
        }
    }
}
