using System.Threading.Tasks;
using PLUME.Viewer.Analysis;
using UnityEngine;

namespace PLUME.Viewer.Samples.ProximityPerObject
{
    /// <summary>The time each object spent within reach of the head.</summary>
    public class ProximityParameters : AnalysisParameters
    {
        public Record Record;
        public TimeRange Range;

        [Hint(Tag = "MainCamera")]
        public RecordedObject<Transform> Head;

        [Unit("m")] public float Reach = 1;
    }

    public class ProximityAnalysis : Analysis<ProximityParameters, ProximityResult>
    {
        public override string Title => "Proximity per Object";

        public override async Task<ProximityResult> Generate(ProximityParameters parameters)
        {
            var durationWithinReach = new SpatialValues(new ObjectSampler());

            await foreach (var frame in parameters.Record.ReplayFramesAsync(parameters.Range))
            {
                var head = frame.Find(parameters.Head);
                if (head == null)
                    continue;

                foreach (var (recordedObject, gameObject) in frame.Objects)
                {
                    if (gameObject != head.gameObject &&
                        Vector3.Distance(gameObject.transform.position, head.position) <= parameters.Reach)
                        durationWithinReach.Add(recordedObject, frame.Duration);
                }
            }

            return new ProximityResult(durationWithinReach);
        }
    }

    public class ProximityResult : AnalysisModuleResult
    {
        [Unit("s")]
        public readonly SpatialValues DurationWithinReach;

        public ProximityResult(SpatialValues durationWithinReach) => DurationWithinReach = durationWithinReach;
    }
}
