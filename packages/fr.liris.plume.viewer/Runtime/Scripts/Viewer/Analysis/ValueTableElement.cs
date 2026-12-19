using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// A <see cref="ValueTable"/> on a result's card: its header dimmed, numbers aligned right, each column as wide as
    /// its widest cell, scrolled sideways when they don't fit, then Copy, which puts it tab-separated in the clipboard,
    /// and Export CSV.
    /// </summary>
    public sealed class ValueTableElement : VisualElement
    {
        private const long CopiedFeedbackMs = 1500;

        /// <param name="export">Exports the table, e.g. asking where to save it.</param>
        public ValueTableElement(ValueTable table, Action export)
        {
            AddToClassList("value-table");
            // Laid out column by column, for each to be as wide as its cells; the rows line up, the cells being of one
            // height. A scroller rather than a scroll view: the wheel keeps scrolling the results.
            var viewport = new VisualElement();
            viewport.AddToClassList("value-table__viewport");
            var columns = new VisualElement();
            columns.AddToClassList("value-table__columns");
            viewport.Add(columns);
            for (var i = 0; i < table.Columns.Count; i++)
                columns.Add(Column(table, i));
            Add(viewport);

            var scroller = new Scroller(0, 0, offset => columns.style.left = -offset, SliderDirection.Horizontal);
            scroller.AddToClassList("value-table__scroller");
            columns.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                var overflow = Mathf.Max(0, columns.Children().Sum(column => column.layout.width) -
                                            viewport.layout.width);
                scroller.highValue = overflow;
                scroller.style.display = overflow > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            });
            Add(scroller);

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

        // Its header, then its cells, aligned as its values.
        private static VisualElement Column(ValueTable table, int index)
        {
            var column = new VisualElement();
            column.AddToClassList("value-table__column");
            // USS has no :first-child.
            column.EnableInClassList("value-table__column--name", index == 0);
            column.EnableInClassList("value-table__column--number",
                table.Rows.Count > 0 && table.Rows[0][index] is IFormattable);
            column.Add(Cell(table.Columns[index], true));
            foreach (var row in table.Rows)
                column.Add(Cell(row[index], false));
            return column;
        }

        private static Label Cell(object value, bool header)
        {
            var cell = new Label(ValueTable.Display(value));
            cell.AddToClassList("value-table__cell");
            cell.EnableInClassList("value-table__cell--header", header);
            return cell;
        }
    }
}
