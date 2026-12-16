// Where the samples of a receiver's mesh are, and what a point of view adds to them: shared by the samplers' kernels
// (TriangleGridSampler.compute, VertexSampler.compute) and the display of the triangle grid (MeshHeatmapSamples.shader).
#ifndef PLUME_SURFACE_SAMPLES_CG_INCLUDED
#define PLUME_SURFACE_SAMPLES_CG_INCLUDED

#include "Math.cginc"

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

// The point of view and the receiver projected on, bound by HeatmapProjection: the depth and instance id of what the
// point of view sees, its lens and pose, the receiver's transform and instance id.
Texture2D segmented_object_depth_texture;
float4x4 view_mtx;
float4x4 projection_mtx;
bool is_projection_orthographic;
float4x4 model_mtx;
int object_instance_id;

// The standard deviations of the falloff from the centre of the point of view's image to its edge.
float n_sigmas;
// What a sample at the centre of the image gets, e.g. the seconds the frame is held.
float amount;

struct parsed_embedding
{
    float depth;
    int object_instance_id;
};

parsed_embedding parse_embedding(const uint2 embedding_uv)
{
    float segmented_object_depth_texture_width, segmented_object_depth_texture_height;
    segmented_object_depth_texture.GetDimensions(segmented_object_depth_texture_width,
                                                 segmented_object_depth_texture_height);

    parsed_embedding parsed_embedding;

    if (embedding_uv.x >= (uint)segmented_object_depth_texture_width
        || embedding_uv.y >= (uint)segmented_object_depth_texture_height)
    {
        parsed_embedding.depth = 0;
        parsed_embedding.object_instance_id = 0;
    }
    else
    {
        const float4 embedding = segmented_object_depth_texture[embedding_uv];
        parsed_embedding.depth = embedding.r; // in range [0; far]
        parsed_embedding.object_instance_id = asint(embedding.g);
    }

    return parsed_embedding;
}

/*
 * Compares the sample depth with the depth contained in the embedding (depth rendered by the camera)
 */
bool compare_sample_depth(const float sample_depth, const parsed_embedding embedding)
{
    const bool matching_instance_id = embedding.object_instance_id == object_instance_id;
    // Orthographic depth is normalized [0,1]; perspective depth is linear eye-space metres, so it
    // needs a metric tolerance relative to the distance (a few mm, floored to handle near surfaces).
    const float tol = is_projection_orthographic ? epsilon : max(0.001f, 0.004f * sample_depth);
    const bool matching_depth = abs(embedding.depth - sample_depth) <= tol;
    return matching_instance_id && matching_depth;
}

// The standard normal density at d * n_sigmas over its value at the centre, d going from 0 at the centre of the image
// to 1 at its edge: 1 at the centre, and none where the density is at most 0.0009, so that very small values don't add
// up.
float gaussian_falloff(const float d)
{
    const float u = d * n_sigmas;
    const float falloff = exp(-0.5f * u * u);
    return falloff / sqrt_2_pi <= 0.0009f ? 0 : falloff;
}

// Whether the point of the receiver at local_pos, in its mesh's space, is seen from the point of view, and then what it
// gets: the amount times the falloff at its distance from the centre of the image.
bool project_sample(const float3 local_pos, out float added)
{
    added = 0;

    const float4 world_pos = mul(model_mtx, float4(local_pos, 1.0f));
    const float4 camera_pos = mul(view_mtx, world_pos);
    const float4 clip_pos = mul(projection_mtx, camera_pos);

    const float3 ndc_pos = clip_pos.xyz / clip_pos.w;
    const float2 sample_uv_pos = (ndc_pos.xy + 1) / 2.0;

    const bool clipped = ndc_pos.x < -1 || ndc_pos.x > 1
                      || ndc_pos.y < -1 || ndc_pos.y > 1
                      || ndc_pos.z < -1 || ndc_pos.z > 1;

    if (clipped)
        return false;

    float sample_depth;

    if (is_projection_orthographic)
    {
        sample_depth = (clip_pos.z + 1) / 2.0;
    }
    else
    {
        // Linear eye-space depth (metres), matching SegmentedObjectDepth.shader's perspective output.
        sample_depth = -camera_pos.z;
    }

    float segmented_object_depth_texture_width, segmented_object_depth_texture_height;
    segmented_object_depth_texture.GetDimensions(segmented_object_depth_texture_width,
                                                 segmented_object_depth_texture_height);
    const uint2 embedding_uv = sample_uv_pos * uint2(segmented_object_depth_texture_width,
                                                     segmented_object_depth_texture_height);

    const float x = (sample_uv_pos.x - 0.5) * 2;
    const float y = (sample_uv_pos.y - 0.5) * 2;
    // Distance from the center of the projection. We want the boundary values to correspond to n_sigmas (e.g. 99.99% in the case of 4sigma)
    added = gaussian_falloff(saturate(sqrt(x * x + y * y))) * amount;

    // Due to the discrete nature of the camera depth texture, objects edges might have some artefacts.
    // We take a look around the central embedding to find a pixel with the same object instance id.
    return compare_sample_depth(sample_depth, parse_embedding(embedding_uv))
        || compare_sample_depth(sample_depth, parse_embedding(embedding_uv + uint2(1, 0)))
        || compare_sample_depth(sample_depth, parse_embedding(embedding_uv + uint2(0, 1)))
        || compare_sample_depth(sample_depth, parse_embedding(embedding_uv + uint2(-1, 0)))
        || compare_sample_depth(sample_depth, parse_embedding(embedding_uv + uint2(0, -1)));
}

#endif
