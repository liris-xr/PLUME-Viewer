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
    }
}
