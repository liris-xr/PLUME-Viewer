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

            properties = fromProperties.Concat(fromFields).OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
            Cache[type] = properties;
            return properties;
        }

        private static ComponentProperty[] TransformProperties()
        {
            return new[]
            {
                new ComponentProperty("Position", c => ((Transform)c).localPosition),
                new ComponentProperty("Rotation", c => ((Transform)c).localEulerAngles),
                new ComponentProperty("Scale", c => ((Transform)c).localScale),
                new ComponentProperty("World Position", c => ((Transform)c).position),
                new ComponentProperty("World Rotation", c => ((Transform)c).eulerAngles)
            };
        }

        private static bool IsShown(MemberInfo member, Type valueType)
        {
            return member.DeclaringType != typeof(Object) && member.DeclaringType != typeof(Component) &&
                   !Excluded.Contains(member.Name) && !member.IsDefined(typeof(ObsoleteAttribute), true) &&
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
                // A word starts at a capital after a lower case letter, or at the last capital of an acronym.
                var startsWord = i > 0 && char.IsUpper(memberName[i]) && char.IsLetterOrDigit(memberName[i - 1]) &&
                                 (!char.IsUpper(memberName[i - 1]) ||
                                  i + 1 < memberName.Length && char.IsLower(memberName[i + 1]));

                if (startsWord)
                    chars.Add(' ');

                chars.Add(i == 0 ? char.ToUpperInvariant(memberName[i]) : memberName[i]);
            }

            return new string(chars.ToArray());
        }

        /// <summary>Short, culture invariant text of a value.</summary>
        public static string Format(object value)
        {
            return value switch
            {
                null => "None",
                Object o => o != null ? o.name : "None",
                float f => f.ToString("0.###", CultureInfo.InvariantCulture),
                double d => d.ToString("0.###", CultureInfo.InvariantCulture),
                bool b => b ? "true" : "false",
                Vector2 v => $"({Format(v.x)}, {Format(v.y)})",
                Vector3 v => $"({Format(v.x)}, {Format(v.y)}, {Format(v.z)})",
                Vector4 v => $"({Format(v.x)}, {Format(v.y)}, {Format(v.z)}, {Format(v.w)})",
                Quaternion q => Format(q.eulerAngles) + "°",
                Color c => $"RGBA({Format(c.r)}, {Format(c.g)}, {Format(c.b)}, {Format(c.a)})",
                Bounds b => $"center {Format(b.center)}, size {Format(b.size)}",
                LayerMask m => m.value.ToString(CultureInfo.InvariantCulture),
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString()
            };
        }
    }
}
