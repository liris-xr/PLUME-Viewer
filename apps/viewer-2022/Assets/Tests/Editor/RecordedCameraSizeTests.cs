using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Viewer.Player.Module.Unity;
using UnityEngine;

namespace PLUME.Tests
{
    public class RecordedCameraSizeTests
    {
        private static readonly Vector2Int Window = new(1920, 1080);
        private static readonly Vector2Int EyeTexture = new(2064, 2208);
        private static readonly Vector2Int NoXrDisplay = Vector2Int.zero;

        [Test]
        public void XrCamera_RenderedAtTheEyeTexture_NotItsMirrorsPixelRect()
        {
            Assert.AreEqual(EyeTexture, CameraPlayerModule.RenderedSize(Window, false,
                CameraStereoTargetEyeMask.Both, EyeTexture));
            Assert.AreEqual(EyeTexture, CameraPlayerModule.RenderedSize(Window, false,
                CameraStereoTargetEyeMask.Left, EyeTexture));
        }

        [Test]
        public void CameraRenderingToATexture_RenderedAtItsPixelRect_MeasuredInTheTexture()
        {
            var texture = new Vector2Int(512, 512);
            Assert.AreEqual(texture, CameraPlayerModule.RenderedSize(texture, true,
                CameraStereoTargetEyeMask.Both, EyeTexture));
        }

        [Test]
        public void CameraNotTargetingAnEye_RenderedAtItsPixelRect()
        {
            Assert.AreEqual(Window, CameraPlayerModule.RenderedSize(Window, false,
                CameraStereoTargetEyeMask.None, EyeTexture));
        }

        [Test]
        public void WithoutAnXrDisplay_RenderedAtItsPixelRect()
        {
            Assert.AreEqual(Window, CameraPlayerModule.RenderedSize(Window, false,
                CameraStereoTargetEyeMask.Both, NoXrDisplay));
        }
    }
}
