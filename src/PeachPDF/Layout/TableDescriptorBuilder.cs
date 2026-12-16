using PeachBrackets.Building;
using System;

namespace PeachPDF.Layout
{
    /// <summary>
    /// Builds one <see cref="IContainer.Table"/> call's column/header/footer/row children of
    /// <paramref name="tableBox"/> (a <c>table</c> element). The table, its column group, columns, row groups, rows and cells are
    /// real elements of those names, so the default style sheet and the tagged-PDF structure treat them as HTML's. Every child is classified purely by its
    /// own <c>display</c> value (<c>CssLayoutEngineTable</c> scans <c>tableBox.Boxes</c> once,
    /// switching on each child's resolved display) - unlike HTML's own anonymous-table-object
    /// construction, there's no positional requirement (colgroup need not precede rows), so each builder
    /// method below is independent of the others' call order.
    /// </summary>
    internal sealed class TableDescriptorBuilder(DocumentNode tableBox) : ITableDescriptor
    {
        public void Columns(Action<ITableColumnsDescriptor> handler)
        {
            ArgumentNullException.ThrowIfNull(handler);

            var colGroupBox = tableBox.AppendElement("colgroup");
            colGroupBox.SetStyle("display", "table-column-group");

            // table-layout: fixed makes each <col>'s own width authoritative (CSS Tables §3.3) instead of
            // the auto algorithm recomputing column widths from cell content - but CssLayoutEngineTable
            // only actually switches to the fixed algorithm when the table itself resolves to a definite
            // width (its own §17.5.2.1 precondition: fixed layout needs a definite table width to
            // distribute among columns in the first place). A declarative table with explicit columns has
            // no other way to state that width, so default it to 100% of the available space - the same
            // "fill the container" default a QuestPDF-style table is expected to have.
            tableBox.SetStyle("table-layout", "fixed");
            tableBox.SetStyle("width", "100%");

            var columns = new TableColumnsDescriptorBuilder(colGroupBox);
            handler(columns);
            columns.ResolveRelativeColumnWidths();
        }

        public void Header(Action<ITableRowDescriptor> handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            BuildRowGroup("table-header-group", handler);
        }

        public void Footer(Action<ITableRowDescriptor> handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            BuildRowGroup("table-footer-group", handler);
        }

        public void Row(Action<ITableRowDescriptor> handler)
        {
            ArgumentNullException.ThrowIfNull(handler);

            var row = tableBox.AppendElement("tr");
            row.SetStyle("display", "table-row");
            handler(new TableRowDescriptorBuilder(row));
        }

        private void BuildRowGroup(string groupDisplay, Action<ITableRowDescriptor> handler)
        {
            // Named like the table and its rows, so the default sheet's rules apply: among them thead/tfoot's
            // break-inside: avoid, without which css-tables-3 §6.2 does not repeat the group on each page.
            var group = tableBox.AppendElement(groupDisplay == "table-header-group" ? "thead" : "tfoot");
            group.SetStyle("display", groupDisplay);

            var row = group.AppendElement("tr");
            row.SetStyle("display", "table-row");
            handler(new TableRowDescriptorBuilder(row));
        }
    }
}
