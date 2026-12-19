using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PLUME.Viewer
{
    /// <summary>
    /// Values an analysis computed, as a table: a data set of a result, e.g. its quantities or a matrix, or the table of
    /// another data set (see <see cref="DataSet.TableOf"/>). Shown on its result's card, copied or exported as CSV,
    /// never in the viewports. Cells are strings or numbers; numbers are written with a dot, whatever the culture.
    /// </summary>
    public sealed class ValueTable : DataSet
    {
        public ValueTable(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<object>> rows)
        {
            Columns = columns;
            Rows = rows;
        }

        public IReadOnlyList<string> Columns { get; }
        public IReadOnlyList<IReadOnlyList<object>> Rows { get; }

        /// <summary>Whether it has no row.</summary>
        public override bool IsEmpty => Rows.Count == 0;

        internal override ValueTable TableOf(Func<Guid, string> nameOf) => this;

        internal override IEnumerable<(string Suffix, Action<string> Write)> ExportFiles(Func<Guid, string> nameOf)
        {
            yield return (".csv", path => System.IO.File.WriteAllText(path, ToCsv()));
        }

        /// <summary>A table of one quantity per row, with its value and unit, empty for counts.</summary>
        public static ValueTable Quantities(params (string Name, double Value, string Unit)[] quantities) =>
            new(new[] { "Quantity", "Value", "Unit" },
                quantities.Select(q => (IReadOnlyList<object>)new object[] { q.Name, q.Value, q.Unit }).ToList());

        /// <summary>A cell as shown on the card, e.g. "12.346".</summary>
        public static string Display(object cell) => Format(cell, "0.###");

        /// <summary>Tab-separated, one line per row after the header, e.g. to paste into a spreadsheet. Tabs and line
        /// breaks in cells become spaces.</summary>
        public string ToTsv() => Join("\t", "\n", cell => cell.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '));

        /// <summary>Comma-separated (RFC 4180): a cell holding a comma, quote or line break is quoted, its quotes
        /// doubled.</summary>
        public string ToCsv() => Join(",", "\r\n", cell => cell.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0
            ? cell
            : $"\"{cell.Replace("\"", "\"\"")}\"");

        private string Join(string separator, string lineBreak, Func<string, string> escape) =>
            string.Join(lineBreak, new[] { Columns.Select(escape) }
                .Concat(Rows.Select(row => row.Select(cell => escape(Format(cell, "0.######")))))
                .Select(cells => string.Join(separator, cells))) + lineBreak;

        private static string Format(object cell, string numberFormat) => cell switch
        {
            null => "",
            string text => text,
            IFormattable number => number.ToString(numberFormat, CultureInfo.InvariantCulture),
            _ => cell.ToString()
        };
    }
}
