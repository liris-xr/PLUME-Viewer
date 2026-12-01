using System;
using System.Collections.Generic;
using System.Linq;

namespace PLUME.Viewer.Pickers
{
    /// <summary>Lists of GUIDs as written in fields and copied to the clipboard: separated by commas.</summary>
    public static class GuidList
    {
        /// <summary>The valid GUIDs of the list, in order. Invalid entries are skipped.</summary>
        public static List<Guid> Parse(string commaSeparatedGuids)
        {
            var guids = new List<Guid>();

            foreach (var token in (commaSeparatedGuids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (Guid.TryParse(token.Trim(), out var guid))
                    guids.Add(guid);
            }

            return guids;
        }

        public static string Format(IEnumerable<Guid> guids)
        {
            return string.Join(",", guids.Select(guid => guid.ToString("N")));
        }
    }
}
