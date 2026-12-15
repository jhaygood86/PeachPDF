using PeachPDF.Tests.TestSupport;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// An overflowing line is start-aligned whatever <c>text-align</c> says
    /// (<see href="https://www.w3.org/TR/css-text-3/#text-align-property">css-text-3 §6.1</see>): it spills past the end edge
    /// only. Under <c>direction: rtl</c> the start edge is the right one, so an overflowing line is flush right and spills
    /// past the left edge under any alignment; under <c>ltr</c> it stays flush left and spills past the right edge
    /// (issue #2549). A line that fits is aligned as declared.
    /// </summary>
    public class RtlOverflowAlignmentTests
    {
        [Fact]
        public async Task RtlNowrapLine_WiderThanContainer_StaysFlushRight_SpillsPastLeftEdge()
        {
            // A single unbroken Hebrew run (no spaces) - one CssRectWord, so there is exactly one line
            // and one word to reason about, and one far wider than the 50pt container at 18pt.
            var (root, _) = await LayoutHarness.LayoutAsync(
                LayoutHarness.Wrap(
                    "<div id='d' dir='rtl' style='margin:0;width:50pt;white-space:nowrap;direction:rtl;font-size:18pt'>" +
                    "אאאאאאאאאאאאאאאאאאאאאאאאאאאאאא</div>"));

            var d = LayoutHarness.FindById(root, "d")!;
            Assert.Single(d.LineBoxes);
            var word = Assert.Single(d.LineBoxes[0].Words);

            Assert.True(word.Width > d.ClientRight - d.ClientLeft,
                "fixture must actually overflow the container for this test to be meaningful");

            // Flush-right: the word's own right edge lands on the box's target right edge.
            Assert.Equal(d.ClientRight, word.Right, 1);

            // Spills left: with the pre-fix one-directional guard, word.Left stayed at d.ClientLeft
            // (natural, always-left-to-right flow start) instead of being shifted negative.
            Assert.True(word.Left < d.ClientLeft,
                $"expected the overflowing RTL line to spill past the left edge (word.Left={word.Left:F2} " +
                $"should be < ClientLeft={d.ClientLeft:F2}) - it stayed flush-left instead");
        }

        [Fact]
        public async Task LtrTextAlignRight_NowrapLine_WiderThanContainer_IsStartAligned_SpillsPastRightEdge()
        {
            // css-text-3 §6.1: an overflowing line is start-aligned whatever text-align says, and spills
            // past the end edge. For LTR the start edge is the left one, so text-align:right leaves the
            // line where the flow put it. This test used to assert the opposite (flush right, spilling
            // left), which cut the line's beginning off under overflow:hidden and kept
            // text-overflow:ellipsis from ever showing (issue #2549). Chromium start-aligns it.
            var (root, _) = await LayoutHarness.LayoutAsync(
                LayoutHarness.Wrap(
                    "<div id='d' style='margin:0;width:50pt;white-space:nowrap;text-align:right;font-size:18pt'>" +
                    "abcdefghijklmnopqrstuvwxyz</div>"));

            var d = LayoutHarness.FindById(root, "d")!;
            Assert.Single(d.LineBoxes);
            var word = Assert.Single(d.LineBoxes[0].Words);

            Assert.True(word.Width > d.ClientRight - d.ClientLeft,
                "fixture must actually overflow the container for this test to be meaningful");

            Assert.Equal(d.ClientLeft, word.Left, 1);
            Assert.True(word.Right > d.ClientRight,
                $"expected the overflowing right-aligned line to spill past the right edge (word.Right={word.Right:F2} " +
                $"should be > ClientRight={d.ClientRight:F2})");
        }

        [Fact]
        public async Task LtrTextAlignRight_LineThatFits_StillFlushesRight()
        {
            var (root, _) = await LayoutHarness.LayoutAsync(
                LayoutHarness.Wrap(
                    "<div id='d' style='margin:0;width:200pt;white-space:nowrap;text-align:right;font-size:18pt'>" +
                    "abcdef</div>"));

            var d = LayoutHarness.FindById(root, "d")!;
            var word = Assert.Single(Assert.Single(d.LineBoxes).Words);

            Assert.Equal(d.ClientRight, word.Right, 1);
        }

        [Fact]
        public async Task RtlTextAlignCenter_NowrapLine_WiderThanContainer_IsStartAligned_SpillsPastLeftEdge()
        {
            // Under RTL the start edge is the physical right one, so an overflowing centered line is
            // flushed right rather than centered across both edges (issue #2549).
            var (root, _) = await LayoutHarness.LayoutAsync(
                LayoutHarness.Wrap(
                    "<div id='d' dir='rtl' style='margin:0;width:50pt;white-space:nowrap;direction:rtl;text-align:center;font-size:18pt'>" +
                    "אאאאאאאאאאאאאאאאאאאאאאאאאאאאאא</div>"));

            var d = LayoutHarness.FindById(root, "d")!;
            var word = Assert.Single(Assert.Single(d.LineBoxes).Words);

            Assert.True(word.Width > d.ClientRight - d.ClientLeft,
                "fixture must actually overflow the container for this test to be meaningful");

            Assert.Equal(d.ClientRight, word.Right, 1);
            Assert.True(word.Left < d.ClientLeft);
        }

        [Theory]
        [InlineData("אאאאאאאאאאאאאאאאאאאאאאאאאאאאאא", true)]
        [InlineData("אאא", false)]
        public async Task RtlTextAlignLeft_IsStartAlignedOnlyWhenTheLineOverflows(string text, bool overflows)
        {
            // text-align: left under RTL: a line that fits is flush left as declared; one wider than its box is
            // start-aligned (flush right) and spills past the left edge (css-text-3 §6.1, issue #2549).
            var (root, _) = await LayoutHarness.LayoutAsync(
                LayoutHarness.Wrap(
                    "<div id='d' dir='rtl' style='margin:0;width:50pt;white-space:nowrap;direction:rtl;text-align:left;font-size:18pt'>" +
                    text + "</div>"));

            var d = LayoutHarness.FindById(root, "d")!;
            var word = Assert.Single(Assert.Single(d.LineBoxes).Words);
            Assert.Equal(overflows, word.Width > d.ClientRight - d.ClientLeft);

            if (overflows)
            {
                Assert.Equal(d.ClientRight, word.Right, 1);
                Assert.True(word.Left < d.ClientLeft);
            }
            else
            {
                Assert.Equal(d.ClientLeft, word.Left, 1);
            }
        }
    }
}
