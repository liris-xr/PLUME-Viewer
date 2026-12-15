using NUnit.Framework;
using PLUME.Viewer.Visualizers;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Tests
{
    /// <summary>
    /// <see cref="PreviewBuffer"/> reads the buffers of a camera in each render pipeline path: one frame rendered, the
    /// depth in front of the camera is the distance to a cube, and the normal that of its face.
    /// </summary>
    public class PreviewBufferTests
    {
        private RenderPipelineAsset _defaultPipeline;
        private RenderPipelineAsset _qualityPipeline;

        // A project setting URP and HDRP set when they render, saved with the project.
        private uint _renderingLayerMask;

        [SetUp]
        public void SetUp()
        {
            _defaultPipeline = GraphicsSettings.defaultRenderPipeline;
            _qualityPipeline = QualitySettings.renderPipeline;
            _renderingLayerMask = GraphicsSettings.defaultRenderingLayerMask;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        [TearDown]
        public void TearDown()
        {
            GraphicsSettings.defaultRenderPipeline = _defaultPipeline;
            QualitySettings.renderPipeline = _qualityPipeline;
            GraphicsSettings.defaultRenderingLayerMask = _renderingLayerMask;
        }

        [TestCase(null, TestName = "BuiltIn")]
        [TestCase("Assets/URP.asset", TestName = "Universal")]
        [TestCase("Assets/HDRP.asset", TestName = "HighDefinition")]
        public void ReadsTheDepthOfTheFrameRendered(string pipelinePath)
        {
            var centre = ReadCentre(pipelinePath, PreviewBufferKind.Depth, TextureFormat.RFloat);
            Debug.Log($"[PreviewBufferTests] {pipelinePath ?? "Built-in"}: depth at the centre {centre.r} m");
            Assert.That(centre.r, Is.EqualTo(4f).Within(0.05f));
        }

        [TestCase(null, TestName = "BuiltInNormals")]
        [TestCase("Assets/URP.asset", TestName = "UniversalNormals")]
        [TestCase("Assets/HDRP.asset", TestName = "HighDefinitionNormals")]
        public void ReadsTheWorldNormalsOfTheFrameRendered(string pipelinePath)
        {
            var centre = ReadCentre(pipelinePath, PreviewBufferKind.Normals, TextureFormat.RGBAFloat);
            Debug.Log($"[PreviewBufferTests] {pipelinePath ?? "Built-in"}: normal at the centre {centre}");
            // The cube's front face, towards the camera.
            Assert.That(centre.r, Is.EqualTo(0f).Within(0.05f));
            Assert.That(centre.g, Is.EqualTo(0f).Within(0.05f));
            Assert.That(centre.b, Is.EqualTo(-1f).Within(0.05f));
            Assert.That(centre.a, Is.EqualTo(1f), "a surface");
        }

        // The texel at the centre of the buffer of a camera looking along +Z at a cube's face 4 m away.
        private static Color ReadCentre(string pipelinePath, PreviewBufferKind kind, TextureFormat format)
        {
            var pipeline = pipelinePath == null ? null : AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(pipelinePath);
            Assert.That(pipelinePath == null || pipeline != null, $"{pipelinePath} is missing");
            GraphicsSettings.defaultRenderPipeline = pipeline;
            QualitySettings.renderPipeline = null;

            var target = new RenderTexture(64, 64, 24) { name = "PreviewBufferTests target" };
            var camera = new GameObject("Camera").AddComponent<Camera>();
            camera.targetTexture = target;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 100;
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.position = new Vector3(0, 0, 4.5f);

            var buffer = new PreviewBuffer();
            try
            {
                // HDRP lets a camera's first frames settle; the buffer is that of each frame rendered.
                for (var frame = 0; frame < 3; frame++)
                {
                    buffer.Track(camera, kind);
                    camera.Render();
                }

                var read = new Texture2D(buffer.Texture.width, buffer.Texture.height, format, false);
                RenderTexture.active = buffer.Texture;
                read.ReadPixels(new Rect(0, 0, read.width, read.height), 0, 0);
                RenderTexture.active = null;
                var centre = read.GetPixel(read.width / 2, read.height / 2);
                Object.DestroyImmediate(read);
                return centre;
            }
            finally
            {
                buffer.Dispose();
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(cube);
                target.Release();
                Object.DestroyImmediate(target);
            }
        }
    }
}
