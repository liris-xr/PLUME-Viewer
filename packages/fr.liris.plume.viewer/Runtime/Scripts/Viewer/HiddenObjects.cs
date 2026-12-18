using System;
using System.Collections.Generic;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.UI;

namespace PLUME.Viewer
{
    /// <summary>
    /// The recorded GameObjects the user hid from the viewports, with their children or alone, e.g. by the eye of their
    /// row in the hierarchy, like the scene visibility of the Unity editor: a state of the viewer, not of the replay.
    /// The objects stay as they are, active and replayed, inspected, and seen by the analyses, which hide objects in
    /// their own frames (see <see cref="Frame.Hide{T}(RecordedObject{T})"/>); only the viewports' renders and picks
    /// leave them out, whatever draws them: renderers, terrains or UI graphics. Identified by their record GUID, which
    /// outlives the replayed objects, e.g. those a jump back in time replays again; forgotten once another record is
    /// replayed.
    /// </summary>
    public static class HiddenObjects
    {
        // Whether each object is hidden with its children.
        private static readonly Dictionary<Guid, bool> Hidden = new();

        // The record they were hidden in.
        private static Record _record;

        // The GameObjects hidden, by instance id, and what of the replay draws on them: resolved again only once the
        // objects hidden, the replay's hierarchy or its components changed.
        private static readonly HashSet<int> HiddenIds = new();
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

        /// <summary>Raised once an object is hidden or shown again.</summary>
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

        /// <summary>Whether a parent of the GameObject, hidden with its children, hides it while it isn't hidden
        /// itself.</summary>
        public static bool IsHiddenByParent(PlayerContext replay, GameObject go) =>
            Resolve(replay) && HiddenIds.Contains(go.GetInstanceID()) &&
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
                    HiddenIds.Add(go.GetInstanceID());
                    continue;
                }

                go.GetComponentsInChildren(true, Children);
                foreach (var t in Children)
                    HiddenIds.Add(t.gameObject.GetInstanceID());
            }

            if (HiddenIds.Count == 0)
                return false;

            AddHidden(VisibilityBuffer.RenderersOf(replay), HiddenRenderers);
            AddHidden(VisibilityBuffer.TerrainsOf(replay), HiddenTerrains);
            AddHidden(VisibilityBuffer.GraphicsOf(replay), HiddenGraphics);
            return true;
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
