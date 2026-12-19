# Changelog

## [Unreleased]

### Added

- `SymbolicFormulaCache.Compile<TInputs>`: records a formula into the one the cache keeps for its program, its
  constants written again in place, so that a formula recorded every frame (e.g. capturing the frame's duration)
  allocates nothing once its program is known.

### Changed

- Recording reuses one recording per thread, and `SymbolicFormulaCache.Bind` finds programs and binds kernel properties
  without building strings: neither allocates in steady state.

## [0.2.0] - 2026-12-16

### Added

- `SymbolicFloat2`, `SymbolicFloat3` and `SymbolicFloat4`: vectors of `SymbolicFloat` components (`+ - * /` component
  by component, scaling by a number, implicit from `Vector2`/`Vector3`/`Vector4`), recorded one component at a time;
  `Dot`, `Length`, `Distance` and `Normalize` in `SymbolicMath`.
- `SymbolicInputs` and `SymbolicFormula.Compile<TInputs>`: formulas of up to 32 named inputs, evaluated with
  `Evaluate(ReadOnlySpan<float>)` in C# and in jobs, and with `EVALUATE_SYMBOLIC_FORMULA_INPUTS` in kernels.
- `InputMask` on `SymbolicFormula` and `NativeSymbolicFormula`, and `SYMBOLIC_FORMULA_READS(name, k)` in HLSL: the
  inputs a formula reads, so a kernel computes only those.

### Changed

- `Compile` throws `ArgumentException` with "The formula is too long: …", "The formula keeps too many values at
  once: …" or "The formula failed while being read: …", the last wrapping what the formula threw.

## [0.1.0] - 2026-12-15

### Added

- `SymbolicFormula`: a C# lambda of one to four floats, compiled once into a program of at most 64 instructions and
  32 registers, evaluated in C#, in jobs (`Evaluate` over `NativeArray`s, or `ToNative` in one's own jobs, Burst or
  not) and on the GPU (`Dispatch`, or `Bind` to one's own kernel).
- `SymbolicMath`: the formula functions, with HLSL's names and D3D11 rules on every backend.
- `ShaderLibrary/SymbolicFormula.hlsl`: the GPU interpreter, with the `SYMBOLIC_FORMULA` and
  `EVALUATE_SYMBOLIC_FORMULA` macros.
