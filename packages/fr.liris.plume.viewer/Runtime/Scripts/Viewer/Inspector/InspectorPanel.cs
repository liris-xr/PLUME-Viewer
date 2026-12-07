using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.Viewer.Inspector
{
    /// <summary>
    /// Shows the selected GameObject as replayed at the current time, like the Unity inspector: its name, state and
    /// recorded components with their values, kept up to date while shown.
    /// </summary>
    public class InspectorPanel : VisualElement
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<InspectorPanel, UxmlTraits>
        {
        }

        private const long RefreshIntervalMs = 250;

        private readonly VisualElement _header;
        private readonly Label _message;
        private readonly VisualElement _components;

        // Value labels of the shown components, updated in place while the structure stays the same.
        private readonly List<(InspectorValue Value, Component Component, ComponentProperty Property)> _values = new();
        private readonly List<(Toggle Toggle, Component Component, ComponentProperty Property)> _enabledToggles = new();

        // Whether the sections of each component type, and their other members, are unfolded: kept for the session,
        // like the Unity inspector's.
        private static readonly Dictionary<Type, bool> SectionFoldStates = new();
        private static readonly Dictionary<Type, bool> OtherMembersFoldStates = new();
        private readonly List<Component> _shownComponents = new();
        // Number of update sample types recorded so far for each shown component: their fields are its rows.
        private readonly List<int> _shownUpdateTypeCounts = new();
        // Reused by every refresh.
        private readonly List<Component> _currentComponents = new();
        private readonly List<int> _currentUpdateTypeCounts = new();
        private Toggle _activeToggle;
        private Label _nameLabel;
        private Label _pathLabel;
        private Label _detailsLabel;
        private GameObject _shownGameObject;
        private Guid? _lockedObject;
        private readonly Button _lockButton;
        // Feedback of every copy, in the title row.
        private readonly Label _copiedLabel;
        private IVisualElementScheduledItem _hideCopied;
        // The row under the pointer, which Ctrl+C copies.
        private Component _hoveredComponent;
        private ComponentProperty _hoveredRow;

        /// <summary>The GameObject inspected: the selected one, unless locked on another.</summary>
        public Guid Inspected => _lockedObject ?? ViewerSelection.GameObject;

        public bool IsLocked => _lockedObject.HasValue;

        /// <summary>Raised when the inspector is locked or unlocked, e.g. with its padlock.</summary>
        public event Action<bool> lockChanged;

        /// <summary>
        /// Keeps inspecting <paramref name="gameObject"/> whatever is selected, like a locked Unity inspector, until
        /// unlocked or the object no longer exists at the replayed time.
        /// </summary>
        public void Lock(Guid gameObject)
        {
            if (gameObject == Guid.Empty || _lockedObject == gameObject)
                return;

            _lockedObject = gameObject;
            LockStateChanged();
        }

        public void Unlock()
        {
            if (!IsLocked)
                return;

            _lockedObject = null;
            LockStateChanged();
        }

        private void LockStateChanged()
        {
            _lockButton.EnableInClassList("inspector__lock--locked", IsLocked);
            _lockButton.tooltip = IsLocked ? "Unlock: show the selected object" : "Lock: keep showing this object";
            Refresh();
            lockChanged?.Invoke(IsLocked);
        }

        public InspectorPanel()
        {
            styleSheets.Add(Resources.Load<StyleSheet>("UI/Styles/inspector"));
            AddToClassList("inspector");

            // In the object's title row, rather than in a toolbar of its own.
            _lockButton = new Button(() =>
            {
                if (IsLocked)
                    Unlock();
                else
                    Lock(Inspected);
            });
            _lockButton.AddToClassList("inspector__lock");
            _lockButton.tooltip = "Lock: keep showing this object";

            _copiedLabel = new Label("Copied") { pickingMode = PickingMode.Ignore };
            _copiedLabel.AddToClassList("inspector__copied");
            _copiedLabel.style.display = DisplayStyle.None;

            // Ctrl+C copies the value of the row under the pointer. Focused on click to receive the keys.
            focusable = true;
            RegisterCallback<PointerDownEvent>(_ => Focus());
            RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode != KeyCode.C || !evt.actionKey || _hoveredRow.Get == null)
                    return;

                Copy(ComponentProperties.FormatExact(ReadForCopy(_hoveredComponent, _hoveredRow)));
                evt.StopPropagation();
            });

            // The object scrolls whole, its header included, like in the Unity inspector.
            var body = new ScrollView();
            body.AddToClassList("inspector__body");
            Add(body);

            _header = new VisualElement();
            _header.AddToClassList("inspector__header");
            body.Add(_header);

            _message = new Label();
            _message.AddToClassList("inspector__message");
            body.Add(_message);

            _components = new VisualElement();
            body.Add(_components);

            // Subscribed while shown only: the static event would otherwise keep the panel alive.
            RegisterCallback<AttachToPanelEvent>(_ => ViewerSelection.changed += OnSelectionChanged);
            RegisterCallback<DetachFromPanelEvent>(_ => ViewerSelection.changed -= OnSelectionChanged);
            schedule.Execute(Refresh).Every(RefreshIntervalMs);
            Refresh();
        }

        private void OnSelectionChanged(Guid _)
        {
            Refresh();
        }

        private void Refresh()
        {
            // Hidden, e.g. in another tab.
            if (panel == null || resolvedStyle.display == DisplayStyle.None)
                return;

            // Locked on an object no longer replayed (destroyed, or not created yet at the replayed time): unlocked.
            if (IsLocked && ReplayObjects.IsAvailable && ReplayObjects.FindGameObject(_lockedObject.Value) == null)
                Unlock();

            var guid = Inspected;
            var go = guid != Guid.Empty && ReplayObjects.IsAvailable ? ReplayObjects.FindGameObject(guid) : null;
            _currentComponents.Clear();
            _currentUpdateTypeCounts.Clear();

            if (go != null)
            {
                CollectRecordedComponents(go, _currentComponents);
                _currentUpdateTypeCounts.AddRange(
                    _currentComponents.Select(component => ReplayObjects.GetRecordedUpdates(component).Count));
            }

            if (go != _shownGameObject || !_currentComponents.SequenceEqual(_shownComponents) ||
                !_currentUpdateTypeCounts.SequenceEqual(_shownUpdateTypeCounts))
                Rebuild(guid, go, _currentComponents);

            if (go != null)
                RefreshHeader(guid, go);

            foreach (var (toggle, component, property) in _enabledToggles)
            {
                var value = component != null ? property.Get(component) : null;
                toggle.SetValueWithoutNotify(value is true);
                toggle.tooltip = value == ComponentProperties.NotRecordedYet
                    ? "Enabled: not recorded yet at the current time"
                    : $"Enabled (recorded): {ComponentProperties.Format(value)}";
            }

            foreach (var (value, component, property) in _values)
            {
                // Destroyed since the last rebuild.
                if (component == null)
                    continue;

                try
                {
                    value.Show(property.Get(component), ComponentProperties.IsMask(property.Name));
                }
                catch (Exception e)
                {
                    // Some getters throw when unsupported by the pipeline or platform replayed.
                    value.ShowUnavailable($"Not available in the replay: {(e.InnerException ?? e).Message}");
                }
            }
        }

        private void Rebuild(Guid guid, GameObject go, List<Component> components)
        {
            _shownGameObject = go;
            _shownComponents.Clear();
            _shownComponents.AddRange(components);
            _shownUpdateTypeCounts.Clear();
            _shownUpdateTypeCounts.AddRange(_currentUpdateTypeCounts);
            _values.Clear();
            _enabledToggles.Clear();
            _components.Clear();
            _header.Clear();
            _header.style.display = go != null ? DisplayStyle.Flex : DisplayStyle.None;

            if (go == null)
            {
                _message.text = guid == Guid.Empty
                    ? "Select an object in the hierarchy to inspect it."
                    : "The selected object does not exist at the current time.";
                _message.style.display = DisplayStyle.Flex;
                return;
            }

            _message.style.display = DisplayStyle.None;

            foreach (var component in components)
                _components.Add(MakeComponentSection(component));
        }

        private void RefreshHeader(Guid guid, GameObject go)
        {
            if (_header.childCount == 0)
            {
                var title = new VisualElement();
                title.AddToClassList("inspector__title");
                title.Add(MakeIcon(Icons.GameObject));
                title.Add(_activeToggle = new Toggle { name = "active", focusable = false, tooltip = "Active" });
                title.Add(_nameLabel = new Label { name = "name" });
                title.Add(_copiedLabel);
                title.Add(_lockButton);
                var menuButton = MakeMenuButton("GameObject menu");
                title.Add(menuButton);
                AddContextMenu(title, menuButton, menu =>
                {
                    menu.AddItem("Copy name", false, () => Copy(_shownGameObject.name));
                    menu.AddItem("Copy path", false, () => Copy(ObjectPath(_shownGameObject.transform)));
                    // Accepted by the object fields (Ctrl+V).
                    menu.AddItem("Copy GUID", false, () => Copy(GuidList.Format(new[] { guid })));
                });
                title.AddManipulator(new DragSource(() => DraggedEntity(guid), _ => _shownGameObject.name));
                _header.Add(title);
                _header.Add(_pathLabel = new Label { name = "path" });
                _header.Add(_detailsLabel = new Label { name = "details" });
                _activeToggle.SetEnabled(false);
            }

            _activeToggle.SetValueWithoutNotify(go.activeSelf);
            _nameLabel.text = go.name;
            var parents = ParentNames(go.transform);
            // A root object shows its recorded scene instead, so that the line is never blank.
            _pathLabel.text = parents.Count > 0
                ? string.Join("  ›  ", parents)
                : ReplayObjects.Catalog.TryGet(guid, out var info) && info.SceneName != null
                    ? $"Scene {info.SceneName}"
                    : "";
            // The recorded layer number: the viewer's own layer names say nothing of the recorded application.
            _detailsLabel.text = $"Tag {ReplayTag(go)}   ·   Layer {go.layer}";
        }

        private VisualElement MakeComponentSection(Component component)
        {
            var type = component.GetType();
            var properties = ComponentProperties.For(type, ReplayObjects.GetRecordedUpdates(component).Keys);
            var enabled = properties.FirstOrDefault(property => property.Recorded && property.Name == "enabled");
            var rows = properties.Where(property => property.Name != "enabled").ToArray();
            var recordedCount = rows.Count(property => property.Recorded);

            // Folded like the last component of its type, else when the record holds none of its values.
            var section = new Foldout
                { text = type.Name, value = SectionFoldStates.GetValueOrDefault(type, recordedCount > 0) };
            section.AddToClassList("inspector__component");
            section.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == section)
                    SectionFoldStates[type] = evt.newValue;
            });

            var reference = ReplayObjects.GetRecordIdentifier(component);
            var toggle = section.Q<Toggle>();
            var toggleInput = toggle.Q(className: Toggle.inputUssClassName);
            // Between the foldout arrow and the name, like the Unity inspector.
            toggleInput.Insert(1, MakeIcon(Icons.ForComponent(type.Name)));

            // The recorded state, which the replayed component may not have (e.g. the cameras are disabled).
            if (enabled.Get != null)
            {
                var enabledToggle = new Toggle { name = "enabled", focusable = false, tooltip = "Enabled (recorded)" };
                enabledToggle.SetEnabled(false);
                toggleInput.Insert(2, enabledToggle);
                _enabledToggles.Add((enabledToggle, component, enabled));
            }

            var menuButton = MakeMenuButton($"{type.Name} menu");
            toggle.Add(menuButton);
            AddContextMenu(toggle, menuButton, menu =>
            {
                menu.AddItem("Copy as TSV", false, () => CopyComponent(component, asJson: false));
                menu.AddItem("Copy as JSON", false, () => CopyComponent(component, asJson: true));
                menu.AddSeparator();
                // Accepted by the object fields (Ctrl+V).
                menu.AddItem("Copy GUID", false, () => Copy(GuidList.Format(new[] { reference })));
            });
            // The component itself, when its GameObject has several that a field could take.
            toggle.AddManipulator(new DragSource(() => DraggedEntity(reference), _ => type.Name));

            foreach (var property in rows.Where(property => property.Recorded))
                section.Add(MakeRow(component, property));

            if (recordedCount == rows.Length)
                return section;

            var others = new Foldout
            {
                text = $"Other members ({rows.Length - recordedCount})",
                value = OtherMembersFoldStates.GetValueOrDefault(type, false),
                tooltip = "Values of the replayed object in the viewer: the record does not hold them"
            };
            others.AddToClassList("inspector__other-members");
            others.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == others)
                    OtherMembersFoldStates[type] = evt.newValue;
            });

            foreach (var property in rows.Where(property => !property.Recorded))
                others.Add(MakeRow(component, property));

            section.Add(others);
            return section;
        }

        private VisualElement MakeRow(Component component, ComponentProperty property)
        {
            var row = new VisualElement();
            row.AddToClassList("inspector__property");
            var origin = property.Recorded ? "recorded" : "value of the replayed object, not in the record";
            row.Add(new Label(property.Label)
                { name = "name", tooltip = $"{property.Label} ({property.Name}), {origin}" });
            var value = new InspectorValue();
            row.Add(value);
            _values.Add((value, component, property));

            row.RegisterCallback<PointerEnterEvent>(_ => (_hoveredComponent, _hoveredRow) = (component, property));
            row.RegisterCallback<PointerLeaveEvent>(_ =>
            {
                if (_hoveredComponent == component && _hoveredRow.Name == property.Name)
                    (_hoveredComponent, _hoveredRow) = (null, default);
            });
            AddContextMenu(row, row, menu =>
            {
                var copied = ComponentProperties.FormatExact(ReadForCopy(component, property));
                menu.AddItem("Copy value", false, () => Copy(copied));
                menu.AddItem("Copy name and value", false, () => Copy($"{property.Label}\t{copied}"));
                menu.AddItem("Copy property path", false,
                    () => Copy($"{ObjectPath(component.transform)}/{component.GetType().Name}.{property.Name}"));
            });
            return row;
        }

        // A right-click on the target, or a click on its menu button if any, opens the menu that fill makes.
        private static void AddContextMenu(VisualElement target, VisualElement menuButton, Action<PopupMenu> fill)
        {
            void Open(Vector2 position)
            {
                var menu = new PopupMenu();
                fill(menu);
                menu.Show(target, position);
            }

            target.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != (int)MouseButton.RightMouse)
                    return;

                Open(evt.position);
                evt.StopPropagation();
            });

            if (menuButton is Button button)
                button.clicked += () => Open(new Vector2(button.worldBound.xMin, button.worldBound.yMax));
        }

        private static Button MakeMenuButton(string tooltip)
        {
            var button = new Button { tooltip = tooltip };
            button.AddToClassList("inspector__menu");
            return button;
        }

        private void Copy(string text)
        {
            GUIUtility.systemCopyBuffer = text;
            _copiedLabel.style.display = DisplayStyle.Flex;
            _hideCopied?.Pause();
            _hideCopied = _copiedLabel.schedule.Execute(() => _copiedLabel.style.display = DisplayStyle.None)
                .StartingIn(1200);
        }

        private void CopyComponent(Component component, bool asJson)
        {
            var go = component.gameObject;
            var context = new CopyContext(go.name, ObjectPath(go.transform), component.GetType().Name,
                ReplayObjects.GetRecordIdentifier(component), ReplayObjects.CurrentTime);
            var values = ComponentProperties
                .For(component.GetType(), ReplayObjects.GetRecordedUpdates(component).Keys)
                .Select(property => new CopiedValue(property.Label, property.Name,
                    ComponentProperties.FormatExact(ReadForCopy(component, property)), property.Recorded));
            Copy(asJson ? ComponentProperties.ToJson(context, values) : ComponentProperties.ToTsv(context, values));
        }

        // The value, or null when the getter throws: copied empty.
        private static object ReadForCopy(Component component, ComponentProperty property)
        {
            try
            {
                return component != null ? property.Get(component) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static RecordEntity DraggedEntity(Guid guid)
        {
            return ReplayObjects.IsAvailable && ReplayObjects.Catalog.TryGetEntity(guid, out var entity) ? entity : null;
        }

        private static VisualElement MakeIcon(string path)
        {
            var icon = new VisualElement { style = { backgroundImage = Icons.Load(path) } };
            icon.AddToClassList("inspector__icon");
            return icon;
        }

        private static void CollectRecordedComponents(GameObject go, List<Component> components)
        {
            go.GetComponents(components);
            // The viewer adds components of its own (e.g. proxies), which the record does not have.
            components.RemoveAll(component =>
                component == null || ReplayObjects.GetRecordIdentifier(component) == Guid.Empty);
        }

        // The tag of the replayed object is only set when known to the viewer's project, unlike the recorded one.
        private static string ReplayTag(GameObject go)
        {
            return ReplayObjects.GetRecordedTag(go) ?? go.tag;
        }

        private static string ObjectPath(Transform t)
        {
            var names = ParentNames(t);
            names.Add(t.name);
            return string.Join("/", names);
        }

        private static List<string> ParentNames(Transform t)
        {
            var names = new List<string>();

            for (var parent = t.parent; parent != null; parent = parent.parent)
                names.Add(parent.name);

            names.Reverse();
            return names;
        }
    }
}
#pragma warning restore CS0618
