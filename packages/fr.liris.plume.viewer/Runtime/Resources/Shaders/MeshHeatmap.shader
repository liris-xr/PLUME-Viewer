// A heatmap as a viewport's redraw draws it (HeatmapViewInstance), with explicit matrices: an object with values at its
// mesh's vertices (_VERTICES), or with one value for the whole object, that of the draw (pass 0); and the no surface
// style where nothing was drawn (pass 1). Values at points over the triangles are drawn by
// Hidden/PLUME/MeshHeatmapSamples, which needs a geometry shader.
Shader "Hidden/PLUME/MeshHeatmap"
{
    SubShader
    {
        // 0: the values at the vertices, or none.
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
            #pragma multi_compile_local __ _VERTICES

            #include "../../Shaders/MeshHeatmap.cginc"

            #if defined(_VERTICES)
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
            };

            v2f vert(appdata v)
            {
                const heatmap_vertex t = transform(v);
                v2f o;
                o.vertex = t.clip;
                o.pos_world = t.pos_world;
                o.normal_world = t.normal_world;
                #if defined(_VERTICES)
                o.value = asfloat(vertex_value_buffer[v.vertex_id]);
                #else
                o.value = _PlumeObjectId.x;
                #endif
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                return shade(value_to_color(i.value), i.normal_world, i.pos_world);
            }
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
