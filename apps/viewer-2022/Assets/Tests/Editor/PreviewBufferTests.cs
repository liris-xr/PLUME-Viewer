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

        // The world position stays on the surface as the camera moves; the view position, relative to the camera, does
        // not.
        [TestCase(null, BufferView.WorldPosition, TestName = "BuiltInWorldPosition")]
        [TestCase("Assets/URP.asset", BufferView.WorldPosition, TestName = "UniversalWorldPosition")]
        [TestCase("Assets/HDRP.asset", BufferView.WorldPosition, TestName = "HighDefinitionWorldPosition")]
        [TestCase(null, BufferView.ViewPosition, TestName = "BuiltInViewPosition")]
        [TestCase("Assets/URP.asset", BufferView.ViewPosition, TestName = "UniversalViewPosition")]
        [TestCase("Assets/HDRP.asset", BufferView.ViewPosition, TestName = "HighDefinitionViewPosition")]
        public void PositionViewsGiveEachSurfacePointItsPositionFromAnyPose(string pipelinePath, BufferView view)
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
            // A wall facing the camera at z = 4, at positive coordinates so that a cell of 100 m holds them unwrapped.
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.transform.position = new Vector3(10, 10, 9);
            wall.transform.localScale = Vector3.one * 10;
            var settings = new BufferViewSettings { view = view, cellSize = 100 };
            var renderer = new BufferViewRenderer(settings);
            var buffer = new PreviewBuffer();
            try
            {
                // The camera moves up: the same pixel sees another point of the wall, at its own position.
                foreach (var height in new[] { 9f, 11f })
                {
                    camera.transform.position = new Vector3(10, height, 0);
                    for (var frame = 0; frame < 3; frame++)
                    {
                        buffer.Track(camera, PreviewBufferKind.Depth);
                        camera.Render();
                    }

                    var depth = buffer.Texture;
                    var drawn = new RenderTexture(depth.width, depth.height, 0, RenderTextureFormat.ARGBFloat);
                    var cmd = new CommandBuffer();
                    renderer.DrawCameraBuffer(cmd, drawn, depth, camera, Vector2.up);
                    Graphics.ExecuteCommandBuffer(cmd);
                    cmd.Release();

                    var read = new Texture2D(drawn.width, drawn.height, TextureFormat.RGBAFloat, false);
                    RenderTexture.active = drawn;
                    read.ReadPixels(new Rect(0, 0, read.width, read.height), 0, 0);
                    RenderTexture.active = null;

                    // Rows above and below the centre, read exact, where the ray through the pixel's centre meets
                    // the wall: a pixel is 7 cm high there, half a pixel off is 3.6 cm off.
                    foreach (var row in new[] { 16, 48 })
                    {
                        var v = (row + 0.5f) / read.height;
                        var ray = camera.ViewportPointToRay(new Vector3(0.5f, v));
                        var expected = ray.GetPoint((4 - ray.origin.z) / ray.direction.z);
                        // The camera looks along +Z: its view axes are the world's, from its position.
                        if (view == BufferView.ViewPosition)
                            expected -= camera.transform.position;
                        var color = read.GetPixel(read.width / 2, row);
                        var gamma = QualitySettings.activeColorSpace == ColorSpace.Linear ? 1 / 2.2f : 1;
                        // Back from frac(p / 100), below 0 wrapped above 50.
                        var y = Mathf.Pow(color.g, gamma) * 100;
                        y = y > 50 ? y - 100 : y;
                        var z = Mathf.Pow(color.b, gamma) * 100;
                        Debug.Log($"[PreviewBufferTests] {pipelinePath ?? "Built-in"} {view}: camera at {height} m, " +
                                  $"v {v}: y {y}, z {z}, expected {expected}");
                        Assert.That(y, Is.EqualTo(expected.y).Within(0.01f), $"camera at {height} m, v {v}");
                        Assert.That(z, Is.EqualTo(4f).Within(0.01f), $"camera at {height} m, v {v}");
                    }

                    Object.DestroyImmediate(read);
                    drawn.Release();
                    Object.DestroyImmediate(drawn);
                }
            }
            finally
            {
                renderer.Dispose();
                buffer.Dispose();
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(wall);
                target.Release();
                Object.DestroyImmediate(target);
            }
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
