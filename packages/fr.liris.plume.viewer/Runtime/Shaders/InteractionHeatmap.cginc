// What the interaction heatmap shaders share, drawn by the render pipeline in place of the replay's materials (see
// InteractionMaterialSwap): their colors in the chosen color map, and the lighting.
// shortcut: step 4 draws the interaction heatmap through the viewport redraw, with MeshHeatmap.cginc, and deletes this.
#ifndef PLUME_INTERACTION_HEATMAP_CG_INCLUDED
#define PLUME_INTERACTION_HEATMAP_CG_INCLUDED

#include "UnityCG.cginc"
#include "Math.cginc"

// The chosen color map, from the lowest value's color, one texel high.
sampler2D _PlumeHeatmapColormap;

struct appdata
{
    float4 vertex : POSITION;
    float3 normal : NORMAL;
};

float3 value_to_color(const float val, const float min_value, const float max_value)
{
    const float mapped_val = saturate(map(val, min_value, max_value, 0, 1));
    // An sRGB texture: sampled in the color space the shader writes.
    return tex2Dlod(_PlumeHeatmapColormap, float4(mapped_val, 0.5, 0, 0)).rgb;
}

// Lit from the camera, in view space: the same in every pipeline, also with HDRP's camera relative rendering.
float4 shade(const float3 color, const float3 normal_view, const float3 pos_view)
{
    const float light = abs(dot(normalize(normal_view), normalize(-pos_view)));
    return float4(color * (light * 0.5f + 0.5f), 1);
}

#endif
