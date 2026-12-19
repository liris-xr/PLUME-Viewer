using System.Collections.Generic;
using PLUME.Sample.Unity;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Replays the materials created at runtime, the material property changes and the renderer property blocks. The
    /// bundle's materials are shared by every replay, e.g. the main one and an analysis' copy: one the record changes is
    /// changed in an instance of the replay's own instead, which its renderers, UI graphics, terrains and skybox then
    /// use, and are given the bundle's back on reset, before the record is played again.
    /// </summary>
    public class MaterialPlayerModule : PlayerModule
    {
        private readonly HashSet<Material> _created = new();

        // The replay's instances of the bundle materials the record changed, with the bundle's and its identifier.
        private readonly Dictionary<Material, (Material Bundle, AssetIdentifier Id)> _instances = new();

        // The replay of the instances.
        private PlayerContext _instancesContext;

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
                        CoreUtils.Destroy(material);
                    break;
                }
                case MaterialUpdate materialUpdate:
                {
                    var material = ctx.GetOrDefaultAssetByIdentifier<Material>(materialUpdate.Material);
                    if (material == null)
                        break;

                    if (!_created.Contains(material) && !_instances.ContainsKey(material))
                        material = Instantiate(ctx, materialUpdate.Material, material);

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
            foreach (var (instance, (bundle, id)) in _instances)
            {
                Replace(_instancesContext, instance, bundle);
                _instancesContext.RemoveRuntimeAsset(id);
                _instancesContext.TryAddAssetIdentifierCorrespondence(id, bundle);
                CoreUtils.Destroy(instance);
            }

            foreach (var material in _created)
                CoreUtils.Destroy(material);

            _instances.Clear();
            _instancesContext = null;
            _created.Clear();
        }

        // The replay's instance of a bundle material, in its place: found by its identifier from now on, and used by
        // what used the bundle's.
        private Material Instantiate(PlayerContext ctx, AssetIdentifier id, Material bundle)
        {
            var instance = new Material(bundle) { name = bundle.name };
            _instances.Add(instance, (bundle, id));
            _instancesContext = ctx;
            ctx.AddRuntimeAsset(id, instance);
            Replace(ctx, bundle, instance);
            return instance;
        }

        // Makes what the replay draws with one material draw with another: its renderers, UI graphics and terrains,
        // and the skybox while the replay has the scene (see GlobalRenderState otherwise).
        private static void Replace(PlayerContext ctx, Material material, Material by)
        {
            foreach (var component in ctx.GetAllComponents())
            {
                switch (component)
                {
                    case Renderer r:
                        var materials = r.sharedMaterials;
                        var replaced = false;
                        for (var i = 0; i < materials.Length; i++)
                        {
                            if (materials[i] != material)
                                continue;
                            materials[i] = by;
                            replaced = true;
                        }

                        if (replaced)
                            r.sharedMaterials = materials;
                        break;
                    case Graphic graphic when graphic.material == material:
                        graphic.material = by;
                        break;
                    case Terrain terrain when terrain.materialTemplate == material:
                        terrain.materialTemplate = by;
                        break;
                }
            }

            if (ctx.IsActive() && RenderSettings.skybox == material)
                RenderSettings.skybox = by;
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
