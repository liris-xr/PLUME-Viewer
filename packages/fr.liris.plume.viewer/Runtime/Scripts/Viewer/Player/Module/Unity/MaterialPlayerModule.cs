using System.Collections.Generic;
using PLUME.Sample.Unity;
using UnityEngine;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Replays the materials created at runtime, the material property changes and the renderer property blocks.
    /// Bundle materials changed by the record are restored on reset, before the record is played again.
    /// </summary>
    public class MaterialPlayerModule : PlayerModule
    {
        private readonly HashSet<Material> _created = new();

        // Bundle materials changed by the record, with a copy of their original state.
        private readonly Dictionary<Material, Material> _originals = new();

        // Created on first use: Unity objects cannot be created by a MonoBehaviour's field initializers.
        private MaterialPropertyBlock _block;

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case MaterialCreate materialCreate:
                {
                    if (ctx.HasRuntimeAsset(materialCreate.Material))
                        break;

                    var material = CreateMaterial(ctx, materialCreate);
                    if (material == null)
                        break;

                    _created.Add(material);
                    ctx.AddRuntimeAsset(materialCreate.Material, material);
                    break;
                }
                case MaterialDestroy materialDestroy:
                {
                    var material = ctx.GetOrDefaultAssetByIdentifier<Material>(materialDestroy.Material);
                    ctx.RemoveRuntimeAsset(materialDestroy.Material);

                    if (material != null && _created.Remove(material))
                        Destroy(material);
                    break;
                }
                case MaterialUpdate materialUpdate:
                {
                    var material = ctx.GetOrDefaultAssetByIdentifier<Material>(materialUpdate.Material);
                    if (material == null)
                        break;

                    if (!_created.Contains(material) && !_originals.ContainsKey(material))
                        _originals[material] = new Material(material);

                    ApplyUpdate(ctx, material, materialUpdate);
                    break;
                }
                case RendererPropertyBlockUpdate blockUpdate:
                {
                    var renderer = ctx.GetOrCreateComponentByIdentifier<Renderer>(blockUpdate.Component);
                    if (renderer == null)
                        break;

                    _block ??= new MaterialPropertyBlock();
                    _block.Clear();
                    // Indexed: a RepeatedField's enumerator is allocated.
                    for (var i = 0; i < blockUpdate.Properties.Count; i++)
                        ApplyProperty(ctx, _block, blockUpdate.Properties[i]);

                    var block = blockUpdate.Properties.Count == 0 ? null : _block;
                    if (blockUpdate.MaterialIndex < 0)
                        renderer.SetPropertyBlock(block);
                    else
                        renderer.SetPropertyBlock(block, blockUpdate.MaterialIndex);
                    break;
                }
            }
        }

        public override void ResetReplay()
        {
            foreach (var (material, original) in _originals)
            {
                if (material != null)
                {
                    material.shader = original.shader;
                    material.CopyPropertiesFromMaterial(original);
                    material.shaderKeywords = original.shaderKeywords;
                    material.renderQueue = original.renderQueue;
                }

                Destroy(original);
            }

            foreach (var material in _created)
                Destroy(material);

            _originals.Clear();
            _created.Clear();
        }

        private static Material CreateMaterial(PlayerContext ctx, MaterialCreate materialCreate)
        {
            if (materialCreate.SourceMaterial != null)
            {
                var source = ctx.GetOrDefaultAssetByIdentifier<Material>(materialCreate.SourceMaterial);
                return source == null ? null : new Material(source);
            }

            var shader = ctx.GetOrDefaultAssetByIdentifier<Shader>(materialCreate.Shader);
            return shader == null ? null : new Material(shader);
        }

        private static void ApplyUpdate(PlayerContext ctx, Material material, MaterialUpdate materialUpdate)
        {
            if (materialUpdate.Shader != null)
            {
                var shader = ctx.GetOrDefaultAssetByIdentifier<Shader>(materialUpdate.Shader);
                if (shader != null)
                    material.shader = shader;
            }

            if (materialUpdate.HasRenderQueue)
                material.renderQueue = materialUpdate.RenderQueue;

            for (var i = 0; i < materialUpdate.Properties.Count; i++)
            {
                var property = materialUpdate.Properties[i];
                switch (property.ValueCase)
                {
                    case MaterialProperty.ValueOneofCase.FloatValue:
                        material.SetFloat(property.Name, property.FloatValue);
                        break;
                    case MaterialProperty.ValueOneofCase.IntValue:
                        material.SetInteger(property.Name, property.IntValue);
                        break;
                    case MaterialProperty.ValueOneofCase.ColorValue:
                        material.SetColor(property.Name, property.ColorValue.ToEngineType());
                        break;
                    case MaterialProperty.ValueOneofCase.VectorValue:
                        material.SetVector(property.Name, property.VectorValue.ToEngineType());
                        break;
                    case MaterialProperty.ValueOneofCase.TextureValue:
                        material.SetTexture(property.Name,
                            ctx.GetOrDefaultAssetByIdentifier<Texture>(property.TextureValue));
                        break;
                    case MaterialProperty.ValueOneofCase.TextureScaleOffsetValue:
                        var scaleOffset = property.TextureScaleOffsetValue.ToEngineType();
                        material.SetTextureScale(property.Name, new Vector2(scaleOffset.x, scaleOffset.y));
                        material.SetTextureOffset(property.Name, new Vector2(scaleOffset.z, scaleOffset.w));
                        break;
                }
            }

            foreach (var keyword in materialUpdate.EnabledKeywords)
                material.EnableKeyword(keyword);
            foreach (var keyword in materialUpdate.DisabledKeywords)
                material.DisableKeyword(keyword);
        }

        private static void ApplyProperty(PlayerContext ctx, MaterialPropertyBlock block, MaterialProperty property)
        {
            switch (property.ValueCase)
            {
                case MaterialProperty.ValueOneofCase.FloatValue:
                    block.SetFloat(property.Name, property.FloatValue);
                    break;
                case MaterialProperty.ValueOneofCase.IntValue:
                    block.SetInteger(property.Name, property.IntValue);
                    break;
                case MaterialProperty.ValueOneofCase.ColorValue:
                    block.SetColor(property.Name, property.ColorValue.ToEngineType());
                    break;
                case MaterialProperty.ValueOneofCase.VectorValue:
                    block.SetVector(property.Name, property.VectorValue.ToEngineType());
                    break;
                case MaterialProperty.ValueOneofCase.TextureValue:
                    var texture = ctx.GetOrDefaultAssetByIdentifier<Texture>(property.TextureValue);
                    if (texture != null)
                        block.SetTexture(property.Name, texture);
                    break;
            }
        }
    }
}
