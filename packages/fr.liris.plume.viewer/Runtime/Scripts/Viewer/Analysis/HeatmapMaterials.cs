using System;
using System.Collections.Generic;
using PLUME.Viewer.Player;
using UnityEngine;
#if HDRP_ENABLED
using UnityEngine.Rendering.HighDefinition;
#endif
using UnityEngine.UI;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// Shows a heatmap on the replayed objects in place of their materials, which it remembers to give them back: the
    /// render pipeline draws the heatmap as it draws them, the same in all of them. The heatmap shown swaps them again
    /// whenever the replay changes (see <see cref="IsSwappedFor"/>), since it may give them their recorded materials
    /// again, and <see cref="Restore"/> gives them all back once it is hidden. The preview cameras may clear to a
    /// neutral background instead of drawing the sky, the same way (see <see cref="SwapBackgrounds"/>).
    /// </summary>
    public static class HeatmapMaterials
    {
        // A grey, which no heatmap color map has: neither the blue to red hues nor the white to red interactions.
        private static readonly Color Background = new(0.5f, 0.5f, 0.5f);

        // The materials swapped in, and those to give back.
        private static readonly Dictionary<Renderer, (Material[] Swapped, Material[] Recorded)> Renderers = new();

        private static readonly Dictionary<Terrain, (Material Swapped, Material Recorded, bool DrawTreesAndFoliage)>
            Terrains = new();

        private static readonly HashSet<Graphic> HiddenGraphics = new();

        // The clear mode and color to give back, of each preview Camera and, with HDRP, HDAdditionalCameraData.
        private static readonly Dictionary<Component, (int Mode, Color Color)> Backgrounds = new();

        // Reused by every swap of the backgrounds, on the main thread.
        private static Camera[] _cameras = Array.Empty<Camera>();
#if HDRP_ENABLED
        // Drawn over the background too, and the heatmap: off, with the frame settings to give back.
        private static readonly FrameSettingsField[] HiddenFrameSettings =
            { FrameSettingsField.AtmosphericScattering, FrameSettingsField.VolumetricClouds };

        private static readonly Dictionary<HDAdditionalCameraData,
            (bool Custom, FrameSettingsOverrideMask Mask, FrameSettings Settings)> RecordedFrameSettings = new();
#endif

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

        /// <summary>
        /// Clears the preview cameras to a neutral grey, when <paramref name="solid"/>, or gives them back their
        /// background. Called every frame: the replay may give the main preview camera the recorded one again.
        /// </summary>
        public static void SwapBackgrounds(bool solid)
        {
            if (!solid)
            {
                RestoreBackgrounds();
                return;
            }

            // The cameras rendering this frame; one enabled later is swapped before it renders.
            if (_cameras.Length < Camera.allCamerasCount)
                _cameras = new Camera[Camera.allCamerasCount];

            for (var i = Camera.GetAllCameras(_cameras) - 1; i >= 0; i--)
            {
                var camera = _cameras[i];
                if (!camera.TryGetComponent<PreviewCamera>(out _))
                    continue;

                SwapBackground(camera, ((int)CameraClearFlags.SolidColor, Background));
#if HDRP_ENABLED
                if (camera.TryGetComponent<HDAdditionalCameraData>(out var data))
                {
                    SwapBackground(data, ((int)HDAdditionalCameraData.ClearColorMode.Color, Background.linear));
                    SwapFrameSettings(data);
                }
#endif
            }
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

            // As for the backgrounds.
            if (data.customRenderingSettings && mask.mask == data.renderingPathCustomFrameSettingsOverrideMask.mask &&
                settings == data.renderingPathCustomFrameSettings)
                return;

            RecordedFrameSettings[data] = (data.customRenderingSettings, data.renderingPathCustomFrameSettingsOverrideMask,
                data.renderingPathCustomFrameSettings);
            data.customRenderingSettings = true;
            data.renderingPathCustomFrameSettingsOverrideMask = mask;
            data.renderingPathCustomFrameSettings = settings;
        }
#endif

        private static void SwapBackground(Component c, (int Mode, Color Color) swapped)
        {
            var current = GetBackground(c);

            // As for the materials: values other than those swapped in are the replay's, given back by Restore.
            if (current == swapped)
                return;

            Backgrounds[c] = current;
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

        /// <summary>Gives back what the heatmap swapped or hid, to the objects not destroyed since.</summary>
        public static void Restore()
        {
            RestoreBackgrounds();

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
