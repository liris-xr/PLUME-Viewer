// The depth of the receivers of a heatmap, for what reads the camera's depth texture, as the depth visualizer: the
// heatmap shaders' own passes, with no LightMode, are in neither the built-in pipeline's depth texture nor URP's and
// HDRP's depth prepasses. Taken by each heatmap shader with UsePass.
Shader "Hidden/PLUME/HeatmapDepth"
{
    SubShader
    {
        ZWrite On
        ColorMask 0

        CGINCLUDE
        #include "UnityCG.cginc"

        float4 vert(float4 vertex : POSITION) : SV_POSITION
        {
            return UnityObjectToClipPos(vertex);
        }

        half4 frag() : SV_Target
        {
            return 0;
        }
        ENDCG

        // The built-in pipeline's depth texture.
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            ENDCG
        }

        // URP's depth prepass.
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            ENDCG
        }

        // HDRP's depth prepass, for forward-only materials.
        Pass
        {
            Name "DepthForwardOnly"
            Tags { "LightMode" = "DepthForwardOnly" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            ENDCG
        }
    }
}
