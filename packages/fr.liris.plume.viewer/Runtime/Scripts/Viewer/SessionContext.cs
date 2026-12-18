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
    /// The setup of the session that the recorder wrote, shown with the record's information. Records without it have
    /// none.
    /// </summary>
    internal static class SessionContext
    {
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
