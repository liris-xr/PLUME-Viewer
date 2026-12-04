using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using PLUME.Sample.Unity;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;

namespace PLUME.Viewer.Analysis
{
    /// <summary>A heatmap on the meshes of its receivers, at its sample points, with the range of its values.</summary>
    public abstract class MeshHeatmapResult : AnalysisModuleResult, IDisposable
    {
        public HeatmapSamplePoints SamplePoints { get; }
        public ComputeBuffer MinValueBuffer { get; }
        public ComputeBuffer MaxValueBuffer { get; }

        /// <summary>
        /// The values on the mesh of each projection receiver. The key is the hash between the GameObject identifier
        /// and mesh identifier in the record.
        /// </summary>
        public readonly Dictionary<int, MeshHeatmapValues> MeshValues = new();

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

        public void Dispose()
        {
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
    public abstract class MeshHeatmapAnalysisModule<T> : AnalysisModuleWithResults<T> where T : MeshHeatmapResult
    {
        /**
         * Number of sigmas included in the projection. We take nSigma=4 to cover 99.99% of values.
         */
        public float nSigmas = 4;

        public float samplesPerSquareMeter = 1000;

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

        /**
         * Shaders used to display the values as an heatmap (from blue to red), at points over surfaces and at vertices.
         */
        public Shader samplesHeatmapShader;

        public Shader vertexHeatmapShader;

        public Shader defaultHeatmapShader;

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

        private Material _sampleHeatmapMaterial;
        private Material _vertexHeatmapMaterial;
        private Material _defaultHeatmapMaterial;
        private Material _segmentedObjectDepthMaterial;

        private T _visibleResult;

        private readonly Dictionary<MeshHeatmapValues, MaterialPropertyBlock[]> _cachedMeshValuesPropertyBlocks = new();

        private readonly Dictionary<int, MaterialPropertyBlock> _cachedSegmentedObjectsDepthPropertyBlocks = new();

        private readonly Dictionary<int, Mesh> _bakedMeshes = new();

        // Reused for every frame of a generation, and every LateUpdate.
        private readonly List<int> _receiverIds = new();
        private readonly HashSet<int> _receiverIdSet = new();
        private readonly HashSet<GameObject> _receivers = new();
        private readonly List<Renderer> _renderers = new();
        private readonly List<(Renderer Renderer, bool Enabled)> _rendererStates = new();
        private readonly List<Material> _materials = new();

        /// <summary>Prefix of the module's log messages, e.g. "[EyeGaze]".</summary>
        protected abstract string LogTag { get; }

        /// <summary>Folder of the exported results, in the record's analysis outputs.</summary>
        protected abstract string ExportFolder { get; }

        /// <summary>What to change when a receiver mesh is too large to be sampled.</summary>
        protected virtual string SamplingAdvice => "Use a smaller receiver mesh.";

        protected virtual void Awake()
        {
            _sampleHeatmapMaterial = new Material(samplesHeatmapShader);
            _vertexHeatmapMaterial = new Material(vertexHeatmapShader);
            _defaultHeatmapMaterial = new Material(defaultHeatmapShader);
            _segmentedObjectDepthMaterial = new Material(segmentedObjectDepthShader);
        }

        // The shader and kernel projecting onto these sample points, and the material showing their values.
        private (ComputeShader Shader, string Kernel, Material Material) ProjectionOf(
            HeatmapSamplePoints samplePoints) =>
            samplePoints == HeatmapSamplePoints.MeshVertices
                ? (vertexProjectionShader, "project_eye_gaze_to_vertices", _vertexHeatmapMaterial)
                : (projectionShader, "project_std_normal_distribution", _sampleHeatmapMaterial);

        /// <summary>Why a heatmap projected on receivers cannot be generated with these inputs, for the user, or null.
        /// </summary>
        protected string CheckProjectionInputs(Record record, ulong startTime, ulong endTime,
            IReadOnlyCollection<Guid> receivers, HeatmapSamplePoints samplePoints)
        {
            var (projectionShader, kernel, _) = ProjectionOf(samplePoints);

            if (record == null)
                return "No record is loaded.";
            if (endTime < startTime)
                return "The time range ends before it starts.";
            if (receivers == null || receivers.Count == 0)
                return "No projection receivers selected.";
            if (!SystemInfo.supportsComputeShaders || projectionShader == null || !projectionShader.HasKernel(kernel) ||
                !projectionShader.IsSupported(projectionShader.FindKernel(kernel)))
                return "The projection shader is missing, or not supported by this GPU.";
            return null;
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

            return _receiverIds
                .Select(replayId => GenerationContext.FindGameObjectByInstanceId(replayId))
                .Where(t => t != null)
                .Select(t => t.gameObject)
                .ToArray();
        }

        /// <summary>
        /// Projects onto the receivers seen by <see cref="ProjectionCamera"/>, placed beforehand, into the values of
        /// <paramref name="result"/> on their meshes.
        /// </summary>
        /// <param name="samplesPerSquareMeter">The density of sample points uniform over surfaces.</param>
        protected void Project(PlayerContext ctx, GameObject[] projectionReceiversGameObjects, T result,
            int projectionKernel, float samplesPerSquareMeter)
        {
            var projectionShader = ProjectionOf(result.SamplePoints).Shader;

            _receivers.Clear();
            _receivers.UnionWith(projectionReceiversGameObjects);
            _rendererStates.Clear();

            // Render object depth with an extra channel containing their instance ID
            ApplySegmentedObjectsDepthMaterials(projectionReceiversGameObjects);
            // Only render projection receivers
            foreach (var go in ctx.GetAllGameObjects())
            {
                if (!go.TryGetComponent<Renderer>(out var goRenderer)) continue;
                _rendererStates.Add((goRenderer, goRenderer.enabled));
                goRenderer.enabled = goRenderer.enabled && _receivers.Contains(go);
            }

            ProjectionCamera.Render();

            foreach (var (goRenderer, wasEnabled) in _rendererStates)
                goRenderer.enabled = wasEnabled;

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

            // The partial heatmap is discarded, and the record's materials shown again.
            if (_visibleResult == PendingResult)
                SetVisibleResult(null);

            foreach (var meshValues in PendingResult.MeshValues.Values)
                _cachedMeshValuesPropertyBlocks.Remove(meshValues);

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
            var (projectionShader, kernel, _) = ProjectionOf(result.SamplePoints);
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

        private void LateUpdate()
        {
            var activeContext = PlayerContext.GetActiveContext();

            if (activeContext == null)
                return;

            if (_visibleResult != null)
            {
                ApplyHeatmapMaterials(activeContext);
            }
        }

        private void ApplySegmentedObjectsDepthMaterials(IEnumerable<GameObject> projectionReceivers)
        {
            foreach (var go in projectionReceivers)
            {
                if (!go.TryGetComponent<Renderer>(out var goRenderer))
                {
                    continue;
                }

                goRenderer.GetSharedMaterials(_materials);
                var nSharedMaterials = _materials.Count;
                for (var materialIdx = 0; materialIdx < nSharedMaterials; ++materialIdx)
                    _materials[materialIdx] = _segmentedObjectDepthMaterial;
                goRenderer.SetSharedMaterials(_materials);
                var propertyBlock = GetOrCreateSegmentedObjectsDepthPropertyBlock(go);
                goRenderer.SetPropertyBlock(propertyBlock);
                // Per-material blocks (set by the heatmap display) take precedence over the renderer one.
                for (var materialIdx = 0; materialIdx < nSharedMaterials; ++materialIdx)
                    goRenderer.SetPropertyBlock(propertyBlock, materialIdx);
            }
        }

        private MaterialPropertyBlock GetOrCreateSegmentedObjectsDepthPropertyBlock(GameObject go)
        {
            if (_cachedSegmentedObjectsDepthPropertyBlocks.TryGetValue(go.GetInstanceID(), out var propertyBlock))
            {
                return propertyBlock;
            }

            var objectInstanceID = Shader.PropertyToID("object_instance_id");
            var newPropertyBlock = new MaterialPropertyBlock();
            newPropertyBlock.SetInteger(objectInstanceID, go.GetInstanceID());
            _cachedSegmentedObjectsDepthPropertyBlocks.Add(go.GetInstanceID(), newPropertyBlock);
            return newPropertyBlock;
        }

        private void ApplyHeatmapMaterials(PlayerContext ctx)
        {
            var gameObjects = ctx.GetAllGameObjects();
            var heatmapMaterial = ProjectionOf(_visibleResult.SamplePoints).Material;

            foreach (var go in gameObjects)
            {
                if (go.TryGetComponent<Terrain>(out var terrain))
                {
                    // Disable trees and grass
                    terrain.treeDistance = 0;
                    terrain.detailObjectDensity = 0;
                    terrain.materialTemplate = _defaultHeatmapMaterial;
                }

                if (go.TryGetComponent<Graphic>(out var graphic))
                {
                    graphic.enabled = false;
                }

                if (!go.TryGetComponent<Renderer>(out var goRenderer))
                {
                    continue;
                }

                goRenderer.GetSharedMaterials(_materials);
                var nSharedMaterials = _materials.Count;
                goRenderer.SetPropertyBlock(null);
                for (var materialIdx = 0; materialIdx < nSharedMaterials; ++materialIdx)
                    goRenderer.SetPropertyBlock(null, materialIdx);

                var propertyBlocks = FindMeshValuesPropertyBlocks(ctx, go);

                // One block per material: each submesh is drawn separately and needs its own triangle offset.
                // Materials beyond the submesh count draw the last submesh again, as Unity does. Submeshes that were
                // not sampled (not triangles) keep the default heatmap material.
                for (var materialIdx = 0; materialIdx < nSharedMaterials; ++materialIdx)
                {
                    var block = propertyBlocks?[Mathf.Min(materialIdx, propertyBlocks.Length - 1)];
                    _materials[materialIdx] = block != null ? heatmapMaterial : _defaultHeatmapMaterial;

                    if (block != null)
                        goRenderer.SetPropertyBlock(block, materialIdx);
                }

                goRenderer.SetSharedMaterials(_materials);
            }
        }

        // The blocks of the visible result for the mesh of the GameObject, null if it has none.
        private MaterialPropertyBlock[] FindMeshValuesPropertyBlocks(PlayerContext ctx, GameObject go)
        {
            Mesh mesh = null;

            if (go.TryGetComponent<MeshFilter>(out var meshFilter))
            {
                mesh = meshFilter.sharedMesh;
            }
            else if (go.TryGetComponent<SkinnedMeshRenderer>(out var skinnedMeshRenderer))
            {
                mesh = skinnedMeshRenderer.sharedMesh;
            }

            if (mesh == null || mesh.vertexCount == 0)
                return null;

            var gameObjectIdentifier = ctx.GetRecordIdentifier(go.GetInstanceID());
            var meshRecordIdentifier = ctx.GetRecordIdentifier(mesh.GetInstanceID());

            if (gameObjectIdentifier == Guid.Empty || meshRecordIdentifier == Guid.Empty)
                return null;

            var meshValuesHash = HashCode.Combine(gameObjectIdentifier, meshRecordIdentifier);

            if (!_visibleResult.MeshValues.TryGetValue(meshValuesHash, out var meshValues))
                return null;

            if (!_cachedMeshValuesPropertyBlocks.TryGetValue(meshValues, out var propertyBlocks))
            {
                propertyBlocks = meshValues.CreatePropertyBlocks(mesh, _visibleResult);
                _cachedMeshValuesPropertyBlocks.Add(meshValues, propertyBlocks);
            }

            return propertyBlocks;
        }

        public override void RemoveResult(T result)
        {
            base.RemoveResult(result);

            if (result == _visibleResult)
            {
                foreach (var meshValues in result.MeshValues.Values)
                {
                    _cachedMeshValuesPropertyBlocks.Remove(meshValues);
                }

                SetVisibleResult(null);
            }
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

        public override IEnumerable<T> VisibleResults =>
            _visibleResult == null ? Array.Empty<T>() : new[] { _visibleResult };

        public override void ShowResult(T result)
        {
            SetVisibleResult(result);
        }

        public void SetVisibleResult(T result)
        {
            var prevVisibleResult = _visibleResult;

            _visibleResult = result;

            // Switch to the heatmap-friendly pipeline (URP/built-in) while a result is generating/visible, restore on hide.
            if (result != null && prevVisibleResult == null)
            {
                if (HeatmapPipelineSwitcher.Instance != null)
                    HeatmapPipelineSwitcher.Instance.Acquire();
            }
            else if (result == null && prevVisibleResult != null)
            {
                HeatmapMaterials.RestoreRecordMaterials(player.GetMainPlayerContext(), player);

                if (HeatmapPipelineSwitcher.Instance != null)
                    HeatmapPipelineSwitcher.Instance.Release();
            }
        }

        public T GetVisibleResult()
        {
            return _visibleResult;
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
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

        public override void Dispose()
        {
            foreach (var result in GetResults())
            {
                result.Dispose();
            }
        }
    }

    public static class HeatmapMaterials
    {
        /// <summary>
        /// Gives the replayed objects of <paramref name="ctx"/> back the materials and UI graphics a heatmap replaced,
        /// by replaying the renderer and terrain samples up to the current time.
        /// </summary>
        public static void RestoreRecordMaterials(PlayerContext ctx, Player.Player player)
        {
            foreach (var go in ctx.GetAllGameObjects())
            {
                if (go.TryGetComponent<Graphic>(out var graphic))
                {
                    graphic.enabled = true;
                }

                if (!go.TryGetComponent<Renderer>(out var goRenderer))
                    continue;
                // Per-material blocks would otherwise outlive the heatmap and override other modules' blocks.
                for (var materialIdx = 0; materialIdx < goRenderer.sharedMaterials.Length; ++materialIdx)
                    goRenderer.SetPropertyBlock(null, materialIdx);
                goRenderer.SetPropertyBlock(null);
                goRenderer.SetSharedMaterials(new List<Material>());
            }

            var frames = player.Record.FramesToReplayUntil(player.GetCurrentPlayTimeInNanoseconds());
            foreach (var frame in frames)
            {
                foreach (var sample in frame.Data)
                {
                    if (sample.Payload is not (TerrainUpdate or RendererUpdate))
                        continue;

                    foreach (var playerModule in player.PlayerModules)
                    {
                        playerModule.PlaySample(ctx, sample);
                    }
                }
            }
        }
    }
}
