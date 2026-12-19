// What a point of view sees, for VisibilityBuffer: in each texel the linear eye depth from it, the id of the component
// seen, then the x and y of the face's normal in its view, towards it, whose z then follows. Drawn by ObjectIdRenderer
// with Unity's object matrix and an explicit view, so that it works with any render pipeline.
Shader "Hidden/PLUME/Visibility"
{
    SubShader
    {
        Pass
        {
            // The nearest surface wins, its front faces only.
            Cull Back
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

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

            float4 frag(v2f i) : SV_Target
            {
                float3 view = mul(_PlumeView, float4(i.world, 1)).xyz;
                // The face's plane, whose derivatives are taken from the same triangle, even at its edges.
                float3 normal = normalize(cross(ddx(view), ddy(view)));
                normal = normal.z < 0 ? -normal : normal;
                return float4(-view.z, _PlumeObjectId.x, normal.xy);
            }
            ENDCG
        }
    }
}
