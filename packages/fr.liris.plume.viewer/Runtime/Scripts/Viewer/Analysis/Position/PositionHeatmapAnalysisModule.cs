using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using PLUME.Sample;
using PLUME.Sample.Unity;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;

namespace PLUME.Viewer.Analysis.Position
{
    public class PositionHeatmapAnalysisModule : AnalysisModuleWithResults<PositionHeatmapAnalysisResult>, IDisposable
    {
        /**
         * Radius that will match the nSigmas.
         * For nSigmas=4 this means that approximately 99.99% of the projected values will land in the radius around the position.
         */
        public float radius = 0.5f;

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
         * The standard normal distribution projection shader
         */
        public ComputeShader projectionShader;

        /**
         * Shader used to display the samples values as an heatmap (from blue to red).
         */
        public Shader samplesHeatmapShader;

        public Shader defaultHeatmapShader;

        public Player.Player player;

        public MeshSampler meshSampler;

        private PlayerContext _generationContext;

        // Its own: the modules keep state that the main replay must not share.
        private PlayerModule[] _playerModules;
        public bool IsGenerating { get; private set; }
        public float GenerationProgress { get; private set; }

        private Camera _projectionCamera;

        private Material _sampleHeatmapMaterial;
        private Material _defaultHeatmapMaterial;
        private Material _segmentedObjectDepthMaterial;

        private PositionHeatmapAnalysisResult _visibleResult;

        private readonly Dictionary<MeshSamplerResult, MaterialPropertyBlock[]> _cachedMeshSamplerResultPropertyBlocks =
            new();

        private readonly Dictionary<int, MaterialPropertyBlock> _cachedSegmentedObjectsDepthPropertyBlocks = new();

        private readonly Dictionary<int, Mesh> _bakedMeshes = new();

        // Sampler result hashes of meshes the sampler rejected during the current generation.
        private readonly HashSet<int> _unsampleableMeshes = new();
        private readonly HashSet<int> _skippedSkinnedReceivers = new();

        // Reused for every frame of a generation, and every LateUpdate.
        private readonly List<int> _receiverIds = new();
        private readonly HashSet<int> _receiverIdSet = new();
        private readonly HashSet<GameObject> _receivers = new();
        private readonly List<Renderer> _renderers = new();
        private readonly List<(Renderer Renderer, bool Enabled)> _rendererStates = new();
        private readonly List<Material> _materials = new();

        private void Awake()
        {
            SetupProjectionCamera(segmentedObjectDepthTextureResolution, radius * 2, 0.3f, 1000.0f);
            _sampleHeatmapMaterial = new Material(samplesHeatmapShader);
            _defaultHeatmapMaterial = new Material(defaultHeatmapShader);
            _segmentedObjectDepthMaterial = new Material(segmentedObjectDepthShader);
        }

        private void SetupProjectionCamera(int res, float size, float nearClipPlane, float farClipPlane)
        {
            var segmentedObjectDepthTexture = new RenderTexture(res, res, 24, GraphicsFormat.R32G32B32A32_SFloat, 1);
            segmentedObjectDepthTexture.anisoLevel = 0;
            segmentedObjectDepthTexture.useMipMap = false;
            segmentedObjectDepthTexture.Create();

            var half = size / 2;
            var orthographicMatrix = Matrix4x4.Ortho(-half, half, -half, half, nearClipPlane, farClipPlane);
            _projectionCamera = gameObject.AddComponent<Camera>();
            _projectionCamera.enabled = false;
            _projectionCamera.orthographic = true;
            _projectionCamera.orthographicSize = size;
            _projectionCamera.nearClipPlane = nearClipPlane;
            _projectionCamera.farClipPlane = farClipPlane;
            _projectionCamera.aspect = 1;
            _projectionCamera.projectionMatrix = orthographicMatrix;
            _projectionCamera.targetTexture = segmentedObjectDepthTexture;
        }

        public IEnumerator GenerateHeatmap(Record record, RecordAssetBundle assets,
            PositionHeatmapAnalysisModuleParameters parameters,
            Action<PositionHeatmapAnalysisResult> finishCallback)
        {
            if (parameters.EndTime < parameters.StartTime)
            {
                throw new Exception(
                    $"{nameof(parameters.StartTime)} should be less or equal to {nameof(parameters.EndTime)}.");
            }

            if (player.GetModuleGenerating() != null)
            {
                Debug.LogWarning($"Cannot start generating {GetType().Name}: {player.GetModuleGenerating().GetType().Name} " +
                                 "is already generating. Wait for it to finish or cancel it first.");
                yield break;
            }

            GenerationProgress = 0;
            IsGenerating = true;
            player.SetModuleGenerating(this);

            ComputeBuffer samplesMinValueBuffer = null;
            ComputeBuffer samplesMaxValueBuffer = null;
            PositionHeatmapAnalysisResult result;
            int projectionKernel;

            // key: mesh record id, value: sampled mesh containing values
            var meshSamplerResults = new Dictionary<int, MeshSamplerResult>();
            _unsampleableMeshes.Clear();
            _skippedSkinnedReceivers.Clear();

            try
            {
                samplesMinValueBuffer = new ComputeBuffer(1, Marshal.SizeOf(typeof(uint)));
                samplesMaxValueBuffer = new ComputeBuffer(1, Marshal.SizeOf(typeof(uint)));
                samplesMinValueBuffer.SetData(new[] { uint.MaxValue });
                samplesMaxValueBuffer.SetData(new[] { uint.MinValue });

                projectionKernel = projectionShader.FindKernel("project_std_normal_distribution");

                _generationContext = PlayerContext.CreatePlayerContext(record, assets);
                _playerModules ??= player.CreatePlayerModules();

                result = new PositionHeatmapAnalysisResult(parameters, samplesMinValueBuffer, samplesMaxValueBuffer,
                    meshSamplerResults);

                SetVisibleResult(result);

                PrepareProjectionShader(samplesMinValueBuffer, samplesMaxValueBuffer, projectionKernel);
            }
            catch (Exception e)
            {
                // Same as a failure during the replay: leave the generating state so other heatmaps stay usable.
                Debug.LogError($"[PositionHeatmap] Generation aborted while setting up.\n{e}");
                CancelGenerate();
                SetVisibleResult(null);
                samplesMinValueBuffer?.Release();
                samplesMaxValueBuffer?.Release();
                yield break;
            }

            Exception failure = null;

            var skippedFrames = record.FramesToReplayBefore(parameters.StartTime);
            yield return skippedFrames.WaitUntilDecoded();

            try
            {
                _generationContext.PlayFrames(_playerModules, skippedFrames);
            }
            catch (Exception e)
            {
                failure = e;
            }

            if (failure != null)
            {
                AbortGeneration(result, failure, "replaying the frames before the start time");
                yield break;
            }

            var stopwatch = Stopwatch.StartNew();
            var lastYieldTime = stopwatch.ElapsedMilliseconds;

            var frames = record.Frames.GetInTimeRange(parameters.StartTime, parameters.EndTime);
            var nFrames = frames.Count;

            var projectionCasterNeverFound = true;
            var receiversNeverResolved = new HashSet<Guid>(parameters.ReceiversIdentifiers);
            var unresolvedChildLookups = 0;

            for (var frameIdx = 0; frameIdx < nFrames; ++frameIdx)
            {
                var frame = frames[frameIdx];

                var time = stopwatch.ElapsedMilliseconds;

                // Yield every 33ms (~30fps) to avoid freezing the game
                if (time - lastYieldTime > 33)
                {
                    lastYieldTime = time;
                    yield return null;
                }

                while (!frame.IsDecoded())
                    yield return null;

                try
                {
                    _generationContext.PlayFrame(_playerModules, frame);

                    var replayProjectionCasterId = _generationContext.GetReplayInstanceId(parameters.CasterIdentifier);
                    _receiverIds.Clear();
                    _receiverIdSet.Clear();

                    foreach (var receiversIdentifier in parameters.ReceiversIdentifiers)
                    {
                        var replayId = _generationContext.GetReplayInstanceId(receiversIdentifier);
                        if (!replayId.HasValue) continue;

                        receiversNeverResolved.Remove(receiversIdentifier);

                        if (_receiverIdSet.Add(replayId.Value))
                            _receiverIds.Add(replayId.Value);

                        if (!parameters.IncludeReceiversChildren) continue;

                        var go = _generationContext.FindGameObjectByInstanceId(replayId.Value);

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

                    if (replayProjectionCasterId.HasValue)
                    {
                        projectionCasterNeverFound = false;
                    
                        if (_receiverIds.Count > 0)
                        {
                            var projectionCaster =
                                _generationContext.FindTransformOf(replayProjectionCasterId.Value);

                            if (projectionCaster != null)
                            {
                                var projectionReceiversGameObjects = _receiverIds
                                    .Select(replayId => _generationContext.FindGameObjectByInstanceId(replayId))
                                    .Where(t => t != null)
                                    .Select(t => t.gameObject)
                                    .ToArray();

                                if (projectionReceiversGameObjects.Length > 0)
                                {
                                    ProjectCurrentPosition(_generationContext,
                                        projectionCaster.position + parameters.CasterOffset,
                                        projectionReceiversGameObjects,
                                        meshSamplerResults, projectionKernel);
                                }
                            }
                        }

                        GenerationProgress = (float)frameIdx / nFrames;
                    }
                }
                catch (Exception e)
                {
                    failure = e;
                }

                if (failure != null)
                {
                    AbortGeneration(result, failure, $"replaying the frame at {frame.Timestamp} ns");
                    yield break;
                }
            }

            GenerationProgress = 1;

            PlayerContext.Destroy(_generationContext, _playerModules);
            _generationContext = null;

            DisposeBakedMeshes();

            PlayerContext.Activate(player.GetMainPlayerContext());
            IsGenerating = false;

            if (player.GetModuleGenerating() == this)
                player.SetModuleGenerating(null);

            if (projectionCasterNeverFound)
                Debug.LogWarning($"[PositionHeatmap] The projection caster {parameters.CasterIdentifier} never " +
                                 $"appeared in [{parameters.StartTime}, {parameters.EndTime}] over {nFrames} frames, " +
                                 "so nothing was projected. Check the caster identifier and the time range.");

            if (receiversNeverResolved.Count > 0)
                Debug.LogWarning($"[PositionHeatmap] {receiversNeverResolved.Count} of " +
                                 $"{parameters.ReceiversIdentifiers.Length} projection receivers never appeared in " +
                                 $"[{parameters.StartTime}, {parameters.EndTime}] and received nothing: " +
                                 string.Join(", ", receiversNeverResolved));

            if (unresolvedChildLookups > 0)
                Debug.LogWarning($"[PositionHeatmap] {unresolvedChildLookups} receiver lookup(s) resolved to " +
                                 "something that is not a GameObject, so their children were skipped. The receiver " +
                                 "identifiers are probably transform, component or asset identifiers rather than " +
                                 "GameObject ones.");

            if (_unsampleableMeshes.Count > 0)
                Debug.LogWarning($"[PositionHeatmap] {_unsampleableMeshes.Count} receiver mesh(es) could not be " +
                                 "sampled and got no heatmap" + (meshSamplerResults.Count == 0
                                     ? ", so the heatmap is empty."
                                     : ". See the earlier warnings for which ones."));

            Debug.Log($"[PositionHeatmap] Generated {meshSamplerResults.Count} mesh heatmap(s) over {nFrames} frames " +
                      $"in {stopwatch.ElapsedMilliseconds} ms.");
            
            finishCallback(result);
        }

        private void ProjectCurrentPosition(
            PlayerContext ctx,
            Vector3 projectionPosition,
            GameObject[] projectionReceiversGameObjects,
            IDictionary<int, MeshSamplerResult> meshSamplerResults, int projectionKernel)
        {
            _projectionCamera.transform.SetPositionAndRotation(
                projectionPosition, Quaternion.Euler(90, 0, 0));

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

            _projectionCamera.Render();

            foreach (var (goRenderer, wasEnabled) in _rendererStates)
                goRenderer.enabled = wasEnabled;

            var planes = GeometryUtility.CalculateFrustumPlanes(_projectionCamera);

            projectionShader.SetMatrix("view_mtx", _projectionCamera.worldToCameraMatrix);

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

                    var meshSamplerResult = GetOrCreateMeshSamplerResult(ctx, go, mesh, meshSamplerResults);

                    if (meshSamplerResult == null)
                        continue;

                    // Default (static MeshFilter): rest-pose buffer, model_mtx carries T/R/S.
                    var vertexBuffer = meshSamplerResult.VertexBuffer;
                    var vertexBufferStride = meshSamplerResult.VertexBufferStride;
                    var vertexBufferPositionOffset = meshSamplerResult.VertexBufferPositionOffset;
                    GraphicsBuffer bakedVertexBuffer = null;

                    // Skinned: bake the current pose so projection uses deformed positions.
                    // useScale:false keeps vertices unscaled so localToWorldMatrix applies scale exactly once.
                    if (smr != null)
                    {
                        if (_skippedSkinnedReceivers.Contains(go.GetInstanceID()))
                            continue;

                        bakedVertexBuffer = TryBakeSkinnedMesh(go, smr, meshSamplerResult,
                            out vertexBufferPositionOffset);

                        if (bakedVertexBuffer == null)
                            continue;

                        vertexBuffer = bakedVertexBuffer;
                        vertexBufferStride = bakedVertexBuffer.stride;
                    }

                    projectionShader.SetInt("object_instance_id", go.GetInstanceID());
                    // The transform's matrix, not the renderer's: BakeMesh writes vertices in the transform's space,
                    // while a SkinnedMeshRenderer's localToWorldMatrix may follow its root bone.
                    projectionShader.SetMatrix("model_mtx", go.transform.localToWorldMatrix);
                    projectionShader.SetInt("n_triangles", (int)meshSamplerResult.NTriangles);
                    projectionShader.SetBuffer(projectionKernel, "index_buffer",
                        meshSamplerResult.IndexBuffer);
                    projectionShader.SetInt("index_buffer_stride", meshSamplerResult.IndexBufferStride);
                    projectionShader.SetBuffer(projectionKernel, "vertex_buffer", vertexBuffer);
                    projectionShader.SetInt("vertex_buffer_stride", vertexBufferStride);
                    projectionShader.SetInt("vertex_buffer_position_offset", vertexBufferPositionOffset);
                    projectionShader.SetBuffer(projectionKernel, "triangles_resolution_buffer",
                        meshSamplerResult.TrianglesResolutionBuffer);
                    projectionShader.SetBuffer(projectionKernel, "triangles_samples_index_offset_buffer",
                        meshSamplerResult.TrianglesSamplesIndexOffsetBuffer);
                    projectionShader.SetBuffer(projectionKernel, "samples_value_buffer",
                        meshSamplerResult.SampleValuesBuffer);

                    projectionShader.GetKernelThreadGroupSizes(projectionKernel, out var threadGroupSizeX,
                        out var threadGroupSizeY, out _);
                    var totalNumberOfGroupsNeededX =
                        Mathf.CeilToInt(meshSamplerResult.NTriangles / (float)threadGroupSizeX);
                    var totalNumberOfGroupsNeededY =
                        Mathf.CeilToInt(meshSamplerResult.NSamplesMaxPerTriangle / (float)threadGroupSizeY);
                    projectionShader.SplitDispatch(projectionKernel, totalNumberOfGroupsNeededX,
                        totalNumberOfGroupsNeededY);

                    bakedVertexBuffer?.Release();
                }
            }
        }

        /// <summary>
        /// Bakes the current pose of a skinned receiver. Returns null, and skips the receiver for the rest of the
        /// generation, when the pose cannot be baked or does not match the sampled mesh, so that one receiver does not
        /// abort the whole heatmap.
        /// </summary>
        private GraphicsBuffer TryBakeSkinnedMesh(GameObject go, SkinnedMeshRenderer smr,
            MeshSamplerResult meshSamplerResult, out int positionOffset)
        {
            positionOffset = 0;
            GraphicsBuffer bakedVertexBuffer = null;
            var reason = "its baked pose does not match its sampled mesh.";

            try
            {
                var baked = GetOrCreateBakedMesh(go.GetInstanceID());
                smr.BakeMesh(baked, false);

                if (baked.vertexCount == meshSamplerResult.NVertices)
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
            Debug.LogWarning($"[PositionHeatmap] Skinned receiver '{go.name}' was skipped for the rest of the " +
                             $"generation: {reason}");
            return null;
        }

        private Mesh GetOrCreateBakedMesh(int instanceId)
        {
            if (_bakedMeshes.TryGetValue(instanceId, out var mesh))
                return mesh;

            var newMesh = new Mesh { name = "PositionHeatmapBakedMesh_" + instanceId };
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

        /// <summary>
        /// Ends a generation that threw, the way Cancel does, so the module does not stay stuck in its generating state
        /// (which also blocks every other heatmap). The partial result is discarded.
        /// </summary>
        private void AbortGeneration(PositionHeatmapAnalysisResult result, Exception e, string stage)
        {
            Debug.LogError($"[PositionHeatmap] Generation aborted while {stage}; the partial heatmap was discarded.\n{e}");

            CancelGenerate();
            SetVisibleResult(null);

            foreach (var meshSamplerResult in result.SamplerResults.Values)
                _cachedMeshSamplerResultPropertyBlocks.Remove(meshSamplerResult);

            result.Dispose();
        }

        public void CancelGenerate()
        {
            if (_generationContext != null)
            {
                PlayerContext.Destroy(_generationContext, _playerModules);
                _generationContext = null;
            }

            DisposeBakedMeshes();

            PlayerContext.Activate(player.GetMainPlayerContext());
            IsGenerating = false;

            if (player.GetModuleGenerating() == this)
                player.SetModuleGenerating(null);
        }

        private MeshSamplerResult GetOrCreateMeshSamplerResult(PlayerContext ctx, GameObject go, Mesh mesh,
            IDictionary<int, MeshSamplerResult> meshSamplerResults)
        {
            var gameObjectIdentifier = ctx.GetRecordIdentifier(go.GetInstanceID());
            var meshIdentifier = ctx.GetRecordIdentifier(mesh.GetInstanceID());

            if (gameObjectIdentifier == Guid.Empty || meshIdentifier == Guid.Empty)
                return null;

            // Two GameObjects might have the same sharedMesh. We add the gameObjectIdentifier as a discriminator.
            var meshSamplerResultHash = HashCode.Combine(gameObjectIdentifier, meshIdentifier);

            if (meshSamplerResults.TryGetValue(meshSamplerResultHash, out var result))
                return result;

            if (_unsampleableMeshes.Contains(meshSamplerResultHash))
                return null;

            MeshSamplerResult meshSamplerResult;

            try
            {
                meshSamplerResult = meshSampler.Sample(mesh, samplesPerSquareMeter, go.transform.lossyScale);
            }
            catch (MeshSamplingException e)
            {
                // Skipped for the rest of the generation so the other receivers still get their heatmap.
                _unsampleableMeshes.Add(meshSamplerResultHash);
                Debug.LogWarning($"[PositionHeatmap] Receiver '{go.name}' was skipped and gets no heatmap. " +
                                 $"{e.Message} Use a smaller receiver mesh.");
                return null;
            }

            meshSamplerResult.Name = go.name + "_" + (uint)meshSamplerResultHash;
            meshSamplerResults.Add(meshSamplerResultHash, meshSamplerResult);
            return meshSamplerResult;
        }

        private void PrepareProjectionShader(ComputeBuffer samplesMinValueBuffer,
            ComputeBuffer samplesMaxValueBuffer,
            int projectionKernel)
        {
            projectionShader.SetFloat("n_sigmas", nSigmas);
            projectionShader.SetTexture(projectionKernel, "segmented_object_depth_texture",
                _projectionCamera.targetTexture);
            projectionShader.SetMatrix("projection_mtx", _projectionCamera.projectionMatrix);
            projectionShader.SetBool("is_projection_orthographic", _projectionCamera.orthographic);
            projectionShader.SetBuffer(projectionKernel, "samples_min_value", samplesMinValueBuffer);
            projectionShader.SetBuffer(projectionKernel, "samples_max_value", samplesMaxValueBuffer);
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

        private void RestoreRecordMaterials(PlayerContext ctx)
        {
            var gameObjects = ctx.GetAllGameObjects();

            foreach (var go in gameObjects)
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
                    if (sample.Payload is TerrainUpdate)
                    {
                        foreach (var playerModule in player.PlayerModules)
                        {
                            playerModule.PlaySample(ctx, sample);
                        }
                    }

                    if (sample.Payload is RendererUpdate)
                    {
                        foreach (var playerModule in player.PlayerModules)
                        {
                            playerModule.PlaySample(ctx, sample);
                        }
                    }
                }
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

                var propertyBlocks = FindMeshSamplerResultPropertyBlocks(ctx, go);

                // One block per material: each submesh is drawn separately and needs its own triangle offset.
                // Materials beyond the submesh count draw the last submesh again, as Unity does. Submeshes that were
                // not sampled (not triangles) keep the default heatmap material.
                for (var materialIdx = 0; materialIdx < nSharedMaterials; ++materialIdx)
                {
                    var block = propertyBlocks?[Mathf.Min(materialIdx, propertyBlocks.Length - 1)];
                    _materials[materialIdx] = block != null ? _sampleHeatmapMaterial : _defaultHeatmapMaterial;

                    if (block != null)
                        goRenderer.SetPropertyBlock(block, materialIdx);
                }

                goRenderer.SetSharedMaterials(_materials);
            }
        }

        // The blocks of the visible result for the mesh of the GameObject, null if it has none.
        private MaterialPropertyBlock[] FindMeshSamplerResultPropertyBlocks(PlayerContext ctx, GameObject go)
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

            var meshSamplerResultHash = HashCode.Combine(gameObjectIdentifier, meshRecordIdentifier);

            return _visibleResult.SamplerResults.TryGetValue(meshSamplerResultHash, out var meshSamplerResult)
                ? GetOrCreateMeshSamplerResultPropertyBlocks(meshSamplerResult, mesh)
                : null;
        }

        private MaterialPropertyBlock[] GetOrCreateMeshSamplerResultPropertyBlocks(MeshSamplerResult meshSamplerResult,
            Mesh mesh)
        {
            if (_cachedMeshSamplerResultPropertyBlocks.TryGetValue(meshSamplerResult, out var propertyBlocks))
            {
                return propertyBlocks;
            }

            var trianglesResolutionBuffer = Shader.PropertyToID("triangles_resolution_buffer");
            var trianglesSamplesIndexOffsetBuffer = Shader.PropertyToID("triangles_samples_index_offset_buffer");
            var samplesValueBuffer = Shader.PropertyToID("samples_value_buffer");
            var samplesMinValue = Shader.PropertyToID("samples_min_value");
            var samplesMaxValue = Shader.PropertyToID("samples_max_value");
            var triangleOffset = Shader.PropertyToID("triangle_offset");

            var nSubMeshes = Mathf.Max(1, mesh.subMeshCount);
            var newPropertyBlocks = new MaterialPropertyBlock[nSubMeshes];

            for (var subMeshIdx = 0; subMeshIdx < nSubMeshes; ++subMeshIdx)
            {
                var newPropertyBlock = new MaterialPropertyBlock();
                newPropertyBlock.SetBuffer(samplesMinValue, _visibleResult.MinValueBuffer);
                newPropertyBlock.SetBuffer(samplesMaxValue, _visibleResult.MaxValueBuffer);
                newPropertyBlock.SetBuffer(trianglesResolutionBuffer, meshSamplerResult.TrianglesResolutionBuffer);
                newPropertyBlock.SetBuffer(trianglesSamplesIndexOffsetBuffer,
                    meshSamplerResult.TrianglesSamplesIndexOffsetBuffer);
                newPropertyBlock.SetBuffer(samplesValueBuffer, meshSamplerResult.SampleValuesBuffer);
                // Index of the submesh's first triangle in the sampled triangles. Submeshes that are not made of
                // triangles were not sampled and get no block.
                var firstTriangle = subMeshIdx < meshSamplerResult.SubMeshFirstTriangle.Length
                    ? meshSamplerResult.SubMeshFirstTriangle[subMeshIdx]
                    : 0;
                if (firstTriangle < 0)
                    continue;
                newPropertyBlock.SetInteger(triangleOffset, firstTriangle);
                newPropertyBlocks[subMeshIdx] = newPropertyBlock;
            }

            _cachedMeshSamplerResultPropertyBlocks.Add(meshSamplerResult, newPropertyBlocks);
            return newPropertyBlocks;
        }

        public override void RemoveResult(PositionHeatmapAnalysisResult result)
        {
            base.RemoveResult(result);

            if (result == _visibleResult)
            {
                foreach (var meshSamplerResult in result.SamplerResults.Values)
                {
                    _cachedMeshSamplerResultPropertyBlocks.Remove(meshSamplerResult);
                }

                SetVisibleResult(null);
            }
        }

        private Vector3 SampleIndexToBarycentricWeights(uint sampleIdx, uint triangleResolution)
        {
            var row = (uint)Math.Ceiling((-3 + Math.Sqrt(8.0 * sampleIdx + 9.0)) / 2.0);
            var col = sampleIdx - row * (row + 1) / 2u;

            var wi = col / (float)triangleResolution;
            var wj = 1 - row / (float)triangleResolution;
            var wk = 1 - (wi + wj);

            return new Vector3(wi, wj, wk);
        }

        public void ExportResult(PositionHeatmapAnalysisResult result)
        {
            var resultIdx = GetResultIndex(result);
            var outputDir = $"Outputs/{player.Record.ToSafeString()}/Analysis/PositionHeatmaps/{resultIdx}";

            if (!Directory.Exists(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            foreach (var (hash, samplerResult) in result.SamplerResults)
            {
                string filePath;

                if (samplerResult.Name != null)
                {
                    filePath = $"{outputDir}/heatmap_{samplerResult.Name}.ply";
                }
                else
                {
                    filePath = $"{outputDir}/heatmap_{(uint)hash}.ply";
                }

                var w = File.CreateText(filePath);

                // Write PLY file header for a point cloud
                w.WriteLine("ply");
                w.WriteLine("format ascii 1.0");
                w.WriteLine("element vertex " + samplerResult.NSamples);
                w.WriteLine("property float x");
                w.WriteLine("property float y");
                w.WriteLine("property float z");
                w.WriteLine("property float value");
                w.WriteLine("end_header");

                // Get the values from the GPU to the CPU
                var samplesValueArr = new float[samplerResult.NSamples];
                samplerResult.SampleValuesBuffer.GetData(samplesValueArr);

                // Extract unity VertexBuffer data
                var verticesArr = new byte[samplerResult.VertexBuffer.count * samplerResult.VertexBuffer.stride];
                samplerResult.VertexBuffer.GetData(verticesArr);
                // From the vertex buffer data, extract all vertices positions
                var verticesPositionsArr = new Vector3[samplerResult.VertexBuffer.count];
                for (var i = 0; i < samplerResult.VertexBuffer.count; ++i)
                {
                    var vertex = new Vector3(
                        BitConverter.ToSingle(verticesArr,
                            i * samplerResult.VertexBuffer.stride + samplerResult.VertexBufferPositionOffset),
                        BitConverter.ToSingle(verticesArr,
                            i * samplerResult.VertexBuffer.stride + samplerResult.VertexBufferPositionOffset + 4),
                        BitConverter.ToSingle(verticesArr,
                            i * samplerResult.VertexBuffer.stride + samplerResult.VertexBufferPositionOffset + 8)
                    );
                    verticesPositionsArr[i] = vertex;
                }

                var indicesArr = samplerResult.ReadIndices();

                // For each triangle, get the triangle resolution
                var trianglesResolutionArr = new uint[samplerResult.NTriangles];
                samplerResult.TrianglesResolutionBuffer.GetData(trianglesResolutionArr);

                var trianglesSamplesIndexOffsetArr = new uint[samplerResult.NTriangles];
                samplerResult.TrianglesSamplesIndexOffsetBuffer.GetData(trianglesSamplesIndexOffsetArr);

                for (var triangleIdx = 0; triangleIdx < samplerResult.NTriangles; ++triangleIdx)
                {
                    var triangleResolution = trianglesResolutionArr[triangleIdx];
                    var sampleIndexOffset = trianglesSamplesIndexOffsetArr[triangleIdx];

                    // nth triangle formula
                    var nSamples = (triangleResolution + 1) * (triangleResolution + 2) / 2u;

                    for (var sampleIdx = 0u; sampleIdx < nSamples; sampleIdx++)
                    {
                        var barycentricWeights = SampleIndexToBarycentricWeights(sampleIdx, triangleResolution);

                        var v0 = verticesPositionsArr[indicesArr[triangleIdx * 3]];
                        var v1 = verticesPositionsArr[indicesArr[triangleIdx * 3 + 1]];
                        var v2 = verticesPositionsArr[indicesArr[triangleIdx * 3 + 2]];

                        var samplePos =
                            v0 * barycentricWeights.x +
                            v1 * barycentricWeights.y +
                            v2 * barycentricWeights.z;

                        var sampleValue = samplesValueArr[sampleIndexOffset + sampleIdx];

                        // Write the sample to the PLY file
                        w.WriteLine($"{samplePos.x} {samplePos.y} {samplePos.z} {sampleValue}");
                    }
                }

                w.Close();
                Debug.Log("PLY file exported to " + Path.GetFullPath(filePath));
            }
        }

        public void SetVisibleResult(PositionHeatmapAnalysisResult result)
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
                RestoreRecordMaterials(player.GetMainPlayerContext());

                if (HeatmapPipelineSwitcher.Instance != null)
                    HeatmapPipelineSwitcher.Instance.Release();
            }
        }

        public PositionHeatmapAnalysisResult GetVisibleResult()
        {
            return _visibleResult;
        }

        private void OnDestroy()
        {
            DisposeBakedMeshes();

            foreach (var result in GetResults())
            {
                result.Dispose();
            }

            // The projection camera lives on another GameObject, which may already have been destroyed since teardown
            // order across GameObjects is undefined.
            if (_projectionCamera == null || _projectionCamera.targetTexture == null)
                return;

            _projectionCamera.targetTexture.Release();
            _projectionCamera.targetTexture = null;
        }

        public override void Dispose()
        {
            foreach (var result in GetResults())
            {
                result.Dispose();
            }
        }
    }
}