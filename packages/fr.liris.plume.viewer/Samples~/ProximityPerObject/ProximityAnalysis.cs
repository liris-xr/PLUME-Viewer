using System;
using System.Collections;
using System.Linq;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Samples.ProximityPerObject
{
    public struct ProximityParameters : IAnalysisParameters
    {
        public Guid Head;
        public float Reach;

        public string MissingInput(Record record) => Head == Guid.Empty ? "Choose the head to generate." : null;
    }

    // A value per object: the viewer shows it as a heatmap, and on its card as a table exported as CSV.
    public class ProximityResult : ObjectValuesResult
    {
        public ProximityResult(ProximityParameters parameters)
            : base("Time within reach", "s", "all time within reach")
        {
            Parameters = parameters;
        }

        public ProximityParameters Parameters { get; }
    }

    // Public, so the viewer finds it and gives it a panel and a Window > Analysis entry.
    public class ProximityAnalysis : AnalysisModule<ProximityResult, ProximityParameters>
    {
        private ObjectPickerField _head;
        private FloatField _reach;

        public override string Title => "Proximity per Object";

        // Unity merges every Resources folder: the name must be unique.
        protected override string OptionsPath => "proximity_options";

        protected override void SetUpOptions(VisualElement options)
        {
            _head = options.Q<ObjectPickerField>("head");
            _reach = options.Q<FloatField>("reach");
            _head.Hint = ObjectHints.Tagged("MainCamera");
        }

        protected override ProximityParameters ReadParameters() =>
            new() { Head = _head.References.FirstOrDefault(), Reach = _reach.value };

        protected override ProximityResult NewResult(ProximityParameters parameters) => new(parameters);

        protected override IEnumerator Fill(ProximityResult result, ProximityParameters parameters)
        {
            // Each frame counts for the time it is held in the range, in nanoseconds.
            yield return Queries.HeldFrames(frame =>
            {
                if (frame.PoseOf(parameters.Head) is not { } head)
                    return;

                foreach (var (id, go) in frame.Objects)
                {
                    var distance = Vector3.Distance(go.transform.position, head.Position);
                    if (id != parameters.Head && distance <= parameters.Reach)
                        result.Add(id, frame.Held / 1e9f);
                }
            });

            if (Queries.Missing("head", parameters.Head) is { } missing)
                FailGeneration(missing);
        }

        protected override ResultCard CardOf(ProximityResult result, Func<Guid, string> nameOf) => new(
            nameOf(result.Parameters.Head), $"Longest within reach: {result.MaxValue:0.##} s", null,
            new[]
            {
                new ResultParameter("Head", new[] { result.Parameters.Head }),
                new ResultParameter("Reach", $"{result.Parameters.Reach} m")
            });
    }
}
