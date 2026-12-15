using System;

namespace Liris.SymbolicFormulas
{
    /// <summary>
    /// A condition inside a formula, from comparing <see cref="SymbolicFloat"/> values, for
    /// <see cref="SymbolicMath.Select"/>. Combine conditions with <c>&amp;</c>, <c>|</c> and <c>!</c>:
    /// <c>&amp;&amp;</c> and <c>||</c> do not compile, since a formula has no value to short-circuit on until it is
    /// evaluated.
    /// </summary>
    public readonly struct SymbolicBool
    {
        private readonly Recording recording;
        private readonly int node;

        internal SymbolicBool(Recording recording, int node)
        {
            this.recording = recording;
            this.node = node;
        }

        /// <summary>The recorded node, once checked to belong to the formula being compiled.</summary>
        internal int Node => recording == Recording.Active
            ? node
            : throw new InvalidOperationException("This symbolic value belongs to another formula.");

        // A condition is evaluated as 1 or 0, so and, or and not are arithmetic on it.
        public static SymbolicBool operator &(SymbolicBool a, SymbolicBool b) =>
            Recording.Active.Bool(Opcode.Min, a.Node, b.Node);

        public static SymbolicBool operator |(SymbolicBool a, SymbolicBool b) =>
            Recording.Active.Bool(Opcode.Max, a.Node, b.Node);

        public static SymbolicBool operator !(SymbolicBool a) =>
            Recording.Active.Bool(Opcode.Subtract, Recording.Active.Constant(1).Node, a.Node);
    }
}
