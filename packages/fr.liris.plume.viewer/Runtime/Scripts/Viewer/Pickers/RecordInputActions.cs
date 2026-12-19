using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using PLUME.Sample.Unity;
using UnityEngine;
using InputDevice = PLUME.Sample.Unity.InputDevice;

namespace PLUME.Viewer.Pickers
{
    /// <summary>An input action of a record, with the values of one type it recorded.</summary>
    public sealed class RecordInputAction
    {
        /// <summary>e.g. "XRI Head/Eye Gaze Position"</summary>
        public string Name { get; }

        public InputAction.ValueOneofCase ValueType { get; }

        /// <summary>Its non-empty binding paths, in recorded order.</summary>
        public IReadOnlyList<string> BindingPaths { get; }

        /// <summary>
        /// Its bindings as shown: when the record tells its bound controls, the paths bound to them, with their
        /// composite part, e.g. "first: &lt;EyeGaze&gt;/pose/position"; else its binding paths.
        /// </summary>
        public IReadOnlyList<string> Bindings { get; }

        public int SampleCount { get; }

        // The record's devices, telling the layouts that the layouts of its bindings are based on.
        private readonly IReadOnlyCollection<InputDevice> _devices;

        internal RecordInputAction(string name, InputAction.ValueOneofCase valueType,
            IReadOnlyList<string> bindingPaths, IReadOnlyList<string> bindings, int sampleCount,
            IReadOnlyCollection<InputDevice> devices)
        {
            Name = name;
            ValueType = valueType;
            BindingPaths = bindingPaths;
            Bindings = bindings;
            SampleCount = sampleCount;
            _devices = devices;
        }

        /// <summary>Whether one of its bindings names the control at this path, see
        /// <see cref="InputBindings.IsBoundTo"/>.</summary>
        public bool IsBoundTo(string path) => InputBindings.IsBoundTo(path, BindingPaths, _devices);
    }

    /// <summary>The input actions of a record, listed once per record, and their values read over time.</summary>
    public static class RecordInputActions
    {
        // The samples of each action, by name and value type, filtered once per record.
        private static readonly ConditionalWeakTable<Record,
            Dictionary<(string, InputAction.ValueOneofCase), IReadOnlySamplesSortedList<RawSample<InputAction>>>>
            SamplesPerRecord = new();

        /// <summary>The type of the values of a <see cref="RecordedInputAction{T}"/>.</summary>
        /// <exception cref="NotSupportedException">T is not a type an input action records.</exception>
        internal static InputAction.ValueOneofCase ValueTypeOf<T>() where T : struct =>
            typeof(T) == typeof(bool) ? InputAction.ValueOneofCase.Boolean
            : typeof(T) == typeof(int) ? InputAction.ValueOneofCase.Integer
            : typeof(T) == typeof(float) ? InputAction.ValueOneofCase.Float
            : typeof(T) == typeof(double) ? InputAction.ValueOneofCase.Double
            : typeof(T) == typeof(Vector2) ? InputAction.ValueOneofCase.Vector2
            : typeof(T) == typeof(Vector3) ? InputAction.ValueOneofCase.Vector3
            : typeof(T) == typeof(Quaternion) ? InputAction.ValueOneofCase.Quaternion
            : throw new NotSupportedException($"An input action records no {typeof(T).Name} values.");

        /// <summary>The value of an action held at <paramref name="time"/> (see <see cref="HeldAt"/>), or null.
        /// </summary>
        internal static T? ValueAt<T>(Record record, string action, ulong time) where T : struct
        {
            var sample = HeldAt(SamplesOf(record, action, ValueTypeOf<T>()), time)?.Payload;
            return sample?.ValueCase switch
            {
                null => null,
                InputAction.ValueOneofCase.Boolean => (T)(object)sample.Boolean,
                InputAction.ValueOneofCase.Integer => (T)(object)sample.Integer,
                InputAction.ValueOneofCase.Float => (T)(object)sample.Float,
                InputAction.ValueOneofCase.Double => (T)(object)sample.Double,
                InputAction.ValueOneofCase.Vector2 => (T)(object)sample.Vector2.ToEngineType(),
                InputAction.ValueOneofCase.Vector3 => (T)(object)sample.Vector3.ToEngineType(),
                _ => (T)(object)sample.Quaternion.ToEngineType()
            };
        }

        /// <summary>The samples of the record's action with values of this type, filtered once per record.</summary>
        internal static IReadOnlySamplesSortedList<RawSample<InputAction>> SamplesOf(Record record, string action,
            InputAction.ValueOneofCase valueType)
        {
            var perAction = SamplesPerRecord.GetValue(record, _ => new());
            lock (perAction)
            {
                if (!perAction.TryGetValue((action, valueType), out var samples))
                    perAction[(action, valueType)] = samples = SamplesOf(record.InputActions, action, valueType);
                return samples;
            }
        }

        /// <summary>The samples of the action with values of this type, e.g. Vector3 for a gaze position.</summary>
        internal static IReadOnlySamplesSortedList<RawSample<InputAction>> SamplesOf(
            IReadOnlySamplesSortedList<RawSample<InputAction>> inputActions, string action,
            InputAction.ValueOneofCase valueType) =>
            inputActions?.Where(s => s.Payload.Name == action && s.Payload.ValueCase == valueType);

        /// <summary>
        /// The sample in effect at a time: the last one before it, which holds until the next one since a value action
        /// only reports changes (e.g. a constant gaze origin is recorded once). Null when there is none, or when the
        /// action was canceled (e.g. a button released, tracking lost), whose value is a default one.
        /// </summary>
        internal static RawSample<InputAction> HeldAt(IReadOnlySamplesSortedList<RawSample<InputAction>> samples,
            ulong time)
        {
            var idx = samples.FirstIndexBeforeTimestamp(time);
            if (idx < 0)
                return null;

            var sample = samples[idx];
            return sample.Payload.Phase == InputActionPhase.Canceled ? null : sample;
        }

        private static Record _record;
        private static IReadOnlyList<RecordInputAction> _actions;

        public static IReadOnlyList<RecordInputAction> For(Record record)
        {
            if (_record == record)
                return _actions;

            _record = record;
            _actions = List(record.InputActions,
                record.OtherSamples.Select(s => s.Payload).OfType<InputActionControls>(),
                record.OtherSamples.Select(s => s.Payload).OfType<InputDevice>());
            return _actions;
        }

        /// <summary>The actions of these samples, one per name and value type, in order of name.</summary>
        /// <param name="controls">The controls the actions were bound to, telling their composite parts.</param>
        /// <param name="devices">The recorded devices, telling the layouts their layouts are based on.</param>
        public static IReadOnlyList<RecordInputAction> List(IEnumerable<RawSample<InputAction>> samples,
            IEnumerable<InputActionControls> controls, IEnumerable<InputDevice> devices = null)
        {
            var deviceList = (devices ?? Enumerable.Empty<InputDevice>()).ToList();
            // The composite part of each binding bound to a control, by action and binding index.
            var parts = controls
                .SelectMany(c => c.Controls.Select(control => (c.Action, control.BindingIndex, control.Part)))
                .GroupBy(part => part.Action)
                .ToDictionary(action => action.Key, action => action.GroupBy(part => (int)part.BindingIndex)
                    .ToDictionary(binding => binding.Key, binding => binding.First().Part));

            return samples.GroupBy(sample => (sample.Payload.Name, sample.Payload.ValueCase))
                .Select(action =>
                {
                    var paths = action.First().Payload.BindingPaths;
                    var bindings = parts.TryGetValue(action.Key.Name, out var bound)
                        ? bound.Where(binding => binding.Key < paths.Count && paths[binding.Key] != "")
                            .OrderBy(binding => binding.Key)
                            .Select(binding => binding.Value == ""
                                ? paths[binding.Key]
                                : $"{binding.Value}: {paths[binding.Key]}")
                        : paths.Where(path => path != "");
                    return new RecordInputAction(action.Key.Name, action.Key.ValueCase,
                        action.SelectMany(sample => sample.Payload.BindingPaths).Where(path => path != "").Distinct()
                            .ToList(), bindings.ToList(), action.Count(), deviceList);
                })
                .OrderBy(action => action.Name)
                .ToList();
        }
    }

    /// <summary>Suggests the action a field starts with, among those recorded with its value type.</summary>
    public delegate RecordInputAction InputActionHint(IReadOnlyList<RecordInputAction> actions);

    public static class InputActionHints
    {
        /// <summary>The first action with a binding naming the control at this path, e.g.
        /// "&lt;EyeGaze&gt;/pose/position" (see <see cref="RecordInputAction.IsBoundTo"/>).</summary>
        public static InputActionHint BoundTo(string path)
        {
            return actions => actions.FirstOrDefault(action => action.IsBoundTo(path));
        }
    }
}
