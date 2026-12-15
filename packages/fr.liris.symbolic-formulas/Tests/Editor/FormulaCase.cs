using System;
using UnityEngine;
using static Liris.SymbolicFormulas.SymbolicMath;

namespace Liris.SymbolicFormulas.Tests
{
    /// <summary>A formula of two inputs and its value in plain C#, as every backend must compute it.</summary>
    public sealed class FormulaCase
    {
        /// <summary>Negatives, zero, large values, and what overflows, divides by zero or is not a number.</summary>
        public static readonly float[] Inputs =
        {
            float.NegativeInfinity, -1e30f, -80, -2.5f, -1, -0.25f, 0, 0.25f, 1, 2.5f, 80, 1e30f,
            float.PositiveInfinity, float.NaN
        };

        public static readonly FormulaCase[] All =
        {
            new FormulaCase("x + y", (x, y) => x + y, (x, y) => x + y),
            new FormulaCase("x - y", (x, y) => x - y, (x, y) => x - y),
            new FormulaCase("x * y", (x, y) => x * y, (x, y) => x * y),
            new FormulaCase("x / y", (x, y) => x / y, (x, y) => x / y, 1e-6f),
            new FormulaCase("-x", (x, y) => -x, (x, y) => -x),
            new FormulaCase("Abs(x)", (x, y) => Abs(x), (x, y) => Mathf.Abs(x)),
            new FormulaCase("Sqrt(x)", (x, y) => Sqrt(x), (x, y) => Mathf.Sqrt(x), 1e-6f),
            new FormulaCase("Exp(x)", (x, y) => Exp(x), (x, y) => Mathf.Exp(x), 1e-5f),
            new FormulaCase("Log(x)", (x, y) => Log(x), (x, y) => Mathf.Log(x), 1e-5f),
            new FormulaCase("Pow(x, y)", (x, y) => Pow(x, y), (x, y) => Mathf.Exp(y * Mathf.Log(x)), 1e-5f),
            new FormulaCase("Sin(x)", (x, y) => Sin(x), (x, y) => Mathf.Sin(x), 1e-5f, 100 * Mathf.PI),
            new FormulaCase("Cos(x)", (x, y) => Cos(x), (x, y) => Mathf.Cos(x), 1e-5f, 100 * Mathf.PI),
            new FormulaCase("Min(x, y)", (x, y) => Min(x, y), GpuMin),
            new FormulaCase("Max(x, y)", (x, y) => Max(x, y), GpuMax),
            new FormulaCase("Clamp(x, -1, y)", (x, y) => Clamp(x, -1, y), (x, y) => GpuMin(GpuMax(x, -1), y)),
            new FormulaCase("Saturate(x)", (x, y) => Saturate(x), (x, y) => GpuMin(GpuMax(x, 0), 1)),
            new FormulaCase("Lerp(x, y, 0.25)", (x, y) => Lerp(x, y, 0.25f), (x, y) => x + 0.25f * (y - x)),
            new FormulaCase("SmoothStep(x, y, 0.5)", (x, y) => SmoothStep(x, y, 0.5f), (x, y) =>
            {
                var t = GpuMin(GpuMax((0.5f - x) / (y - x), 0), 1);
                return t * t * (3 - 2 * t);
            }, 1e-5f),
            new FormulaCase("Step(x, y)", (x, y) => Step(x, y), (x, y) => y >= x ? 1 : 0),
            new FormulaCase("x < y", (x, y) => Select(x < y, 1, 0), (x, y) => x < y ? 1 : 0),
            new FormulaCase("x <= y", (x, y) => Select(x <= y, 1, 0), (x, y) => x <= y ? 1 : 0),
            new FormulaCase("x > y", (x, y) => Select(x > y, 1, 0), (x, y) => x > y ? 1 : 0),
            new FormulaCase("x >= y", (x, y) => Select(x >= y, 1, 0), (x, y) => x >= y ? 1 : 0),
            new FormulaCase("Select(x < y, x, y)", (x, y) => Select(x < y, x, y), (x, y) => x < y ? x : y),
            new FormulaCase("x < 0 & y < 0", (x, y) => Select(x < 0 & y < 0, 1, 0), (x, y) => x < 0 && y < 0 ? 1 : 0),
            new FormulaCase("x < 0 | y < 0", (x, y) => Select(x < 0 | y < 0, 1, 0), (x, y) => x < 0 || y < 0 ? 1 : 0),
            new FormulaCase("!(x < y)", (x, y) => Select(!(x < y), 1, 0), (x, y) => !(x < y) ? 1 : 0),
            new FormulaCase("Gaussian cut beyond 1", (x, y) => Select(Abs(x) < 1, y * Exp(-4.5f * x * x), 0),
                (x, y) => Mathf.Abs(x) < 1 ? y * Mathf.Exp(-4.5f * x * x) : 0, 1e-5f)
        };

        public readonly string Name;
        public readonly Func<SymbolicFloat, SymbolicFloat, SymbolicFloat> Formula;
        public readonly Func<float, float, float> Expected;

        /// <summary>
        /// How far Burst or a GPU may be from the C# interpreter, relative to the value or to 1 below 1: 0 for
        /// operations IEEE 754 rounds exactly, more for those GPUs approximate.
        /// </summary>
        public readonly float Tolerance;

        /// <summary>The largest finite x checked on a GPU: HLSL's sin and cos are accurate within ±100π only.</summary>
        public readonly float MaxAccurateGpuInput;

        private FormulaCase(string name, Func<SymbolicFloat, SymbolicFloat, SymbolicFloat> formula,
            Func<float, float, float> expected, float tolerance = 0, float maxAccurateGpuInput = float.MaxValue)
        {
            Name = name;
            Formula = formula;
            Expected = expected;
            Tolerance = tolerance;
            MaxAccurateGpuInput = maxAccurateGpuInput;
        }

        /// <summary>Whether two results agree: the same NaN or infinity, else within the tolerance.</summary>
        public static bool AreClose(float expected, float actual, float tolerance) =>
            float.IsNaN(expected) || float.IsInfinity(expected)
                ? expected.Equals(actual)
                : Math.Abs(actual - expected) <= tolerance * Math.Max(1, Math.Abs(expected));

        public override string ToString() => Name;

        // HLSL's min and max ignore a NaN operand.
        private static float GpuMin(float a, float b) => float.IsNaN(a) ? b : float.IsNaN(b) ? a : Math.Min(a, b);
        private static float GpuMax(float a, float b) => float.IsNaN(a) ? b : float.IsNaN(b) ? a : Math.Max(a, b);
    }
}
