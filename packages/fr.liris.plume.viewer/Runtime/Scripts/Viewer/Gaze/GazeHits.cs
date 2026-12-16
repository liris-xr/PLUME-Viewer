using System;
using System.Collections.Generic;
using PLUME.Viewer.Analysis;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Gaze
{
    /// <summary>What the gaze hits at its centre (see <see cref="GazeHits"/>), or nothing.</summary>
    public readonly struct GazeHit
    {
        internal GazeHit(Guid gameObject, float distance)
        {
            GameObject = gameObject;
            Distance = distance;
        }

        /// <summary>The record identifier of the GameObject hit, that of its LOD group for a level of detail, as the
        /// pickers take it; <see cref="Guid.Empty"/> for none.</summary>
        public Guid GameObject { get; }

        /// <summary>From the eye to the surface hit, along the gaze, in metres; null for none within
        /// <see cref="GazeOverTime.Far"/>.</summary>
        public float? Distance { get; }
    }

    /// <summary>
    /// What the gaze hits: the surfaces it sees, each renderer the XR camera draws with its id and its distance from
    /// the eye, at the eye gaze heatmap's resolution (see <see cref="Depth"/>), and the object at its centre, read back
    /// from the GPU (see <see cref="Draw"/>), to which the eye gaze heatmap per object adds the time of each frame (see
    /// <see cref="AddTimeToObjectHit"/>). The gaze visualizer names the object it hits, and draws its footprint and its
    /// ray from <see cref="Depth"/>.
    /// </summary>
    public sealed class GazeHits : IDisposable
    {
        // The heatmap's depth resolution, for the same occlusion.
        private const int Resolution = 512;

        private static readonly int GazeViewProperty = Shader.PropertyToID("_PlumeGazeView");

        private readonly Material _material;

        // The replay's renderers and LOD groups, listed again only when its components change.
        private readonly List<Renderer> _renderers = new();
        private readonly List<LODGroup> _lodGroups = new();
        private PlayerContext _listed;
        private int _listedVersion;

        // The renderers the gaze saw last, each drawn with its index + 1 as its id.
        private readonly List<Renderer> _seen = new();
        private readonly Dictionary<Renderer, int> _ids = new();

        public GazeHits()
        {
            _material = new Material(Resources.Load<Shader>("Shaders/EyeGaze"))
                { hideFlags = HideFlags.HideAndDontSave };
            Depth = new RenderTexture(Resolution, Resolution, 24, RenderTextureFormat.ARGBFloat)
                { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
        }

        /// <summary>What the gaze last drawn sees: in each texel, x the distance from the eye along the gaze, y the id
        /// of the renderer seen (see <see cref="IdOf"/>), 0 for none.</summary>
        public RenderTexture Depth { get; }

        /// <summary>World to the view of the gaze last drawn, looking along -Z.</summary>
        public Matrix4x4 View { get; private set; }

        /// <summary>The id of a renderer in <see cref="Depth"/>, 0 for one the gaze did not see.</summary>
        public int IdOf(Renderer r) => _ids.TryGetValue(r, out var id) ? id : 0;

        /// <summary>
        /// Draws in <see cref="Depth"/> what the gaze sees of the renderers of <paramref name="replay"/>, and reads
        /// back what it hits at its centre.
        /// </summary>
        /// <param name="xrCamera">The XR camera, whose culling mask tells the renderers it draws; null for all.</param>
        /// <param name="gaze">At the eye, looking along +Z.</param>
        /// <param name="lens">The gaze's frustum (see <see cref="GazeOverTime.Lens"/>).</param>
        /// <param name="hit">Called with what the gaze hits a few frames later, or at once by
        /// <see cref="AsyncGPUReadback.WaitAllRequests"/>: a synchronous read stalls the frame on the GPU. Null not to
        /// read it.</param>
        /// <param name="hidden">Whether a renderer is hidden from the gaze, e.g. in the frame replayed (see
        /// <see cref="HeldFrame.Hide{T}(RecordedObject{T})"/>); none when null.</param>
        public void Draw(PlayerContext replay, Camera xrCamera, Pose gaze, Matrix4x4 lens, Action<GazeHit> hit = null,
            Predicate<Renderer> hidden = null)
        {
            ListRenderers(replay);
            View = Matrix4x4.Scale(new Vector3(1, 1, -1)) *
                   Matrix4x4.TRS(gaze.position, gaze.rotation, Vector3.one).inverse;
            _material.SetMatrix(GazeViewProperty, View);

            var cullingMask = xrCamera == null ? ~0 : xrCamera.cullingMask;
            ObjectIdRenderer.Cull(_renderers, _lodGroups, View, lens,
                r => hidden?.Invoke(r) != true && ObjectIdRenderer.IsDrawn(r, cullingMask), _seen);
            _ids.Clear();
            for (var i = 0; i < _seen.Count; i++)
                _ids[_seen[i]] = i + 1;

            ObjectIdRenderer.Draw(Depth, View, lens, _seen, index => new Vector4(index + 1, 0, 0, 0), _material, 0);

            if (hit == null)
                return;

            // Their objects now: the replay may move on, or destroy them, before the read.
            var objects = new Guid[_seen.Count];
            for (var i = 0; i < _seen.Count; i++)
            {
                var go = _seen[i].GetComponentInParent<LODGroup>() is { } lodGroup
                    ? lodGroup.gameObject
                    : _seen[i].gameObject;
                objects[i] = replay.GetRecordIdentifier(go.GetInstanceID());
            }

            // The texel the heatmap reads at the center of the gaze.
            AsyncGPUReadback.Request(Depth, 0, Resolution / 2, 1, Resolution / 2, 1, 0, 1, TextureFormat.RGBAFloat,
                request =>
                {
                    var center = request.hasError ? Vector4.zero : request.GetData<Vector4>()[0];
                    var index = (int)center.y - 1;
                    hit(index >= 0 && index < objects.Length ? new GazeHit(objects[index], center.x) : default);
                });
        }

        /// <summary>
        /// Adds the time a frame its analysis replays is held (see <see cref="RecordQueries.HeldFrames"/>), in seconds,
        /// to the object at the centre of the gaze then, in <paramref name="values"/> per object: nothing for a frame
        /// without a gaze (see <see cref="GazeOverTime.At(HeldFrame)"/>), or hitting nothing. Added once read back (see
        /// <see cref="Draw"/>). The gaze sees through the objects hidden in the frame so far (see
        /// <see cref="HeldFrame.Hide{T}(RecordedObject{T})"/>).
        /// </summary>
        /// <param name="lens">The gaze's frustum (see <see cref="GazeOverTime.Lens"/>).</param>
        public void AddTimeToObjectHit(HeldFrame frame, GazeOverTime gaze, Matrix4x4 lens, SpatialValues values)
        {
            if (gaze.At(frame).Pose is not { } pose)
                return;

            var seconds = frame.Duration;
            Draw(frame.Context, frame.ObjectOf(gaze.Camera).GetComponent<Camera>(), pose, lens, hit =>
            {
                if (hit.GameObject != Guid.Empty)
                    values.Add(hit.GameObject, seconds);
            }, frame.IsHidden);
        }

        private void ListRenderers(PlayerContext replay)
        {
            if (replay == _listed && replay.ComponentsVersion == _listedVersion)
                return;

            _listed = replay;
            _listedVersion = replay.ComponentsVersion;
            _renderers.Clear();
            _lodGroups.Clear();
            foreach (var component in replay.GetAllComponents())
            {
                if (component is Renderer r)
                    _renderers.Add(r);
                else if (component is LODGroup lodGroup)
                    _lodGroups.Add(lodGroup);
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
