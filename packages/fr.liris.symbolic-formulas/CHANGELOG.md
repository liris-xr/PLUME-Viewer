# Changelog

## [0.1.0] - 2026-12-15

### Added

- `SymbolicFormula`: a C# lambda of one to four floats, compiled once into a program of at most 64 instructions and
  32 registers, evaluated in C#, in jobs (`Evaluate` over `NativeArray`s, or `ToNative` in one's own jobs, Burst or
  not) and on the GPU (`Dispatch`, or `Bind` to one's own kernel).
- `SymbolicMath`: the formula functions, with HLSL's names and D3D11 rules on every backend.
- `ShaderLibrary/SymbolicFormula.hlsl`: the GPU interpreter, with the `SYMBOLIC_FORMULA` and
  `EVALUATE_SYMBOLIC_FORMULA` macros.
