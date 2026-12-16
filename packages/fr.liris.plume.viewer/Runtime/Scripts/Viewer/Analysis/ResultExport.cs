using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using PLUME.Viewer.Pickers;

namespace PLUME.Viewer
{
    /// <summary>
    /// Exports every data set of a result, raw, whatever a viewport shows of them, straight into a folder: each in its
    /// own files (see <see cref="DataSet.ExportFiles"/>), e.g. a CSV file of a table or of a path, or one point cloud
    /// per mesh of values over meshes in an ASCII PLY file. The files are named after the result and the data set, so
    /// that several results share the folder, e.g. "Eye Gaze 1_Gaze duration_Door_12.ply".
    /// </summary>
    public static class ResultExport
    {
        /// <summary>The file of each data set of the result, in <paramref name="folder"/>, prefixed by
        /// <paramref name="resultName"/>, and how to write it.</summary>
        /// <param name="nameOf">The name the hierarchy shows of an object, as the tables name it.</param>
        internal static List<(string Path, Action<string> Write)> Files(AnalysisResult result, string folder,
            string resultName, Func<Guid, string> nameOf)
        {
            var prefix = FileDialog.SafeName(resultName, "result");
            return result.DataSets.SelectMany(dataSet =>
                    dataSet.ExportFiles(nameOf).Select(file => (Path.Combine(folder,
                        $"{prefix}_{FileDialog.SafeName(dataSet.Name, "data")}{file.Suffix}"), file.Write)))
                .ToList();
        }

        /// <summary>How many of the files of the result would replace files already in <paramref name="folder"/>.
        /// </summary>
        public static int Existing(AnalysisResult result, string folder, string resultName, Func<Guid, string> nameOf) =>
            Files(result, folder, resultName, nameOf).Count(file => File.Exists(file.Path));

        /// <summary>Writes every data set of the result, replacing the files there.</summary>
        /// <returns>How many files were written.</returns>
        /// <exception cref="IOException">A file could not be written.</exception>
        public static int Write(AnalysisResult result, string folder, string resultName, Func<Guid, string> nameOf)
        {
            var files = Files(result, folder, resultName, nameOf);
            foreach (var (path, write) in files)
                write(path);
            return files.Count;
        }

        /// <summary>Writes the values on a mesh as a point cloud, in the mesh's space, replacing the file there.
        /// </summary>
        internal static void WritePointCloud(MeshHeatmapValues values, string path)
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
    }
}
