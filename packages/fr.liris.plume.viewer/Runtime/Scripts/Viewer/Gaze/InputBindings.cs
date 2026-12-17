using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using PLUME.Sample.Unity;
using InputDevice = PLUME.Sample.Unity.InputDevice;

namespace PLUME.Viewer
{
    /// <summary>
    /// Which controls an input action of a record reads, as its bindings name them and as the record tells the controls
    /// it is bound to: what the gaze resolver judges a source by (see <see cref="EyeGazeSourceResolver"/>), and the
    /// pickers suggest an action by.
    /// </summary>
    internal static class InputBindings
    {
        // The parts of the fallback composites of the XR Interaction Toolkit, in the order they are read.
        private static readonly string[] FallbackParts = { "first", "second", "third" };

        // e.g. "<XRController>{LeftHand}/devicePosition"; not a composite's name, nor a path by device name or usage.
        private static readonly Regex ControlPath = new(@"^<([^>]+)>((?:\{[^}]+\})*)/(.+)$");

        /// <summary>
        /// The controls whose values an action reads, of those it is bound to: as a fallback composite of the XR
        /// Interaction Toolkit, the controls of its first part bound to one, even untracked, a fallback
        /// (<paramref name="isFallback"/>) past the first part; else all of them.
        /// </summary>
        public static List<InputActionControl> SourceControls(InputActionControls controls, out bool isFallback)
        {
            for (var i = 0; i < FallbackParts.Length; i++)
            {
                var part = controls.Controls.Where(c => c.Part == FallbackParts[i]).ToList();
                if (part.Count == 0)
                    continue;
                isFallback = i > 0;
                return part;
            }

            isFallback = false;
            return controls.Controls.ToList();
        }

        /// <summary>
        /// Whether an action reads the control at a path, as a binding names it, e.g. "&lt;XRHMD&gt;/centerEyePosition"
        /// or "&lt;XRController&gt;{LeftHand}/devicePosition": a control of this name, on a device of this layout or
        /// of one based on it, with these usages. When the record tells the controls the action is bound to, and
        /// their devices, they decide as the ground truth: every control it reads (see <see cref="SourceControls"/>)
        /// must be such a one. Else its bindings do: one of them must name it (see <see cref="IsBoundTo"/>).
        /// </summary>
        /// <param name="bindingPaths">The action's binding paths, as recorded.</param>
        /// <param name="controls">The controls it is bound to at the time, or null when not recorded.</param>
        /// <param name="devices">The record's devices, by id.</param>
        public static bool Reads(string path, IEnumerable<string> bindingPaths, InputActionControls controls,
            IReadOnlyDictionary<uint, InputDevice> devices)
        {
            var source = controls == null ? null : SourceControls(controls, out _);
            if (source == null || !source.All(c => devices.ContainsKey(c.Device)) || ParsePath(path) is not { } named)
                return IsBoundTo(path, bindingPaths, devices.Values);

            return source.Count > 0 && source.All(control =>
            {
                var device = devices[control.Device];
                // The device's name, e.g. "/OculusHMD", then the control's path on it.
                var onDevice = control.Path.IndexOf('/', 1);
                return onDevice > 0 && IsBasedOn(device, named.Layout) &&
                       named.Usages.All(usage => device.Usages.Contains(usage, StringComparer.OrdinalIgnoreCase)) &&
                       string.Equals(control.Path.Substring(onDevice + 1), named.Control,
                           StringComparison.OrdinalIgnoreCase);
            });
        }

        /// <summary>
        /// Whether one of these bindings, an alternative or a composite's part, names the control at a path (see
        /// <see cref="Reads"/>): the same control, with the path's usages at least, on the path's layout or on one
        /// that a recorded device of it is based on, e.g. "&lt;OculusTouchController&gt;{LeftHand}/devicePosition"
        /// for "&lt;XRController&gt;{LeftHand}/devicePosition". A binding names a control the action may read, not
        /// one it reads: its device may be missing, or a binding before it be read instead.
        /// </summary>
        /// <param name="devices">The record's devices, telling the layouts their layouts are based on.</param>
        public static bool IsBoundTo(string path, IEnumerable<string> bindingPaths, IEnumerable<InputDevice> devices)
        {
            if (ParsePath(path) is not { } named)
                return false;

            var deviceList = devices.ToList();
            return bindingPaths.Any(binding =>
                ParsePath(binding) is { } bound &&
                string.Equals(bound.Control, named.Control, StringComparison.OrdinalIgnoreCase) &&
                named.Usages.All(usage => bound.Usages.Contains(usage, StringComparer.OrdinalIgnoreCase)) &&
                (string.Equals(bound.Layout, named.Layout, StringComparison.OrdinalIgnoreCase) ||
                 deviceList.Any(device =>
                     string.Equals(device.Layout, bound.Layout, StringComparison.OrdinalIgnoreCase) &&
                     IsBasedOn(device, named.Layout))));
        }

        /// <summary>Whether a device's layout is this one or based on it, e.g. an OpenXR headset's on "XRHMD".
        /// </summary>
        public static bool IsBasedOn(InputDevice device, string layout) =>
            string.Equals(device.Layout, layout, StringComparison.OrdinalIgnoreCase) ||
            device.BaseLayouts.Contains(layout, StringComparer.OrdinalIgnoreCase);

        // The layout, usages and control that a binding path names, or null when it names no layout's control.
        private static (string Layout, string[] Usages, string Control)? ParsePath(string path)
        {
            var match = ControlPath.Match(path ?? "");
            if (!match.Success)
                return null;
            var usages = match.Groups[2].Value.Split(new[] { '{', '}' }, StringSplitOptions.RemoveEmptyEntries);
            return (match.Groups[1].Value, usages, match.Groups[3].Value);
        }
    }
}
