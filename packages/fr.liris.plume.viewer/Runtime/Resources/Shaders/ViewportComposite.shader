// Composes what a viewport shows into one image, as the UI draws it: a layer over the render at its opacity (pass 0),
// the eye gaze's circle (pass 1), its border inside the circle as a UI border is, and a layer mixed with the render
// as the display shows their colors (pass 2, see LayerComposite), and immediate geometry in its vertex colors, at the
// alpha of _MainTex, e.g. glyphs of a font's texture (pass 3).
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

        // 2: the layer over _PlumeRender at the layer's alpha, mixed in sRGB, the encoding the render is shown in, so
        // that an opacity looks as much as it says; opaque, in place of both.
        Pass
        {
            Blend Off

            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag

            sampler2D _MainTex;
            sampler2D _PlumeRender;

            float3 to_srgb(const float3 c)
            {
                return float3(LinearToGammaSpaceExact(c.r), LinearToGammaSpaceExact(c.g), LinearToGammaSpaceExact(c.b));
            }

            float3 to_linear(const float3 c)
            {
                return float3(GammaToLinearSpaceExact(c.r), GammaToLinearSpaceExact(c.g), GammaToLinearSpaceExact(c.b));
            }

            float4 frag(v2f_img i) : SV_Target
            {
                const float4 layer = tex2D(_MainTex, i.uv);
                // Clamped as the display shows it.
                const float3 render = saturate(tex2D(_PlumeRender, i.uv).rgb);
                return float4(to_linear(lerp(to_srgb(render), to_srgb(saturate(layer.rgb)), layer.a)), 1);
            }
            ENDCG
        }

        // 3: GL geometry in its vertex colors, at the alpha of _MainTex.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            sampler2D _MainTex;

            struct appdata
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            v2f vert(const appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.color = v.color;
                o.uv = v.uv;
                return o;
            }

            float4 frag(const v2f i) : SV_Target
            {
                return float4(i.color.rgb, i.color.a * tex2D(_MainTex, i.uv).a);
            }
            ENDCG
        }
    }
}
