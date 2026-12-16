// What a projection or a region adds to a sample of a receiver: whether it reaches the sample, then the amount formula
// of the sample's inputs. Shared by the samplers' kernels (TriangleGridSampler.compute, VertexSampler.compute), after
// MeshData.cginc; bound by HeatmapProjection.
#ifndef PLUME_ADD_VALUES_CG_INCLUDED
#define PLUME_ADD_VALUES_CG_INCLUDED

#include "Math.cginc"
#include "Packages/fr.liris.symbolic-formulas/ShaderLibrary/SymbolicFormula.hlsl"

// Where the values are added, as HeatmapProjection binds it.
#define SHAPE_PROJECTION 0
#define SHAPE_SPHERE 1
#define SHAPE_BOX 2
#define SHAPE_OBJECT 3

// The inputs' slots, as ProjectionSample and RegionSample declare them (SpatialValuesSamples.cs).
#define INPUT_WORLD_POSITION 0
#define INPUT_WORLD_NORMAL 3
#define INPUT_LOCAL_POSITION 6
#define INPUT_LOCAL_NORMAL 9
#define INPUT_PROJECTED_POSITION 12
#define INPUT_DEPTH 14

uint shape;

// The projection: the depth and instance id of what it sees, its lens and pose. The region: the matrix from the world
// to the unit sphere or the box centred on 0 of size 1.
Texture2D segmented_object_depth_texture;
float4x4 view_mtx;
float4x4 projection_mtx;
bool is_projection_orthographic;
float4x4 region_mtx;

// The receiver: the matrix placing its vertices, its renderer's own space (where LocalPosition is) and instance id.
float4x4 model_mtx;
float4x4 model_inverse_mtx;
float4x4 renderer_to_world_mtx;
float4x4 world_to_renderer_mtx;
int object_instance_id;

// The receiver's normals beside its positions in vertex_buffer, or -1 for none.
int vertex_buffer_normal_offset;

SYMBOLIC_FORMULA(amount);

float3 load_vertex_normal(const uint vertex_idx)
{
    if (vertex_buffer_normal_offset < 0)
        return 0;

    const uint address = vertex_idx * vertex_buffer_stride + vertex_buffer_normal_offset;
    return asfloat(uint3(vertex_buffer.Load(address), vertex_buffer.Load(address + 4),
                         vertex_buffer.Load(address + 8)));
}

float3 safe_normalize(const float3 v)
{
    const float length_squared = dot(v, v);
    return length_squared > 0 ? v * rsqrt(length_squared) : 0;
}

struct parsed_embedding
{
    float depth;
    int object_instance_id;
};

parsed_embedding parse_embedding(const uint2 embedding_uv)
{
    float width, height;
    segmented_object_depth_texture.GetDimensions(width, height);

    parsed_embedding parsed;
    if (embedding_uv.x >= (uint)width || embedding_uv.y >= (uint)height)
    {
        parsed.depth = 0;
        parsed.object_instance_id = 0;
    }
    else
    {
        const float4 embedding = segmented_object_depth_texture[embedding_uv];
        parsed.depth = embedding.r; // in range [0; far]
        parsed.object_instance_id = asint(embedding.g);
    }

    return parsed;
}

// Whether the depth rendered by the projection is the sample's, on the receiver.
bool compare_sample_depth(const float sample_depth, const parsed_embedding embedding)
{
    const bool matching_instance_id = embedding.object_instance_id == object_instance_id;
    // Orthographic depth is normalized [0,1]; perspective depth is linear eye-space metres, so it
    // needs a metric tolerance relative to the distance (a few mm, floored to handle near surfaces).
    const float tol = is_projection_orthographic ? epsilon : max(0.001f, 0.004f * sample_depth);
    const bool matching_depth = abs(embedding.depth - sample_depth) <= tol;
    return matching_instance_id && matching_depth;
}

// Whether the projection sees the point at world_pos, first in its image; then its projected position and depth.
bool project(const float3 world_pos, out float2 projected_position, out float depth)
{
    const float4 camera_pos = mul(view_mtx, float4(world_pos, 1));
    const float4 clip_pos = mul(projection_mtx, camera_pos);
    const float3 ndc_pos = clip_pos.xyz / clip_pos.w;
    projected_position = ndc_pos.xy;
    depth = -camera_pos.z;

    if (any(abs(ndc_pos) > 1))
        return false;

    // As SegmentedObjectDepth.shader renders it: normalized orthographic depth, or linear eye-space metres.
    const float sample_depth = is_projection_orthographic ? (clip_pos.z + 1) / 2.0 : depth;

    float width, height;
    segmented_object_depth_texture.GetDimensions(width, height);
    const uint2 embedding_uv = (ndc_pos.xy + 1) / 2.0 * float2(width, height);

    // Due to the discrete nature of the depth texture, objects edges might have some artefacts.
    // We take a look around the central embedding to find a pixel with the same object instance id.
    return compare_sample_depth(sample_depth, parse_embedding(embedding_uv))
        || compare_sample_depth(sample_depth, parse_embedding(embedding_uv + uint2(1, 0)))
        || compare_sample_depth(sample_depth, parse_embedding(embedding_uv + uint2(0, 1)))
        || compare_sample_depth(sample_depth, parse_embedding(embedding_uv + uint2(-1, 0)))
        || compare_sample_depth(sample_depth, parse_embedding(embedding_uv + uint2(0, -1)));
}

// Whether the projection or region bound reaches the receiver's sample at local_pos, with the normal local_normal,
// both in the space of its vertices; then what it adds there, the amount formula of the sample's inputs, computing
// only those the formula reads.
bool add_sample(const float3 local_pos, const float3 local_normal, out float added)
{
    added = 0;
    const float3 world_pos = mul(model_mtx, float4(local_pos, 1)).xyz;

    float2 projected_position = 0;
    float depth = 0;
    if (shape == SHAPE_PROJECTION)
    {
        if (!project(world_pos, projected_position, depth))
            return false;
    }
    else if (shape == SHAPE_SPHERE)
    {
        if (length(mul(region_mtx, float4(world_pos, 1)).xyz) > 1)
            return false;
    }
    else if (shape == SHAPE_BOX)
    {
        if (any(abs(mul(region_mtx, float4(world_pos, 1)).xyz) > 0.5))
            return false;
    }

    // Zeroed in a loop: Unity's shader upgrader takes an array cast in a .cginc for old syntax and excludes D3D11.
    float inputs[SYMBOLIC_FORMULA_MAX_INPUTS];
    [unroll] for (uint slot = 0; slot < SYMBOLIC_FORMULA_MAX_INPUTS; slot++)
        inputs[slot] = 0;
    // The same for every thread of a dispatch: no divergence.
    const uint mask = amount_inputMask;
    if (mask & 0x7)
    {
        inputs[INPUT_WORLD_POSITION] = world_pos.x;
        inputs[INPUT_WORLD_POSITION + 1] = world_pos.y;
        inputs[INPUT_WORLD_POSITION + 2] = world_pos.z;
    }
    if (mask & 0xE38)
    {
        // Normals go to the world by the inverse transpose of the matrix placing the vertices, n * inverse(M).
        const float3 world_normal = safe_normalize(mul(local_normal, (float3x3)model_inverse_mtx));
        inputs[INPUT_WORLD_NORMAL] = world_normal.x;
        inputs[INPUT_WORLD_NORMAL + 1] = world_normal.y;
        inputs[INPUT_WORLD_NORMAL + 2] = world_normal.z;
        const float3 renderer_normal = safe_normalize(mul(world_normal, (float3x3)renderer_to_world_mtx));
        inputs[INPUT_LOCAL_NORMAL] = renderer_normal.x;
        inputs[INPUT_LOCAL_NORMAL + 1] = renderer_normal.y;
        inputs[INPUT_LOCAL_NORMAL + 2] = renderer_normal.z;
    }
    if (mask & 0x1C0)
    {
        const float3 renderer_pos = mul(world_to_renderer_mtx, float4(world_pos, 1)).xyz;
        inputs[INPUT_LOCAL_POSITION] = renderer_pos.x;
        inputs[INPUT_LOCAL_POSITION + 1] = renderer_pos.y;
        inputs[INPUT_LOCAL_POSITION + 2] = renderer_pos.z;
    }
    inputs[INPUT_PROJECTED_POSITION] = projected_position.x;
    inputs[INPUT_PROJECTED_POSITION + 1] = projected_position.y;
    inputs[INPUT_DEPTH] = depth;

    added = EVALUATE_SYMBOLIC_FORMULA_INPUTS(amount, inputs);
    return true;
}

#endif
