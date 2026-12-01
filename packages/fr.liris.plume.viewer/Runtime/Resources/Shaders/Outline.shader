// Outlines and/or fills the white silhouettes of a mask: a pixel outside them is colored by how close it is to one,
// giving a smooth line of a constant width; a pixel inside by the fill opacity.
Shader "Hidden/PLUME/Outline"
{
    Properties
    {
        _MainTex ("Mask", 2D) = "black" {}
    }

    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            float4 _OutlineColor;
            // In pixels of the mask.
            float _OutlineWidth;
            float _FillAlpha;

            static const int Directions = 16;
            static const int Steps = 4;

            float4 frag(v2f_img i) : SV_Target
            {
                float inside = tex2D(_MainTex, i.uv).r;
                float near = 0;

                for (int d = 0; d < Directions; d++)
                {
                    float angle = d * 6.2831853 / Directions;
                    float2 direction = float2(cos(angle), sin(angle)) * _MainTex_TexelSize.xy;

                    for (int s = 1; s <= Steps; s++)
                    {
                        float distance = _OutlineWidth * s / Steps;
                        // Fades over the last step, for a soft outer edge.
                        float weight = saturate((_OutlineWidth + 1 - distance) / (_OutlineWidth / Steps + 1));
                        near = max(near, tex2D(_MainTex, i.uv + direction * distance).r * weight);
                    }
                }

                float alpha = max(saturate(near - inside), inside * _FillAlpha);
                return float4(_OutlineColor.rgb, _OutlineColor.a * alpha);
            }
            ENDCG
        }
    }
}
