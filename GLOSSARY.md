# PLUME Viewer

Replays a record of an XR session and analyses it. The words below are those of the code (its type names in
brackets) and of its pull requests.

## Records

**Record** (`Record`):
A file PLUME Recorder wrote of one XR session: its frames, markers, interactions, input actions and LSL streams.

**Record session** (`RecordSession`):
A **Record** opened with its asset bundle, from choosing the files to being ready to replay, undone when closed.

**Replay** (`Replay`):
The record's scene rebuilt in Unity at a time. The main replay is the one shown; a **Generation** plays its own.

**Time range** (`TimeRange`):
A range of a **Record**'s time, in seconds from its start, with the span it lives in, e.g. the record's whole duration.
The record keeps nanoseconds: they become seconds only there.

**Held frame** (`HeldFrame`):
A frame of the record, at its time, with the seconds it holds in a **Time range**, until the next frame
(`Duration`). The range's start holds the last frame before it. An **Analysis** casts rays in it (`Raycast`), each
hitting a **Scene hit** or nothing, and can hide objects in it (`Hide`): they and their children are left out of its
projections, rays and gaze hits in that frame only, neither blocking nor receiving, e.g. a caster's body, or the objects
the Position and Eye Gaze heatmaps ignore ("Ignored").

**Recorded object** (`RecordedObject<T>`):
A GameObject of the recorded scene with a T, e.g. a `Transform` or a `Camera`, by its record identifier: what
**Parameters** reference, their picker offering only the objects with a T.

**Recorded object set** (`RecordedObjectSet<T>`):
The **Recorded objects** with a T a parameter counts: all of them, only some, or all except some.

**Record queries** (`RecordQueries`):
What an **Analysis** asks of the record over a time range: its **Held frames**, the objects missing from them, the
interactions, the markers. A **Generation** gets its own with its **Parameters**.

## Analyses

**Analysis** (`Analysis`):
One measure over a time range, declared in one plain class: its title, **Parameters**, result and card. It computes:
`Generate` makes a **Result** from **Parameters**. The viewer does the rest, and keeps the state of its last
**Generation**: its status (generating, done, failed, cancelled), progress and error.

**Parameters** (`AnalysisParameters`):
Every value a **Generation** of an **Analysis** depends on, as the public fields of a class: its panel shows a field for
each, made from the field's type, name, initializer and attributes, and the **Result card** a row. The rules between
them are its `OnValidate`.

**Relevant parameter** (`RelevantIfAttribute`):
A parameter that counts only while a bool of its **Parameters** is true; otherwise it is hidden, left out of the
**Result card** and not waited for.

**Parameters layout** (`ParametersLayoutAttribute`):
A UXML placing the fields of **Parameters** (`ParameterField`) among other elements, e.g. a foldout, some displayed only
while a bool of the parameters is true (`ParameterGroup`).

**Generation**:
One run of an **Analysis** over a time range, from Generate to a **Result** kept, or discarded when cancelled or
failed. The viewer runs it with a copy of the **Parameters** and their **Record queries**, one at a time, going on at
each frame it awaits; Cancel stops it there.

**Result** (`AnalysisModuleResult`):
What a **Generation** produced, with its time range and warnings. An empty one is kept, with a warning.

**Result card** (`ResultCard`):
What the analysis panel shows of a **Result**: what it was generated from, its outcome and its **Parameters**.

**Plot brick**:
A **Result** the viewer already shows and exports, so that an analysis only adds values: **Spatial values**.

**Spatial values** (`SpatialValues`):
A **Plot brick** of values at places, at the sample points of a **Sampler** (`HeatmapSamplePoints`): one value per
object, the object as a whole, or values over meshes. It holds its values only: a **Heatmap drawing** shows them.

**Projection heatmap** (`HeatmapProjection`):
Values projected onto the samples of receivers' meshes (see **Sampler**): its analysis replays the **Held frames** and
adds each one it wants from a **Point of view**, for an amount (e.g. the time the frame is held), as the Position and
Eye Gaze heatmaps do.

**Point of view**:
Where a **Projection heatmap** is added from at a **Held frame**, e.g. above the caster or at the eye gaze; none adds
nothing.

**Scene hit** (`SceneHit`, `SceneHits`):
The surface a **Point of view** sees at its centre in a **Replay**, as drawn, without colliders: the object, its
renderer (none for UI), the point, the face's normal and the distance. Whatever is drawn is hit, opaque or transparent,
the UI of the canvases in the scene too; not that of overlay canvases, drawn over the screen.

**Sampler** (`SurfaceSampler`, `ObjectSampler`):
Where a heatmap keeps its values on the mesh of one receiver, and what is done to values there: adding a **Point of
view**, drawing and exporting them. A grid over each triangle for a density (`TriangleGridSampler`), or the mesh's
vertices (`VertexSampler`). It holds no values: each **Result** keeps its own, one per sample. On whole objects, one
value per object (`ObjectSampler`), added to one object at a time, e.g. one more interaction: it needs no mesh and keeps
the values itself.

**Receiver geometry** (`RendererGeometry`):
A receiver's vertices as Unity draws them, with the matrix placing them in the world, both from the same native
source: a mesh renderer's mesh, a skinned mesh renderer's pose skinned on the GPU. Only renderers whose vertices stay
the same from frame to frame have one; a line, trail, particle or billboard renderer is warned of, never projected on.

**Granularity** (`EyeGazeGranularity`):
The sample points of the Eye Gaze heatmap's **Spatial values**: each object as a whole, or the samples of a
**Sampler**, mesh vertices or points over surfaces.

## Gaze

**Gaze over time** (`GazeOverTime`):
The eye gaze of a **Record** from one source, an XR camera and its gaze input actions: where it is at a time, or why
there is none. It sees what its XR camera draws, on the layers the camera draws, from the camera's near plane on. What
the centre of the gaze lands on at each frame is a **Scene hit**: the object the gaze visualizer names, the Eye Gaze
heatmap per object, a ray cast in the frame.

## Viewports

**Viewport** (`Viewport`):
A pane of the main window showing the **Replay**, with a camera of its own.

**View** (`IViewportView`):
What a **Viewport** shows instead of its plain render: a buffer, or a **Result**.

**Heatmap drawing** (`HeatmapDrawing`):
How a heatmap **View** draws **Spatial values** on the objects of the **Replay** its **Viewport** shows:
a whole object in the value of the nearest object up from it, a receiver's submeshes with materials of their own.

**Layer stack** (`ViewportLayers`):
The one order a **Viewport** draws over its render, on screen and in screenshots: the **View**'s layer,
**Annotations**, the **View**'s UI, the legend, the indicators.

**Annotations** (`Annotations`):
Lines, rings, images and labels a **Viewport** draws at points of the world, e.g. a trajectory or the eye gaze.

**Color scale** (`ColorScale`):
How a **View** turns values into colors: its color map, opacity and legend, saved with the layout.

## Extending

**Addon**:
A Unity package, or an assembly referencing `PLUME.Viewer`, that adds **Analyses** to a viewer built with it (see
`docs/adr/0001-addons-are-unity-packages.md`).
