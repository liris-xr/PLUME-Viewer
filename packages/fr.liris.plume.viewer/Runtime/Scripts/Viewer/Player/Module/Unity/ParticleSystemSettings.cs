#if PARTICLE_SYSTEM_ENABLED
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Copies a particle system's settings to another one: every settable property of its modules (discovered by
    /// reflection, so new Unity versions' settings are copied too), the bursts and sprites, which are not properties,
    /// and its renderer's own properties.
    /// </summary>
    public static class ParticleSystemSettings
    {
        private const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance;

        private static readonly (PropertyInfo Module, PropertyInfo[] Properties)[] Modules = typeof(ParticleSystem)
            .GetProperties(Public)
            .Where(p => p.PropertyType.IsValueType && p.PropertyType.Name.EndsWith("Module"))
            .Select(p => (p, GetSettableProperties(p.PropertyType, Public)))
            .ToArray();

        // Declared only: the properties inherited from Renderer (materials, bounds...) are the record's.
        private static readonly PropertyInfo[] RendererProperties =
            GetSettableProperties(typeof(ParticleSystemRenderer), Public | BindingFlags.DeclaredOnly);

        private static readonly HashSet<string> ReportedFailures = new();

        public static void Copy(ParticleSystem source, ParticleSystem target)
        {
            foreach (var (module, properties) in Modules)
                CopyProperties(module.GetValue(source), module.GetValue(target), properties);

            var bursts = new ParticleSystem.Burst[source.emission.burstCount];
            source.emission.GetBursts(bursts);
            target.emission.SetBursts(bursts);

            var sourceSprites = source.textureSheetAnimation;
            if (sourceSprites.mode == ParticleSystemAnimationMode.Sprites)
            {
                var targetSprites = target.textureSheetAnimation;
                while (targetSprites.spriteCount > 0)
                    targetSprites.RemoveSprite(0);

                // Unset sprite slots are null, which AddSprite refuses.
                for (var i = 0; i < sourceSprites.spriteCount; i++)
                {
                    var sprite = sourceSprites.GetSprite(i);
                    if (sprite != null)
                        targetSprites.AddSprite(sprite);
                }
            }

            var sourceRenderer = source.GetComponent<ParticleSystemRenderer>();
            var targetRenderer = target.GetComponent<ParticleSystemRenderer>();
            CopyProperties(sourceRenderer, targetRenderer, RendererProperties);
            targetRenderer.sharedMaterials = sourceRenderer.sharedMaterials;
        }

        private static PropertyInfo[] GetSettableProperties(Type type, BindingFlags flags) => type.GetProperties(flags)
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 &&
                        !p.IsDefined(typeof(ObsoleteAttribute), true))
            .ToArray();

        // A setting the target refuses (e.g. depending on another module) is skipped, reported once.
        private static void CopyProperties(object source, object target, IEnumerable<PropertyInfo> properties)
        {
            foreach (var property in properties)
            {
                try
                {
                    property.SetValue(target, property.GetValue(source));
                }
                catch (Exception e)
                {
                    var name = $"{property.DeclaringType?.Name}.{property.Name}";
                    if (ReportedFailures.Add(name))
                        Debug.LogWarning($"Particle system setting {name} is not replayed: {e.InnerException ?? e}");
                }
            }
        }
    }
}
#endif
