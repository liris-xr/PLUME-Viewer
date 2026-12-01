#if HDRP_ENABLED
using System.Reflection;
using PLUME.Sample.Unity.HDRP;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;
using ProxyShape = UnityEngine.Rendering.HighDefinition.ProxyShape;

namespace PLUME.Viewer.Player.Module.Unity.HDRP
{
    public class ReflectionProxyVolumePlayerModule : PlayerModule
    {
        // ProxyVolume.shape has no public setter.
        private static readonly FieldInfo ShapeField =
            typeof(ProxyVolume).GetField("m_Shape", BindingFlags.Instance | BindingFlags.NonPublic);

        private static bool _reportedMissingShapeField;

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case ReflectionProxyVolumeCreate proxyVolumeCreate:
                {
                    ctx.GetOrCreateComponentByIdentifier<ReflectionProxyVolumeComponent>(proxyVolumeCreate.Component);
                    break;
                }
                case ReflectionProxyVolumeDestroy proxyVolumeDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(proxyVolumeDestroy.Component);
                    break;
                }
                case ReflectionProxyVolumeUpdate update:
                {
                    var component =
                        ctx.GetOrCreateComponentByIdentifier<ReflectionProxyVolumeComponent>(update.Component);
                    if (component == null)
                        break;

                    if (update.HasEnabled)
                        component.enabled = update.Enabled;

                    var proxy = component.proxyVolume;
                    if (update.HasShape)
                        SetShape(proxy, update.Shape.ToEngineType());
                    if (update.BoxSize != null)
                        proxy.boxSize = update.BoxSize.ToEngineType();
                    if (update.HasSphereRadius)
                        proxy.sphereRadius = update.SphereRadius;
                    break;
                }
            }
        }

        private static void SetShape(ProxyVolume proxy, ProxyShape shape)
        {
            if (ShapeField != null)
            {
                ShapeField.SetValue(proxy, shape);
            }
            else if (!_reportedMissingShapeField)
            {
                _reportedMissingShapeField = true;
                Debug.LogWarning("This HDRP version has no ProxyVolume.m_Shape field: reflection proxy volume shapes " +
                                 "are replayed as boxes.");
            }
        }
    }
}
#endif
