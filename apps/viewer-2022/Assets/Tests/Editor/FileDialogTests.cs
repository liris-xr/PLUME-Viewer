using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using NUnit.Framework;
using PLUME.Viewer.Pickers;
using UnityEngine.UIElements;

namespace PLUME.Tests
{
    public class FileDialogTests
    {
        private static readonly string[] Formats = { "png", "jpg", "exr" };

        [TestCase("view", "png", "view.png")]
        [TestCase("view.png", "jpg", "view.jpg")]
        [TestCase("view.PNG", "exr", "view.exr")]
        [TestCase("v1.2", "png", "v1.2.png")]
        [TestCase("  view.exr ", "png", "view.png")]
        [TestCase("record_2026-12-04T08-55-31Z_t12.40s_depth", "png",
            "record_2026-12-04T08-55-31Z_t12.40s_depth.png")]
        public void WithExtensionReplacesOnlyAFormatsExtension(string name, string extension, string expected)
        {
            Assert.AreEqual(expected, FileDialog.WithExtension(name, extension, Formats));
        }

        [TestCase("view.exr", 2)]
        [TestCase(" view.JPG ", 1)]
        [TestCase("view", -1)]
        [TestCase("v1.2", -1)]
        public void FormatOfFindsTheFormatOfTheExtensionTyped(string name, int expected)
        {
            Assert.AreEqual(expected, FileDialog.FormatOf(name, Formats));
        }

        [TestCase("view.png", true)]
        [TestCase("view", true)]
        [TestCase("", false)]
        [TestCase("   ", false)]
        [TestCase(".png", false)]
        [TestCase("a/b.png", false)]
        public void IsValidFileName(string name, bool expected)
        {
            Assert.AreEqual(expected, FileDialog.IsValidFileName(name));
        }

        [TestCase("view.png", null)]
        [TestCase("", "Type a file name")]
        [TestCase("  ", "Type a file name")]
        [TestCase(".png", "Type a file name")]
        [TestCase("a/b.png", "A file name can't contain \\ / : * ? \" < > |")]
        [TestCase("a<b", "A file name can't contain \\ / : * ? \" < > |")]
        public void FileNameErrorSaysWhy(string name, string expected)
        {
            Assert.AreEqual(expected, FileDialog.FileNameError(name));
        }

        [Test]
        public void FolderErrorSaysWhyInWords()
        {
            Assert.AreEqual("Can't open this folder: access denied.",
                FileDialog.FolderError(new UnauthorizedAccessException("Access to the path 'C:\\x' is denied.")));
            Assert.AreEqual("Can't open this folder: it no longer exists.",
                FileDialog.FolderError(new DirectoryNotFoundException()));
            Assert.AreEqual("Can't open this folder: it can't be read.", FileDialog.FolderError(new IOException()));
        }

        private static readonly string Home = Path.GetFullPath("/plume/home");
        private static readonly string Downloads = Path.Combine(Home, "Downloads");
        private static readonly string Record = Path.Combine(Home, "a.plm");

        private static string FolderPath(Environment.SpecialFolder folder)
        {
            return folder switch
            {
                Environment.SpecialFolder.UserProfile => Home,
                Environment.SpecialFolder.DesktopDirectory => Path.Combine(Home, "Desktop"),
                // Mapped to Home, as on some systems.
                Environment.SpecialFolder.MyDocuments => Home,
                Environment.SpecialFolder.MyPictures => Path.Combine(Home, "Pictures"),
                Environment.SpecialFolder.MyMusic => "",
                _ => Path.Combine(Home, "Missing")
            };
        }

        [Test]
        public void PlacesSkipMissingFoldersAndKeepTheFirstOfAPath()
        {
            var folders = new HashSet<string>
                { Home, Downloads, Path.Combine(Home, "Desktop"), Path.Combine(Home, "Pictures") };

            var places = FileDialog.Places(FolderPath, folders.Contains);

            CollectionAssert.AreEqual(new[]
            {
                ("Home", Home), ("Desktop", Path.Combine(Home, "Desktop")), ("Downloads", Downloads),
                ("Pictures", Path.Combine(Home, "Pictures"))
            }, places);
        }

        [Test]
        public void PlacesSkipDownloadsWhenMissing()
        {
            var places = FileDialog.Places(FolderPath, path => path == Home);

            CollectionAssert.AreEqual(new[] { ("Home", Home) }, places);
        }

        [TestCase("C:\\", "Windows", "Windows (C:)")]
        [TestCase("D:\\", "", "D:")]
        // Mono's label on Windows: the root itself.
        [TestCase("D:\\", "D:\\", "D:")]
        [TestCase("G:\\", null, "G:")]
        [TestCase("/", "/", "/")]
        [TestCase("/media/usb/", "USB", "USB (/media/usb)")]
        public void DriveNameShowsItsLabel(string root, string label, string expected)
        {
            Assert.AreEqual(expected, FileDialog.DriveName(root, label));
        }

        private static readonly (string, string)[] Drives = { ("Windows (C:)", "C:\\") };

        private static List<(string Title, List<(string Name, string Path)> Places)> Sections(
            IReadOnlyCollection<string> recentFiles)
        {
            return FileDialog.SidebarSections(new[] { ("Home", Home) }, "/records", Drives, recentFiles,
                folder => folder == Home);
        }

        [Test]
        public void SidebarOffersRecentFilesRecordsAndRecentFoldersWhenOpening()
        {
            var sections = Sections(new[] { Record, Path.Combine(Home, "b.plm"), "/gone/c.plm" });

            CollectionAssert.AreEqual(new[] { "PLACES", "DRIVES", "RECENT FOLDERS" },
                sections.ConvertAll(section => section.Title));
            CollectionAssert.AreEqual(new[] { ("Recent", (string)null), ("Records", "/records"), ("Home", Home) },
                sections[0].Places);
            CollectionAssert.AreEqual(Drives, sections[1].Places);
            CollectionAssert.AreEqual(new[] { ("home", Home) }, sections[2].Places);
        }

        [Test]
        public void SidebarOffersOnlyFoldersWhenSaving()
        {
            var sections = Sections(null);

            CollectionAssert.AreEqual(new[] { "PLACES", "DRIVES" }, sections.ConvertAll(section => section.Title));
            CollectionAssert.AreEqual(new[] { ("Home", Home) }, sections[0].Places);
        }

        private static (FileDialog.PathKind, string) Parse(string text, bool saving = false)
        {
            return FileDialog.ParsePath(text, "plm", saving, path => path == Home || path == Downloads,
                path => path == Record);
        }

        [Test]
        public void ParsePathFindsAFolder()
        {
            Assert.AreEqual((FileDialog.PathKind.Folder, Downloads), Parse($"  \"{Downloads}\" "));
            Assert.AreEqual((FileDialog.PathKind.Folder, Home), Parse(Path.Combine(Downloads, "..")));
        }

        [Test]
        public void ParsePathFindsAFileOfTheExtension()
        {
            Assert.AreEqual((FileDialog.PathKind.File, Record), Parse(Record));
            Assert.AreEqual(FileDialog.PathKind.Invalid, Parse(Path.Combine(Home, "a.txt")).Item1);
        }

        [Test]
        public void ParsePathWhenSavingTakesANameInAFolder()
        {
            var path = Path.Combine(Downloads, "view.png");
            Assert.AreEqual((FileDialog.PathKind.File, path), Parse(path, true));
            Assert.AreEqual(FileDialog.PathKind.Invalid, Parse(Path.Combine(Home, "Missing", "view.png"), true).Item1);
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("relative/folder")]
        [TestCase("/plume/home/missing")]
        [TestCase("C:\0bad")]
        public void ParsePathRejectsWhatIsNotFound(string text)
        {
            Assert.AreEqual((FileDialog.PathKind.Invalid, (string)null), Parse(text));
        }

        [Test]
        public void ParsePathWhenChoosingAFolderFindsFoldersOnly()
        {
            static (FileDialog.PathKind, string) ParseFolder(string text) =>
                FileDialog.ParsePath(text, null, false, path => path == Home, path => path == Record);

            Assert.AreEqual((FileDialog.PathKind.Folder, Home), ParseFolder(Home));
            Assert.AreEqual(FileDialog.PathKind.Invalid, ParseFolder(Record).Item1);
        }

        [Test]
        public void ADialogAskedNoMore_IsClosed_Unanswered()
        {
            var root = new VisualElement();
            using var asking = new CancellationTokenSource();
            var answered = false;
            FileDialog.Show(root, "Open record", "plm", Path.GetTempPath(), _ => answered = true,
                () => answered = true, asking.Token);
            Assert.That(root.Q(className: "file-dialog"), Is.Not.Null);

            asking.Cancel();

            Assert.That(root.Q(className: "file-dialog"), Is.Null);
            Assert.That(answered, Is.False);
        }

        [TestCase(null, 3, "3 files", "already exist. Replace?")]
        [TestCase(null, 1, "1 file", "already exists. Replace?")]
        [TestCase("view.png", 1, "view.png", "already exists. Replace?")]
        public void ReplaceQuestionCountsTheFilesReplaced(string file, int count, string subject, string question)
        {
            Assert.AreEqual((subject, question), FileDialog.ReplaceQuestion(file, count));
        }
    }
}
