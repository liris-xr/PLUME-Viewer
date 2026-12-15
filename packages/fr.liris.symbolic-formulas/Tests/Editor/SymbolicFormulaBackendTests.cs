using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using UnityEditor;
using UnityEngine;
using static Liris.SymbolicFormulas.SymbolicMath;
using Debug = UnityEngine.Debug;
#if LIRIS_SYMBOLIC_FORMULAS_BURST
using Unity.Burst;
#endif

namespace Liris.SymbolicFormulas.Tests
{
    /// <summary>Burst jobs and the GPU compute what the C# interpreter computes.</summary>
    public class SymbolicFormulaBackendTests
    {
        private static readonly Vector2[] Pairs =
            FormulaCase.Inputs.SelectMany(x => FormulaCase.Inputs.Select(y => new Vector2(x, y))).ToArray();

        private static float[] Managed(FormulaCase formulaCase)
        {
            var formula = SymbolicFormula.Compile(formulaCase.Formula);
            return Pairs.Select(pair => formula.Evaluate(pair.x, pair.y)).ToArray();
        }

        private static void AssertAgree(FormulaCase formulaCase, float[] expected, float[] actual,
            bool onGpu = false)
        {
            for (var i = 0; i < Pairs.Length; i++)
            {
                var x = Pairs[i].x;
                if (onGpu && float.IsFinite(x) && Math.Abs(x) > formulaCase.MaxAccurateGpuInput) continue;
                Assert.IsTrue(FormulaCase.AreClose(expected[i], actual[i], formulaCase.Tolerance),
                    $"({x}, {Pairs[i].y}): {actual[i]}, not {expected[i]}");
            }
        }

        private static void RequireComputeShaders()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("This device runs no compute shaders.");
        }

#if LIRIS_SYMBOLIC_FORMULAS_BURST
        [BurstCompile(CompileSynchronously = true)]
#endif
        private struct EvaluationJob : IJobParallelFor
        {
            public NativeSymbolicFormula Formula;
            [ReadOnly] public NativeArray<Vector2> Inputs;
            [WriteOnly] public NativeArray<float> Results;

            public void Execute(int index) => Results[index] = Formula.Evaluate(Inputs[index].x, Inputs[index].y);
        }

        [Test]
        public void ANativeFormulaInAJobComputesAsCSharp(
            [ValueSource(typeof(FormulaCase), nameof(FormulaCase.All))] FormulaCase formulaCase)
        {
            var formula = SymbolicFormula.Compile(formulaCase.Formula);
            using var native = formula.ToNative(Allocator.TempJob);
            using var inputs = new NativeArray<Vector2>(Pairs, Allocator.TempJob);
            using var results = new NativeArray<float>(Pairs.Length, Allocator.TempJob);

            new EvaluationJob { Formula = native, Inputs = inputs, Results = results }.Schedule(Pairs.Length, 16)
                .Complete();

            AssertAgree(formulaCase, Managed(formulaCase), results.ToArray());
        }

        [Test]
        public void EvaluatingNativeArraysComputesAsCSharp(
            [ValueSource(typeof(FormulaCase), nameof(FormulaCase.All))] FormulaCase formulaCase)
        {
            using var inputs = new NativeArray<float>(FormulaCase.Inputs, Allocator.TempJob);
            using var results = new NativeArray<float>(FormulaCase.Inputs.Length, Allocator.TempJob);
            var actual = new List<float>();
            // Formulas of one input, y a constant.
            foreach (var y in FormulaCase.Inputs)
            {
                SymbolicFormula.Compile(x => formulaCase.Formula(x, y)).Evaluate(inputs, results);
                actual.AddRange(results);
            }

            AssertAgree(formulaCase, Managed(formulaCase), XMajor(actual));
        }

        [Test]
        public void DispatchingComputesAsCSharp(
            [ValueSource(typeof(FormulaCase), nameof(FormulaCase.All))] FormulaCase formulaCase)
        {
            RequireComputeShaders();
            using var values = new GraphicsBuffer(GraphicsBuffer.Target.Structured, FormulaCase.Inputs.Length,
                sizeof(float));
            var results = new float[FormulaCase.Inputs.Length];
            var actual = new List<float>();
            foreach (var y in FormulaCase.Inputs)
            {
                using var formula = SymbolicFormula.Compile(x => formulaCase.Formula(x, y));
                values.SetData(FormulaCase.Inputs);
                formula.Dispatch(values);
                values.GetData(results);
                actual.AddRange(results);
            }

            AssertAgree(formulaCase, Managed(formulaCase), XMajor(actual), true);
        }

        [Test]
        public void DispatchingReachesEveryValueOfABufferTooLargeForOneDispatch()
        {
            RequireComputeShaders();
            // One dispatch reaches at most 65535 groups of 256 values.
            const int count = 65535 * 256 + 1000;
            using var formula = SymbolicFormula.Compile(x => x + 1);
            using var values = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, sizeof(float));
            values.SetData(new float[count]);

            formula.Dispatch(values);

            var results = new float[count];
            values.GetData(results);
            Assert.IsTrue(results.All(value => value == 1), "Every value, once.");
        }

        // Results gathered y by y, reordered as the pairs are, x by x.
        private static float[] XMajor(List<float> resultsByY)
        {
            var count = FormulaCase.Inputs.Length;
            return Enumerable.Range(0, count * count).Select(i => resultsByY[i % count * count + i / count]).ToArray();
        }

        [Test]
        public void AFormulaBoundToAnAuthorsKernelComputesAsCSharp(
            [ValueSource(typeof(FormulaCase), nameof(FormulaCase.All))] FormulaCase formulaCase)
        {
            RequireComputeShaders();
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/fr.liris.symbolic-formulas/Tests/Editor/SymbolicFormulaTestKernel.compute");
            var kernel = shader.FindKernel("EvaluateTwoFormulas");
            using var falloff = SymbolicFormula.Compile(d => Saturate(1 - d * d));
            using var blend = SymbolicFormula.Compile(formulaCase.Formula);
            using var inputs = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Pairs.Length, 2 * sizeof(float));
            using var results = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Pairs.Length, 2 * sizeof(float));
            inputs.SetData(Pairs);

            falloff.Bind(shader, kernel, "falloff");
            blend.Bind(shader, kernel, "blend");
            shader.SetBuffer(kernel, "inputs", inputs);
            shader.SetBuffer(kernel, "results", results);
            shader.SetInt("count", Pairs.Length);
            shader.Dispatch(kernel, (Pairs.Length + 63) / 64, 1, 1);
            var actual = new Vector2[Pairs.Length];
            results.GetData(actual);

            for (var i = 0; i < Pairs.Length; i++)
                Assert.IsTrue(FormulaCase.AreClose(falloff.Evaluate(Pairs[i].x), actual[i].x, 0),
                    $"falloff({Pairs[i].x}): {actual[i].x}");
            AssertAgree(formulaCase, Managed(formulaCase), actual.Select(result => result.y).ToArray(), true);
        }

        [Test]
        public void JobsShareANativeFormulaWithoutWaitingForEachOther()
        {
            var formula = SymbolicFormula.Compile((x, y) => x * y);
            using var native = formula.ToNative(Allocator.TempJob);
            using var inputs = new NativeArray<Vector2>(Pairs, Allocator.TempJob);
            using var first = new NativeArray<float>(Pairs.Length, Allocator.TempJob);
            using var second = new NativeArray<float>(Pairs.Length, Allocator.TempJob);

            // The safety checks refuse the second job if the first could write to the formula.
            var firstJob = new EvaluationJob { Formula = native, Inputs = inputs, Results = first }
                .Schedule(Pairs.Length, 16);
            var secondJob = new EvaluationJob { Formula = native, Inputs = inputs, Results = second }
                .Schedule(Pairs.Length, 16);
            JobHandle.CombineDependencies(firstJob, secondJob).Complete();

            CollectionAssert.AreEqual(first.ToArray(), second.ToArray());
        }

        [Test]
        public void ANativeFormulaCannotBeEvaluatedOnceDisposed()
        {
            var native = SymbolicFormula.Compile(x => x * 2).ToNative(Allocator.Persistent);
            Assert.AreEqual(6, native.Evaluate(3));

            native.Dispose();

            Assert.Throws<ObjectDisposedException>(() => native.Evaluate(3));
        }

#if LIRIS_SYMBOLIC_FORMULAS_BURST
        [BurstCompile(CompileSynchronously = true)]
        private struct BurstCheckJob : IJob
        {
            public NativeArray<bool> RanInCSharp;

            public void Execute() => MarkRanInCSharp();

            [BurstDiscard]
            private void MarkRanInCSharp() => RanInCSharp[0] = true;
        }
#endif

        [Test]
        public void TheseJobsRunUnderBurstWhenItIsInstalled()
        {
#if LIRIS_SYMBOLIC_FORMULAS_BURST
            if (!BurstCompiler.IsEnabled) Assert.Ignore("Burst compilation is turned off in this Editor.");
            using var ranInCSharp = new NativeArray<bool>(1, Allocator.TempJob);
            new BurstCheckJob { RanInCSharp = ranInCSharp }.Run();
            Assert.IsFalse(ranInCSharp[0]);
#else
            Assert.Ignore("com.unity.burst is not installed: the jobs run in C#.");
#endif
        }

        [Test]
        public void LogsHowLongDispatchingAGaussianOverTenMillionValuesTakes()
        {
            RequireComputeShaders();
            const int count = 10_000_000;
            using var gaussian = SymbolicFormula.Compile(d => 0.0111f * Exp(-0.5f * (d * 3) * (d * 3)));
            using var identity = SymbolicFormula.Compile(d => d);
            using var values = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, sizeof(float));
            values.SetData(Enumerable.Range(0, count).Select(i => i / (float)count).ToArray());

            // As the spike measured: after a warm-up, the median of 5 rounds of 100 dispatches.
            double MillisecondsPerDispatch(SymbolicFormula formula)
            {
                var one = new float[1];
                for (var i = 0; i < 100; i++) formula.Dispatch(values);
                values.GetData(one, 0, 0, 1);
                var rounds = new List<double>();
                for (var round = 0; round < 5; round++)
                {
                    var stopwatch = Stopwatch.StartNew();
                    for (var i = 0; i < 100; i++) formula.Dispatch(values);
                    values.GetData(one, 0, 0, 1);
                    rounds.Add(stopwatch.Elapsed.TotalMilliseconds / 100);
                }

                return rounds.OrderBy(milliseconds => milliseconds).ElementAt(2);
            }

            Debug.Log($"[SymbolicFormula] Dispatch over {count:N0} values on {SystemInfo.graphicsDeviceName} " +
                      $"({SystemInfo.graphicsDeviceType}): Gaussian ({gaussian.Instructions.Length} instructions) " +
                      $"{MillisecondsPerDispatch(gaussian):F3} ms, " +
                      $"no instruction {MillisecondsPerDispatch(identity):F3} ms per dispatch.");
        }
    }
}
