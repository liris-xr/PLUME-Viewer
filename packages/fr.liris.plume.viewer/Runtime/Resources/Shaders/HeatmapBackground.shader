// What a heatmap camera sees behind every object, e.g. the sky, which has no material to swap: the no surface style of
// the Buffers views, drawn by a quad just inside the far plane before and under everything else.
Shader "Hidden/PLUME/HeatmapBackground"
{
    SubShader
    {
        Tags
        {
            "Queue"="Background"
            "RenderType"="Background"
            "IgnoreProjector"="True"
        }

        Pass
        {
            Cull Off
            ZWrite Off
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "UnityCG.cginc"
            #include "NoSurface.hlsl"

            float4 vert(float4 vertex : POSITION) : SV_POSITION
            {
                return UnityObjectToClipPos(vertex);
            }

            float4 frag(float4 pixel : SV_POSITION) : SV_Target
            {
                return no_surface(pixel.xy, 1);
            }
            ENDCG
        }
    }
}
