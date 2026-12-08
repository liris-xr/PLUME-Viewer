using System;
using NUnit.Framework;
using PLUME.Viewer;
using PLUME.Viewer.Visualizers;
using UnityEngine;

namespace PLUME.Tests
{
    public class ViewportScreenshotTests
    {
        [Test]
        public void DefaultNameHasTheRecordTimeAndView()
        {
            Assert.AreEqual("record_2026-12-04T08-55-31Z_t12.40s_depth", ViewportScreenshot.DefaultName(
                "C:/records/record_2026-12-04T08-55-31Z.plm", 12_400_000_000, "Depth"));
            Assert.AreEqual("viewport_t0.00s_world_position",
                ViewportScreenshot.DefaultName(null, 0, "World Position"));
            Assert.AreEqual("viewport_t0.00s_position_main_pb_ground_0_00_0_19.7",
                ViewportScreenshot.DefaultName(null, 0, "Position · Main → PB Ground · 0:00–0:19.7"));
        }

        [TestCase(270, 1f)]
        [TestCase(540, 1f)]
        [TestCase(1080, 2f)]
        [TestCase(8640, 4f)]
        public void TheCaptionScalesWithTheImageHeightOnly_WithinBounds(int height, float scale)
        {
            Assert.AreEqual(scale, ViewportScreenshot.CaptionScale(height));
        }

        [Test]
        public void SettingsSaveTheViewAndColormapByName()
        {
            var json = JsonUtility.ToJson(new BufferViewSettings
                { view = BufferView.WorldPosition, colormap = Colormap.Viridis });
            StringAssert.Contains("\"viewName\":\"WorldPosition\"", json);

            var read = JsonUtility.FromJson<BufferViewSettings>(json);
            Assert.AreEqual(BufferView.WorldPosition, read.view);
        }

        [Test]
        public void UnknownOrNumericNamesReadAsTheDefault()
        {
            var read = JsonUtility.FromJson<BufferViewSettings>("{\"viewName\":\"Gone\",\"colormapName\":\"3\"}");
            Assert.AreEqual(BufferView.Rgb, read.view);
            Assert.AreEqual(Colormap.Viridis, read.colormap);
        }

        [Test]
        public void DepthAtTheFarPlaneIsInfinite()
        {
            CollectionAssert.AreEqual(new[] { 2.5f, float.PositiveInfinity },
                RawView.Depth(new[] { 2.5f, 100f }, 100f));
        }

        [Test]
        public void WorldPositionsFollowThePixelRays()
        {
            var camera = new GameObject().AddComponent<Camera>();
            try
            {
                camera.transform.SetPositionAndRotation(new Vector3(1, 2, 3), Quaternion.Euler(0, 90, 0));
                camera.fieldOfView = 90;
                camera.aspect = 1;

                // The center pixel of a 1x1 image, 4 m ahead; the sky, none.
                var positions = RawView.WorldPositions(new[] { 4f }, 1, 1, camera.projectionMatrix,
                    camera.cameraToWorldMatrix, false, 1000);
                var expected = camera.transform.position + camera.transform.forward * 4;
                Assert.AreEqual(expected.x, positions[0], 1e-4f);
                Assert.AreEqual(expected.y, positions[1], 1e-4f);
                Assert.AreEqual(expected.z, positions[2], 1e-4f);

                var sky = RawView.WorldPositions(new[] { 1000f }, 1, 1, camera.projectionMatrix,
                    camera.cameraToWorldMatrix, false, 1000);
                Assert.IsTrue(float.IsNaN(sky[0]));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(camera.gameObject);
            }
        }

        [Test]
        public void MaskedIsNaNWhereThereIsNoSurface()
        {
            var masked = RawView.Masked(new[] { 0.2f, 0.3f, 0.5f, 1f, 9f, 9f, 9f, 0f }, 3);
            Assert.AreEqual(new[] { 0.2f, 0.3f, 0.5f }, new[] { masked[0], masked[1], masked[2] });
            Assert.IsTrue(float.IsNaN(masked[3]));
        }

        [Test]
        public void IdsKeepObjectAndTriangleAndRefuseInexactOnes()
        {
            CollectionAssert.AreEqual(new[] { 7f, 1234f, 0f, 0f },
                RawView.Ids(new[] { 7f, 1234f, 0f, 1f, 0f, 0f, 0f, 0f }));
            Assert.Throws<OverflowException>(() => RawView.Ids(new[] { 1f, RawView.MaxExactInteger, 0f, 1f }));
        }
    }
}
