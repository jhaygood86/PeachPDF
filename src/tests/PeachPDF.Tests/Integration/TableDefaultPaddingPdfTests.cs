using System.Globalization;
using System.Text.RegularExpressions;

using PeachPDF.Tests.TestSupport;

namespace PeachPDF.Tests.Integration
{
    /// <summary>
    /// A table cell has the browser's default padding of 1px, and a cell that holds a table is as wide as that table, its <c>border-spacing</c>
    /// included. The box-by-box rules are asserted in <c>PeachBrackets.Engine.Tests</c> (<c>NestedTableSpacingTests</c>,
    /// <c>TableLegacyAttributeTests</c>); these read the same sizes back from the rectangles a saved PDF fills, in points.
    /// </summary>
    public class TableDefaultPaddingPdfTests
    {
        private const string Red = "1 0.8 0.8";
        private const string Green = "0.8 1 0.8";

        private static async Task<Dictionary<string, (double X, double Width, double Height)>> FillsAsync(string body)
        {
            var html = $"<!DOCTYPE html><html><head><style>body {{ margin: 0 }}</style></head><body>{body}</body></html>";
            return ReadFills((await new PdfGenerator().GeneratePdf(html, PageSize.A4)).Inspect());
        }

        private static Dictionary<string, (double X, double Width, double Height)> ReadFills(PdfFile file)
        {
            var fills = new Dictionary<string, (double, double, double)>();
            var fill = new Regex(@"(?<c>\S+ \S+ \S+) rg\s+(?:/\S+ gs\s+)?(?<x>\S+) \S+ (?<w>\S+) (?<h>\S+) re\s+f", RegexOptions.CultureInvariant);
            foreach (Match m in fill.Matches(file.ContentText(file.Pages[0])))
            {
                double Number(string group) => double.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);
                fills.TryAdd(m.Groups["c"].Value, (Number("x"), Math.Abs(Number("w")), Math.Abs(Number("h"))));
            }

            return fills;
        }

        private const string Content = "<div style='display:inline-block;width:40pt;height:10pt'></div>";

        [Fact]
        public async Task ACellHasADefaultPaddingOf1px()
        {
            var padded = await FillsAsync($"<table><tr><td style='background:#fcc'>{Content}</td></tr></table>");
            var bare = await FillsAsync($"<table><tr><td style='background:#fcc;padding:0'>{Content}</td></tr></table>");

            // 1px (0.75pt) on each side.
            Assert.Equal(bare[Red].Width + 1.5, padded[Red].Width, 0.05);
            Assert.Equal(bare[Red].Height + 1.5, padded[Red].Height, 0.05);
        }

        [Fact]
        public async Task ACellpaddingAttributeReplacesTheDefault()
        {
            var attribute = await FillsAsync($"<table cellpadding='4'><tr><td style='background:#fcc'>{Content}</td></tr></table>");
            var bare = await FillsAsync($"<table><tr><td style='background:#fcc;padding:0'>{Content}</td></tr></table>");

            // 4px (3pt) on each side, not 4px and 1px.
            Assert.Equal(bare[Red].Width + 6, attribute[Red].Width, 0.05);
        }

        [Fact]
        public async Task ACellHoldingATableIsAsWideAsTheTableAndItsSpacing()
        {
            // The inner table (green) is its 40pt of content with the table's default spacing (2px = 1.5pt) either side, and the outer cell (red)
            // holds it with its own default padding (1px = 0.75pt) either side.
            var fills = await FillsAsync(
                "<table><tr><td style='background:#fcc'><table style='background:#cfc'><tr><td style='padding:0'>" + Content + "</td></tr></table></td></tr></table>");

            Assert.Equal(40 + 2 * 1.5, fills[Green].Width, 0.05);
            Assert.Equal(fills[Green].Width + 2 * 0.75, fills[Red].Width, 0.05);
            Assert.True(fills[Green].X >= fills[Red].X, "the inner table starts inside the outer cell");
        }

        [Fact]
        public async Task ACellHoldingATableOfTwoColumnsCountsTheSpacingBetweenThem()
        {
            var fills = await FillsAsync(
                "<table style='border-spacing:0'><tr><td style='background:#fcc;padding:0'><table style='background:#cfc;border-spacing:6pt'>" +
                $"<tr><td style='padding:0'>{Content}</td><td style='padding:0'>{Content}</td></tr></table></td></tr></table>");

            // Three 6pt spacings and two 40pt columns.
            Assert.Equal(98, fills[Green].Width, 0.05);
            Assert.Equal(98, fills[Red].Width, 0.05);
        }
        [Fact]
        public async Task ACellHoldingATableOfManyRowsIsStillAsWideAsTheTable()
        {
            // The spacing is estimated from the first rows only, so a body of more than that many rows has to come out the same as a short one.
            var rows = string.Concat(Enumerable.Repeat($"<tr><td style='padding:0'>{Content}</td></tr>", 40));
            var fills = await FillsAsync(
                "<table style='border-spacing:0'><tr><td style='background:#fcc;padding:0'><table style='background:#cfc;border-spacing:6pt'>" +
                $"{rows}</table></td></tr></table>");

            Assert.Equal(52, fills[Green].Width, 0.05);
            Assert.Equal(52, fills[Red].Width, 0.05);
        }

        [Fact]
        public async Task ASpanningCellHasTheSpacingBetweenItsColumnsAlreadyInItsWidth()
        {
            const string block60 = "<div style='display:inline-block;width:60px;height:10px'></div>";
            const string block20 = "<div style='display:inline-block;width:20px;height:10px'></div>";

            // The cell is its 60px of content and 1px of padding either side; the columns it spans and the spacing between them make that up, and the
            // spacing is not added again (Chrome: 46.5pt, and a 16.5pt cell beside it).
            var fills = await FillsAsync(
                $"<table><tr><td rowspan='2' colspan='2' style='background:#fcc'>{block60}</td><td style='background:#cfc'>{block20}</td></tr><tr><td>{block20}</td></tr></table>");

            Assert.Equal(46.5, fills[Red].Width, 0.05);
            Assert.Equal(16.5, fills[Green].Width, 0.05);
        }

        [Theory]
        [InlineData("padding:20px")]
        [InlineData("padding:0")]
        [InlineData("padding:20px;box-sizing:border-box")]
        public async Task APercentageCellWidthIsTheCellsWholeShareOfTheTable(string cellStyle)
        {
            var fills = await FillsAsync(
                $"<table style='width:600px;border-spacing:0'><tr><td style='background:#fcc;width:50%;{cellStyle}'>x</td><td style='background:#cfc;padding:0'>y</td></tr></table>");

            Assert.Equal(225, fills[Red].Width, 0.05);
            Assert.Equal(225, fills[Green].Width, 0.05);
        }

        [Fact]
        public async Task APercentageCellWidthIsAShareOfTheGridWithoutItsSpacing()
        {
            var fills = await FillsAsync("<table style='width:600px'><tr><td style='background:#fcc;width:50%'>x</td><td style='background:#cfc'>y</td></tr></table>");

            Assert.Equal(222.75, fills[Red].Width, 0.05);
            Assert.Equal(222.75, fills[Green].Width, 0.05);
        }

        [Fact]
        public async Task APercentageColumnNarrowerThanItsContentDoesNotWidenTheTable()
        {
            var fills = await FillsAsync(
                "<table style='width:400px;border-spacing:0'><tr><td style='background:#fcc;width:10%;padding:40px'><div style='display:inline-block;width:10px;height:10px'></div></td>" +
                "<td style='background:#cfc'><div style='display:inline-block;width:10px;height:10px'></div></td></tr></table>");

            // Chrome: the first column is its content (67.5pt) and the second takes the rest of the 300pt table.
            Assert.Equal(67.5, fills[Red].Width, 0.05);
            Assert.Equal(232.5, fills[Green].Width, 0.05);
            Assert.Equal(300, fills[Red].Width + fills[Green].Width, 0.05);
        }

        [Theory]
        [InlineData(20, 61.5)]
        [InlineData(120, 96)]
        public async Task ADeclaredWidthOfANestedTablesCellIsNotAMinimumForTheOuterCell(int contentPx, double outerCell)
        {
            // The outer cell asks for 80px. The nested table would like more, but only content that cannot shrink holds a column wider than it asked.
            var fills = await FillsAsync(
                $"<table><tr><td width='80' style='background:#fcc'><table><tr><td width='80'><div style='display:inline-block;width:{contentPx}px;height:10px'></div></td></tr></table></td></tr></table>");

            Assert.Equal(outerCell, fills[Red].Width, 0.05);
        }

        [Theory]
        [InlineData("float:left")]
        [InlineData("display:grid;justify-content:start")]
        public async Task ABlockCellsDeclaredWidthIsWhatItContributesNotItsTextsWidth(string wrapperStyle)
        {
            // The second cell is declared 80px (+ 7px padding each side) and holds a longer line than that: the column is its declared width
            // (Chrome 70.5pt), and the first column is the width of its words, not 40pt more because the table was sized by the longer line.
            var fills = await FillsAsync(
                $"<div style='{wrapperStyle}'><table><tr><td style='background:#fcc'><div>dolor dolor a t8</div></td>"
                + "<td style='background:#cfc;width:80px;padding:7px'><div>lorem ipsum dolor sit t7</div></td></tr></table></div><div style='clear:both'>z</div>");

            Assert.Equal(70.5, fills[Green].Width, 0.05);
            Assert.True(fills[Red].Width < 90, $"the first column was {fills[Red].Width:F1}pt wide, Chrome has 75.8pt");
        }

        [Fact]
        public async Task ANestedTableOfDeclaredWidthIsAsWideAsThatInATableCellWhoseRowsHoldBlocks()
        {
            // The nested table is declared 500px (375pt); its first cell holds a 400px block beside a 100px cell of text. It prefers the width it
            // was given, so the cell it sits in is 375pt plus that cell's own padding (Chrome 376.5pt), not the 440pt of the content.
            var fills = await FillsAsync(
                "<table><tr><td style='background:#fcc'><table style='width:500px'><tr><td><div style='width:400px'>x</div></td>"
                + "<td style='width:100px'><p>dolor Unbreakable amet amet bb t8 sit</p></td></tr></table></td><td>t</td></tr></table>");

            Assert.Equal(376.5, fills[Red].Width, 0.05);
        }

        [Theory]
        [InlineData("<td><table width='400'><tr><td>a</td></tr></table></td><td><table width='400'><tr><td>t1 t2 t3 t4 t5 t6 t7</td></tr></table></td>")]
        [InlineData("<td colspan='2' width='50' style='width:120px'><table width='400' style='border-collapse:collapse;width:500px'><tr><td>a</td><th width='50'>w1</th></tr></table></td>"
            + "<td><table width='400'><tr><td>t1 t2 t3 t4 t5 t6 t7</td></tr></table></td>")]
        public async Task AFixedLayoutTableIsAsWideAsItWasToldWhateverItsCellsHold(string cells)
        {
            // Two 400px tables in the cells of a 500px `table-layout: fixed` table: the columns come from the first row and never from the content
            // (CSS 2.1 17.5.2.1), so the table is 500px (375pt) and a `flex: none` item holding it is no wider. The measure took the cells' content
            // for the item's minimum (607pt), which pushed the `flex: 1` item beside it off the page, where Chrome keeps it at 375pt.
            var fills = await FillsAsync(
                $"<div style='display:flex;width:600px'><div style='flex:none'><table style='table-layout:fixed;width:500px'><tr>{cells}</tr></table></div>"
                + "<div style='flex:1;background:#cfc'>q</div></div>");
            var reference = await FillsAsync(
                "<div style='display:flex;width:600px'><div style='flex:none;width:500px'>x</div><div style='flex:1;background:#cfc'>q</div></div>");

            Assert.Equal(reference[Green].X, fills[Green].X, 0.05);
            Assert.Equal(75, fills[Green].Width, 0.05);
        }

        [Fact]
        public async Task ACollapsedBordersTableInAFloatKeepsTheRowThatFitsOnOneLine()
        {
            // A float is as wide as its table's content, and a cell with a declared width and a collapsed border (a half of it on the table's
            // outer edge, which the widest row does not carry) made the columns a pixel more than that. Squeezing the last column by it wrapped
            // the last word of a row that fits (the row came out 14pt higher); Chrome keeps the row on one line, which is its height with the
            // same words in a cell of their own.
            static string Table(string firstCellWidth) =>
                "<div style='float:left'><table style='border-collapse:collapse'><tr>"
                + $"<td style='border:6px solid #444;{firstCellWidth}'>w561<br>w562 w563</td><td style='padding:2px 12px'>w564</td></tr>"
                + "<tr><td style='padding:5px'>Un565mmmmmmmmmmmmmmmmmmmmmm</td>"
                + "<td style='padding:5px;background:#cfc'>t566 t567 t568 t569 t570 t571 t572</td></tr></table></div><div style='clear:both'>z</div>";

            var oneLine = await FillsAsync(
                "<div style='float:left'><table><tr><td style='padding:5px;background:#cfc'>t566 t567 t568 t569 t570 t571 t572</td></tr></table></div><div style='clear:both'>z</div>");
            var declared = await FillsAsync(Table("width:120px"));

            // The collapsed borders add a little to the row; a second line adds a whole line height (15pt).
            Assert.True(declared[Green].Height < oneLine[Green].Height + 7,
                $"the last row is {declared[Green].Height:F2}pt high, one line is {oneLine[Green].Height:F2}pt");
        }

        [Fact]
        public async Task ADeclarativeTableCellHasTheDefaultPaddingUntilPaddingSaysOtherwise()
        {
            async Task<(double Width, double Height)> CellAsync(float? padding)
            {
                var document = await new PdfGenerator().CreateDocument(doc => doc.Page(page => page.Content(content => content.Table(table =>
                {
                    table.Columns(columns => columns.RelativeColumn());
                    table.Row(row =>
                    {
                        var cell = row.Cell().Background(PdfColor.FromRgb(255, 204, 204));
                        if (padding is { } value) cell = cell.Padding(value);
                        cell.Width(40).Height(10);
                    });
                }))), new PdfGenerateConfig { PageSize = PageSize.A4 });

                var cellFill = ReadFills(document.Inspect())[Red];
                return (cellFill.Width, cellFill.Height);
            }

            var withDefault = await CellAsync(null);
            var withNone = await CellAsync(0);

            // A declarative table takes the default sheet as an HTML one does, 1px (0.75pt) above and below; the builder's Padding() overrides it.
            // The column is as wide as the page whatever the cell holds, so the height is what shows it.
            Assert.Equal(withNone.Height + 2 * 0.75, withDefault.Height, 0.05);
        }

        [Fact]
        public async Task ATableElementsOwnPaddingGrowsItInTheSeparatedModel()
        {
            // No declared width: the table's own padding (10px = 7.5pt each side) adds to the column's content on both axes, since <table>
            // keeps the border-box default but nothing else here is specified to eat into.
            var bare = await FillsAsync(
                $"<table style='background:#cfc;padding:0;border-spacing:0'><tr><td style='padding:0'>{Content}</td></tr></table>");
            var padded = await FillsAsync(
                $"<table style='background:#cfc;padding:10px;border-spacing:0'><tr><td style='padding:0'>{Content}</td></tr></table>");

            Assert.Equal(bare[Green].Width + 2 * 7.5, padded[Green].Width, 0.05);
            Assert.Equal(bare[Green].Height + 2 * 7.5, padded[Green].Height, 0.05);
        }

        [Fact]
        public async Task ATableElementsOwnPaddingIsIgnoredUnderCollapse()
        {
            // CSS 2.1 17.6.2: the collapsing border model drops the table element's own padding - same width/height as padding:0 would give.
            var bare = await FillsAsync(
                $"<table style='background:#cfc;padding:0;border-spacing:0;border-collapse:collapse'><tr><td style='padding:0'>{Content}</td></tr></table>");
            var padded = await FillsAsync(
                $"<table style='background:#cfc;padding:10px;border-spacing:0;border-collapse:collapse'><tr><td style='padding:0'>{Content}</td></tr></table>");

            Assert.Equal(bare[Green].Width, padded[Green].Width, 0.05);
            Assert.Equal(bare[Green].Height, padded[Green].Height, 0.05);
        }

        [Fact]
        public async Task ATableElementsDeclaredWidthIsBorderBoxByDefault()
        {
            // A real <table> keeps the HTML Standard's box-sizing: border-box default, so its declared width (200px = 150pt) already covers its
            // own padding (10px = 7.5pt each side): the column shrinks to leave room for it, and the table itself stays 150pt.
            var fills = await FillsAsync(
                "<table style='background:#cfc;width:200px;padding:10px;border-spacing:0'><tr><td style='padding:0'>x</td></tr></table>");

            Assert.Equal(150, fills[Green].Width, 0.05);
        }

        [Fact]
        public async Task ADisplayTableElementsDeclaredWidthIsContentBoxByDefault()
        {
            // display:table with no author box-sizing is content-box (CSS Sizing 3's own default, unlike the HTML Standard's <table>-only
            // user-agent rule): the declared width (200px = 150pt) is the column's own content space, and the table's own padding (7.5pt each
            // side) grows the box beyond it.
            var fills = await FillsAsync(
                "<div style='display:table;background:#cfc;width:200px;padding:10px;border-spacing:0'>"
                + "<div style='display:table-row'><div style='display:table-cell;padding:0'>x</div></div></div>");

            Assert.Equal(150 + 2 * 7.5, fills[Green].Width, 0.05);
        }

        [Fact]
        public async Task ADisplayTableElementsMaxWidthIsContentBoxByDefault()
        {
            // Wrappable text, so the column can shrink all the way down to max-width's own basis rather than being floored by an unbreakable
            // minimum: the same content-box default applies to max-width as to width, clamping the column's own content space (150pt) with the
            // table's own padding (7.5pt each side) still added on top of that, not eaten from it.
            var fills = await FillsAsync(
                "<div style='display:table;background:#cfc;max-width:200px;padding:10px;border-spacing:0'>"
                + "<div style='display:table-row'><div style='display:table-cell;padding:0'>aaaa bbbb cccc dddd eeee ffff gggg hhhh iiii jjjj</div></div></div>");

            Assert.Equal(150 + 2 * 7.5, fills[Green].Width, 0.05);
        }
    }
}
