using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using PLUME.Viewer.Visualizers;
using PLUME.Viewer;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Utils;
using Object = UnityEngine.Object;

namespace PLUME.Tests
{
    /// <summary>
    /// One smoke test per path the viewer draws on the GPU, with each render pipeline: Built-in, and the app's URP and
    /// HDRP assets. Each test first checks that its pipeline is the one rendering, so that a run left on another fails
    /// rather than passes. The GPU paths draw with command buffers of their own, placing each renderer by the matrix
    /// Unity sets for its draw, which must be right whatever the pipeline.
    /// </summary>
    [TestFixture(PipelineSmokeTests.Pipeline.BuiltIn)]
    [TestFixture(PipelineSmokeTests.Pipeline.URP)]
    [TestFixture(PipelineSmokeTests.Pipeline.HDRP)]
    public class PipelineSmokeTests
    {
        public enum Pipeline
        {
            BuiltIn,
            URP,
            HDRP
        }

        // How a renderer, enabled, active and on a layer the camera draws, is set up; Unity may then not draw it.
        public enum Hiding
        {
            None,
            ShadowsOnly,
            ForceRenderingOff,
            NoRenderingLayer,
            LastRenderingLayerOnly,
            NoMaterial,
            NullMaterial
        }

        // Seen from above by an orthographic camera, 6 m wide in Size pixels, away from the origin: a draw relative to
        // the camera misses it.
        private static readonly Vector3 Centre = new(20, 0, 10);
        private const int Size = 60;

        private readonly Pipeline _pipeline;
        private RenderPipelineAsset _defaultPipeline;
        private RenderPipelineAsset _qualityPipeline;

        // A project setting URP sets at each render, saved with the project.
        private uint _renderingLayerMask;

        // The pipeline that rendered a camera once this one was set, null for Built-in.
        private string _rendered;

        private readonly List<Object> _created = new();
        private Camera _camera;
        private RenderTexture _target;
        private Texture2D _read;
        private MeshRenderer _plane;
        private SkinnedMeshRenderer _skinned;
        private Terrain _terrain;
        private SpriteRenderer _sprite;
        private LineRenderer _line;

        public PipelineSmokeTests(Pipeline pipeline)
        {
            _pipeline = pipeline;
        }

        [OneTimeSetUp]
        public void UsePipeline()
        {
            _defaultPipeline = GraphicsSettings.defaultRenderPipeline;
            _qualityPipeline = QualitySettings.renderPipeline;
            _renderingLayerMask = GraphicsSettings.defaultRenderingLayerMask;
            var asset = _pipeline == Pipeline.BuiltIn
                ? null
                : AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>($"Assets/{_pipeline}.asset");
            GraphicsSettings.defaultRenderPipeline = asset;
            // The quality level's pipeline overrides the default one; set only when it has one, as setting it saves the
            // quality settings again.
            if (_qualityPipeline != null)
                QualitySettings.renderPipeline = asset;

            // Unity creates the pipeline at a render, as the viewer's cameras render every frame. Built-in renders
            // without one: Unity keeps the last pipeline created as the current one, unused.
            void Rendered(ScriptableRenderContext context, List<Camera> cameras) =>
                _rendered = RenderPipelineManager.currentPipeline.GetType().Name;
            var target = new RenderTexture(8, 8, 24);
            var camera = new GameObject("Camera").AddComponent<Camera>();
            camera.targetTexture = target;
            RenderPipelineManager.beginContextRendering += Rendered;
            camera.Render();
            RenderPipelineManager.beginContextRendering -= Rendered;
            Object.DestroyImmediate(camera.gameObject);
            target.Release();
            Object.DestroyImmediate(target);
        }

        [OneTimeTearDown]
        public void RestorePipeline()
        {
            GraphicsSettings.defaultRenderPipeline = _defaultPipeline;
            QualitySettings.renderPipeline = _qualityPipeline;
            GraphicsSettings.defaultRenderingLayerMask = _renderingLayerMask;
        }

        [SetUp]
        public void AssertPipelineRendering()
        {
            var (asset, rendering) = _pipeline switch
            {
                Pipeline.URP => ("UniversalRenderPipelineAsset", "UniversalRenderPipeline"),
                Pipeline.HDRP => ("HDRenderPipelineAsset", "HDRenderPipeline"),
                _ => (null, null)
            };
            Assert.That(GraphicsSettings.currentRenderPipeline?.GetType().Name, Is.EqualTo(asset), "pipeline asset");
            Assert.That(_rendered, Is.EqualTo(rendering), "pipeline rendering");
        }

        [TearDown]
        public void DestroyCreated()
        {
            // Last first: the camera before its target.
            for (var i = _created.Count - 1; i >= 0; i--)
                Object.DestroyImmediate(_created[i]);
            _created.Clear();
        }

        private T Created<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }

        private static Mesh PlaneMesh() => new()
        {
            vertices = new[]
            {
                new Vector3(-0.5f, 0, -0.5f), new Vector3(-0.5f, 0, 0.5f), new Vector3(0.5f, 0, 0.5f),
                new Vector3(0.5f, 0, -0.5f)
            },
            triangles = new[] { 0, 1, 2, 0, 2, 3 }
        };

        /// <summary>The material the render pipeline gives a new object.</summary>
        private static Material DefaultMaterial() => GraphicsSettings.currentRenderPipeline != null
            ? GraphicsSettings.currentRenderPipeline.defaultMaterial
            : AssetDatabase.GetBuiltinExtraResource<Material>("Default-Material.mat");

        internal static void Hide(Renderer r, Hiding hiding)
        {
            switch (hiding)
            {
                case Hiding.ShadowsOnly:
                    r.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                    break;
                case Hiding.ForceRenderingOff:
                    r.forceRenderingOff = true;
                    break;
                case Hiding.NoRenderingLayer:
                    r.renderingLayerMask = 0;
                    break;
                case Hiding.LastRenderingLayerOnly:
                    r.renderingLayerMask = 1u << 31;
                    break;
                case Hiding.NoMaterial:
                    r.sharedMaterials = Array.Empty<Material>();
                    break;
                case Hiding.NullMaterial:
                    r.sharedMaterials = new Material[] { null };
                    break;
            }
        }

        // From the centre, facing up: at the right, a plane of 1 m by 1 m 1 m above a flat terrain of 2 m by 2 m, and a
        // sprite of 1 m by 1 m 2 m up the view; at the left, the plane skinned to a bone, scaled by 2, from -2.5 to
        // -0.5 along x, and a world space line from -2 to -1 along x, 2.2 m down the view; nothing at the centre.
        private void CreateScene()
        {
            _target = Created(new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.Linear));
            _read = Created(new Texture2D(Size, Size, TextureFormat.RGBA32, false, true));
            _camera = Created(new GameObject("Camera")).AddComponent<Camera>();
            _camera.orthographic = true;
            _camera.orthographicSize = 3;
            _camera.targetTexture = _target;
            _camera.transform.SetPositionAndRotation(Centre + 10 * Vector3.up, Quaternion.Euler(90, 0, 0));

            var plane = Created(new GameObject("Plane", typeof(MeshFilter), typeof(MeshRenderer)));
            plane.GetComponent<MeshFilter>().sharedMesh = Created(PlaneMesh());
            plane.transform.position = Centre + new Vector3(1.5f, 1, 0);
            _plane = plane.GetComponent<MeshRenderer>();

            var skinnedPlane = Created(PlaneMesh());
            skinnedPlane.boneWeights = Enumerable.Repeat(new BoneWeight { weight0 = 1 }, 4).ToArray();
            skinnedPlane.bindposes = new[] { Matrix4x4.identity };
            var skinned = Created(new GameObject("Skinned"));
            skinned.transform.position = Centre + new Vector3(-1.5f, 0, 0);
            skinned.transform.localScale = 2 * Vector3.one;
            var bone = new GameObject("Bone").transform;
            bone.SetParent(skinned.transform, false);
            _skinned = skinned.AddComponent<SkinnedMeshRenderer>();
            _skinned.bones = new[] { bone };
            _skinned.rootBone = bone;
            _skinned.sharedMesh = skinnedPlane;

            _terrain = Created(new GameObject("Terrain")).AddComponent<Terrain>();
            _terrain.terrainData = Created(new TerrainData { heightmapResolution = 33, size = new Vector3(2, 1, 2) });
            _terrain.transform.position = Centre + new Vector3(0.5f, 0, -1);

            _sprite = Created(new GameObject("Sprite")).AddComponent<SpriteRenderer>();
            _sprite.sprite = Created(Sprite.Create(Created(new Texture2D(4, 4)), new Rect(0, 0, 4, 4),
                new Vector2(0.5f, 0.5f), 4, 0, SpriteMeshType.FullRect));
            _sprite.transform.SetPositionAndRotation(Centre + new Vector3(1.5f, 0, 2), Quaternion.Euler(90, 0, 0));

            // Its transform elsewhere: Unity builds a world space line's geometry in the world.
            _line = Created(new GameObject("Line")).AddComponent<LineRenderer>();
            _line.transform.SetPositionAndRotation(Centre, Quaternion.Euler(90, 0, 0));
            _line.alignment = LineAlignment.TransformZ;
            _line.widthMultiplier = 0.4f;
            _line.SetPositions(new[] { Centre + new Vector3(-2, 0, -2.2f), Centre + new Vector3(-1, 0, -2.2f) });
        }

        private void ReadBack()
        {
            RenderTexture.active = _target;
            _read.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
            RenderTexture.active = null;
        }

        // The color read back at that point from the centre.
        private Color32 PixelAt(Vector3 point) => PixelAt(_read, point);

        // The pixel of read, of the camera's size, at that point from the centre.
        private Color PixelAt(Texture2D read, Vector3 point)
        {
            var viewport = _camera.WorldToViewportPoint(Centre + point);
            return read.GetPixel((int)(viewport.x * Size), (int)(viewport.y * Size));
        }

        // A float copy of target, of the camera's size, read exact.
        private Texture2D ReadFloat(RenderTexture target)
        {
            var read = Created(new Texture2D(Size, Size,
                target.format == RenderTextureFormat.RFloat ? TextureFormat.RFloat : TextureFormat.RGBAFloat, false,
                true));
            RenderTexture.active = target;
            read.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
            RenderTexture.active = null;
            return read;
        }

        // A test of another fixture, which covers a GPU path, between its set up and tear down.
        private static void Run(Action setUp, Action test, Action tearDown)
        {
            setUp();
            try
            {
                test();
            }
            finally
            {
                tearDown();
            }
        }

        [Test]
        public void IdDraw_ShowsTheNearestObjectAtEachPoint()
        {
            CreateScene();

            ObjectIdRenderer.Draw(_target, _camera.worldToCameraMatrix, _camera.projectionMatrix,
                new Component[] { _plane, _skinned, _terrain, _sprite, _line }, i => ObjectIdRenderer.EncodeId(i + 1),
                ObjectIdRenderer.IdMaterial, 0);
            ReadBack();
            var ids = new[]
            {
                new Vector3(1.5f, 0, 0), new Vector3(2.2f, 0, 0.8f), new Vector3(-0.7f, 0, 0), Vector3.zero,
                new Vector3(1.5f, 0, 2), new Vector3(-1.5f, 0, -2.2f)
            }.Select(point => ObjectIdRenderer.DecodeId(PixelAt(point))).ToArray();

            // The plane in front of the terrain drawn after it; the skinned plane scaled once.
            Assert.That(ids, Is.EqualTo(new[] { 1, 3, 2, 0, 4, 5 }));
        }

        [Test]
        public void Picking_ReturnsTheObjectClicked()
        {
            CreateScene();
            var drawn = new Component[] { _plane, _skinned };
            Component PickAt(Vector3 point) =>
                ObjectIdRenderer.Pick(_camera, _camera.WorldToViewportPoint(Centre + point), drawn);

            Assert.That(PickAt(new Vector3(1.5f, 0, 0)), Is.SameAs(_plane));
            Assert.That(PickAt(new Vector3(-1.5f, 0, 0)), Is.SameAs(_skinned));
            Assert.That(PickAt(Vector3.zero), Is.Null);
        }

        // Whether the pipeline's camera draws something at that point from the centre: its color there differs from
        // the centre's, where nothing is, by more than the noise of HDRP's sky.
        private bool CameraDrawsAt(Vector3 point)
        {
            _camera.Render();
            ReadBack();
            Color at = PixelAt(point), nothing = PixelAt(Vector3.zero);
            return Mathf.Abs(at.r - nothing.r) + Mathf.Abs(at.g - nothing.g) + Mathf.Abs(at.b - nothing.b) > 0.1f;
        }

        // The plane where nothing else is, in the pipeline's material. Unity's rules differ by pipeline: Built-in draws
        // a renderer on no rendering layer, URP and HDRP do not. Picking and every view of VisibilityBuffer draw only
        // what IsDrawn accepts.
        [Test]
        public void RendererIsDrawn_AsTheCameraDrawsIt([Values] Hiding hiding)
        {
            CreateScene();
            var point = new Vector3(0, 0, 2);
            _plane.transform.position = Centre + point + Vector3.up;
            _plane.sharedMaterial = DefaultMaterial();
            Hide(_plane, hiding);

            var drawn = CameraDrawsAt(point);

            Assert.That(ObjectIdRenderer.IsDrawn(_plane, _camera.cullingMask), Is.EqualTo(drawn));
        }

        [Test]
        public void TerrainIsDrawn_AsTheCameraDrawsIt(
            [Values(Hiding.None, Hiding.ShadowsOnly, Hiding.NoRenderingLayer)] Hiding hiding)
        {
            CreateScene();
            if (hiding == Hiding.ShadowsOnly)
                _terrain.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            else if (hiding == Hiding.NoRenderingLayer)
                _terrain.renderingLayerMask = 0;

            Assert.That(ObjectIdRenderer.IsDrawn(_terrain, _camera.cullingMask),
                Is.EqualTo(CameraDrawsAt(new Vector3(2.2f, 0, 0.8f))));
        }

        [Test]
        public void HeatmapProjection_LandsValuesOnAMeshReceiver()
        {
            var tests = new HeatmapProjectionTests();
            Run(tests.SetUp, tests.OneFrameAdded_GetsItsAmountAtTheCentre, tests.TearDown);
        }

        [Test]
        public void HeatmapProjection_LandsTheSameValuesOnAScaledSkinnedReceiver()
        {
            var tests = new HeatmapProjectionTests();
            Run(tests.SetUp, () => tests.AScaledSkinnedReceiver_GetsTheValuesOfThePlaneNotSkinned(true, 1, 0.5f, 0.5f),
                tests.TearDown);
        }

        [Test]
        public void HeatmapProjection_LandsNothingBehindAnOccluder()
        {
            var tests = new HeatmapProjectionTests();
            Run(tests.SetUp,
                () => Assert.That(tests.AnObjectThatIsNoReceiver_HidesTheReceiverBehindIt(0.5f, Hiding.None, false),
                    Is.True),
                tests.TearDown);
        }

        [Test]
        public void HeatmapProjection_LandsValuesBehindAnObjectTheCameraDoesNotDraw(
            [Values(Hiding.ShadowsOnly, Hiding.ForceRenderingOff)] Hiding hiding)
        {
            var tests = new HeatmapProjectionTests();
            Run(tests.SetUp,
                () => Assert.That(tests.AnObjectThatIsNoReceiver_HidesTheReceiverBehindIt(0.5f, hiding, false),
                    Is.False),
                tests.TearDown);
        }

        [Test]
        public void HeatmapProjection_LandsValuesBehindAnObjectHiddenInTheFrame()
        {
            var tests = new HeatmapProjectionTests();
            Run(tests.SetUp,
                () => Assert.That(tests.AnObjectThatIsNoReceiver_HidesTheReceiverBehindIt(0.5f, Hiding.None, true),
                    Is.False),
                tests.TearDown);
        }

        [Test]
        public void GazeHits_HitTheObjectAtTheGazeCentre()
        {
            var tests = new SceneHitsTests();
            Run(tests.SetUp, tests.TheGaze_HitsTheObjectAtItsCentre_OrNothing, tests.TearDown);
        }

        [Test]
        public void Raycast_HitsTheFirstSurfaceAlongARay()
        {
            var tests = new SceneHitsTests();
            Run(tests.SetUp, tests.ARay_HitsTheFirstSurfaceAlongIt_OrNothing, tests.TearDown);
        }

        // Drawn in the same pass as the hit, to a second target.
        [Test]
        public void Raycast_GivesTheTriangleAndBarycentricCoordinatesHit()
        {
            var tests = new SceneHitsTests();
            Run(tests.SetUp, tests.ARay_GivesThePointOfTheSurfaceHit_AsItsTriangleAndBarycentricCoordinates,
                tests.TearDown);
        }

        [Test]
        public void SurfaceLocator_LocatesAPointOfASkinnedSurfaceInItsPose()
        {
            new SurfaceLocatorTests().ASkinnedSurfacePoint_IsLocatedInThePoseOfEachFrame(2);
        }

        // Drawn as a heatmap view records it, the values baked in a texture (a Mesh Color Texture), whatever their
        // sampler; its redraw culls the main replay's objects, which needs a player.
        [Test]
        public void HeatmapDisplay_DrawsTheValuesOfAReceiver(
            [Values(typeof(VertexSampler), typeof(TriangleGridSampler), typeof(PoissonDiskSampler))] Type samplerType)
        {
            CreateScene();
            var replay = PlayerContext.CreatePlayerContext(new Record(null), null, false);
            var sampler = (SurfaceSampler)Activator.CreateInstance(samplerType);
            var values = new SpatialValues(sampler) { Name = "Wear", Unit = "mm" };
            var drawing = HeatmapDrawing.Of(values);
            var objectValues = Created(new Material(HeatmapViewInstance.Shader));
            var cmd = new CommandBuffer();
            try
            {
                replay.TryAddIdentifierCorrespondence(Guid.NewGuid(), _plane.gameObject.GetInstanceID());
                replay.TryAddIdentifierCorrespondence(Guid.NewGuid(),
                    _plane.GetComponent<MeshFilter>().sharedMesh.GetInstanceID());
                replay.TryAddIdentifierCorrespondence(Guid.NewGuid(), _skinned.gameObject.GetInstanceID());
                replay.TryAddIdentifierCorrespondence(Guid.NewGuid(), _skinned.sharedMesh.GetInstanceID());
                // The top of the range everywhere, on the plane and on the skinned one, drawn in its pose.
                foreach (var receiver in new Renderer[] { _plane, _skinned })
                {
                    var meshValues = values.Store.ValuesOf(replay, receiver, sampler);
                    meshValues.ValuesBuffer.SetData(Enumerable.Repeat(1f, meshValues.ValuesBuffer.count).ToArray());
                }

                values.NotifyValuesAdded();

                // The colors, looking down; the receiver in them; the no surface style around it.
                cmd.SetGlobalVector("_PlumeEye", Vector3.up);
                cmd.SetGlobalVector("_PlumeHeatmapMapping", new Vector4(0, 1, 0, 0));
                cmd.SetGlobalFloat("_PlumeHeatmapOpacity", 1);
                cmd.SetGlobalTexture("_PlumeHeatmapColormap", ColormapField.Texture(Colormap.Turbo));
                ObjectIdRenderer.Record(cmd, _target, _camera.worldToCameraMatrix, _camera.projectionMatrix,
                    new Component[] { _plane, _skinned }, _ => Vector4.zero, objectValues, 0,
                    materialOf: (component, subMesh) => drawing.MaterialOf(replay, component, subMesh));
                cmd.DrawProcedural(Matrix4x4.identity, objectValues, 1, MeshTopology.Triangles, 3);
                Graphics.ExecuteCommandBuffer(cmd);
                ReadBack();

                var heat = PixelAt(new Vector3(1.5f, 0, 0));
                Assert.That(heat.a, Is.EqualTo(255), $"opaque heat: {heat}");
                // Turbo's top, dark red.
                Assert.That(heat.r > heat.g && heat.r > heat.b, Is.True, $"the top of the color map: {heat}");
                Assert.That(heat, Is.Not.EqualTo(PixelAt(Vector3.zero)), "the no surface style around it");
                Assert.That(PixelAt(new Vector3(-1.5f, 0, 0)), Is.EqualTo(heat), "the skinned plane, scaled by 2");
            }
            finally
            {
                cmd.Release();
                drawing.Dispose();
                values.Dispose();
                PlayerContext.Destroy(replay);
            }
        }

        // Points of the plane, 9 m below the camera, each at a pixel's centre: at (-0.25, 0.25) in its mesh, in its first
        // triangle, and at (0.25, -0.25), in its second.
        private static readonly Vector3 FirstTriangle = new(1.25f, 1, 0.25f);
        private static readonly Vector3 SecondTriangle = new(1.75f, 1, -0.25f);

        // The plane as the camera draws it, in the pipeline's material, its normal up.
        private void ShowPlane()
        {
            _plane.sharedMaterial = DefaultMaterial();
            _plane.GetComponent<MeshFilter>().sharedMesh.RecalculateNormals();
        }

        // The camera's buffer of the view, copied as the camera renders, and the view drawn from it on a float target,
        // as a viewport draws it once its camera rendered.
        private (Texture2D Buffer, Texture2D View) DrawCameraBufferView(BufferViewSettings settings, Vector2 range)
        {
            var buffer = new PreviewBuffer();
            var renderer = new BufferViewRenderer(settings);
            var drawn = Created(new RenderTexture(Size, Size, 0, RenderTextureFormat.ARGBFloat));
            var cmd = new CommandBuffer();
            try
            {
                // HDRP lets a camera's first frames settle.
                for (var frame = 0; frame < 3; frame++)
                {
                    buffer.Track(_camera, settings.CameraBuffer.Value);
                    _camera.Render();
                }

                renderer.DrawCameraBuffer(cmd, drawn, buffer.Texture, _camera, range);
                Graphics.ExecuteCommandBuffer(cmd);
                return (ReadFloat(buffer.Texture), ReadFloat(drawn));
            }
            finally
            {
                cmd.Release();
                renderer.Dispose();
                buffer.Dispose();
            }
        }

        // The plane alone, its id 1, drawn by a pass of SurfaceIds as BufferViewRenderer draws the address views, on a
        // float target, read at its two points and at the centre, where nothing is.
        private (Color First, Color Second, Color Nothing) DrawAddressView(int pass, float rawMode = 0)
        {
            var material = Created(new Material(Resources.Load<Shader>("Shaders/SurfaceIds")));
            var target = Created(new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGBFloat));
            var noRestPositions = new GraphicsBuffer(GraphicsBuffer.Target.Raw, 3, sizeof(float));
            var bounds = _plane.GetComponent<MeshFilter>().sharedMesh.bounds;
            try
            {
                ObjectIdRenderer.Draw(target, _camera.worldToCameraMatrix, _camera.projectionMatrix,
                    new Component[] { _plane }, i => new Vector4(i + 1, 1), material, pass, (cmd, _) =>
                    {
                        cmd.SetGlobalFloat("_PlumeRawMode", rawMode);
                        cmd.SetGlobalVector("_PlumeBoundsMin", bounds.min);
                        cmd.SetGlobalVector("_PlumeBoundsSize", Vector3.Max(bounds.size, Vector3.one * 1e-6f));
                        cmd.SetGlobalBuffer("_PlumeRestPositions", noRestPositions);
                        cmd.SetGlobalVector("_PlumeRestLayout", Vector4.zero);
                    });
                var read = ReadFloat(target);
                return (PixelAt(read, FirstTriangle), PixelAt(read, SecondTriangle), PixelAt(read, Vector3.zero));
            }
            finally
            {
                noRestPositions.Release();
            }
        }

        private static void AssertColor(Color actual, Color expected, string message) =>
            Assert.That(new Vector3(actual.r, actual.g, actual.b),
                Is.EqualTo(new Vector3(expected.r, expected.g, expected.b)).Using(new Vector3EqualityComparer(0.02f)),
                $"{message}: {actual}");

        [Test]
        public void RgbView_ShowsTheRender()
        {
            CreateScene();
            ShowPlane();

            Assert.That(CameraDrawsAt(FirstTriangle), Is.True);
        }

        [Test]
        public void DepthView_ShowsTheDepthInTheColorMap([Values] DepthScale scale)
        {
            CreateScene();
            ShowPlane();
            var settings = new BufferViewSettings { view = BufferView.Depth, scale = scale };
            var range = new Vector2(5, 15);

            var (depth, view) = DrawCameraBufferView(settings, range);

            Assert.That(PixelAt(depth, FirstTriangle).r, Is.EqualTo(9).Within(0.05f), "the plane's depth");
            Assert.That(PixelAt(depth, Vector3.zero).r, Is.GreaterThanOrEqualTo(_camera.farClipPlane * 0.999f),
                "no surface, at the far plane");
            // The color map is sRGB, the target linear.
            var colormap = settings.ColormapTexture;
            AssertColor(PixelAt(view, FirstTriangle),
                colormap.GetPixelBilinear(BufferViewRenderer.ColormapPosition(9, range, scale), 0.5f).linear,
                "the plane's color");
            AssertColor(PixelAt(view, Vector3.zero),
                colormap.GetPixelBilinear(scale == DepthScale.Inverse ? 0 : 1, 0.5f).linear, "the farthest color");
        }

        [Test]
        public void NormalsView_ShowsTheNormalOfThePlane()
        {
            CreateScene();
            ShowPlane();

            var (normals, view) = DrawCameraBufferView(new BufferViewSettings { view = BufferView.Normals }, default);

            var normal = PixelAt(normals, FirstTriangle);
            Assert.That(new Vector3(normal.r, normal.g, normal.b),
                Is.EqualTo(Vector3.up).Using(new Vector3EqualityComparer(0.05f)), $"the plane's normal: {normal}");
            Assert.That(normal.a, Is.EqualTo(1), "a surface");
            Assert.That(PixelAt(normals, Vector3.zero).a, Is.EqualTo(0), "no surface");
            // n * 0.5 + 0.5, linear.
            var half = Mathf.Pow(0.5f, 2.2f);
            AssertColor(PixelAt(view, FirstTriangle), new Color(half, 1, half), "the plane's color");
        }

        // Read at pixel centres to a fraction of a pixel, 10 cm here: half a pixel off is 5 cm off.
        [Test]
        public void PositionViews_ShowThePositionAtEachPixelCentre(
            [Values(BufferView.WorldPosition, BufferView.ViewPosition)] BufferView view)
        {
            CreateScene();
            ShowPlane();

            var (_, drawn) = DrawCameraBufferView(new BufferViewSettings { view = view, cellSize = 100 }, default);

            foreach (var point in new[] { FirstTriangle, SecondTriangle })
            {
                // From the camera, 10 m above the centre, looking down with +Z up: x right, y up, z the depth.
                var expected = view == BufferView.WorldPosition
                    ? Centre + point
                    : new Vector3(point.x, point.z, 10 - point.y);
                var color = PixelAt(drawn, point);
                // Back from frac(p / 100 + 0.5) in linear colors: cells centred on 0, from -50 to 50.
                var position = new Vector3(color.r, color.g, color.b);
                for (var axis = 0; axis < 3; axis++)
                    position[axis] = Mathf.Pow(position[axis], 1 / 2.2f) * 100 - 50;

                // Absolute: the comparer's error is relative beyond 1.
                Assert.That(Vector3.Distance(position, expected), Is.LessThan(0.01f),
                    $"at {point}: {position.x:F4}, {position.y:F4}, {position.z:F4}, expected {expected}");
            }
        }

        // A floor at a round height, the plane's 1 m, mid-cell: on a cells' boundary the depth's jitter would flip it
        // between both ends of the colors, in bands.
        [Test]
        public void WorldPositionView_CentresTheCellsOnRoundCoordinates()
        {
            CreateScene();
            ShowPlane();

            var (_, drawn) = DrawCameraBufferView(new BufferViewSettings
                { view = BufferView.WorldPosition, cellSize = 1 }, default);

            foreach (var point in new[] { FirstTriangle, SecondTriangle })
                Assert.That(Mathf.Pow(PixelAt(drawn, point).g, 1 / 2.2f), Is.EqualTo(0.5f).Within(0.05f),
                    $"at {point}");
        }

        // The data of the address views, which an export writes: the object's id and the triangle's index, the
        // barycentric coordinates or the position in the mesh.
        [Test]
        public void AddressViews_GiveTheAddressOfEachSurfacePoint(
            [Values(BufferView.ObjectId, BufferView.Barycentrics, BufferView.LocalPosition)] BufferView view)
        {
            CreateScene();

            var (first, second, nothing) = DrawAddressView(6, view switch
            {
                BufferView.Barycentrics => 1,
                BufferView.LocalPosition => 2,
                _ => 0
            });

            var (expectedFirst, expectedSecond) = view switch
            {
                // Of the vertices 0, 1, 2 and 0, 2, 3.
                BufferView.Barycentrics => (new Color(0.25f, 0.5f, 0.25f), new Color(0.25f, 0.25f, 0.5f)),
                BufferView.LocalPosition => (new Color(-0.25f, 0, 0.25f), new Color(0.25f, 0, -0.25f)),
                _ => (new Color(1, 0, 0), new Color(1, 1, 0))
            };
            AssertColor(first, expectedFirst, "the first triangle");
            AssertColor(second, expectedSecond, "the second triangle");
            Assert.That(first.a, Is.EqualTo(1), "a surface");
            Assert.That(nothing.a, Is.EqualTo(0), "no surface");
        }

        // A line 6 pixels wide across the view and a disc of 8 pixels' radius beside it, drawn by the annotations over
        // the render: their edges partly cover pixels, smoothed rather than stair-stepped, whatever the multisampling.
        [Test]
        public void Annotations_DrawThickLinesAndDiscs_Antialiased()
        {
            CreateScene();
            using var annotations = new Annotations();

            annotations.AddScreenLine(new[] { Centre + new Vector3(-2, 0, -2), Centre + new Vector3(2, 0, 2) },
                new[] { Color.white, Color.white }, 6, Color.clear, Occlusion.None);
            annotations.AddDisc(Centre + new Vector3(-1.5f, 0, 1.5f), Vector3.up, 0.8f, Color.white, Color.clear,
                Occlusion.None);
            annotations.Draw(_camera);

            var image = Created(new Texture2D(annotations.Image.width, annotations.Image.height,
                TextureFormat.RGBA32, false));
            RenderTexture.active = annotations.Image;
            image.ReadPixels(new Rect(0, 0, image.width, image.height), 0, 0);
            RenderTexture.active = null;
            var alphas = image.GetPixels().Select(pixel => pixel.a).ToList();
            Assert.That(alphas.Count(alpha => alpha > 0.99f), Is.GreaterThan(200), "covered");
            Assert.That(alphas.Count(alpha => alpha > 0.05f && alpha < 0.95f), Is.GreaterThan(60), "edges smoothed");
        }

        // Seen in perspective from 10 m above the centre, lines and discs reaching the eye or behind it are cut at the
        // near plane: drawn from there on, not from where their ends behind the eye would project. Each end a
        // millimetre aside from the eye: with it, it would be anywhere on screen.
        [Test]
        public void Annotations_CutAtTheNearPlane()
        {
            CreateScene();
            _camera.orthographic = false;
            _camera.fieldOfView = 60;
            _camera.nearClipPlane = 0.3f;
            var eye = _camera.transform.position + new Vector3(0.001f, 0, 0);
            // At the centre's depth, 2 m right of it: 2 / tan(30 degrees) / 10 of the half width.
            var right = Size / 2 + Mathf.RoundToInt(2 / Mathf.Tan(30 * Mathf.Deg2Rad) / 10 * Size / 2);

            // From the eye ahead: its far part, the dot of its end.
            var fromEye = DrawnAnnotations(a => a.AddScreenLine(new[] { eye, Centre },
                new[] { Color.white, Color.white }, 6, Color.clear, Occlusion.None));
            Assert.That(Covered(fromEye).Count, Is.GreaterThan(10), "drawn");
            Assert.That(Covered(fromEye).Max(p => (p - new Vector2(Size / 2, Size / 2)).magnitude),
                Is.LessThan(6), "a dot at the centre");

            // A cone from the eye: its base seen round.
            var cone = DrawnAnnotations(a => a.AddCone(eye, Centre, 1, Color.white, Occlusion.None));
            Assert.That(Covered(cone).Count, Is.GreaterThan(40), "drawn");
            Assert.That(Covered(cone).Max(p => (p - new Vector2(Size / 2, Size / 2)).magnitude),
                Is.LessThan(8), "round, at the centre");

            // From 2 m right of the centre to behind the eye: from its end to the screen's right edge.
            var throughEye = DrawnAnnotations(a => a.AddScreenLine(
                new[] { Centre + new Vector3(2, 0, 0), eye + new Vector3(2, 5, 0) },
                new[] { Color.white, Color.white }, 6, Color.clear, Occlusion.None));
            Assert.That(Covered(throughEye).Min(p => p.x), Is.GreaterThan(right - 5), "from its end on");
            Assert.That(Covered(throughEye).Max(p => p.x), Is.EqualTo(Size - 1), "to the edge");

            // Upright, 1 m right of the eye, half behind it: on the right only.
            var disc = DrawnAnnotations(a => a.AddDisc(eye + Vector3.right, Vector3.right, 3, Color.white,
                Color.clear, Occlusion.None));
            Assert.That(Covered(disc).Count, Is.GreaterThan(40), "drawn");
            Assert.That(Covered(disc).Min(p => p.x), Is.GreaterThan(Size / 2), "on the right");
        }

        // The annotations' image of the camera, once draw added to them.
        private Texture2D DrawnAnnotations(Action<Annotations> draw)
        {
            using var annotations = new Annotations();
            draw(annotations);
            annotations.Draw(_camera);
            var image = Created(new Texture2D(annotations.Image.width, annotations.Image.height,
                TextureFormat.RGBA32, false));
            RenderTexture.active = annotations.Image;
            image.ReadPixels(new Rect(0, 0, image.width, image.height), 0, 0);
            RenderTexture.active = null;
            return image;
        }

        // The pixels of image partly covered or more.
        private static List<Vector2> Covered(Texture2D image)
        {
            var covered = new List<Vector2>();
            for (var y = 0; y < image.height; y++)
            for (var x = 0; x < image.width; x++)
            {
                if (image.GetPixel(x, y).a > 0.05f)
                    covered.Add(new Vector2(x, y));
            }

            return covered;
        }

        // In the order of SurfaceIds' passes; shown linear.
        [Test]
        public void AddressViews_ColorEachSurfacePoint(
            [Values(BufferView.ObjectId, BufferView.TriangleId, BufferView.Barycentrics, BufferView.LocalPosition)]
            BufferView view)
        {
            CreateScene();

            var (first, second, nothing) = DrawAddressView(view - BufferView.ObjectId);

            Assert.That(first.a, Is.EqualTo(1), "opaque");
            Assert.That(nothing.a, Is.EqualTo(0), "nothing drawn");
            Color Linear(float r, float g, float b) => new Color(r, g, b).linear;
            switch (view)
            {
                case BufferView.ObjectId:
                    AssertColor(second, first, "one object, one color");
                    Assert.That(first, Is.Not.EqualTo(Color.black), "a color");
                    break;
                case BufferView.TriangleId:
                    Assert.That(second, Is.Not.EqualTo(first), "a color per triangle");
                    break;
                case BufferView.Barycentrics:
                    AssertColor(first, Linear(0.25f, 0.5f, 0.25f), "the first triangle");
                    AssertColor(second, Linear(0.25f, 0.25f, 0.5f), "the second triangle");
                    break;
                default:
                    // Within the mesh's bounds, from -0.5 to 0.5, flat along y.
                    AssertColor(first, Linear(0.25f, 0, 0.75f), "the first triangle");
                    AssertColor(second, Linear(0.75f, 0, 0.25f), "the second triangle");
                    break;
            }
        }
    }
}
