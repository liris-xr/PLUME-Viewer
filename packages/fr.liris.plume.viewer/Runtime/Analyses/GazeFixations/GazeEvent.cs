using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer.Analyses.GazeFixations
{
    /// <summary>A gaze fixation or a smooth pursuit: gaze samples in a row on what they look at, between saccades (see
    /// <see cref="GazeFixationDetector"/>).</summary>
    public abstract class GazeEvent
    {
        private protected GazeEvent(double start, double end)
        {
            Start = start;
            End = end;
        }

        /// <summary>Its first sample's time, in seconds from the record's start.</summary>
        public double Start { get; }

        /// <summary>Its last sample's time, in seconds from the record's start.</summary>
        public double End { get; }

        /// <summary>In seconds.</summary>
        public double Duration => End - Start;

        /// <summary>What most of its samples hit.</summary>
        public abstract FixationTarget Target { get; }

        /// <summary>The object most of its samples hit; empty unless <see cref="Target"/> is an object.</summary>
        public abstract RecordedObject<GameObject> Object { get; }

        /// <summary>Its object's name, as the hierarchy named it when first hit, "(sky)", "(unidentified)" or
        /// "(world)"; null unless found by <see cref="GazeFixationDetector.DetectAsync"/>.</summary>
        public string Name { get; internal set; }
    }

    /// <summary>
    /// The gaze events of a time range, the fixations and smooth pursuits, in the order they came; with the noise of
    /// the gaze the detection adapted to, the dispersion its fixations were held within, and why, when wider than
    /// asked.
    /// </summary>
    public sealed class GazeEvents
    {
        /// <param name="noise">The noise of the gaze, null when not measured.</param>
        /// <param name="dispersion">The dispersion asked (see <see cref="FixationParameters.Dispersion"/>).</param>
        internal GazeEvents(IReadOnlyList<GazeFixation> fixations, IReadOnlyList<SmoothPursuit> pursuits,
            GazeNoise noise = null, float dispersion = 0)
        {
            Fixations = fixations;
            Pursuits = pursuits;
            // By their start, a fixation first on a tie.
            InOrder = fixations.Concat<GazeEvent>(pursuits).OrderBy(gazeEvent => gazeEvent.Start).ToList();
            Noise = noise;
            DispersionLimit = noise?.DispersionLimit(dispersion) ?? dispersion;
            if (DispersionLimit > dispersion)
                Warning = $"The gaze is noisy, its precision {noise.Precision:0.00}°: fixations are held within " +
                          $"{DispersionLimit:0.0#}°, not {dispersion:0.0#}°.";
        }

        /// <summary>The fixations and smooth pursuits, by their start.</summary>
        public IReadOnlyList<GazeEvent> InOrder { get; }

        /// <summary>The fixations, in time order.</summary>
        public IReadOnlyList<GazeFixation> Fixations { get; }

        /// <summary>The smooth pursuits, in time order.</summary>
        public IReadOnlyList<SmoothPursuit> Pursuits { get; }

        /// <summary>The noise of the gaze, which the detection adapted to; null when not measured.</summary>
        public GazeNoise Noise { get; }

        /// <summary>The dispersion the fixations were held within, in degrees (see
        /// <see cref="GazeNoise.DispersionLimit"/>).</summary>
        public float DispersionLimit { get; }

        /// <summary>Why the fixations were held within more than the dispersion asked, for the user; null when they
        /// were not.</summary>
        public string Warning { get; }
    }
}
