using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// A heatmap projected on the meshes of its receivers, at its sample points: in seconds of dwell (see
    /// <see cref="MeshHeatmapAnalysisModule{T,TParameters}.Project"/>), at most the duration analysed.
    /// </summary>
    public abstract class MeshHeatmapResult : MeshValuesResult
    {
        public HeatmapSamplePoints SamplePoints { get; }

        /// <summary>The record identifiers of the receivers' GameObjects, also those that got no values.</summary>
        public readonly HashSet<Guid> Receivers = new();

        /// <param name="valueName">What the values measure, e.g. "Presence time".</param>
        /// <param name="startTime">The start of the time range analysed, in nanoseconds.</param>
        /// <param name="endTime">Its end.</param>
        protected MeshHeatmapResult(string valueName, HeatmapSamplePoints samplePoints, ulong startTime,
            ulong endTime) : base(valueName, "s",
            ("the duration analysed", (endTime - Math.Min(startTime, endTime)) / 1e9f))
        {
            SamplePoints = samplePoints;
        }
    }

    /// <summary>
    /// A heatmap projected from a point of view (e.g. a position or the eye gaze) onto the meshes of the receivers it
    /// sees, frame after frame: the projection, the display and the export the analyses of these heatmaps share, at
    /// whichever sample points.
    /// </summary>
    public abstract class MeshHeatmapAnalysisModule<T, TParameters> : AnalysisModule<T, TParameters>
        where T : MeshHeatmapResult where TParameters : IAnalysisParameters
    {
        /**
         * Number of sigmas included in the projection. We take nSigma=4 to cover 99.99% of values.
         */
        public float nSigmas = 4;

        public float samplesPerSquareMeter = 1000;

        private static readonly int ViewProperty = Shader.PropertyToID("_PlumeView");
        private static readonly int FrameWeightProperty = Shader.PropertyToID("frame_weight");
        private static readonly int OrthographicProperty = Shader.PropertyToID("_PlumeOrthographic");

        public int segmentedObjectDepthTextureResolution = 512;

        /**
         * The standard normal distribution projection shaders, onto points over surfaces and onto mesh vertices.
         */
        private ComputeShader _projectionShader;

        private ComputeShader _vertexProjectionShader;

        private MeshSampler _meshSampler;

        /// <summary>Renders the receivers seen from the point of view projected from, see <see cref="Project"/>.
        /// </summary>
        protected Camera ProjectionCamera;

        // The receivers' meshes the sampler rejected during the current generation, by the record identifiers of the
        // receiver and its mesh.
        protected readonly HashSet<(Guid GameObject, Guid Mesh)> UnsampleableMeshes = new();
        protected readonly HashSet<int> SkippedSkinnedReceivers = new();

        // The receivers projected on that cannot get heat during the current generation, by GameObject instance id.
        private readonly Dictionary<int, (string Name, string Reason)> _receiversWithoutHeat = new();

        // Receivers without heat named in a result's warnings, the others in the log only.
        private const int ReceiversWithoutHeatShown = 5;

        private Material _segmentedObjectDepthMaterial;

        private readonly Dictionary<int, Mesh> _bakedMeshes = new();

        // Reused for every frame of a generation.
        private readonly List<int> _receiverIds = new();
        private readonly HashSet<int> _receiverIdSet = new();
        private readonly List<Renderer> _renderers = new();
        private readonly List<Component> _drawn = new();
        private readonly List<Renderer> _receiverRenderers = new();
        private readonly HashSet<LODGroup> _lodGroups = new();

        /// <summary>Prefix of the module's log messages, e.g. "[EyeGaze]".</summary>
        protected abstract string LogTag { get; }

        /// <summary>What to change when a receiver mesh is too large to be sampled.</summary>
        protected virtual string SamplingAdvice => "Use smaller receiver meshes.";

        protected virtual void Awake()
        {
            // Encodes the depth and the instance id of the objects seen into a RenderTexture.
            _segmentedObjectDepthMaterial = new Material(Resources.Load<Shader>("Shaders/SegmentedObjectDepth"));
            _projectionShader = Resources.Load<ComputeShader>("Shaders/StdNormalDistributionProjection");
            _vertexProjectionShader = Resources.Load<ComputeShader>("Shaders/EyeGazeVertexProjection");
            _meshSampler = gameObject.AddComponent<MeshSampler>();
            _meshSampler.meshSamplingShader = Resources.Load<ComputeShader>("Shaders/MeshSampling");
        }

        // The shader and kernel projecting onto these sample points.
        private (ComputeShader Shader, string Kernel) ProjectionOf(HeatmapSamplePoints samplePoints) =>
            samplePoints == HeatmapSamplePoints.MeshVertices
                ? (_vertexProjectionShader, "project_eye_gaze_to_vertices")
                : (_projectionShader, "project_std_normal_distribution");

        /// <summary>Why this GPU cannot project a heatmap onto these sample points, for the user, or null: checked
        /// once the parameters are complete (see <see cref="IAnalysisParameters.MissingInput"/>).</summary>
        public string CheckProjectionSupport(HeatmapSamplePoints samplePoints)
        {
            var (projectionShader, kernel) = ProjectionOf(samplePoints);

            if (!SystemInfo.supportsComputeShaders || projectionShader == null || !projectionShader.HasKernel(kernel) ||
                !projectionShader.IsSupported(projectionShader.FindKernel(kernel)))
                return "This GPU can't run the heatmap projection (compute shader missing or unsupported).";
            return null;
        }

        /// <summary>
        /// Tells, in the result and the log, what its projection left out: receivers absent from the time range,
        /// children not looked up, meshes too large to sample, receivers projected on without heat, and no heat at all.
        /// </summary>
        /// <param name="noHeatAdvice">What to check when no receiver got heat.</param>
        protected void WarnOfSkipped(T result, int receiversCount, IReadOnlyCollection<Guid> neverResolved,
            int unresolvedChildLookups, string noHeatAdvice)
        {
            if (neverResolved.Count > 0)
            {
                Debug.LogWarning($"{LogTag} {neverResolved.Count} of {receiversCount} projection receivers never " +
                                 $"appeared in the time range and received nothing: {string.Join(", ", neverResolved)}");
                result.AddWarning($"{neverResolved.Count} of {receiversCount} receivers aren't in the scene during " +
                                  "this range and got no heat.");
            }

            if (unresolvedChildLookups > 0)
            {
                Debug.LogWarning($"{LogTag} {unresolvedChildLookups} receiver lookup(s) resolved to something that is " +
                                 "not a GameObject, so their children were skipped. The receiver identifiers are " +
                                 "probably transform, component or asset identifiers rather than GameObject ones.");
                result.AddWarning($"Children of {unresolvedChildLookups} receivers couldn't be included. Pick the " +
                                  "GameObjects, not their components.");
            }

            if (UnsampleableMeshes.Count > 0)
            {
                Debug.LogWarning($"{LogTag} {UnsampleableMeshes.Count} receiver mesh(es) could not be sampled and got " +
                                 "no heatmap. See the earlier warnings for which ones.");
                result.AddWarning($"{UnsampleableMeshes.Count} receivers were skipped: their mesh is too large to " +
                                  $"sample. {SamplingAdvice}");
            }

            foreach (var (name, reason) in _receiversWithoutHeat.Values)
                Debug.LogWarning($"{LogTag} Receiver '{name}' was projected on but got no heat: {reason}.");
            foreach (var (name, reason) in _receiversWithoutHeat.Values.Take(ReceiversWithoutHeatShown))
                result.AddWarning($"'{name}' got no heat: {reason}.");
            if (_receiversWithoutHeat.Count > ReceiversWithoutHeatShown)
                result.AddWarning($"{_receiversWithoutHeat.Count - ReceiversWithoutHeatShown} more receivers got " +
                                  "no heat, listed in the log.");

            if (!(result.MaxValue > 0))
                result.AddWarning($"No heat on any receiver. {noHeatAdvice}");
        }

        /// <summary>
        /// The replayed receivers of the generation, also their children with a renderer if asked, without duplicates.
        /// </summary>
        /// <param name="neverResolved">The receivers not replayed yet, of which those replayed now are removed.</param>
        /// <param name="unresolvedChildLookups">Incremented for each receiver whose children could not be looked up.
        /// </param>
        protected GameObject[] ResolveReceivers(IEnumerable<Guid> receiversIdentifiers, bool includeChildren,
            HashSet<Guid> neverResolved, ref int unresolvedChildLookups)
        {
            _receiverIds.Clear();
            _receiverIdSet.Clear();

            foreach (var receiversIdentifier in receiversIdentifiers)
            {
                var replayId = GenerationReplay.Context.GetReplayInstanceId(receiversIdentifier);
                if (!replayId.HasValue) continue;

                neverResolved.Remove(receiversIdentifier);

                if (_receiverIdSet.Add(replayId.Value))
                    _receiverIds.Add(replayId.Value);

                if (!includeChildren) continue;

                var go = GenerationReplay.Context.FindGameObjectByInstanceId(replayId.Value);

                // Identifiers of transforms, components and assets share the same map, so the id may not resolve
                // to a GameObject.
                if (go == null)
                {
                    unresolvedChildLookups++;
                    continue;
                }

                go.GetComponentsInChildren(_renderers);
                foreach (var childRenderer in _renderers)
                {
                    var goInstanceId = childRenderer.gameObject.GetInstanceID();
                    if (_receiverIdSet.Add(goInstanceId))
                        _receiverIds.Add(goInstanceId);
                }
            }

            var receivers = _receiverIds
                .Select(replayId => GenerationReplay.Context.FindGameObjectByInstanceId(replayId))
                .Where(t => t != null)
                .Select(t => t.gameObject)
                .ToArray();

            foreach (var go in receivers)
                GeneratingResult?.Receivers.Add(GenerationReplay.Context.GetRecordIdentifier(go.GetInstanceID()));

            return receivers;
        }

        /// <summary>
        /// Replays the frames holding [<paramref name="start"/>, <paramref name="end"/>] in
        /// <see cref="AnalysisModuleWithResults{T}.GenerationReplay"/>, and calls <paramref name="project"/> on the state
        /// of each frame held for some time in it, with the frame's timestamp and the nanoseconds it is held (see
        /// <see cref="HeldFrames"/>). The range's start holds the state of the last frame before it.
        /// </summary>
        protected IEnumerator ReplayHeldFrames(Record record, ulong start, ulong end, Action<ulong, ulong> project)
        {
            var timestamps = HeldFrames.Timestamps(record, start, end);
            var weights = HeldFrames.Weights(timestamps, start, end);
            var heldTotal = 0UL;

            yield return GenerationReplay.PlayThrough(timestamps, i =>
            {
                heldTotal += weights[i];
                if (weights[i] > 0)
                    project(timestamps[i], weights[i]);
                GenerationProgress = (float)i / timestamps.Count;
            });

            Debug.Log($"{LogTag} {timestamps.Count} frames held {heldTotal} ns of the {end - start} ns of " +
                      $"[{start}, {end}].");
        }

        /// <summary>
        /// Projects onto the receivers seen by <see cref="ProjectionCamera"/>, placed beforehand, into the values of
        /// <paramref name="result"/> on their meshes: the standard normal density around the projection's centre,
        /// over its value at the centre, for the time the state is held. A point at the centre for one second gets 1:
        /// the values are seconds of dwell at the centre.
        /// </summary>
        /// <param name="samplesPerSquareMeter">The density of sample points uniform over surfaces.</param>
        /// <param name="heldNanoseconds">How long the replay holds the state projected.</param>
        protected void Project(PlayerContext ctx, GameObject[] projectionReceiversGameObjects, T result,
            int projectionKernel, float samplesPerSquareMeter, ulong heldNanoseconds)
        {
            var projectionShader = ProjectionOf(result.SamplePoints).Shader;
            // In seconds, kept well-conditioned in float; over phi(0) = 1 / sqrt(2 pi).
            projectionShader.SetFloat(FrameWeightProperty, heldNanoseconds / 1e9f * Mathf.Sqrt(2 * Mathf.PI));

            // The depth of the receivers seen, each with its instance id, and of the terrains, whatever the render
            // pipeline.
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

            ObjectIdRenderer.Cull(_receiverRenderers, _lodGroups, ProjectionCamera.worldToCameraMatrix,
                ProjectionCamera.projectionMatrix, r => ObjectIdRenderer.IsDrawn(r, ProjectionCamera), _renderers);

            _segmentedObjectDepthMaterial.SetMatrix(ViewProperty, ProjectionCamera.worldToCameraMatrix);
            _segmentedObjectDepthMaterial.SetFloat(OrthographicProperty, ProjectionCamera.orthographic ? 1 : 0);
            _drawn.Clear();
            _drawn.AddRange(_renderers);
            foreach (var terrain in Terrain.activeTerrains)
            {
                if (ctx.ContainsScene(terrain.gameObject.scene) &&
                    ObjectIdRenderer.IsDrawn(terrain, ProjectionCamera.cullingMask))
                    _drawn.Add(terrain);
            }

            // The id's bits, as the projection reads them back; 0, no receiver's, for the terrains, as occluders.
            ObjectIdRenderer.Draw(ProjectionCamera.targetTexture, ProjectionCamera.worldToCameraMatrix,
                ProjectionCamera.projectionMatrix, _drawn,
                index => index < _renderers.Count
                    ? new Vector4(BitConverter.Int32BitsToSingle(_renderers[index].gameObject.GetInstanceID()), 0, 0, 0)
                    : Vector4.zero, _segmentedObjectDepthMaterial, 0);

            var planes = GeometryUtility.CalculateFrustumPlanes(ProjectionCamera);

            projectionShader.SetMatrix("view_mtx", ProjectionCamera.worldToCameraMatrix);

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

                    var meshValues = GetOrCreateMeshValues(ctx, r, mesh, result, samplesPerSquareMeter);

                    if (meshValues == null)
                        continue;

                    // Default (static MeshFilter): rest-pose buffer, model_mtx carries T/R/S.
                    var vertexBuffer = meshValues.VertexBuffer;
                    var vertexBufferStride = meshValues.VertexBufferStride;
                    var vertexBufferPositionOffset = meshValues.VertexBufferPositionOffset;
                    GraphicsBuffer bakedVertexBuffer = null;

                    // Skinned: bake the current pose so projection uses deformed positions.
                    // useScale:false keeps vertices unscaled so localToWorldMatrix applies scale exactly once.
                    if (smr != null)
                    {
                        if (SkippedSkinnedReceivers.Contains(go.GetInstanceID()))
                            continue;

                        bakedVertexBuffer = TryBakeSkinnedMesh(go, smr, meshValues, out vertexBufferPositionOffset);

                        if (bakedVertexBuffer == null)
                            continue;

                        vertexBuffer = bakedVertexBuffer;
                        vertexBufferStride = bakedVertexBuffer.stride;
                    }

                    projectionShader.SetInt("object_instance_id", go.GetInstanceID());
                    // The transform's matrix, not the renderer's: BakeMesh writes vertices in the transform's space,
                    // while a SkinnedMeshRenderer's localToWorldMatrix may follow its root bone.
                    projectionShader.SetMatrix("model_mtx", go.transform.localToWorldMatrix);
                    projectionShader.SetBuffer(projectionKernel, "vertex_buffer", vertexBuffer);
                    projectionShader.SetInt("vertex_buffer_stride", vertexBufferStride);
                    projectionShader.SetInt("vertex_buffer_position_offset", vertexBufferPositionOffset);
                    meshValues.Project(projectionShader, projectionKernel);

                    bakedVertexBuffer?.Release();
                }
            }

            result.NotifyValuesAdded();
        }

        /// <summary>
        /// Bakes the current pose of a skinned receiver. Returns null, and skips the receiver for the rest of the
        /// generation, when the pose cannot be baked or does not match the mesh of its values, so that one receiver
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

                if (baked.vertexCount == meshValues.NVertices)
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

            SkippedSkinnedReceivers.Add(go.GetInstanceID());
            Debug.LogWarning($"{LogTag} Skinned receiver '{go.name}' was skipped for the rest of the " +
                             $"generation: {reason}");
            return null;
        }

        private Mesh GetOrCreateBakedMesh(int instanceId)
        {
            if (_bakedMeshes.TryGetValue(instanceId, out var mesh))
                return mesh;

            var newMesh = new Mesh { name = $"{GetType().Name}BakedMesh_{instanceId}" };
            newMesh.MarkDynamic();
            newMesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            _bakedMeshes.Add(instanceId, newMesh);
            return newMesh;
        }

        private void DisposeBakedMeshes()
        {
            foreach (var mesh in _bakedMeshes.Values)
                if (mesh != null) Destroy(mesh);
            _bakedMeshes.Clear();
        }

        protected override void OnGenerationEnded(bool completed)
        {
            _receiversWithoutHeat.Clear();
            DisposeBakedMeshes();
        }

        private MeshHeatmapValues GetOrCreateMeshValues(PlayerContext ctx, Renderer r, Mesh mesh, T result,
            float samplesPerSquareMeter)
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

            if (UnsampleableMeshes.Contains(identifiers))
                return null;

            try
            {
                return result.ValuesOf(ctx, r, receiverMesh => result.SamplePoints == HeatmapSamplePoints.MeshVertices
                    ? MeshVertexValues.Of(receiverMesh)
                    : _meshSampler.Sample(receiverMesh, samplesPerSquareMeter, go.transform.lossyScale));
            }
            catch (MeshSamplingException e)
            {
                // Skipped for the rest of the generation so the other receivers still get their heatmap.
                UnsampleableMeshes.Add(identifiers);
                Debug.LogWarning($"{LogTag} Receiver '{go.name}' was skipped and gets no heatmap. " +
                                 $"{e.Message} {SamplingAdvice}");
                return null;
            }
        }

        /// <summary>Binds what the projection into <paramref name="result"/> shares over its frames.</summary>
        /// <returns>The kernel projecting into it.</returns>
        protected int PrepareProjectionShader(T result, float nSigmas)
        {
            var (projectionShader, kernel) = ProjectionOf(result.SamplePoints);
            var projectionKernel = projectionShader.FindKernel(kernel);
            projectionShader.SetFloat("n_sigmas", nSigmas);
            projectionShader.SetTexture(projectionKernel, "segmented_object_depth_texture",
                ProjectionCamera.targetTexture);
            projectionShader.SetMatrix("projection_mtx", ProjectionCamera.projectionMatrix);
            projectionShader.SetBool("is_projection_orthographic", ProjectionCamera.orthographic);
            // The vertex kernel tracks no minimum, and ignores it.
            result.BindRange(projectionShader, projectionKernel);
            return projectionKernel;
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            DisposeBakedMeshes();

            // The projection camera may already have been destroyed, the teardown order being undefined.
            if (ProjectionCamera == null || ProjectionCamera.targetTexture == null)
                return;

            ProjectionCamera.targetTexture.Release();
            ProjectionCamera.targetTexture = null;
        }
    }
}
