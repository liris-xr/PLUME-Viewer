using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace Liris.SymbolicFormulas
{
    /// <summary>
    /// The GPU buffers of formulas recorded again and again with the same program but other constants, e.g. a formula
    /// recorded each frame that captures the frame's duration: <see cref="Bind"/> reuses the program's buffers and
    /// only uploads the constants, where <see cref="SymbolicFormula.Bind"/> makes two buffers per formula.
    /// </summary>
    public sealed class SymbolicFormulaCache : IDisposable
    {
        // shortcut: forgets every program past this many, e.g. a formula whose program changes each frame; keep the
        // least recently used ones if that happens in practice.
        private const int MaxPrograms = 256;

        private readonly Dictionary<string, Buffers> _programs = new();
        private readonly StringBuilder _key = new();

        /// <summary>Binds <paramref name="formula"/> as <see cref="SymbolicFormula.Bind"/> does, through the buffers
        /// of its program, its constants uploaded unless they are those of the formula bound last.</summary>
        public void Bind(SymbolicFormula formula, ComputeShader shader, int kernel, string name)
        {
            var key = KeyOf(formula);
            if (!_programs.TryGetValue(key, out var buffers))
            {
                if (_programs.Count >= MaxPrograms)
                    Dispose();
                buffers = new Buffers(formula);
                _programs.Add(key, buffers);
            }

            if (buffers.ConstantsOf != formula)
            {
                buffers.Constants.SetData(formula.Constants);
                buffers.ConstantsOf = formula;
            }

            formula.Bind(shader, kernel, name, buffers.Instructions, buffers.Constants);
        }

        /// <summary>Releases the buffers of every program.</summary>
        public void Dispose()
        {
            foreach (var buffers in _programs.Values)
            {
                buffers.Instructions.Dispose();
                buffers.Constants.Dispose();
            }

            _programs.Clear();
        }

        // The program: its instructions, how many constants it reads and the inputs it reads.
        private string KeyOf(SymbolicFormula formula)
        {
            _key.Clear();
            foreach (var instruction in formula.Instructions)
                _key.Append((char)instruction.Opcode).Append((char)instruction.Destination).Append((char)instruction.A)
                    .Append((char)instruction.B);
            return _key.Append('|').Append(formula.Constants.Length).Append('|').Append(formula.InputMask).ToString();
        }

        private sealed class Buffers
        {
            public readonly GraphicsBuffer Instructions;
            public readonly GraphicsBuffer Constants;
            public SymbolicFormula ConstantsOf;

            public Buffers(SymbolicFormula formula)
            {
                Instructions = SymbolicFormula.CreateBuffer(formula.Instructions);
                // Its constants uploaded at each bind.
                Constants = SymbolicFormula.CreateBuffer(new float[formula.Constants.Length]);
            }
        }
    }
}
