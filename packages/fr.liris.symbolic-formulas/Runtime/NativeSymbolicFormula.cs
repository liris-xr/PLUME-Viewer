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

        internal NativeSymbolicFormula(Instruction[] instructions, float[] constants, uint inputMask,
            Allocator allocator)
        {
            this.instructions = new NativeArray<Instruction>(instructions, allocator);
            this.constants = new NativeArray<float>(constants, allocator);
            InputMask = inputMask;
        }

        /// <inheritdoc cref="SymbolicFormula.InputMask"/>
        public uint InputMask { get; }

        /// <summary>The formula's value for these inputs, which must be as many as the formula takes.</summary>
        public float Evaluate(float x) => Evaluate(x, 0, 0, 0);

        /// <inheritdoc cref="Evaluate(float)"/>
        public float Evaluate(float x, float y) => Evaluate(x, y, 0, 0);

        /// <inheritdoc cref="Evaluate(float)"/>
        public float Evaluate(float x, float y, float z) => Evaluate(x, y, z, 0);

        /// <inheritdoc cref="Evaluate(float)"/>
        public unsafe float Evaluate(float x, float y, float z, float w)
        {
            var inputs = stackalloc float[] { x, y, z, w };
            return Run(inputs, 4);
        }

        /// <summary>
        /// The formula's value for these inputs, input k at index k, as many as the formula reads (an input
        /// beyond <paramref name="inputs"/> reads 0).
        /// </summary>
        public unsafe float Evaluate(ReadOnlySpan<float> inputs)
        {
            fixed (float* values = inputs) return Run(values, inputs.Length);
        }

        /// <summary>Frees the formula's native memory.</summary>
        public void Dispose()
        {
            instructions.Dispose();
            constants.Dispose();
        }

        private unsafe float Run(float* inputs, int inputCount) => Interpreter.Run(
            (Instruction*)instructions.GetUnsafeReadOnlyPtr(), instructions.Length,
            (float*)constants.GetUnsafeReadOnlyPtr(), inputs, inputCount);
    }
}
