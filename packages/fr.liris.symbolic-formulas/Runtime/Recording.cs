using System;
using System.Collections.Generic;

namespace Liris.SymbolicFormulas
{
    internal enum NodeKind : byte
    {
        Input,
        Constant,
        Operation
    }

    /// <summary>A recorded value: an input of the formula, a constant, or an operation on earlier nodes.</summary>
    internal readonly struct Node : IEquatable<Node>
    {
        /// <summary>The missing operands of an operation that takes fewer than three.</summary>
        public const int None = -1;

        public readonly NodeKind Kind;
        public readonly Opcode Opcode;

        /// <summary>An operation's operand nodes; an input's index or a constant's bits in <see cref="A"/>.</summary>
        public readonly int A, B, C;

        public Node(NodeKind kind, Opcode opcode, int a, int b = None, int c = None)
        {
            Kind = kind;
            Opcode = opcode;
            A = a;
            B = b;
            C = c;
        }

        public bool Equals(Node other) =>
            (Kind, Opcode, A, B, C) == (other.Kind, other.Opcode, other.A, other.B, other.C);

        public override bool Equals(object obj) => obj is Node other && Equals(other);
        public override int GetHashCode() => (Kind, Opcode, A, B, C).GetHashCode();
    }

    /// <summary>
    /// The operations a formula performs while <see cref="SymbolicFormula"/> runs it, then compiled into a program.
    /// Identical operations on identical operands are recorded once, so a sub-expression written twice is computed
    /// once.
    /// </summary>
    internal sealed class Recording
    {
        public const int MaxInstructions = 64;

        [ThreadStatic] private static Recording active;

        // In recording order, which is an evaluation order: a node's operands are always recorded before it.
        private readonly List<Node> nodes = new List<Node>();
        private readonly Dictionary<Node, int> indices = new Dictionary<Node, int>();

        /// <summary>The recording of the formula being compiled.</summary>
        /// <exception cref="InvalidOperationException">No formula is being compiled.</exception>
        public static Recording Active => active ?? throw new InvalidOperationException(
            "Symbolic values only exist inside a formula, while SymbolicFormula.Compile runs it.");

        /// <summary>
        /// Runs the formula once, its inputs read through <see cref="Input"/>, and compiles what it records.
        /// </summary>
        /// <exception cref="ArgumentException">
        /// The formula throws, compiles to too many instructions or keeps too many values at once.
        /// </exception>
        public static (Instruction[] Instructions, float[] Constants, uint InputMask) Compile(
            Func<SymbolicFloat> formula)
        {
            var recording = new Recording();
            var previous = active;
            active = recording;
            int result;
            try
            {
                result = formula().Node;
            }
            catch (Exception exception)
            {
                throw new ArgumentException($"The formula failed while being read: {exception.Message}", exception);
            }
            finally
            {
                active = previous;
            }

            return recording.Link(result);
        }

        /// <summary>Input <paramref name="index"/> of the formula, which starts in that register.</summary>
        public SymbolicFloat Input(int index)
        {
            if (index < 0 || index >= SymbolicFormula.MaxInputs)
                throw new ArgumentOutOfRangeException(nameof(index), index,
                    $"A formula has inputs 0 to {SymbolicFormula.MaxInputs - 1}.");
            return new SymbolicFloat(this, Record(new Node(NodeKind.Input, default, index)));
        }

        // By its bits, so that 0 and -0 stay apart.
        public SymbolicFloat Constant(float value) => new SymbolicFloat(this,
            Record(new Node(NodeKind.Constant, default, BitConverter.SingleToInt32Bits(value))));

        public SymbolicFloat Float(Opcode opcode, int a, int b = Node.None, int c = Node.None) =>
            new SymbolicFloat(this, Record(new Node(NodeKind.Operation, opcode, a, b, c)));

        public SymbolicBool Bool(Opcode opcode, int a, int b) =>
            new SymbolicBool(this, Record(new Node(NodeKind.Operation, opcode, a, b)));

        private int Record(Node node)
        {
            if (indices.TryGetValue(node, out var index)) return index;
            nodes.Add(node);
            indices.Add(node, nodes.Count - 1);
            return nodes.Count - 1;
        }

        /// <summary>
        /// The program computing <paramref name="result"/>: the operations it needs in recording order, each into the
        /// lowest register free once its operands' last uses have freed theirs.
        /// </summary>
        private (Instruction[], float[], uint) Link(int result)
        {
            // Walking back from the result, the first use met is a node's last, and a node never met is not needed.
            var needed = new bool[nodes.Count];
            var lastUse = new int[nodes.Count];
            needed[result] = true;
            for (var i = result; i >= 0; i--)
            {
                if (!needed[i] || nodes[i].Kind != NodeKind.Operation) continue;
                foreach (var operand in new[] { nodes[i].A, nodes[i].B, nodes[i].C })
                {
                    if (operand == Node.None || needed[operand]) continue;
                    needed[operand] = true;
                    lastUse[operand] = i;
                }
            }

            // A register's index, or -1 - the index of a constant. Registers are allocated past the limit, so that
            // the error can tell how many values the formula keeps at once.
            var operands = new int[nodes.Count];
            var constants = new List<float>();
            var instructions = new List<Instruction>();
            var busyRegisters = new List<bool>();
            var inputMask = 0u;
            for (var i = 0; i <= result; i++)
            {
                if (!needed[i]) continue;
                var node = nodes[i];
                switch (node.Kind)
                {
                    case NodeKind.Input:
                        operands[i] = node.A;
                        inputMask |= 1u << node.A;
                        while (busyRegisters.Count <= node.A) busyRegisters.Add(false);
                        busyRegisters[node.A] = true;
                        break;
                    case NodeKind.Constant:
                        operands[i] = -1 - constants.Count;
                        constants.Add(BitConverter.Int32BitsToSingle(node.A));
                        break;
                    case NodeKind.Operation when node.Opcode == Opcode.Select:
                    {
                        // Select reads its condition from its destination: the condition's own register when this is
                        // its last use, else a copy in a new register, taken before the operands free theirs so that
                        // the copy overwrites none of them.
                        var destination = operands[node.A];
                        if (lastUse[node.A] != i)
                        {
                            destination = AllocateRegister(busyRegisters);
                            instructions.Add(Emit(Opcode.Copy, destination, operands[node.A], 0));
                        }

                        instructions.Add(Emit(Opcode.Select, destination, operands[node.B], operands[node.C]));
                        FreeRegisters(i, node);
                        busyRegisters[destination] = true;
                        operands[i] = destination;
                        break;
                    }
                    default:
                        FreeRegisters(i, node);
                        operands[i] = AllocateRegister(busyRegisters);
                        instructions.Add(Emit(node.Opcode, operands[i], operands[node.A],
                            node.B == Node.None ? 0 : operands[node.B]));
                        break;
                }
            }

            // Every register is free again for the last operation, so the result lands in register 0, where the
            // interpreters read it, unless it is an input, a constant or a Select.
            if (operands[result] != 0) instructions.Add(Emit(Opcode.Copy, 0, operands[result], 0));
            if (instructions.Count > MaxInstructions)
                throw new ArgumentException($"The formula is too long: {instructions.Count} operations, at most " +
                                            $"{MaxInstructions}. Simplify it.");
            if (busyRegisters.Count > Instruction.RegisterCount)
                throw new ArgumentException($"The formula keeps too many values at once: {busyRegisters.Count}, " +
                                            $"at most {Instruction.RegisterCount}. Simplify it.");
            return (instructions.ToArray(), constants.ToArray(), inputMask);

            void FreeRegisters(int user, Node node)
            {
                foreach (var operand in new[] { node.A, node.B, node.C })
                {
                    var isRegister = operand != Node.None && operands[operand] >= 0;
                    if (isRegister && lastUse[operand] == user) busyRegisters[operands[operand]] = false;
                }
            }
        }

        // Past the limits the bytes wrap, but such a program is refused before it runs.
        private static Instruction Emit(Opcode opcode, int destination, int a, int b) =>
            new Instruction(opcode, (byte)destination, Operand(a), Operand(b));

        private static byte Operand(int operand) =>
            (byte)(operand >= 0 ? operand : Instruction.RegisterCount - 1 - operand);

        private static int AllocateRegister(List<bool> busyRegisters)
        {
            var register = busyRegisters.IndexOf(false);
            if (register < 0)
            {
                register = busyRegisters.Count;
                busyRegisters.Add(false);
            }

            busyRegisters[register] = true;
            return register;
        }
    }
}
