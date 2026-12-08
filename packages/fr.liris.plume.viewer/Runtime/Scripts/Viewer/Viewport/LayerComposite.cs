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
    /// it once the camera rendered it (see <see cref="Mix"/>), in an opaque image the UI shows in its place.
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
        }

        /// <summary>
        /// Shows <paramref name="layer"/>, whose alpha is its opacity: as it is when it covers the render, which the
        /// camera then skips; else mixed with what <paramref name="camera"/> renders, by <see cref="Mix"/>. Called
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

        /// <summary>Whether the layer is mixed with what <paramref name="camera"/> renders.</summary>
        public bool Mixes(Camera camera) =>
            camera == _camera && _layer != null && _mixed != null && camera.targetTexture != null;

        /// <summary>Mixes the layer over the render <paramref name="camera"/> just made, into the image shown; nothing
        /// for another camera.</summary>
        public void Mix(CommandBuffer cmd, Camera camera)
        {
            if (!Mixes(camera))
                return;

            _material.SetTexture(RenderProperty, camera.targetTexture);
            cmd.Blit(_layer, _mixed, _material, MixPass);
        }

        public void Dispose()
        {
            CoreUtils.Destroy(_material);
            if (_mixed == null)
                return;

            _mixed.Release();
            CoreUtils.Destroy(_mixed);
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
