using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using PLUME.Viewer.Pickers;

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
                ("Desktop", Path.Combine(Home, "Desktop")), ("Downloads", Downloads), ("Documents", Home),
                ("Pictures", Path.Combine(Home, "Pictures"))
            }, places);
        }

        [Test]
        public void PlacesSkipDownloadsWhenMissing()
        {
            var places = FileDialog.Places(FolderPath, path => path == Home);

            CollectionAssert.AreEqual(new[] { ("Documents", Home) }, places);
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
    }
}
