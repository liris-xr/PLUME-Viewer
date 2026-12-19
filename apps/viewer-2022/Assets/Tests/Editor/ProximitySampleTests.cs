using System.IO;
using System.Linq;
using NUnit.Framework;
using PLUME.Viewer.Samples.ProximityPerObject;
using PLUME.Viewer;
using UnityEngine;
using Object = UnityEngine.Object;
using PackageSample = UnityEditor.PackageManager.UI.Sample;

namespace PLUME.Tests
{
    // The package's sample addon, imported in this project where Package Manager imports it, so that it compiles here
    // against the package's public interface only.
    public class ProximitySampleTests
    {
        private string _path;
        private Record _record;
        private GameObject _modules;

        [SetUp]
        public void LoadRecord()
        {
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            _record = RecordQueriesTests.WriteRecord(_path);
            _modules = RecordQueriesTests.Modules();
        }

        [TearDown]
        public void DisposeRecord()
        {
            Object.DestroyImmediate(_modules);
            _record.Dispose();
            File.Delete(_path);
        }

        [Test]
        public void EachImportedSample_IsThePackagesOwn_MetasIncluded()
        {
            string[] Files(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(root, file)).OrderBy(file => file).ToArray();

            foreach (var sample in PackageSample.FindByPackage("fr.liris.plume.viewer", null))
            {
                Assert.That(Files(sample.importPath), Is.EqualTo(Files(sample.resolvedPath)), sample.displayName);
                foreach (var file in Files(sample.resolvedPath))
                    Assert.That(File.ReadAllBytes(Path.Combine(sample.importPath, file)),
                        Is.EqualTo(File.ReadAllBytes(Path.Combine(sample.resolvedPath, file))), file);
            }
        }

        [Test]
        public void AnObject_GetsTheTimeItIsWithinReachOfTheHead_OneNeverWithinReach_Nothing()
        {
            // From the parent at the origin: the child at 2, 4, 6 then 8 along x, the late object at the origin from 20.
            var result = RecordQueriesTests.Generate(new ProximityAnalysis(),
                new ProximityParameters { Head = new RecordedObject<Transform>(RecordQueriesTests.Parent), Reach = 1 },
                _record, _modules, 0, 35);

            var row = result.DurationWithinReach.TableOf(_ => "").Rows.Single();
            Assert.That(row[1], Is.EqualTo(RecordQueriesTests.Late.ToString("N")));
            Assert.That((float)row[2], Is.EqualTo(15e-9f).Within(1e-12f), "held from 20 to 35 ns, in seconds");
        }
    }
}
