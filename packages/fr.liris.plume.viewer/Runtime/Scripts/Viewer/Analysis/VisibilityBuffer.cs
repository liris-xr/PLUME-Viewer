using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace PLUME.Viewer
{
    /// <summary>The surface a ray hits first, in the scene as drawn (see <see cref="Frame.Pick"/>).</summary>
    public readonly struct PickHit
    {
        internal PickHit(RecordedObject<GameObject> gameObject, Renderer renderer, Vector3 point, Vector3 normal,
            float distance, SurfacePoint? surfacePoint = null)
        {
            Object = gameObject;
            Renderer = renderer;
            Point = point;
            Normal = normal;
            Distance = distance;
            SurfacePoint = surfacePoint;
        }

        /// <summary>The GameObject hit, that of its LOD group for a level of detail, as the pickers take it; empty for
        /// one the record does not identify.</summary>
        public RecordedObject<GameObject> Object { get; }

        /// <summary>The renderer hit; null for a terrain or a UI graphic, which are no renderers.</summary>
        public Renderer Renderer { get; }

        /// <summary>Where it is hit, in the world.</summary>
        public Vector3 Point { get; }

        /// <summary>The normal of the face hit, in the world, towards the point of view.</summary>
        public Vector3 Normal { get; }

        /// <summary>From the point of view to the surface hit, along its forward, in metres.</summary>
        public float Distance { get; }

        /// <summary>The point of the renderer's surface hit, its triangle and barycentric coordinates there as
        /// <c>RaycastHit.triangleIndex</c> and <c>barycentricCoordinate</c> give them, to follow as the surface moves or
        /// deforms (see <see cref="Frame.Locate"/>); null for no mesh renderer nor skinned mesh renderer, one the
        /// record does not identify, or a hit not from <see cref="Frame.Pick"/>.</summary>
        public SurfacePoint? SurfacePoint { get; }
    }

    /// <summary>
    /// What a point of view sees of a replay, as Unity draws it, without colliders and whatever the render pipeline:
    /// the one place deciding what is drawn (see <see cref="Collect"/>) for every view of the scene that is not Unity's
    /// own render, i.e. the heatmap projections, the picks of an analysis' frame, the gaze, the viewports' object
    /// picking and redraws. Drawn are the renderers a camera draws (see
    /// <see cref="ObjectIdRenderer.IsDrawn(Renderer,int,Predicate{GameObject})"/>), at the level of their LOD group it
    /// shows; the terrains, as their heightmap; the UI graphics of world space canvases, as rectangles, which in an
    /// analysis' replay are also those recorded on a camera, where they were (see
    /// <see cref="PLUME.Viewer.Player.Module.Unity.UI.CanvasPlayerModule"/>), and for a viewport's camera those of its
    /// own screen space canvases; never what is hidden. Overlay canvases, drawn over the screen, are not in the scene.
    /// Its <see cref="Image"/> holds, for each texel, the depth, the id and the normal of what is seen, front faces
    /// only; the picks' one also the triangle and the barycentric coordinates seen, drawn in the same pass.
    /// </summary>
    internal sealed class VisibilityBuffer : IDisposable
    {
        /// <summary>No surface further from a ray's origin is picked (see <see cref="Pick"/>), in metres.</summary>
        public const float MaxPickDistance = 1000;

        private static readonly int ViewProperty = Shader.PropertyToID("_PlumeView");

        // A ray's lens: a square 1 cm wide around it, from its origin on, the ray at its centre. Wide enough for the
        // derivatives of the normal, narrow enough to cull most renderers, and LOD groups then show their finest level.
        private static readonly Matrix4x4 RayLens =
            Matrix4x4.Ortho(-0.005f, 0.005f, -0.005f, 0.005f, 0, MaxPickDistance);

        // Every pick draws its ray into the single texel of this one, on the main thread, waiting for it.
        private static VisibilityBuffer _picks;

        // A pick with a tolerance draws its cone into this one (see PickAsync), this many texels across, odd for the
        // ray to be at the centre of one: 0.3° each for a tolerance of 1°.
        private const int ConeResolution = 7;
        private static VisibilityBuffer _cones;

        // A cone's near plane, in metres from the ray's origin: a perspective's cannot be at it.
        private const float ConeNear = 0.01f;

        // Each replay's renderers, LOD groups, terrains and UI graphics, listed again only when its components change.
        private static readonly ConditionalWeakTable<PlayerContext, Components> Listed = new();

        // Reused by Collect, on the main thread.
        private static readonly List<Renderer> Seen = new();
        private static readonly Plane[] Frustum = new Plane[6];

        private readonly Material _material;

        // The components drawn last, each with its index + 1 as its id.
        private readonly List<Component> _drawn = new();
        private readonly Dictionary<Component, int> _ids = new();

        // In each texel, the index of the triangle seen in its mesh, then the barycentric coordinates in it; null when
        // not drawn.
        private readonly RenderTexture _surfaces;

        /// <param name="resolution">The width and height of <see cref="Image"/>.</param>
        /// <param name="surfaces">Whether to draw the triangles seen too, for the surface points of the picks.</param>
        public VisibilityBuffer(int resolution, bool surfaces = false)
        {
            _material = new Material(Resources.Load<Shader>("Shaders/Visibility"))
                { hideFlags = HideFlags.HideAndDontSave };
            Image = new RenderTexture(resolution, resolution, 24, RenderTextureFormat.ARGBFloat)
                { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            if (surfaces)
                _surfaces = new RenderTexture(resolution, resolution, 0, RenderTextureFormat.ARGBFloat)
                    { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
        }

        /// <summary>What the point of view last drawn sees: in each texel, x the distance from it along its forward,
        /// linear whatever its lens, y the id of the component seen (see <see cref="IdOf"/>), 0 for none, z and w the x
        /// and y of the normal of the face seen in its view (see <see cref="View"/>), whose z, towards it, follows.
        /// </summary>
        public RenderTexture Image { get; }

        /// <summary>World to the view of the point of view last drawn, looking along -Z.</summary>
        public Matrix4x4 View { get; private set; }

        /// <summary>The id of a component in <see cref="Image"/>, 0 for one the point of view did not see.</summary>
        public int IdOf(Component component) => _ids.TryGetValue(component, out var id) ? id : 0;

        /// <summary>
        /// Draws in <see cref="Image"/> what a point of view sees of <paramref name="replay"/> (see
        /// <see cref="Collect"/>), and reads back what it sees at its centre.
        /// </summary>
        /// <param name="layerMask">The layers drawn, e.g. a camera's culling mask.</param>
        /// <param name="pointOfView">Looking along +Z.</param>
        /// <param name="lens">Its frustum, in OpenGL convention, e.g. the gaze's (see
        /// <see cref="GazeSource.Lens"/>) or a projection's.</param>
        /// <param name="centre">Called with what it sees at its centre, or null, a few frames later, or at once by
        /// <see cref="AsyncGPUReadback.WaitAllRequests"/>: a synchronous read stalls the frame on the GPU. Null not to
        /// read it.</param>
        /// <param name="hidden">Whether a component is hidden from the point of view, e.g. in the frame replayed (see
        /// <see cref="Frame.Hide{T}(RecordedObject{T})"/>); none when null.</param>
        public void Draw(PlayerContext replay, int layerMask, Pose pointOfView, Matrix4x4 lens,
            Action<PickHit?> centre = null, Predicate<Component> hidden = null)
        {
            View = Matrix4x4.Scale(new Vector3(1, 1, -1)) *
                   Matrix4x4.TRS(pointOfView.position, pointOfView.rotation, Vector3.one).inverse;
            _material.SetMatrix(ViewProperty, View);

            Collect(replay, View, lens, layerMask, hidden, _drawn);
            _ids.Clear();
            for (var i = 0; i < _drawn.Count; i++)
                _ids[_drawn[i]] = i + 1;

            ObjectIdRenderer.Draw(Image, View, lens, _drawn, index => new Vector4(index + 1, 0, 0, 0), _material,
                _surfaces != null ? 1 : 0, secondTarget: _surfaces);

            if (centre == null)
                return;

            var hitAtCentre = HitAtCentre(replay, pointOfView);
            ReadCentre(Image, request => centre(hitAtCentre(Texel(request), Vector4.zero)));
        }

        /// <summary>
        /// The first surface along <paramref name="ray"/> in <paramref name="replay"/> as it is now, within
        /// <see cref="MaxPickDistance"/> of its origin, or null: what <see cref="Collect"/> draws on the layers of
        /// <paramref name="layerMask"/>, each LOD group at its finest level, read back at once, which stalls on the
        /// GPU.
        /// </summary>
        /// <param name="hidden">Whether a component is hidden from the ray; none when null.</param>
        internal static PickHit? Pick(PlayerContext replay, Ray ray, int layerMask, Predicate<Component> hidden = null)
        {
            // A ray of no direction, which Ray keeps for a zero one.
            if (ray.direction == Vector3.zero)
                return null;

            var hitAtCentre = DrawPick(replay, ray, layerMask, hidden);
            var request = ReadCentre(_picks.Image);
            var surface = ReadCentre(_picks._surfaces);
            request.WaitForCompletion();
            surface.WaitForCompletion();
            return hitAtCentre(Texel(request), Texel(surface));
        }

        /// <summary>
        /// What <see cref="Pick"/> finds, drawn now but read back without waiting for the GPU: completes a few frames
        /// later, or at once by <see cref="AsyncGPUReadback.WaitAllRequests"/>, the replay then moved on. Picks in a row
        /// so cost the GPU one round trip in all, not one each. With a tolerance, the surface of an object in front of
        /// what the ray hits within that angle of it is hit instead (see <see cref="ConeTexel"/>).
        /// </summary>
        /// <param name="tolerance">In degrees, none when 0.</param>
        internal static Task<PickHit?> PickAsync(PlayerContext replay, Ray ray, int layerMask,
            Predicate<Component> hidden = null, float tolerance = 0)
        {
            if (ray.direction == Vector3.zero)
                return Task.FromResult<PickHit?>(null);
            if (tolerance > 0)
                return PickConeAsync(replay, ray, layerMask, hidden, tolerance);

            var hitAtCentre = DrawPick(replay, ray, layerMask, hidden);
            var picked = new TaskCompletionSource<PickHit?>();
            Vector4? centre = null, surface = null;
            void Complete()
            {
                if (centre is { } c && surface is { } s)
                    picked.SetResult(hitAtCentre(c, s));
            }

            // Each read as its texel is when requested: the next pick may draw over it before it is done.
            ReadCentre(_picks.Image, request =>
            {
                centre = Texel(request);
                Complete();
            });
            ReadCentre(_picks._surfaces, request =>
            {
                surface = Texel(request);
                Complete();
            });
            return picked.Task;
        }

        // As PickAsync, the ray's cone drawn and read back whole.
        private static Task<PickHit?> PickConeAsync(PlayerContext replay, Ray ray, int layerMask,
            Predicate<Component> hidden, float tolerance)
        {
            if (_cones == null || _cones.Image == null || _cones._surfaces == null)
                _cones = new VisibilityBuffer(ConeResolution, true);
            var pointOfView = new Pose(ray.origin, Quaternion.LookRotation(ray.direction));
            _cones.Draw(replay, layerMask, pointOfView,
                Matrix4x4.Perspective(2 * tolerance, 1, ConeNear, MaxPickDistance), hidden: hidden);
            var hitAt = _cones.HitAtCentre(replay, pointOfView);
            var picked = new TaskCompletionSource<PickHit?>();
            Vector4[] texels = null, surfaces = null;
            void Complete()
            {
                if (texels == null || surfaces == null)
                    return;
                var (x, y) = ConeTexel(texels, ConeResolution);
                var centre = ConeResolution / 2;
                // An object in front, as wide as the tolerance more: hit along the ray, at its distance there, off its
                // surface, for the gaze over it not to jump by the tolerance from one sample to the next.
                picked.SetResult(hitAt(texels[y * ConeResolution + x],
                    x == centre && y == centre ? surfaces[y * ConeResolution + x] : Vector4.zero));
            }

            ReadWhole(_cones.Image, request =>
            {
                texels = Texels(request);
                Complete();
            });
            ReadWhole(_cones._surfaces, request =>
            {
                surfaces = Texels(request);
                Complete();
            });
            return picked.Task;
        }

        /// <summary>
        /// The texel of a cone around a ray that it hits, as an area of interest widened by a margin counts it (Orquin
        /// et al. 2016): its centre's, the ray's, unless a surface within the cone is in front of it by a tenth of its
        /// distance at least, the edge of an object over what is behind it, not the seam of two touching ones, or over
        /// the sky; then, of the nearest such surface, its texel nearest the centre: the ray hits it there, at its
        /// distance, as if it were wider by the tolerance.
        /// </summary>
        /// <param name="texels">A cone's <see cref="Image"/>, row by row, the cone the disc inscribed in it.</param>
        /// <param name="resolution">Its width and height, odd.</param>
        internal static (int X, int Y) ConeTexel(IReadOnlyList<Vector4> texels, int resolution)
        {
            var centre = resolution / 2;
            int Offset(int i) => (i % resolution - centre) * (i % resolution - centre) +
                                 (i / resolution - centre) * (i / resolution - centre);
            var inCone = resolution * resolution / 4f;
            var atCentre = texels[centre * resolution + centre];
            var front = atCentre.y > 0 ? atCentre.x * 0.9f : float.PositiveInfinity;
            var nearest = -1;
            for (var i = 0; i < texels.Count; i++)
            {
                if (texels[i].y > 0 && texels[i].x < front && Offset(i) <= inCone)
                    (nearest, front) = (i, texels[i].x);
            }

            if (nearest < 0)
                return (centre, centre);
            var closest = nearest;
            for (var i = 0; i < texels.Count; i++)
            {
                if (texels[i].y == texels[nearest].y && Offset(i) < Offset(closest))
                    closest = i;
            }

            return (closest % resolution, closest / resolution);
        }

        // Draws a ray into the picks' buffer, returning what it sees at its centre from the texels read there.
        private static Func<Vector4, Vector4, PickHit?> DrawPick(PlayerContext replay, Ray ray, int layerMask,
            Predicate<Component> hidden)
        {
            if (_picks == null || _picks.Image == null || _picks._surfaces == null)
                _picks = new VisibilityBuffer(1, true);
            var pointOfView = new Pose(ray.origin, Quaternion.LookRotation(ray.direction));
            _picks.Draw(replay, layerMask, pointOfView, RayLens, hidden: hidden);
            return _picks.HitAtCentre(replay, pointOfView);
        }

        /// <summary>
        /// Fills <paramref name="drawn"/> with the components of <paramref name="replay"/> a point of view draws: the
        /// renderers in its frustum at the level of their LOD group it shows, the terrains and the UI graphics, on the
        /// layers of <paramref name="layerMask"/>, as the replay shows them, also while a generation replays in place
        /// of the main replay, whose roots are then deactivated: drawing them by explicit matrices needs them neither
        /// enabled nor active.
        /// </summary>
        /// <param name="view">World to view matrix, looking along -Z.</param>
        /// <param name="lens">Projection matrix, in OpenGL convention.</param>
        /// <param name="hidden">Whether a component is hidden from the point of view; none when null.</param>
        /// <param name="camera">The camera of the point of view, if any: a screen space canvas of its own is drawn
        /// too.</param>
        public static void Collect(PlayerContext replay, Matrix4x4 view, Matrix4x4 lens, int layerMask,
            Predicate<Component> hidden, List<Component> drawn, Camera camera = null)
        {
            var components = ComponentsOf(replay);
            var isActive = components.IsActive;
            // shortcut: culls every renderer of the replay at each draw, about 0.4 µs each; index them in space if
            // generations over scenes of many thousand renderers get slow.
            ObjectIdRenderer.Cull(components.Renderers, components.LodGroups, view, lens, layerMask, hidden, Seen,
                isActive);
            drawn.Clear();
            // By index: AddRange copies an IEnumerable through a new array.
            for (var i = 0; i < Seen.Count; i++)
                drawn.Add(Seen[i]);

            foreach (var terrain in components.Terrains)
            {
                if (hidden?.Invoke(terrain) != true && ObjectIdRenderer.IsDrawn(terrain, layerMask, isActive))
                    drawn.Add(terrain);
            }

            // The lens first, as for the renderers: each graphic drawn costs a mesh, a narrow lens sees few.
            if (components.Graphics.Count > 0)
                GeometryUtility.CalculateFrustumPlanes(lens * view, Frustum);
            foreach (var graphic in components.Graphics)
            {
                if (hidden?.Invoke(graphic) == true || !GeometryUtility.TestPlanesAABB(Frustum,
                        ObjectIdRenderer.BoundsOf(graphic, components.Graphics.Count)))
                    continue;
                if (camera != null
                        ? ObjectIdRenderer.IsDrawn(graphic, camera, isActive)
                        : ObjectIdRenderer.IsDrawn(graphic, layerMask, isActive))
                    drawn.Add(graphic);
            }
        }

        /// <summary>The renderers of <paramref name="replay"/>, listed again only when its components change.</summary>
        internal static IReadOnlyList<Renderer> RenderersOf(PlayerContext replay) => ComponentsOf(replay).Renderers;

        /// <summary>The terrains of <paramref name="replay"/>, as <see cref="RenderersOf"/>.</summary>
        internal static IReadOnlyList<Terrain> TerrainsOf(PlayerContext replay) => ComponentsOf(replay).Terrains;

        /// <summary>The UI graphics of <paramref name="replay"/>, as <see cref="RenderersOf"/>.</summary>
        internal static IReadOnlyList<Graphic> GraphicsOf(PlayerContext replay) => ComponentsOf(replay).Graphics;

        /// <summary>
        /// Whether a component is on one of the objects, or their children, e.g. those a gaze passes through, as a
        /// frame hides them (see <see cref="Frame.Hide{T}(RecordedObject{T})"/>); null for none.
        /// </summary>
        /// <param name="objects">The record identifiers of the objects.</param>
        internal static Predicate<Component> HiddenOf(PlayerContext replay, IEnumerable<Guid> objects)
        {
            var hidden = new HashSet<int>();
            foreach (var id in objects)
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

        // What the texel read at the centre shows, of what is drawn now, with the texel of _surfaces there, zero when
        // not read: the replay may move on, or destroy them, before the read.
        private Func<Vector4, Vector4, PickHit?> HitAtCentre(PlayerContext replay, Pose pointOfView)
        {
            var drawn = _drawn.ToArray();
            var objects = new RecordedObject<GameObject>[drawn.Length];
            // Those of the mesh renderers and skinned mesh renderers, whose surface points can be located.
            var meshRenderers = new RecordedObject<Renderer>[drawn.Length];
            // The mesh and matrix of each mesh renderer as drawn, for its surface point to be located from the hit.
            var rigid = new (Mesh Mesh, Matrix4x4 LocalToWorld)[drawn.Length];
            for (var i = 0; i < drawn.Length; i++)
            {
                var go = drawn[i] is Renderer && drawn[i].GetComponentInParent<LODGroup>() is { } lodGroup
                    ? lodGroup.gameObject
                    : drawn[i].gameObject;
                objects[i] = new RecordedObject<GameObject>(replay.GetRecordIdentifier(go.GetInstanceID()));
                if (drawn[i] is MeshRenderer or SkinnedMeshRenderer)
                    meshRenderers[i] = new RecordedObject<Renderer>(
                        replay.GetRecordIdentifier(drawn[i].gameObject.GetInstanceID()));
                if (drawn[i] is MeshRenderer meshRenderer)
                    rigid[i] = (RendererGeometry.MeshOf(meshRenderer), meshRenderer.localToWorldMatrix);
            }

            return (centre, surface) =>
            {
                var index = (int)centre.y - 1;
                if (index < 0 || index >= drawn.Length)
                    return null;

                var normal = new Vector3(centre.z, centre.w,
                    Mathf.Sqrt(Mathf.Max(0, 1 - centre.z * centre.z - centre.w * centre.w)));
                // Barycentric coordinates, summing to 1, where a triangle is drawn; 0 where not read.
                var surfacePoint = !meshRenderers[index].IsEmpty &&
                                   Mathf.Abs(surface.y + surface.z + surface.w - 1) < 1e-4f &&
                                   Mathf.Min(surface.y, Mathf.Min(surface.z, surface.w)) > -1e-4f
                    ? new SurfacePoint(meshRenderers[index],
                        new MeshSample((int)surface.x, new Vector3(surface.y, surface.z, surface.w)))
                    : (SurfacePoint?)null;
                var point = pointOfView.position + pointOfView.forward * centre.x;
                var worldNormal = pointOfView.rotation * new Vector3(normal.x, normal.y, -normal.z);
                if (surfacePoint is { } picked && rigid[index].Mesh != null)
                    SurfaceLocator.Pin(rigid[index].Mesh, picked.Sample, point, worldNormal, rigid[index].LocalToWorld);
                return new PickHit(objects[index], drawn[index] as Renderer, point, worldNormal, centre.x,
                    surfacePoint);
            };
        }

        // The texels read, row by row, zero when the read failed.
        private static Vector4[] Texels(AsyncGPUReadbackRequest request) => request.hasError
            ? new Vector4[request.width * request.height]
            : request.GetData<Vector4>().ToArray();

        private static void ReadWhole(RenderTexture target, Action<AsyncGPUReadbackRequest> read) =>
            AsyncGPUReadback.Request(target, 0, TextureFormat.RGBAFloat, read);

        // The texel read, zero when the read failed.
        private static Vector4 Texel(AsyncGPUReadbackRequest request) =>
            request.hasError ? Vector4.zero : request.GetData<Vector4>()[0];

        // The texel at the centre of a target.
        private static AsyncGPUReadbackRequest ReadCentre(RenderTexture target,
            Action<AsyncGPUReadbackRequest> read = null) =>
            AsyncGPUReadback.Request(target, 0, target.width / 2, 1, target.height / 2, 1, 0, 1,
                TextureFormat.RGBAFloat, read);

        private static Components ComponentsOf(PlayerContext replay)
        {
            var components = Listed.GetOrCreateValue(replay);
            // Made once: a delegate is a new object.
            components.IsActive ??= replay.IsActiveInReplay;
            if (components.Version == replay.ComponentsVersion)
                return components;

            components.Version = replay.ComponentsVersion;
            components.Renderers.Clear();
            components.LodGroups.Clear();
            components.Terrains.Clear();
            components.Graphics.Clear();
            foreach (var component in replay.GetAllComponents())
            {
                switch (component)
                {
                    case Renderer r:
                        // Drawn as in the frame replayed: a generation replays many frames per rendered frame.
                        if (!replay.IsMain)
                            RendererGeometry.Prepare(r);
                        components.Renderers.Add(r);
                        break;
                    case LODGroup lodGroup:
                        components.LodGroups.Add(lodGroup);
                        break;
                    case Terrain terrain:
                        components.Terrains.Add(terrain);
                        break;
                    case Graphic graphic:
                        components.Graphics.Add(graphic);
                        break;
                }
            }

            return components;
        }

        public void Dispose()
        {
            Image.Release();
            // At once in edit mode, which allows no deferred Destroy.
            CoreUtils.Destroy(Image);
            if (_surfaces != null)
            {
                _surfaces.Release();
                CoreUtils.Destroy(_surfaces);
            }
            CoreUtils.Destroy(_material);
        }

        private sealed class Components
        {
            public Predicate<GameObject> IsActive;
            public int Version = -1;
            public readonly List<Renderer> Renderers = new();
            public readonly List<LODGroup> LodGroups = new();
            public readonly List<Terrain> Terrains = new();
            public readonly List<Graphic> Graphics = new();
        }
    }
}
