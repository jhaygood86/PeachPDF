using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html.Dom;
using PeachPDF;
using PeachPDF.Tests.TestSupport;
using Xunit;

namespace PeachBrackets.Engine.Tests.Html.Core.Dom
{
    /// <summary>
    /// A collapsed-border table that runs onto a second page: the resolved borders are built in one continuous space, so a
    /// vertical line has to be cut where the page break leaves a gap between two rows, and the horizontal line on the break
    /// has to be drawn above the row that continues as well as under the row it follows.
    /// </summary>
    public class CollapsedBorderRowBreakTests
    {
        private const double Tolerance = 0.6;

        private static async Task<(CssBox Table, List<CssBox> Rows, int Pages)> LayoutAsync(string head, int rows, string rowTemplate)
        {
            var body = string.Concat(Enumerable.Range(0, rows).Select(i => string.Format(rowTemplate, i)));
            var (root, container) = await PdfGeneratorLayoutHarness.LayoutAsync(
                "<!DOCTYPE html><html><head><meta charset='utf-8'><style>@page { size: 300pt 250pt; margin: 20pt } " +
                "body { margin:0; font: 10pt/12pt Arial } table { border-collapse: collapse } " +
                "td { border: 1pt solid #000; padding: 4pt; height: 14pt }</style></head><body>" +
                $"<table id='t'>{head}<tbody>{body}</tbody></table></body></html>",
                new PdfGenerateConfig(), BundledFonts.PinSansSerifAsync);

            var table = LayoutHarness.FindById(root, "t")!;
            var rowBoxes = Enumerable.Range(0, rows).Select(i => LayoutHarness.FindById(root, $"r{i}")!).ToList();
            return (table, rowBoxes, container.FragmentTree!.Fragmentainers.Count);
        }

        private static List<(double End, double Start)> Gaps(List<CssBox> rows)
        {
            var gaps = new List<(double, double)>();
            for (var i = 0; i + 1 < rows.Count; i++)
            {
                if (rows[i + 1].Location.Y - rows[i].ActualBottom > Tolerance)
                    gaps.Add((rows[i].ActualBottom, rows[i + 1].Location.Y));
            }

            return gaps;
        }

        [Fact]
        public async Task AVerticalLine_IsCutAtTheGapThePageBreakLeaves()
        {
            var (table, rows, pages) = await LayoutAsync(string.Empty, 30, "<tr id='r{0}'><td>Row {0}</td><td>Value</td></tr>");

            Assert.True(pages >= 2, "the table has to run onto a second page, or this asserts nothing");
            var gaps = Gaps(rows);
            Assert.NotEmpty(gaps);

            var vertical = table.CollapsedBorderSegments!.Where(s => !s.IsHorizontal).ToList();

            foreach (var segment in vertical)
            {
                var top = segment.Rect.Y;
                var bottom = segment.Rect.Y + segment.Rect.Height;
                foreach (var (end, start) in gaps)
                    Assert.False(top < end - Tolerance && bottom > start + Tolerance, $"a vertical line {top}..{bottom} runs across the break {end}..{start}");
            }

            // Three vertical lines (left, middle, right), each cut into one run per page.
            Assert.True(vertical.Count >= 3 * (gaps.Count + 1));
        }

        [Fact]
        public async Task TheFirstRowOnTheNextPage_GetsALineAboveIt()
        {
            var (table, rows, _) = await LayoutAsync(string.Empty, 30, "<tr id='r{0}'><td>Row {0}</td><td>Value</td></tr>");

            var (_, start) = Gaps(rows).First();
            var horizontal = table.CollapsedBorderSegments!.Where(s => s.IsHorizontal).ToList();

            Assert.Contains(horizontal, s => System.Math.Abs(s.Rect.Y + s.Rect.Height / 2 - start) <= Tolerance);
        }

        [Fact]
        public async Task ARepeatedHeader_KeepsItsOwnBoundaryLine_SoNoLineIsRepeatedAboveTheFirstBodyRow()
        {
            var (table, rows, pages) = await LayoutAsync(
                "<thead><tr><th>Head</th><th>Head</th></tr></thead>", 30, "<tr id='r{0}'><td>Row {0}</td><td>Value</td></tr>");

            Assert.True(pages >= 2);
            var (end, start) = Gaps(rows).First();

            var vertical = table.CollapsedBorderSegments!.Where(s => !s.IsHorizontal).ToList();
            Assert.All(vertical, s => Assert.False(s.Rect.Y < end - Tolerance && s.Rect.Y + s.Rect.Height > start + Tolerance));
        }

        [Fact]
        public async Task ARepeatedHeader_LeavesTheBodyRowsBeforeTheBreakTheirVerticalLines()
        {
            // The body's vertical runs used to start at the header's bottom edge, which a repeated header takes
            // from the last page it is drawn on, so every body row before that page had none, and a stray piece
            // was drawn in the page gap (issue #2554).
            var (table, rows, pages) = await LayoutAsync(
                "<thead><tr><th>Head</th><th>Head</th></tr></thead>", 30, "<tr id='r{0}'><td>Row {0}</td><td>Value</td></tr>");

            Assert.True(pages >= 2);
            var (end, start) = Gaps(rows).First();
            var vertical = table.CollapsedBorderSegments!.Where(s => !s.IsHorizontal).ToList();

            foreach (var row in rows.Where(r => r.ActualBottom <= end + Tolerance))
            {
                var lines = vertical.Where(s => s.Rect.Y <= row.Location.Y + Tolerance && s.Rect.Bottom >= row.ActualBottom - Tolerance)
                    .Select(s => System.Math.Round(s.Rect.X + s.Rect.Width / 2)).Distinct().Count();
                Assert.True(lines == 3, $"the row at {row.Location.Y}..{row.ActualBottom} has {lines} vertical lines, not 3");
            }

            Assert.DoesNotContain(vertical, s => s.Rect.Y < start - Tolerance && s.Rect.Bottom > end + Tolerance);
        }

        [Fact]
        public async Task ARepeatedHeader_DrawsOnlyItsOwnPagesLines()
        {
            // The header holds the segments of every page it repeats on, and each page's copy is drawn from the same list, so a page
            // drew the next page's header lines in its bottom margin (issue #2554).
            var body = string.Concat(Enumerable.Range(1, 8).Select(i => $"<tr><td>{i}</td><td>Row {i}</td></tr>"));
            var (_, container) = await PdfGeneratorLayoutHarness.LayoutAsync(
                "<!DOCTYPE html><html><head><meta charset='utf-8'><style>@page { size: A4; margin: 10mm; } body { margin: 0; font: 10pt Arial; }" +
                "table { border-collapse: collapse; width: 100%; } th, td { border: 1px solid #000; padding: 1mm; }</style></head><body>" +
                $"<div style='height: 250mm'></div><table><thead><tr><th>No.</th><th>Description</th></tr></thead><tbody>{body}</tbody></table></body></html>",
                new PdfGenerateConfig(), BundledFonts.PinSansSerifAsync);

            Assert.Equal(2, container.FragmentTree!.Fragmentainers.Count);

            using var graphics = new RecordingGraphics(new PeachPDF.Rendering.HtmlRenderContext());
            FragmentPaintHarness.PaintPage(container, graphics, 0);

            // The page's content ends 287mm down the page.
            var contentBottom = 287 * 72 / 25.4;
            var lines = graphics.Log.Where(op => op.Kind == PaintOpKind.Polygon && System.Math.Min(op.Bounds.Width, op.Bounds.Height) <= 2).ToList();
            Assert.NotEmpty(lines);
            Assert.DoesNotContain(lines, op => op.Bounds.Bottom > contentBottom + 1);
        }

        [Fact]
        public async Task ASpanningFirstRow_DoesNotRemoveTheVerticalLineBelowIt()
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                "<table id='t' style='border-collapse:collapse'><tr><td colspan='2' style='border:1pt solid #000'>Title</td></tr>" +
                "<tr><td style='border:1pt solid #000'>a</td><td style='border:1pt solid #000'>b</td></tr></table>"));

            var table = LayoutHarness.FindById(root, "t")!;

            Assert.Contains(table.CollapsedBorderSegments!, s => !s.IsHorizontal && s.Rect.Y > table.Location.Y + 1);
        }

        [Theory]
        [InlineData("<tr><td colspan='2'>Title</td></tr><tr><td>a</td><td id='b'>b</td></tr><tr><td>c</td><td>d</td></tr>", 3)]
        [InlineData("<tr><td colspan='2'>Title</td><td>x</td></tr><tr><td>a</td><td id='b'>b</td><td>e</td></tr>", 4)]
        [InlineData("<tr><td>x</td><td colspan='2'>Title</td></tr><tr><td>a</td><td>e</td><td id='b'>b</td></tr>", 4)]
        public async Task AColumnLineCrossedByAFirstRowColspan_IsDrawnBetweenTheColumnsBelow(string rows, int gridLines)
        {
            // The column line left of `b` runs through a colspan in the first row. It used to be placed at
            // the colspan's own left edge - for a full-width title row, on top of the table's left border
            // (issue #2555) - since the first row's slot there answered with the spanning cell.
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                "<style>td{border:1pt solid #000}</style>" +
                $"<table id='t' style='border-collapse:collapse;width:300pt'>{rows}</table>"));

            var table = LayoutHarness.FindById(root, "t")!;
            var b = LayoutHarness.FindById(root, "b")!;

            var lineX = b.Location.X;
            Assert.True(lineX > table.Location.X + 10, "fixture: b must not start at the table's left edge");

            var verticals = table.CollapsedBorderSegments!.Where(s => !s.IsHorizontal).ToList();
            Assert.Contains(verticals, s => System.Math.Abs(s.Rect.X + s.Rect.Width / 2 - lineX) < Tolerance && s.Rect.Bottom > b.Location.Y + 1);

            // One distinct position per grid line: no interior line is drawn on top of another one.
            var positions = verticals.Select(s => System.Math.Round(s.Rect.X + s.Rect.Width / 2)).Distinct().Count();
            Assert.Equal(gridLines, positions);
        }
    }
}
