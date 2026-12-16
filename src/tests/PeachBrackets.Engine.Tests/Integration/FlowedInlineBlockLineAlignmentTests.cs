using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// An inline-block flowed into its parent's line (an empty one, which has no line boxes of its own)
    /// is still an atomic inline, aligned at its margin-box width with the rest of the line
    /// (css-text-3 §6.1). It used to be left out of the line's measure, so a right-aligned line ending in
    /// one pushed it past the container's right edge (issue #2565).
    /// </summary>
    public class FlowedInlineBlockLineAlignmentTests
    {
        private const string Box = "<span id='ib' style='display:inline-block;width:60pt;height:10pt'></span>";

        private static async Task<(CssBox Container, CssLineBox Line, CssBox InlineBlock)> LayOutAsync(string align, string content)
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<div id='d' style='width:300pt;font-size:12pt;text-align:{align}'>{content}</div>"));

            var d = LayoutHarness.FindById(root, "d")!;
            var ib = LayoutHarness.FindById(root, "ib")!;
            return (d, Assert.Single(d.LineBoxes), ib);
        }

        private static CssRect Word(CssLineBox line, string text) => line.Words.Single(w => w.Text == text);

        [Theory]
        [InlineData("")]
        [InlineData("width:40pt;height:10pt")]
        public async Task Rtl_TrailingInlineBlock_LeavesTheTextAtTheRightEdge(string boxStyle)
        {
            // Bidi reordering does not move an inline-block flowed into the line, so counting it on a right-to-left
            // line pushed the text left by the box and the space before it; browsers keep the text at the right edge.
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                "<div id='d' dir='rtl' style='width:300pt;font-size:12pt'>אבג דהו " +
                $"<span style='display:inline-block;{boxStyle}'></span></div>"));

            var d = LayoutHarness.FindById(root, "d")!;
            var line = Assert.Single(d.LineBoxes);
            Assert.Equal(d.ClientRight, line.Words.Where(w => !w.IsSpaces).Max(w => w.Right), 1);
        }

        [Theory]
        [InlineData("", "")]
        [InlineData("", "AB<br>")]
        [InlineData("text-align:center", "")]
        public async Task Rtl_AnInlineBlockAloneOnItsLine_IsAligned(string alignStyle, string before)
        {
            // With no text on the line there is nothing for bidi to reorder the box against, so it is aligned like
            // any content: at the right edge by default (start), centered under text-align: center.
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<div id='d' style='width:300pt;direction:rtl;font-size:12pt;{alignStyle}'>{before}" +
                "<span id='ib' style='display:inline-block;width:40pt;height:12pt'></span></div>"));

            var d = LayoutHarness.FindById(root, "d")!;
            var ib = LayoutHarness.FindById(root, "ib")!;
            var rect = d.LineBoxes.Single(l => l.Rectangles.ContainsKey(ib)).Rectangles[ib];
            Assert.Equal(40, rect.Width, 1);
            if (alignStyle.Length == 0)
                Assert.Equal(d.ClientRight, rect.Right, 1);
            else
                Assert.Equal(rect.Left - d.ClientLeft, d.ClientRight - rect.Right, 1);
        }

        [Theory]
        [InlineData("direction:rtl", 1)]
        [InlineData("direction:rtl", 2)]
        [InlineData("text-align:right", 1)]
        [InlineData("text-align:right", 2)]
        public async Task InlineBlocksAlignedToTheEnd_StopAtARightFloat(string alignStyle, int boxes)
        {
            // A right float beside the line pulls in the edge the line is aligned to (css-text-3 §6.1), as it does for text: the boxes end at the
            // float's left edge instead of being drawn under it.
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<div id='d' style='width:300pt;height:60pt;font-size:12pt;{alignStyle}'>" +
                "<div style='float:right;width:50pt;height:40pt'></div>" +
                string.Concat(Enumerable.Range(0, boxes).Select(i => $"<span id='b{i}' style='display:inline-block;width:40pt;height:20pt'></span>")) +
                "</div>"));

            var d = LayoutHarness.FindById(root, "d")!;
            var rects = Enumerable.Range(0, boxes)
                .Select(i => LayoutHarness.FindById(root, $"b{i}")!)
                .Select(b => d.LineBoxes.Single(l => l.Rectangles.ContainsKey(b)).Rectangles[b])
                .ToList();

            Assert.Equal(d.ClientRight - 50, rects.Max(r => r.Right), 1);
            Assert.Equal(d.ClientRight - 50 - 40 * boxes, rects.Min(r => r.Left), 1);
        }

        [Fact]
        public async Task RightAligned_TrailingEmptyInlineBlock_EndsAtTheContentEdge()
        {
            var (d, line, ib) = await LayOutAsync("right", $"AB{Box}");

            var rect = line.Rectangles[ib];
            Assert.Equal(d.ClientRight, rect.Right, 1);
            Assert.Equal(rect.Left, Word(line, "AB").Right, 1);
        }

        [Fact]
        public async Task Centered_TrailingEmptyInlineBlock_IsCenteredWithTheText()
        {
            var (d, line, ib) = await LayOutAsync("center", $"AB{Box}");

            var rect = line.Rectangles[ib];
            var leftGap = Word(line, "AB").Left - d.ClientLeft;
            var rightGap = d.ClientRight - rect.Right;
            Assert.Equal(leftGap, rightGap, 1);
        }

        [Theory]
        [InlineData("right")]
        [InlineData("center")]
        public async Task AnEmptyInlineBlockAloneOnItsLine_IsAligned(string align)
        {
            var (d, line, ib) = await LayOutAsync(align, Box);

            var rect = line.Rectangles[ib];
            if (align == "right")
                Assert.Equal(d.ClientRight, rect.Right, 1);
            else
                Assert.Equal(rect.Left - d.ClientLeft, d.ClientRight - rect.Right, 1);
        }

        [Fact]
        public async Task RightAligned_InlineBlockInTheMiddle_IsUnchanged()
        {
            var (d, line, ib) = await LayOutAsync("right", $"AB{Box}CD");

            var cd = Word(line, "CD");
            Assert.Equal(d.ClientRight, cd.Right, 1);
            Assert.Equal(cd.Left, line.Rectangles[ib].Right, 1);
        }

        [Fact]
        public async Task LeftAligned_TrailingEmptyInlineBlock_StaysAtTheStart()
        {
            var (d, line, _) = await LayOutAsync("left", $"AB{Box}");

            Assert.Equal(d.ClientLeft, Word(line, "AB").Left, 1);
        }

        [Theory]
        [InlineData("span", "right")]
        [InlineData("span", "center")]
        [InlineData("div", "right")]
        public async Task AnInlineBlocksOwnTextAlign_AlignsItsTextWithinTheBox(string element, string align)
        {
            // Issue #2564, fixed by laying such a box out on lines of its own; the report's span cases.
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<div><{element} id='ib' style='display:inline-block;width:200pt;font-size:12pt;text-align:{align}'>Word</{element}></div>"));

            var ib = LayoutHarness.FindById(root, "ib")!;
            var word = LayoutHarness.Descendants(ib).Prepend(ib).SelectMany(b => b.Words).Single(w => w.Text == "Word");

            if (align == "right")
                Assert.Equal(ib.ClientRight, word.Right, 1);
            else
                Assert.Equal(word.Left - ib.ClientLeft, ib.ClientRight - word.Right, 1);
        }
    }
}
