using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    public class ScanpathParameters : AnalysisParameters
    {
        [Unit("s")]
        [Tooltip("How long a fixation stays drawn after it ends, fading out: the scanpath of the last seconds only.")]
        public float Fade = 5;

        [Tooltip("On each object fixated, its fixation count, total fixation time and time to first fixation.")]
        public bool ObjectSummaries;

        [Tooltip("A ray from the eye, where it was, to each fixation.")]
        public bool HeadRays;
    }

    /// <summary>
    /// The order of the gaze fixations, revealed with the replay, as 2D gaze plots draw them: each fixation started by
    /// the replayed time, and ended less than <see cref="ScanpathParameters.Fade"/> before it, as a semi-transparent
    /// disc lying on its surface, its area as its duration, numbered, on its object's surface as it is now; the
    /// saccades between them as lines from spot to spot, following the objects too; the older fading out, the last
    /// one highlighted. Fixations on the same spot overlap, each drawn. Over whatever the viewport shows, the render or
    /// a heatmap, dimmed behind the render's geometry. A fixation on the sky is a disc 1 m from the eye with a dash
    /// along its gaze, without saccades to it: its spot is at infinity.
    /// </summary>
    public class Scanpath : Visualizer<ScanpathParameters, GazeFixationsResult>
    {
        // A disc's angular radius, from the eye that fixated it, for a fixation of the reference duration: its area
        // grows as the duration.
        private const float ReferenceAngle = 0.75f;
        private const double ReferenceDuration = 0.25;

        // Where a fixation on the sky is placed from its eye (see GazeFixation.PlaceIn), in metres.
        private const float SkyMarkerDistance = 1;
        private const float SkyDash = 0.1f;
        private const float DiscOpacity = 0.35f;
        private const float SaccadeWidth = 2.5f;
        private const float HeadRayWidth = 1;

        // Discs float this far over their surface, in metres, not to sink into it.
        private const float Lift = 0.002f;

        private static readonly Color Past = Color.white;
        private static readonly Color Last = Color.yellow;
        private static readonly Color Outline = new(0, 0, 0, 0.7f);

        public override string Title => "Scanpath";

        protected override void OnReplayUpdate(Frame frame)
        {
            var revealed = Data.Found.Select((fixation, index) => (fixation, index))
                .TakeWhile(entry => entry.fixation.Start <= frame.Time)
                .Where(entry => frame.Time - entry.fixation.End <= Parameters.Fade).ToList();
            Vector3? previous = null;
            var previousColor = Color.clear;
            for (var i = 0; i < revealed.Count; i++)
            {
                var (fixation, index) = revealed[i];
                var isLast = i == revealed.Count - 1;
                var color = isLast ? Last : Past;
                color.a = isLast ? 1 : Mathf.Clamp01(1 - (float)(frame.Time - fixation.End) / Parameters.Fade);
                if (fixation.PlaceIn(frame) is not { } placed)
                {
                    previous = null;
                    continue;
                }

                var sky = fixation.Target == FixationTarget.Sky;
                var (spot, normal) = placed;
                if (sky)
                    Draw.ScreenLine(new[] { spot, spot - normal * SkyDash }, color, SaccadeWidth, Outline);

                Draw.Disc(spot + normal * Lift, normal, RadiusOf(fixation),
                    new Color(color.r, color.g, color.b, color.a * DiscOpacity), Outline * color.a);
                Draw.Label(spot, $"{index + 1}");
                if (previous is { } from && !sky)
                    Draw.ScreenLine(new[] { from, spot }, new[] { previousColor, color }, SaccadeWidth, Outline);
                if (Parameters.HeadRays)
                    Draw.ScreenLine(new[] { fixation.Eye, spot }, new Color(color.r, color.g, color.b, color.a / 2),
                        HeadRayWidth);

                previous = sky ? null : spot;
                previousColor = color;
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

        /// <summary>The radius of a fixation's disc, in metres: an angle from the eye that fixated it, at its distance
        /// or 1 m for the sky, the disc's area as its duration.</summary>
        internal static float RadiusOf(GazeFixation fixation)
        {
            var angle = ReferenceAngle * Mathf.Sqrt((float)(fixation.Duration / ReferenceDuration));
            var distance = fixation.Target == FixationTarget.Sky ? SkyMarkerDistance : fixation.Distance;
            return distance * Mathf.Tan(angle * Mathf.Deg2Rad);
        }
    }
}
