// An object of the replay that is not a receiver of the mesh heatmap shown, in the color map's lowest color, as a
// receiver that got no value: lit from the camera like Hidden/PLUME/MeshHeatmap, with one color to read and no buffer
// or color map. One material draws them all.
Shader "Hidden/PLUME/HeatmapLowest"
{
    Properties
    {
        _PlumeHeatmapLowestColor("Lowest color", Color) = (0, 0, 0, 1)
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

            #include "../../Shaders/MeshHeatmap.cginc"

            float4 _PlumeHeatmapLowestColor;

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
                return shade(_PlumeHeatmapLowestColor.rgb, i.normal_view, i.pos_view);
            }
            ENDCG
        }

        UsePass "Hidden/PLUME/HeatmapDepth/SHADOWCASTER"
        UsePass "Hidden/PLUME/HeatmapDepth/DEPTHONLY"
        UsePass "Hidden/PLUME/HeatmapDepth/DEPTHFORWARDONLY"
    }
}
