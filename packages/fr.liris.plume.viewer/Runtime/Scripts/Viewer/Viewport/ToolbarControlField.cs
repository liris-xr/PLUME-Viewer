using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// Draws a view's <see cref="ToolbarControlSpec"/>: a number field followed by its unit, or a toggle. Given the
    /// spec again whenever the view changes it, it is rebuilt only when it is another control.
    /// </summary>
    public sealed class ToolbarControlField : VisualElement
    {
        private ToolbarControlSpec? _spec;
        private BaseField<float> _number;
        private Toggle _toggle;

        public ToolbarControlField()
        {
            AddToClassList("toolbar-control");
            style.display = DisplayStyle.None;
        }

        public void Show(ToolbarControlSpec? spec)
        {
            style.display = spec == null ? DisplayStyle.None : DisplayStyle.Flex;
            if (spec is not { } shown)
            {
                _spec = null;
                return;
            }

            if (_spec is not { } last || last.Kind != shown.Kind || last.Label != shown.Label || last.Unit != shown.Unit)
                Build(shown);

            _spec = shown;
            // Not under the user's typing.
            if (_number != null && !_number.value.Equals(shown.Value) &&
                !(panel?.focusController?.focusedElement is VisualElement focused && _number.Contains(focused)))
                _number.SetValueWithoutNotify(shown.Value);
            _toggle?.SetValueWithoutNotify(shown.Value != 0);
        }

        private void Build(ToolbarControlSpec spec)
        {
            Clear();
            _number = null;
            _toggle = null;
            if (spec.Kind == ToolbarControlKind.Toggle)
            {
                _toggle = new Toggle(spec.Label + ":");
                _toggle.RegisterValueChangedCallback(evt => Set(evt.newValue ? 1 : 0));
                Add(_toggle);
                return;
            }

            _number = new FloatField(spec.Label + ":") { isDelayed = true };
            _number.RegisterValueChangedCallback(evt => Set(evt.newValue));
            Add(_number);
            if (string.IsNullOrEmpty(spec.Unit))
                return;

            var unit = new Label(spec.Unit);
            unit.AddToClassList("toolbar-control__unit");
            Add(unit);
        }

        private void Set(float value)
        {
            if (_spec is { } spec)
                spec.Changed?.Invoke(Mathf.Clamp(value, spec.Min, spec.Max));
        }
    }
}
