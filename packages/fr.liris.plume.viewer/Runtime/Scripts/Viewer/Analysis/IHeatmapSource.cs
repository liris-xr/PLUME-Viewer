using System.Collections.Generic;
using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// The values a heatmap view colors the replayed objects by (see <see cref="HeatmapViewInstance"/>), data only: one
    /// per object (<see cref="ObjectValuesResult"/>), or over the meshes of objects (<see cref="MeshValuesResult"/>), as
    /// <see cref="HeatmapDrawing"/> draws them.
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

        /// <summary>The lowest and highest values, null until known.</summary>
        Vector2? Range { get; }

        /// <summary>The values above 0 in increasing order, e.g. for percentiles; null until known.</summary>
        IReadOnlyList<float> SortedValues { get; }
    }
}
