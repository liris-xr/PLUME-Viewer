using System;
using System.Collections.Generic;
using UnityEngine;

namespace Liris.SymbolicFormulas
{
    /// <summary>
    /// Formulas recorded again and again with the same program but other constants, e.g. a formula recorded each frame
    /// that captures the frame's duration. <see cref="Compile{TInputs}"/> records the formula, which reads the
    /// constants, but keeps one formula per program, its constants written again in place; <see cref="Bind"/> reuses
    /// the program's GPU buffers and only uploads the constants. Once the programs are known, neither allocates.
    /// </summary>
    public sealed class SymbolicFormulaCache : IDisposable
    {
        // shortcut: forgets every program past this many, e.g. a formula whose program changes each frame; keep the
        // least recently used ones if that happens in practice.
        private const int MaxPrograms = 256;

        // The programs, by the hash of their instructions, constant count and input mask.
        private readonly Dictionary<int, List<Program>> _programs = new Dictionary<int, List<Program>>();
        private int _programCount;

        /// <summary>
        /// Records <paramref name="formula"/> as <see cref="SymbolicFormula.Compile{TInputs}"/> does, into the formula
        /// this cache keeps for its program, its constants now those just read. The same instance comes back for the
        /// same program: use it before compiling that program again, and do not dispose it, which the cache does.
        /// </summary>
        /// <exception cref="ArgumentException">As <see cref="SymbolicFormula.Compile{TInputs}"/>.</exception>
        public SymbolicFormula Compile<TInputs>(Func<TInputs, SymbolicFloat> formula)
            where TInputs : SymbolicInputs, new()
        {
            var recording = Recording.Begin(out var previous);
            int result;
            try
            {
                result = formula(InputsOf<TInputs>.Instance).Node;
            }
            catch (Exception exception)
            {
                throw new ArgumentException($"The formula failed while being read: {exception.Message}", exception);
            }
            finally
            {
                Recording.End(previous);
            }

            recording.Link(result);
            var instructions = recording.Instructions;
            var constants = recording.Constants;
            var hash = Hash(instructions, constants.Count, recording.InputMask);
            var program = Find(hash, instructions, constants.Count, recording.InputMask) ??
                          Add(hash, new SymbolicFormula(instructions.ToArray(), constants.ToArray(),
                              recording.InputMask));
            program.Compiled ??= new SymbolicFormula(program.Instructions, new float[constants.Count],
                recording.InputMask);

            var compiled = program.Compiled;
            constants.CopyTo(compiled.Constants);
            compiled.ConstantsVersion++;
            return compiled;
        }

        /// <summary>Binds <paramref name="formula"/> as <see cref="SymbolicFormula.Bind"/> does, through the buffers
        /// of its program, its constants uploaded unless they are those bound last.</summary>
        public void Bind(SymbolicFormula formula, ComputeShader shader, int kernel, string name)
        {
            var instructions = formula.Instructions;
            var hash = Hash(instructions, formula.Constants.Length, formula.InputMask);
            var program = Find(hash, instructions, formula.Constants.Length, formula.InputMask) ??
                          Add(hash, formula);

            program.InstructionBuffer ??= SymbolicFormula.CreateBuffer(program.Instructions);
            // Its constants uploaded at each bind of other ones.
            program.ConstantBuffer ??= SymbolicFormula.CreateBuffer(new float[formula.Constants.Length]);
            if (program.ConstantsOf != formula || program.ConstantsVersion != formula.ConstantsVersion)
            {
                program.ConstantBuffer.SetData(formula.Constants);
                program.ConstantsOf = formula;
                program.ConstantsVersion = formula.ConstantsVersion;
            }

            formula.Bind(shader, kernel, name, program.InstructionBuffer, program.ConstantBuffer);
        }

        /// <summary>Releases the buffers of every program, and forgets the formulas it kept.</summary>
        public void Dispose()
        {
            foreach (var programs in _programs.Values)
            {
                foreach (var program in programs)
                {
                    program.InstructionBuffer?.Dispose();
                    program.ConstantBuffer?.Dispose();
                    program.Compiled?.Dispose();
                }
            }

            _programs.Clear();
            _programCount = 0;
        }

        private Program Find(int hash, IReadOnlyList<Instruction> instructions, int constantCount, uint inputMask)
        {
            if (!_programs.TryGetValue(hash, out var programs))
                return null;

            foreach (var program in programs)
            {
                if (program.Matches(instructions, constantCount, inputMask))
                    return program;
            }

            return null;
        }

        private Program Add(int hash, SymbolicFormula formula)
        {
            if (_programCount >= MaxPrograms)
                Dispose();
            if (!_programs.TryGetValue(hash, out var programs))
                _programs.Add(hash, programs = new List<Program>());

            var program = new Program(formula.Instructions, formula.Constants.Length, formula.InputMask);
            programs.Add(program);
            _programCount++;
            return program;
        }

        private static int Hash(IReadOnlyList<Instruction> instructions, int constantCount, uint inputMask)
        {
            var hash = HashCode.Combine(instructions.Count, constantCount, inputMask);
            for (var i = 0; i < instructions.Count; i++)
            {
                var instruction = instructions[i];
                hash = HashCode.Combine(hash, (int)instruction.Opcode, instruction.Destination, instruction.A,
                    instruction.B);
            }

            return hash;
        }

        // A program: its instructions, how many constants it reads and the inputs it reads; its GPU buffers, whose
        // constants were uploaded last, and the formula Compile keeps for it.
        private sealed class Program
        {
            public readonly Instruction[] Instructions;
            private readonly int _constantCount;
            private readonly uint _inputMask;
            public GraphicsBuffer InstructionBuffer;
            public GraphicsBuffer ConstantBuffer;
            public SymbolicFormula ConstantsOf;
            public int ConstantsVersion;
            public SymbolicFormula Compiled;

            public Program(Instruction[] instructions, int constantCount, uint inputMask)
            {
                Instructions = instructions;
                _constantCount = constantCount;
                _inputMask = inputMask;
            }

            public bool Matches(IReadOnlyList<Instruction> instructions, int constantCount, uint inputMask)
            {
                if (instructions.Count != Instructions.Length || constantCount != _constantCount ||
                    inputMask != _inputMask)
                    return false;

                for (var i = 0; i < Instructions.Length; i++)
                {
                    Instruction a = Instructions[i], b = instructions[i];
                    if (a.Opcode != b.Opcode || a.Destination != b.Destination || a.A != b.A || a.B != b.B)
                        return false;
                }

                return true;
            }
        }

        // One instance of the inputs per type: they hold nothing, their properties read the recording's inputs.
        private static class InputsOf<TInputs> where TInputs : SymbolicInputs, new()
        {
            [ThreadStatic] private static TInputs _instance;

            public static TInputs Instance => _instance ??= new TInputs();
        }
    }
}
