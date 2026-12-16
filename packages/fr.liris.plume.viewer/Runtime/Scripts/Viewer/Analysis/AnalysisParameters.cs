using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEngine;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// The parameters of an analysis: every value a generation depends on, as public fields, in the order declared.
    /// The panel shows a field for each, labelled from its name (<c>XRCamera</c> → "XR camera"), starting at its
    /// initializer, the only default; the card of each result lists them. A <see cref="RecordedObject{T}"/>, a string
    /// or an array left empty, or a <see cref="RecordedObjectSet{T}"/> of only no object, disables Generate with
    /// "Choose the …", unless <see cref="AllowEmptyAttribute"/>. Attributes only
    /// describe them: Unity's <see cref="HeaderAttribute"/>, <see cref="TooltipAttribute"/> and
    /// <see cref="RangeAttribute"/>, <see cref="UnitAttribute"/>, <see cref="HintAttribute"/>,
    /// <see cref="RequiredComponentsAttribute"/>, <see cref="AllowEmptyAttribute"/> and
    /// <see cref="RelevantIfAttribute"/>; <see cref="ParametersLayoutAttribute"/> places the fields.
    /// </summary>
    public abstract class AnalysisParameters
    {
        /// <summary>What a generation asks of the record over its time range: set by the viewer on the copy it
        /// generates with, null in the panel's.</summary>
        public RecordQueries Queries { get; internal set; }

        /// <summary>
        /// The rules between the parameters: may fix values, or reject one by throwing a
        /// <see cref="ParameterException"/>. Called when the panel opens, after every edit and before each run, so it
        /// re-applies every rule, whichever value changed: it must give the same values when called again, and change
        /// nothing else.
        /// </summary>
        protected virtual void OnValidate()
        {
        }

        /// <summary>Applies <see cref="OnValidate"/>: the value it rejected, or null.</summary>
        internal ParameterException Validate()
        {
            try
            {
                OnValidate();
                return null;
            }
            catch (ParameterException rejected)
            {
                return rejected;
            }
        }

        /// <summary>
        /// The first value rejected by <see cref="OnValidate"/>, or else missing, for the user, e.g. "Choose the
        /// caster to generate.", or null: generating waits for it.
        /// </summary>
        internal string MissingInput() => Validate()?.Message ?? AnalysisParameter.Of(GetType())
            .FirstOrDefault(parameter => parameter.IsMissing(this))?.MissingMessage;

        /// <summary>A copy of the values, e.g. those a generation runs with, whatever the panel's fields become: it is
        /// validated again as the generation starts (see <see cref="MissingInput"/>).</summary>
        internal AnalysisParameters Copy() => (AnalysisParameters)MemberwiseClone();
    }

    /// <summary>Thrown by <see cref="AnalysisParameters"/>' OnValidate to reject a value: the panel shows the message
    /// under the parameter's field and waits for another value to generate.</summary>
    public sealed class ParameterException : Exception
    {
        /// <param name="parameterName">The field rejected, e.g. <c>nameof(Reach)</c>.</param>
        public ParameterException(string parameterName, string message) : base(message)
        {
            ParameterName = parameterName;
        }

        public string ParameterName { get; }
    }

    /// <summary>
    /// A parameter of an analysis: a public field of its <see cref="AnalysisParameters"/>, with what its attributes
    /// tell, for the panel's field and the card's row.
    /// </summary>
    internal sealed class AnalysisParameter
    {
        private static readonly Dictionary<Type, IReadOnlyList<AnalysisParameter>> PerType = new();

        private readonly Func<AnalysisParameters, bool> _isRelevant;

        private AnalysisParameter(Type parametersType, FieldInfo field)
        {
            Field = field;
            var unit = field.GetCustomAttribute<UnitAttribute>()?.Unit;
            var label = LabelOf(field.Name);
            Label = unit == null ? label : $"{label} ({unit})";
            Header = field.GetCustomAttribute<HeaderAttribute>()?.header;
            Tooltip = field.GetCustomAttribute<TooltipAttribute>()?.tooltip;
            Range = field.GetCustomAttribute<RangeAttribute>();
            Hint = field.GetCustomAttribute<HintAttribute>();

            var reference = Type.IsArray ? Type.GetElementType() : Type;
            RecordedType = reference.IsGenericType &&
                           (reference.GetGenericTypeDefinition() == typeof(RecordedObject<>) ||
                            reference.GetGenericTypeDefinition() == typeof(RecordedObjectSet<>))
                ? reference.GetGenericArguments()[0]
                : null;
            // shortcut: T is matched by its name, so a base type (e.g. Renderer) offers none of its recorded subtypes;
            // map recorded types to Unity's once a parameter needs one.
            RequiredComponents = field.GetCustomAttribute<RequiredComponentsAttribute>()?.Types ??
                                 (RecordedType == null || RecordedType == typeof(GameObject)
                                     ? Array.Empty<string>()
                                     : new[] { RecordedType.Name });

            var allowEmpty = field.GetCustomAttribute<AllowEmptyAttribute>();
            IsRequired = allowEmpty == null && (RecordedType != null || Type == typeof(string) || Type.IsArray);
            EmptyText = allowEmpty?.Text ?? (IsRequired ? "required" : "None");
            // "XR camera" stays as it is, "Caster" becomes "caster".
            var noun = label.Length > 1 && char.IsUpper(label[1]) ? label : char.ToLowerInvariant(label[0]) + label[1..];
            MissingMessage = $"Choose the {noun} to generate.";

            if (field.GetCustomAttribute<RelevantIfAttribute>() is { } relevantIf)
                _isRelevant = ConditionOf(parametersType, relevantIf.Member) ?? throw new InvalidOperationException(
                    $"{parametersType.Name}.{field.Name}: [RelevantIf] names no bool member '{relevantIf.Member}'.");
        }

        public FieldInfo Field { get; }

        public string Name => Field.Name;

        public Type Type => Field.FieldType;

        /// <summary>From its name, its unit after it, e.g. "Reach (m)".</summary>
        public string Label { get; }

        public string Header { get; }

        public string Tooltip { get; }

        public RangeAttribute Range { get; }

        public HintAttribute Hint { get; }

        /// <summary>The T of a <see cref="RecordedObject{T}"/>, of an array of them or of a
        /// <see cref="RecordedObjectSet{T}"/>; null for another type.</summary>
        public Type RecordedType { get; }

        /// <summary>The recorded component types of which the objects offered have one, e.g. "Camera"; none for any
        /// object.</summary>
        public string[] RequiredComponents { get; }

        /// <summary>Whether generating waits for a value: a recorded object or set, a string or an array, unless
        /// <see cref="AllowEmptyAttribute"/>.</summary>
        public bool IsRequired { get; }

        /// <summary>What an empty value means, e.g. "All", or "required".</summary>
        public string EmptyText { get; }

        /// <summary>E.g. "Choose the caster to generate."</summary>
        public string MissingMessage { get; }

        /// <summary>The parameters of a type of <see cref="AnalysisParameters"/>: its public fields, in the order
        /// declared.</summary>
        public static IReadOnlyList<AnalysisParameter> Of(Type parametersType)
        {
            if (!PerType.TryGetValue(parametersType, out var parameters))
                PerType[parametersType] = parameters = parametersType
                    .GetFields(BindingFlags.Public | BindingFlags.Instance)
                    .Select(field => new AnalysisParameter(parametersType, field)).ToList();
            return parameters;
        }

        /// <summary>Whether it counts, as its <see cref="RelevantIfAttribute"/> tells: else it is hidden and left out
        /// of the card.</summary>
        public bool IsRelevant(AnalysisParameters parameters) => _isRelevant == null || _isRelevant(parameters);

        /// <summary>Whether generating waits for its value.</summary>
        public bool IsMissing(AnalysisParameters parameters) =>
            IsRequired && IsRelevant(parameters) && Field.GetValue(parameters) switch
            {
                null => true,
                IRecordedObject recorded => recorded.Guid == Guid.Empty,
                IRecordedObjectSet set => set.Scope == RecordedObjectScope.Only && !set.Guids.Any(),
                string text => text.Length == 0,
                Array array => array.Length == 0,
                _ => false
            };

        /// <summary>Its row on the card of a result generated with these parameters.</summary>
        public ResultParameter RowOf(AnalysisParameters parameters) => Field.GetValue(parameters) switch
        {
            IRecordedObject recorded when recorded.Guid != Guid.Empty => new ResultParameter(Label, new[] { recorded.Guid }),
            IRecordedObjectSet { Scope: RecordedObjectScope.Only } set => new ResultParameter(Label, set.Guids.ToList()),
            IRecordedObjectSet { Scope: RecordedObjectScope.AllExcept } set when set.Guids.Any() =>
                new ResultParameter($"{Label} (all except)", set.Guids.ToList()),
            IRecordedObjectSet => new ResultParameter(Label, "All", true),
            Array { Length: > 0 } array when RecordedType != null =>
                new ResultParameter(Label, array.Cast<IRecordedObject>().Select(recorded => recorded.Guid).ToList()),
            string[] { Length: > 0 } texts => new ResultParameter(Label, string.Join(", ", texts)),
            string { Length: > 0 } text => new ResultParameter(Label, text),
            bool value => new ResultParameter(Label, value),
            IFormattable value => new ResultParameter(Label, value.ToString(null, CultureInfo.InvariantCulture)),
            null or IRecordedObject or Array or string => new ResultParameter(Label, EmptyText, true),
            var value => new ResultParameter(Label, value.ToString())
        };

        /// <summary>A label from a member's name, acronyms kept: <c>XRCamera</c> → "XR camera", <c>IncludeChildren</c>
        /// → "Include children".</summary>
        public static string LabelOf(string name)
        {
            var words = Regex.Matches(name, "[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+").Select(match => match.Value)
                .Select((word, i) => word.Length > 1 && word.All(char.IsUpper) ? word
                    : i == 0 ? char.ToUpperInvariant(word[0]) + word[1..]
                    : word.ToLowerInvariant());
            return string.Join(" ", words);
        }

        /// <summary>The bool field or property of the parameters of that name, public or not, or null.</summary>
        public static Func<AnalysisParameters, bool> ConditionOf(Type parametersType, string member)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            if (parametersType.GetField(member, flags) is { } field && field.FieldType == typeof(bool))
                return parameters => (bool)field.GetValue(parameters);
            if (parametersType.GetProperty(member, flags) is { CanRead: true } property &&
                property.PropertyType == typeof(bool))
                return parameters => (bool)property.GetValue(parameters);
            return null;
        }
    }
}
