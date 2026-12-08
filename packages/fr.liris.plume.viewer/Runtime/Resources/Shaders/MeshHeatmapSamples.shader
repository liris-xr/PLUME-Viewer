// Hidden/PLUME/MeshHeatmap for values at points over the triangles: a geometry shader gives each fragment its
// triangle and barycentric weights, which the values are interpolated with.
Shader "Hidden/PLUME/MeshHeatmapSamples"
{
    SubShader
    {
        Pass
        {
            // The drawn material's, set by ObjectIdRenderer.Record: faces the render culls are not seen.
            Cull [_PlumeCull]
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vert
            #pragma geometry geom
            #pragma fragment frag

            #include "../../Shaders/MeshHeatmap.cginc"

            // SV_PrimitiveID restarts at 0 for every submesh draw, while the sampler buffers are indexed over the
            // whole index buffer. This is the index of the drawn submesh's first triangle in that buffer.
            uint triangle_offset;

            StructuredBuffer<uint> triangles_resolution_buffer;
            StructuredBuffer<uint> triangles_samples_index_offset_buffer;
            StructuredBuffer<float> samples_value_buffer;

            struct v2g
            {
                float4 vertex : SV_POSITION;
                float3 pos_world : TEXCOORD0;
                float3 normal_world : TEXCOORD1;
            };

            struct g2f
            {
                float4 vertex : SV_POSITION;
                uint triangle_id : TEXCOORD0;
                float3 pos_world : TEXCOORD1;
                linear float3 barycentric_weights : TEXCOORD2;
                float3 normal_world : TEXCOORD3;
            };

            v2g vert(appdata v)
            {
                const heatmap_vertex t = transform(v);
                v2g o;
                o.vertex = t.clip;
                o.pos_world = t.pos_world;
                o.normal_world = t.normal_world;
                return o;
            }

            [maxvertexcount(3)]
            void geom(triangle v2g tri[3], inout TriangleStream<g2f> stream, uint pid : SV_PrimitiveID)
            {
                g2f o[3];

                o[0].barycentric_weights = float3(1, 0, 0);
                o[1].barycentric_weights = float3(0, 1, 0);
                o[2].barycentric_weights = float3(0, 0, 1);

                for (int j = 0; j < 3; ++j)
                {
                    o[j].triangle_id = triangle_offset + pid;
                    o[j].normal_world = tri[j].normal_world;
                    o[j].pos_world = tri[j].pos_world;
                    o[j].vertex = tri[j].vertex;
                    stream.Append(o[j]);
                }
            }

            uint scaled_barycentric_weights_to_sample_idx(const int2 sub_triangle_grid_pos, const uint resolution)
            {
                const uint col = sub_triangle_grid_pos.x;
                const uint row = resolution - sub_triangle_grid_pos.y;
                return col + row * (row + 1) / 2;
            }

            // Mesh Colors, cf. http://www.cemyuksel.com/research/meshcolors/: the triangle is divided into
            // sub-triangles whose vertices are the samples, interpolated with the local barycentric weights.
            float4 samples_color(g2f i)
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

                // Left side of the parallelogram composed of the two triangles, else its right side, else a sample:
                // where the fractions add up to 1, 2 or 0, rounded, as float precision drifts far above epsilon on
                // finely sampled triangles.
                uint3 idx = scaled_barycentric_weights_to_sample_idx(b, triangle_resolution);
                const float fractions = round(w.x + w.y + w.z);
                if (fractions == 1)
                {
                    idx = uint3(scaled_barycentric_weights_to_sample_idx(b + int2(1, 0), triangle_resolution),
                                scaled_barycentric_weights_to_sample_idx(b + int2(0, 1), triangle_resolution),
                                scaled_barycentric_weights_to_sample_idx(b + int2(0, 0), triangle_resolution));
                }
                else if (fractions == 2)
                {
                    idx = uint3(scaled_barycentric_weights_to_sample_idx(b + int2(0, 1), triangle_resolution),
                                scaled_barycentric_weights_to_sample_idx(b + int2(1, 0), triangle_resolution),
                                scaled_barycentric_weights_to_sample_idx(b + int2(1, 1), triangle_resolution));
                    w = float3(1, 1, 1) - w;
                }
                else
                {
                    w = float3(1, 0, 0);
                }

                return value_to_color(samples_value_buffer[offset + idx.x] * w.x +
                    samples_value_buffer[offset + idx.y] * w.y + samples_value_buffer[offset + idx.z] * w.z);
            }

            float4 frag(g2f i) : SV_Target
            {
                return shade(samples_color(i), i.normal_world, i.pos_world);
            }
            ENDCG
        }
    }
}
