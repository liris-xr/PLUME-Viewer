using System.Collections.Generic;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.UI;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// Shows a heatmap on the replayed objects in place of their materials, which it remembers to give them back: the
    /// render pipeline draws the heatmap as it draws them, the same in all of them. The heatmap shown swaps them again
    /// whenever the replay changes (see <see cref="IsSwappedFor"/>), since it may give them their recorded materials
    /// again, and <see cref="Restore"/> gives them all back once it is hidden.
    /// </summary>
    public static class HeatmapMaterials
    {
        // The materials swapped in, and those to give back.
        private static readonly Dictionary<Renderer, (Material[] Swapped, Material[] Recorded)> Renderers = new();

        private static readonly Dictionary<Terrain, (Material Swapped, Material Recorded, bool DrawTreesAndFoliage)>
            Terrains = new();

        private static readonly HashSet<Graphic> HiddenGraphics = new();

        // Reused by every swap, on the main thread.
        private static readonly List<Material> Current = new();

        // The replay and heatmap the materials were last swapped for.
        private static (PlayerContext Context, int SamplesVersion, object Heatmap, int HeatmapVersion) _swappedFor;

        /// <summary>
        /// Whether the materials are already swapped for <paramref name="heatmap"/> in this state of the replay, which
        /// only playing samples changes: otherwise the caller swaps them again, and they are taken as swapped for it.
        /// </summary>
        /// <param name="heatmapVersion">Changes whenever the heatmap does, e.g. its values on more receivers.</param>
        public static bool IsSwappedFor(PlayerContext ctx, object heatmap, int heatmapVersion)
        {
            var state = (ctx, ctx.SamplesVersion, heatmap, heatmapVersion);

            if (_swappedFor == state)
                return true;

            _swappedFor = state;
            return false;
        }

        /// <summary>Gives <paramref name="r"/> one material per slot, unless it has them already.</summary>
        public static void Swap(Renderer r, List<Material> materials)
        {
            r.GetSharedMaterials(Current);

            if (SameMaterials(Current, materials))
                return;

            // Materials other than those swapped in are the recorded ones, given back by Restore: those of the first
            // swap, or those the replay gave the renderer again since.
            var recorded = Renderers.TryGetValue(r, out var swap) && SameMaterials(Current, swap.Swapped)
                ? swap.Recorded
                : Current.ToArray();
            Renderers[r] = (materials.ToArray(), recorded);
            r.SetSharedMaterials(materials);
        }

        /// <summary>Draws <paramref name="terrain"/> with <paramref name="material"/>, without trees or details.
        /// </summary>
        public static void Swap(Terrain terrain, Material material)
        {
            if (terrain.materialTemplate == material && !terrain.drawTreesAndFoliage)
                return;

            // As for the renderers: values other than those swapped in are the replay's, given back by Restore.
            // shortcut: the replay hiding trees and details while the heatmap is shown looks like the heatmap's own
            // hiding, so Restore shows them again; have the terrain player module report it if records do that.
            var known = Terrains.TryGetValue(terrain, out var swap);
            Terrains[terrain] = (material,
                known && terrain.materialTemplate == swap.Swapped ? swap.Recorded : terrain.materialTemplate,
                known && !terrain.drawTreesAndFoliage ? swap.DrawTreesAndFoliage : terrain.drawTreesAndFoliage);
            terrain.materialTemplate = material;
            terrain.drawTreesAndFoliage = false;
        }

        /// <summary>Hides a UI graphic, which no heatmap covers.</summary>
        public static void Hide(Graphic graphic)
        {
            if (!graphic.enabled)
                return;

            graphic.enabled = false;
            HiddenGraphics.Add(graphic);
        }

        /// <summary>Gives back what the heatmap swapped or hid, to the objects not destroyed since.</summary>
        public static void Restore()
        {
            foreach (var (r, swap) in Renderers)
            {
                if (r != null)
                    r.sharedMaterials = swap.Recorded;
            }

            foreach (var (terrain, swap) in Terrains)
            {
                if (terrain == null)
                    continue;

                terrain.materialTemplate = swap.Recorded;
                terrain.drawTreesAndFoliage = swap.DrawTreesAndFoliage;
            }

            foreach (var graphic in HiddenGraphics)
            {
                if (graphic != null)
                    graphic.enabled = true;
            }

            Renderers.Clear();
            Terrains.Clear();
            HiddenGraphics.Clear();
            _swappedFor = default;
        }

        private static bool SameMaterials(List<Material> a, IReadOnlyList<Material> b)
        {
            if (a.Count != b.Count)
                return false;

            for (var i = 0; i < a.Count; i++)
            {
                if (a[i] != b[i])
                    return false;
            }

            return true;
        }
    }
}
