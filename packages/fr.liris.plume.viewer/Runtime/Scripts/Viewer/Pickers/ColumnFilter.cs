using System;
using System.Collections.Generic;
using System.Linq;

namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Filter of a list column: rows are kept when one of their values contains the text, and is one of the chosen
    /// values when any are chosen. Case is ignored.
    /// </summary>
    public sealed class ColumnFilter
    {
        public string Text { get; set; } = "";

        /// <summary>Values a row must have one of. None chosen keeps every row.</summary>
        public ISet<string> Chosen { get; } = new HashSet<string>();

        public bool IsActive => Text.Length > 0 || Chosen.Count > 0;

        public bool Accepts(IEnumerable<string> values)
        {
            var list = values as IReadOnlyCollection<string> ?? values.ToList();

            var containsText = Text.Length == 0 ||
                               list.Any(value => value.IndexOf(Text, StringComparison.OrdinalIgnoreCase) >= 0);
            return containsText && (Chosen.Count == 0 || list.Any(Chosen.Contains));
        }

        public void Clear()
        {
            Text = "";
            Chosen.Clear();
        }
    }
}
