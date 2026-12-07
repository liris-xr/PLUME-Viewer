using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using PLUME.Sample.Unity.XRITK;
using PLUME.Viewer.Player;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.UI;

namespace PLUME.Viewer.Analysis.Interaction
{
    public class InteractionHeatmapAnalysisModule : AnalysisModuleWithResults<InteractionHeatmapAnalysisResult>,
        IHeatmapLegend
    {
        public Shader interactionHeatmapShader;
        public Shader defaultHeatmapShader;

        public Colormap Colormap
        {
            get => _colormap;
            set
            {
                _colormap = value;
                SetColormap();
            }
        }

        private Colormap _colormap = Colormap.Turbo;

        private Material _interactionHeatmapMaterial;
        private Material _defaultHeatmapMaterial;

        private InteractionHeatmapAnalysisResult _visibleResult;

        private static readonly int HeatmapColormapProperty = Shader.PropertyToID("_PlumeHeatmapColormap");
        private static readonly int InteractionCount = Shader.PropertyToID("_InteractionCount");
        private static readonly int MaxInteractionCount = Shader.PropertyToID("_MaxInteractionCount");

        // The material of each interactions count of the visible result.
        private readonly Dictionary<int, Material> _countMaterials = new();

        // Reused every LateUpdate.
        private readonly List<Material> _materials = new();

        private void Awake()
        {
            _defaultHeatmapMaterial = new Material(defaultHeatmapShader);
            _interactionHeatmapMaterial = new Material(interactionHeatmapShader);
            SetColormap();
        }

        // On the count materials too, copies of the interaction one.
        private void SetColormap()
        {
            var texture = ColormapField.Texture(_colormap);
            _defaultHeatmapMaterial?.SetTexture(HeatmapColormapProperty, texture);
            _interactionHeatmapMaterial?.SetTexture(HeatmapColormapProperty, texture);
            foreach (var material in _countMaterials.Values)
                material.SetTexture(HeatmapColormapProperty, texture);
        }

        /// <summary>Generates a heatmap, at once: run with <see cref="AnalysisModuleWithResults{T}.Generate"/>.
        /// </summary>
        public IEnumerator GenerateHeatmap(Record record,
            InteractionAnalysisModuleParameters parameters,
            Action<InteractionHeatmapAnalysisResult> finishCallback)
        {
            Dictionary<Guid, int> interactions = new();

            var totalInteractionsCount = 0;
            var maxInteractionsCount = 0;

            var inputsFailure = record == null ? "Open a record to generate."
                : parameters.EndTime < parameters.StartTime
                    ? "The time range ends before it starts. Move the end after the start."
                : parameters.InteractorsIds == null || parameters.InteractorsIds.Length == 0
                    ? "Add at least one interactor to generate."
                : null;

            if (inputsFailure != null)
            {
                FailGeneration(inputsFailure);
                yield break;
            }

            var interactionSamples = record.ObjectSamples.GetInTimeRange(parameters.StartTime, parameters.EndTime)
                .Select(sample => sample.Payload).OfType<XRITKInteraction>();
            
            foreach (var interaction in interactionSamples)
            {
                if (parameters.InteractionType == InteractionType.Hover &&
                    interaction.Type != XRITKInteractionType.HoverEnter)
                    continue;
                if (parameters.InteractionType == InteractionType.Select &&
                    interaction.Type != XRITKInteractionType.SelectEnter)
                    continue;
                if (parameters.InteractionType == InteractionType.Activate &&
                    interaction.Type != XRITKInteractionType.ActivateEnter)
                    continue;

                var interactorGameObjectGuid = record.Ids.GetGuid(record.Ids.GetGameObject(interaction.Interactor));
                var interactableGameObjectGuid =
                    record.Ids.GetGuid(record.Ids.GetGameObject(interaction.Interactable));

                if (!parameters.InteractorsIds.Contains(interactorGameObjectGuid)) continue;

                if (parameters.InteractablesIds.Length > 0 &&
                    !parameters.InteractablesIds.Contains(interactableGameObjectGuid)) continue;

                var nInteractions = interactions.GetValueOrDefault(interactableGameObjectGuid, 0);
                interactions[interactableGameObjectGuid] = nInteractions + 1;

                maxInteractionsCount = Math.Max(maxInteractionsCount, interactions[interactableGameObjectGuid]);
                totalInteractionsCount++;
            }

            if (totalInteractionsCount == 0)
            {
                FailGeneration($"No {parameters.InteractionType.ToString().ToLowerInvariant()} interaction of these " +
                               "interactors in this time range.");
                yield break;
            }

            var result = new InteractionHeatmapAnalysisResult(parameters, interactions, totalInteractionsCount,
                maxInteractionsCount);

            finishCallback(result);
            yield break;
        }

        // Whenever the replay changes, since it may give the renderers their recorded materials again: the interacted
        // objects in their counts' colors, the rest in the lowest one.
        private void LateUpdate()
        {
            var ctx = PlayerContext.GetActiveContext();

            if (_visibleResult == null || ctx == null)
                return;

            HeatmapMaterials.Show(ColormapField.LowestColor(Colormap), _visibleResult.Opacity);

            if (HeatmapMaterials.IsSwappedFor(ctx, _visibleResult, 0))
                return;

            foreach (var go in ctx.GetAllGameObjects())
            {
                if (go.TryGetComponent<Terrain>(out var terrain))
                    HeatmapMaterials.Swap(terrain, _defaultHeatmapMaterial);

                if (go.TryGetComponent<Graphic>(out var graphic))
                    HeatmapMaterials.Hide(graphic);

                if (!go.TryGetComponent<Renderer>(out var r))
                    continue;

                var material = MaterialOf(InteractionsCount(ctx, go.transform));
                r.GetSharedMaterials(_materials);
                for (var slot = 0; slot < _materials.Count; slot++)
                    _materials[slot] = material;

                HeatmapMaterials.Swap(r, _materials);
            }
        }

        // The count of the nearest interacted object up from t, itself included: an interacted object inside another
        // one shows its own count. 0 when none is.
        private int InteractionsCount(PlayerContext ctx, Transform t)
        {
            for (; t != null; t = t.parent)
            {
                var gameObjectGuid = ctx.GetRecordIdentifier(t.gameObject.GetInstanceID());

                if (gameObjectGuid != Guid.Empty &&
                    _visibleResult.Interactions.TryGetValue(gameObjectGuid, out var interactionsCount) &&
                    interactionsCount > 0)
                    return interactionsCount;
            }

            return 0;
        }

        private Material MaterialOf(int interactionsCount)
        {
            if (interactionsCount == 0)
                return _defaultHeatmapMaterial;

            if (_countMaterials.TryGetValue(interactionsCount, out var material))
                return material;

            material = new Material(_interactionHeatmapMaterial) { hideFlags = HideFlags.HideAndDontSave };
            material.SetInt(InteractionCount, interactionsCount);
            material.SetInt(MaxInteractionCount, _visibleResult.MaxInteractionCount);
            _countMaterials.Add(interactionsCount, material);
            return material;
        }

        public override void RemoveResult(InteractionHeatmapAnalysisResult result)
        {
            base.RemoveResult(result);

            if (result == _visibleResult)
                SetVisibleResult(null);
        }

        public override void HideResults()
        {
            SetVisibleResult(null);
        }

        public bool TryGetLegend(out string name, out Texture2D gradient, out Vector2 range, out string unit)
        {
            name = "Interactions";
            gradient = ColormapField.Texture(Colormap);
            range = new Vector2(0, _visibleResult?.MaxInteractionCount ?? 0);
            // Counts, as the name tells.
            unit = "";
            return _visibleResult != null;
        }

        public override IEnumerable<InteractionHeatmapAnalysisResult> VisibleResults =>
            _visibleResult == null ? Array.Empty<InteractionHeatmapAnalysisResult>() : new[] { _visibleResult };

        public override void ShowResult(InteractionHeatmapAnalysisResult result)
        {
            SetVisibleResult(result);
        }

        public void SetVisibleResult(InteractionHeatmapAnalysisResult result)
        {
            if (_visibleResult != null)
                HeatmapMaterials.Restore();

            foreach (var material in _countMaterials.Values)
                Destroy(material);
            _countMaterials.Clear();

            _visibleResult = result;
        }

        public InteractionHeatmapAnalysisResult GetVisibleResult()
        {
            return _visibleResult;
        }

        // E.g. the record unloaded or play mode stopped.
        protected override void OnDestroy()
        {
            base.OnDestroy();
            SetVisibleResult(null);
            Destroy(_defaultHeatmapMaterial);
            Destroy(_interactionHeatmapMaterial);
        }
    }
}