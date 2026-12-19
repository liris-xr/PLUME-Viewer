using System;
using System.Collections.Generic;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer
{
    /// <summary>
    /// How heatmap views (see <see cref="HeatmapViewInstance"/>) draw the values of a <see cref="SpatialValues"/> on the
    /// objects of the replay a viewport shows: per object, a whole object in the value of the nearest object up from
    /// it with one; over meshes, the submeshes of a receiver with materials of their own reading its values baked for
    /// display (see <see cref="SurfaceSampler.Bake"/>), baked the first time a mesh is drawn and again once values
    /// changed. One per set, shared by the views showing it (see <see cref="Of"/>): the results hold their values
    /// only, whichever replay shows them, and their exports, statistics and range read those, never the bake.
    /// </summary>
    internal sealed class HeatmapDrawing : IDisposable
    {
        private static readonly Dictionary<SpatialValues, HeatmapDrawing> Shown = new();

        private readonly SpatialValues _values;
        private int _users = 1;

        // The values of each mesh drawn, baked, and the material of each of its submeshes with values.
        private readonly Dictionary<MeshHeatmapValues, BakedValues> _baked = new();
        private readonly Dictionary<(MeshHeatmapValues Values, int SubMesh), Material> _materials = new();

        private HeatmapDrawing(SpatialValues values) => _values = values;

        /// <summary>The drawing of a set, shared by every view showing it: dispose it once done.</summary>
        public static HeatmapDrawing Of(SpatialValues values)
        {
            if (Shown.TryGetValue(values, out var drawing))
            {
                drawing._users++;
                return drawing;
            }

            drawing = new HeatmapDrawing(values);
            Shown.Add(values, drawing);
            return drawing;
        }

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
        /// it with its <see cref="ValueOf"/>: the colors are the viewport's, set globally when it draws. Bakes the
        /// mesh's values the first time.
        /// </summary>
        public Material MaterialOf(PlayerContext replay, Component drawn, int subMesh)
        {
            if (drawn is not Renderer r || _values.Store.ValuesOf(replay, r) is not { } values)
                return null;

            if (_materials.TryGetValue((values, subMesh), out var material))
                return material;

            if (!_baked.TryGetValue(values, out var baked))
            {
                baked = new BakedValues();
                _baked.Add(values, baked);
                Bake(values, baked);
            }

            material = new Material(HeatmapViewInstance.Shader) { hideFlags = HideFlags.HideAndDontSave };
            if (baked.Version < 0 || !values.Sampler.SetDisplay(material, subMesh, baked))
            {
                CoreUtils.Destroy(material);
                material = null;
            }

            _materials.Add((values, subMesh), material);
            return material;
        }

        /// <summary>Bakes again the meshes drawn whose values changed since, e.g. while the result fills: before the
        /// draws read them.</summary>
        public void Update()
        {
            foreach (var (values, baked) in _baked)
            {
                if (baked.Version >= 0 && baked.Version != _values.Version)
                    Bake(values, baked);
            }
        }

        private void Bake(MeshHeatmapValues values, BakedValues baked)
        {
            try
            {
                values.Sampler.Bake(values.ValuesBuffer, baked);
                baked.Version = _values.Version;
            }
            catch (MeshSamplingException e)
            {
                // The mesh is drawn with the value of its object, 0: its values stay exported and counted.
                Debug.LogWarning(e.Message);
            }
        }

        /// <summary>Ends a view's use: the materials and bakes are released with the last.</summary>
        public void Dispose()
        {
            if (--_users > 0)
                return;

            Shown.Remove(_values);
            foreach (var material in _materials.Values)
            {
                if (material != null)
                    CoreUtils.Destroy(material);
            }

            _materials.Clear();
            foreach (var baked in _baked.Values)
                baked.Dispose();
            _baked.Clear();
        }
    }
}
