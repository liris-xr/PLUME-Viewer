using System.IO;
using System.Linq;
using NUnit.Framework;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Samples.ProximityPerObject;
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
        private GameObject _host;

        [SetUp]
        public void LoadRecord()
        {
            _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            _record = RecordQueriesTests.WriteRecord(_path);
            _modules = RecordQueriesTests.Modules();
            _host = new GameObject("Analysis");
        }

        [TearDown]
        public void DisposeRecord()
        {
            Object.DestroyImmediate(_host);
            Object.DestroyImmediate(_modules);
            _record.Dispose();
            File.Delete(_path);
        }

        [Test]
        public void TheImportedSample_IsThePackagesOwn_MetasIncluded()
        {
            var sample = PackageSample.FindByPackage("fr.liris.plume.viewer", null)
                .Single(s => s.displayName == "Proximity per Object");

            string[] Files(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(root, file)).OrderBy(file => file).ToArray();

            Assert.That(Files(sample.importPath), Is.EqualTo(Files(sample.resolvedPath)));
            foreach (var file in Files(sample.resolvedPath))
                Assert.That(File.ReadAllBytes(Path.Combine(sample.importPath, file)),
                    Is.EqualTo(File.ReadAllBytes(Path.Combine(sample.resolvedPath, file))), file);
        }

        [Test]
        public void AnObject_GetsTheTimeItIsWithinReachOfTheHead_OneNeverWithinReach_Nothing()
        {
            var analysis = _host.AddComponent<ProximityAnalysis>();
            ProximityResult result = null;
            analysis.GeneratingResultChanged += () => result ??= analysis.GeneratingResult;

            // From the parent at the origin: the child at 2, 4, 6 then 8 along x, the late object at the origin from 20.
            RecordQueriesTests.Run(analysis.RunGeneration(analysis.GenerationOf(
                new ProximityParameters { Head = RecordQueriesTests.Parent, Reach = 1 },
                new RecordQueries(_record, null, _modules.transform, 0, 35))));

            Assert.That(analysis.LastGenerationCompleted, Is.True);
            var row = result.TableOf(_ => "").Rows.Single();
            Assert.That(row[1], Is.EqualTo(RecordQueriesTests.Late.ToString("N")));
            Assert.That((float)row[2], Is.EqualTo(15e-9f).Within(1e-12f), "held from 20 to 35 ns, in seconds");
        }
    }
}
