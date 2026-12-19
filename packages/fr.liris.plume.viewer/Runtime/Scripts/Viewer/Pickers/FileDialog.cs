using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Google.Protobuf;
using PLUME.Sample;
using PLUME.UI.Element;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// A <see cref="PickerWindow{T}"/> browsing the folders for a file, e.g. a record: the same on every platform, the
    /// editor included, and without blocking the viewer.
    /// </summary>
    public static class FileDialog
    {
        private const string RecentPrefsKey = "PLUME.Viewer.RecentFiles";
        private const string LastFolderPrefsKey = "PLUME.Viewer.LastFolder";
        private const string LastSaveFolderPrefsKey = "PLUME.Viewer.LastSaveFolder";
        private const string LastChosenFolderPrefsKey = "PLUME.Viewer.LastChosenFolder";
        private const int MaxRecentFiles = 10;

        private enum Mode
        {
            Open,
            Save,
            ChooseFolder
        }
        private const string FolderIcon = "UI/Images/Dark/folder";
        private const string FileIcon = "UI/Images/Dark/file";

        private sealed class Entry
        {
            public FileSystemInfo Info;
            public bool IsFolder;

            /// <summary>The record's duration, from its .meta file, if any.</summary>
            public ulong? Duration;

            // Folders first, whatever the column sorted on.
            public IComparable Key(IComparable value) => (IsFolder ? 0 : 1, value);
        }

        /// <summary>Opens the dialog over <paramref name="root"/>, the root of the panel.</summary>
        /// <param name="extension">Extension of the files offered, e.g. "plm" for records.</param>
        /// <param name="folder">Folder shown first, or null for the last one a file was picked in, else the
        /// documents.</param>
        /// <param name="cancellation">Closes the dialog, unanswered, e.g. once a record is opened another way.
        /// </param>
        public static void Show(VisualElement root, string title, string extension, string folder,
            Action<string> picked, Action cancelled, CancellationToken cancellation = default)
        {
            var window = Open(root, title, Mode.Open, new[] { extension }, folder, null, null, picked, cancelled);
            var closing = cancellation.Register(window.RemoveFromHierarchy);
            window.RegisterCallback<DetachFromPanelEvent>(_ => closing.Dispose());
        }

        /// <summary>Opens the dialog over <paramref name="root"/> to choose where to save a file, in the last folder a
        /// file was saved in, else the documents. Asks before replacing a file.</summary>
        /// <param name="name">File name offered, given the extension of the first format.</param>
        /// <param name="formats">Extensions of the formats offered, e.g. "png", the first chosen.</param>
        /// <param name="saved">Called with the path of the file to write.</param>
        public static void Save(VisualElement root, string title, string name, IReadOnlyList<string> formats,
            Action<string> saved, Action cancelled)
        {
            Open(root, title, Mode.Save, formats, null, name, null, saved, cancelled);
        }

        /// <summary>Opens the dialog over <paramref name="root"/> to choose a folder, e.g. to export files into, in
        /// the last folder chosen, else the documents. Asks once before files in it are replaced.</summary>
        /// <param name="replaced">How many files of a folder writing into it would replace.</param>
        /// <param name="chosen">Called with the path of the folder.</param>
        public static void ChooseFolder(VisualElement root, string title, Func<string, int> replaced,
            Action<string> chosen, Action cancelled)
        {
            Open(root, title, Mode.ChooseFolder, Array.Empty<string>(), null, null, replaced, chosen, cancelled);
        }

        /// <summary>The question before files are replaced, e.g. ("3 files", "already exist. Replace?").</summary>
        /// <param name="file">The name of the one file replaced, or null for <paramref name="count"/> files.</param>
        public static (string Subject, string Question) ReplaceQuestion(string file, int count) =>
            file != null || count == 1
                ? (file ?? "1 file", "already exists. Replace?")
                : ($"{count} files", "already exist. Replace?");

        /// <summary>
        /// <paramref name="name"/> with <paramref name="extension"/>, replacing the extension of any of the
        /// <paramref name="formats"/> it ends with, e.g. "view.png" to "view.jpg", and keeping any other, e.g.
        /// "v1.2" to "v1.2.jpg". Whitespace around the name is trimmed.
        /// </summary>
        public static string WithExtension(string name, string extension, IEnumerable<string> formats)
        {
            name = name.Trim();
            var current = Path.GetExtension(name).TrimStart('.');

            if (formats.Any(format => string.Equals(format, current, StringComparison.OrdinalIgnoreCase)))
                name = name.Substring(0, name.Length - current.Length - 1);

            return $"{name}.{extension}";
        }

        /// <summary>The index of the format among <paramref name="formats"/> whose extension
        /// <paramref name="name"/> ends with, e.g. 1 for "view.jpg" in png, jpg, or -1 for none.</summary>
        public static int FormatOf(string name, IReadOnlyList<string> formats)
        {
            var extension = Path.GetExtension(name.Trim()).TrimStart('.');
            return formats.ToList().FindIndex(format =>
                string.Equals(format, extension, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Whether <paramref name="name"/> can name a file: not empty, nor only its extension, and of
        /// valid characters.</summary>
        public static bool IsValidFileName(string name) => FileNameError(name) == null;

        /// <summary><paramref name="name"/> made safe for a file name on every system: its runs of other characters
        /// than letters, digits, '-' and '.' as one '_', e.g. "Position · 0:00–0:19.7" as "Position_0_00_0_19.7"; or
        /// <paramref name="fallback"/> when none is left.</summary>
        public static string SafeName(string name, string fallback)
        {
            var safe = Regex.Replace(name ?? "", @"[^\w\-.]+", "_").Trim('_', '.');
            return safe.Length > 0 ? safe : fallback;
        }

        /// <summary>Why <paramref name="name"/> cannot name a file, or null when it can.</summary>
        public static string FileNameError(string name)
        {
            // Checked first: Mono's Path methods may throw on them.
            if (name != null && name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return "A file name can't contain \\ / : * ? \" < > |";

            return string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name?.Trim() ?? ""))
                ? "Type a file name"
                : null;
        }

        /// <summary>
        /// The user's folders offered in the sidebar, in order, from <see cref="Environment.SpecialFolder"/> only:
        /// those that exist, each once, e.g. no Documents on systems mapping it to Home.
        /// </summary>
        /// <param name="folderPath">The path of a special folder, e.g. <see cref="Environment.GetFolderPath(
        /// Environment.SpecialFolder)"/>.</param>
        /// <param name="folderExists">Whether a folder exists, e.g. <see cref="Directory.Exists"/>.</param>
        public static List<(string Name, string Path)> Places(Func<Environment.SpecialFolder, string> folderPath,
            Func<string, bool> folderExists)
        {
            var home = folderPath(Environment.SpecialFolder.UserProfile);
            var seen = new HashSet<string>();

            return new[]
            {
                ("Home", home),
                ("Desktop", folderPath(Environment.SpecialFolder.DesktopDirectory)),
                ("Documents", folderPath(Environment.SpecialFolder.MyDocuments)),
                // shortcut: a relocated Downloads folder isn't detected, it is not a SpecialFolder.
                ("Downloads", string.IsNullOrEmpty(home) ? null : Path.Combine(home, "Downloads")),
                ("Pictures", folderPath(Environment.SpecialFolder.MyPictures)),
                ("Videos", folderPath(Environment.SpecialFolder.MyVideos)),
                ("Music", folderPath(Environment.SpecialFolder.MyMusic))
            }.Where(place => !string.IsNullOrEmpty(place.Item2) && folderExists(place.Item2) &&
                             seen.Add(place.Item2.TrimEnd('\\', '/'))).ToList();
        }

        /// <summary>A drive as Explorer names it, e.g. "Windows (C:)", or its root alone without a label.</summary>
        public static string DriveName(string root, string volumeLabel)
        {
            var trimmed = root.TrimEnd('\\', '/');
            var name = trimmed.Length > 0 ? trimmed : "/";
            // E.g. "/" labelled "/" on Linux.
            return string.IsNullOrWhiteSpace(volumeLabel) || volumeLabel.TrimEnd('\\', '/') == trimmed
                ? name
                : $"{volumeLabel} ({name})";
        }

        /// <summary>
        /// The sidebar's sections, the empty ones left out: the places, those to open from first, i.e. the recent
        /// files and the records' folder, then the drives, then the folders of the recent files that still exist.
        /// </summary>
        /// <param name="recentFiles">Null when saving: no recent files nor records offered.</param>
        /// <returns>Each section's title and places, a null path going to the recent files.</returns>
        public static List<(string Title, List<(string Name, string Path)> Places)> SidebarSections(
            IEnumerable<(string Name, string Path)> places, string recordsFolder,
            IEnumerable<(string Name, string Path)> drives, IReadOnlyCollection<string> recentFiles,
            Func<string, bool> folderExists)
        {
            var opening = recentFiles != null
                ? new[] { ("Recent", (string)null), ("Records", recordsFolder) }
                : Array.Empty<(string, string)>();
            var recentFolders = (recentFiles ?? Array.Empty<string>()).Select(Path.GetDirectoryName).Distinct()
                .Where(folderExists).Select(folder => (Path.GetFileName(folder.TrimEnd('\\', '/')), folder));

            return new[]
            {
                ("PLACES", opening.Concat(places).ToList()),
                ("DRIVES", drives.ToList()),
                ("RECENT FOLDERS", recentFolders.ToList())
            }.Where(section => section.Item2.Count > 0).ToList();
        }

        /// <summary>Why a folder cannot be listed, from the exception listing it, in words rather than the
        /// exception's message.</summary>
        public static string FolderError(Exception exception)
        {
            return exception switch
            {
                UnauthorizedAccessException or System.Security.SecurityException =>
                    "Can't open this folder: access denied.",
                DirectoryNotFoundException => "Can't open this folder: it no longer exists.",
                _ => "Can't open this folder: it can't be read."
            };
        }

        public enum PathKind
        {
            Invalid,
            Folder,
            File
        }

        /// <summary>
        /// What the path typed in the path bar names: a folder to go to, a file to pick, i.e. an existing file of
        /// the <paramref name="extension"/>, or when saving any valid name in an existing folder, else nothing. A null
        /// <paramref name="extension"/>, choosing a folder, names no file.
        /// </summary>
        /// <returns>The kind, and the full path, without the quotes around it, if any.</returns>
        public static (PathKind Kind, string Path) ParsePath(string text, string extension, bool saving,
            Func<string, bool> folderExists, Func<string, bool> fileExists)
        {
            string path;

            try
            {
                path = text?.Trim().Trim('"');
                // Not relative to the process' folder.
                if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
                    return (PathKind.Invalid, null);

                path = Path.GetFullPath(path);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return (PathKind.Invalid, null);
            }

            if (folderExists(path))
                return (PathKind.Folder, path);

            if (extension == null && !saving)
                return (PathKind.Invalid, null);

            var isFile = saving
                ? IsValidFileName(Path.GetFileName(path)) && folderExists(Path.GetDirectoryName(path))
                : path.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase) && fileExists(path);
            return isFile ? (PathKind.File, path) : (PathKind.Invalid, null);
        }

        // Opens a file of the extensions, saves one under a name, or chooses a folder, with no extension: the folders
        // alone are then listed, and the files it would replace counted by replacedIn.
        private static VisualElement Open(VisualElement root, string title, Mode mode,
            IReadOnlyList<string> extensions, string folder, string name, Func<string, int> replacedIn,
            Action<string> picked, Action cancelled)
        {
            var saving = mode == Mode.Save;
            var choosingFolder = mode == Mode.ChooseFolder;
            var extension = choosingFolder ? null : extensions[0];
            // The records' own: none for the files saved.
            var recentFiles = mode == Mode.Open ? RecentFiles() : null;
            var isRecord = extension == "plm";
            var folderPrefsKey = mode switch
            {
                Mode.Save => LastSaveFolderPrefsKey,
                Mode.ChooseFolder => LastChosenFolderPrefsKey,
                _ => LastFolderPrefsKey
            };
            var filesText = choosingFolder ? "folders" : $".{extension} files";
            var entries = new List<Entry>();
            var back = new Stack<DirectoryInfo>();
            var forward = new Stack<DirectoryInfo>();
            var filter = "";
            PickerWindow<Entry> window = null;
            // Null while the recent files are shown.
            DirectoryInfo current = null;

            var backButton = NavButton("back", "Back (Alt+Left)");
            var forwardButton = NavButton("forward", "Forward (Alt+Right)");
            var upButton = NavButton("up", "Up (Alt+Up, Backspace)");
            var breadcrumb = new VisualElement();
            breadcrumb.AddToClassList("file-dialog__breadcrumb");
            breadcrumb.RegisterCallback<GeometryChangedEvent>(_ => FitBreadcrumb(breadcrumb));
            var toolbar = new VisualElement();
            toolbar.AddToClassList("file-dialog__toolbar");
            toolbar.Add(backButton);
            toolbar.Add(forwardButton);
            toolbar.Add(upButton);
            toolbar.Add(breadcrumb);

            // The breadcrumb as text, to type, paste or copy a path into, by clicking beside its folders or Ctrl+L.
            var pathField = new TextField();
            pathField.AddToClassList("file-dialog__path");
            var pathError = new Label("Folder not found");
            pathError.AddToClassList("file-dialog__path-error");
            toolbar.Add(pathField);
            toolbar.Add(pathError);

            var search = new SearchFieldElement { Placeholder = $"Filter {filesText}" };
            search.AddToClassList("file-dialog__search");
            toolbar.Add(search);

            var sidebar = new ScrollView();
            PickerRequest<Entry> request = null;

            // Saving: the file's name and format, beside the buttons. Saving or choosing a folder: the question
            // replacing them before files are overwritten.
            VisualElement saveRow = null;
            TextField nameField = null;
            VisualElement footer = null;
            VisualElement overwritePrompt = null;
            Label overwrittenName = null;
            Label overwriteQuestion = null;
            string overwritten = null;

            string SavedPath() => Path.Combine(current.FullName,
                WithExtension(nameField.value, extension, extensions));

            if (saving)
            {
                nameField = new TextField { value = WithExtension(name, extension, extensions) };
                nameField.AddToClassList("file-dialog__name");
                var formatField = new DropdownField(extensions.Select(format => format.ToUpperInvariant()).ToList(), 0)
                    { tooltip = "Format of the file" };
                formatField.AddToClassList("file-dialog__format");
                saveRow = new VisualElement();
                saveRow.AddToClassList("file-dialog__save");
                saveRow.Add(new Label("File name:"));
                saveRow.Add(nameField);
                saveRow.Add(formatField);

                nameField.RegisterValueChangedCallback(evt =>
                {
                    // Saying why Save is disabled.
                    var error = FileNameError(evt.newValue);
                    nameField.EnableInClassList("file-dialog__name--invalid", error != null);
                    nameField.tooltip = error;

                    // E.g. "view.exr" typed while PNG is chosen saves an EXR.
                    if (error == null && FormatOf(evt.newValue, extensions) is var format and >= 0 &&
                        format != formatField.index)
                        formatField.index = format;

                    window?.RefreshStatus();
                });
                formatField.RegisterValueChangedCallback(_ =>
                {
                    extension = extensions[formatField.index];
                    filesText = $".{extension} files";
                    search.Placeholder = $"Filter {filesText}";
                    nameField.value = WithExtension(nameField.value, extension, extensions);
                    Refresh();
                });
            }

            if (saving || choosingFolder)
            {
                // The name shortened rather than the question.
                overwrittenName = new Label();
                overwrittenName.AddToClassList("file-dialog__overwrite-name");
                overwriteQuestion = new Label();
                overwriteQuestion.AddToClassList("file-dialog__overwrite-text");
                var keepButton = new Button(() => ShowOverwritePrompt(null, 0))
                    { text = "Back", tooltip = saving ? "Back to the file name (Esc)" : "Back to the folders (Esc)" };
                var replaceButton = new Button(() => Pick(overwritten)) { text = "Replace" };
                replaceButton.AddToClassList("picker-window__confirm");
                overwritePrompt = new VisualElement();
                overwritePrompt.AddToClassList("picker-window__footer");
                overwritePrompt.AddToClassList("file-dialog__overwrite");
                overwritePrompt.Add(overwrittenName);
                overwritePrompt.Add(overwriteQuestion);
                overwritePrompt.Add(keepButton);
                overwritePrompt.Add(replaceButton);
            }

            // Asks whether to replace the file at the path, or the files in the folder at the path, instead of the
            // footer; back to the footer for null.
            void ShowOverwritePrompt(string path, int count)
            {
                overwritten = path;
                (overwrittenName.text, overwriteQuestion.text) =
                    ReplaceQuestion(saving ? Path.GetFileName(path) : null, count);
                overwritePrompt.style.display = path != null ? DisplayStyle.Flex : DisplayStyle.None;
                footer.style.display = path != null ? DisplayStyle.None : DisplayStyle.Flex;
                (path != null ? overwritePrompt.Q<Button>(className: "picker-window__confirm")
                    : saving ? nameField : (Focusable)window.Q<MultiColumnListView>()).Focus();
            }

            // Whether what the path would replace is asked about first: once, confirming again replaces it, e.g.
            // Enter on the question.
            bool AsksToOverwrite(string path)
            {
                var count = path == overwritten ? 0
                    : choosingFolder ? replacedIn(path)
                    : File.Exists(path) ? 1 : 0;
                if (count == 0)
                    return false;

                ShowOverwritePrompt(path, count);
                return true;
            }

            void Remember(string path)
            {
                if (mode == Mode.Open)
                    AddRecentFile(path);

                PlayerPrefs.SetString(folderPrefsKey, choosingFolder ? path : Path.GetDirectoryName(path));
                PlayerPrefs.Save();
            }

            // Outside of the window's own confirmation, which closes it itself.
            void Pick(string path)
            {
                window.RemoveFromHierarchy();
                Remember(path);
                picked(path);
            }

            void EditPath(bool editing)
            {
                breadcrumb.style.display = editing ? DisplayStyle.None : DisplayStyle.Flex;
                pathField.style.display = editing ? DisplayStyle.Flex : DisplayStyle.None;
                pathError.style.display = DisplayStyle.None;

                if (!editing)
                    return;

                pathField.SetValueWithoutNotify(current?.FullName ?? "");
                pathField.schedule.Execute(() =>
                {
                    pathField.Focus();
                    pathField.SelectAll();
                });
            }

            // Goes to the folder typed, or picks the file, as Open or Save would.
            void SubmitPath()
            {
                var (kind, path) = ParsePath(pathField.value, extension, saving, Directory.Exists, File.Exists);

                if (kind == PathKind.Invalid)
                {
                    pathError.style.display = DisplayStyle.Flex;
                    return;
                }

                EditPath(false);

                if (kind == PathKind.Folder)
                    Navigate(new DirectoryInfo(path));
                else if (!saving)
                    Pick(path);
                else
                {
                    Navigate(new DirectoryInfo(Path.GetDirectoryName(path)));
                    nameField.value = Path.GetFileName(path);

                    if (!AsksToOverwrite(SavedPath()))
                        Pick(SavedPath());
                }
            }

            EditPath(false);
            breadcrumb.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.target == breadcrumb)
                    EditPath(true);
            });
            pathField.RegisterValueChangedCallback(_ => pathError.style.display = DisplayStyle.None);
            pathField.RegisterCallback<FocusOutEvent>(_ => EditPath(false));
            pathField.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
                    SubmitPath();
                else if (evt.keyCode == KeyCode.Escape)
                {
                    EditPath(false);
                    window.Q<MultiColumnListView>().Focus();
                }
                else
                    return;

                // Not confirming nor cancelling the dialog.
                evt.StopPropagation();
            });

            void Refresh()
            {
                entries.Clear();

                try
                {
                    var infos = current == null
                        ? recentFiles.Where(File.Exists).Select(path => (FileSystemInfo)new FileInfo(path))
                        : current.EnumerateDirectories().Where(IsVisible).OrderBy(info => info.Name)
                            .Concat<FileSystemInfo>(current.EnumerateFiles().Where(IsVisible)
                                .OrderBy(info => info.Name));

                    entries.AddRange(infos
                        .Where(info => info is DirectoryInfo || extension != null &&
                                       info.Name.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase))
                        .Where(info => info.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                        .Select(info => new Entry
                        {
                            Info = info, IsFolder = info is DirectoryInfo,
                            Duration = isRecord && info is FileInfo ? ReadDuration(info.FullName) : null
                        }));

                    request.EmptyText = filter.Length > 0 ? "Nothing matches the filter"
                        : current == null ? $"No recent .{extension} file"
                        : choosingFolder ? "No folder here"
                        : $"No folder or .{extension} file here";
                    request.ErrorText = null;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or
                                              System.Security.SecurityException)
                {
                    entries.Clear();
                    request.ErrorText = FolderError(e);
                }

                backButton.SetEnabled(back.Count > 0);
                forwardButton.SetEnabled(forward.Count > 0);
                upButton.SetEnabled(current?.Parent != null);
                RefreshBreadcrumb(breadcrumb, current, GoTo);
                HighlightPlace(sidebar, current);
                window?.Reload();
            }

            // Through the history, by the back and forward buttons, or to a new folder, forgetting the forward one.
            void Navigate(DirectoryInfo folder, bool remember = true)
            {
                if (remember)
                {
                    back.Push(current);
                    forward.Clear();
                }

                current = folder;
                // Filtering another folder would hide its subfolders too.
                filter = "";
                search.SetValueWithoutNotify("");
                Refresh();
                window?.Q<MultiColumnListView>().Focus();
            }

            // Null for the recent files.
            void GoTo(DirectoryInfo folder) => Navigate(folder);

            void GoBack()
            {
                forward.Push(current);
                Navigate(back.Pop(), false);
            }

            void GoForward()
            {
                back.Push(current);
                Navigate(forward.Pop(), false);
            }

            void GoUp() => Navigate(current.Parent);

            backButton.clicked += GoBack;
            forwardButton.clicked += GoForward;
            upButton.clicked += GoUp;

            search.RegisterValueChangedCallback(evt =>
            {
                filter = evt.newValue ?? "";
                Refresh();
            });
            // Down goes to the first item; Enter opens the only one, the window confirming it.
            search.RegisterCallback<KeyDownEvent>(evt =>
            {
                var list = window.Q<MultiColumnListView>();
                var enter = evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter;

                if (evt.keyCode == KeyCode.DownArrow && entries.Count > 0)
                {
                    list.Focus();
                    list.SetSelection(0);
                }
                else if (enter && entries.Count == 1)
                    list.SetSelection(0);
                else if (enter)
                    evt.StopPropagation();
            });

            FillSidebar(sidebar, recentFiles, GoTo);

            request = new PickerRequest<Entry>
            {
                Title = title,
                Items = () => entries,
                Key = entry => entry.Info.FullName,
                Columns = new[]
                {
                    new PickerColumn<Entry>
                    {
                        Title = "Name", Width = 300, Stretch = true, Text = entry => entry.Info.Name,
                        Icon = entry => entry.IsFolder ? FolderIcon : FileIcon,
                        SortKey = entry => entry.Key(entry.Info.Name)
                    },
                    isRecord
                        ? new PickerColumn<Entry>
                        {
                            Title = "Duration", Width = 80,
                            Text = entry => entry.Duration is { } duration
                                ? ObjectPickerWindow.FormatTime(duration)
                                : "",
                            SortKey = entry => entry.Key(entry.Duration ?? 0)
                        }
                        : null,
                    // Predicting how long a record takes to load.
                    new PickerColumn<Entry>
                    {
                        Title = "Size", Width = 70, AlignRight = true,
                        Text = entry => entry.Info is FileInfo file ? FormatSize(file.Length) : "",
                        SortKey = entry => entry.Key(entry.Info is FileInfo file ? file.Length : 0)
                    },
                    new PickerColumn<Entry>
                    {
                        Title = "Modified", Width = 130,
                        Text = entry => entry.Info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        SortKey = entry => entry.Key(entry.Info.LastWriteTime)
                    }
                }.Where(column => column != null).ToArray(),
                Tooltip = entry => entry.Info.FullName,
                EmptyText = choosingFolder ? "No folder here" : $"No folder or .{extension} file here",
                ConfirmText = mode switch { Mode.Save => "Save", Mode.ChooseFolder => "Choose folder", _ => "Open" },
                // Cancelling at startup leaves the viewer without a record: not on a stray click.
                CancelsOnBackdropClick = false,
                // The folder chosen unless one is selected, which confirming opens.
                Status = choosingFolder
                    ? selection => selection.Count == 1 ? selection.First() : current?.FullName ?? ""
                    : Describe,
                Toolbar = toolbar,
                Sidebar = sidebar,
                Footer = saveRow,
                OpenInPlace = entry =>
                {
                    if (entry.IsFolder)
                        GoTo((DirectoryInfo)entry.Info);

                    return entry.IsFolder;
                },
                CanConfirm = mode switch
                {
                    Mode.Save => _ => current != null && IsValidFileName(nameField.value),
                    Mode.ChooseFolder => _ => current != null,
                    _ => null
                },
                // A file selected is the one to replace.
                SelectionChanged = saving
                    ? selection =>
                    {
                        if (selection.Count == 1 && File.Exists(selection.First()))
                            nameField.value = Path.GetFileName(selection.First());
                    }
                    : null,
                Confirming = mode switch
                {
                    Mode.Save => _ => !AsksToOverwrite(SavedPath()),
                    Mode.ChooseFolder => _ => !AsksToOverwrite(current.FullName),
                    _ => null
                },
                Confirmed = picks =>
                {
                    var path = mode switch
                    {
                        Mode.Save => SavedPath(),
                        Mode.ChooseFolder => current.FullName,
                        _ => picks[0].Info.FullName
                    };
                    Remember(path);
                    picked(path);
                },
                Cancelled = cancelled
            };

            current = new DirectoryInfo(folder ?? new[]
            {
                PlayerPrefs.GetString(folderPrefsKey, ""),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                RecordsFolder()
            }.First(path => !string.IsNullOrEmpty(path) && Directory.Exists(path)));
            Refresh();
            window = PickerWindow<Entry>.Show(root, request);
            window.AddToClassList("file-dialog");

            if (overwritePrompt != null)
            {
                footer = window.Q(className: "picker-window__footer");
                footer.parent.Add(overwritePrompt);
                ShowOverwritePrompt(null, 0);
                // Esc dismisses the question only, before the window's own handler closes it.
                window.RegisterCallback<KeyDownEvent>(evt =>
                {
                    if (evt.keyCode != KeyCode.Escape || overwritten == null)
                        return;

                    ShowOverwritePrompt(null, 0);
                    evt.StopPropagation();
                }, TrickleDown.TrickleDown);
            }

            if (saving)
            {
                // The name typed over, its extension kept.
                nameField.schedule.Execute(() => nameField.SelectRange(0,
                    Path.GetFileNameWithoutExtension(nameField.value).Length));
            }

            window.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.L && evt.actionKey)
                {
                    EditPath(true);
                    evt.StopPropagation();
                    return;
                }

                // As in Explorer; Backspace not while typing in a field.
                (Button Button, Action Go) shortcut = evt.altKey
                    ? evt.keyCode switch
                    {
                        KeyCode.LeftArrow => (backButton, GoBack),
                        KeyCode.RightArrow => (forwardButton, GoForward),
                        KeyCode.UpArrow => (upButton, GoUp),
                        _ => (null, null)
                    }
                    : evt.keyCode == KeyCode.Backspace &&
                      (evt.target as VisualElement)?.GetFirstOfType<TextField>() == null
                        ? (upButton, GoUp)
                        : (null, null);

                if (shortcut.Button == null || !shortcut.Button.enabledSelf)
                    return;

                shortcut.Go();
                evt.StopPropagation();
            });
            return window;
        }

        private static Button NavButton(string name, string tooltip)
        {
            var button = new Button { name = name, tooltip = tooltip };
            button.AddToClassList("file-dialog__nav");
            return button;
        }

        private static bool IsVisible(FileSystemInfo info)
        {
            return (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0;
        }

        // A folder of the breadcrumb, after a separator unless it is the first.
        private sealed class Crumb : VisualElement
        {
            public readonly DirectoryInfo Folder;

            /// <summary>Its width when shown in full, once laid out.</summary>
            public float Width;

            public Crumb(string text, DirectoryInfo folder, bool separated, Action clicked)
            {
                Folder = folder;
                AddToClassList("file-dialog__segment");

                if (separated)
                {
                    var separator = new Label("›");
                    separator.AddToClassList("file-dialog__crumb-separator");
                    Add(separator);
                }

                // Not a tab stop on the way to the list: Ctrl+L types a path instead.
                var button = new Button(clicked) { text = text.Length > 0 ? text : "/", focusable = false };
                button.AddToClassList("file-dialog__crumb");
                Add(button);
            }
        }

        // The folders from the root to the current one, each going to its folder when clicked. Those that do not fit
        // are collapsed, first to last, into an ellipsis going to the last of them.
        private static void RefreshBreadcrumb(VisualElement breadcrumb, DirectoryInfo current,
            Action<DirectoryInfo> goTo)
        {
            breadcrumb.Clear();
            // Going to the last folder collapsed.
            var ellipsis = new Crumb("…", null, false, () => goTo(breadcrumb.Children().OfType<Crumb>()
                .Last(crumb => crumb.style.display == DisplayStyle.None).Folder));
            breadcrumb.Add(ellipsis);

            if (current == null)
            {
                ellipsis.style.display = DisplayStyle.None;
                breadcrumb.Add(new Crumb("Recent", null, false, () => goTo(null)));
                return;
            }

            var folders = new List<DirectoryInfo>();

            for (var folder = current; folder != null; folder = folder.Parent)
                folders.Insert(0, folder);

            foreach (var folder in folders)
            {
                var text = folder.Parent == null ? folder.FullName.TrimEnd('\\', '/') : folder.Name;
                breadcrumb.Add(new Crumb(text, folder, folder.Parent != null, () => goTo(folder)));
            }

            var last = (Crumb)breadcrumb[breadcrumb.childCount - 1];
            last.AddToClassList("file-dialog__segment--current");

            // Every crumb is shown until measured, once laid out.
            last.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                if (ellipsis.Width > 0)
                    return;

                foreach (var crumb in breadcrumb.Children().OfType<Crumb>())
                    crumb.Width = crumb.layout.width;

                // Shrinking before being measured would store its truncated width.
                last.AddToClassList("file-dialog__segment--measured");
                FitBreadcrumb(breadcrumb);
            });
        }

        private static void FitBreadcrumb(VisualElement breadcrumb)
        {
            var crumbs = breadcrumb.Children().OfType<Crumb>().ToList();
            var ellipsis = crumbs[0];

            if (ellipsis.Width <= 0 || crumbs.Count < 2)
                return;

            var available = breadcrumb.contentRect.width;
            var width = crumbs.Skip(1).Sum(crumb => crumb.Width);
            var hidden = 0;

            // Never the current folder.
            while (width > available && hidden < crumbs.Count - 2)
            {
                width -= crumbs[1 + hidden].Width;

                if (hidden == 0)
                    width += ellipsis.Width;

                hidden++;
            }

            ellipsis.style.display = hidden > 0 ? DisplayStyle.Flex : DisplayStyle.None;

            for (var index = 1; index < crumbs.Count; index++)
                crumbs[index].style.display = index <= hidden ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private static void FillSidebar(VisualElement sidebar, IReadOnlyCollection<string> recentFiles,
            Action<DirectoryInfo> goTo)
        {
            var recordsFolder = RecordsFolder();
            var drives = DriveInfo.GetDrives()
                .Where(drive => drive.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network &&
                                drive.IsReady)
                .Select(drive => (DriveName(drive.Name, drive.VolumeLabel), drive.RootDirectory.FullName));

            foreach (var (title, places) in SidebarSections(Places(Environment.GetFolderPath, Directory.Exists),
                         recordsFolder, drives, recentFiles, Directory.Exists))
            {
                var label = new Label(title);
                label.AddToClassList("file-dialog__section");
                sidebar.Add(label);

                foreach (var (text, path) in places)
                {
                    var place = new Button(() => goTo(path == null ? null : new DirectoryInfo(path)))
                    {
                        text = text, userData = path,
                        tooltip = path == recordsFolder
                            ? "Unity apps' data: records are under <Company>/<Product>"
                            : path
                    };
                    place.style.backgroundImage = Icons.Load(title switch
                    {
                        "DRIVES" => "UI/Images/Dark/place-drive",
                        "RECENT FOLDERS" => FolderIcon,
                        _ => "UI/Images/Dark/place-" + text.ToLowerInvariant()
                    });
                    place.AddToClassList("file-dialog__place");
                    sidebar.Add(place);
                }
            }
        }

        // Marks the places going to the folder shown, or to the recent files for null.
        private static void HighlightPlace(VisualElement sidebar, DirectoryInfo current)
        {
            var shown = current?.FullName.TrimEnd('\\', '/');

            sidebar.Query<Button>(className: "file-dialog__place").ForEach(place =>
                place.EnableInClassList("file-dialog__place--current",
                    string.Equals((place.userData as string)?.TrimEnd('\\', '/'), shown,
                        StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Where Unity applications keep their data, the records of the PLUME recorder included: the folder of the
        /// companies of <see cref="Application.persistentDataPath"/>, e.g. AppData/LocalLow on Windows.
        /// </summary>
        private static string RecordsFolder()
        {
            var companies = Directory.GetParent(Application.persistentDataPath)?.Parent;
            return companies is { Exists: true } ? companies.FullName : Application.persistentDataPath;
        }

        /// <summary>The duration of the record, in nanoseconds, from its .meta file rather than the record itself.
        /// </summary>
        private static ulong? ReadDuration(string recordPath)
        {
            try
            {
                using var meta = File.OpenRead(recordPath + ".meta");
                RecordMetadata.Parser.ParseDelimitedFrom(meta);
                return RecordMetrics.Parser.ParseDelimitedFrom(meta).Duration;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or
                                          InvalidProtocolBufferException)
            {
                return null;
            }
        }

        // The path of the file or folder selected: where it is, in the recent files.
        private static string Describe(IReadOnlyCollection<string> selection)
        {
            return selection.Count == 1 ? selection.First() : "";
        }

        private static string FormatSize(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            var size = (double)bytes;
            var unit = 0;

            for (; size >= 1024 && unit < units.Length - 1; unit++)
                size /= 1024;

            return unit == 0 ? $"{bytes} B" : $"{size:0.#} {units[unit]}";
        }

        /// <summary>The files last picked to open, the latest first.</summary>
        public static List<string> RecentFiles()
        {
            return PlayerPrefs.GetString(RecentPrefsKey, "")
                .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        /// <summary>Moves <paramref name="path"/> to the top of <see cref="RecentFiles"/>.</summary>
        public static void AddRecentFile(string path)
        {
            var files = RecentFiles().Prepend(path).Distinct().Take(MaxRecentFiles);
            PlayerPrefs.SetString(RecentPrefsKey, string.Join("\n", files));
            PlayerPrefs.Save();
        }
    }
}
