using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Pickers
{
    /// <summary>What an <see cref="ObjectPickerWindow"/> asks the user to pick.</summary>
    public sealed class ObjectPickerRequest
    {
        public string Title = "Select object";
        public bool Multiple;

        /// <summary>Objects not accepted are never offered. Null to offer every object.</summary>
        public ObjectConstraint Constraint;

        /// <summary>GUIDs of the GameObjects selected when the window opens.</summary>
        public IEnumerable<Guid> Selection = Array.Empty<Guid>();

        public Action<IReadOnlyList<RecordObjectInfo>> Confirmed;
    }

    /// <summary>
    /// Modal window listing the objects of the record, those of the current frame or all of them, filtered by
    /// a search on their name, path or GUID, by scene and by component. Only the visible rows are bound, so that it
    /// stays responsive with large scenes.
    /// </summary>
    public sealed class ObjectPickerWindow : VisualElement
    {
        private const string StyleSheetPath = "UI/Styles/object_picker";
        private const string AllScenes = "All scenes";
        private const string AnyComponent = "Any component";

        private readonly RecordObjectCatalog _catalog;
        private readonly Func<Guid, string> _currentName;
        private readonly Func<ulong> _currentTime;
        private readonly ObjectPickerRequest _request;

        // Kept apart from the list's, which only knows the objects shown by the current filters.
        private readonly HashSet<Guid> _selection;
        private readonly List<RecordObjectInfo> _shown = new();

        private readonly SearchFieldElement _search;
        private readonly Button _presentScopeButton;
        private readonly Button _recordScopeButton;
        private readonly DropdownField _scene;
        private readonly DropdownField _component;
        private readonly MultiColumnListView _list;
        private readonly Label _status;
        private readonly Button _confirm;

        private bool _presentOnly = true;
        private ulong _filteredTime;

        /// <summary>Opens the window over <paramref name="root"/>, the root of the panel.</summary>
        /// <param name="currentName">Name of the GameObject of a GUID at the replayed time, null when it does not
        /// exist then.</param>
        /// <param name="currentTime">The replayed time, refiltering the present objects when it changes.</param>
        public static void Show(VisualElement root, RecordObjectCatalog catalog, Func<Guid, string> currentName,
            Func<ulong> currentTime, ObjectPickerRequest request)
        {
            var window = new ObjectPickerWindow(catalog, currentName, currentTime, request);
            root.Add(window);
            window._search.Focus();
        }

        private ObjectPickerWindow(RecordObjectCatalog catalog, Func<Guid, string> currentName,
            Func<ulong> currentTime, ObjectPickerRequest request)
        {
            _catalog = catalog;
            _currentName = currentName;
            _currentTime = currentTime;
            _request = request;
            _selection = new HashSet<Guid>(request.Selection);

            styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            AddToClassList("object-picker");
            focusable = true;

            var dialog = new VisualElement();
            dialog.AddToClassList("object-picker__dialog");
            Add(dialog);

            var header = new VisualElement();
            header.AddToClassList("object-picker__header");
            header.Add(new Label(request.Title) { name = "title" });
            var closeButton = new Button(Close) { text = "✕", tooltip = "Cancel (Esc)" };
            closeButton.AddToClassList("object-picker__close");
            header.Add(closeButton);
            dialog.Add(header);

            var hint = new Label(
                (request.Multiple ? "Ctrl/Shift+click to select several. " : "Double-click to select. ") +
                                 (request.Constraint != null
                                     ? $"Only objects {request.Constraint.Description} are listed."
                                     : ""));
            hint.AddToClassList("object-picker__hint");
            dialog.Add(hint);

            _search = new SearchFieldElement
                { Placeholder = "Search by name, path or ID · t:Camera · tag:Player" };
            _search.AddToClassList("object-picker__search");
            _search.RegisterValueChangedCallback(_ => Refilter());
            dialog.Add(_search);

            var filters = new VisualElement();
            filters.AddToClassList("object-picker__filters");
            var scope = new VisualElement();
            scope.AddToClassList("object-picker__scope");
            _presentScopeButton = new Button(() => SetPresentOnly(true))
                { text = "Current frame", tooltip = "Objects existing at the current frame, updated while playing" };
            _recordScopeButton = new Button(() => SetPresentOnly(false))
                { text = "Whole record", tooltip = "Objects existing at any time, e.g. appearing later" };
            scope.Add(_presentScopeButton);
            scope.Add(_recordScopeButton);
            _scene = new DropdownField(new List<string> { AllScenes }, 0);
            _scene.RegisterValueChangedCallback(_ => Refilter());
            _component = new DropdownField(new List<string> { AnyComponent }, 0);
            _component.RegisterValueChangedCallback(_ => Refilter());
            filters.Add(scope);
            filters.Add(_scene);
            filters.Add(_component);
            dialog.Add(filters);

            _list = new MultiColumnListView
            {
                itemsSource = _shown,
                fixedItemHeight = 22,
                selectionType = request.Multiple ? SelectionType.Multiple : SelectionType.Single,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly
            };
            _list.columns.Add(MakeColumn("Name", 200, DisplayedName, "object-picker__cell--name", MainIcon));
            _list.columns.Add(MakeColumn("Parent", 260, ObjectPickerField.ParentPath));
            _list.columns.Add(MakeColumn("Scene", 110, info => info.SceneName ?? ""));
            _list.columns.Add(MakeColumn("Exists", 130,
                info => $"{FormatTime(info.FirstSeenTime)} – {FormatTime(info.LastSeenTime)}"));
            _list.selectionChanged += _ => OnListSelectionChanged();
            _list.itemsChosen += _ => Confirm();
            _list.AddToClassList("object-picker__list");
            dialog.Add(_list);

            var footer = new VisualElement();
            footer.AddToClassList("object-picker__footer");
            _status = new Label();
            _status.AddToClassList("object-picker__status");
            footer.Add(_status);

            if (request.Multiple)
            {
                footer.Add(new Button(() => _list.SetSelection(Enumerable.Range(0, _shown.Count)))
                    { text = "Select all shown" });
                footer.Add(new Button(ClearSelection) { text = "Clear" });
            }

            footer.Add(new Button(Close) { text = "Cancel" });
            _confirm = new Button(Confirm) { text = "Select" };
            _confirm.AddToClassList("object-picker__confirm");
            footer.Add(_confirm);
            dialog.Add(footer);

            RegisterCallback<KeyDownEvent>(OnKeyDown);
            // A click on the dimmed background, outside the dialog, cancels.
            RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.target == this) Close();
            });

            SetPresentOnly(true);

            if (catalog.IsBuilt)
                OnCatalogBuilt();
            else
                catalog.Built += OnCatalogBuilt;

            schedule.Execute(RefilterIfTimeChanged).Every(500);
        }

        /// <param name="icon">Resource path of the icon of a row's object, or null for a column without.</param>
        private Column MakeColumn(string title, float width, Func<RecordObjectInfo, string> text,
            string cellClass = null, Func<RecordObjectInfo, string> icon = null)
        {
            return new Column
            {
                name = title.ToLowerInvariant(),
                title = title,
                width = width,
                stretchable = true,
                makeCell = () =>
                {
                    var cell = new Label();
                    cell.AddToClassList("object-picker__cell");

                    if (cellClass != null)
                        cell.AddToClassList(cellClass);

                    cell.EnableInClassList("object-picker__cell--icon", icon != null);
                    return cell;
                },
                bindCell = (cell, index) =>
                {
                    var info = _shown[index];
                    var label = (Label)cell;
                    label.text = text(info);

                    if (icon != null)
                        label.style.backgroundImage = Icons.Load(icon(info));

                    // Shown in the whole record scope only: dimmed while not existing at the current time.
                    label.EnableInClassList("object-picker__cell--absent", !_presentOnly && !IsPresent(info));
                    label.tooltip = $"{info.Path}\nNames: {string.Join(", ", info.Names)}\nID: {info.Guid:N}" +
                                    "\nComponents: " + (info.Components.Count == 0
                        ? "none"
                        : string.Join(", ", info.Components.Select(c => c.Type)));
                }
            };
        }

        // What the object is for, like the icon of the Unity hierarchy: its first component, Transform excepted.
        private static string MainIcon(RecordObjectInfo info)
        {
            return info.Components.Count > 0 ? Icons.ForComponent(info.Components[0].Type) : Icons.GameObject;
        }

        private void OnCatalogBuilt()
        {
            _catalog.Built -= OnCatalogBuilt;
            _scene.choices = new List<string> { AllScenes }.Concat(_catalog.SceneNames).ToList();
            _component.choices = new List<string> { AnyComponent }.Concat(_catalog.ComponentTypes).ToList();
            Refilter();
        }

        private bool IsPresent(RecordObjectInfo info)
        {
            return _currentName(info.Guid) != null;
        }

        // An object is identified by its GUID, whatever its names: at the current time, the name it has then; over the
        // whole record, every name it had, in order.
        private string DisplayedName(RecordObjectInfo info)
        {
            if (_presentOnly)
                return _currentName(info.Guid) ?? info.Name;

            return info.Names.Count > 1 ? string.Join(" → ", info.Names) : info.Name;
        }

        private void SetPresentOnly(bool presentOnly)
        {
            _presentOnly = presentOnly;
            _list.columns[0].title = presentOnly ? "Name" : "Name(s)";
            _presentScopeButton.EnableInClassList("object-picker__scope-button--selected", presentOnly);
            _recordScopeButton.EnableInClassList("object-picker__scope-button--selected", !presentOnly);
            Refilter();
        }

        // Presence changes with the replayed time, shown in both scopes.
        private void RefilterIfTimeChanged()
        {
            if (_currentTime() != _filteredTime)
                Refilter();
        }

        private void Refilter()
        {
            _filteredTime = _currentTime();
            _shown.Clear();

            if (_catalog.IsBuilt)
            {
                var query = ObjectQuery.Parse(_search.value);
                var scene = _scene.index > 0 ? _scene.value : null;
                var component = _component.index > 0 ? _component.value : null;

                foreach (var info in _catalog.Objects)
                {
                    if ((_request.Constraint == null || _request.Constraint.Accepts(info)) &&
                        (scene == null || info.SceneName == scene) &&
                        (component == null || info.HasComponent(component)) &&
                        (!_presentOnly || IsPresent(info)) &&
                        query.Matches(info, _presentOnly ? _currentName(info.Guid) : null))
                        _shown.Add(info);
                }
            }

            _list.RefreshItems();
            _list.SetSelectionWithoutNotify(Enumerable.Range(0, _shown.Count)
                .Where(index => _selection.Contains(_shown[index].Guid)));
            RefreshStatus();
        }

        private void OnListSelectionChanged()
        {
            var selectedIndices = new HashSet<int>(_list.selectedIndices);

            if (!_request.Multiple)
                _selection.Clear();

            for (var index = 0; index < _shown.Count; index++)
            {
                if (selectedIndices.Contains(index))
                    _selection.Add(_shown[index].Guid);
                else
                    _selection.Remove(_shown[index].Guid);
            }

            RefreshStatus();
        }

        private void RefreshStatus()
        {
            _status.text = !_catalog.IsBuilt
                ? "Indexing the record…"
                : $"{_shown.Count} object{(_shown.Count == 1 ? "" : "s")} · {_selection.Count} selected";
            _confirm.SetEnabled(_request.Multiple || _selection.Count == 1);
        }

        private void ClearSelection()
        {
            _selection.Clear();
            _list.ClearSelection();
            RefreshStatus();
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape)
                Close();
            else if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter && _confirm.enabledSelf)
                Confirm();
            else
                return;

            evt.StopPropagation();
        }

        private void Confirm()
        {
            var picked = _catalog.Objects.Where(info => _selection.Contains(info.Guid)).ToList();
            Close();
            _request.Confirmed?.Invoke(picked);
        }

        private void Close()
        {
            _catalog.Built -= OnCatalogBuilt;
            RemoveFromHierarchy();
        }

        private static string FormatTime(ulong nanoseconds)
        {
            return TimeSpan.FromMilliseconds(nanoseconds / 1_000_000.0).ToString(@"hh\:mm\:ss");
        }
    }
}
