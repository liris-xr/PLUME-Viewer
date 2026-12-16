# Addons are Unity packages built into a viewer

## Context

Researchers add analyses and visualizers of their own to the viewer. An addon could be compiled into a viewer build, as a Unity
package or an assembly definition, or be a DLL that a released viewer loads at run time.

## Decision

An addon is a Unity package, or a folder with an assembly definition referencing `PLUME.Viewer`, built into a viewer.
The viewer finds its public analyses and visualizers by reflection over the loaded assemblies. Loading DLLs at run time is out:

- an analysis' layout (UXML), stylesheets (USS) and shaders would need asset bundles built for each Unity version and
  render pipeline;
- nothing keeps the viewer's binary interface stable, so a DLL built for one release breaks at the next;
- an IL2CPP build cannot load managed DLLs at all.

An analysis' options were UXML too, which a player build cannot import; they are now the public fields of its
parameters (`AnalysisParameters`), and a layout is optional.

## Consequences

- Using an addon means building a viewer with it; a released viewer runs only the built-in analyses.
- An addon compiles against the viewer's source: a change to its public interface fails the addon's build, not a user's
  session.
- If a build ever strips managed code (IL2CPP), the analyses, visualizers, their parameters and their results' data
  sets, found and read only by reflection, need `[Preserve]` or a `link.xml` keeping their types, constructors and
  public fields.
