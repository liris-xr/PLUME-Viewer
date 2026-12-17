using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace PLUME.Viewer.Samples.GazePath
{
    public class GazePathParameters : AnalysisParameters
    {
        public Record Record;
        public TimeRange Range;
        public GazeSource Gaze;

        [AllowEmpty]
        [Tooltip("Objects that neither block nor receive, e.g. a HUD in front of the camera.")]
        public RecordedObject<GameObject>[] Ignored = { };
    }

    /// <summary>Where the gaze lands over time: the surface it looks at, at each frame.</summary>
    public class GazePathAnalysis : Analysis<GazePathParameters, GazePathResult>
    {
        public override string Title => "Gaze Path";

        public override async Task<GazePathResult> Generate(GazePathParameters parameters)
        {
            var landings = new PathOverTime(drawJumps: false);
            await foreach (var frame in parameters.Record.ReplayFramesAsync(parameters.Range))
            {
                frame.Hide(parameters.Ignored);
                if (parameters.Gaze.At(frame)?.Pose is { } eye && parameters.Gaze.Pick(frame, eye) is { } hit)
                    landings.Add(new PathPoint(frame.Time, hit.Point));
                else
                    landings.Break();
            }

            return new GazePathResult(landings);
        }
    }

    public class GazePathResult : AnalysisResult
    {
        public readonly PathOverTime Landings;

        public GazePathResult(PathOverTime landings) => Landings = landings;
    }

    public class TrailParameters : AnalysisParameters
    {
        [Unit("s")] public float Duration = 2;
    }

    /// <summary>A path's last seconds before the replay's time, opened from a result's Visualize menu.</summary>
    public class Trail : Visualizer<TrailParameters, PathOverTime>
    {
        public override string Title => "Trail";

        protected override void OnReplayUpdate(Frame frame)
        {
            foreach (var segment in Data.Segments)
            {
                var trail = segment.Where(point => point.Time <= frame.Time &&
                                                   point.Time > frame.Time - Parameters.Duration)
                    .Select(point => point.Position).ToList();
                if (trail.Count > 1)
                    Draw.Line(trail, Color.yellow);
            }
        }
    }
}
