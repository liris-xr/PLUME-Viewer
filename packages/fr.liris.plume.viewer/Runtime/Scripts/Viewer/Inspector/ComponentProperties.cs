using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Inspector
{
    /// <summary>A readable value of a component, shown by the inspector.</summary>
    public readonly struct ComponentProperty
    {
        public readonly string Name;
        public readonly Func<object, object> Get;

        public ComponentProperty(string name, Func<object, object> get)
        {
            Name = name;
            Get = get;
        }
    }

    /// <summary>
    /// The values of a component type that can be shown: public properties and fields of simple types, those of
    /// UnityEngine.Object and Component excepted. Listed once per type.
    /// </summary>
    public static class ComponentProperties
    {
        // Getters with side effects: they instantiate the shared asset for this object.
        private static readonly HashSet<string> Excluded = new() { "material", "materials", "mesh" };

        // Scripting plumbing, the same for every component and meaningless in a replay.
        private static readonly HashSet<Type> PlumbingTypes =
            new() { typeof(Object), typeof(Component), typeof(Behaviour), typeof(MonoBehaviour) };

        // Types whose reflected values would bury the meaningful ones, shown like the Unity inspector instead.
        private static readonly Dictionary<Type, ComponentProperty[]> Cache = new()
        {
            [typeof(Transform)] = TransformProperties(),
            [typeof(RectTransform)] = TransformProperties()
        };

        public static IReadOnlyList<ComponentProperty> For(Type type)
        {
            if (Cache.TryGetValue(type, out var properties))
                return properties;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;

            var fromProperties = type.GetProperties(flags)
                .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && IsShown(p, p.PropertyType))
                .Select(p => new ComponentProperty(p.Name, p.GetValue));
            var fromFields = type.GetFields(flags)
                .Where(f => IsShown(f, f.FieldType))
                .Select(f => new ComponentProperty(f.Name, f.GetValue));

            // In the order the type declares them, closer to the Unity inspector's than alphabetical.
            properties = fromProperties.Concat(fromFields).ToArray();
            Cache[type] = properties;
            return properties;
        }

        private static ComponentProperty[] TransformProperties()
        {
            return new[]
            {
                new ComponentProperty("Position", c => ((Transform)c).localPosition),
                new ComponentProperty("Rotation", c => ((Transform)c).localRotation),
                new ComponentProperty("Scale", c => ((Transform)c).localScale),
                new ComponentProperty("World Position", c => ((Transform)c).position),
                new ComponentProperty("World Rotation", c => ((Transform)c).rotation)
            };
        }

        private static bool IsShown(MemberInfo member, Type valueType)
        {
            return !PlumbingTypes.Contains(member.DeclaringType) && !Excluded.Contains(member.Name) && !member.IsDefined(typeof(ObsoleteAttribute), true) &&
                   IsSimple(valueType);
        }

        private static bool IsSimple(Type type)
        {
            return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(Vector2) ||
                   type == typeof(Vector3) || type == typeof(Vector4) || type == typeof(Vector2Int) ||
                   type == typeof(Vector3Int) || type == typeof(Quaternion) || type == typeof(Color) ||
                   type == typeof(Color32) || type == typeof(Rect) || type == typeof(Bounds) ||
                   type == typeof(LayerMask) || typeof(Object).IsAssignableFrom(type);
        }

        /// <summary>Name of a member as the Unity inspector shows it: "localPosition" gives "Local Position".</summary>
        public static string DisplayName(string memberName)
        {
            var chars = new List<char>();

            for (var i = 0; i < memberName.Length; i++)
            {
                var c = memberName[i];
                var previous = i > 0 ? memberName[i - 1] : ' ';
                // A word starts at a capital after a lower case letter, at the last capital of an acronym, or at the
                // digits after a letter: "cookieSize2D" gives "Cookie Size 2D".
                var startsWord = i > 0 &&
                                 (char.IsUpper(c) && char.IsLower(previous) ||
                                  char.IsUpper(c) && char.IsUpper(previous) && i + 1 < memberName.Length &&
                                  char.IsLower(memberName[i + 1]) ||
                                  char.IsDigit(c) && char.IsLetter(previous));

                if (startsWord)
                    chars.Add(' ');

                chars.Add(i == 0 ? char.ToUpperInvariant(c) : c);
            }

            return new string(chars.ToArray());
        }

        /// <summary>Whether a member holds layer bits, shown as the layers set rather than as a number.</summary>
        public static bool IsMask(string memberName)
        {
            return memberName.EndsWith("Mask", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Short, culture invariant text of a value, as shown.</summary>
        /// <param name="isMask">Whether an integer value is a layer mask, see <see cref="IsMask"/>.</param>
        public static string Format(object value, bool isMask = false)
        {
            return value switch
            {
                null => "None",
                Object o => o != null ? o.name : "None",
                int i when isMask => FormatMask(unchecked((uint)i)),
                uint u when isMask => FormatMask(u),
                LayerMask m => FormatMask(unchecked((uint)m.value)),
                float f => FormatNumber(f),
                double d => FormatNumber(d),
                bool b => b ? "true" : "false",
                Vector2 v => $"({Format(v.x)}, {Format(v.y)})",
                Vector3 v => $"({Format(v.x)}, {Format(v.y)}, {Format(v.z)})",
                Vector4 v => $"({Format(v.x)}, {Format(v.y)}, {Format(v.z)}, {Format(v.w)})",
                Quaternion q => $"({Format(q.eulerAngles.x)}°, {Format(q.eulerAngles.y)}°, {Format(q.eulerAngles.z)}°)",
                Color c => $"RGBA({Format(c.r)}, {Format(c.g)}, {Format(c.b)}, {Format(c.a)})",
                Rect r => $"x {Format(r.x)}  y {Format(r.y)}  w {Format(r.width)}  h {Format(r.height)}",
                Bounds b => $"center {Format(b.center)}, size {Format(b.size)}",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString()
            };
        }

        // Huge and tiny values in scientific notation, which "0.###" would show as long digit runs or 0.
        private static string FormatNumber(double value)
        {
            var magnitude = Math.Abs(value);
            var format = magnitude >= 1e7 || magnitude > 0 && magnitude < 1e-3 ? "0.###e+0" : "0.###";
            return value.ToString(format, CultureInfo.InvariantCulture);
        }

        private static string FormatMask(uint bits)
        {
            if (bits == 0)
                return "Nothing";

            if (bits == uint.MaxValue)
                return "Everything";

            return string.Join(", ", Enumerable.Range(0, 32).Where(bit => (bits & (1u << bit)) != 0));
        }
    }
}
