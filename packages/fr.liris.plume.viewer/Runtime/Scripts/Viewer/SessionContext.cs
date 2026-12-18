using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Sample.Unity.Settings;

namespace PLUME.Viewer
{
    /// <summary>
    /// The context of the session that the recorder wrote: what qualifies the data over time (the headset off, the
    /// application unfocused, a device's tracking lost, a recenter, the frame hitches, the haptic impulses), not shown for
    /// now, and the setup, shown with the record's information. Records without them have none.
    /// </summary>
    internal static class SessionContext
    {
        /// <summary>A labelled kind of event and its spans, in nanoseconds: a moment has an empty span.</summary>
        public sealed class Events
        {
            public readonly string Label;
            public readonly List<(ulong Start, ulong End)> Spans = new();

            public Events(string label) => Label = label;
        }

        // A frame this much longer than the display's period missed at least one refresh.
        private const double HitchFactor = 1.5;

        /// <summary>The events of the timestamped samples, by kind, in time order within a kind.</summary>
        /// <param name="samples">The record's samples, in time order.</param>
        /// <param name="end">The record's end, which ends the spans still open.</param>
        public static List<Events> Of(IEnumerable<RawSample> samples, ulong end)
        {
            var headsetOff = new Events("Headset off");
            var unfocused = new Events("Unfocused in the headset");
            var recenters = new Events("Recenter");
            var hitches = new Events("Frame hitches");
            var haptics = new Events("Haptic impulses");
            var trackingLost = new Dictionary<uint, Events>();
            var devices = new Dictionary<uint, InputDevice>();
            ulong? offSince = null, unfocusedSince = null;
            var lostSince = new Dictionary<uint, ulong>();
            XRSettingsUpdate lastSettings = null;
            var frameStats = new List<(ulong Time, FrameStats Stats, float RefreshRate)>();

            foreach (var sample in samples)
            {
                var time = sample.Timestamp;
                switch (sample.Payload)
                {
                    case SessionStateUpdate state:
                        Toggle(headsetOff, ref offSince, state is { HasUserPresent: true, UserPresent: false }, time);
                        Toggle(unfocused, ref unfocusedSince, state is { HasXrFocused: true, XrFocused: false }, time);
                        break;
                    case InputDevice device:
                        devices[device.Id] = device;
                        break;
                    case InputDeviceTrackingState tracking:
                    {
                        var lost = !(tracking.Position && tracking.Rotation);
                        var since = lostSince.TryGetValue(tracking.Device, out var start) ? start : (ulong?)null;
                        if (lost == since.HasValue)
                            break;
                        if (lost)
                        {
                            lostSince[tracking.Device] = time;
                            break;
                        }

                        TrackingLost(trackingLost, devices, tracking.Device).Spans.Add((since.Value, time));
                        lostSince.Remove(tracking.Device);
                        break;
                    }
                    case XRSettingsUpdate settings:
                        if (lastSettings != null && settings.TrackingOriginUpdates > lastSettings.TrackingOriginUpdates)
                            recenters.Spans.Add((time, time));
                        lastSettings = settings;
                        break;
                    case FrameStats stats:
                        frameStats.Add((time, stats, lastSettings?.DisplayRefreshRate ?? 0));
                        break;
                    case HapticImpulse impulse:
                        haptics.Spans.Add((time, time + (ulong)(impulse.Duration * 1e9)));
                        break;
                }
            }

            if (offSince is { } off)
                headsetOff.Spans.Add((off, end));
            if (unfocusedSince is { } unfocusedStart)
                unfocused.Spans.Add((unfocusedStart, end));
            foreach (var (device, since) in lostSince)
                TrackingLost(trackingLost, devices, device).Spans.Add((since, end));
            hitches.Spans.AddRange(Hitches(frameStats));

            return new[] { headsetOff, unfocused, recenters, hitches, haptics }
                .Concat(trackingLost.Values.OrderBy(e => e.Label, StringComparer.Ordinal))
                .Where(e => e.Spans.Count > 0).ToList();
        }

        private static void Toggle(Events events, ref ulong? since, bool on, ulong time)
        {
            if (on && since == null)
                since = time;
            else if (!on && since is { } start)
            {
                events.Spans.Add((start, time));
                since = null;
            }
        }

        private static Events TrackingLost(Dictionary<uint, Events> events, Dictionary<uint, InputDevice> devices,
            uint device)
        {
            if (!events.TryGetValue(device, out var lost))
            {
                var name = devices.TryGetValue(device, out var known)
                    ? known.Usages.FirstOrDefault() ?? known.Layout
                    : $"device {device}";
                events[device] = lost = new Events($"Tracking lost: {name}");
            }

            return lost;
        }

        // The seconds holding a frame that missed a refresh: longer than the display's period by HitchFactor, or than
        // the record's median frame time without a known refresh rate (e.g. no XR).
        private static IEnumerable<(ulong Start, ulong End)> Hitches(
            List<(ulong Time, FrameStats Stats, float RefreshRate)> frameStats)
        {
            if (frameStats.Count == 0)
                yield break;

            var means = frameStats.Select(s => s.Stats.FrameTimeMean).OrderBy(mean => mean).ToList();
            double median = means[means.Count / 2];
            for (var i = 0; i < frameStats.Count; i++)
            {
                var (time, stats, refreshRate) = frameStats[i];
                var period = refreshRate > 0 ? 1e6 / refreshRate : median;
                if (stats.FrameTimeMax > HitchFactor * period)
                    yield return (i > 0 ? frameStats[i - 1].Time : 0, time);
            }
        }

        /// <summary>
        /// The setup of the session, as label and value rows: when it started, the application, the system, the
        /// display, the XR setup and the Input System's settings, as first recorded. Only what the record has.
        /// </summary>
        public static List<(string Label, string Value)> Setup(RecordMetadata metadata, IEnumerable<RawSample> samples)
        {
            var rows = new List<(string Label, string Value)>();
            if (metadata?.StartTime != null)
                rows.Add(("Started", Started(metadata)));
            if (metadata?.Application is { } app)
                rows.Add(("Application", Join($"{app.ProductName} {app.Version}", app.Platform,
                    $"Unity {app.UnityVersion}", app.ScriptingBackend)));
            if (metadata?.System is { } system)
            {
                rows.Add(("System", Join(system.OperatingSystem, system.DeviceModel, system.Locale)));
                rows.Add(("Hardware", Join(system.ProcessorType, system.GraphicsDeviceName, system.GraphicsDeviceType,
                    system.SystemMemorySize > 0 ? $"{system.SystemMemorySize / 1024.0:0.#} GB RAM" : "")));
            }

            var payloads = samples.Select(sample => sample.Payload).ToList();
            if (payloads.OfType<ScreenUpdate>().FirstOrDefault() is { } screen)
                rows.Add(("Display", Join($"{screen.Width}×{screen.Height} at {screen.RefreshRate:0.##} Hz",
                    screen.WindowWidth > 0 ? $"window {screen.WindowWidth}×{screen.WindowHeight}" : "")));

            // The first XR settings while XR runs: once it stops, they are empty.
            if (payloads.OfType<XRSettingsUpdate>().FirstOrDefault() is { } xr)
            {
                rows.Add(("XR runtime", Join($"{xr.OpenxrRuntimeName} {xr.OpenxrRuntimeVersion}", xr.DisplaySubsystem,
                    xr.DisplayRefreshRate > 0 ? $"{xr.DisplayRefreshRate:0.##} Hz" : "")));
                rows.Add(("XR display", Join($"{xr.EyeTextureWidth}×{xr.EyeTextureHeight} per eye",
                    $"scale {xr.EyeTextureResolutionScale:0.##}", xr.StereoRenderingMode.ToString(),
                    $"tracking origin {xr.TrackingOriginMode}")));
                if (xr.BoundaryPoints.Count >= 3)
                    rows.Add(("Play area", PlayArea(xr)));
            }

            if (payloads.OfType<InputSystemSettingsUpdate>().FirstOrDefault() is { } input)
                rows.Add(("Input System", Join(input.UpdateMode.ToString(),
                    $"polling {input.PollingFrequency:0.##} Hz", $"background {input.BackgroundBehavior}")));
            rows.RemoveAll(row => row.Value == "");
            return rows;
        }

        // In the local time of the recording when the record has its offset from UTC, e.g. "2026-12-18 14:33:41
        // (UTC+01:00)".
        private static string Started(RecordMetadata metadata)
        {
            var start = metadata.StartTime.ToDateTime();
            if (!metadata.HasUtcOffset)
                return $"{start:yyyy-MM-dd HH:mm:ss} (UTC)";

            var offset = TimeSpan.FromMinutes(metadata.UtcOffset);
            var sign = offset < TimeSpan.Zero ? "-" : "+";
            return $"{start + offset:yyyy-MM-dd HH:mm:ss} (UTC{sign}{offset:hh\\:mm})";
        }

        // The extent of the boundary along X and Z, e.g. "2.0 × 3.0 m".
        private static string PlayArea(XRSettingsUpdate xr)
        {
            var xs = xr.BoundaryPoints.Select(p => p.X).ToList();
            var zs = xr.BoundaryPoints.Select(p => p.Z).ToList();
            return string.Format(CultureInfo.InvariantCulture, "{0:0.0} × {1:0.0} m", xs.Max() - xs.Min(),
                zs.Max() - zs.Min());
        }

        private static string Join(params string[] parts) =>
            string.Join(", ", parts.Select(part => part?.Trim()).Where(part => !string.IsNullOrEmpty(part)));
    }
}
