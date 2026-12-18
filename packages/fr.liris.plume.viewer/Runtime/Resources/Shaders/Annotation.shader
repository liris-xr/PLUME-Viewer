// The lines (pass 0) and discs (pass 1) a viewport's annotations draw over it, antialiased whatever the target's
// multisampling: each fragment's coverage is computed from its distance to the shape in pixels, over one pixel. Drawn
// with explicit matrices, so that it works with any render pipeline, into an image over the render; the render's
// linear depth, when given, tells what is behind its geometry: hidden, dimmed or drawn as is.
Shader "Hidden/PLUME/Annotation"
{
    CGINCLUDE
    #pragma target 3.5
    #include "UnityCG.cginc"

    // World to clip in OpenGL convention, which screen positions are computed in, then to the target's clip space.
    float4x4 _PlumeViewProjection;
    float4x4 _PlumeView;
    // Clip y in the target's convention over OpenGL's: -1 where render textures are flipped.
    float _PlumeFlipY;
    // The target's width and height in pixels, and the pixels a metre covers at eye depth 1 (w = 1).
    float4 _PlumeTarget;
    // The render's linear eye depth in R, 0 where not rendered; _PlumeHasDepth 0 without one.
    Texture2D<float> _PlumeSceneDepth;
    SamplerState sampler_point_clamp;
    float _PlumeHasDepth;

    // In front of the render's geometry by a few centimetres or a share of the depth: a line on a surface stays shown.
    float visibility(float2 uv, float depth, float behind)
    {
        if (_PlumeHasDepth == 0)
            return 1;
        float scene = _PlumeSceneDepth.SampleLevel(sampler_point_clamp, uv, 0);
        return scene > 0 && scene < depth - max(0.05, 0.02 * depth) ? behind : 1;
    }

    // From OpenGL clip space to the target's, at a depth inside the clip range of either convention: nothing is
    // depth tested.
    float4 to_target(float4 clip)
    {
        return float4(clip.x, clip.y * _PlumeFlipY, 0.5 * clip.w, clip.w);
    }

    float eye_depth(float3 world)
    {
        return -mul(_PlumeView, float4(world, 1)).z;
    }

    // The shape's color over its outline: core coverage over total coverage, both from 0 to 1.
    float4 stroke(float4 color, float4 outline, float core, float all)
    {
        float inner = all > 0 ? core / all : 0;
        float4 mixed = lerp(outline, color, inner);
        return float4(mixed.rgb, mixed.a * all);
    }
    ENDCG

    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

        // 0: a segment as a quad around it on screen, its corners pushed out in the vertex shader by its half width,
        // its outline and a pixel to smooth over; round ends, so that a polyline's segments join. Its width may
        // change from one end to the other, e.g. a cone seen from the side.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            struct appdata
            {
                float3 vertex : POSITION;
                float4 color : COLOR;
                // x: -1 at the segment's start, 1 at its end; y: the side, -1 or 1; z: width in pixels; w: in metres.
                float4 corner : TEXCOORD0;
                // xyz: the segment's other end; w: the metres along the line at this end.
                float4 other : TEXCOORD1;
                float4 outline : TEXCOORD2;
                // x: outline width in pixels; y: opacity behind the geometry; z: dash period in metres, 0 for none;
                // w: the width in metres at the segment's other end.
                float4 style : TEXCOORD3;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float4 color : COLOR;
                float4 outline : TEXCOORD0;
                // Along the segment from its start and across it, in pixels; its length.
                noperspective float3 local : TEXCOORD1;
                noperspective float2 uv : TEXCOORD2;
                // Eye depth, metres along the line, opacity behind the geometry, dash period. Interpolated in
                // perspective: on screen, the depth along a line going away does not change linearly, and taken as
                // linear, a line drawn to a surface would sink behind it.
                float4 depth : TEXCOORD3;
                float outlineWidth : TEXCOORD4;
                // The half width at the segment's start and at its end, in pixels.
                noperspective float2 halfWidths : TEXCOORD5;
            };

            v2f vert(appdata v)
            {
                v2f o;
                const bool atEnd = v.corner.x > 0;
                float3 startWorld = atEnd ? v.other.xyz : v.vertex;
                float3 endWorld = atEnd ? v.vertex : v.other.xyz;
                float4 start = mul(_PlumeViewProjection, float4(startWorld, 1));
                float4 end = mul(_PlumeViewProjection, float4(endWorld, 1));
                float startMetres = atEnd ? v.style.w : v.corner.w;
                float endMetres = atEnd ? v.corner.w : v.style.w;
                float lineMetres = v.other.w;

                // Cut at the near plane before dividing by w, as the camera's own geometry is: an end at or behind the
                // eye would land anywhere on screen. In OpenGL clip space the near plane is z = -w, whatever the
                // projection; a segment wholly before it is dropped.
                const float startNear = start.z + start.w;
                const float endNear = end.z + end.w;
                if (startNear < 0 && endNear < 0)
                {
                    o = (v2f)0;
                    o.vertex = float4(0, 0, -1, 1);
                    return o;
                }
                const float worldLength = distance(startWorld, endWorld);
                if (startNear < 0)
                {
                    const float t = startNear / (startNear - endNear);
                    start = lerp(start, end, t);
                    startWorld = lerp(startWorld, endWorld, t);
                    startMetres = lerp(startMetres, endMetres, t);
                    lineMetres += atEnd ? 0 : t * worldLength;
                }
                if (endNear < 0)
                {
                    const float t = endNear / (endNear - startNear);
                    end = lerp(end, start, t);
                    endWorld = lerp(endWorld, startWorld, t);
                    endMetres = lerp(endMetres, startMetres, t);
                    lineMetres -= atEnd ? t * worldLength : 0;
                }

                const float2 halfSize = _PlumeTarget.xy * 0.5;
                const float2 a = start.xy / start.w * halfSize;
                const float2 b = end.xy / end.w * halfSize;
                const float len = length(b - a);
                const float2 along = len > 1e-4 ? (b - a) / len : float2(1, 0);
                const float2 across = float2(-along.y, along.x);

                const float4 self = atEnd ? end : start;
                const float4 opposite = atEnd ? start : end;
                const float selfMetres = atEnd ? endMetres : startMetres;
                const float oppositeMetres = atEnd ? startMetres : endMetres;
                const float selfHalf = 0.5 * (v.corner.z + selfMetres * _PlumeTarget.z / self.w);
                const float oppositeHalf = 0.5 * (v.corner.z + oppositeMetres * _PlumeTarget.z / opposite.w);
                const float extent = max(selfHalf, oppositeHalf) + v.style.x + 1;
                const float2 screen = (atEnd ? b : a) + across * v.corner.y * extent + along * v.corner.x * extent;

                o.vertex = to_target(float4(screen / halfSize * self.w, self.z, self.w));
                o.color = v.color;
                o.outline = v.outline;
                o.local = float3(atEnd ? len + extent : -extent, v.corner.y * extent, len);
                o.halfWidths = atEnd ? float2(oppositeHalf, selfHalf) : float2(selfHalf, oppositeHalf);
                o.uv = screen / _PlumeTarget.xy + 0.5;
                o.depth = float4(eye_depth(atEnd ? endWorld : startWorld), lineMetres, v.style.y, v.style.z);
                o.outlineWidth = v.style.x;
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                // Outside the shape, in pixels: across its body, its half width there, or around either round end.
                const float t = i.local.z > 0 ? saturate(i.local.x / i.local.z) : 0;
                const float body = i.local.x >= 0 && i.local.x <= i.local.z
                    ? abs(i.local.y) - lerp(i.halfWidths.x, i.halfWidths.y, t)
                    : 1e9;
                const float atStart = length(i.local.xy) - i.halfWidths.x;
                const float atEnd = length(float2(i.local.x - i.local.z, i.local.y)) - i.halfWidths.y;
                const float outside = min(body, min(atStart, atEnd));
                const float core = saturate(0.5 - outside);
                const float all = saturate(i.outlineWidth - outside + 0.5);
                float4 color = stroke(i.color, i.outline, core, all);

                if (i.depth.w > 0)
                {
                    // On for the first half of each period, smoothed over a pixel.
                    const float phase = i.depth.y / i.depth.w;
                    const float f = frac(phase);
                    const float inside = f < 0.5 ? min(f, 0.5 - f) : -min(f - 0.5, 1 - f);
                    color.a *= saturate(inside / max(fwidth(phase), 1e-5) + 0.5);
                }

                color.a *= visibility(i.uv, i.depth.x, i.depth.z);
                return color;
            }
            ENDCG
        }

        // 1: a disc as a quad around its centre in its plane, pushed out in the vertex shader by its outline and a
        // pixel; its edge smoothed over a pixel of its distance from the centre, whatever the angle it is seen at.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            struct appdata
            {
                float3 vertex : POSITION;
                float4 color : COLOR;
                // xy: the corner, -1 or 1 along the disc's axes, in radii; z: the radius in metres.
                float4 corner : TEXCOORD0;
                // xyz: its centre; the corner is vertex - centre.
                float4 center : TEXCOORD1;
                float4 outline : TEXCOORD2;
                // x: outline width in pixels; y: opacity behind the geometry.
                float4 style : TEXCOORD3;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float4 color : COLOR;
                float4 outline : TEXCOORD0;
                // In radii from the centre.
                float2 local : TEXCOORD1;
                // OpenGL clip x, y, z + w (from the near plane) and w, divided per fragment: a disc crossing the near
                // plane has corners behind the eye, whose screen positions would be meaningless.
                float4 clipPos : TEXCOORD2;
                // Eye depth, opacity behind the geometry, outline width in pixels.
                float3 depth : TEXCOORD3;
            };

            v2f vert(appdata v)
            {
                v2f o;
                const float4 centre = mul(_PlumeViewProjection, float4(v.center.xyz, 1));
                // The metres a pixel covers at the centre's depth, outward by the outline and a pixel.
                const float pixel = max(centre.w, 1e-4) / _PlumeTarget.z;
                const float scale = 1 + (v.style.x + 1) * pixel / max(v.corner.z, 1e-6);
                const float3 world = v.center.xyz + (v.vertex - v.center.xyz) * scale;
                const float4 clip = mul(_PlumeViewProjection, float4(world, 1));

                o.vertex = to_target(clip);
                o.color = v.color;
                o.outline = v.outline;
                o.local = v.corner.xy * scale;
                o.clipPos = float4(clip.xy, clip.z + clip.w, clip.w);
                o.depth = float3(eye_depth(world), v.style.y, v.style.x);
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                clip(i.clipPos.z);
                const float2 uv = i.clipPos.xy / i.clipPos.w * 0.5 + 0.5;
                const float r = length(i.local);
                // Radii per pixel here, as the disc is seen.
                const float perPixel = max(fwidth(r), 1e-6);
                const float core = saturate((1 - r) / perPixel + 0.5);
                const float all = saturate((1 - r) / perPixel + i.depth.z + 0.5);
                float4 color = stroke(i.color, i.outline, core, all);
                color.a *= visibility(uv, i.depth.x, i.depth.y);
                return color;
            }
            ENDCG
        }
    }
}
