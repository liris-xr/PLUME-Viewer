using UnityEngine;

namespace Liris.SymbolicFormulas
{
    /// <summary>
    /// A vector of 3 <see cref="SymbolicFloat"/> components inside a formula, as HLSL's <c>float3</c>: operators work
    /// component by component, or scale by a number. <see cref="Vector3"/> values convert to it. The formula records
    /// each component's operations, so a vector operation counts as one per component.
    /// </summary>
    public readonly struct SymbolicFloat3
    {
        public readonly SymbolicFloat x, y, z;

        public SymbolicFloat3(SymbolicFloat x, SymbolicFloat y, SymbolicFloat z)
        {
            this.x = x;
            this.y = y;
            this.z = z;
        }

        public static implicit operator SymbolicFloat3(Vector3 value) => new SymbolicFloat3(value.x, value.y, value.z);

        public static SymbolicFloat3 operator -(SymbolicFloat3 v) => new SymbolicFloat3(-v.x, -v.y, -v.z);

        public static SymbolicFloat3 operator +(SymbolicFloat3 a, SymbolicFloat3 b) =>
            new SymbolicFloat3(a.x + b.x, a.y + b.y, a.z + b.z);

        public static SymbolicFloat3 operator -(SymbolicFloat3 a, SymbolicFloat3 b) =>
            new SymbolicFloat3(a.x - b.x, a.y - b.y, a.z - b.z);

        public static SymbolicFloat3 operator *(SymbolicFloat3 a, SymbolicFloat3 b) =>
            new SymbolicFloat3(a.x * b.x, a.y * b.y, a.z * b.z);

        public static SymbolicFloat3 operator /(SymbolicFloat3 a, SymbolicFloat3 b) =>
            new SymbolicFloat3(a.x / b.x, a.y / b.y, a.z / b.z);

        public static SymbolicFloat3 operator *(SymbolicFloat3 v, SymbolicFloat s) =>
            new SymbolicFloat3(v.x * s, v.y * s, v.z * s);

        public static SymbolicFloat3 operator *(SymbolicFloat s, SymbolicFloat3 v) => v * s;

        public static SymbolicFloat3 operator /(SymbolicFloat3 v, SymbolicFloat s) =>
            new SymbolicFloat3(v.x / s, v.y / s, v.z / s);
    }
}
