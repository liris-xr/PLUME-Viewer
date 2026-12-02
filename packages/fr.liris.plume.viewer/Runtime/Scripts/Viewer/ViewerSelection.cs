using System;
using System.Collections.Generic;
using System.Linq;

namespace PLUME.Viewer
{
    /// <summary>
    /// The recorded GameObjects the user selected (e.g. in the hierarchy or the preview), shared by the panels showing
    /// them, like the selection of the Unity editor. Identified by their record GUID, which outlives the replayed
    /// objects.
    /// </summary>
    public static class ViewerSelection
    {
        private static readonly List<Guid> SelectedObjects = new();

        /// <summary>The selected GameObjects, in the order they were selected.</summary>
        public static IReadOnlyList<Guid> Objects => SelectedObjects;

        /// <summary>The GameObject selected last, e.g. the one inspected, or <see cref="Guid.Empty"/>.</summary>
        public static Guid GameObject => SelectedObjects.Count > 0 ? SelectedObjects[^1] : Guid.Empty;

        /// <summary>Raised with <see cref="GameObject"/> once the selection changed.</summary>
        public static event Action<Guid> changed;

        /// <summary>Raised by <see cref="Reveal"/>, for the panels listing the object to show it.</summary>
        public static event Action<Guid> revealRequested;

        public static bool Contains(Guid gameObject)
        {
            return SelectedObjects.Contains(gameObject);
        }

        /// <summary>Selects <paramref name="gameObject"/> and shows it, e.g. in the hierarchy, like a click on a
        /// reference in the Unity editor.</summary>
        public static void Reveal(Guid gameObject)
        {
            Select(gameObject);
            revealRequested?.Invoke(gameObject);
        }

        /// <summary>Selects only <paramref name="gameObject"/>, or nothing for <see cref="Guid.Empty"/>.</summary>
        public static void Select(Guid gameObject)
        {
            Select(gameObject == Guid.Empty ? Array.Empty<Guid>() : new[] { gameObject });
        }

        public static void Select(IEnumerable<Guid> gameObjects)
        {
            var selected = gameObjects.Where(guid => guid != Guid.Empty).Distinct().ToList();

            if (selected.SequenceEqual(SelectedObjects))
                return;

            SelectedObjects.Clear();
            SelectedObjects.AddRange(selected);
            changed?.Invoke(GameObject);
        }

        /// <summary>Adds the GameObjects to the selection, the last one becoming <see cref="GameObject"/>.</summary>
        public static void Add(IEnumerable<Guid> gameObjects)
        {
            var added = gameObjects.ToList();
            Select(SelectedObjects.Where(guid => !added.Contains(guid)).Concat(added));
        }

        /// <summary>Removes the GameObject from the selection if selected, adds it otherwise, like a Ctrl+click.
        /// </summary>
        public static void Toggle(Guid gameObject)
        {
            if (Contains(gameObject))
                Select(SelectedObjects.Where(guid => guid != gameObject));
            else
                Add(new[] { gameObject });
        }
    }
}
