using System;
using System.Collections.Generic;
using System.Linq;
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

        public static readonly PreviewHighlight Hover = new(OutlineWidth, 0.35f, () => ReplayObjects.PreviewCamera);

        /// <summary>
        /// The object a click in the preview would select, faintly: it is often a whole part of the scene, at the root
        /// of its hierarchy.
        /// </summary>
        public static readonly PreviewHighlight Preselection =
            new(OutlineWidth, 0.08f, () => ReplayObjects.PreviewCamera);

        private static readonly int OutlineColorProperty = Shader.PropertyToID("_OutlineColor");
        private static readonly int OutlineWidthProperty = Shader.PropertyToID("_OutlineWidth");
        private static readonly int FillAlphaProperty = Shader.PropertyToID("_FillAlpha");

        private static Material _outlineMaterial;

        // Width on screen, in pixels.
        private readonly float _outlineWidth;
        private readonly float _fillAlpha;
        private readonly Func<Camera> _camera;
        private VisualElement _overlay;
        private RenderTexture _mask;
        private RenderTexture _outline;
        private Func<IEnumerable<GameObject>> _targets;

        private PreviewHighlight(float outlineWidth, float fillAlpha, Func<Camera> camera)
        {
            _outlineWidth = outlineWidth;
            _fillAlpha = fillAlpha;
            _camera = camera;
        }

        /// <param name="camera">Camera rendering the preview the highlight is shown in.</param>
        public static PreviewHighlight ForSelection(Func<Camera> camera)
        {
            return new PreviewHighlight(OutlineWidth, 0, camera);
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
            if (_overlay.panel == null || !(_overlay.layout.width > 0))
                return;

            var renderers = ReplayObjects.IsAvailable && _targets != null
                ? _targets().Where(go => go != null).SelectMany(go => go.GetComponentsInChildren<Renderer>()).ToList()
                : new List<Renderer>();
            _overlay.style.display = renderers.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;

            if (renderers.Count == 0)
                return;

            var camera = _camera();
            var width = Mathf.Max(1, camera.pixelWidth);
            var height = Mathf.Max(1, camera.pixelHeight);

            if (_mask == null || _mask.width != width || _mask.height != height)
            {
                Release(ref _mask);
                Release(ref _outline);
                _mask = new RenderTexture(width, height, 24, RenderTextureFormat.R8);
                _outline = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
                _overlay.style.backgroundImage = Background.FromRenderTexture(_outline);
            }

            if (_outlineMaterial == null)
                _outlineMaterial = new Material(Resources.Load<Shader>("Shaders/Outline"))
                    { hideFlags = HideFlags.HideAndDontSave };

            ObjectIdRenderer.DrawSilhouette(_mask, camera, renderers);

            // The same width on screen, whatever the resolution of the render shown in the preview.
            var shownWidth = _overlay.layout.width > 0 ? _overlay.layout.width : width;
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
