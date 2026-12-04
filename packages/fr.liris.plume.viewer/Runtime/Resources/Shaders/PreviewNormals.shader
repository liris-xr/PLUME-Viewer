// The shading normals of a preview camera, normal maps included, read from the normals texture its render pipeline
// makes and decoded to world space, with 1 in alpha where there is a surface (passes 0 to 3, one per pipeline's
// format), and their colors (pass 4). Each draw is one full screen triangle into a target the size of the source,
// which it reads texel for texel, as PreviewDepth.
Shader "Hidden/PLUME/PreviewNormals"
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
        float4x4 _PlumeCameraToWorld;

        float4 vert(uint id : SV_VertexID) : SV_POSITION
        {
            const float2 uv = float2((id << 1) & 2, id & 2);
            return float4(uv * 2 - 1, 0, 1);
        }

        // Whether a [0; 1] window space depth is that of a surface, not the cleared far plane.
        bool is_surface(float d)
        {
            return _PlumeDepthParams.w > 0 ? d > 0 : d < 1;
        }

        // The octahedral encoding in 2 × 12 bits of three 8-bit channels that URP's accurate G-buffer normals and
        // HDRP's normal buffer use (Unpack888ToFloat2 and UnpackNormalOctQuadEncode of the core render pipeline).
        float3 decode_octahedral(float3 packed)
        {
            const uint3 i = (uint3)(packed * 255.5);
            const uint2 cb = i.xy | uint2((i.z & 15) << 8, (i.z >> 4) << 8);
            const float2 f = cb / 4095.0 * 2 - 1;
            float3 n = float3(f, 1 - abs(f.x) - abs(f.y));
            const float t = max(-n.z, 0);
            n.xy += n.xy >= 0 ? -t : t;
            return normalize(n);
        }
        ENDHLSL

        // 0: built-in, from the view space normals and depth of _CameraDepthNormalsTexture.
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            Texture2D<float4> _CameraDepthNormalsTexture;

            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                const float4 encoded = _CameraDepthNormalsTexture.Load(int3(pos.xy, 0));
                // DecodeViewNormalStereo and DecodeFloatRG of UnityCG.
                const float scale = 1.7777;
                const float3 nn = encoded.xyz * float3(2 * scale, 2 * scale, 0) + float3(-scale, -scale, 1);
                const float g = 2 / dot(nn, nn);
                const float3 view_normal = float3(g * nn.xy, g - 1);
                const float depth = dot(encoded.zw, float2(1, 1 / 255.0));
                const float3 normal = normalize(mul((float3x3)_PlumeCameraToWorld, view_normal));
                return float4(normal, depth < 0.9999 ? 1 : 0);
            }
            ENDHLSL
        }

        // 1: URP, world space, octahedral with accurate G-buffer normals.
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _GBUFFER_NORMALS_OCT

            Texture2D<float4> _CameraNormalsTexture;
            Texture2D<float4> _CameraDepthTexture;

            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                const float4 encoded = _CameraNormalsTexture.Load(int3(pos.xy, 0));
                #if defined(_GBUFFER_NORMALS_OCT)
                const float3 normal = decode_octahedral(encoded.xyz);
                #else
                const float3 normal = normalize(encoded.xyz);
                #endif
                return float4(normal, is_surface(_CameraDepthTexture.Load(int3(pos.xy, 0)).r) ? 1 : 0);
            }
            ENDHLSL
        }

        // 2: HDRP, world space, octahedral.
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            Texture2D<float4> _PlumeNormalBuffer;
            Texture2D<float4> _CameraDepthTexture;

            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                return float4(decode_octahedral(_PlumeNormalBuffer.Load(int3(pos.xy, 0)).xyz),
                    is_surface(_CameraDepthTexture.Load(int3(pos.xy, 0)).r) ? 1 : 0);
            }
            ENDHLSL
        }

        // 3: HDRP, its buffers texture arrays when XR is supported.
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            Texture2DArray<float4> _PlumeNormalBuffer;
            Texture2DArray<float4> _CameraDepthTexture;

            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                return float4(decode_octahedral(_PlumeNormalBuffer.Load(int4(pos.xy, 0, 0)).xyz),
                    is_surface(_CameraDepthTexture.Load(int4(pos.xy, 0, 0)).r) ? 1 : 0);
            }
            ENDHLSL
        }

        // 4: the normals as RGB, n * 0.5 + 0.5, in world or view space (OpenGL's, +Z towards the camera); straight
        // alpha; the no surface style where there is none.
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            Texture2D<float4> _PlumeNormals;
            // World to view rotation, identity for world space.
            float4x4 _PlumeNormalsRotation;
            float _PlumeOpacity;

            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                const float4 normal = _PlumeNormals.Load(int3(pos.xy, 0));
                float3 color = saturate(mul((float3x3)_PlumeNormalsRotation, normal.xyz) * 0.5 + 0.5);
                // Shown as is: the preview reads the target as linear.
                #ifndef UNITY_COLORSPACE_GAMMA
                color = pow(color, 2.2);
                #endif
                return normal.a > 0 ? float4(color, _PlumeOpacity) : no_surface(pos.xy, _PlumeOpacity);
            }
            ENDHLSL
        }
    }
}
