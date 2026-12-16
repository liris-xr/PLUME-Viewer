using System;
using System.Collections.Generic;
using PLUME.Viewer.Gaze;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// The eye gaze at the current time, drawn in every preview by an <see cref="EyeGazeOverlay"/>: its footprint on
    /// the surfaces, weighted as the eye gaze heatmap weights the sample with the foveal angle and spread they share
    /// (see <see cref="EyeGazeSourceSettings"/>), a ray to the surface it lands on and, looking through the XR camera,
    /// a circle of the foveal angle.
    /// </summary>
    public class EyeGazeVisualizer : Visualizer
    {
        // The heatmap's depth resolution, for the same occlusion.
        private const int DepthResolution = 512;

        private static readonly Color RayColor = new(1f, 0.85f, 0.2f);

        private static readonly int GazeViewProperty = Shader.PropertyToID("_PlumeGazeView");
        private static readonly int GazeProjectionProperty = Shader.PropertyToID("_PlumeGazeProjection");
        private static readonly int NSigmasProperty = Shader.PropertyToID("_PlumeNSigmas");
        private static readonly int GazeDepthProperty = Shader.PropertyToID("_PlumeGazeDepth");
        private static readonly int ObjectToWorldProperty = Shader.PropertyToID("_PlumeObjectToWorld");
        private static readonly int ObjectIdProperty = Shader.PropertyToID("_PlumeObjectId");
        private static readonly int FarProperty = Shader.PropertyToID("_PlumeFar");

        /// <summary>The visualizer the previews show, null when there is none.</summary>
        public static EyeGazeVisualizer Instance { get; private set; }

        // The gaze of the source the user chose, null while there is no record.
        [NonSerialized] public GazeOverTime gazeOverTime;
        [NonSerialized] public float halfAngleDeg = 2.5f;
        [NonSerialized] public float nSigmas = 4f;

        /// <summary>The world pose of the gaze at the current time, looking along +Z; null when none is shown.
        /// </summary>
        public Pose? Gaze { get; private set; }

        public Transform XrCamera { get; private set; }

        /// <summary>Distance to the surface at the center of the gaze, null when there is none within
        /// <see cref="GazeOverTime.Far"/>; read back from the GPU a few frames late.</summary>
        public float? HitDistance { get; private set; }

        /// <summary>Why no gaze is shown, or that it lands on no surface; null when there is nothing to tell.</summary>
        public string Status => Gaze == null ? _hiddenReason
            : HitDistance == null ? $"The gaze hits no surface within {GazeOverTime.Far:0} m." : null;

        private string _hiddenReason;

        private Material _material;
        private RenderTexture _depth;
        private bool _hitReadPending;
        private Mesh _ray;
        private Matrix4x4 _view;
        private Matrix4x4 _projection;
        private int _renderedFrame = -1;

        // The replayed renderers, and the id of those the XR camera renders, drawn with it in the gaze depth.
        private readonly List<Renderer> _renderers = new();
        private readonly List<Renderer> _seen = new();
        private readonly Dictionary<Renderer, int> _ids = new();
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
            var ctx = isEnabled && player.IsRecordLoaded && gazeOverTime != null
                ? player.GetMainPlayerContext()
                : null;
            if (ctx == null)
                return null;

            if (gazeOverTime.Camera == Guid.Empty)
                return "Choose the XR camera to show the gaze.";

            var replayCameraId = ctx.GetReplayInstanceId(gazeOverTime.Camera);
            var xrCamera = replayCameraId.HasValue ? ctx.FindGameObjectByInstanceId(replayCameraId.Value) : null;
            var gaze = gazeOverTime.At(player.GetCurrentPlayTimeInNanoseconds(),
                xrCamera != null ? xrCamera.transform : null);
            if (gaze.Pose == null)
                return gaze.Reason;

            XrCamera = xrCamera.transform;
            Gaze = gaze.Pose;
            return null;
        }

        /// <summary>
        /// Draws the footprint and the ray of the gaze seen by <paramref name="camera"/> on <paramref name="target"/>,
        /// cleared, over what <paramref name="camera"/> renders. Only while <see cref="Gaze"/> is not null.
        /// </summary>
        public void DrawOverlay(RenderTexture target, Camera camera)
        {
            RenderGazeDepth();

            // Every renderer the camera sees hides the gaze behind it, and gets its footprint if the gaze sees it.
            ObjectIdRenderer.Cull(_renderers, ReplayObjects.LodGroups, camera.worldToCameraMatrix,
                camera.projectionMatrix, r => ObjectIdRenderer.IsDrawn(r, camera), _drawn);
            _drawnIds.Clear();
            foreach (var r in _drawn)
                _drawnIds.Add(_ids.TryGetValue(r, out var id) ? id : 0);

            ObjectIdRenderer.Draw(target, camera.worldToCameraMatrix, camera.projectionMatrix, _drawn,
                index => new Vector4(_drawnIds[index], 0, 0, 0), _material, 1);

            var gaze = Gaze.Value;
            var color = QualitySettings.activeColorSpace == ColorSpace.Linear ? RayColor.linear : RayColor;

            // The shader ends the ray on the surface in the gaze depth, without reading it back.
            var cmd = new CommandBuffer { name = "PLUME eye gaze ray" };
            cmd.SetRenderTarget(target);
            cmd.SetGlobalMatrix(ObjectToWorldProperty, Matrix4x4.TRS(gaze.position, gaze.rotation, Vector3.one));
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
                _material.SetFloat(FarProperty, GazeOverTime.Far);
                _ray = new Mesh { name = "EyeGazeRay", hideFlags = HideFlags.HideAndDontSave };
                _ray.vertices = new[] { Vector3.zero, Vector3.forward };
                _ray.SetIndices(new[] { 0, 1 }, MeshTopology.Lines, 0);
            }

            var gaze = Gaze.Value;
            _view = Matrix4x4.Scale(new Vector3(1, 1, -1)) *
                    Matrix4x4.TRS(gaze.position, gaze.rotation, Vector3.one).inverse;
            _projection = GazeOverTime.Lens(halfAngleDeg);
            _material.SetMatrix(GazeViewProperty, _view);
            _material.SetMatrix(GazeProjectionProperty, _projection);
            _material.SetFloat(NSigmasProperty, nSigmas);
            _material.SetTexture(GazeDepthProperty, _depth);

            _renderers.Clear();
            _renderers.AddRange(ReplayObjects.Renderers);

            // What the XR camera renders, in the gaze's frustum.
            var xrCamera = XrCamera.GetComponent<Camera>();
            ObjectIdRenderer.Cull(_renderers, ReplayObjects.LodGroups, _view, _projection,
                r => xrCamera == null
                    ? r != null && r.enabled && r.gameObject.activeInHierarchy
                    : ObjectIdRenderer.IsDrawn(r, xrCamera), _seen);
            _ids.Clear();
            for (var i = 0; i < _seen.Count; i++)
                _ids[_seen[i]] = i + 1;

            ObjectIdRenderer.Draw(_depth, _view, _projection, _seen, index => new Vector4(index + 1, 0, 0, 0),
                _material, 0);

            // The texel the heatmap reads at the center of the gaze, a few frames late: a synchronous read stalls the
            // frame on the GPU.
            if (!_hitReadPending)
            {
                _hitReadPending = true;
                AsyncGPUReadback.Request(_depth, 0, DepthResolution / 2, 1, DepthResolution / 2, 1, 0, 1,
                    TextureFormat.RGBAFloat, OnHitRead);
            }
        }

        private void OnHitRead(AsyncGPUReadbackRequest request)
        {
            _hitReadPending = false;
            if (this == null || request.hasError)
                return;

            var center = request.GetData<Vector4>()[0];
            HitDistance = center.y > 0 ? center.x : null;
        }
    }
}
