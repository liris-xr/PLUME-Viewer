# Improving PLUME heatmaps with the available buffers

Status: ideas, not scheduled. The heatmap rewrite is on hold; the Buffers visualizer (PR #108) is the first step and a debugging aid for everything below.

## Where we are

- **Address.** Heat lives on receiver meshes only (`MeshFilter`, `SkinnedMeshRenderer`).
  - **Uniform over surfaces:** a sample grid per triangle.
  - **Mesh vertices:** one value per vertex.
- **Generation: scatter.**
  - Each receiver sample is projected into the gaze frustum.
  - Its depth is compared to a 512² depth/ID render from the gaze, with a tolerance.
  - It accumulates a Gaussian weight φ(min(r,1)·nSigmas).
- **Units:** since #107, each frame is weighted by its held duration / φ(0). Values are seconds of gaze-centre-equivalent dwell time.
- **Display:** material swap on receivers, with a colour map (#104, #108).
- **Known weaknesses:**
  - Gaze can fall between samples and be lost, especially on stretched skinned triangles.
  - The cost grows with the number of samples.
  - Terrain, canvases and sprites can't receive.
  - The depth comparison needs a tolerance.
  - The sample density is a user guess.
  - The export is a point cloud with no faces or areas.

## Buffers we have

| Buffer | Source | Seen from | Exact for |
|---|---|---|---|
| Depth | Unity (`PreviewBuffer`) | preview cameras | everything Unity rendered |
| Normals (shading) | Unity (`PreviewBuffer`) | preview cameras | everything Unity rendered; includes normal maps |
| World position | Depth + inverse view-projection | preview cameras | same as depth |
| Object ID | our `ObjectIdRenderer` pass | any camera, incl. the gaze | what our pass draws |
| Triangle ID (+ submesh offset) | our pass, `SV_PrimitiveID` | any camera | what our pass draws |
| Barycentrics | our pass | any camera | what our pass draws |
| Local position (bind pose for skinned) | our pass | any camera | what our pass draws |

The gaze-side pass must be ours. Unity gives neither object identity nor surface coordinates, and occlusion only has to be self-consistent within one pass.

## Ideas

### 1. Surface address = (object ID, triangle ID, barycentrics)

- **What it is:** the object's own 2D coordinate system on its surface. Each triangle is a chart, so every surface point has one unique address. No 3D voxels, no UVs, no normal bins.
- **Covers every type:** it works for anything our pass draws as a mesh:
  - static meshes;
  - skinned meshes (triangles are stable under deformation);
  - terrain (our cached heightmap grid, so triangle IDs are stable);
  - canvases and sprites (their quads or sprite mesh).
- **Storage:** the existing per-triangle sample grid already uses this address.

### 2. Gather instead of scatter

- **How:** each frame, every pixel of the gaze-side pass carries (object, triangle, barycentrics). It adds `weight × held time` to the cell it hits.
- **Why it's better:**
  - **No lost gaze:** every visible pixel lands somewhere, including on stretched skinned triangles.
  - **No depth tolerance:** cells are matched by identity.
  - **Cost:** it follows gaze pixels, not the number of samples.
  - **Coverage:** every renderer type our pass draws receives automatically.

### 3. Exact normalisation from depth and geometric normals

Gather needs the value to be the Gaussian field's average over a cell, not "how many pixels hit it". Otherwise close or face-on surfaces read hotter.

- **Per-pixel surface area:** the area of surface a gaze pixel covers is known exactly from buffers our pass can output:

  ```
  A_pixel = d² · Ω_pixel / cos θ
  ```

  - `d`: the pixel's depth (distance along its ray);
  - `Ω_pixel`: its solid angle (known from the projection);
  - `θ`: the angle between the ray and the **geometric** normal of the hit triangle, computed from its three vertices, not from normal maps.
- **Accumulate two quantities per cell:**
  - `Σ weight · dt · A_pixel`
  - `Σ A_pixel`

  per frame, or over the whole range with care.
- **The value is their ratio:** an area-weighted average, in seconds. It is independent of distance, viewing angle and on-screen size.
- **Grazing angles** (cos θ → 0) need a floor or must be excluded. They are physically "barely visible" anyway.

### 4. Adaptive resolution from the minimum footprint

- **The field has finite detail.** A frame's Gaussian covers about `d · tan(σ)` on the surface, so a sum of Gaussians contains no detail finer than the closest-distance footprint that touched that surface.
  - The one exception is occlusion edges, which are real discontinuities.
- **Record the minimum footprint per triangle:** the depth buffer gives `d` directly.
- **Size each triangle's grid from it:** about half the footprint (Nyquist).
- **Consequences:**
  - fine where people looked closely;
  - coarse where they looked from afar;
  - nothing where they never looked;
  - "Samples/m²" disappears as a user setting;
  - the interpolation error has a stated bound;
  - storage stays sparse;
  - "Mesh vertices" mode becomes unnecessary.
- **Open choice:** either a short first pass records the footprints, or cells are refined on the fly (a quadtree per triangle).

### 5. Per-object dwell time (AOI) from the Object ID buffer

- **How:** sum `weight × held time` per object ID from the gaze-side pass.
- **What it gives:** the standard eye-tracking AOI metric, "seconds looked at, per object", for every renderer, moving or not, at almost no extra cost.
- **Output:** a ranked table, colour by object in the preview, and CSV/Parquet export.
- **Hierarchy:** optionally roll objects up into groups (parents, tags).

### 6. Geometric normals for incidence-aware metrics

- **Normalisation:** the same normal as in idea 3.
- **Optional extra:** a "frontality" weighting or filter, e.g. ignore gaze hitting surfaces at more than 80° incidence, which is visually meaningless.
- **Which normal:** shading normals from Unity are not used for this. They change with normal maps and don't describe the surface orientation.

### 7. Depth (distance) as an analysis dimension

- **Per-pixel distance:** known in the gaze pass.
- **Possible outputs:**
  - dwell-vs-distance histograms;
  - heatmaps filtered by distance band ("only what was looked at within 2 m");
  - the footprint size behind idea 4.

### 8. Local position for LOD transfer and debugging

- **Why it isn't the storage key:** a local position is a 3D point. Storing heat by it means voxels, with surfaces bleeding into each other.
- **LOD transfer:** LOD levels share the same local space. To share heat across LODs, map each LOD1 sample to the nearest LOD0 surface point through its local position. Do this only if a real record needs it.
- **Debugging:** the Buffers view shows pivots, axes, and skinning (bind pose).

### 9. Export: real surface data

- **PLY mesh per object (binary):**
  - the triangles subdivided into their (adaptive) sample grid;
  - per vertex: `dwell_s`, `area_m2`, `triangle_id`;
  - local coordinates, plus world coordinates at a chosen time (skinned meshes in bind pose or at that time).
- **Parquet table per result:** one row per sample, with `object_id`, `object_name`, `submesh`, `triangle`, `i`, `j`, `x/y/z` local, `x/y/z` world, `dwell_s`, `area_m2`.
- **JSON sidecar:**
  - σ, nSigmas, time range, gaze frame and its provenance;
  - the exclusion summary;
  - the error bound from idea 4;
  - the record ID and viewer version.
- **Exact integrals:** total attention on an object is `Σ dwell · area / Σ area`, independent of tessellation.
- **Python:** PLUME-Python helper `load_heatmap(path)`, returning a DataFrame and trimesh objects.
- **Reproducibility:** the record itself holds all the inputs (gaze, poses, geometry), so the stored heatmap is a cache that can always be regenerated.

### 10. Preview-side buffers stay for display aids only

- **Overlay rejected:** an overlay heatmap driven by the preview's depth was rejected. A redrawn receiver never matches Unity's depth without a tolerance trick.
- **Display:** stays a material swap, which is exact by construction.
- **What preview depth, normals and world position remain useful for:**
  - visual inspection;
  - the "no surface" detection;
  - possible future overlays that don't need to match geometry, e.g. a world-position grid or distance shading.

## Validation plan (when the rewrite starts)

1. **Buffers visualizer (PR #108):** Triangle ID and Barycentrics stay attached on a bending skinned mesh, on terrain and on canvases.
2. **Gather vs scatter on static meshes:** they match within the interpolation bound on the reference records.
3. **Stretched skinned mesh:** gather keeps the total gaze time where scatter loses it.
4. **Same scripted timeline at two frame rates:** totals in seconds agree. This is already true for scatter since #107.
5. **Normalisation:** a uniform field viewed at different distances and angles gives the same value.
6. **Export round-trip:** PLY and Parquet integrals equal the in-viewer totals.

## Open questions

- Per-frame normalisation vs whole-range accumulation (numerical stability vs memory).
- Pre-pass vs on-the-fly refinement for the adaptive resolution.
- Floor or cut-off for grazing angles.
- Whether "Mesh vertices" is kept for backward compatibility of existing exports.
- Heat on LOD levels: per level, or transferred.
