using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>
    /// The user's choice of how to read each gaze source of a record that doesn't tell it (see
    /// <see cref="GazeReading.With"/>): the frame chosen, or the head pose accepted; and whether the objects on its XR
    /// camera catch the gaze (see <see cref="GazeSource.CameraObjectsSeen"/>). Kept per source, by its XR camera
    /// and actions, so that a choice made in one panel follows the source into every panel reading it, whatever the
    /// others read. A result keeps the source it was generated with. Kept with the record file too (see
    /// <see cref="Load"/>), for the record opened again to be read as it was.
    /// </summary>
    internal static class GazeChoices
    {
        private static readonly ConditionalWeakTable<Record, Choices> PerRecord = new();

        /// <summary>Changes whenever a choice is made or the choices of a record are loaded, e.g. for the fields
        /// showing them to read them again only then.</summary>
        public static int Version { get; private set; }

        /// <summary>
        /// Reads the choices kept for the record file at <paramref name="recordPath"/>, and keeps the choices made
        /// from now on with it: in "record.plm.viewer.json" next to it, or else, the folder being read-only, in the
        /// viewer's data folder. A file missing or unreadable is no choice.
        /// </summary>
        public static void Load(Record record, string recordPath)
        {
            var choices = new Choices
            {
                Files = new[]
                {
                    recordPath + ".viewer.json",
                    Path.Combine(Application.persistentDataPath, "GazeChoices", Hash(Path.GetFullPath(recordPath)) +
                                                                                ".json")
                }
            };
            PerRecord.Remove(record);
            PerRecord.Add(record, choices);
            Version++;

            var file = choices.Files.FirstOrDefault(File.Exists);
            if (file == null)
                return;

            try
            {
                var saved = JsonUtility.FromJson<SavedChoices>(File.ReadAllText(file))?.sources ?? new();
                foreach (var source in saved)
                    choices.PerSource[(Guid.Parse(source.camera), source.position, source.rotation)] =
                        (source.frame < 0 ? null : (EyeGazeCoordinateSystem?)source.frame, source.headPoseAccepted,
                            source.cameraObjectsSeen);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                          or FormatException)
            {
                Debug.LogWarning($"The gaze choices kept in {file} could not be read, and are chosen anew: {e.Message}");
                choices.PerSource.Clear();
            }
        }

        /// <summary>The choice made for a source of the record, none by default.</summary>
        public static (EyeGazeCoordinateSystem? Frame, bool HeadPoseAccepted, bool CameraObjectsSeen) Of(Record record,
            (Guid Camera, string Position, string Rotation) source) =>
            PerRecord.GetValue(record, _ => new()).PerSource.GetValueOrDefault(source);

        /// <summary>Makes the choice for a source of the record, kept with its file once loaded (see
        /// <see cref="Load"/>).</summary>
        public static void Set(Record record, (Guid Camera, string Position, string Rotation) source,
            (EyeGazeCoordinateSystem? Frame, bool HeadPoseAccepted, bool CameraObjectsSeen) choice)
        {
            var choices = PerRecord.GetValue(record, _ => new());
            choices.PerSource[source] = choice;
            Version++;
            if (choices.Files != null)
                Save(choices);
        }

        // Next to the record, else in the viewer's data folder: the choice stays made for this session either way.
        private static void Save(Choices choices)
        {
            var json = JsonUtility.ToJson(new SavedChoices
            {
                sources = choices.PerSource.Select(entry => new SavedChoice
                {
                    camera = entry.Key.Camera.ToString("N"), position = entry.Key.Position,
                    rotation = entry.Key.Rotation, frame = entry.Value.Frame is { } frame ? (int)frame : -1,
                    headPoseAccepted = entry.Value.HeadPoseAccepted, cameraObjectsSeen = entry.Value.CameraObjectsSeen
                }).ToList()
            }, true);

            foreach (var file in choices.Files)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, json);
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Debug.LogWarning($"The gaze choices could not be kept in {file}: {e.Message}");
                }
            }
        }

        // The same for the same path, from one session to the next, unlike string.GetHashCode.
        private static string Hash(string path)
        {
            using var sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(path)).Take(16).Select(b => b.ToString("x2")));
        }

        private sealed class Choices
        {
            public readonly Dictionary<(Guid Camera, string Position, string Rotation),
                (EyeGazeCoordinateSystem? Frame, bool HeadPoseAccepted, bool CameraObjectsSeen)> PerSource = new();

            // Where they are kept, in order of preference; none for a record not opened from a file.
            public string[] Files;
        }

        [Serializable]
        private class SavedChoices
        {
            public List<SavedChoice> sources = new();
        }

        [Serializable]
        private class SavedChoice
        {
            public string camera;
            public string position;
            public string rotation;
            public int frame;
            public bool headPoseAccepted;
            public bool cameraObjectsSeen;
        }
    }
}
