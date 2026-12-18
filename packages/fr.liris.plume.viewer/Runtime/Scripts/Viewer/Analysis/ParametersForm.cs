using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.Viewer
{
    /// <summary>Where a parameters layout places the field of the parameter it names (see
    /// <see cref="ParametersLayoutAttribute"/>): its header, its field, then what its OnValidate rejected.</summary>
    public class ParameterField : VisualElement
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<ParameterField>
        {
        }
    }

    /// <summary>Elements of a parameters layout displayed only while the bool member of the parameters named by
    /// <c>display-if</c> is true, e.g. the title of the parameters it holds.</summary>
    public class ParameterGroup : VisualElement
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<ParameterGroup, UxmlTraits>
        {
        }

        public new class UxmlTraits : VisualElement.UxmlTraits
        {
            private readonly UxmlStringAttributeDescription _displayIf = new() { name = "display-if" };

            public override void Init(VisualElement ve, IUxmlAttributes bag, CreationContext cc)
            {
                base.Init(ve, bag, cc);
                ((ParameterGroup)ve).DisplayIf = _displayIf.GetValueFromBag(bag, cc);
            }
        }

        /// <summary>The bool field or property of the parameters, e.g. "PerSurface"; empty to always display.
        /// </summary>
        public string DisplayIf { get; set; }
    }

    /// <summary>
    /// The options of an analysis' panel, made from its <see cref="AnalysisParameters"/>: a field per parameter, of its
    /// type, in the order declared or where its layout places it. The fields are read into the parameters at each
    /// <see cref="Refresh"/>: after an edit, OnValidate runs, the values it fixed are shown, what it rejected is told
    /// under its field, and the parameters and groups that do not count or display are hidden.
    /// </summary>
    internal sealed class ParametersForm
    {
        private const string HeaderClass = "module-section__title";

        private readonly List<Binding> _bindings = new();
        private readonly List<(ParameterGroup Group, Func<AnalysisParameters, bool> DisplayIf)> _groups = new();
        private readonly List<GroupField> _sections = new();
        private readonly bool _shows;
        private bool _validated;

        /// <param name="shows">Whether the parameters are a visualizer's, which shows rather than generates: what
        /// they wait for is told so (see <see cref="ToShow"/>).</param>
        public ParametersForm(AnalysisParameters parameters, bool shows = false)
        {
            Parameters = parameters;
            _shows = shows;
            var type = parameters.GetType();

            if (type.GetCustomAttribute<ParametersLayoutAttribute>() is { } layout)
            {
                var asset = Resources.Load<VisualTreeAsset>(layout.Path);
                if (asset != null)
                    asset.CloneTree(Root);
                else
                    Root.Add(new HelpBox($"No ParametersLayout at the Resources path '{layout.Path}'.",
                        HelpBoxMessageType.Error));
            }

            var placed = Root.Query<ParameterField>().ToList();
            foreach (var parameter in AnalysisParameter.Of(type))
            {
                var field = placed.FirstOrDefault(element => element.name == parameter.Name);
                placed.Remove(field);
                VisualElement control = null;

                // An element of the layout named after it, set up there, e.g. an input action's value type.
                if (field == null && Root.Q(parameter.Name) is { } own)
                {
                    control = own;
                    field = new ParameterField { name = parameter.Name };
                    own.parent.Insert(own.parent.IndexOf(own), field);
                }

                if (field == null)
                {
                    field = new ParameterField { name = parameter.Name };
                    Root.Add(field);
                }

                Fill(field, parameter, control);
            }

            foreach (var unknown in placed)
                unknown.Add(new HelpBox($"Unknown parameter '{unknown.name}' in ParametersLayout.",
                    HelpBoxMessageType.Warning));

            foreach (var group in Root.Query<ParameterGroup>().ToList())
            {
                var displayIf = string.IsNullOrEmpty(group.DisplayIf)
                    ? null
                    : AnalysisParameter.ConditionOf(type, group.DisplayIf);
                if (displayIf == null && !string.IsNullOrEmpty(group.DisplayIf))
                    group.Insert(0, new HelpBox($"Unknown bool member '{group.DisplayIf}' in display-if.",
                        HelpBoxMessageType.Warning));
                _groups.Add((group, displayIf));
            }

            Refresh();
        }

        /// <summary>The fields, laid out.</summary>
        public VisualElement Root { get; } = new();

        /// <summary>The values the fields are set to.</summary>
        public AnalysisParameters Parameters { get; }

        /// <summary>Changes whenever the parameters are edited through the fields, e.g. for what depends on them to be
        /// worked out again only then.</summary>
        public int Version { get; private set; }

        /// <summary>Reads the fields into the parameters: once any changed, or once made, applies OnValidate and shows
        /// what it fixed or rejected, and which parameters and groups to display.</summary>
        public void Refresh()
        {
            foreach (var section in _sections)
                section.Refresh();

            // Called every frame: the values are only read, which boxes them, once a field shows another.
            var edited = !_validated;
            foreach (var binding in _bindings)
                edited |= binding.Changed();

            if (!edited)
                return;

            edited = !_validated;
            foreach (var binding in _bindings)
            {
                var value = binding.Read();
                if (StructuralComparisons.StructuralEqualityComparer.Equals(value,
                        binding.Parameter.Field.GetValue(Parameters)))
                    continue;

                binding.Parameter.Field.SetValue(Parameters, value);
                edited = true;
            }

            if (!edited)
            {
                foreach (var binding in _bindings)
                    binding.Seen();
                return;
            }

            _validated = true;
            Version++;
            // A gaze source's field tells the choice it waits for itself.
            var rejected = Parameters.Validate(gazeChoice: false);
            foreach (var binding in _bindings)
            {
                binding.Write(binding.Parameter.Field.GetValue(Parameters));
                binding.Seen();
                binding.Field.style.display = Display(binding.Parameter.IsRelevant(Parameters));
                var isRejected = rejected?.ParameterName == binding.Parameter.Name;
                binding.Rejection.text = !isRejected ? "" : _shows ? ToShow(rejected.Message) : rejected.Message;
                binding.Rejection.style.display = Display(isRejected);
            }

            foreach (var (group, displayIf) in _groups)
                group.style.display = Display(displayIf == null || displayIf(Parameters));
        }

        /// <summary>What a visualizer waits for, of what generating waits for, e.g. "Choose the XR camera to show." of
        /// "Choose the XR camera to generate.": the parameters, e.g. a gaze source, tell it for an analysis.</summary>
        internal static string ToShow(string message) => message?.Replace(" to generate.", " to show.");

        private static DisplayStyle Display(bool shown) => shown ? DisplayStyle.Flex : DisplayStyle.None;

        // The header, the field, made unless the layout has one, then what OnValidate rejects.
        private void Fill(ParameterField field, AnalysisParameter parameter, VisualElement control)
        {
            if (parameter.Header != null)
            {
                var header = new Label(parameter.Header);
                header.AddToClassList(HeaderClass);
                field.Add(header);
            }

            control ??= ControlOf(parameter, parameter.Field.GetValue(Parameters), _shows);
            if (control is GazeSourceField gaze)
                gaze.RangeOf = Parameters.RangeIn;
            if (control is GroupField group)
                _sections.Add(group);
            var binding = control == null ? null : BindingOf(control, parameter.Type);
            if (binding == null)
            {
                field.Add(new HelpBox($"{parameter.Name}: no field edits a {parameter.Type.Name}.",
                    HelpBoxMessageType.Error));
                return;
            }

            field.Add(control);
            if (parameter.Tooltip != null)
                control.tooltip = parameter.Tooltip;
            if (parameter.Hint is { } hint)
                Suggest(control, hint);

            var rejection = new HelpBox("", HelpBoxMessageType.Error);
            rejection.style.display = DisplayStyle.None;
            field.Add(rejection);

            binding.Parameter = parameter;
            binding.Field = field;
            binding.Rejection = rejection;
            binding.Write(parameter.Field.GetValue(Parameters));
            _bindings.Add(binding);
        }

        // The field of a parameter's type, or null for none.
        private static VisualElement ControlOf(AnalysisParameter parameter, object value, bool shows)
        {
            var label = parameter.Label + ":";
            var type = parameter.Type;
            var range = parameter.Range;
            VisualElement control =
                type == typeof(bool) ? new Toggle(label)
                : type == typeof(float) ? range == null
                    ? new FloatField(label)
                    : new Slider(label, range.min, range.max) { showInputField = true }
                : type == typeof(int) ? range == null
                    ? new IntegerField(label)
                    : new SliderInt(label, (int)range.min, (int)range.max) { showInputField = true }
                : type == typeof(double) ? new DoubleField(label)
                : type == typeof(string) ? new TextField(label)
                : type == typeof(Vector3) ? new Vector3Field(label)
                : type == typeof(Colormap) ? new ColormapField(label)
                : type.IsEnum ? EnumFieldOf(label, (Enum)value)
                : typeof(IRecordedObjectSet).IsAssignableFrom(type) ? RecordedObjectSetFieldOf(label, parameter)
                : parameter.RecordedType != null ? new ObjectPickerField(label)
                {
                    Multiple = type.IsArray,
                    RequiredComponents = parameter.RequiredComponents,
                    EmptyText = parameter.EmptyText
                }
                : type == typeof(string[]) ? new MarkerPickerField(label)
                : typeof(IRecordedInputAction).IsAssignableFrom(type) ? new InputActionField(label)
                    { ValueType = ((IRecordedInputAction)value).ValueType }
                : type == typeof(GazeSource) ? new GazeSourceField(parameter.Label)
                : type == typeof(TimeRange) ? TimeRangeFieldOf(parameter.Label)
                : parameter.IsGroup ? new GroupField(parameter, shows)
                : null;

            if (control != null)
                control.name = parameter.Name;
            return control;
        }

        private static EnumField EnumFieldOf(string label, Enum value)
        {
            var field = new FittedEnumField { label = label };
            field.Init(value);
            return field;
        }

        // A time range has no label of its own: titled as a section, as its panel always showed it.
        private static VisualElement TimeRangeFieldOf(string label)
        {
            var range = new VisualElement();
            var title = new Label(label);
            title.AddToClassList(HeaderClass);
            range.Add(title);
            range.Add(new TimeRangeField());
            return range;
        }

        // The choice of a set's scope, then a picker of its objects (see BindSet).
        private static VisualElement RecordedObjectSetFieldOf(string label, AnalysisParameter parameter)
        {
            var set = new VisualElement();
            set.Add(EnumFieldOf(label, RecordedObjectScope.All));
            set.Add(new ObjectPickerField(label) { Multiple = true, RequiredComponents = parameter.RequiredComponents });
            return set;
        }

        // A hint of objects, or of an input action.
        private static void Suggest(VisualElement control, HintAttribute hint)
        {
            switch (control)
            {
                case ObjectPickerField picker:
                    var guids = hint.Suggestions.Where(suggestion => GuidList.Parse(suggestion).Count > 0).ToList();
                    var names = hint.Suggestions.Except(guids).ToArray();
                    var hints = new List<ObjectHint>();
                    if (guids.Count > 0)
                        hints.Add(ObjectHints.Guids(string.Join(",", guids)));
                    if (names.Length > 0)
                        hints.Add(ObjectHints.Named(names));
                    if (hint.Tag != null)
                        hints.Add(ObjectHints.Tagged(hint.Tag));
                    picker.Hint = ObjectHints.FirstOf(hints.ToArray());
                    break;
                case InputActionField action when hint.Suggestions.Length > 0:
                    action.Hint = InputActionHints.BoundTo(hint.Suggestions[0]);
                    break;
            }
        }

        // How a field reads and shows a value of the parameter's type, or null when it can't.
        private static Binding BindingOf(VisualElement control, Type type) => control switch
        {
            ObjectPickerField picker when typeof(IRecordedObject).IsAssignableFrom(type) => Bind(picker,
                value => Activator.CreateInstance(type, GuidList.Parse(value).FirstOrDefault()),
                value => ((IRecordedObject)value).Guid == Guid.Empty
                    ? ""
                    : GuidList.Format(new[] { ((IRecordedObject)value).Guid })),
            ObjectPickerField picker when type.IsArray && typeof(IRecordedObject).IsAssignableFrom(type.GetElementType()) =>
                Bind(picker, value => RecordedObjectsOf(type.GetElementType(), GuidList.Parse(value)),
                    value => GuidList.Format(((IEnumerable)value ?? Array.Empty<object>()).Cast<IRecordedObject>()
                        .Select(recorded => recorded.Guid))),
            _ when typeof(IRecordedObjectSet).IsAssignableFrom(type) => BindSet(control, type),
            InputActionField action when typeof(IRecordedInputAction).IsAssignableFrom(type) => Bind(action,
                value => Activator.CreateInstance(type, value), value => ((IRecordedInputAction)value).Name),
            GazeSourceField gaze when type == typeof(GazeSource) => new Binding(gaze.Read,
                value => gaze.Show((GazeSource)value), () => gaze.Changed, () => { }),
            GroupField group => new Binding(group.Read, group.Show, group.Changed, group.Seen),
            _ when type == typeof(TimeRange) && control.Q<TimeRangeField>() is { } range => BindRange(range),
            MarkerPickerField markers when type == typeof(string[]) => Bind(markers,
                value => (value ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries),
                value => string.Join("\n", (string[])value ?? Array.Empty<string>())),
            BaseField<string> text when type == typeof(string) => Bind(text, value => value ?? "",
                value => (string)value ?? ""),
            BaseField<bool> toggle when type == typeof(bool) => Bind(toggle),
            BaseField<float> number when type == typeof(float) => Bind(number),
            BaseField<int> number when type == typeof(int) => Bind(number),
            BaseField<double> number when type == typeof(double) => Bind(number),
            BaseField<Vector3> vector when type == typeof(Vector3) => Bind(vector),
            BaseField<Colormap> colormap when type == typeof(Colormap) => Bind(colormap),
            BaseField<Enum> choice when type.IsEnum => Bind(choice),
            _ => null
        };

        private static Binding Bind<T>(BaseField<T> control) => Bind(control, value => value, value => (T)value);

        // An array of RecordedObject<T>, of this element type, of these GUIDs.
        private static Array RecordedObjectsOf(Type elementType, IReadOnlyList<Guid> guids)
        {
            var recordedObjects = Array.CreateInstance(elementType, guids.Count);
            for (var i = 0; i < guids.Count; i++)
                recordedObjects.SetValue(Activator.CreateInstance(elementType, guids[i]), i);
            return recordedObjects;
        }

        // A set's scope and objects, the objects hidden while all are chosen.
        private static Binding BindSet(VisualElement set, Type type)
        {
            var scope = set.Q<EnumField>();
            var objects = set.Q<ObjectPickerField>();
            var all = (IRecordedObjectSet)type.GetProperty(nameof(RecordedObjectSet<GameObject>.All))!.GetValue(null);
            var seen = (Scope: scope.value, Objects: objects.value);
            return new Binding(() => all.With((RecordedObjectScope)scope.value, GuidList.Parse(objects.value)), value =>
                {
                    var shown = (IRecordedObjectSet)value ?? all;
                    scope.SetValueWithoutNotify(shown.Scope);
                    objects.SetValueWithoutNotify(GuidList.Format(shown.Guids));
                    objects.style.display = Display(shown.Scope != RecordedObjectScope.All);
                }, () => !Same(scope.value, seen.Scope) || objects.value != seen.Objects,
                () => seen = (scope.value, objects.value));
        }

        private static Binding Bind<T>(BaseField<T> control, Func<T, object> toParameter, Func<object, T> toControl)
        {
            var seen = control.value;
            return new Binding(() => toParameter(control.value), value =>
            {
                // Not while it is being typed in, unless it changed.
                var shown = toControl(value);
                if (!Same(control.value, shown))
                    control.SetValueWithoutNotify(shown);
            }, () => !Same(control.value, seen), () => seen = control.value);
        }

        private static Binding BindRange(TimeRangeField range)
        {
            var seen = range.value;
            return new Binding(() => range.value, value => range.SetValueWithoutNotify((TimeRange)value),
                () => !range.value.Equals(seen), () => seen = range.value);
        }

        // Without boxing: the same object, e.g. an enum field's value, or values equal as the type tells.
        private static bool Same<T>(T a, T b) =>
            default(T) == null && ReferenceEquals(a, b) || EqualityComparer<T>.Default.Equals(a, b);

        // A group's section: its title, a checkbox in it unless the group is always on, then a form of its fields
        // while on. Off, its form is kept, for the group to come back as it was.
        private sealed class GroupField : VisualElement
        {
            private readonly Type _type;
            private readonly bool _shows;
            private readonly Toggle _switch;
            private ParametersForm _form;

            public GroupField(AnalysisParameter parameter, bool shows)
            {
                _type = parameter.Type;
                _shows = shows;
                if (parameter.IsRequired)
                {
                    var title = new Label(parameter.Label);
                    title.AddToClassList(HeaderClass);
                    Add(title);
                }
                else
                {
                    _switch = new Toggle { text = parameter.Label };
                    _switch.AddToClassList(HeaderClass);
                    Add(_switch);
                }
            }

            public object Read() => _switch is { value: false } ? null : Form().Parameters;

            // Switched, or its form edited, since last seen.
            private (bool On, int Version) _seen;

            public bool Changed() => (_switch?.value ?? true, _form?.Version ?? -1) != _seen;

            public void Seen() => _seen = (_switch?.value ?? true, _form?.Version ?? -1);

            public void Show(object value)
            {
                if (value != null && value != _form?.Parameters)
                    Rebuild((AnalysisParameters)value);
                _switch?.SetValueWithoutNotify(value != null);
                if (_form != null)
                    _form.Root.style.display = Display(value != null);
            }

            public void Refresh()
            {
                if (_switch is not { value: false })
                    _form?.Refresh();
            }

            private ParametersForm Form()
            {
                if (_form == null)
                    Rebuild((AnalysisParameters)Activator.CreateInstance(_type));
                return _form;
            }

            private void Rebuild(AnalysisParameters group)
            {
                _form?.Root.RemoveFromHierarchy();
                _form = new ParametersForm(group, _shows);
                Add(_form.Root);
            }
        }

        // A parameter's field: its value read, and shown; whether it shows another than when last seen, told without
        // reading it, as that is asked every frame.
        private sealed class Binding
        {
            public readonly Func<object> Read;
            public readonly Action<object> Write;
            public readonly Func<bool> Changed;
            public readonly Action Seen;
            public AnalysisParameter Parameter;
            public ParameterField Field;
            public HelpBox Rejection;

            public Binding(Func<object> read, Action<object> write, Func<bool> changed, Action seen)
            {
                Read = read;
                Write = write;
                Changed = changed;
                Seen = seen;
            }
        }
    }
}
#pragma warning restore CS0618
