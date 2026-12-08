using System.Collections.Generic;
using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// The values a heatmap view colors the replayed objects by (see <see cref="HeatmapViewInstance"/>): one per object
    /// (<see cref="ValueOf"/>), or values over an object's surface its own material draws (<see cref="MaterialOf"/>).
    /// </summary>
    public interface IHeatmapSource
    {
        /// <summary>What the values measure, e.g. "Presence time".</summary>
        string ValueName { get; }

        /// <summary>Of the values, e.g. "s".</summary>
        string Unit { get; }

        /// <summary>What a relative value is a share of, e.g. "the duration analysed", and its total in
        /// <see cref="Unit"/>; a total of 0 when the values have none.</summary>
        (string Name, float Value) Total { get; }

        /// <summary>Changes whenever values are added, see <see cref="AnalysisModuleResult.Version"/>.</summary>
        int Version { get; }

        /// <summary>Changes whenever <see cref="MaterialOf"/> may give another material, e.g. once a receiver got its
        /// first values, or <see cref="ValueOf"/> another value: both are recorded with the draws.</summary>
        int MaterialsVersion { get; }

        /// <summary>The lowest and highest values, null until known.</summary>
        Vector2? Range { get; }

        /// <summary>The values above 0 in increasing order, e.g. for percentiles; null until known.</summary>
        IReadOnlyList<float> SortedValues { get; }

        /// <summary>The value of a whole object drawn, a renderer, terrain or UI graphic; 0 when it has none.</summary>
        float ValueOf(Component drawn);

        /// <summary>The material drawing a submesh of <paramref name="drawn"/> with values of its own (see
        /// <c>MeshHeatmap.cginc</c>), or null to draw it with its <see cref="ValueOf"/>.</summary>
        Material MaterialOf(Component drawn, int subMesh);
    }
}
