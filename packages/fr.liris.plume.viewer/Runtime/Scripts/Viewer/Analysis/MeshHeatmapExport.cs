using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// Exports the values of a mesh heatmap, raw, whatever a viewport shows of them: one point cloud per receiver mesh,
    /// in an ASCII PLY file, straight into a folder, the files named after the result so that several share it.
    /// </summary>
    public static class MeshHeatmapExport
    {
        /// <summary><paramref name="name"/> made safe for a file name on every system: its runs of other characters
        /// than letters, digits, '-' and '.' as one '_', e.g. "Position Heatmap #2" as "Position_Heatmap_2".</summary>
        public static string SafeName(string name)
        {
            var safe = Regex.Replace(name ?? "", @"[^\w\-.]+", "_").Trim('_', '.');
            return safe.Length > 0 ? safe : "heatmap";
        }

        /// <summary>The file of each mesh of the result, in <paramref name="folder"/>, prefixed by
        /// <paramref name="resultName"/>.</summary>
        public static List<(MeshHeatmapValues Values, string Path)> Files(MeshHeatmapResult result, string folder,
            string resultName)
        {
            var prefix = SafeName(resultName);
            return result.MeshValues.Select(entry => (entry.Value, Path.Combine(folder,
                    $"{prefix}_{SafeName(entry.Value.Name ?? ((uint)entry.Key).ToString())}.ply")))
                .ToList();
        }

        /// <summary>How many of the files of the result would replace files already in <paramref name="folder"/>.
        /// </summary>
        public static int Existing(MeshHeatmapResult result, string folder, string resultName) =>
            Files(result, folder, resultName).Count(file => File.Exists(file.Path));

        /// <summary>Writes the values on each mesh of the result as a point cloud, replacing the files there.</summary>
        /// <returns>How many files were written.</returns>
        /// <exception cref="IOException">A file could not be written.</exception>
        public static int Write(MeshHeatmapResult result, string folder, string resultName)
        {
            var files = Files(result, folder, resultName);
            foreach (var (values, path) in files)
            {
                var points = values.ReadPoints();
                using var w = File.CreateText(path);
                w.WriteLine("ply");
                w.WriteLine("format ascii 1.0");
                w.WriteLine("element vertex " + points.Length);
                w.WriteLine("property float x");
                w.WriteLine("property float y");
                w.WriteLine("property float z");
                w.WriteLine("property float value");
                w.WriteLine("end_header");

                // The numbers have a dot whatever the culture.
                foreach (var (position, value) in points)
                    w.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0} {1} {2} {3}", position.x,
                        position.y, position.z, value));
            }

            return files.Count;
        }
    }
}
