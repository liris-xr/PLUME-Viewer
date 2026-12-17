// What a surface's address is made of, where it is seen: the object (pass 0), the triangle (pass 1), the
// barycentric coordinates in it (pass 2) and the position in the object's mesh (pass 3), in colors, the no surface style where
// none is drawn (pass 4), the triangle's index (pass 5) in the bits of the color, to read back, and the address as
// data for a float target (pass 6), to export. Drawn like ObjectId with explicit matrices so that
// it works with any render pipeline; the triangles are those of the mesh drawn, which a skinned mesh keeps however it
// deforms, and a skinned mesh's positions those of its bind pose, read by vertex index as the drawn ones are skinned.
Shader "Hidden/PLUME/SurfaceIds"
{
    CGINCLUDE
    #pragma target 4.5
    #pragma require geometry
    #include "UnityCG.cginc"
    #include "NoSurface.hlsl"

    float4x4 _PlumeViewProjection;
    // (seed of the object, opacity, 0, 0)
    float4 _PlumeObjectId;
    // Index of the first triangle of the submesh drawn in its mesh: SV_PrimitiveID counts from 0 in each draw.
    float _PlumeFirstTriangle;
    // (vertex stride, position offset, 1 to read the bind pose, 1 for stripes), in bytes.
    float4 _PlumeRestLayout;
    ByteAddressBuffer _PlumeRestPositions;

    // The vertex's position in the mesh: a skinned mesh's in its bind pose, by vertex index.
    float3 mesh_position(float4 vertex, uint id)
    {
        return _PlumeRestLayout.z > 0
            ? asfloat(_PlumeRestPositions.Load3(id * (uint)_PlumeRestLayout.x + (uint)_PlumeRestLayout.y))
            : vertex.xyz;
    }

    struct v2g
    {
        float4 vertex : SV_POSITION;
    };

    struct g2f
    {
        float4 vertex : SV_POSITION;
        float3 barycentric : TEXCOORD0;
        nointerpolation uint triangle_id : TEXCOORD1;
    };

    v2g vert(float4 vertex : POSITION)
    {
        v2g o;
        o.vertex = mul(_PlumeViewProjection, mul(unity_ObjectToWorld, float4(vertex.xyz, 1)));
        return o;
    }

    [maxvertexcount(3)]
    void geom(triangle v2g input[3], uint primitive : SV_PrimitiveID, inout TriangleStream<g2f> stream)
    {
        for (uint k = 0; k < 3; k++)
        {
            g2f o;
            o.vertex = input[k].vertex;
            o.barycentric = float3(k == 0, k == 1, k == 2);
            o.triangle_id = primitive + (uint)_PlumeFirstTriangle;
            stream.Append(o);
        }
    }

    // PCG hash, so that neighboring triangles and objects get unrelated colors.
    uint hash(uint v)
    {
        uint state = v * 747796405u + 2891336453u;
        uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
        return (word >> 22u) ^ word;
    }

    // A saturated color of the hue and shade the hash picks: two objects or triangles rarely look alike, and none like
    // the gray of no surface.
    float3 color_of(uint h)
    {
        const float3 shades[3] = { float3(1, 1, 0), float3(0.75, 1, 0), float3(1, 0.7, 0) };
        const float3 shade = shades[h % 3];
        const float3 hue = saturate(abs(frac((h >> 8) / 16777216.0 + float3(0, 2.0 / 3, 1.0 / 3)) * 6 - 3) - 1);
        return shade.y * lerp(1, hue, shade.x);
    }

    // The color shown as is: the preview reads the target as linear.
    float4 shown(float3 color)
    {
        #ifndef UNITY_COLORSPACE_GAMMA
        color = GammaToLinearSpace(color);
        #endif
        return float4(color, _PlumeObjectId.y);
    }

    // Darker on the triangle's edges, a pixel wide.
    float edge_shade(float3 barycentric)
    {
        const float3 edge = barycentric / max(fwidth(barycentric), 1e-6);
        return lerp(0.5, 1, saturate(min(edge.x, min(edge.y, edge.z))));
    }
    ENDCG

    SubShader
    {
        // The drawn material's, set by ObjectIdRenderer.Draw: faces the render culls are not seen.
        Cull [_PlumeCull]
        ZWrite On
        ZTest LEqual

        // 0: the object.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            float4 frag() : SV_Target
            {
                return shown(color_of(hash((uint)_PlumeObjectId.x)));
            }
            ENDCG
        }

        // 1: the triangle.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma geometry geom
            #pragma fragment frag

            float4 frag(g2f i) : SV_Target
            {
                return shown(color_of(hash(i.triangle_id ^ hash((uint)_PlumeObjectId.x))) *
                    edge_shade(i.barycentric));
            }
            ENDCG
        }

        // 2: the barycentric coordinates, as RGB.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma geometry geom
            #pragma fragment frag

            float4 frag(g2f i) : SV_Target
            {
                return shown(i.barycentric);
            }
            ENDCG
        }

        // 3: the position in the mesh, normalized by its bounds, as RGB; or in stripes of 10 cm.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_local
            #pragma fragment frag

            float3 _PlumeBoundsMin;
            float3 _PlumeBoundsSize;

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float3 local : TEXCOORD0;
            };

            v2f vert_local(float4 vertex : POSITION, uint id : SV_VertexID)
            {
                v2f o;
                o.vertex = mul(_PlumeViewProjection, mul(unity_ObjectToWorld, float4(vertex.xyz, 1)));
                o.local = mesh_position(vertex, id);
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                return shown(_PlumeRestLayout.w > 0
                    // Stripes centred on round coordinates, as the world position's cells.
                    ? frac(i.local / 0.1 + 0.5)
                    : saturate((i.local - _PlumeBoundsMin) / _PlumeBoundsSize));
            }
            ENDCG
        }

        // 4: where no surface is drawn, the depth buffer still cleared: a full screen triangle at the far plane.
        Pass
        {
            Cull Off
            ZTest LEqual
            ZWrite Off

            CGPROGRAM
            #pragma vertex vert_far
            #pragma fragment frag

            float4 vert_far(uint id : SV_VertexID) : SV_POSITION
            {
                const float2 uv = float2((id << 1) & 2, id & 2);
                #if UNITY_REVERSED_Z
                return float4(uv * 2 - 1, 0, 1);
                #else
                return float4(uv * 2 - 1, 1, 1);
                #endif
            }

            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                return no_surface(pos.xy, _PlumeObjectId.y);
            }
            ENDCG
        }

        // 5: the triangle's index + 1, its 24 low bits in RGB; 0 where there is none.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma geometry geom
            #pragma fragment frag

            float4 frag(g2f i) : SV_Target
            {
                const uint id = i.triangle_id + 1;
                return float4(id & 0xFF, (id >> 8) & 0xFF, (id >> 16) & 0xFF, 255) / 255.0;
            }
            ENDCG
        }

        // 6: the address as data, for a float target, with 1 in A where there is a surface: by _PlumeRawMode, the
        // object's id (_PlumeObjectId.x) and the triangle's index (0), the barycentric coordinates (1) or the position
        // in the mesh (2).
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_raw
            #pragma geometry geom_raw
            #pragma fragment frag

            float _PlumeRawMode;

            struct v2g_raw
            {
                float4 vertex : SV_POSITION;
                float3 local : TEXCOORD0;
            };

            struct g2f_raw
            {
                float4 vertex : SV_POSITION;
                float3 local : TEXCOORD0;
                float3 barycentric : TEXCOORD1;
                nointerpolation uint triangle_id : TEXCOORD2;
            };

            v2g_raw vert_raw(float4 vertex : POSITION, uint id : SV_VertexID)
            {
                v2g_raw o;
                o.vertex = mul(_PlumeViewProjection, mul(unity_ObjectToWorld, float4(vertex.xyz, 1)));
                o.local = mesh_position(vertex, id);
                return o;
            }

            [maxvertexcount(3)]
            void geom_raw(triangle v2g_raw input[3], uint primitive : SV_PrimitiveID,
                inout TriangleStream<g2f_raw> stream)
            {
                for (uint k = 0; k < 3; k++)
                {
                    g2f_raw o;
                    o.vertex = input[k].vertex;
                    o.local = input[k].local;
                    o.barycentric = float3(k == 0, k == 1, k == 2);
                    o.triangle_id = primitive + (uint)_PlumeFirstTriangle;
                    stream.Append(o);
                }
            }

            float4 frag(g2f_raw i) : SV_Target
            {
                if (_PlumeRawMode < 0.5)
                    return float4(_PlumeObjectId.x, i.triangle_id, 0, 1);
                return float4(_PlumeRawMode < 1.5 ? i.barycentric : i.local, 1);
            }
            ENDCG
        }
    }
}
