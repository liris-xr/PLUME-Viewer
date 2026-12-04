// What the mesh heatmap shaders share: the range of the values, their colors from blue to red, and the lighting.
#ifndef PLUME_MESH_HEATMAP_CG_INCLUDED
#define PLUME_MESH_HEATMAP_CG_INCLUDED

#include "UnityCG.cginc"
#include "Math.cginc"

StructuredBuffer<uint> samples_min_value;
StructuredBuffer<uint> samples_max_value;

struct appdata
{
    float4 vertex : POSITION;
    float3 normal : NORMAL;
    uint vertex_id : SV_VertexID;
};

float3 value_to_color(const float val, const float min_value, const float max_value)
{
    const float mapped_val = saturate(map(val, min_value, max_value, 0, 1));
    // Lerp from blue (h=0.66) to red (h=0)
    const float h = 0.66f - lerp(0, 0.66f, mapped_val);
    float3 color = saturate(float3(abs(h * 6 - 3) - 1, 2 - abs(h * 6 - 2), 2 - abs(h * 6 - 4)));
    #ifndef UNITY_COLORSPACE_GAMMA
    color = GammaToLinearSpace(color);
    #endif
    return color;
}

// Lit from the camera, in view space: the same in every pipeline, also with HDRP's camera relative rendering.
float4 shade(const float3 color, const float3 normal_view, const float3 pos_view)
{
    const float light = abs(dot(normalize(normal_view), normalize(-pos_view)));
    return float4(color * (light * 0.5f + 0.5f), 1);
}

#endif
