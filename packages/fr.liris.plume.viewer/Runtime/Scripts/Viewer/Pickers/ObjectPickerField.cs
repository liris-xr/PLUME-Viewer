using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.Viewer.Pickers
{
    /// <summary>Whether a picker field references the picked GameObjects or one of their components.</summary>
    public enum ObjectReference
    {
        GameObject,

        /// <summary>The first component of the required types, or of any type when none is required.</summary>
        Component
    }

    /// <summary>
    /// Field referencing recorded objects, shown by name. They are chosen in a searchable list of the record's objects,
    /// by clicking them in the preview, or pasted (Ctrl+V) from copied references. A single reference shows inline,
    /// like an object field; several in a list, like an array in the Unity inspector. Its value is the GUIDs of the
    /// references, separated by commas. Objects can also be dropped on it, e.g. dragged from the hierarchy.
    /// </summary>
    public class ObjectPickerField : BaseField<string>, IDropTarget
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<ObjectPickerField, UxmlTraits>
        {
        }

        public new class UxmlTraits : BaseFieldTraits<string, UxmlStringAttributeDescription>
        {
            private readonly UxmlBoolAttributeDescription _multiple = new() { name = "multiple" };
            private readonly UxmlEnumAttributeDescription<ObjectReference> _reference = new() { name = "reference" };
            private readonly UxmlStringAttributeDescription _emptyText = new()
                { name = "empty-text", defaultValue = "None" };

            private readonly UxmlStringAttributeDescription _requiredComponents = new()
                { name = "required-components" };

            public override void Init(VisualElement ve, IUxmlAttributes bag, CreationContext cc)
            {
                base.Init(ve, bag, cc);
                var field = (ObjectPickerField)ve;
                field.Reference = _reference.GetValueFromBag(bag, cc);
                field.EmptyText = _emptyText.GetValueFromBag(bag, cc);
                field.RequiredComponents = _requiredComponents.GetValueFromBag(bag, cc)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(type => type.Trim()).ToArray();
                field.Multiple = _multiple.GetValueFromBag(bag, cc);
            }
        }

        private const string StyleSheetPath = "UI/Styles/picker";

        public bool Multiple
        {
            get => _list != null;
            set
            {
                if (value != Multiple)
                    BuildLayout(value);
            }
        }

        public ObjectReference Reference { get; set; }

        /// <summary>Shown when nothing is referenced, e.g. "All" when an empty field means no restriction.</summary>
        public string EmptyText
        {
            get => _emptyText;
            set
            {
                _emptyText = value;
                Refresh();
            }
        }

        /// <summary>Objects offered. Set by <see cref="RequiredComponents"/>; can be narrowed with
        /// <see cref="ObjectConstraint.And"/>.</summary>
        public ObjectConstraint Constraint { get; set; }

        /// <summary>Recorded component types of which the objects offered have one, e.g. "XRBaseInteractor".</summary>
        public string[] RequiredComponents
        {
            get => _requiredComponents;
            set
            {
                _requiredComponents = value ?? Array.Empty<string>();
                Constraint = _requiredComponents.Length > 0
                    ? ObjectConstraint.WithAnyComponent(_requiredComponents)
                    : null;
            }
        }

        /// <summary>
        /// Objects referenced once the record is indexed, unless references were set before. Typically a default of
        /// the analysis, which most records do not have.
        /// </summary>
        public ObjectHint Hint
        {
            get => _hint;
            set
            {
                _hint = value;
                Refresh();
            }
        }

        public IReadOnlyList<Guid> References => _references;

        private readonly List<Guid> _references = new();
        private string[] _requiredComponents = Array.Empty<string>();
        private string _emptyText = "None";
        private ObjectHint _hint;
        private bool _referencesSet;

        // Input of a single reference: box showing the entry. Of several: list, whose header is the label.
        private readonly VisualElement _input;
        private VisualElement _singleContent;
        private ListView _list;

        public ObjectPickerField() : this(null)
        {
        }

        public ObjectPickerField(string label) : base(label, new VisualElement())
        {
            _input = this.Q(className: inputUssClassName);
            styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            AddToClassList("picker-field");
            tooltip = "Ctrl+V to paste copied references";
            RegisterCallback<KeyDownEvent>(OnKeyDown);
            RegisterCallback<AttachToPanelEvent>(_ => Refresh());
            // The record may be loaded after the field is shown, e.g. a visualizer's: its hint comes with it.
            schedule.Execute(Refresh).Every(500).Until(() => ReplayObjects.IsAvailable);
            BuildLayout(false);
        }

        /// <summary>Takes the valid GUIDs of <paramref name="newValue"/>, without duplicates.</summary>
        public override void SetValueWithoutNotify(string newValue)
        {
            var references = GuidList.Parse(newValue).Distinct().ToList();
            base.SetValueWithoutNotify(GuidList.Format(references));
            _references.Clear();
            _references.AddRange(references);
            Refresh();
        }

        private void BuildLayout(bool multiple)
        {
            _input.Clear();
            _singleContent = null;
            _list = null;
            EnableInClassList("picker-field--multiple", multiple);
            labelElement.style.display = multiple ? DisplayStyle.None : DisplayStyle.Flex;

            if (multiple)
            {
                _list = new ListView(_references, 20, MakeEntry, (entry, index) => BindEntry(entry, _references[index]))
                {
                    showFoldoutHeader = true,
                    showAddRemoveFooter = true,
                    showBoundCollectionSize = false,
                    selectionType = SelectionType.None
                };
                _input.Add(_list);

                // The add button opens the window rather than adding a default entry; entries are removed with
                // their own button.
                var footer = _list.Q("unity-list-view__footer");
                footer.Q<Button>("unity-list-view__add-button").clickable = new Clickable(OpenWindow);
                footer.Q<Button>("unity-list-view__add-button").tooltip = "Choose objects";
                footer.Q<Button>("unity-list-view__remove-button").style.display = DisplayStyle.None;
                footer.Insert(0, MakePickButton());
            }
            else
            {
                // Like Unity's object fields: a click shows the object, the target opens the selector.
                var box = new VisualElement { tooltip = "Click to show in the hierarchy · Ctrl+V to paste a reference" };
                box.AddToClassList("picker-field__box");
                box.RegisterCallback<ClickEvent>(_ =>
                {
                    if (_references.Count > 0)
                        Reveal(_references[0]);
                    else
                        OpenWindow();
                });
                _input.Add(box);

                _singleContent = new VisualElement();
                _singleContent.AddToClassList("picker-field__content");
                box.Add(_singleContent);

                var browseButton = new VisualElement { tooltip = "Choose an object" };
                browseButton.AddToClassList("picker-field__browse");
                browseButton.RegisterCallback<ClickEvent>(evt =>
                {
                    OpenWindow();
                    evt.StopPropagation();
                });
                box.Add(browseButton);
                _input.Add(MakePickButton());
            }

            Refresh();
        }

        private Button MakePickButton()
        {
            var button = new Button(StartPreviewPick) { tooltip = "Pick in the viewport" };
            button.AddToClassList("picker-field__pick");
            return button;
        }

        private void OpenWindow()
        {
            if (!ReplayObjects.IsAvailable)
                return;

            var catalog = ReplayObjects.Catalog;
            ObjectPickerWindow.Show(panel.visualTree, catalog, ReplayObjects.CurrentName,
                () => ReplayObjects.CurrentTime,
                new ObjectPickerRequest
                {
                    Title = Title,
                    Multiple = Multiple,
                    // Exactly what the field references, e.g. the Transforms and not their GameObjects, whatever the
                    // filters set in the window.
                    Constraint = new ObjectConstraint(entity =>
                        (Constraint == null || Constraint.Accepts(entity)) && ToReference(entity) == entity.Guid),
                    Selection = _references,
                    Confirmed = picked => SetReferences(picked.Select(ToReference).Where(guid => guid.HasValue)
                        .Select(guid => guid.Value))
                });
        }

        private void StartPreviewPick()
        {
            var preview = ReplayObjects.ActivePreview;

            if (!ReplayObjects.IsAvailable || preview == null)
                return;

            PreviewPickSession.Start(preview, Constraint, picked =>
            {
                if (ToReference(picked) is { } reference)
                    SetReferences(Multiple ? _references.Append(reference) : new[] { reference });
            }, Multiple);
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (!evt.actionKey || evt.keyCode != KeyCode.V)
                return;

            var pasted = GuidList.Parse(GUIUtility.systemCopyBuffer);

            if (pasted.Count > 0)
                SetReferences(Multiple ? _references.Concat(pasted) : pasted.Take(1));

            evt.StopPropagation();
        }

        /// <summary>A dragged <see cref="RecordEntity"/>, or list of them, of which the field can reference one, like
        /// a pick.</summary>
        public bool CanAccept(object payload)
        {
            return enabledInHierarchy && AcceptedReferences(payload).Any();
        }

        /// <summary>References the dragged entities it can: all of them for a field of several references, the first
        /// one otherwise.</summary>
        public void Accept(object payload)
        {
            var references = AcceptedReferences(payload).ToList();

            if (references.Count > 0)
                SetReferences(Multiple ? _references.Concat(references) : references.Take(1));
        }

        private IEnumerable<Guid> AcceptedReferences(object payload)
        {
            var entities = payload switch
            {
                RecordEntity entity => new[] { entity },
                IReadOnlyList<RecordEntity> list => list,
                _ => Array.Empty<RecordEntity>()
            };

            // A field of GameObjects takes the GameObject of a component, whatever the component.
            return entities
                .Where(entity => Constraint == null || Constraint.Accepts(
                    Reference == ObjectReference.GameObject ? new RecordEntity(entity.GameObject) : entity))
                .Select(ToReference).Where(reference => reference != null).Select(reference => reference.Value);
        }

        // Through value, which notifies the change like any field.
        private void SetReferences(IEnumerable<Guid> references)
        {
            _referencesSet = true;
            value = GuidList.Format(references);
        }

        private string Title => (label ?? "").TrimEnd(':', ' ');

        private Guid? ToReference(RecordObjectInfo gameObject)
        {
            return ToReference(new RecordEntity(gameObject));
        }

        // What the field references, whatever was picked: the GameObject of a component, or the component of the
        // required types of a GameObject.
        private Guid? ToReference(RecordEntity entity)
        {
            if (Reference == ObjectReference.GameObject)
                return entity.GameObject.Guid;

            if (entity.Component != null)
                return entity.Guid;

            var component = entity.GameObject.Components.FirstOrDefault(c =>
                _requiredComponents.Length == 0 || _requiredComponents.Contains(c.Type));
            return component?.Guid;
        }

        // Selects the referenced GameObject (the one of a component) and shows it in the hierarchy, going first to its
        // first appearance when it does not exist at the replayed time.
        private static void Reveal(Guid reference)
        {
            if (!ReplayObjects.IsAvailable || !ReplayObjects.Catalog.IsBuilt ||
                ResolveGameObject(ReplayObjects.Catalog, reference) is not { } info)
                return;

            if (ReplayObjects.FindGameObject(info.Guid) == null && info.FirstSeenTime != ulong.MaxValue)
                ReplayObjects.JumpTo(info.FirstSeenTime);

            ViewerSelection.Reveal(info.Guid);
        }

        private static RecordObjectInfo ResolveGameObject(RecordObjectCatalog catalog, Guid reference)
        {
            if (catalog.TryGet(reference, out var info))
                return info;

            return catalog.TryGetComponent(reference, out var component) ? component.GameObject : null;
        }

        private void Refresh()
        {
            var catalog = GetBuiltCatalog();

            if (catalog != null && !_referencesSet && _hint != null)
            {
                SetReferences(_hint(catalog).Where(info => Constraint == null || Constraint.Accepts(info))
                    .Select(ToReference).Where(guid => guid.HasValue).Select(guid => guid.Value)
                    .Take(Multiple ? int.MaxValue : 1));
                return;
            }

            // Nothing can be chosen when the record has none of the required types, e.g. one misspelt: it says so.
            var noneRecorded = NoneRecorded(_requiredComponents, catalog?.ComponentTypes);

            if (_list != null)
            {
                // The list tells it is empty: only an empty text with a meaning of its own (e.g. "All") is added.
                var emptyText = noneRecorded ?? _emptyText;
                _list.headerTitle = _references.Count > 0 ? $"{Title} ({_references.Count})"
                    : emptyText != "None" ? $"{Title}: {emptyText}" : Title;
                _list.RefreshItems();
                return;
            }

            if (_singleContent == null)
                return;

            _singleContent.Clear();

            if (_references.Count == 0)
            {
                var requiredTypes = _requiredComponents.Length > 0
                    ? $" ({string.Join(" or ", _requiredComponents)})"
                    : "";
                var empty = new Label(noneRecorded ?? _emptyText + requiredTypes);
                empty.AddToClassList("picker-field__empty");
                _singleContent.Add(empty);
                return;
            }

            var entry = MakeEntry();
            BindEntry(entry, _references[0]);
            _singleContent.Add(entry);
        }

        // Null until a record is loaded and indexed, refreshing the field once it is.
        private RecordObjectCatalog GetBuiltCatalog()
        {
            if (!ReplayObjects.IsAvailable)
                return null;

            var catalog = ReplayObjects.Catalog;

            if (catalog.IsBuilt)
                return catalog;

            catalog.Built -= Refresh;
            catalog.Built += Refresh;
            return null;
        }

        private VisualElement MakeEntry()
        {
            var entry = new VisualElement();
            entry.AddToClassList("picker-field__entry");

            var icon = new VisualElement { name = "icon" };
            icon.AddToClassList("picker-field__entry-icon");
            entry.Add(icon);

            var name = new Label { name = "name" }.AsWritten();
            name.AddToClassList("picker-field__entry-name");
            entry.Add(name);

            var detail = new Label { name = "detail" }.AsWritten();
            detail.AddToClassList("picker-field__entry-detail");
            entry.Add(detail);

            var removeButton = new Button(() =>
            {
                // The entry goes away under the pointer, which never leaves it.
                PreviewHighlight.Hover.Hide();
                var removed = (Guid)entry.userData;
                SetReferences(_references.Where(guid => guid != removed));
            }) { text = "×", tooltip = "Remove" };
            removeButton.AddToClassList("picker-field__remove");
            // Not a click on the box, which would open the window.
            removeButton.RegisterCallback<ClickEvent>(evt => evt.StopPropagation());
            entry.Add(removeButton);

            // In a list, an entry shows its object; in a single field, the box does.
            if (Multiple)
                entry.RegisterCallback<ClickEvent>(_ => Reveal((Guid)entry.userData));

            // Shows which object an entry is, when it exists at the replayed time.
            entry.RegisterCallback<PointerEnterEvent>(_ => HighlightInPreview((Guid)entry.userData));
            entry.RegisterCallback<PointerLeaveEvent>(_ => PreviewHighlight.Hover.Hide());
            return entry;
        }

        private void BindEntry(VisualElement entry, Guid reference)
        {
            var catalog = GetBuiltCatalog();
            var name = entry.Q<Label>("name");
            var detail = entry.Q<Label>("detail");
            var icon = entry.Q("icon");
            entry.userData = reference;
            icon.style.backgroundImage = null;
            entry.RemoveFromClassList("picker-field__entry--missing");

            if (catalog != null && catalog.TryGet(reference, out var info))
            {
                name.text = info.Name;
                detail.text = ParentPath(info);
                entry.tooltip = info.Path;
                icon.style.backgroundImage = Icons.Load(Icons.GameObject);
            }
            else if (catalog != null && catalog.TryGetComponent(reference, out var component))
            {
                name.text = $"{component.GameObject.Name} ({component.Type})";
                detail.text = ParentPath(component.GameObject);
                entry.tooltip = $"{component.Type} of {component.GameObject.Path}";
                icon.style.backgroundImage = Icons.Load(Icons.ForComponent(component.Type));
            }
            else
            {
                name.text = catalog == null ? "Loading…" : "Missing object";
                detail.text = "";
                entry.EnableInClassList("picker-field__entry--missing", catalog != null);
                entry.tooltip = catalog == null ? "Indexing the record" : "This object is not in the record";
            }

            entry.tooltip += $"\nID: {reference:N}";
        }

        private void HighlightInPreview(Guid reference)
        {
            var preview = ReplayObjects.ActivePreview;
            var catalog = GetBuiltCatalog();

            if (preview != null && catalog != null && ResolveGameObject(catalog, reference) is { } info)
                PreviewHighlight.Hover.Show(preview, ReplayObjects.FindGameObject(info.Guid));
        }

        /// <summary>Path of the parent of an object, empty for a root.</summary>
        internal static string ParentPath(RecordObjectInfo info)
        {
            return info.Path.Length > info.Name.Length ? info.Path[..^(info.Name.Length + 1)] : "";
        }

        /// <summary>Says that the record has none of the required component types, e.g. "No Camra in this record";
        /// null when it has one, when none is required, or before the record is indexed (null types).</summary>
        internal static string NoneRecorded(string[] requiredComponents, IReadOnlyList<string> recordedTypes)
        {
            return recordedTypes != null && requiredComponents.Length > 0 &&
                   !requiredComponents.Intersect(recordedTypes).Any()
                ? $"No {string.Join(" or ", requiredComponents)} in this record"
                : null;
        }
    }
}
#pragma warning restore CS0618
