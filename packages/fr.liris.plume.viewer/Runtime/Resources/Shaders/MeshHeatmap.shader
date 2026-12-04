// A receiver of a mesh heatmap, its values from blue to red, in place of its materials. A plain unlit pass, with no
// LightMode, that every render pipeline draws, lit from the camera whatever lights the record has. The keyword picks
// the sample points of the values, none for a receiver that got no values, drawn in blue.
Shader "Hidden/PLUME/MeshHeatmap"
{
    SubShader
    {
        Tags
        {
            "RenderType"="Opaque"
        }

        Pass
        {
            Cull Back
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vert
            #pragma geometry geom
            #pragma fragment frag
            #pragma multi_compile_local __ _SAMPLES _VERTICES

            #include "UnityCG.cginc"
            #include "../../Shaders/Math.cginc"

            StructuredBuffer<uint> samples_min_value;
            StructuredBuffer<uint> samples_max_value;

            #if defined(_SAMPLES)
            // SV_PrimitiveID restarts at 0 for every submesh draw, while the sampler buffers are indexed over the
            // whole index buffer. This is the index of the drawn submesh's first triangle in that buffer.
            uint triangle_offset;

            StructuredBuffer<uint> triangles_resolution_buffer;
            StructuredBuffer<uint> triangles_samples_index_offset_buffer;
            StructuredBuffer<float> samples_value_buffer;
            #elif defined(_VERTICES)
            // Float values stored as uint bits; read with asfloat()
            StructuredBuffer<uint> vertex_value_buffer;
            #endif

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                uint vertex_id : SV_VertexID;
            };

            // In view space, the same in every pipeline, also with HDRP's camera relative rendering.
            struct v2g
            {
                float4 vertex : SV_POSITION;
                float3 pos_view : TEXCOORD0;
                float3 normal_view : TEXCOORD1;
                float value : TEXCOORD2;
            };

            struct g2f
            {
                float4 vertex : SV_POSITION;
                uint triangle_id : TEXCOORD0;
                float3 pos_view : TEXCOORD1;
                linear float3 barycentric_weights : TEXCOORD2;
                float3 normal_view : TEXCOORD3;
                float value : TEXCOORD4;
            };

            v2g vert(appdata v)
            {
                v2g o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.pos_view = UnityObjectToViewPos(v.vertex);
                o.normal_view = mul((float3x3)UNITY_MATRIX_V, UnityObjectToWorldNormal(v.normal));
                #if defined(_VERTICES)
                o.value = asfloat(vertex_value_buffer[v.vertex_id]);
                #else
                o.value = 0;
                #endif
                return o;
            }

            // The barycentric weights and triangle of each fragment, for the values at points over the triangles.
            [maxvertexcount(3)]
            void geom(triangle v2g tri[3], inout TriangleStream<g2f> stream, uint pid : SV_PrimitiveID)
            {
                g2f o[3];

                o[0].barycentric_weights = float3(1, 0, 0);
                o[1].barycentric_weights = float3(0, 1, 0);
                o[2].barycentric_weights = float3(0, 0, 1);

                for (int j = 0; j < 3; ++j)
                {
                    #if defined(_SAMPLES)
                    o[j].triangle_id = triangle_offset + pid;
                    #else
                    o[j].triangle_id = pid;
                    #endif
                    o[j].normal_view = tri[j].normal_view;
                    o[j].pos_view = tri[j].pos_view;
                    o[j].vertex = tri[j].vertex;
                    o[j].value = tri[j].value;
                    stream.Append(o[j]);
                }
            }

            float3 value_to_color(const float val, const float min_value, const float max_value)
            {
                const float mapped_val = saturate(map(val, min_value, max_value, 0, 1));
                // Lerp from blue (h=0.66) to red (h=0)
                const float h = 0.66f - lerp(0, 0.66f, mapped_val);
                float3 color = saturate(float3(abs(h * 6 - 3) - 1, 2 - abs(h * 6 - 2), 2 - abs(h * 6 - 4)));
                #ifndef UNITY_COLORSPACE_GAMMA
                color = GammaToLinearSpace(color);
                #endif
                return color;
            }

            #if defined(_SAMPLES)
            uint scaled_barycentric_weights_to_sample_idx(const int2 sub_triangle_grid_pos, const uint resolution)
            {
                const uint col = sub_triangle_grid_pos.x;
                const uint row = resolution - sub_triangle_grid_pos.y;
                return col + row * (row + 1) / 2;
            }

            float3 sample_color(const float val)
            {
                return value_to_color(val, asfloat(samples_min_value[0]), asfloat(samples_max_value[0]));
            }

            // Mesh Colors, cf. http://www.cemyuksel.com/research/meshcolors/: the triangle is divided into
            // sub-triangles whose vertices are the samples, interpolated with the local barycentric weights.
            float3 samples_color(g2f i)
            {
                // Prevent MSAA from over-interpolating values
                i.barycentric_weights = saturate(i.barycentric_weights);
                // Ensures that barycentric coordinates add up to 1, against interpolation inaccuracies.
                i.barycentric_weights.z = 1.0 - (i.barycentric_weights.x + i.barycentric_weights.y);

                const int triangle_resolution = triangles_resolution_buffer[i.triangle_id];
                const int offset = triangles_samples_index_offset_buffer[i.triangle_id];

                // Values in range [0; triangle_resolution]
                const float3 scaled_barycentric_weights = triangle_resolution * i.barycentric_weights;
                // Sub-triangle position in the grid, values in range [0; triangle_resolution[
                const int3 b = floor(scaled_barycentric_weights);
                // Local sub-triangle barycentric weights
                float3 w = scaled_barycentric_weights - b;

                // Left side of parallelogram composed of the two triangles
                if (abs(w.x + w.y + w.z - 1) <= 2 * epsilon)
                {
                    const uint idx0 = scaled_barycentric_weights_to_sample_idx(b + int2(1, 0), triangle_resolution);
                    const uint idx1 = scaled_barycentric_weights_to_sample_idx(b + int2(0, 1), triangle_resolution);
                    const uint idx2 = scaled_barycentric_weights_to_sample_idx(b + int2(0, 0), triangle_resolution);
                    return sample_color(samples_value_buffer[offset + idx0] * w.x +
                        samples_value_buffer[offset + idx1] * w.y + samples_value_buffer[offset + idx2] * w.z);
                }

                // Right side of parallelogram composed of the two triangles
                if (abs(w.x + w.y + w.z - 2) <= 2 * epsilon)
                {
                    const uint idx0 = scaled_barycentric_weights_to_sample_idx(b + int2(0, 1), triangle_resolution);
                    const uint idx1 = scaled_barycentric_weights_to_sample_idx(b + int2(1, 0), triangle_resolution);
                    const uint idx2 = scaled_barycentric_weights_to_sample_idx(b + int2(1, 1), triangle_resolution);
                    w = float3(1, 1, 1) - w;
                    return sample_color(samples_value_buffer[offset + idx0] * w.x +
                        samples_value_buffer[offset + idx1] * w.y + samples_value_buffer[offset + idx2] * w.z);
                }

                return sample_color(
                    samples_value_buffer[offset + scaled_barycentric_weights_to_sample_idx(b, triangle_resolution)]);
            }
            #endif

            float4 frag(g2f i) : SV_Target
            {
                #if defined(_SAMPLES)
                const float3 color = samples_color(i);
                #elif defined(_VERTICES)
                // The vertex projection tracks no minimum.
                const float3 color = value_to_color(i.value, 0, asfloat(samples_max_value[0]));
                #else
                const float3 color = value_to_color(0, 0, 1);
                #endif

                const float light = abs(dot(normalize(i.normal_view), normalize(-i.pos_view)));
                return float4(color * (light * 0.5f + 0.5f), 1);
            }
            ENDCG
        }
    }
}
