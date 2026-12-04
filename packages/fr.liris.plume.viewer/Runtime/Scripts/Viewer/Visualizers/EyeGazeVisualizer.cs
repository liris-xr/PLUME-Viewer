using System;
using System.Collections.Generic;
using PLUME.Sample.Unity;
using PLUME.Viewer.Analysis.EyeGaze;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// The eye gaze at the current time, drawn in every preview by an <see cref="EyeGazeOverlay"/>: its footprint on
    /// the surfaces, weighted as the eye gaze heatmap weights the sample (see <see cref="EyeGazeAnalysisModule"/>), a
    /// ray to the surface it lands on and, looking through the XR camera, a circle of the foveal angle.
    /// </summary>
    public class EyeGazeVisualizer : Visualizer
    {
        // The heatmap's frustum and depth resolution, for the same footprint and occlusion.
        public const float Near = 0.3f;
        public const float Far = 1000f;
        private const int DepthResolution = 512;

        private static readonly Color RayColor = new(1f, 0.85f, 0.2f);

        private static readonly int GazeViewProperty = Shader.PropertyToID("_PlumeGazeView");
        private static readonly int GazeProjectionProperty = Shader.PropertyToID("_PlumeGazeProjection");
        private static readonly int NSigmasProperty = Shader.PropertyToID("_PlumeNSigmas");
        private static readonly int GazeDepthProperty = Shader.PropertyToID("_PlumeGazeDepth");
        private static readonly int ObjectToWorldProperty = Shader.PropertyToID("_PlumeObjectToWorld");
        private static readonly int ObjectIdProperty = Shader.PropertyToID("_PlumeObjectId");

        /// <summary>The visualizer the previews show, null when there is none.</summary>
        public static EyeGazeVisualizer Instance { get; private set; }

        [NonSerialized] public string xrCameraId = "";
        // The frame the user chose, null to read the one the record guarantees; see EyeGazePlacer.
        [NonSerialized] public EyeGazeCoordinateSystem? chosenFrame;
        [NonSerialized] public bool useHeadPose;
        [NonSerialized] public string gazePositionAction = "<EyeGaze>/pose/position";
        [NonSerialized] public string gazeRotationAction = "<EyeGaze>/pose/rotation";
        [NonSerialized] public float halfAngleDeg = 2.5f;
        [NonSerialized] public float nSigmas = 4f;

        /// <summary>The world pose of the gaze at the current time, looking along +Z; null when none is shown.
        /// </summary>
        public Pose? Gaze { get; private set; }

        public Transform XrCamera { get; private set; }

        /// <summary>Distance to the surface at the center of the gaze, null when there is none within
        /// <see cref="Far"/>.</summary>
        public float? HitDistance { get; private set; }

        /// <summary>Why no gaze is shown, or that it lands on no surface; null when there is nothing to tell.</summary>
        public string Status => Gaze == null ? _hiddenReason
            : HitDistance == null ? $"No surface within {Far:0} m." : null;

        private string _hiddenReason;

        private IReadOnlySamplesSortedList<RawSample<InputAction>> _positionSamples;
        private IReadOnlySamplesSortedList<RawSample<InputAction>> _rotationSamples;
        private string _cachedPositionAction;
        private string _cachedRotationAction;

        // Parsed again only when the identifier changes.
        private string _parsedXrCameraId;
        private Guid _xrCameraGuid;

        private Material _material;
        private RenderTexture _depth;
        private Texture2D _centerTexel;
        private Mesh _ray;
        private Matrix4x4 _view;
        private Matrix4x4 _projection;
        private int _renderedFrame = -1;

        // The replayed renderers, and the id of those the XR camera renders, drawn with it in the gaze depth.
        private readonly List<Renderer> _renderers = new();
        private readonly List<Renderer> _seen = new();
        private readonly Dictionary<Renderer, int> _ids = new();
        private readonly Plane[] _frustum = new Plane[6];
        private readonly List<Renderer> _drawn = new();
        private readonly List<int> _drawnIds = new();

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;

            Destroy(_material);
            Destroy(_centerTexel);
            Destroy(_ray);
            if (_depth != null)
                _depth.Release();
            Destroy(_depth);
        }

        private void LateUpdate()
        {
            Gaze = null;
            _hiddenReason = FindGaze();
        }

        // Places the gaze of the current time, or tells why there is none to show.
        private string FindGaze()
        {
            var ctx = isEnabled && player.IsRecordLoaded ? player.GetMainPlayerContext() : null;
            if (ctx == null)
                return null;

            if (_positionSamples == null
                || _cachedPositionAction != gazePositionAction
                || _cachedRotationAction != gazeRotationAction)
            {
                _positionSamples = EyeGazeSamples.Of(player.Record.InputActions,
                    gazePositionAction, InputAction.ValueOneofCase.Vector3);
                _rotationSamples = EyeGazeSamples.Of(player.Record.InputActions,
                    gazeRotationAction, InputAction.ValueOneofCase.Quaternion);
                _cachedPositionAction = gazePositionAction;
                _cachedRotationAction = gazeRotationAction;
            }

            if (xrCameraId != _parsedXrCameraId)
            {
                _parsedXrCameraId = xrCameraId;
                _xrCameraGuid = Guid.TryParse(xrCameraId, out var parsed) ? parsed : Guid.Empty;
            }

            if (_xrCameraGuid == Guid.Empty)
                return "Choose the XR camera.";

            var replayCameraId = ctx.GetReplayInstanceId(_xrCameraGuid);
            var xrCamera = replayCameraId.HasValue ? ctx.FindGameObjectByInstanceId(replayCameraId.Value) : null;
            if (xrCamera == null)
                return "The XR camera is not in the scene at this time.";

            var currentTime = player.GetCurrentPlayTimeInNanoseconds();
            var positionSample = EyeGazeSamples.At(_positionSamples, currentTime);
            var rotationSample = EyeGazeSamples.At(_rotationSamples, currentTime);
            if (positionSample == null || rotationSample == null)
                return "No gaze sample at this time.";

            var placer = new EyeGazePlacer(player.Record, _xrCameraGuid, chosenFrame, useHeadPose);
            if (!placer.Admits(positionSample, rotationSample))
                return $"Gaze hidden at this time: {placer.Tally.MainReason ?? "sampled before the first frame"}.";

            XrCamera = xrCamera.transform;
            Gaze = placer.Place(positionSample, rotationSample, XrCamera);
            return null;
        }

        /// <summary>
        /// Draws the footprint and the ray of the gaze seen by <paramref name="camera"/> on <paramref name="target"/>,
        /// cleared, over what <paramref name="camera"/> renders. Only while <see cref="Gaze"/> is not null.
        /// </summary>
        public void DrawOverlay(RenderTexture target, Camera camera)
        {
            RenderGazeDepth();

            // Every renderer the camera shows hides the gaze behind it, and gets its footprint if the gaze sees it.
            _drawn.Clear();
            _drawnIds.Clear();
            foreach (var r in _renderers)
            {
                if (!ObjectIdRenderer.IsDrawn(r, camera))
                    continue;

                _drawn.Add(r);
                _drawnIds.Add(_ids.TryGetValue(r, out var id) ? id : 0);
            }

            ObjectIdRenderer.Draw(target, camera.worldToCameraMatrix, camera.projectionMatrix, _drawn,
                index => new Vector4(_drawnIds[index], 0, 0, 0), _material, 1);

            var gaze = Gaze.Value;
            var length = HitDistance ?? Far;
            _ray.vertices = new[] { gaze.position, gaze.position + gaze.forward * length };
            _ray.RecalculateBounds();
            var color = QualitySettings.activeColorSpace == ColorSpace.Linear ? RayColor.linear : RayColor;
            // Faded when it lands nowhere.
            color.a = HitDistance == null ? 0.3f : 1f;

            var cmd = new UnityEngine.Rendering.CommandBuffer { name = "PLUME eye gaze ray" };
            cmd.SetRenderTarget(target);
            cmd.SetGlobalMatrix(ObjectToWorldProperty, Matrix4x4.identity);
            cmd.SetGlobalVector(ObjectIdProperty, color);
            cmd.DrawMesh(_ray, Matrix4x4.identity, _material, 0, 2);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
        }

        // Once a frame, for every preview: the depth the gaze sees, as the heatmap renders it, and the surface at its
        // center.
        private void RenderGazeDepth()
        {
            if (_renderedFrame == Time.frameCount)
                return;

            _renderedFrame = Time.frameCount;

            if (_material == null)
            {
                _material = new Material(Resources.Load<Shader>("Shaders/EyeGaze"))
                    { hideFlags = HideFlags.HideAndDontSave };
                _depth = new RenderTexture(DepthResolution, DepthResolution, 24, RenderTextureFormat.ARGBFloat)
                    { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
                _centerTexel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true)
                    { hideFlags = HideFlags.HideAndDontSave };
                _ray = new Mesh { name = "EyeGazeRay", hideFlags = HideFlags.HideAndDontSave };
                _ray.vertices = new Vector3[2];
                _ray.SetIndices(new[] { 0, 1 }, MeshTopology.Lines, 0);
            }

            var gaze = Gaze.Value;
            _view = Matrix4x4.Scale(new Vector3(1, 1, -1)) *
                    Matrix4x4.TRS(gaze.position, gaze.rotation, Vector3.one).inverse;
            _projection = Matrix4x4.Perspective(halfAngleDeg * 2, 1, Near, Far);
            _material.SetMatrix(GazeViewProperty, _view);
            _material.SetMatrix(GazeProjectionProperty, _projection);
            _material.SetFloat(NSigmasProperty, nSigmas);
            _material.SetTexture(GazeDepthProperty, _depth);

            _renderers.Clear();
            _renderers.AddRange(ReplayObjects.Renderers);

            // What the XR camera renders, in the gaze's frustum.
            var xrCamera = XrCamera.GetComponent<Camera>();
            GeometryUtility.CalculateFrustumPlanes(_projection * _view, _frustum);
            _seen.Clear();
            _ids.Clear();
            foreach (var r in _renderers)
            {
                if ((xrCamera == null ? r != null && r.enabled && r.gameObject.activeInHierarchy
                        : ObjectIdRenderer.IsDrawn(r, xrCamera)) && GeometryUtility.TestPlanesAABB(_frustum, r.bounds))
                {
                    _seen.Add(r);
                    _ids[r] = _seen.Count;
                }
            }

            ObjectIdRenderer.Draw(_depth, _view, _projection, _seen, index => new Vector4(index + 1, 0, 0, 0),
                _material, 0);

            // The texel the heatmap reads at the center of the gaze.
            var previousActive = RenderTexture.active;
            RenderTexture.active = _depth;
            _centerTexel.ReadPixels(new Rect(DepthResolution / 2, DepthResolution / 2, 1, 1), 0, 0);
            RenderTexture.active = previousActive;
            var center = _centerTexel.GetPixel(0, 0);
            HitDistance = center.g > 0 ? center.r : null;
        }
    }
}
