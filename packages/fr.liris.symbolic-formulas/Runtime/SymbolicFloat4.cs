using UnityEngine;

namespace Liris.SymbolicFormulas
{
    /// <summary>
    /// A vector of 4 <see cref="SymbolicFloat"/> components inside a formula, as HLSL's <c>float4</c>: operators work
    /// component by component, or scale by a number. <see cref="Vector4"/> values convert to it. The formula records
    /// each component's operations, so a vector operation counts as one per component.
    /// </summary>
    public readonly struct SymbolicFloat4
    {
        public readonly SymbolicFloat x, y, z, w;

        public SymbolicFloat4(SymbolicFloat x, SymbolicFloat y, SymbolicFloat z, SymbolicFloat w)
        {
            this.x = x;
            this.y = y;
            this.z = z;
            this.w = w;
        }

        public static implicit operator SymbolicFloat4(Vector4 value) =>
            new SymbolicFloat4(value.x, value.y, value.z, value.w);

        public static SymbolicFloat4 operator -(SymbolicFloat4 v) => new SymbolicFloat4(-v.x, -v.y, -v.z, -v.w);

        public static SymbolicFloat4 operator +(SymbolicFloat4 a, SymbolicFloat4 b) =>
            new SymbolicFloat4(a.x + b.x, a.y + b.y, a.z + b.z, a.w + b.w);

        public static SymbolicFloat4 operator -(SymbolicFloat4 a, SymbolicFloat4 b) =>
            new SymbolicFloat4(a.x - b.x, a.y - b.y, a.z - b.z, a.w - b.w);

        public static SymbolicFloat4 operator *(SymbolicFloat4 a, SymbolicFloat4 b) =>
            new SymbolicFloat4(a.x * b.x, a.y * b.y, a.z * b.z, a.w * b.w);

        public static SymbolicFloat4 operator /(SymbolicFloat4 a, SymbolicFloat4 b) =>
            new SymbolicFloat4(a.x / b.x, a.y / b.y, a.z / b.z, a.w / b.w);

        public static SymbolicFloat4 operator *(SymbolicFloat4 v, SymbolicFloat s) =>
            new SymbolicFloat4(v.x * s, v.y * s, v.z * s, v.w * s);

        public static SymbolicFloat4 operator *(SymbolicFloat s, SymbolicFloat4 v) => v * s;

        public static SymbolicFloat4 operator /(SymbolicFloat4 v, SymbolicFloat s) =>
            new SymbolicFloat4(v.x / s, v.y / s, v.z / s, v.w / s);
    }
}
