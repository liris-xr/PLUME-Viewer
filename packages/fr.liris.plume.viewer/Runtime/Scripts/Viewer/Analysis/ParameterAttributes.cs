using System;
using PLUME.Viewer.Pickers;

namespace PLUME.Viewer.Analysis
{
    /// <summary>The unit of a parameter, after its label: <c>[Unit("m")]</c> → "Reach (m)".</summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class UnitAttribute : Attribute
    {
        public UnitAttribute(string unit)
        {
            Unit = unit;
        }

        public string Unit { get; }
    }

    /// <summary>
    /// What a parameter starts with once the record is loaded, unless it was chosen before, when the record has it:
    /// objects by GUID (a list separated by commas too) or by name, else the first object with <see cref="Tag"/>; an
    /// input action by the path it is bound to, e.g. "&lt;EyeGaze&gt;/pose/position".
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class HintAttribute : Attribute
    {
        public HintAttribute(params string[] suggestions)
        {
            Suggestions = suggestions;
        }

        public string[] Suggestions { get; }

        /// <summary>The tag of the object suggested when no other suggestion is in the record, e.g. "MainCamera".
        /// </summary>
        public string Tag { get; set; }
    }

    /// <summary>
    /// The recorded component types, e.g. "Camera", of which the objects a <see cref="Guid"/> parameter offers have
    /// one: a type the record does not have, e.g. misspelt, shows "No Camra in this record".
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class RequiredComponentsAttribute : Attribute
    {
        public RequiredComponentsAttribute(params string[] types)
        {
            Types = types;
        }

        public string[] Types { get; }

        /// <summary>Whether it references that component rather than its GameObject.</summary>
        public ObjectReference Reference { get; set; }
    }

    /// <summary>A parameter left empty is a choice: generating does not wait for it, and the panel and the card show
    /// <see cref="Text"/>, e.g. "All" for interactables.</summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class AllowEmptyAttribute : Attribute
    {
        public AllowEmptyAttribute(string text = "None")
        {
            Text = text;
        }

        public string Text { get; }
    }

    /// <summary>
    /// A parameter that counts only while a bool member of the parameters (field or property, private allowed) is
    /// true: else it is hidden, left out of the card and not waited for. Its value is kept for when it counts again.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class RelevantIfAttribute : Attribute
    {
        /// <param name="member">E.g. <c>nameof(PerSurface)</c>.</param>
        public RelevantIfAttribute(string member)
        {
            Member = member;
        }

        public string Member { get; }
    }

    /// <summary>
    /// Where the panel places the fields of these parameters: a UXML in a Resources folder, of Unity's elements (e.g.
    /// a foldout) and, with <c>xmlns:plume="PLUME.Viewer.Analysis"</c>, a <see cref="ParameterField"/> per parameter
    /// and <see cref="ParameterGroup"/>s. An element of the layout named after a parameter, e.g. an
    /// <c>InputActionField</c> with its <c>value-type</c>, is its field instead. The parameters it does not place
    /// come after it.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class ParametersLayoutAttribute : Attribute
    {
        /// <param name="path">Its Resources path, unique among every Resources folder, e.g. "proximity_layout".
        /// </param>
        public ParametersLayoutAttribute(string path)
        {
            Path = path;
        }

        public string Path { get; }
    }
}
