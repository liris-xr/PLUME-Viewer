using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using PLUME.Sample;
using PLUME.Sample.Unity;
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

        private readonly Guid _contextGuid = Guid.NewGuid();

        private readonly Record _record;
        private readonly RecordAssetBundle _recordAssetBundle;
        private bool _active;

        /// <summary>The objects the replayed samples refer to by id.</summary>
        public RecordIds Ids { get; }

        // Saved while another context is active.
        private GlobalRenderState _inactiveGlobalRenderState;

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
        private readonly Dictionary<Scene, List<GameObject>> _cachedSceneRootObjectsActive = new();

        // Assets created by the player for the record's runtime assets (e.g. material instances), not in the bundle.
        private readonly Dictionary<Guid, Object> _runtimeAssets = new();

        /// <summary>
        /// Time steps of the recorded application frames played by the current frame, for simulations to step exactly
        /// like the recorded application (empty for records without them).
        /// </summary>
        public IReadOnlyList<float> FrameDeltaTimes { get; private set; } = Array.Empty<float>();

        public IReadOnlyList<float> FrameUnscaledDeltaTimes { get; private set; } = Array.Empty<float>();

        private PlayerContext(Record record, RecordAssetBundle recordAssetBundle)
        {
            Ids = record.Ids;
            _record = record;
            _recordAssetBundle = recordAssetBundle;
        }

        internal static PlayerContext CreatePlayerContext(Record record, RecordAssetBundle assets)
        {
            var ctx = new PlayerContext(record, assets);
            Contexts.Add(ctx);
            return ctx;
        }

        public static void DestroyAll()
        {
            foreach (var context in Contexts)
            {
                context._gameObjectsByInstanceId.Clear();
                context._gameObjectsTagByInstanceId.Clear();
                context._transformsByInstanceId.Clear();
                context._componentByInstanceId.Clear();
                context._unresolvableComponentInstanceIds.Clear();
                context.ReleaseCachedRootGameObjects();
                context.UnloadScenes();
            }

            Contexts.Clear();
            ActivateViewerScene();
        }

        public static void Destroy(PlayerContext ctx)
        {
            if (!Contexts.Contains(ctx))
                return;

            ctx._gameObjectsByInstanceId.Clear();
            ctx._gameObjectsTagByInstanceId.Clear();
            ctx._transformsByInstanceId.Clear();
            ctx._componentByInstanceId.Clear();
            ctx._unresolvableComponentInstanceIds.Clear();
            ctx.ReleaseCachedRootGameObjects();
            ctx.UnloadScenes();
            Contexts.Remove(ctx);

            ActivateViewerScene();
        }

        private static void ActivateViewerScene()
        {
            var scene = SceneManager.GetSceneAt(0);
            if (scene.IsValid() && scene.isLoaded)
                SceneManager.SetActiveScene(scene);
        }

        /// <summary>
        /// Destroys a context replayed with player modules of its own, which are reset: this also restores what they
        /// changed outside the context, e.g. the bundle materials.
        /// </summary>
        public static void Destroy(PlayerContext ctx, PlayerModule[] playerModules)
        {
            foreach (var playerModule in playerModules)
                playerModule.Reset();

            Destroy(ctx);
        }

        // Unloading completes over the next frames, while the replay goes on (e.g. rebuilt in new scenes after a jump
        // back in time): the objects are deactivated now so that they are never rendered, or found, meanwhile.
        private void UnloadScenes()
        {
            foreach (var scene in _scenesByRuntimeId.Values)
            {
                if (!scene.isLoaded)
                    continue;

                foreach (var root in scene.GetRootGameObjects())
                    root.SetActive(false);

                SceneManager.UnloadSceneAsync(scene);
            }
        }

        public static void Activate(PlayerContext playerContext)
        {
            foreach (var ctx in Contexts)
            {
                if (ctx == playerContext)
                    continue;

                if (ctx._active)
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

        public Object FindObjectByInstanceId(int instanceId)
        {
            if (_gameObjectsByInstanceId.TryGetValue(instanceId, out var gameObject))
            {
                return gameObject;
            }

            if (_transformsByInstanceId.TryGetValue(instanceId, out var transform))
            {
                return transform;
            }

            if (_componentByInstanceId.TryGetValue(instanceId, out var component))
            {
                return component;
            }

            return ObjectExtensions.FindObjectFromInstanceID(instanceId);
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

        public void Reset()
        {
            UnloadScenes();

            // Objects whose recorded scene is unknown stay where they were created, outside the unloaded scenes.
            foreach (var go in _gameObjectsByInstanceId.Values)
            {
                if (go != null && go.transform.parent == null && !ContainsScene(go.scene))
                    Object.DestroyImmediate(go);
            }

            _scenesByRuntimeId.Clear();
            _sceneIdentifiers.Clear();
            _recordedActiveSceneRuntimeId = 0;

            updatedHierarchy?.Invoke(new HierarchyForceRebuild());

            _gameObjectsByInstanceId.Clear();
            _gameObjectsTagByInstanceId.Clear();
            _transformsByInstanceId.Clear();
            _componentByInstanceId.Clear();
            _runtimeAssets.Clear();
            _unresolvableComponentInstanceIds.Clear();
            ReleaseCachedRootGameObjects();
            _idMap.Clear();
            _invertIdMap.Clear();
            _reportedPlaybackFailures.Clear();
            _pendingSiblingIndices.Clear();
            _framePlayed = false;
            _replayingFromKeyframe = false;
        }

        /// <summary>
        /// Replays from a keyframe over the objects replayed so far, rather than destroying them to create them again:
        /// the next frame played, the keyframe, updates those it holds, and the others are destroyed. The player
        /// modules are reset beforehand.
        /// </summary>
        public void ReplayFromKeyframe()
        {
            _runtimeAssets.Clear();
            _pendingSiblingIndices.Clear();
            _framePlayed = false;
            _replayingFromKeyframe = true;
        }

        // Destroys the objects and scenes the keyframe just played does not hold.
        private void DestroyObjectsNotInKeyframe()
        {
            // Objects only: the assets loaded stay, a keyframe holding only the objects using them.
            var objects = _idMap.Where(entry => _gameObjectsByInstanceId.ContainsKey(entry.Value) ||
                                                _transformsByInstanceId.ContainsKey(entry.Value) ||
                                                _componentByInstanceId.ContainsKey(entry.Value)).ToList();
            foreach (var (guid, instanceId) in objects)
            {
                if (_keyframeObjects.Contains(guid))
                    continue;

                if (_gameObjectsByInstanceId.TryGetValue(instanceId, out var go) && go != null)
                {
                    ForgetGameObjectHierarchy(go);
                    Object.DestroyImmediate(go);
                }
                else if (_componentByInstanceId.TryGetValue(instanceId, out var component))
                {
                    _componentByInstanceId.Remove(instanceId);
                    if (component != null)
                        Object.DestroyImmediate(component);
                }

                RemoveIdentifierCorrespondence(guid);
            }

            foreach (var (runtimeId, scene) in _scenesByRuntimeId.ToList())
            {
                if (_keyframeScenes.Contains(runtimeId))
                    continue;

                if (scene.isLoaded)
                {
                    foreach (var root in scene.GetRootGameObjects())
                        root.SetActive(false);
                    SceneManager.UnloadSceneAsync(scene);
                }

                _scenesByRuntimeId.Remove(runtimeId);
                _sceneIdentifiers.Remove(scene);
            }

            updatedHierarchy?.Invoke(new HierarchyForceRebuild());
        }

        public void PlayFrames(PlayerModule[] playerModules, IEnumerable<FrameSample> frames)
        {
            if (!IsActive())
            {
                Activate(this);
            }

            foreach (var frame in frames)
            {
                PlayFrame(playerModules, frame);
            }
        }

        public void PlayFrame(PlayerModule[] playerModules, FrameSample frame)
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
        public void Play(PlayerModule[] playerModules, IReadOnlyList<FrameSample> frames,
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
        }

        // The data a keyframe refers to rather than repeating it: the samples about the asset in the frame holding it.
        private void PlayAssetData(PlayerModule[] playerModules, AssetDataReference reference)
        {
            foreach (var sample in _record.FrameDataAt(reference.Time))
            {
                if (AssetReferences.Subject(sample.Payload)?.Id == reference.Asset.Id)
                    PlaySample(playerModules, sample);
            }
        }

        /// <summary>
        /// A module failing on a sample (unexpected data, an asset that cannot be used...) only loses that sample:
        /// the other modules and samples are still played, and the failure is logged once per module and type.
        /// </summary>
        private void PlaySample(PlayerModule[] playerModules, RawSample sample)
        {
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
            updatedHierarchy?.Invoke(new HierarchyUpdateGameObjectParentEvent(Ids.GetGameObject(transformIdentifier),
                Ids.GetGameObject(parentTransformIdentifier), t.GetSiblingIndex()));
        }

        public void SetName(GameObjectIdentifier id, GameObject go, string name)
        {
            go.name = name;
            updatedHierarchy?.Invoke(new HierarchyUpdateGameObjectNameEvent(id, name));
        }

        public void SetSiblingIndex(ComponentIdentifier transformIdentifier, int siblingIndex)
        {
            var t = GetOrCreateTransformByIdentifier(transformIdentifier);
            _pendingSiblingIndices.Add((t, siblingIndex));
            updatedHierarchy?.Invoke(
                new HierarchyUpdateGameObjectSiblingIndexEvent(Ids.GetGameObject(transformIdentifier), siblingIndex));
        }

        public void SetActive(GameObjectIdentifier id, GameObject go, bool active)
        {
            go.SetActive(active);
            updatedHierarchy?.Invoke(new HierarchyUpdateGameObjectEnabledEvent(id, active));
        }

        private void RestoreRootGameObjectsActive()
        {
            foreach (var scene in _scenesByRuntimeId.Values)
            {
                var cachedRootObjectsActive = _cachedSceneRootObjectsActive.GetValueOrDefault(scene);

                // Null for a scene created after the objects were disabled, which was never cached and whose objects
                // are therefore already in the state the record put them in.
                if (cachedRootObjectsActive == null)
                    continue;

                foreach (var rootGameObject in scene.GetRootGameObjects())
                {
                    rootGameObject.SetActive(cachedRootObjectsActive.Contains(rootGameObject));
                }
            }

            // Not released in the loop above: a scene dropped from _scenesByRuntimeId must still give its list back.
            ReleaseCachedRootGameObjects();
        }

        private void ReleaseCachedRootGameObjects()
        {
            foreach (var cachedRootObjectsActive in _cachedSceneRootObjectsActive.Values)
            {
                if (cachedRootObjectsActive != null)
                    ListPool<GameObject>.Release(cachedRootObjectsActive);
            }

            _cachedSceneRootObjectsActive.Clear();
        }

        private void DisableRootGameObjects()
        {
            ReleaseCachedRootGameObjects();

            foreach (var scene in _scenesByRuntimeId.Values)
            {
                var rootGameObjects = scene.GetRootGameObjects();
                _cachedSceneRootObjectsActive[scene] = ListPool<GameObject>.Get();
                _cachedSceneRootObjectsActive[scene].AddRange(rootGameObjects.Where(go => go.activeSelf));
                
                foreach (var go in rootGameObjects)
                {
                    go.SetActive(false);
                }
            }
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
                updatedHierarchy?.Invoke(new HierarchyForceRebuild());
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
                    ForgetGameObjectHierarchy(rootGameObject);
                    Object.DestroyImmediate(rootGameObject);
                }
            }

            if (_cachedSceneRootObjectsActive.Remove(scene, out var cachedRootObjectsActive) &&
                cachedRootObjectsActive != null)
                ListPool<GameObject>.Release(cachedRootObjectsActive);

            SceneManager.UnloadSceneAsync(scene);
            updatedHierarchy?.Invoke(new HierarchyForceRebuild());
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
                    _unresolvableComponentInstanceIds.Remove(instanceId);
                }

                RemoveIdentifierCorrespondence(GetRecordIdentifier(instanceId));
            }
        }

        public GameObject GetOrCreateGameObjectByIdentifier(GameObjectIdentifier id)
        {
            var gameObjectGuid = Ids.GetGuid(id);
            var transformGuid = Ids.GetTransformGuid(id);

            if (transformGuid == Guid.Empty)
                return null;

            var replayGoInstanceId = GetReplayInstanceId(gameObjectGuid);
            var replayTransformInstanceId = GetReplayInstanceId(transformGuid);

            if (replayGoInstanceId.HasValue)
            {
                var go = _gameObjectsByInstanceId.GetValueOrDefault(replayGoInstanceId.Value);

                if (go != null)
                {
                    if (!replayTransformInstanceId.HasValue)
                    {
                        _transformsByInstanceId[go.transform.GetInstanceID()] = go.transform;
                        TryAddIdentifierCorrespondence(transformGuid, go.transform.GetInstanceID());
                    }

                    return go;
                }
            }

            if (replayTransformInstanceId.HasValue)
            {
                var t = _transformsByInstanceId.GetValueOrDefault(replayTransformInstanceId.Value);

                if (t != null)
                {
                    var go = t.gameObject;
                    _gameObjectsByInstanceId[go.GetInstanceID()] = go;
                    TryAddIdentifierCorrespondence(gameObjectGuid, go.GetInstanceID());
                    return go;
                }
            }
            
            ActivateRecordedActiveScene();

            var newGameObject = new GameObject();
            var newTransform = newGameObject.transform;
            _gameObjectsByInstanceId[newGameObject.GetInstanceID()] = newGameObject;
            _transformsByInstanceId[newTransform.GetInstanceID()] = newTransform;
            TryAddIdentifierCorrespondence(gameObjectGuid, newGameObject.GetInstanceID());
            TryAddIdentifierCorrespondence(transformGuid, newTransform.GetInstanceID());
            updatedHierarchy?.Invoke(new HierarchyCreateGameObjectEvent(id));
            return newGameObject;
        }

        public Transform GetOrCreateTransformByIdentifier(ComponentIdentifier id)
        {
            var transformGuid = Ids.GetGuid(id);
            var gameObjectGuid = Ids.GetGuid(Ids.GetGameObject(id));

            if (transformGuid == Guid.Empty)
                return null;

            var replayTransformInstanceId = GetReplayInstanceId(transformGuid);
            var replayGameObjectInstanceId = GetReplayInstanceId(gameObjectGuid);

            if (replayTransformInstanceId.HasValue)
            {
                var t = _transformsByInstanceId.GetValueOrDefault(replayTransformInstanceId.Value);

                if (t != null)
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
                    var t = go.transform;
                    _transformsByInstanceId[t.GetInstanceID()] = t;
                    TryAddIdentifierCorrespondence(transformGuid, t.GetInstanceID());
                    return t;
                }
            }

            ActivateRecordedActiveScene();

            var newGameObject = new GameObject();
            var newTransform = newGameObject.transform;
            _gameObjectsByInstanceId[newGameObject.GetInstanceID()] = newGameObject;
            _transformsByInstanceId[newTransform.GetInstanceID()] = newTransform;
            TryAddIdentifierCorrespondence(transformGuid, newTransform.GetInstanceID());
            TryAddIdentifierCorrespondence(gameObjectGuid, newGameObject.GetInstanceID());
            updatedHierarchy?.Invoke(new HierarchyCreateGameObjectEvent(Ids.GetGameObject(id)));
            return newTransform;
        }

        public RectTransform GetOrCreateRectTransformByIdentifier(ComponentIdentifier id)
        {
            var transformGuid = Ids.GetGuid(id);
            var gameObjectGuid = Ids.GetGuid(Ids.GetGameObject(id));

            if (transformGuid == Guid.Empty)
                return null;

            var replayTransformInstanceId = GetReplayInstanceId(transformGuid);
            var replayGameObjectInstanceId = GetReplayInstanceId(gameObjectGuid);

            if (replayTransformInstanceId.HasValue)
            {
                var t = _transformsByInstanceId.GetValueOrDefault(replayTransformInstanceId.Value) as RectTransform;

                if (t != null)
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
                    if (go.transform is not RectTransform rectTransform)
                    {
                        var prevLocalPosition = go.transform.localPosition;
                        var prevLocalRotation = go.transform.localRotation;
                        var prevLocalScale = go.transform.localScale;
                        rectTransform = go.AddComponent<RectTransform>();
                        rectTransform.localPosition = prevLocalPosition;
                        rectTransform.localRotation = prevLocalRotation;
                        rectTransform.localScale = prevLocalScale;
                    }

                    _transformsByInstanceId[rectTransform.GetInstanceID()] = rectTransform;
                    TryAddIdentifierCorrespondence(transformGuid, rectTransform.GetInstanceID());
                    return rectTransform;
                }
            }

            ActivateRecordedActiveScene();

            var newGameObject = new GameObject();
            var newTransform = newGameObject.AddComponent<RectTransform>();
            _gameObjectsByInstanceId[newGameObject.GetInstanceID()] = newGameObject;
            _transformsByInstanceId[newTransform.GetInstanceID()] = newTransform;
            TryAddIdentifierCorrespondence(transformGuid, newTransform.GetInstanceID());
            TryAddIdentifierCorrespondence(gameObjectGuid, newGameObject.GetInstanceID());
            updatedHierarchy?.Invoke(new HierarchyCreateGameObjectEvent(Ids.GetGameObject(id)));
            return newTransform;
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
            _runtimeAssets[Ids.GetGuid(id)] = asset;
        }

        public void RemoveRuntimeAsset(AssetIdentifier id)
        {
            _runtimeAssets.Remove(Ids.GetGuid(id));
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
                        _componentByInstanceId[replayComponentInstanceId.Value] = knownComponent;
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
                updatedHierarchy?.Invoke(new HierarchyForceRebuild());
            }
        }

        // New objects are created in the active scene: the recorded one when known, until their update gives theirs.
        private void ActivateRecordedActiveScene()
        {
            var scene = GetRecordedActiveScene();
            if (scene.IsValid())
                SceneManager.SetActiveScene(scene);
        }
        
        public bool TryDestroyGameObjectByIdentifier(GameObjectIdentifier id)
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
                if (t == null) return true;
                go = t.gameObject;
            }

            if (go != null)
            {
                updatedHierarchy?.Invoke(new HierarchyDestroyGameObjectEvent(id));

                // Inactive descendants are destroyed too, so their mappings must go with them.
                ForgetGameObjectHierarchy(go);
                Object.DestroyImmediate(go);
            }

            RemoveIdentifierCorrespondence(gameObjectGuid);
            RemoveIdentifierCorrespondence(transformGuid);
            return true;
        }

        public bool TryDestroyComponentByIdentifier(ComponentIdentifier identifier)
        {
            var guid = Ids.GetGuid(identifier);
            var componentReplayInstanceId = GetReplayInstanceId(guid);

            if (componentReplayInstanceId.HasValue)
            {
                var component = _componentByInstanceId.GetValueOrDefault(componentReplayInstanceId.Value);

                RemoveIdentifierCorrespondence(guid);
                if (component != null)
                {
                    _componentByInstanceId.Remove(component.GetInstanceID());
                    Object.DestroyImmediate(component);
                }

                return true;
            }

            // Make sure to create a new list to avoid concurrent modification
            var componentsEntriesToRemove = _componentByInstanceId.Where(pair => pair.Value == null).ToList();

            foreach (var entry in componentsEntriesToRemove)
            {
                _componentByInstanceId.Remove(entry.Key);
            }

            return false;
        }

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
            if (recordIdentifier == Guid.Empty)
                return false;

            var result = true;

            if (_idMap.TryGetValue(recordIdentifier, out var instanceId))
            {
                result = _invertIdMap.Remove(instanceId);
            }

            result = result && _idMap.Remove(recordIdentifier);

            return result;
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

            return _idMap.TryAdd(guid, replayAsset.GetInstanceID()) &&
                   _invertIdMap.TryAdd(replayAsset.GetInstanceID(), guid);
        }

        public bool IsActive()
        {
            return _active;
        }

    }
}