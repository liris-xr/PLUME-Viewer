// Writes a flat color identifying the drawn renderer, for picking objects in the preview. The matrices are given
// explicitly rather than read from the pipeline's, which HDRP makes relative to the camera.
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

            float4x4 _PlumeObjectToWorld;
            float4x4 _PlumeViewProjection;
            float4 _PlumeObjectId;

            float4 vert(float4 vertex : POSITION) : SV_POSITION
            {
                return mul(_PlumeViewProjection, mul(_PlumeObjectToWorld, float4(vertex.xyz, 1)));
            }

            float4 frag() : SV_Target
            {
                return _PlumeObjectId;
            }
            ENDCG
        }
    }
}
