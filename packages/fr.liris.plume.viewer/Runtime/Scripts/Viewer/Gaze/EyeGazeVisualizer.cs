using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Visualizers
{
    [ParametersLayout("eye_gaze_visualizer_options")]
    public class EyeGazeVisualizerParameters : AnalysisParameters
    {
        public GazeSource Gaze;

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
    }

    /// <summary>
    /// The eye gaze at the current frame, drawn in every viewport: its footprint on the surfaces, weighted as the eye
    /// gaze heatmap weights the sample with its foveal angle and spread, by a shader of its own; a ray to the surface
    /// it lands on, as last read, and, looking through the XR camera, a circle of the foveal angle; and the foveal cone,
    /// from the eye to that surface, as lines and a disc of its <see cref="Visualizer.Draw"/>. Its status names the
    /// object it looks at (see <see cref="VisibilityBuffer"/>).
    /// </summary>
    public class EyeGazeVisualizer : Visualizer<EyeGazeVisualizerParameters>
    {
        private static readonly Color RayColor = new(1f, 0.85f, 0.2f);
        private static readonly Color Outline = new(0, 0, 0, 0.6f);
        private const float RayWidth = 2;
        private const float ConeOpacity = 0.25f;
        private const float ConeFillOpacity = 0.1f;

        // As far as the cone goes, past it the gaze's surface or none: at the far plane, it would hide the view.
        private const float ConeMaxLength = 10f;

        // Hidden/PLUME/EyeGaze's pass.
        private const int FootprintPass = 0;

        private static readonly int GazeViewProperty = Shader.PropertyToID("_PlumeGazeView");
        private static readonly int GazeProjectionProperty = Shader.PropertyToID("_PlumeGazeProjection");
        private static readonly int NSigmasProperty = Shader.PropertyToID("_PlumeNSigmas");
        private static readonly int GazeDepthProperty = Shader.PropertyToID("_PlumeGazeDepth");
        private static readonly int ColormapProperty = Shader.PropertyToID("_PlumeColormap");

        // The world pose of the gaze at the current frame, looking along +Z; null when none is shown, and why.
        private Pose? _gaze;
        private string _hiddenReason;
        private Camera _xrCamera;

        // What the gaze hit at the last read.
        private PickHit? _hit;

        private Material _material;
        private VisibilityBuffer _hits;
        private bool _hitReadPending;

        // The replay, and what a viewport draws of it, each with the id it has in what the gaze sees.
        private PlayerContext _replay;
        private readonly List<Component> _drawn = new();
        private readonly List<int> _drawnIds = new();

        public override string Title => "Eye Gaze";

        protected internal override int Order => 0;

        protected internal override string Status => _gaze == null ? _hiddenReason : StatusOf(_hit, NameOf);

        protected internal override void OnReplayUpdate(Frame frame)
        {
            _gaze = null;
            _hiddenReason = null;
            if (Parameters.Gaze is not { } source)
                return;

            var gaze = source.WorldGazeAt(frame);
            if (gaze.Pose is not { } pose)
            {
                _hiddenReason = gaze.Reason;
                return;
            }

            // The gaze sees what the XR camera draws: WorldGazeAt finds none without its Camera.
            _xrCamera = frame.Find(source.Camera);
            _gaze = pose;
            DrawGazeView(frame.Context);
            Draw.Custom(DrawFootprint);
            DrawRayAndCone(pose);
        }

        protected internal override void OnStop()
        {
            _gaze = null;
            _hit = null;
            _hitReadPending = false;
            if (_material == null)
                return;

            Object.Destroy(_material);
            _hits.Dispose();
            _material = null;
            _hits = null;
        }

        // What the gaze sees, as the heatmap draws it, and what it hits at its center, read once the last read is done.
        private void DrawGazeView(PlayerContext replay)
        {
            if (_material == null)
            {
                _material = new Material(Resources.Load<Shader>("Shaders/EyeGaze"))
                    { hideFlags = HideFlags.HideAndDontSave };
                _hits = new VisibilityBuffer(GazeSource.Resolution);
                _material.SetTexture(GazeDepthProperty, _hits.Image);
            }

            // From the XR camera's near plane on, as the eye gaze heatmap.
            var projection = GazeSource.Lens(Parameters.FovealAngle, _xrCamera.nearClipPlane);
            _hits.Draw(replay, _xrCamera.cullingMask, _gaze.Value, projection, _hitReadPending ? null : OnHit,
                VisibilityBuffer.HiddenOf(replay, Parameters.Ignored.Select(ignored => ignored.Guid)));
            _hitReadPending = true;
            _material.SetMatrix(GazeViewProperty, _hits.View);
            _material.SetMatrix(GazeProjectionProperty, projection);
            _material.SetFloat(NSigmasProperty, Parameters.Spread);
            _material.SetTexture(ColormapProperty, ColormapField.Texture(Parameters.ColorMap));
            _replay = replay;
        }

        private void OnHit(PickHit? hit)
        {
            _hitReadPending = false;
            if (_hits != null)
                _hit = hit;
        }

        // For a viewport: the footprint its camera sees and, when it looks through the XR camera, the circle of the
        // foveal angle around where the gaze lands.
        private void DrawFootprint(DrawTarget target)
        {
            var camera = target.Camera;
            var gaze = _gaze.Value;

            // Everything the camera sees hides the gaze behind it, and gets its footprint if the gaze sees it.
            VisibilityBuffer.Collect(_replay, camera.worldToCameraMatrix, camera.projectionMatrix, camera.cullingMask,
                null, _drawn, camera);
            _drawnIds.Clear();
            foreach (var component in _drawn)
                _drawnIds.Add(_hits.IdOf(component));

            ObjectIdRenderer.Draw(target.Image, camera.worldToCameraMatrix, camera.projectionMatrix, _drawn,
                index => new Vector4(_drawnIds[index], 0, 0, 0), _material, FootprintPass);

            var xrCamera = _xrCamera.transform;
            var looksThrough = Vector3.Distance(camera.transform.position, xrCamera.position) < 0.001f &&
                               Quaternion.Angle(camera.transform.rotation, xrCamera.rotation) < 0.1f;
            if (looksThrough)
                target.Annotations.AddRing(gaze.position + gaze.forward * (_hit?.Distance ?? GazeSource.Far),
                    Parameters.FovealAngle);
        }

        /// <summary>
        /// What the status tells of a gaze shown, e.g. "Looking at: Table": the object at its center, or that it lands
        /// on no surface.
        /// </summary>
        /// <param name="nameOf">The name of an object, by its record identifier.</param>
        public static string StatusOf(PickHit? hit, Func<Guid, string> nameOf) => hit is { } h
            ? $"Looking at: {nameOf(h.Object.Guid)}"
            : $"The gaze hits no surface within {GazeSource.Far:0} m.";

        // The ray to the surface hit, as last read, faded to the far plane without one, then the cone to that surface,
        // or as far as it goes: its edges and its base, hidden behind the render's geometry as surfaces would be.
        private void DrawRayAndCone(Pose gaze)
        {
            var length = _hit?.Distance ?? GazeSource.Far;
            var color = _hit != null ? RayColor : new Color(RayColor.r, RayColor.g, RayColor.b, 0.5f);
            Draw.ScreenLine(new[] { gaze.position, gaze.position + gaze.forward * length }, color, RayWidth, Outline,
                Occlusion.Hidden);
            if (!Parameters.ShowCone)
                return;

            var coneLength = Mathf.Min(length, ConeMaxLength);
            var edge = new Color(RayColor.r, RayColor.g, RayColor.b, ConeOpacity);
            foreach (var rim in ConeRim(gaze, Parameters.FovealAngle, coneLength))
                Draw.ScreenLine(new[] { gaze.position, rim }, edge, 1, default, Occlusion.Hidden);
            Draw.Disc(gaze.position + gaze.forward * coneLength, -gaze.forward,
                coneLength * Mathf.Tan(Parameters.FovealAngle * Mathf.Deg2Rad),
                new Color(RayColor.r, RayColor.g, RayColor.b, ConeFillOpacity), edge, Occlusion.Hidden);
        }

        /// <summary>
        /// Four points of the rim of the foveal cone, its apex at the eye of <paramref name="gaze"/> along it, opening
        /// at <paramref name="halfAngleDeg"/>, <paramref name="length"/> long: above, right of, below and left of its
        /// axis, the ends of the edges drawn.
        /// </summary>
        public static Vector3[] ConeRim(Pose gaze, float halfAngleDeg, float length)
        {
            var radius = length * Mathf.Tan(halfAngleDeg * Mathf.Deg2Rad);
            var center = gaze.position + gaze.forward * length;
            return new[] { gaze.up, gaze.right, -gaze.up, -gaze.right }.Select(side => center + side * radius)
                .ToArray();
        }

        // As the per-object heatmap's table names it.
        private static string NameOf(Guid gameObject) =>
            ReplayObjects.Catalog.TryGet(gameObject, out var info) ? info.Name : gameObject.ToString("N");
    }
}
