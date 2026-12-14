Shader "Unlit/SegmentedObjectDepth"
{
    Properties {}
    SubShader
    {
        Tags
        {
            "RenderType"="Opaque"
        }

        Pass
        {
            // Nearest-surface depth must win so the rendered depth texture matches the projection test.
            ZWrite On
            ZTest LEqual
            Cull Back

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "UnityCG.cginc"

            // Drawn by ObjectIdRenderer with explicit matrices, so that it works with any render pipeline.
            float4x4 _PlumeObjectToWorld;
            float4x4 _PlumeViewProjection;
            float4x4 _PlumeView;
            float _PlumeOrthographic;
            // The bits of the GameObject's instance id in x.
            float4 _PlumeObjectId;

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float4 clip_pos : TEXCOORD0;
            };

            v2f vert(const float4 vertex : POSITION)
            {
                v2f o;
                const float4 world = mul(_PlumeObjectToWorld, float4(vertex.xyz, 1));
                o.vertex = mul(_PlumeViewProjection, world);

                const bool orthographic_projection = _PlumeOrthographic;

                if (orthographic_projection)
                {
                    o.clip_pos = o.vertex;

                    #if defined(UNITY_REVERSED_Z)
                    #if UNITY_REVERSED_Z == 1
                    //D3d with reversed Z
                    o.clip_pos.z = 1 - o.clip_pos.z;
                    #else
                    //GL with reversed z
                    // UNTESTED
                    o.clip_pos.z = 1 - o.clip_pos.z;
                    #endif
                    #elif UNITY_UV_STARTS_AT_TOP
                    //D3d without reversed z => nothing to do
                    o.clip_pos.z = o.clip_pos.z;
                    #else
                    //Opengl => nothing to do
                    o.clip_pos.z = (o.clip_pos.z + 1) / 2.0;
                    #endif
                }
                else
                {
                    // Linear eye-space depth in metres (0 at the camera plane, increasing forward).
                    // Platform-independent, so it matches the compute shader without depending on the
                    // reversed-Z clip convention (which differs from the raw projection matrix the
                    // compute shader uses). TEXCOORD interpolation is perspective-correct, which is
                    // exact for eye-space Z since it is linear in world space.
                    o.clip_pos = o.vertex;
                    o.clip_pos.z = -mul(_PlumeView, world).z;
                }
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                // output depth in range [0; 1] with 0 corresponding to near and 1 to far
                float depth = i.clip_pos.z;
                return float4(depth, _PlumeObjectId.x, 0, 1);
            }
            ENDCG
        }
    }
}