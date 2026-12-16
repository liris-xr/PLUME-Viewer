// Evaluates a SymbolicFormula on the GPU, as Interpreter.cs does on the CPU. In a kernel:
//     SYMBOLIC_FORMULA(falloff);                                   // declares the formula's resources
//     float value = EVALUATE_SYMBOLIC_FORMULA(falloff, distance);  // a formula of one input
//     float value = EVALUATE_SYMBOLIC_FORMULA4(falloff, float4(x, y, z, w)); // of up to four
// or, for a formula of named inputs, slot k of the C# SymbolicInputs at index k:
//     float inputs[SYMBOLIC_FORMULA_MAX_INPUTS] = (float[SYMBOLIC_FORMULA_MAX_INPUTS])0;
//     if (SYMBOLIC_FORMULA_READS(falloff, 3)) inputs[3] = depth;    // only what the formula reads
//     float value = EVALUATE_SYMBOLIC_FORMULA_INPUTS(falloff, inputs);
// and in C#: formula.Bind(shader, kernel, "falloff").
#ifndef LIRIS_SYMBOLIC_FORMULA_INCLUDED
#define LIRIS_SYMBOLIC_FORMULA_INCLUDED

#define SYMBOLIC_FORMULA(name) \
    StructuredBuffer<uint> name##_instructions; \
    StructuredBuffer<float> name##_constants; \
    uint name##_length; \
    uint name##_inputMask

#define EVALUATE_SYMBOLIC_FORMULA(name, x) EVALUATE_SYMBOLIC_FORMULA4(name, float4(x, 0, 0, 0))
#define EVALUATE_SYMBOLIC_FORMULA4(name, inputs) \
    EvaluateSymbolicFormula(name##_instructions, name##_constants, name##_length, inputs)
#define EVALUATE_SYMBOLIC_FORMULA_INPUTS(name, inputs) \
    EvaluateSymbolicFormulaInputs(name##_instructions, name##_constants, name##_length, inputs)
// Whether the formula reads input k (SymbolicFormula.InputMask): the same for every thread, so no divergence.
#define SYMBOLIC_FORMULA_READS(name, k) (((name##_inputMask) >> (k)) & 1)

// As Instruction.cs: an instruction is its opcode, destination register and operands A and B, a byte each. Operands
// below the register count are registers, the others index the constants.
#define SYMBOLIC_FORMULA_REGISTER_COUNT 32
// Input k starts in register k.
#define SYMBOLIC_FORMULA_MAX_INPUTS SYMBOLIC_FORMULA_REGISTER_COUNT
#define SYMBOLIC_FORMULA_COPY 0
#define SYMBOLIC_FORMULA_NEGATE 1
#define SYMBOLIC_FORMULA_ABS 2
#define SYMBOLIC_FORMULA_SQRT 3
#define SYMBOLIC_FORMULA_EXP 4
#define SYMBOLIC_FORMULA_LOG 5
#define SYMBOLIC_FORMULA_SIN 6
#define SYMBOLIC_FORMULA_COS 7
#define SYMBOLIC_FORMULA_ADD 8
#define SYMBOLIC_FORMULA_SUBTRACT 9
#define SYMBOLIC_FORMULA_MULTIPLY 10
#define SYMBOLIC_FORMULA_DIVIDE 11
#define SYMBOLIC_FORMULA_MIN 12
#define SYMBOLIC_FORMULA_MAX 13
#define SYMBOLIC_FORMULA_LESS 14
#define SYMBOLIC_FORMULA_LESS_OR_EQUAL 15
#define SYMBOLIC_FORMULA_SELECT 16

// HLSL evaluates both sides of ?:, so both reads stay in bounds; the constants hold at least one value.
#define SYMBOLIC_FORMULA_READ(operand) ((operand) < SYMBOLIC_FORMULA_REGISTER_COUNT \
    ? registers[min(operand, SYMBOLIC_FORMULA_REGISTER_COUNT - 1)] \
    : constants[max(operand, SYMBOLIC_FORMULA_REGISTER_COUNT) - SYMBOLIC_FORMULA_REGISTER_COUNT])

// The registers start with the inputs; an array parameter is a copy, so the caller's inputs are left as they were.
float EvaluateSymbolicFormulaInputs(StructuredBuffer<uint> instructions, StructuredBuffer<float> constants,
                                    uint count, float registers[SYMBOLIC_FORMULA_REGISTER_COUNT])
{
    [loop] for (uint i = 0; i < count; i++)
    {
        const uint instruction = instructions[i];
        const uint destination = (instruction >> 8) & 0xFF;
        const float a = SYMBOLIC_FORMULA_READ((instruction >> 16) & 0xFF);
        const float b = SYMBOLIC_FORMULA_READ(instruction >> 24);
        float result;
        [branch] switch (instruction & 0xFF)
        {
        case SYMBOLIC_FORMULA_COPY: result = a; break;
        case SYMBOLIC_FORMULA_NEGATE: result = -a; break;
        case SYMBOLIC_FORMULA_ABS: result = abs(a); break;
        case SYMBOLIC_FORMULA_SQRT: result = sqrt(a); break;
        case SYMBOLIC_FORMULA_EXP: result = exp(a); break;
        case SYMBOLIC_FORMULA_LOG: result = log(a); break;
        case SYMBOLIC_FORMULA_SIN: result = sin(a); break;
        case SYMBOLIC_FORMULA_COS: result = cos(a); break;
        case SYMBOLIC_FORMULA_ADD: result = a + b; break;
        case SYMBOLIC_FORMULA_SUBTRACT: result = a - b; break;
        case SYMBOLIC_FORMULA_MULTIPLY: result = a * b; break;
        case SYMBOLIC_FORMULA_DIVIDE: result = a / b; break;
        case SYMBOLIC_FORMULA_MIN: result = min(a, b); break;
        case SYMBOLIC_FORMULA_MAX: result = max(a, b); break;
        case SYMBOLIC_FORMULA_LESS: result = a < b ? 1 : 0; break;
        case SYMBOLIC_FORMULA_LESS_OR_EQUAL: result = a <= b ? 1 : 0; break;
        case SYMBOLIC_FORMULA_SELECT: result = registers[destination] != 0 ? a : b; break;
        default: result = asfloat(0x7FC00000); break; // NaN
        }
        registers[destination] = result;
    }
    return registers[0];
}

float EvaluateSymbolicFormula(StructuredBuffer<uint> instructions, StructuredBuffer<float> constants, uint count,
                              float4 inputs)
{
    float registers[SYMBOLIC_FORMULA_REGISTER_COUNT] = (float[SYMBOLIC_FORMULA_REGISTER_COUNT])0;
    registers[0] = inputs.x;
    registers[1] = inputs.y;
    registers[2] = inputs.z;
    registers[3] = inputs.w;
    return EvaluateSymbolicFormulaInputs(instructions, constants, count, registers);
}

#endif
