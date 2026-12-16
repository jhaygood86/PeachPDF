using PeachBrackets.Html.Dom;
using System.Linq;
using System.Threading.Tasks;
using static PeachBrackets.Engine.Tests.TestSupport.LayoutHarness;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// css-tables-3 §3.9.3's fixed-mode column distribution: percentages that over-fill shrink in ratio beside lengths, extra
    /// width goes to auto, then length, then percentage columns, and a spanning cell's width covers the spacing it spans.
    /// Expected widths are Chrome's for the same markup.
    /// </summary>
    public class TableFixedColumnDistributionTests
    {
        [Theory]
        // Percentages beside a length column share what it leaves, keeping their 1:5 ratio (issue #2590).
        [InlineData("<col style='width:28pt'><col style='width:16.6667%'><col style='width:83.3333%'>", "", new[] { 28.0, 87.83, 439.17 })]
        // Percentages alone adding to more than 100% are scaled into the table.
        [InlineData("<col style='width:100%'><col style='width:100%'>", "", new[] { 277.5, 277.5 })]
        // Lengths that alone exceed the table leave the percentage columns nothing, never a negative width.
        [InlineData("<col style='width:600pt'><col style='width:50%'><col style='width:50%'>", "", new[] { 600.0, 0, 0 })]
        // The same rule for widths stated by first-row cells.
        [InlineData("", "<td style='width:55pt'></td><td style='width:50%'></td><td style='width:50%'></td>", new[] { 55.0, 250, 250 })]
        // Extra width: to the auto column...
        [InlineData("", "<td style='width:100pt'></td><td style='width:10%'></td><td></td>", new[] { 100.0, 55.5, 399.5 })]
        // ...else to the length columns in ratio...
        [InlineData("", "<td style='width:20pt'></td><td style='width:10pt'></td><td style='width:10%'></td>", new[] { 333.0, 166.5, 55.5 })]
        // ...else to the percentage columns in ratio.
        [InlineData("", "<td style='width:10%'></td><td style='width:30%'></td>", new[] { 138.75, 416.25 })]
        // A zero width is a stated width, so the auto column takes everything.
        [InlineData("", "<td style='width:0'></td><td></td>", new[] { 0.0, 555 })]
        // Columns that are all zero wide share the extra evenly.
        [InlineData("", "<td style='width:0'></td><td style='width:0'></td>", new[] { 277.5, 277.5 })]
        public async Task ColumnsAreDistributedAsInFixedMode(string columns, string cells, double[] expected)
        {
            var widths = await WidthsAsync("", columns, cells.Length > 0 ? cells : string.Concat(expected.Select(_ => "<td></td>")));

            Assert.Equal(expected.Length, widths.Length);
            for (var i = 0; i < expected.Length; i++)
                Assert.Equal(expected[i], widths[i], tolerance: 0.1);
        }

        [Fact]
        public async Task ASpanningLengthCoversTheSpacingBetweenItsColumns()
        {
            var widths = await WidthsAsync("border-spacing:8pt;", "",
                "<td colspan='2' style='width:108pt'></td><td style='width:100pt'></td>",
                width: "232pt");

            // 108pt over two columns and the 8pt between them; 100pt beside it; three 8pt gaps: nothing is left over.
            Assert.Equal(108, widths[0], 1);
            Assert.Equal(100, widths[1], 1);
        }

        [Fact]
        public async Task FixedLayoutKeepsAColumnNoCellStartsIn()
        {
            var (root, _) = await LayoutAsync(Wrap(
                "<table id='t' style='table-layout:fixed; width:0; border-collapse:separate; border-spacing:10pt'><tr><td colspan='3' style='padding:0'></td></tr></table>"));
            var table = FindById(root, "t")!;

            Assert.Equal(40, table.ActualRight - table.Location.X, 1);
        }

        [Theory]
        [InlineData("fixed")]
        [InlineData("auto")]
        public async Task AMinContentTableIsAsNarrowAsItsColumns(string layout)
        {
            var (root, _) = await LayoutAsync(Wrap(
                $"<table id='t' style='table-layout:{layout}; width:min-content; border-spacing:0'><tr><td style='width:200pt; padding:0'>a</td><td style='padding:0'><div style='width:100pt'></div></td></tr></table>"));
            var table = FindById(root, "t")!;

            // Fixed layout measures no content, so only the stated column counts. Auto layout is as narrow as its content, the same
            // as for width: 0, which also gives up the first cell's declared width (Chrome does the same).
            var width = table.ActualRight - table.Location.X;
            if (layout == "fixed") Assert.Equal(200, width, tolerance: 0.1);
            else Assert.InRange(width, 100, 115);
        }

        [Theory]
        [InlineData("display:flex")]
        [InlineData("float:left")]
        public async Task AParentSizedToAMinContentTableKeepsItsWidth(string parent)
        {
            var (root, _) = await LayoutAsync(Wrap(
                $"<div id='p' style='{parent}'><table id='t' style='table-layout:fixed; width:min-content; border-spacing:0'><col style='width:200pt'><tr><td style='padding:0'><div style='width:200pt'></div></td></tr></table><div id='n'>next</div></div>"));
            var table = FindById(root, "t")!;
            var next = FindById(root, "n")!;

            Assert.Equal(200, table.ActualRight - table.Location.X, tolerance: 0.1);
            // The sibling does not overlap the table: beside it in the flex row, below it in the float.
            Assert.True(next.Location.X >= table.ActualRight - 0.1 || next.Location.Y >= table.ActualBottom - 0.1);
        }

        [Theory]
        [InlineData("<col style='width:0'><col>", "<td></td><td></td>", new[] { 0.0, 555 })]
        // HTML's width attribute ignores zero.
        [InlineData("", "<td width='0'></td><td></td>", new[] { 277.5, 277.5 })]
        public async Task ZeroWidths(string columns, string cells, double[] expected)
        {
            var widths = await WidthsAsync("", columns, cells);

            Assert.Equal(expected[0], widths[0], tolerance: 0.1);
            Assert.Equal(expected[1], widths[1], tolerance: 0.1);
        }

        // css-tables-3 §3.9.3: a percentage cell's padding is added to its width in fixed layout too (issue #2398).
        [Fact]
        public async Task APercentageCellsPaddingWidensItsColumn()
        {
            var widths = await WidthsAsync("", "", "<td style='width:50%; padding:0 15pt'></td><td></td>", width: "300pt");

            Assert.Equal(180, widths[0], tolerance: 0.1);
            Assert.Equal(120, widths[1], tolerance: 0.1);
        }

        private static async Task<double[]> WidthsAsync(string tableStyle, string columns, string cells, string width = "555pt")
        {
            var (root, _) = await LayoutAsync(Wrap(
                $"<style>td {{ padding:0 }}</style><table style='table-layout:fixed; width:{width}; border-spacing:0; {tableStyle}'>{columns}<tr id='r'>{cells}</tr></table>"));

            return [.. FindById(root, "r")!.Boxes.Select(c => c.ActualRight - c.Location.X)];
        }
    }
}
