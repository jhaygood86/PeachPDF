using System.Globalization;
using System.Text.RegularExpressions;

using PeachPDF.Tests.TestSupport;

namespace PeachPDF.Tests.Integration
{
    /// <summary>
    /// Fixed table layout's column widths (css-tables-3 §3.9.3), read back from the cell backgrounds a saved PDF fills, in points. The box-by-box
    /// cases are in <c>PeachBrackets.Engine.Tests</c> (<c>TableFixedColumnDistributionTests</c>).
    /// </summary>
    public class TableFixedColumnPdfTests
    {
        private static readonly string[] Colors = ["1 0.8 0.8", "0.8 1 0.8", "0.8 0.8 1"];
        private static readonly string[] Backgrounds = ["#fcc", "#cfc", "#ccf"];

        private static async Task<double[]> WidthsAsync(string tableStyle, params string[] columnWidths)
        {
            var columns = string.Concat(columnWidths.Select(w => $"<col style='width:{w}'>"));
            var cells = string.Concat(columnWidths.Select((_, i) =>
                $"<td style='padding:0;background:{Backgrounds[i]}'><div style='height:10pt'></div></td>"));
            var html = "<!DOCTYPE html><html><head><style>body { margin: 0 }</style></head><body>" +
                       $"<table style='table-layout:fixed;border-spacing:0;{tableStyle}'>{columns}<tr>{cells}</tr></table></body></html>";

            var file = (await new PdfGenerator().GeneratePdf(html, PageSize.A4)).Inspect();
            var fill = new Regex(@"(?<c>\S+ \S+ \S+) rg\s+(?:/\S+ gs\s+)?\S+ \S+ (?<w>\S+) \S+ re\s+f", RegexOptions.CultureInvariant);
            var widths = new double[columnWidths.Length];
            foreach (Match m in fill.Matches(file.ContentText(file.Pages[0])))
            {
                var column = Array.IndexOf(Colors, m.Groups["c"].Value);
                if (column >= 0) widths[column] = Math.Abs(double.Parse(m.Groups["w"].Value, CultureInfo.InvariantCulture));
            }

            return widths;
        }

        [Theory]
        // Percentages that over-fill the table shrink in ratio; the length column keeps its width.
        [InlineData("width:555pt", new[] { "28pt", "16.6667%", "83.3333%" }, new[] { 28, 87.83, 439.17 })]
        // With no auto column the extra width goes to the length columns in ratio...
        [InlineData("width:300pt", new[] { "20pt", "10pt", "10%" }, new[] { 180.0, 90, 30 })]
        // ...and to the percentage columns when there are no lengths.
        [InlineData("width:400pt", new[] { "10%", "30%" }, new[] { 100.0, 300 })]
        // Columns that are all zero share it evenly.
        [InlineData("width:400pt", new[] { "0", "0" }, new[] { 200.0, 200 })]
        // A min-content table is only as wide as its columns.
        [InlineData("width:min-content", new[] { "120pt", "80pt" }, new[] { 120.0, 80 })]
        public async Task ColumnsAreDistributedAsInFixedMode(string tableStyle, string[] columns, double[] expected)
        {
            var widths = await WidthsAsync(tableStyle, columns);

            Assert.Equal(expected.Length, widths.Length);
            for (var i = 0; i < expected.Length; i++)
                Assert.Equal(expected[i], widths[i], 0.05);
        }
    }
}
