using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using PLUME.Viewer.Player;
using UnityEngine.TestTools;

namespace PLUME.Tests
{
    /// <summary>
    /// Deletes the bundles extracted when the viewer quits, and those of viewers killed or crashed before. Bundles are
    /// extracted to the temporary folder, under "plume_bundle_&lt;process id&gt;_&lt;guid&gt;".
    /// </summary>
    public class BundleLoaderTests
    {
        private string _folder;

        [SetUp]
        public void CreateFolder()
        {
            _folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            Directory.CreateDirectory(_folder);
        }

        [TearDown]
        public void DeleteFolder() => Directory.Delete(_folder, true);

        private string Extraction(string name)
        {
            var directory = Path.Combine(_folder, name);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "plume_assets"), "");
            return directory;
        }

        [Test]
        public void ABundleExtractedByAViewerNoLongerRunningIsDeleted()
        {
            // No process has this id: on Windows, ids are multiples of 4.
            var stale = Extraction($"plume_bundle_{int.MaxValue}_{Guid.NewGuid():N}");
            var unnamed = Extraction($"plume_bundle_{Guid.NewGuid():N}");

            BundleLoader.DeleteStaleExtractions(_folder);

            Assert.IsFalse(Directory.Exists(stale));
            Assert.IsFalse(Directory.Exists(unnamed));
        }

        [Test]
        public void ABundleExtractedByAViewerRunningIsKept()
        {
            var running = Extraction($"plume_bundle_{Process.GetCurrentProcess().Id}_{Guid.NewGuid():N}");
            var other = Extraction("other_folder");

            BundleLoader.DeleteStaleExtractions(_folder);

            Assert.IsTrue(File.Exists(Path.Combine(running, "plume_assets")));
            Assert.IsTrue(File.Exists(Path.Combine(other, "plume_assets")));
        }

        [Test]
        public void ABundleWithAFileStillOpenIsLeft()
        {
            var stale = Extraction($"plume_bundle_{int.MaxValue}_{Guid.NewGuid():N}");

            using (File.Open(Path.Combine(stale, "plume_assets"), FileMode.Open, FileAccess.Read, FileShare.None))
                BundleLoader.DeleteStaleExtractions(_folder);

            Assert.IsTrue(File.Exists(Path.Combine(stale, "plume_assets")));
        }

        [UnityTest]
        public IEnumerator QuittingDeletesTheBundleOfARecordStillOpen() => UniTask.ToCoroutine(async () =>
        {
            var bundlePath = Path.Combine(_folder, "plume_bundle.zip");
            using (var archive = ZipFile.Open(bundlePath, ZipArchiveMode.Create))
                archive.CreateEntry("plume_scenes");

            var extractedBefore = Directory.GetDirectories(Path.GetTempPath(), "plume_bundle_*");
            // Fails with no asset bundle in it, but is extracted: what matters here.
            try
            {
                await new BundleLoader(bundlePath, null).LoadAsync();
            }
            catch (FileNotFoundException)
            {
            }

            var extracted = Directory.GetDirectories(Path.GetTempPath(), "plume_bundle_*").Except(extractedBefore)
                .Single();
            BundleLoader.DeleteAllExtracted();

            Assert.IsFalse(Directory.Exists(extracted));
        });
    }
}
