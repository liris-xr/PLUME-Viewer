using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace PLUME.Viewer.Analysis
{
    /// <summary>A heatmap on the meshes of its receivers, at its sample points, with the range of its values.</summary>
    public abstract class MeshHeatmapResult : AnalysisModuleResult, IDisposable, IHeatmapResult, IViewportResult
    {
        public float Opacity { get; set; } = 1;
        // shortcut: no per-viewport display yet: the show button of its panel shows it in every viewport. Drawn per
        // viewport once the rendering design is settled.
        public IViewportDisplay CreateDisplay() => null;


        public HeatmapSamplePoints SamplePoints { get; }
        public ComputeBuffer MinValueBuffer { get; }
        public ComputeBuffer MaxValueBuffer { get; }

        /// <summary>
        /// The values on the mesh of each projection receiver. The key is the hash between the GameObject identifier
        /// and mesh identifier in the record.
        /// </summary>
        public readonly Dictionary<int, MeshHeatmapValues> MeshValues = new();

        /// <summary>The record identifiers of the receivers' GameObjects, also those that got no values.</summary>
        public readonly HashSet<Guid> Receivers = new();

        private static readonly int MinValueProperty = Shader.PropertyToID("samples_min_value");
        private static readonly int MaxValueProperty = Shader.PropertyToID("samples_max_value");
        private static readonly int ColormapProperty = Shader.PropertyToID("_PlumeHeatmapColormap");
        private static readonly int LowestColorProperty = Shader.PropertyToID("_PlumeHeatmapLowestColor");

        // The material of each submesh with values, and of the receivers without, under (null, 0).
        private readonly Dictionary<(MeshHeatmapValues Values, int SubMesh), Material> _materials = new();

        // Of the objects that are not receivers, shared by all of them.
        private Material _lowestMaterial;

        private Vector2 _range;
        private Colormap? _colormap;
        private Texture _colormapTexture;
        private int _rangeReadsPending;

        protected MeshHeatmapResult(HeatmapSamplePoints samplePoints)
        {
            SamplePoints = samplePoints;
            MinValueBuffer = new ComputeBuffer(1, Marshal.SizeOf(typeof(uint)));
            MaxValueBuffer = new ComputeBuffer(1, Marshal.SizeOf(typeof(uint)));
            MinValueBuffer.SetData(new[] { uint.MaxValue });
            MaxValueBuffer.SetData(new[] { uint.MinValue });
        }

        public float MinValue
        {
            get
            {
                var samplesMinValueArr = new uint[1];
                MinValueBuffer.GetData(samplesMinValueArr);
                return BitConverter.ToSingle(BitConverter.GetBytes(samplesMinValueArr[0]));
            }
        }

        public float MaxValue
        {
            get
            {
                var samplesMaxValueArr = new uint[1];
                MaxValueBuffer.GetData(samplesMaxValueArr);
                return BitConverter.ToSingle(BitConverter.GetBytes(samplesMaxValueArr[0]));
            }
        }

        /// <summary>
        /// The range of the values the colors span, read a few frames late (a synchronous read stalls the frame), and
        /// again while asked for, e.g. as a generation adds values. From 0 at vertices, whose projection tracks no
        /// minimum.
        /// </summary>
        public Vector2 Range
        {
            get
            {
                if (_rangeReadsPending == 0)
                {
                    _rangeReadsPending = 2;
                    AsyncGPUReadback.Request(MinValueBuffer, request => OnRangeRead(request, 0));
                    AsyncGPUReadback.Request(MaxValueBuffer, request => OnRangeRead(request, 1));
                }

                return _range;
            }
        }

        private void OnRangeRead(AsyncGPUReadbackRequest request, int end)
        {
            _rangeReadsPending--;
            if (request.hasError)
                return;

            var value = request.GetData<float>()[0];
            // NaN, from the cleared bits, until a value is projected.
            _range[end] = float.IsNaN(value) || end == 0 && SamplePoints == HeatmapSamplePoints.MeshVertices
                ? 0
                : value;
        }

        /// <summary>The values of the mesh of a replayed receiver, null if it has none.</summary>
        public MeshHeatmapValues ValuesOf(PlayerContext ctx, Renderer r)
        {
            var mesh = r switch
            {
                SkinnedMeshRenderer smr => smr.sharedMesh,
                _ => r.TryGetComponent<MeshFilter>(out var meshFilter) ? meshFilter.sharedMesh : null
            };

            if (mesh == null)
                return null;

            var gameObjectIdentifier = ctx.GetRecordIdentifier(r.gameObject.GetInstanceID());
            var meshIdentifier = ctx.GetRecordIdentifier(mesh.GetInstanceID());

            if (gameObjectIdentifier == Guid.Empty || meshIdentifier == Guid.Empty)
                return null;

            // As the generation keys them.
            return MeshValues.GetValueOrDefault(HashCode.Combine(gameObjectIdentifier, meshIdentifier));
        }

        /// <summary>The color map of the values, from the lowest one's color.</summary>
        public Colormap Colormap
        {
            set
            {
                if (_colormap == value)
                    return;

                _colormap = value;
                _colormapTexture = ColormapField.Texture(value);
                foreach (var material in _materials.Values)
                    material.SetTexture(ColormapProperty, _colormapTexture);
                if (_lowestMaterial != null)
                    _lowestMaterial.SetColor(LowestColorProperty, ColormapField.LowestColor(value));
            }
        }

        /// <summary>The material of the objects that are not receivers, as if they got no value: in the lowest color.
        /// </summary>
        public Material LowestMaterial
        {
            get
            {
                if (_lowestMaterial != null)
                    return _lowestMaterial;

                _lowestMaterial = new Material(Resources.Load<Shader>("Shaders/HeatmapLowest"))
                    { hideFlags = HideFlags.HideAndDontSave };
                if (_colormap is { } colormap)
                    _lowestMaterial.SetColor(LowestColorProperty, ColormapField.LowestColor(colormap));
                return _lowestMaterial;
            }
        }

        /// <summary>
        /// The material showing <paramref name="values"/> on a submesh, in the minimum color when the submesh has none
        /// or <paramref name="values"/> is null.
        /// </summary>
        public Material MaterialOf(MeshHeatmapValues values, int subMesh)
        {
            var key = (values, values == null ? 0 : subMesh);

            if (_materials.TryGetValue(key, out var material))
                return material;

            material = new Material(Resources.Load<Shader>("Shaders/MeshHeatmap"))
                { hideFlags = HideFlags.HideAndDontSave };
            values?.SetValues(material, subMesh);
            material.SetBuffer(MinValueProperty, MinValueBuffer);
            material.SetBuffer(MaxValueProperty, MaxValueBuffer);
            material.SetTexture(ColormapProperty, _colormapTexture);

            _materials.Add(key, material);
            return material;
        }

        public void Dispose()
        {
            foreach (var material in _materials.Values)
                UnityEngine.Object.Destroy(material);
            _materials.Clear();
            UnityEngine.Object.Destroy(_lowestMaterial);

            foreach (var meshValues in MeshValues.Values)
            {
                meshValues.Dispose();
            }

            MinValueBuffer.Release();
            MaxValueBuffer.Release();
        }

        public override void Save(Stream outputStream)
        {
            throw new NotImplementedException();
        }

        public override void Load(Stream inputStream)
        {
            throw new NotImplementedException();
        }
    }

    /// <summary>
    /// A heatmap projected from a point of view (e.g. a position or the eye gaze) onto the meshes of the receivers it
    /// sees, frame after frame: the projection, the display and the export the analyses of these heatmaps share, at
    /// whichever sample points.
    /// </summary>
    public abstract class MeshHeatmapAnalysisModule<T> : AnalysisModuleWithResults<T>, IHeatmapLegend
        where T : MeshHeatmapResult
    {
        public Colormap Colormap { get; set; } = Colormap.Turbo;

        /**
         * Number of sigmas included in the projection. We take nSigma=4 to cover 99.99% of values.
         */
        public float nSigmas = 4;

        public float samplesPerSquareMeter = 1000;

        private static readonly int ViewProperty = Shader.PropertyToID("_PlumeView");
        private static readonly int FrameWeightProperty = Shader.PropertyToID("frame_weight");
        private static readonly int OrthographicProperty = Shader.PropertyToID("_PlumeOrthographic");

        /**
         * Shader used to encode the object's depth and instance id into a RenderTexture.
         */
        public Shader segmentedObjectDepthShader;

        public int segmentedObjectDepthTextureResolution = 512;

        /**
         * The standard normal distribution projection shaders, onto points over surfaces and onto mesh vertices.
         */
        public ComputeShader projectionShader;

        public ComputeShader vertexProjectionShader;

        public MeshSampler meshSampler;

        protected PlayerContext GenerationContext;

        /// <summary>The result being generated, until it is handed over: discarded if the generation does not finish.
        /// </summary>
        protected T PendingResult;

        // Its own: the modules keep state that the main replay must not share.
        protected PlayerModule[] GenerationPlayerModules;

        /// <summary>Renders the receivers seen from the point of view projected from, see <see cref="Project"/>.
        /// </summary>
        protected Camera ProjectionCamera;

        // Sampler result hashes of meshes the sampler rejected during the current generation.
        protected readonly HashSet<int> UnsampleableMeshes = new();
        protected readonly HashSet<int> SkippedSkinnedReceivers = new();

        private Material _segmentedObjectDepthMaterial;

        private T _visibleResult;

        private readonly Dictionary<int, Mesh> _bakedMeshes = new();

        // Reused for every frame of a generation, and every LateUpdate.
        private readonly List<int> _receiverIds = new();
        private readonly HashSet<int> _receiverIdSet = new();
        private readonly List<Renderer> _renderers = new();
        private readonly List<Component> _drawn = new();
        private readonly List<Renderer> _receiverRenderers = new();
        private readonly HashSet<LODGroup> _lodGroups = new();
        private readonly List<Material> _materials = new();

        /// <summary>What the heatmap shows, in its legend, e.g. "Eye gaze".</summary>
        protected abstract string LegendName { get; }

        /// <summary>Prefix of the module's log messages, e.g. "[EyeGaze]".</summary>
        protected abstract string LogTag { get; }

        /// <summary>Folder of the exported results, in the record's analysis outputs.</summary>
        protected abstract string ExportFolder { get; }

        /// <summary>What to change when a receiver mesh is too large to be sampled.</summary>
        protected virtual string SamplingAdvice => "Use smaller receiver meshes.";

        protected virtual void Awake()
        {
            _segmentedObjectDepthMaterial = new Material(segmentedObjectDepthShader);
        }

        // The shader and kernel projecting onto these sample points.
        private (ComputeShader Shader, string Kernel) ProjectionOf(HeatmapSamplePoints samplePoints) =>
            samplePoints == HeatmapSamplePoints.MeshVertices
                ? (vertexProjectionShader, "project_eye_gaze_to_vertices")
                : (projectionShader, "project_std_normal_distribution");

        /// <summary>Why a heatmap projected on receivers cannot be generated with these inputs, for the user, or null.
        /// </summary>
        public string CheckProjectionInputs(Record record, ulong startTime, ulong endTime,
            IReadOnlyCollection<Guid> receivers, HeatmapSamplePoints samplePoints)
        {
            var (projectionShader, kernel) = ProjectionOf(samplePoints);

            if (record == null)
                return "Open a record to generate.";
            if (endTime < startTime)
                return "The time range ends before it starts. Move the end after the start.";
            if (receivers == null || receivers.Count == 0)
                return "Add at least one receiver to generate.";
            if (!SystemInfo.supportsComputeShaders || projectionShader == null || !projectionShader.HasKernel(kernel) ||
                !projectionShader.IsSupported(projectionShader.FindKernel(kernel)))
                return "This GPU can't run the heatmap projection (compute shader missing or unsupported).";
            return null;
        }

        /// <summary>
        /// Tells, in the result and the log, what its projection left out: receivers absent from the time range,
        /// children not looked up, meshes too large to sample, and no heat at all.
        /// </summary>
        /// <param name="noHeatAdvice">What to check when no receiver got heat.</param>
        protected void WarnOfSkipped(T result, int receiversCount, IReadOnlyCollection<Guid> neverResolved,
            int unresolvedChildLookups, string noHeatAdvice)
        {
            if (neverResolved.Count > 0)
            {
                Debug.LogWarning($"{LogTag} {neverResolved.Count} of {receiversCount} projection receivers never " +
                                 $"appeared in the time range and received nothing: {string.Join(", ", neverResolved)}");
                result.Warnings.Add($"{neverResolved.Count} of {receiversCount} receivers aren't in the scene during " +
                                    "this range and got no heat.");
            }

            if (unresolvedChildLookups > 0)
            {
                Debug.LogWarning($"{LogTag} {unresolvedChildLookups} receiver lookup(s) resolved to something that is " +
                                 "not a GameObject, so their children were skipped. The receiver identifiers are " +
                                 "probably transform, component or asset identifiers rather than GameObject ones.");
                result.Warnings.Add($"Children of {unresolvedChildLookups} receivers couldn't be included. Pick the " +
                                    "GameObjects, not their components.");
            }

            if (UnsampleableMeshes.Count > 0)
            {
                Debug.LogWarning($"{LogTag} {UnsampleableMeshes.Count} receiver mesh(es) could not be sampled and got " +
                                 "no heatmap. See the earlier warnings for which ones.");
                result.Warnings.Add($"{UnsampleableMeshes.Count} receivers were skipped: their mesh is too large to " +
                                    $"sample. {SamplingAdvice}");
            }

            if (!(result.MaxValue > 0))
                result.Warnings.Add($"No heat on any receiver. {noHeatAdvice}");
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
                var replayId = GenerationContext.GetReplayInstanceId(receiversIdentifier);
                if (!replayId.HasValue) continue;

                neverResolved.Remove(receiversIdentifier);

                if (_receiverIdSet.Add(replayId.Value))
                    _receiverIds.Add(replayId.Value);

                if (!includeChildren) continue;

                var go = GenerationContext.FindGameObjectByInstanceId(replayId.Value);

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
                .Select(replayId => GenerationContext.FindGameObjectByInstanceId(replayId))
                .Where(t => t != null)
                .Select(t => t.gameObject)
                .ToArray();

            foreach (var go in receivers)
                PendingResult?.Receivers.Add(GenerationContext.GetRecordIdentifier(go.GetInstanceID()));

            return receivers;
        }

        /// <summary>
        /// Replays the frames holding [<paramref name="start"/>, <paramref name="end"/>] in
        /// <see cref="GenerationContext"/>, and calls <paramref name="project"/> on the state of each frame held for
        /// some time in it, with the frame's timestamp and the nanoseconds it is held (see <see cref="HeldFrames"/>). The
        /// range's start holds the state of the last frame before it.
        /// </summary>
        protected IEnumerator ReplayHeldFrames(Record record, ulong start, ulong end, Action<ulong, ulong> project)
        {
            var replayedBefore = record.FramesToReplayBefore(start);
            yield return PLUME.Sample.FrameSampleExtensions.WaitUntilDecoded(replayedBefore);
            GenerationContext.PlayFrames(GenerationPlayerModules, replayedBefore);

            var frames = record.Frames.GetInTimeRange(start, end);
            var timestamps = HeldFrames.Timestamps(record, start, end);
            var weights = HeldFrames.Weights(timestamps, start, end);
            // The frame before the range, already replayed, then those in it.
            var heldBefore = timestamps.Count - frames.Count;

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var lastYieldTime = stopwatch.ElapsedMilliseconds;
            var heldTotal = 0UL;

            for (var i = 0; i < timestamps.Count; i++)
            {
                if (i >= heldBefore)
                {
                    var frame = frames[i - heldBefore];

                    // Yields every 33 ms not to freeze the viewer.
                    if (stopwatch.ElapsedMilliseconds - lastYieldTime > 33)
                    {
                        lastYieldTime = stopwatch.ElapsedMilliseconds;
                        yield return null;
                    }

                    while (!frame.IsDecoded())
                        yield return null;

                    GenerationContext.PlayFrame(GenerationPlayerModules, frame);
                }

                heldTotal += weights[i];
                if (weights[i] > 0)
                    project(timestamps[i], weights[i]);
                GenerationProgress = (float)i / timestamps.Count;
            }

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

                    if (mesh == null || mesh.vertexBufferCount == 0)
                        continue;

                    var meshValues = GetOrCreateMeshValues(ctx, go, mesh, result, samplesPerSquareMeter);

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
            if (GenerationContext != null)
            {
                PlayerContext.Destroy(GenerationContext, GenerationPlayerModules);
                GenerationContext = null;
            }

            DisposeBakedMeshes();

            if (PendingResult == null)
                return;

            // The partial heatmap is discarded.
            if (_visibleResult == PendingResult)
                SetVisibleResult(null);

            PendingResult.Dispose();
            PendingResult = null;
        }

        private MeshHeatmapValues GetOrCreateMeshValues(PlayerContext ctx, GameObject go, Mesh mesh, T result,
            float samplesPerSquareMeter)
        {
            var gameObjectIdentifier = ctx.GetRecordIdentifier(go.GetInstanceID());
            var meshIdentifier = ctx.GetRecordIdentifier(mesh.GetInstanceID());

            if (gameObjectIdentifier == Guid.Empty || meshIdentifier == Guid.Empty)
                return null;

            // Two GameObjects might have the same sharedMesh. We add the gameObjectIdentifier as a discriminator.
            var meshValuesHash = HashCode.Combine(gameObjectIdentifier, meshIdentifier);

            if (result.MeshValues.TryGetValue(meshValuesHash, out var existingMeshValues))
                return existingMeshValues;

            if (UnsampleableMeshes.Contains(meshValuesHash))
                return null;

            MeshHeatmapValues meshValues;

            try
            {
                meshValues = result.SamplePoints == HeatmapSamplePoints.MeshVertices
                    ? MeshVertexValues.Of(mesh)
                    : meshSampler.Sample(mesh, samplesPerSquareMeter, go.transform.lossyScale);
            }
            catch (MeshSamplingException e)
            {
                // Skipped for the rest of the generation so the other receivers still get their heatmap.
                UnsampleableMeshes.Add(meshValuesHash);
                Debug.LogWarning($"{LogTag} Receiver '{go.name}' was skipped and gets no heatmap. " +
                                 $"{e.Message} {SamplingAdvice}");
                return null;
            }

            meshValues.Name = go.name + "_" + (uint)meshValuesHash;
            result.MeshValues.Add(meshValuesHash, meshValues);
            return meshValues;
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
            projectionShader.SetBuffer(projectionKernel, "samples_min_value", result.MinValueBuffer);
            projectionShader.SetBuffer(projectionKernel, "samples_max_value", result.MaxValueBuffer);
            return projectionKernel;
        }

        /// <summary>Removes a result, and releases it.</summary>
        public override void RemoveResult(T result)
        {
            base.RemoveResult(result);

            if (result == _visibleResult)
                SetVisibleResult(null);

            result.Dispose();
        }

        /// <summary>Writes the values on each mesh of the result as a point cloud, in an ASCII PLY file.</summary>
        public void ExportResult(T result)
        {
            var resultIdx = GetResultIndex(result);
            var outputDir = $"Outputs/{player.Record.ToSafeString()}/Analysis/{ExportFolder}/{resultIdx}";

            if (!Directory.Exists(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            foreach (var (hash, meshValues) in result.MeshValues)
            {
                var filePath = $"{outputDir}/heatmap_{meshValues.Name ?? ((uint)hash).ToString()}.ply";
                var points = meshValues.ReadPoints();

                using (var w = File.CreateText(filePath))
                {
                    // Write PLY file header for a point cloud
                    w.WriteLine("ply");
                    w.WriteLine("format ascii 1.0");
                    w.WriteLine("element vertex " + points.Length);
                    w.WriteLine("property float x");
                    w.WriteLine("property float y");
                    w.WriteLine("property float z");
                    w.WriteLine("property float value");
                    w.WriteLine("end_header");

                    // The numbers have a dot whatever the culture.
                    foreach (var (position, value) in points)
                        w.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0} {1} {2} {3}", position.x,
                            position.y, position.z, value));
                }

                Debug.Log("PLY file exported to " + Path.GetFullPath(filePath));
            }
        }

        public override void HideResults()
        {
            SetVisibleResult(null);
        }

        /// <summary>The values are seconds of dwell at the projection's centre, see <see cref="Project"/>.</summary>
        public bool TryGetLegend(out string name, out Texture2D gradient, out Vector2 range, out string unit)
        {
            name = LegendName;
            gradient = ColormapField.Texture(Colormap);
            range = _visibleResult?.Range ?? Vector2.zero;
            unit = "s";
            return _visibleResult != null;
        }

        public override IEnumerable<T> VisibleResults =>
            _visibleResult == null ? Array.Empty<T>() : new[] { _visibleResult };

        public override void ShowResult(T result)
        {
            SetVisibleResult(result);
        }

        public void SetVisibleResult(T result)
        {
            if (_visibleResult != null)
                HeatmapMaterials.Restore();

            _visibleResult = result;

            // Before any of its materials is made, whichever path shows it (a generation or the show button).
            if (result != null)
                result.Colormap = Colormap;
        }

        // Whenever the receivers may appear, get values or be given their recorded materials again by the replay.
        // The other objects are drawn as receivers without values, for the receivers to stand out from them. The
        // replay shown is the generation's while it runs.
        private void LateUpdate()
        {
            var ctx = PlayerContext.GetActiveContext();

            if (_visibleResult == null || ctx == null)
                return;

            HeatmapMaterials.Show(_visibleResult.Opacity);
            _visibleResult.Colormap = Colormap;

            if (HeatmapMaterials.IsSwappedFor(ctx, _visibleResult, _visibleResult.MeshValues.Count))
                return;

            var lowest = _visibleResult.LowestMaterial;
            foreach (var go in ctx.GetAllGameObjects())
            {
                if (go.TryGetComponent<Terrain>(out var terrain))
                    HeatmapMaterials.Swap(terrain, lowest);

                if (!go.TryGetComponent<Renderer>(out var r))
                    continue;

                r.GetSharedMaterials(_materials);
                for (var slot = 0; slot < _materials.Count; slot++)
                    _materials[slot] = lowest;

                HeatmapMaterials.Swap(r, _materials);
            }

            // Their own materials, in place of the lowest one.

            foreach (var receiver in _visibleResult.Receivers)
            {
                var replayId = ctx.GetReplayInstanceId(receiver);
                var go = replayId.HasValue ? ctx.FindGameObjectByInstanceId(replayId.Value) : null;

                if (go == null || !go.TryGetComponent<Renderer>(out var r))
                    continue;

                // One material per submesh, as the renderer draws them.
                var values = _visibleResult.ValuesOf(ctx, r);
                r.GetSharedMaterials(_materials);
                for (var subMesh = 0; subMesh < _materials.Count; subMesh++)
                    _materials[subMesh] = _visibleResult.MaterialOf(values, subMesh);

                HeatmapMaterials.Swap(r, _materials);
            }
        }

        public T GetVisibleResult()
        {
            return _visibleResult;
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            SetVisibleResult(null);
            DisposeBakedMeshes();

            foreach (var result in GetResults())
            {
                result.Dispose();
            }

            // The projection camera may live on another GameObject, which may already have been destroyed since
            // teardown order across GameObjects is undefined.
            if (ProjectionCamera == null || ProjectionCamera.targetTexture == null)
                return;

            ProjectionCamera.targetTexture.Release();
            ProjectionCamera.targetTexture = null;
        }
    }
}
