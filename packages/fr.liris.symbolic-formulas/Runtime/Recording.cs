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
            Kind == other.Kind && Opcode == other.Opcode && A == other.A && B == other.B && C == other.C;

        public override bool Equals(object obj) => obj is Node other && Equals(other);

        // The enums as numbers: a tuple's hash may box them.
        public override int GetHashCode() => HashCode.Combine((int)Kind, (int)Opcode, A, B, C);

        /// <summary>An operation's operand k, 0 to 2, or <see cref="None"/>.</summary>
        public int Operand(int k) => k == 0 ? A : k == 1 ? B : C;
    }

    /// <summary>
    /// The operations a formula performs while <see cref="SymbolicFormula"/> runs it, then compiled into a program.
    /// Identical operations on identical operands are recorded once, so a sub-expression written twice is computed
    /// once. One recording per thread is reused from one formula to the next, its lists cleared, so that a formula
    /// recorded every frame (see <see cref="SymbolicFormulaCache.Compile{TInputs}"/>) allocates nothing once they
    /// are large enough; a value from an earlier formula is told apart by the recording's version.
    /// </summary>
    internal sealed class Recording
    {
        public const int MaxInstructions = 64;

        [ThreadStatic] private static Recording active;
        [ThreadStatic] private static Recording spare;

        // In recording order, which is an evaluation order: a node's operands are always recorded before it.
        private readonly List<Node> nodes = new List<Node>();
        private readonly Dictionary<Node, int> indices = new Dictionary<Node, int>();

        // What Link works with and makes, reused.
        private readonly List<bool> needed = new List<bool>();
        private readonly List<int> lastUse = new List<int>();
        private readonly List<int> operands = new List<int>();
        private readonly List<bool> busyRegisters = new List<bool>();

        /// <summary>The program Link made last, its constants and the inputs it reads.</summary>
        public readonly List<Instruction> Instructions = new List<Instruction>();
        public readonly List<float> Constants = new List<float>();
        public uint InputMask { get; private set; }

        /// <summary>Changes at each formula recorded: the values of an earlier one are not this one's.</summary>
        public int Version { get; private set; }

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
            var recording = Begin(out var previous);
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
                End(previous);
            }

            recording.Link(result);
            return (recording.Instructions.ToArray(), recording.Constants.ToArray(), recording.InputMask);
        }

        /// <summary>Starts recording a formula: the thread's spare recording, cleared, unless a formula is being
        /// recorded already, e.g. one compiled inside another; then <see cref="End"/>.</summary>
        public static Recording Begin(out Recording previous)
        {
            previous = active;
            var recording = previous == null ? spare ??= new Recording() : new Recording();
            recording.nodes.Clear();
            recording.indices.Clear();
            recording.Version++;
            active = recording;
            return recording;
        }

        public static void End(Recording previous) => active = previous;

        /// <summary>Input <paramref name="index"/> of the formula, which starts in that register.</summary>
        public SymbolicFloat Input(int index)
        {
            if (index < 0 || index >= SymbolicFormula.MaxInputs)
                throw new ArgumentOutOfRangeException(nameof(index), index,
                    $"A formula has inputs 0 to {SymbolicFormula.MaxInputs - 1}.");
            return new SymbolicFloat(this, Version, Record(new Node(NodeKind.Input, default, index)));
        }

        // By its bits, so that 0 and -0 stay apart.
        public SymbolicFloat Constant(float value) => new SymbolicFloat(this, Version,
            Record(new Node(NodeKind.Constant, default, BitConverter.SingleToInt32Bits(value))));

        public SymbolicFloat Float(Opcode opcode, int a, int b = Node.None, int c = Node.None) =>
            new SymbolicFloat(this, Version, Record(new Node(NodeKind.Operation, opcode, a, b, c)));

        public SymbolicBool Bool(Opcode opcode, int a, int b) =>
            new SymbolicBool(this, Version, Record(new Node(NodeKind.Operation, opcode, a, b)));

        /// <summary>Whether a value of this recording at that version belongs to the formula being recorded.
        /// </summary>
        public static bool IsActive(Recording recording, int version) =>
            recording == Active && version == recording.Version;

        private int Record(Node node)
        {
            if (indices.TryGetValue(node, out var index)) return index;
            nodes.Add(node);
            indices.Add(node, nodes.Count - 1);
            return nodes.Count - 1;
        }

        /// <summary>
        /// Makes the program computing <paramref name="result"/> into <see cref="Instructions"/>,
        /// <see cref="Constants"/> and <see cref="InputMask"/>: the operations it needs in recording order, each into
        /// the lowest register free once its operands' last uses have freed theirs.
        /// </summary>
        /// <exception cref="ArgumentException">Too many instructions, or too many values kept at once.</exception>
        public void Link(int result)
        {
            // Walking back from the result, the first use met is a node's last, and a node never met is not needed.
            Fill(needed, nodes.Count, false);
            Fill(lastUse, nodes.Count, 0);
            Fill(operands, nodes.Count, 0);
            needed[result] = true;
            for (var i = result; i >= 0; i--)
            {
                if (!needed[i] || nodes[i].Kind != NodeKind.Operation) continue;
                for (var k = 0; k < 3; k++)
                {
                    var operand = nodes[i].Operand(k);
                    if (operand == Node.None || needed[operand]) continue;
                    needed[operand] = true;
                    lastUse[operand] = i;
                }
            }

            // A register's index, or -1 - the index of a constant. Registers are allocated past the limit, so that
            // the error can tell how many values the formula keeps at once.
            Constants.Clear();
            Instructions.Clear();
            busyRegisters.Clear();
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
                        operands[i] = -1 - Constants.Count;
                        Constants.Add(BitConverter.Int32BitsToSingle(node.A));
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
                            Instructions.Add(Emit(Opcode.Copy, destination, operands[node.A], 0));
                        }

                        Instructions.Add(Emit(Opcode.Select, destination, operands[node.B], operands[node.C]));
                        FreeRegisters(i, node);
                        busyRegisters[destination] = true;
                        operands[i] = destination;
                        break;
                    }
                    default:
                        FreeRegisters(i, node);
                        operands[i] = AllocateRegister(busyRegisters);
                        Instructions.Add(Emit(node.Opcode, operands[i], operands[node.A],
                            node.B == Node.None ? 0 : operands[node.B]));
                        break;
                }
            }

            // Every register is free again for the last operation, so the result lands in register 0, where the
            // interpreters read it, unless it is an input, a constant or a Select.
            if (operands[result] != 0) Instructions.Add(Emit(Opcode.Copy, 0, operands[result], 0));
            InputMask = inputMask;
            if (Instructions.Count > MaxInstructions)
                throw new ArgumentException($"The formula is too long: {Instructions.Count} operations, at most " +
                                            $"{MaxInstructions}. Simplify it.");
            if (busyRegisters.Count > Instruction.RegisterCount)
                throw new ArgumentException($"The formula keeps too many values at once: {busyRegisters.Count}, " +
                                            $"at most {Instruction.RegisterCount}. Simplify it.");
        }

        private void FreeRegisters(int user, Node node)
        {
            for (var k = 0; k < 3; k++)
            {
                var operand = node.Operand(k);
                var isRegister = operand != Node.None && operands[operand] >= 0;
                if (isRegister && lastUse[operand] == user) busyRegisters[operands[operand]] = false;
            }
        }

        private static void Fill<T>(List<T> list, int count, T value)
        {
            list.Clear();
            for (var i = 0; i < count; i++) list.Add(value);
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
