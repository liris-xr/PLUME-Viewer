#if PARTICLE_SYSTEM_ENABLED
using System.Collections.Generic;
using PLUME.Sample.Unity;
using UnityEngine;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Replays particle systems by re-simulating them: the settings come from the recorded source (prefab, or scene
    /// settings exported with the bundle), and each system is stepped with the recorded seed, events and frame time
    /// steps, which reproduces the recorded particles. Systems never update on their own.
    /// </summary>
    public class ParticleSystemPlayerModule : PlayerModule
    {
        private const string SceneSettingsFolder = "Assets/PLUME/Generated/ParticleSystems";

        private class Simulation
        {
            public bool Playing;
            public bool Paused;
            public bool Started;

            // The settings source last copied, copied again only when it changes: copying stops the system.
            public ParticleSystem Source;
        }

        private readonly Dictionary<ParticleSystem, Simulation> _simulations = new();
        private readonly List<ParticleSystem> _destroyed = new();
        private readonly HashSet<string> _reportedMissingSources = new();

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case ParticleSystemCreate particleSystemCreate:
                {
                    var system = ctx.GetOrCreateComponentByIdentifier<ParticleSystem>(particleSystemCreate.Component);
                    if (system == null || _simulations.ContainsKey(system))
                        break;

                    Freeze(system);
                    _simulations[system] = new Simulation();
                    break;
                }
                case ParticleSystemDestroy particleSystemDestroy:
                {
                    ctx.TryDestroyComponentByIdentifier(particleSystemDestroy.Component);
                    break;
                }
                case ParticleSystemUpdate update:
                {
                    var system = ctx.GetOrCreateComponentByIdentifier<ParticleSystem>(update.Component);
                    if (system == null)
                        break;

                    var source = FindSource(ctx, update);
                    _simulations.TryGetValue(system, out var simulation);
                    if (source != null && source != simulation?.Source)
                    {
                        ParticleSystemSettings.Copy(source, system);
                        Freeze(system);
                        if (simulation != null)
                        {
                            simulation.Source = source;
                            simulation.Started = false;
                        }
                    }

                    if (update.SubEmitters != null)
                        SetSubEmitters(ctx, system, update.SubEmitters);
                    break;
                }
                case ParticleSystemEvent particleSystemEvent:
                {
                    var system = ctx.GetOrCreateComponentByIdentifier<ParticleSystem>(particleSystemEvent.Component);
                    if (system != null && _simulations.TryGetValue(system, out var simulation))
                        PlayEvent(system, simulation, particleSystemEvent);
                    break;
                }
            }
        }

        public override void OnFramePlayed(PlayerContext ctx)
        {
            foreach (var (system, simulation) in _simulations)
            {
                if (system == null)
                {
                    _destroyed.Add(system);
                    continue;
                }

                if (!simulation.Playing || simulation.Paused)
                    continue;

                var deltaTimes = system.main.useUnscaledTime ? ctx.FrameUnscaledDeltaTimes : ctx.FrameDeltaTimes;

                // Children are stepped as systems of their own, as in the recorded application. Indexed: the list's
                // enumerator is allocated.
                for (var i = 0; i < deltaTimes.Count; i++)
                {
                    system.Simulate(deltaTimes[i], false, !simulation.Started, false);
                    simulation.Started = true;
                }
            }

            foreach (var system in _destroyed)
                _simulations.Remove(system);
            _destroyed.Clear();
        }

        public override void ResetReplay()
        {
            _simulations.Clear();
        }

        // A stopped system with auto seeding off: the replay alone drives it, with the recorded seed.
        private static void Freeze(ParticleSystem system)
        {
            system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = system.main;
            main.playOnAwake = false;
            system.useAutoRandomSeed = false;
        }

        private static void PlayEvent(ParticleSystem system, Simulation simulation, ParticleSystemEvent sample)
        {
            switch (sample.EventCase)
            {
                case ParticleSystemEvent.EventOneofCase.Play:
                    // A new seed starts a new simulation, the seed of a stopped system only being settable.
                    if (!simulation.Started || system.randomSeed != sample.Play.RandomSeed)
                    {
                        system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                        system.randomSeed = sample.Play.RandomSeed;
                        simulation.Started = false;
                    }

                    simulation.Playing = true;
                    simulation.Paused = false;
                    break;
                case ParticleSystemEvent.EventOneofCase.Pause:
                    simulation.Paused = true;
                    break;
                case ParticleSystemEvent.EventOneofCase.Stop:
                    system.Stop(false, sample.Stop.Clear
                        ? ParticleSystemStopBehavior.StopEmittingAndClear
                        : ParticleSystemStopBehavior.StopEmitting);
                    break;
                case ParticleSystemEvent.EventOneofCase.Clear:
                    system.Clear(false);
                    break;
                case ParticleSystemEvent.EventOneofCase.Emit:
                    system.Emit(sample.Emit.Count);
                    break;
                case ParticleSystemEvent.EventOneofCase.Simulate:
                    system.Simulate(sample.Simulate.Time, false, sample.Simulate.Restart,
                        sample.Simulate.FixedTimeStep);
                    simulation.Started = true;
                    break;
            }
        }

        private ParticleSystem FindSource(PlayerContext ctx, ParticleSystemUpdate update)
        {
            if (update.Source != null)
            {
                var prefab = ctx.GetOrDefaultAssetByIdentifier<GameObject>(update.Source);
                var source = prefab == null ? null : FindByPath(prefab.transform, update.SourcePath);
                return GetSourceSystem(source, ctx.Ids.GetAssetBundlePath(update.Source));
            }

            if (update.SourceSceneSystem == null)
                return null;

            // Exported with the bundle: a prefab per scene, holding a copy per system named by the system's GUID.
            var sceneGuid = update.SourceSceneSystem.SceneGuid;
            var componentGuid = update.SourceSceneSystem.ComponentGuid;
            var settingsPath = $"Custom:UnityEngine.GameObject, UnityEngine.CoreModule:{SceneSettingsFolder}/" +
                               $"{sceneGuid}.prefab:{sceneGuid}";
            var settings = ctx.GetOrDefaultAssetByBundlePath<GameObject>(settingsPath);
            var copy = settings == null ? null : settings.transform.Find(componentGuid);
            return GetSourceSystem(copy, settingsPath);
        }

        private ParticleSystem GetSourceSystem(Transform source, string sourcePath)
        {
            if (source != null && source.TryGetComponent<ParticleSystem>(out var system))
                return system;

            if (_reportedMissingSources.Add(sourcePath))
                Debug.LogWarning($"Particle system settings not found in '{sourcePath}': the system is replayed " +
                                 "with default settings. Rebuild the asset bundle to export the scenes' systems.");
            return null;
        }

        // Sibling indices from the root, as recorded.
        private static Transform FindByPath(Transform root, string path)
        {
            if (path.Length == 0)
                return root;

            foreach (var index in path.Split('/'))
            {
                var i = int.Parse(index);
                if (i >= root.childCount)
                    return null;
                root = root.GetChild(i);
            }

            return root;
        }

        private static void SetSubEmitters(PlayerContext ctx, ParticleSystem system,
            ParticleSystemUpdate.Types.SubEmitters subEmittersPayload)
        {
            var subEmitters = system.subEmitters;
            while (subEmitters.subEmittersCount > 0)
                subEmitters.RemoveSubEmitter(0);

            foreach (var subEmitter in subEmittersPayload.SubEmitters_)
            {
                var subSystem = ctx.GetOrCreateComponentByIdentifier<ParticleSystem>(subEmitter.System);
                if (subSystem == null)
                    continue;

                subEmitters.AddSubEmitter(subSystem, ToEngineType(subEmitter.Type),
                    (ParticleSystemSubEmitterProperties)subEmitter.Properties, subEmitter.EmitProbability);
            }
        }

        private static ParticleSystemSubEmitterType ToEngineType(SubEmitterType type)
        {
            return type switch
            {
                SubEmitterType.Birth => ParticleSystemSubEmitterType.Birth,
                SubEmitterType.Collision => ParticleSystemSubEmitterType.Collision,
                SubEmitterType.Death => ParticleSystemSubEmitterType.Death,
                SubEmitterType.Trigger => ParticleSystemSubEmitterType.Trigger,
                SubEmitterType.Manual => ParticleSystemSubEmitterType.Manual,
                _ => PayloadExtensions.UnspecifiedEnumValue<ParticleSystemSubEmitterType>(type)
            };
        }
    }
}
#endif
