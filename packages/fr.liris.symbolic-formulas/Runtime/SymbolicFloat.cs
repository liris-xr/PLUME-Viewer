using System;

namespace Liris.SymbolicFormulas
{
    /// <summary>
    /// A number inside a formula that <see cref="SymbolicFormula"/> compiles: operators and <see cref="SymbolicMath"/>
    /// functions on it record the formula instead of computing a value. Numbers convert to it, and it never converts
    /// back, so <c>Math</c> and <c>Mathf</c> calls on it do not compile; branch with <see cref="SymbolicMath.Select"/>
    /// rather than <c>if</c> or <c>?:</c>.
    /// </summary>
    public readonly struct SymbolicFloat
    {
        private readonly Recording recording;
        private readonly int version;
        private readonly int node;

        internal SymbolicFloat(Recording recording, int version, int node)
        {
            this.recording = recording;
            this.version = version;
            this.node = node;
        }

        /// <summary>The recorded node, once checked to belong to the formula being compiled: recordings are reused,
        /// a value of an earlier formula is of another version.</summary>
        internal int Node => Recording.IsActive(recording, version)
            ? node
            : throw new InvalidOperationException("This symbolic value belongs to another formula.");

        public static implicit operator SymbolicFloat(float value) => Recording.Active.Constant(value);
        public static implicit operator SymbolicFloat(double value) => (float)value;

        public static SymbolicFloat operator -(SymbolicFloat x) => Recording.Active.Float(Opcode.Negate, x.Node);

        public static SymbolicFloat operator +(SymbolicFloat a, SymbolicFloat b) =>
            Recording.Active.Float(Opcode.Add, a.Node, b.Node);

        public static SymbolicFloat operator -(SymbolicFloat a, SymbolicFloat b) =>
            Recording.Active.Float(Opcode.Subtract, a.Node, b.Node);

        public static SymbolicFloat operator *(SymbolicFloat a, SymbolicFloat b) =>
            Recording.Active.Float(Opcode.Multiply, a.Node, b.Node);

        public static SymbolicFloat operator /(SymbolicFloat a, SymbolicFloat b) =>
            Recording.Active.Float(Opcode.Divide, a.Node, b.Node);

        public static SymbolicBool operator <(SymbolicFloat a, SymbolicFloat b) =>
            Recording.Active.Bool(Opcode.Less, a.Node, b.Node);

        public static SymbolicBool operator >(SymbolicFloat a, SymbolicFloat b) =>
            Recording.Active.Bool(Opcode.Less, b.Node, a.Node);

        public static SymbolicBool operator <=(SymbolicFloat a, SymbolicFloat b) =>
            Recording.Active.Bool(Opcode.LessOrEqual, a.Node, b.Node);

        public static SymbolicBool operator >=(SymbolicFloat a, SymbolicFloat b) =>
            Recording.Active.Bool(Opcode.LessOrEqual, b.Node, a.Node);
    }
}
