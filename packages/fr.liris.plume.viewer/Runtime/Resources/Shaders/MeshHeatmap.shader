// A heatmap as a viewport's redraw draws it (HeatmapViewInstance), with explicit matrices: an object with values baked
// for display (pass 0), in a Mesh Color Texture (_MESH_COLORS, see MeshColors.cginc) or at its mesh's vertices
// (_VERTICES), or with one value for the whole object, that of the draw; and the no surface style where nothing was
// drawn (pass 1).
Shader "Hidden/PLUME/MeshHeatmap"
{
    SubShader
    {
        // 0: the values baked, at the vertices, or none.
        Pass
        {
            // The drawn material's, set by ObjectIdRenderer.Record: faces the render culls are not seen.
            Cull [_PlumeCull]
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_local __ _VERTICES _MESH_COLORS

            #include "../../Shaders/MeshHeatmap.cginc"

            #if defined(_MESH_COLORS)
            #include "../../Shaders/MeshData.cginc"
            #include "../../Shaders/MeshColors.cginc"

            // SV_PrimitiveID restarts at 0 for every submesh drawn: the index of the drawn submesh's first triangle.
            uint triangle_offset;
            StructuredBuffer<mesh_color_triangle> mesh_color_triangles;
            StructuredBuffer<mesh_color_patch> mesh_color_patches;
            Texture2D<float> mesh_color_texture;
            SamplerState mesh_color_linear_clamp_sampler;
            // (1 / width, 1 / height, width, height)
            float4 mesh_color_texture_size;
            // The finest texels' typical spacing in the rest pose: the levels of every triangle are chosen from it, so
            // that triangles sharing a side read the same level there.
            float mesh_color_texel_size;
            // The largest magnitude of the values, as float bits, which the texture holds divided by.
            StructuredBuffer<uint> mesh_color_scale;

            float mesh_color_sample(const uint patch_index, const float2 w)
            {
                const mesh_color_patch patch = mesh_color_patches[patch_index];
                const float2 texel = mesh_color_texel(patch, w * mesh_color_resolution(patch));
                return mesh_color_texture.SampleLevel(mesh_color_linear_clamp_sampler,
                    (texel + 0.5) * mesh_color_texture_size.xy, 0);
            }

            // The value at a point of the drawn triangle, in its rest pose: its weights there whatever the pose drawn,
            // as the interpolation of the rest pose is linear; between the two levels whose texels are nearest a pixel
            // apart, as trilinear filtering would. Measured in the rest pose rather than in lattice steps, which are
            // closer across a thin triangle than along it, against the mesh's texel spacing rather than the triangle's.
            float mesh_color_value(const float3 rest, const uint primitive)
            {
                const mesh_color_triangle t = mesh_color_triangles[triangle_offset + primitive];
                const float2 w = float2(dot(t.d0, rest - t.origin), dot(t.d1, rest - t.origin));
                // Pixels of a 2x2 quad are of the same triangle: the derivatives are its own.
                const float pixel = max(length(ddx(rest)), length(ddy(rest)));
                const float lod = clamp(log2(pixel / mesh_color_texel_size), 0, t.levels - 1);
                const uint level = (uint)lod;
                const float2 inside = mesh_color_clamp(w);
                const float value = mesh_color_sample(t.first_patch + level, inside);
                const float blend = lod - level;
                const float normalised = blend > 0
                    ? lerp(value, mesh_color_sample(t.first_patch + level + 1, inside), blend)
                    : value;
                return normalised * asfloat(mesh_color_scale[0]);
            }
            #elif defined(_VERTICES)
            // Float values stored as uint bits; read with asfloat()
            StructuredBuffer<uint> vertex_value_buffer;
            #else
            // Set for each draw by ObjectIdRenderer.Record: x is the object's value.
            float4 _PlumeObjectId;
            #endif

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float3 pos_world : TEXCOORD0;
                float3 normal_world : TEXCOORD1;
                float value : TEXCOORD2;
                #if defined(_MESH_COLORS)
                float3 rest_pos : TEXCOORD3;
                #endif
            };

            v2f vert(appdata v)
            {
                const heatmap_vertex t = transform(v);
                v2f o;
                o.vertex = t.clip;
                o.pos_world = t.pos_world;
                o.normal_world = t.normal_world;
                #if defined(_MESH_COLORS)
                o.value = 0;
                o.rest_pos = load_vertex_position(v.vertex_id);
                #elif defined(_VERTICES)
                o.value = asfloat(vertex_value_buffer[v.vertex_id]);
                #else
                o.value = _PlumeObjectId.x;
                #endif
                return o;
            }

            #if defined(_MESH_COLORS)
            float4 frag(v2f i, uint primitive : SV_PrimitiveID) : SV_Target
            {
                return shade(value_to_color(mesh_color_value(i.rest_pos, primitive)), i.normal_world, i.pos_world);
            }
            #else
            float4 frag(v2f i) : SV_Target
            {
                return shade(value_to_color(i.value), i.normal_world, i.pos_world);
            }
            #endif
            ENDCG
        }

        // 1: where no surface is drawn, the depth buffer still cleared: a full screen triangle at the far plane.
        Pass
        {
            Cull Off
            ZTest LEqual
            ZWrite Off

            CGPROGRAM
            #pragma vertex vert_far
            #pragma fragment frag

            #include "UnityCG.cginc"
            #include "NoSurface.hlsl"

            float4 _PlumeHeatmapMapping;
            float _PlumeHeatmapOpacity;

            float4 vert_far(uint id : SV_VertexID) : SV_POSITION
            {
                const float2 uv = float2((id << 1) & 2, id & 2);
                #if UNITY_REVERSED_Z
                return float4(uv * 2 - 1, 0, 1);
                #else
                return float4(uv * 2 - 1, 1, 1);
                #endif
            }

            // None either while what is not heat is transparent.
            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                return no_surface(pos.xy, _PlumeHeatmapMapping.w > 0.5 ? 0 : _PlumeHeatmapOpacity);
            }
            ENDCG
        }
    }
}
