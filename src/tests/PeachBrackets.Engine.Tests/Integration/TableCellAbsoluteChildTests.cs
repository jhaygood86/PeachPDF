using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// A <c>position: relative</c> table cell is the containing block of its absolutely positioned children, and
    /// css-tables-3 §4.2 makes that the area the cell was assigned: the full height of its row. A child placed by
    /// <c>bottom</c>, or by a percentage <c>top</c>, used to be placed against the cell's content height instead,
    /// near the top of a cell its row had stretched (issue #2559).
    /// </summary>
    public class TableCellAbsoluteChildTests
    {
        private const string Style =
            "<style>table{border-collapse:separate;border-spacing:0}" +
            "td{width:100pt;padding:0;border:0;position:relative;vertical-align:top;font-size:8pt}" +
            ".c{position:absolute;left:0;width:10pt;height:10pt}</style>";

        private static async Task<(CssBox Cell, CssBox Corner)> LayOutAsync(string row)
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap($"{Style}<table>{row}</table>"));
            return (LayoutHarness.FindById(root, "cell")!, LayoutHarness.FindById(root, "corner")!);
        }

        [Theory]
        [InlineData("<tr style='height:60pt'><td id='cell'>text<div id='corner' class='c' style='bottom:0'></div></td></tr>")]
        [InlineData("<tr><td id='cell'>text<div id='corner' class='c' style='bottom:0'></div></td><td style='height:60pt'>tall</td></tr>")]
        [InlineData("<tr style='height:60pt'><td id='cell' style='vertical-align:middle'>text<div id='corner' class='c' style='bottom:0'></div></td></tr>")]
        [InlineData("<tr style='height:60pt'><td id='cell'>text<div id='corner' class='c' style='top:calc(100% - 10pt)'></div></td></tr>")]
        [InlineData("<tr style='height:60pt'><td id='cell'>text<div><div id='corner' class='c' style='bottom:0'></div></div></td></tr>")]
        [InlineData("<tr style='height:60pt'><td id='cell'><div>text <span id='corner' class='c' style='bottom:0'></span></div></td></tr>")]
        public async Task AChildPlacedFromTheBottom_SitsAtTheBottomOfTheStretchedCell(string row)
        {
            var (cell, corner) = await LayOutAsync(row);

            Assert.Equal(60, cell.Size.Height, 1);
            Assert.Equal(cell.ActualBottom, corner.ActualBottom, 1);
            Assert.Equal(cell.ActualBottom - 10, corner.Location.Y, 1);
        }

        [Theory]
        [InlineData("text<div id='label' style='position:absolute;{0}'>LABEL</div>")]
        [InlineData("text <span id='label' style='position:absolute;{0}'>LABEL</span>")]
        [InlineData("<div>text <span id='label' style='position:absolute;{0}'>LABEL</span></div>")]
        public async Task AChildPlacedFromTheBottom_KeepsItsStaticHorizontalPosition(string content)
        {
            // Only the block axis depends on the stretched cell's height: with left and right auto the box stays at its static x, inside the padding and
            // after the text before it, as it does with every inset auto.
            async Task<(CssBox Cell, CssBox Label)> LayOut(string insets)
            {
                var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                    "<table><tr><td id='cell' style='position:relative;padding:20pt;width:200pt;height:60pt;font-size:8pt'>" +
                    string.Format(content, insets) + "</td></tr></table>"));
                return (LayoutHarness.FindById(root, "cell")!, LayoutHarness.FindById(root, "label")!);
            }

            var (cell, label) = await LayOut("bottom:0");
            var (_, staticLabel) = await LayOut("");

            Assert.True(staticLabel.Location.X >= cell.ClientLeft - 0.5, $"static x {staticLabel.Location.X} before the padding edge {cell.ClientLeft}");
            Assert.Equal(staticLabel.Location.X, label.Location.X, 1);
            Assert.Equal(cell.ActualBottom - cell.ActualBorderBottomWidth, label.ActualBottom, 1);
        }

        [Fact]
        public async Task NestedTablesInPositionedCells_KeepEachLevelsInset()
        {
            // Each level of relative cell > absolute box > table used to lay the level below out again, doubling the work per level; every box
            // still has to end up at its inset from its own cell.
            var html = "x";
            for (var i = 7; i >= 0; i--)
                html = $"<table><tr><td id='c{i}' style='position:relative;height:40pt'><div id='a{i}' style='position:absolute;top:2pt'>{html}</div></td></tr></table>";

            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(html));

            for (var i = 0; i < 8; i++)
            {
                var cell = LayoutHarness.FindById(root, $"c{i}")!;
                var box = LayoutHarness.FindById(root, $"a{i}")!;
                Assert.Equal(cell.Location.Y + cell.ActualBorderTopWidth + 2, box.Location.Y, 1);
            }
        }

        [Fact]
        public async Task AChildPlacedFromTheTop_StaysAtTheTopOfTheCell()
        {
            var (cell, corner) = await LayOutAsync(
                "<tr style='height:60pt'><td id='cell'>text<div id='corner' class='c' style='top:0'></div></td></tr>");

            Assert.Equal(cell.Location.Y, corner.Location.Y, 1);
        }
    }
}
