using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// Shows the replayed objects under the scenes they were recorded in, as the record ordered them, or the objects
    /// matching a search, like the Unity hierarchy. The tree is rebuilt from the replay itself, at most once per
    /// refresh interval and only when its structure changed: the replay already applies the recorded scenes, parents
    /// and sibling indices.
    /// </summary>
    public class HierarchyTreePresenter : MonoBehaviour
    {
        public Player.Player player;
        public float refreshIntervalSeconds = 0.25f;

        private const string UnknownSceneName = "(Unknown scene)";

        private HierarchyTreeUI _hierarchyTreeUI;
        private TreeView _hierarchyTree;

        private bool _structureChanged;
        private bool _rowsChanged;
        private float _lastRefreshTime;

        private ObjectQuery _query = ObjectQuery.Empty;

        // The tree shows the matches of a search, whose expansion says nothing of the hierarchy's.
        private bool _showingMatches;

        // Kept here rather than by the tree, which forgets the items missing from a rebuild, e.g. every item while
        // the replay is reset by a jump back in time.
        private readonly HashSet<int> _expandedIds = new();

        // Scenes already shown, expanded the first time only so that collapsing one sticks.
        private readonly HashSet<int> _shownSceneIds = new();

        private void Awake()
        {
            _hierarchyTreeUI = GetComponent<HierarchyTreeUI>();
        }

        private void Start()
        {
            _hierarchyTree = _hierarchyTreeUI.HierarchyTree;
            player.mainContextUpdatedHierarchy += OnHierarchyUpdateEvent;
            _hierarchyTreeUI.SearchField.RegisterValueChangedCallback(evt =>
            {
                _query = ObjectQuery.Parse(evt.newValue);
                _structureChanged = true;
                // Applied now rather than at the next refresh, while typing.
                _lastRefreshTime = float.MinValue;
            });
        }

        private void OnDestroy()
        {
            if (player == null)
                return;

            player.mainContextUpdatedHierarchy -= OnHierarchyUpdateEvent;
        }

        private void OnHierarchyUpdateEvent(IHierarchyUpdateEvent evt)
        {
            // A renamed object may start or stop matching the search.
            if (evt is HierarchyUpdateGameObjectEnabledEvent ||
                evt is HierarchyUpdateGameObjectNameEvent && _query.IsEmpty)
                _rowsChanged = true;
            else
                _structureChanged = true;
        }

        private void Update()
        {
            if (!_structureChanged && !_rowsChanged ||
                Time.unscaledTime - _lastRefreshTime < refreshIntervalSeconds)
                return;

            var ctx = player.GetMainPlayerContext();

            if (ctx == null)
                return;

            _lastRefreshTime = Time.unscaledTime;

            if (_structureChanged)
                Rebuild(ctx);
            else
                _hierarchyTree.RefreshItems();

            _structureChanged = false;
            _rowsChanged = false;
        }

        private void Rebuild(PlayerContext ctx)
        {
            Profiler.BeginSample("HierarchyTreePresenter.Rebuild");

            var controller = _hierarchyTree.viewController;

            if (!_showingMatches)
            {
                foreach (var id in controller.GetAllItemIds())
                {
                    if (_hierarchyTree.IsExpanded(id))
                        _expandedIds.Add(id);
                    else
                        _expandedIds.Remove(id);
                }
            }

            _showingMatches = !_query.IsEmpty;

            if (_showingMatches)
            {
                ShowMatches(ctx);
                Profiler.EndSample();
                return;
            }

            var sceneItems = new List<TreeViewItemData<HierarchyTreeItemData>>();

            foreach (var (scene, sceneId) in ctx.GetScenes())
            {
                var roots = scene.isLoaded ? scene.GetRootGameObjects() : Array.Empty<GameObject>();
                sceneItems.Add(new TreeViewItemData<HierarchyTreeItemData>(("scene", sceneId.Guid).GetHashCode(),
                    HierarchyTreeItemData.ForScene(sceneId.Name), BuildItems(ctx, roots)));
            }

            var rootsOutsideScenes = ctx.GetRootGameObjectsOutsideScenes();

            if (rootsOutsideScenes.Count > 0)
            {
                sceneItems.Add(new TreeViewItemData<HierarchyTreeItemData>(UnknownSceneName.GetHashCode(),
                    HierarchyTreeItemData.ForScene(UnknownSceneName), BuildItems(ctx, rootsOutsideScenes)));
            }

            _hierarchyTree.SetRootItems(sceneItems);

            foreach (var sceneItem in sceneItems)
            {
                // An item without children cannot be expanded: a scene is created before its objects.
                if (sceneItem.hasChildren && _shownSceneIds.Add(sceneItem.id))
                    _expandedIds.Add(sceneItem.id);
            }

            foreach (var id in controller.GetAllItemIds())
            {
                if (_expandedIds.Contains(id) && !_hierarchyTree.IsExpanded(id))
                    controller.ExpandItem(id, false, false);
            }

            // The selection outlives the replayed objects, recreated by a jump back in time.
            if (ViewerSelection.GameObject != Guid.Empty)
                _hierarchyTree.SetSelectionByIdWithoutNotify(new[] { ViewerSelection.GameObject.GetHashCode() });

            _hierarchyTree.RefreshItems();

            Profiler.EndSample();
        }

        // Flat, in hierarchy order, like the search results of the Unity hierarchy.
        private void ShowMatches(PlayerContext ctx)
        {
            var catalog = ReplayObjects.IsAvailable ? ReplayObjects.Catalog : null;

            if (catalog is { IsBuilt: false })
            {
                // Searched again with the recorded types and tags once known.
                catalog.Built -= OnCatalogBuilt;
                catalog.Built += OnCatalogBuilt;
            }

            var matches = new List<TreeViewItemData<HierarchyTreeItemData>>();
            var roots = ctx.GetScenes().Where(s => s.Scene.isLoaded).SelectMany(s => s.Scene.GetRootGameObjects())
                .Concat(ctx.GetRootGameObjectsOutsideScenes());

            foreach (var root in roots)
                CollectMatches(ctx, catalog, root.transform, matches);

            _hierarchyTree.SetRootItems(matches);

            if (ViewerSelection.GameObject != Guid.Empty)
                _hierarchyTree.SetSelectionByIdWithoutNotify(new[] { ViewerSelection.GameObject.GetHashCode() });

            _hierarchyTree.RefreshItems();
        }

        private void CollectMatches(PlayerContext ctx, RecordObjectCatalog catalog, Transform t,
            List<TreeViewItemData<HierarchyTreeItemData>> matches)
        {
            var go = t.gameObject;
            var guid = ctx.GetRecordIdentifier(go.GetInstanceID());

            if (guid == Guid.Empty)
                return;

            var matched = catalog != null && catalog.IsBuilt && catalog.TryGet(guid, out var info)
                ? _query.Matches(info, go.name)
                : _query.Matches(go.name.ToLowerInvariant(), Array.Empty<string>(), null);

            if (matched)
                matches.Add(new TreeViewItemData<HierarchyTreeItemData>(guid.GetHashCode(),
                    HierarchyTreeItemData.ForGameObject(guid, go)));

            for (var i = 0; i < t.childCount; i++)
                CollectMatches(ctx, catalog, t.GetChild(i), matches);
        }

        private void OnCatalogBuilt()
        {
            ReplayObjects.Catalog.Built -= OnCatalogBuilt;
            _structureChanged = true;
        }

        private static List<TreeViewItemData<HierarchyTreeItemData>> BuildItems(PlayerContext ctx,
            IEnumerable<GameObject> gameObjects)
        {
            var items = new List<TreeViewItemData<HierarchyTreeItemData>>();

            foreach (var go in gameObjects)
            {
                var guid = ctx.GetRecordIdentifier(go.GetInstanceID());

                // Objects the viewer created itself (e.g. helpers of the player modules) are not recorded ones.
                if (guid != Guid.Empty)
                    items.Add(new TreeViewItemData<HierarchyTreeItemData>(guid.GetHashCode(),
                        HierarchyTreeItemData.ForGameObject(guid, go), BuildItems(ctx, GetChildren(go.transform))));
            }

            return items;
        }

        private static IEnumerable<GameObject> GetChildren(Transform t)
        {
            for (var i = 0; i < t.childCount; i++)
                yield return t.GetChild(i).gameObject;
        }
    }
}
