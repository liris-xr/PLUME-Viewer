// Where a heatmap's values baked for display are (MeshColorLayout.cs): a Mesh Color Texture (Yuksel, "Mesh Color
// Textures", HPG 2017), shared by the bake (MeshColorBake.compute) and the display (MeshHeatmap.shader).
//
// Each triangle has a patch per level, from the finest: a lattice of resolution r, the point (x, y) at the weights
// (x / r, y / r) of the triangle's first two corners, the third getting the rest, as the triangle grid numbers its
// samples (SurfaceSamples.cginc). Point (x, y) is the texel (x, y) from the patch's origin, at its centre, so bilinear
// filtering interpolates between the points. The texels (x, y) with x + y = r + 1, just past the third side, hold
// c(x, y - 1) + c(x - 1, y) - c(x - 1, y - 1): filtering along that side then gives the line between its points, as
// along the two others. Two triangles of the same resolution share a rectangle r + 4 texels wide and r + 1 high, the
// second turned half a turn (flipped), its texels (r + 3 - x, r - y): their sides past the diagonal are two texels
// apart, so filtering never mixes them. A level halves the resolution until 1, each in a patch of its own: filtering
// inside a patch never reads another's, at any level.
//
// Resolutions are powers of two, so that the triangles sharing a side agree on it: the side holds the same values in
// each, at the lower of their resolutions (its points are points of both lattices), between the same values at the
// shared corners; the points of the finer lattice between them are interpolated. Filtering along a side then gives the
// same line from either triangle, at every level, and the values are stored divided by the largest magnitude of the
// mesh (kept beside the texture), so that 16 bits hold any range.
#ifndef PLUME_MESH_COLORS_CG_INCLUDED
#define PLUME_MESH_COLORS_CG_INCLUDED

// A patch: its origin, x | y << 16, and its resolution, | 1 << 31 when flipped.
struct mesh_color_patch
{
    uint origin;
    uint resolution;
};

// A triangle: the weights of its first two corners at a point p of its plane in the rest pose are
// (dot(d0, p - origin), dot(d1, p - origin)); its patches from the finest are first_patch to first_patch + levels - 1.
struct mesh_color_triangle
{
    float3 origin;
    float3 d0;
    float3 d1;
    uint first_patch;
    uint levels;
};

uint mesh_color_resolution(const mesh_color_patch patch)
{
    return patch.resolution & 0x7FFFFFFFu;
}

// The texel of the lattice point xy, possibly between points.
float2 mesh_color_texel(const mesh_color_patch patch, const float2 xy)
{
    const float r = mesh_color_resolution(patch);
    const float2 origin = float2(patch.origin & 0xFFFFu, patch.origin >> 16);
    return patch.resolution >> 31 ? origin + float2(r + 3 - xy.x, r - xy.y) : origin + xy;
}

// Weights of the first two corners kept inside the triangle, against interpolation past its sides (e.g. MSAA).
float2 mesh_color_clamp(float2 w)
{
    w = saturate(w);
    const float sum = w.x + w.y;
    return sum > 1 ? w / sum : w;
}

#endif
