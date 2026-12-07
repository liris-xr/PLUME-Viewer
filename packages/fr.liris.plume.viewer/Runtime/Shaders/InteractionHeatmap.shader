// An interacted object, its color from the start color to the end one with its interactions count. A plain pass, with no LightMode, that every render pipeline draws, lit from the camera like
// Hidden/PLUME/MeshHeatmap whatever lights the record has.
Shader "Unlit/InteractionHeatmap"
{
    Properties
    {
        [Toggle] _Shading("Enable shading", Float) = 1
        // Declared so that the copies a terrain draws with keep it.
        _PlumeHeatmapColormap("Color map", 2D) = "white" {}
        _InteractionCount("InteractionCount", Float) = 0
        _MaxInteractionCount("MaxInteractionCount", Float) = 100
    }
    SubShader
    {
        Tags
        {
            "RenderType"="Opaque"
        }

        Pass
        {
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag

            #include "InteractionHeatmap.cginc"

            uniform float _Shading;
            int _InteractionCount;
            int _MaxInteractionCount;

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float3 pos_view : TEXCOORD0;
                float3 normal_view : TEXCOORD1;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.pos_view = UnityObjectToViewPos(v.vertex);
                o.normal_view = mul((float3x3)UNITY_MATRIX_V, UnityObjectToWorldNormal(v.normal));
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                const float4 color = float4(value_to_color(_InteractionCount, 0, max(_MaxInteractionCount, 1)), 1);
                return _Shading ? shade(color.rgb, i.normal_view, i.pos_view) : color;
            }
            ENDCG
        }

        UsePass "Hidden/PLUME/HeatmapDepth/SHADOWCASTER"
        UsePass "Hidden/PLUME/HeatmapDepth/DEPTHONLY"
        UsePass "Hidden/PLUME/HeatmapDepth/DEPTHFORWARDONLY"
    }
}
