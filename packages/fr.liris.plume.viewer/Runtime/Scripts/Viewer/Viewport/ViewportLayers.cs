using System;
using System.Linq;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// What a viewport draws over its render, in one order that the screen and its screenshots both follow, from the
    /// bottom: the view's layer, the eye gaze, the labels pinned to the render, the view's UI (not in screenshots), the
    /// cover of no view, the legend of the view's colors, then the indicators, the caption among them. Decides from
    /// the view shown whether the camera renders and whether the selection's outline is shown.
    /// </summary>
    public sealed class ViewportLayers : IDisposable
    {
        // Each label's bottom centre at its point, as the viewport-label style places it.
        private static readonly Vector2 LabelPivot = new(0.5f, 1);

        private readonly VisualElement _render;
        private readonly RenderTexture _rendered;
        private readonly Func<Camera> _camera;
        private readonly VisualElement _view = new() { pickingMode = PickingMode.Ignore };
        private readonly LayerComposite _composite;
        private readonly EyeGazeOverlay _gaze;
        private readonly VisualElement _cover = new() { pickingMode = PickingMode.Ignore };
        private readonly VisualElement _legends = new() { pickingMode = PickingMode.Ignore };
        private readonly ColormapLegend _legend = new();
        private readonly Label _caption = new() { pickingMode = PickingMode.Ignore };

        // From the bottom, each with how a screenshot draws it, none for the view's UI. The caption last, atop.
        private readonly (VisualElement Element, Action<IScreenshotCanvas> Draw)[] _layers;

        private ViewportSlots _slots;
        private bool _noView;

        // The camera the view was last updated for.
        private Camera _frameCamera;

        /// <param name="render">Shows the render, stretched to it.</param>
        /// <param name="rendered">The texture the viewport's cameras render into.</param>
        /// <param name="camera">The viewport's camera, or null while there is none.</param>
        /// <param name="progress">How far the view is generated, atop the caption.</param>
        /// <param name="message">What the viewport says of its view, under the caption.</param>
        public ViewportLayers(VisualElement render, RenderTexture rendered, Func<Camera> camera,
            VisualElement progress, VisualElement message)
        {
            _render = render;
            _rendered = rendered;
            _camera = camera;
            _composite = new LayerComposite(_view);
            _gaze = new EyeGazeOverlay(render, camera);
            _view.AddToClassList("viewport-overlay");
            Labels.AddToClassList("viewport-overlay");
            Overlay.AddToClassList("viewport-overlay");
            _cover.AddToClassList("preview-empty-analysis");
            // In a corner of the render, away from the caption.
            _legends.AddToClassList("colormap-legends");
            _legends.Add(_legend);
            _caption.AddToClassList("viewport-caption");

            _layers = new (VisualElement, Action<IScreenshotCanvas>)[]
            {
                (_view, canvas => canvas.Draw(BackgroundOf(_view))),
                (_gaze.Layer, DrawGaze),
                (Labels, DrawLabels),
                (Overlay, null),
                (_cover, canvas => canvas.Fill(_cover.resolvedStyle.backgroundColor)),
                (_legends, DrawLegend),
                (_caption, canvas => canvas.DrawLabel(_caption, Vector2.zero, Vector2.zero))
            };

            render.style.backgroundImage = Background.FromRenderTexture(rendered);
            // In this order under the indicators of the render's template (generating, buffering). Atop them, from the
            // top: how far the view is generated, the caption, then the viewport's message.
            for (var i = 0; i < _layers.Length - 1; i++)
                render.Insert(i, _layers[i].Element);
            var top = new VisualElement { pickingMode = PickingMode.Ignore };
            top.AddToClassList("viewport-top");
            top.Add(progress);
            top.Add(_caption);
            top.Add(message);
            render.Add(top);

            // Drawn once the camera rendered: by the render pipeline's hook, or the built-in one's.
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
            Camera.onPostRender += OnPostRender;
        }

        /// <summary>The views' UI over the render, see <see cref="ViewportSlots.Overlay"/>.</summary>
        public VisualElement Overlay { get; } = new() { pickingMode = PickingMode.Ignore };

        /// <summary>The labels pinned to the render, see <see cref="ViewportSlots.Labels"/>.</summary>
        public VisualElement Labels { get; } = new() { pickingMode = PickingMode.Ignore };

        /// <summary>Whether the camera renders: not while the view's layer covers the render, nor while no view is
        /// shown.</summary>
        public bool CameraRenders => !_noView && !CoversRender;

        /// <summary>Whether the selection's outline is hidden: over a view whose colors it would hide, or no view.
        /// </summary>
        public bool OutlineHidden => _noView || _slots is { HidesOutline: true };

        /// <summary>The eye gaze's layer, above the view's.</summary>
        internal VisualElement Gaze => _gaze.Layer;

        private bool CoversRender =>
            _slots != null && _slots.Layer != null && _slots.CoversRender && _slots.Opacity >= 1;

        /// <summary>
        /// Shows what the view's slots hold, or the cover of a kind of views showing none. Called once the view changed,
        /// and every frame once it was updated.
        /// </summary>
        /// <param name="viewName">The name of the view shown, above its legend; or null.</param>
        public void Show(ViewportSlots slots, bool noView, string viewName)
        {
            _slots = slots;
            _noView = noView;
            _frameCamera = _camera();
            _composite.Show(slots.Layer, _frameCamera, CoversRender);
            _view.style.display = slots.Layer != null ? DisplayStyle.Flex : DisplayStyle.None;
            // Its texture is drawn again every frame.
            _view.MarkDirtyRepaint();
            _caption.style.display = slots.Caption != null ? DisplayStyle.Flex : DisplayStyle.None;
            _caption.text = slots.Caption;
            _cover.style.display = noView ? DisplayStyle.Flex : DisplayStyle.None;
            if (slots.Legend is { } legend)
                _legend.Show(legend, viewName);
            else
                _legend.Hide();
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
            _composite.Dispose();
            _gaze.Dispose();
        }

        private static bool Shown(VisualElement element) => element.style.display != DisplayStyle.None;

        private static Texture BackgroundOf(VisualElement element) => element.resolvedStyle.backgroundImage.renderTexture;

        // Its texture, then the circle of the foveal angle, from the element's points to shares of the image.
        private void DrawGaze(IScreenshotCanvas canvas)
        {
            canvas.Draw(BackgroundOf(_gaze.Layer));
            var shown = _render.layout.size;
            var cursor = _gaze.Cursor;
            if (!Shown(cursor) || !(shown.y > 0))
                return;

            var rect = cursor.layout;
            canvas.DrawRing(new Rect(rect.x / shown.x, rect.y / shown.y, rect.width / shown.x, rect.height / shown.y),
                cursor.resolvedStyle.borderTopWidth / shown.y);
        }

        // At its distance from the render's bottom right corner.
        private void DrawLegend(IScreenshotCanvas canvas)
        {
            if (Shown(_legend))
                canvas.DrawInCorner(_legend, _render.worldBound.max - _legend.worldBound.max);
        }

        private void DrawLabels(IScreenshotCanvas canvas)
        {
            foreach (var label in Labels.Children().OfType<Label>().Where(Shown))
                canvas.DrawLabel(label, new Vector2(label.style.left.value.value, label.style.top.value.value) / 100,
                    LabelPivot);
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

        // Once the camera rendered, in this order: what the view draws then, e.g. from the camera's buffers, then its
        // layer mixed with the render. Null for another camera, or nothing to draw.
        private CommandBuffer AfterRender(Camera camera)
        {
            var draw = _slots?.AfterRender;
            if (camera != _frameCamera || draw == null && !_composite.Mixes(camera))
                return null;

            var cmd = new CommandBuffer { name = "PLUME viewport layers" };
            draw?.Invoke(cmd, camera);
            _composite.Mix(cmd, camera);
            return cmd;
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
