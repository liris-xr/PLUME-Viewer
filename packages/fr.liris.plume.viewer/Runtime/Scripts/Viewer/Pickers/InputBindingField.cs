using System.Linq;
using PLUME.Sample.Unity;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Field of an input binding path, chosen in a <see cref="PickerWindow{T}"/> among those the record has with
    /// values of the field's type, each shown with its device, actions and number of samples. Its value is the path,
    /// empty for none.
    /// </summary>
    public class InputBindingField : BaseField<string>
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<InputBindingField, UxmlTraits>
        {
        }

        public new class UxmlTraits : BaseFieldTraits<string, UxmlStringAttributeDescription>
        {
            private readonly UxmlEnumAttributeDescription<InputAction.ValueOneofCase> _valueType = new()
                { name = "value-type" };

            public override void Init(VisualElement ve, IUxmlAttributes bag, CreationContext cc)
            {
                base.Init(ve, bag, cc);
                ((InputBindingField)ve).ValueType = _valueType.GetValueFromBag(bag, cc);
            }
        }

        private const string StyleSheetPath = "UI/Styles/picker";

        private readonly PickerBox _box;
        private InputBindingHint _hint;
        private bool _valueSet;

        /// <summary>The chosen binding path, empty for none.</summary>
        public string Path
        {
            get => value ?? "";
            set => this.value = value ?? "";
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

        public InputBindingField() : this(null)
        {
        }

        public InputBindingField(string label) : base(label, new VisualElement())
        {
            styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            AddToClassList("picker-field");
            _box = new PickerBox(OpenWindow, () => value = "");
            this.Q(className: inputUssClassName).Add(_box);
            this.RegisterValueChangedCallback(_ => _valueSet = true);
            RegisterCallback<AttachToPanelEvent>(_ => Refresh());
            // The record may be loaded after the field is shown: its hint and bindings come with it.
            schedule.Execute(Refresh).Every(500).Until(() => ReplayObjects.IsAvailable);
            SetValueWithoutNotify("");
        }

        public override void SetValueWithoutNotify(string newValue)
        {
            base.SetValueWithoutNotify(newValue ?? "");
            Refresh();
        }

        private RecordInputBinding[] Bindings()
        {
            return RecordInputBindings.For(ReplayObjects.Record).Where(binding => binding.ValueType == ValueType)
                .ToArray();
        }

        private void Refresh()
        {
            if (_box == null)
                return;

            if (!ReplayObjects.IsAvailable)
            {
                _box.Show(Path.Length > 0 ? Path : "None", Path.Length == 0);
                return;
            }

            var bindings = Bindings();

            if (!_valueSet && _hint?.Invoke(bindings) is { } hinted && hinted.Path != Path)
            {
                // A suggestion, not the user's choice.
                base.SetValueWithoutNotify(hinted.Path);
            }

            if (Path.Length == 0)
            {
                _box.Show(bindings.Length == 0 ? $"None (the record has no {ValueType} binding)" : "None", true);
                return;
            }

            var binding = bindings.FirstOrDefault(b => b.Path == Path);
            _box.Show(Path, false, binding == null
                ? $"{Path}\nNot recorded with {ValueType} values"
                : $"{Path}\n{string.Join(", ", binding.ActionNames)} · {binding.SampleCount} samples");
        }

        private void OpenWindow()
        {
            if (!ReplayObjects.IsAvailable)
                return;

            var bindings = Bindings();
            PickerWindow<RecordInputBinding>.Show(panel.visualTree, new PickerRequest<RecordInputBinding>
            {
                Title = (label ?? "Input binding").TrimEnd(':', ' '),
                Items = () => bindings,
                Key = binding => binding.Path,
                Columns = new[]
                {
                    new PickerColumn<RecordInputBinding>
                    {
                        Title = "Path", Width = 260, Text = binding => binding.Path,
                        Values = binding => new[] { binding.Path }, SortKey = binding => binding.Path
                    },
                    new PickerColumn<RecordInputBinding>
                    {
                        Title = "Device", Width = 120, Text = binding => Device(binding.Path),
                        Values = binding => new[] { Device(binding.Path) }, OfferValues = true,
                        SortKey = binding => Device(binding.Path)
                    },
                    new PickerColumn<RecordInputBinding>
                    {
                        Title = "Actions", Width = 160, Text = binding => string.Join(", ", binding.ActionNames),
                        Values = binding => binding.ActionNames, OfferValues = true,
                        SortKey = binding => string.Join(", ", binding.ActionNames)
                    },
                    new PickerColumn<RecordInputBinding>
                    {
                        Title = "Samples", Width = 80, Text = binding => binding.SampleCount.ToString(),
                        SortKey = binding => binding.SampleCount
                    }
                },
                Tooltip = binding => $"{binding.Path}\n{binding.ValueType} values",
                EmptyText = $"The record has no input binding of {ValueType} values",
                Selection = Path.Length > 0 ? new[] { Path } : new string[0],
                Confirmed = picked =>
                {
                    if (picked.Count > 0)
                        value = picked[0].Path;
                }
            });
        }

        // The device of a binding path, e.g. "XRController" for "<XRController>{RightHand}/devicePosition".
        private static string Device(string path)
        {
            var end = path.StartsWith("<") ? path.IndexOf('>') : -1;
            return end > 0 ? path.Substring(1, end - 1) : path.Split('/')[0];
        }
    }
}
#pragma warning restore CS0618
