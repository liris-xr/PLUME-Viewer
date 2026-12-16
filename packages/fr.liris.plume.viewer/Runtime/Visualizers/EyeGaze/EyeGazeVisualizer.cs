using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Gaze;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Visualizers.EyeGaze
{
    [ParametersLayout("eye_gaze_visualizer_options")]
    public class EyeGazeVisualizerParameters : AnalysisParameters
    {
        // The XR camera the viewer suggested by default, that of the record it was set up for: other records do not
        // have it, the hint falling back to the main camera.
        private const string DefaultXRCameraId = "33b60d91957b471caf8b05fbcfd37d5d";

        [Hint(DefaultXRCameraId, Tag = "MainCamera")]
        public RecordedObject<Camera> XRCamera;

        [Hint("<EyeGaze>/pose/position")]
        public string PositionAction;

        [Hint("<EyeGaze>/pose/rotation")]
        public string RotationAction;

        /// <summary>Between the optical axis of the eye and the fovea boundary: the footprint's radius.</summary>
        [Unit("°")]
        public float FovealAngle = 2.5f;

        [Tooltip("Colors the footprint, from its edge to the center of the gaze")]
        public Colormap ColorMap = Colormap.Turbo;

        [Tooltip("The foveal cone, from the eye to the surface it lands on")]
        public bool ShowCone = true;

        [AllowEmpty]
        [Tooltip("Objects the gaze passes through, e.g. a HUD or a vignette in front of the camera.")]
        public RecordedObject<GameObject>[] Ignored = { };

        [Unit("σ")]
        [Tooltip("Gaussian footprint width, in standard deviations")]
        public float Spread = 4;

        // The frame chosen in the gaze frame field, for a new choice to update the visualizer (see EyeGazeFrameField).
        internal EyeGazeCoordinateSystem? ChosenFrame;
        internal bool UseHeadPose;
    }

    /// <summary>
    /// The eye gaze at the current frame, drawn in every viewport: its footprint on the surfaces, weighted as the eye
    /// gaze heatmap weights the sample with the foveal angle and spread they share (see
    /// <see cref="EyeGazeSourceSettings"/>), a ray to the surface it lands on and, looking through the XR camera, a
    /// circle of the foveal angle; and the foveal cone, from the eye to that surface. Its status names the object it
    /// looks at (see <see cref="SceneHits"/>).
    /// </summary>
    public class EyeGazeVisualizer : Visualizer<EyeGazeVisualizerParameters>
    {
        private static readonly Color RayColor = new(1f, 0.85f, 0.2f);
        private const float ConeOpacity = 0.25f;

        // As far as the cone goes, past it the gaze's surface or none: at the far plane, it would hide the view.
        private const float ConeMaxLength = 10f;
        private const int ConeSegments = 32;

        private static readonly int GazeViewProperty = Shader.PropertyToID("_PlumeGazeView");
        private static readonly int GazeProjectionProperty = Shader.PropertyToID("_PlumeGazeProjection");
        private static readonly int NSigmasProperty = Shader.PropertyToID("_PlumeNSigmas");
        private static readonly int GazeDepthProperty = Shader.PropertyToID("_PlumeGazeDepth");
        private static readonly int ObjectIdProperty = Shader.PropertyToID("_PlumeObjectId");
        private static readonly int FarProperty = Shader.PropertyToID("_PlumeFar");
        private static readonly int ColormapProperty = Shader.PropertyToID("_PlumeColormap");

        // The fields shared with the gaze analyses, and the gaze frame field, which reads the gaze of the source.
        private ObjectPickerField _xrCameraField;
        private InputActionField _positionActionField;
        private InputActionField _rotationActionField;
        private EyeGazeFrameField _gazeFrameField;
        private FloatField _fovealAngleField;
        private FloatField _spreadField;
        private Record _sourceRecord;

        // The world pose of the gaze at the current frame, looking along +Z; null when none is shown, and why.
        private Pose? _gaze;
        private string _hiddenReason;
        private Camera _xrCamera;

        // What the gaze hit at the last read.
        private SceneHit? _hit;

        private Material _material;
        private SceneHits _hits;
        private bool _hitReadPending;
        private Mesh _ray;
        private Mesh _cone;
        private MaterialPropertyBlock _coneProperties;

        // The replayed renderers, those a viewport draws getting the id they have in the gaze depth.
        private readonly List<Renderer> _renderers = new();
        private readonly List<Renderer> _drawn = new();
        private readonly List<int> _drawnIds = new();

        public override string Title => "Eye Gaze";

        protected override int Order => 0;

        protected override string Status => _gaze == null ? _hiddenReason : StatusOf(_hit, NameOf);

        protected override void SetUpOptions(VisualElement options)
        {
            _xrCameraField = options.Q<ObjectPickerField>(nameof(EyeGazeVisualizerParameters.XRCamera));
            _positionActionField = options.Q<InputActionField>(nameof(EyeGazeVisualizerParameters.PositionAction));
            _rotationActionField = options.Q<InputActionField>(nameof(EyeGazeVisualizerParameters.RotationAction));
            _gazeFrameField = options.Q<EyeGazeFrameField>("gaze-frame");
            _fovealAngleField = options.Q<FloatField>(nameof(EyeGazeVisualizerParameters.FovealAngle));
            _spreadField = options.Q<FloatField>(nameof(EyeGazeVisualizerParameters.Spread));
        }

        protected override void RefreshOptions()
        {
            // One gaze source per record, shared with the gaze analyses.
            if (_sourceRecord != Record)
            {
                _sourceRecord = Record;
                EyeGazeSourceSettings.For(Record).Bind(_xrCameraField, _positionActionField, _rotationActionField,
                    _gazeFrameField, _fovealAngleField, _spreadField);
            }

            _gazeFrameField.Refresh(Record, Parameters.XRCamera.Guid, Parameters.PositionAction,
                Parameters.RotationAction, Record.FullRange);
            Parameters.ChosenFrame = _gazeFrameField.ChosenFrame;
            Parameters.UseHeadPose = _gazeFrameField.UseHeadPose;
        }

        protected override void OnReplayUpdate(Frame frame)
        {
            _gaze = null;
            _hiddenReason = null;
            if (_gazeFrameField.Gaze is not { } source)
                return;

            var gaze = source.At(frame);
            if (gaze.Pose is not { } pose)
            {
                _hiddenReason = gaze.Reason;
                return;
            }

            // The gaze sees what the XR camera draws: At finds none without its Camera.
            _xrCamera = frame.Find(Parameters.XRCamera);
            _gaze = pose;
            RenderGazeDepth(frame.Context);
            Draw.Custom(DrawFootprint);
        }

        protected override void OnStop()
        {
            _gaze = null;
            _hit = null;
            _hitReadPending = false;
            if (_material == null)
                return;

            Object.Destroy(_material);
            Object.Destroy(_ray);
            Object.Destroy(_cone);
            _hits.Dispose();
            _material = null;
            _hits = null;
        }

        // The depth the gaze sees, as the heatmap renders it, and what it hits at its center, read once the last read
        // is done.
        private void RenderGazeDepth(PlayerContext replay)
        {
            if (_material == null)
            {
                _material = new Material(Resources.Load<Shader>("Shaders/EyeGaze"))
                    { hideFlags = HideFlags.HideAndDontSave };
                _hits = new SceneHits(GazeOverTime.Resolution);
                _material.SetFloat(FarProperty, GazeOverTime.Far);
                _material.SetTexture(GazeDepthProperty, _hits.Depth);
                _ray = new Mesh { name = "EyeGazeRay", hideFlags = HideFlags.HideAndDontSave };
                _ray.vertices = new[] { Vector3.zero, Vector3.forward };
                _ray.SetIndices(new[] { 0, 1 }, MeshTopology.Lines, 0);
                _cone = ConeMesh(ConeSegments);
                _coneProperties = new MaterialPropertyBlock();
                _coneProperties.SetFloat(FarProperty, ConeMaxLength);
            }

            // From the XR camera's near plane on, as the eye gaze heatmap.
            var projection = GazeOverTime.Lens(Parameters.FovealAngle, _xrCamera.nearClipPlane);
            _hits.Draw(replay, _xrCamera.cullingMask, _gaze.Value, projection, _hitReadPending ? null : OnHit,
                HiddenOf(replay, Parameters.Ignored.Select(ignored => ignored.Guid)));
            _hitReadPending = true;
            _material.SetMatrix(GazeViewProperty, _hits.View);
            _material.SetMatrix(GazeProjectionProperty, projection);
            _material.SetFloat(NSigmasProperty, Parameters.Spread);
            _material.SetTexture(ColormapProperty, ColormapField.Texture(Parameters.ColorMap));

            _renderers.Clear();
            _renderers.AddRange(ReplayObjects.Renderers);
        }

        private void OnHit(SceneHit? hit)
        {
            _hitReadPending = false;
            if (_hits != null)
                _hit = hit;
        }

        // For a viewport: the footprint and the ray its camera sees and, when it looks through the XR camera, the
        // circle of the foveal angle around where the gaze lands.
        private void DrawFootprint(DrawTarget target)
        {
            var camera = target.Camera;
            var gaze = _gaze.Value;

            // Every renderer the camera sees hides the gaze behind it, and gets its footprint if the gaze sees it.
            ObjectIdRenderer.Cull(_renderers, ReplayObjects.LodGroups, camera.worldToCameraMatrix,
                camera.projectionMatrix, r => ObjectIdRenderer.IsDrawn(r, camera.cullingMask), _drawn);
            _drawnIds.Clear();
            foreach (var r in _drawn)
                _drawnIds.Add(_hits.IdOf(r));

            ObjectIdRenderer.Draw(target.Image, camera.worldToCameraMatrix, camera.projectionMatrix, _drawn,
                index => new Vector4(_drawnIds[index], 0, 0, 0), _material, 1);

            var color = QualitySettings.activeColorSpace == ColorSpace.Linear ? RayColor.linear : RayColor;

            // The shader ends the ray on the surface in the gaze depth, without reading it back.
            var cmd = new CommandBuffer { name = "PLUME eye gaze ray" };
            cmd.SetRenderTarget(target.Image);
            cmd.SetGlobalVector(ObjectIdProperty, color);
            cmd.DrawMesh(_ray, Matrix4x4.TRS(gaze.position, gaze.rotation, Vector3.one), _material, 0, 2);
            if (Parameters.ShowCone)
            {
                cmd.SetGlobalVector(ObjectIdProperty, new Color(color.r, color.g, color.b, ConeOpacity));
                cmd.DrawMesh(_cone, ConeMatrix(gaze, Parameters.FovealAngle), _material, 0, 3, _coneProperties);
            }

            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();

            var xrCamera = _xrCamera.transform;
            var looksThrough = Vector3.Distance(camera.transform.position, xrCamera.position) < 0.001f &&
                               Quaternion.Angle(camera.transform.rotation, xrCamera.rotation) < 0.1f;
            if (looksThrough)
                target.Annotations.AddRing(gaze.position + gaze.forward * (_hit?.Distance ?? GazeOverTime.Far),
                    Parameters.FovealAngle);
        }

        /// <summary>
        /// Whether a renderer or graphic of the replay is one of the objects, or of their children, that the gaze
        /// passes through, as a frame hides them from an analysis (see
        /// <see cref="Frame.Hide{T}(RecordedObject{T})"/>).
        /// </summary>
        /// <param name="ignored">The record identifiers of the objects.</param>
        public static Predicate<Component> HiddenOf(PlayerContext replay, IEnumerable<Guid> ignored)
        {
            var hidden = new HashSet<int>();
            foreach (var id in ignored)
            {
                var instanceId = replay.GetReplayInstanceId(id);
                var go = instanceId.HasValue ? replay.FindGameObjectByInstanceId(instanceId.Value) : null;
                if (go == null)
                    continue;

                foreach (var t in go.GetComponentsInChildren<Transform>(true))
                    hidden.Add(t.gameObject.GetInstanceID());
            }

            return hidden.Count == 0 ? null : component => hidden.Contains(component.gameObject.GetInstanceID());
        }

        /// <summary>
        /// What the status tells of a gaze shown, e.g. "Looking at: Table": the object at its center, or that it lands
        /// on no surface.
        /// </summary>
        /// <param name="nameOf">The name of an object, by its record identifier.</param>
        public static string StatusOf(SceneHit? hit, Func<Guid, string> nameOf) => hit is { } h
            ? $"Looking at: {nameOf(h.Object.Guid)}"
            : $"The gaze hits no surface within {GazeOverTime.Far:0} m.";

        /// <summary>
        /// The side of a cone, its apex at the origin and its base the unit circle at z = 1, its faces outwards. Open:
        /// the footprint shows its end.
        /// </summary>
        public static Mesh ConeMesh(int segments)
        {
            var vertices = new Vector3[segments + 1];
            var triangles = new int[segments * 3];
            for (var i = 0; i < segments; i++)
            {
                var angle = 2 * Mathf.PI * i / segments;
                vertices[i + 1] = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 1);
                // Clockwise seen from outside, as Unity's front faces.
                triangles[i * 3 + 1] = (i + 1) % segments + 1;
                triangles[i * 3 + 2] = i + 1;
            }

            var mesh = new Mesh { name = "EyeGazeCone", hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            return mesh;
        }

        /// <summary>Places the <see cref="ConeMesh"/> at the eye along <paramref name="gaze"/>, opening at the foveal
        /// angle; the shader sets its length.</summary>
        public static Matrix4x4 ConeMatrix(Pose gaze, float halfAngleDeg)
        {
            var radius = Mathf.Tan(halfAngleDeg * Mathf.Deg2Rad);
            return Matrix4x4.TRS(gaze.position, gaze.rotation, new Vector3(radius, radius, 1));
        }

        // As the per-object heatmap's table names it.
        private static string NameOf(Guid gameObject) =>
            ReplayObjects.Catalog.TryGet(gameObject, out var info) ? info.Name : gameObject.ToString("N");
    }
}
