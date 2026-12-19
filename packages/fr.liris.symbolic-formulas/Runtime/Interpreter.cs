using System;

namespace Liris.SymbolicFormulas
{
    /// <summary>
    /// Runs a formula's program on the CPU, the same code managed and Burst-compiled.
    /// ShaderLibrary/SymbolicFormula.hlsl is its GPU twin.
    /// </summary>
    internal static unsafe class Interpreter
    {
        /// <summary>
        /// Runs a program on <paramref name="inputCount"/> inputs; any further input the program reads is 0.
        /// </summary>
        public static float Run(Instruction* instructions, int length, float* constants, float* inputs,
            int inputCount)
        {
            var registers = stackalloc float[Instruction.RegisterCount];
            for (var i = 0; i < Instruction.RegisterCount; i++) registers[i] = i < inputCount ? inputs[i] : 0;
            for (var i = 0; i < length; i++)
            {
                var instruction = instructions[i];
                var a = Read(instruction.A, registers, constants);
                var b = Read(instruction.B, registers, constants);
                ref var destination = ref registers[instruction.Destination];
                // System.Math rather than Mathf or Unity.Mathematics: Burst compiles it, and it needs no package.
                destination = instruction.Opcode switch
                {
                    Opcode.Copy => a,
                    Opcode.Negate => -a,
                    Opcode.Abs => Math.Abs(a),
                    Opcode.Sqrt => (float)Math.Sqrt(a),
                    Opcode.Exp => (float)Math.Exp(a),
                    Opcode.Log => (float)Math.Log(a),
                    Opcode.Sin => (float)Math.Sin(a),
                    Opcode.Cos => (float)Math.Cos(a),
                    Opcode.Add => a + b,
                    Opcode.Subtract => a - b,
                    Opcode.Multiply => a * b,
                    Opcode.Divide => a / b,
                    // As min and max on a GPU: a NaN operand is ignored.
                    Opcode.Min => b < a || float.IsNaN(a) ? b : a,
                    Opcode.Max => b > a || float.IsNaN(a) ? b : a,
                    Opcode.Less => a < b ? 1f : 0f,
                    Opcode.LessOrEqual => a <= b ? 1f : 0f,
                    Opcode.Select => destination != 0 ? a : b,
                    _ => float.NaN
                };
            }

            return registers[0];
        }

        private static float Read(byte operand, float* registers, float* constants) =>
            operand < Instruction.RegisterCount ? registers[operand] : constants[operand - Instruction.RegisterCount];
    }
}
