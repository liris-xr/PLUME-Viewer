// The depth of a preview camera, read from the depth texture its render pipeline makes, as linear eye depth (pass 0
// from a 2D texture, pass 1 from a texture array, as HDRP's when XR is supported), its colors (pass 2) and the world
// positions it places the surfaces at, in colors (pass 3). Each draw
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
        #include "NoSurface.hlsl"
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
            // x the nearest depth of the range, y the farthest, z the camera's far plane, w the opacity.
            float4 _PlumeColorParams;
            // 1 to map the inverse of the depth, the nearest to the last color; 0 the depth, the nearest to the first.
            float _PlumeInverseDepth;

            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                const float depth = _PlumeLinearDepth.Load(int3(pos.xy, 0));
                const float near = max(_PlumeColorParams.x, 1e-4);
                const float far = max(_PlumeColorParams.y, near + 1e-4);
                // No surface there, e.g. the sky, is the farthest.
                const bool sky = depth >= _PlumeColorParams.z * 0.999;
                const float t = _PlumeInverseDepth > 0
                    ? (sky ? 0 : saturate((1 / depth - 1 / far) / (1 / near - 1 / far)))
                    : (sky ? 1 : saturate((depth - near) / (far - near)));
                const float3 color = _PlumeColormap.SampleLevel(sampler_linear_clamp, float2(t, 0.5), 0).rgb;
                return float4(color, _PlumeColorParams.w);
            }
            ENDHLSL
        }

        // 3: the world position of the surfaces, frac(p / cell size + 0.5) as RGB, from the linear depth and the camera's
        // matrices: absolute, whatever the pipeline makes its own camera relative. Straight alpha; the no surface style on the sky.
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            Texture2D<float> _PlumeLinearDepth;
            // Clip to view space, OpenGL convention, and view to world space, of the camera.
            float4x4 _PlumeInverseProjection;
            float4x4 _PlumeCameraToWorld;
            // x the cell size, y the camera's far plane, z the opacity, w 1 if the camera is orthographic.
            float4 _PlumeCellParams;

            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                const float depth = _PlumeLinearDepth.Load(int3(pos.xy, 0));
                uint width, height;
                _PlumeLinearDepth.GetDimensions(width, height);
                // The buffer's first row is the bottom of the image, as Unity renders into textures in every API.
                const float2 ndc = pos.xy / float2(width, height) * 2 - 1;
                const float4 far_point = mul(_PlumeInverseProjection, float4(ndc, 1, 1));
                const float3 ray = far_point.xyz / far_point.w;
                // Perspective: along the ray to the depth; orthographic: the ray's xy at the depth.
                const float3 view = _PlumeCellParams.w > 0
                    ? float3(ray.xy, -depth)
                    : ray * (depth / -ray.z);
                const float3 world = mul(_PlumeCameraToWorld, float4(view, 1)).xyz;
                // Cells centred on round coordinates: a floor at y = 0 sits mid-cell, not on a boundary where the
                // depth's jitter flips it between both ends of the color range.
                float3 color = frac(world / _PlumeCellParams.x + 0.5);
                #ifndef UNITY_COLORSPACE_GAMMA
                color = pow(color, 2.2);
                #endif
                return depth >= _PlumeCellParams.y * 0.999 ? no_surface(pos.xy, _PlumeCellParams.z)
                    : float4(color, _PlumeCellParams.z);
            }
            ENDHLSL
        }
    }
}
