using PeachDrawing.Core;
using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration;

/// <summary>
/// An empty inline element still generates an inline box, with its padding, border and background (CSS 2.1 §10.8, Appendix E): its padding
/// was reserved on the line, but no word derived a rectangle for it, so its border and background were never painted (issue #2566). The
/// line now states one for it, along the line where its padding was reserved and across it where its content area would sit, which is
/// where the same span holding a character is drawn.
/// </summary>
public class EmptyInlineDecorationTests
{
    private const string Blank = "border-bottom:2pt solid black;padding-left:40pt";

    // The font is pinned so the measurements are the same on every platform.
    private static async Task<CssBox> LayoutAsync(string body)
    {
        var html = LayoutHarness.Wrap(
            $"<style>{BundledFonts.FontFaceRule(BundledFonts.Ttf, "EmptyInlineFont", "font/truetype")}</style>" +
            $"<div style='font-family:EmptyInlineFont;font-size:20pt;width:300pt'>{body}</div>");
        var (root, _) = await LayoutHarness.LayoutAsync(html, pageHeight: 600);
        return root;
    }

    private static Rect RectOf(CssBox root, string id) => Assert.Single(LayoutHarness.FindById(root, id)!.Rectangles.Values);

    private static CssRect WordOf(CssBox root, string paragraphId, string text) =>
        LayoutHarness.FindById(root, paragraphId)!.LineBoxes[0].Words.Single(word => word.Text == text);

    [Fact]
    public async Task AnEmptySpanBetweenTwoWords_IsDrawnWhereItsPaddingWasReserved_AtTheHeightOfOneHoldingACharacter()
    {
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0'>A<span id='e' style='{Blank}'></span>B</p>" +
            $"<p style='margin:0'>A<span id='x' style='{Blank}'>x</span>B</p>");

        var empty = RectOf(root, "e");
        var holding = RectOf(root, "x");

        Assert.Equal(WordOf(root, "p", "A").Right, empty.Left, 3);
        Assert.Equal(40, empty.Width, 3);
        Assert.Equal(WordOf(root, "p", "B").Left, empty.Right, 3);

        // The second paragraph is one line lower; across the line the two sit the same.
        var lineOffset = LayoutHarness.FindById(root, "x")!.ParentBox!.LineBoxes[0].BaselineY!.Value
                         - LayoutHarness.FindById(root, "p")!.LineBoxes[0].BaselineY!.Value;
        Assert.Equal(holding.Top - lineOffset, empty.Top, 3);
        Assert.Equal(holding.Bottom - lineOffset, empty.Bottom, 3);
    }

    [Fact]
    public async Task AnEmptySpanWithOnlyABackground_GetsARectangle()
    {
        var root = await LayoutAsync("<p style='margin:0'>A<span id='e' style='background:yellow;padding-left:40pt'></span>B</p>");

        Assert.Equal(40, RectOf(root, "e").Width, 3);
    }

    [Fact]
    public async Task ASpanHoldingOnlyASpace_ReachesOverTheSpace()
    {
        var root = await LayoutAsync($"<p id='p' style='margin:0'>A<span id='e' style='{Blank}'> </span>B</p>");

        var rect = RectOf(root, "e");
        Assert.Equal(WordOf(root, "p", "A").Right, rect.Left, 3);
        Assert.True(rect.Width > 40.5, $"width {rect.Width}");
        Assert.Equal(WordOf(root, "p", "B").Left, rect.Right, 3);
    }

    [Fact]
    public async Task AnEmptySpanAfterASpace_IsDrawnAfterTheSpace()
    {
        var root = await LayoutAsync($"<p id='p' style='margin:0'>A <span id='e' style='{Blank}'></span>B</p>");

        var rect = RectOf(root, "e");
        Assert.True(rect.Left > WordOf(root, "p", "A").Right + 1, $"left {rect.Left}");
        Assert.Equal(WordOf(root, "p", "B").Left, rect.Right, 3);
    }

    [Fact]
    public async Task AnEmptySpanAloneOnACentredLine_IsCentred()
    {
        var root = await LayoutAsync($"<p id='p' style='margin:0;text-align:center'><span id='e' style='{Blank}'></span></p>");

        var p = LayoutHarness.FindById(root, "p")!;
        var rect = RectOf(root, "e");
        Assert.Equal(p.ClientLeft + (300 - 40) / 2.0, rect.Left, 3);
    }

    [Fact]
    public async Task AnEmptySpanAloneOnARightToLeftLine_IsAtTheRightEdge()
    {
        var root = await LayoutAsync($"<p id='p' style='margin:0;direction:rtl'><span id='e' style='{Blank}'></span></p>");

        var p = LayoutHarness.FindById(root, "p")!;
        Assert.Equal(p.ClientRight, RectOf(root, "e").Right, 3);
    }

    [Fact]
    public async Task AnEmptySpanEndingARightAlignedLine_StaysInsideIt()
    {
        var root = await LayoutAsync($"<p id='p' style='margin:0;text-align:right'>A<span id='e' style='{Blank}'></span></p>");

        var p = LayoutHarness.FindById(root, "p")!;
        var rect = RectOf(root, "e");
        Assert.Equal(p.ClientRight, rect.Right, 3);
        Assert.Equal(WordOf(root, "p", "A").Right, rect.Left, 3);
    }

    [Fact]
    public async Task AJustifiedLine_MovesAnEmptySpanWithTheWordAfterIt()
    {
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0;text-align:justify;text-align-last:justify'>A <span id='e' style='{Blank}'></span>B C</p>");

        Assert.Equal(WordOf(root, "p", "B").Left, RectOf(root, "e").Right, 3);
    }

    [Fact]
    public async Task ARelativelyPositionedEmptySpan_IsMovedByItsOffset()
    {
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0'>A<span id='e' style='{Blank};position:relative;left:10pt;top:5pt'></span>B</p>");

        var rect = RectOf(root, "e");
        Assert.Equal(WordOf(root, "p", "A").Right + 10, rect.Left, 3);
    }

    [Fact]
    public async Task AParagraphHoldingOnlyAPaddedEmptySpan_IsOneLineTall_AndTheSpanIsOnThatLine()
    {
        // A line holding an inline with padding or a border is not a zero-height one (CSS 2.1 §9.4.2): the "signature line" alone in its paragraph.
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0'><span id='e' style='{Blank}'></span></p>" +
            "<p id='q' style='margin:0'>A</p>");

        var p = LayoutHarness.FindById(root, "p")!;
        var q = LayoutHarness.FindById(root, "q")!;
        Assert.Equal(q.ActualBottom - q.Location.Y, p.ActualBottom - p.Location.Y, 3);

        var rect = RectOf(root, "e");
        Assert.InRange(rect.Top, p.Location.Y, p.ActualBottom);
        Assert.InRange(rect.Bottom, p.Location.Y, p.ActualBottom + 2.01);
    }

    [Fact]
    public async Task AParagraphHoldingOnlyABareEmptySpan_StaysZeroHeight()
    {
        var root = await LayoutAsync("<p id='p' style='margin:0'><span style='color:red'></span></p>");

        var p = LayoutHarness.FindById(root, "p")!;
        Assert.Equal(0, p.ActualBottom - p.Location.Y, 3);
    }

    [Fact]
    public async Task AnEmptySpanThatDrawsNothing_GetsNoRectangle()
    {
        var root = await LayoutAsync("<p style='margin:0'>A<span id='e' style='padding-left:40pt'></span>B</p>");

        Assert.Empty(LayoutHarness.FindById(root, "e")!.Rectangles);
    }

    [Fact]
    public async Task TwoEmptySpansAloneOnARightAlignedLine_SitSideBySide_AgainstTheRightEdge()
    {
        // On a line with no word the empty inlines are the content, and are aligned as one run with their margins.
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0;text-align:right'><span id='a' style='{Blank};margin-right:10pt'></span><span id='b' style='{Blank}'></span></p>");

        var p = LayoutHarness.FindById(root, "p")!;
        var a = RectOf(root, "a");
        var b = RectOf(root, "b");
        Assert.Equal(p.ClientRight, b.Right, 3);
        Assert.Equal(b.Left - 10, a.Right, 3);
        Assert.Equal(40, a.Width, 3);
    }

    [Fact]
    public async Task TwoEmptySpansAloneOnACentredLine_AreCentredTogether()
    {
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0;text-align:center'><span id='a' style='{Blank}'></span><span id='b' style='{Blank}'></span></p>");

        var p = LayoutHarness.FindById(root, "p")!;
        Assert.Equal(p.ClientLeft + (300 - 80) / 2.0, RectOf(root, "a").Left, 3);
        Assert.Equal(RectOf(root, "a").Right, RectOf(root, "b").Left, 3);
    }

    [Fact]
    public async Task AnEmptySpanWithALeftMargin_IsDrawnAfterItsMargin()
    {
        var root = await LayoutAsync($"<p id='p' style='margin:0'>A<span id='e' style='{Blank};margin-left:15pt'></span>B</p>");

        var rect = RectOf(root, "e");
        Assert.Equal(WordOf(root, "p", "A").Right + 15, rect.Left, 3);
        Assert.Equal(WordOf(root, "p", "B").Left, rect.Right, 3);
    }

    [Fact]
    public async Task AJustifiedLine_KeepsAnEmptySpanWithALeftMarginAgainstTheWordBeforeIt()
    {
        // The margin is not a space: the span stays after "A", not moved with "B" as one after a space is.
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0;text-align:justify;text-align-last:justify'>A<span id='e' style='{Blank};margin-left:15pt'></span> B C</p>");

        Assert.Equal(WordOf(root, "p", "A").Right + 15, RectOf(root, "e").Left, 3);
    }

    [Fact]
    public async Task AnEmptySpanInsideAnInlineWithABackground_WidensThatInline()
    {
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0'><span id='o' style='background:yellow'>A<span id='e' style='{Blank}'></span></span>B</p>");

        Assert.Equal(RectOf(root, "e").Right, RectOf(root, "o").Right, 3);
        Assert.Equal(WordOf(root, "p", "B").Left, RectOf(root, "o").Right, 3);
    }

    [Fact]
    public async Task AnEmptySpanEndingItsLine_DropsTheSpacesItHolds()
    {
        // Collapsible spaces at the end of a line are removed (CSS Text 3 §4.1.3), so the span keeps only its padding and border there.
        var root = await LayoutAsync($"<p id='p' style='margin:0'>A<span id='e' style='{Blank}'> </span></p>");

        var rect = RectOf(root, "e");
        Assert.Equal(WordOf(root, "p", "A").Right, rect.Left, 3);
        Assert.Equal(40, rect.Width, 3);
    }

    [Fact]
    public async Task AnEmptySpanAfterALetterSpacedWord_StartsWhereTheLetterEnds()
    {
        // The spacing after "A" belongs between "A" and "B", outside the empty spans (CSS Text 3 §8.2): they sit against "A", the spacing after them.
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0;letter-spacing:10pt'>A<span id='e' style='{Blank}'></span><span id='f' style='{Blank}'></span>B</p>");

        var a = WordOf(root, "p", "A");
        Assert.Equal(a.Right - 10, RectOf(root, "e").Left, 3);
        Assert.Equal(RectOf(root, "e").Right, RectOf(root, "f").Left, 3);
        Assert.Equal(WordOf(root, "p", "B").Left - 10, RectOf(root, "f").Right, 3);
    }

    [Fact]
    public async Task AnAbsoluteBlockBesideAPaddedEmptySpan_KeepsItsStaticPositionAtTheLineTop()
    {
        // The span's padding and border reach above the line, but do not make it taller (CSS 2.1 §10.8.1), so the line's top is where the block sits.
        var root = await LayoutAsync(
            "<div id='d' style='position:absolute;width:10pt;height:10pt'></div>" +
            "<span style='padding:30pt;border:30pt solid transparent'><span style='float:left;width:20pt;height:20pt'></span></span>");

        var block = LayoutHarness.FindById(root, "d")!;
        Assert.Equal(block.ParentBox!.Location.Y, block.Location.Y, 3);
    }
    [Fact]
    public async Task AnEmptySpanHoldingAnotherAtTheLineEnd_ReachesOverIt()
    {
        var root = await LayoutAsync(
            "<p id='p' style='margin:0'>A<span id='o' style='border:1pt solid red;padding:0 5pt'><span id='i' style='padding-left:40pt;background:blue'></span></span></p>");

        var outer = RectOf(root, "o");
        var inner = RectOf(root, "i");
        Assert.Equal(52, outer.Width, 3);
        Assert.Equal(outer.Left + 6, inner.Left, 3);
        Assert.Equal(outer.Right - 6, inner.Right, 3);
    }

    [Fact]
    public async Task TwoEmptySpansAloneOnARightToLeftLine_KeepTheirOrderFromTheRight()
    {
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0;direction:rtl'><span id='a' style='{Blank}'></span><span id='b' style='border-bottom:2pt solid black;padding-left:20pt'></span></p>");

        var p = LayoutHarness.FindById(root, "p")!;
        var a = RectOf(root, "a");
        var b = RectOf(root, "b");
        Assert.Equal(p.ClientRight, a.Right, 3);
        Assert.Equal(a.Left, b.Right, 3);
    }

    [Fact]
    public async Task AnInlineWithABackground_ReachesOverAnEmptySpanInsideAnotherInlineWithoutWords()
    {
        var root = await LayoutAsync(
            "<p id='p' style='margin:0'><span id='y' style='background:yellow'>A<b><span style='padding-left:40pt'></span></b></span>B</p>");

        Assert.Equal(WordOf(root, "p", "B").Left, RectOf(root, "y").Right, 3);
    }

    [Fact]
    public async Task AnEmptySpanAfterOneWhoseSpaceIsRemovedAtTheLineEnd_ClosesUp()
    {
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0'>A<span id='a' style='{Blank}'> </span><span id='b' style='{Blank}'></span></p>");

        var a = RectOf(root, "a");
        var b = RectOf(root, "b");
        Assert.Equal(WordOf(root, "p", "A").Right, a.Left, 3);
        Assert.Equal(a.Right, b.Left, 3);
        Assert.Equal(40, b.Width, 3);
    }

    [Fact]
    public async Task NestedEmptySpansAfterALetterSpacedWord_AllStartWhereTheLetterEnds()
    {
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0;letter-spacing:10pt'>A<span id='o' style='border-left:2pt solid black'><span id='i' style='{Blank}'></span></span>B</p>");

        var outer = RectOf(root, "o");
        Assert.Equal(WordOf(root, "p", "A").Right - 10, outer.Left, 3);
        Assert.Equal(outer.Left + 2, RectOf(root, "i").Left, 3);
    }

    [Theory]
    [InlineData("\u05D0", "")]
    [InlineData("A", "")]
    [InlineData("\u05D0", "text-align:left")]
    [InlineData("\u05D0", "text-align:center")]
    [InlineData("\u05D0 \u05D1", "text-align-last:justify")]
    public async Task EmptySpansStartingARightToLeftLine_AreAtTheRightOfItsFirstWord(string text, string style)
    {
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0;direction:rtl;{style}'><span id='a' style='{Blank}'></span><span id='b' style='{Blank}'></span>{text}</p>");

        var p = LayoutHarness.FindById(root, "p")!;
        var words = p.LineBoxes[0].Words;
        var left = words.Min(word => word.Left);
        Assert.Equal(RectOf(root, "b").Right, RectOf(root, "a").Left, 3);
        Assert.Equal(words[0].Right, RectOf(root, "b").Left, 3);

        // The line, the spans' room included, is aligned as a whole.
        var (before, after) = (left - p.ClientLeft, p.ClientRight - RectOf(root, "a").Right);
        if (style == "text-align:left") Assert.Equal(0, before, 3);
        else if (style == "text-align:center") Assert.Equal(before, after, 3);
        else Assert.Equal(0, after, 3);
        if (style.Contains("justify")) Assert.Equal(0, before, 3);
    }

    [Fact]
    public async Task EmptySpansAfterALatinWordInARightToLeftLine_FollowItLeftwards()
    {
        var root = await LayoutAsync(
            $"<p id='p' style='margin:0;direction:rtl'>A<span id='a' style='{Blank}'></span><span id='b' style='{Blank}'></span>\u05D0</p>");

        var words = LayoutHarness.FindById(root, "p")!.LineBoxes[0].Words;
        Assert.Equal(words[0].Left, RectOf(root, "a").Right, 3);
        Assert.Equal(RectOf(root, "a").Left, RectOf(root, "b").Right, 3);
        Assert.Equal(words[1].Right, RectOf(root, "b").Left, 3);
    }

    [Theory]
    [InlineData("A<br><span id='e' style='{0}'></span>")]
    [InlineData("<span>A<br><span id='e' style='{0}'></span></span>")]
    public async Task AnEmptySpanAfterABreakAtTheEndOfABlock_KeepsItsLine(string body)
    {
        // A line holding an inline with padding is not zero-height (CSS 2.1 §9.4.2), so the break's line stays and the span is drawn on it.
        var root = await LayoutAsync($"<p id='p' style='margin:0'>{string.Format(body, Blank)}</p>");

        var p = LayoutHarness.FindById(root, "p")!;
        Assert.Equal(2, p.LineBoxes.Count);
        var empty = RectOf(root, "e");
        Assert.Equal(40, empty.Width, 3);
        Assert.True(empty.Top >= p.LineBoxes[1].LineTop - 0.01, $"the span is on the second line: {empty.Top}");
    }
}
