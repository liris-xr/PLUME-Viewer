using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Highlights an object and its children in a preview, drawn over the render and kept up to date while the
    /// replay or the camera moves: <see cref="Hover"/> outlines and fills the object under the pointer in the active
    /// preview, a highlight made with <see cref="ForSelection"/> only outlines the selected one in its preview.
    /// </summary>
    public sealed class PreviewHighlight
    {
        // The accent of the viewer's UI, e.g. of the selected tab.
        private static readonly Color Color = new(58 / 255f, 121 / 255f, 187 / 255f);

        // Width on screen, in pixels.
        private const float OutlineWidth = 4f;

        public static readonly PreviewHighlight Hover = new(OutlineWidth, 0.35f, () => ReplayObjects.PreviewCamera,
            () => Viewport.Active?.Layers.OutlineHidden == true);

        private static readonly int OutlineColorProperty = Shader.PropertyToID("_OutlineColor");
        private static readonly int OutlineWidthProperty = Shader.PropertyToID("_OutlineWidth");
        private static readonly int FillAlphaProperty = Shader.PropertyToID("_FillAlpha");

        private static Material _outlineMaterial;

        // Width on screen, in pixels.
        private readonly float _outlineWidth;
        private readonly float _fillAlpha;
        private readonly Func<Camera> _camera;
        private readonly Func<bool> _hidden;
        private VisualElement _overlay;
        private RenderTexture _mask;
        private RenderTexture _outline;
        private Func<IEnumerable<GameObject>> _targets;

        // Reused by every render.
        private readonly List<Renderer> _renderers = new();
        private static readonly List<Renderer> ChildRenderers = new();

        private PreviewHighlight(float outlineWidth, float fillAlpha, Func<Camera> camera, Func<bool> hidden)
        {
            _outlineWidth = outlineWidth;
            _fillAlpha = fillAlpha;
            _camera = camera;
            _hidden = hidden;
        }

        /// <param name="camera">Camera rendering the preview the highlight is shown in.</param>
        /// <param name="hidden">Whether the preview shows no highlight, e.g. over a view whose colors an outline would
        /// hide, see <see cref="ViewportLayers.OutlineHidden"/>.</param>
        public static PreviewHighlight ForSelection(Func<Camera> camera, Func<bool> hidden)
        {
            return new PreviewHighlight(OutlineWidth, 0, camera, hidden);
        }

        /// <param name="preview">Element showing the preview camera's render, stretched to it.</param>
        public void Show(VisualElement preview, GameObject target)
        {
            Show(preview, () => target);
        }

        /// <param name="target">The object, looked up again at every update: e.g. by its GUID, so that it is still
        /// outlined once replayed again after a jump in time. Null while there is none.</param>
        public void Show(VisualElement preview, Func<GameObject> target)
        {
            Show(preview, () => target() is { } go ? new[] { go } : Array.Empty<GameObject>());
        }

        /// <param name="targets">The objects, looked up again at every update, like a single target.</param>
        public void Show(VisualElement preview, Func<IEnumerable<GameObject>> targets)
        {
            if (_overlay == null || _overlay.parent != preview)
            {
                Hide();
                _overlay = new VisualElement { pickingMode = PickingMode.Ignore };
                _overlay.style.position = Position.Absolute;
                _overlay.style.left = _overlay.style.top = _overlay.style.right = _overlay.style.bottom = 0;
                preview.Add(_overlay);
                // Every frame once the camera has moved and before it renders, whatever the render pipeline: a mask
                // drawn less often or earlier lags behind the moving image.
                Application.onBeforeRender += Render;
            }

            _targets = targets;
            Render();
        }

        public void Hide()
        {
            Application.onBeforeRender -= Render;
            _overlay?.RemoveFromHierarchy();
            _overlay = null;
            _targets = null;
            Release(ref _mask);
            Release(ref _outline);
        }

        private void Render()
        {
            // The preview is gone (e.g. its window closed) or hidden (e.g. in another tab).
            // The preview's width, not the overlay's: none while the overlay is hidden, which would keep it hidden.
            if (_overlay.panel == null || !(_overlay.parent.layout.width > 0))
                return;

            _renderers.Clear();

            if (ReplayObjects.IsAvailable && _targets != null && !_hidden())
            {
                foreach (var go in _targets())
                {
                    if (go == null)
                        continue;

                    go.GetComponentsInChildren(ChildRenderers);
                    _renderers.AddRange(ChildRenderers);
                }

                // Not those the user hid, which the preview doesn't show.
                if (ReplayObjects.HiddenObjects.Of(ReplayObjects.MainReplay) is { } hidden)
                    _renderers.RemoveAll(hidden);
            }

            _overlay.style.display = _renderers.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;

            if (_renderers.Count == 0)
                return;

            var camera = _camera();
            var width = Mathf.Max(1, camera.pixelWidth);
            var height = Mathf.Max(1, camera.pixelHeight);

            if (_mask == null || _mask.width != width || _mask.height != height)
            {
                Release(ref _mask);
                Release(ref _outline);
                // Linear: R8 in sRGB is not supported everywhere, e.g. by the built-in pipeline on DirectX.
                _mask = new RenderTexture(width, height, 24, RenderTextureFormat.R8, RenderTextureReadWrite.Linear);
                _outline = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
                _overlay.style.backgroundImage = Background.FromRenderTexture(_outline);
            }

            if (_outlineMaterial == null)
                _outlineMaterial = new Material(Resources.Load<Shader>("Shaders/Outline"))
                    { hideFlags = HideFlags.HideAndDontSave };

            ObjectIdRenderer.DrawSilhouette(_mask, camera, _renderers);

            // The same width on screen, whatever the resolution of the render shown in the preview.
            var shownWidth = _overlay.parent.layout.width;
            // Written to a texture encoded as sRGB in linear color space, which a UI color already is.
            _outlineMaterial.SetColor(OutlineColorProperty,
                QualitySettings.activeColorSpace == ColorSpace.Linear ? Color.linear : Color);
            _outlineMaterial.SetFloat(OutlineWidthProperty, _outlineWidth * width / shownWidth);
            _outlineMaterial.SetFloat(FillAlphaProperty, _fillAlpha);
            Graphics.Blit(_mask, _outline, _outlineMaterial);
            _overlay.MarkDirtyRepaint();
        }

        private static void Release(ref RenderTexture texture)
        {
            if (texture == null)
                return;

            texture.Release();
            UnityEngine.Object.Destroy(texture);
            texture = null;
        }
    }
}
