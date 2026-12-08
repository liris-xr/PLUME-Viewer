using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Pickers
{
    /// <summary>A column of a <see cref="PickerWindow{T}"/>, filtered on its values or its time span, and sorted on
    /// its key.</summary>
    public sealed class PickerColumn<T>
    {
        public string Title;

        /// <summary>Title when the window shows the whole record, if different, e.g. "Name(s)".</summary>
        public string WholeRecordTitle;

        public float Width = 120;

        /// <summary>Whether the column takes the width the others leave, e.g. a long path.</summary>
        public bool Stretch;

        /// <summary>Whether its text is aligned right, e.g. sizes.</summary>
        public bool AlignRight;
        public Func<T, string> Text;

        /// <summary>Values filtered on with a text, or null.</summary>
        public Func<T, IEnumerable<string>> Values;

        /// <summary>Whether its distinct values are offered to choose from, rather than only searched.</summary>
        public bool OfferValues;

        /// <summary>Time span filtered on, or null.</summary>
        public Func<T, (ulong First, ulong Last)> Lifespan;

        public Func<T, IComparable> SortKey;
        public Func<T, string> Icon;

        internal readonly ColumnFilter TextFilter = new();
        internal readonly TimeSpanFilter SpanFilter = new();

        internal bool HasFilter => Values != null || Lifespan != null;
        internal bool IsFiltering => TextFilter.IsActive || SpanFilter.IsActive;

        internal bool Accepts(T item)
        {
            if (TextFilter.IsActive && !TextFilter.Accepts(Values(item)))
                return false;

            if (!SpanFilter.IsActive)
                return true;

            var (first, last) = Lifespan(item);
            return SpanFilter.Accepts(first, last);
        }

        internal void ClearFilter()
        {
            TextFilter.Clear();
            SpanFilter.Clear();
        }
    }

    /// <summary>What a <see cref="PickerWindow{T}"/> offers and how, e.g. the objects or the markers of a record.
    /// </summary>
    public sealed class PickerRequest<T>
    {
        public string Title = "Select";
        public bool Multiple;

        /// <summary>The items offered, none of which the window's filters can add: e.g. only those of a type.</summary>
        public Func<IReadOnlyList<T>> Items;

        /// <summary>Whether <see cref="Items"/> is complete, e.g. once the record is indexed.</summary>
        public Func<bool> IsReady = () => true;

        /// <summary>Identifies an item, for the selection.</summary>
        public Func<T, string> Key;

        public PickerColumn<T>[] Columns;
        public Func<T, string> Tooltip;

        /// <summary>When the window has a current frame scope: whether an item exists at the replayed time. Null for a
        /// window listing the whole record only.</summary>
        public Func<T, bool> IsPresent;

        /// <summary>Called with whether the current frame scope is shown, before the items are filtered again, e.g. for
        /// columns showing items differently in each.</summary>
        public Action<bool> ScopeChanged;

        /// <summary>The replayed time, refiltering the items present when it changes.</summary>
        public Func<ulong> CurrentTime = () => 0;

        /// <summary>End of the time spans filtered on, e.g. the record's duration.</summary>
        public Func<ulong> Duration = () => 0;

        /// <summary>Shown when nothing is offered at all, e.g. "The record has no markers".</summary>
        public string EmptyText = "Nothing to choose from";

        /// <summary>Shown with a warning instead of <see cref="EmptyText"/> when the items could not be listed, e.g.
        /// a folder that cannot be opened; null otherwise.</summary>
        public string ErrorText;

        /// <summary>Keys of the items selected when the window opens.</summary>
        public IEnumerable<string> Selection = Array.Empty<string>();

        public Action<IReadOnlyList<T>> Confirmed;

        /// <summary>Called when the window is closed without confirming.</summary>
        public Action Cancelled;

        /// <summary>Whether confirming an item opens it in the window instead, e.g. a folder, which it then does.
        /// </summary>
        public Func<T, bool> OpenInPlace;

        /// <summary>Called with the items picked before the window closes; false keeps it open, e.g. to ask before
        /// replacing a file.</summary>
        public Func<IReadOnlyList<T>, bool> Confirming;

        /// <summary>Whether the keys of the items selected can be confirmed, instead of one item, or any number when
        /// <see cref="Multiple"/>: e.g. none, for a file name typed. <see cref="PickerWindow{T}.RefreshStatus"/>
        /// applies it again.</summary>
        public Func<IReadOnlyCollection<string>, bool> CanConfirm;

        /// <summary>Called with the keys of the items selected when they change.</summary>
        public Action<IReadOnlyCollection<string>> SelectionChanged;

        public string ConfirmText = "Select";

        /// <summary>Whether a click on the dimmed background, outside the dialog, cancels.</summary>
        public bool CancelsOnBackdropClick = true;

        /// <summary>Footer text for the keys of the items selected, instead of how many are shown and selected.
        /// </summary>
        public Func<IReadOnlyCollection<string>, string> Status;

        /// <summary>Shown under the title instead of the hint, e.g. a path bar.</summary>
        public VisualElement Toolbar;

        /// <summary>Shown left of the list, its filters and its footer, e.g. places to go to.</summary>
        public VisualElement Sidebar;

        /// <summary>Shown left of the footer's buttons instead of the status, e.g. a file name field.</summary>
        public VisualElement Footer;
    }

    /// <summary>
    /// Modal window listing items in columns that are sorted by clicking their header and filtered with the funnel of
    /// their header, optionally those of the current frame only. Only the visible rows are bound, so that it stays
    /// responsive with large records.
    /// </summary>
    public sealed class PickerWindow<T> : VisualElement
    {
        private const string StyleSheetPath = "UI/Styles/picker";

        private readonly PickerRequest<T> _request;

        // Kept apart from the list's, which only knows the items shown by the current filters.
        private readonly HashSet<string> _selection;
        private readonly List<T> _shown = new();

        private readonly Button _presentScopeButton;
        private readonly Button _recordScopeButton;
        private readonly Button _clearFiltersButton;
        private readonly VisualElement _dialog;
        private readonly MultiColumnListView _list;

        // Over the list while it shows nothing, saying why.
        private readonly Label _empty;
        private readonly Label _status;
        private readonly Button _confirm;

        private bool _presentOnly;
        private ulong _filteredTime;
        private bool _filteredReady;

        private bool HasScope => _request.IsPresent != null;

        /// <summary>Opens the window over <paramref name="root"/>, the root of the panel.</summary>
        public static PickerWindow<T> Show(VisualElement root, PickerRequest<T> request)
        {
            var window = new PickerWindow<T>(request);
            root.Add(window);
            window._list.Focus();
            return window;
        }

        /// <summary>Lists the items again after they changed, e.g. those of another folder, with none selected.
        /// </summary>
        public void Reload()
        {
            _selection.Clear();
            Refilter();
            _list.ScrollToItem(0);
        }

        private PickerWindow(PickerRequest<T> request)
        {
            _request = request;
            _selection = new HashSet<string>(request.Selection);
            _presentOnly = HasScope;

            styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            AddToClassList("picker-window");
            focusable = true;

            var dialog = _dialog = new VisualElement();
            dialog.AddToClassList("picker-window__dialog");
            Add(dialog);

            var header = new VisualElement();
            header.AddToClassList("picker-window__header");
            header.Add(new Label(request.Title) { name = "title" });
            var closeButton = new Button(Cancel) { text = "✕", tooltip = "Cancel (Esc)" };
            closeButton.AddToClassList("picker-window__close");
            header.Add(closeButton);
            dialog.Add(header);

            if (request.Toolbar != null)
            {
                request.Toolbar.AddToClassList("picker-window__toolbar");
                dialog.Add(request.Toolbar);
            }
            else
            {
                var hint = new Label(request.Multiple
                    ? "Ctrl/Shift+click to select several."
                    : "Double-click to select.");
                hint.AddToClassList("picker-window__hint");
                dialog.Add(hint);
            }

            // Beside the sidebar, if any.
            var content = dialog;

            if (request.Sidebar != null)
            {
                var body = new VisualElement();
                body.AddToClassList("picker-window__body");
                request.Sidebar.AddToClassList("picker-window__sidebar");
                body.Add(request.Sidebar);
                content = new VisualElement();
                content.AddToClassList("picker-window__content");
                body.Add(content);
                dialog.Add(body);
            }

            var toolbar = new VisualElement();
            toolbar.AddToClassList("picker-window__filters");

            if (HasScope)
            {
                var scope = new VisualElement();
                scope.AddToClassList("picker-window__scope");
                _presentScopeButton = new Button(() => SetPresentOnly(true))
                    { text = "Current frame", tooltip = "Existing at the current frame, updated while playing" };
                _recordScopeButton = new Button(() => SetPresentOnly(false))
                    { text = "Whole record", tooltip = "Existing at any time, e.g. appearing later" };
                scope.Add(_presentScopeButton);
                scope.Add(_recordScopeButton);
                toolbar.Add(scope);
            }

            _clearFiltersButton = new Button(ClearFilters) { text = "Clear filters" };
            _clearFiltersButton.AddToClassList("picker-window__clear-filters");
            toolbar.Add(_clearFiltersButton);

            // Not an empty row, e.g. for the file dialog, searching from its toolbar.
            if (HasScope || request.Columns.Any(column => column.HasFilter))
                content.Add(toolbar);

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

            foreach (var column in request.Columns)
                _list.columns.Add(MakeColumn(column));

            _list.columnSortingChanged += Refilter;
            _list.selectionChanged += _ => OnListSelectionChanged();
            _list.itemsChosen += _ => Confirm();
            _list.AddToClassList("picker-window__list");
            _empty = new Label { pickingMode = PickingMode.Ignore };
            _empty.AddToClassList("picker-window__empty");
            _list.hierarchy.Add(_empty);
            content.Add(_list);

            var footer = new VisualElement();
            footer.AddToClassList("picker-window__footer");
            _status = new Label();
            _status.AddToClassList("picker-window__status");
            footer.Add(request.Footer ?? _status);

            if (request.Multiple)
            {
                footer.Add(new Button(() => _list.SetSelection(Enumerable.Range(0, _shown.Count)))
                    { text = "Select all shown" });
                footer.Add(new Button(ClearSelection) { text = "Clear" });
            }

            footer.Add(new Button(Cancel) { text = "Cancel" });
            _confirm = new Button(Confirm) { text = request.ConfirmText };
            _confirm.AddToClassList("picker-window__confirm");
            footer.Add(_confirm);
            content.Add(footer);

            RegisterCallback<KeyDownEvent>(OnKeyDown);
            RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.target == this && request.CancelsOnBackdropClick) Cancel();
            });

            if (HasScope)
                SetPresentOnly(true);
            else
                Refilter();

            schedule.Execute(RefilterIfChanged).Every(500);
        }

        private Column MakeColumn(PickerColumn<T> column)
        {
            return new Column
            {
                name = column.Title,
                title = column.Title,
                width = column.Width,
                stretchable = column.Stretch,
                resizable = true,
                sortable = column.SortKey != null,
                makeHeader = () => MakeHeader(column),
                makeCell = () =>
                {
                    var cell = new Label();
                    cell.AddToClassList("picker-window__cell");
                    cell.EnableInClassList("picker-window__cell--name", column == _request.Columns[0]);
                    cell.EnableInClassList("picker-window__cell--icon", column.Icon != null);
                    cell.EnableInClassList("picker-window__cell--right", column.AlignRight);
                    return cell;
                },
                bindCell = (cell, index) =>
                {
                    var item = _shown[index];
                    var label = (Label)cell;
                    label.text = column.Text(item);

                    if (column.Icon != null)
                        label.style.backgroundImage = column.Icon(item) is { } icon ? Icons.Load(icon) : null;

                    // Shown in the whole record scope only: dimmed while not existing at the current time.
                    label.EnableInClassList("picker-window__cell--absent",
                        HasScope && !_presentOnly && !_request.IsPresent(item));
                    label.tooltip = _request.Tooltip?.Invoke(item);
                }
            };
        }

        // Title, then the funnel opening the column's filter. The header itself sorts when clicked. The list may make
        // headers again, so they are found by their column rather than kept.
        private VisualElement MakeHeader(PickerColumn<T> column)
        {
            var header = new VisualElement { userData = column };
            header.AddToClassList("picker-window__column-header");
            header.EnableInClassList("picker-window__column-header--right", column.AlignRight);
            header.Add(new Label(column.Title) { name = "title" });

            if (column.HasFilter)
            {
                var funnel = new Button { tooltip = $"Filter by {column.Title.ToLowerInvariant()}" };
                funnel.AddToClassList("picker-window__funnel");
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
            _list.Query(className: "picker-window__column-header").ForEach(RefreshHeader);
        }

        private void RefreshHeader(VisualElement header)
        {
            var column = (PickerColumn<T>)header.userData;
            header.Q<Label>("title").text = !_presentOnly && column.WholeRecordTitle != null
                ? column.WholeRecordTitle
                : column.Title;
            header.Q(className: "picker-window__funnel")
                ?.EnableInClassList("picker-window__funnel--active", column.IsFiltering);
        }

        /// <param name="anchor">Column header, the popup opening under it.</param>
        private void OpenFilter(PickerColumn<T> column, VisualElement anchor)
        {
            if (column.Lifespan != null)
            {
                ColumnFilterPopup.ShowTimeSpan(_dialog, anchor, column.SpanFilter, _request.Duration(), Refilter);
                return;
            }

            var choices = column.OfferValues && _request.IsReady()
                ? _request.Items().SelectMany(column.Values).Distinct().OrderBy(value => value).ToList()
                : null;
            ColumnFilterPopup.ShowText(_dialog, anchor, column.Title.ToLowerInvariant(), column.TextFilter, choices,
                Refilter);
        }

        private void ClearFilters()
        {
            foreach (var column in _request.Columns)
                column.ClearFilter();

            Refilter();
        }

        private void SetPresentOnly(bool presentOnly)
        {
            _presentOnly = presentOnly;
            _request.ScopeChanged?.Invoke(presentOnly);
            _presentScopeButton.EnableInClassList("picker-window__scope-button--selected", presentOnly);
            _recordScopeButton.EnableInClassList("picker-window__scope-button--selected", !presentOnly);
            Refilter();
        }

        // Presence changes with the replayed time, shown in both scopes; the items, once complete.
        private void RefilterIfChanged()
        {
            var timeChanged = HasScope && _request.CurrentTime() != _filteredTime;

            if (_request.IsReady() != _filteredReady || timeChanged && _presentOnly)
            {
                Refilter();
            }
            else if (timeChanged)
            {
                // Over the whole record, the items shown stay the same: only those dimmed for not existing now change.
                _filteredTime = _request.CurrentTime();
                _list.RefreshItems();
            }
        }

        /// <summary>Lists the items again, keeping the selection: e.g. after a search of the caller or a change of
        /// what the columns show.</summary>
        public void Refilter()
        {
            _filteredTime = _request.CurrentTime();
            _filteredReady = _request.IsReady();
            _shown.Clear();

            if (_filteredReady)
            {
                _shown.AddRange(_request.Items().Where(item =>
                    (!_presentOnly || _request.IsPresent(item)) &&
                    _request.Columns.All(column => column.Accepts(item))));
                Sort();
            }

            RefreshHeaders();

            _clearFiltersButton.style.display =
                _request.Columns.Any(column => column.IsFiltering) ? DisplayStyle.Flex : DisplayStyle.None;

            _list.RefreshItems();
            _list.SetSelectionWithoutNotify(Enumerable.Range(0, _shown.Count)
                .Where(index => _selection.Contains(_request.Key(_shown[index]))));
            RefreshStatus();
        }

        // By the sorted columns, in the order they were chosen; in the order of the items otherwise.
        private void Sort()
        {
            IOrderedEnumerable<T> sorted = null;

            foreach (var description in _list.sortedColumns)
            {
                var key = _request.Columns.First(column => column.Title == description.columnName).SortKey;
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
                    _selection.Add(_request.Key(_shown[index]));
                else
                    _selection.Remove(_request.Key(_shown[index]));
            }

            _request.SelectionChanged?.Invoke(_selection);
            RefreshStatus();
        }

        /// <summary>Shows the status of the selection, and whether it can be confirmed, again.</summary>
        public void RefreshStatus()
        {
            _empty.text = !_filteredReady ? "Indexing the record…"
                : _request.ErrorText ?? (_request.Items().Count == 0 ? _request.EmptyText : "Nothing matches the filters");
            _empty.style.display = _shown.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _empty.EnableInClassList("picker-window__empty--error", _filteredReady && _request.ErrorText != null);
            _status.text = _request.Status?.Invoke(_selection) ?? $"{_shown.Count} shown · {_selection.Count} selected";
            _confirm.SetEnabled(_request.CanConfirm?.Invoke(_selection) ?? (_request.Multiple || _selection.Count == 1));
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
                Cancel();
            else if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter && _confirm.enabledSelf)
                Confirm();
            else
                return;

            evt.StopPropagation();
        }

        private void Confirm()
        {
            // E.g. Enter, raising both a key down and a submit, after the first opened a folder in place.
            if (!_confirm.enabledSelf)
                return;

            var picked = _request.IsReady()
                ? _request.Items().Where(item => _selection.Contains(_request.Key(item))).ToList()
                : new List<T>();

            if (picked.Count == 1 && _request.OpenInPlace?.Invoke(picked[0]) == true ||
                _request.Confirming?.Invoke(picked) == false)
                return;

            Close();
            _request.Confirmed?.Invoke(picked);
        }

        private void Cancel()
        {
            Close();
            _request.Cancelled?.Invoke();
        }

        private void Close()
        {
            RemoveFromHierarchy();
        }
    }
}
