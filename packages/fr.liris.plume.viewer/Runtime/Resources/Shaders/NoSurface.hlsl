// The one style of the pixels where the camera sees no surface, e.g. the sky, in every Buffers view but the depth's:
// a dark gray with a diagonal hatch, which no data value draws.
#ifndef PLUME_NO_SURFACE
#define PLUME_NO_SURFACE

float4 no_surface(float2 pixel, float opacity)
{
    float3 color = fmod(pixel.x + pixel.y, 8) < 2 ? 0.24 : 0.14;
    // Shown as is: the preview reads the target as linear.
    #ifndef UNITY_COLORSPACE_GAMMA
    color = pow(color, 2.2);
    #endif
    return float4(color, opacity);
}

#endif
