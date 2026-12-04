using NUnit.Framework;
using PLUME.Viewer.Visualizers;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Tests
{
    /// <summary>
    /// <see cref="PreviewDepth"/> reads the depth of a camera in each render pipeline path: one frame rendered, the
    /// depth in front of the camera is the distance to a cube.
    /// </summary>
    public class PreviewDepthTests
    {
        private RenderPipelineAsset _defaultPipeline;
        private RenderPipelineAsset _qualityPipeline;

        [SetUp]
        public void SetUp()
        {
            _defaultPipeline = GraphicsSettings.defaultRenderPipeline;
            _qualityPipeline = QualitySettings.renderPipeline;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        [TearDown]
        public void TearDown()
        {
            GraphicsSettings.defaultRenderPipeline = _defaultPipeline;
            QualitySettings.renderPipeline = _qualityPipeline;
        }

        [TestCase(null, TestName = "BuiltIn")]
        [TestCase("Assets/URP.asset", TestName = "Universal")]
        [TestCase("Assets/HDRP.asset", TestName = "HighDefinition")]
        public void ReadsTheDepthOfTheFrameRendered(string pipelinePath)
        {
            var pipeline = pipelinePath == null ? null : AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(pipelinePath);
            Assert.That(pipelinePath == null || pipeline != null, $"{pipelinePath} is missing");
            GraphicsSettings.defaultRenderPipeline = pipeline;
            QualitySettings.renderPipeline = null;

            var target = new RenderTexture(64, 64, 24) { name = "PreviewDepthTests target" };
            var camera = new GameObject("Camera").AddComponent<Camera>();
            camera.targetTexture = target;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 100;
            // Its front face 4 m away.
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.position = new Vector3(0, 0, 4.5f);

            var depth = new PreviewDepth();
            try
            {
                // HDRP lets a camera's first frames settle; the depth is that of each frame rendered.
                for (var frame = 0; frame < 3; frame++)
                {
                    depth.Track(camera);
                    camera.Render();
                }

                var read = new Texture2D(depth.Texture.width, depth.Texture.height, TextureFormat.RFloat, false);
                RenderTexture.active = depth.Texture;
                read.ReadPixels(new Rect(0, 0, read.width, read.height), 0, 0);
                RenderTexture.active = null;
                var centre = read.GetPixel(read.width / 2, read.height / 2).r;
                Object.DestroyImmediate(read);

                Debug.Log($"[PreviewDepthTests] {pipelinePath ?? "Built-in"}: depth at the centre {centre} m");
                Assert.That(centre, Is.EqualTo(4f).Within(0.05f));
            }
            finally
            {
                depth.Dispose();
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(cube);
                target.Release();
                Object.DestroyImmediate(target);
            }
        }
    }
}
