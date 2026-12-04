using System;
using System.Collections.Generic;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// Shows the <see cref="Result"/> over a preview, kept up to date like a <see cref="Visualizers.EyeGazeOverlay"/>:
    /// the receivers in the heatmap's colors, hidden by the other surfaces, the record's materials left untouched.
    /// </summary>
    public sealed class MeshHeatmapOverlay : IDisposable
    {
        private static readonly int ObjectToWorldProperty = Shader.PropertyToID("_PlumeObjectToWorld");
        private static readonly int ViewProjectionProperty = Shader.PropertyToID("_PlumeViewProjection");
        private static readonly int CameraPositionProperty = Shader.PropertyToID("_PlumeCameraPosition");
        private static readonly int MinValueProperty = Shader.PropertyToID("samples_min_value");
        private static readonly int MaxValueProperty = Shader.PropertyToID("samples_max_value");

        /// <summary>The heatmap the previews show, null when none is.</summary>
        public static MeshHeatmapResult Result;

        /// <summary>Opacity of the heatmap over the previews, from 0 to 1.</summary>
        public static float Opacity { get; private set; } = 1;

        private static event Action OpacityChanged;

        private static Material _material;

        // Reused by every draw, on the main thread.
        private static readonly CommandBuffer CommandBuffer = new() { name = "PLUME mesh heatmap" };
        private static readonly List<Material> Materials = new();

        private readonly VisualElement _preview;
        private readonly Func<Camera> _camera;
        private readonly VisualElement _overlay = new() { pickingMode = PickingMode.Ignore };
        private RenderTexture _target;

        /// <param name="preview">Element showing the preview camera's render, stretched to it.</param>
        /// <param name="camera">Camera rendering the preview.</param>
        public MeshHeatmapOverlay(VisualElement preview, Func<Camera> camera)
        {
            _preview = preview;
            _camera = camera;
            _overlay.style.position = UnityEngine.UIElements.Position.Absolute;
            _overlay.style.left = _overlay.style.top = _overlay.style.right = _overlay.style.bottom = 0;
            // Under the preview's indicators and the other overlays.
            preview.Insert(0, _overlay);
            Application.onBeforeRender += Render;
        }

        /// <summary>A slider of <see cref="Opacity"/>, kept in sync with the others.</summary>
        public static Slider CreateOpacitySlider()
        {
            var slider = new Slider("Opacity", 0, 1) { value = Opacity, showInputField = true };
            slider.RegisterValueChangedCallback(evt =>
            {
                Opacity = evt.newValue;
                OpacityChanged?.Invoke();
            });
            OpacityChanged += () => slider.SetValueWithoutNotify(Opacity);
            return slider;
        }

        public void Dispose()
        {
            Application.onBeforeRender -= Render;
            _overlay.RemoveFromHierarchy();

            if (_target == null)
                return;

            _target.Release();
            UnityEngine.Object.Destroy(_target);
            _target = null;
        }

        private void Render()
        {
            var camera = _camera();
            // Not while the preview is gone or hidden (e.g. in another tab), nor while no heatmap is shown.
            var shown = _preview.panel != null && _preview.layout.width > 0 && camera != null && Result != null &&
                        ReplayObjects.IsAvailable;
            _overlay.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;

            if (!shown)
                return;

            // shortcut: in points, not pixels (Unity 2022 has no scaledPixelsPerPoint), a bit soft on scaled panels.
            var width = Mathf.Max(1, Mathf.RoundToInt(_preview.layout.width));
            var height = Mathf.Max(1, Mathf.RoundToInt(_preview.layout.height));

            if (_target == null || _target.width != width || _target.height != height)
            {
                if (_target != null)
                {
                    _target.Release();
                    UnityEngine.Object.Destroy(_target);
                }

                _target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                _overlay.style.backgroundImage = Background.FromRenderTexture(_target);
            }

            _overlay.style.opacity = Opacity;
            Draw(_target, camera, Result);
            _overlay.MarkDirtyRepaint();
        }

        // Every renderer the camera shows: the receivers with their values, the others in the depth only.
        private static void Draw(RenderTexture target, Camera camera, MeshHeatmapResult result)
        {
            if (_material == null)
                _material = new Material(Resources.Load<Shader>("Shaders/MeshHeatmap"))
                    { hideFlags = HideFlags.HideAndDontSave };

            var ctx = Player.Player.Instance.GetMainPlayerContext();
            var cmd = CommandBuffer;
            cmd.Clear();
            cmd.SetRenderTarget(target);
            cmd.ClearRenderTarget(true, true, Color.clear);
            cmd.SetGlobalMatrix(ViewProjectionProperty,
                GL.GetGPUProjectionMatrix(camera.projectionMatrix, true) * camera.worldToCameraMatrix);
            cmd.SetGlobalVector(CameraPositionProperty, camera.transform.position);
            cmd.SetGlobalBuffer(MinValueProperty, result.MinValueBuffer);
            cmd.SetGlobalBuffer(MaxValueProperty, result.MaxValueBuffer);

            foreach (var r in ReplayObjects.Renderers)
            {
                if (!ObjectIdRenderer.IsDrawn(r, camera))
                    continue;

                var values = ValuesOf(ctx, r, result);
                cmd.SetGlobalMatrix(ObjectToWorldProperty, ObjectIdRenderer.DrawMatrix(r));

                // One submesh per material, as the renderer draws them.
                r.GetSharedMaterials(Materials);
                var subMeshCount = Mathf.Max(1, Materials.Count);
                for (var subMesh = 0; subMesh < subMeshCount; subMesh++)
                    cmd.DrawRenderer(r, _material, subMesh, values?.Bind(cmd, subMesh) ?? 0);
            }

            Graphics.ExecuteCommandBuffer(cmd);
        }

        // The values of the renderer's mesh in the result, null if it has none.
        private static MeshHeatmapValues ValuesOf(PlayerContext ctx, Renderer r, MeshHeatmapResult result)
        {
            var mesh = r switch
            {
                SkinnedMeshRenderer smr => smr.sharedMesh,
                _ => r.TryGetComponent<MeshFilter>(out var meshFilter) ? meshFilter.sharedMesh : null
            };

            if (mesh == null)
                return null;

            var gameObjectIdentifier = ctx.GetRecordIdentifier(r.gameObject.GetInstanceID());
            var meshIdentifier = ctx.GetRecordIdentifier(mesh.GetInstanceID());

            if (gameObjectIdentifier == Guid.Empty || meshIdentifier == Guid.Empty)
                return null;

            // As the generation keys them, see MeshHeatmapResult.MeshValues.
            return result.MeshValues.GetValueOrDefault(HashCode.Combine(gameObjectIdentifier, meshIdentifier));
        }
    }
}
