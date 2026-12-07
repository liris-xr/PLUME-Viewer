using System.Collections.Generic;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace PLUME.Viewer.Analysis.Interaction
{
    /// <summary>
    /// Shows the interaction heatmap on the replayed objects in place of their materials, only while a viewport's
    /// camera renders: the render pipeline draws it as it draws them, and the replay and the rest of the viewer keep
    /// seeing the recorded materials. The heatmap shown plans the materials again whenever the replay changes (see
    /// <see cref="IsSwappedFor"/>), and <see cref="Restore"/> forgets them, and gives back what it hid, once hidden.
    /// </summary>
    // shortcut: swaps shared materials per camera, which HDRP culls for every camera before rendering any, so every
    // viewport shows the heatmap; step 4 draws it through the viewport redraw, as the mesh heatmaps, and deletes this.
    public static class InteractionMaterialSwap
    {
        // The materials each renderer and terrain is drawn with while the heatmap is.
        private static readonly Dictionary<Renderer, Material[]> SwappedRenderers = new();
        private static readonly Dictionary<Terrain, Material> SwappedTerrains = new();

        // Their own while a camera draws the heatmap, given back once it is drawn. A renderer's are kept from one
        // draw to the next, to be reused while the replay does not change them.
        private static readonly Dictionary<Renderer, Material[]> RecordedRenderers = new();
        private static readonly Dictionary<Terrain, (Material Material, bool DrawTreesAndFoliage)> RecordedTerrains =
            new();

        // Hidden while the heatmap is shown: no heatmap covers them, and the canvases are built once for all the
        // cameras of a frame.
        private static readonly HashSet<Graphic> HiddenGraphics = new();

        // Reused by every draw, on the main thread.
        private static readonly List<Material> Current = new();

        // The replay and heatmap the materials were last planned for.
        private static (PlayerContext Context, int SamplesVersion, object Heatmap) _swappedFor;

        private static bool _drawing;

        /// <summary>Whether a heatmap is shown, see <see cref="Show"/>.</summary>
        public static bool IsShown { get; private set; }

        /// <summary>The legend of the heatmap shown, drawn by every viewport; null while none is.</summary>
        public static LegendSpec? Legend { get; private set; }

        /// <summary>Shows the heatmap whose materials are planned with <see cref="Swap(Renderer, List{Material})"/>.
        /// Called every frame.</summary>
        public static void Show(LegendSpec legend)
        {
            Legend = legend;
            if (IsShown)
                return;

            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
            Camera.onPreCull += OnPreCull;
            Camera.onPostRender += OnPostRender;
            IsShown = true;
        }

        /// <summary>
        /// Whether the materials are already planned for <paramref name="heatmap"/> in this state of the replay, which
        /// only playing samples changes: otherwise the caller plans them again, and they are taken as planned for it.
        /// </summary>
        public static bool IsSwappedFor(PlayerContext ctx, object heatmap)
        {
            var state = (ctx, ctx.SamplesVersion, heatmap);

            if (_swappedFor == state)
                return true;

            _swappedFor = state;
            SwappedRenderers.Clear();
            SwappedTerrains.Clear();
            return false;
        }

        /// <summary>Draws <paramref name="r"/> with one material per slot while the heatmap is drawn.</summary>
        public static void Swap(Renderer r, List<Material> materials)
        {
            SwappedRenderers[r] = materials.ToArray();
        }

        /// <summary>Draws <paramref name="terrain"/> with <paramref name="material"/>, without trees or details,
        /// while the heatmap is drawn.</summary>
        public static void Swap(Terrain terrain, Material material)
        {
            SwappedTerrains[terrain] = material;
        }

        /// <summary>Hides a UI graphic while the heatmap is shown.</summary>
        public static void Hide(Graphic graphic)
        {
            if (graphic.enabled && HiddenGraphics.Add(graphic))
                graphic.enabled = false;
        }

        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera) =>
            SwapMaterials(camera);

        private static void OnEndCameraRendering(ScriptableRenderContext context, Camera camera) =>
            RestoreMaterials();

        // The built-in pipeline's, for each camera.
        private static void OnPreCull(Camera camera) => SwapMaterials(camera);

        private static void OnPostRender(Camera camera) => RestoreMaterials();

        private static void SwapMaterials(Camera camera)
        {
            if (_drawing || !camera.TryGetComponent<PreviewCamera>(out _))
                return;

            _drawing = true;
            foreach (var (r, swapped) in SwappedRenderers)
            {
                if (r == null)
                    continue;

                // The replay's, unless they are those given back last time.
                r.GetSharedMaterials(Current);
                if (!RecordedRenderers.TryGetValue(r, out var recorded) || !SameMaterials(Current, recorded))
                    RecordedRenderers[r] = Current.ToArray();

                r.sharedMaterials = swapped;
            }

            foreach (var (terrain, swapped) in SwappedTerrains)
            {
                if (terrain == null)
                    continue;

                RecordedTerrains[terrain] = (terrain.materialTemplate, terrain.drawTreesAndFoliage);
                terrain.materialTemplate = swapped;
                terrain.drawTreesAndFoliage = false;
            }
        }

        private static void RestoreMaterials()
        {
            if (!_drawing)
                return;

            _drawing = false;
            foreach (var r in SwappedRenderers.Keys)
            {
                if (r != null && RecordedRenderers.TryGetValue(r, out var recorded))
                    r.sharedMaterials = recorded;
            }

            foreach (var (terrain, recorded) in RecordedTerrains)
            {
                if (terrain == null)
                    continue;

                terrain.materialTemplate = recorded.Material;
                terrain.drawTreesAndFoliage = recorded.DrawTreesAndFoliage;
            }

            RecordedTerrains.Clear();
        }

        /// <summary>Hides the heatmap: forgets its materials and gives back what it hid, to the objects not destroyed
        /// since.</summary>
        public static void Restore()
        {
            if (IsShown)
            {
                RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
                RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
                Camera.onPreCull -= OnPreCull;
                Camera.onPostRender -= OnPostRender;
                IsShown = false;
            }

            // Should a camera be drawing it, e.g. hidden by a render callback.
            RestoreMaterials();

            foreach (var graphic in HiddenGraphics)
            {
                if (graphic != null)
                    graphic.enabled = true;
            }

            SwappedRenderers.Clear();
            SwappedTerrains.Clear();
            RecordedRenderers.Clear();
            HiddenGraphics.Clear();
            Legend = null;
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
