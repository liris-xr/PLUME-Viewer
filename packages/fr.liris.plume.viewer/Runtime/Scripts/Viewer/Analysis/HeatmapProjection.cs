using System;
using System.Collections.Generic;
using System.Linq;
using Liris.SymbolicFormulas;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// Adds values to the receivers of a <see cref="SpatialValues"/> through a projection or a region, in the frame
    /// replayed: the receivers in the frame, the camera rendering what a projection sees (the scene as replayed, without
    /// the objects the frame hides), the receivers' geometry as Unity draws it (see <see cref="RendererGeometry"/>), the
    /// amount formula bound to each receiver's sampler kernel (see <see cref="SurfaceSampler"/>), and the warnings of
    /// what it left out. Made for a generation, then disposed: its camera is on a hidden GameObject of its own.
    /// </summary>
    internal sealed class HeatmapProjection : IDisposable
    {
        private static readonly int ViewProperty = Shader.PropertyToID("_PlumeView");
        private static readonly int OrthographicProperty = Shader.PropertyToID("_PlumeOrthographic");

        // The kernels' inputs, as AddValues.cginc declares them.
        private static readonly int ShapeProperty = Shader.PropertyToID("shape");
        private static readonly int DepthTextureProperty = Shader.PropertyToID("segmented_object_depth_texture");
        private static readonly int ProjectionMatrixProperty = Shader.PropertyToID("projection_mtx");
        private static readonly int IsOrthographicProperty = Shader.PropertyToID("is_projection_orthographic");
        private static readonly int ViewMatrixProperty = Shader.PropertyToID("view_mtx");
        private static readonly int RegionMatrixProperty = Shader.PropertyToID("region_mtx");
        private static readonly int RendererToWorldProperty = Shader.PropertyToID("renderer_to_world_mtx");
        private static readonly int WorldToRendererProperty = Shader.PropertyToID("world_to_renderer_mtx");
        private static readonly int ObjectInstanceIdProperty = Shader.PropertyToID("object_instance_id");
        private const string AmountName = "amount";

        // The strongest weight per object, as VertexSampler.compute declares it.
        private static readonly int ObjectWeightsProperty = Shader.PropertyToID("object_weights");
        private static readonly int ObjectIndexProperty = Shader.PropertyToID("object_index");
        private static readonly int VertexCountProperty = Shader.PropertyToID("n_vertices");

        private const int DepthTextureResolution = 512;
        private const string LogTag = "[HeatmapProjection]";

        // What to change when a receiver mesh is too large to be sampled, which only points uniform over surfaces are.
        private const string SamplingAdvice = "Lower the density (samples/m²) or use smaller receiver meshes.";

        // Renders what the projection sees, into the depth texture.
        private readonly GameObject _cameraObject;
        private readonly Camera _camera;
        private readonly RenderTexture _depthTexture;

        private readonly Material _segmentedObjectDepthMaterial;

        // The receivers' meshes the sampler rejected during the current projection, by the record identifiers of the
        // receiver and its mesh; the receivers whose geometry stopped matching their values, by instance id.
        private readonly HashSet<(Guid GameObject, Guid Mesh)> _unsampleableMeshes = new();
        private readonly HashSet<int> _mismatchedReceivers = new();

        // The receivers projected on that cannot get values, by GameObject instance id.
        private readonly HashSet<int> _receiversWithoutValues = new();

        // Reused for every frame of a projection.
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

        // The strongest weight of each receiver added to per object, one uint each, grown as needed.
        private GraphicsBuffer _objectWeights;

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

        /// <summary>
        /// Adds to <paramref name="values"/>, at its receivers replayed in <paramref name="frame"/>, through a
        /// projection or a region, the amount formula at each sample reached (see
        /// <see cref="SpatialValues.Add(Projection, double)"/>).
        /// </summary>
        internal void Add(Frame frame, SpatialValues values, IReadOnlyList<RecordedObject<Renderer>> receivers,
            Projection projection, Region region, SymbolicFormula amount)
        {
            _receiverObjects.Clear();
            foreach (var receiver in receivers)
            {
                if (frame.Find(receiver) is { } r && !_receiverObjects.Contains(r.gameObject))
                    _receiverObjects.Add(r.gameObject);
            }

            if (_receiverObjects.Count > 0)
                AddTo(frame, values, projection, region, amount);
        }

        // Adds to the receivers of _receiverObjects that the projection sees or the region holds.
        private void AddTo(Frame frame, SpatialValues values, Projection projection, Region region,
            SymbolicFormula amount)
        {
            var ctx = frame.Context;
            ListRenderers(ctx, _receiverObjects);

            Matrix4x4 view, lens, regionMatrix;
            if (projection != null)
            {
                lens = projection.Lens;
                _camera.projectionMatrix = lens;
                _camera.transform.SetPositionAndRotation(projection.Pose.position, projection.Pose.rotation);
                view = _camera.worldToCameraMatrix;
                regionMatrix = Matrix4x4.identity;
                DrawSeen(frame, view, lens);
            }
            else
            {
                (view, lens) = (Matrix4x4.identity, Matrix4x4.Ortho(-1, 1, -1, 1, 0, 1));
                regionMatrix = region.LocalToWorld.inverse;
                ListInside(frame, region);
            }

            // An orthographic lens keeps w at 1, a perspective one makes it the depth.
            var orthographic = lens.m32 == 0;
            var shape = projection != null ? 0 : (int)region.Kind;

            void Bind(ComputeShader shader, int kernel, Renderer r)
            {
                shader.SetInt(ShapeProperty, shape);
                shader.SetTexture(kernel, DepthTextureProperty, _depthTexture);
                shader.SetMatrix(ProjectionMatrixProperty, lens);
                shader.SetBool(IsOrthographicProperty, orthographic);
                shader.SetMatrix(ViewMatrixProperty, view);
                shader.SetMatrix(RegionMatrixProperty, regionMatrix);
                shader.SetMatrix(RendererToWorldProperty, r.localToWorldMatrix);
                shader.SetMatrix(WorldToRendererProperty, r.worldToLocalMatrix);
                shader.SetInt(ObjectInstanceIdProperty, r.gameObject.GetInstanceID());
                amount.Bind(shader, kernel, AmountName);
            }

            if (values.PerObject)
                AddStrongestWeights(ctx, values, Bind);
            else
                AddAtSamples(ctx, values, Bind);
            values.NotifyValuesAdded();
        }

        // Renders the depth of what the projection sees: the receivers seen, each with its instance id, and the rest of
        // the scene, which hides them (the replay's other renderers and the terrains), whatever the render pipeline,
        // without the objects hidden in the frame so far. Lists the receivers drawn in _renderers.
        private void DrawSeen(Frame frame, Matrix4x4 view, Matrix4x4 projection)
        {
            ObjectIdRenderer.Cull(_receiverRenderers, _lodGroups, view, projection,
                r => !frame.IsHidden(r) && ObjectIdRenderer.IsDrawn(r, _camera.cullingMask), _renderers);
            // shortcut: culls every renderer of the replay at each frame, about 0.4 µs each; index them in space if
            // generations over scenes of many thousand renderers get slow.
            ObjectIdRenderer.Cull(_sceneRenderers, _sceneLodGroups, view, projection,
                r => !_receiverRenderers.Contains(r) && !frame.IsHidden(r) &&
                     ObjectIdRenderer.IsDrawn(r, _camera.cullingMask), _occluders);

            _segmentedObjectDepthMaterial.SetMatrix(ViewProperty, view);
            _segmentedObjectDepthMaterial.SetFloat(OrthographicProperty, projection.m32 == 0 ? 1 : 0);
            _drawn.Clear();
            _drawn.AddRange(_renderers);
            _drawn.AddRange(_occluders);
            foreach (var terrain in Terrain.activeTerrains)
            {
                if (frame.Context.ContainsScene(terrain.gameObject.scene) && !frame.IsHidden(terrain) &&
                    ObjectIdRenderer.IsDrawn(terrain, _camera.cullingMask))
                    _drawn.Add(terrain);
            }

            // The id's bits, as the projection reads them back; 0, no receiver's, for the occluders.
            ObjectIdRenderer.Draw(_depthTexture, view, projection, _drawn,
                index => index < _renderers.Count
                    ? new Vector4(BitConverter.Int32BitsToSingle(_renderers[index].gameObject.GetInstanceID()), 0, 0, 0)
                    : Vector4.zero, _segmentedObjectDepthMaterial, 0);
        }

        // Lists in _renderers the receivers in the region's bounds, or under its object, not hidden in the frame; then
        // draws the skinned ones, which Unity skins in the pose of the frame only when drawing them.
        private void ListInside(Frame frame, Region region)
        {
            var objectInside = region.Kind == Region.Shape.Object ? frame.ObjectOf(region.ObjectId) : null;
            var bounds = new Bounds(region.LocalToWorld.MultiplyPoint3x4(Vector3.zero), Vector3.zero);
            for (var corner = 0; corner < 8; corner++)
                bounds.Encapsulate(region.LocalToWorld.MultiplyPoint3x4(new Vector3(
                    corner & 1, (corner >> 1) & 1, (corner >> 2) & 1) * 2 - Vector3.one));

            _renderers.Clear();
            foreach (var r in _receiverRenderers)
            {
                if (frame.IsHidden(r) || !ObjectIdRenderer.IsDrawn(r, _camera.cullingMask))
                    continue;
                var inside = region.Kind == Region.Shape.Object
                    ? objectInside != null && r.transform.IsChildOf(objectInside.transform)
                    : bounds.Intersects(r.bounds);
                if (inside)
                    _renderers.Add(r);
            }

            _drawn.Clear();
            _drawn.AddRange(_renderers.Where(r => r is SkinnedMeshRenderer));
            if (_drawn.Count > 0)
                ObjectIdRenderer.Draw(_depthTexture, Matrix4x4.identity, Matrix4x4.Ortho(-1, 1, -1, 1, 0, 1), _drawn,
                    _ => Vector4.zero, _segmentedObjectDepthMaterial, 0);
        }

        // Adds the amount at each sample of the receivers in _renderers, on their samplers' kernels.
        private void AddAtSamples(PlayerContext ctx, SpatialValues values,
            Action<ComputeShader, int, Renderer> bind)
        {
            foreach (var r in _renderers)
            {
                var go = r.gameObject;
                if (_mismatchedReceivers.Contains(go.GetInstanceID()) ||
                    GetOrCreateMeshValues(ctx, r, values) is not { } meshValues)
                    continue;

                // As the draw above left them: a skinned receiver in the pose of the frame.
                using var geometry = Geometry(r, meshValues.Sampler.VertexCount);
                if (geometry == null)
                    continue;

                var (shader, kernel) = meshValues.Sampler.ProjectionKernel;
                bind(shader, kernel, r);
                meshValues.Sampler.Project(meshValues.ValuesBuffer, geometry);
            }
        }

        // Adds to each receiver in _renderers the strongest weight among its vertices reached, read back at once.
        private void AddStrongestWeights(PlayerContext ctx, SpatialValues values,
            Action<ComputeShader, int, Renderer> bind)
        {
            if (_renderers.Count == 0)
                return;

            if (_objectWeights == null || _objectWeights.count < _renderers.Count)
            {
                _objectWeights?.Release();
                _objectWeights = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                    Mathf.NextPowerOfTwo(_renderers.Count), sizeof(uint));
            }

            // 0: nothing reached.
            _objectWeights.SetData(new uint[_renderers.Count], 0, 0, _renderers.Count);
            var shader = Resources.Load<ComputeShader>(VertexSampler.ShaderPath);
            var kernel = shader.FindKernel("strongest_weight");
            shader.GetKernelThreadGroupSizes(kernel, out var groupSize, out _, out _);
            for (var i = 0; i < _renderers.Count; i++)
            {
                var r = _renderers[i];
                if (RendererGeometry.Unsupported(r) is { } reason)
                {
                    WarnWithoutValues(values, r.gameObject, reason);
                    continue;
                }

                using var geometry = RendererGeometry.Of(r);
                if (geometry == null)
                    continue;

                bind(shader, kernel, r);
                SurfaceSampler.BindVertices(shader, kernel, geometry);
                shader.SetBuffer(kernel, ObjectWeightsProperty, _objectWeights);
                shader.SetInt(ObjectIndexProperty, i);
                shader.SetInt(VertexCountProperty, geometry.Vertices.count);
                shader.SplitDispatch(kernel, Mathf.CeilToInt(geometry.Vertices.count / (float)groupSize), 1);
            }

            // shortcut: waits for the GPU at each add, as a raycast does; batch the frame's adds if it gets slow.
            var weights = new uint[_renderers.Count];
            _objectWeights.GetData(weights, 0, 0, weights.Length);
            for (var i = 0; i < weights.Length; i++)
            {
                if (weights[i] == 0)
                    continue;

                var id = ctx.GetRecordIdentifier(_renderers[i].gameObject.GetInstanceID());
                if (id != Guid.Empty)
                    values.AddToObject(id, SpatialValues.FromOrderedBits(weights[i]));
            }
        }

        // The geometry of a receiver as Unity last drew it, or null, then skipped for the rest of the generation, once
        // its vertices no longer match its values'.
        private RendererGeometry Geometry(Renderer r, int vertexCount)
        {
            var geometry = RendererGeometry.Of(r);
            if (geometry != null && geometry.Vertices.count == vertexCount)
                return geometry;

            geometry?.Dispose();
            // Skipped so the other receivers still get their heatmap.
            _mismatchedReceivers.Add(r.gameObject.GetInstanceID());
            Debug.LogWarning($"{LogTag} Receiver '{r.gameObject.name}' was skipped for the rest of the generation: " +
                             "its vertices no longer match the mesh of its heatmap.");
            return null;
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
        private MeshHeatmapValues GetOrCreateMeshValues(PlayerContext ctx, Renderer r, SpatialValues values)
        {
            // Sampled at an earlier add, as most are: found without the checks below.
            if (values.ValuesOf(ctx, r) is { } found)
                return found;

            var go = r.gameObject;
            if (RendererGeometry.Unsupported(r) is { } reason)
            {
                WarnWithoutValues(values, go, reason);
                return null;
            }

            var mesh = RendererGeometry.MeshOf(r);
            var identifiers = (GameObject: ctx.GetRecordIdentifier(go.GetInstanceID()),
                Mesh: ctx.GetRecordIdentifier(mesh.GetInstanceID()));

            if (identifiers.Mesh == Guid.Empty)
            {
                WarnWithoutValues(values, go,
                    "its mesh has no identifier in the record, e.g. one combined by static batching");
                return null;
            }

            if (_unsampleableMeshes.Contains(identifiers))
                return null;

            try
            {
                return values.ValuesOf(ctx, r, values.Sampler);
            }
            catch (MeshSamplingException e)
            {
                // Skipped for the rest of the projection so the other receivers still get their heatmap.
                _unsampleableMeshes.Add(identifiers);
                Debug.LogWarning($"{LogTag} Receiver '{go.name}' was skipped and gets no heatmap. " +
                                 $"{e.Message} {SamplingAdvice}");
                values.Warn($"'{go.name}' was skipped: its mesh is too large to sample. {SamplingAdvice}");
                return null;
            }
        }

        // Tells once that a receiver gets no values.
        private void WarnWithoutValues(SpatialValues values, GameObject go, string reason)
        {
            if (_receiversWithoutValues.Add(go.GetInstanceID()))
            {
                Debug.LogWarning($"{LogTag} Receiver '{go.name}' got no values: {reason}.");
                values.Warn($"'{go.name}' got no values: {reason}.");
            }
        }

        /// <summary>Destroys its camera and its render texture, once its generation ends.</summary>
        public void Dispose()
        {
            _objectWeights?.Release();
            _depthTexture.Release();
            CoreUtils.Destroy(_depthTexture);
            CoreUtils.Destroy(_segmentedObjectDepthMaterial);
            CoreUtils.Destroy(_cameraObject);
        }
    }
}
