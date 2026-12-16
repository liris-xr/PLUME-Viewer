using UnityEngine;

namespace Liris.SymbolicFormulas
{
    /// <summary>
    /// A vector of 2 <see cref="SymbolicFloat"/> components inside a formula, as HLSL's <c>float2</c>: operators work
    /// component by component, or scale by a number. <see cref="Vector2"/> values convert to it. The formula records
    /// each component's operations, so a vector operation counts as one per component.
    /// </summary>
    public readonly struct SymbolicFloat2
    {
        public readonly SymbolicFloat x, y;

        public SymbolicFloat2(SymbolicFloat x, SymbolicFloat y)
        {
            this.x = x;
            this.y = y;
        }

        public static implicit operator SymbolicFloat2(Vector2 value) => new SymbolicFloat2(value.x, value.y);

        public static SymbolicFloat2 operator -(SymbolicFloat2 v) => new SymbolicFloat2(-v.x, -v.y);

        public static SymbolicFloat2 operator +(SymbolicFloat2 a, SymbolicFloat2 b) =>
            new SymbolicFloat2(a.x + b.x, a.y + b.y);

        public static SymbolicFloat2 operator -(SymbolicFloat2 a, SymbolicFloat2 b) =>
            new SymbolicFloat2(a.x - b.x, a.y - b.y);

        public static SymbolicFloat2 operator *(SymbolicFloat2 a, SymbolicFloat2 b) =>
            new SymbolicFloat2(a.x * b.x, a.y * b.y);

        public static SymbolicFloat2 operator /(SymbolicFloat2 a, SymbolicFloat2 b) =>
            new SymbolicFloat2(a.x / b.x, a.y / b.y);

        public static SymbolicFloat2 operator *(SymbolicFloat2 v, SymbolicFloat s) =>
            new SymbolicFloat2(v.x * s, v.y * s);

        public static SymbolicFloat2 operator *(SymbolicFloat s, SymbolicFloat2 v) => v * s;

        public static SymbolicFloat2 operator /(SymbolicFloat2 v, SymbolicFloat s) =>
            new SymbolicFloat2(v.x / s, v.y / s);
    }
}
