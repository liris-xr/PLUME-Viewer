using System;
using System.Collections.Generic;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Analysis
{
    /// <summary>The surface a point of view sees at its centre (see <see cref="SceneHits"/>).</summary>
    public readonly struct SceneHit
    {
        internal SceneHit(RecordedObject<GameObject> gameObject, Renderer renderer, Vector3 point, Vector3 normal,
            float distance)
        {
            Object = gameObject;
            Renderer = renderer;
            Point = point;
            Normal = normal;
            Distance = distance;
        }

        /// <summary>The GameObject hit, that of its LOD group for a level of detail, as the pickers take it; empty for
        /// one the record does not identify.</summary>
        public RecordedObject<GameObject> Object { get; }

        /// <summary>The renderer hit; null for a UI graphic, which is no renderer.</summary>
        public Renderer Renderer { get; }

        /// <summary>Where it is hit, in the world.</summary>
        public Vector3 Point { get; }

        /// <summary>The normal of the face hit, in the world, towards the point of view.</summary>
        public Vector3 Normal { get; }

        /// <summary>From the point of view to the surface hit, along its forward, in metres.</summary>
        public float Distance { get; }
    }

    /// <summary>
    /// What a point of view hits in a replayed scene, as drawn, without colliders: the surfaces it sees, each renderer
    /// or UI graphic drawn with its id, its distance and its normal (see <see cref="Depth"/>), and the surface at its
    /// centre, read back from the GPU (see <see cref="Draw"/>). The renderers are those a camera draws (see
    /// <see cref="ObjectIdRenderer.IsDrawn(Renderer,int,Predicate{GameObject})"/>), at the level of their LOD group it
    /// shows; the UI graphics, as rectangles, those of the world space canvases (see
    /// <see cref="ObjectIdRenderer.IsDrawn(Graphic,int,Predicate{GameObject})"/>), which in an analysis' replay are
    /// also those recorded on a camera, where they were (see
    /// <see cref="PLUME.Viewer.Player.Module.Unity.UI.CanvasPlayerModule"/>); their faces seen from the front only.
    /// Overlay canvases, drawn over the screen, are not in the scene. The gaze visualizer and the eye gaze heatmap per
    /// object draw what the gaze sees (see <see cref="Gaze.GazeOverTime.AddTimeToObjectHit"/>); an analysis' frame
    /// casts rays (see <see cref="Raycast"/>).
    /// </summary>
    public sealed class SceneHits : IDisposable
    {
        /// <summary>No surface further from a ray's origin is hit (see <see cref="Raycast"/>), in metres.</summary>
        public const float MaxRayDistance = 1000;

        private static readonly int GazeViewProperty = Shader.PropertyToID("_PlumeGazeView");

        // A ray's lens: a square 1 cm wide around it, from its origin on, the ray at its centre. Wide enough for the
        // derivatives of the normal, narrow enough to cull most renderers, and LOD groups then show their finest level.
        private static readonly Matrix4x4 RayLens =
            Matrix4x4.Ortho(-0.005f, 0.005f, -0.005f, 0.005f, 0, MaxRayDistance);

        private readonly Material _material;

        // The replay's renderers, LOD groups and UI graphics, listed again only when its components change.
        private readonly List<Renderer> _renderers = new();
        private readonly List<LODGroup> _lodGroups = new();
        private readonly List<Graphic> _graphics = new();
        private PlayerContext _listed;
        private int _listedVersion;

        // The renderers seen last, then the renderers and graphics drawn, each with its index + 1 as its id.
        private readonly List<Renderer> _seen = new();
        private readonly List<Component> _drawn = new();
        private readonly Dictionary<Component, int> _ids = new();

        /// <param name="resolution">The width and height of <see cref="Depth"/>.</param>
        public SceneHits(int resolution)
        {
            _material = new Material(Resources.Load<Shader>("Shaders/EyeGaze"))
                { hideFlags = HideFlags.HideAndDontSave };
            Depth = new RenderTexture(resolution, resolution, 24, RenderTextureFormat.ARGBFloat)
                { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
        }

        /// <summary>What the point of view last drawn sees: in each texel, x the distance from it along its forward,
        /// y the id of the renderer or UI graphic seen (see <see cref="IdOf"/>), 0 for none, z and w the x and y of the
        /// normal of the face seen in its view (see <see cref="View"/>), whose z, towards it, follows.</summary>
        public RenderTexture Depth { get; }

        /// <summary>World to the view of the point of view last drawn, looking along -Z.</summary>
        public Matrix4x4 View { get; private set; }

        /// <summary>The id of a renderer in <see cref="Depth"/>, 0 for one the point of view did not see.</summary>
        public int IdOf(Renderer r) => _ids.TryGetValue(r, out var id) ? id : 0;

        /// <summary>
        /// Draws in <see cref="Depth"/> what a point of view sees of the renderers and UI graphics of
        /// <paramref name="replay"/>, and reads back what it hits at its centre.
        /// </summary>
        /// <param name="cullingMask">The layers drawn, e.g. a camera's culling mask.</param>
        /// <param name="pointOfView">Looking along +Z.</param>
        /// <param name="lens">Its frustum, e.g. the gaze's (see <see cref="Gaze.GazeOverTime.Lens"/>).</param>
        /// <param name="hit">Called with what it hits, or null, a few frames later, or at once by
        /// <see cref="AsyncGPUReadback.WaitAllRequests"/>: a synchronous read stalls the frame on the GPU. Null not to
        /// read it.</param>
        /// <param name="hidden">Whether a renderer or graphic is hidden from the point of view, e.g. in the frame
        /// replayed (see <see cref="HeldFrame.Hide{T}(RecordedObject{T})"/>); none when null.</param>
        public void Draw(PlayerContext replay, int cullingMask, Pose pointOfView, Matrix4x4 lens,
            Action<SceneHit?> hit = null, Predicate<Component> hidden = null)
        {
            ListRenderers(replay);
            View = Matrix4x4.Scale(new Vector3(1, 1, -1)) *
                   Matrix4x4.TRS(pointOfView.position, pointOfView.rotation, Vector3.one).inverse;
            _material.SetMatrix(GazeViewProperty, View);

            ObjectIdRenderer.Cull(_renderers, _lodGroups, View, lens,
                r => hidden?.Invoke(r) != true && ObjectIdRenderer.IsDrawn(r, cullingMask), _seen);
            _drawn.Clear();
            _drawn.AddRange(_seen);
            // shortcut: graphics are not culled by the lens, being few; cull them if scenes of many slow the rays.
            foreach (var graphic in _graphics)
            {
                if (hidden?.Invoke(graphic) != true && ObjectIdRenderer.IsDrawn(graphic, cullingMask))
                    _drawn.Add(graphic);
            }

            _ids.Clear();
            for (var i = 0; i < _drawn.Count; i++)
                _ids[_drawn[i]] = i + 1;

            ObjectIdRenderer.Draw(Depth, View, lens, _drawn, index => new Vector4(index + 1, 0, 0, 0), _material, 0);

            if (hit == null)
                return;

            var hitAtCentre = HitAtCentre(replay, pointOfView);
            ReadCentre(request => hit(hitAtCentre(request)));
        }

        /// <summary>
        /// The first surface along <paramref name="ray"/> in <paramref name="replay"/> as it is now, within
        /// <see cref="MaxRayDistance"/> of its origin, or null: the renderers and UI graphics drawn on the layers of
        /// <paramref name="layerMask"/>, each LOD group at its finest level, read back at once, which stalls on the
        /// GPU.
        /// </summary>
        /// <param name="hidden">Whether a renderer or graphic is hidden from the ray; none when null.</param>
        public SceneHit? Raycast(PlayerContext replay, Ray ray, int layerMask, Predicate<Component> hidden = null)
        {
            // A ray of no direction, which Ray keeps for a zero one.
            if (ray.direction == Vector3.zero)
                return null;

            var pointOfView = new Pose(ray.origin, Quaternion.LookRotation(ray.direction));
            Draw(replay, layerMask, pointOfView, RayLens, hidden: hidden);
            var hitAtCentre = HitAtCentre(replay, pointOfView);
            var request = ReadCentre();
            request.WaitForCompletion();
            return hitAtCentre(request);
        }

        // What the texel read at the centre shows, of what is drawn now: the replay may move on, or destroy them,
        // before the read.
        private Func<AsyncGPUReadbackRequest, SceneHit?> HitAtCentre(PlayerContext replay, Pose pointOfView)
        {
            var drawn = _drawn.ToArray();
            var objects = new RecordedObject<GameObject>[drawn.Length];
            for (var i = 0; i < drawn.Length; i++)
            {
                var go = drawn[i] is Renderer && drawn[i].GetComponentInParent<LODGroup>() is { } lodGroup
                    ? lodGroup.gameObject
                    : drawn[i].gameObject;
                objects[i] = new RecordedObject<GameObject>(replay.GetRecordIdentifier(go.GetInstanceID()));
            }

            return request =>
            {
                var centre = request.hasError ? Vector4.zero : request.GetData<Vector4>()[0];
                var index = (int)centre.y - 1;
                if (index < 0 || index >= drawn.Length)
                    return null;

                var normal = new Vector3(centre.z, centre.w,
                    Mathf.Sqrt(Mathf.Max(0, 1 - centre.z * centre.z - centre.w * centre.w)));
                return new SceneHit(objects[index], drawn[index] as Renderer,
                    pointOfView.position + pointOfView.forward * centre.x,
                    pointOfView.rotation * new Vector3(normal.x, normal.y, -normal.z), centre.x);
            };
        }

        // The texel at the centre of Depth, as the heatmap reads it.
        private AsyncGPUReadbackRequest ReadCentre(Action<AsyncGPUReadbackRequest> read = null) =>
            AsyncGPUReadback.Request(Depth, 0, Depth.width / 2, 1, Depth.height / 2, 1, 0, 1,
                TextureFormat.RGBAFloat, read);

        private void ListRenderers(PlayerContext replay)
        {
            if (replay == _listed && replay.ComponentsVersion == _listedVersion)
                return;

            _listed = replay;
            _listedVersion = replay.ComponentsVersion;
            _renderers.Clear();
            _lodGroups.Clear();
            _graphics.Clear();
            foreach (var component in replay.GetAllComponents())
            {
                if (component is Renderer r)
                {
                    // Drawn as in the frame replayed: a generation replays many frames per rendered frame.
                    if (!replay.IsMain)
                        RendererGeometry.Prepare(r);
                    _renderers.Add(r);
                }
                else if (component is LODGroup lodGroup)
                    _lodGroups.Add(lodGroup);
                else if (component is Graphic graphic)
                    _graphics.Add(graphic);
            }
        }

        public void Dispose()
        {
            Depth.Release();
            Object.Destroy(Depth);
            Object.Destroy(_material);
        }
    }
}
