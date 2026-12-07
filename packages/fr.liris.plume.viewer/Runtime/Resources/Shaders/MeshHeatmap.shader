// A receiver of a mesh heatmap, its values from blue to red, in place of its materials. A plain unlit pass, with no
// LightMode, that every render pipeline draws, lit from the camera whatever lights the record has. _VERTICES draws
// values at the mesh's vertices, none a receiver that got no values, in blue. Values at points over the triangles
// are drawn by Hidden/PLUME/MeshHeatmapSamples, which needs a geometry shader.
Shader "Hidden/PLUME/MeshHeatmap"
{
    Properties
    {
        // Declared for the material to keep the color map it is given: an undeclared texture can be dropped,
        // leaving the default grey.
        _PlumeHeatmapColormap("Color map", 2D) = "white" {}
    }
    SubShader
    {
        Tags
        {
            "RenderType"="Opaque"
        }

        Pass
        {
            Cull Back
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
            #endif

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float3 pos_view : TEXCOORD0;
                float3 normal_view : TEXCOORD1;
                float value : TEXCOORD2;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.pos_view = UnityObjectToViewPos(v.vertex);
                o.normal_view = mul((float3x3)UNITY_MATRIX_V, UnityObjectToWorldNormal(v.normal));
                #if defined(_VERTICES)
                o.value = asfloat(vertex_value_buffer[v.vertex_id]);
                #else
                o.value = 0;
                #endif
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                #if defined(_VERTICES)
                // The vertex projection tracks no minimum.
                const float3 color = value_to_color(i.value, 0, asfloat(samples_max_value[0]));
                #else
                const float3 color = value_to_color(0, 0, 1);
                #endif
                return shade(color, i.normal_view, i.pos_view);
            }
            ENDCG
        }

        UsePass "Hidden/PLUME/HeatmapDepth/SHADOWCASTER"
        UsePass "Hidden/PLUME/HeatmapDepth/DEPTHONLY"
        UsePass "Hidden/PLUME/HeatmapDepth/DEPTHFORWARDONLY"
    }
}
