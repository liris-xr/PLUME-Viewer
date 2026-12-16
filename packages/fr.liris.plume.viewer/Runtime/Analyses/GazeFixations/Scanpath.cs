using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    public class ScanpathParameters : AnalysisParameters
    {
        [Unit("s")]
        [Tooltip("How long after it ends a fixation fades to its faintest.")]
        public float Fade = 10;

        [Tooltip("On each object fixated, its fixation count, total fixation time and time to first fixation.")]
        public bool ObjectSummaries;

        [Tooltip("A ray from the eye, where it was, to each fixation.")]
        public bool HeadRays;
    }

    /// <summary>
    /// The order of the gaze fixations, revealed with the replay: each fixation started by the replayed time as a disc
    /// lying on its surface, as wide as its area, numbered, on its object where the object is now; the saccades
    /// between them as lines, faint where geometry hides them; older fixations fading, the last one highlighted. A
    /// fixation on the sky is a square marker 1 m from the eye along its gaze.
    /// </summary>
    public class Scanpath : Visualizer<ScanpathParameters, GazeFixationsResult>
    {
        private const int DiscSegments = 32;
        private const float LineWidth = 0.005f;
        private const float SkyMarkerWidth = 0.05f;
        private const float FaintestAlpha = 0.2f;

        // Of the saccades where geometry hides them.
        private const float HiddenAlpha = 0.3f;

        // Discs float this far over their surface, in metres, not to sink into it.
        private const float Lift = 0.002f;

        private static readonly Color Past = Color.white;
        private static readonly Color Last = Color.yellow;

        // The saccades drawn over the render without depth: faint where the lines in the render are hidden.
        private Mesh _hiddenSaccades;
        private Material _lineMaterial;

        public override string Title => "Scanpath";

        protected override void OnStart()
        {
            _hiddenSaccades = new Mesh { name = "PLUME scanpath saccades", hideFlags = HideFlags.HideAndDontSave };
            _lineMaterial = Resources.Load<Material>("Materials/TrajectoryLine");
        }

        protected override void OnStop()
        {
            Object.DestroyImmediate(_hiddenSaccades);
            _hiddenSaccades = null;
        }

        protected override void OnReplayUpdate(Frame frame)
        {
            var started = Data.Found.TakeWhile(fixation => fixation.Start <= frame.Time).ToList();
            var spots = new List<Vector3>();
            var colors = new List<Color>();
            for (var i = 0; i < started.Count; i++)
            {
                var fixation = started[i];
                var isLast = i == started.Count - 1;
                var color = isLast ? Last : Past;
                color.a = isLast
                    ? 1
                    : Mathf.Lerp(1, FaintestAlpha, (float)(frame.Time - fixation.End) / Parameters.Fade);
                if (PlaceOf(fixation, frame) is not { } placed)
                    continue;

                var (spot, normal) = placed;

                if (fixation.Target == FixationTarget.Sky)
                    Draw.Point(spot, color, SkyMarkerWidth);
                else
                    Draw.Line(Disc(spot + normal * Lift, normal, fixation.Radius), color, LineWidth);
                Draw.Label(spot, $"{i + 1}");
                if (Parameters.HeadRays)
                    Draw.Line(new[] { fixation.Eye, spot }, color * 0.5f, LineWidth / 2);
                spots.Add(spot);
                colors.Add(color);
            }

            if (spots.Count > 1)
            {
                Draw.Line(spots, colors, LineWidth);
                DrawHidden(spots, colors);
            }

            if (!Parameters.ObjectSummaries)
                return;
            foreach (var on in ObjectFixations.Of(Data.Found, Data.TimeRange.Start)
                         .Where(on => on.First.Target == FixationTarget.Object))
            {
                if (frame.PoseOf(on.First.Object) is { } pose)
                    Draw.Label(pose.position, $"{frame.Find(on.First.Object)?.name}: {on.Count} fixations, " +
                                              $"{on.Total:0.##} s, first at {on.TimeToFirst:0.##} s");
            }
        }

        /// <summary>Where a fixation is drawn at the frame's time, and the normal of its surface; null while its
        /// object is gone.</summary>
        private static (Vector3 Spot, Vector3 Normal)? PlaceOf(GazeFixation fixation, Frame frame)
        {
            switch (fixation.Target)
            {
                case FixationTarget.Sky:
                    return (fixation.Eye + fixation.LocalCentroid, fixation.LocalNormal);
                case FixationTarget.Unidentified:
                    return (fixation.LocalCentroid, fixation.LocalNormal);
                default:
                    return frame.PoseOf(fixation.Object) is { } pose
                        ? (pose.position + pose.rotation * fixation.LocalCentroid, pose.rotation * fixation.LocalNormal)
                        : null;
            }
        }

        // A closed circle in the plane facing the normal.
        private static Vector3[] Disc(Vector3 center, Vector3 normal, float radius)
        {
            var rotation = Quaternion.LookRotation(normal);
            return Enumerable.Range(0, DiscSegments + 1).Select(i =>
            {
                var angle = 2 * Mathf.PI * i / DiscSegments;
                return center + rotation * new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0) * radius;
            }).ToArray();
        }

        private void DrawHidden(IReadOnlyList<Vector3> spots, IReadOnlyList<Color> colors)
        {
            if (_lineMaterial == null)
                return;

            _hiddenSaccades.Clear();
            _hiddenSaccades.SetVertices(spots.ToArray());
            _hiddenSaccades.SetColors(colors.Select(color => new Color(color.r, color.g, color.b, color.a * HiddenAlpha))
                .ToArray());
            _hiddenSaccades.SetIndices(Enumerable.Range(0, spots.Count).ToArray(), MeshTopology.LineStrip, 0);
            Draw.Mesh(_hiddenSaccades, Matrix4x4.identity, _lineMaterial);
        }
    }
}
