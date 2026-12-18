using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PLUME.Sample;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>The menu bar of the main window, beside the logo, and the shortcuts of its commands.</summary>
    internal sealed class MainMenu : IDisposable
    {
        private const string DocumentationUrl = "https://liris-xr.github.io/PLUME/";

        // Handled by the panels themselves, listed with the others.
        private static readonly (string Keys, string Description)[] PanelShortcuts =
        {
            ("Shift+Space", "Maximize the panel under the pointer"),
            ("F", "Frame the selection in the viewport"),
            ("Right drag + WASD/QE", "Fly the viewport camera, Shift faster, the wheel changes the speed"),
            ("Ctrl+C", "Copy the IDs of the selected objects, or the inspector value under the pointer"),
            ("Ctrl+V", "Paste object IDs into an object field")
        };

        private readonly MainWindowUI _ui;
        private readonly Player.Player _player;
        private readonly IReadOnlyList<Shortcut> _playbackShortcuts;
        private readonly Shortcut _openShortcut;
        private readonly Shortcut _screenshotShortcut;
        private readonly VisualElement _panelRoot;
        private readonly MenuBar _viewerBar;
        private readonly MenuBar _loadingBar;

        public MainMenu(MainWindowUI ui, Player.Player player, IReadOnlyList<Shortcut> playbackShortcuts)
        {
            _ui = ui;
            _player = player;
            _playbackShortcuts = playbackShortcuts;

            _openShortcut = new Shortcut("Ctrl+O", "Open a record",
                evt => evt.keyCode == KeyCode.O && evt.actionKey && !evt.shiftKey, _ => ShowOpenDialog());
            _screenshotShortcut = new Shortcut("Ctrl+Shift+S", "Save a screenshot of the active viewport",
                evt => evt.keyCode == KeyCode.S && evt.actionKey && evt.shiftKey && CanSaveScreenshot,
                _ => Viewport.Active.TakeScreenshot());

            _viewerBar = new MenuBar();
            _viewerBar.AddMenu("File", FillFile);
            _viewerBar.AddMenu("Window", FillWindow);
            _viewerBar.AddMenu("Help", FillHelp);
            _ui.ViewerPanel.Q("navbar").Insert(1, _viewerBar);

            // Without a record, only what does not need one.
            _loadingBar = new MenuBar();
            _loadingBar.AddMenu("File", FillFile);
            _loadingBar.AddMenu("Help", FillHelp);
            _ui.LoadingPanel.Q("navbar").Add(_loadingBar);

            _panelRoot = _ui.document.rootVisualElement.panel.visualTree;
            _panelRoot.RegisterCallback<KeyDownEvent>(OnKeyDown);
        }

        // The panel outlives the scene, loaded again to open another record, and the menus open over it.
        public void Dispose()
        {
            CloseMenus();
            _panelRoot.UnregisterCallback<KeyDownEvent>(OnKeyDown);
        }

        /// <summary>Closes the menu open, e.g. the loading panel's once the viewer's replaces it.</summary>
        public void CloseMenus()
        {
            _viewerBar.Close();
            _loadingBar.Close();
        }

        private bool CanSaveScreenshot => _player.IsRecordLoaded && Viewport.Active != null;

        // Not over a dialog, e.g. the file dialog, which has keys of its own.
        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.currentTarget is VisualElement root && root.Q(className: "picker-window") == null &&
                root.Q(className: "dialog-overlay--shown") == null)
                Shortcut.Run(new[] { _openShortcut, _screenshotShortcut }, evt);
        }

        /// <summary>Opens the record picked in the file dialog in place of the one open, if any.</summary>
        public void ShowOpenDialog()
        {
            FileDialog.Show(_panelRoot, "Open record", "plm", null, _player.OpenRecord, () => { });
        }

        private void FillFile(PopupMenu menu)
        {
            menu.AddItem("Open Record…", false, ShowOpenDialog, shortcut: _openShortcut.Keys);

            var recent = menu.AddSubmenu("Open Recent");
            var records = FileDialog.RecentFiles()
                .Where(path => path.EndsWith(".plm", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                .ToList();
            foreach (var path in records)
                recent.AddItem(path, false, () =>
                {
                    FileDialog.AddRecentFile(path);
                    _player.OpenRecord(path);
                });
            if (records.Count == 0)
                recent.AddItem("No recent records", false, null, false);

            menu.AddItem("Close Record", false, () => _player.OpenRecord(null), _player.IsRecordLoaded);
            menu.AddItem("Record Info…", false, ShowRecordInfo, _player.IsRecordLoaded);
            menu.AddSeparator();
            menu.AddItem("Save Screenshot…", false, () => Viewport.Active.TakeScreenshot(), CanSaveScreenshot,
                _screenshotShortcut.Keys);

            // The editor's play mode is stopped from the editor.
            if (Application.isEditor)
                return;

            menu.AddSeparator();
            menu.AddItem("Quit", false, Application.Quit);
        }

        // The same panels as the tabs' Add Tab menu, the analyses in their submenu: a new one opens beside those of
        // its family, else beside the inspector, where the analyses were.
        private void FillWindow(PopupMenu menu)
        {
            _ui.Dock.AddPanelItems(menu, kind => _ui.Dock.Open(kind, ViewerDockPanels.Inspector));

            menu.AddSeparator();
            menu.AddItem("Reset Layout", false, _ui.Dock.ResetLayout);
        }

        private void FillHelp(PopupMenu menu)
        {
            menu.AddItem("Keyboard Shortcuts", false, ShowShortcuts);
            menu.AddItem("Documentation", false, () => Application.OpenURL(DocumentationUrl));
            menu.AddSeparator();
            menu.AddItem("About PLUME", false, ShowAbout);
        }

        private void ShowShortcuts()
        {
            var body = new VisualElement();

            void Section(string title, IEnumerable<(string Keys, string Description)> shortcuts)
            {
                body.Add(Text(title, "dialog__section"));

                foreach (var (keys, description) in shortcuts)
                    body.Add(Row(keys, description));
            }

            Section("File", new[] { _openShortcut, _screenshotShortcut }.Select(s => (s.Keys, s.Description)));
            Section("Playback", _playbackShortcuts.Select(s => (s.Keys, s.Description)));
            Section("Panels", PanelShortcuts);
            ShowDialog("Keyboard Shortcuts", body);
        }

        private void ShowAbout() => ShowDialog("About PLUME", About());

        /// <summary>The About dialog's rows: the viewer's version and Unity's.</summary>
        internal static VisualElement About()
        {
            var version =
#if UNITY_EDITOR
                UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(MainMenu).Assembly)?.version ??
#endif
                // Builds are versioned by their release tag.
                Application.version;

            var body = new VisualElement();
            body.Add(Row("Viewer", version));
            body.Add(Row("Unity", Application.unityVersion));
            return body;
        }

        private void ShowRecordInfo() => ShowDialog("Record Info",
            RecordInfo(_player.Record.metadata, _player.RecordPath, _player.Record.OtherSamples));

        /// <summary>The Record Info dialog's rows: what the record says of itself and of the session's setup.</summary>
        internal static VisualElement RecordInfo(RecordMetadata metadata, string path, IEnumerable<RawSample> samples)
        {
            var recorder = metadata.RecorderVersion;
            var body = new VisualElement();
            body.Add(Row("Name", metadata.Name));
            body.Add(Row("Recorder", $"{recorder?.Name} {recorder?.Major}.{recorder?.Minor}.{recorder?.Patch}"));
            body.Add(Row("File", path));
            foreach (var (label, value) in SessionContext.Setup(metadata, samples))
                body.Add(Row(label, value));

            return body;
        }

        private static VisualElement Row(string label, string value)
        {
            var row = new VisualElement();
            row.AddToClassList("dialog__row");
            row.Add(Text(label, "dialog__row-label"));
            row.Add(Text(value, "dialog__text"));
            return row;
        }

        private static Label Text(string text, string className)
        {
            var label = new Label(text).AsWritten();
            label.AddToClassList(className);
            return label;
        }

        // A modal dialog like the record conversion's, closed by its button, Escape or a click outside.
        private void ShowDialog(string title, VisualElement body)
        {
            var overlay = new VisualElement { focusable = true };
            overlay.AddToClassList("dialog-overlay");
            overlay.AddToClassList("dialog-overlay--shown");
            overlay.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.target == overlay)
                    overlay.RemoveFromHierarchy();
            });
            // Kept from the viewer's own shortcuts meanwhile.
            overlay.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode is KeyCode.Escape or KeyCode.Return or KeyCode.KeypadEnter)
                    overlay.RemoveFromHierarchy();
                evt.StopPropagation();
            });

            var dialog = new VisualElement();
            dialog.AddToClassList("dialog");
            dialog.Add(Text(title, "dialog__title"));
            dialog.Add(body);

            var buttons = new VisualElement();
            buttons.AddToClassList("dialog__buttons");
            var close = new Button(overlay.RemoveFromHierarchy) { text = "Close" };
            close.AddToClassList("dialog__btn--primary");
            buttons.Add(close);
            dialog.Add(buttons);
            overlay.Add(dialog);

            // Where the main window's styles apply.
            _ui.LoadingPanel.parent.Add(overlay);
            close.Focus();
        }
    }
}
