using System;
using System.Collections.Generic;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Gaze;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// The eye gaze at the current time, drawn in every viewport as its <see cref="Annotations"/>, over the view: its
    /// footprint on the surfaces, weighted as the eye gaze heatmap weights the sample with the foveal angle and spread
    /// they share (see <see cref="EyeGazeSourceSettings"/>), a ray to the surface it lands on and, looking through the
    /// XR camera, a circle of the foveal angle; and the foveal cone, from the eye to that surface. Its status names the
    /// object it looks at (see <see cref="SceneHits"/>).
    /// </summary>
    public class EyeGazeVisualizer : Visualizer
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

        // The gaze of the source the user chose, null while there is no record.
        [NonSerialized] public GazeOverTime gazeOverTime;
        [NonSerialized] public float halfAngleDeg = 2.5f;
        [NonSerialized] public float nSigmas = 4f;

        // Of the footprint, from its edge to its center.
        [NonSerialized] public Colormap colormap = Colormap.Turbo;

        [NonSerialized] public bool showCone = true;

        // Objects the gaze passes through, with their children, e.g. a vignette in front of the XR camera.
        [NonSerialized] public IReadOnlyList<Guid> ignored = Array.Empty<Guid>();

        /// <summary>The world pose of the gaze at the current time, looking along +Z; null when none is shown.
        /// </summary>
        public Pose? Gaze { get; private set; }

        public Camera XrCamera { get; private set; }

        /// <summary>Distance to the surface at the center of the gaze, null when there is none within
        /// <see cref="GazeOverTime.Far"/>; read back from the GPU a few frames late.</summary>
        public float? HitDistance => _hit?.Distance;

        /// <summary>Why no gaze is shown, else what it looks at (see <see cref="StatusOf"/>); null while there is no
        /// record.</summary>
        public string Status => Gaze == null ? _hiddenReason : StatusOf(_hit, NameOf);

        private string _hiddenReason;

        // What the gaze hit at the last read.
        private SceneHit? _hit;

        private Material _material;
        private SceneHits _hits;
        private bool _hitReadPending;
        private Mesh _ray;
        private Mesh _cone;
        private MaterialPropertyBlock _coneProperties;
        private Matrix4x4 _projection;
        private int _renderedFrame = -1;

        // The replayed renderers, those a preview draws getting the id they have in the gaze depth.
        private readonly List<Renderer> _renderers = new();
        private readonly List<Renderer> _drawn = new();
        private readonly List<int> _drawnIds = new();

        private void Awake()
        {
            Annotations.EveryViewport += Annotate;
        }

        private void OnDestroy()
        {
            Annotations.EveryViewport -= Annotate;
            Destroy(_material);
            Destroy(_ray);
            Destroy(_cone);
            _hits?.Dispose();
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
            var xrCameraObject = replayCameraId.HasValue ? ctx.FindGameObjectByInstanceId(replayCameraId.Value) : null;
            // The gaze sees what the XR camera draws: none without its Camera.
            var xrCamera = xrCameraObject != null ? xrCameraObject.GetComponent<Camera>() : null;
            var gaze = gazeOverTime.At(player.GetCurrentPlayTimeInNanoseconds(),
                xrCamera != null ? xrCamera.transform : null);
            if (gaze.Pose == null)
                return gaze.Reason;

            XrCamera = xrCamera;
            Gaze = gaze.Pose;
            return null;
        }

        // Over the view of a viewport: the footprint and the ray its camera sees and, when it looks through the XR
        // camera, the circle of the foveal angle around where the gaze lands.
        private void Annotate(Annotations annotations, Camera camera)
        {
            if (Gaze is not { } gaze)
                return;

            annotations.DrawImage(target => DrawOverlay(target, camera));
            var xrCamera = XrCamera.transform;
            var looksThrough = Vector3.Distance(camera.transform.position, xrCamera.position) < 0.001f &&
                               Quaternion.Angle(camera.transform.rotation, xrCamera.rotation) < 0.1f;
            if (looksThrough)
                annotations.AddRing(gaze.position + gaze.forward * (HitDistance ?? GazeOverTime.Far), halfAngleDeg);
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
                camera.projectionMatrix, r => ObjectIdRenderer.IsDrawn(r, camera.cullingMask), _drawn);
            _drawnIds.Clear();
            foreach (var r in _drawn)
                _drawnIds.Add(_hits.IdOf(r));

            ObjectIdRenderer.Draw(target, camera.worldToCameraMatrix, camera.projectionMatrix, _drawn,
                index => new Vector4(_drawnIds[index], 0, 0, 0), _material, 1);

            var gaze = Gaze.Value;
            var color = QualitySettings.activeColorSpace == ColorSpace.Linear ? RayColor.linear : RayColor;

            // The shader ends the ray on the surface in the gaze depth, without reading it back.
            var cmd = new CommandBuffer { name = "PLUME eye gaze ray" };
            cmd.SetRenderTarget(target);
            cmd.SetGlobalVector(ObjectIdProperty, color);
            cmd.DrawMesh(_ray, Matrix4x4.TRS(gaze.position, gaze.rotation, Vector3.one), _material, 0, 2);
            if (showCone)
            {
                cmd.SetGlobalVector(ObjectIdProperty, new Color(color.r, color.g, color.b, ConeOpacity));
                cmd.DrawMesh(_cone, ConeMatrix(gaze, halfAngleDeg), _material, 0, 3, _coneProperties);
            }

            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
        }

        // Once a frame, for every preview: the depth the gaze sees, as the heatmap renders it, and what it hits at its
        // center, read once the last read is done.
        private void RenderGazeDepth()
        {
            if (_renderedFrame == Time.frameCount)
                return;

            _renderedFrame = Time.frameCount;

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
            _projection = GazeOverTime.Lens(halfAngleDeg, XrCamera.nearClipPlane);
            var replay = player.GetMainPlayerContext();
            _hits.Draw(replay, XrCamera.cullingMask, Gaze.Value, _projection, _hitReadPending ? null : OnHit,
                HiddenOf(replay, ignored));
            _hitReadPending = true;
            _material.SetMatrix(GazeViewProperty, _hits.View);
            _material.SetMatrix(GazeProjectionProperty, _projection);
            _material.SetFloat(NSigmasProperty, nSigmas);
            _material.SetTexture(ColormapProperty, ColormapField.Texture(colormap));

            _renderers.Clear();
            _renderers.AddRange(ReplayObjects.Renderers);
        }

        private void OnHit(SceneHit? hit)
        {
            _hitReadPending = false;
            if (this != null)
                _hit = hit;
        }

        /// <summary>
        /// Whether a renderer or graphic of the replay is one of the objects, or of their children, that the gaze
        /// passes through, as a frame hides them from an analysis (see
        /// <see cref="HeldFrame.Hide{T}(RecordedObject{T})"/>).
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
