// The live eye gaze, drawn like ObjectId with explicit matrices so that it works with any render pipeline. Its footprint
// on the surfaces is the weight the eye gaze heatmap adds for the current gaze sample, per second: φ(min(r, 1)·nSigmas)
// in the square frustum around the gaze, where the surface is the one the gaze depth (pass 0) sees. A copy of the
// heatmap's amount formula (Falloff.Gaussian of Saturate(Length(ProjectedPosition)) in EyeGazeAnalysisModule), to keep
// in step with it.
Shader "Hidden/PLUME/EyeGaze"
{
    CGINCLUDE
    #pragma target 4.5
    #include "UnityCG.cginc"

    float4x4 _PlumeViewProjection;
    // (index + 1 of the renderer, 0, 0, 0) for the depth and footprint, the color of the ray or the cone.
    float4 _PlumeObjectId;

    // World to the gaze's view space (looking along -Z) and its projection, in OpenGL convention as the heatmap's.
    float4x4 _PlumeGazeView;
    float4x4 _PlumeGazeProjection;
    float _PlumeNSigmas;
    Texture2D<float4> _PlumeGazeDepth;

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

    // As the heatmap reads a texel: none outside the texture.
    bool matches(int2 texel, float depth, float id)
    {
        uint width, height;
        _PlumeGazeDepth.GetDimensions(width, height);
        if (texel.x < 0 || texel.y < 0 || texel.x >= (int)width || texel.y >= (int)height)
            return false;
        float4 seen = _PlumeGazeDepth.Load(int3(texel, 0));
        return seen.g == id && abs(seen.r - depth) <= max(0.001, 0.004 * depth);
    }

    // The length of the ray and the cone, at most: the far plane for the ray.
    float _PlumeFar;

    struct v2fRay
    {
        float4 vertex : SV_POSITION;
        float4 color : COLOR;
    };

    // The mesh scaled along the gaze to the surface at the center of the gaze depth, or to _PlumeFar; its color that of
    // _PlumeObjectId, faded without a surface.
    v2fRay vertRay(float4 vertex : POSITION)
    {
        uint width, height;
        _PlumeGazeDepth.GetDimensions(width, height);
        float4 center = _PlumeGazeDepth.Load(int3(width / 2, height / 2, 0));
        bool hit = center.g > 0;
        float3 local = vertex.xyz * (hit ? min(center.r, _PlumeFar) : _PlumeFar);

        v2fRay o;
        o.vertex = mul(_PlumeViewProjection, mul(unity_ObjectToWorld, float4(local, 1)));
        o.color = float4(_PlumeObjectId.rgb, _PlumeObjectId.a * (hit ? 1 : 0.5));
        return o;
    }

    float4 fragRay(v2fRay i) : SV_Target
    {
        return i.color;
    }
    ENDCG

    SubShader
    {
        // 0: linear eye depth from the gaze and the renderer's id, as SegmentedObjectDepth writes them, then the x and
        // y of the face's normal in the gaze's view, towards the eye, whose z then follows.
        Pass
        {
            Cull Back
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            float4 frag(v2f i) : SV_Target
            {
                float3 view = mul(_PlumeGazeView, float4(i.world, 1)).xyz;
                // The face's plane, whose derivatives are taken from the same triangle, even at its edges.
                float3 normal = normalize(cross(ddx(view), ddy(view)));
                normal = normal.z < 0 ? -normal : normal;
                return float4(-view.z, _PlumeObjectId.x, normal.xy);
            }
            ENDCG
        }

        // 1: the footprint, in the colors of a color map, over the surfaces seen by a preview.
        Pass
        {
            Cull Off
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            Texture2D<float4> _PlumeColormap;
            SamplerState sampler_linear_clamp;

            float4 frag(v2f i) : SV_Target
            {
                float4 view = mul(_PlumeGazeView, float4(i.world, 1));
                float4 clip = mul(_PlumeGazeProjection, view);
                float3 ndc = clip.xyz / clip.w;
                if (clip.w <= 0 || any(abs(ndc) > 1))
                    return 0;

                float2 uv = (ndc.xy + 1) / 2;
                uint width, height;
                _PlumeGazeDepth.GetDimensions(width, height);
                int2 texel = (int2)(uv * float2(width, height));
                float depth = -view.z;
                float id = _PlumeObjectId.x;
                // The neighbours too, against the depth texture's edge artefacts.
                if (!matches(texel, depth, id) && !matches(texel + int2(1, 0), depth, id) &&
                    !matches(texel + int2(0, 1), depth, id) && !matches(texel + int2(-1, 0), depth, id) &&
                    !matches(texel + int2(0, -1), depth, id))
                    return 0;

                float u = saturate(length(ndc.xy)) * _PlumeNSigmas;
                float weight = exp(-0.5 * u * u) / 2.50662827;
                if (weight <= 0.0009)
                    return 0;

                // On the color map, of the weight relative to the gaze's center; its sRGB texture reads in the color space.
                float3 color = _PlumeColormap.SampleLevel(sampler_linear_clamp, float2(weight * 2.50662827, 0.5), 0).rgb;
                return float4(color, 0.6);
            }
            ENDCG
        }

        // 2: the ray, in a flat color, hidden by the surfaces drawn before it. Its far end, at z = 1 in the gaze's
        // space, goes to the surface at the center of the gaze depth, as the heatmap reads it, or faded to the far plane.
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vertRay
            #pragma fragment fragRay
            ENDCG
        }

        // 3: the foveal cone, its base at z = 1 as the ray's end; only its outside, for its color not to add up.
        Pass
        {
            Cull Back
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vertRay
            #pragma fragment fragRay
            ENDCG
        }
    }
}
