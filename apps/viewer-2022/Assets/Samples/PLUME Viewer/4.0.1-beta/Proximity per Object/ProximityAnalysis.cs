using System.Threading.Tasks;
using PLUME.Viewer.Analysis;
using UnityEngine;

namespace PLUME.Viewer.Samples.ProximityPerObject
{
    // Its public fields are the analysis' options: the viewer makes the panel's fields and the card's rows from them.
    public class ProximityParameters : AnalysisParameters
    {
        [Header("Source")]
        [Hint(Tag = "MainCamera")]
        public RecordedObject<GameObject> Head;

        [Header("Settings")]
        [Unit("m")]
        public float Reach = 1;

        public Record Record;
        public TimeRange Range;
    }

    // A value per object: the viewer shows it as a heatmap, and on its card as a table exported as CSV.
    public class ProximityResult : SpatialValues
    {
        public ProximityResult(ProximityParameters parameters)
            : base("Time within reach", "s", "all time within reach")
        {
            Parameters = parameters;
        }

        public ProximityParameters Parameters { get; }
    }

    // Public, so the viewer finds it and gives it a panel and a Window > Analysis entry.
    public class ProximityAnalysis : Analysis<ProximityParameters, ProximityResult>
    {
        public override string Title => "Proximity per Object";

        public override async Task<ProximityResult> Generate(ProximityParameters parameters)
        {
            var result = new ProximityResult(parameters);
            // Each frame counts for the seconds it is held in the range.
            await foreach (var frame in parameters.Record.ReplayFramesAsync(parameters.Range))
            {
                if (frame.PoseOf(parameters.Head) is not { } head)
                    continue;

                foreach (var (id, go) in frame.Objects)
                {
                    var distance = Vector3.Distance(go.transform.position, head.Position);
                    if (id != parameters.Head.Guid && distance <= parameters.Reach)
                        result.Add(id, frame.Duration);
                }
            }

            return result;
        }

        protected override void Describe(ProximityResult result, ResultCard card) =>
            card.AddRow("Longest within reach", $"{result.MaxValue:0.##} s");
    }
}
