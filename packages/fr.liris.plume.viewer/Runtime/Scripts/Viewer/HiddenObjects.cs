using System;
using System.Collections.Generic;
using PLUME.Viewer.Player;
using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>
    /// The recorded GameObjects the user hid from the viewports with their children, e.g. by the eye of their row in the
    /// hierarchy, like the scene visibility of the Unity editor: a state of the viewer, not of the replay. The objects
    /// stay as they are, active and replayed, inspected, and seen by the analyses, which hide objects in their own
    /// frames (see <see cref="Frame.Hide{T}(RecordedObject{T})"/>); only the viewports' renders and picks leave them
    /// out. Identified by their record GUID, which outlives the replayed objects, e.g. those a jump back in time
    /// replays again; forgotten once another record is replayed.
    /// </summary>
    public static class HiddenObjects
    {
        private static readonly HashSet<Guid> Hidden = new();

        // The record they were hidden in.
        private static Record _record;

        // The GameObjects hidden, by instance id, their children too, and the replayed renderers on them: resolved again
        // only once the objects hidden, the replay's hierarchy or its components changed.
        private static readonly HashSet<int> HiddenIds = new();
        private static readonly List<Renderer> HiddenRenderers = new();
        private static (PlayerContext Replay, int Version, int Hierarchy, int Components) _resolved;

        // The children of an object hidden, listed into the same list each time.
        private static readonly List<Transform> Children = new();

        // Made once: a predicate passed every frame.
        private static readonly Predicate<Component> IsHiddenComponent =
            component => HiddenIds.Contains(component.gameObject.GetInstanceID());

        /// <summary>Changes whenever an object is hidden or shown again.</summary>
        public static int Version { get; private set; }

        /// <summary>Raised once an object is hidden or shown again.</summary>
        public static event Action changed;

        /// <summary>Whether the user hid the GameObject itself, not only one of its parents.</summary>
        public static bool IsHidden(PlayerContext replay, Guid gameObject) =>
            HiddenIn(replay.Record).Contains(gameObject);

        /// <summary>Hides the GameObject and its children from the viewports, or shows it again.</summary>
        public static void SetHidden(PlayerContext replay, Guid gameObject, bool hidden)
        {
            var objects = HiddenIn(replay.Record);
            if (gameObject == Guid.Empty || (hidden ? !objects.Add(gameObject) : !objects.Remove(gameObject)))
                return;

            Version++;
            changed?.Invoke();
        }

        /// <summary>Whether a parent of the GameObject is hidden, which hides it too.</summary>
        public static bool IsHiddenByParent(PlayerContext replay, GameObject go)
        {
            var parent = go.transform.parent;
            return parent != null && Resolve(replay) && HiddenIds.Contains(parent.gameObject.GetInstanceID());
        }

        /// <summary>Whether a component of <paramref name="replay"/> is hidden, on a GameObject hidden or a child of
        /// one, as <see cref="VisibilityBuffer.Collect"/> takes it; null while none is.</summary>
        public static Predicate<Component> Of(PlayerContext replay) => Resolve(replay) ? IsHiddenComponent : null;

        /// <summary>The renderers of <paramref name="replay"/> hidden, see <see cref="Of"/>.</summary>
        internal static IReadOnlyList<Renderer> RenderersOf(PlayerContext replay)
        {
            Resolve(replay);
            return HiddenRenderers;
        }

        // The objects hidden in the record: those of the record replayed before are forgotten.
        private static HashSet<Guid> HiddenIn(Record record)
        {
            if (record != _record)
            {
                _record = record;
                Hidden.Clear();
                Version++;
            }

            return Hidden;
        }

        // Whether any GameObject of the replay is hidden, resolved again once it may have changed.
        private static bool Resolve(PlayerContext replay)
        {
            var hidden = HiddenIn(replay.Record);
            var key = (replay, Version, replay.HierarchyVersion, replay.ComponentsVersion);
            if (key == _resolved)
                return HiddenIds.Count > 0;

            _resolved = key;
            HiddenIds.Clear();
            HiddenRenderers.Clear();
            foreach (var guid in hidden)
            {
                var instanceId = replay.GetReplayInstanceId(guid);
                var go = instanceId.HasValue ? replay.FindGameObjectByInstanceId(instanceId.Value) : null;
                if (go == null)
                    continue;

                go.GetComponentsInChildren(true, Children);
                foreach (var t in Children)
                    HiddenIds.Add(t.gameObject.GetInstanceID());
            }

            if (HiddenIds.Count == 0)
                return false;

            var renderers = VisibilityBuffer.RenderersOf(replay);
            for (var i = 0; i < renderers.Count; i++)
            {
                if (renderers[i] != null && HiddenIds.Contains(renderers[i].gameObject.GetInstanceID()))
                    HiddenRenderers.Add(renderers[i]);
            }

            return true;
        }
    }
}
