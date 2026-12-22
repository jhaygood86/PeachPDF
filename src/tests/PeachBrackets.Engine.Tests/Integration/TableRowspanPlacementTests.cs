using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// A row's cells go in the columns the HTML Standard's table-forming algorithm gives them, whatever
    /// rowspans from earlier rows cover. The placeholders for those rowspans used to be inserted by counting
    /// boxes, so a cell after them could land columns past where it belongs, outside the table (issues
    /// #2550 and #2551).
    /// </summary>
    public class TableRowspanPlacementTests
    {
        private const string Style =
            "<style>table{border-collapse:separate;border-spacing:0;table-layout:fixed}" +
            "td{width:60pt;height:12pt;padding:0;border:0;font-size:8pt}</style>";

        private static async Task<CssBox> LayOutAsync(string rows)
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap($"{Style}<table id='t'>{rows}</table>"));
            return root;
        }

        private static void AssertSameColumn(CssBox root, string expectedId, string actualId)
        {
            var expected = LayoutHarness.FindById(root, expectedId)!;
            var actual = LayoutHarness.FindById(root, actualId)!;
            Assert.Equal(expected.Location.X, actual.Location.X, 1);
            Assert.Equal(expected.Size.Width, actual.Size.Width, 1);
        }

        [Fact]
        public async Task RowspansOpenedInDifferentRows_LeaveTheRowsCellsInTheirColumns()
        {
            // Row 3's first two columns are covered by A2-3 (from row 2) and B1-3 (from row 1).
            var root = await LayOutAsync(
                "<tr><td id='a1'>A1</td><td rowspan='3'>B1-3</td><td id='c1'>C1</td><td id='d1'>D1</td></tr>" +
                "<tr><td rowspan='2'>A2-3</td><td id='c2'>C2</td><td id='d2'>D2</td></tr>" +
                "<tr><td id='c3'>C3</td><td id='d3'>D3</td></tr>");

            AssertSameColumn(root, "c1", "c3");
            AssertSameColumn(root, "d1", "d2");
            AssertSameColumn(root, "d1", "d3");

            var table = LayoutHarness.FindById(root, "t")!;
            var d3 = LayoutHarness.FindById(root, "d3")!;
            Assert.True(d3.ActualRight <= table.ActualRight + 0.5, $"D3 ends at {d3.ActualRight}, past the table's right edge {table.ActualRight}.");
        }

        [Fact]
        public async Task ThreeRowspansOpenedInDifferentRows_LeaveTheLastCellInItsColumn()
        {
            var root = await LayOutAsync(
                "<tr><td>A1</td><td rowspan='3'>B1-3</td><td id='c1'>C1</td><td rowspan='3'>D1-3</td><td id='e1'>E1</td></tr>" +
                "<tr><td rowspan='2'>A2-3</td><td id='c2'>C2</td><td id='e2'>E2</td></tr>" +
                "<tr><td id='c3'>C3</td><td id='e3'>E3</td></tr>");

            AssertSameColumn(root, "c1", "c2");
            AssertSameColumn(root, "c1", "c3");
            AssertSameColumn(root, "e1", "e2");
            AssertSameColumn(root, "e1", "e3");
        }

        [Fact]
        public async Task AColspanInAMiddleRowOfARowspan_LeavesTheNextRowsCellsInTheirColumns()
        {
            var root = await LayOutAsync(
                "<tr><td id='a'>a</td><td id='b'>b</td><td id='c'>c</td><td id='d'>d</td><td rowspan='3'>R</td></tr>" +
                "<tr><td id='e'>e</td><td colspan='3' id='f'>f</td></tr>" +
                "<tr><td id='g'>g</td><td id='h'>h</td><td id='i'>i</td><td id='j'>j</td></tr>");

            AssertSameColumn(root, "a", "g");
            AssertSameColumn(root, "b", "h");
            AssertSameColumn(root, "c", "i");
            AssertSameColumn(root, "d", "j");

            var b = LayoutHarness.FindById(root, "b")!;
            var d = LayoutHarness.FindById(root, "d")!;
            var f = LayoutHarness.FindById(root, "f")!;
            Assert.Equal(b.Location.X, f.Location.X, 1);
            Assert.Equal(d.ActualRight, f.ActualRight, 1);
        }

        [Fact]
        public async Task ARowspanThatAlsoSpansColumns_LeavesTheCellsAfterItInTheirColumns()
        {
            var root = await LayOutAsync(
                "<tr><td id='a1'>a</td><td rowspan='2' colspan='2'>W</td><td id='d1'>d</td></tr>" +
                "<tr><td id='a2'>a</td><td id='d2'>d</td></tr>" +
                "<tr><td>a</td><td>b</td><td>c</td><td id='d3'>d</td></tr>");

            AssertSameColumn(root, "a1", "a2");
            AssertSameColumn(root, "d1", "d2");
            AssertSameColumn(root, "d1", "d3");
        }

        [Fact]
        public async Task ARowspanInTheLastColumnOfAShortRow_LeavesTheRowsCellsInPlace()
        {
            var root = await LayOutAsync(
                "<tr><td id='a1'>a</td><td id='b1'>b</td><td id='c1'>c</td><td rowspan='2'>R</td></tr>" +
                "<tr><td id='a2'>a</td></tr>");

            AssertSameColumn(root, "a1", "a2");
        }
    }
}
