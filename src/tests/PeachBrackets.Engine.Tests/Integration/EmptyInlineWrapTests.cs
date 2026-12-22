using PeachBrackets.Html.Dom;
using PeachDrawing.Core;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration;

/// <summary>
/// Which line an empty inline between a space and a word that wraps is on. CSS Text 3 §5.1 leaves it open, and the expectations are what Chrome does: the line
/// breaks after the empty inline, unless an inline box that opens after the space holds both it and the word; the line then breaks before that box.
/// </summary>
public class EmptyInlineWrapTests
{
    private const string Blank = "border-bottom:2pt solid black;padding-left:40pt";
    private const string Long = "BBBBBBBBBBBB";

    private static async Task<CssBox> LayoutAsync(string body, string style = "", double pageHeight = 600)
    {
        var html = LayoutHarness.Wrap(
            $"<style>{BundledFonts.FontFaceRule(BundledFonts.Ttf, "EmptyInlineFont", "font/truetype")}</style>" +
            $"<p id='p' style='font-family:EmptyInlineFont;font-size:20pt;width:200pt;margin:0;{style}'>{body}</p>");
        var (root, _) = await LayoutHarness.LayoutAsync(html, pageHeight: pageHeight);
        return root;
    }

    private static CssBox Paragraph(CssBox root) => LayoutHarness.FindById(root, "p")!;

    private static Rect RectOf(CssBox root, string id) => Assert.Single(LayoutHarness.FindById(root, id)!.Rectangles.Values);

    // The word the wrap carries: it opens the second line.
    private static CssRect Wrapped(CssBox root)
    {
        Assert.Equal(2, Paragraph(root).LineBoxes.Count);
        return Paragraph(root).LineBoxes[1].Words[0];
    }

    private static void AssertOnLine(CssBox root, int line, Rect rect)
    {
        var lineBox = Paragraph(root).LineBoxes[line];
        Assert.InRange(rect.Bottom, lineBox.LineTop + 5, lineBox.LineTop + lineBox.BaselineExtent!.Value.Height + 5);
    }

    [Theory]
    [InlineData("AAAAAAAA <span id='e' style='{0}'></span>" + Long)]
    [InlineData("AAAAAAAA<span> </span><span id='e' style='{0}'></span>" + Long)]
    [InlineData("AAAAAAAA <span id='e' style='{0}'></span> " + Long)]
    [InlineData("AAAAAAAA <span id='e' style='{0}'></span><span>" + Long + "</span>")]
    [InlineData("AAAAAAAA <span id='e' style='{0}'></span><span style='white-space:nowrap'>" + Long + "</span>")]
    [InlineData("AAAAAAAA<b> <span id='e' style='{0}'></span>" + Long + "</b>")]
    [InlineData("AAAAAAAA<b><span id='e' style='{0}'></span> " + Long + "</b>")]
    [InlineData("AAAAAAAA <b><span id='e' style='{0}'></span></b>" + Long)]
    public async Task ItStaysAtTheEndOfTheLine(string body)
    {
        var root = await LayoutAsync(string.Format(body, Blank));

        Assert.Equal(Paragraph(root).ClientLeft, Wrapped(root).Left, 3);
        var rect = RectOf(root, "e");
        Assert.Equal(40, rect.Width, 3);
        Assert.InRange(rect.Left, Paragraph(root).LineBoxes[0].Words[^1].Right - 0.01, Paragraph(root).LineBoxes[0].Words[^1].Right + 10);
        AssertOnLine(root, 0, rect);
    }

    [Theory]
    [InlineData("AAAAAAAA <b id='o' style='background:yellow'><span id='e' style='{0}'></span>" + Long + "</b>", 0)]
    [InlineData("AAAAAAAA <b id='o' style='background:yellow'><span id='e' style='{0}'></span> " + Long + "</b>", 0)]
    [InlineData("AAAAAAAA <b id='o' style='background:yellow;padding-left:5pt'><u><span id='e' style='{0}'></span></u>" + Long + "</b>", 5)]
    [InlineData("AAAAAAAA <b id='o' style='background:yellow;padding-left:5pt'><u style='padding-left:7pt'><span id='e' style='{0}'></span>" + Long + "</u></b>", 12)]
    public async Task InAnInlineHoldingTheWordToo_ItGoesToTheNextLine(string body, double start)
    {
        var root = await LayoutAsync(string.Format(body, Blank));

        var (left, rect, outer) = (Paragraph(root).ClientLeft, RectOf(root, "e"), RectOf(root, "o"));
        Assert.Equal(left + start, rect.Left, 3);
        Assert.Equal(40, rect.Width, 3);
        Assert.Equal(rect.Right, Wrapped(root).Left, 3);
        Assert.Equal(left, outer.Left, 3);
        Assert.Equal(Wrapped(root).Right, outer.Right, 3);
        AssertOnLine(root, 1, rect);
    }

    [Fact]
    public async Task AnInlineOpeningAfterIt_StartsAfterIt()
    {
        var root = await LayoutAsync(
            $"AAAAAAAA <b style='padding-left:5pt'><span id='e' style='{Blank}'></span><u id='u' style='background:yellow;padding-left:7pt'>{Long}</u></b>");

        Assert.Equal(Paragraph(root).ClientLeft + 5, RectOf(root, "e").Left, 3);
        Assert.Equal(RectOf(root, "e").Right, RectOf(root, "u").Left, 3);
        Assert.Equal(RectOf(root, "e").Right + 7, Wrapped(root).Left, 3);
    }

    [Fact]
    public async Task OnlyTheOnesInTheInlineHoldingTheWord_GoToTheNextLine()
    {
        var root = await LayoutAsync(
            $"AAAAAA <span id='a' style='{Blank}'></span><b><span id='b' style='{Blank};margin-right:3pt'></span><span id='o' style='border:1pt solid red'><span id='i' style='background:blue;padding-left:7pt'></span></span>{Long}</b>");

        var (a, b, o, i) = (RectOf(root, "a"), RectOf(root, "b"), RectOf(root, "o"), RectOf(root, "i"));
        AssertOnLine(root, 0, a);
        AssertOnLine(root, 1, b);
        Assert.Equal(Paragraph(root).ClientLeft, b.Left, 3);
        Assert.Equal(b.Right + 3, o.Left, 3);
        Assert.Equal(9, o.Width, 3);
        Assert.Equal(o.Left + 1, i.Left, 3);
        Assert.Equal(o.Right, Wrapped(root).Left, 3);
    }

    [Theory]
    [InlineData("AAAAAAAA <span style='font-size:60pt'></span>" + Long, true)]
    [InlineData("AAAAAAAA <span style='font-size:60pt'></span><span style='display:inline-block;width:150pt'>B</span>", true)]
    [InlineData("AAAAAAAA <b><span style='font-size:60pt'></span>" + Long + "</b>", false)]
    [InlineData("AAAAAAAA <b><span style='font-size:60pt'></span><span style='display:inline-block;width:150pt'>B</span></b>", false)]
    public async Task ItsHeightIsOnTheSameLineAsItIs(string body, bool first)
    {
        var root = await LayoutAsync(body);

        Assert.Equal(2, Paragraph(root).LineBoxes.Count);
        var (one, two) = (Paragraph(root).LineBoxes[0].BaselineExtent!.Value.Height, Paragraph(root).LineBoxes[1].BaselineExtent!.Value.Height);
        Assert.True(first ? one > 50 && two < 40 : one < 40 && two > 50, $"{one}, {two}");
    }

    [Fact]
    public async Task RightAligned_TheFirstLineEndsInIt()
    {
        var root = await LayoutAsync($"AAAAAAAA <span id='e' style='{Blank}'></span>{Long}", "text-align:right");

        Assert.Equal(Paragraph(root).ClientRight, RectOf(root, "e").Right, 3);
        Assert.Equal(Paragraph(root).ClientRight, Wrapped(root).Right, 3);
    }

    [Fact]
    public async Task WhenTheWordFits_NothingMoves()
    {
        var root = await LayoutAsync($"A <b><span id='e' style='{Blank}'></span>B</b>");

        var line = Assert.Single(Paragraph(root).LineBoxes);
        Assert.Equal(line.Words[1].Left, RectOf(root, "e").Right, 3);
    }

    [Fact]
    public async Task AnInlineClosingAfterIt_EndsOnTheFirstLine()
    {
        var root = await LayoutAsync($"<span id='o' style='background:yellow;padding-right:5pt'>AAAAAAAA <span id='e' style='{Blank}'></span></span>{Long}");

        Assert.Equal(RectOf(root, "e").Right + 5, RectOf(root, "o").Right, 3);
        AssertOnLine(root, 0, RectOf(root, "o"));
        Assert.Equal(Paragraph(root).ClientLeft, Wrapped(root).Left, 3);
    }

    [Fact]
    public async Task InsideAnInlineThatClonesItsDecorations_ItStartsAfterTheClonedPadding()
    {
        var root = await LayoutAsync(
            $"<span id='o' style='box-decoration-break:clone;padding:0 10pt;background:yellow'>AAAAAAAA <u><span id='e' style='{Blank}'></span>{Long}</u></span>");

        Assert.Equal(Paragraph(root).ClientLeft + 10, RectOf(root, "e").Left, 3);
        Assert.Equal(RectOf(root, "e").Right, Wrapped(root).Left, 3);
        Assert.Equal(Paragraph(root).ClientLeft, LayoutHarness.FindById(root, "o")!.Rectangles[Paragraph(root).LineBoxes[1]].Left, 3);
    }

    [Fact]
    public async Task AnAbsoluteBoxAfterIt_GoesWithIt()
    {
        var root = await LayoutAsync(
            $"AAAAAAAA <b><span id='e' style='{Blank}'></span><i id='x' style='position:absolute'>x</i>{Long}</b>");

        var x = LayoutHarness.FindById(root, "x")!;
        Assert.Equal(RectOf(root, "e").Right, x.Location.X, 3);
        Assert.Equal(Paragraph(root).LineBoxes[1].LineTop, x.Location.Y, 1);
    }

    [Fact]
    public async Task BesideALeftFloat_ItStartsAtTheFloatsEdge()
    {
        var root = await LayoutAsync(
            $"<span style='float:left;width:30pt;height:100pt'></span>AAAAAA <b><span id='e' style='{Blank}'></span>BBBBBB</b>");

        Assert.Equal(Paragraph(root).ClientLeft + 30, RectOf(root, "e").Left, 3);
        Assert.Equal(RectOf(root, "e").Right, Wrapped(root).Left, 3);
    }

    [Fact]
    public async Task InRightToLeftText_ItIsAtTheRightOfTheNextLine()
    {
        var root = await LayoutAsync(
            $"\u05D0\u05D0\u05D0\u05D0\u05D0\u05D0\u05D0\u05D0 <b><span id='e' style='{Blank}'></span>\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1</b>", "direction:rtl;width:150pt");

        Assert.Equal(Paragraph(root).ClientRight, RectOf(root, "e").Right, 3);
        Assert.Equal(RectOf(root, "e").Left, Wrapped(root).Right, 3);
    }

    [Theory]
    [InlineData("")]
    [InlineData("margin-left:10pt;margin-right:3pt")]
    public async Task EndingARightToLeftLine_ItIsAtTheLeftOfTheText(string margin)
    {
        var root = await LayoutAsync(
            $"\u05D0\u05D0\u05D0\u05D0\u05D0\u05D0 <span id='e' style='{Blank};{margin}'></span>\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1", "direction:rtl;width:150pt");

        var first = Paragraph(root).LineBoxes[0].Words[0];
        Assert.Equal(2, Paragraph(root).LineBoxes.Count);
        Assert.Equal(Paragraph(root).ClientRight, first.Right, 3);
        Assert.InRange(RectOf(root, "e").Right, first.Left - 10, first.Left - (margin.Length > 0 ? 3 : 0) + 0.01);
    }

    [Fact]
    public async Task BeforeALeftFloatOnARightToLeftLine_ItStaysInsideTheBlock()
    {
        var root = await LayoutAsync(
            "<span id='e' style='background:yellow'></span><span style='float:left;width:20pt;height:10pt'></span>\u05D0\u05D0\u05D0", "direction:rtl");

        Assert.Equal(Paragraph(root).ClientRight, RectOf(root, "e").Right, 3);
    }

    [Theory]
    [InlineData("<b><span id='e' style='{0}'></span>{1}</b>", 1)]
    [InlineData("<span id='e' style='{0}'></span>{1}", 0)]
    public async Task BeforeAnInlineBlockThatWraps_TheSameRuleApplies(string body, int line)
    {
        var root = await LayoutAsync("AAAAAAAA " + string.Format(body, Blank, "<span id='b' style='display:inline-block;width:150pt;height:10pt'></span>"));

        Assert.Equal(2, Paragraph(root).LineBoxes.Count);
        AssertOnLine(root, line, RectOf(root, "e"));
        Assert.Equal(line == 1 ? RectOf(root, "e").Right : Paragraph(root).ClientLeft,
            Paragraph(root).LineBoxes[1].Rectangles[LayoutHarness.FindById(root, "b")!].Left, 3);
    }

    [Theory]
    [InlineData("<span id='b' style='display:inline-block;width:150pt;height:10pt;margin-top:20pt'></span>")]
    [InlineData("<span id='b' style='display:inline-block;margin-top:20pt'>" + Long + "</span>")]
    [InlineData("<span id='b' style='display:inline-block;padding-top:20pt;width:150pt'>B</span>")]
    public async Task BeforeAnInlineBlockWithATopInset_TheFirstLineIsNoTaller(string inlineBlock)
    {
        // The inline-block's top margin and padding are on the line it wraps to, not on the one it leaves.
        var with = await LayoutAsync($"AAAAAAAA <span id='e' style='{Blank}'></span>{inlineBlock}");
        var without = await LayoutAsync($"AAAAAAAA {inlineBlock}");

        Assert.Equal(2, Paragraph(with).LineBoxes.Count);
        Assert.Equal(RectOf(without, "b").Top, RectOf(with, "b").Top, 3);
        Assert.Equal(Paragraph(without).ActualBottom, Paragraph(with).ActualBottom, 3);
    }

    [Fact]
    public async Task WhiteSpaceBetweenTwoInlineBlocks_AddsNothingBetweenTheirLines()
    {
        // WPT css/CSS2/margin-padding-clear/margin-collapse-014.
        const string box = "display:inline-block;width:200pt;height:20pt";
        var root = await LayoutAsync($"<span id='a' style='{box};margin-bottom:20pt'></span> <span id='b' style='{box};margin-top:20pt'></span>", "line-height:0");

        Assert.Equal(60, RectOf(root, "b").Top - RectOf(root, "a").Top, 3);
    }

    [Fact]
    public async Task InsideAnInlineBlockThatWraps_ItGoesWithTheInlineBlock()
    {
        var root = await LayoutAsync(
            $"AAAAAAAA <span id='b' style='display:inline-block;background:yellow;padding-left:5pt'><span id='e' style='{Blank}'></span>{Long}</span>");

        Assert.Equal(Paragraph(root).ClientLeft + 5, RectOf(root, "e").Left, 3);
        Assert.Equal(RectOf(root, "e").Right, Wrapped(root).Left, 3);
        AssertOnLine(root, 1, RectOf(root, "e"));
    }

    [Theory]
    [InlineData("<b style='font-size:30pt'><i>AAAAAA</i> <span style='display:inline-block;width:150pt;height:10pt'></span></b>")]
    [InlineData("<b style='font-size:30pt'>AAAAAA <i style='font-size:5pt'></i><span style='display:inline-block;width:150pt;height:10pt'></span></b>")]
    [InlineData("<b>AAAAAA</b> <span style='display:inline-block;width:150pt;height:10pt'></span>")]
    public async Task WhatGoesOnToTheNextLine_SizesThatLineToo(string body)
    {
        // An inline-block places no word to count the inline around it, or the block's strut.
        var root = await LayoutAsync(body);

        var lines = Paragraph(root).LineBoxes;
        Assert.Equal(2, lines.Count);
        Assert.Equal(lines[0].BaselineExtent!.Value.Height, lines[1].BaselineExtent!.Value.Height, 3);
    }

    [Fact]
    public async Task WithNoRoomBesideAFloatForItAndTheInlineBlock_BothGoBelowTheFloat()
    {
        var root = await LayoutAsync(
            $"<span style='float:left;width:60pt;height:60pt'></span>AAAAA <b><span id='e' style='{Blank}'></span><span id='b' style='display:inline-block;width:150pt;height:10pt'></span></b>");

        Assert.Equal(Paragraph(root).ClientLeft, RectOf(root, "e").Left, 3);
        Assert.Equal(RectOf(root, "e").Right, RectOf(root, "b").Left, 3);
        Assert.True(RectOf(root, "b").Top >= Paragraph(root).ClientTop + 60 - 0.01, $"{RectOf(root, "b").Top}");
    }

    [Theory]
    [InlineData("<span style='float:right;width:10pt;height:10pt'></span>")]
    [InlineData("<span style='display:none'>x</span>")]
    public async Task ABoxOutOfTheLineAfterIt_DoesNotKeepItBack(string between)
    {
        var root = await LayoutAsync($"AAAAAAAA <b style='padding-left:5pt'><span id='e' style='{Blank}'></span>{between}{Long}</b>");

        Assert.Equal(Paragraph(root).ClientLeft + 5, RectOf(root, "e").Left, 3);
        Assert.Equal(RectOf(root, "e").Right, Wrapped(root).Left, 3);
    }

    [Theory]
    [InlineData("<u><span id='e' style='{0}'></span></u>")]
    [InlineData("<a name='q'></a><span id='e' style='{0}'></span>")]
    public async Task InQuirksMode_AnEmptyInlineThatCountsForNothingDoesNotKeepItBack(string start)
    {
        var (root, _) = await LayoutHarness.LayoutAsync(
            $"<html><head><style>body{{margin:0;font-family:Arial;font-size:20pt}}</style></head><body><p id='p' style='margin:0;width:200pt'>AAAAAAAA <b style='padding-left:5pt'>{string.Format(start, Blank)}{Long}</b></p></body></html>");

        Assert.Equal(Paragraph(root).ClientLeft + 5, RectOf(root, "e").Left, 3);
        Assert.Equal(RectOf(root, "e").Right, Wrapped(root).Left, 3);
    }

    [Fact]
    public async Task WhenLineClampHidesTheWord_ItIsHiddenToo()
    {
        var root = await LayoutAsync(
            $"AAAAAAAA <b><span id='e' style='{Blank}'></span>{Long}</b>", "display:-webkit-box;-webkit-box-orient:vertical;-webkit-line-clamp:1;overflow:hidden");

        Assert.Empty(LayoutHarness.FindById(root, "e")!.Rectangles);
    }

    [Fact]
    public async Task OnTheNextPage_ItStartsAfterClonedPadding()
    {
        var root = await LayoutAsync(
            $"<b id='o' style='background:yellow;padding-left:5pt;box-decoration-break:clone'>AAAAAAA <u><span id='e' style='{Blank}'></span>{Long}</u></b>",
            "orphans:1;widows:1", pageHeight: 40);

        var o = LayoutHarness.FindById(root, "o")!;
        Assert.Equal(Paragraph(root).ClientLeft, o.Rectangles[Paragraph(root).LineBoxes[1]].Left, 3);
        Assert.Equal(Paragraph(root).ClientLeft + 5, RectOf(root, "e").Left, 3);
        Assert.Equal(RectOf(root, "e").Right, Wrapped(root).Left, 3);
    }

    [Theory]
    [InlineData("AAAAAAA<span id='e' style='{0}'></span> " + Long)]
    [InlineData("AAAAAAA <span id='e' style='{0}'></span>" + Long)]
    public async Task EndingTheLastLineOfAPage_ItTakesNoRoomOnTheNextPage(string body)
    {
        // The flow resumed on the next page passes it again, before the word it starts with.
        var root = await LayoutAsync(string.Format(body, Blank), "orphans:1;widows:1", pageHeight: 40);

        Assert.Equal(2, Paragraph(root).LineBoxes.Count);
        AssertOnLine(root, 0, RectOf(root, "e"));
        Assert.Equal(Paragraph(root).ClientLeft, Wrapped(root).Left, 3);
    }

    [Fact]
    public async Task WhenTheWordsLineGoesToTheNextPage_ItIsThereOnce()
    {
        // The page holds one line: the wrapped word starts the next page, and the flow resumed there passes the empty inline again.
        var root = await LayoutAsync($"AAAAAAAA <b><span id='e' style='{Blank}'></span>{Long}</b>", "orphans:1;widows:1", pageHeight: 40);

        Assert.Equal(Paragraph(root).ClientLeft, RectOf(root, "e").Left, 3);
        Assert.Equal(RectOf(root, "e").Right, Wrapped(root).Left, 3);
    }

    [Fact]
    public async Task WhenItMakesTheClosingLineTooTallForThePage_TheLineGoesToTheNextPage()
    {
        var root = await LayoutAsync(
            $"AAAAAAAA <span style='font-size:60pt'></span>{Long}", "orphans:1;widows:1;margin-top:60pt", pageHeight: 120);

        var lines = Paragraph(root).LineBoxes;
        Assert.Equal(2, lines.Count);
        Assert.Equal(["AAAAAAAA", Long], lines.Select(line => line.Words[0].Text));
        Assert.True(lines[0].Words[0].Top > 120, $"{lines[0].Words[0].Top}");
        Assert.True(lines[1].Words[0].Top > lines[0].Words[0].Bottom);
    }
}
