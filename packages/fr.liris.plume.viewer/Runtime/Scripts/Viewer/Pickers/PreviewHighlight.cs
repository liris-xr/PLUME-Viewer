using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Highlights an object and its children in the preview with a tinted silhouette, drawn over the render and kept
    /// up to date while the replay or the camera moves. One object at a time.
    /// </summary>
    public static class PreviewHighlight
    {
        private const long UpdateIntervalMs = 33;
        private static readonly Color Tint = new(0.35f, 0.7f, 1f, 0.5f);

        private static VisualElement _overlay;
        private static IVisualElementScheduledItem _update;
        private static RenderTexture _mask;
        private static GameObject _target;

        /// <param name="preview">Element showing the preview camera's render, stretched to it.</param>
        public static void Show(VisualElement preview, GameObject target)
        {
            if (target == null)
            {
                Hide();
                return;
            }

            if (_overlay == null || _overlay.parent != preview)
            {
                Hide();
                _overlay = new VisualElement { pickingMode = PickingMode.Ignore };
                _overlay.style.position = Position.Absolute;
                _overlay.style.left = _overlay.style.top = _overlay.style.right = _overlay.style.bottom = 0;
                _overlay.style.unityBackgroundImageTintColor = Tint;
                preview.Add(_overlay);
                _update = _overlay.schedule.Execute(Render).Every(UpdateIntervalMs);
            }

            _target = target;
            Render();
        }

        public static void Hide()
        {
            _update?.Pause();
            _overlay?.RemoveFromHierarchy();
            _overlay = null;
            _target = null;

            if (_mask != null)
            {
                _mask.Release();
                Object.Destroy(_mask);
                _mask = null;
            }
        }

        private static void Render()
        {
            // Destroyed, e.g. by a jump back in time.
            if (_target == null || !ReplayObjects.IsAvailable)
            {
                Hide();
                return;
            }

            var camera = ReplayObjects.PreviewCamera;
            // Half the resolution is enough for a tint.
            var width = Mathf.Max(1, camera.pixelWidth / 2);
            var height = Mathf.Max(1, camera.pixelHeight / 2);

            if (_mask == null || _mask.width != width || _mask.height != height)
            {
                if (_mask != null)
                {
                    _mask.Release();
                    Object.Destroy(_mask);
                }

                _mask = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                _overlay.style.backgroundImage = Background.FromRenderTexture(_mask);
            }

            ObjectIdRenderer.DrawSilhouette(_mask, camera, _target.GetComponentsInChildren<Renderer>());
            _overlay.MarkDirtyRepaint();
        }
    }
}
