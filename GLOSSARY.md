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
The record keeps nanoseconds: an addon sees seconds only, e.g. of its markers (`Record.Markers`).

**Frame** (`Frame`):
A frame of the record as an **Analysis** replays it (`Record.ReplayFramesAsync`), at its time, with the seconds it
holds in a **Time range**, until the next frame (`Duration`). The range's start holds the last frame before it. It finds
the objects replayed then (`Find`), picks along rays (`Pick`), each hitting a **Pick hit** or nothing, locates
**Surface points** as the surfaces are then (`Locate`), and can hide
objects (`Hide`): they and their children are left out of its **Projections**, **Regions**, rays and gaze hits in that
frame only, neither blocking nor receiving, e.g. a caster's body, or the objects the Position and Eye Gaze heatmaps
ignore ("Ignored"). Valid only during its iteration.

**Recorded object** (`RecordedObject<T>`):
A GameObject of the recorded scene with a T, e.g. a `Transform` or a `Camera`, by its record identifier: how the
addon interface names an object, in **Parameters** (their picker offering only the objects with a T), **Frames**,
**Pick hits** and **Spatial values**. Empty for none (`IsEmpty`).

**Recorded object set** (`RecordedObjectSet<T>`):
The **Recorded objects** with a T a parameter counts: all of them, only some, or all except some.

**Record queries** (`RecordQueries`):
What a **Generation** asks of the record, behind its **Analysis**' `Record`: the replay of its **Frames**, the objects
missing from them. The viewer makes one per generation; each **Frame** it replays carries it, which is how values are
added through a **Projection** or a **Region** in that frame.

## Analyses

**Analysis** (`Analysis`):
One measure over a time range, declared in one plain class: its title, **Parameters**, result and card. It computes:
`Generate` makes a **Result** from **Parameters**, of the **Record** open (`Record`), which is not a parameter. The viewer does the rest, and keeps the state of its last
**Generation**: its status (generating, done, failed, cancelled), progress and error.

**Parameters** (`AnalysisParameters`):
Every value a **Generation** of an **Analysis** depends on, as the public fields of a class: its panel shows a field for
each, made from the field's type, name, initializer and attributes, and the **Result card** a row. The rules between
them are its `OnValidate`.

**Relevant parameter** (`RelevantIfAttribute`):
A parameter that counts only while a bool of its **Parameters** is true; otherwise it is hidden, left out of the
**Result card** and not waited for.

**Optional parameter group** (an `AnalysisParameters` field with `[AllowEmpty]`):
A group of **Parameters** within others, in a section of its own, switched on and off by a checkbox in its title: null
while off, its values kept for when it is on again. Without `[AllowEmpty]`, the group is always on.

**Parameters layout** (`ParametersLayoutAttribute`):
A UXML placing the fields of **Parameters** (`ParameterField`) among other elements, e.g. a foldout, some displayed only
while a bool of the parameters is true (`ParameterGroup`).

**Generation**:
One run of an **Analysis** over a time range, from Generate to a **Result** kept, or discarded when cancelled or
failed. The viewer runs it with a copy of the **Parameters** and their **Record queries**, one at a time, going on at
each frame it awaits; Cancel stops it there.

**Result** (`AnalysisResult`):
What a **Generation** produced: its data sets in public readonly fields, each labelled by its field's name and unit
(`[Unit]`), with its time range and warnings. Complete once `Generate` returns it. Every data set is shown, on its card
and in the viewports, and exported. An empty one, all its data sets without a value, is kept, with a warning.

**Result card** (`ResultCard`):
What the analysis panel shows of a **Result**: what it was generated from, its outcome and its **Parameters**.

**Plot brick** (`DataSet`):
A data set the viewer already shows and exports, so that an analysis only adds values: **Spatial values**, a table
(`ValueTable`), or a path over time (`PathOverTime`), positions at times drawn as lines colored by time.

**Spatial values** (`SpatialValues`):
A **Plot brick** of values at places, kept by a **Sampler** on each receiver: one value per object, the object as a
whole, or values over meshes, plain numbers in the unit of what is added, possibly negative. Both kinds take the same
operations and reductions (max, sum, mean, percentile, count above). Filled through **Projections** and **Regions** in
a **Frame**, by an **Amount formula**. It holds its values only: a **Heatmap drawing** shows them.

**Projection** (`Projection`):
Where **Spatial values** are added from in a **Frame**, geometry only: an origin, a direction, an up and a perspective
or orthographic frustum, e.g. above the caster or along the eye gaze. The first visible surfaces it reaches get the
amount, everything replayed blocking it.

**Region** (`Region`):
A part of space **Spatial values** are added to in a **Frame**, walls not blocking: a sphere, a box or an object.

**Amount formula** (`SymbolicFormula`):
What a **Projection** or a **Region** adds at each sample, a number or a formula of the sample (its world position,
normal, position through the projection, depth), recorded once and evaluated on the GPU, e.g. the seconds the frame is
held times a Gaussian falloff from the centre (`Falloff.Gaussian`).

**Visibility buffer** (`VisibilityBuffer`):
What a point of view sees of a **Replay**, as drawn, without colliders: for each texel, the depth, the id and the
normal of the surface seen. One rule set for every view of the scene that is not Unity's own render (projections, picks,
the gaze, the viewports' picking and redraws): the renderers drawn, at the level of detail shown, the terrains and the UI
of the canvases in the scene, not that of overlay canvases, drawn over the screen; never what is hidden.

**Pick hit** (`PickHit`):
The surface a ray sees first in a **Visibility buffer**: the object, its renderer (none for a terrain or UI), the point,
the face's normal and the distance, and on a mesh, the **Surface point** hit. Whatever is drawn is hit, opaque or
transparent.

**Mesh sample** (`MeshSample`):
A point on a mesh: a triangle and barycentric coordinates in it, in Unity's convention (`RaycastHit.triangleIndex`,
`barycentricCoordinate`), 8 bytes.

**Surface point** (`SurfacePoint`):
A **Mesh sample** of a mesh renderer or a skinned mesh renderer, as a **Pick hit** gives it: a **Frame** locates it on the
surface as it is then (`Locate`), where it moved or deformed to, e.g. on a skinned hand; nowhere once its renderer or
triangle is gone.

**Sampler** (`SurfaceSampler`, `ObjectSampler`):
Where a heatmap keeps its values on the mesh of one receiver, and what is done to values there: adding through a
**Projection** or a **Region**, baking them for display and exporting them. A grid over each triangle for a density (`TriangleGridSampler`), blue noise
no closer than a spacing in metres, sampled on the GPU, other points each time (`PoissonDiskSampler`), or the mesh's
vertices (`VertexSampler`). It holds no values: each **Result** keeps its own, one per sample. Results combine point by
point only at the same samples: those made with the same sampler, or Poisson disk samples of the same spacing, which are
shared per receiver mesh and spacing while a result holds them, freed with the last. Comparing results of different
records would need one resampled at the other's samples (not implemented). On whole objects, one
value per object (`ObjectSampler`), added to one object at a time, e.g. one more interaction: it needs no mesh and keeps
the values itself.

**Receiver geometry** (`RendererGeometry`):
A receiver's vertices as Unity draws them, with the matrix placing them in the world, both from the same native
source: a mesh renderer's mesh, a skinned mesh renderer's pose skinned on the GPU. Only renderers whose vertices stay
the same from frame to frame have one; a line, trail, particle or billboard renderer is warned of, never projected on.

**Granularity** (`EyeGazeGranularity`):
The sample points of the Eye Gaze heatmap's **Spatial values**: each object as a whole, or the samples of a
**Sampler**, mesh vertices or points over surfaces; its gaze duration, or with Fixations its fixation time.

## Gaze

**Gaze source** (`GazeSource`):
The eye gaze of one person in a **Record**, from one sensor, an XR camera and its gaze input actions, as a parameter the
viewer fills and shares with every gaze panel that reads it. A record may hold several: one per person, or a headset's
eye tracker and a separate sensor. Its frame, the space its poses are given in, holds for the whole record; only
whether a sample is usable varies over time. Each one: where it is at a frame, and the samples a frame holds at the eye
tracker's rate. It sees what its XR camera draws, on the layers the camera draws, from the camera's near plane
on, but not the objects attached to the camera at that frame (its children: a vignette, a fade quad, a head-locked
HUD), which move with the eye: they neither catch nor block the gaze, unless the user asks for them on the source.
What the centre of the gaze lands on is a **Pick hit**: the object the gaze visualizer names, the Eye Gaze heatmap
per object.

**Gaze reading** (`GazeReading`):
How a **Gaze source** is read, decided once for its whole record: no gaze, its frame recorded, a frame needed then
chosen by the user, or the head pose needing the user's OK then accepted; and why, e.g. OpenXR eye gaze in the rig's
tracking space. The user's choice is the source's (`GazeChoices`): it follows the source into every panel reading it. A
sample unusable at its moment, e.g. while tracking is lost or right after a recenter, is left out; the frame holds.

**Saccade**:
Gaze samples in a row whose eye turns in the head faster than 70°/s (I-VDT, Komogortsev and Karpov 2013), its velocity
the slope of the line fitted to the gaze's direction in the head over 30 ms around each sample (a Savitzky-Golay filter),
two samples at least: neither a **Gaze fixation** nor a **Smooth pursuit**, whatever the world does.

**Gaze fixation** (`GazeFixation`):
Gaze samples in a row that stay on one spot of what they hit, the spot kept from the first **Surface point** hit, in the
frame of its object (surface-anchored I-DT), or where the object is when the point cannot be located: within 1° of the
gaze from the eye, lasting at least 100 ms, not moving over what it looks at as a **Smooth pursuit**. Following a spot of
a moving or deforming object, or holding a spot while the head turns, is one gaze fixation. A **Saccade** leaves the
spot, so the dispersion bounds it, to the sample. Found, with smooth pursuits and saccades, by one detector
(`GazeFixationDetector`, I-VDT) by the rules of one group of parameters (`FixationParameters`, an **Optional parameter
group** of the Eye Gaze heatmap), each kept on its object's surface: the Eye Gaze heatmap with Fixations counts each
fixation's time at its spot, and the fixations per object; the **Scanpath** lists them in order.

**Smooth pursuit** (`SmoothPursuit`):
Gaze samples in a row, neither in a **Gaze fixation** nor in a **Saccade**, lasting at least 100 ms, whose gaze moves
over what it looks at steadily at 2 to 30°/s, its speed at least 3 times its uncertainty from the eye tracker's noise:
the eye following something moving over a surface, not a spot of a moving object, which is a fixation. Its motion is
measured from the eye against where the gaze landed, re-placed as what it landed on is now. Its path is the points it
landed on, kept on their surfaces like a fixation's spot.

**Gaze event** (`GazeEvent`, `GazeEvents`):
A **Gaze fixation** or a **Smooth pursuit**: a start, an end, what most of its samples hit and its name. The detector
finds the gaze events of a time range as one list in the order they came, with the noise of the gaze it adapted to, the
dispersion it held fixations within, and the warning when that is wider than asked.

**Anchored spot** (`AnchoredSpot`):
Where the gaze landed, kept on what it landed on, placed in any **Frame** by one rule: on its object's **Surface point**
as the surface moves and deforms, else where the object is, nowhere while the object is gone; static in the world on
unidentified geometry or a spot in the world; on the sky, a direction, at infinity from any eye. A **Gaze fixation**'s
spot, a **Smooth pursuit**'s path, and the detector's last landing on each thing are anchored spots.

**Scanpath** (`ScanpathAnalysis`, `Scanpath`):
The **Gaze fixations** and **Smooth pursuits** of a time range in the order they came, with the saccade to each: an
analysis whose **Result** is their table, drawn by the Scanpath visualizer as discs, pursuit paths and saccades where
the surfaces are at the replayed time.

## Viewports

**Viewport** (`Viewport`):
A pane of the main window showing the **Replay**, with a camera of its own.

**View** (`IViewportView`):
What a **Viewport** shows besides its plain render: a buffer, chosen in its View field instead of the render; or a
**Result**'s data set, or a **Data visualizer** drawing it, stacked in an **Analysis layer** over the render.

**View stack** (`ViewportLayerStack`):
What a **Viewport** shows, from the bottom: the visible **Views** of the **Analysis layer** chosen over its render, or
the buffer chosen alone. Each view is isolated from the others, its display settings kept while it is hidden. The stack
alone decides which view hides the render (its image covering it at full opacity): nothing under it is drawn nor
updated, the camera's render included.

**Analysis layer** (`AnalysisLayer`, `AnalysisLayers`):
A named stack of **Views** of **Results**, of any analyses, e.g. an eye gaze heatmap under its **Scanpath**, each
shown or hidden, drawn from the bottom one up; a view is once in a layer, in as many layers as wanted. A **Viewport**
draws one, chosen in its Analysis Layer field, over its render only, never over a buffer: below the top view covering
the render at full opacity, nothing is drawn nor updated. Made and edited in the Layers panel; after Generate, a
result's first view is added to the layers the user ticks, or to a new one named after it, or the result is
discarded (`AddToLayersDialog`), unless the user chose to always add it to a new layer (`AfterGenerate`). Layers last
the session, as the results: a result deleted leaves every layer.

**Result placement** (`ResultPlacement`):
Where a **Result**'s views go as the user adds them to **Analysis layers**: on top of the layers chosen and of a new
one if named, then shown by the first **Viewport** showing its render and no layer, unless one shows them already;
with the After Generate preference, kept between sessions. Deleting a result (`AnalysisResults.Delete`) closes its
**Data visualizers** and takes its views out of every layer.

**Heatmap drawing** (`HeatmapDrawing`):
How heatmap **Views** draw **Spatial values** on the objects of the **Replay** their **Viewport** shows:
a whole object in the value of the nearest object up from it, a receiver's submeshes with materials of their own
reading its **Mesh color texture**. One per set shown, shared by its views and released with the last.

**Mesh color texture** (`MeshColorLayout`):
A receiver's values baked for display, whatever its **Sampler**: a patch of texels per triangle and per level in one
texture (Yuksel's Mesh Color Textures), found from the triangle drawn and the point's place in it, never from the mesh's
UVs, so that the display is a filtered texture read, smooth and without seams: resolutions are powers of two, and
the triangles sharing a side or corner hold the same values there, the mean of theirs, at the lower of their
resolutions. Values are stored divided by their largest magnitude, any range in 16 bits. The grid is copied, Poisson
points blended with those nearby facing the same way. Baked when shown, again when the values change; exports and statistics
read the values, never the texture. Values at the vertices, and points on a mesh with more triangles than texels, are
drawn at the vertices instead.

**Draw order** (`ViewportLayers`):
The one order a **Viewport** draws over its render, on screen and in screenshots: the **Views**' images, each mixed
over the one below it, **Annotations**, the **Views**' UI, their legends, the indicators.

**Annotations** (`Annotations`):
Lines, rings, images and labels a **Viewport** draws at points of the world, e.g. a trajectory or the eye gaze.

**Hidden objects** (`HiddenObjects`):
The objects the **Viewports** leave out of their renders and picks, owned by the player: those the user hid by the
eye of their row in the hierarchy, and those each **Visualizer** on hides from them (`Frame.HideInViewports`). The
replay, the inspector and the analyses still see them. Not to be confused with an object hidden in one frame
(`Frame.Hide`), which only that frame's projections and picks see through.

**Visualizer** (`Visualizer`):
A live display of the **Replay** at its current frame, drawn in every **Viewport** as a layer: a plain class the viewer
finds and lists in the Visualizers panel, with options made as **Parameters** are (`Visualizer<TParameters>`), drawing
lines, points, labels, rings and meshes (`Drawing`), e.g. the eye gaze.

**Data visualizer** (`Visualizer<TParameters, TData>`):
A **Visualizer** of a **Result**'s data, e.g. the **Scanpath**, drawn with the replay's frames: one is opened with each
result of its type, or holding a data set of it, as a **View** an **Analysis layer** stacks, drawn only in the
**Viewports** showing it, running while one does, its options in their settings; it closes with the result.

**Color scale** (`ColorScale`):
How a **View** turns values into colors: its color map, opacity and legend, saved with the layout. Heatmaps with the
same link share one auto range, to compare results in the same colors; a diverging color map centres it on 0.

## Extending

**Addon**:
A Unity package, or an assembly referencing `PLUME.Viewer`, that adds **Analyses** and **Visualizers** to a viewer
built with it (see
`docs/adr/0001-addons-are-unity-packages.md`).
