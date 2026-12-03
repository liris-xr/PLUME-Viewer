using System;
using System.Collections.Generic;
using System.Reflection;
using PLUME.Sample.Unity.URP;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using RecordedVolumeParameter = PLUME.Sample.Unity.URP.VolumeParameter;
using VolumeParameter = UnityEngine.Rendering.VolumeParameter;

namespace PLUME.Viewer.Player.Module.Unity
{
    /// <summary>
    /// Replays volumes, and the profiles created at runtime with their volume component overrides.
    /// </summary>
    public class VolumePlayerModule : PlayerModule
    {
        private readonly HashSet<VolumeProfile> _created = new();

        // Looked up once per type rather than for every replayed parameter: the fields of a parameter by component type
        // and name (null when not found), and the value type and property of a parameter type.
        private static readonly Dictionary<(Type, string), FieldInfo[]> FieldPaths = new();
        private static readonly Dictionary<Type, (Type ValueType, PropertyInfo Value)> ParameterValues = new();

        public override void PlaySample(PlayerContext ctx, RawSample rawSample)
        {
            switch (rawSample.Payload)
            {
                case VolumeCreate volumeCreate:
                    ctx.GetOrCreateComponentByIdentifier<Volume>(volumeCreate.Component);
                    break;
                case VolumeDestroy volumeDestroy:
                    ctx.TryDestroyComponentByIdentifier(volumeDestroy.Component);
                    break;
                case VolumeUpdate volumeUpdate:
                {
                    var volume = ctx.GetOrCreateComponentByIdentifier<Volume>(volumeUpdate.Component);
                    if (volume == null)
                        break;

                    if (volumeUpdate.HasEnabled)
                        volume.enabled = volumeUpdate.Enabled;
                    if (volumeUpdate.HasIsGlobal)
                        volume.isGlobal = volumeUpdate.IsGlobal;
                    if (volumeUpdate.HasBlendDistance)
                        volume.blendDistance = volumeUpdate.BlendDistance;
                    if (volumeUpdate.HasWeight)
                        volume.weight = volumeUpdate.Weight;
                    if (volumeUpdate.HasPriority)
                        volume.priority = volumeUpdate.Priority;
                    if (volumeUpdate.SharedProfile != null)
                        volume.sharedProfile =
                            ctx.GetOrDefaultAssetByIdentifier<VolumeProfile>(volumeUpdate.SharedProfile);
                    if (volumeUpdate.Profile != null)
                        volume.profile = ctx.GetOrDefaultAssetByIdentifier<VolumeProfile>(volumeUpdate.Profile);
                    break;
                }
                case VolumeProfileCreate profileCreate:
                {
                    if (ctx.HasRuntimeAsset(profileCreate.Profile))
                        break;

                    var source = profileCreate.Source == null
                        ? null
                        : ctx.GetOrDefaultAssetByIdentifier<VolumeProfile>(profileCreate.Source);
                    var profile = CreateProfile(source);
                    _created.Add(profile);
                    ctx.AddRuntimeAsset(profileCreate.Profile, profile);
                    break;
                }
                case VolumeProfileDestroy profileDestroy:
                {
                    var profile = ctx.GetOrDefaultAssetByIdentifier<VolumeProfile>(profileDestroy.Profile);
                    ctx.RemoveRuntimeAsset(profileDestroy.Profile);

                    if (profile != null && _created.Remove(profile))
                        DestroyProfile(profile);
                    break;
                }
                case VolumeComponentUpdate componentUpdate:
                {
                    var profile = ctx.GetOrDefaultAssetByIdentifier<VolumeProfile>(componentUpdate.Profile);
                    var type = RecordTypes.Find<VolumeComponent>(componentUpdate.Type);
                    if (profile == null || type == null)
                        break;

                    if (!profile.TryGet(type, out VolumeComponent component))
                        component = profile.Add(type);

                    if (componentUpdate.HasActive)
                        component.active = componentUpdate.Active;

                    foreach (var parameter in componentUpdate.Parameters)
                        ApplyParameter(ctx, component, parameter);
                    break;
                }
            }
        }

        public override void ResetReplay()
        {
            foreach (var profile in _created)
                DestroyProfile(profile);
            _created.Clear();
        }

        // Like Volume.profile: the components are copied too, so that overriding them leaves the source untouched.
        private static VolumeProfile CreateProfile(VolumeProfile source)
        {
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();

            if (source != null)
            {
                foreach (var component in source.components)
                    profile.components.Add(Instantiate(component));
            }

            return profile;
        }

        private static void DestroyProfile(VolumeProfile profile)
        {
            if (profile == null)
                return;

            foreach (var component in profile.components)
                Destroy(component);
            Destroy(profile);
        }

        private static void ApplyParameter(PlayerContext ctx, VolumeComponent component,
            RecordedVolumeParameter recorded)
        {
            var parameter = FindParameter(component, recorded.Name);
            if (parameter == null)
                return;

            parameter.overrideState = recorded.OverrideState;

            // Every parameter derives from VolumeParameter<T>, whose value is set as a T.
            if (!ParameterValues.TryGetValue(parameter.GetType(), out var access))
            {
                var type = parameter.GetType();
                while (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(VolumeParameter<>))
                    type = type.BaseType!;

                ParameterValues[parameter.GetType()] =
                    access = (type.GetGenericArguments()[0], type.GetProperty("value"));
            }

            var valueType = access.ValueType;
            var value = ToValue(ctx, recorded, valueType);

            // A null object is a reference set to none.
            var assignable = value == null
                ? recorded.ValueCase == RecordedVolumeParameter.ValueOneofCase.ObjectValue && !valueType.IsValueType
                : valueType.IsInstanceOfType(value);

            if (assignable)
                access.Value!.SetValue(parameter, value);
        }

        // A field path (nested fields joined with '.'), or the index of the parameter when the recorder had no name.
        private static VolumeParameter FindParameter(VolumeComponent component, string name)
        {
            if (int.TryParse(name, out var index))
                return index >= 0 && index < component.parameters.Count ? component.parameters[index] : null;

            var key = (component.GetType(), name);
            if (!FieldPaths.TryGetValue(key, out var path))
                FieldPaths[key] = path = FindFieldPath(component.GetType(), name);

            if (path == null)
                return null;

            object target = component;
            foreach (var field in path)
                target = target == null ? null : field.GetValue(target);

            return target as VolumeParameter;
        }

        // By the declared types of the fields, which are those of the parameters and of the objects holding them.
        private static FieldInfo[] FindFieldPath(Type componentType, string name)
        {
            var fieldNames = name.Split('.');
            var path = new FieldInfo[fieldNames.Length];
            var type = componentType;

            for (var i = 0; i < fieldNames.Length; i++)
            {
                path[i] = type.GetField(fieldNames[i],
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (path[i] == null)
                    return null;
                type = path[i].FieldType;
            }

            return path;
        }

        private static object ToValue(PlayerContext ctx, RecordedVolumeParameter recorded, Type valueType)
        {
            switch (recorded.ValueCase)
            {
                case RecordedVolumeParameter.ValueOneofCase.FloatValue:
                    return recorded.FloatValue;
                case RecordedVolumeParameter.ValueOneofCase.IntValue:
                    if (valueType.IsEnum)
                        return Enum.ToObject(valueType, recorded.IntValue);
                    if (valueType == typeof(LayerMask))
                        return (LayerMask)recorded.IntValue;
                    return recorded.IntValue;
                case RecordedVolumeParameter.ValueOneofCase.BoolValue:
                    return recorded.BoolValue;
                case RecordedVolumeParameter.ValueOneofCase.ColorValue:
                    return recorded.ColorValue.ToEngineType();
                case RecordedVolumeParameter.ValueOneofCase.VectorValue:
                {
                    var vector = recorded.VectorValue.ToEngineType();
                    if (valueType == typeof(Vector2))
                        return (Vector2)vector;
                    if (valueType == typeof(Vector3))
                        return (Vector3)vector;
                    return vector;
                }
                case RecordedVolumeParameter.ValueOneofCase.ObjectValue:
                    return ctx.GetOrDefaultAssetByIdentifier<Object>(recorded.ObjectValue);
                default:
                    return null;
            }
        }
    }
}
