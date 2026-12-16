namespace Liris.SymbolicFormulas
{
    /// <summary>
    /// The functions of a formula, each the HLSL function of the same name (as in Unity.Mathematics), with its D3D11
    /// rules on every backend: <see cref="Min"/> and <see cref="Max"/> ignore a NaN operand, so
    /// <see cref="Saturate"/> and <see cref="Clamp"/> turn NaN into the lower bound. Import with
    /// <c>using static Liris.SymbolicFormulas.SymbolicMath;</c>.
    /// </summary>
    public static class SymbolicMath
    {
        public static SymbolicFloat Abs(SymbolicFloat x) => Recording.Active.Float(Opcode.Abs, x.Node);

        /// <summary>NaN below 0.</summary>
        public static SymbolicFloat Sqrt(SymbolicFloat x) => Recording.Active.Float(Opcode.Sqrt, x.Node);

        public static SymbolicFloat Exp(SymbolicFloat x) => Recording.Active.Float(Opcode.Exp, x.Node);

        /// <summary>The natural logarithm: -∞ at 0, NaN below.</summary>
        public static SymbolicFloat Log(SymbolicFloat x) => Recording.Active.Float(Opcode.Log, x.Node);

        /// <summary>
        /// <c>Exp(y * Log(x))</c>, as GPUs compute it: NaN for a negative <paramref name="x"/>, and less precise than
        /// <c>Math.Pow</c> for large results.
        /// </summary>
        public static SymbolicFloat Pow(SymbolicFloat x, SymbolicFloat y) => Exp(y * Log(x));

        /// <summary>The sine of <paramref name="x"/> radians, accurate on GPUs within ±100π only.</summary>
        public static SymbolicFloat Sin(SymbolicFloat x) => Recording.Active.Float(Opcode.Sin, x.Node);

        /// <summary>The cosine of <paramref name="x"/> radians, accurate on GPUs within ±100π only.</summary>
        public static SymbolicFloat Cos(SymbolicFloat x) => Recording.Active.Float(Opcode.Cos, x.Node);

        public static SymbolicFloat Min(SymbolicFloat x, SymbolicFloat y) =>
            Recording.Active.Float(Opcode.Min, x.Node, y.Node);

        public static SymbolicFloat Max(SymbolicFloat x, SymbolicFloat y) =>
            Recording.Active.Float(Opcode.Max, x.Node, y.Node);

        public static SymbolicFloat Clamp(SymbolicFloat x, SymbolicFloat min, SymbolicFloat max) =>
            Min(Max(x, min), max);

        public static SymbolicFloat Saturate(SymbolicFloat x) => Clamp(x, 0, 1);

        /// <summary>
        /// <paramref name="start"/> at <paramref name="t"/> = 0, <paramref name="end"/> at 1, not clamped.
        /// </summary>
        public static SymbolicFloat Lerp(SymbolicFloat start, SymbolicFloat end, SymbolicFloat t) =>
            start + t * (end - start);

        /// <summary>From 0 at <paramref name="xMin"/> to 1 at <paramref name="xMax"/>, smoothly (Hermite).</summary>
        public static SymbolicFloat SmoothStep(SymbolicFloat xMin, SymbolicFloat xMax, SymbolicFloat x)
        {
            var t = Saturate((x - xMin) / (xMax - xMin));
            return t * t * (3 - 2 * t);
        }

        /// <summary>1 where <paramref name="x"/> ≥ <paramref name="threshold"/>, else 0.</summary>
        public static SymbolicFloat Step(SymbolicFloat threshold, SymbolicFloat x) =>
            Recording.Active.Float(Opcode.LessOrEqual, threshold.Node, x.Node);

        /// <summary><paramref name="trueValue"/> where <paramref name="condition"/> holds, else
        /// <paramref name="falseValue"/>: the formula's <c>?:</c>.</summary>
        public static SymbolicFloat Select(SymbolicBool condition, SymbolicFloat trueValue, SymbolicFloat falseValue) =>
            Recording.Active.Float(Opcode.Select, condition.Node, trueValue.Node, falseValue.Node);

        public static SymbolicFloat Dot(SymbolicFloat2 a, SymbolicFloat2 b) => a.x * b.x + a.y * b.y;

        public static SymbolicFloat Dot(SymbolicFloat3 a, SymbolicFloat3 b) => a.x * b.x + a.y * b.y + a.z * b.z;

        public static SymbolicFloat Dot(SymbolicFloat4 a, SymbolicFloat4 b) =>
            a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;

        public static SymbolicFloat Length(SymbolicFloat2 v) => Sqrt(Dot(v, v));

        public static SymbolicFloat Length(SymbolicFloat3 v) => Sqrt(Dot(v, v));

        public static SymbolicFloat Length(SymbolicFloat4 v) => Sqrt(Dot(v, v));

        public static SymbolicFloat Distance(SymbolicFloat2 a, SymbolicFloat2 b) => Length(a - b);

        public static SymbolicFloat Distance(SymbolicFloat3 a, SymbolicFloat3 b) => Length(a - b);

        public static SymbolicFloat Distance(SymbolicFloat4 a, SymbolicFloat4 b) => Length(a - b);

        /// <summary><paramref name="v"/> scaled to length 1: NaN for a zero vector.</summary>
        public static SymbolicFloat2 Normalize(SymbolicFloat2 v) => v * (1 / Length(v));

        /// <inheritdoc cref="Normalize(SymbolicFloat2)"/>
        public static SymbolicFloat3 Normalize(SymbolicFloat3 v) => v * (1 / Length(v));

        /// <inheritdoc cref="Normalize(SymbolicFloat2)"/>
        public static SymbolicFloat4 Normalize(SymbolicFloat4 v) => v * (1 / Length(v));
    }
}
