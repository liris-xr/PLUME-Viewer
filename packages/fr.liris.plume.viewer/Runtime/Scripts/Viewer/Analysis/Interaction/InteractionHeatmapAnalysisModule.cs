using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using PLUME.Sample.Unity.XRITK;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.UI;

namespace PLUME.Viewer.Analysis.Interaction
{
    public class InteractionHeatmapAnalysisModule : AnalysisModuleWithResults<InteractionHeatmapAnalysisResult>
    {
        public Shader interactionHeatmapShader;
        public Shader defaultHeatmapShader;

        public Color startColor = Color.white;
        public Color endColor = Color.red;

        private Material _interactionHeatmapMaterial;
        private Material _defaultHeatmapMaterial;

        private InteractionHeatmapAnalysisResult _visibleResult;

        private static readonly int StartColor = Shader.PropertyToID("_StartColor");
        private static readonly int EndColor = Shader.PropertyToID("_EndColor");
        private static readonly int InteractionCount = Shader.PropertyToID("_InteractionCount");
        private static readonly int MaxInteractionCount = Shader.PropertyToID("_MaxInteractionCount");

        private readonly Dictionary<int, MaterialPropertyBlock> _cachedInteractionsPropertyBlocks = new();

        // Reused every LateUpdate.
        private readonly List<(GameObject GameObject, int Count)> _interacted = new();
        private readonly List<Renderer> _renderers = new();
        private readonly List<Material> _materials = new();

        private void Awake()
        {
            _defaultHeatmapMaterial = new Material(defaultHeatmapShader);
            _interactionHeatmapMaterial = new Material(interactionHeatmapShader);

            _defaultHeatmapMaterial.SetColor(StartColor, startColor);
            _interactionHeatmapMaterial.SetColor(StartColor, startColor);
            _interactionHeatmapMaterial.SetColor(EndColor, endColor);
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

            var inputsFailure = record == null ? "No record is loaded."
                : parameters.EndTime < parameters.StartTime ? "The time range ends before it starts."
                : parameters.InteractorsIds == null || parameters.InteractorsIds.Length == 0 ? "No interactors selected."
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

        private void ApplyHeatmapMaterials(PlayerContext ctx)
        {
            // Every renderer is reset before the interacted objects paint theirs and their children's: in a single pass,
            // a child met after its parent would reset what the parent painted.
            _interacted.Clear();

            foreach (var go in ctx.GetAllGameObjects())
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

                if (go.TryGetComponent<Renderer>(out var goRenderer))
                {
                    SetAllSharedMaterials(goRenderer, _defaultHeatmapMaterial);
                    goRenderer.SetPropertyBlock(null);
                }

                var gameObjectGuid = ctx.GetRecordIdentifier(go.GetInstanceID());

                if (gameObjectGuid != Guid.Empty &&
                    _visibleResult.Interactions.TryGetValue(gameObjectGuid, out var interactionsCount) &&
                    interactionsCount > 0)
                    _interacted.Add((go, interactionsCount));
            }

            // Parents first: an interacted object inside another one shows its own count.
            _interacted.Sort((a, b) => Depth(a.GameObject.transform).CompareTo(Depth(b.GameObject.transform)));

            foreach (var (go, interactionsCount) in _interacted)
            {
                go.GetComponentsInChildren(_renderers);

                foreach (var r in _renderers)
                {
                    var propertyBlock = GetOrCreateInteractionsPropertyBlock(r);
                    propertyBlock.SetInt(InteractionCount, interactionsCount);
                    propertyBlock.SetInt(MaxInteractionCount, _visibleResult.MaxInteractionCount);

                    SetAllSharedMaterials(r, _interactionHeatmapMaterial);
                    r.SetPropertyBlock(propertyBlock);
                }
            }
        }

        private void SetAllSharedMaterials(Renderer r, Material material)
        {
            r.GetSharedMaterials(_materials);
            for (var materialIdx = 0; materialIdx < _materials.Count; ++materialIdx)
                _materials[materialIdx] = material;
            r.SetSharedMaterials(_materials);
        }

        private static int Depth(Transform t)
        {
            var depth = 0;

            for (var parent = t.parent; parent != null; parent = parent.parent)
                depth++;

            return depth;
        }

        private MaterialPropertyBlock GetOrCreateInteractionsPropertyBlock(Renderer r)
        {
            if (_cachedInteractionsPropertyBlocks.TryGetValue(r.GetInstanceID(), out var propertyBlock))
            {
                return propertyBlock;
            }

            var newPropertyBlock = new MaterialPropertyBlock();
            _cachedInteractionsPropertyBlocks.Add(r.GetInstanceID(), newPropertyBlock);
            return newPropertyBlock;
        }

        public override void RemoveResult(InteractionHeatmapAnalysisResult result)
        {
            base.RemoveResult(result);

            if (result == _visibleResult)
            {
                _cachedInteractionsPropertyBlocks.Clear();
                SetVisibleResult(null);
            }
        }

        public override void HideResults()
        {
            SetVisibleResult(null);
        }

        public override IEnumerable<InteractionHeatmapAnalysisResult> VisibleResults =>
            _visibleResult == null ? Array.Empty<InteractionHeatmapAnalysisResult>() : new[] { _visibleResult };

        public override void ShowResult(InteractionHeatmapAnalysisResult result)
        {
            SetVisibleResult(result);
        }

        public void SetVisibleResult(InteractionHeatmapAnalysisResult result)
        {
            var prevVisibleResult = _visibleResult;

            _visibleResult = result;

            if (result == null && prevVisibleResult != null)
            {
                HeatmapMaterials.RestoreRecordMaterials(player.GetMainPlayerContext(), player);
            }
        }

        public InteractionHeatmapAnalysisResult GetVisibleResult()
        {
            return _visibleResult;
        }
    }
}