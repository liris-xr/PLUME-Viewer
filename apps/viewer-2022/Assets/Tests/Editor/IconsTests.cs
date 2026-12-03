using NUnit.Framework;
using PLUME.Viewer;
using UnityEngine;

namespace PLUME.Tests
{
    public class IconsTests
    {
        // The components the recorder records, by their Unity type names, and common ones of their families.
        [TestCase("Transform"), TestCase("RectTransform"), TestCase("MeshFilter"), TestCase("MeshRenderer"),
         TestCase("SkinnedMeshRenderer"), TestCase("SpriteRenderer"), TestCase("LineRenderer"),
         TestCase("TrailRenderer"), TestCase("LODGroup"), TestCase("Terrain"), TestCase("BoxCollider"),
         TestCase("SphereCollider"), TestCase("CapsuleCollider"), TestCase("MeshCollider"),
         TestCase("TerrainCollider"), TestCase("CharacterController"), TestCase("Rigidbody"), TestCase("Camera"),
         TestCase("Light"), TestCase("ReflectionProbe"), TestCase("LensFlare"), TestCase("DecalProjector"),
         TestCase("Volume"), TestCase("LocalVolumetricFog"), TestCase("StaticLightingSky"), TestCase("AudioSource"),
         TestCase("Animator"), TestCase("ParticleSystem"), TestCase("VisualEffect"), TestCase("Canvas"),
         TestCase("CanvasGroup"), TestCase("CanvasScaler"), TestCase("Image"), TestCase("RawImage"), TestCase("Text"),
         TestCase("TextMeshProUGUI"), TestCase("Button"), TestCase("Toggle"), TestCase("Slider"),
         TestCase("Scrollbar"), TestCase("ScrollRect"), TestCase("TMP_Dropdown"), TestCase("TMP_InputField"),
         TestCase("Mask"), TestCase("RectMask2D"), TestCase("GridLayoutGroup"), TestCase("LayoutElement"),
         TestCase("Shadow"), TestCase("HDAdditionalCameraData"), TestCase("HDAdditionalLightData"),
         TestCase("HDAdditionalReflectionData"), TestCase("XRGrabInteractable"), TestCase("XRRayInteractor")]
        public void ComponentHasItsOwnIcon(string type)
        {
            var path = Icons.ForComponent(type);

            Assert.That(path, Does.Not.EndWith("/component"), "Only unknown types get the generic icon.");
            Assert.IsNotNull(Resources.Load<Texture2D>(path), $"No icon at {path}.");
        }

        [Test]
        public void UnknownComponentHasTheGenericIcon()
        {
            Assert.IsNotNull(Resources.Load<Texture2D>(Icons.ForComponent("SomeUserScript")));
            Assert.That(Icons.ForComponent("SomeUserScript"), Does.EndWith("/component"));
        }
    }
}
