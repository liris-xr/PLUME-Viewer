// Composes what a viewport shows into one image, as the UI draws it: a layer over the render at its opacity (pass 0),
// and the eye gaze's circle (pass 1), its border inside the circle as a UI border is.
Shader "Hidden/PLUME/ViewportComposite"
{
    Properties
    {
        _MainTex ("Layer", 2D) = "black" {}
    }

    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always
        Blend SrcAlpha OneMinusSrcAlpha

        CGINCLUDE
        #include "UnityCG.cginc"
        ENDCG

        // 0: the layer at _PlumeOpacity.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag

            sampler2D _MainTex;
            float _PlumeOpacity;

            float4 frag(v2f_img i) : SV_Target
            {
                const float4 color = tex2D(_MainTex, i.uv);
                return float4(color.rgb, color.a * _PlumeOpacity);
            }
            ENDCG
        }

        // 1: a white circle, (center x, center y, radius, border width) in pixels of the target, from its bottom left.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag

            float4 _PlumeCircle;
            float4 _PlumeTargetSize;

            float4 frag(v2f_img i) : SV_Target
            {
                const float distance = length(i.uv * _PlumeTargetSize.xy - _PlumeCircle.xy);
                // Antialiased over a pixel, as the UI's border.
                const float inside = saturate(_PlumeCircle.z - distance + 0.5);
                const float hole = saturate(_PlumeCircle.z - _PlumeCircle.w - distance + 0.5);
                return float4(1, 1, 1, inside - hole);
            }
            ENDCG
        }
    }
}
