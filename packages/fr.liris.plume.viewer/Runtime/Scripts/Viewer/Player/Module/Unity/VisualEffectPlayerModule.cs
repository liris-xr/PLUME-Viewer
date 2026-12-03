#if VFX_ENABLED
using System.Collections.Generic;
using PLUME.Sample.Unity;
using UnityEngine;
using UnityEngine.VFX;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Replays VFX Graph effects by re-simulating them from their asset with the recorded seed, property values,
    /// events and frame time steps. Effects never update on their own; the GPU simulation is not exactly the recorded
    /// one, but it follows the same steps.
    /// </summary>
    public class VisualEffectPlayerModule : PlayerModule
    {
        private readonly Dictionary<VisualEffect, bool> _paused = new();
        private readonly List<VisualEffect> _destroyed = new();

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case VisualEffectCreate visualEffectCreate:
                {
                    var effect = ctx.GetOrCreateComponentByIdentifier<VisualEffect>(visualEffectCreate.Component);
                    if (effect == null || _paused.ContainsKey(effect))
                        break;

                    // The recorded seeds are applied instead of new ones.
                    effect.pause = true;
                    effect.resetSeedOnPlay = false;
                    _paused[effect] = false;
                    break;
                }
                case VisualEffectDestroy visualEffectDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(visualEffectDestroy.Component);
                    break;
                }
                case VisualEffectUpdate update:
                {
                    var effect = ctx.GetOrCreateComponentByIdentifier<VisualEffect>(update.Component);
                    if (effect == null)
                        break;

                    if (update.HasEnabled)
                        effect.enabled = update.Enabled;
                    if (update.HasInitialEventName)
                        effect.initialEventName = update.InitialEventName;
                    if (update.HasStartSeed)
                        effect.startSeed = update.StartSeed;
                    if (update.VisualEffectAsset != null)
                        effect.visualEffectAsset =
                            ctx.GetOrDefaultAssetByIdentifier<VisualEffectAsset>(update.VisualEffectAsset);
                    if (update.HasPlayRate)
                        effect.playRate = update.PlayRate;
                    if (update.HasPause)
                        _paused[effect] = update.Pause;

                    foreach (var property in update.Properties)
                        ApplyProperty(ctx, effect, property);
                    break;
                }
                case VisualEffectEvent visualEffectEvent:
                {
                    var effect = ctx.GetOrCreateComponentByIdentifier<VisualEffect>(visualEffectEvent.Component);
                    if (effect == null)
                        break;

                    if (visualEffectEvent.EventCase == VisualEffectEvent.EventOneofCase.Reinit)
                        effect.Reinit();
                    else
                        effect.SendEvent(visualEffectEvent.SendEventName);
                    break;
                }
            }
        }

        public override void OnFramePlayed(PlayerContext ctx)
        {
            foreach (var (effect, paused) in _paused)
            {
                if (effect == null)
                {
                    _destroyed.Add(effect);
                    continue;
                }

                if (paused || !effect.isActiveAndEnabled)
                    continue;

                foreach (var deltaTime in ctx.FrameDeltaTimes)
                    effect.Simulate(deltaTime * effect.playRate);
            }

            foreach (var effect in _destroyed)
                _paused.Remove(effect);
            _destroyed.Clear();
        }

        // Restarted, for a replay going on from a keyframe to simulate them again from it.
        public override void ResetReplay()
        {
            foreach (var effect in _paused.Keys)
            {
                if (effect != null)
                    effect.Reinit();
            }

            _paused.Clear();
        }

        private static void ApplyProperty(PlayerContext ctx, VisualEffect effect, VisualEffectProperty property)
        {
            var name = property.Name;

            switch (property.ValueCase)
            {
                case VisualEffectProperty.ValueOneofCase.BoolValue:
                    effect.SetBool(name, property.BoolValue);
                    break;
                case VisualEffectProperty.ValueOneofCase.IntValue:
                    effect.SetInt(name, property.IntValue);
                    break;
                case VisualEffectProperty.ValueOneofCase.UintValue:
                    effect.SetUInt(name, property.UintValue);
                    break;
                case VisualEffectProperty.ValueOneofCase.FloatValue:
                    effect.SetFloat(name, property.FloatValue);
                    break;
                case VisualEffectProperty.ValueOneofCase.Vector2Value:
                    effect.SetVector2(name, property.Vector2Value.ToEngineType());
                    break;
                case VisualEffectProperty.ValueOneofCase.Vector3Value:
                    effect.SetVector3(name, property.Vector3Value.ToEngineType());
                    break;
                case VisualEffectProperty.ValueOneofCase.Vector4Value:
                    effect.SetVector4(name, property.Vector4Value.ToEngineType());
                    break;
                case VisualEffectProperty.ValueOneofCase.MatrixValue:
                    effect.SetMatrix4x4(name, property.MatrixValue.ToEngineType());
                    break;
                case VisualEffectProperty.ValueOneofCase.AnimationCurveValue:
                    effect.SetAnimationCurve(name, property.AnimationCurveValue.ToEngineType());
                    break;
                case VisualEffectProperty.ValueOneofCase.GradientValue:
                    effect.SetGradient(name, property.GradientValue.ToEngineType());
                    break;
                case VisualEffectProperty.ValueOneofCase.TextureValue:
                    effect.SetTexture(name, ctx.GetOrDefaultAssetByIdentifier<Texture>(property.TextureValue));
                    break;
                case VisualEffectProperty.ValueOneofCase.MeshValue:
                    effect.SetMesh(name, ctx.GetOrDefaultAssetByIdentifier<Mesh>(property.MeshValue));
                    break;
            }
        }
    }
}
#endif
