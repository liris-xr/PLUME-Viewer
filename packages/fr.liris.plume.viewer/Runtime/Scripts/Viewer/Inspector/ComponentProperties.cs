using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using PLUME.Viewer.Pickers;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PLUME.Viewer.Inspector
{
    /// <summary>A readable value of a component, shown by the inspector.</summary>
    public readonly struct ComponentProperty
    {
        /// <summary>Name of the Unity member, or of the record field when it has none, in camelCase.</summary>
        public readonly string Name;

        public readonly string Label;

        /// <summary>
        /// Whether the value is the recorded one, read from the record's samples. Otherwise it is the replayed
        /// object's own value, which the record does not hold.
        /// </summary>
        public readonly bool Recorded;

        public readonly Func<Component, object> Get;

        public ComponentProperty(string name, string label, bool recorded, Func<Component, object> get)
        {
            Name = name;
            Label = label;
            Recorded = recorded;
            Get = get;
        }
    }

    /// <summary>What copied values are of, so that a pasted value is never without its object and time.</summary>
    public readonly struct CopyContext
    {
        public readonly string ObjectName;
        public readonly string Path;
        public readonly string Component;
        public readonly Guid Guid;
        public readonly ulong TimeNs;

        public CopyContext(string objectName, string path, string component, Guid guid, ulong timeNs)
        {
            ObjectName = objectName;
            Path = path;
            Component = component;
            Guid = guid;
            TimeNs = timeNs;
        }
    }

    /// <summary>A value as copied, see <see cref="ComponentProperties.FormatExact"/>.</summary>
    public readonly struct CopiedValue
    {
        public readonly string Label;
        public readonly string Name;
        public readonly string Value;
        public readonly bool Recorded;

        public CopiedValue(string label, string name, string value, bool recorded)
        {
            Label = label;
            Name = name;
            Value = value;
            Recorded = recorded;
        }
    }

    /// <summary>
    /// The values of a component that can be shown: first the fields of its record's update samples, with their
    /// recorded values, then the other public properties and fields of simple types of its Unity type, with the
    /// replayed object's values.
    /// </summary>
    public static class ComponentProperties
    {
        /// <summary>Value of a recorded field that no sample played so far has set.</summary>
        public static readonly object NotRecordedYet = new();

        // Getters with side effects: they instantiate the shared asset for this object.
        private static readonly HashSet<string> Excluded = new() { "material", "materials", "mesh" };

        // Scripting plumbing, the same for every component and meaningless in a replay.
        private static readonly HashSet<Type> PlumbingTypes =
            new() { typeof(Object), typeof(Component), typeof(Behaviour), typeof(MonoBehaviour) };

        private static readonly Dictionary<Type, ComponentProperty[]> MembersCache = new()
        {
            // The reflected values would bury the meaningful ones: shown like the Unity inspector instead.
            [typeof(Transform)] = TransformMembers(),
            [typeof(RectTransform)] = TransformMembers()
        };

        private static readonly Dictionary<(Type, string), ComponentProperty[]> Cache = new();

        /// <summary>
        /// The properties of a component of <paramref name="type"/> whose record has update samples of
        /// <paramref name="updateTypes"/>: the recorded ones first, in the type's order, then the others.
        /// </summary>
        public static IReadOnlyList<ComponentProperty> For(Type type, IEnumerable<MessageDescriptor> updateTypes)
        {
            var updates = updateTypes.ToArray();
            var key = (type, string.Join(",", updates.Select(update => update.FullName)));

            if (Cache.TryGetValue(key, out var properties))
                return properties;

            var members = MembersOf(type);
            var memberNames = members.Select(member => member.Name).ToArray();
            var recorded = new List<(int Order, ComponentProperty Property)>();
            var recordedMembers = new HashSet<string>();

            foreach (var update in updates)
            {
                foreach (var path in RecordedFields(update))
                {
                    var memberName = MemberFor(path[^1], memberNames);
                    var order = Array.IndexOf(memberNames, memberName);
                    var name = memberName ?? path[^1].JsonName;
                    var label = order >= 0 ? members[order].Label : DisplayName(name);
                    // Recorded as a number when the member is an enum, e.g. Camera.clearFlags.
                    var memberType = memberName == null
                        ? null
                        : type.GetProperty(memberName)?.PropertyType ?? type.GetField(memberName)?.FieldType;
                    recorded.Add((order >= 0 ? order : int.MaxValue,
                        new ComponentProperty(name, label, true,
                            c => AsEnum(RecordedValue(c, update, path), memberType))));

                    if (memberName != null)
                        recordedMembers.Add(memberName);
                }
            }

            properties = recorded.OrderBy(entry => entry.Order).Select(entry => entry.Property)
                .Concat(members.Where(member => !recordedMembers.Contains(member.Name))).ToArray();
            Cache[key] = properties;
            return properties;
        }

        /// <summary>
        /// The Unity member a record field stands for: the one named like the field in camelCase, whatever the case
        /// of its acronyms ("allow_hdr" is "allowHDR"). Null when there is none.
        /// </summary>
        public static string MemberFor(FieldDescriptor field, IEnumerable<string> memberNames)
        {
            return memberNames.FirstOrDefault(member =>
                string.Equals(member, field.JsonName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The fields of an update sample type holding recorded values, as paths from the sample: the updated
        /// component's identifier excepted, and the groups of fields shared by several types flattened (e.g. the
        /// ColliderProperties of every collider's update).
        /// </summary>
        public static IEnumerable<FieldDescriptor[]> RecordedFields(MessageDescriptor update)
        {
            foreach (var field in update.Fields.InDeclarationOrder())
            {
                if (field.Name == "component" && field.FieldType == FieldType.Message &&
                    field.MessageType == Sample.Unity.ComponentIdentifier.Descriptor)
                    continue;

                if (field.FieldType == FieldType.Message && !field.IsRepeated &&
                    field.MessageType.Name.EndsWith("Properties", StringComparison.Ordinal))
                {
                    foreach (var nested in RecordedFields(field.MessageType))
                        yield return nested.Prepend(field).ToArray();
                }
                else
                {
                    yield return new[] { field };
                }
            }
        }

        /// <summary>
        /// An integer as a value of <paramref name="enumType"/> when it is one, every bit being a defined flag for a
        /// [Flags] enum; else unchanged, e.g. a value the Unity version replaying does not define.
        /// </summary>
        public static object AsEnum(object value, Type enumType)
        {
            if (enumType is not { IsEnum: true } ||
                value is not (sbyte or byte or short or ushort or int or uint or long or ulong))
                return value;

            try
            {
                var bits = value is ulong u ? u : unchecked((ulong)Convert.ToInt64(value));
                var candidate = Enum.ToObject(enumType, bits);

                if (!enumType.IsDefined(typeof(FlagsAttribute), false))
                    return Enum.IsDefined(enumType, candidate) ? candidate : value;

                var definedBits = Enum.GetValues(enumType).Cast<object>()
                    .Aggregate(0UL, (all, flag) => all | ToBits(flag));
                return (ToBits(candidate) & ~definedBits) == 0 && (bits != 0 || Enum.IsDefined(enumType, candidate))
                    ? candidate
                    : value;
            }
            catch (Exception e) when (e is ArgumentException or OverflowException or InvalidCastException)
            {
                return value;
            }
        }

        // Of the enum's own width: an int enum's -1 is 32 bits set, not 64.
        private static ulong ToBits(object enumValue)
        {
            var number = Convert.ChangeType(enumValue, Enum.GetUnderlyingType(enumValue.GetType()));
            return number switch
            {
                ulong u => u,
                long l => unchecked((ulong)l),
                int i => unchecked((uint)i),
                short s => unchecked((ushort)s),
                sbyte b => unchecked((byte)b),
                _ => Convert.ToUInt64(number)
            };
        }

        // The recorded value at the replayed time, converted to its Unity type.
        private static object RecordedValue(Component component, MessageDescriptor update, FieldDescriptor[] path)
        {
            if (!ReplayObjects.GetRecordedUpdates(component).TryGetValue(update, out var message))
                return NotRecordedYet;

            object value = message;

            foreach (var field in path)
            {
                var parent = (IMessage)value;

                if (field.HasPresence && !field.Accessor.HasValue(parent))
                    return NotRecordedYet;

                value = field.Accessor.GetValue(parent);
            }

            return ToEngineValue(value);
        }

        private static object ToEngineValue(object value)
        {
            return value switch
            {
                Sample.Common.Vector2 v => v.ToEngineType(),
                Sample.Common.Vector3 v => v.ToEngineType(),
                Sample.Common.Vector4 v => v.ToEngineType(),
                Sample.Common.Quaternion q => q.ToEngineType(),
                Sample.Common.Color c => c.ToEngineType(),
                Sample.Common.Rect r => r.ToEngineType(),
                Sample.Common.Bounds b => b.ToEngineType(),
                Sample.Common.Matrix4x4 m => m.ToEngineType(),
                Sample.Unity.GameObjectIdentifier id => Referenced(ReplayObjects.Ids.GetGuid(id)),
                Sample.Unity.ComponentIdentifier id => Referenced(ReplayObjects.Ids.GetGuid(id)),
                Sample.Unity.AssetIdentifier id => Referenced(ReplayObjects.Ids.GetGuid(id)),
                IList list => list.Cast<object>().Select(ToEngineValue).ToArray(),
                // A message wrapping a single field, e.g. a list of materials.
                IMessage m when m.Descriptor.Fields.InDeclarationOrder().Count == 1 =>
                    ToEngineValue(m.Descriptor.Fields.InDeclarationOrder()[0].Accessor.GetValue(m)),
                _ => value
            };
        }

        // The replayed object of a recorded reference, else its GUID: not replayed is not "None".
        private static object Referenced(Guid guid)
        {
            if (guid == Guid.Empty)
                return null;

            var replayed = ReplayObjects.FindReplayed(guid);
            return replayed != null ? replayed : guid;
        }

        // The members of a Unity type, not recorded.
        private static ComponentProperty[] MembersOf(Type type)
        {
            if (MembersCache.TryGetValue(type, out var members))
                return members;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;

            var fromProperties = type.GetProperties(flags)
                .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && IsShown(p, p.PropertyType))
                .Select(p => Member(p.Name, p.GetValue));
            var fromFields = type.GetFields(flags)
                .Where(f => IsShown(f, f.FieldType))
                .Select(f => Member(f.Name, f.GetValue));

            // In the order the type declares them, closer to the Unity inspector's than alphabetical.
            members = fromProperties.Concat(fromFields).ToArray();
            MembersCache[type] = members;
            return members;
        }

        private static ComponentProperty Member(string name, Func<Component, object> get, string label = null)
        {
            return new ComponentProperty(name, label ?? DisplayName(name), false, get);
        }

        private static ComponentProperty[] TransformMembers()
        {
            return new[]
            {
                Member("localPosition", c => ((Transform)c).localPosition, "Position"),
                Member("localRotation", c => ((Transform)c).localRotation, "Rotation"),
                Member("localScale", c => ((Transform)c).localScale, "Scale"),
                Member("position", c => ((Transform)c).position, "World Position"),
                Member("rotation", c => ((Transform)c).rotation, "World Rotation")
            };
        }

        private static bool IsShown(MemberInfo member, Type valueType)
        {
            return !PlumbingTypes.Contains(member.DeclaringType) && !Excluded.Contains(member.Name) &&
                   !member.IsDefined(typeof(ObsoleteAttribute), true) && IsSimple(valueType);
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
                _ when value == NotRecordedYet => "—",
                Object o => o != null ? ObjectName(o) : "None",
                Guid guid => guid.ToString("N"),
                Matrix4x4 m => string.Join(", ", Enumerable.Range(0, 16).Select(i => Format(m[i / 4, i % 4]))),
                IList list => $"[{string.Join(", ", list.Cast<object>().Select(item => Format(item)))}]",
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
                Bounds b => $"center {Format(b.center)}, extent {Format(b.extents)}",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString()
            };
        }

        /// <summary>
        /// Full precision, culture invariant text of a value, as copied: "0, 5.5, -11". Empty for no value; rotations
        /// as Euler angles, in degrees; masks as their number.
        /// </summary>
        public static string FormatExact(object value)
        {
            return value switch
            {
                null => "",
                _ when value == NotRecordedYet => "",
                Object o => o != null ? ObjectName(o) : "",
                Guid guid => guid.ToString("N"),
                float f => f.ToString("R", CultureInfo.InvariantCulture),
                double d => d.ToString("R", CultureInfo.InvariantCulture),
                bool b => b ? "true" : "false",
                Vector2 v => Join(v.x, v.y),
                Vector3 v => Join(v.x, v.y, v.z),
                Vector4 v => Join(v.x, v.y, v.z, v.w),
                Quaternion q => Join(q.eulerAngles.x, q.eulerAngles.y, q.eulerAngles.z),
                Color c => Join(c.r, c.g, c.b, c.a),
                Rect r => Join(r.x, r.y, r.width, r.height),
                // Center then extent, as shown.
                Bounds b => Join(b.center.x, b.center.y, b.center.z, b.extents.x, b.extents.y, b.extents.z),
                Matrix4x4 m => Join(Enumerable.Range(0, 16).Select(i => (object)m[i / 4, i % 4]).ToArray()),
                LayerMask m => m.value.ToString(CultureInfo.InvariantCulture),
                // The number too, which stays exact whatever the names of the Unity version reading it.
                Enum e => $"{e} ({Convert.ChangeType(e, Enum.GetUnderlyingType(e.GetType()), CultureInfo.InvariantCulture)})",
                IList list => $"[{Join(list.Cast<object>().ToArray())}]",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString()
            };
        }

        /// <summary>A value as "Copy value" copies it: as <see cref="FormatExact"/>, but an enum by its name only.</summary>
        public static string FormatCopiedValue(object value)
        {
            return value is Enum ? Format(value) : FormatExact(value);
        }

        // Assets made at runtime, e.g. ProBuilder meshes, often have no name.
        private static string ObjectName(Object o)
        {
            return string.IsNullOrEmpty(o.name) ? $"Unnamed {o.GetType().Name}" : o.name;
        }

        private static string Join(params object[] values)
        {
            return string.Join(", ", values.Select(FormatExact));
        }

        /// <summary>
        /// A component's values as tab separated rows under a commented line giving their context, to paste in a
        /// spreadsheet or a dataframe: "# Main Camera / Camera  t=00:00:19.725 …", then name, member, value, recorded.
        /// </summary>
        public static string ToTsv(CopyContext context, IEnumerable<CopiedValue> values)
        {
            var lines = new List<string>
            {
                $"# {context.ObjectName} / {context.Component}\tt={FormatTime(context.TimeNs)}\t" +
                $"time_ns={context.TimeNs}\tpath={context.Path}\tguid={context.Guid:N}",
                "name\tmember\tvalue\trecorded"
            };
            lines.AddRange(values.Select(value =>
                $"{TsvCell(value.Label)}\t{value.Name}\t{TsvCell(value.Value)}\t{(value.Recorded ? "yes" : "no")}"));
            return string.Join("\n", lines);
        }

        /// <summary>
        /// A component's values as a JSON object with their context, the recorded ones apart from the others, which
        /// are the replayed object's.
        /// </summary>
        public static string ToJson(CopyContext context, IEnumerable<CopiedValue> values)
        {
            var copied = values.ToArray();
            return "{" +
                   $"\"object\":{JsonString(context.ObjectName)},\"path\":{JsonString(context.Path)}," +
                   $"\"component\":{JsonString(context.Component)},\"guid\":\"{context.Guid:N}\"," +
                   $"\"time_ns\":{context.TimeNs}," +
                   $"\"recorded\":{JsonObject(copied.Where(value => value.Recorded))}," +
                   $"\"other\":{JsonObject(copied.Where(value => !value.Recorded))}" +
                   "}";
        }

        /// <summary>A time in nanoseconds as hours, minutes, seconds and milliseconds: "00:00:19.725".</summary>
        public static string FormatTime(ulong timeNs)
        {
            return TimeSpan.FromTicks((long)(timeNs / 100)).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);
        }

        private static string TsvCell(string text)
        {
            return text.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
        }

        private static string JsonObject(IEnumerable<CopiedValue> values)
        {
            return "{" + string.Join(",", values.Select(value => $"{JsonString(value.Name)}:{JsonValue(value.Value)}")) +
                   "}";
        }

        // Numbers and booleans as such, anything else as a string.
        private static string JsonValue(string text)
        {
            if (text is "true" or "false")
                return text;

            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
                   !double.IsNaN(number) && !double.IsInfinity(number)
                ? text
                : JsonString(text);
        }

        private static string JsonString(string text)
        {
            var json = new System.Text.StringBuilder("\"");

            foreach (var c in text ?? "")
            {
                json.Append(c switch
                {
                    '"' => "\\\"",
                    '\\' => "\\\\",
                    '\n' => "\\n",
                    '\r' => "\\r",
                    '\t' => "\\t",
                    < ' ' => $"\\u{(int)c:x4}",
                    _ => c.ToString()
                });
            }

            return json.Append('"').ToString();
        }

        /// <summary>The axes of a vector or rotation, shown in columns like the Unity inspector, else null.</summary>
        public static (string Name, string Text)[] Axes(object value)
        {
            return value switch
            {
                Vector2 v => new[] { ("X", Format(v.x)), ("Y", Format(v.y)) },
                Vector3 v => new[] { ("X", Format(v.x)), ("Y", Format(v.y)), ("Z", Format(v.z)) },
                Vector4 v => new[] { ("X", Format(v.x)), ("Y", Format(v.y)), ("Z", Format(v.z)), ("W", Format(v.w)) },
                Vector2Int v => new[] { ("X", Format(v.x)), ("Y", Format(v.y)) },
                Vector3Int v => new[] { ("X", Format(v.x)), ("Y", Format(v.y)), ("Z", Format(v.z)) },
                Quaternion q => new[]
                {
                    ("X", Format(q.eulerAngles.x) + "°"), ("Y", Format(q.eulerAngles.y) + "°"),
                    ("Z", Format(q.eulerAngles.z) + "°")
                },
                _ => null
            };
        }

        /// <summary>
        /// The parts of a composite value, shown as child rows like in the Unity inspector: bounds as their center
        /// and extent, always shown; matrices as their rows, lists of more than two items and nested messages in a
        /// foldout, collapsed, whose header gives the summary. Null for a value shown on one line.
        /// </summary>
        public static (string Summary, bool Folded, (string Label, string Key, object Value)[] Parts)? Parts(
            object value)
        {
            switch (value)
            {
                case Bounds b:
                    return ("", false, new[] { ("Center", "center", (object)b.center), ("Extent", "extents", b.extents) });
                case Matrix4x4 m:
                    return ("4×4", true,
                        Enumerable.Range(0, 4).Select(i => ($"Row {i}", $"GetRow({i})", (object)m.GetRow(i))).ToArray());
                case IList { Count: > 2 } list:
                    return ($"({list.Count})", true,
                        Enumerable.Range(0, list.Count).Select(i => ($"Element {i}", $"[{i}]", list[i])).ToArray());
                case IMessage message:
                    return ($"({message.Descriptor.Name})", true, message.Descriptor.Fields.InDeclarationOrder()
                        .Select(field => (DisplayName(field.JsonName), field.JsonName,
                            ToEngineValue(field.Accessor.GetValue(message))))
                        .ToArray());
                default:
                    return null;
            }
        }

        /// <summary>A color as hexadecimal RGB, with its alpha when not opaque: "#FFF4D6  α 0.5".</summary>
        public static string FormatColor(Color color)
        {
            var hex = "#" + ColorUtility.ToHtmlStringRGB(color);
            return color.a < 1 ? $"{hex}  α {Format(color.a)}" : hex;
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

            var layers = Enumerable.Range(0, 32).Where(bit => (bits & (1u << bit)) != 0).ToArray();
            return (layers.Length == 1 ? "Layer " : "Layers ") + string.Join(", ", layers);
        }
    }
}
