using System;
using System.Linq;
using NUnit.Framework;
using PLUME.Sample.Unity;
using PLUME.Viewer;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using PLUME.Viewer.Player.Module.Unity;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    // A viewport's camera showing an eye of the recorded XR display: the eyes' views the record keeps, and what the
    // camera then renders and picks.
    public class EyeViewTests
    {
        private const int Size = 64;

        // An asymmetric frustum, wider to the left and above, as an XR eye's.
        private static readonly Matrix4x4 Asymmetric = Matrix4x4.Frustum(-0.12f, 0.05f, -0.06f, 0.1f, 0.1f, 100);

        private RenderPipelineAsset _defaultPipeline;
        private RenderPipelineAsset _qualityPipeline;
        private RenderTexture _target;
        private Camera _camera;

        [SetUp]
        public void SetUp()
        {
            _defaultPipeline = GraphicsSettings.defaultRenderPipeline;
            _qualityPipeline = QualitySettings.renderPipeline;
            GraphicsSettings.defaultRenderPipeline = null;
            QualitySettings.renderPipeline = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            _target = new RenderTexture(new RenderTextureDescriptor(Size, Size, RenderTextureFormat.ARGB32, 24)
                { sRGB = false }) { name = "EyeViewTests target" };
            _camera = new GameObject("Camera").AddComponent<Camera>();
            _camera.targetTexture = _target;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = Color.black;
            _camera.nearClipPlane = 0.1f;
            _camera.farClipPlane = 100;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_camera.gameObject);
            _target.Release();
            Object.DestroyImmediate(_target);
            GraphicsSettings.defaultRenderPipeline = _defaultPipeline;
            QualitySettings.renderPipeline = _qualityPipeline;
        }

        private static Renderer Cube(Vector3 position, float size)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.position = position;
            cube.transform.localScale = Vector3.one * size;
            cube.GetComponent<Renderer>().sharedMaterial = new Material(Shader.Find("Unlit/Color"))
                { color = Color.white };
            return cube.GetComponent<Renderer>();
        }

        private static bool[] Read(RenderTexture texture, Func<Color32, bool> covered)
        {
            var readback = new Texture2D(Size, Size, TextureFormat.RGBA32, false, true);
            var previous = RenderTexture.active;
            RenderTexture.active = texture;
            readback.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
            RenderTexture.active = previous;
            var pixels = readback.GetPixels32().Select(covered).ToArray();
            Object.DestroyImmediate(readback);
            return pixels;
        }

        // Where the camera renders the cube, white on black.
        private bool[] Rendered()
        {
            _camera.Render();
            return Read(_target, pixel => pixel.r > 127);
        }

        // Where the camera's id buffer has the cube.
        private bool[] Ids(Renderer cube)
        {
            var ids = RenderTexture.GetTemporary(_target.descriptor);
            try
            {
                ObjectIdRenderer.Draw(ids, _camera.worldToCameraMatrix, _camera.projectionMatrix,
                    new Component[] { cube }, _ => ObjectIdRenderer.EncodeId(1), ObjectIdRenderer.IdMaterial, 0);
                return Read(ids, pixel => ObjectIdRenderer.DecodeId(pixel) == 1);
            }
            finally
            {
                RenderTexture.ReleaseTemporary(ids);
            }
        }

        private static int Differences(bool[] a, bool[] b) => a.Where((covered, i) => covered != b[i]).Count();

        [Test]
        public void AnEyesAsymmetricView_IsRenderedByUnity_AndInTheIdBuffer_Alike()
        {
            var cube = Cube(new Vector3(0.2f, 0.1f, 4), 1);
            try
            {
                var head = Rendered();
                MainCamera.ShowEye(_camera, Matrix4x4.Translate(new Vector3(0.032f, 0, 0)), Asymmetric);
                var eye = Rendered();

                Assert.That(eye.Count(covered => covered), Is.GreaterThan(50), "the cube in view");
                Assert.That(Differences(head, eye), Is.GreaterThan(50), "seen from the eye, not the head");
                // Edges may round differently.
                Assert.That(Differences(Ids(cube), eye), Is.LessThanOrEqualTo(Size / 8));
            }
            finally
            {
                Object.DestroyImmediate(cube.sharedMaterial);
                Object.DestroyImmediate(cube.gameObject);
            }
        }

        [Test]
        public void AClickInAnEye_PicksWhatThatEyeSees()
        {
            // An eye half a meter to each side, each looking straight at its own cube.
            var left = Cube(new Vector3(-0.5f, 0, 5), 0.5f);
            var right = Cube(new Vector3(0.5f, 0, 5), 0.5f);
            var drawn = new Component[] { left, right };
            var narrow = Matrix4x4.Frustum(-0.01f, 0.01f, -0.01f, 0.01f, 0.1f, 100);
            try
            {
                var center = new Vector2(0.5f, 0.5f);
                Assert.That(ObjectIdRenderer.Pick(_camera, center, drawn), Is.Null, "the head sees between them");

                MainCamera.ShowEye(_camera, Matrix4x4.Translate(new Vector3(-0.5f, 0, 0)), narrow);
                Assert.That(ObjectIdRenderer.Pick(_camera, center, drawn), Is.SameAs(right));

                MainCamera.ShowEye(_camera, Matrix4x4.Translate(new Vector3(0.5f, 0, 0)), narrow);
                Assert.That(ObjectIdRenderer.Pick(_camera, center, drawn), Is.SameAs(left));
            }
            finally
            {
                foreach (var cube in new[] { left, right })
                {
                    Object.DestroyImmediate(cube.sharedMaterial);
                    Object.DestroyImmediate(cube.gameObject);
                }
            }
        }

        private static Sample.Common.Matrix4x4 Recorded(Matrix4x4 m) => new()
        {
            M00 = m.m00, M01 = m.m01, M02 = m.m02, M03 = m.m03, M10 = m.m10, M11 = m.m11, M12 = m.m12,
            M13 = m.m13, M20 = m.m20, M21 = m.m21, M22 = m.m22, M23 = m.m23, M30 = m.m30, M31 = m.m31,
            M32 = m.m32, M33 = m.m33
        };

        [Test]
        public void TheEyesViews_AreKeptWhileRecorded_ForACameraRenderingToTheXrDisplay()
        {
            var record = new Record(null);
            record.Ids.Declare(new GameObjectDeclaration
                { Id = 1, Guid = Guid.NewGuid().ToString(), TransformGuid = Guid.NewGuid().ToString() });
            record.Ids.Declare(new ComponentDeclaration
                { Id = 2, Guid = Guid.NewGuid().ToString(), GameObject = new GameObjectIdentifier { Id = 1 } });
            var replay = PlayerContext.CreatePlayerContext(record, null, false);
            var modules = new GameObject("Modules");
            var module = modules.AddComponent<CameraPlayerModule>();
            var id = new ComponentIdentifier { Id = 2 };
            var leftToEye = Matrix4x4.Translate(new Vector3(0.032f, 0, 0));
            var rightToEye = Matrix4x4.Translate(new Vector3(-0.032f, 0, 0));
            void Play(CameraUpdate update) => module.PlaySample(replay, RawSampleUtils.Wrap(0, update));

            try
            {
                Play(new CameraUpdate { Component = id, StereoTargetEye = CameraStereoTargetEyeMask.Both });
                var camera = replay.GetOrCreateComponentByIdentifier<Camera>(id);
                Assert.That(module.TryGetEyeView(camera, Camera.StereoscopicEye.Left, out _, out _), Is.False,
                    "none recorded");

                Play(new CameraUpdate
                {
                    Component = id, EyeViews = new CameraEyeViews
                    {
                        Left = new CameraEyeView
                            { CameraToEyeMatrix = Recorded(leftToEye), ProjectionMatrix = Recorded(Asymmetric) },
                        Right = new CameraEyeView
                            { CameraToEyeMatrix = Recorded(rightToEye), ProjectionMatrix = Recorded(Asymmetric) }
                    }
                });
                Assert.That(module.TryGetEyeView(camera, Camera.StereoscopicEye.Right, out var cameraToEye,
                    out var projection), Is.True);
                Assert.That(cameraToEye, Is.EqualTo(rightToEye));
                Assert.That(projection, Is.EqualTo(Asymmetric));

                Play(new CameraUpdate { Component = id, StereoTargetEye = CameraStereoTargetEyeMask.None });
                Assert.That(module.TryGetEyeView(camera, Camera.StereoscopicEye.Left, out _, out _), Is.False,
                    "rendering to no eye");

                // Empty once the camera renders to no XR display, e.g. before it started.
                Play(new CameraUpdate { Component = id, StereoTargetEye = CameraStereoTargetEyeMask.Both });
                Assert.That(module.TryGetEyeView(camera, Camera.StereoscopicEye.Left, out _, out _), Is.True);
                Play(new CameraUpdate { Component = id, EyeViews = new CameraEyeViews() });
                Assert.That(module.TryGetEyeView(camera, Camera.StereoscopicEye.Left, out _, out _), Is.False,
                    "an empty record of the eyes");
            }
            finally
            {
                PlayerContext.Destroy(replay);
                Object.DestroyImmediate(modules);
            }
        }
    }
}
