using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Interaction;
using PLUME.Viewer.Analysis.Trajectory;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    public class TestGenerationResult : AnalysisModuleResult
    {
    }

    public class TestGenerationModule : AnalysisModuleWithResults<TestGenerationResult>
    {
        public readonly List<bool> Ended = new();

        protected override void OnGenerationEnded(bool completed) => Ended.Add(completed);

        public IEnumerator FailingAfterOneStep(string message)
        {
            yield return null;
            FailGeneration(message);
        }
    }

    public class AnalysisGenerationTests
    {
        private GameObject _host;
        private TestGenerationModule _module;

        [SetUp]
        public void CreateModule()
        {
            _host = new GameObject("Module");
            _module = _host.AddComponent<TestGenerationModule>();
        }

        [TearDown]
        public void DestroyModule() => Object.DestroyImmediate(_host);

        private static IEnumerator Steps(int count, Exception thrown = null)
        {
            for (var i = 0; i < count; i++)
                yield return null;

            if (thrown != null)
                throw thrown;
        }

        private static IEnumerator WithNested(IEnumerator nested)
        {
            yield return nested;
            yield return null;
        }

        private static void RunToEnd(IEnumerator run)
        {
            while (run.MoveNext())
            {
            }
        }

        [Test]
        public void FinishedGeneration_EndsOnceAsCompleted()
        {
            var run = _module.RunGeneration(Steps(3));

            Assert.IsTrue(run.MoveNext());
            Assert.IsTrue(_module.IsGenerating);

            RunToEnd(run);

            Assert.IsFalse(_module.IsGenerating);
            Assert.IsTrue(_module.LastGenerationCompleted);
            CollectionAssert.AreEqual(new[] { true }, _module.Ended);
        }

        [Test]
        public void GenerationFailingForAReason_ShowsItWithoutLogging()
        {
            RunToEnd(_module.RunGeneration(_module.FailingAfterOneStep("Choose the XR camera to generate.")));

            Assert.IsFalse(_module.IsGenerating);
            Assert.IsFalse(_module.LastGenerationCompleted);
            Assert.AreEqual(("Choose the XR camera to generate.", HelpBoxMessageType.Error),
                _module.GenerationMessage);
            CollectionAssert.AreEqual(new[] { false }, _module.Ended);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void UnexpectedException_IsReportedOnceAsAWarningAndEndsOnce()
        {
            LogAssert.Expect(LogType.Warning, new Regex("generation failed \\(internal error\\)"));

            RunToEnd(_module.RunGeneration(Steps(2, new InvalidOperationException("Bug"))));

            Assert.IsFalse(_module.IsGenerating);
            Assert.IsFalse(_module.LastGenerationCompleted);
            Assert.AreEqual(("Generation failed because of an internal error. Details are in the log.",
                    HelpBoxMessageType.Error),
                _module.GenerationMessage);
            CollectionAssert.AreEqual(new[] { false }, _module.Ended);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ExceptionInAYieldedEnumerator_EndsTheGeneration()
        {
            LogAssert.Expect(LogType.Warning, new Regex("generation failed \\(internal error\\)"));

            RunToEnd(_module.RunGeneration(WithNested(Steps(1, new InvalidOperationException("Bug")))));

            Assert.IsFalse(_module.IsGenerating);
            CollectionAssert.AreEqual(new[] { false }, _module.Ended);
        }

        [Test]
        public void CancelledGeneration_EndsOnce()
        {
            var run = _module.RunGeneration(Steps(5));
            run.MoveNext();

            _module.CancelGeneration();
            _module.CancelGeneration();

            Assert.IsFalse(_module.IsGenerating);
            Assert.IsFalse(_module.LastGenerationCompleted);
            Assert.AreEqual(("Generation cancelled. Earlier results are unchanged.", HelpBoxMessageType.Info),
                _module.GenerationMessage);
            CollectionAssert.AreEqual(new[] { false }, _module.Ended);
            LogAssert.NoUnexpectedReceived();
        }
    }

    // The built-in analyses generated over a record, as their panels run them, on the record of RecordQueriesTests.
    public class BuiltInAnalysesTests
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

        // The result generated over [start, end], complete or not.
        private TResult Generate<TResult, TParameters>(AnalysisModule<TResult, TParameters> analysis,
            TParameters parameters, ulong start, ulong end)
            where TResult : AnalysisModuleResult where TParameters : IAnalysisParameters
        {
            TResult result = null;
            analysis.GeneratingResultChanged += () => result ??= analysis.GeneratingResult;
            RecordQueriesTests.Run(analysis.RunGeneration(analysis.GenerationOf(parameters,
                new RecordQueries(_record, null, _modules.transform, start, end))));
            return result;
        }

        [Test]
        public void ATrajectory_HasAPointAtItsRangesStart_AndAtItsEnd()
        {
            var trajectory = _host.AddComponent<TrajectoryAnalysisModule>();

            // The child is at 4, 6 then 8 along x from 10, 20 and 30: one segment, of no teleportation.
            var result = Generate(trajectory, new TrajectoryAnalysisModuleParameters
            {
                ObjectIdentifier = RecordQueriesTests.Child, VisibleMarkers = new string[0],
                TeleportationTolerance = 10, DecimationTolerance = 0.01f
            }, 15, 35);

            Assert.That(trajectory.LastGenerationCompleted, Is.True);
            var points = result.Segments.Single();
            Assert.That((points[0].Time, points[0].Position), Is.EqualTo((15UL, new Vector3(4, 0, 0))));
            Assert.That((points[^1].Time, points[^1].Position), Is.EqualTo((35UL, new Vector3(8, 0, 0))));
        }

        [Test]
        public void AnInteractionHeatmapWithoutInteractions_IsKeptWithAWarning()
        {
            var interactions = _host.AddComponent<InteractionHeatmapAnalysisModule>();

            // The only interaction is at 20.
            var result = Generate(interactions, new InteractionAnalysisModuleParameters
            {
                InteractorsIds = new[] { RecordQueriesTests.Parent }, InteractablesIds = new Guid[0],
                InteractionType = InteractionType.Select
            }, 0, 15);

            Assert.That(interactions.LastGenerationCompleted, Is.True);
            Assert.That(result.IsEmpty, Is.True);
            Assert.That(result.Warnings,
                Is.EqualTo(new[] { "No select interaction of these interactors in this time range." }));
        }

        [Test]
        public void AnEmptyTrajectory_ClaimsNoSegment()
        {
            var trajectory = _host.AddComponent<TrajectoryAnalysisModule>();
            var result = new TrajectoryAnalysisModuleResult(new TrajectoryAnalysisModuleParameters
                { VisibleMarkers = new string[0] });

            Assert.That(result.IsEmpty, Is.True);
            Assert.That(trajectory.CardOf(result, _ => "").Outcome, Is.EqualTo("Segments: 0"));
            Assert.That(result.TableOf(_ => "").ToTsv(), Does.Contain("Segments\t0"));
        }
    }
}
