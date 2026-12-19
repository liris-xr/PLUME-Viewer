using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    // TODO: decouple from the UI document
    public class HierarchyTreeUI : MonoBehaviour
    {
        public UIDocument document;

        public TreeView HierarchyTree { get; private set; }

        /// <summary>Filters the hierarchy with the syntax of <see cref="Pickers.ObjectQuery"/>.</summary>
        public TextField SearchField { get; private set; }

        private static readonly StyleColor ActiveColor = new(Color.white);
        private static readonly StyleColor InactiveColor = new(Color.gray);

        private bool _settingItems;

        // An object to show once replayed, e.g. after a jump to its first appearance.
        private Guid _pendingReveal;

        // The objects hidden from the viewports, which the eyes of the rows show and change.
        private HiddenObjects _hiddenObjects;

        /// <summary>Shows and changes the objects hidden from the viewports, the player's, by the eyes of the rows.
        /// </summary>
        internal void Show(HiddenObjects hiddenObjects)
        {
            _hiddenObjects = hiddenObjects;
            hiddenObjects.Changed += HierarchyTree.RefreshItems;
        }

        private void Awake()
        {
            var root = document.rootVisualElement;
            HierarchyTree = root.Q("viewer").Q<TreeView>("hierarchy-tree");
            SearchField = root.Q("viewer").Q<TextField>("hierarchy-search");
            root.Q("viewer").Q<Button>("hierarchy-pick").clicked += PickInPreview;
            HierarchyTree.parent.styleSheets.Add(Resources.Load<StyleSheet>("UI/Styles/hierarchy"));

            HierarchyTree.makeItem = MakeItem;
            HierarchyTree.bindItem = BindItem;
            HierarchyTree.SetRootItems(new List<TreeViewItemData<HierarchyTreeItemData>>());
            HierarchyTree.RegisterCallback<KeyDownEvent>(OnKeyDownEvent);
            HierarchyTree.selectionChanged += _ =>
            {
                if (!_settingItems)
                    ViewerSelection.Select(HierarchyTree.GetSelectedItems<HierarchyTreeItemData>()
                        .Select(item => item.data).Where(data => !data.IsScene).Select(data => data.GameObjectGuid));
            };
            ViewerSelection.changed += Reveal;
            ViewerSelection.revealRequested += OnRevealRequested;
            HierarchyTree.ClearSelection();
        }

        private void OnRevealRequested(Guid gameObject)
        {
            _pendingReveal = gameObject;
            Reveal(gameObject);
        }

        private void PickInPreview()
        {
            var preview = ReplayObjects.ActivePreview;

            if (ReplayObjects.IsAvailable && preview != null)
                PreviewPickSession.Start(preview, null, picked => ViewerSelection.Select(picked.Guid));
        }

        /// <summary>
        /// Shows <paramref name="items"/>, keeping the selection: it outlives the replayed objects, which a jump back
        /// in time replays again.
        /// </summary>
        internal void SetItems(IList<TreeViewItemData<HierarchyTreeItemData>> items)
        {
            // Setting the items clears the tree's selection, which is not the user's choice.
            _settingItems = true;
            HierarchyTree.SetRootItems(items);

            HierarchyTree.SetSelectionByIdWithoutNotify(SelectedIds());
            _settingItems = false;

            if (_pendingReveal != Guid.Empty)
                Reveal(_pendingReveal);
        }

        // Id of the row a Shift+click selects from.
        private int _rangeAnchorId = -1;

        // Row pressed among others selected: selected alone on release, unless the selection was dragged.
        private int _pressedSelectedIndex = -1;

        private VisualElement MakeItem()
        {
            var row = new VisualElement();
            row.AddToClassList("hierarchy-row");
            // Grown to the whole row, so that clicking beside the name selects it too.
            var label = new Label { name = "name", style = { flexGrow = 1 } }.AsWritten();
            label.AddToClassList("hierarchy-item");
            row.Add(label);
            // Like the scene visibility of the Unity hierarchy: shown on hover, and while the object is hidden.
            var eye = new VisualElement { name = "eye" };
            eye.AddToClassList("hierarchy-eye");
            row.Add(eye);
            // Down rather than click: the row must not be selected.
            eye.RegisterCallback<PointerDownEvent>(evt =>
            {
                ToggleHidden((int)label.userData, withChildren: !evt.altKey);
                evt.StopImmediatePropagation();
            });
            // Temporary fix for tree view selection not working reliably. Registered once per pooled row, which
            // carries the index it is bound to.
            label.RegisterCallback<MouseDownEvent>(evt => OnMouseDownEvent(evt, (int)label.userData));
            label.RegisterCallback<MouseUpEvent>(_ => OnMouseUpEvent((int)label.userData));
            // Into picker fields, e.g. of the analysis modules.
            label.AddManipulator(new DragSource(() => DraggedEntities((int)label.userData),
                payload => payload is IReadOnlyList<RecordEntity> entities ? $"{entities.Count} objects" : label.text));
            return row;
        }

        // Hides the object of the row from the viewports, with its children or alone like an Alt+click in the Unity
        // hierarchy, or shows it again.
        private void ToggleHidden(int index, bool withChildren)
        {
            var item = HierarchyTree.GetItemDataForIndex<HierarchyTreeItemData>(index);
            if (item.IsScene || !ReplayObjects.IsAvailable)
                return;

            var replay = ReplayObjects.MainReplay;
            _hiddenObjects.SetHidden(replay, item.GameObjectGuid,
                !_hiddenObjects.IsHidden(replay, item.GameObjectGuid), withChildren);
        }

        // Like in the Unity hierarchy: a selected row drags the whole selection, any other row only itself. Several
        // objects are dragged as a list of them.
        private object DraggedEntities(int index)
        {
            _pressedSelectedIndex = -1;
            var indices = HierarchyTree.selectedIndices.Contains(index) ? HierarchyTree.selectedIndices : new[] { index };
            var entities = indices.Select(DraggedEntity).Where(entity => entity != null).ToList();
            return entities.Count > 1 ? entities : entities.FirstOrDefault();
        }

        private RecordEntity DraggedEntity(int index)
        {
            var item = HierarchyTree.GetItemDataForIndex<HierarchyTreeItemData>(index);

            return !item.IsScene && ReplayObjects.IsAvailable && ReplayObjects.Catalog.IsBuilt &&
                   ReplayObjects.Catalog.TryGet(item.GameObjectGuid, out var info)
                ? new RecordEntity(info)
                : null;
        }

        private void BindItem(VisualElement element, int index)
        {
            var label = (Label)element[0];
            var eye = element[1];
            var item = HierarchyTree.GetItemDataForIndex<HierarchyTreeItemData>(index);
            label.userData = index;

            label.style.backgroundImage = Icons.Load(item.IsScene ? Icons.Scene : Icons.GameObject);

            // Null once destroyed, until the tree is rebuilt.
            var go = item.GameObject;
            var replay = ReplayObjects.IsAvailable ? ReplayObjects.MainReplay : null;
            var hidden = replay != null && _hiddenObjects.IsHidden(replay, item.GameObjectGuid);
            var hiddenByParent = !hidden && go != null && replay != null &&
                                 _hiddenObjects.IsHiddenByParent(replay, go);
            eye.style.display = item.IsScene ? DisplayStyle.None : DisplayStyle.Flex;
            eye.EnableInClassList("hierarchy-eye--hidden", hidden);
            eye.EnableInClassList("hierarchy-eye--hidden-by-parent", hiddenByParent);
            eye.tooltip = hidden ? "Show in the viewports"
                : hiddenByParent ? "Hidden with its parent"
                : "Hide in the viewports, with its children (Alt: alone)";

            if (item.IsScene)
            {
                label.text = item.SceneName;
                label.tooltip = "";
                label.style.unityFontStyleAndWeight = FontStyle.Bold;
                label.style.color = ActiveColor;
                return;
            }

            label.text = go != null ? go.name : "";
            // Tells apart objects of the same name, e.g. in search results.
            label.tooltip = go != null ? GetPath(go.transform) : "";
            label.style.unityFontStyleAndWeight = FontStyle.Normal;
            // Not activeInHierarchy: the replay's objects are deactivated while a generation replays in their place.
            label.style.color = go != null && ReplayObjects.IsAvailable && ReplayObjects.IsActiveInReplay(go)
                ? ActiveColor
                : InactiveColor;
        }

        private static string GetPath(Transform t)
        {
            var path = t.name;

            for (var parent = t.parent; parent != null; parent = parent.parent)
                path = parent.name + "/" + path;

            return path;
        }

        private void OnDestroy()
        {
            ViewerSelection.changed -= Reveal;
            ViewerSelection.revealRequested -= OnRevealRequested;
            if (_hiddenObjects != null)
                _hiddenObjects.Changed -= HierarchyTree.RefreshItems;
        }

        private IEnumerable<int> SelectedIds()
        {
            return ViewerSelection.Objects.Select(guid => guid.GetHashCode());
        }

        // Selects the objects selected elsewhere (e.g. clicked in the preview), and scrolls to the last one, expanding
        // its ancestors.
        private void Reveal(Guid gameObjectGuid)
        {
            var id = gameObjectGuid.GetHashCode();
            var controller = HierarchyTree.viewController;
            var shown = gameObjectGuid != Guid.Empty && controller.GetAllItemIds().Contains(id);

            if (shown)
            {
                for (var parentId = controller.GetParentId(id); parentId != -1; parentId = controller.GetParentId(parentId))
                    HierarchyTree.ExpandItem(parentId);
            }

            HierarchyTree.SetSelectionByIdWithoutNotify(SelectedIds());

            if (shown)
            {
                HierarchyTree.ScrollToItemById(id);

                if (gameObjectGuid == _pendingReveal)
                    _pendingReveal = Guid.Empty;
            }
        }

        // Like in the Unity hierarchy: Ctrl+click toggles a row, Shift+click selects the rows from the last one clicked
        // without Shift, Ctrl+Shift+click adds them.
        private void OnMouseDownEvent(MouseDownEvent evt, int index)
        {
            // By id: expanding or collapsing rows above it moves its index.
            var anchorIndex = HierarchyTree.viewController.GetIndexForId(_rangeAnchorId);

            if (evt.shiftKey && anchorIndex >= 0)
            {
                var range = Enumerable.Range(Mathf.Min(anchorIndex, index), Mathf.Abs(index - anchorIndex) + 1);
                HierarchyTree.SetSelection(evt.actionKey ? HierarchyTree.selectedIndices.Union(range) : range);
                return;
            }

            _rangeAnchorId = HierarchyTree.GetIdForIndex(index);

            // Kept until released, for the selection to be dragged.
            if (!evt.actionKey && HierarchyTree.selectedIndices.Contains(index) &&
                HierarchyTree.selectedIndices.Count() > 1)
                _pressedSelectedIndex = index;
            else if (!evt.actionKey)
                HierarchyTree.SetSelection(index);
            else if (HierarchyTree.selectedIndices.Contains(index))
                HierarchyTree.RemoveFromSelection(index);
            else
                HierarchyTree.AddToSelection(index);
        }

        private void OnMouseUpEvent(int index)
        {
            if (_pressedSelectedIndex == index)
                HierarchyTree.SetSelection(index);

            _pressedSelectedIndex = -1;
        }

        private void OnKeyDownEvent(KeyDownEvent evt)
        {
            if (!evt.ctrlKey || evt.keyCode != KeyCode.C) return;

            var guids = HierarchyTree.GetSelectedItems<HierarchyTreeItemData>()
                .Where(item => !item.data.IsScene)
                .Select(item => item.data.GameObjectGuid.ToString("N"));

            GUIUtility.systemCopyBuffer = string.Join(",", guids);
        }
    }
}
