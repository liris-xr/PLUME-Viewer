using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    /// <summary>
    /// A <see cref="ValueTable"/> on a result's card: its header dimmed, numbers aligned right, then Copy, which puts
    /// it tab-separated in the clipboard, and Export CSV.
    /// </summary>
    public sealed class ValueTableElement : VisualElement
    {
        private const long CopiedFeedbackMs = 1500;

        /// <param name="export">Exports the table, e.g. asking where to save it.</param>
        public ValueTableElement(ValueTable table, Action export)
        {
            AddToClassList("value-table");
            // Aligned as the column's values.
            var numeric = table.Columns.Select((_, i) => table.Rows.Count > 0 && table.Rows[0][i] is IFormattable)
                .ToList();
            Add(Row(table.Columns, numeric, true));
            foreach (var row in table.Rows)
                Add(Row(row, numeric, false));

            var actions = new VisualElement();
            actions.AddToClassList("value-table__actions");
            var copy = new Button { text = "Copy", tooltip = "Copy the values, tab-separated, to paste into a spreadsheet" };
            copy.clicked += () =>
            {
                GUIUtility.systemCopyBuffer = table.ToTsv();
                copy.text = "Copied";
                copy.schedule.Execute(() => copy.text = "Copy").ExecuteLater(CopiedFeedbackMs);
            };
            actions.Add(copy);
            actions.Add(new Button(export) { text = "Export CSV", tooltip = "Save the values as a CSV file" });
            Add(actions);
        }

        private static VisualElement Row(IEnumerable<object> cells, IReadOnlyList<bool> numeric, bool header)
        {
            var row = new VisualElement();
            row.AddToClassList("value-table__row");
            row.EnableInClassList("value-table__row--header", header);
            var column = 0;
            foreach (var cell in cells)
            {
                var label = new Label(ValueTable.Display(cell));
                label.AddToClassList("value-table__cell");
                // USS has no :first-child.
                label.EnableInClassList("value-table__cell--name", column == 0);
                label.EnableInClassList("value-table__cell--number", numeric[column++]);
                row.Add(label);
            }

            return row;
        }
    }
}
