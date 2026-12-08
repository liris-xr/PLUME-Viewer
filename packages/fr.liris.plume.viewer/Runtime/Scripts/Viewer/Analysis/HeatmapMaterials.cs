using System;
using System.Collections.Generic;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;
#if HDRP_ENABLED
using UnityEngine.Rendering.HighDefinition;
#endif
using UnityEngine.UI;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// Shows a heatmap on the replayed objects in place of their materials, only while a camera draws the heatmap: the
    /// render pipeline draws it as it draws them, the same in all of them, and the replay and the rest of the viewer
    /// keep seeing the recorded materials. At full opacity the preview cameras draw the heatmap, a camera given to
    /// <see cref="Render"/> otherwise, to be blended over the preview; each clears to a solid background instead of
    /// drawing the sky. The heatmap shown plans the materials again whenever the replay changes (see
    /// <see cref="IsSwappedFor"/>), and <see cref="Restore"/> forgets them, and gives back what it hid, once hidden.
    /// </summary>
    public static class HeatmapMaterials
    {
        // The materials each renderer and terrain is drawn with while the heatmap is.
        private static readonly Dictionary<Renderer, Material[]> SwappedRenderers = new();
        private static readonly Dictionary<Terrain, Material> SwappedTerrains = new();

        // Their own while a camera draws the heatmap, given back once it is drawn. A renderer's are kept from one
        // draw to the next, to be reused while the replay does not change them.
        private static readonly Dictionary<Renderer, Material[]> RecordedRenderers = new();
        private static readonly Dictionary<Terrain, (Material Material, bool DrawTreesAndFoliage)> RecordedTerrains =
            new();

        // Hidden while the heatmap covers the whole preview, shown through a blended one.
        private static readonly HashSet<Graphic> HiddenGraphics = new();

        // The clear mode and color to give back, of the camera drawing the heatmap and, with HDRP, its
        // HDAdditionalCameraData.
        private static readonly Dictionary<Component, (int Mode, Color Color)> Backgrounds = new();
#if HDRP_ENABLED
        // Drawn over the background too, and the heatmap: off, with the frame settings to give back.
        private static readonly FrameSettingsField[] HiddenFrameSettings =
            { FrameSettingsField.AtmosphericScattering, FrameSettingsField.VolumetricClouds };

        private static readonly Dictionary<HDAdditionalCameraData,
            (bool Custom, FrameSettingsOverrideMask Mask, FrameSettings Settings)> RecordedFrameSettings = new();
#endif

        // Reused by every draw, on the main thread.
        private static readonly List<Material> Current = new();

        // The replay and heatmap the materials were last planned for.
        private static (PlayerContext Context, int SamplesVersion, object Heatmap, int HeatmapVersion) _swappedFor;

        private static Color _background;
        private static Camera _blendCamera;
        private static bool _drawing;

        /// <summary>Whether a heatmap is shown, see <see cref="Show"/>.</summary>
        public static bool IsShown { get; private set; }

        /// <summary>How much the heatmap shown covers the replay, from 0 to 1.</summary>
        public static float Opacity { get; private set; } = 1;

        /// <summary>
        /// Shows the heatmap whose materials are planned with <see cref="Swap(Renderer, List{Material})"/>, over
        /// <paramref name="background"/>, e.g. the color of no heat as the sky gets none. Called every frame.
        /// </summary>
        public static void Show(Color background, float opacity)
        {
            if (!IsShown)
            {
                RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
                RenderPipelineManager.endContextRendering += OnEndContextRendering;
                RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
                RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
                Camera.onPreRender += OnPreRender;
                Camera.onPostRender += OnPostRender;
                IsShown = true;
            }

            if ((opacity >= 1) != (Opacity >= 1))
            {
                foreach (var graphic in HiddenGraphics)
                {
                    if (graphic != null)
                        graphic.enabled = opacity < 1;
                }
            }

            _background = background;
            Opacity = Mathf.Clamp01(opacity);
        }

        /// <summary>Renders the heatmap with <paramref name="camera"/>, at once, e.g. to blend it over a preview.
        /// </summary>
        public static void Render(Camera camera)
        {
            _blendCamera = camera;
            try
            {
                camera.Render();
            }
            finally
            {
                _blendCamera = null;
            }
        }

        /// <summary>
        /// Whether the materials are already planned for <paramref name="heatmap"/> in this state of the replay, which
        /// only playing samples changes: otherwise the caller plans them again, and they are taken as planned for it.
        /// </summary>
        /// <param name="heatmapVersion">Changes whenever the heatmap does, e.g. its values on more receivers.</param>
        public static bool IsSwappedFor(PlayerContext ctx, object heatmap, int heatmapVersion)
        {
            var state = (ctx, ctx.SamplesVersion, heatmap, heatmapVersion);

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

        /// <summary>Hides a UI graphic, which no heatmap covers, while the heatmap covers the whole preview: the
        /// canvases are built once for all the cameras of a frame.</summary>
        public static void Hide(Graphic graphic)
        {
            if (!graphic.enabled || !HiddenGraphics.Add(graphic))
                return;

            if (Opacity >= 1)
                graphic.enabled = false;
        }

        // A render pipeline reads the cameras' backgrounds before it renders each of them: they are swapped for the
        // whole render, the materials for each camera's.
        private static void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            foreach (var camera in cameras)
            {
                if (DrawsHeatmap(camera))
                    SwapBackground(camera);
            }
        }

        private static void OnEndContextRendering(ScriptableRenderContext context, List<Camera> cameras) =>
            RestoreBackgrounds();

        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (DrawsHeatmap(camera))
                SwapMaterials();
        }

        private static void OnEndCameraRendering(ScriptableRenderContext context, Camera camera) =>
            RestoreMaterials();

        // The built-in pipeline's, for each camera.
        private static void OnPreRender(Camera camera)
        {
            if (!DrawsHeatmap(camera))
                return;

            SwapBackground(camera);
            SwapMaterials();
        }

        private static void OnPostRender(Camera camera)
        {
            RestoreMaterials();
            RestoreBackgrounds();
        }

        private static bool DrawsHeatmap(Camera camera) => Opacity > 0 && (camera == _blendCamera ||
            Opacity >= 1 && camera.TryGetComponent<PreviewCamera>(out _));

        private static void SwapMaterials()
        {
            if (_drawing)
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

        private static void SwapBackground(Camera camera)
        {
            SwapBackground(camera, ((int)CameraClearFlags.SolidColor, _background));
#if HDRP_ENABLED
            if (camera.TryGetComponent<HDAdditionalCameraData>(out var data))
            {
                SwapBackground(data, ((int)HDAdditionalCameraData.ClearColorMode.Color, _background.linear));
                SwapFrameSettings(data);
            }
#endif
        }

        private static void RestoreBackgrounds()
        {
            foreach (var (c, background) in Backgrounds)
            {
                if (c != null)
                    SetBackground(c, background);
            }

            Backgrounds.Clear();
#if HDRP_ENABLED
            foreach (var (data, recorded) in RecordedFrameSettings)
            {
                if (data == null)
                    continue;

                data.customRenderingSettings = recorded.Custom;
                data.renderingPathCustomFrameSettingsOverrideMask = recorded.Mask;
                data.renderingPathCustomFrameSettings = recorded.Settings;
            }

            RecordedFrameSettings.Clear();
#endif
        }

#if HDRP_ENABLED
        private static void SwapFrameSettings(HDAdditionalCameraData data)
        {
            var mask = data.renderingPathCustomFrameSettingsOverrideMask;
            var settings = data.renderingPathCustomFrameSettings;
            foreach (var field in HiddenFrameSettings)
            {
                mask.mask[(uint)field] = true;
                settings.SetEnabled(field, false);
            }

            RecordedFrameSettings.TryAdd(data, (data.customRenderingSettings,
                data.renderingPathCustomFrameSettingsOverrideMask, data.renderingPathCustomFrameSettings));
            data.customRenderingSettings = true;
            data.renderingPathCustomFrameSettingsOverrideMask = mask;
            data.renderingPathCustomFrameSettings = settings;
        }
#endif

        private static void SwapBackground(Component c, (int Mode, Color Color) swapped)
        {
            Backgrounds.TryAdd(c, GetBackground(c));
            SetBackground(c, swapped);
        }

        private static (int Mode, Color Color) GetBackground(Component c) => c switch
        {
#if HDRP_ENABLED
            HDAdditionalCameraData data => ((int)data.clearColorMode, data.backgroundColorHDR),
#endif
            Camera camera => ((int)camera.clearFlags, camera.backgroundColor),
            _ => throw new ArgumentException($"No background on {c.GetType()}.", nameof(c))
        };

        private static void SetBackground(Component c, (int Mode, Color Color) background)
        {
            switch (c)
            {
#if HDRP_ENABLED
                case HDAdditionalCameraData data:
                    data.clearColorMode = (HDAdditionalCameraData.ClearColorMode)background.Mode;
                    data.backgroundColorHDR = background.Color;
                    break;
#endif
                case Camera camera:
                    camera.clearFlags = (CameraClearFlags)background.Mode;
                    camera.backgroundColor = background.Color;
                    break;
            }
        }

        /// <summary>Hides the heatmap: forgets its materials and gives back what it hid, to the objects not destroyed
        /// since.</summary>
        public static void Restore()
        {
            if (IsShown)
            {
                RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
                RenderPipelineManager.endContextRendering -= OnEndContextRendering;
                RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
                RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
                Camera.onPreRender -= OnPreRender;
                Camera.onPostRender -= OnPostRender;
                IsShown = false;
            }

            // Should a camera be drawing it, e.g. hidden by a render callback.
            RestoreMaterials();
            RestoreBackgrounds();

            foreach (var graphic in HiddenGraphics)
            {
                if (graphic != null)
                    graphic.enabled = true;
            }

            SwappedRenderers.Clear();
            SwappedTerrains.Clear();
            RecordedRenderers.Clear();
            HiddenGraphics.Clear();
            Opacity = 1;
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
