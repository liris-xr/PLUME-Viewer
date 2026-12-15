using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Liris.SymbolicFormulas
{
    /// <summary>
    /// A <see cref="SymbolicFormula"/> in native memory, to evaluate inside jobs, Burst-compiled or not. It only
    /// reads its memory, so any number of jobs can evaluate it at once. Like a <c>NativeArray</c>, it must be disposed,
    /// and the safety checks catch its use after <see cref="Dispose"/>.
    /// </summary>
    public struct NativeSymbolicFormula : IDisposable
    {
        [ReadOnly] private NativeArray<Instruction> instructions;
        [ReadOnly] private NativeArray<float> constants;

        internal NativeSymbolicFormula(Instruction[] instructions, float[] constants, Allocator allocator)
        {
            this.instructions = new NativeArray<Instruction>(instructions, allocator);
            this.constants = new NativeArray<float>(constants, allocator);
        }

        /// <summary>The formula's value for these inputs, which must be as many as the formula takes.</summary>
        public float Evaluate(float x) => Evaluate(x, 0, 0, 0);

        /// <inheritdoc cref="Evaluate(float)"/>
        public float Evaluate(float x, float y) => Evaluate(x, y, 0, 0);

        /// <inheritdoc cref="Evaluate(float)"/>
        public float Evaluate(float x, float y, float z) => Evaluate(x, y, z, 0);

        /// <inheritdoc cref="Evaluate(float)"/>
        public unsafe float Evaluate(float x, float y, float z, float w) => Interpreter.Run(
            (Instruction*)instructions.GetUnsafeReadOnlyPtr(), instructions.Length,
            (float*)constants.GetUnsafeReadOnlyPtr(), x, y, z, w);

        /// <summary>Frees the formula's native memory.</summary>
        public void Dispose()
        {
            instructions.Dispose();
            constants.Dispose();
        }
    }
}
