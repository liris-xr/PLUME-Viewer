using System;
using System.Collections.Generic;
using System.Linq;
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
    /// Modal window listing the objects of the record, those of the current frame or all of them, in columns that are
    /// sorted by clicking their header and filtered with the funnel of their header. Only the visible rows are bound,
    /// so that it stays responsive with large scenes.
    /// </summary>
    public sealed class ObjectPickerWindow : VisualElement
    {
        /// <summary>A column of the list, filtered on its values and sorted on its key.</summary>
        private sealed class ObjectColumn
        {
            public string Title;
            public float Width;
            public Func<RecordObjectInfo, string> Text;

            /// <summary>Values filtered on, or null for a column without filter.</summary>
            public Func<RecordObjectInfo, IEnumerable<string>> Values;

            /// <summary>Whether its distinct values are offered to choose from, rather than only searched.</summary>
            public bool OfferValues;

            public Func<RecordObjectInfo, IComparable> SortKey;
            public Func<RecordObjectInfo, string> Icon;

            public readonly ColumnFilter Filter = new();
            public Label TitleLabel;
            public Button FilterButton;
        }

        private const string StyleSheetPath = "UI/Styles/object_picker";

        private readonly RecordObjectCatalog _catalog;
        private readonly Func<Guid, string> _currentName;
        private readonly Func<ulong> _currentTime;
        private readonly ObjectPickerRequest _request;

        // Kept apart from the list's, which only knows the objects shown by the current filters.
        private readonly HashSet<Guid> _selection;
        private readonly List<RecordObjectInfo> _shown = new();
        private readonly ObjectColumn[] _columns;

        private readonly Button _presentScopeButton;
        private readonly Button _recordScopeButton;
        private readonly Button _clearFiltersButton;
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
            window._list.Focus();
        }

        private ObjectPickerWindow(RecordObjectCatalog catalog, Func<Guid, string> currentName,
            Func<ulong> currentTime, ObjectPickerRequest request)
        {
            _catalog = catalog;
            _currentName = currentName;
            _currentTime = currentTime;
            _request = request;
            _selection = new HashSet<Guid>(request.Selection);

            _columns = new[]
            {
                new ObjectColumn
                {
                    Title = "Name", Width = 190, Text = DisplayedName, Icon = MainIcon,
                    Values = info => info.Names.Append(_currentName(info.Guid) ?? info.Name),
                    SortKey = DisplayedName
                },
                new ObjectColumn
                {
                    Title = "Parent", Width = 200, Text = ObjectPickerField.ParentPath,
                    Values = info => new[] { ObjectPickerField.ParentPath(info) },
                    SortKey = info => info.Path
                },
                new ObjectColumn
                {
                    Title = "Scene", Width = 100, Text = info => info.SceneName ?? "",
                    Values = info => new[] { info.SceneName ?? "" }, OfferValues = true,
                    SortKey = info => info.SceneName ?? ""
                },
                new ObjectColumn
                {
                    Title = "Components", Width = 170,
                    Text = info => string.Join(", ", info.Components.Select(c => c.Type)),
                    Values = info => info.Components.Select(c => c.Type), OfferValues = true,
                    SortKey = info => string.Join(", ", info.Components.Select(c => c.Type))
                },
                new ObjectColumn
                {
                    Title = "Exists", Width = 120,
                    Text = info => $"{FormatTime(info.FirstSeenTime)} – {FormatTime(info.LastSeenTime)}",
                    SortKey = info => info.FirstSeenTime
                }
            };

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
                "Click a column header to sort, its funnel to filter. " +
                (request.Constraint != null ? $"Only objects {request.Constraint.Description} are listed." : ""));
            hint.AddToClassList("object-picker__hint");
            dialog.Add(hint);

            var toolbar = new VisualElement();
            toolbar.AddToClassList("object-picker__filters");
            var scope = new VisualElement();
            scope.AddToClassList("object-picker__scope");
            _presentScopeButton = new Button(() => SetPresentOnly(true))
                { text = "Current frame", tooltip = "Objects existing at the current frame, updated while playing" };
            _recordScopeButton = new Button(() => SetPresentOnly(false))
                { text = "Whole record", tooltip = "Objects existing at any time, e.g. appearing later" };
            scope.Add(_presentScopeButton);
            scope.Add(_recordScopeButton);
            toolbar.Add(scope);
            _clearFiltersButton = new Button(ClearFilters) { text = "Clear filters" };
            _clearFiltersButton.AddToClassList("object-picker__clear-filters");
            toolbar.Add(_clearFiltersButton);
            dialog.Add(toolbar);

            _list = new MultiColumnListView
            {
                itemsSource = _shown,
                fixedItemHeight = 22,
                selectionType = request.Multiple ? SelectionType.Multiple : SelectionType.Single,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly
            };
#pragma warning disable CS0618 // sortingEnabled kept for Unity 2022 compatibility (sortingMode is 2023.2+)
            _list.sortingEnabled = true;
#pragma warning restore CS0618

            foreach (var column in _columns)
                _list.columns.Add(MakeColumn(column));

            _list.columnSortingChanged += Refilter;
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

            if (!catalog.IsBuilt)
                catalog.Built += Refilter;

            schedule.Execute(RefilterIfTimeChanged).Every(500);
        }

        private Column MakeColumn(ObjectColumn column)
        {
            return new Column
            {
                name = column.Title,
                title = column.Title,
                width = column.Width,
                stretchable = true,
                sortable = column.SortKey != null,
                makeHeader = () => MakeHeader(column),
                makeCell = () =>
                {
                    var cell = new Label();
                    cell.AddToClassList("object-picker__cell");
                    cell.EnableInClassList("object-picker__cell--name", column == _columns[0]);
                    cell.EnableInClassList("object-picker__cell--icon", column.Icon != null);
                    return cell;
                },
                bindCell = (cell, index) =>
                {
                    var info = _shown[index];
                    var label = (Label)cell;
                    label.text = column.Text(info);

                    if (column.Icon != null)
                        label.style.backgroundImage = Icons.Load(column.Icon(info));

                    // Shown in the whole record scope only: dimmed while not existing at the current time.
                    label.EnableInClassList("object-picker__cell--absent", !_presentOnly && !IsPresent(info));
                    label.tooltip = $"{info.Path}\nNames: {string.Join(", ", info.Names)}\nID: {info.Guid:N}" +
                                    "\nComponents: " + (info.Components.Count == 0
                                        ? "none"
                                        : string.Join(", ", info.Components.Select(c => c.Type)));
                }
            };
        }

        // Title, then the funnel opening the column's filter. The header itself sorts when clicked.
        private VisualElement MakeHeader(ObjectColumn column)
        {
            var header = new VisualElement();
            header.AddToClassList("object-picker__column-header");
            column.TitleLabel = new Label(column.Title) { name = "title" };
            header.Add(column.TitleLabel);

            if (column.Values == null)
                return header;

            column.FilterButton = new Button { tooltip = $"Filter by {column.Title.ToLowerInvariant()}" };
            column.FilterButton.AddToClassList("object-picker__funnel");
            column.FilterButton.clicked += () => OpenFilter(column);
            // Not a click on the header, which would sort.
            column.FilterButton.RegisterCallback<PointerDownEvent>(evt => evt.StopPropagation());
            column.FilterButton.RegisterCallback<ClickEvent>(evt => evt.StopPropagation());
            header.Add(column.FilterButton);
            return header;
        }

        private void OpenFilter(ObjectColumn column)
        {
            var choices = column.OfferValues && _catalog.IsBuilt
                ? _catalog.Objects.Where(info => _request.Constraint == null || _request.Constraint.Accepts(info))
                    .SelectMany(column.Values).Distinct().OrderBy(value => value).ToList()
                : null;
            var anchor = column.FilterButton.parent.parent.worldBound;
            ColumnFilterPopup.Show(this, anchor, column.Title.ToLowerInvariant(), column.Filter, choices, Refilter);
        }

        private void ClearFilters()
        {
            foreach (var column in _columns)
                column.Filter.Clear();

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

        // What the object is for, like the icon of the Unity hierarchy: its first component, Transform excepted.
        private static string MainIcon(RecordObjectInfo info)
        {
            return info.Components.Count > 0 ? Icons.ForComponent(info.Components[0].Type) : Icons.GameObject;
        }

        private void SetPresentOnly(bool presentOnly)
        {
            _presentOnly = presentOnly;
            if (_columns[0].TitleLabel != null)
                _columns[0].TitleLabel.text = presentOnly ? "Name" : "Name(s)";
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
                _shown.AddRange(_catalog.Objects.Where(info =>
                    (_request.Constraint == null || _request.Constraint.Accepts(info)) &&
                    (!_presentOnly || IsPresent(info)) &&
                    _columns.All(column => !column.Filter.IsActive || column.Filter.Accepts(column.Values(info)))));
                Sort();
            }

            foreach (var column in _columns)
                column.FilterButton?.EnableInClassList("object-picker__funnel--active", column.Filter.IsActive);

            _clearFiltersButton.style.display =
                _columns.Any(column => column.Filter.IsActive) ? DisplayStyle.Flex : DisplayStyle.None;

            _list.RefreshItems();
            _list.SetSelectionWithoutNotify(Enumerable.Range(0, _shown.Count)
                .Where(index => _selection.Contains(_shown[index].Guid)));
            RefreshStatus();
        }

        // By the sorted columns, in the order they were chosen; by path otherwise, as the catalog lists them.
        private void Sort()
        {
            IOrderedEnumerable<RecordObjectInfo> sorted = null;

            foreach (var description in _list.sortedColumns)
            {
                var key = _columns.First(column => column.Title == description.columnName).SortKey;
                var descending = description.direction == SortDirection.Descending;

                sorted = sorted == null
                    ? descending ? _shown.OrderByDescending(key) : _shown.OrderBy(key)
                    : descending ? sorted.ThenByDescending(key) : sorted.ThenBy(key);
            }

            if (sorted == null)
                return;

            var ordered = sorted.ToList();
            _shown.Clear();
            _shown.AddRange(ordered);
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
            _catalog.Built -= Refilter;
            RemoveFromHierarchy();
        }

        private static string FormatTime(ulong nanoseconds)
        {
            return TimeSpan.FromMilliseconds(nanoseconds / 1_000_000.0).ToString(@"hh\:mm\:ss");
        }
    }
}
