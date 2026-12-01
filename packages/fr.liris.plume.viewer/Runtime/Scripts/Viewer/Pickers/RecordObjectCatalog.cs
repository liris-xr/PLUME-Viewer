using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Viewer.Player;
using UnityEngine;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Every GameObject of a record, built once in the background by scanning its samples, so that objects can be
    /// listed and searched whatever the replayed time.
    /// </summary>
    public sealed class RecordObjectCatalog
    {
        private static RecordObjectCatalog _current;

        private readonly Dictionary<Guid, RecordObjectInfo> _objects = new();
        private readonly Dictionary<Guid, RecordComponentInfo> _components = new();
        private Dictionary<Guid, RecordEntity> _entities = new();
        private Record _record;

        public bool IsBuilt { get; private set; }

        /// <summary>Raised on the main thread once built.</summary>
        public event Action Built;

        /// <summary>Objects ordered by path, so that children follow their parent.</summary>
        public IReadOnlyList<RecordObjectInfo> Objects { get; private set; } = Array.Empty<RecordObjectInfo>();

        /// <summary>Every GameObject followed by its components, in the order of <see cref="Objects"/>.</summary>
        public IReadOnlyList<RecordEntity> Entities { get; private set; } = Array.Empty<RecordEntity>();

        public IReadOnlyList<string> SceneNames { get; private set; } = Array.Empty<string>();

        public IReadOnlyList<string> ComponentTypes { get; private set; } = Array.Empty<string>();

        private RecordObjectCatalog()
        {
        }

        /// <summary>The catalog of <paramref name="record"/>, whose building starts on the first call.</summary>
        public static RecordObjectCatalog For(Record record)
        {
            if (_current != null && _current._record == record)
                return _current;

            _current = new RecordObjectCatalog { _record = record };
            _current.BuildAsync().Forget();
            return _current;
        }

        public bool TryGet(Guid guid, out RecordObjectInfo info)
        {
            return _objects.TryGetValue(guid, out info);
        }

        /// <summary>The GameObject or component of <paramref name="guid"/>.</summary>
        public bool TryGetEntity(Guid guid, out RecordEntity entity)
        {
            return _entities.TryGetValue(guid, out entity);
        }

        public bool TryGetComponent(Guid guid, out RecordComponentInfo component)
        {
            return _components.TryGetValue(guid, out component);
        }

        private async UniTaskVoid BuildAsync()
        {
            var record = _record;

            await UniTask.RunOnThreadPool(() => Scan(record));

            IsBuilt = true;
            Built?.Invoke();
        }

        private void Scan(Record record)
        {
            var componentFields = new Dictionary<MessageDescriptor, FieldDescriptor>();

            foreach (var frame in record.Frames)
            {
                foreach (var sample in frame.Data)
                    AddSample(sample.Timestamp, sample.Payload, componentFields);
            }

            foreach (var sample in record.OtherSamples)
                AddSample(sample.Timestamp, sample.Payload, componentFields);

            foreach (var info in _objects.Values)
            {
                info.LastSeenTime = info.LastDestroyTime > info.LastCreateTime ? info.LastDestroyTime : record.Duration;
                info.Path = BuildPath(info);
                info.SearchKey = $"{string.Join("\n", info.NameList)}\n{info.Path}\n{info.Guid:N}"
                    .ToLowerInvariant();
            }

            Objects = _objects.Values.OrderBy(info => info.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            Entities = Objects.SelectMany(info => info.Components.Select(component => new RecordEntity(component))
                .Prepend(new RecordEntity(info))).ToArray();
            _entities = Entities.ToDictionary(entity => entity.Guid);
            SceneNames = _objects.Values.Select(info => info.SceneName).Where(name => name != null).Distinct()
                .OrderBy(name => name).ToArray();
            ComponentTypes = _components.Values.Select(component => component.Type).Distinct()
                .OrderBy(type => type).ToArray();
        }

        private void AddSample(ulong time, IMessage payload,
            Dictionary<MessageDescriptor, FieldDescriptor> componentFields)
        {
            switch (payload)
            {
                case GameObjectCreate create:
                    GetOrAdd(create.Id.Guid, time).LastCreateTime = time;
                    return;
                case GameObjectDestroy destroy:
                    GetOrAdd(destroy.Id.Guid, time).LastDestroyTime = time;
                    return;
                case GameObjectUpdate update:
                {
                    var info = GetOrAdd(update.Id.Guid, time);

                    if (update.HasName)
                    {
                        info.Name = update.Name;

                        if (!info.NameList.Contains(update.Name))
                            info.NameList.Add(update.Name);
                    }

                    if (update.HasTag)
                        info.Tag = update.Tag;

                    if (update.Scene != null)
                        info.SceneName = update.Scene.Name;
                    return;
                }
                case TransformUpdate { ParentTransform: not null } update:
                    GetOrAdd(update.Component.GameObject.Guid, time).ParentGuid =
                        ParseGuid(update.ParentTransform.GameObject.Guid);
                    return;
            }

            // Every component type has a "<Type>Create" sample naming its component, e.g. XRBaseInteractorCreate.
            var descriptor = payload.Descriptor;

            if (!componentFields.TryGetValue(descriptor, out var componentField))
            {
                componentField = descriptor.Name.EndsWith("Create") ? descriptor.FindFieldByName("component") : null;

                if (componentField?.FieldType != FieldType.Message ||
                    componentField.MessageType != ComponentIdentifier.Descriptor)
                    componentField = null;

                componentFields[descriptor] = componentField;
            }

            if (componentField?.Accessor.GetValue(payload) is not ComponentIdentifier component ||
                component.GameObject == null)
                return;

            var componentType = descriptor.Name[..^"Create".Length];
            var componentGuid = ParseGuid(component.Guid);

            if (componentType == nameof(Transform) || _components.ContainsKey(componentGuid))
                return;

            var owner = GetOrAdd(component.GameObject.Guid, time);
            var componentInfo = new RecordComponentInfo(componentGuid, componentType, owner);
            _components[componentGuid] = componentInfo;
            owner.ComponentList.Add(componentInfo);
        }

        private RecordObjectInfo GetOrAdd(string guidString, ulong time)
        {
            var guid = ParseGuid(guidString);

            if (!_objects.TryGetValue(guid, out var info))
                _objects[guid] = info = new RecordObjectInfo(guid);

            if (time < info.FirstSeenTime)
                info.FirstSeenTime = time;

            return info;
        }

        private static Guid ParseGuid(string guid)
        {
            return string.IsNullOrEmpty(guid) ? Guid.Empty : RecordGuid.Parse(guid);
        }

        private string BuildPath(RecordObjectInfo info)
        {
            var names = new List<string> { info.Name };
            var visited = new HashSet<Guid> { info.Guid };

            // Guarded against cycles: the last recorded parents are from different times.
            for (var parentGuid = info.ParentGuid;
                 parentGuid != Guid.Empty && visited.Add(parentGuid) &&
                 _objects.TryGetValue(parentGuid, out var parent);
                 parentGuid = parent.ParentGuid)
            {
                names.Add(parent.Name);
            }

            names.Reverse();
            return string.Join("/", names);
        }
    }
}
