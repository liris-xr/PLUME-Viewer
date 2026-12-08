using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PLUME.Viewer.Analysis;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    public class TestGenerationResult : AnalysisModuleResult
    {
        public override void Save(Stream outputStream)
        {
        }

        public override void Load(Stream inputStream)
        {
        }
    }

    public class TestGenerationModule : AnalysisModuleWithResults<TestGenerationResult>
    {
        public readonly List<bool> Ended = new();

        public override void HideResults()
        {
        }

        public override IEnumerable<TestGenerationResult> VisibleResults => Array.Empty<TestGenerationResult>();

        public override void ShowResult(TestGenerationResult result)
        {
        }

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
}
