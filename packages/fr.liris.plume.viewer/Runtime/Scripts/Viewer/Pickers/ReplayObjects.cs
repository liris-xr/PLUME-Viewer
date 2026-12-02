using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// The objects of the main replay as the pickers see them: the only place they depend on the player.
    /// </summary>
    public static class ReplayObjects
    {
        private static Player.Player Player => PLUME.Viewer.Player.Player.Instance;

        /// <summary>Whether a record is loaded and replayed.</summary>
        public static bool IsAvailable =>
            Player != null && Player.Record != null && Player.GetMainPlayerContext() != null;

        public static Record Record => Player.Record;

        public static RecordObjectCatalog Catalog => RecordObjectCatalog.For(Player.Record);

        // Read by windows that may outlive the replay, e.g. when the viewer quits.
        public static ulong CurrentTime => IsAvailable ? Player.GetCurrentPlayTimeInNanoseconds() : 0;

        /// <summary>The element showing the preview camera's render, or null.</summary>
        public static VisualElement FindPreview(VisualElement panelRoot)
        {
            return panelRoot?.Q("preview-container")?.Q("render");
        }

        /// <summary>
        /// Name at the replayed time of the GameObject of <paramref name="guid"/>, or null when it does not exist then.
        /// </summary>
        public static string CurrentName(Guid guid)
        {
            var go = IsAvailable ? FindGameObject(guid) : null;
            return go != null ? go.name : null;
        }

        /// <summary>Replayed GameObject of <paramref name="guid"/>, null when absent at the replayed time.</summary>
        public static GameObject FindGameObject(Guid guid)
        {
            var ctx = Player.GetMainPlayerContext();
            var instanceId = ctx.GetReplayInstanceId(guid);
            return instanceId.HasValue ? ctx.FindGameObjectByInstanceId(instanceId.Value) : null;
        }

        /// <summary>Record GUID of a replayed object, or <see cref="Guid.Empty"/> for one the viewer made.</summary>
        public static Guid GetRecordIdentifier(UnityEngine.Object replayed)
        {
            return Player.GetMainPlayerContext().GetRecordIdentifier(replayed.GetInstanceID());
        }

        /// <summary>Recorded tag of a replayed GameObject, or null when not recorded.</summary>
        public static string GetRecordedTag(GameObject go)
        {
            return Player.GetMainPlayerContext().GetGameObjectTag(go.GetInstanceID());
        }

        public static Camera PreviewCamera => Player.GetCurrentPreviewCamera().GetCamera();

        public static IEnumerable<Renderer> Renderers =>
            Player.GetMainPlayerContext().GetAllComponents().OfType<Renderer>();

        /// <summary>
        /// The recorded object of <paramref name="go"/>, or of its closest ancestor accepted by
        /// <paramref name="constraint"/>: clicking a part of an object picks the object. Null when there is none.
        /// </summary>
        public static RecordObjectInfo Resolve(GameObject go, ObjectConstraint constraint)
        {
            var ctx = Player.GetMainPlayerContext();
            var catalog = Catalog;

            // A level of detail stands for the object of its LOD group.
            if (go != null && go.GetComponentInParent<LODGroup>() is { } lodGroup)
                go = lodGroup.gameObject;

            for (var t = go != null ? go.transform : null; t != null; t = t.parent)
            {
                if (catalog.TryGet(ctx.GetRecordIdentifier(t.gameObject.GetInstanceID()), out var info) &&
                    (constraint == null || constraint.Accepts(info)))
                    return info;
            }

            return null;
        }
    }
}
