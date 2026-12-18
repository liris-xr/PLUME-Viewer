using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using UnityEngine;
#if LIRIS_SYMBOLIC_FORMULAS_BURST
using Unity.Burst;
#endif

namespace Liris.SymbolicFormulas
{
    /// <summary>
    /// A formula of one to four numbers, or of up to 32 named inputs (<see cref="SymbolicInputs"/>), written as a C#
    /// lambda and recorded once into a small program, then evaluated as often as needed: in C#
    /// (<see cref="Evaluate(float)"/>), in a parallel job
    /// (<see cref="Evaluate(NativeArray{float}, NativeArray{float})"/>, or <see cref="ToNative"/> in one's own jobs),
    /// or on the GPU (<see cref="Dispatch"/>, or <see cref="Bind"/> in one's own kernels). Every backend runs the same
    /// program in IEEE float32, except that a GPU may compute Exp, Log, Sin and Cos a few ulps apart and flush
    /// denormals to 0. Burst is optional: with com.unity.burst installed, the parallel job is Burst-compiled;
    /// <see cref="NativeSymbolicFormula"/> works in any Burst job either way.
    /// </summary>
    /// <example>
    /// <code>
    /// using static Liris.SymbolicFormulas.SymbolicMath;
    ///
    /// var weight = 0.02f;
    /// using var amount = SymbolicFormula.Compile(d => weight * Exp(-4.5f * d * d));
    /// amount.Evaluate(0.5f); // weight is now a constant of the formula: compile again when it changes.
    /// </code>
    /// </example>
    public sealed class SymbolicFormula : IDisposable
    {
        /// <summary>How many inputs a formula can read: <see cref="SymbolicInputs"/> slots 0 to 31.</summary>
        public const int MaxInputs = Instruction.RegisterCount;

        private const int GroupSize = 256;
        private const int MaxGroups = 65535;

        private static ComputeShader evaluateInPlace;

        internal readonly Instruction[] Instructions;
        internal readonly float[] Constants;
        // The inputs of a formula of one to four numbers, 0 for a formula of named inputs.
        private readonly int inputCount;
        private GraphicsBuffer instructionBuffer;
        private GraphicsBuffer constantBuffer;

        // The kernel properties of each name a formula is bound as: building them anew at each bind allocates.
        private static readonly Dictionary<string, (int Instructions, int Constants, int Length, int InputMask)>
            PropertiesByName = new Dictionary<string, (int, int, int, int)>();

        private SymbolicFormula(int inputCount, Func<SymbolicFloat> formula)
        {
            this.inputCount = inputCount;
            (Instructions, Constants, InputMask) = Recording.Compile(formula);
        }

        /// <summary>A formula of named inputs of this program, e.g. one a <see cref="SymbolicFormulaCache"/> keeps.
        /// </summary>
        internal SymbolicFormula(Instruction[] instructions, float[] constants, uint inputMask)
        {
            Instructions = instructions;
            Constants = constants;
            InputMask = inputMask;
        }

        /// <summary>Changes whenever <see cref="Constants"/> are written again in place (see
        /// <see cref="SymbolicFormulaCache.Compile{TInputs}"/>).</summary>
        internal int ConstantsVersion { get; set; }

        /// <summary>
        /// The inputs the formula reads, bit k for input k: a kernel can skip computing the others. An input the
        /// result does not depend on is not read.
        /// </summary>
        public uint InputMask { get; }

        /// <summary>
        /// Runs <paramref name="formula"/> once on a symbolic input, recording what it computes. The C# values it
        /// captures are read now and become constants of the formula.
        /// </summary>
        /// <exception cref="ArgumentException">
        /// The formula throws ("The formula failed while being read: ..."), compiles to more than 64 instructions
        /// ("The formula is too long: ..."), or keeps more than 32 values at once ("The formula keeps too many values
        /// at once: ...").
        /// </exception>
        public static SymbolicFormula Compile(Func<SymbolicFloat, SymbolicFloat> formula) =>
            new SymbolicFormula(1, () => formula(Input(0)));

        /// <inheritdoc cref="Compile(Func{SymbolicFloat, SymbolicFloat})"/>
        public static SymbolicFormula Compile(Func<SymbolicFloat, SymbolicFloat, SymbolicFloat> formula) =>
            new SymbolicFormula(2, () => formula(Input(0), Input(1)));

        /// <inheritdoc cref="Compile(Func{SymbolicFloat, SymbolicFloat})"/>
        public static SymbolicFormula Compile(
            Func<SymbolicFloat, SymbolicFloat, SymbolicFloat, SymbolicFloat> formula) =>
            new SymbolicFormula(3, () => formula(Input(0), Input(1), Input(2)));

        /// <inheritdoc cref="Compile(Func{SymbolicFloat, SymbolicFloat})"/>
        public static SymbolicFormula Compile(
            Func<SymbolicFloat, SymbolicFloat, SymbolicFloat, SymbolicFloat, SymbolicFloat> formula) =>
            new SymbolicFormula(4, () => formula(Input(0), Input(1), Input(2), Input(3)));

        /// <summary>
        /// Runs <paramref name="formula"/> once on a new <typeparamref name="TInputs"/>, whose properties read the
        /// formula's inputs, recording what it computes. The C# values it captures become constants of the formula.
        /// Evaluate it with <see cref="Evaluate(ReadOnlySpan{float})"/>, input k at index k.
        /// </summary>
        /// <exception cref="ArgumentException">
        /// The formula throws ("The formula failed while being read: ..."), compiles to more than 64 instructions
        /// ("The formula is too long: ..."), or keeps more than 32 values at once ("The formula keeps too many values
        /// at once: ...").
        /// </exception>
        public static SymbolicFormula Compile<TInputs>(Func<TInputs, SymbolicFloat> formula)
            where TInputs : SymbolicInputs, new() =>
            new SymbolicFormula(0, () => formula(new TInputs()));

        private static SymbolicFloat Input(int index) => Recording.Active.Input(index);

        /// <summary>The formula's value for these inputs, computed in C#.</summary>
        /// <exception cref="ArgumentException">The formula takes another number of inputs.</exception>
        public float Evaluate(float x) => Evaluate(1, x, 0, 0, 0);

        /// <inheritdoc cref="Evaluate(float)"/>
        public float Evaluate(float x, float y) => Evaluate(2, x, y, 0, 0);

        /// <inheritdoc cref="Evaluate(float)"/>
        public float Evaluate(float x, float y, float z) => Evaluate(3, x, y, z, 0);

        /// <inheritdoc cref="Evaluate(float)"/>
        public float Evaluate(float x, float y, float z, float w) => Evaluate(4, x, y, z, w);

        /// <summary>The formula's value for these inputs, input k at index k, computed in C#.</summary>
        /// <exception cref="ArgumentException">The formula reads an input beyond <paramref name="inputs"/>.</exception>
        public unsafe float Evaluate(ReadOnlySpan<float> inputs)
        {
            if (inputs.Length < MaxInputs && InputMask >> inputs.Length != 0)
                throw new ArgumentException(
                    $"The formula reads inputs beyond the {inputs.Length} given (input mask 0x{InputMask:X8}).",
                    nameof(inputs));
            fixed (Instruction* instructions = Instructions)
            fixed (float* constants = Constants)
            fixed (float* values = inputs)
                return Interpreter.Run(instructions, Instructions.Length, constants, values, inputs.Length);
        }

        /// <summary>
        /// Writes the formula's value at each value of <paramref name="input"/> to the same index of
        /// <paramref name="output"/>, in a parallel job it waits for.
        /// </summary>
        /// <exception cref="ArgumentException">
        /// The formula takes more than one input, or the arrays differ in length.
        /// </exception>
        public void Evaluate(NativeArray<float> input, NativeArray<float> output)
        {
            CheckInputCount(1);
            if (input.Length != output.Length)
                throw new ArgumentException("The output must be as long as the input.", nameof(output));
            using var formula = ToNative(Allocator.TempJob);
            new EvaluationJob { Formula = formula, Input = input, Output = output }.Schedule(input.Length, 1024)
                .Complete();
        }

        /// <summary>Replaces each of <paramref name="values"/> by the formula's value at it, on the GPU.</summary>
        /// <param name="values">A structured buffer of floats.</param>
        /// <exception cref="ArgumentException">
        /// The formula takes more than one input, or <paramref name="values"/> does not hold floats.
        /// </exception>
        public void Dispatch(GraphicsBuffer values)
        {
            CheckInputCount(1);
            if (values.stride != sizeof(float))
                throw new ArgumentException("The values must be floats.", nameof(values));
            if (evaluateInPlace == null)
                evaluateInPlace = Resources.Load<ComputeShader>("SymbolicFormulas/EvaluateInPlace");
            var kernel = evaluateInPlace.FindKernel("EvaluateInPlace");
            Bind(evaluateInPlace, kernel, "formula");
            evaluateInPlace.SetBuffer(kernel, "values", values);
            evaluateInPlace.SetInt("count", values.count);
            // A dispatch is limited to 65535 groups, so a larger buffer takes several.
            for (var start = 0; start < values.count; start += MaxGroups * GroupSize)
            {
                evaluateInPlace.SetInt("start", start);
                var groups = Math.Min(MaxGroups, (values.count - start + GroupSize - 1) / GroupSize);
                evaluateInPlace.Dispatch(kernel, groups, 1, 1);
            }
        }

        /// <summary>
        /// Binds the formula to <paramref name="kernel"/> of <paramref name="shader"/>, which includes
        /// <c>Packages/fr.liris.symbolic-formulas/ShaderLibrary/SymbolicFormula.hlsl</c>, declares the formula with
        /// <c>SYMBOLIC_FORMULA(name)</c> and evaluates it with <c>EVALUATE_SYMBOLIC_FORMULA(name, x)</c>, or
        /// <c>EVALUATE_SYMBOLIC_FORMULA4(name, float4(x, y, z, w))</c> for several inputs, or
        /// <c>EVALUATE_SYMBOLIC_FORMULA_INPUTS(name, inputs)</c> for named inputs, from a
        /// <c>float inputs[SYMBOLIC_FORMULA_MAX_INPUTS]</c> holding at least the inputs that
        /// <c>SYMBOLIC_FORMULA_READS(name, k)</c> says the formula reads.
        /// </summary>
        public void Bind(ComputeShader shader, int kernel, string name)
        {
            instructionBuffer ??= CreateBuffer(Instructions);
            constantBuffer ??= CreateBuffer(Constants);
            Bind(shader, kernel, name, instructionBuffer, constantBuffer);
        }

        /// <summary>Binds the formula through buffers holding its instructions and constants, e.g. those of a
        /// <see cref="SymbolicFormulaCache"/>.</summary>
        internal void Bind(ComputeShader shader, int kernel, string name, GraphicsBuffer instructions,
            GraphicsBuffer constants)
        {
            if (!PropertiesByName.TryGetValue(name, out var properties))
            {
                properties = (Shader.PropertyToID(name + "_instructions"), Shader.PropertyToID(name + "_constants"),
                    Shader.PropertyToID(name + "_length"), Shader.PropertyToID(name + "_inputMask"));
                PropertiesByName.Add(name, properties);
            }

            shader.SetBuffer(kernel, properties.Instructions, instructions);
            shader.SetBuffer(kernel, properties.Constants, constants);
            shader.SetInt(properties.Length, Instructions.Length);
            shader.SetInt(properties.InputMask, unchecked((int)InputMask));
        }

        /// <summary>A copy of the formula in native memory, to evaluate in jobs; dispose it.</summary>
        public NativeSymbolicFormula ToNative(Allocator allocator) =>
            new NativeSymbolicFormula(Instructions, Constants, InputMask, allocator);

        /// <summary>
        /// Releases the GPU buffers that <see cref="Bind"/> and <see cref="Dispatch"/> create. Using them afterwards
        /// creates new ones.
        /// </summary>
        public void Dispose()
        {
            instructionBuffer?.Dispose();
            instructionBuffer = null;
            constantBuffer?.Dispose();
            constantBuffer = null;
        }

        private unsafe float Evaluate(int count, float x, float y, float z, float w)
        {
            CheckInputCount(count);
            var inputs = stackalloc float[] { x, y, z, w };
            return Evaluate(new ReadOnlySpan<float>(inputs, count));
        }

        private void CheckInputCount(int count)
        {
            if (inputCount == 0)
                throw new ArgumentException("The formula takes named inputs: evaluate it with Evaluate(inputs).");
            if (count != inputCount)
                throw new ArgumentException($"The formula takes {inputCount} inputs, not {count}.");
        }

        internal static GraphicsBuffer CreateBuffer<T>(T[] data) where T : struct
        {
            // A buffer can't be empty, and the shader reads no further than the formula's length.
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Math.Max(1, data.Length),
                UnsafeUtility.SizeOf<T>());
            buffer.SetData(data);
            return buffer;
        }

#if LIRIS_SYMBOLIC_FORMULAS_BURST
        [BurstCompile]
#endif
        private struct EvaluationJob : IJobParallelFor
        {
            public NativeSymbolicFormula Formula;
            [ReadOnly] public NativeArray<float> Input;
            [WriteOnly] public NativeArray<float> Output;

            public void Execute(int index) => Output[index] = Formula.Evaluate(Input[index]);
        }
    }
}
