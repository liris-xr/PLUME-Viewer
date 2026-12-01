using System;
using System.Collections.Generic;
using System.Linq;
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
    /// like an object field; several in a list, like an array in the Unity inspector.
    /// </summary>
    public class ObjectPickerField : VisualElement
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<ObjectPickerField, UxmlTraits>
        {
        }

        public new class UxmlTraits : VisualElement.UxmlTraits
        {
            private readonly UxmlStringAttributeDescription _label = new() { name = "label" };
            private readonly UxmlBoolAttributeDescription _multiple = new() { name = "multiple" };
            private readonly UxmlEnumAttributeDescription<ObjectReference> _reference = new() { name = "reference" };
            private readonly UxmlStringAttributeDescription _emptyText = new() { name = "empty-text", defaultValue = "None" };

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
                field.Label = _label.GetValueFromBag(bag, cc);
            }
        }

        private const string StyleSheetPath = "UI/Styles/object_picker";

        /// <summary>Raised when the referenced objects change.</summary>
        public event Action<IReadOnlyList<Guid>> changed;

        public string Label
        {
            get => _label;
            set
            {
                _label = value;
                Refresh();
            }
        }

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
                Constraint = _requiredComponents.Length > 0 ? ObjectConstraint.WithAnyComponent(_requiredComponents) : null;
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

        // ReSharper disable once InconsistentNaming: named like the value of the built-in fields it replaced.
        /// <summary>GUIDs of the references, separated by commas.</summary>
        public string value
        {
            get => GuidList.Format(_references);
            set => SetReferences(GuidList.Parse(value));
        }

        private readonly List<Guid> _references = new();
        private string[] _requiredComponents = Array.Empty<string>();
        private string _label = "";
        private string _emptyText = "None";
        private ObjectHint _hint;
        private bool _referencesSet;

        // Single reference: label, box showing the entry, pick button. Several: list.
        private Label _singleLabel;
        private VisualElement _singleBox;
        private VisualElement _singleContent;
        private ListView _list;

        public ObjectPickerField()
        {
            styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            AddToClassList("object-picker-field");
            focusable = true;
            tooltip = "Ctrl+V to paste copied references";
            RegisterCallback<KeyDownEvent>(OnKeyDown);
            RegisterCallback<AttachToPanelEvent>(_ => Refresh());
            BuildLayout(false);
        }

        private void BuildLayout(bool multiple)
        {
            Clear();
            _singleLabel = null;
            _singleBox = null;
            _singleContent = null;
            _list = null;
            EnableInClassList("object-picker-field--multiple", multiple);

            if (multiple)
            {
                _list = new ListView(_references, 20, MakeEntry, (entry, index) => BindEntry(entry, _references[index]))
                {
                    showFoldoutHeader = true,
                    showAddRemoveFooter = true,
                    showBoundCollectionSize = false,
                    selectionType = SelectionType.None
                };
                Add(_list);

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
                var row = new VisualElement();
                row.AddToClassList("object-picker-field__row");
                Add(row);

                // Themed like the labels of the built-in fields, to align with them.
                _singleLabel = new Label();
                _singleLabel.AddToClassList("unity-base-field__label");
                _singleLabel.AddToClassList("object-picker-field__label");
                row.Add(_singleLabel);

                _singleBox = new VisualElement { tooltip = "Click to choose · Ctrl+V to paste a reference" };
                _singleBox.AddToClassList("object-picker-field__box");
                _singleBox.RegisterCallback<ClickEvent>(_ => OpenWindow());
                row.Add(_singleBox);

                _singleContent = new VisualElement();
                _singleContent.AddToClassList("object-picker-field__content");
                _singleBox.Add(_singleContent);

                // Like the object selector of Unity's object fields: the whole box opens it.
                var browseIcon = new VisualElement { pickingMode = PickingMode.Ignore };
                browseIcon.AddToClassList("object-picker-field__browse");
                _singleBox.Add(browseIcon);
                row.Add(MakePickButton());
            }

            Refresh();
        }

        private Button MakePickButton()
        {
            var button = new Button(StartPreviewPick) { tooltip = "Pick in the preview" };
            button.AddToClassList("object-picker-field__pick");
            return button;
        }

        private void OpenWindow()
        {
            if (!ReplayObjects.IsAvailable)
                return;

            var catalog = ReplayObjects.Catalog;
            ObjectPickerWindow.Show(panel.visualTree, catalog, ReplayObjects.IsPresent, () => ReplayObjects.CurrentTime,
                new ObjectPickerRequest
                {
                    Title = _label.TrimEnd(':', ' '),
                    Multiple = Multiple,
                    Constraint = Constraint,
                    Selection = _references.Select(reference => ResolveGameObject(catalog, reference)?.Guid ?? reference),
                    Confirmed = picked => SetReferences(picked.Select(ToReference).Where(guid => guid.HasValue)
                        .Select(guid => guid.Value))
                });
        }

        private void StartPreviewPick()
        {
            var preview = ReplayObjects.FindPreview(panel?.visualTree);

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

        private void SetReferences(IEnumerable<Guid> references)
        {
            _referencesSet = true;
            var newReferences = references.Distinct().ToList();

            if (newReferences.SequenceEqual(_references))
                return;

            _references.Clear();
            _references.AddRange(newReferences);
            Refresh();
            changed?.Invoke(_references);
        }

        private Guid? ToReference(RecordObjectInfo info)
        {
            if (Reference == ObjectReference.GameObject)
                return info.Guid;

            var component = info.Components.FirstOrDefault(c =>
                _requiredComponents.Length == 0 || _requiredComponents.Contains(c.Type));
            return component?.Guid;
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

            if (_list != null)
            {
                // The list tells it is empty: only an empty text with a meaning of its own (e.g. "All") is added.
                var title = _label.TrimEnd(':', ' ');
                _list.headerTitle = _references.Count > 0 ? $"{title} ({_references.Count})"
                    : _emptyText != "None" ? $"{title}: {_emptyText}" : title;
                _list.RefreshItems();
                return;
            }

            if (_singleContent == null)
                return;

            _singleLabel.text = _label;
            _singleContent.Clear();

            if (_references.Count == 0)
            {
                var requiredTypes = _requiredComponents.Length > 0 ? $" ({string.Join(" or ", _requiredComponents)})" : "";
                var empty = new Label(_emptyText + requiredTypes);
                empty.AddToClassList("object-picker-field__empty");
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
            entry.AddToClassList("object-picker-field__entry");

            var icon = new VisualElement { name = "icon" };
            icon.AddToClassList("object-picker-field__entry-icon");
            entry.Add(icon);

            var name = new Label { name = "name" };
            name.AddToClassList("object-picker-field__entry-name");
            entry.Add(name);

            var detail = new Label { name = "detail" };
            detail.AddToClassList("object-picker-field__entry-detail");
            entry.Add(detail);

            var removeButton = new Button(() =>
            {
                // The entry goes away under the pointer, which never leaves it.
                PreviewHighlight.Hide();
                var removed = (Guid)entry.userData;
                SetReferences(_references.Where(guid => guid != removed));
            }) { text = "×", tooltip = "Remove" };
            removeButton.AddToClassList("object-picker-field__remove");
            // Not a click on the box, which would open the window.
            removeButton.RegisterCallback<ClickEvent>(evt => evt.StopPropagation());
            entry.Add(removeButton);

            // Shows which object an entry is, when it exists at the replayed time.
            entry.RegisterCallback<PointerEnterEvent>(_ => HighlightInPreview((Guid)entry.userData));
            entry.RegisterCallback<PointerLeaveEvent>(_ => PreviewHighlight.Hide());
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
            entry.RemoveFromClassList("object-picker-field__entry--missing");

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
                entry.EnableInClassList("object-picker-field__entry--missing", catalog != null);
                entry.tooltip = catalog == null ? "Indexing the record" : "This object is not in the record";
            }

            entry.tooltip += $"\nID: {reference:N}";
        }

        private void HighlightInPreview(Guid reference)
        {
            var preview = ReplayObjects.FindPreview(panel?.visualTree);
            var catalog = GetBuiltCatalog();

            if (preview != null && catalog != null && ResolveGameObject(catalog, reference) is { } info)
                PreviewHighlight.Show(preview, ReplayObjects.FindGameObject(info.Guid));
        }

        /// <summary>Path of the parent of an object, empty for a root.</summary>
        internal static string ParentPath(RecordObjectInfo info)
        {
            return info.Path.Length > info.Name.Length ? info.Path[..^(info.Name.Length + 1)] : "";
        }
    }
}
#pragma warning restore CS0618
