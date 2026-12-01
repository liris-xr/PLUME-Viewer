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

        /// <summary>GameObjects and components not accepted are never offered. Null to offer all of them.</summary>
        public ObjectConstraint Constraint;

        /// <summary>GUIDs of the GameObjects and components selected when the window opens.</summary>
        public IEnumerable<Guid> Selection = Array.Empty<Guid>();

        public Action<IReadOnlyList<RecordEntity>> Confirmed;
    }

    /// <summary>
    /// Modal window listing the GameObjects of the record and their components, those of the current frame or all of
    /// them, in columns that are sorted by clicking their header and filtered with the funnel of their header. Only
    /// the visible rows are bound, so that it stays responsive with large scenes.
    /// </summary>
    public sealed class ObjectPickerWindow : VisualElement
    {
        /// <summary>A column of the list, filtered on its values or its time span, and sorted on its key.</summary>
        private sealed class ObjectColumn
        {
            public string Title;
            public float Width;
            public Func<RecordEntity, string> Text;

            /// <summary>Values filtered on with a text, or null.</summary>
            public Func<RecordEntity, IEnumerable<string>> Values;

            /// <summary>Whether its distinct values are offered to choose from, rather than only searched.</summary>
            public bool OfferValues;

            /// <summary>Time span filtered on, or null.</summary>
            public Func<RecordEntity, (ulong First, ulong Last)> Lifespan;

            public Func<RecordEntity, IComparable> SortKey;
            public Func<RecordEntity, string> Icon;

            public readonly ColumnFilter TextFilter = new();
            public readonly TimeSpanFilter SpanFilter = new();

            public bool HasFilter => Values != null || Lifespan != null;
            public bool IsFiltering => TextFilter.IsActive || SpanFilter.IsActive;

            public bool Accepts(RecordEntity entity)
            {
                if (TextFilter.IsActive && !TextFilter.Accepts(Values(entity)))
                    return false;

                if (!SpanFilter.IsActive)
                    return true;

                var (first, last) = Lifespan(entity);
                return SpanFilter.Accepts(first, last);
            }

            public void ClearFilter()
            {
                TextFilter.Clear();
                SpanFilter.Clear();
            }
        }

        private const string StyleSheetPath = "UI/Styles/object_picker";

        private readonly RecordObjectCatalog _catalog;
        private readonly Func<Guid, string> _currentName;
        private readonly Func<ulong> _currentTime;
        private readonly ObjectPickerRequest _request;

        // Kept apart from the list's, which only knows the objects shown by the current filters.
        private readonly HashSet<Guid> _selection;
        private readonly List<RecordEntity> _shown = new();
        private readonly ObjectColumn[] _columns;

        private readonly Button _presentScopeButton;
        private readonly Button _recordScopeButton;
        private readonly Button _clearFiltersButton;
        private readonly VisualElement _dialog;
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
                    Title = "Name", Width = 190, Text = DisplayedName,
                    Values = e => e.GameObject.Names.Append(_currentName(e.GameObject.Guid) ?? e.GameObject.Name),
                    SortKey = DisplayedName
                },
                new ObjectColumn
                {
                    Title = "Type", Width = 150, Text = e => e.Type, Icon = TypeIcon,
                    Values = e => new[] { e.Type }, OfferValues = true, SortKey = e => e.Type
                },
                new ObjectColumn
                {
                    Title = "Parent", Width = 200, Text = Parent,
                    Values = e => new[] { Parent(e) }, SortKey = e => e.GameObject.Path
                },
                new ObjectColumn
                {
                    Title = "Scene", Width = 100, Text = e => e.GameObject.SceneName ?? "",
                    Values = e => new[] { e.GameObject.SceneName ?? "" }, OfferValues = true,
                    SortKey = e => e.GameObject.SceneName ?? ""
                },
                new ObjectColumn
                {
                    Title = "Lifetime", Width = 120,
                    Text = e => $"{FormatTime(e.GameObject.FirstSeenTime)} – {FormatTime(e.GameObject.LastSeenTime)}",
                    Lifespan = e => (e.GameObject.FirstSeenTime, e.GameObject.LastSeenTime),
                    SortKey = e => e.GameObject.FirstSeenTime
                }
            };

            styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            AddToClassList("object-picker");
            focusable = true;

            var dialog = _dialog = new VisualElement();
            dialog.AddToClassList("object-picker__dialog");
            Add(dialog);

            var header = new VisualElement();
            header.AddToClassList("object-picker__header");
            header.Add(new Label(request.Title) { name = "title" });
            var closeButton = new Button(Close) { text = "✕", tooltip = "Cancel (Esc)" };
            closeButton.AddToClassList("object-picker__close");
            header.Add(closeButton);
            dialog.Add(header);

            var hint = new Label(request.Multiple ? "Ctrl/Shift+click to select several." : "Double-click to select.");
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
                    var entity = _shown[index];
                    var label = (Label)cell;
                    label.text = column.Text(entity);

                    if (column.Icon != null)
                        label.style.backgroundImage = Icons.Load(column.Icon(entity));

                    // Shown in the whole record scope only: dimmed while not existing at the current time.
                    label.EnableInClassList("object-picker__cell--absent", !_presentOnly && !IsPresent(entity));
                    label.tooltip = $"{entity.Type} of {entity.GameObject.Path}\n" +
                                    $"Names: {string.Join(", ", entity.GameObject.Names)}\nID: {entity.Guid:N}";
                }
            };
        }

        // Title, then the funnel opening the column's filter. The header itself sorts when clicked. The list may make
        // headers again, so they are found by their column rather than kept.
        private VisualElement MakeHeader(ObjectColumn column)
        {
            var header = new VisualElement { userData = column };
            header.AddToClassList("object-picker__column-header");
            header.Add(new Label(column.Title) { name = "title" });

            if (column.HasFilter)
            {
                var funnel = new Button { tooltip = $"Filter by {column.Title.ToLowerInvariant()}" };
                funnel.AddToClassList("object-picker__funnel");
                // Under the funnel's header when clicked: the list moves header content into headers of its own.
                funnel.clicked += () => OpenFilter(column, funnel.parent);
                // Not a click on the header, which would sort.
                funnel.RegisterCallback<PointerDownEvent>(evt => evt.StopPropagation());
                funnel.RegisterCallback<ClickEvent>(evt => evt.StopPropagation());
                header.Add(funnel);
            }

            RefreshHeader(header);
            return header;
        }

        private void RefreshHeaders()
        {
            _list.Query(className: "object-picker__column-header").ForEach(RefreshHeader);
        }

        private void RefreshHeader(VisualElement header)
        {
            var column = (ObjectColumn)header.userData;
            header.Q<Label>("title").text = column == _columns[0] && !_presentOnly ? "Name(s)" : column.Title;
            header.Q(className: "object-picker__funnel")
                ?.EnableInClassList("object-picker__funnel--active", column.IsFiltering);
        }

        /// <param name="anchor">Column header, the popup opening under it.</param>
        private void OpenFilter(ObjectColumn column, VisualElement anchor)
        {
            var title = column.Title.ToLowerInvariant();

            if (column.Lifespan != null)
            {
                // The latest disappearance is the end of the record, for the objects living until then.
                var duration = _catalog.IsBuilt && _catalog.Objects.Count > 0
                    ? _catalog.Objects.Max(info => info.LastSeenTime)
                    : 0;
                ColumnFilterPopup.ShowTimeSpan(_dialog, anchor, title, column.SpanFilter, duration, Refilter);
                return;
            }

            var choices = column.OfferValues && _catalog.IsBuilt
                ? _catalog.Entities.Where(e => _request.Constraint == null || _request.Constraint.Accepts(e))
                    .SelectMany(column.Values).Distinct().OrderBy(value => value).ToList()
                : null;
            ColumnFilterPopup.ShowText(_dialog, anchor, title, column.TextFilter, choices, Refilter);
        }

        private void ClearFilters()
        {
            foreach (var column in _columns)
                column.ClearFilter();

            Refilter();
        }

        private bool IsPresent(RecordEntity entity)
        {
            return _currentName(entity.GameObject.Guid) != null;
        }

        // An object is identified by its GUID, whatever its names: at the current time, the name it has then; over the
        // whole record, every name it had, in order. A component goes by the name of its GameObject, like in Unity.
        private string DisplayedName(RecordEntity entity)
        {
            var go = entity.GameObject;

            if (_presentOnly)
                return _currentName(go.Guid) ?? go.Name;

            return go.Names.Count > 1 ? string.Join(" → ", go.Names) : go.Name;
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

        private void SetPresentOnly(bool presentOnly)
        {
            _presentOnly = presentOnly;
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
                _shown.AddRange(_catalog.Entities.Where(entity =>
                    (_request.Constraint == null || _request.Constraint.Accepts(entity)) &&
                    (!_presentOnly || IsPresent(entity)) &&
                    _columns.All(column => column.Accepts(entity))));
                Sort();
            }

            RefreshHeaders();

            _clearFiltersButton.style.display =
                _columns.Any(column => column.IsFiltering) ? DisplayStyle.Flex : DisplayStyle.None;

            _list.RefreshItems();
            _list.SetSelectionWithoutNotify(Enumerable.Range(0, _shown.Count)
                .Where(index => _selection.Contains(_shown[index].Guid)));
            RefreshStatus();
        }

        // By the sorted columns, in the order they were chosen; by path otherwise, as the catalog lists them.
        private void Sort()
        {
            IOrderedEnumerable<RecordEntity> sorted = null;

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
                : $"{_shown.Count} shown · {_selection.Count} selected";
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
            var picked = _catalog.Entities.Where(entity => _selection.Contains(entity.Guid)).ToList();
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
