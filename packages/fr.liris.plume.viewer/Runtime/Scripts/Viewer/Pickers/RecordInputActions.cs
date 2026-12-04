using System.Collections.Generic;
using System.Linq;
using PLUME.Sample.Unity;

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

        internal RecordInputAction(string name, InputAction.ValueOneofCase valueType,
            IReadOnlyList<string> bindingPaths, IReadOnlyList<string> bindings, int sampleCount)
        {
            Name = name;
            ValueType = valueType;
            BindingPaths = bindingPaths;
            Bindings = bindings;
            SampleCount = sampleCount;
        }
    }

    /// <summary>The input actions of a record, listed once per record.</summary>
    public static class RecordInputActions
    {
        private static Record _record;
        private static IReadOnlyList<RecordInputAction> _actions;

        public static IReadOnlyList<RecordInputAction> For(Record record)
        {
            if (_record == record)
                return _actions;

            _record = record;
            _actions = List(record.InputActions,
                record.OtherSamples.Select(s => s.Payload).OfType<InputActionControls>());
            return _actions;
        }

        /// <summary>The actions of these samples, one per name and value type, in order of name.</summary>
        /// <param name="controls">The controls the actions were bound to, telling their composite parts.</param>
        public static IReadOnlyList<RecordInputAction> List(IEnumerable<RawSample<InputAction>> samples,
            IEnumerable<InputActionControls> controls)
        {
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
                            .ToList(), bindings.ToList(), action.Count());
                })
                .OrderBy(action => action.Name)
                .ToList();
        }
    }

    /// <summary>Suggests the action a field starts with, among those recorded with its value type.</summary>
    public delegate RecordInputAction InputActionHint(IReadOnlyList<RecordInputAction> actions);

    public static class InputActionHints
    {
        /// <summary>The first action bound to this path.</summary>
        public static InputActionHint BoundTo(string path)
        {
            return actions => actions.FirstOrDefault(action => action.BindingPaths.Contains(path));
        }
    }
}
