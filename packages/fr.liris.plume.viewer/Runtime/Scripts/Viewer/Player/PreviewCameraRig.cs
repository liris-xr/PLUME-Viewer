using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Player
{
    /// <summary>
    /// The cameras of one preview, of which one at a time renders into the preview's own texture. Each preview of the
    /// main window has its own, so that previews can show the replay from different points of view.
    /// </summary>
    public sealed class PreviewCameraRig : IDisposable
    {
        public RenderTexture Texture { get; }
        public FreeCamera Free { get; }
        public TopViewCamera TopView { get; }
        public MainCamera Main { get; }

        /// <summary>The camera rendering into <see cref="Texture"/>, or null while the rig is unused.</summary>
        public PreviewCamera Current { get; private set; }

        // Clones are destroyed with the rig; the cameras of the scene are only disabled, for another preview to use.
        private readonly bool _ownsCameras;

        internal PreviewCameraRig(FreeCamera free, TopViewCamera topView, MainCamera main, bool ownsCameras)
        {
            // A depth buffer is required so the preview cameras have a depth attachment to test/write against;
            // without it opaque geometry draws in submission order (internal meshes bleed through surfaces), which is
            // most visible when replaying HDRP records.
            // HDR: its linear colors are exported unclamped.
            Texture = new RenderTexture(1920, 1080, 24, RenderTextureFormat.DefaultHDR);
            Free = free;
            TopView = topView;
            Main = main;
            _ownsCameras = ownsCameras;

            foreach (var camera in Cameras)
                camera.PreviewRenderTexture = Texture;

            main.Siblings = new PreviewCamera[] { free, topView };
        }

        private PreviewCamera[] Cameras => new PreviewCamera[] { Free, TopView, Main };

        public PreviewCamera Get(PreviewCameraType type)
        {
            return type switch
            {
                PreviewCameraType.Free => Free,
                PreviewCameraType.TopView => TopView,
                _ => Main
            };
        }

        public void SetCurrent(PreviewCameraType type)
        {
            var active = RenderTexture.active;
            RenderTexture.active = Texture;
            GL.Clear(true, true, Color.clear);
            RenderTexture.active = active;

            foreach (var camera in Cameras)
                camera.SetEnabled(false);

            Current = Get(type);
            Current.SetEnabled(true);
        }

        /// <summary>Resizes the texture, keeping it: the preview shows it.</summary>
        public void SetSize(int width, int height)
        {
            if (Texture.width == width && Texture.height == height)
                return;

            Texture.Release();
            Texture.width = width;
            Texture.height = height;
            Texture.Create();

            // A camera computes its aspect when its target is assigned, not when the target is resized.
            foreach (var camera in Cameras)
                camera.GetCamera().ResetAspect();
        }

        /// <summary>Stops rendering, e.g. when its preview is closed.</summary>
        public void Disable()
        {
            foreach (var camera in Cameras)
                camera.SetEnabled(false);

            Current = null;
        }

        public void Dispose()
        {
            Disable();
            Texture.Release();
            Object.Destroy(Texture);

            if (!_ownsCameras)
                return;

            foreach (var camera in Cameras)
                Object.Destroy(camera.gameObject);
        }
    }
}
