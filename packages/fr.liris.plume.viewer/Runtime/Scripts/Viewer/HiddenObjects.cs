using System;
using System.Collections.Generic;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.UI;

namespace PLUME.Viewer
{
    /// <summary>
    /// The GameObjects hidden from the viewports: those the user hid, with their children or alone, e.g. by the eye of
    /// their row in the hierarchy, like the scene visibility of the Unity editor, and those each visualizer on hid in
    /// its frame (see <see cref="Frame.Hide{T}(RecordedObject{T})"/>): a state of the viewer, not of the replay. The
    /// objects stay as they are, active and replayed, inspected, and seen by the analyses, which hide objects in their
    /// own frames; only the viewports' renders and picks leave them out, whatever draws them: renderers, terrains or UI
    /// graphics. Those the user hid are identified by their record GUID, which outlives the replayed objects, e.g.
    /// those a jump back in time replays again, and forgotten once another record is replayed.
    /// </summary>
    public static class HiddenObjects
    {
        // Whether each object the user hid is hidden with its children.
        private static readonly Dictionary<Guid, bool> Hidden = new();

        // The record they were hidden in.
        private static Record _record;

        // The GameObjects each visualizer on hid in its last frame, by instance id, its children listed.
        private static readonly Dictionary<object, HashSet<int>> HiddenByVisualizers = new();

        // The GameObjects hidden, by instance id, those the user hid among them, and what of the replay draws on them:
        // resolved again only once the objects hidden, the replay's hierarchy or its components changed.
        private static readonly HashSet<int> HiddenIds = new();
        private static readonly HashSet<int> HiddenByUserIds = new();
        private static readonly List<Renderer> HiddenRenderers = new();
        private static readonly List<Terrain> HiddenTerrains = new();
        private static readonly List<Graphic> HiddenGraphics = new();
        private static (PlayerContext Replay, int Version, int Hierarchy, int Components) _resolved;

        // The children of an object hidden, listed into the same list each time.
        private static readonly List<Transform> Children = new();

        // Made once: a predicate passed every frame.
        private static readonly Predicate<Component> IsHiddenComponent =
            component => HiddenIds.Contains(component.gameObject.GetInstanceID());

        /// <summary>Changes whenever an object is hidden or shown again.</summary>
        public static int Version { get; private set; }

        /// <summary>Raised once the user hides an object or shows it again.</summary>
        public static event Action changed;

        /// <summary>Whether the user hid the GameObject itself, not only one of its parents.</summary>
        public static bool IsHidden(PlayerContext replay, Guid gameObject) =>
            HiddenIn(replay.Record).ContainsKey(gameObject);

        /// <summary>Hides the GameObject from the viewports, with its children or alone, or shows it again.</summary>
        public static void SetHidden(PlayerContext replay, Guid gameObject, bool hidden, bool withChildren = true)
        {
            var objects = HiddenIn(replay.Record);
            var unchanged = hidden
                ? objects.TryGetValue(gameObject, out var hiddenWithChildren) && hiddenWithChildren == withChildren
                : !objects.ContainsKey(gameObject);
            if (gameObject == Guid.Empty || unchanged)
                return;

            if (hidden)
                objects[gameObject] = withChildren;
            else
                objects.Remove(gameObject);
            Version++;
            changed?.Invoke();
        }

        /// <summary>
        /// Hides the GameObjects a visualizer hid in its frame, by instance id with their children (see
        /// <see cref="Frame.Hide{T}(RecordedObject{T})"/>), in place of those it hid before, or none (null), e.g. once
        /// it is turned off. Kept as a copy: the visualizer's set may be reused for its next frame.
        /// </summary>
        /// <param name="visualizer">What identifies the visualizer, e.g. its layer.</param>
        internal static void SetHiddenBy(object visualizer, HashSet<int> gameObjects)
        {
            if (gameObjects == null)
            {
                if (HiddenByVisualizers.Remove(visualizer, out var shown) && shown.Count > 0)
                    Version++;
                return;
            }

            if (!HiddenByVisualizers.TryGetValue(visualizer, out var hidden))
                HiddenByVisualizers[visualizer] = hidden = new HashSet<int>();
            if (hidden.Count == gameObjects.Count && ContainsAll(hidden, gameObjects))
                return;

            hidden.Clear();
            AddAll(gameObjects, hidden);
            Version++;
        }

        /// <summary>Whether a parent of the GameObject, hidden by the user with its children, hides it while it isn't
        /// hidden itself.</summary>
        public static bool IsHiddenByParent(PlayerContext replay, GameObject go) =>
            Resolve(replay) && HiddenByUserIds.Contains(go.GetInstanceID()) &&
            !IsHidden(replay, replay.GetRecordIdentifier(go.GetInstanceID()));

        /// <summary>Whether a component of <paramref name="replay"/> is hidden, on a GameObject hidden or a child of
        /// one hidden with its children, as <see cref="VisibilityBuffer.Collect"/> takes it; null while none is.
        /// </summary>
        public static Predicate<Component> Of(PlayerContext replay) => Resolve(replay) ? IsHiddenComponent : null;

        /// <summary>The renderers of <paramref name="replay"/> hidden, see <see cref="Of"/>.</summary>
        internal static IReadOnlyList<Renderer> RenderersOf(PlayerContext replay)
        {
            Resolve(replay);
            return HiddenRenderers;
        }

        /// <summary>The terrains of <paramref name="replay"/> hidden, see <see cref="Of"/>.</summary>
        internal static IReadOnlyList<Terrain> TerrainsOf(PlayerContext replay)
        {
            Resolve(replay);
            return HiddenTerrains;
        }

        /// <summary>The UI graphics of <paramref name="replay"/> hidden, see <see cref="Of"/>.</summary>
        internal static IReadOnlyList<Graphic> GraphicsOf(PlayerContext replay)
        {
            Resolve(replay);
            return HiddenGraphics;
        }

        // The objects hidden in the record: those of the record replayed before are forgotten.
        private static Dictionary<Guid, bool> HiddenIn(Record record)
        {
            if (record != _record)
            {
                _record = record;
                Hidden.Clear();
                Version++;
            }

            return Hidden;
        }

        // Whether any GameObject is hidden, by the user in the replay or by a visualizer, resolved again once it may
        // have changed.
        private static bool Resolve(PlayerContext replay)
        {
            var hidden = HiddenIn(replay.Record);
            var key = (replay, Version, replay.HierarchyVersion, replay.ComponentsVersion);
            if (key == _resolved)
                return HiddenIds.Count > 0;

            _resolved = key;
            HiddenByUserIds.Clear();
            HiddenRenderers.Clear();
            HiddenTerrains.Clear();
            HiddenGraphics.Clear();
            foreach (var (guid, withChildren) in hidden)
            {
                var instanceId = replay.GetReplayInstanceId(guid);
                var go = instanceId.HasValue ? replay.FindGameObjectByInstanceId(instanceId.Value) : null;
                if (go == null)
                    continue;

                if (!withChildren)
                {
                    HiddenByUserIds.Add(go.GetInstanceID());
                    continue;
                }

                go.GetComponentsInChildren(true, Children);
                foreach (var t in Children)
                    HiddenByUserIds.Add(t.gameObject.GetInstanceID());
            }

            HiddenIds.Clear();
            AddAll(HiddenByUserIds, HiddenIds);
            foreach (var byVisualizer in HiddenByVisualizers.Values)
                AddAll(byVisualizer, HiddenIds);
            if (HiddenIds.Count == 0)
                return false;

            AddHidden(VisibilityBuffer.RenderersOf(replay), HiddenRenderers);
            AddHidden(VisibilityBuffer.TerrainsOf(replay), HiddenTerrains);
            AddHidden(VisibilityBuffer.GraphicsOf(replay), HiddenGraphics);
            return true;
        }

        // Rather than HashSet's set operations, which go through another set as an IEnumerable: a boxed enumerator.
        private static bool ContainsAll(HashSet<int> set, HashSet<int> ids)
        {
            foreach (var id in ids)
            {
                if (!set.Contains(id))
                    return false;
            }

            return true;
        }

        private static void AddAll(HashSet<int> ids, HashSet<int> set)
        {
            foreach (var id in ids)
                set.Add(id);
        }

        private static void AddHidden<T>(IReadOnlyList<T> components, List<T> hidden) where T : Component
        {
            for (var i = 0; i < components.Count; i++)
            {
                if (components[i] != null && HiddenIds.Contains(components[i].gameObject.GetInstanceID()))
                    hidden.Add(components[i]);
            }
        }
    }
}
