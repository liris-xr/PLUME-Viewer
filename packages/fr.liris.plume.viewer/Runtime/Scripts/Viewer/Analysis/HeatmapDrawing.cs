using System;
using System.Collections.Generic;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer
{
    /// <summary>
    /// How a heatmap view (see <see cref="HeatmapViewInstance"/>) draws the values of its source, a
    /// <see cref="SpatialValues"/>, on the objects of the replay its viewport shows: per object, a whole object in the
    /// value of the nearest object up from it with one; over meshes, the submeshes of a receiver with materials of
    /// their own (see <c>MeshHeatmap.cginc</c>). It keeps those materials: the results hold their values only,
    /// whichever replay shows them.
    /// </summary>
    internal sealed class HeatmapDrawing : IDisposable
    {
        private readonly SpatialValues _values;

        // The material of each submesh with values.
        private readonly Dictionary<(MeshHeatmapValues Values, int SubMesh), Material> _materials = new();

        public HeatmapDrawing(SpatialValues values) => _values = values;

        /// <summary>Changes whenever <see cref="MaterialOf"/> may give another material, or <see cref="ValueOf"/>
        /// another value: both are recorded with the draws.</summary>
        public int Version => _values.Store.DrawVersion;

        /// <summary>The value of a whole object <paramref name="replay"/> draws, a renderer, terrain or UI graphic:
        /// that of the nearest object up from it with one, itself included, so that an object with a value inside
        /// another shows its own; 0 for none, or for values over the meshes.</summary>
        public float ValueOf(PlayerContext replay, Component drawn)
        {
            for (var t = drawn.transform; t != null; t = t.parent)
            {
                var id = replay.GetRecordIdentifier(t.gameObject.GetInstanceID());
                if (id != Guid.Empty && _values.Store.ValueOf(id) is { } value && !float.IsNaN(value))
                    return value;
            }

            return 0;
        }

        /// <summary>
        /// The material drawing the values of a submesh of a renderer <paramref name="replay"/> draws, or null to draw
        /// it with its <see cref="ValueOf"/>: the colors are the viewport's, set globally when it draws.
        /// </summary>
        public Material MaterialOf(PlayerContext replay, Component drawn, int subMesh)
        {
            if (drawn is not Renderer r || _values.Store.ValuesOf(replay, r) is not { } values)
                return null;

            if (_materials.TryGetValue((values, subMesh), out var material))
                return material;

            material = new Material(HeatmapViewInstance.Shader) { hideFlags = HideFlags.HideAndDontSave };
            values.Sampler.SetValues(material, subMesh, values.ValuesBuffer);
            _materials.Add((values, subMesh), material);
            return material;
        }

        public void Dispose()
        {
            foreach (var material in _materials.Values)
                CoreUtils.Destroy(material);
            _materials.Clear();
        }
    }
}
