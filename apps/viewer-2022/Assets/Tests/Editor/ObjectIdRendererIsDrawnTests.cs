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
