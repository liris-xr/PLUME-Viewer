using System.Collections.Generic;
using System.Linq;
using PLUME.Sample.Unity;

namespace PLUME.Viewer.Pickers
{
    /// <summary>A binding path of input actions recorded with values of one type.</summary>
    public sealed class RecordInputBinding
    {
        public string Path { get; }
        public InputAction.ValueOneofCase ValueType { get; }

        /// <summary>Names of the actions bound to the path, e.g. "Gaze Position".</summary>
        public IReadOnlyList<string> ActionNames { get; }

        public int SampleCount { get; }

        internal RecordInputBinding(string path, InputAction.ValueOneofCase valueType, IReadOnlyList<string> actionNames,
            int sampleCount)
        {
            Path = path;
            ValueType = valueType;
            ActionNames = actionNames;
            SampleCount = sampleCount;
        }
    }

    /// <summary>The input bindings of a record, listed once per record.</summary>
    public static class RecordInputBindings
    {
        private static Record _record;
        private static IReadOnlyList<RecordInputBinding> _bindings;

        public static IReadOnlyList<RecordInputBinding> For(Record record)
        {
            if (_record == record)
                return _bindings;

            _record = record;
            _bindings = record.InputActions
                .SelectMany(sample => sample.Payload.BindingPaths.Select(path => (Path: path, Action: sample.Payload)))
                .GroupBy(binding => (binding.Path, binding.Action.ValueCase))
                .Select(group => new RecordInputBinding(group.Key.Path, group.Key.ValueCase,
                    group.Select(binding => binding.Action.Name).Distinct().ToList(), group.Count()))
                .OrderBy(binding => binding.Path)
                .ToList();
            return _bindings;
        }
    }

    /// <summary>Suggests the binding a field starts with, among those recorded with its value type.</summary>
    public delegate RecordInputBinding InputBindingHint(IReadOnlyList<RecordInputBinding> bindings);

    public static class InputBindingHints
    {
        /// <summary>The first of these paths that the record has, in order of preference.</summary>
        public static InputBindingHint Paths(params string[] paths)
        {
            return bindings => paths.Select(path => bindings.FirstOrDefault(binding => binding.Path == path))
                .FirstOrDefault(binding => binding != null);
        }
    }
}
