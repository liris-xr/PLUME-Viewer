// Where the samples of a receiver's mesh are: shared by the samplers' kernels (TriangleGridSampler.compute, with
// AddValues.cginc for what is added to them) and the bake of their values for display (MeshColorBake.compute).
#ifndef PLUME_SURFACE_SAMPLES_CG_INCLUDED
#define PLUME_SURFACE_SAMPLES_CG_INCLUDED


// The triangle grid (Mesh Colors, cf. http://www.cemyuksel.com/research/meshcolors/): a triangle of resolution r has
// (r + 1)(r + 2) / 2 samples on a regular lattice, numbered row by row, sample i at the barycentric weights
// (col / r, 1 - row / r, the rest) of the triangle's corners.

uint grid_sample_count(const uint resolution)
{
    return (resolution + 1) * (resolution + 2) / 2u;
}

float3 grid_sample_weights(const uint sample_index, const uint resolution)
{
    const int row = ceil((-3 + sqrt(8.0 * sample_index + 9.0)) / 2.0);
    const int col = sample_index - row * (row + 1) / 2u;

    const float w_i = col / (float)resolution;
    const float w_j = 1 - row / (float)resolution;
    return float3(w_i, w_j, 1 - (w_i + w_j));
}

// The sample at the weights (x / r, y / r, the rest) for whole x and y: the inverse of grid_sample_weights.
uint grid_sample_index(const int2 xy, const uint resolution)
{
    const uint col = xy.x;
    const uint row = resolution - xy.y;
    return col + row * (row + 1) / 2;
}

#endif
