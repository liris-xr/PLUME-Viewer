using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Pickers
{
    /// <summary>What an <see cref="ObjectPickerWindow"/> asks the user to pick.</summary>
    public sealed class ObjectPickerRequest
    {
        public string Title = "Select object";
        public bool Multiple;

        /// <summary>GameObjects and components not accepted are never offered. Null to offer all of them.</summary>
        public ObjectConstraint Constraint;

        /// <summary>GUIDs of the GameObjects and components selected when the window opens.</summary>
        public IEnumerable<Guid> Selection = Array.Empty<Guid>();

        public Action<IReadOnlyList<RecordEntity>> Confirmed;
    }

    /// <summary>
    /// A <see cref="PickerWindow{T}"/> of the GameObjects of the record and their components, those of the current
    /// frame or all of them.
    /// </summary>
    public static class ObjectPickerWindow
    {
        /// <summary>Opens the window over <paramref name="root"/>, the root of the panel.</summary>
        /// <param name="currentName">Name of the GameObject of a GUID at the replayed time, null when it does not
        /// exist then.</param>
        /// <param name="currentTime">The replayed time, refiltering the present objects when it changes.</param>
        public static void Show(VisualElement root, RecordObjectCatalog catalog, Func<Guid, string> currentName,
            Func<ulong> currentTime, ObjectPickerRequest request)
        {
            var presentOnly = true;
            List<RecordEntity> offered = null;

            // An object is identified by its GUID, whatever its names: at the current time, the name it has then; over
            // the whole record, every name it had, in order. A component goes by the name of its GameObject, like in
            // Unity.
            string DisplayedName(RecordEntity entity)
            {
                var go = entity.GameObject;

                if (presentOnly)
                    return currentName(go.Guid) ?? go.Name;

                return go.Names.Count > 1 ? string.Join(" → ", go.Names) : go.Name;
            }


            var nameColumn = new PickerColumn<RecordEntity>
            {
                Title = "Name", WholeRecordTitle = "Name(s)", Width = 190, Text = DisplayedName,
                Values = e => e.GameObject.Names.Append(currentName(e.GameObject.Guid) ?? e.GameObject.Name),
                SortKey = DisplayedName
            };

            PickerWindow<RecordEntity>.Show(root, new PickerRequest<RecordEntity>
            {
                Title = request.Title,
                Multiple = request.Multiple,
                Items = () => offered ??= catalog.Entities
                    .Where(entity => request.Constraint == null || request.Constraint.Accepts(entity)).ToList(),
                IsReady = () => catalog.IsBuilt,
                Key = entity => entity.Guid.ToString("N"),
                Columns = new[]
                {
                    nameColumn,
                    new PickerColumn<RecordEntity>
                    {
                        Title = "Type", Width = 130, Text = e => e.Type, Icon = TypeIcon,
                        Values = e => new[] { e.Type }, OfferValues = true, SortKey = e => e.Type
                    },
                    new PickerColumn<RecordEntity>
                    {
                        Title = "Parent", Width = 200, Stretch = true, Text = Parent,
                        Values = e => new[] { Parent(e) }, SortKey = e => e.GameObject.Path
                    },
                    new PickerColumn<RecordEntity>
                    {
                        Title = "Scene", Width = 90, Text = e => e.GameObject.SceneName ?? "",
                        Values = e => new[] { e.GameObject.SceneName ?? "" }, OfferValues = true,
                        SortKey = e => e.GameObject.SceneName ?? ""
                    },
                    new PickerColumn<RecordEntity>
                    {
                        Title = "Lifetime", Width = 175,
                        Text = e => $"{FormatTime(e.GameObject.FirstSeenTime)} – {FormatTime(e.GameObject.LastSeenTime)}",
                        Lifespan = e => TimeRange.FromNanoseconds(e.GameObject.FirstSeenTime, e.GameObject.LastSeenTime),
                        SortKey = e => e.GameObject.FirstSeenTime
                    }
                },
                Tooltip = entity => $"{entity.Type} of {entity.GameObject.Path}\n" +
                                    $"Names: {string.Join(", ", entity.GameObject.Names)}\nID: {entity.Guid:N}",
                IsPresent = entity => currentName(entity.GameObject.Guid) != null,
                ScopeChanged = present => presentOnly = present,
                CurrentTime = currentTime,
                // The latest disappearance is the end of the record, for the objects living until then.
                Duration = () => catalog.IsBuilt && catalog.Objects.Count > 0
                    ? TimeRange.ToSeconds(catalog.Objects.Max(info => info.LastSeenTime))
                    : 0,
                EmptyText = "No object to choose from",
                Selection = request.Selection.Select(guid => guid.ToString("N")),
                Confirmed = picked => request.Confirmed?.Invoke(picked)
            });
        }

        private static string TypeIcon(RecordEntity entity)
        {
            return entity.Component != null ? Icons.ForComponent(entity.Component.Type) : Icons.GameObject;
        }

        // What contains the entity: the parent of a GameObject, the GameObject of a component.
        private static string Parent(RecordEntity entity)
        {
            return entity.Component != null ? entity.GameObject.Path : ObjectPickerField.ParentPath(entity.GameObject);
        }

        internal static string FormatTime(ulong nanoseconds)
        {
            return TimeSpan.FromMilliseconds(nanoseconds / 1_000_000.0).ToString(@"hh\:mm\:ss");
        }
    }
}
