using NUnit.Framework;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Visualizers;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Tests
{
    /// <summary>
    /// The surface addresses the buffer views draw stay on a skinned mesh's surface as it deforms, and the depth
    /// legend's ticks follow the scale of the colors.
    /// </summary>
    public class SurfaceIdsTests
    {
        // Passes of SurfaceIds.
        private const int BarycentricsPass = 2;
        private const int TriangleIndexPass = 5;

        private RenderPipelineAsset _defaultPipeline;
        private RenderPipelineAsset _qualityPipeline;

        [SetUp]
        public void SetUp()
        {
            _defaultPipeline = GraphicsSettings.defaultRenderPipeline;
            _qualityPipeline = QualitySettings.renderPipeline;
            GraphicsSettings.defaultRenderPipeline = null;
            QualitySettings.renderPipeline = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        [TearDown]
        public void TearDown()
        {
            GraphicsSettings.defaultRenderPipeline = _defaultPipeline;
            QualitySettings.renderPipeline = _qualityPipeline;
        }

        [Test]
        public void TrianglesAndBarycentricsStayOnASkinnedMeshAsItBends()
        {
            // Two quads along X, the second skinned to a bone at x = 1 that bends it up.
            var mesh = new Mesh
            {
                vertices = new[]
                {
                    new Vector3(0, 0, 0), new Vector3(0, 1, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0),
                    new Vector3(2, 0, 0), new Vector3(2, 1, 0)
                },
                triangles = new[] { 0, 1, 2, 2, 1, 3, 2, 3, 4, 4, 3, 5 },
                boneWeights = new[]
                {
                    Bone(0), Bone(0), Bone(1), Bone(1), Bone(1), Bone(1)
                }
            };
            var root = new GameObject("Root").transform;
            var bend = new GameObject("Bend").transform;
            bend.SetParent(root, false);
            bend.localPosition = Vector3.right;
            mesh.bindposes = new[] { root.worldToLocalMatrix, bend.worldToLocalMatrix };
            var go = new GameObject("Skinned");
            var skinned = go.AddComponent<SkinnedMeshRenderer>();
            skinned.sharedMesh = mesh;
            skinned.bones = new[] { root, bend };
            skinned.sharedMaterial = new Material(Shader.Find("Unlit/Color"));
            skinned.updateWhenOffscreen = true;
            skinned.forceMatrixRecalculationPerRender = true;

            var target = new RenderTexture(256, 256, 24);
            var camera = new GameObject("Camera").AddComponent<Camera>();
            camera.targetTexture = target;
            camera.transform.position = new Vector3(1, 1, -4);
            var material = new Material(Resources.Load<Shader>("Shaders/SurfaceIds"));
            var baked = new Mesh();
            try
            {
                foreach (var angle in new[] { 0f, 50f })
                {
                    bend.localRotation = Quaternion.Euler(0, 0, angle);
                    // Skins the mesh in the pose, as the preview's camera does each frame.
                    camera.Render();
                    skinned.BakeMesh(baked);
                    var v = baked.vertices;

                    // The third triangle, (2, 3, 4), on the bent quad: its centroid, then nearer its first corner.
                    var centroid = (v[2] + v[3] + v[4]) / 3;
                    var nearFirst = 0.7f * v[2] + 0.15f * v[3] + 0.15f * v[4];
                    var atCentroid = camera.WorldToViewportPoint(go.transform.TransformPoint(centroid));
                    var atFirst = camera.WorldToViewportPoint(go.transform.TransformPoint(nearFirst));

                    var id = ObjectIdRenderer.ReadPixel(camera, atCentroid, skinned, material, TriangleIndexPass);
                    Assert.That(id.r | id.g << 8 | id.b << 16, Is.EqualTo(2 + 1), $"triangle at {angle}°");

                    var mid = ObjectIdRenderer.ReadPixel(camera, atCentroid, skinned, material, BarycentricsPass);
                    Assert.That(Mathf.Abs(mid.r - mid.g) <= 12 && Mathf.Abs(mid.g - mid.b) <= 12, Is.True,
                        $"equal barycentrics at the centroid at {angle}°: {mid}");
                    var corner = ObjectIdRenderer.ReadPixel(camera, atFirst, skinned, material, BarycentricsPass);
                    Assert.That(corner.r > corner.g && corner.r > corner.b, Is.True,
                        $"the first corner's barycentric at {angle}°: {corner}");
                }
            }
            finally
            {
                Object.DestroyImmediate(baked);
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(camera.gameObject);
                target.Release();
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(skinned.sharedMaterial);
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(root.gameObject);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void DepthTicksIncreaseLeftToRightLinearEvenInverseCrowdingTheFarEnd()
        {
            var range = new Vector2(1, 20);

            var linear = BufferViewInstance.DepthTicks(range, DepthScale.Linear);
            Assert.That(linear, Has.Count.GreaterThanOrEqualTo(2));
            for (var i = 0; i < linear.Count; i++)
                Assert.That(linear[i].Position, Is.EqualTo((linear[i].Value - 1) / 19).Within(1e-5f));

            var inverse = BufferViewInstance.DepthTicks(range, DepthScale.Inverse);
            Assert.That(inverse, Has.Count.GreaterThanOrEqualTo(2));
            foreach (var (position, value) in inverse)
            {
                // Along the legend, the nearest on the left, though drawn in the last color.
                Assert.That(position, Is.EqualTo(1 - (1 / value - 1 / 20f) / (1 - 1 / 20f)).Within(1e-5f));
                Assert.That(value, Is.GreaterThan(1).And.LessThan(20));
            }

            for (var i = 1; i < inverse.Count; i++)
            {
                Assert.That(inverse[i].Value, Is.GreaterThan(inverse[i - 1].Value));
                Assert.That(inverse[i].Position, Is.GreaterThan(inverse[i - 1].Position));
            }

            // Far ticks crowd the right end.
            Assert.That(inverse[inverse.Count - 1].Position, Is.GreaterThan(0.5f));

            // The nearest surfaces at the last color in inverse scale.
            Assert.That(BufferViewRenderer.ColormapPosition(1, range, DepthScale.Inverse), Is.EqualTo(1));
            Assert.That(BufferViewRenderer.ColormapPosition(20, range, DepthScale.Inverse), Is.EqualTo(0));
            Assert.That(BufferViewRenderer.ColormapPosition(1, range, DepthScale.Linear), Is.EqualTo(0));
        }

        private static BoneWeight Bone(int index) => new() { boneIndex0 = index, weight0 = 1 };
    }
}
