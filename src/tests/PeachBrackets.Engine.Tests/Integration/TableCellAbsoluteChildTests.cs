using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Fragments;
using PeachDrawing.Core;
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

        [Theory]
        [InlineData("bottom:0", "")]
        [InlineData("top:calc(100% - 10pt)", "")]
        [InlineData("bottom:0", "position:static;contain:paint")]
        public async Task InATableSplitAcrossPages_AChildPlacedFromTheBottom_SitsAtTheBottomOfItsStretchedCell(string placement, string cellStyle)
        {
            // The first row's cell is taller than a 200pt page, so its content splits and the table is laid out in more than one pass. Then the pass
            // that places boxes again once a table is done never runs, and each row places its cells' boxes before it is emitted (issue #2598). A table
            // whose rows only move to the next page is laid out in one pass, and that pass does run.
            var tall = string.Concat(Enumerable.Repeat("line<br>", 40));
            var rows = $"<tr><td>{tall}</td></tr>" +
                       $"<tr style='height:60pt'><td id='cell' style='{cellStyle}'>text<div id='corner' class='c' style='{placement}'></div></td></tr>" +
                       "<tr style='height:60pt'><td>text</td></tr>";
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap($"{Style}<table>{rows}</table>"), pageHeight: 200);

            var cell = LayoutHarness.FindById(root, "cell")!;
            var corner = LayoutHarness.FindById(root, "corner")!;
            Assert.True(cell.Location.Y > 200, $"the row is on the first page: {cell.Location.Y}");
            Assert.Equal(60, cell.Size.Height, 1);
            Assert.Equal(cell.ActualBottom - 10, corner.Location.Y, 1);
        }

        private const string Placed = "<div id='corner' class='c' style='bottom:0'></div><div id='middle' class='c' style='top:50%'></div>";

        private static string Lines(int count) => string.Join("<br>", Enumerable.Repeat("line", count));

        /// <summary>Lays out rows on 200pt pages without margins, followed by a row whose cell (<c>next</c>) starts where the rows before it end.</summary>
        private static async Task<(CssBox Root, HtmlContainerInt Container)> LayOutOnShortPagesAsync(string rows, string group = "") =>
            await LayoutHarness.LayoutAsync(
                LayoutHarness.Wrap($"<style>body{{margin:0}}td,th{{line-height:10pt}}th{{padding:0;font-size:8pt}}</style>{Style}<table>{group}{rows}<tr><td id='next'>next</td><td>next</td></tr></table>"),
                pageHeight: 200, margin: 0);

        private static List<(int Page, BoxFragment Fragment)> FragmentsOf(HtmlContainerInt container, CssBox box)
        {
            List<(int, BoxFragment)> found = [];
            for (var page = 0; page < container.FragmentTree!.Fragmentainers.Count; page++)
                Collect(container.FragmentTree.Fragmentainers[page].Root, page);

            return found;

            void Collect(BoxFragment fragment, int page)
            {
                if (ReferenceEquals(fragment.Box, box)) found.Add((page, fragment));
                foreach (var child in fragment.Children) Collect(child, page);
            }
        }

        /// <summary>Those of them that are not clipped away whole: content of a sliced row is also behind the repeated header of the page after it.</summary>
        private static List<(int Page, BoxFragment Fragment)> DrawnFragmentsOf(HtmlContainerInt container, CssBox box) =>
            [.. FragmentsOf(container, box).Where(f => f.Fragment.OverflowClip is not { } clip
                || (clip.Top < f.Fragment.Rect.Bottom - 0.1 && clip.Bottom > f.Fragment.Rect.Top + 0.1))];

        public static TheoryData<string, string> CellsThatEndOnALaterPage() => new()
        {
            { "its own text splits", $"<tr><td id='cell'>{Lines(30)}{Placed}</td><td>short</td></tr>" },
            { "its own text splits, the boxes come first", $"<tr><td id='cell'>{Placed}{Lines(30)}</td><td>short</td></tr>" },
            { "its own text splits over three pages", $"<tr><td id='cell'>{Lines(50)}{Placed}</td><td>short</td></tr>" },
            { "its text splits and a sibling's is longer", $"<tr><td id='cell'>{Lines(30)}{Placed}</td><td>{Lines(37)}</td></tr>" },
            { "its text splits and a sibling is taller", $"<tr><td id='cell'>{Lines(30)}{Placed}</td><td style='height:380pt'>short</td></tr>" },
            { "it ends a page before its row", $"<tr><td id='cell'>{Lines(30)}{Placed}</td><td>{Lines(50)}</td></tr>" },
            { "only a sibling splits", $"<tr><td id='cell'>short{Placed}</td><td>{Lines(30)}</td></tr>" },
            { "only the sibling before it splits", $"<tr><td>{Lines(30)}</td><td id='cell'>short{Placed}</td></tr>" },
            { "only a sibling splits, over three pages", $"<tr><td id='cell'>short{Placed}</td><td>{Lines(50)}</td></tr>" },
            { "it is middle-aligned", $"<tr><td id='cell' style='vertical-align:middle'>short{Placed}</td><td>{Lines(30)}</td></tr>" },
            { "it spans two rows and the first splits", $"<tr><td id='cell' rowspan='2'>short{Placed}</td><td>{Lines(30)}</td></tr><tr style='height:60pt'><td>second</td></tr>" },
            { "it spans two rows and the second splits", $"<tr><td id='cell' rowspan='2'>short{Placed}</td><td>first</td></tr><tr><td>{Lines(30)}</td></tr>" },
            { "it spans two rows and its own text splits", $"<tr><td id='cell' rowspan='2'>{Lines(30)}{Placed}</td><td>{Lines(25)}</td></tr><tr style='height:60pt'><td>second</td></tr>" },
            { "it spans two rows and the second moves to the next page", $"<tr><td id='cell' rowspan='2'>short{Placed}</td><td style='height:150pt'>first</td></tr><tr style='height:80pt'><td>second</td></tr>" },
            { "its row is taller than the page", $"<tr style='height:380pt'><td id='cell'>short{Placed}</td><td>short</td></tr>" },
            { "its text splits in a row with a height", $"<tr style='height:380pt'><td id='cell'>{Lines(30)}{Placed}</td><td>short</td></tr>" },
            { "its text splits in a row shorter than it", $"<tr style='height:150pt'><td id='cell'>{Lines(30)}{Placed}</td><td>short</td></tr>" },
            { "it clips and only a sibling splits", $"<tr><td id='cell' style='overflow:hidden'>short{Placed}</td><td>{Lines(30)}</td></tr>" },
            { "it clips, has a height, and only a sibling splits", $"<tr><td id='cell' style='overflow:hidden;height:40pt'>short{Placed}</td><td>{Lines(30)}</td></tr>" },
            { "it clips and only a sibling splits, over three pages", $"<tr><td id='cell' style='overflow:hidden'>short{Placed}</td><td>{Lines(50)}</td></tr>" },
            { "it is contained and only a sibling splits", $"<tr><td id='cell' style='position:static;contain:paint'>short{Placed}</td><td>{Lines(30)}</td></tr>" },
        };

        [Theory]
        [MemberData(nameof(CellsThatEndOnALaterPage))]
        public async Task InACellThatEndsOnALaterPage_BoxesArePlacedAgainstTheWholeCell(string shape, string rows)
        {
            // The containing block is the whole cell, every page of it together (css-tables-3 §4.2; css-break-3 §5.1), and the row after it starts where
            // it ends. Checked against Edge's printed pages (issue #2626).
            var (root, container) = await LayOutOnShortPagesAsync(rows);
            var cell = LayoutHarness.FindById(root, "cell")!;
            var corner = LayoutHarness.FindById(root, "corner")!;
            var middle = LayoutHarness.FindById(root, "middle")!;
            var end = LayoutHarness.FindById(root, "next")!.Location.Y;

            Assert.True(end > 200, $"{shape}: the cell ends on the first page, at {end}");
            Assert.Equal(end, corner.ActualBottom, 1);
            Assert.Equal(cell.Location.Y + (end - cell.Location.Y) / 2, middle.Location.Y, 1);

            // Each box is on the one page it moved to, and not still on the page it was first placed on.
            foreach (var box in new[] { corner, middle })
            {
                var (page, fragment) = Assert.Single(FragmentsOf(container, box));
                Assert.Equal((int)((box.Location.Y + 1) / 200), page);
                Assert.Equal(box.Location.Y - page * 200, fragment.Rect.Top, 1);

                // And drawn there: a cell that clips does so at the end of the whole cell, not where its first page ends.
                if (fragment.OverflowClip is { } clip)
                {
                    Assert.True(clip.Top <= fragment.Rect.Top + 0.1 && clip.Bottom >= fragment.Rect.Bottom - 0.1,
                        $"{shape}: clipped to {clip.Top}..{clip.Bottom} at {fragment.Rect.Top}..{fragment.Rect.Bottom}");
                }
            }
        }

        [Theory]
        [InlineData("", 0)]
        [InlineData("<thead><tr><th>head</th><th>head</th></tr></thead>", 10)]
        public async Task ABoxAtTheBottomOfACellThatEndedEarlier_LeavesTheCellsBackgroundWhole(string group, double headerHeight)
        {
            // The cell's text is all on the first page, so its part of the second is stated rather than laid out. A box placed there is not the cell's
            // content and must not stand in for that part, or the background would shrink to nothing on the page the box is on.
            var (root, container) = await LayOutOnShortPagesAsync($"<tr><td id='cell'>short{Placed}</td><td>{Lines(30)}</td></tr>", group);
            var cell = LayoutHarness.FindById(root, "cell")!;
            var end = LayoutHarness.FindById(root, "next")!.Location.Y;

            var fragments = FragmentsOf(container, cell);
            Assert.Equal([0, 1], fragments.Select(f => f.Page));

            var painted = Assert.Single(fragments[1].Fragment.Lines).Rect;
            Assert.Equal(headerHeight, painted.Top, 1);
            Assert.Equal(end - 200, painted.Bottom, 1);
        }

        [Theory]
        [InlineData("")]
        [InlineData(Placed)]
        public async Task ACellBesideTextOverThreePages_HasItsBackgroundOnEachOfThem(string boxes)
        {
            // The last line of the second page is 10.4pt tall in the 10pt left there, so it reaches past the page, and so does the part of the cell
            // stated there. The third page must not take that part for its own.
            const string tall = "<span style='display:inline-block;vertical-align:top;width:9pt;height:10.4pt'></span>";
            var (root, container) = await LayOutOnShortPagesAsync($"<tr><td id='cell'>short{boxes}</td><td>{Lines(39)}<br>{tall}<br>{Lines(10)}</td></tr>");
            var end = LayoutHarness.FindById(root, "next")!.Location.Y;

            var fragments = FragmentsOf(container, LayoutHarness.FindById(root, "cell")!);
            Assert.Equal([0, 1, 2], fragments.Select(f => f.Page));

            var painted = Assert.Single(fragments[2].Fragment.Lines).Rect;
            Assert.Equal(0, painted.Top, 1);
            Assert.Equal(end - 400, painted.Bottom, 1);
        }

        private const string Head = "<thead><tr style='height:20pt'><th>head</th><th>head</th></tr></thead>";
        private const string Foot = "<tfoot><tr style='height:20pt'><th>foot</th><th>foot</th></tr></tfoot>";

        /// <summary>Each part's drawn top and bottom on its page, of a cell in a row of the given height, which is given by the row or by the cell beside it.</summary>
        public static TheoryData<string, double, double[]> RowsTallerThanAPage() => new()
        {
            { "", 300, [0, 200, 0, 100] },
            { "", 500, [0, 200, 0, 200, 0, 100] },
            { Head, 300, [20, 200, 20, 140] },
            { Head, 500, [20, 200, 20, 200, 20, 160] },
            { Foot, 300, [0, 180, 0, 120] },
            { Foot, 500, [0, 180, 0, 180, 0, 140] },
            { Head + Foot, 300, [20, 180, 20, 160] },
            { Head + Foot, 500, [20, 180, 20, 180, 20, 180, 20, 40] },
        };

        [Theory]
        [MemberData(nameof(RowsTallerThanAPage))]
        public async Task AShortCellInARowTallerThanAPage_IsDrawnToTheEndOfTheRow(string groups, double height, double[] parts)
        {
            // css-tables-3 §6.1: every cell of a fragmented row is in each of its fragments. The cell was drawn on the first page only, and a clipping
            // one cut the box at its bottom away with it. The box in the middle has text because a page of backgrounds alone is not printed (css-page-3 §3.2).
            const string boxes = "<div id='corner' class='c' style='bottom:0'></div><div class='c' style='top:50%'>x</div>";
            foreach (var style in new[] { "", "overflow:hidden", "border:2pt solid" })
            foreach (var rows in new[]
            {
                $"<tr style='height:{height}pt'><td id='cell' style='background:#eee;{style}'>short{boxes}</td><td>short</td></tr>",
                $"<tr><td id='cell' style='background:#eee;{style}'>short{boxes}</td><td><div style='height:{height}pt'></div></td></tr>",
            })
            {
                var (root, container) = await LayOutOnShortPagesAsync(rows, groups);
                var fragments = FragmentsOf(container, LayoutHarness.FindById(root, "cell")!);

                Assert.Equal(parts.Length / 2, fragments.Count);
                for (var i = 0; i < fragments.Count; i++)
                {
                    var (page, fragment) = fragments[i];
                    var line = Assert.Single(fragment.Lines);
                    Assert.Equal(i, page);
                    Assert.Equal(parts[2 * i], line.Rect.Top, 1);
                    Assert.Equal(parts[2 * i + 1], line.Rect.Bottom, 1);
                    // The top border is on the first page only and the bottom one on the last (css-break-3 §6.2).
                    Assert.Equal(i == 0, line.Slice.HasTopEdge);
                    Assert.Equal(i == fragments.Count - 1, line.Slice.HasBottomEdge);
                }

                var (last, corner) = Assert.Single(DrawnFragmentsOf(container, LayoutHarness.FindById(root, "corner")!));
                Assert.Equal(fragments.Count - 1, last);
                Assert.Equal(parts[^1] - (style.StartsWith("border") ? 2 : 0), corner.Rect.Bottom, 1);
                if (corner.OverflowClip is { } clip) Assert.True(clip.Top <= corner.Rect.Top + 0.1 && clip.Bottom >= corner.Rect.Bottom - 0.1, rows);
            }
        }

        [Fact]
        public async Task ACellBesideTextInASlicedRow_HasItsBackgroundOnTheRowsLastPage()
        {
            // With both groups repeated and a row height, the part stated for the cell is drawn displaced, and has to be looked for there.
            var (root, container) = await LayOutOnShortPagesAsync(
                $"<tr style='height:380pt'><td id='cell' style='overflow:hidden'>short{Placed}</td><td>{Lines(30)}</td></tr>", Head + Foot);

            var fragments = FragmentsOf(container, LayoutHarness.FindById(root, "cell")!);
            Assert.Equal([0, 1, 2], fragments.Select(f => f.Page));
            Assert.All(fragments, f => Assert.True(Assert.Single(f.Fragment.Lines).Rect.Height > 10));

            var (page, corner) = Assert.Single(DrawnFragmentsOf(container, LayoutHarness.FindById(root, "corner")!));
            Assert.Equal(2, page);
            Assert.True(corner.OverflowClip!.Value.Bottom >= corner.Rect.Bottom - 0.1);
        }

        [Fact]
        public async Task AClippingCellThatContinuesInTheNextColumn_KeepsItsBoxesDrawnInTheFirst()
        {
            // The part of the cell in the second column is no clip for a box that is in the first.
            var (root, container) = await LayoutHarness.LayoutAsync(
                LayoutHarness.Wrap($"<style>body{{margin:0}}td{{line-height:10pt}}</style>{Style}<div style='columns:2;column-gap:20pt;width:300pt;column-fill:auto;height:200pt'><table><tr><td id='cell' style='overflow:hidden'>short<div id='corner' class='c' style='top:0'></div></td><td>{Lines(24)}</td></tr></table></div>"),
                pageHeight: 300, margin: 0);

            var (_, corner) = Assert.Single(FragmentsOf(container, LayoutHarness.FindById(root, "corner")!));
            var clip = corner.OverflowClip!.Value;
            Assert.True(clip.Left <= corner.Rect.Left + 0.1 && clip.Right >= corner.Rect.Right - 0.1, $"clipped to {clip.Left}..{clip.Right} at {corner.Rect.Left}");
        }

        [Fact]
        public async Task ABoxBelowTheEndOfAClippingCell_MakesNoPage()
        {
            var (_, container) = await LayOutOnShortPagesAsync(
                $"<tr><td id='cell' style='overflow:hidden;height:50pt'>short<div class='c' style='top:450pt'>x</div></td><td>{Lines(30)}</td></tr>");

            Assert.Equal(2, container.FragmentTree!.Fragmentainers.Count);
        }

        [Fact]
        public async Task ABoxAtTheEndOfAClippingCell_MakesThePageItIsOn()
        {
            // The second page holds nothing but the box and backgrounds. The clip that decides whether the box is there ends with the row, not at the
            // cell's own height.
            var (root, container) = await LayoutHarness.LayoutAsync(
                LayoutHarness.Wrap($"<style>body{{margin:0}}</style>{Style}<table><tr><td id='cell' style='overflow:hidden;height:40pt'>short<div id='corner' class='c' style='bottom:0'>x</div></td><td><div style='height:300pt'></div></td></tr></table>"),
                pageHeight: 200, margin: 0);

            var (page, corner) = Assert.Single(FragmentsOf(container, LayoutHarness.FindById(root, "corner")!));
            Assert.Equal(1, page);
            Assert.Equal(100, corner.Rect.Bottom, 1);
        }

        [Theory]
        [InlineData("40%", 30, 0, 180)]
        [InlineData("75%", 30, 0, 75)]
        [InlineData("40%", 50, 1, 100)]
        public async Task ABoxFirstPlacedAboveEveryPage_IsDrawnOnThePageItMovesTo(string inset, int lines, int expectedPage, double expectedBottom)
        {
            // The cell has nothing else in it, so its height is 0 until the row ends, and the box is placed above the first page and is on none. The end
            // of the row puts it on a page that is already emitted. No row comes after it here: placing one opens that page again anyway.
            var (root, container) = await LayoutHarness.LayoutAsync(
                LayoutHarness.Wrap($"<style>body{{margin:0}}td{{line-height:10pt}}</style>{Style}<table><tr><td><div id='corner' class='c' style='bottom:{inset}'></div></td><td>{Lines(lines)}</td></tr></table>"),
                pageHeight: 200, margin: 0);

            var (page, corner) = Assert.Single(FragmentsOf(container, LayoutHarness.FindById(root, "corner")!));
            Assert.Equal(expectedPage, page);
            Assert.Equal(expectedBottom, corner.Rect.Bottom, 0);
        }

        [Theory]
        [InlineData("", 25, 20)]
        [InlineData("<div id='corner' class='c' style='bottom:0'></div>", 25, 20)]
        [InlineData("", 30, 1)]
        [InlineData("<div id='corner' class='c' style='bottom:0'></div>", 30, 1)]
        public async Task ASpanningCellWithoutText_HasItsBackgroundOnEveryPageItCrosses(string boxes, int first, int second)
        {
            // Nothing gives it a height until the row that ends it, which is on a later page than those already emitted.
            var (root, container) = await LayOutOnShortPagesAsync($"<tr><td id='cell' rowspan='2'>{boxes}</td><td>{Lines(first)}</td></tr><tr><td>{Lines(second)}</td></tr>");
            var end = LayoutHarness.FindById(root, "next")!.Location.Y;

            var fragments = FragmentsOf(container, LayoutHarness.FindById(root, "cell")!);
            Assert.Equal(Enumerable.Range(0, (int)Math.Ceiling(end / 200)), fragments.Select(f => f.Page));
            Assert.All(fragments, f => Assert.Equal(Math.Min(200, end - f.Page * 200), Assert.Single(f.Fragment.Lines).Rect.Bottom, 0));
        }

        [Theory]
        [InlineData("", 40)]
        [InlineData("<thead><tr><th>head</th><th>head</th></tr></thead>", 40)]
        public async Task BesideASpanningCellThatSplits_BoxesStayInACellThatEndsBeforeTheBreak(string group, double height)
        {
            // The row is laid out again on the second page only for the spanning cell's text. The row itself ended on the first, and so did this cell.
            var (root, _) = await LayOutOnShortPagesAsync(
                $"<tr><td rowspan='2'>{Lines(30)}</td><td id='cell' style='height:{height}pt'>short{Placed}</td></tr><tr><td>second</td></tr>", group);
            var cell = LayoutHarness.FindById(root, "cell")!;

            Assert.Equal(height, cell.ActualHeight, 1);
            Assert.Equal(cell.ActualBottom, LayoutHarness.FindById(root, "corner")!.ActualBottom, 1);
            Assert.Equal(cell.Location.Y + height / 2, LayoutHarness.FindById(root, "middle")!.Location.Y, 1);
        }

        [Theory]
        [InlineData(380, 380)]
        [InlineData(150, 300)]
        public async Task ARowWithAHeight_WhoseTextSplits_IsNotTallerThanTheLargerOfTheTwo(double rowHeight, double expected)
        {
            // The row's height was counted again from the top of the second page, so the next row started that much too low.
            var (root, container) = await LayOutOnShortPagesAsync($"<tr style='height:{rowHeight}pt'><td id='cell'>{Lines(30)}</td><td>short</td></tr>");

            Assert.Equal(expected, LayoutHarness.FindById(root, "next")!.Location.Y, 1);
            Assert.Equal(expected, LayoutHarness.FindById(root, "cell")!.ActualBottom, 1);
            Assert.Equal(2, container.FragmentTree!.Fragmentainers.Count);
        }

        [Fact]
        public async Task AHeaderCellThatSpansIntoTheBody_DrawsItsBoxesAtItsBottom()
        {
            // The header is drawn from a snapshot, which has to be taken again after the cell's boxes have moved.
            var (_, container) = await LayOutOnShortPagesAsync(
                $"<tr><td>{Lines(3)}</td></tr>", $"<thead><tr><th id='cell' rowspan='2' style='position:relative'>head{Placed}</th><th>head</th></tr></thead>");

            List<(string? Id, Rect Rect)> drawn = [];
            Collect(container.FragmentTree!.Fragmentainers[0].Root);
            Assert.Equal(40, Assert.Single(drawn, d => d.Id == "cell").Rect.Bottom, 1);
            Assert.Equal(40, Assert.Single(drawn, d => d.Id == "corner").Rect.Bottom, 1);
            Assert.Equal(20, Assert.Single(drawn, d => d.Id == "middle").Rect.Top, 1);

            void Collect(BoxFragment fragment)
            {
                if (fragment.Box.HtmlTag?.TryGetAttribute("id") is { } id) drawn.Add((id, fragment.Rect));
                foreach (var child in fragment.Children) Collect(child);
            }
        }

        [Fact]
        public async Task ACellWithAHeight_BesideOneThatSplits_HoldsTheNextRowBack()
        {
            // The tall cell's text ends on the first page and its height on the second, below where the split cell's text ends (CSS 2.1 §17.5.3).
            var (root, _) = await LayOutOnShortPagesAsync(
                $"<tr><td id='cell'>{Lines(30)}</td><td id='tall' style='height:380pt'>short</td></tr>");

            Assert.Equal(380, LayoutHarness.FindById(root, "next")!.Location.Y, 1);
            Assert.Equal(380, LayoutHarness.FindById(root, "tall")!.ActualBottom, 1);
            Assert.Equal(380, LayoutHarness.FindById(root, "cell")!.ActualBottom, 1);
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
