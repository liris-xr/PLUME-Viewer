using System;
using System.Collections.Generic;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;
#if HDRP_ENABLED
using UnityEngine.Rendering.HighDefinition;
#endif
#if URP_ENABLED
using UnityEngine.Rendering.Universal;
#endif
using UnityEngine.UI;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// Shows a heatmap on the replayed objects in place of their materials, only while a camera draws the heatmap: the
    /// render pipeline draws it as it draws them, the same in all of them, and the replay and the rest of the viewer
    /// keep seeing the recorded materials. At full opacity the preview cameras draw the heatmap, a camera given to
    /// <see cref="Render"/> otherwise, to be blended over the preview; each draws the Buffers views' no surface style
    /// instead of the sky, with a quad of its own just inside its far plane, without the post-processing that would change its colors (e.g. tonemapping, bloom), and with
    /// HDRP at the exposure of the replay, which its dark background would otherwise brighten. The heatmap shown plans
    /// the materials again whenever the replay changes (see <see cref="IsSwappedFor"/>), and <see cref="Restore"/>
    /// forgets them, and gives back what it hid, once hidden.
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
        // Drawn over the background too, or changing the heatmap's colors: off, with the frame settings to give back.
        private static readonly FrameSettingsField[] HiddenFrameSettings =
        {
            FrameSettingsField.AtmosphericScattering, FrameSettingsField.VolumetricClouds,
            FrameSettingsField.Tonemapping, FrameSettingsField.ColorGrading, FrameSettingsField.Bloom,
            FrameSettingsField.LensFlareDataDriven,
            FrameSettingsField.Vignette, FrameSettingsField.ChromaticAberration, FrameSettingsField.FilmGrain,
            FrameSettingsField.DepthOfField, FrameSettingsField.MotionBlur
        };

        // The exposure (EV100) of the replay each preview camera shows, read back a frame or two late while it renders
        // the replay: the cameras drawing the heatmap over it keep it, once known, as the automatic exposure would
        // otherwise brighten the replay to make up for the heatmap's dark background.
        private static readonly Dictionary<Camera, float> SceneExposures = new();

        private static readonly Dictionary<HDAdditionalCameraData,
            (bool Custom, FrameSettingsOverrideMask Mask, FrameSettings Settings)> RecordedFrameSettings = new();
#endif
#if URP_ENABLED
        private static readonly Dictionary<UniversalAdditionalCameraData, bool> RecordedPostProcessing = new();
#endif

        // Reused by every draw, on the main thread.
        private static readonly List<Material> Current = new();

        // The replay and heatmap the materials were last planned for.
        private static (PlayerContext Context, int SamplesVersion, object Heatmap, int HeatmapVersion) _swappedFor;

        // The darker gray of the no surface style (NoSurface.hlsl), under the quads drawing it.
        private static readonly Color Background = new(0.14f, 0.14f, 0.14f);

        // The quad drawing the no surface style behind all a heatmap camera draws, as the sky has no material to swap,
        // only while that camera draws: not in the replay, nor for the other cameras.
        private static readonly Dictionary<Camera, MeshRenderer> Backdrops = new();
        private static Material _backdropMaterial;

        private static Camera _blendCamera;
        private static Camera _blendScene;
        private static bool _drawing;

        /// <summary>Whether a heatmap is shown, see <see cref="Show"/>.</summary>
        public static bool IsShown { get; private set; }

        /// <summary>How much the heatmap shown covers the replay, from 0 to 1.</summary>
        public static float Opacity { get; private set; } = 1;

        /// <summary>
        /// Shows the heatmap whose materials are planned with <see cref="Swap(Renderer, List{Material})"/>, over the
        /// no surface style. Called every frame.
        /// </summary>
        public static void Show(float opacity)
        {
            if (!IsShown)
            {
                RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
                RenderPipelineManager.endContextRendering += OnEndContextRendering;
                RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
                RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
                Camera.onPreCull += OnPreCull;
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

            Opacity = Mathf.Clamp01(opacity);
        }

        /// <summary>Renders the heatmap with <paramref name="camera"/>, at once, e.g. to blend it over a preview, at
        /// the exposure of <paramref name="scene"/>, the camera rendering that preview.</summary>
        public static void Render(Camera camera, Camera scene)
        {
            _blendCamera = camera;
            _blendScene = scene;
            try
            {
                camera.Render();
            }
            finally
            {
                _blendCamera = null;
                _blendScene = null;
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
            if (!DrawsHeatmap(camera))
            {
#if HDRP_ENABLED
                if (camera.TryGetComponent<PreviewCamera>(out _))
                    ReadSceneExposure(camera);
#endif
                return;
            }

            SwapMaterials(camera);
#if HDRP_ENABLED
            KeepSceneExposure(camera);
#endif
        }

        private static void OnEndCameraRendering(ScriptableRenderContext context, Camera camera) =>
            RestoreMaterials();

        // The built-in pipeline's, for each camera, before it culls the backdrop.
        private static void OnPreCull(Camera camera)
        {
            if (!DrawsHeatmap(camera))
                return;

            SwapBackground(camera);
            SwapMaterials(camera);
        }

        private static void OnPostRender(Camera camera)
        {
            RestoreMaterials();
            RestoreBackgrounds();
        }

        private static bool DrawsHeatmap(Camera camera) => Opacity > 0 && (camera == _blendCamera ||
            Opacity >= 1 && camera.TryGetComponent<PreviewCamera>(out _))
#if HDRP_ENABLED
            && KnowsSceneExposure(SceneOf(camera))
#endif
        ;

        // The camera rendering the replay the heatmap is drawn over.
        private static Camera SceneOf(Camera camera) => camera == _blendCamera ? _blendScene : camera;

        private static void SwapMaterials(Camera camera)
        {
            if (_drawing)
                return;

            _drawing = true;
            ShowBackdrop(camera);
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
            foreach (var backdrop in Backdrops.Values)
            {
                if (backdrop != null)
                    backdrop.enabled = false;
            }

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

        // Facing the camera just inside its far plane, over all its view, which every object is drawn over.
        private static void ShowBackdrop(Camera camera)
        {
            if (!Backdrops.TryGetValue(camera, out var backdrop) || backdrop == null)
            {
                if (_backdropMaterial == null)
                    _backdropMaterial = new Material(Resources.Load<Shader>("Shaders/HeatmapBackground"))
                        { hideFlags = HideFlags.HideAndDontSave };

                var go = new GameObject("Heatmap Background") { hideFlags = HideFlags.HideAndDontSave };
                go.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
                backdrop = go.AddComponent<MeshRenderer>();
                backdrop.sharedMaterial = _backdropMaterial;
                backdrop.shadowCastingMode = ShadowCastingMode.Off;
                backdrop.receiveShadows = false;
                backdrop.lightProbeUsage = LightProbeUsage.Off;
                backdrop.reflectionProbeUsage = ReflectionProbeUsage.Off;
                Backdrops[camera] = backdrop;
            }

            var t = backdrop.transform;
            var distance = camera.farClipPlane * 0.99f;
            var height = camera.orthographic
                ? 2 * camera.orthographicSize
                : 2 * distance * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            // Twice the view, for lens shift and the like.
            t.localScale = new Vector3(2 * height * camera.aspect, 2 * height, 1);
            t.SetPositionAndRotation(camera.transform.position + camera.transform.forward * distance,
                camera.transform.rotation);
            // In a layer the camera draws: its lowest.
            backdrop.gameObject.layer = Mathf.Max(0, (int)Mathf.Log(camera.cullingMask & -camera.cullingMask, 2));
            backdrop.enabled = true;
        }

        private static void SwapBackground(Camera camera)
        {
            SwapBackground(camera, ((int)CameraClearFlags.SolidColor, Background));
#if HDRP_ENABLED
            if (camera.TryGetComponent<HDAdditionalCameraData>(out var data))
            {
                SwapBackground(data, ((int)HDAdditionalCameraData.ClearColorMode.Color, Background.linear));
                SwapFrameSettings(data);
            }
#endif
#if URP_ENABLED
            if (camera.TryGetComponent<UniversalAdditionalCameraData>(out var urpData))
            {
                RecordedPostProcessing.TryAdd(urpData, urpData.renderPostProcessing);
                urpData.renderPostProcessing = false;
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
#if URP_ENABLED
            foreach (var (urpData, renderPostProcessing) in RecordedPostProcessing)
            {
                if (urpData != null)
                    urpData.renderPostProcessing = renderPostProcessing;
            }

            RecordedPostProcessing.Clear();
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

        // Null without HDRP's exposure control, whose exposure the heatmap's background does not change.
        private static RTHandle ExposureTexture(Camera camera) =>
            RenderPipelineManager.currentPipeline is HDRenderPipeline
                ? HDCamera.GetOrCreate(camera).GetCurrentFrameRT((int)HDCameraFrameHistoryType.Exposure)
                : null;

        private static bool KnowsSceneExposure(Camera scene) =>
            SceneExposures.ContainsKey(scene) || ExposureTexture(scene) == null;

        private static void ReadSceneExposure(Camera scene)
        {
            var texture = ExposureTexture(scene);
            if (texture == null)
                return;

            AsyncGPUReadback.Request(texture.rt, 0, request =>
            {
                // The texture holds the exposure multiplier, then the EV100.
                if (IsShown && !request.hasError && scene != null)
                    SceneExposures[scene] = request.GetData<Vector2>()[0].y;
            });
        }

        // The volumes were blended for the camera before it renders, and are again before its next render: its
        // exposure is fixed for this one.
        private static void KeepSceneExposure(Camera camera)
        {
            if (!SceneExposures.TryGetValue(SceneOf(camera), out var ev100))
                return;

            var exposure = HDCamera.GetOrCreate(camera).volumeStack.GetComponent<Exposure>();
            exposure.mode.Override(ExposureMode.Fixed);
            exposure.fixedExposure.Override(ev100);
            exposure.compensation.Override(0);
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
                Camera.onPreCull -= OnPreCull;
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

            foreach (var backdrop in Backdrops.Values)
            {
                if (backdrop != null)
                    UnityEngine.Object.DestroyImmediate(backdrop.gameObject);
            }

            Backdrops.Clear();
            SwappedRenderers.Clear();
            SwappedTerrains.Clear();
            RecordedRenderers.Clear();
            HiddenGraphics.Clear();
#if HDRP_ENABLED
            SceneExposures.Clear();
#endif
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
