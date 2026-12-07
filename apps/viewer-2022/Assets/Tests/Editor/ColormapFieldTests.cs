using System.IO;
using NUnit.Framework;
using PLUME.Viewer.Visualizers;
using UnityEditor;
using UnityEngine;

namespace PLUME.Tests
{
    public class ColormapFieldTests
    {
        // The color maps' textures are not readable: their files are decoded again into readable ones.
        [Test]
        public void LowestColor_IsTheFirstTexelOfTheColormap([Values] Colormap colormap)
        {
            var path = AssetDatabase.GetAssetPath(ColormapField.Texture(colormap));
            var texture = new Texture2D(2, 2);
            try
            {
                Assert.IsTrue(texture.LoadImage(File.ReadAllBytes(path)));
                Assert.AreEqual((Color32)texture.GetPixel(0, 0), (Color32)ColormapField.LowestColor(colormap));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }
    }
}
