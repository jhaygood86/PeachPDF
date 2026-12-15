using PeachPDF.Rendering;
using PeachDrawing.Core;
using PeachDrawing.PDF;
using PeachBrackets.Css;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachDrawing.PDF.Engine.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// Integration tests for the CSS Grid layout engine (issue #232), built stage by stage on the same
    /// <c>HtmlContainerInt</c> + <c>HtmlRenderContext</c> harness as <see cref="FlexboxIntegrationTests"/>:
    /// build, <c>PerformLayout</c>, walk the box tree, and assert <c>Location</c>/<c>ActualRight</c>/
    /// <c>ActualBottom</c> geometry.
    /// </summary>
    public class GridLayoutIntegrationTests
    {
        // ─── Stage 1: dispatch + trivial grid ────────────────────────────────────

        [Fact]
        public async Task DisplayGrid_PropertyApplied_ToBox()
        {
            var box = await FindByTagAsync("<div style='display:grid'></div>", "div");
            Assert.Equal(DisplayMode.Grid, box.Display.Value);
        }

        [Fact]
        public async Task InlineGrid_IsInline_ForParent()
        {
            var box = await FindByTagAsync("<div style='display:inline-grid'></div>", "div");
            Assert.True(box.IsInline);
        }

        [Fact]
        public async Task Grid_NoTemplate_StacksItemsVertically_AndContainerFits()
        {
            // With no grid-template yet (Stage 1), items lay out as a single implicit column: each below
            // the previous, and the container grows to hold them all.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:100pt;'>
                    <div class='item' style='height:20pt;'>A</div>
                    <div class='item' style='height:20pt;'>B</div>
                    <div class='item' style='height:20pt;'>C</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var items = FindAllByClass(root, "item");
            Assert.Equal(3, items.Count);
            Assert.True(items[0].Location.Y < items[1].Location.Y, "A should be above B");
            Assert.True(items[1].Location.Y < items[2].Location.Y, "B should be above C");
            Assert.True(container.ActualBoxSizingHeight >= 58,
                $"Container should be at least 60pt tall, was {container.ActualBoxSizingHeight}");
        }

        // ─── order: items are placed in order-modified document order ───────────

        [Fact]
        public async Task Order_PlacesAnEarlierSourceItemAfterTheOnesWithALowerOrder()
        {
            // A sidebar written first with order 2 and a content block written second with order 1 (a news site's layout): the content takes the first
            // cell and the sidebar the next, not the other way round.
            var html = Wrap(@"
                <div style='display:grid; width:300pt; grid-template-columns:100pt 100pt 100pt;'>
                    <div id='side' style='order:2; height:20pt;'></div>
                    <div id='main' style='order:1; grid-column: span 2; height:20pt;'></div>
                    <div id='more' style='order:3; grid-column: span 2; height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var side = FindById(root, "side")!;
            var main = FindById(root, "main")!;
            var more = FindById(root, "more")!;

            Assert.Equal(main.Location.Y, side.Location.Y, 0.5);
            Assert.True(main.Location.X < side.Location.X, "the lower order is placed first, in the first columns");
            Assert.Equal(200, main.ActualRight - main.Location.X, 0.5);
            Assert.Equal(100, side.ActualRight - side.Location.X, 0.5);
            Assert.True(more.Location.Y > main.Location.Y, "the next row");
        }

        [Fact]
        public async Task Order_EqualOrdersKeepSourceOrder()
        {
            var html = Wrap(@"
                <div style='display:grid; width:200pt; grid-template-columns:100pt 100pt;'>
                    <div id='a' style='height:20pt;'></div>
                    <div id='b' style='height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);

            Assert.True(FindById(root, "a")!.Location.X < FindById(root, "b")!.Location.X);
        }

        // ─── Stage 2: fixed track sizing + row-major placement ───────────────────

        [Fact]
        public async Task TwoFixedColumns_ItemsTakeTrackWidths_AndSitSideBySide()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:100pt 200pt;'>
                    <div id='a' style='height:20pt;'></div>
                    <div id='b' style='height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            // a fills the 100pt track, b the 200pt track; both on the same row.
            Assert.Equal(100, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(200, b.ActualBoxSizingWidth, 1.0);
            Assert.Equal(a.Location.Y, b.Location.Y, 1.0);
            // b starts one track-width to the right of a.
            Assert.Equal(a.Location.X + 100, b.Location.X, 1.0);
        }

        [Fact]
        public async Task RepeatFixedColumns_ExpandsToEqualTracks()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:repeat(3, 100pt);'>
                    <div class='item' style='height:10pt;'></div>
                    <div class='item' style='height:10pt;'></div>
                    <div class='item' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var items = FindAllByClass(root, "item");
            Assert.Equal(3, items.Count);
            foreach (var item in items)
                Assert.Equal(100, item.ActualBoxSizingWidth, 1.0);
            Assert.Equal(items[0].Location.X + 100, items[1].Location.X, 1.0);
            Assert.Equal(items[1].Location.X + 100, items[2].Location.X, 1.0);
        }

        [Fact]
        public async Task MoreItemsThanColumns_WrapToNextRow()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:200pt; grid-template-columns:100pt 100pt;'>
                    <div id='a' style='height:20pt;'></div>
                    <div id='b' style='height:20pt;'></div>
                    <div id='c' style='height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            var c = FindById(root, "c")!;
            // a,b on row 0; c wraps to row 1, first column (same X as a, below it).
            Assert.Equal(a.Location.Y, b.Location.Y, 1.0);
            Assert.Equal(a.Location.X, c.Location.X, 1.0);
            Assert.True(c.Location.Y > a.Location.Y, "third item should wrap to the next row");
        }

        [Fact]
        public async Task PercentageColumns_ResolveAgainstContainerWidth()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:200pt; grid-template-columns:25% 75%;'>
                    <div id='a' style='height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(50, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(150, b.ActualBoxSizingWidth, 1.0);
        }

        [Fact]
        public async Task ColumnGap_SpacesTracksApart()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:220pt; grid-template-columns:100pt 100pt; column-gap:20pt;'>
                    <div id='a' style='height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(20, b.Location.X - a.ActualRight, 1.0);
        }

        [Fact]
        public async Task ColumnGap_Unset_ResolvesToZero()
        {
            // column-gap's initial value is the keyword "normal" (CSS Box Alignment Module Level 3
            // §8.3), which computes to 0 for a grid container - unlike multicol's ~1em UA convention.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:200pt; grid-template-columns:100pt 100pt;'>
                    <div id='a' style='height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(0, b.Location.X - a.ActualRight, 1.0);
        }

        [Fact]
        public async Task ExplicitRowHeights_AreUsed()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:100pt; grid-template-columns:100pt; grid-template-rows:40pt 60pt;'>
                    <div id='a'>A</div>
                    <div id='b'>B</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(40, a.ActualBoxSizingHeight, 1.0);
            Assert.Equal(60, b.ActualBoxSizingHeight, 1.0);
            Assert.Equal(a.Location.Y + 40, b.Location.Y, 1.0);
        }

        // ─── Stage 3: fr distribution + minmax ───────────────────────────────────

        [Fact]
        public async Task FrTracks_DistributeSpaceProportionally()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:1fr 2fr;'>
                    <div id='a' style='height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(100, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(200, b.ActualBoxSizingWidth, 1.0);
        }

        [Fact]
        public async Task FixedAndFrTracks_FrAbsorbsRemainder()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:100pt 1fr;'>
                    <div id='a' style='height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(100, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(200, b.ActualBoxSizingWidth, 1.0);
        }

        [Fact]
        public async Task Minmax_FloorIsRespected_WhenFractionWouldBeSmaller()
        {
            // Two minmax(120pt, 1fr) tracks in a 200pt container: the 1fr share (100pt) is below the
            // 120pt floor, so each track is pinned to its 120pt minimum.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:200pt; grid-template-columns:minmax(120pt,1fr) minmax(120pt,1fr);'>
                    <div id='a' style='height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(120, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(120, b.ActualBoxSizingWidth, 1.0);
        }

        [Fact]
        public async Task Minmax_ZeroFloorOneFr_BehavesLikeFr()
        {
            // The Tailwind grid-cols-2 idiom: repeat(2, minmax(0, 1fr)).
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:repeat(2, minmax(0, 1fr)); column-gap:20pt;'>
                    <div id='a' style='height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            // (300 - 20 gap) / 2 = 140 each.
            Assert.Equal(140, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(140, b.ActualBoxSizingWidth, 1.0);
        }

        // ─── Stage 4: explicit placement + spanning ──────────────────────────────

        [Fact]
        public async Task GridColumnSpan_MakesItemSpanTwoTracks()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:100pt 100pt 100pt;'>
                    <div id='a' style='grid-column:1 / 3; height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            // a spans columns 1-2 (200pt); b auto-places into column 3.
            Assert.Equal(200, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(100, b.ActualBoxSizingWidth, 1.0);
            Assert.Equal(a.Location.X + 200, b.Location.X, 1.0);
            Assert.Equal(a.Location.Y, b.Location.Y, 1.0);
        }

        [Fact]
        public async Task SpanKeyword_SpansMultipleTracks()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:repeat(3, 100pt);'>
                    <div id='a' style='grid-column:span 2; height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(200, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(100, b.ActualBoxSizingWidth, 1.0);
        }

        [Fact]
        public async Task ExplicitColumnStart_PlacesItemInThatTrack()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:repeat(3, 100pt);'>
                    <div id='a' style='grid-column-start:3; height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            // Placed in the third column: X offset 200pt from the container content-left.
            Assert.Equal(container.ClientLeft + 200, a.Location.X, 1.0);
            Assert.Equal(100, a.ActualBoxSizingWidth, 1.0);
        }

        [Fact]
        public async Task ExplicitRowPlacement_PositionsItemOnThatRow()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:100pt; grid-template-columns:100pt; grid-template-rows:40pt 60pt;'>
                    <div id='a' style='grid-row:2;'>A</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            // On the second row: Y offset by the first (40pt) row.
            Assert.Equal(container.ClientTop + 40, a.Location.Y, 1.0);
            Assert.Equal(60, a.ActualBoxSizingHeight, 1.0);
        }

        [Fact]
        public async Task GridArea_SpansRowsAndColumns()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:200pt; grid-template-columns:100pt 100pt; grid-template-rows:50pt 50pt;'>
                    <div id='a' style='grid-area:1 / 1 / 3 / 3;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            // Spans both columns (200pt) and both rows (100pt).
            Assert.Equal(200, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(100, a.ActualBoxSizingHeight, 1.0);
        }

        // ─── Stage 5: auto-placement (column/dense) + implicit tracks ────────────

        [Fact]
        public async Task GridAutoFlowColumn_FillsDownColumnsFirst()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; grid-auto-flow:column; width:200pt; grid-template-rows:20pt 20pt; grid-template-columns:100pt 100pt;'>
                    <div id='a' style='height:20pt;'></div>
                    <div id='b' style='height:20pt;'></div>
                    <div id='c' style='height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            var c = FindById(root, "c")!;
            // Column flow: a top-left, b below a (same column), c top of the next column.
            Assert.Equal(a.Location.X, b.Location.X, 1.0);
            Assert.True(b.Location.Y > a.Location.Y, "b should be below a in column flow");
            Assert.True(c.Location.X > a.Location.X, "c should start a new column");
            Assert.Equal(a.Location.Y, c.Location.Y, 1.0);
        }

        [Fact]
        public async Task GridAutoRows_SizesImplicitRows()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:100pt; grid-template-columns:100pt; grid-auto-rows:30pt;'>
                    <div id='a'>A</div>
                    <div id='b'>B</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            // Both rows are implicit and sized by grid-auto-rows: 30pt each.
            Assert.Equal(30, a.ActualBoxSizingHeight, 1.0);
            Assert.Equal(30, b.ActualBoxSizingHeight, 1.0);
            Assert.Equal(a.Location.Y + 30, b.Location.Y, 1.0);
        }

        [Fact]
        public async Task GridAutoFlowDense_BackfillsEarlierHoles()
        {
            // a spans 2 cols starting at col 2 (leaving col 1 of row 1 empty); a 1-wide item then
            // dense-backfills that hole instead of flowing after a.
            var html = Wrap(@"
                <div id='container' style='display:grid; grid-auto-flow:row dense; width:300pt; grid-template-columns:repeat(3, 100pt);'>
                    <div id='a' style='grid-column:2 / 4; height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            // b backfills column 1 of the first row (same Y as a, at the container's left edge).
            Assert.Equal(container.ClientLeft, b.Location.X, 1.0);
            Assert.Equal(a.Location.Y, b.Location.Y, 1.0);
        }

        // ─── Stage 6: alignment ──────────────────────────────────────────────────

        [Fact]
        public async Task JustifyItemsStart_ItemsUseContentWidth_NotStretched()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; justify-items:start; width:200pt; grid-template-columns:200pt;'>
                    <div id='a' style='height:20pt; padding:0 10pt;'>X</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            // Not stretched to the 200pt track; sits at the track's left edge.
            Assert.True(a.ActualBoxSizingWidth < 100, $"item should shrink to content, was {a.ActualBoxSizingWidth}");
            Assert.Equal(container.ClientLeft, a.Location.X, 1.0);
        }

        [Fact]
        public async Task JustifySelfEnd_PositionsItemAtCellEnd()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:200pt; grid-template-columns:200pt;'>
                    <div id='a' style='justify-self:end; width:40pt; height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            // 40pt item right-aligned in a 200pt track → starts at left+160.
            Assert.Equal(container.ClientLeft + 160, a.Location.X, 1.5);
        }

        [Fact]
        public async Task JustifySelfRight_PositionsItemAtCellEnd()
        {
            // Regression coverage for issue #605: justify-self:right previously failed to parse at all
            // (Layer A rejected it before cascade dispatch), so the item fell back to stretch/start.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:200pt; grid-template-columns:200pt;'>
                    <div id='a' style='justify-self:right; width:40pt; height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            // 40pt item right-aligned in a 200pt track → starts at left+160, same as justify-self:end.
            Assert.Equal(container.ClientLeft + 160, a.Location.X, 1.5);
        }

        [Theory]
        [InlineData("legacy")]
        [InlineData("legacy center")]
        [InlineData("right legacy")]
        public async Task JustifyItemsLegacy_BehavesAsNormal_StretchingTheItem(string value)
        {
            var html = Wrap($@"
                <div id='container' style='display:grid; justify-items:{value}; width:200pt; grid-template-columns:200pt;'>
                    <div id='a' style='height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            Assert.Equal(container.ClientLeft, a.Location.X, 1.0);
            Assert.Equal(200, a.ActualBoxSizingWidth, 1.0);
        }

        [Fact]
        public async Task JustifyItemsInitial_IsLegacy_AndStretchesLikeNormal()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:200pt; grid-template-columns:200pt;'>
                    <div id='a' style='height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            Assert.Equal(200, a.ActualBoxSizingWidth, 1.0);
        }

        [Fact]
        public async Task JustifySelfAuto_UnderLegacyItems_StretchesWhileExplicitSelfStillWins()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; justify-items:legacy left; width:200pt; grid-template-columns:200pt 200pt;'>
                    <div id='a' style='height:20pt;'></div>
                    <div id='b' style='height:20pt; width:40pt; justify-self:end;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(200, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(container.ClientLeft + 200 + 160, b.Location.X, 1.5);
        }

        [Fact]
        public async Task JustifyItemsRight_ItemWithNoOverride_SitsAtCellEnd()
        {
            // Regression coverage for issue #605: justify-items:right previously failed to parse at all.
            var html = Wrap(@"
                <div id='container' style='display:grid; justify-items:right; width:200pt; grid-template-columns:200pt;'>
                    <div id='a' style='width:40pt; height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            Assert.Equal(container.ClientLeft + 160, a.Location.X, 1.5);
        }

        [Fact]
        public async Task JustifySelfLeft_ItemUsesContentWidth_AtCellStart()
        {
            // Regression coverage for issue #605: justify-self:left previously failed to parse at all.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:200pt; grid-template-columns:200pt;'>
                    <div id='a' style='justify-self:left; height:20pt; padding:0 10pt;'>X</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            Assert.True(a.ActualBoxSizingWidth < 100, $"item should shrink to content, was {a.ActualBoxSizingWidth}");
            Assert.Equal(container.ClientLeft, a.Location.X, 1.0);
        }

        [Fact]
        public async Task JustifyContentCenter_CentersTracksInContainer()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; justify-content:center; width:300pt; grid-template-columns:100pt;'>
                    <div id='a' style='height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            // Single 100pt track centered in 300pt → offset 100 from the content-left.
            Assert.Equal(container.ClientLeft + 100, a.Location.X, 1.5);
        }

        [Fact]
        public async Task JustifyContentRight_PacksTracksAtEnd()
        {
            // Regression for issue #645: `right` used to be rejected at the cascade (falling back to
            // `normal`, i.e. packed at the start) - CssLayoutEngineGrid.PositionTracks already had a
            // dispatch case for it, so accepting the keyword at the cascade is all this needed.
            var html = Wrap(@"
                <div id='container' style='display:grid; justify-content:right; width:300pt; grid-template-columns:100pt;'>
                    <div id='a' style='height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            Assert.Equal(container.ClientRight - 100, a.Location.X, 1.5);
        }

        [Fact]
        public async Task JustifyContentStretch_StretchesAutoColumnsToFillTheContainer()
        {
            // Regression for issue #645: `stretch` used to be rejected at the cascade, so
            // CssLayoutEngineGrid's `IsStretch(_gridBox.JustifyContent)`-gated column-stretch branch in
            // SizeColumnTracks could never fire - accepting the keyword activates it.
            var html = Wrap(@"
                <div id='container' style='display:grid; justify-content:stretch; width:300pt; grid-template-columns:auto;'>
                    <div id='a' style='height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            Assert.Equal(container.ClientLeft, a.Location.X, 1.5);
            Assert.Equal(container.ClientRight - container.ClientLeft, a.ActualBoxSizingWidth, 1.5);
        }

        [Fact]
        public async Task PlaceItemsCenter_AppliesToBothAxes()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; place-items:center; width:200pt; grid-template-columns:200pt; grid-template-rows:100pt;'>
                    <div id='a' style='width:40pt; height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            // Centered horizontally (200-40)/2=80 and vertically (100-20)/2=40.
            Assert.Equal(container.ClientLeft + 80, a.Location.X, 1.5);
            Assert.Equal(container.ClientTop + 40, a.Location.Y, 1.5);
        }

        // ─── Stage 7: auto-fill/auto-fit + fit-content + intrinsic ───────────────

        [Fact]
        public async Task RepeatAutoFill_CreatesAsManyTracksAsFit()
        {
            // 620pt container, repeat(auto-fill, 100pt) with 20pt gap: (620+20)/(100+20)=5 tracks.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:620pt; column-gap:20pt; grid-template-columns:repeat(auto-fill, 100pt);'>
                    <div class='item' style='height:10pt;'></div>
                    <div class='item' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var items = FindAllByClass(root, "item");
            // Two items, each in a 100pt track; the second sits one track+gap to the right.
            Assert.Equal(100, items[0].ActualBoxSizingWidth, 1.0);
            Assert.Equal(100, items[1].ActualBoxSizingWidth, 1.0);
            Assert.Equal(items[0].Location.X + 120, items[1].Location.X, 1.0);
        }

        [Fact]
        public async Task RepeatAutoFillMinmax_TracksExpandToFill()
        {
            // The Tailwind responsive-card idiom: repeat(auto-fill, minmax(200pt, 1fr)) in 640pt (20pt gap):
            // (640+20)/(200+20)=3 tracks, each 1fr → (640-40)/3=200pt.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:640pt; column-gap:20pt; grid-template-columns:repeat(auto-fill, minmax(200pt, 1fr));'>
                    <div class='item' style='height:10pt;'></div>
                    <div class='item' style='height:10pt;'></div>
                    <div class='item' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var items = FindAllByClass(root, "item");
            Assert.Equal(3, items.Count);
            foreach (var item in items)
                Assert.Equal(200, item.ActualBoxSizingWidth, 1.5);
        }

        [Fact]
        public async Task AutoFit_CollapsesEmptyTracks_PopulatedTracksFillWidth()
        {
            // repeat(auto-fit, minmax(100pt,1fr)) in 640pt yields room for several tracks, but with one item
            // the empty tracks collapse and the single populated track fills the whole width.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:640pt; grid-template-columns:repeat(auto-fit, minmax(100pt, 1fr));'>
                    <div id='a' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            Assert.Equal(640, a.ActualBoxSizingWidth, 2.0);
        }

        [Fact]
        public async Task AutoColumn_SizesToContent()
        {
            // An auto column takes its width from its content; the fr column absorbs the rest.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:auto 1fr;'>
                    <div id='a' style='height:10pt; width:60pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(60, a.ActualBoxSizingWidth, 2.0);
            Assert.Equal(240, b.ActualBoxSizingWidth, 2.0);
        }

        // ─── Additional coverage: sizing edges + property parsing ────────────────

        [Fact]
        public async Task DefiniteHeight_RowsResolveAgainstIt_AndPercentRowWorks()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:100pt; height:200pt; grid-template-columns:100pt; grid-template-rows:25% 75%;'>
                    <div id='a'></div>
                    <div id='b'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(50, a.ActualBoxSizingHeight, 1.5);
            Assert.Equal(150, b.ActualBoxSizingHeight, 1.5);
        }

        [Fact]
        public async Task RowSpanningItem_GrowsAutoRowToFitTallContent()
        {
            // Auto rows (no grid-auto-rows) so the span can grow them; a's 70pt content exceeds its two
            // spanned rows' natural size, so the last spanned row grows and pushes row 3 down.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:100pt; grid-template-columns:100pt;'>
                    <div id='a' style='grid-row:span 2; height:70pt;'></div>
                    <div id='b' style='grid-row:3;'>b</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.True(b.Location.Y >= a.Location.Y + 70 - 1, $"b should sit below the grown span, a.Y={a.Location.Y} b.Y={b.Location.Y}");
        }

        [Fact]
        public async Task EmptyGrid_ProducesNoError()
        {
            var box = await FindByTagAsync("<div style='display:grid; width:100pt; grid-template-columns:50pt 50pt;'></div>", "div");
            Assert.Equal(DisplayMode.Grid, box.Display.Value);
        }

        [Fact]
        public async Task MinContentColumn_SizesToLongestWord()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:400pt; grid-template-columns:min-content 1fr;'>
                    <div id='a' style='font:12pt Arial;'>Hi</div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            // The min-content column is narrow (just fits "Hi"); the 1fr column takes the rest.
            Assert.True(a.ActualBoxSizingWidth < 80, $"min-content column should be narrow, was {a.ActualBoxSizingWidth}");
            Assert.True(b.ActualBoxSizingWidth > 300, $"1fr column should take the remainder, was {b.ActualBoxSizingWidth}");
        }

        [Fact]
        public async Task FitContentColumn_CapsAtArgument()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:400pt; grid-template-columns:fit-content(50pt) 1fr;'>
                    <div id='a' style='width:200pt; height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var b = FindById(root, "b")!;
            // The item wants 200pt but fit-content(50pt) caps the track at 50pt, so the 1fr column (b)
            // starts at the content-left + 50pt.
            Assert.Equal(container.ClientLeft + 50, b.Location.X, 2.0);
        }

        [Fact]
        public async Task PlaceContentAndPlaceSelf_Parse()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; place-content:center; width:300pt; grid-template-columns:100pt;'>
                    <div id='a' style='place-self:end; width:40pt; height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            // place-content:center centers the single 100pt track (offset 100); place-self:end right-aligns
            // the 40pt item in that track (+60).
            var container = FindById(root, "container")!;
            Assert.Equal(container.ClientLeft + 100 + 60, a.Location.X, 2.0);
        }

        [Fact]
        public async Task GridAutoColumns_SizesImplicitColumn_InColumnFlow()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; grid-auto-flow:column; grid-template-rows:20pt; grid-auto-columns:70pt; width:400pt;'>
                    <div id='a' style='height:20pt;'></div>
                    <div id='b' style='height:20pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            // Column flow with no explicit columns: each item makes an implicit 70pt column.
            Assert.Equal(70, a.ActualBoxSizingWidth, 2.0);
            Assert.Equal(70, b.ActualBoxSizingWidth, 2.0);
            Assert.Equal(a.Location.X + 70, b.Location.X, 2.0);
        }

        // ─── Post-review regression coverage ─────────────────────────────────────

        [Fact]
        public async Task AutoAutoColumns_StretchToFillContainer_ByDefault()
        {
            // Two auto columns with the default justify-content (normal → stretch) share the container.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:400pt; grid-template-columns:auto auto;'>
                    <div id='a' style='height:10pt;'>A</div>
                    <div id='b' style='height:10pt;'>B</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(200, a.ActualBoxSizingWidth, 3.0);
            Assert.Equal(200, b.ActualBoxSizingWidth, 3.0);
        }

        [Fact]
        public async Task MultiTrackAutoFill_CountsRepetitionsCorrectly()
        {
            // repeat(auto-fill, 30pt 30pt 30pt) with 10pt gap in 720pt: (720+10)/(90+10)=7 -> but the
            // repeated group's own internal gaps are already counted, so the real fit is 6 repetitions
            // (18 tracks). Two items land in the first two tracks, one track+gap apart.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:720pt; column-gap:10pt; grid-template-columns:repeat(auto-fill, 30pt 30pt 30pt);'>
                    <div id='a' style='height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(30, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(a.Location.X + 40, b.Location.X, 1.0);
        }

        [Fact]
        public async Task DefiniteRow_MoreItemsThanColumns_DoesNotHang()
        {
            // Three items all locked to row 1 of a 2-column grid: the third cannot fit the full row, but
            // placement must terminate (previously an infinite loop) rather than hang.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:200pt; grid-template-columns:100pt 100pt;'>
                    <div id='a' style='grid-row:1; height:10pt;'></div>
                    <div id='b' style='grid-row:1; height:10pt;'></div>
                    <div id='c' style='grid-row:1; height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            // The key assertion is that BuildAndLayout returned at all (no hang); all three items exist.
            Assert.NotNull(FindById(root, "a"));
            Assert.NotNull(FindById(root, "b"));
            Assert.NotNull(FindById(root, "c"));
        }

        // ─── Pagination ──────────────────────────────────────────────────────────

        [Fact]
        public async Task GridTallerThanPage_PaginatesWithoutError()
        {
            // A grid whose rows exceed one A4 page must render across pages without throwing: 30 rows of 40pt.
            var rows = string.Concat(Enumerable.Range(0, 60)
                .Select(i => $"<div class='item' style='height:40pt;'>row {i}</div>"));
            var html = Wrap($@"
                <div style='display:grid; grid-template-columns:1fr 1fr;'>{rows}</div>");
            var (root, container) = await BuildAndLayout(html);
            var items = FindAllByClass(root, "item");
            Assert.Equal(60, items.Count);
            // The grid extends well past a single A4 page (842pt) in total height.
            Assert.True(container.ActualSize.Height > 842, $"grid should span multiple pages, was {container.ActualSize.Height}");
        }

        // ─── Named lines (#261) ──────────────────────────────────────────────────

        [Fact]
        public async Task NamedLine_PlacesItemAtThatLine()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:[c1] 100pt [c2] 100pt [c3] 100pt [c4];'>
                    <div id='a' style='grid-column-start:c3; height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            // Line c3 is the 3rd column line (index 2) → the item starts at content-left + 200pt.
            Assert.Equal(container.ClientLeft + 200, a.Location.X, 1.5);
        }

        [Fact]
        public async Task NamedNthLine_NegativeCountsFromLastMatchingLine()
        {
            // 'c' labels lines 1, 2, 3, 4 (three 100pt columns). 'c 1' is the first c (line 1) and 'c -1'
            // is the last (line 4), so the item spans all three columns = 300pt.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:[c] 100pt [c] 100pt [c] 100pt [c];'>
                    <div id='a' style='grid-column-start:c 1; grid-column-end:c -1; height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            Assert.Equal(300, a.ActualBoxSizingWidth, 2.0);
        }

        [Fact]
        public async Task NamedLineRange_SpansBetweenTwoNamedLines()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:[start] 100pt 100pt [mid] 100pt [end];'>
                    <div id='a' style='grid-column-start:start; grid-column-end:mid; height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            // start = line 1, mid = line 3 → spans columns 1-2 = 200pt.
            Assert.Equal(200, a.ActualBoxSizingWidth, 1.5);
        }

        // ─── grid-template-areas (#261) ──────────────────────────────────────────

        [Fact]
        public async Task GridTemplateAreas_EstablishesTrackCounts_AndAreaEdgeLinesPlaceItems()
        {
            // A 2-row × 3-col area grid. Explicit track sizes are given so the test exercises area
            // placement (the #261 feature) against known geometry; an item placed by an area's
            // -start/-end edges (via the suffix rule on the longhands) fills exactly that area.
            var html = Wrap(@"
                <div id='container' style=""display:grid; width:300pt;
                     grid-template-columns:100pt 100pt 100pt; grid-template-rows:60pt 100pt;
                     grid-template-areas: 'header header header' 'nav main main';"">
                    <div id='m' style=""grid-row-start:main; grid-row-end:main;
                         grid-column-start:main; grid-column-end:main;""></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var m = FindById(root, "m")!;
            // main occupies row 1 (cols 1-2): 2 columns = 200pt wide, the 100pt second row tall,
            // starting at column 1 (100pt) and row 1 (60pt).
            Assert.Equal(200, m.ActualBoxSizingWidth, 2.0);
            Assert.Equal(100, m.ActualBoxSizingHeight, 2.0);
            Assert.Equal(container.ClientLeft + 100, m.Location.X, 2.0);
            Assert.Equal(container.ClientTop + 60, m.Location.Y, 2.0);
        }

        [Fact]
        public async Task GridTemplateAreas_WithNoExplicitColumns_DerivesColumnCountFromAreas()
        {
            // No grid-template-columns: the 3-column area grid drives the column count, and the columns
            // (auto, default stretch) share the container width — so each area cell is 100pt wide.
            var html = Wrap(@"
                <div id='container' style=""display:grid; width:300pt; grid-template-rows:40pt;
                     grid-template-areas: 'a b c';"">
                    <div id='b' style=""grid-column-start:b; grid-column-end:b; height:10pt;""></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var b = FindById(root, "b")!;
            // b area is the middle column → starts at content-left + 100pt, one column (100pt) wide.
            Assert.Equal(container.ClientLeft + 100, b.Location.X, 2.0);
            Assert.Equal(100, b.ActualBoxSizingWidth, 2.0);
        }

        // ─── grid / grid-template mega-shorthands (#264) ─────────────────────────

        [Fact]
        public async Task GridTemplateShorthand_AreasForm_ExpandsAndLaysOut()
        {
            // The `grid-template` mega-shorthand (#264) expands to grid-template-areas/-rows/-columns; the
            // areas form here builds a 2-row × 2-col grid (row 1 = "a a", row 2 = "b c") with explicit row
            // sizes and 1fr 1fr columns, and items placed by grid-area land in the right cells — proving the
            // parse-time expansion actually feeds the layout engine (incl. the synthesized rows track list).
            var html = Wrap(@"
                <div id='container' style=""display:grid; width:200pt;
                     grid-template: 'a a' 30pt 'b c' 40pt / 1fr 1fr;"">
                    <div id='a' style=""grid-area:a;""></div>
                    <div id='c' style=""grid-area:c;""></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            var c = FindById(root, "c")!;
            // 'a' spans row 1 (30pt tall) across both columns (200pt wide) at the origin.
            Assert.Equal(200, a.ActualBoxSizingWidth, 2.0);
            Assert.Equal(30, a.ActualBoxSizingHeight, 2.0);
            Assert.Equal(container.ClientLeft, a.Location.X, 2.0);
            Assert.Equal(container.ClientTop, a.Location.Y, 2.0);
            // 'c' is row 2 (40pt tall), column 2 (100pt wide), at (left + 100, top + 30).
            Assert.Equal(100, c.ActualBoxSizingWidth, 2.0);
            Assert.Equal(40, c.ActualBoxSizingHeight, 2.0);
            Assert.Equal(container.ClientLeft + 100, c.Location.X, 2.0);
            Assert.Equal(container.ClientTop + 30, c.Location.Y, 2.0);
        }

        // ─── grid-area / grid-column named shorthand copy rule (#261) ─────────────

        [Fact]
        public async Task GridAreaNamedShorthand_FillsWholeArea()
        {
            // grid-area: main → all four edges resolve to the main area (the §8.3.1 custom-ident copy rule).
            var html = Wrap(@"
                <div id='container' style=""display:grid; width:300pt;
                     grid-template-columns:100pt 100pt 100pt; grid-template-rows:60pt 100pt;
                     grid-template-areas: 'header header header' 'nav main main';"">
                    <div id='m' style=""grid-area:main;""></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var m = FindById(root, "m")!;
            Assert.Equal(200, m.ActualBoxSizingWidth, 2.0);
            Assert.Equal(100, m.ActualBoxSizingHeight, 2.0);
            Assert.Equal(container.ClientLeft + 100, m.Location.X, 2.0);
            Assert.Equal(container.ClientTop + 60, m.Location.Y, 2.0);
        }

        [Fact]
        public async Task GridColumnNamedShorthand_SpansBothNamedEdges()
        {
            // grid-column: main → both column edges = main (copy rule) → spans main's columns.
            var html = Wrap(@"
                <div id='container' style=""display:grid; width:300pt;
                     grid-template-columns:100pt 100pt 100pt; grid-template-rows:40pt;
                     grid-template-areas: 'nav main main';"">
                    <div id='m' style=""grid-column:main; height:10pt;""></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var m = FindById(root, "m")!;
            Assert.Equal(200, m.ActualBoxSizingWidth, 2.0);
        }

        [Fact]
        public async Task GridColumnNumberShorthand_LeavesEndAuto_SpanOne()
        {
            // A line NUMBER does not copy (unlike a custom-ident): grid-column: 2 is a span-1 placement.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:repeat(3, 100pt);'>
                    <div id='m' style='grid-column:2; height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var m = FindById(root, "m")!;
            Assert.Equal(100, m.ActualBoxSizingWidth, 2.0);           // span 1, not to the end
            Assert.Equal(container.ClientLeft + 100, m.Location.X, 2.0); // column 2 (index 1)
        }

        [Fact]
        public async Task GridColumnSlashShorthand_StillSpansExplicitLines()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:repeat(3, 100pt);'>
                    <div id='m' style='grid-column:1 / 3; height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var m = FindById(root, "m")!;
            Assert.Equal(200, m.ActualBoxSizingWidth, 2.0);
        }

        // ─── Stage: subgrid (CSS Grid Level 2 §9) ────────────────────────────────

        [Fact]
        public async Task ColumnSubgrid_ItemsAlignToParentColumns()
        {
            // A subgrid spanning all three parent columns lays its own items out on the parent column lines.
            var html = Wrap(@"
                <div id='parent' style='display:grid; width:300pt; grid-template-columns:100pt 100pt 100pt;'>
                    <div id='sub' style='grid-column:1 / 4; display:grid; grid-template-columns:subgrid;'>
                        <div id='a' style='height:10pt;'></div>
                        <div id='b' style='height:10pt;'></div>
                        <div id='c' style='height:10pt;'></div>
                    </div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            var c = FindById(root, "c")!;
            // Each adopted column is 100pt wide, and the items sit one per parent column.
            Assert.Equal(100, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(100, b.ActualBoxSizingWidth, 1.0);
            Assert.Equal(100, c.ActualBoxSizingWidth, 1.0);
            Assert.Equal(100, b.Location.X - a.Location.X, 1.0);
            Assert.Equal(100, c.Location.X - b.Location.X, 1.0);
            Assert.Equal(a.Location.Y, b.Location.Y, 1.0);
        }

        [Fact]
        public async Task RowSubgrid_DefiniteRows_ItemsAlignToParentRows()
        {
            // A subgrid spanning two explicit parent rows adopts their heights for its own items.
            var html = Wrap(@"
                <div id='parent' style='display:grid; width:200pt; grid-template-columns:200pt; grid-template-rows:40pt 60pt;'>
                    <div id='sub' style='grid-row:1 / 3; display:grid; grid-template-rows:subgrid;'>
                        <div id='r0' style='width:20pt;'>x</div>
                        <div id='r1' style='width:20pt;'>y</div>
                    </div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var r0 = FindById(root, "r0")!;
            var r1 = FindById(root, "r1")!;
            // r0 sits in the 40pt row, r1 in the following 60pt row — 40pt below.
            Assert.Equal(40, r1.Location.Y - r0.Location.Y, 1.0);
        }

        [Fact]
        public async Task RowSubgrid_AutoRows_CardBandsAlignAcrossSubgrids()
        {
            // Two row-subgrid cards over the parent's auto rows: each row sizes to the tallest content across
            // both cards, so the header band and the body band line up across the two cards.
            var html = Wrap(@"
                <div id='parent' style='display:grid; width:300pt; grid-template-columns:150pt 150pt;'>
                    <div id='c1' style='grid-column:1; grid-row:1 / 3; display:grid; grid-template-rows:subgrid;'>
                        <div id='h1' style='height:20pt;'>h1</div>
                        <div id='b1' style='height:40pt;'>b1</div>
                    </div>
                    <div id='c2' style='grid-column:2; grid-row:1 / 3; display:grid; grid-template-rows:subgrid;'>
                        <div id='h2' style='height:50pt;'>h2</div>
                        <div id='b2' style='height:30pt;'>b2</div>
                    </div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var h1 = FindById(root, "h1")!;
            var h2 = FindById(root, "h2")!;
            var b1 = FindById(root, "b1")!;
            var b2 = FindById(root, "b2")!;
            // Header band top aligns across cards; body band top aligns across cards.
            Assert.Equal(h1.Location.Y, h2.Location.Y, 1.0);
            Assert.Equal(b1.Location.Y, b2.Location.Y, 1.0);
            // Row 0 sized to the tallest header (50pt), so both bodies start 50pt below the headers.
            Assert.Equal(50, b1.Location.Y - h1.Location.Y, 1.0);
        }

        [Fact]
        public async Task BothAxesSubgrid_ItemsAlignToParentCells()
        {
            // A subgrid on BOTH axes spanning a 2x2 parent grid: its four items land on the parent's cells.
            var html = Wrap(@"
                <div id='parent' style='display:grid; width:200pt; grid-template-columns:100pt 100pt; grid-template-rows:30pt 30pt;'>
                    <div id='sub' style='grid-column:1 / 3; grid-row:1 / 3; display:grid; grid-template-columns:subgrid; grid-template-rows:subgrid;'>
                        <div id='q0'></div><div id='q1'></div><div id='q2'></div><div id='q3'></div>
                    </div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var q0 = FindById(root, "q0")!;
            var q1 = FindById(root, "q1")!;
            var q2 = FindById(root, "q2")!;
            var q3 = FindById(root, "q3")!;
            Assert.Equal(100, q1.Location.X - q0.Location.X, 1.0);
            Assert.Equal(30, q2.Location.Y - q0.Location.Y, 1.0);
            Assert.Equal(100, q3.Location.X - q2.Location.X, 1.0);
            Assert.Equal(30, q3.Location.Y - q1.Location.Y, 1.0);
        }

        [Fact]
        public async Task ColumnSubgrid_SpanningMultipleParentRows_AlignsColumns()
        {
            // A column-only subgrid that also spans two parent rows (exercises the multi-row measurement path):
            // its items still align to the parent columns.
            var html = Wrap(@"
                <div id='parent' style='display:grid; width:200pt; grid-template-columns:100pt 100pt;'>
                    <div id='sub' style='grid-column:1 / 3; grid-row:1 / 3; display:grid; grid-template-columns:subgrid;'>
                        <div id='a' style='height:20pt;'></div>
                        <div id='b' style='height:20pt;'></div>
                    </div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(100, b.Location.X - a.Location.X, 1.0);
            Assert.Equal(a.Location.Y, b.Location.Y, 1.0);
        }

        [Fact]
        public async Task ColumnSubgrid_UnderSpaceBetween_InteriorLinesAlign()
        {
            // The parent distributes free space with justify-content:space-between (100pt between each 100pt
            // track in a 500pt grid → columns at 0/200/400). A subgrid spanning all three must reproduce those
            // exact line positions, not a raw-gap reconstruction — so its interior items land at 200 and 400.
            var html = Wrap(@"
                <div id='parent' style='display:grid; width:500pt; grid-template-columns:100pt 100pt 100pt; justify-content:space-between;'>
                    <div id='sub' style='grid-column:1 / 4; display:grid; grid-template-columns:subgrid;'>
                        <div id='a' style='height:10pt;'></div>
                        <div id='b' style='height:10pt;'></div>
                        <div id='c' style='height:10pt;'></div>
                    </div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            var c = FindById(root, "c")!;
            Assert.Equal(200, b.Location.X - a.Location.X, 1.0);
            Assert.Equal(200, c.Location.X - b.Location.X, 1.0);
        }

        [Fact]
        public async Task Subgrid_WithNoParentGrid_BehavesAsAutoGrid()
        {
            // A subgrid whose container is not a grid item has no tracks to adopt: it falls back to an ordinary
            // implicit auto grid (spec §9) rather than throwing.
            var html = Wrap(@"
                <div id='g' style='display:grid; width:200pt; grid-template-columns:subgrid;'>
                    <div id='a' style='height:10pt;'>a</div>
                    <div id='b' style='height:10pt;'>b</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            // One implicit column, row flow → the two items stack.
            Assert.Equal(a.Location.X, b.Location.X, 1.0);
            Assert.True(b.Location.Y > a.Location.Y);
        }

        [Fact]
        public async Task GridTemplateColumns_Var_ResolvesAndLaysOut()
        {
            // A var()-resolved grid-template-columns value resolves into the typed CssProperty<GridTemplate>
            // and the engine reads it — two 100pt columns.
            var html = Wrap(@"
                <div id='g' style='--cols:100pt 100pt; display:grid; width:200pt; grid-template-columns:var(--cols);'>
                    <div id='a' style='height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(100, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(100, b.ActualBoxSizingWidth, 1.0);
            Assert.Equal(100, b.Location.X - a.Location.X, 1.0);
        }

        // ─── Issue #265: sizing/placement gap fixes ──────────────────────────────

        [Fact]
        public async Task Gap4_CalcInsideMinmax_ResolvesFloor()
        {
            // minmax(calc(40pt + 20pt), 100pt): the calc()-resolved 60pt is the base, and §12.6 grows the
            // track to its 100pt growth limit before §12.7 hands what is left to the fr. This was
            // characterized at 60/240 while there was no maximize-tracks step.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:minmax(calc(40pt + 20pt), 100pt) 1fr;'>
                    <div id='a' style='height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(100, a.ActualBoxSizingWidth, 1.0);   // maximized to the minmax growth limit
            Assert.Equal(200, b.ActualBoxSizingWidth, 1.0);   // 1fr absorbs what is left after it
        }

        [Fact]
        public async Task Gap4_CalcBareAndInRepeatAndFitContent_ResolveTrackWidths()
        {
            // A bare calc() column, a repeat(2, calc()) pair, and a fit-content(calc()) column all resolve.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:500pt;
                     grid-template-columns:calc(30pt + 20pt) repeat(2, calc(25pt * 2)) fit-content(calc(60pt + 20pt)) 1fr;'>
                    <div id='a' style='height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                    <div id='c' style='height:10pt;'></div>
                    <div id='d' style='width:200pt; height:10pt;'></div>
                    <div id='e' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            var c = FindById(root, "c")!;
            var d = FindById(root, "d")!;
            var e = FindById(root, "e")!;
            Assert.Equal(50, a.ActualBoxSizingWidth, 1.0);        // calc(30pt + 20pt)
            Assert.Equal(50, b.Location.X - a.Location.X, 1.0);   // first repeat(2, calc(25pt*2)) track
            Assert.Equal(50, c.Location.X - b.Location.X, 1.0);   // second repeat track
            // d wants 200pt but fit-content(calc(60pt+20pt)) caps the track at 80pt (d overflows it), so the
            // following 1fr column (e) starts exactly 80pt after d.
            Assert.Equal(80, e.Location.X - d.Location.X, 1.5);
        }

        [Fact]
        public async Task Gap7_MinContentColumn_UsesMinContentNotMaxContent()
        {
            // The min-content column sizes to its longest word, not its whole (max-content) line — so a
            // multi-word item's min-content column is far narrower than its unwrapped width.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:400pt; grid-template-columns:min-content max-content;'>
                    <div id='a' style='font:12pt Arial;'>aaaa bb</div>
                    <div id='b' style='font:12pt Arial;'>aaaa bb</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;   // min-content: widest word "aaaa"
            var b = FindById(root, "b")!;   // max-content: the whole "aaaa bb" line
            Assert.True(a.ActualBoxSizingWidth < b.ActualBoxSizingWidth - 5,
                $"min-content ({a.ActualBoxSizingWidth}) should be narrower than max-content ({b.ActualBoxSizingWidth})");
        }

        [Fact]
        public async Task Gap7_MinmaxIntrinsicBreadths_UseMinAndMaxContent()
        {
            // minmax(min-content, max-content): the base is the min-content (longest word) and the growth
            // limit is the max-content (whole line), and §12.6 grows the track to that limit with the space
            // the 400pt container has to spare, before §12.7 hands the rest to the fr. This was
            // characterized at the min-content base while there was no maximize-tracks step.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:400pt;
                     grid-template-columns:minmax(min-content, max-content) 1fr;'>
                    <div id='a' style='font:12pt Arial;'>aaaa bb cc</div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var container = FindById(root, "container")!;

            // Grown to its max-content growth limit - the whole line - and no further: the fr beside it
            // still takes the rest, so the track is nowhere near the container's own width.
            Assert.True(a.ActualBoxSizingWidth > 45,
                $"minmax(min-content, max-content) should be maximized to its max-content growth limit, "
                + $"was {a.ActualBoxSizingWidth}");
            Assert.True(a.ActualBoxSizingWidth < container.ActualWidth / 2,
                $"the fr beside it should still have taken most of the 400pt, but the track is "
                + $"{a.ActualBoxSizingWidth}");
        }

        [Fact]
        public async Task Gap5_SpanningItemGrowsSpannedAutoColumns_NeitherCollapsesToZero()
        {
            // A single item spans two auto columns; each auto column would otherwise get nothing (only
            // single-span items contributed before). The item's content is now distributed across both, so
            // both columns are non-zero and the second item (in column 1) sits well past the container left.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:400pt; grid-template-columns:auto auto 1fr;'>
                    <div id='a' style='grid-column:1 / 3; width:120pt; height:10pt;'></div>
                    <div id='b' style='grid-row:2; grid-column:1; height:10pt;'></div>
                    <div id='c' style='grid-row:2; grid-column:2; height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var b = FindById(root, "b")!;   // in column 1 (index 0)
            var c = FindById(root, "c")!;   // in column 2 (index 1)
            // Column 1 got a real (non-zero) width, so column 2's item is offset from the container left.
            Assert.True(c.Location.X - container.ClientLeft > 40,
                $"spanned auto column 1 should be non-zero (col-2 item at {c.Location.X - container.ClientLeft}pt)");
            Assert.Equal(container.ClientLeft, b.Location.X, 1.0);
        }

        [Fact]
        public async Task Gap3_PercentageRow_IndefiniteHeight_ContentSizesInsteadOfCollapsing()
        {
            // With no definite container height, a percentage row behaves as auto (content-sized) rather than
            // collapsing to zero — so the item keeps its own content height and the grid is that tall.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:100pt; grid-template-columns:100pt; grid-template-rows:50%;'>
                    <div id='a' style='height:40pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            Assert.Equal(40, a.ActualBoxSizingHeight, 1.0);
            Assert.True(FindById(root, "container")!.ActualBoxSizingHeight >= 40 - 1,
                "the indefinite-height percentage row should content-size, not collapse to 0");
        }

        [Fact]
        public async Task Gap6_ExplicitLinePastExplicitGrid_GeneratesImplicitColumn_NoOverlap()
        {
            // grid-column:5 in a 3-column grid generates implicit columns 4 and 5 instead of clamping the
            // item into the last explicit column (which would overlap the auto-placed first item).
            var html = Wrap(@"
                <div id='container' style='display:grid; width:500pt; grid-template-columns:repeat(3, 100pt); grid-auto-columns:100pt;'>
                    <div id='a' style='height:10pt;'></div>
                    <div id='b' style='grid-column:5; height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;   // auto-placed into column 1 (index 0)
            var b = FindById(root, "b")!;   // explicit column 5 (index 4) → an implicit track
            Assert.Equal(container.ClientLeft, a.Location.X, 1.0);
            Assert.Equal(container.ClientLeft + 400, b.Location.X, 1.5);   // 4 tracks of 100pt to the left
            Assert.True(b.Location.X - a.Location.X > 100, "the two items must not overlap");
        }

        [Fact]
        public async Task Gap1_AlignItemsBaseline_AlignsFirstBaselinesAcrossRow()
        {
            // Two items in the same row with different font sizes and align-items:baseline: the smaller-font
            // item is pushed down so its text baseline lines up with the larger-font item's baseline (its
            // top edge sits below the taller item's top). Without baseline it would be top-aligned.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:400pt; align-items:baseline;
                     grid-template-columns:1fr 1fr;'>
                    <div id='big' style='font:36pt Arial;'>Ag</div>
                    <div id='small' style='font:12pt Arial;'>Ag</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var big = FindById(root, "big")!;
            var small = FindById(root, "small")!;
            // The smaller item is shifted down (its baseline is lower from its own top), so its top edge is
            // below the big item's top edge — proving baselines were aligned rather than tops.
            Assert.True(small.Location.Y > big.Location.Y + 3,
                $"small item should be shifted down for baseline alignment (big.Y={big.Location.Y}, small.Y={small.Location.Y})");
        }

        [Fact]
        public async Task Gap1_DefaultAlignment_NoBaselineShift()
        {
            // The same two items without align-items:baseline are top-aligned (stretch default) — the small
            // item is NOT shifted down, guarding against an unconditional baseline shift.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:400pt; grid-template-columns:1fr 1fr;'>
                    <div id='big' style='font:36pt Arial;'>Ag</div>
                    <div id='small' style='font:12pt Arial;'>Ag</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var big = FindById(root, "big")!;
            var small = FindById(root, "small")!;
            Assert.Equal(big.Location.Y, small.Location.Y, 1.0);
        }

        [Fact]
        public async Task Gap1_AlignItemsBaseline_GrowsTheRowToFitTheBaselineGroupsFullExtent()
        {
            // Regression for issue #280: AlignRowBaselines shifts a baseline-aligned item down within
            // its already-sized row, but the row itself has to grow to the group's max-ascent +
            // max-descent (CSS Box Alignment 3 §9.3) first, or an item whose descent is disproportionate
            // to its own natural height overflows the row after the shift.
            //
            // 'a' has a large padding-bottom (large descent, ordinary ascent) and 'b' has a large
            // padding-top (large ascent, ordinary descent) - the same two items' natural heights (64pt
            // each) individually already fit their own ascent+descent, but max-ascent (from 'b') +
            // max-descent (from 'a') exceeds either one alone, so only a row that actually grew can hold
            // 'a' after it shifts down to share 'b's baseline.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:400pt; align-items:baseline;
                     grid-template-columns:1fr 1fr;'>
                    <div id='a' style='font:20pt Arial; padding-bottom:40pt;'>Ag</div>
                    <div id='b' style='font:20pt Arial; padding-top:40pt;'>Ag</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;

            // Neither item's own bottom edge may fall past the row/container the grid sized for them.
            Assert.True(a.ActualBottom <= container.ActualBottom + 0.5,
                $"'a' (bottom={a.ActualBottom}) overflows the container (bottom={container.ActualBottom})");
            Assert.True(b.ActualBottom <= container.ActualBottom + 0.5,
                $"'b' (bottom={b.ActualBottom}) overflows the container (bottom={container.ActualBottom})");
            // 'a' was actually shifted down to share 'b's baseline, not left where it started.
            Assert.True(a.Location.Y > container.ClientTop + 0.5,
                $"'a' (Y={a.Location.Y}) should have shifted down from the row top ({container.ClientTop})");
        }

        // ─── §12.8 Stretch auto Tracks, row axis ─────────────────────────────────

        [Theory]
        [InlineData("", 200)]                                 // align-content: normal stretches
        [InlineData("align-content:stretch;", 200)]
        [InlineData("align-content:start;", 15)]              // a non-stretch distribution leaves the row alone
        public async Task AutoRow_StretchesToDefiniteHeight_OnlyForNormalOrStretch(string alignContent, double expected)
        {
            var html = Wrap($@"
                <div id='container' style='display:grid; width:300pt; height:200pt; grid-template-columns:100pt; {alignContent}'>
                    <div id='a'>zz</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            Assert.Equal(100, a.ActualBoxSizingWidth, 1.0);
            Assert.Equal(expected, a.ActualBoxSizingHeight, 4.0);
        }

        [Fact]
        public async Task AutoRows_ShareFreeSpaceEqually_AfterFixedRowAndGap()
        {
            // Used: 40 (fixed) + 2 * 10 (content) + 2 * 10 (gaps) = 80, leaving 120 of free space, so each
            // auto row grows by 60 to 70pt: row tops at 0, 50 and 130.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; height:200pt; gap:10pt; grid-template-rows:40pt auto auto;'>
                    <div id='f' style='height:40pt'></div>
                    <div id='a' style='height:10pt'></div>
                    <div id='b' style='height:10pt'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var top = FindById(root, "container")!.Location.Y;
            Assert.Equal(50, FindById(root, "a")!.Location.Y - top, 1.0);
            Assert.Equal(130, FindById(root, "b")!.Location.Y - top, 1.0);
        }

        [Fact]
        public async Task AutoRow_NextToFlexRow_IsNotStretched()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; height:200pt; grid-template-rows:auto 1fr;'>
                    <div id='a'>zz</div>
                    <div id='b'>zz</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            Assert.True(a.ActualBoxSizingHeight < 30, $"auto row must stay content-sized, was {a.ActualBoxSizingHeight}");
        }

        [Fact]
        public async Task AutoRow_StretchedItem_FillsTheStretchedRow_AndCenteredItemIsCentered()
        {
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; height:200pt; grid-template-columns:100pt 100pt;'>
                    <div id='s'>zz</div>
                    <div id='c' style='align-self:center; height:20pt'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var c = FindById(root, "c")!;
            Assert.Equal(90, c.Location.Y - container.Location.Y, 1.0);
        }

        // ─── A grid container as a flex item is sized from its tracks (max-content) ──

        [Theory]
        [InlineData("display:grid")]
        [InlineData("display:inline-grid")]
        public async Task GridFlexItem_UsesSumOfFixedTracks_NotTheFlexContainerWidth(string display)
        {
            var html = Wrap($@"
                <div style='display:flex; width:300pt'>
                    <div id='g' style='{display}; grid-template-columns:50pt 50pt'><span>aa</span><span>bb</span></div>
                    <span id='z'>zz</span>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var g = FindById(root, "g")!;
            var z = FindById(root, "z")!;
            Assert.Equal(100, g.ActualBoxSizingWidth, 1.0);
            Assert.True(z.Location.X < g.Location.X + 100 + 30, $"zz must follow the grid, was at {z.Location.X}");
        }

        [Fact]
        public async Task GridFlexItem_IncludesGaps_AndTreatsPercentageTrackAsAuto()
        {
            var html = Wrap(@"
                <div style='display:flex; width:300pt'>
                    <div id='g' style='display:grid; grid-template-columns:40pt 50%; column-gap:10pt'>
                        <div style='width:30pt'>a</div><div style='width:20pt'>b</div>
                    </div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            // 40 + 10 gap + 20 (percentage track behaves as auto: the item's 20pt).
            Assert.Equal(70, FindById(root, "g")!.ActualBoxSizingWidth, 1.0);
        }

        [Fact]
        public async Task GridFlexItem_WithFrColumns_IsContentSized_AndKeepsItsMinContentWhenTheRowOverflows()
        {
            var fits = Wrap(@"
                <div style='display:flex; width:300pt'>
                    <div id='g' style='display:grid; grid-template-columns:1fr 1fr'>
                        <div style='width:30pt'>a</div><div style='width:20pt'>b</div>
                    </div>
                </div>");
            var (root, _) = await BuildAndLayout(fits);
            // Each 1fr track takes the larger contribution (30pt), so 60pt wide, not the 300pt container.
            Assert.Equal(60, FindById(root, "g")!.ActualBoxSizingWidth, 1.0);

            var overflows = Wrap(@"
                <div style='display:flex; width:40pt'>
                    <div id='g' style='display:grid; grid-template-columns:50pt 50pt'><div>a</div><div>b</div></div>
                </div>");
            (root, _) = await BuildAndLayout(overflows);
            // flex-shrink cannot take the item below its automatic minimum size (css-flexbox-1 §4.5), which
            // for two fixed 50pt tracks is their 100pt sum.
            Assert.Equal(100, FindById(root, "g")!.ActualBoxSizingWidth, 1.0);
        }

        // ─── Helpers ─────────────────────────────────────────────────────────────

        // ─── §12.6 Maximize Tracks: a track grows toward its limit with the space that is there ──

        // An `auto` track is minmax(auto, auto): its base is the items' minimum contribution and its
        // growth limit their max-content contribution (CSS Grid §12.4). Seeding the base at max-content
        // instead is the same answer whenever the space is available and an overflowing track when it is
        // not - a grid narrower than its own content painted outside itself.
        [Fact]
        public async Task AutoTrack_NarrowerThanItsMaxContent_StopsAtTheContainer()
        {
            var html = Wrap(
                "<div id='container' style='display:grid; width:105pt'>"
                + "<p class='item'>block one alpha beta gamma delta</p></div>");

            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var item = FindAllByClass(root, "item")[0];

            Assert.Equal(105, container.ActualWidth, 1);
            Assert.Equal(container.ActualWidth, item.ActualWidth, 1);
        }

        // The other side of the same rule, and the one every existing fixture exercises: with room to
        // spare the track still reaches its max-content contribution and then stretches to the container.
        [Fact]
        public async Task AutoTrack_WithRoomToSpare_StillReachesTheContainer()
        {
            var html = Wrap(
                "<div id='container' style='display:grid; width:440pt'>"
                + "<p class='item'>block one alpha beta gamma delta</p></div>");

            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var item = FindAllByClass(root, "item")[0];

            Assert.Equal(440, container.ActualWidth, 1);
            Assert.Equal(container.ActualWidth, item.ActualWidth, 1);
        }

        // Two `auto` tracks in a container too narrow for both max-contents share what there is rather
        // than each taking its own max-content and overflowing together.
        [Fact]
        public async Task TwoAutoTracks_TooNarrowForBoth_ShareTheContainerWithoutOverflowing()
        {
            var html = Wrap(
                "<div id='container' style='display:grid; grid-template-columns:auto auto; "
                + "column-gap:10pt; width:160pt'>"
                + "<p class='item'>alpha beta gamma delta epsilon</p>"
                + "<p class='item'>zeta eta theta iota kappa</p></div>");

            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var items = FindAllByClass(root, "item");

            Assert.Equal(2, items.Count);
            Assert.All(items, item =>
                Assert.True(item.ActualRight <= container.ActualRight + 0.5,
                    $"item ends at {item.ActualRight:F1}, past the container's {container.ActualRight:F1}"));

            // And they fill it: the space is shared, not abandoned.
            Assert.Equal(160, items[1].ActualRight - items[0].Location.X, 1);
        }

        // §12.6 redistributes rather than handing out one equal share: a track that reaches its growth
        // limit early leaves room the other can still use, which is the difference between filling the
        // container and leaving a gap in the middle of it.
        [Fact]
        public async Task ATrackThatReachesItsLimit_LeavesItsRemainderToTheOther()
        {
            var html = Wrap(
                "<div id='container' style='display:grid; grid-template-columns:auto auto; "
                + "column-gap:0; width:400pt'>"
                + "<p class='item'>hi</p>"
                + "<p class='item'>alpha beta gamma delta epsilon zeta eta theta</p></div>");

            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var items = FindAllByClass(root, "item");

            Assert.Equal(container.ActualRight, items[1].ActualRight, 1);
            Assert.True(items[1].ActualWidth > items[0].ActualWidth,
                "the wider content's track should have taken the larger share");
        }

        // ─── box-sizing:border-box grid-item stretch (issue #811) ───────────────

        [Fact]
        public async Task StretchedBorderBoxItem_WithPadding_FillsItsTrack_GapStaysExact()
        {
            // The #811 repro shape: 1fr columns, a px-unit `gap` shorthand, border-box items with
            // real padding. Before the fix, each item rendered padding+border narrower than its track,
            // exposing container background around it - which read as a far-oversized gap.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:repeat(3, 1fr); gap:1px;'>
                    <div class='item' style='box-sizing:border-box; padding:10pt 14pt;'>A</div>
                    <div class='item' style='box-sizing:border-box; padding:10pt 14pt;'>B</div>
                    <div class='item' style='box-sizing:border-box; padding:10pt 14pt;'>C</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var items = FindAllByClass(root, "item");
            Assert.Equal(3, items.Count);

            const double gapPt = 0.75; // 1px -> pt
            var expectedTrack = (300.0 - 2 * gapPt) / 3;
            foreach (var item in items)
                Assert.Equal(expectedTrack, item.ActualBoxSizingWidth, 1.0);
            Assert.Equal(gapPt, items[1].Location.X - items[0].ActualRight, 0.5);
            Assert.Equal(gapPt, items[2].Location.X - items[1].ActualRight, 0.5);
        }

        [Fact]
        public async Task GapShorthand_PxUnit_ConvertsToExactPoints()
        {
            // No existing test used the `gap` shorthand or a px unit (all used `column-gap:<N>pt`
            // longhand) - close that coverage gap independent of the box-sizing angle above.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:203pt; grid-template-columns:100pt 100pt; gap:4px;'>
                    <div id='a' style='height:10pt;'></div>
                    <div id='b' style='height:10pt;'></div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var a = FindById(root, "a")!;
            var b = FindById(root, "b")!;
            Assert.Equal(3, b.Location.X - a.ActualRight, 0.5); // 4px -> 3pt
        }

        [Fact]
        public async Task StretchedBorderBoxItem_AutoWidthContainer_GapStaysExact()
        {
            // The exact real-world shape from #811: no explicit container width (fills its containing
            // block), 1fr columns, border-box padded items.
            var html = Wrap(@"
                <div id='container' style='display:grid; grid-template-columns:repeat(3, 1fr); gap:1px;'>
                    <div class='item' style='box-sizing:border-box; padding:10pt 14pt;'>A</div>
                    <div class='item' style='box-sizing:border-box; padding:10pt 14pt;'>B</div>
                    <div class='item' style='box-sizing:border-box; padding:10pt 14pt;'>C</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var container = FindById(root, "container")!;
            var items = FindAllByClass(root, "item");
            Assert.Equal(3, items.Count);

            const double gapPt = 0.75; // 1px -> pt
            var expectedTrack = (container.ActualBoxSizingWidth - 2 * gapPt) / 3;
            foreach (var item in items)
                Assert.Equal(expectedTrack, item.ActualBoxSizingWidth, 1.0);
            Assert.Equal(gapPt, items[1].Location.X - items[0].ActualRight, 0.5);
            Assert.Equal(gapPt, items[2].Location.X - items[1].ActualRight, 0.5);
        }

        [Fact]
        public async Task StretchedBorderBoxItem_WithPadding_FillsRowHeight()
        {
            // Row-axis analog: a border-box item with padding, stretched (default align-items) to fill
            // an auto row whose height is driven by a taller sibling. This is the one new test in this
            // group that runs against a real page grid (the harness's default), so it also exercises
            // ItemContentCommit.CommitLayout's own final-pass copy of the box-sizing bug - which
            // silently re-shrinks a border-box item's height back down after PlaceItemInCell has
            // already stretched it correctly, on every real (non-measurement) layout pass.
            var html = Wrap(@"
                <div id='container' style='display:grid; width:200pt; grid-template-columns:100pt 100pt;'>
                    <div id='tall' style='height:80pt;'>Tall</div>
                    <div id='short' style='box-sizing:border-box; padding:10pt;'>Short</div>
                </div>");
            var (root, _) = await BuildAndLayout(html);
            var tall = FindById(root, "tall")!;
            var shortBox = FindById(root, "short")!;
            Assert.Equal(tall.ActualBoxSizingHeight, shortBox.ActualBoxSizingHeight, 1.0);
        }

        [Fact]
        public async Task JustifySelfStart_BorderBoxItem_SameOuterWidthAsContentBox()
        {
            // The fit-content (non-stretch) auto-width branch clamps/measures in a mix of content- and
            // outer-space (GetFitContentWidth's own result already folds the item's padding/border in);
            // regardless of that, box-sizing must not change the item's rendered OUTER size here - a
            // border-box item with the same content/padding/border as a content-box one should shrink to
            // the exact same footprint (box-sizing only changes what an explicit `width` declaration
            // means, never how shrink-to-fit sizing renders).
            var htmlContent = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:300pt;'>
                    <div id='a' style='box-sizing:content-box; justify-self:start; padding:20pt; border:2pt solid black;'>Hi</div>
                </div>");
            var htmlBorder = Wrap(@"
                <div id='container' style='display:grid; width:300pt; grid-template-columns:300pt;'>
                    <div id='a' style='box-sizing:border-box; justify-self:start; padding:20pt; border:2pt solid black;'>Hi</div>
                </div>");
            var (rootContent, _) = await BuildAndLayout(htmlContent);
            var (rootBorder, _) = await BuildAndLayout(htmlBorder);
            var aContent = FindById(rootContent, "a")!;
            var aBorder = FindById(rootBorder, "a")!;
            Assert.Equal(aContent.ActualBoxSizingWidth, aBorder.ActualBoxSizingWidth, 0.01);
        }

        private static string Wrap(string body) =>
            $"<!DOCTYPE html><html><head></head><body>{body}</body></html>";

        private async Task<CssBox> FindByTagAsync(string fragment, string tag)
        {
            var (root, _) = await BuildAndLayout(Wrap(fragment));
            return FindByTag(root, tag)!;
        }

        private static async Task<(CssBox root, HtmlContainerInt container)> BuildAndLayout(string html)
        {
            var renderContext = new HtmlRenderContext();
            renderContext.PixelsPerPoint = 1.0;
            var container = new HtmlContainerInt(renderContext);
            await container.SetHtml(html, null);

            var size = new Size(595, 842);
            container.PageSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            container.MaxSize  = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);

            using var graphics = PdfCanvas.CreateMeasuring(renderContext, size);
            await container.PerformLayout(graphics);

            Assert.NotNull(container.Root);
            return (container.Root!, container);
        }

        private static CssBox? FindByTag(CssBox box, string tag)
        {
            if (box.HtmlTag?.Name.Equals(tag, System.StringComparison.OrdinalIgnoreCase) == true)
                return box;
            foreach (var child in box.Boxes)
            {
                var found = FindByTag(child, tag);
                if (found != null) return found;
            }
            return null;
        }

        private static CssBox? FindById(CssBox box, string id)
        {
            var val = box.HtmlTag?.TryGetAttribute("id", "");
            if (val != null && val.Equals(id, System.StringComparison.OrdinalIgnoreCase))
                return box;
            foreach (var child in box.Boxes)
            {
                var found = FindById(child, id);
                if (found != null) return found;
            }
            return null;
        }

        private static List<CssBox> FindAllByClass(CssBox box, string className)
        {
            var results = new List<CssBox>();
            FindAllByClassRecursive(box, className, results);
            return results;
        }

        private static void FindAllByClassRecursive(CssBox box, string className, List<CssBox> results)
        {
            var val = box.HtmlTag?.TryGetAttribute("class", "");
            if (val != null && val.Split(' ').Contains(className, System.StringComparer.OrdinalIgnoreCase))
                results.Add(box);
            foreach (var child in box.Boxes)
                FindAllByClassRecursive(child, className, results);
        }
    }
}
