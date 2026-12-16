<div align="center">
    <a href="https://github.com/liris-xr/PLUME">
        <picture>
            <source media="(prefers-color-scheme: dark)" srcset="assets/images/plume_viewer_dark.png">
            <source media="(prefers-color-scheme: light)" srcset="assets/images/plume_viewer_light.png">
            <img alt="PLUME banner." src="assets/images/plume_viewer_light.png" width="350">
        </picture>
    </a><br/><br/>
    <p>
        <a href="https://opensource.org/license/gpl-3-0"><img alt="License badge" src="https://img.shields.io/badge/license-GPLv3-blue.svg"/></a>
        <a href="https://discord.gg/c3evqEWMge"><img alt="Discord badge" src="https://img.shields.io/discord/1151165491767935107?logo=discord&logoColor=white&label=discord"/></a>
    </p>
</div>
<p align="center">
    Charles Javerliat, Sophie Villenave, Pierre Raimbaud, Guillaume Lavoué
    <br />
    <em>IEEE Conference on Virtual Reality and 3D User Interfaces (Journal Track)</em>
    <br />
    <a href="https://www.youtube.com/watch?v=_6krSw7fNqg"><strong>Video »</strong></a>&emsp;
    <a href="https://hal.science/hal-04488824"><strong>Paper »</strong></a>&emsp;
    <a href="https://liris-xr.github.io/PLUME/"><strong>Explore the docs »</strong></a>
    <br />
</p>

PLUME Viewer is a standalone application for viewing and analyzing PLUME record files generated with PLUME Recorder, independently of the Unity project. It offers analysis modules such as interactions analysis, 3D trajectories, in-context physiological signals tracks, position and eye gaze heatmaps. Heatmaps can be exported as point clouds with the scalar field embedded. PLUME Viewer is useful to review a recorded experiment, like you would a video in a media player, but you can explore the 3D scene. PLUME Viewer does not require the original Unity Project and only needs the record files and its associated asset bundle (built with PLUME Recorder).

https://github.com/liris-xr/PLUME-Viewer/assets/20073809/7c594d2a-f9cb-4759-8192-04b3e44d9200

## Getting Started

PLUME Viewer can be installed on Windows using the [latest release](https://www.github.com/liris-xr/PLUME-Viewer/releases/). Unzip the archive and launch the `PLUME-Viewer.exe` file. You will be prompted to select the record file and its associated asset bundle you want to replay. For more information, please refer to the [guide on how to replay a record](https://liris-xr.github.io/PLUME/viewer/replay/).

If you need more global information about PLUME, please refer to the [getting started guide](https://liris-xr.github.io/PLUME/get-started/).

## Documentation

The full documentation is available at [liris-xr.github.io/PLUME/](https://liris-xr.github.io/PLUME/). It includes a detailed description of the installation process, the file format specifications, the usage of the different tools, etc.

[![Button Docs]][Explore the docs]

## Writing an addon

An addon adds analyses to the viewer without editing it: a Unity package, or a folder with an assembly definition referencing `PLUME.Viewer`, built into a viewer ([why not a DLL loaded at run time](docs/adr/0001-addons-are-unity-packages.md)). The viewer finds every public analysis and gives it a panel, a Window ▸ Analysis entry, the time range, Generate and its results.

Start from the sample: in the Package Manager, select PLUME Viewer, then Samples ▸ Proximity per Object ▸ Import. It measures how long each object stays within reach of the head, in one C# file and an assembly definition. [GLOSSARY.md](GLOSSARY.md) names what you will meet.

An analysis is a plain class deriving from `Analysis<TParameters, TResult>`: `NewResult` makes its empty result, and `Fill` fills it, awaiting `parameters.Queries.HeldFrames(…)` to replay the record frame by frame over `parameters.Queries.TimeRange` (each frame with its `Time` and `Duration`, in seconds; `frame.Raycast(ray)` returns the first surface a ray hits in that frame as Unity draws it, without colliders, on every layer or those of an optional mask (`frame.Raycast(ray, layerMask)`), the UI of the canvases in the scene included, or null: a `SceneHit` with its `Object`, `Renderer` (null for UI), `Point`, `Normal` and `Distance`, each call waiting for the GPU; `frame.Hide(…)` leaves an object and its children out of that frame's projections, rays and gaze hits, e.g. a caster's own body), or ends it with `FailGeneration("…")`, a message for the user. The viewer runs it with a copy of the parameters: it shows the result as it fills, the progress and Cancel, and keeps how the run went (`Status`, `Progress`, `Error`).

### Fields you can use

An analysis' options are the public fields of its parameters, a class deriving from `AnalysisParameters`: the panel shows a field for each, in the order declared, labelled from its name (`XRCamera` → "XR camera") and starting at its initializer, and each result's card lists them. The panel already has the time range, Generate, its progress and Cancel. A result of values per object, built on `SpatialValues`, gets its value table, Copy and Export CSV on its card; another one gets them by overriding `TableOf`.

- `bool`, `int`, `float`, `double`, `string`, `Vector3`, an enum: Unity's fields; `Colormap`: a color map, shown by its gradient.
- `RecordedObject<T>`, `RecordedObject<T>[]`: objects of the record with a `T`, e.g. `Transform` or `Camera` (`GameObject` for any), chosen in a searchable list, picked in the viewport or dropped from the hierarchy; a frame finds them with `frame.ObjectOf(…)` and `frame.PoseOf(…)`. For a component type the viewer has no C# type of, `[RequiredComponents("XRBaseInteractor")]` on a `RecordedObject<GameObject>` offers only those with one of these recorded types (a type the record does not have, e.g. misspelt, shows "No XRBaseInteractr in this record").
- `RecordedObjectSet<T>`: all the objects with a `T`, only some, or all except some (`RecordedObjectSet<T>.All`, `RecordedObjectSet.Only(…)`, `RecordedObjectSet.AllExcept(…)`), chosen in a dropdown with a picker of the objects; `Contains(…)` tells whether an object is in it.
- `string[]`: marker labels of the record.
- A `RecordedObject<T>`, a `string` or an array left empty, or a set of only no object, disables Generate with "Choose the …", unless `[AllowEmpty]`, which shows "None" when empty.
- `[Header("Source")]`, `[Tooltip("…")]`, `[Range(0, 1)]` (a slider) and `[Unit("m")]` ("Reach (m)") describe a field. `[Hint("Head")]` chooses a default once the record is indexed: objects by name or GUID, else the first with `Tag = "MainCamera"`; an input action by the path it is bound to.
- `[RelevantIf(nameof(PerSurface))]`: the parameter counts only while that bool member (field or property, private allowed) is true; else it is hidden and left out of the card.
- `protected override void OnValidate()` holds the rules between parameters, called when the panel opens, after every edit and before each run: it may fix values, or reject one with `throw new ParameterException(nameof(Reach), "…")`, told under that field.
- `[ParametersLayout("my_layout")]` places the fields with a UXML in a Resources folder: `<plume:ParameterField name="Reach"/>` (with `xmlns:plume="PLUME.Viewer.Analysis"`) among Unity's elements, e.g. a `Foldout`; `<plume:ParameterGroup display-if="Advanced">` displays its content only while that bool member is true. An element named after a parameter is its field, e.g. an input action: `<PLUME.Viewer.Pickers.InputActionField label="Position action:" value-type="Vector3" name="PositionAction"/>`. Parameters it does not place come after it.
- A control of your own, e.g. `<PLUME.Viewer.Analysis.ResultPickerField name="result"/>` (a result of any analysis) or `<PLUME.Viewer.Gaze.EyeGazeFrameField name="gaze-frame"/>`: place it in the layout, find it by overriding `SetUpOptions`, and copy its value into a non-public field of the parameters in `RefreshOptions`.

## Contributing

Contributions are what make the open source community such an amazing place to learn, inspire, and create. Any contributions you make are **greatly appreciated**. You can [open an issue](https://github.com/liris-xr/PLUME-Recorder/issues) to report a bug, request a feature, or submit a pull request.

## Contact

Discord server **(Recommended)** <a href="https://discord.gg/c3evqEWMge">
            <img alt="Discord badge" src="https://img.shields.io/discord/1151165491767935107?logo=discord&logoColor=white&label=discord"/>
        </a>

Charles JAVERLIAT - charles.javerliat@gmail.com

Sophie VILLENAVE - sophie.villenave@ec-lyon.fr

## Citation
```
@article{javerliat_plume_2024,
	title = {{PLUME}: {Record}, {Replay}, {Analyze} and {Share} {User} {Behavior} in {6DoF} {XR} {Experiences}},
	url = {https://ieeexplore.ieee.org/document/10458415},
	doi = {10.1109/TVCG.2024.3372107},
	journal = {IEEE Transactions on Visualization and Computer Graphics},
	author = {Javerliat, Charles and Villenave, Sophie and Raimbaud, Pierre and Lavoué, Guillaume},
	year = {2024},
	note = {Conference Name: IEEE Transactions on Visualization and Computer Graphics},
	pages = {1--11}
}
```

[Button Docs]: https://img.shields.io/badge/Explore%20the%20docs-%E2%86%92-brightgreen
[Explore the docs]: https://liris-xr.github.io/PLUME/
