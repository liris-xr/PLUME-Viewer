using System;
using System.Collections.Generic;
using System.Linq;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Search over recorded objects with the syntax of the Unity hierarchy: words match the name, path or GUID,
    /// "t:Light" a component type and "tag:Player" a tag. Every part must match; case is ignored.
    /// </summary>
    public sealed class ObjectQuery
    {
        public static readonly ObjectQuery Empty = Parse("");

        private readonly string[] _words;
        private readonly string[] _types;
        private readonly string[] _tags;

        public bool IsEmpty => _words.Length == 0 && _types.Length == 0 && _tags.Length == 0;

        private ObjectQuery(string[] words, string[] types, string[] tags)
        {
            _words = words;
            _types = types;
            _tags = tags;
        }

        public static ObjectQuery Parse(string text)
        {
            var words = new List<string>();
            var types = new List<string>();
            var tags = new List<string>();

            foreach (var token in (text ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.StartsWith("t:") && token.Length > 2)
                    types.Add(token[2..]);
                else if (token.StartsWith("tag:") && token.Length > 4)
                    tags.Add(token[4..]);
                else
                    words.Add(token);
            }

            return new ObjectQuery(words.ToArray(), types.ToArray(), tags.ToArray());
        }

        /// <param name="currentName">Name at the replayed time, which may differ from the recorded ones.</param>
        public bool Matches(RecordObjectInfo info, string currentName = null)
        {
            var searchText = currentName == null
                ? info.SearchKey
                : currentName.ToLowerInvariant() + "\n" + info.SearchKey;
            return Matches(searchText, info.Components.Select(component => component.Type), info.Tag);
        }

        /// <param name="searchText">Lower case text the words are searched in.</param>
        public bool Matches(string searchText, IEnumerable<string> componentTypes, string tag)
        {
            if (!_words.All(searchText.Contains))
                return false;

            if (_types.Length > 0)
            {
                var lowerTypes = componentTypes.Select(type => type.ToLowerInvariant()).ToList();

                if (!_types.All(type => lowerTypes.Any(componentType => componentType.Contains(type))))
                    return false;
            }

            return _tags.All(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));
        }
    }
}
