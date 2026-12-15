# Symbolic Formulas

A formula of one to four floats, written once as a C# lambda and recorded into a small program. That one program
runs in C#, in Burst jobs and in compute shaders, with the same results. Namespace `Liris.SymbolicFormulas`, Unity
2022.3 or later, no package dependency: Burst is optional.

## C#

```csharp
using Liris.SymbolicFormulas;
using static Liris.SymbolicFormulas.SymbolicMath;

var weight = 0.02f;
using var amount = SymbolicFormula.Compile(d => weight * Exp(-4.5f * d * d));
amount.Evaluate(0.5f); // weight was read by Compile: compile again when it changes.
```

The lambda runs once, on `SymbolicFloat` inputs. Operators (`+ - * /`, unary `-`, `< <= > >=`, and `& | !` on
conditions) and the `SymbolicMath` functions record the formula instead of computing it. The functions have the HLSL
names: Exp, Log, Pow, Sqrt, Abs, Min, Max, Clamp, Saturate, Lerp, SmoothStep, Step, Sin, Cos and Select. `Math.Exp(d)`,
`?:`, `&&` and `||` don't compile: branch with `Select`. `Compile` throws `ArgumentException` over 64 instructions or
32 values alive at once (a Gaussian takes 5 instructions and 2 registers).

## Jobs and Burst

```csharp
amount.Evaluate(input, output); // NativeArray<float>s, in a parallel job it waits for

using var native = amount.ToNative(Allocator.TempJob);
// In any job, Burst-compiled or not, and read by several jobs at once:
float value = native.Evaluate(distance);
```

With com.unity.burst installed, the asmdef defines `LIRIS_SYMBOLIC_FORMULAS_BURST` and the parallel job of
`Evaluate` is Burst-compiled. Without it, everything else works the same.

## Compute shaders

`amount.Dispatch(values)` replaces each float of a structured `GraphicsBuffer` by the formula's value at it. To use a
formula in your own kernel, bind it by name:

```hlsl
#include "Packages/fr.liris.symbolic-formulas/ShaderLibrary/SymbolicFormula.hlsl"

SYMBOLIC_FORMULA(amount);  // declares the formula's buffers
SYMBOLIC_FORMULA(blend);

// In the kernel:
float a = EVALUATE_SYMBOLIC_FORMULA(amount, distance);
float b = EVALUATE_SYMBOLIC_FORMULA4(blend, float4(x, y, 0, 0)); // up to four inputs
```

```csharp
amount.Bind(shader, kernel, "amount");
blend.Bind(shader, kernel, "blend");
```

Dispose a formula to release the GPU buffers that `Bind` and `Dispatch` create.

## Semantics: HLSL on D3D11

Every backend computes in IEEE float32 with the rules of HLSL on D3D11:

- `Min` and `Max` ignore a NaN operand, so `Saturate` and `Clamp` turn NaN into the lower bound.
- `Pow(x, y)` is `Exp(y * Log(x))`: NaN for a negative `x`.
- A GPU may compute Exp, Log, Sin and Cos (and `/` and `Sqrt`) a few ulps apart, may flush denormals to 0, and
  computes Sin and Cos accurately only within ±100π.

Only D3D11 has been tested. On Vulkan, HLSL `min` and `max` become SPIR-V `FMin` and `FMax`, whose result for NaN is
undefined.

## Tests

EditMode tests are in `Tests/Editor`. To run them, list the package in the project manifest's `"testables"`.
