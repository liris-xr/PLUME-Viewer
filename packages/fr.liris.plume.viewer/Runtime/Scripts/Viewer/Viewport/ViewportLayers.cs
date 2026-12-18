using System;
using System.Collections.Generic;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// What a viewport draws over its render, in one order that the screen and its screenshots both follow, from the
    /// bottom: the views' layers, each mixed over those below it, the annotations (the views' and those of what every
    /// viewport shows, e.g. the eye gaze), the views' UI (not in screenshots), the cover of no view, the legends of the
    /// views' colors, the top view's first, then the indicators, the captions among them. Decides from the views shown
    /// whether the camera renders: not under a layer covering it at full opacity, nor what is under that layer; and
    /// whether the selection's outline is shown.
    /// </summary>
    public sealed class ViewportLayers : IDisposable
    {
        private readonly VisualElement _render;
        private readonly RenderTexture _rendered;
        private readonly Func<Camera> _camera;
        private readonly VisualElement _view = new() { pickingMode = PickingMode.Ignore };
        private readonly VisualElement _cover = new() { pickingMode = PickingMode.Ignore };
        private readonly VisualElement _legends = new() { pickingMode = PickingMode.Ignore };
        private readonly List<ColormapLegend> _legend = new();
        private readonly Label _caption = new() { pickingMode = PickingMode.Ignore };

        // From the bottom, each with how a screenshot draws it, none for the views' UI. The caption last, atop.
        private readonly (VisualElement Element, Action<IScreenshotCanvas> Draw)[] _layers;

        private static readonly List<(ViewportSlots, string)> NoneShown = new();
        private IReadOnlyList<(ViewportSlots Slots, string Name)> _shown = NoneShown;
        private bool _noView;

        // The layer covering the render, shown as it is, under those mixed over it; null while the camera renders.
        private RenderTexture _base;

        // Mixing each layer above the base, or above the render, from the bottom: those of the frame first.
        private readonly List<LayerComposite> _composites = new();
        private int _mixed;
        private int _mixedOverBaseFrame = -1;

        // The image shown: the base, or the top layer mixed over the others.
        private RenderTexture _image;

        // The captions shown, their text joined again once they change.
        private readonly List<string> _captions = new();

        // The camera the view was last updated for.
        private Camera _frameCamera;

        /// <param name="render">Shows the render, stretched to it.</param>
        /// <param name="rendered">The texture the viewport's cameras render into.</param>
        /// <param name="camera">The viewport's camera, or null while there is none.</param>
        /// <param name="message">What the viewport says of its views, under the caption.</param>
        public ViewportLayers(VisualElement render, RenderTexture rendered, Func<Camera> camera,
            VisualElement message)
        {
            _render = render;
            _rendered = rendered;
            _camera = camera;
            _view.AddToClassList("viewport-overlay");
            Overlay.AddToClassList("viewport-overlay");
            _cover.AddToClassList("preview-empty-analysis");
            // In a corner of the render, away from the caption.
            _legends.AddToClassList("colormap-legends");
            _caption.AddToClassList("viewport-caption");

            _layers = new (VisualElement, Action<IScreenshotCanvas>)[]
            {
                (_view, canvas => canvas.Draw(BackgroundOf(_view))),
                (Annotations.Element, Annotations.Compose),
                (Overlay, null),
                (_cover, canvas => canvas.Fill(_cover.resolvedStyle.backgroundColor)),
                (_legends, DrawLegend),
                (_caption, canvas => canvas.DrawLabel(_caption, Vector2.zero, Vector2.zero))
            };

            render.style.backgroundImage = Background.FromRenderTexture(rendered);
            // In this order under the indicators of the render's template (generating, buffering). Atop them, from the
            // top: the caption, then the viewport's message.
            for (var i = 0; i < _layers.Length - 1; i++)
                render.Insert(i, _layers[i].Element);
            var top = new VisualElement { pickingMode = PickingMode.Ignore };
            top.AddToClassList("viewport-top");
            top.Add(_caption);
            top.Add(message);
            render.Add(top);

            // Drawn once the camera rendered: by the render pipeline's hook, or the built-in one's.
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
            Camera.onPostRender += OnPostRender;
        }

        /// <summary>The views' UI over the render, see <see cref="ViewportSlots.Overlay"/>.</summary>
        public VisualElement Overlay { get; } = new() { pickingMode = PickingMode.Ignore };

        /// <summary>What the viewport shows at points of the world, see <see cref="ViewportSlots.Annotations"/>.
        /// </summary>
        public Annotations Annotations { get; } = new();

        /// <summary>Whether the camera renders: not while a view's layer covers the render, nor while no view is
        /// shown.</summary>
        public bool CameraRenders => !_noView && _base == null;

        /// <summary>The view's layer covering the render, which the camera then does not render; null for none.
        /// </summary>
        public RenderTexture CoveringLayer => _base;

        /// <summary>Whether the selection's outline is hidden: over a view whose colors it would hide, or no view.
        /// </summary>
        public bool OutlineHidden
        {
            get
            {
                for (var i = 0; i < _shown.Count; i++)
                {
                    if (_shown[i].Slots.HidesOutline)
                        return true;
                }

                return _noView;
            }
        }

        private static bool Covers(ViewportSlots slots) =>
            slots.Layer != null && slots.CoversRender && slots.Opacity >= 1;

        /// <summary>
        /// Shows what the views' slots hold, or the cover of a kind of views showing none. Called once the views
        /// changed, and every frame once they were updated.
        /// </summary>
        /// <param name="shown">The views' slots, the bottom one first, each with its view's name, above its legend.
        /// </param>
        public void Show(IReadOnlyList<(ViewportSlots Slots, string Name)> shown, bool noView)
        {
            _shown = shown;
            _noView = noView;
            _frameCamera = _camera();

            // Under the top layer covering the render, nothing is seen.
            var bottom = 0;
            _base = null;
            for (var i = shown.Count - 1; i >= 0; i--)
            {
                if (!Covers(shown[i].Slots))
                    continue;

                _base = shown[i].Slots.Layer;
                bottom = i + 1;
                break;
            }

            _mixed = 0;
            for (var i = bottom; i < shown.Count; i++)
            {
                if (shown[i].Slots.Layer is not { } layer)
                    continue;

                if (_mixed == _composites.Count)
                    _composites.Add(new LayerComposite());
                _composites[_mixed++].Prepare(layer);
            }

            // The camera renders no image to mix them over: mixed over the base now, once a frame.
            if (_base != null && _mixed > 0 && _mixedOverBaseFrame != Time.frameCount)
            {
                _mixedOverBaseFrame = Time.frameCount;
                var cmd = new CommandBuffer { name = "PLUME viewport layers" };
                MixLayers(cmd, _base);
                Graphics.ExecuteCommandBuffer(cmd);
                cmd.Release();
            }

            var image = _mixed > 0 ? _composites[_mixed - 1].Output : _base;
            if (image != _image)
            {
                _image = image;
                _view.style.backgroundImage = image != null ? Background.FromRenderTexture(image) : null;
            }

            _view.style.display = image != null ? DisplayStyle.Flex : DisplayStyle.None;
            // Its texture is drawn again every frame.
            _view.MarkDirtyRepaint();
            ShowCaptions();
            _cover.style.display = noView ? DisplayStyle.Flex : DisplayStyle.None;
            ShowLegends();
        }

        // Joined again once one changed only: shown every frame.
        private void ShowCaptions()
        {
            var count = 0;
            var changed = false;
            for (var i = 0; i < _shown.Count; i++)
            {
                if (_shown[i].Slots.Caption is not { } caption)
                    continue;

                if (count == _captions.Count)
                    _captions.Add(null);
                changed |= _captions[count] != caption;
                _captions[count++] = caption;
            }

            changed |= count != _captions.Count;
            _captions.RemoveRange(count, _captions.Count - count);
            _caption.style.display = count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (changed)
                _caption.text = count > 0 ? string.Join("\n", _captions) : null;
        }

        // The top view's legend first, as the views are stacked.
        private void ShowLegends()
        {
            var count = 0;
            for (var i = _shown.Count - 1; i >= 0; i--)
            {
                if (_shown[i].Slots.Legend is not { } legend)
                    continue;

                if (count == _legend.Count)
                {
                    _legend.Add(new ColormapLegend());
                    _legends.Add(_legend[count]);
                }

                _legend[count++].Show(legend, _shown[i].Name);
            }

            for (var i = count; i < _legend.Count; i++)
                _legend[i].Hide();
        }

        /// <summary>Draws the render and the layers shown over it, from the bottom, as the screen shows them.</summary>
        internal void Compose(IScreenshotCanvas canvas)
        {
            canvas.Copy(_rendered);
            foreach (var (element, draw) in _layers)
            {
                if (draw != null && Shown(element))
                    draw(canvas);
            }
        }

        public void Dispose()
        {
            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
            Camera.onPostRender -= OnPostRender;
            foreach (var composite in _composites)
                composite.Dispose();
            Annotations.Dispose();
        }

        private static bool Shown(VisualElement element) => element.style.display != DisplayStyle.None;

        private static Texture BackgroundOf(VisualElement element) => element.resolvedStyle.backgroundImage.renderTexture;

        // Each at its distance from the render's bottom right corner.
        private void DrawLegend(IScreenshotCanvas canvas)
        {
            foreach (var legend in _legend)
            {
                if (Shown(legend))
                    canvas.DrawInCorner(legend, _render.worldBound.max - legend.worldBound.max);
            }
        }

        private void OnEndCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (AfterRender(camera) is not { } cmd)
                return;

            context.ExecuteCommandBuffer(cmd);
            context.Submit();
            cmd.Release();
        }

        private void OnPostRender(Camera camera)
        {
            if (AfterRender(camera) is not { } cmd)
                return;

            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
        }

        // Once the camera rendered, in this order: what the views draw then, e.g. from the camera's buffers, then their
        // layers mixed over the render. Null for another camera, or nothing to draw.
        private CommandBuffer AfterRender(Camera camera)
        {
            var mixes = _base == null && _mixed > 0 && camera.targetTexture != null;
            var draws = false;
            for (var i = 0; i < _shown.Count; i++)
                draws |= _shown[i].Slots.AfterRender != null;
            if (camera != _frameCamera || !draws && !mixes)
                return null;

            var cmd = new CommandBuffer { name = "PLUME viewport layers" };
            for (var i = 0; i < _shown.Count; i++)
                _shown[i].Slots.AfterRender?.Invoke(cmd, camera);
            if (mixes)
                MixLayers(cmd, camera.targetTexture);
            return cmd;
        }

        // Each layer mixed over the one under it, the bottom one over below.
        private void MixLayers(CommandBuffer cmd, Texture below)
        {
            for (var i = 0; i < _mixed; i++)
            {
                _composites[i].Mix(cmd, below);
                below = _composites[i].Output;
            }
        }
    }

    /// <summary>
    /// The image a screenshot draws the layers of a viewport into, from the bottom: on the GPU, or recorded by the
    /// tests. Places are shares of the image, from its top left.
    /// </summary>
    internal interface IScreenshotCanvas
    {
        /// <summary>Starts the image with the render, at its size.</summary>
        void Copy(Texture render);

        /// <summary>Draws a layer stretched over the image, blended by its alpha; nothing for null.</summary>
        void Draw(Texture layer);

        /// <summary>Draws a white ring in <paramref name="bounds"/>, <paramref name="width"/> a share of the image's
        /// height wide, as a round element's border.</summary>
        void DrawRing(Rect bounds, float width);

        /// <summary>Draws the label's text on its box, in its style, sized by the image's height: the box's
        /// <paramref name="pivot"/>, a share of it, at <paramref name="pin"/>, kept off it by the box's margins.
        /// </summary>
        void DrawLabel(Label label, Vector2 pin, Vector2 pivot);

        /// <summary>
        /// Draws the element and what it holds as the screen lays them out, sized by the image's height as the labels
        /// (narrower than the image): their backgrounds, colors or images, and the texts of the labels. Its bottom
        /// right corner <paramref name="inset"/> points from the image's, as on screen from the render's.
        /// </summary>
        void DrawInCorner(VisualElement element, Vector2 inset);

        /// <summary>Covers the image with <paramref name="color"/>.</summary>
        void Fill(Color color);
    }
}
