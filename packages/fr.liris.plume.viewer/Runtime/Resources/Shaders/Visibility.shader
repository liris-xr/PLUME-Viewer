// What a point of view sees, for VisibilityBuffer: in each texel the linear eye depth from it, the id of the component
// seen, then the x and y of the face's normal in its view, towards it, whose z then follows; pass 1 also, in a second
// target, the triangle seen and the barycentric coordinates in it. Drawn by ObjectIdRenderer with Unity's object matrix
// and an explicit view, so that it works with any render pipeline.
Shader "Hidden/PLUME/Visibility"
{
    CGINCLUDE
    #include "UnityCG.cginc"

    float4x4 _PlumeViewProjection;
    // World to the point of view's view space, looking along -Z.
    float4x4 _PlumeView;
    // (id of the component, 0, 0, 0).
    float4 _PlumeObjectId;

    struct v2f
    {
        float4 vertex : SV_POSITION;
        float3 world : TEXCOORD0;
    };

    v2f vert(float4 vertex : POSITION)
    {
        v2f o;
        float4 world = mul(unity_ObjectToWorld, float4(vertex.xyz, 1));
        o.vertex = mul(_PlumeViewProjection, world);
        o.world = world.xyz;
        return o;
    }

    float4 seen(float3 world)
    {
        float3 view = mul(_PlumeView, float4(world, 1)).xyz;
        // The face's plane, whose derivatives are taken from the same triangle, even at its edges.
        float3 normal = normalize(cross(ddx(view), ddy(view)));
        normal = normal.z < 0 ? -normal : normal;
        return float4(-view.z, _PlumeObjectId.x, normal.xy);
    }
    ENDCG

    SubShader
    {
        // The nearest surface wins, its front faces only.
        Cull Back
        ZWrite On
        ZTest LEqual

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            float4 frag(v2f i) : SV_Target
            {
                return seen(i.world);
            }
            ENDCG
        }

        // 1: also, in the second target, the index of the triangle seen in its mesh and the barycentric coordinates in
        // it, as SurfaceIds's raw pass gives them.
        Pass
        {
            CGPROGRAM
            #pragma target 4.5
            #pragma require geometry
            #pragma vertex vert
            #pragma geometry geom
            #pragma fragment frag

            // Index of the first triangle of the submesh drawn in its mesh: SV_PrimitiveID counts from 0 in each draw.
            float _PlumeFirstTriangle;

            struct g2f
            {
                float4 vertex : SV_POSITION;
                float3 world : TEXCOORD0;
                float3 barycentric : TEXCOORD1;
                nointerpolation uint triangle_id : TEXCOORD2;
            };

            struct targets
            {
                float4 seen : SV_Target0;
                float4 surface : SV_Target1;
            };

            [maxvertexcount(3)]
            void geom(triangle v2f input[3], uint primitive : SV_PrimitiveID, inout TriangleStream<g2f> stream)
            {
                for (uint k = 0; k < 3; k++)
                {
                    g2f o;
                    o.vertex = input[k].vertex;
                    o.world = input[k].world;
                    o.barycentric = float3(k == 0, k == 1, k == 2);
                    o.triangle_id = primitive + (uint)_PlumeFirstTriangle;
                    stream.Append(o);
                }
            }

            // shortcut: the index as a float, exact up to 2^24 triangles in a mesh; store its bits past that.
            targets frag(g2f i)
            {
                targets o;
                o.seen = seen(i.world);
                o.surface = float4(i.triangle_id, i.barycentric);
                return o;
            }
            ENDCG
        }
    }
}
