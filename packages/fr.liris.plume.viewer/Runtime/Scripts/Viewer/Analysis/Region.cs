using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// Where values are added in space: every sample inside gets them, walls not blocking, e.g. a sphere at a hand
    /// (see <see cref="SpatialValues.Add(Frame, Region, Func{RegionSample, Liris.SymbolicFormulas.SymbolicFloat})"/>).
    /// </summary>
    public sealed class Region
    {
        internal enum Shape
        {
            // As AddValues.cginc numbers them.
            Sphere = 1,
            Box = 2,
            Object = 3
        }

        private Region(Shape kind, Matrix4x4 localToWorld, Guid objectId)
        {
            Kind = kind;
            LocalToWorld = localToWorld;
            ObjectId = objectId;
        }

        internal Shape Kind { get; }

        /// <summary>From the unit sphere, or the box of size 1, centred on 0, to the world; unused for an object.
        /// </summary>
        internal Matrix4x4 LocalToWorld { get; }

        /// <summary>The record identifier of the object of <see cref="Region.Object{T}"/>.</summary>
        internal Guid ObjectId { get; }

        /// <summary>The samples within <paramref name="radius"/> metres of <paramref name="center"/>.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The radius is not above 0.</exception>
        public static Region Sphere(Vector3 center, float radius)
        {
            if (!(radius > 0) || float.IsInfinity(radius))
                throw new ArgumentOutOfRangeException(nameof(radius), radius, "The radius is above 0.");
            return new Region(Shape.Sphere, Matrix4x4.TRS(center, Quaternion.identity, Vector3.one * radius),
                Guid.Empty);
        }

        /// <summary>The samples in a box: centred on <paramref name="center"/>, turned by
        /// <paramref name="rotation"/>, <paramref name="size"/> metres along its own axes.</summary>
        /// <exception cref="ArgumentOutOfRangeException">A side of the box is not above 0.</exception>
        public static Region Box(Vector3 center, Quaternion rotation, Vector3 size)
        {
            if (!(size.x > 0 && size.y > 0 && size.z > 0) || float.IsInfinity(size.magnitude))
                throw new ArgumentOutOfRangeException(nameof(size), size, "Each side of the box is above 0.");
            return new Region(Shape.Box, Matrix4x4.TRS(center, rotation, size), Guid.Empty);
        }

        /// <summary>Every sample of a recorded object and its children: a formula of it reads
        /// <see cref="RegionSample.WorldPosition"/> and the like, the object having no centre or radius.</summary>
        public static Region Object<T>(RecordedObject<T> recordedObject) where T : Object =>
            new(Shape.Object, Matrix4x4.identity, recordedObject.Guid);
    }
}
