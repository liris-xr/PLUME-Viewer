using System.Linq;
using PLUME.Sample.Unity;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Field of an input action, chosen in a <see cref="PickerWindow{T}"/> among those the record has with values of
    /// the field's type, each shown with its bindings and number of samples. Its value is the action's name, empty for
    /// none.
    /// </summary>
    public class InputActionField : BaseField<string>
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<InputActionField, UxmlTraits>
        {
        }

        public new class UxmlTraits : BaseFieldTraits<string, UxmlStringAttributeDescription>
        {
            private readonly UxmlEnumAttributeDescription<InputAction.ValueOneofCase> _valueType = new()
                { name = "value-type" };

            public override void Init(VisualElement ve, IUxmlAttributes bag, CreationContext cc)
            {
                base.Init(ve, bag, cc);
                ((InputActionField)ve).ValueType = _valueType.GetValueFromBag(bag, cc);
            }
        }

        private const string StyleSheetPath = "UI/Styles/picker";

        private readonly PickerBox _box;
        private InputActionHint _hint;
        private bool _valueSet;

        /// <summary>The chosen action's name, empty for none.</summary>
        public string ActionName
        {
            get => value ?? "";
            set => this.value = value ?? "";
        }

        /// <summary>Type of the values of the actions offered, e.g. Quaternion for a rotation.</summary>
        public InputAction.ValueOneofCase ValueType { get; set; }

        /// <summary>Action chosen once the record is loaded, unless one was chosen before.</summary>
        public InputActionHint Hint
        {
            get => _hint;
            set
            {
                _hint = value;
                Refresh();
            }
        }

        public InputActionField() : this(null)
        {
        }

        public InputActionField(string label) : base(label, new VisualElement())
        {
            styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            AddToClassList("picker-field");
            _box = new PickerBox(OpenWindow, () => value = "");
            this.Q(className: inputUssClassName).Add(_box);
            this.RegisterValueChangedCallback(_ => _valueSet = true);
            RegisterCallback<AttachToPanelEvent>(_ => Refresh());
            // The record may be loaded after the field is shown: its hint and actions come with it.
            schedule.Execute(Refresh).Every(500).Until(() => ReplayObjects.IsAvailable);
            SetValueWithoutNotify("");
        }

        public override void SetValueWithoutNotify(string newValue)
        {
            base.SetValueWithoutNotify(newValue ?? "");
            Refresh();
        }

        private RecordInputAction[] Actions()
        {
            return RecordInputActions.For(ReplayObjects.Record).Where(action => action.ValueType == ValueType)
                .ToArray();
        }

        private void Refresh()
        {
            if (_box == null)
                return;

            if (!ReplayObjects.IsAvailable)
            {
                _box.Show(ActionName.Length > 0 ? ActionName : "None", ActionName.Length == 0);
                return;
            }

            var actions = Actions();

            if (!_valueSet && _hint?.Invoke(actions) is { } hinted && hinted.Name != ActionName)
            {
                // A suggestion, not the user's choice.
                base.SetValueWithoutNotify(hinted.Name);
            }

            if (ActionName.Length == 0)
            {
                _box.Show("None", true);
                return;
            }

            var action = actions.FirstOrDefault(a => a.Name == ActionName);
            _box.Show(ActionName, false, action == null
                ? $"{ActionName}\nNot recorded with {ValueType} values"
                : $"{ActionName}\n{string.Join(", ", action.Bindings)} · {action.SampleCount} samples");
        }

        private void OpenWindow()
        {
            if (!ReplayObjects.IsAvailable)
                return;

            var actions = Actions();
            // As wide as the longest name, roughly: the bindings take the rest.
            var actionWidth = Mathf.Clamp(16 + 7 * actions.Select(a => a.Name.Length).DefaultIfEmpty(0).Max(), 100, 260);
            PickerWindow<RecordInputAction>.Show(panel.visualTree, new PickerRequest<RecordInputAction>
            {
                Title = (label ?? "Input action").TrimEnd(':', ' '),
                Items = () => actions,
                Key = action => action.Name,
                Columns = new[]
                {
                    new PickerColumn<RecordInputAction>
                    {
                        Title = "Action", Width = actionWidth, Text = action => action.Name,
                        Values = action => new[] { action.Name }, SortKey = action => action.Name
                    },
                    new PickerColumn<RecordInputAction>
                    {
                        Title = "Bindings", Width = 300, Stretch = true, Text = action => string.Join(", ", action.Bindings),
                        // Every recorded path, bound or not: filtering on "<EyeGaze>" finds the gaze action.
                        Values = action => action.BindingPaths.Concat(action.Bindings),
                        SortKey = action => string.Join(", ", action.Bindings)
                    },
                    new PickerColumn<RecordInputAction>
                    {
                        Title = "Samples", Width = 70, Text = action => action.SampleCount.ToString(),
                        SortKey = action => action.SampleCount
                    }
                },
                Tooltip = action => $"{action.Name}\n{string.Join("\n", action.Bindings)}\n{action.ValueType} values",
                EmptyText = $"The record has no input action of {ValueType} values",
                Selection = ActionName.Length > 0 ? new[] { ActionName } : new string[0],
                Confirmed = picked =>
                {
                    if (picked.Count > 0)
                        value = picked[0].Name;
                }
            });
        }
    }
}
#pragma warning restore CS0618
