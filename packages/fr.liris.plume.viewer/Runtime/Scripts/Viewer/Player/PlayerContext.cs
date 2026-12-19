using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using Google.Protobuf;
using Google.Protobuf.Collections;
using Google.Protobuf.Reflection;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;
using PLUME.Viewer.Player.Module.Unity;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.SceneManagement;
using LoadSceneMode = UnityEngine.SceneManagement.LoadSceneMode;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Player
{
    public class PlayerContext
    {
        public Action<IHierarchyUpdateEvent> updatedHierarchy;

        private static readonly List<PlayerContext> Contexts = new();

        // (Module, sample type) pairs whose failure was logged: a failure repeats for every sample of that type.
        private readonly HashSet<(Type, Type)> _reportedPlaybackFailures = new();

        // Sibling indices of the frame being played, applied once it is.
        private readonly List<(Transform Transform, int Index)> _pendingSiblingIndices = new();

        // The samples about each asset in the frames the asset data references of the frame being played point to:
        // each frame is read and scanned once, however many references point to it.
        private readonly Dictionary<ulong, Dictionary<uint, List<RawSample>>> _assetDataByTime = new();

        private readonly RecordAssetBundle _recordAssetBundle;
        private bool _active;

        /// <summary>The record replayed.</summary>
        public Record Record { get; }

        /// <summary>The objects the replayed samples refer to by id.</summary>
        public RecordIds Ids { get; }

        /// <summary>Whether it is the main replay's context, the one heard, fixed at creation.</summary>
        public bool IsMain { get; }

        // Saved while another context is active.
        private GlobalRenderState _inactiveGlobalRenderState;

        // While another context is active: the root objects deactivated for it, with whether each was active.
        private readonly Dictionary<GameObject, bool> _deactivatedRoots = new();

        /**
         * Correspondence between record and replay object instance ids
         */
        private readonly Dictionary<Guid, int> _idMap = new();

        /**
         * Correspondence between replay instance ids and record identifiers
         */
        private readonly Dictionary<int, Guid> _invertIdMap = new();

        private readonly Dictionary<int, GameObject> _gameObjectsByInstanceId = new();
        private readonly Dictionary<int, string> _gameObjectsTagByInstanceId = new();
        private readonly Dictionary<int, Transform> _transformsByInstanceId = new();
        private readonly Dictionary<int, Component> _componentByInstanceId = new();

        /// <summary>Changes whenever a component is added to or removed from the replay, see
        /// <see cref="GetAllComponents"/>.</summary>
        public int ComponentsVersion { get; private set; }

        /// <summary>Changes whenever a sample is played: anything in the replay may have changed since.</summary>
        public int SamplesVersion { get; private set; }

        /// <summary>Changes whenever <see cref="updatedHierarchy"/> is raised, e.g. a GameObject created, destroyed or
        /// moved to another parent.</summary>
        public int HierarchyVersion { get; private set; }

        // Instance ids that FindObjectFromInstanceID could not resolve, so the lookup is attempted only once.
        private readonly HashSet<int> _unresolvableComponentInstanceIds = new();

        private readonly Dictionary<int, Scene> _scenesByRuntimeId = new();

        // Whether a frame was played since the context was reset: a snapshot is only played as the first one.
        private bool _framePlayed;

        // While the keyframe a replay starts from over the replayed objects is played: the objects and scenes it holds,
        // and keeps.
        private bool _replayingFromKeyframe;
        private HashSet<Guid> _keyframeObjects;
        private HashSet<int> _keyframeScenes;

        // Identifiers the replay scenes were recorded with: their Unity names are made unique.
        private readonly Dictionary<Scene, SceneIdentifier> _sceneIdentifiers = new();

        // GUID of the scene that was active in the recorded application (ChangeActiveScene samples). Unity's own
        // active scene is not meaningful here: the player switches it to create objects in their scene.
        private int _recordedActiveSceneRuntimeId;

        // The render settings played so far, merged. Unity keeps them per scene and renders with the active scene's,
        // which the player switches (e.g. to create objects in their scene), as Unity does when it unloads the active
        // scene: they are applied again to the scene active since, see ApplyRenderSettingsToActiveScene.
        private readonly RenderSettingsUpdate _recordedRenderSettings = new();
        private Scene _renderSettingsScene;

        // Assets created by the player for the record's runtime assets (e.g. material instances), not in the bundle.
        private readonly Dictionary<Guid, Object> _runtimeAssets = new();

        // What the record says of each component at the replayed time: its update samples merged in play order, by
        // type. The replayed components cannot tell it: the player modules apply some fields only, and the viewer
        // changes others (e.g. the replayed cameras are disabled).
        private readonly Dictionary<Guid, Dictionary<MessageDescriptor, IMessage>> _recordedUpdates = new();

        // The "component" field of each update sample type, null for the samples that are not component updates.
        private readonly Dictionary<MessageDescriptor, FieldDescriptor> _updatedComponentFields = new();

        /// <summary>
        /// Time steps of the recorded application frames played by the current frame, for simulations to step exactly
        /// like the recorded application (empty for records without them).
        /// </summary>
        public IReadOnlyList<float> FrameDeltaTimes { get; private set; } = Array.Empty<float>();

        public IReadOnlyList<float> FrameUnscaledDeltaTimes { get; private set; } = Array.Empty<float>();

        private PlayerContext(Record record, RecordAssetBundle recordAssetBundle, bool isMain)
        {
            Ids = record.Ids;
            Record = record;
            IsMain = isMain;
            _recordAssetBundle = recordAssetBundle;
        }

        internal static PlayerContext CreatePlayerContext(Record record, RecordAssetBundle assets, bool isMain)
        {
            var ctx = new PlayerContext(record, assets, isMain);
            Contexts.Add(ctx);
            return ctx;
        }

        /// <summary>
        /// Forgets the context's objects, unloading its scenes. A context active in place of the main one hands the
        /// scene back to it.
        /// </summary>
        internal static void Destroy(PlayerContext ctx)
        {
            if (!Contexts.Contains(ctx))
                return;

            // Not unloaded with the scenes: e.g. created before the record told their scene, or without one.
            var rootsOutsideScenes = ctx.GetRootGameObjectsOutsideScenes();

            ctx._gameObjectsByInstanceId.Clear();
            ctx._gameObjectsTagByInstanceId.Clear();
            ctx._transformsByInstanceId.Clear();
            ctx._componentByInstanceId.Clear();
            ctx.ComponentsVersion++;
            ctx._unresolvableComponentInstanceIds.Clear();
            ctx._deactivatedRoots.Clear();

            foreach (var scene in ctx._scenesByRuntimeId.Values)
                UnloadScene(scene);

            foreach (var root in rootsOutsideScenes)
                Object.DestroyImmediate(root);

            Contexts.Remove(ctx);

            if (ctx._active && !ctx.IsMain && Contexts.Find(other => other.IsMain) is { } main)
                Activate(main);

            ActivateViewerScene();
        }

        private static void ActivateViewerScene()
        {
            var scene = SceneManager.GetSceneAt(0);
            if (scene.IsValid() && scene.isLoaded)
                SceneManager.SetActiveScene(scene);
        }

        // Unloading completes over the next frames, while the replay goes on (e.g. rebuilt in new scenes after a jump
        // back in time): the objects are deactivated now so that they are never rendered, or found, meanwhile.
        private static void UnloadScene(Scene scene)
        {
            if (!scene.isLoaded)
                return;

            foreach (var root in scene.GetRootGameObjects())
                root.SetActive(false);

            SceneManager.UnloadSceneAsync(scene);
        }

        // The context that plays takes Unity's scene: the one active is deactivated, its render state saved.
        private static void Activate(PlayerContext playerContext)
        {
            foreach (var ctx in Contexts)
            {
                if (ctx == playerContext || !ctx._active)
                    continue;

                ctx._inactiveGlobalRenderState = new GlobalRenderState();
                ctx.DisableRootGameObjects();
                ctx._active = false;
            }

            playerContext.RestoreRootGameObjectsActive();
            playerContext._inactiveGlobalRenderState?.Restore();
            playerContext._inactiveGlobalRenderState = null;
            playerContext._active = true;
        }

        public static PlayerContext GetActiveContext()
        {
            foreach (var ctx in Contexts)
            {
                if (ctx.IsActive())
                    return ctx;
            }

            return null;
        }

        public GameObject FindGameObjectByInstanceId(int instanceId)
        {
            return _gameObjectsByInstanceId.GetValueOrDefault(instanceId);
        }

        public Transform FindTransformByInstanceId(int instanceId)
        {
            return _transformsByInstanceId.GetValueOrDefault(instanceId);
        }

        /// <summary>The Transform of the instance id, or the one of its GameObject.</summary>
        public Transform FindTransformOf(int instanceId)
        {
            return FindTransformByInstanceId(instanceId) ?? FindGameObjectByInstanceId(instanceId)?.transform;
        }

        /// <summary>
        /// Replays from a keyframe over the objects replayed so far, rather than destroying them to create them again:
        /// the next frame played, the keyframe, updates those it holds, and the others are destroyed. The player
        /// modules are reset beforehand, see <see cref="Replay.TrySeek"/>.
        /// </summary>
        internal void ReplayFromKeyframe()
        {
            // The player modules destroyed them: the keyframe creates them again, as other objects.
            foreach (var guid in _runtimeAssets.Keys)
                RemoveIdentifierCorrespondence(guid);
            _runtimeAssets.Clear();
            _pendingSiblingIndices.Clear();
            // The keyframe records again the whole state of the objects it holds.
            _recordedUpdates.Clear();
            _framePlayed = false;
            _replayingFromKeyframe = true;
        }

        // Destroys the objects and scenes the keyframe just played does not hold.
        private void DestroyObjectsNotInKeyframe()
        {
            // Objects only: the assets loaded stay, a keyframe holding only the objects using them.
            var objects = _idMap.Where(entry => !_keyframeObjects.Contains(entry.Key) &&
                                                (_gameObjectsByInstanceId.ContainsKey(entry.Value) ||
                                                 _transformsByInstanceId.ContainsKey(entry.Value) ||
                                                 _componentByInstanceId.ContainsKey(entry.Value))).ToList();
            // The GameObjects first, whole: their components go with them.
            foreach (var (_, instanceId) in objects)
            {
                if (_gameObjectsByInstanceId.TryGetValue(instanceId, out var go) && go != null)
                {
                    ForgetGameObjectHierarchy(go);
                    Object.DestroyImmediate(go);
                }
            }

            foreach (var (guid, instanceId) in objects)
            {
                if (_componentByInstanceId.TryGetValue(instanceId, out var component))
                {
                    _componentByInstanceId.Remove(instanceId);
                    ComponentsVersion++;
                    DestroyComponent(component);
                }

                RemoveIdentifierCorrespondence(guid);
            }

            foreach (var (runtimeId, scene) in _scenesByRuntimeId.ToList())
            {
                if (_keyframeScenes.Contains(runtimeId))
                    continue;

                UnloadScene(scene);
                _scenesByRuntimeId.Remove(runtimeId);
                _sceneIdentifiers.Remove(scene);
            }

            UpdateHierarchy(new HierarchyForceRebuild());
        }

        private void PlayFrame(PlayerModule[] playerModules, FrameSample frame)
        {
            if (!IsActive())
            {
                Activate(this);
            }

            if (frame.IsSnapshot && _framePlayed)
                return;

            FrameDeltaTimes = Array.Empty<float>();
            FrameUnscaledDeltaTimes = Array.Empty<float>();

            if (_replayingFromKeyframe)
            {
                _keyframeObjects = new HashSet<Guid>();
                _keyframeScenes = new HashSet<int>();
            }

            // In file order: the recorder writes the destroys, then the creates, the updates and the events.
            foreach (var sample in frame.Data)
            {
                if (sample.Payload is TimeUpdate timeUpdate)
                {
                    FrameDeltaTimes = timeUpdate.DeltaTimes;
                    FrameUnscaledDeltaTimes = timeUpdate.UnscaledDeltaTimes;
                }

                if (sample.Payload is AssetDataReference reference)
                    PlayAssetData(playerModules, reference);
                else
                    PlaySample(playerModules, sample);
            }

            _assetDataByTime.Clear();

            // Only moved transforms record their index, a position among the final siblings, some of which can be
            // created or parented after it in the frame (e.g. every object of a keyframe). Once the frame is played,
            // the moved ones go after their siblings, which keep their order, then to their index in increasing order.
            _pendingSiblingIndices.RemoveAll(pending => pending.Transform == null);
            foreach (var (t, _) in _pendingSiblingIndices)
                t.SetAsLastSibling();

            _pendingSiblingIndices.Sort((a, b) => a.Index.CompareTo(b.Index));
            foreach (var (t, index) in _pendingSiblingIndices)
                t.SetSiblingIndex(index);

            _pendingSiblingIndices.Clear();

            if (_replayingFromKeyframe)
            {
                DestroyObjectsNotInKeyframe();
                _keyframeObjects = null;
                _keyframeScenes = null;
                _replayingFromKeyframe = false;
            }

            _framePlayed = true;

            foreach (var playerModule in playerModules)
            {
                try
                {
                    playerModule.OnFramePlayed(this);
                }
                catch (Exception e)
                {
                    if (_reportedPlaybackFailures.Add((playerModule.GetType(), typeof(FrameSample))))
                        Debug.LogWarning($"{playerModule.GetType().Name} failed to finish a frame: {e}");
                }
            }
        }

        /// <summary>
        /// Plays frames and the samples recorded outside frames merged by timestamp, the latter first on a tie.
        /// </summary>
        internal void Play(PlayerModule[] playerModules, IReadOnlyList<FrameSample> frames,
            IReadOnlyList<RawSample> samples)
        {
            if (!IsActive())
            {
                Activate(this);
            }

            var frameIdx = 0;
            var sampleIdx = 0;

            while (frameIdx < frames.Count || sampleIdx < samples.Count)
            {
                if (sampleIdx < samples.Count &&
                    (frameIdx == frames.Count || samples[sampleIdx].Timestamp <= frames[frameIdx].Timestamp))
                    PlaySample(playerModules, samples[sampleIdx++]);
                else
                    PlayFrame(playerModules, frames[frameIdx++]);
            }

            ApplyRenderSettingsToActiveScene();
        }

        /// <summary>
        /// Applies the render settings played so far to Unity's active scene, when it changed since they were last:
        /// whichever scene is active, the replay renders with its recorded render settings.
        /// </summary>
        internal void ApplyRenderSettingsToActiveScene()
        {
            var activeScene = SceneManager.GetActiveScene();
            if (activeScene == _renderSettingsScene)
                return;

            _renderSettingsScene = activeScene;
            RenderSettingsPlayerModule.Apply(this, _recordedRenderSettings);
        }

        // The data a keyframe refers to rather than repeating it: the samples about the asset in the frame holding it.
        private void PlayAssetData(PlayerModule[] playerModules, AssetDataReference reference)
        {
            if (!_assetDataByTime.TryGetValue(reference.Time, out var samplesByAsset))
            {
                _assetDataByTime[reference.Time] = samplesByAsset = new Dictionary<uint, List<RawSample>>();

                foreach (var sample in Record.FrameDataAt(reference.Time))
                {
                    if (AssetReferences.Subject(sample.Payload) is not { } asset)
                        continue;

                    if (!samplesByAsset.TryGetValue(asset.Id, out var samples))
                        samplesByAsset[asset.Id] = samples = new List<RawSample>();
                    samples.Add(sample);
                }
            }

            if (!samplesByAsset.TryGetValue(reference.Asset.Id, out var assetSamples))
                return;

            foreach (var sample in assetSamples)
                PlaySample(playerModules, sample);
        }

        /// <summary>
        /// A module failing on a sample (unexpected data, an asset that cannot be used...) only loses that sample:
        /// the other modules and samples are still played, and the failure is logged once per module and type.
        /// </summary>
        private void PlaySample(PlayerModule[] playerModules, RawSample sample)
        {
            SamplesVersion++;

            try
            {
                KeepRecordedUpdate(sample.Payload);
            }
            catch (KeyNotFoundException e)
            {
                if (_reportedPlaybackFailures.Add((typeof(PlayerContext), sample.Payload.GetType())))
                    Debug.LogWarning($"A {sample.Payload.Descriptor.Name} sample is not kept as recorded state: {e}");
            }

            foreach (var playerModule in playerModules)
            {
                try
                {
                    playerModule.PlaySample(this, sample);
                }
                catch (Exception e)
                {
                    if (_reportedPlaybackFailures.Add((playerModule.GetType(), sample.Payload.GetType())))
                        Debug.LogWarning($"{playerModule.GetType().Name} failed to replay a " +
                                         $"{sample.Payload.Descriptor.Name} sample, which is skipped: {e}");
                }
            }
        }

        /// <summary>
        /// The update samples of a component played so far, by type, merged: each field holds its last recorded value,
        /// unset when never recorded. Empty for a component without updates.
        /// </summary>
        public IReadOnlyDictionary<MessageDescriptor, IMessage> GetRecordedUpdates(Guid component)
        {
            return _recordedUpdates.TryGetValue(component, out var updates) ? updates : NoRecordedUpdates;
        }

        private static readonly Dictionary<MessageDescriptor, IMessage> NoRecordedUpdates = new();

        private void KeepRecordedUpdate(IMessage payload)
        {
            if (payload is RenderSettingsUpdate renderSettings)
            {
                MergeRecordedFields(_recordedRenderSettings, renderSettings);
                return;
            }

            var descriptor = payload.Descriptor;

            if (!_updatedComponentFields.TryGetValue(descriptor, out var componentField))
            {
                componentField = descriptor.Name.EndsWith("Update", StringComparison.Ordinal)
                    ? descriptor.FindFieldByName("component")
                    : null;

                if (componentField?.FieldType != FieldType.Message ||
                    componentField.MessageType != ComponentIdentifier.Descriptor)
                    componentField = null;

                _updatedComponentFields[descriptor] = componentField;
            }

            if (componentField?.Accessor.GetValue(payload) is not ComponentIdentifier component)
                return;

            var guid = Ids.GetGuid(component);

            if (!_recordedUpdates.TryGetValue(guid, out var updates))
                _recordedUpdates[guid] = updates = new Dictionary<MessageDescriptor, IMessage>();

            if (!updates.TryGetValue(descriptor, out var recorded))
                updates[descriptor] = recorded = (IMessage)Activator.CreateInstance(descriptor.ClrType);

            MergeRecordedFields(recorded, payload);
        }

        // Unlike MessageExtensions.MergeFrom, replaces rather than merges messages and lists: a sample's list is the
        // whole list (e.g. a renderer's materials), not items to add.
        private static void MergeRecordedFields(IMessage recorded, IMessage update)
        {
            var fields = update.Descriptor.Fields.InDeclarationOrder();
            for (var i = 0; i < fields.Count; i++)
            {
                var field = fields[i];
                if (field.IsRepeated || !field.HasPresence || field.Accessor.HasValue(update))
                    CopierOf(field)(recorded, update);
            }
        }

        // Copies a field of an update sample over the recorded one, through its typed property: the reflection
        // accessors box every value, for every field of every update sample played. Made once per field.
        private static readonly Dictionary<FieldDescriptor, Action<IMessage, IMessage>> FieldCopiers = new();

        private static Action<IMessage, IMessage> CopierOf(FieldDescriptor field)
        {
            if (FieldCopiers.TryGetValue(field, out var copier))
                return copier;

            var messageType = field.ContainingType.ClrType;
            var property = messageType.GetProperty(field.PropertyName)!;
            var (name, types) = field.IsMap
                ? (nameof(MapCopier), new[] { messageType }.Concat(property.PropertyType.GetGenericArguments()))
                : field.IsRepeated
                    ? (nameof(ListCopier), new[] { messageType, property.PropertyType.GetGenericArguments()[0] })
                    : (nameof(ValueCopier), new[] { messageType, property.PropertyType });
            copier = (Action<IMessage, IMessage>)typeof(PlayerContext)
                .GetMethod(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .MakeGenericMethod(types.ToArray()).Invoke(null, new object[] { property });
            FieldCopiers[field] = copier;
            return copier;
        }

        private static Action<IMessage, IMessage> ValueCopier<TMessage, TValue>(System.Reflection.PropertyInfo property)
        {
            var get = (Func<TMessage, TValue>)Delegate.CreateDelegate(typeof(Func<TMessage, TValue>),
                property.GetGetMethod());
            var set = (Action<TMessage, TValue>)Delegate.CreateDelegate(typeof(Action<TMessage, TValue>),
                property.GetSetMethod());
            return (recorded, update) => set((TMessage)recorded, get((TMessage)update));
        }

        private static Action<IMessage, IMessage> ListCopier<TMessage, TItem>(System.Reflection.PropertyInfo property)
        {
            var get = (Func<TMessage, RepeatedField<TItem>>)Delegate.CreateDelegate(
                typeof(Func<TMessage, RepeatedField<TItem>>), property.GetGetMethod());
            return (recorded, update) =>
            {
                var source = get((TMessage)update);
                if (source.Count == 0)
                    return;

                var list = get((TMessage)recorded);
                list.Clear();
                for (var i = 0; i < source.Count; i++)
                    list.Add(source[i]);
            };
        }

        // shortcut: enumerating a map allocates its enumerator; no update sample holds one yet.
        private static Action<IMessage, IMessage> MapCopier<TMessage, TKey, TValue>(
            System.Reflection.PropertyInfo property)
        {
            var get = (Func<TMessage, MapField<TKey, TValue>>)Delegate.CreateDelegate(
                typeof(Func<TMessage, MapField<TKey, TValue>>), property.GetGetMethod());
            return (recorded, update) =>
            {
                var source = get((TMessage)update);
                if (source.Count == 0)
                    return;

                var map = get((TMessage)recorded);
                map.Clear();
                map.Add(source);
            };
        }

        private void UpdateHierarchy(IHierarchyUpdateEvent evt)
        {
            HierarchyVersion++;
            updatedHierarchy?.Invoke(evt);
        }

        public void SetGameObjectTag(GameObject go, string tag)
        {
            _gameObjectsTagByInstanceId[go.GetInstanceID()] = tag;
        }

        public string GetGameObjectTag(int gameObjectId)
        {
            _gameObjectsTagByInstanceId.TryGetValue(gameObjectId, out var tag);
            return tag;
        }

        public void SetParent(ComponentIdentifier transformIdentifier, ComponentIdentifier parentTransformIdentifier)
        {
            var t = GetOrCreateTransformByIdentifier(transformIdentifier);
            var parent = GetOrCreateTransformByIdentifier(parentTransformIdentifier);
            // The recorded local values are replayed as they are: keeping the world position would change them, and for
            // a RectTransform its size too.
            t.SetParent(parent, false);
            UpdateHierarchy(new HierarchyUpdateGameObjectParentEvent(Ids.GetGameObject(transformIdentifier),
                Ids.GetGameObject(parentTransformIdentifier), t.GetSiblingIndex()));
        }

        public void SetName(GameObjectIdentifier id, GameObject go, string name)
        {
            go.name = name;
            UpdateHierarchy(new HierarchyUpdateGameObjectNameEvent(id, name));
        }

        public void SetSiblingIndex(ComponentIdentifier transformIdentifier, int siblingIndex)
        {
            var t = GetOrCreateTransformByIdentifier(transformIdentifier);
            _pendingSiblingIndices.Add((t, siblingIndex));
            UpdateHierarchy(
                new HierarchyUpdateGameObjectSiblingIndexEvent(Ids.GetGameObject(transformIdentifier), siblingIndex));
        }

        public void SetActive(GameObjectIdentifier id, GameObject go, bool active)
        {
            go.SetActive(active);
            UpdateHierarchy(new HierarchyUpdateGameObjectEnabledEvent(id, active));
        }

        // Roots made since they were deactivated are already in the state the record put them in.
        private void RestoreRootGameObjectsActive()
        {
            foreach (var (root, active) in _deactivatedRoots)
            {
                if (root != null)
                    root.SetActive(active);
            }

            _deactivatedRoots.Clear();
        }

        // The roots of its scenes, and its roots outside them, which would otherwise stay shown.
        private void DisableRootGameObjects()
        {
            _deactivatedRoots.Clear();

            foreach (var scene in _scenesByRuntimeId.Values)
            {
                foreach (var root in scene.GetRootGameObjects())
                    _deactivatedRoots[root] = root.activeSelf;
            }

            foreach (var root in GetRootGameObjectsOutsideScenes())
                _deactivatedRoots[root] = root.activeSelf;

            foreach (var root in _deactivatedRoots.Keys)
                root.SetActive(false);
        }

        public IEnumerable<GameObject> GetAllGameObjects()
        {
            return _gameObjectsByInstanceId.Values.Where(go => go != null);
        }

        public IEnumerable<Component> GetAllComponents()
        {
            return _componentByInstanceId.Values.Where(component => component != null);
        }

        public Scene GetOrCreateSceneByIdentifier(SceneIdentifier sceneId)
        {
            if (sceneId.RuntimeId == 0)
                return default;

            _keyframeScenes?.Add(sceneId.RuntimeId);

            if (_scenesByRuntimeId.TryGetValue(sceneId.RuntimeId, out var scene))
                return scene;

            try
            {
                // Ensure the scene name is unique to prevent error when unloading and loading the same scene (e.g. when going backward)
                var sceneName = sceneId.Name + "-" + Guid.NewGuid();
                scene = SceneManager.CreateScene(sceneName);
                _scenesByRuntimeId[sceneId.RuntimeId] = scene;
                _sceneIdentifiers[scene] = sceneId;
                UpdateHierarchy(new HierarchyForceRebuild());
                return scene;
            }
            catch (Exception ex)
            {
                // Returning default leaves the caller creating GameObjects in whatever scene is active, so say so.
                Debug.LogError($"Failed to create the replay scene '{sceneId.Name}' ({sceneId.Guid}). Objects recorded in " +
                               $"it will be created in the active scene instead.\n{ex}");
                return default;
            }
        }
        
        public void SetRecordedActiveScene(SceneIdentifier sceneId)
        {
            _recordedActiveSceneRuntimeId = sceneId.RuntimeId;
        }

        /// <summary>
        /// The replay scene of the scene that was active in the recorded application, or an invalid scene when it is
        /// unknown or not loaded.
        /// </summary>
        public Scene GetRecordedActiveScene()
        {
            if (_scenesByRuntimeId.TryGetValue(_recordedActiveSceneRuntimeId, out var scene) && scene.IsValid() &&
                scene.isLoaded)
                return scene;

            return default;
        }

        /// <summary>
        /// The replay scenes of this context with the identifiers they were recorded with, in load order.
        /// </summary>
        public IEnumerable<(Scene Scene, SceneIdentifier Identifier)> GetScenes()
        {
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);

                if (_sceneIdentifiers.TryGetValue(scene, out var identifier))
                    yield return (scene, identifier);
            }
        }

        /// <summary>
        /// The root objects of the record that are in none of its replay scenes, their recorded scene being unknown.
        /// </summary>
        public List<GameObject> GetRootGameObjectsOutsideScenes()
        {
            var roots = _gameObjectsByInstanceId.Values
                .Where(go => go != null && go.transform.parent == null && !ContainsScene(go.scene)).ToList();
            roots.Sort((a, b) => a.transform.GetSiblingIndex().CompareTo(b.transform.GetSiblingIndex()));
            return roots;
        }

        /// <summary>Whether <paramref name="scene"/> is one of the replay scenes of this context.</summary>
        public bool ContainsScene(Scene scene)
        {
            return scene.IsValid() && _sceneIdentifiers.ContainsKey(scene);
        }

        public void DestroyScene(SceneIdentifier sceneId)
        {
            if (!_scenesByRuntimeId.Remove(sceneId.RuntimeId, out var scene))
                return;

            _sceneIdentifiers.Remove(scene);

            // UnloadSceneAsync destroys the scene's objects only frames later. Until then they would keep answering
            // lookups of their record identifiers, which duplicated scene assets reuse in the scene loaded next, so
            // they are forgotten and destroyed now.
            if (scene.IsValid() && scene.isLoaded)
            {
                foreach (var rootGameObject in scene.GetRootGameObjects())
                {
                    _deactivatedRoots.Remove(rootGameObject);
                    ForgetGameObjectHierarchy(rootGameObject);
                    Object.DestroyImmediate(rootGameObject);
                }
            }

            SceneManager.UnloadSceneAsync(scene);
            UpdateHierarchy(new HierarchyForceRebuild());
        }

        /**
         * Drops every replay mapping of a GameObject and its descendants, inactive ones included, so their record
         * identifiers resolve to new objects afterwards.
         */
        private void ForgetGameObjectHierarchy(GameObject root)
        {
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                // Null for a missing script.
                if (component == null)
                    continue;

                var instanceId = component.GetInstanceID();

                if (component is Transform t)
                {
                    var gameObjectInstanceId = t.gameObject.GetInstanceID();
                    _transformsByInstanceId.Remove(instanceId);
                    _gameObjectsByInstanceId.Remove(gameObjectInstanceId);
                    _gameObjectsTagByInstanceId.Remove(gameObjectInstanceId);
                    RemoveIdentifierCorrespondence(GetRecordIdentifier(gameObjectInstanceId));
                }
                else
                {
                    _componentByInstanceId.Remove(instanceId);
                    ComponentsVersion++;
                    _unresolvableComponentInstanceIds.Remove(instanceId);
                }

                RemoveIdentifierCorrespondence(GetRecordIdentifier(instanceId));
            }
        }

        public GameObject GetOrCreateGameObjectByIdentifier(GameObjectIdentifier id)
        {
            var t = GetOrCreateTransform(id, Ids.GetGuid(id), Ids.GetTransformGuid(id), false);
            return t == null ? null : t.gameObject;
        }

        public Transform GetOrCreateTransformByIdentifier(ComponentIdentifier id)
        {
            return GetOrCreateTransform(Ids.GetGameObject(id), Ids.GetGuid(Ids.GetGameObject(id)), Ids.GetGuid(id),
                false);
        }

        public RectTransform GetOrCreateRectTransformByIdentifier(ComponentIdentifier id)
        {
            return (RectTransform)GetOrCreateTransform(Ids.GetGameObject(id), Ids.GetGuid(Ids.GetGameObject(id)),
                Ids.GetGuid(id), true);
        }

        // A GameObject and its Transform are recorded with identifiers of their own, either of which a sample may refer
        // to first: the one not replayed yet is mapped to the object of the other, or both are created. Null without
        // a Transform identifier.
        private Transform GetOrCreateTransform(GameObjectIdentifier gameObjectId, Guid gameObjectGuid,
            Guid transformGuid, bool rect)
        {
            if (transformGuid == Guid.Empty)
                return null;

            var replayTransformInstanceId = GetReplayInstanceId(transformGuid);
            var replayGameObjectInstanceId = GetReplayInstanceId(gameObjectGuid);

            if (replayTransformInstanceId.HasValue)
            {
                var t = _transformsByInstanceId.GetValueOrDefault(replayTransformInstanceId.Value);

                // Asked as a RectTransform, a Transform is replaced by one below.
                if (t != null && (!rect || t is RectTransform))
                {
                    if (!replayGameObjectInstanceId.HasValue)
                    {
                        _gameObjectsByInstanceId[t.gameObject.GetInstanceID()] = t.gameObject;
                        TryAddIdentifierCorrespondence(gameObjectGuid, t.gameObject.GetInstanceID());
                    }

                    return t;
                }
            }

            if (replayGameObjectInstanceId.HasValue)
            {
                var go = _gameObjectsByInstanceId.GetValueOrDefault(replayGameObjectInstanceId.Value);

                if (go != null)
                {
                    var t = rect ? WithRectTransform(go) : go.transform;
                    _transformsByInstanceId[t.GetInstanceID()] = t;
                    TryAddIdentifierCorrespondence(transformGuid, t.GetInstanceID());
                    return t;
                }
            }

            ActivateRecordedActiveScene();

            var newGameObject = new GameObject();
            var newTransform = rect ? newGameObject.AddComponent<RectTransform>() : newGameObject.transform;
            _gameObjectsByInstanceId[newGameObject.GetInstanceID()] = newGameObject;
            _transformsByInstanceId[newTransform.GetInstanceID()] = newTransform;
            TryAddIdentifierCorrespondence(transformGuid, newTransform.GetInstanceID());
            TryAddIdentifierCorrespondence(gameObjectGuid, newGameObject.GetInstanceID());
            UpdateHierarchy(new HierarchyCreateGameObjectEvent(gameObjectId));
            return newTransform;
        }

        // Its Transform replaced by a RectTransform with the same local position, rotation and scale.
        private static RectTransform WithRectTransform(GameObject go)
        {
            if (go.transform is RectTransform rectTransform)
                return rectTransform;

            var prevLocalPosition = go.transform.localPosition;
            var prevLocalRotation = go.transform.localRotation;
            var prevLocalScale = go.transform.localScale;
            rectTransform = go.AddComponent<RectTransform>();
            rectTransform.localPosition = prevLocalPosition;
            rectTransform.localRotation = prevLocalRotation;
            rectTransform.localScale = prevLocalScale;
            return rectTransform;
        }

        public T GetOrDefaultAssetByIdentifier<T>(AssetIdentifier id) where T : Object
        {
            if (_runtimeAssets.TryGetValue(Ids.GetGuid(id), out var runtimeAsset))
                return runtimeAsset as T;

            return _recordAssetBundle.GetOrDefaultAsset<T>(Ids.GetAssetBundlePath(id), Ids.GetAssetAddress(id));
        }

        /// <summary>An asset of the bundle the record does not declare, e.g. exported along with it.</summary>
        public T GetOrDefaultAssetByBundlePath<T>(string assetBundlePath) where T : Object
        {
            return _recordAssetBundle.GetOrDefaultAsset<T>(assetBundlePath);
        }

        public bool HasRuntimeAsset(AssetIdentifier id)
        {
            return _runtimeAssets.ContainsKey(Ids.GetGuid(id));
        }

        public void AddRuntimeAsset(AssetIdentifier id, Object asset)
        {
            var guid = Ids.GetGuid(id);
            _runtimeAssets[guid] = asset;
            // Replaces the asset created before for the same record asset, if any.
            RemoveIdentifierCorrespondence(guid);
            TryAddAssetIdentifierCorrespondence(id, asset);
        }

        public void RemoveRuntimeAsset(AssetIdentifier id)
        {
            var guid = Ids.GetGuid(id);
            if (_runtimeAssets.Remove(guid))
                RemoveIdentifierCorrespondence(guid);
        }

        public T GetOrCreateComponentByIdentifier<T>(ComponentIdentifier id) where T : Component
        {
            return GetOrCreateComponentByIdentifier(id, typeof(T)) as T;
        }

        public Component GetOrCreateComponentByIdentifier(ComponentIdentifier id, Type type)
        {
            var componentGuid = Ids.GetGuid(id);

            if (componentGuid == Guid.Empty)
                return null;

            var replayComponentInstanceId = GetReplayInstanceId(componentGuid);

            if (replayComponentInstanceId.HasValue)
            {
                // Cached as Component rather than as T: a lookup asking for the wrong type must not overwrite the
                // entry with null, which would make every later lookup of this identifier fail whatever its type.
                if (!_componentByInstanceId.TryGetValue(replayComponentInstanceId.Value, out var knownComponent) ||
                    knownComponent == null)
                {
                    // Resolvability does not depend on T, so a miss is safe to remember and keeps the reflective
                    // lookup off the per-sample replay path.
                    if (_unresolvableComponentInstanceIds.Contains(replayComponentInstanceId.Value))
                        return null;

                    knownComponent =
                        ObjectExtensions.FindObjectFromInstanceID(replayComponentInstanceId.Value) as Component;

                    if (knownComponent == null)
                        _unresolvableComponentInstanceIds.Add(replayComponentInstanceId.Value);
                    else
                    {
                        _componentByInstanceId[replayComponentInstanceId.Value] = knownComponent;
                        ComponentsVersion++;
                    }
                }

                return type.IsInstanceOfType(knownComponent) ? knownComponent : null;
            }

            var go = GetOrCreateGameObjectByIdentifier(Ids.GetGameObject(id));

            // A component already added along with another one (e.g. the CanvasRenderer a Graphic requires, or the
            // renderer of a visual effect) is the recorded one: adding it again would fail, or duplicate it. A component
            // of an abstract type (e.g. Renderer) cannot be added, only adopted.
            var component = FindUnidentifiedComponent(go, type);

            if (component == null && !type.IsAbstract)
                component = go.AddComponent(type);

            if (component == null)
                return null;

            _componentByInstanceId[component.GetInstanceID()] = component;
            ComponentsVersion++;
            TryAddIdentifierCorrespondence(componentGuid, component.GetInstanceID());
            return component;
        }

        public void MoveGameObjectToScene(GameObjectIdentifier id, SceneIdentifier scene)
        {
            var go = GetOrCreateGameObjectByIdentifier(id);
            var targetScene = GetOrCreateSceneByIdentifier(scene);

            // The scene of every object is recorded: a child's follows its root's.
            if (go.transform.parent == null && targetScene.IsValid() && go.scene != targetScene)
            {
                SceneManager.MoveGameObjectToScene(go, targetScene);
                UpdateHierarchy(new HierarchyForceRebuild());
            }
        }

        // New objects are created in the active scene: the recorded one when known, until their update gives theirs.
        private void ActivateRecordedActiveScene()
        {
            var scene = GetRecordedActiveScene();
            if (scene.IsValid())
                SceneManager.SetActiveScene(scene);
        }
        
        public void TryDestroyGameObjectByIdentifier(GameObjectIdentifier id)
        {
            var gameObjectGuid = Ids.GetGuid(id);
            var transformGuid = Ids.GetTransformGuid(id);

            var goReplayInstanceId = GetReplayInstanceId(gameObjectGuid);
            var transformReplayInstanceId = GetReplayInstanceId(transformGuid);

            GameObject go = null;

            if (goReplayInstanceId.HasValue)
            {
                go = _gameObjectsByInstanceId.GetValueOrDefault(goReplayInstanceId.Value);
            }
            else if (transformReplayInstanceId.HasValue)
            {
                var t = _transformsByInstanceId.GetValueOrDefault(transformReplayInstanceId.Value);
                if (t == null) return;
                go = t.gameObject;
            }

            if (go != null)
            {
                UpdateHierarchy(new HierarchyDestroyGameObjectEvent(id));

                // Inactive descendants are destroyed too, so their mappings must go with them.
                ForgetGameObjectHierarchy(go);
                Object.DestroyImmediate(go);
            }

            RemoveIdentifierCorrespondence(gameObjectGuid);
            RemoveIdentifierCorrespondence(transformGuid);
        }

        // Entries of components destroyed otherwise are left: a lookup finding one null resolves it again.
        public void TryDestroyComponentByIdentifier(ComponentIdentifier identifier)
        {
            var guid = Ids.GetGuid(identifier);
            _recordedUpdates.Remove(guid);
            var componentReplayInstanceId = GetReplayInstanceId(guid);

            if (!componentReplayInstanceId.HasValue)
                return;

            var component = _componentByInstanceId.GetValueOrDefault(componentReplayInstanceId.Value);

            RemoveIdentifierCorrespondence(guid);
            if (component != null)
            {
                _componentByInstanceId.Remove(component.GetInstanceID());
                ComponentsVersion++;
                DestroyComponent(component);
            }
        }

        /// <summary>
        /// Destroys a component as the recorded app could: first those of its GameObject that require it, which Unity
        /// would not let it outlive, e.g. an Image its CanvasRenderer; a Transform, never removed alone, goes with its
        /// GameObject.
        /// </summary>
        internal static void DestroyComponent(Component component) =>
            DestroyComponent(component, new HashSet<Component>());

        // Those being destroyed are skipped: components may require each other.
        private static void DestroyComponent(Component component, HashSet<Component> destroying)
        {
            if (component == null || component is Transform || !destroying.Add(component))
                return;

            var type = component.GetType();
            foreach (var other in component.GetComponents<Component>())
            {
                // Null for a missing script.
                if (other != null && other != component && Requires(other.GetType(), type))
                    DestroyComponent(other, destroying);
            }

            Object.DestroyImmediate(component);
        }

        private static bool Requires(Type dependent, Type required) =>
            dependent.GetCustomAttributes(typeof(RequireComponent), true).Cast<RequireComponent>().Any(attribute =>
                new[] { attribute.m_Type0, attribute.m_Type1, attribute.m_Type2 }
                    .Any(type => type != null && type.IsAssignableFrom(required)));

        public Guid GetRecordIdentifier(int replayInstanceId)
        {
            return _invertIdMap.GetValueOrDefault(replayInstanceId, Guid.Empty);
        }

        public int? GetReplayInstanceId(Guid recordIdentifier)
        {
            _keyframeObjects?.Add(recordIdentifier);
            return _idMap.TryGetValue(recordIdentifier, out var replayInstanceId) ? replayInstanceId : null;
        }

        public bool RemoveIdentifierCorrespondence(Guid recordIdentifier)
        {
            if (recordIdentifier == Guid.Empty || !_idMap.Remove(recordIdentifier, out var instanceId))
                return false;

            if (_invertIdMap.TryGetValue(instanceId, out var invertIdentifier) && invertIdentifier == recordIdentifier)
                _invertIdMap.Remove(instanceId);

            return true;
        }

        // A component of the GameObject not yet bound to a recorded component.
        private Component FindUnidentifiedComponent(GameObject go, Type type)
        {
            using var _ = ListPool<Component>.Get(out var components);
            go.GetComponents(type, components);

            foreach (var component in components)
            {
                if (!_invertIdMap.ContainsKey(component.GetInstanceID()))
                    return component;
            }

            return null;
        }

        public bool TryAddIdentifierCorrespondence(Guid recordIdentifier, int replayInstanceId)
        {
            if (recordIdentifier == Guid.Empty)
                return false;

            _keyframeObjects?.Add(recordIdentifier);
            return _idMap.TryAdd(recordIdentifier, replayInstanceId) &&
                   _invertIdMap.TryAdd(replayInstanceId, recordIdentifier);
        }

        public bool TryAddAssetIdentifierCorrespondence(AssetIdentifier recordIdentifier, Object replayAsset)
        {
            if (recordIdentifier == null || replayAsset == null)
                return false;

            var guid = Ids.GetGuid(recordIdentifier);
            var instanceId = replayAsset.GetInstanceID();

            // The sub-assets of a file share its GUID: each one resolves to it, which resolves to the first one.
            _invertIdMap.TryAdd(instanceId, guid);
            return _idMap.TryAdd(guid, instanceId);
        }

        public bool IsActive()
        {
            return _active;
        }

        /// <summary>
        /// Whether <paramref name="go"/> is active as this context replays it, also while another context is active,
        /// e.g. a generation's, and this one's roots are deactivated.
        /// </summary>
        public bool IsActiveInReplay(GameObject go)
        {
            if (_active)
                return go.activeInHierarchy;

            var t = go.transform;
            for (; t.parent != null; t = t.parent)
            {
                if (!t.gameObject.activeSelf)
                    return false;
            }

            return _deactivatedRoots.TryGetValue(t.gameObject, out var active) ? active : t.gameObject.activeSelf;
        }

    }
}