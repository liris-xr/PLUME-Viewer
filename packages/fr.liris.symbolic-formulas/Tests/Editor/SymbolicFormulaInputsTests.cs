using System;
using System.Linq;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using UnityEditor;
using UnityEngine;
using static Liris.SymbolicFormulas.SymbolicMath;
using Random = System.Random;
#if LIRIS_SYMBOLIC_FORMULAS_BURST
using Unity.Burst;
#endif

namespace Liris.SymbolicFormulas.Tests
{
    /// <summary>Formulas of named inputs and vectors, on every backend.</summary>
    public class SymbolicFormulaInputsTests
    {
        private const int Slots = SymbolicFormula.MaxInputs;

        public sealed class Sample : SymbolicInputs
        {
            public SymbolicFloat3 Position => new SymbolicFloat3(Input(0), Input(1), Input(2));
            public SymbolicFloat3 Normal => new SymbolicFloat3(Input(3), Input(4), Input(5));
            public SymbolicFloat2 Projected => new SymbolicFloat2(Input(6), Input(7));
            public SymbolicFloat4 Color => new SymbolicFloat4(Input(8), Input(9), Input(10), Input(11));
            public SymbolicFloat Last => Input(31);
        }

        public sealed class AnyInput : SymbolicInputs
        {
            public SymbolicFloat this[int slot] => Input(slot);
        }

        /// <summary>A formula of a <see cref="Sample"/> and its value in plain C# from its 32 slots.</summary>
        public sealed class VectorCase
        {
            public readonly string Name;
            public readonly Func<Sample, SymbolicFloat> Formula;
            public readonly Func<float[], float> Expected;

            public VectorCase(string name, Func<Sample, SymbolicFloat> formula, Func<float[], float> expected)
            {
                Name = name;
                Formula = formula;
                Expected = expected;
            }

            public override string ToString() => Name;
        }

        private static readonly Vector3 Direction = new Vector3(0.6f, -0.8f, 0);

        public static readonly VectorCase[] Cases =
        {
            new VectorCase("Dot(Position, Normal)", s => Dot(s.Position, s.Normal),
                v => Vector3.Dot(Position(v), Normal(v))),
            new VectorCase("Length(Position)", s => Length(s.Position), v => Position(v).magnitude),
            new VectorCase("Distance(Position, (1, 2, 3))", s => Distance(s.Position, new Vector3(1, 2, 3)),
                v => Vector3.Distance(Position(v), new Vector3(1, 2, 3))),
            new VectorCase("Normalize(Normal).y", s => Normalize(s.Normal).y,
                v => Normal(v).y * (1 / Normal(v).magnitude)),
            new VectorCase("(2 * Position - Normal / 4).z", s => (2 * s.Position - s.Normal / 4).z,
                v => (2 * Position(v) - Normal(v) / 4).z),
            new VectorCase("(Position * Normal + Position / Normal).x",
                s => (s.Position * s.Normal + s.Position / s.Normal).x, v => v[0] * v[3] + v[0] / v[3]),
            new VectorCase("Length(Projected)", s => Length(s.Projected),
                v => new Vector2(v[6], v[7]).magnitude),
            new VectorCase("Dot(Color, -(1, 2, 3, 4))", s => Dot(s.Color, -new Vector4(1, 2, 3, 4)),
                v => Vector4.Dot(new Vector4(v[8], v[9], v[10], v[11]), -new Vector4(1, 2, 3, 4))),
            new VectorCase("Saturate(Dot(Normalize(Normal), -direction))",
                s => Saturate(Dot(Normalize(s.Normal), -Direction)),
                v => GpuSaturate(Vector3.Dot(Normal(v) * (1 / Normal(v).magnitude), -Direction))),
            new VectorCase("Position.x + Last", s => s.Position.x + s.Last, v => v[0] + v[31])
        };

        // Deterministic samples, and one of zeros (a zero normal normalises to NaN).
        private static readonly float[][] Rows = Enumerable.Range(0, 64)
            .Select(row => new Random(row))
            .Select(random => Enumerable.Range(0, Slots).Select(_ => (float)(random.NextDouble() * 20 - 10)).ToArray())
            .Append(new float[Slots])
            .ToArray();

        private static Vector3 Position(float[] v) => new Vector3(v[0], v[1], v[2]);
        private static Vector3 Normal(float[] v) => new Vector3(v[3], v[4], v[5]);

        // HLSL's saturate turns NaN into 0.
        private static float GpuSaturate(float x) => float.IsNaN(x) ? 0 : Mathf.Clamp01(x);

        private static float[] Managed(SymbolicFormula formula) => Rows.Select(row => formula.Evaluate(row)).ToArray();

        private static void AssertAgree(float[] expected, float[] actual, float tolerance)
        {
            for (var i = 0; i < Rows.Length; i++)
                Assert.IsTrue(FormulaCase.AreClose(expected[i], actual[i], tolerance),
                    $"Row {i}: {actual[i]}, not {expected[i]}");
        }

        [Test]
        public void TheInterpreterComputesVectorsAsCSharp([ValueSource(nameof(Cases))] VectorCase vectorCase)
        {
            var formula = SymbolicFormula.Compile(vectorCase.Formula);

            AssertAgree(Rows.Select(vectorCase.Expected).ToArray(), Managed(formula), 1e-5f);
        }

#if LIRIS_SYMBOLIC_FORMULAS_BURST
        [BurstCompile(CompileSynchronously = true)]
#endif
        private struct NamedInputsJob : IJobParallelFor
        {
            public NativeSymbolicFormula Formula;
            [ReadOnly] public NativeArray<float> Inputs;
            [WriteOnly] public NativeArray<float> Results;

            public void Execute(int index)
            {
                Span<float> slots = stackalloc float[Slots];
                for (var k = 0; k < Slots; k++) slots[k] = Inputs[index * Slots + k];
                Results[index] = Formula.Evaluate(slots);
            }
        }

        [Test]
        public void ANativeFormulaInAJobComputesVectorsAsCSharp([ValueSource(nameof(Cases))] VectorCase vectorCase)
        {
            var formula = SymbolicFormula.Compile(vectorCase.Formula);
            using var native = formula.ToNative(Allocator.TempJob);
            using var inputs = new NativeArray<float>(Rows.SelectMany(row => row).ToArray(), Allocator.TempJob);
            using var results = new NativeArray<float>(Rows.Length, Allocator.TempJob);

            new NamedInputsJob { Formula = native, Inputs = inputs, Results = results }.Schedule(Rows.Length, 16)
                .Complete();

            Assert.AreEqual(formula.InputMask, native.InputMask);
            AssertAgree(Managed(formula), results.ToArray(), 1e-6f);
        }

        [Test]
        public void ACache_BindsFormulasOfOneProgram_WithTheirOwnConstants()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("This device runs no compute shaders.");
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/fr.liris.symbolic-formulas/Tests/Editor/SymbolicFormulaInputsTestKernel.compute");
            var kernel = shader.FindKernel("EvaluateNamedInputs");
            using var cache = new SymbolicFormulaCache();
            using var inputs = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Slots, sizeof(float));
            using var results = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(float));
            var slots = new float[Slots];
            slots[6] = 3;
            inputs.SetData(slots);

            foreach (var weight in new[] { 2f, 5f, 2f })
            {
                // A new formula each time, as recorded each frame, of the same program.
                using var formula = SymbolicFormula.Compile<Sample>(sample => weight * sample.Projected.x);
                cache.Bind(formula, shader, kernel, "amount");
                shader.SetBuffer(kernel, "inputs", inputs);
                shader.SetBuffer(kernel, "results", results);
                shader.SetInt("count", 1);
                shader.Dispatch(kernel, 1, 1, 1);
                var actual = new float[1];
                results.GetData(actual);
                Assert.AreEqual(weight * 3, actual[0], 1e-6f);
            }
        }

        private static float weight;

        // A formula recorded each frame keeps its program: the cache's formula comes back with the new constants, and
        // once the program is known, recording it again allocates nothing.
        [Test]
        public void ACache_KeepsOneFormulaPerProgram_ItsConstantsWrittenAgain_WithoutAllocating()
        {
            using var cache = new SymbolicFormulaCache();
            // Reads a static field: a lambda capturing a local would itself be a new object each time.
            Func<Sample, SymbolicFloat> formula = sample => weight * Exp(-Dot(sample.Projected, sample.Projected));
            var inputs = new float[Slots];
            inputs[6] = 0;

            weight = 2;
            var first = cache.Compile(formula);
            Assert.AreEqual(2, first.Evaluate(inputs), 1e-6f);
            weight = 5;
            var second = cache.Compile(formula);
            Assert.AreSame(first, second, "one formula per program");
            Assert.AreEqual(5, second.Evaluate(inputs), 1e-6f);
            Assert.AreNotSame(first, cache.Compile<Sample>(sample => sample.Projected.x), "another program");

            for (var i = 0; i < 10; i++)
                cache.Compile(formula);
            Assert.That(() =>
            {
                for (var i = 0; i < 100; i++)
                {
                    weight = i;
                    cache.Compile(formula);
                }
            }, UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not));
            Assert.AreEqual(99, cache.Compile(formula).Evaluate(inputs), 1e-6f);
        }

        // A recording is reused from one formula to the next: a value of an earlier one is refused.
        [Test]
        public void AValueOfAnEarlierFormula_IsRefused()
        {
            var kept = default(SymbolicFloat);
            SymbolicFormula.Compile(x =>
            {
                kept = x;
                return x;
            });

            var e = Assert.Throws<ArgumentException>(() => SymbolicFormula.Compile(x => x + kept));
            StringAssert.Contains("belongs to another formula", e.Message);
        }

        [Test]
        public void AKernelFillingNamedInputsComputesVectorsAsCSharp(
            [ValueSource(nameof(Cases))] VectorCase vectorCase)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("This device runs no compute shaders.");
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/fr.liris.symbolic-formulas/Tests/Editor/SymbolicFormulaInputsTestKernel.compute");
            var kernel = shader.FindKernel("EvaluateNamedInputs");
            using var formula = SymbolicFormula.Compile(vectorCase.Formula);
            using var inputs = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Rows.Length * Slots,
                sizeof(float));
            using var results = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Rows.Length, sizeof(float));
            inputs.SetData(Rows.SelectMany(row => row).ToArray());

            formula.Bind(shader, kernel, "amount");
            shader.SetBuffer(kernel, "inputs", inputs);
            shader.SetBuffer(kernel, "results", results);
            shader.SetInt("count", Rows.Length);
            shader.Dispatch(kernel, (Rows.Length + 63) / 64, 1, 1);
            var actual = new float[Rows.Length];
            results.GetData(actual);

            // A GPU may fuse a multiplication and an addition.
            AssertAgree(Managed(formula), actual, 1e-4f);
        }

        [Test]
        public void TheInputMaskHasABitPerInputTheResultReads()
        {
            Assert.AreEqual(1u | 1u << 31, SymbolicFormula.Compile<Sample>(s => s.Position.x + s.Last).InputMask);
            Assert.AreEqual(0b111_000u, SymbolicFormula.Compile<Sample>(s => Length(s.Normal)).InputMask);
            Assert.AreEqual(0b10u, SymbolicFormula.Compile<Sample>(s =>
            {
                var unused = Exp(s.Normal.x);
                return s.Position.y;
            }).InputMask, "An input only an unused value reads is not read.");
            Assert.AreEqual(0b10u, SymbolicFormula.Compile((x, y) => y).InputMask);
            Assert.AreEqual(0u, SymbolicFormula.Compile(x => 7).InputMask);
        }

        [Test]
        public void AFormulaCanReadAllThirtyTwoInputs()
        {
            var formula = SymbolicFormula.Compile<AnyInput>(inputs =>
                Enumerable.Range(1, Slots - 1).Aggregate(inputs[0], (sum, slot) => sum + inputs[slot]));

            Assert.AreEqual(uint.MaxValue, formula.InputMask);
            Assert.AreEqual(Slots * (Slots + 1) / 2,
                formula.Evaluate(Enumerable.Range(1, Slots).Select(value => (float)value).ToArray()));
        }

        [Test]
        public void AnInputBeyondTheLimitFailsWhileTheFormulaIsRead()
        {
            var exception = Assert.Throws<ArgumentException>(() => SymbolicFormula.Compile<AnyInput>(i => i[Slots]));

            StringAssert.StartsWith("The formula failed while being read: ", exception.Message);
            Assert.IsInstanceOf<ArgumentOutOfRangeException>(exception.InnerException);
        }

        [Test]
        public void EvaluatingNeedsEveryInputTheFormulaReads()
        {
            var formula = SymbolicFormula.Compile<Sample>(s => s.Position.x + s.Last);

            var inputs = new float[Slots];
            inputs[0] = 1;
            inputs[31] = 2;

            Assert.AreEqual(3, formula.Evaluate(inputs));
            Assert.Throws<ArgumentException>(() => formula.Evaluate(new float[31]), "Input 31 is missing.");
            Assert.Throws<ArgumentException>(() => formula.Evaluate(1), "Named inputs are not positional.");
        }

        [Test]
        public void VectorOperationsRecordOneOperationPerComponent()
        {
            Assert.AreEqual(5, SymbolicFormula.Compile<Sample>(s => Dot(s.Position, s.Normal)).Instructions.Length,
                "3 multiplications and 2 additions.");
            Assert.AreEqual(6, SymbolicFormula.Compile<Sample>(s => Length(s.Position)).Instructions.Length,
                "A dot product and a square root.");
        }
    }
}
