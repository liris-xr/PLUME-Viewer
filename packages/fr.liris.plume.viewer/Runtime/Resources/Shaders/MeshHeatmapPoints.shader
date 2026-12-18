// Hidden/PLUME/MeshHeatmap for values at scattered points over the surface (PoissonDiskSampler): each fragment blends
// the values of the points within a cell of it, weighted by their distance, in the rest pose of the mesh scaled to the
// world, so that the blend follows the mesh as it deforms.
Shader "Hidden/PLUME/MeshHeatmapPoints"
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
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag

            #include "../../Shaders/MeshHeatmap.cginc"
            #include "../../Shaders/MeshData.cginc"

            float3 points_scale;
            float points_cell_size;
            uint points_table_size;
            // The points' rest positions scaled to the world, ordered by cell hash, and where each hash entry starts.
            StructuredBuffer<float3> points_position_buffer;
            StructuredBuffer<uint> points_cell_start_buffer;
            StructuredBuffer<float> samples_value_buffer;

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float3 pos_world : TEXCOORD0;
                float3 normal_world : TEXCOORD1;
                float3 rest_pos : TEXCOORD2;
            };

            // As PoissonDiskSampler.CellHash (Teschner et al. 2003).
            uint cell_hash(const int3 cell)
            {
                return ((uint)cell.x * 73856093u ^ (uint)cell.y * 19349663u ^ (uint)cell.z * 83492791u) %
                    points_table_size;
            }

            v2f vert(appdata v)
            {
                const heatmap_vertex t = transform(v);
                v2f o;
                o.vertex = t.clip;
                o.pos_world = t.pos_world;
                o.normal_world = t.normal_world;
                o.rest_pos = load_vertex_position(v.vertex_id) * points_scale;
                return o;
            }

            // Shepard interpolation with a compact kernel as wide as a cell, twice the spacing: a dense enough
            // Poisson disk set leaves every point of the surface within the spacing of a sample.
            float points_value(const float3 p)
            {
                const int3 cell = floor(p / points_cell_size);
                const float radius_squared = points_cell_size * points_cell_size;
                uint seen[27];
                uint n_seen = 0;
                float sum = 0;
                float weights = 0;

                for (int x = -1; x <= 1; ++x)
                for (int y = -1; y <= 1; ++y)
                for (int z = -1; z <= 1; ++z)
                {
                    const uint h = cell_hash(cell + int3(x, y, z));
                    // Cells sharing a hash entry are read once.
                    bool read = false;
                    for (uint k = 0; k < n_seen; ++k)
                        read = read || seen[k] == h;
                    if (read)
                        continue;
                    seen[n_seen++] = h;

                    for (uint i = points_cell_start_buffer[h]; i < points_cell_start_buffer[h + 1]; ++i)
                    {
                        const float3 d = points_position_buffer[i] - p;
                        const float w = saturate(1 - dot(d, d) / radius_squared);
                        sum += samples_value_buffer[i] * w * w;
                        weights += w * w;
                    }
                }

                return weights > 0 ? sum / weights : 0;
            }

            float4 frag(v2f i) : SV_Target
            {
                return shade(value_to_color(points_value(i.rest_pos)), i.normal_world, i.pos_world);
            }
            ENDCG
        }
    }
}
