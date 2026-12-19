using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>
    /// A point on a mesh: a triangle and barycentric coordinates in it, in Unity's convention, that of
    /// <c>RaycastHit.triangleIndex</c> and <c>barycentricCoordinate</c>: the point is x·p0 + y·p1 + z·p2, p0, p1 and p2
    /// the triangle's corners in index order, its index counted over the mesh's submeshes. 8 bytes, as in HLSL: y and z
    /// kept to 1/65535, rounded down, x recomputed so that the three sum to 1.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct MeshSample : IEquatable<MeshSample>
    {
        // Of a component, and of their sum, as the GPU interpolates them.
        private const float Tolerance = 1e-3f;

        private readonly uint _triangle;

        // y in the low 16 bits, z in the high ones.
        private readonly uint _yz;

        /// <exception cref="ArgumentException">The triangle index is negative, or the coordinates are not barycentric:
        /// a component below 0 or a sum other than 1.</exception>
        public MeshSample(int triangleIndex, Vector3 barycentricCoordinate)
        {
            var b = barycentricCoordinate;
            if (triangleIndex < 0 || b.x < -Tolerance || b.y < -Tolerance || b.z < -Tolerance ||
                Mathf.Abs(b.x + b.y + b.z - 1) > Tolerance)
                throw new ArgumentException(
                    $"Not a point of a triangle: triangle {triangleIndex}, barycentric coordinates {b}.");

            _triangle = (uint)triangleIndex;
            var y = (uint)(Mathf.Clamp01(b.y) * ushort.MaxValue);
            // At most 1 - y, x slightly below 0 within the tolerance.
            var z = Math.Min((uint)(Mathf.Clamp01(b.z) * ushort.MaxValue), ushort.MaxValue - y);
            _yz = y | z << 16;
        }

        public int TriangleIndex => (int)_triangle;

        public Vector3 BarycentricCoordinate
        {
            get
            {
                var y = (_yz & 0xFFFF) / (float)ushort.MaxValue;
                var z = (_yz >> 16) / (float)ushort.MaxValue;
                return new Vector3(1 - y - z, y, z);
            }
        }

        public bool Equals(MeshSample other) => _triangle == other._triangle && _yz == other._yz;
        public override bool Equals(object obj) => obj is MeshSample other && Equals(other);
        public override int GetHashCode() => (int)(_triangle * 397 ^ _yz);
        public static bool operator ==(MeshSample left, MeshSample right) => left.Equals(right);
        public static bool operator !=(MeshSample left, MeshSample right) => !left.Equals(right);
        public override string ToString() => $"triangle {TriangleIndex} at {BarycentricCoordinate}";
    }

    /// <summary>
    /// A point of a renderer's surface, a mesh renderer's or a skinned mesh renderer's, as <see cref="PickHit"/> gives
    /// it: it stays on the surface however it moves or deforms (see <see cref="Frame.Locate"/>).
    /// </summary>
    public readonly struct SurfacePoint : IEquatable<SurfacePoint>
    {
        public SurfacePoint(RecordedObject<Renderer> renderer, MeshSample sample)
        {
            Renderer = renderer;
            Sample = sample;
        }

        public RecordedObject<Renderer> Renderer { get; }

        /// <summary>Where on the renderer's mesh.</summary>
        public MeshSample Sample { get; }

        public bool Equals(SurfacePoint other) => Renderer == other.Renderer && Sample == other.Sample;
        public override bool Equals(object obj) => obj is SurfacePoint other && Equals(other);
        public override int GetHashCode() => Renderer.GetHashCode() * 397 ^ Sample.GetHashCode();
        public static bool operator ==(SurfacePoint left, SurfacePoint right) => left.Equals(right);
        public static bool operator !=(SurfacePoint left, SurfacePoint right) => !left.Equals(right);
    }
}
