using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Analysis.Interaction;
using PLUME.Viewer.Analysis.Trajectory;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // The state of a generation the viewer runs, however it ends, and the analysis generating without the viewer.
    public class AnalysisGenerationTests
    {
        private FillingAnalysis _analysis;
        private FillingResult _result;

        [SetUp]
        public void CreateAnalysis()
        {
            _analysis = new FillingAnalysis();
            _result = new FillingResult();
        }

        [TearDown]
        public void CancelGeneration() => _analysis.CancelGeneration();

        [Test]
        public void AFinishedGeneration_IsDone_ItsResultKept()
        {
            _analysis.Start(_result, 3);

            Assert.That(_analysis.Status, Is.EqualTo(AnalysisStatus.Generating));

            _analysis.ResumeUntilEnded();

            Assert.That(_analysis.Status, Is.EqualTo(AnalysisStatus.Done));
            Assert.That(_analysis.Error, Is.Null);
            Assert.That(_result.Disposals, Is.Zero);
        }

        [Test]
        public void AGenerationFailingForAReason_FailsWithIt_WithoutLogging()
        {
            _analysis.Failure = "Choose the XR camera to generate.";

            _analysis.Start(_result, 3);
            _analysis.ResumeUntilEnded();

            Assert.That(_analysis.Status, Is.EqualTo(AnalysisStatus.Failed));
            Assert.That(_analysis.Error, Is.EqualTo("Choose the XR camera to generate."));
            Assert.That(_result.Disposals, Is.Zero, "never returned");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void AnUnexpectedException_IsReportedOnceAsAWarning_AndFailsTheGeneration()
        {
            LogAssert.Expect(LogType.Warning, new Regex("generation failed \\(internal error\\)"));
            _analysis.Bug = new InvalidOperationException("Bug");

            _analysis.Start(_result, 3);
            _analysis.ResumeUntilEnded();

            Assert.That(_analysis.Status, Is.EqualTo(AnalysisStatus.Failed));
            Assert.That(_analysis.Error,
                Is.EqualTo("Generation failed because of an internal error. Details are in the log."));
            Assert.That(_result.Disposals, Is.Zero, "never returned");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ACancelledGeneration_StopsAtOnce_AndEndsOnce()
        {
            var run = _analysis.Start(_result, 5);
            _analysis.Resume();

            _analysis.CancelGeneration();
            _analysis.CancelGeneration();

            Assert.That(run.IsCompleted, Is.True);
            Assert.That(_analysis.Status, Is.EqualTo(AnalysisStatus.Cancelled));
            Assert.That(_analysis.Error, Is.Null);
            Assert.That(_result.Disposals, Is.Zero, "never returned");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Generate_MakesAResultFromParametersAlone_LeavingTheRunStateToTheViewer()
        {
            _analysis.Result = _result;
            _analysis.Frames = 2;
            using var queries = new RecordQueries(null, null, null, default);
            _analysis.Queries = queries;

            var generating = _analysis.Generate(new NoParameters());
            RecordQueriesTests.Run(queries, generating);

            Assert.That(generating.Result, Is.SameAs(_result));
            Assert.That(_analysis.Status, Is.EqualTo(AnalysisStatus.Idle));
        }
    }

    // The built-in analyses generating over a record without the viewer, on the record of RecordQueriesTests.
    public class BuiltInAnalysesTests
    {
        // The rows an analysis adds to the card of a result.
        internal static ResultCard Described<TParameters, TResult>(Analysis<TParameters, TResult> analysis,
            TResult result) where TParameters : AnalysisParameters, new() where TResult : AnalysisModuleResult
        {
            var card = new ResultCard("", Array.Empty<ResultParameter>());
            analysis.Describe(result, card);
            return card;
        }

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
        public void ATrajectory_HasAPointAtItsRangesStart_AndAtItsEnd()
        {
            // The child is at 4, 6 then 8 along x from 10, 20 and 30: one segment, of no teleportation.
            var result = RecordQueriesTests.Generate(new TrajectoryAnalysisModule(),
                new TrajectoryAnalysisModuleParameters { Object = new RecordedObject<Transform>(RecordQueriesTests.Child), TeleportTolerance = 10 },
                _record, _modules, 15, 35);

            var points = result.Segments.Single();
            Assert.That((points[0].Time, points[0].Position), Is.EqualTo((TimeRange.ToSeconds(15), new Vector3(4, 0, 0))));
            Assert.That((points[^1].Time, points[^1].Position),
                Is.EqualTo((TimeRange.ToSeconds(35), new Vector3(8, 0, 0))));
        }

        [Test]
        public void AnInteractionHeatmapWithoutInteractions_IsKeptWithAWarning()
        {
            // The only interaction is at 20.
            var result = RecordQueriesTests.Generate(new InteractionHeatmapAnalysisModule(),
                new InteractionAnalysisModuleParameters { Interactors = new[] { RecordQueriesTests.ParentObject } },
                _record, _modules, 0, 15);

            Assert.That(result.IsEmpty, Is.True);
            Assert.That(result.Warnings,
                Is.EqualTo(new[] { "No select interaction of these interactors in this time range." }));
        }

        [Test]
        public void AnInteractionHeatmap_CountsTheInteractionsOfEachInteractable()
        {
            // The parent selects the child at 20.
            var analysis = new InteractionHeatmapAnalysisModule();
            var result = RecordQueriesTests.Generate(analysis,
                new InteractionAnalysisModuleParameters { Interactors = new[] { RecordQueriesTests.ParentObject } },
                _record, _modules, 0, 35);

            Assert.That(result.TableOf(_ => "Child").ToCsv(), Is.EqualTo(
                "Object,ID,Interactions (interactions)\r\n" +
                $"Child,{RecordQueriesTests.Child:N},1\r\n"));
            Assert.That(result.Interactions.Total, Is.EqualTo(("all interactions", 1f)));
            Assert.That(Described(analysis, result).Outcome, Is.EqualTo("Max interactions: 1"));
        }

        [Test]
        public void AnEmptyTrajectory_ClaimsNoSegment()
        {
            var trajectory = new TrajectoryAnalysisModule();
            var result = new TrajectoryAnalysisModuleResult(new TrajectoryAnalysisModuleParameters());

            Assert.That(result.IsEmpty, Is.True);
            Assert.That(Described(trajectory, result).Outcome, Is.EqualTo("Segments: 0"));
            Assert.That(result.TableOf(_ => "").ToTsv(), Does.Contain("Segments\t0"));
        }
    }
}
