using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// Shows a view's layer over its viewport's render, their colors mixed as the display shows them: in sRGB, the
    /// encoding the render is shown in, so that a layer at 50 % opacity looks half way between them. The UI blends in
    /// linear space, where a layer looks weaker than its opacity: a layer that does not cover the render is mixed with
    /// it once the camera rendered it, in an opaque image the UI shows in its place. Works with any render pipeline.
    /// </summary>
    public sealed class LayerComposite : IDisposable
    {
        private static readonly int RenderProperty = Shader.PropertyToID("_PlumeRender");

        // Hidden/PLUME/ViewportComposite's pass mixing a layer over the render.
        private const int MixPass = 2;

        private readonly VisualElement _image;
        private readonly Material _material = new(Resources.Load<Shader>("Shaders/ViewportComposite"))
            { hideFlags = HideFlags.HideAndDontSave };

        private RenderTexture _layer;
        private RenderTexture _mixed;

        // The image's background: the layer, or the image mixed with the render.
        private RenderTexture _shown;

        // The camera whose render the layer is mixed with, null while the layer covers it.
        private Camera _camera;

        /// <param name="image">Shows the layer, stretched over the render.</param>
        public LayerComposite(VisualElement image)
        {
            _image = image;
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
            Camera.onPostRender += OnPostRender;
        }

        /// <summary>
        /// Shows <paramref name="layer"/>, whose alpha is its opacity: as it is when it covers the render, which the
        /// camera then skips; else mixed with what <paramref name="camera"/> renders, each time it renders. Called
        /// every frame.
        /// </summary>
        public void Show(RenderTexture layer, Camera camera, bool coversRender)
        {
            _layer = layer;
            _camera = coversRender ? null : camera;
            var shown = layer == null || coversRender ? layer : Mixed(layer.width, layer.height, layer.filterMode);
            if (shown == _shown)
                return;

            _shown = shown;
            _image.style.backgroundImage = shown != null ? Background.FromRenderTexture(shown) : null;
        }

        public void Dispose()
        {
            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
            Camera.onPostRender -= OnPostRender;
            CoreUtils.Destroy(_material);
            if (_mixed == null)
                return;

            _mixed.Release();
            CoreUtils.Destroy(_mixed);
        }

        private void OnEndCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (Mix(camera) is not { } cmd)
                return;

            context.ExecuteCommandBuffer(cmd);
            context.Submit();
            cmd.Release();
        }

        private void OnPostRender(Camera camera)
        {
            if (Mix(camera) is not { } cmd)
                return;

            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
        }

        // Mixes the layer over the render the camera just made, or null for another camera.
        private CommandBuffer Mix(Camera camera)
        {
            if (camera != _camera || _layer == null || _mixed == null || camera.targetTexture == null)
                return null;

            _material.SetTexture(RenderProperty, camera.targetTexture);
            var cmd = new CommandBuffer { name = "PLUME layer composite" };
            cmd.Blit(_layer, _mixed, _material, MixPass);
            return cmd;
        }

        // The image shown, of that size, filtered as the layer is when scaled.
        private RenderTexture Mixed(int width, int height, FilterMode filter)
        {
            if (_mixed == null || _mixed.width != width || _mixed.height != height)
            {
                if (_mixed != null)
                {
                    _mixed.Release();
                    CoreUtils.Destroy(_mixed);
                }

                _mixed = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
                    { name = "PLUME layer composite", hideFlags = HideFlags.HideAndDontSave };
            }

            _mixed.filterMode = filter;
            return _mixed;
        }
    }
}
