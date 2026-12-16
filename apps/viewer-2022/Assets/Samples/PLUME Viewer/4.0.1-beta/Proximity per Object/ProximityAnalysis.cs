using System;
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

        protected override ProximityResult NewResult(ProximityParameters parameters) => new(parameters);

        protected override async Task Fill(ProximityResult result, ProximityParameters parameters)
        {
            // Each frame counts for the seconds it is held in the range.
            await parameters.Queries.HeldFrames(frame =>
            {
                if (frame.PoseOf(parameters.Head) is not { } head)
                    return;

                foreach (var (id, go) in frame.Objects)
                {
                    var distance = Vector3.Distance(go.transform.position, head.Position);
                    if (id != parameters.Head.Guid && distance <= parameters.Reach)
                        result.Add(id, frame.Duration);
                }
            });

            if (parameters.Queries.Missing("head", parameters.Head) is { } missing)
                FailGeneration(missing);
        }

        protected override ResultCard CardOf(ProximityResult result, Func<Guid, string> nameOf) => new(
            nameOf(result.Parameters.Head.Guid), $"Longest within reach: {result.MaxValue:0.##} s", null,
            result.Parameters);
    }
}
