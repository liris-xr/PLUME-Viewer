using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// A heatmap projected on the meshes of its receivers by a <see cref="HeatmapProjection"/>, at its sample points and
    /// with its spread: in seconds of dwell, at most the duration analysed. Per object, it is not projected: its analysis
    /// adds to the objects (see <see cref="SpatialValues.Add"/>).
    /// </summary>
    public abstract class MeshHeatmapResult : SpatialValues
    {
        /// <summary>The standard deviations of the projected normal distribution from the centre of the point of view's
        /// image to its edge, e.g. 4 to cover 99.99% of it.</summary>
        public float NSigmas { get; }

        /// <summary>The density of the sample points uniform over surfaces.</summary>
        public float SamplesPerSquareMeter { get; }

        /// <summary>The record identifiers of the receivers' GameObjects, also those that got no values.</summary>
        public readonly HashSet<Guid> Receivers = new();

        /// <param name="valueName">What the values measure, e.g. "Presence time".</param>
        protected MeshHeatmapResult(string valueName, HeatmapSamplePoints samplePoints, float nSigmas,
            float samplesPerSquareMeter) : base(valueName, "s", null, samplePoints)
        {
            NSigmas = nSigmas;
            SamplesPerSquareMeter = samplesPerSquareMeter;
        }

        public override (string Name, float Value) Total => ("the duration analysed", (float)TimeRange.Duration);
    }

    /// <summary>
    /// Projects a heatmap onto the meshes of the receivers a point of view sees, one held frame at a time: its analysis
    /// replays the frames itself (see <see cref="RecordQueries.HeldFrames"/>) and adds each one from where the point of
    /// view is then, for an amount, e.g. above a position or at the eye gaze for the time the frame is held (see
    /// <see cref="Add"/>), between <see cref="Begin"/> and <see cref="End"/>. It owns the rest: the receivers in each
    /// frame, the camera rendering what the point of view sees, the receivers' geometry as Unity draws it (see
    /// <see cref="RendererGeometry"/>), and the warnings of what it left out. Each receiver's sampler (see <see cref="SurfaceSampler"/>) adds the frame to its
    /// samples. Made for a generation, then disposed: its camera is on a hidden GameObject of its own.
    /// </summary>
    public sealed class HeatmapProjection : IDisposable
    {
        private static readonly int ViewProperty = Shader.PropertyToID("_PlumeView");
        private static readonly int OrthographicProperty = Shader.PropertyToID("_PlumeOrthographic");

        // The projection kernels' inputs, as SurfaceSamples.cginc declares them.
        private static readonly int NSigmasProperty = Shader.PropertyToID("n_sigmas");
        private static readonly int AmountProperty = Shader.PropertyToID("amount");
        private static readonly int DepthTextureProperty = Shader.PropertyToID("segmented_object_depth_texture");
        private static readonly int ProjectionMatrixProperty = Shader.PropertyToID("projection_mtx");
        private static readonly int IsOrthographicProperty = Shader.PropertyToID("is_projection_orthographic");
        private static readonly int ViewMatrixProperty = Shader.PropertyToID("view_mtx");
        private static readonly int ObjectInstanceIdProperty = Shader.PropertyToID("object_instance_id");

        private const int DepthTextureResolution = 512;
        private const string LogTag = "[HeatmapProjection]";

        // Receivers without heat named in a result's warnings, the others in the log only.
        private const int ReceiversWithoutHeatShown = 5;

        // What to change when a receiver mesh is too large to be sampled, which only points uniform over surfaces are.
        private const string SamplingAdvice = "Lower the density (samples/m²) or use smaller receiver meshes.";

        // Renders what the point of view sees, into the depth texture.
        private readonly GameObject _cameraObject;
        private readonly Camera _camera;
        private readonly RenderTexture _depthTexture;

        private readonly Material _segmentedObjectDepthMaterial;

        // The receivers' meshes the sampler rejected during the current projection, by the record identifiers of the
        // receiver and its mesh; the receivers whose geometry stopped matching their values, by instance id.
        private readonly HashSet<(Guid GameObject, Guid Mesh)> _unsampleableMeshes = new();
        private readonly HashSet<int> _mismatchedReceivers = new();

        // The receivers projected on that cannot get heat during the current projection, by GameObject instance id.
        private readonly Dictionary<int, (string Name, string Reason)> _receiversWithoutHeat = new();

        // Reused for every frame of a projection.
        private readonly List<int> _receiverIds = new();
        private readonly HashSet<int> _receiverIdSet = new();
        private readonly List<GameObject> _receiverObjects = new();
        private readonly List<Renderer> _renderers = new();
        private readonly List<Renderer> _occluders = new();
        private readonly List<Component> _drawn = new();

        // The receivers' renderers and LOD groups, and the replay's, listed again only when its components or the
        // receivers change.
        private readonly HashSet<Renderer> _receiverRenderers = new();
        private readonly HashSet<LODGroup> _lodGroups = new();
        private readonly List<Renderer> _sceneRenderers = new();
        private readonly List<LODGroup> _sceneLodGroups = new();
        private PlayerContext _listed;
        private int _listedVersion;
        private GameObject[] _listedReceivers = Array.Empty<GameObject>();

        // The projection begun, see Begin.
        private MeshHeatmapResult _result;
        private RecordQueries _queries;
        private RecordedObject<GameObject>[] _receivers;
        private bool _includeChildren;
        private Matrix4x4? _lens;
        private bool _orthographic;
        private Stopwatch _stopwatch;

        public HeatmapProjection()
        {
            // Encodes the depth and the instance id of the objects seen into a RenderTexture.
            _segmentedObjectDepthMaterial = new Material(Resources.Load<Shader>("Shaders/SegmentedObjectDepth"));

            _depthTexture = new RenderTexture(DepthTextureResolution, DepthTextureResolution, 24,
                GraphicsFormat.R32G32B32A32_SFloat, 1);
            _depthTexture.anisoLevel = 0;
            _depthTexture.useMipMap = false;
            _depthTexture.Create();

            _cameraObject = new GameObject(nameof(HeatmapProjection)) { hideFlags = HideFlags.HideAndDontSave };
            _camera = _cameraObject.AddComponent<Camera>();
            _camera.enabled = false;
            _camera.aspect = 1;
            _camera.targetTexture = _depthTexture;
        }

        /// <summary>Why this GPU cannot project a heatmap onto these sample points, for the user, or null: for its
        /// analysis to check once its parameters are complete (see
        /// <see cref="Analysis{TParameters,TResult}.MissingInput"/>).</summary>
        public static string CheckSupport(HeatmapSamplePoints samplePoints) =>
            SurfaceSampler.CheckSupport(samplePoints);

        /// <summary>
        /// Begins projecting into the values of <paramref name="result"/> on the meshes of the receivers, over the
        /// frames its analysis replays from <paramref name="queries"/>: then <see cref="Add"/> at each frame, and
        /// <see cref="End"/> once they are all replayed.
        /// </summary>
        /// <param name="receivers">The receivers' GameObjects.</param>
        /// <param name="includeChildren">Whether the children of the receivers with a renderer are receivers too.
        /// </param>
        /// <param name="lens">How the point of view projects, looking along its forward: e.g.
        /// <see cref="Matrix4x4.Ortho"/> over a square, or <see cref="Matrix4x4.Perspective"/> of aspect 1. The edge of
        /// its image is <see cref="MeshHeatmapResult.NSigmas"/> from its centre. Null when each <see cref="Add"/> gives
        /// its own.</param>
        public void Begin(MeshHeatmapResult result, RecordQueries queries, RecordedObject<GameObject>[] receivers,
            bool includeChildren, Matrix4x4? lens)
        {
            _result = result;
            _queries = queries;
            _receivers = receivers;
            _includeChildren = includeChildren;
            _lens = lens;

            _unsampleableMeshes.Clear();
            _mismatchedReceivers.Clear();
            _receiversWithoutHeat.Clear();

            _stopwatch = Stopwatch.StartNew();
        }

        /// <summary>
        /// Adds a frame held from <paramref name="pointOfView"/> onto the receivers it sees: the standard normal
        /// density around the centre of its image, over its value at the centre, times <paramref name="amount"/>. A
        /// point at the centre gets <paramref name="amount"/>, e.g. the seconds the frame is held for seconds of dwell.
        /// Several adds in a frame sum, e.g. one per controller.
        /// </summary>
        /// <param name="frame">The frame its analysis replays (see <see cref="RecordQueries.HeldFrames"/>).</param>
        /// <param name="pointOfView">Where the point of view is, or null to add nothing, e.g. while the gaze is lost:
        /// the frame's receivers then still count as in the time range (see <see cref="End"/>).</param>
        /// <param name="lens">How it projects in this frame, in place of <see cref="Begin"/>'s, e.g. through a camera
        /// whose recorded near plane it follows.</param>
        public void Add(HeldFrame frame, Pose? pointOfView, double amount, Matrix4x4? lens = null)
        {
            var receiverObjects = ResolveReceivers(frame, _receivers, _includeChildren, _result);

            if (pointOfView is { } pose && receiverObjects.Count > 0)
            {
                var projection = lens ?? _lens ??
                    throw new ArgumentNullException(nameof(lens), "No lens: give one to Begin or to Add.");
                // An orthographic lens keeps w at 1, a perspective one makes it the depth.
                _orthographic = projection.m32 == 0;
                _camera.projectionMatrix = projection;
                _segmentedObjectDepthMaterial.SetFloat(OrthographicProperty, _orthographic ? 1 : 0);
                _camera.transform.SetPositionAndRotation(pose.position, pose.rotation);
                ProjectFrame(frame, receiverObjects, _result, (float)amount);
            }
        }

        /// <summary>
        /// Ends the projection begun, and tells, in the result and the log, what it left out: receivers absent from the
        /// frames added, meshes too large to sample, and receivers projected on without heat.
        /// </summary>
        public void End()
        {
            WarnOfSkipped(_result, _queries, _receivers);

            Debug.Log($"{LogTag} Generated {_result.MeshValues.Count} mesh heatmap(s) " +
                      $"in {_stopwatch.ElapsedMilliseconds} ms.");
        }

        // Tells what the projection left out, see End.
        private void WarnOfSkipped(MeshHeatmapResult result, RecordQueries queries, RecordedObject<GameObject>[] receivers)
        {
            if (queries.Missing("receiver", receivers) is { } missing)
                result.AddWarning(missing);

            if (_unsampleableMeshes.Count > 0)
            {
                Debug.LogWarning($"{LogTag} {_unsampleableMeshes.Count} receiver mesh(es) could not be sampled and " +
                                 "got no heatmap. See the earlier warnings for which ones.");
                result.AddWarning($"{_unsampleableMeshes.Count} receivers were skipped: their mesh is too large to " +
                                  $"sample. {SamplingAdvice}");
            }

            foreach (var (name, reason) in _receiversWithoutHeat.Values)
                Debug.LogWarning($"{LogTag} Receiver '{name}' was projected on but got no heat: {reason}.");
            foreach (var (name, reason) in _receiversWithoutHeat.Values.Take(ReceiversWithoutHeatShown))
                result.AddWarning($"'{name}' got no heat: {reason}.");
            if (_receiversWithoutHeat.Count > ReceiversWithoutHeatShown)
                result.AddWarning($"{_receiversWithoutHeat.Count - ReceiversWithoutHeatShown} more receivers got " +
                                  "no heat, listed in the log.");
        }

        /// <summary>
        /// The receivers replayed at the frame, also their children with a renderer if asked, without duplicates.
        /// </summary>
        private List<GameObject> ResolveReceivers(HeldFrame frame, IEnumerable<RecordedObject<GameObject>> receiversIdentifiers,
            bool includeChildren, MeshHeatmapResult result)
        {
            _receiverIds.Clear();
            _receiverIdSet.Clear();

            foreach (var receiversIdentifier in receiversIdentifiers)
            {
                var go = frame.ObjectOf(receiversIdentifier);
                if (go == null) continue;

                if (_receiverIdSet.Add(go.GetInstanceID()))
                    _receiverIds.Add(go.GetInstanceID());

                if (!includeChildren) continue;

                go.GetComponentsInChildren(_renderers);
                foreach (var childRenderer in _renderers)
                {
                    var goInstanceId = childRenderer.gameObject.GetInstanceID();
                    if (_receiverIdSet.Add(goInstanceId))
                        _receiverIds.Add(goInstanceId);
                }
            }

            // Recorded GameObjects only, not those the player modules make under them.
            _receiverObjects.Clear();
            foreach (var replayId in _receiverIds)
            {
                if (frame.Context.FindGameObjectByInstanceId(replayId) is not { } go)
                    continue;

                _receiverObjects.Add(go);
                result.Receivers.Add(frame.Context.GetRecordIdentifier(replayId));
            }

            return _receiverObjects;
        }

        // Projects the frame onto the receivers seen by the camera, placed beforehand, see Add.
        private void ProjectFrame(HeldFrame frame, List<GameObject> projectionReceiversGameObjects,
            MeshHeatmapResult result, float amount)
        {
            var ctx = frame.Context;
            var view = _camera.worldToCameraMatrix;
            var projection = _camera.projectionMatrix;

            // The depth of the receivers seen, each with its instance id, and of the rest of the scene seen, which hides
            // them: the replay's other renderers and the terrains. Whatever the render pipeline. Without the objects
            // hidden in the frame so far.
            ListRenderers(ctx, projectionReceiversGameObjects);
            ObjectIdRenderer.Cull(_receiverRenderers, _lodGroups, view, projection,
                r => !frame.IsHidden(r) && ObjectIdRenderer.IsDrawn(r, _camera.cullingMask), _renderers);
            // shortcut: culls every renderer of the replay at each frame, about 0.4 µs each; index them in space if
            // generations over scenes of many thousand renderers get slow.
            ObjectIdRenderer.Cull(_sceneRenderers, _sceneLodGroups, view, projection,
                r => !_receiverRenderers.Contains(r) && !frame.IsHidden(r) &&
                     ObjectIdRenderer.IsDrawn(r, _camera.cullingMask), _occluders);

            _segmentedObjectDepthMaterial.SetMatrix(ViewProperty, view);
            _drawn.Clear();
            _drawn.AddRange(_renderers);
            _drawn.AddRange(_occluders);
            foreach (var terrain in Terrain.activeTerrains)
            {
                if (ctx.ContainsScene(terrain.gameObject.scene) && !frame.IsHidden(terrain) &&
                    ObjectIdRenderer.IsDrawn(terrain, _camera.cullingMask))
                    _drawn.Add(terrain);
            }

            // The id's bits, as the projection reads them back; 0, no receiver's, for the occluders.
            ObjectIdRenderer.Draw(_depthTexture, view, projection, _drawn,
                index => index < _renderers.Count
                    ? new Vector4(BitConverter.Int32BitsToSingle(_renderers[index].gameObject.GetInstanceID()), 0, 0, 0)
                    : Vector4.zero, _segmentedObjectDepthMaterial, 0);

            // Only the receivers drawn: the others' ids are not in the image, so they could get nothing.
            foreach (var r in _renderers)
            {
                var go = r.gameObject;
                if (_mismatchedReceivers.Contains(go.GetInstanceID()) ||
                    GetOrCreateMeshValues(ctx, r, result) is not { } meshValues)
                    continue;

                // As the draw above left them: a skinned receiver in the pose of the frame.
                using var geometry = RendererGeometry.Of(r);
                if (geometry == null || geometry.Vertices.count != meshValues.Sampler.VertexCount)
                {
                    // Skipped for the rest of the projection so the other receivers still get their heatmap.
                    _mismatchedReceivers.Add(go.GetInstanceID());
                    Debug.LogWarning($"{LogTag} Receiver '{go.name}' was skipped for the rest of the generation: " +
                                     "its vertices no longer match the mesh of its heatmap.");
                    continue;
                }

                // The point of view and the receiver, on its sampler's kernel: the sampler binds its samples, the
                // vertices and the values.
                var (shader, kernel) = meshValues.Sampler.ProjectionKernel;
                shader.SetFloat(NSigmasProperty, result.NSigmas);
                shader.SetFloat(AmountProperty, amount);
                shader.SetTexture(kernel, DepthTextureProperty, _depthTexture);
                shader.SetMatrix(ProjectionMatrixProperty, projection);
                shader.SetBool(IsOrthographicProperty, _orthographic);
                shader.SetMatrix(ViewMatrixProperty, view);
                shader.SetInt(ObjectInstanceIdProperty, go.GetInstanceID());
                // The vertex kernel tracks no minimum, and ignores it.
                result.BindRange(shader, kernel);
                meshValues.Sampler.Project(meshValues.ValuesBuffer, geometry);
            }
        }

        private void ListRenderers(PlayerContext ctx, List<GameObject> receivers)
        {
            if (ctx == _listed && ctx.ComponentsVersion == _listedVersion && SameReceivers(receivers))
                return;

            _listed = ctx;
            _listedVersion = ctx.ComponentsVersion;
            _listedReceivers = receivers.ToArray();
            _receiverRenderers.Clear();
            _lodGroups.Clear();
            foreach (var go in receivers)
            {
                if (!go.TryGetComponent<Renderer>(out var goRenderer))
                    continue;

                RendererGeometry.Prepare(goRenderer);
                _receiverRenderers.Add(goRenderer);
                if (go.GetComponentInParent<LODGroup>() is { } lodGroup)
                    _lodGroups.Add(lodGroup);
            }

            _sceneRenderers.Clear();
            _sceneLodGroups.Clear();
            foreach (var component in ctx.GetAllComponents())
            {
                // Drawn as in the frame replayed, not as Unity last drew it for a rendered frame: a generation replays
                // many frames per rendered frame.
                if (component is Renderer r)
                {
                    RendererGeometry.Prepare(r);
                    _sceneRenderers.Add(r);
                }
                else if (component is LODGroup lodGroup)
                {
                    _sceneLodGroups.Add(lodGroup);
                }
            }
        }

        private bool SameReceivers(List<GameObject> receivers)
        {
            if (receivers.Count != _listedReceivers.Length)
                return false;

            for (var i = 0; i < receivers.Count; i++)
            {
                if (receivers[i] != _listedReceivers[i])
                    return false;
            }

            return true;
        }

        // The values on the receiver's mesh, sampled at its first add; null, with the reason told, for a receiver that
        // cannot get any.
        private MeshHeatmapValues GetOrCreateMeshValues(PlayerContext ctx, Renderer r, MeshHeatmapResult result)
        {
            // Sampled at an earlier add, as most are: found without the checks below.
            if (result.ValuesOf(ctx, r) is { } values)
                return values;

            var go = r.gameObject;
            if (RendererGeometry.Unsupported(r) is { } reason)
            {
                _receiversWithoutHeat.TryAdd(go.GetInstanceID(), (go.name, reason));
                return null;
            }

            var mesh = RendererGeometry.MeshOf(r);
            var identifiers = (GameObject: ctx.GetRecordIdentifier(go.GetInstanceID()),
                Mesh: ctx.GetRecordIdentifier(mesh.GetInstanceID()));

            if (identifiers.Mesh == Guid.Empty)
            {
                _receiversWithoutHeat.TryAdd(go.GetInstanceID(), (go.name,
                    "its mesh has no identifier in the record, e.g. one combined by static batching"));
                return null;
            }

            if (_unsampleableMeshes.Contains(identifiers))
                return null;

            try
            {
                return result.ValuesOf(ctx, r, receiverMesh => SurfaceSampler.Of(result.SamplePoints, receiverMesh,
                    result.SamplesPerSquareMeter, go.transform.lossyScale));
            }
            catch (MeshSamplingException e)
            {
                // Skipped for the rest of the projection so the other receivers still get their heatmap.
                _unsampleableMeshes.Add(identifiers);
                Debug.LogWarning($"{LogTag} Receiver '{go.name}' was skipped and gets no heatmap. " +
                                 $"{e.Message} {SamplingAdvice}");
                return null;
            }
        }

        /// <summary>Destroys its camera and its render texture, once its generation ends.</summary>
        public void Dispose()
        {
            _depthTexture.Release();
            CoreUtils.Destroy(_depthTexture);
            CoreUtils.Destroy(_segmentedObjectDepthMaterial);
            CoreUtils.Destroy(_cameraObject);
        }
    }
}
