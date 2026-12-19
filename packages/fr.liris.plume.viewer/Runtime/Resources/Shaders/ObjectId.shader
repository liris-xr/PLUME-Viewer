// Writes a flat color identifying the drawn renderer, for picking objects in the preview. The object's matrix is the
// one Unity sets for each draw; the view projection is given explicitly, there being no camera outside its render.
Shader "Hidden/PLUME/ObjectId"
{
    SubShader
    {
        Pass
        {
            // The drawn material's, set by ObjectIdRenderer.Draw: faces the render culls are not seen.
            Cull [_PlumeCull]
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "UnityCG.cginc"

            float4x4 _PlumeViewProjection;
            float4 _PlumeObjectId;

            float4 vert(float4 vertex : POSITION) : SV_POSITION
            {
                return mul(_PlumeViewProjection, mul(unity_ObjectToWorld, float4(vertex.xyz, 1)));
            }

            float4 frag() : SV_Target
            {
                return _PlumeObjectId;
            }
            ENDCG
        }
    }
}
