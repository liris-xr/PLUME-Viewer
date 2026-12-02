using System;

namespace PLUME.Viewer
{
    /// <summary>
    /// The recorded GameObject the user selected (e.g. in the hierarchy), shared by the panels showing it, like the
    /// selection of the Unity editor. Identified by its record GUID, which outlives the replayed objects.
    /// </summary>
    public static class ViewerSelection
    {
        /// <summary>GUID of the selected GameObject, or <see cref="Guid.Empty"/>.</summary>
        public static Guid GameObject { get; private set; }

        public static event Action<Guid> changed;

        public static void Select(Guid gameObject)
        {
            if (gameObject == GameObject)
                return;

            GameObject = gameObject;
            changed?.Invoke(gameObject);
        }
    }
}
