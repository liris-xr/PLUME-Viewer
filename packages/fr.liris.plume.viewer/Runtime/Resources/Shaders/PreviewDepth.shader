// The depth of a preview camera, read from the depth texture its render pipeline makes, as linear eye depth (pass 0
// from a 2D texture, pass 1 from a texture array, as HDRP's when XR is supported), and its colors (pass 2). Each draw
// is one full screen triangle into a target the size of the source, which it reads texel for texel: no UV, so no flip
// or scale between pipelines.
Shader "Hidden/PLUME/PreviewDepth"
{
    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        HLSLINCLUDE
        // x near, y far, z 1 if orthographic, w 1 if the depth buffer is reversed.
        float4 _PlumeDepthParams;

        float4 vert(uint id : SV_VertexID) : SV_POSITION
        {
            const float2 uv = float2((id << 1) & 2, id & 2);
            return float4(uv * 2 - 1, 0, 1);
        }

        // From the [0; 1] window space depth, the same formula whatever the API's clip space depth range.
        float linear_eye_depth(float d)
        {
            const float n = _PlumeDepthParams.x;
            const float f = _PlumeDepthParams.y;
            d = _PlumeDepthParams.w > 0 ? 1 - d : d;
            return _PlumeDepthParams.z > 0 ? lerp(n, f, d) : n * f / (f - d * (f - n));
        }
        ENDHLSL

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            Texture2D<float4> _CameraDepthTexture;

            float frag(float4 pos : SV_POSITION) : SV_Target
            {
                return linear_eye_depth(_CameraDepthTexture.Load(int3(pos.xy, 0)).r);
            }
            ENDHLSL
        }

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            // Mip 0 of HDRP's depth pyramid is at its origin.
            Texture2DArray<float4> _CameraDepthTexture;

            float frag(float4 pos : SV_POSITION) : SV_Target
            {
                return linear_eye_depth(_CameraDepthTexture.Load(int4(pos.xy, 0, 0)).r);
            }
            ENDHLSL
        }

        // Straight alpha, which the preview composites over the render.
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            Texture2D<float> _PlumeLinearDepth;
            Texture2D<float4> _PlumeColormap;
            SamplerState sampler_linear_clamp;
            // x the depth of the first color, y of the last, z the camera's far plane, w the opacity.
            float4 _PlumeColorParams;

            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                const float depth = _PlumeLinearDepth.Load(int3(pos.xy, 0));
                // No surface there, e.g. the sky, is the farthest.
                const float t = depth >= _PlumeColorParams.z * 0.999 ? 1
                    : saturate((depth - _PlumeColorParams.x) / max(_PlumeColorParams.y - _PlumeColorParams.x, 1e-6));
                const float3 color = _PlumeColormap.SampleLevel(sampler_linear_clamp, float2(t, 0.5), 0).rgb;
                return float4(color, _PlumeColorParams.w);
            }
            ENDHLSL
        }
    }
}
