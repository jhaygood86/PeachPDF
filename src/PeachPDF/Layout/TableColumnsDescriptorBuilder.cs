using PeachBrackets.Building;
using System.Collections.Generic;
using System.Linq;

namespace PeachPDF.Layout
{
    /// <summary>
    /// Builds one <see cref="ITableDescriptor.Columns"/> call's <c>&lt;col&gt;</c> children of
    /// <paramref name="colGroupBox"/> (a <c>display: table-column-group</c> box). A relative column's
    /// actual width isn't known until every column has been declared, so each one is recorded here and
    /// only resolved into a real <c>width</c> by <see cref="ResolveRelativeColumnWidths"/>, which
    /// <see cref="TableDescriptorBuilder.Columns"/> calls once the whole handler has returned.
    /// </summary>
    internal sealed class TableColumnsDescriptorBuilder(DocumentNode colGroupBox) : ITableColumnsDescriptor
    {
        private readonly List<(DocumentNode Box, double Weight)> _relativeColumns = [];

        public ITableColumnsDescriptor RelativeColumn(double weight = 1)
        {
            var column = colGroupBox.AppendElement("col");
            column.SetStyle("display", "table-column");
            _relativeColumns.Add((column, weight));
            return this;
        }

        public ITableColumnsDescriptor FixedColumn(PdfLength width)
        {
            var column = colGroupBox.AppendElement("col");
            column.SetStyle("display", "table-column");

            // CssLayoutEngineTable.TryGetColumnElementWidth only reads a <col>'s width when it's a
            // percentage or a pixel/unitless length - a pre-existing, deliberate limitation of that one
            // reader (an absolute unit like pt/in/cm is silently ignored there, by its own doc comment).
            // Converting to the equivalent pixel length here means a FixedColumn declared in any
            // PdfLength unit still actually constrains the column, without touching that shared reader
            // (which auto-layout tables also depend on).
            column.SetStyle("width", PdfLength.Pixels(width.ToPoints() / 0.75));
            return this;
        }

        internal void ResolveRelativeColumnWidths()
        {
            var totalWeight = _relativeColumns.Sum(c => c.Weight);
            if (!(totalWeight > 0)) return;

            // Beside fixed columns these percentages over-fill the table, and fixed table layout shrinks them into the
            // room the fixed columns leave, keeping their ratio (css-tables-3 §3.9.3.1).
            foreach (var (column, weight) in _relativeColumns)
            {
                column.SetStyle("width", PdfLength.Percent(weight / totalWeight * 100));
            }
        }
    }
}
