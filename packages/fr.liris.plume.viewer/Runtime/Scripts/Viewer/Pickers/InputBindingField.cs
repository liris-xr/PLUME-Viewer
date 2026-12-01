using System.Collections.Generic;
using System.Linq;
using PLUME.Sample.Unity;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Dropdown choosing an input binding path among those the record has with values of the field's type, each shown
    /// with its actions and number of samples.
    /// </summary>
    public class InputBindingField : DropdownField
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<InputBindingField, UxmlTraits>
        {
        }

        public new class UxmlTraits : DropdownField.UxmlTraits
        {
            private readonly UxmlEnumAttributeDescription<InputAction.ValueOneofCase> _valueType = new()
                { name = "value-type" };

            public override void Init(VisualElement ve, IUxmlAttributes bag, CreationContext cc)
            {
                base.Init(ve, bag, cc);
                ((InputBindingField)ve).ValueType = _valueType.GetValueFromBag(bag, cc);
            }
        }

        // Choice of no binding, in the choices like the paths.
        private const string None = "None";

        /// <summary>The chosen binding path, empty for none.</summary>
        public string Path
        {
            // Empty too when set from UXML, which has no value.
            get => string.IsNullOrEmpty(this.value) || this.value == None ? "" : this.value;
            set => this.value = string.IsNullOrEmpty(value) ? None : value;
        }

        /// <summary>Type of the values of the bindings offered, e.g. Quaternion for a rotation.</summary>
        public InputAction.ValueOneofCase ValueType { get; set; }

        /// <summary>Binding chosen once the record is loaded, unless one was chosen before.</summary>
        public InputBindingHint Hint
        {
            get => _hint;
            set
            {
                _hint = value;
                Refresh();
            }
        }

        private InputBindingHint _hint;
        private bool _valueSet;
        private IReadOnlyList<RecordInputBinding> _bindings = new List<RecordInputBinding>();

        public InputBindingField()
        {
            formatListItemCallback = Describe;
            // The path alone once chosen: the actions and samples are only needed to choose.
            formatSelectedValueCallback = path => path == None ? Describe(path) : path;
            RegisterCallback<AttachToPanelEvent>(_ => Refresh());
            RegisterCallback<PointerDownEvent>(_ => Refresh(), TrickleDown.TrickleDown);
            this.RegisterValueChangedCallback(_ => _valueSet = true);
            SetValueWithoutNotify(None);
        }

        private void Refresh()
        {
            if (!ReplayObjects.IsAvailable)
                return;

            _bindings = RecordInputBindings.For(ReplayObjects.Record)
                .Where(binding => binding.ValueType == ValueType).ToList();
            var paths = _bindings.Select(binding => binding.Path).ToList();

            // A path set from elsewhere stays offered, even when not recorded.
            var current = Path;

            if (current.Length > 0 && !paths.Contains(current))
                paths.Insert(0, current);

            paths.Insert(0, None);
            choices = paths;
            tooltip = _bindings.Count == 0 ? $"The record has no input binding of {ValueType} values" : "";

            // Also redisplays the value, whose text depends on the bindings.
            SetValueWithoutNotify(!_valueSet && _hint?.Invoke(_bindings) is { } hinted ? hinted.Path
                : current.Length > 0 ? current : None);
        }

        private string Describe(string path)
        {
            if (path == None)
                return _bindings.Count == 0 ? "None (none recorded)" : "None";

            var binding = _bindings.FirstOrDefault(b => b.Path == path);
            return binding == null
                ? $"{path}   (not recorded)"
                : $"{path}   ({string.Join(", ", binding.ActionNames)}, {binding.SampleCount} samples)";
        }
    }
}
#pragma warning restore CS0618
