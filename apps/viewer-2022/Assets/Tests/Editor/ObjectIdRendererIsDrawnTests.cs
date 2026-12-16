using NUnit.Framework;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UI;

namespace PLUME.Tests
{
    /// <summary>The terrains and UI graphics a viewport's redraw draws, also deactivated with the main replay's roots
    /// while a generation replays in its place.</summary>
    public class ObjectIdRendererIsDrawnTests
    {
        private GameObject _root;
        private Camera _camera;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Root");
            _camera = new GameObject("Camera").AddComponent<Camera>();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_camera.gameObject);
        }

        private Image WorldSpaceImage()
        {
            var canvas = new GameObject("Canvas").AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.transform.SetParent(_root.transform, false);
            var image = new GameObject("Image").AddComponent<Image>();
            image.transform.SetParent(canvas.transform, false);
            return image;
        }

        [Test]
        public void ADeactivatedGraphicIsDrawnWhenActiveInTheReplay()
        {
            var image = WorldSpaceImage();
            _root.SetActive(false);

            Assert.That(ObjectIdRenderer.IsDrawn(image, _camera), Is.False);
            Assert.That(ObjectIdRenderer.IsDrawn(image, _camera, _ => true), Is.True);
            Assert.That(ObjectIdRenderer.IsDrawn(image, _camera, _ => false), Is.False);
        }

        [Test]
        public void DeactivatedGraphicsAreDrawnInTheirCanvasOrder()
        {
            var panel = WorldSpaceImage();
            var canvas = panel.GetComponentInParent<Canvas>();
            ((RectTransform)canvas.transform).sizeDelta = new Vector2(200, 100);
            canvas.transform.localScale = Vector3.one * 0.01f;
            panel.rectTransform.sizeDelta = new Vector2(200, 100);
            var badge = new GameObject("Badge").AddComponent<Image>();
            badge.transform.SetParent(canvas.transform, false);
            badge.rectTransform.sizeDelta = new Vector2(100, 50);
            _root.SetActive(false);

            _camera.transform.position = new Vector3(0, 0, -5);
            var target = new RenderTexture(64, 64, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var read = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            try
            {
                // The badge first, as the replay may list it: the canvas draws it over the panel all the same.
                ObjectIdRenderer.Draw(target, _camera.worldToCameraMatrix, _camera.projectionMatrix,
                    new Component[] { badge, panel }, i => ObjectIdRenderer.EncodeId(i + 1),
                    ObjectIdRenderer.IdMaterial, 0);
                RenderTexture.active = target;
                read.ReadPixels(new Rect(32, 32, 1, 1), 0, 0);
                RenderTexture.active = null;

                Assert.That(ObjectIdRenderer.DecodeId(read.GetPixel(0, 0)), Is.EqualTo(1));
            }
            finally
            {
                RenderTexture.active = null;
                target.Release();
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(read);
            }
        }

        [Test]
        public void AGraphicOfADisabledCanvasIsNotDrawn()
        {
            var image = WorldSpaceImage();
            image.GetComponentInParent<Canvas>().enabled = false;

            Assert.That(ObjectIdRenderer.IsDrawn(image, _camera, _ => true), Is.False);
        }

        [Test]
        public void AGraphicOfAnOverlayCanvasIsNotDrawn()
        {
            var image = WorldSpaceImage();
            image.GetComponentInParent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;

            Assert.That(ObjectIdRenderer.IsDrawn(image, _camera, _ => true), Is.False);
        }

        [Test]
        public void InTheWorld_OnlyTheGraphicsOfWorldSpaceCanvasesAreDrawn([Values] RenderMode renderMode)
        {
            var image = WorldSpaceImage();
            var canvas = image.GetComponentInParent<Canvas>();
            canvas.renderMode = renderMode;
            canvas.worldCamera = _camera;

            Assert.That(ObjectIdRenderer.IsDrawn(image, ~0), Is.EqualTo(renderMode == RenderMode.WorldSpace));
            Assert.That(ObjectIdRenderer.IsDrawn(image, ~(1 << image.gameObject.layer)), Is.False);
        }

        [Test]
        public void TheGraphicOfAMaskNotShowingIt_IsNotDrawn()
        {
            var image = WorldSpaceImage();
            var mask = image.gameObject.AddComponent<Mask>();
            Assert.That(ObjectIdRenderer.IsDrawn(image, _camera), Is.True);

            mask.showMaskGraphic = false;

            Assert.That(ObjectIdRenderer.IsDrawn(image, _camera), Is.False);
        }

        [Test]
        public void ADeactivatedTerrainIsDrawnWhenActiveInTheReplay()
        {
            var terrain = new GameObject("Terrain").AddComponent<Terrain>();
            terrain.terrainData = new TerrainData();
            terrain.transform.SetParent(_root.transform, false);
            _root.SetActive(false);

            Assert.That(ObjectIdRenderer.IsDrawn(terrain, ~0), Is.False);
            Assert.That(ObjectIdRenderer.IsDrawn(terrain, ~0, _ => true), Is.True);
            Object.DestroyImmediate(terrain.terrainData);
        }
    }
}
