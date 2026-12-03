using UnityEngine;

namespace PLUME.Viewer
{
    /// <summary>
    /// Orthographic camera looking down, moved by its preview (see <see cref="PreviewNavigation"/>): it pans, zooms,
    /// and flies with WASD/QE while <see cref="Flying"/>.
    /// </summary>
    public class TopViewCamera : FlyingPreviewCamera
    {
        private const float MinOrthographicSize = 0.5f;

        protected override void Fly(Vector2 move, float vertical, float distance)
        {
            transform.position += new Vector3(move.x, vertical, move.y) * distance;
        }

        /// <summary>Moves sideways so that the scene under the pointer follows it.</summary>
        /// <param name="delta">Pointer movement, in pixels, y down.</param>
        /// <param name="viewHeight">Height of the preview, in the pixels of <paramref name="delta"/>.</param>
        public void Pan(Vector2 delta, float viewHeight)
        {
            var worldPerPixel = 2 * GetCamera().orthographicSize / Mathf.Max(1, viewHeight);
            var t = transform;
            t.position += (-t.right * delta.x + t.up * delta.y) * worldPerPixel;
        }

        /// <param name="amount">Positive to zoom in, e.g. a wheel step.</param>
        public void Zoom(float amount)
        {
            GetCamera().orthographicSize = Mathf.Max(MinOrthographicSize,
                GetCamera().orthographicSize * Mathf.Pow(0.85f, amount));
        }

        /// <summary>Centers <paramref name="bounds"/> and zooms to show them whole.</summary>
        public void Frame(Bounds bounds)
        {
            var position = transform.position;
            transform.position = new Vector3(bounds.center.x, position.y, bounds.center.z);
            var extents = Mathf.Max(bounds.extents.z, bounds.extents.x / Mathf.Max(0.01f, GetCamera().aspect));
            GetCamera().orthographicSize = Mathf.Max(MinOrthographicSize, extents * 1.2f);
        }

        public override PreviewCameraType GetCameraType()
        {
            return PreviewCameraType.TopView;
        }

        public override void ResetView()
        {
            transform.position = new Vector3(0, 3.25f, -4);
            GetCamera().orthographicSize = 7;
        }
    }
}