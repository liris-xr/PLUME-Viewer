using System.Runtime.InteropServices;

namespace Liris.SymbolicFormulas
{
    /// <summary>What an instruction computes. ShaderLibrary/SymbolicFormula.hlsl repeats these numbers.</summary>
    internal enum Opcode : byte
    {
        Copy,
        Negate,
        Abs,
        Sqrt,
        Exp,
        Log,
        Sin,
        Cos,
        Add,
        Subtract,
        Multiply,
        Divide,
        Min,
        Max,
        Less,
        LessOrEqual,

        /// <summary>A if the destination is not 0, else B: the destination holds the condition beforehand.</summary>
        Select
    }

    /// <summary>
    /// One step of a formula's program: <see cref="Destination"/> = <see cref="Opcode"/>(<see cref="A"/>,
    /// <see cref="B"/>). Operands below <see cref="RegisterCount"/> are registers, the others index the constants.
    /// Registers 0 to 3 start with the inputs, and register 0 ends with the result.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Instruction
    {
        public const int RegisterCount = 32;

        public readonly Opcode Opcode;
        public readonly byte Destination;
        public readonly byte A;
        public readonly byte B;

        public Instruction(Opcode opcode, byte destination, byte a, byte b)
        {
            Opcode = opcode;
            Destination = destination;
            A = a;
            B = b;
        }
    }
}
