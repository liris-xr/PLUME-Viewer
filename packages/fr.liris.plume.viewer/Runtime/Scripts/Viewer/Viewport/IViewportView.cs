using System;
using System.Collections.Generic;
using PLUME.Viewer.Visualizers;
using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>
    /// What a viewport can show besides its render (RGB, which is no view): a buffer, or an analysis' result. Listed by
    /// <see cref="ViewportViews"/>, chosen in a viewport's View field.
    /// </summary>
    public interface IViewportView
    {
        /// <summary>Stable, saved with the layout, e.g. "buffer/Depth".</summary>
        string Id { get; }

        /// <summary>As the View field lists it, e.g. "Depth" or "Position Heatmap #2".</summary>
        string Name { get; }

        /// <summary>The group the View field lists it under, see <see cref="ViewportViews.Buffers"/> and
        /// <see cref="ViewportViews.Analysis"/>.</summary>
        string Category { get; }

        /// <summary>What it shows, in full, for the tooltip of a viewport's tab, e.g. "Position Heatmap 3 · Main → PB
        /// Ground · 0:00–0:19.7"; its <see cref="Name"/> when that says it all, e.g. "Depth".</summary>
        string Caption { get; }

        /// <summary>What to know of what it shows, e.g. why a heatmap is empty, saved with its screenshots; empty for
        /// none.</summary>
        IReadOnlyList<string> Warnings { get; }

        /// <summary>Starts showing the view in one viewport, until the instance is disposed.</summary>
        /// <param name="slots">Where it shows: cleared by the viewport once it is hidden, even if it threw.</param>
        /// <param name="savedState">What <see cref="IViewportViewInstance.SaveState"/> returned, or null.</param>
        IViewportViewInstance Show(ViewportSlots slots, string savedState);
    }

    /// <summary>A view shown in one viewport: its display state is its own, never shared with other viewports.</summary>
    public interface IViewportViewInstance : IDisposable
    {
        /// <summary>On the main thread, before the viewport's camera renders, only while the viewport is visible. A
        /// seek is a jump of <see cref="ViewportFrame.TimeNs"/>.</summary>
        void Update(in ViewportFrame frame);

        /// <summary>Its display settings, restored by <see cref="IViewportView.Show"/>.</summary>
        string SaveState();
    }

    /// <summary>A view whose data can be exported, e.g. to an EXR file, rather than its colors only.</summary>
    public interface IRawExport
    {
        /// <summary>Why <see cref="ReadRaw"/> can't read the data now, null when it can.</summary>
        string RawUnavailability { get; }

        /// <summary>Reads the data a frame or so later, without stalling; given to <paramref name="failed"/> instead
        /// when it fails.</summary>
        void ReadRaw(Action<RawView> read, Action<string> failed);
    }

    /// <summary>What a view needs of the frame its viewport is about to render.</summary>
    public readonly struct ViewportFrame
    {
        /// <summary>The viewport's camera; null in tests.</summary>
        public Camera Camera { get; }

        /// <summary>The replayed time, in nanoseconds.</summary>
        public ulong TimeNs { get; }

        /// <summary>The size of the viewport's render, in pixels.</summary>
        public Vector2Int Size { get; }

        /// <summary>Changes whenever the replay may have changed, see
        /// <see cref="Player.PlayerContext.SamplesVersion"/>.</summary>
        public int ReplayVersion { get; }

        /// <summary>The replay the viewport shows, whose objects a view draws; null in tests.</summary>
        public Player.PlayerContext Replay { get; }

        /// <summary>The pointer over the render, in its viewport coordinates, (0, 0) at bottom left; null when not
        /// over it.</summary>
        public Vector2? Pointer { get; }

        public ViewportFrame(Camera camera, ulong timeNs, Vector2Int size, int replayVersion, Vector2? pointer,
            Player.PlayerContext replay = null)
        {
            Camera = camera;
            TimeNs = timeNs;
            Size = size;
            ReplayVersion = replayVersion;
            Pointer = pointer;
            Replay = replay;
        }
    }

    /// <summary>How far the data a view shows is generated, which the viewport shows with a way to cancel it.</summary>
    public readonly struct ViewportProgress
    {
        /// <summary>From 0 to 1.</summary>
        public float Value { get; }

        /// <summary>Stops generating, which removes the view.</summary>
        public Action Cancel { get; }

        public ViewportProgress(float value, Action cancel)
        {
            Value = value;
            Cancel = cancel;
        }
    }

    /// <summary>What a <see cref="ToolbarControlSpec"/> edits.</summary>
    public enum ToolbarControlKind
    {
        Numeric,
        Toggle
    }

    /// <summary>
    /// The one control a view shows in its viewport's toolbar, as data: the viewport draws it, the same for every
    /// view, and moves it into the settings popover when it is narrow. A toggle's value is 1 when on, 0 when off.
    /// </summary>
    public readonly struct ToolbarControlSpec
    {
        public string Label { get; }
        public ToolbarControlKind Kind { get; }

        /// <summary>The range a numeric value is clamped to.</summary>
        public float Min { get; }

        public float Max { get; }

        /// <summary>Of a numeric value, e.g. "m"; empty for none.</summary>
        public string Unit { get; }

        public float Value { get; }

        /// <summary>Called with the value the user set, clamped to the range.</summary>
        public Action<float> Changed { get; }

        private ToolbarControlSpec(string label, ToolbarControlKind kind, float min, float max, string unit,
            float value, Action<float> changed)
        {
            Label = label;
            Kind = kind;
            Min = min;
            Max = max;
            Unit = unit;
            Value = value;
            Changed = changed;
        }

        public static ToolbarControlSpec Numeric(string label, float min, float max, string unit, float value,
            Action<float> changed) =>
            new(label, ToolbarControlKind.Numeric, min, max, unit, value, changed);

        public static ToolbarControlSpec Toggle(string label, bool value, Action<bool> changed) =>
            new(label, ToolbarControlKind.Toggle, 0, 1, "", value ? 1 : 0, v => changed(v != 0));
    }

    /// <summary>A legend the viewport draws in its corner for a view, e.g. "Depth 0.4 m [gradient] 7.8 m".</summary>
    public readonly struct LegendSpec
    {
        /// <summary>What the colors show, e.g. "Depth".</summary>
        public string Title { get; }

        /// <summary>The colors from <see cref="Min"/> to <see cref="Max"/>, in a texture one texel high.</summary>
        public Texture2D Gradient { get; }

        public float Min { get; }
        public float Max { get; }

        /// <summary>Of the values, e.g. "m"; empty for counts.</summary>
        public string Unit { get; }

        /// <summary>Values marked under the bar, each at its position along it, 0 at <see cref="Min"/>; or null.
        /// </summary>
        public IReadOnlyList<(float Position, float Value)> Ticks { get; }

        /// <summary>Whether values above <see cref="Max"/> are shown in its color, marked ▲ by it.</summary>
        public bool ClipsAbove { get; }

        public LegendSpec(string title, Texture2D gradient, float min, float max, string unit,
            IReadOnlyList<(float Position, float Value)> ticks = null, bool clipsAbove = false)
        {
            Title = title;
            Gradient = gradient;
            Min = min;
            Max = max;
            Unit = unit;
            Ticks = ticks;
            ClipsAbove = clipsAbove;
        }
    }
}
