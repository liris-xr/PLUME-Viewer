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
using Object = UnityEngine.Object;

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

        public override (string Name, float Value) Total =>
            ("the duration analysed", (EndTime - Math.Min(StartTime, EndTime)) / 1e9f);
    }

    /// <summary>
    /// Projects a heatmap onto the meshes of the receivers a point of view sees, one held frame at a time: its analysis
    /// replays the frames itself (see <see cref="RecordQueries.HeldFrames"/>) and adds each one from where the point of
    /// view is then, for an amount, e.g. above a position or at the eye gaze for the time the frame is held (see
    /// <see cref="Add"/>), between <see cref="Begin"/> and <see cref="End"/>. It owns the rest: the receivers in each
    /// frame, the camera rendering what the point of view sees, the baking of the skinned receivers, and the warnings of
    /// what it left out. Each receiver's sampler (see <see cref="SurfaceSampler"/>) adds the frame to its samples. Made
    /// for a generation, then disposed: its camera is on a hidden GameObject of its own.
    /// </summary>
    public sealed class HeatmapProjection : IDisposable
    {
        private static readonly int ViewProperty = Shader.PropertyToID("_PlumeView");
        private static readonly int AmountProperty = Shader.PropertyToID("amount");
        private static readonly int OrthographicProperty = Shader.PropertyToID("_PlumeOrthographic");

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
        // receiver and its mesh.
        private readonly HashSet<(Guid GameObject, Guid Mesh)> _unsampleableMeshes = new();
        private readonly HashSet<int> _skippedSkinnedReceivers = new();

        // The receivers projected on that cannot get heat during the current projection, by GameObject instance id.
        private readonly Dictionary<int, (string Name, string Reason)> _receiversWithoutHeat = new();

        private readonly Dictionary<int, Mesh> _bakedMeshes = new();

        // Reused for every frame of a projection.
        private readonly List<int> _receiverIds = new();
        private readonly HashSet<int> _receiverIdSet = new();
        private readonly List<Renderer> _renderers = new();
        private readonly List<Renderer> _occluders = new();
        private readonly List<Component> _drawn = new();
        private readonly HashSet<Renderer> _receiverRenderers = new();
        private readonly HashSet<LODGroup> _lodGroups = new();

        // The replay's renderers and LOD groups, listed again only when its components change.
        private readonly List<Renderer> _sceneRenderers = new();
        private readonly List<LODGroup> _sceneLodGroups = new();
        private PlayerContext _listed;
        private int _listedVersion;

        // The projection begun, see Begin.
        private MeshHeatmapResult _result;
        private RecordQueries _queries;
        private Guid[] _receivers;
        private bool _includeChildren;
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
        /// <param name="receivers">The record identifiers of the receivers.</param>
        /// <param name="includeChildren">Whether the children of the receivers with a renderer are receivers too.
        /// </param>
        /// <param name="lens">How the point of view projects, looking along its forward: e.g.
        /// <see cref="Matrix4x4.Ortho"/> over a square, or <see cref="Matrix4x4.Perspective"/> of aspect 1. The edge of
        /// its image is <see cref="MeshHeatmapResult.NSigmas"/> from its centre.</param>
        public void Begin(MeshHeatmapResult result, RecordQueries queries, Guid[] receivers, bool includeChildren,
            Matrix4x4 lens)
        {
            _result = result;
            _queries = queries;
            _receivers = receivers;
            _includeChildren = includeChildren;

            _unsampleableMeshes.Clear();
            _skippedSkinnedReceivers.Clear();
            _receiversWithoutHeat.Clear();
            // The poses a cancelled projection baked.
            DestroyBakedMeshes();

            // An orthographic lens keeps w at 1, a perspective one makes it the depth.
            _orthographic = lens.m32 == 0;
            _camera.projectionMatrix = lens;
            _segmentedObjectDepthMaterial.SetFloat(OrthographicProperty, _orthographic ? 1 : 0);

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
        public void Add(HeldFrame frame, Pose? pointOfView, float amount)
        {
            var receiverObjects = ResolveReceivers(frame, _receivers, _includeChildren, _result);

            if (pointOfView is { } pose && receiverObjects.Length > 0)
            {
                _camera.transform.SetPositionAndRotation(pose.position, pose.rotation);
                ProjectFrame(frame, receiverObjects, _result, amount);
            }
        }

        /// <summary>
        /// Ends the projection begun, and tells, in the result and the log, what it left out: receivers absent from the
        /// frames added, meshes too large to sample, and receivers projected on without heat.
        /// </summary>
        public void End()
        {
            DestroyBakedMeshes();
            WarnOfSkipped(_result, _queries, _receivers);

            Debug.Log($"{LogTag} Generated {_result.MeshValues.Count} mesh heatmap(s) " +
                      $"in {_stopwatch.ElapsedMilliseconds} ms.");
        }

        // Tells what the projection left out, see End.
        private void WarnOfSkipped(MeshHeatmapResult result, RecordQueries queries, Guid[] receivers)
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
        private GameObject[] ResolveReceivers(HeldFrame frame, IEnumerable<Guid> receiversIdentifiers,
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
            var receivers = _receiverIds
                .Select(replayId => frame.Context.FindGameObjectByInstanceId(replayId))
                .Where(t => t != null)
                .Select(t => t.gameObject)
                .ToArray();

            foreach (var go in receivers)
                result.Receivers.Add(frame.Context.GetRecordIdentifier(go.GetInstanceID()));

            return receivers;
        }

        // Projects the frame onto the receivers seen by the camera, placed beforehand, see Add.
        private void ProjectFrame(HeldFrame frame, GameObject[] projectionReceiversGameObjects,
            MeshHeatmapResult result, float amount)
        {
            var ctx = frame.Context;

            // The depth of the receivers seen, each with its instance id, and of the rest of the scene seen, which hides
            // them: the replay's other renderers and the terrains. Whatever the render pipeline.
            _receiverRenderers.Clear();
            _lodGroups.Clear();
            foreach (var go in projectionReceiversGameObjects)
            {
                if (!go.TryGetComponent<Renderer>(out var goRenderer))
                    continue;

                _receiverRenderers.Add(goRenderer);
                if (go.GetComponentInParent<LODGroup>() is { } lodGroup)
                    _lodGroups.Add(lodGroup);
            }

            ObjectIdRenderer.Cull(_receiverRenderers, _lodGroups, _camera.worldToCameraMatrix,
                _camera.projectionMatrix, r => ObjectIdRenderer.IsDrawn(r, _camera), _renderers);
            ListSceneRenderers(ctx);
            // shortcut: culls every renderer of the replay at each frame, about 0.4 µs each; index them in space if
            // generations over scenes of many thousand renderers get slow.
            ObjectIdRenderer.Cull(_sceneRenderers, _sceneLodGroups, _camera.worldToCameraMatrix,
                _camera.projectionMatrix, r => !_receiverRenderers.Contains(r) && ObjectIdRenderer.IsDrawn(r, _camera),
                _occluders);

            _segmentedObjectDepthMaterial.SetMatrix(ViewProperty, _camera.worldToCameraMatrix);
            _drawn.Clear();
            _drawn.AddRange(_renderers);
            _drawn.AddRange(_occluders);
            foreach (var terrain in Terrain.activeTerrains)
            {
                if (ctx.ContainsScene(terrain.gameObject.scene) &&
                    ObjectIdRenderer.IsDrawn(terrain, _camera.cullingMask))
                    _drawn.Add(terrain);
            }

            // The id's bits, as the projection reads them back; 0, no receiver's, for the occluders.
            ObjectIdRenderer.Draw(_depthTexture, _camera.worldToCameraMatrix, _camera.projectionMatrix, _drawn,
                index => index < _renderers.Count
                    ? new Vector4(BitConverter.Int32BitsToSingle(_renderers[index].gameObject.GetInstanceID()), 0, 0, 0)
                    : Vector4.zero, _segmentedObjectDepthMaterial, 0);

            var planes = GeometryUtility.CalculateFrustumPlanes(_camera);

            foreach (var go in projectionReceiversGameObjects)
            {
                var hasRenderer = go.TryGetComponent<Renderer>(out var r);

                if (hasRenderer)
                {
                    var insideFrustum = GeometryUtility.TestPlanesAABB(planes, r.bounds);

                    // Only consider objects inside the view frustum of the cropped camera
                    if (!insideFrustum)
                        continue;

                    Mesh mesh = null;
                    SkinnedMeshRenderer smr = null;

                    if (go.TryGetComponent<MeshFilter>(out var meshFilter))
                    {
                        mesh = meshFilter.sharedMesh;
                    }
                    else if (go.TryGetComponent<SkinnedMeshRenderer>(out smr))
                    {
                        // Topology/resolution come from the rest pose; deformed positions are bound below.
                        mesh = smr.sharedMesh;
                    }
                    else
                    {
                        continue;
                    }

                    if (mesh == null)
                    {
                        _receiversWithoutHeat.TryAdd(go.GetInstanceID(),
                            (go.name, "it has no mesh, which the record's asset bundle lacks"));
                        continue;
                    }

                    if (mesh.vertexBufferCount == 0)
                        continue;

                    var meshValues = GetOrCreateMeshValues(ctx, r, mesh, result);

                    if (meshValues == null)
                        continue;

                    // Default (static MeshFilter): the rest pose, model_mtx carries T/R/S.
                    GraphicsBuffer bakedVertexBuffer = null;
                    var bakedPositionOffset = 0;

                    // Skinned: bake the current pose so projection uses deformed positions.
                    // useScale:false keeps vertices unscaled so localToWorldMatrix applies scale exactly once.
                    if (smr != null)
                    {
                        if (_skippedSkinnedReceivers.Contains(go.GetInstanceID()))
                            continue;

                        bakedVertexBuffer = TryBakeSkinnedMesh(go, smr, meshValues, out bakedPositionOffset);

                        if (bakedVertexBuffer == null)
                            continue;
                    }

                    // The point of view and the receiver, on its sampler's kernel: the sampler binds its samples, the
                    // pose and the values.
                    var (shader, kernel) = meshValues.Sampler.ProjectionKernel;
                    shader.SetFloat("n_sigmas", result.NSigmas);
                    shader.SetFloat(AmountProperty, amount);
                    shader.SetTexture(kernel, "segmented_object_depth_texture", _depthTexture);
                    shader.SetMatrix("projection_mtx", _camera.projectionMatrix);
                    shader.SetBool("is_projection_orthographic", _orthographic);
                    shader.SetMatrix("view_mtx", _camera.worldToCameraMatrix);
                    shader.SetInt("object_instance_id", go.GetInstanceID());
                    // The transform's matrix, not the renderer's: BakeMesh writes vertices in the transform's space,
                    // while a SkinnedMeshRenderer's localToWorldMatrix may follow its root bone.
                    shader.SetMatrix("model_mtx", go.transform.localToWorldMatrix);
                    // The vertex kernel tracks no minimum, and ignores it.
                    result.BindRange(shader, kernel);
                    meshValues.Sampler.Project(meshValues.ValuesBuffer, bakedVertexBuffer, bakedPositionOffset);

                    bakedVertexBuffer?.Release();
                }
            }
        }

        private void ListSceneRenderers(PlayerContext ctx)
        {
            if (ctx == _listed && ctx.ComponentsVersion == _listedVersion)
                return;

            _listed = ctx;
            _listedVersion = ctx.ComponentsVersion;
            _sceneRenderers.Clear();
            _sceneLodGroups.Clear();
            foreach (var component in ctx.GetAllComponents())
            {
                if (component is Renderer r)
                    _sceneRenderers.Add(r);
                else if (component is LODGroup lodGroup)
                    _sceneLodGroups.Add(lodGroup);

                // Drawn skinned in the frame replayed, not as Unity last skinned it for a rendered frame: a generation
                // replays many frames per rendered frame.
                if (component is SkinnedMeshRenderer skinned)
                    skinned.forceMatrixRecalculationPerRender = true;
            }
        }

        /// <summary>
        /// Bakes the current pose of a skinned receiver. Returns null, and skips the receiver for the rest of the
        /// projection, when the pose cannot be baked or does not match the mesh of its values, so that one receiver
        /// does not abort the whole heatmap.
        /// </summary>
        private GraphicsBuffer TryBakeSkinnedMesh(GameObject go, SkinnedMeshRenderer smr, MeshHeatmapValues meshValues,
            out int positionOffset)
        {
            positionOffset = 0;
            GraphicsBuffer bakedVertexBuffer = null;
            var reason = "its baked pose does not match the mesh of its heatmap.";

            try
            {
                var baked = GetOrCreateBakedMesh(go.GetInstanceID());
                smr.BakeMesh(baked, false);

                if (baked.vertexCount == meshValues.Sampler.VertexCount)
                {
                    bakedVertexBuffer = baked.GetVertexBuffer(0);
                    positionOffset = baked.GetVertexAttributeOffset(VertexAttribute.Position);
                }
            }
            catch (Exception e)
            {
                bakedVertexBuffer?.Release();
                bakedVertexBuffer = null;
                reason = e.Message;
            }

            if (bakedVertexBuffer != null)
                return bakedVertexBuffer;

            _skippedSkinnedReceivers.Add(go.GetInstanceID());
            Debug.LogWarning($"{LogTag} Skinned receiver '{go.name}' was skipped for the rest of the " +
                             $"generation: {reason}");
            return null;
        }

        private Mesh GetOrCreateBakedMesh(int instanceId)
        {
            if (_bakedMeshes.TryGetValue(instanceId, out var mesh))
                return mesh;

            var newMesh = new Mesh { name = $"{nameof(HeatmapProjection)}BakedMesh_{instanceId}" };
            newMesh.MarkDynamic();
            newMesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            _bakedMeshes.Add(instanceId, newMesh);
            return newMesh;
        }

        private void DestroyBakedMeshes()
        {
            foreach (var mesh in _bakedMeshes.Values)
                if (mesh != null) Object.Destroy(mesh);
            _bakedMeshes.Clear();
        }

        private MeshHeatmapValues GetOrCreateMeshValues(PlayerContext ctx, Renderer r, Mesh mesh,
            MeshHeatmapResult result)
        {
            var go = r.gameObject;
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

        /// <summary>Destroys its camera, its render texture and the poses it baked, once its generation ends.</summary>
        public void Dispose()
        {
            DestroyBakedMeshes();
            _depthTexture.Release();
            CoreUtils.Destroy(_depthTexture);
            CoreUtils.Destroy(_segmentedObjectDepthMaterial);
            CoreUtils.Destroy(_cameraObject);
        }
    }
}
