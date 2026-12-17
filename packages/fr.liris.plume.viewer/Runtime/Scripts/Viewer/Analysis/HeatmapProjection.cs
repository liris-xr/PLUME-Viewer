using System;
using System.Collections.Generic;
using System.Linq;
using Liris.SymbolicFormulas;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Player;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace PLUME.Viewer
{
    /// <summary>
    /// Adds values to the receivers of a <see cref="SpatialValues"/> through a projection or a region, in the frame
    /// replayed: the receivers in the frame, what a projection sees (the scene as replayed, without the objects the
    /// frame hides, see <see cref="VisibilityBuffer"/>), the receivers' geometry as Unity draws it (see
    /// <see cref="RendererGeometry"/>), the amount formula bound to each receiver's sampler kernel (see
    /// <see cref="SurfaceSampler"/>), and the warnings of what it left out. Made for a generation, then disposed.
    /// </summary>
    internal sealed class HeatmapProjection : IDisposable
    {
        // The kernels' inputs, as AddValues.cginc declares them.
        private static readonly int ShapeProperty = Shader.PropertyToID("shape");
        private static readonly int VisibilityBufferProperty = Shader.PropertyToID("visibility_buffer");
        private static readonly int ProjectionMatrixProperty = Shader.PropertyToID("projection_mtx");
        private static readonly int ViewMatrixProperty = Shader.PropertyToID("view_mtx");
        private static readonly int RegionMatrixProperty = Shader.PropertyToID("region_mtx");
        private static readonly int RendererToWorldProperty = Shader.PropertyToID("renderer_to_world_mtx");
        private static readonly int WorldToRendererProperty = Shader.PropertyToID("world_to_renderer_mtx");
        private static readonly int ObjectIdProperty = Shader.PropertyToID("object_id");
        private const string AmountName = "amount";

        // The strongest weight per object, as VertexSampler.compute declares it.
        private static readonly int ObjectWeightsProperty = Shader.PropertyToID("object_weights");
        private static readonly int ObjectIndexProperty = Shader.PropertyToID("object_index");
        private static readonly int VertexCountProperty = Shader.PropertyToID("n_vertices");

        private const int VisibilityResolution = 512;
        private const string LogTag = "[HeatmapProjection]";

        // What to change when a receiver mesh is too large to be sampled, which only points uniform over surfaces are.
        private const string SamplingAdvice = "Lower the density (samples/m²) or use smaller receiver meshes.";

        // What the projection sees, each receiver seen with its id.
        private readonly VisibilityBuffer _seen = new(VisibilityResolution);

        // The receivers' meshes the sampler rejected during the current projection, by the record identifiers of the
        // receiver and its mesh; the receivers whose geometry stopped matching their values, by instance id.
        private readonly HashSet<(Guid GameObject, Guid Mesh)> _unsampleableMeshes = new();
        private readonly HashSet<int> _mismatchedReceivers = new();

        // The receivers projected on that cannot get values, by GameObject instance id.
        private readonly HashSet<int> _receiversWithoutValues = new();

        // Reused for every frame of a projection.
        private readonly List<GameObject> _receiverObjects = new();
        private readonly List<Renderer> _renderers = new();
        private readonly List<Component> _drawn = new();

        // The receivers' renderers, listed again only when the replay's components or the receivers change.
        private readonly HashSet<Renderer> _receiverRenderers = new();
        private PlayerContext _listed;
        private int _listedVersion;
        private GameObject[] _listedReceivers = Array.Empty<GameObject>();

        // The strongest weight of each receiver added to per object, one uint each, read back in one batch: the values
        // and object of each weight pending, and 0s to clear new ones with.
        private const int MaxPendingWeights = 1 << 16;
        private GraphicsBuffer _objectWeights;
        private readonly List<(ObjectValues Values, Guid Object)> _pendingWeights = new();
        private uint[] _zeros = Array.Empty<uint>();

        // The GPU buffers of the amount formulas, by program: recorded every frame, only their constants change.
        private readonly SymbolicFormulaCache _amounts = new();

        // The vertices of the receivers' meshes that are not readable, copied once per generation.
        private readonly RendererGeometry.Copies _copies = new();

        /// <summary>
        /// Adds to <paramref name="values"/>, at its receivers replayed in <paramref name="frame"/>, through a
        /// projection or a region, the amount formula at each sample reached (see
        /// <see cref="SpatialValues.Add(Frame, Projection, double)"/>).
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
                DrawSeen(frame, projection.Pose, lens);
                view = _seen.View;
                regionMatrix = Matrix4x4.identity;
            }
            else
            {
                (view, lens) = (Matrix4x4.identity, Matrix4x4.Ortho(-1, 1, -1, 1, 0, 1));
                regionMatrix = region.LocalToWorld.inverse;
                ListInside(frame, region);
            }

            var shape = projection != null ? 0 : (int)region.Kind;

            void Bind(ComputeShader shader, int kernel, Renderer r)
            {
                shader.SetInt(ShapeProperty, shape);
                shader.SetTexture(kernel, VisibilityBufferProperty, _seen.Image);
                shader.SetMatrix(ProjectionMatrixProperty, lens);
                shader.SetMatrix(ViewMatrixProperty, view);
                shader.SetMatrix(RegionMatrixProperty, regionMatrix);
                shader.SetMatrix(RendererToWorldProperty, r.localToWorldMatrix);
                shader.SetMatrix(WorldToRendererProperty, r.worldToLocalMatrix);
                shader.SetInt(ObjectIdProperty, _seen.IdOf(r));
                _amounts.Bind(amount, shader, kernel, AmountName);
            }

            if (values.Store is ObjectValues objects)
                AddStrongestWeights(ctx, values, objects, Bind);
            else
                AddAtSamples(ctx, values, (SampleValues)values.Store, Bind);
            values.NotifyValuesAdded();
        }

        // Draws what the projection sees of the scene, without the objects hidden in the frame so far; lists the
        // receivers seen in _renderers.
        private void DrawSeen(Frame frame, Pose pose, Matrix4x4 lens)
        {
            _seen.Draw(frame.Context, ~0, pose, lens, hidden: frame.IsHidden);
            _renderers.Clear();
            foreach (var r in _receiverRenderers)
            {
                if (_seen.IdOf(r) > 0)
                    _renderers.Add(r);
            }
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
                if (frame.IsHidden(r) || !ObjectIdRenderer.IsDrawn(r, ~0))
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
                ObjectIdRenderer.Draw(_seen.Image, Matrix4x4.identity, Matrix4x4.Ortho(-1, 1, -1, 1, 0, 1), _drawn,
                    _ => Vector4.zero, ObjectIdRenderer.IdMaterial, 0);
        }

        // Adds the amount at each sample of the receivers in _renderers, on their samplers' kernels.
        private void AddAtSamples(PlayerContext ctx, SpatialValues values, SampleValues samples,
            Action<ComputeShader, int, Renderer> bind)
        {
            foreach (var r in _renderers)
            {
                var go = r.gameObject;
                if (_mismatchedReceivers.Contains(go.GetInstanceID()) ||
                    GetOrCreateMeshValues(ctx, r, values, samples) is not { } meshValues)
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

        // Adds to each receiver in _renderers the strongest weight among its vertices reached, read back with the
        // other adds' once the values are read (see ObjectValues.Defer), or once many are pending.
        private void AddStrongestWeights(PlayerContext ctx, SpatialValues values, ObjectValues objects,
            Action<ComputeShader, int, Renderer> bind)
        {
            if (_renderers.Count == 0)
                return;

            if (_objectWeights == null || _objectWeights.count < _renderers.Count)
            {
                // A larger buffer, the weights pending in the old one read back first.
                ReadWeights();
                _objectWeights?.Release();
                _objectWeights = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                    Math.Max(MaxPendingWeights, Mathf.NextPowerOfTwo(_renderers.Count)), sizeof(uint));
            }
            else if (_pendingWeights.Count + _renderers.Count > _objectWeights.count)
            {
                ReadWeights();
            }

            var first = _pendingWeights.Count;
            // 0: nothing reached.
            if (_zeros.Length < _renderers.Count)
                _zeros = new uint[Mathf.NextPowerOfTwo(_renderers.Count)];
            _objectWeights.SetData(_zeros, 0, first, _renderers.Count);
            var shader = Resources.Load<ComputeShader>(VertexSampler.Kernels);
            var kernel = shader.FindKernel("strongest_weight");
            shader.GetKernelThreadGroupSizes(kernel, out var groupSize, out _, out _);
            for (var i = 0; i < _renderers.Count; i++)
            {
                var r = _renderers[i];
                _pendingWeights.Add((objects, ctx.GetRecordIdentifier(r.gameObject.GetInstanceID())));
                if (RendererGeometry.Unsupported(r) is { } reason)
                {
                    WarnWithoutValues(values, r.gameObject, reason);
                    continue;
                }

                using var geometry = RendererGeometry.Of(r, _copies);
                if (geometry == null)
                    continue;

                bind(shader, kernel, r);
                SurfaceSampler.BindVertices(shader, kernel, geometry);
                shader.SetBuffer(kernel, ObjectWeightsProperty, _objectWeights);
                shader.SetInt(ObjectIndexProperty, first + i);
                shader.SetInt(VertexCountProperty, geometry.Vertices.count);
                shader.SplitDispatch(kernel, Mathf.CeilToInt(geometry.Vertices.count / (float)groupSize), 1);
            }

            objects.Defer(ReadWeights);
        }

        // Reads back every weight pending, waiting for the GPU once, and adds them to their values.
        private void ReadWeights()
        {
            if (_pendingWeights.Count == 0)
                return;

            var weights = new uint[_pendingWeights.Count];
            _objectWeights.GetData(weights, 0, 0, weights.Length);
            for (var i = 0; i < weights.Length; i++)
            {
                var (values, id) = _pendingWeights[i];
                // 0: nothing reached.
                if (weights[i] != 0 && id != Guid.Empty)
                    values.Add(id, FromOrderedBits(weights[i]));
            }

            _pendingWeights.Clear();
        }

        // The geometry of a receiver as Unity last drew it, or null, then skipped for the rest of the generation, once
        // its vertices no longer match its values'.
        private RendererGeometry Geometry(Renderer r, int vertexCount)
        {
            var geometry = RendererGeometry.Of(r, _copies);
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
            foreach (var go in receivers)
            {
                if (!go.TryGetComponent<Renderer>(out var goRenderer))
                    continue;

                RendererGeometry.Prepare(goRenderer);
                _receiverRenderers.Add(goRenderer);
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
        private MeshHeatmapValues GetOrCreateMeshValues(PlayerContext ctx, Renderer r, SpatialValues values,
            SampleValues samples)
        {
            // Sampled at an earlier add, as most are: found without the checks below.
            if (samples.ValuesOf(ctx, r) is { } found)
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
                return samples.ValuesOf(ctx, r, samples.Sampler);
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

        /// <summary>
        /// The float whose bits <c>ordered_bits</c> made (VertexSampler.compute): the bits of a float as a uint that
        /// keeps the floats' order, so that atomic maximums of uints work on them; NaN for 0 and 0xFFFFFFFF.
        /// </summary>
        internal static float FromOrderedBits(uint bits) =>
            BitConverter.Int32BitsToSingle(unchecked((int)((bits & 0x80000000) != 0 ? bits & 0x7FFFFFFF : ~bits)));

        /// <summary>Releases its buffers, once its generation ends.</summary>
        public void Dispose()
        {
            // The weights not read yet, e.g. of the generation's last frames.
            ReadWeights();
            _amounts.Dispose();
            _copies.Dispose();
            _objectWeights?.Release();
            _seen.Dispose();
        }
    }
}
