using Liris.SymbolicFormulas;
using static Liris.SymbolicFormulas.SymbolicMath;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// A sample a projection reaches, as an amount formula reads it (see
    /// <see cref="SpatialValues.Add(Frame, Projection, System.Func{ProjectionSample, SymbolicFloat})"/>): each property is a
    /// number per sample, computed only when the formula reads it. The projection's own values (its origin, its
    /// direction) are captured C# values, not inputs.
    /// </summary>
    public sealed class ProjectionSample : SymbolicInputs
    {
        // The slots, as AddValues.cginc numbers them.

        /// <summary>The sample's world position.</summary>
        public SymbolicFloat3 WorldPosition => new(Input(0), Input(1), Input(2));

        /// <summary>The surface normal there, in world space, unit length.</summary>
        public SymbolicFloat3 WorldNormal => new(Input(3), Input(4), Input(5));

        /// <summary>The sample's position in its object's local space, as <c>transform.InverseTransformPoint</c>
        /// gives it (not <c>transform.localPosition</c>), scale included; a skinned mesh's is its renderer's space.
        /// </summary>
        public SymbolicFloat3 LocalPosition => new(Input(6), Input(7), Input(8));

        /// <summary>The surface normal in its object's local space, unit length.</summary>
        public SymbolicFloat3 LocalNormal => new(Input(9), Input(10), Input(11));

        /// <summary>Its position through the projection, from -1 to 1 on each axis, 0 at the centre: its
        /// <c>Length</c> is the distance from the centre, normalised (an ellipse when the aspect is not 1).</summary>
        public SymbolicFloat2 ProjectedPosition => new(Input(12), Input(13));

        /// <summary>The metres from the projection's origin along its axis (view-space depth).</summary>
        public SymbolicFloat Depth => Input(14);
    }

    /// <summary>
    /// A sample in a region, as an amount formula reads it (see
    /// <see cref="SpatialValues.Add(Frame, Region, System.Func{RegionSample, SymbolicFloat})"/>): each property is a number
    /// per sample, computed only when the formula reads it. The region's own values (a sphere's centre and radius) are
    /// captured C# values, not inputs.
    /// </summary>
    public sealed class RegionSample : SymbolicInputs
    {
        /// <inheritdoc cref="ProjectionSample.WorldPosition"/>
        public SymbolicFloat3 WorldPosition => new(Input(0), Input(1), Input(2));

        /// <inheritdoc cref="ProjectionSample.WorldNormal"/>
        public SymbolicFloat3 WorldNormal => new(Input(3), Input(4), Input(5));

        /// <inheritdoc cref="ProjectionSample.LocalPosition"/>
        public SymbolicFloat3 LocalPosition => new(Input(6), Input(7), Input(8));

        /// <inheritdoc cref="ProjectionSample.LocalNormal"/>
        public SymbolicFloat3 LocalNormal => new(Input(9), Input(10), Input(11));
    }

    /// <summary>How an amount fades with a distance, in a formula.</summary>
    public static class Falloff
    {
        // Below this, the standard normal density at most 0.0009 over its value at the centre, nothing is added, so
        // that very small values don't add up.
        private const float GaussianCutoff = 0.0009f * 2.50662827f;

        /// <summary>
        /// The standard normal density at <paramref name="distance"/> × <paramref name="sigmas"/> standard
        /// deviations, over its value at 0: 1 at distance 0, 0 where the density falls to 0.0009. Distance 1 is
        /// <paramref name="sigmas"/> deviations, e.g. the edge of a projection's image at
        /// <c>Length(sample.ProjectedPosition)</c> = 1.
        /// </summary>
        public static SymbolicFloat Gaussian(SymbolicFloat distance, float sigmas = 4)
        {
            var deviations = distance * sigmas;
            var density = Exp(-0.5f * deviations * deviations);
            return Select(density > GaussianCutoff, density, 0);
        }
    }
}
