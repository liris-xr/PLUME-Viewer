using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer
{
    /// <summary>
    /// Mixes a view's layer over what is below it, the viewport's render or the layers mixed under it, as the display
    /// shows them: in sRGB, the encoding the render is shown in, so that a layer at 50 % opacity looks half way between
    /// them. The UI blends in linear space, where a layer looks weaker than its opacity: the layer is mixed into an
    /// opaque image (see <see cref="Output"/>) the UI shows in its place, or that the next layer is mixed over.
    /// </summary>
    public sealed class LayerComposite : IDisposable
    {
        private static readonly int RenderProperty = Shader.PropertyToID("_PlumeRender");

        // Hidden/PLUME/ViewportComposite's pass mixing a layer over the render.
        private const int MixPass = 2;

        // One per composite: the texture below is set on it as the mix is recorded.
        private readonly Material _material = new(Resources.Load<Shader>("Shaders/ViewportComposite"))
            { hideFlags = HideFlags.HideAndDontSave };

        private RenderTexture _layer;

        /// <summary>The layer mixed over what is below it, of the layer's size; null before <see cref="Prepare"/>.
        /// </summary>
        public RenderTexture Output { get; private set; }

        /// <summary>Sets the layer to mix, whose alpha is its opacity, and the image it is mixed into, of its size.
        /// Called every frame.</summary>
        public void Prepare(RenderTexture layer)
        {
            _layer = layer;
            if (Output == null || Output.width != layer.width || Output.height != layer.height)
            {
                Release();
                Output = new RenderTexture(layer.width, layer.height, 0, RenderTextureFormat.ARGB32)
                    { name = "PLUME layer composite", hideFlags = HideFlags.HideAndDontSave };
            }

            // Filtered as the layer is when scaled.
            Output.filterMode = layer.filterMode;
        }

        /// <summary>Mixes the layer over <paramref name="below"/>, e.g. the render the viewport's camera just made,
        /// into <see cref="Output"/>.</summary>
        public void Mix(CommandBuffer cmd, Texture below)
        {
            _material.SetTexture(RenderProperty, below);
            cmd.Blit(_layer, Output, _material, MixPass);
        }

        public void Dispose()
        {
            CoreUtils.Destroy(_material);
            Release();
        }

        private void Release()
        {
            if (Output == null)
                return;

            Output.Release();
            CoreUtils.Destroy(Output);
            Output = null;
        }
    }
}
