// What the mesh heatmap shaders share, drawn by a viewport's redraw (MeshHeatmapViewInstance) with explicit matrices,
// as ObjectId is, so that they draw the same in every render pipeline: the colors of the values, as HeatmapMapping
// computes them, and the lighting. Every parameter is global, set by the redraw of each viewport before it draws.
#ifndef PLUME_MESH_HEATMAP_CG_INCLUDED
#define PLUME_MESH_HEATMAP_CG_INCLUDED

#include "UnityCG.cginc"

float4x4 _PlumeObjectToWorld;
float4x4 _PlumeViewProjection;
// The camera's position (w = 1), or its backward direction for an orthographic camera (w = 0).
float4 _PlumeEye;
// (min, max, scale: 0 linear, 1 log, 2 square root, 1 when values at or below min are transparent)
float4 _PlumeHeatmapMapping;
float _PlumeHeatmapOpacity;
// The chosen color map, from the lowest value's color, one texel high.
sampler2D _PlumeHeatmapColormap;

struct appdata
{
    float4 vertex : POSITION;
    float3 normal : NORMAL;
    uint vertex_id : SV_VertexID;
};

struct heatmap_vertex
{
    float4 clip;
    float3 pos_world;
    float3 normal_world;
};

heatmap_vertex transform(appdata v)
{
    heatmap_vertex o;
    const float4 world = mul(_PlumeObjectToWorld, float4(v.vertex.xyz, 1));
    o.clip = mul(_PlumeViewProjection, world);
    o.pos_world = world.xyz;
    // The cofactors transform normals as the inverse transpose does, up to a scale and sign that shade() ignores.
    const float3x3 m = (float3x3)_PlumeObjectToWorld;
    const float3 c0 = m._m00_m10_m20, c1 = m._m01_m11_m21, c2 = m._m02_m12_m22;
    o.normal_world = cross(c1, c2) * v.normal.x + cross(c2, c0) * v.normal.y + cross(c0, c1) * v.normal.z;
    return o;
}

// Where the value is on the color map, from 0 to 1, as HeatmapMapping.Position.
float heatmap_position(const float value)
{
    const float x = saturate((value - _PlumeHeatmapMapping.x) / (_PlumeHeatmapMapping.y - _PlumeHeatmapMapping.x));
    if (_PlumeHeatmapMapping.z > 1.5)
        return sqrt(x);
    if (_PlumeHeatmapMapping.z > 0.5)
        return log(1 + 999 * x) / log(1000);
    return x;
}

// The value's color, at the viewport's opacity; none at or below min when they are transparent.
float4 value_to_color(const float value)
{
    // An sRGB texture: sampled in the color space the shader writes.
    const float3 color = tex2Dlod(_PlumeHeatmapColormap, float4(heatmap_position(value), 0.5, 0, 0)).rgb;
    const bool hidden = _PlumeHeatmapMapping.w > 0.5 && value <= _PlumeHeatmapMapping.x;
    return float4(color, hidden ? 0 : _PlumeHeatmapOpacity);
}

// Lit from the camera, for the shapes to read: full where the surface faces it. Meshes without normals are unlit.
float4 shade(const float4 color, const float3 normal_world, const float3 pos_world)
{
    const float3 to_eye = normalize(_PlumeEye.xyz - pos_world * _PlumeEye.w);
    const float light = dot(normal_world, normal_world) > 1e-12 ? abs(dot(normalize(normal_world), to_eye)) : 1;
    return float4(color.rgb * (light * 0.5f + 0.5f), color.a);
}

#endif
