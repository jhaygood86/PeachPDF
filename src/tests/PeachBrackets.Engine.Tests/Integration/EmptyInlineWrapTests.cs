using PeachBrackets.Html.Dom;
using PeachDrawing.Core;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration;

/// <summary>
/// A line breaks at the space, so an empty inline between the space and a word that wraps goes to the next line with the word, with the room its margin,
/// border and padding take (CSS Text 3 §5.1). Only its height used to go: its padding stayed at the end of the line before, where it was also drawn.
/// </summary>
public class EmptyInlineWrapTests
{
    private const string Blank = "border-bottom:2pt solid black;padding-left:40pt";
    private const string Long = "BBBBBBBB";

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

    private static void AssertOnTheSecondLine(CssBox root, Rect rect) =>
        Assert.True(rect.Bottom > Paragraph(root).LineBoxes[1].LineTop + 5, $"bottom {rect.Bottom}, line {Paragraph(root).LineBoxes[1].LineTop}");

    [Theory]
    [InlineData("AAAAAAAA <span id='e' style='{0}'></span>" + Long)]
    [InlineData("AAAAAAAA<span> </span><span id='e' style='{0}'></span>" + Long)]
    [InlineData("AAAAAAAA <span id='e' style='{0}'></span><span>" + Long + "</span>")]
    [InlineData("AAAAAAAA <span id='e' style='{0}'></span><span style='white-space:nowrap'>" + Long + "</span>")]
    public async Task ItOpensTheNextLine_AndTheWordStartsAfterItsPadding(string body)
    {
        var root = await LayoutAsync(string.Format(body, Blank));

        var word = Wrapped(root);
        var rect = RectOf(root, "e");
        Assert.Equal(Paragraph(root).ClientLeft, rect.Left, 3);
        Assert.Equal(40, rect.Width, 3);
        Assert.Equal(rect.Right, word.Left, 3);
        AssertOnTheSecondLine(root, rect);
    }

    [Fact]
    public async Task ItsRoomLeavesTheFirstLine()
    {
        // Right-aligned, the first line ends in its word again, not in the room of an inline that is not on it.
        var root = await LayoutAsync($"AAAAAAAA <span id='e' style='{Blank}'></span>{Long}", "text-align:right");

        Assert.Equal(Paragraph(root).ClientRight, Paragraph(root).LineBoxes[0].Words[0].Right, 3);
        Assert.Equal(Paragraph(root).ClientRight, Wrapped(root).Right, 3);
        Assert.Equal(Wrapped(root).Left, RectOf(root, "e").Right, 3);
    }

    [Fact]
    public async Task WithNoSpaceBeforeIt_ItStaysWithTheWordBefore()
    {
        var root = await LayoutAsync($"AAAAAAA<span id='e' style='{Blank}'></span> {Long}");

        Assert.Equal(Paragraph(root).ClientLeft, Wrapped(root).Left, 3);
        Assert.Equal(Paragraph(root).LineBoxes[0].Words[0].Right, RectOf(root, "e").Left, 3);
    }

    [Fact]
    public async Task WhenTheWordFits_NothingMoves()
    {
        var root = await LayoutAsync($"A <span id='e' style='{Blank}'></span>B");

        var line = Assert.Single(Paragraph(root).LineBoxes);
        Assert.Equal(line.Words[1].Left, RectOf(root, "e").Right, 3);
    }

    [Fact]
    public async Task SeveralKeepTheirOrder_AndNestingKeepsItsRoom()
    {
        var root = await LayoutAsync(
            $"AAAAAAAA <span id='a' style='{Blank};margin-right:3pt'></span><span id='o' style='border:1pt solid red'><span id='i' style='background:blue;padding-left:7pt'></span></span>{Long}");

        var (a, o, i) = (RectOf(root, "a"), RectOf(root, "o"), RectOf(root, "i"));
        Assert.Equal(Paragraph(root).ClientLeft, a.Left, 3);
        Assert.Equal(a.Right + 3, o.Left, 3);
        Assert.Equal(9, o.Width, 3);
        Assert.Equal(o.Left + 1, i.Left, 3);
        Assert.Equal(o.Right, Wrapped(root).Left, 3);
    }

    [Fact]
    public async Task AnInlineOpeningAfterTheSpace_StartsOnTheNextLineAroundIt()
    {
        var root = await LayoutAsync($"AAAAAAAA <span id='o' style='background:yellow;padding-left:5pt'><span id='e' style='{Blank}'></span>{Long}</span>");

        var outer = RectOf(root, "o");
        Assert.Equal(Paragraph(root).ClientLeft, outer.Left, 3);
        Assert.Equal(outer.Left + 5, RectOf(root, "e").Left, 3);
        Assert.Equal(RectOf(root, "e").Right, Wrapped(root).Left, 3);
        Assert.Equal(Wrapped(root).Right, outer.Right, 3);
    }

    [Fact]
    public async Task AnInlineClosingAfterIt_EndsOnTheNextLine()
    {
        var root = await LayoutAsync($"<span id='o' style='background:yellow;padding-right:5pt'>AAAAAAAA <span id='e' style='{Blank}'></span></span>{Long}");

        var pieces = LayoutHarness.FindById(root, "o")!.Rectangles;
        Assert.Equal(2, pieces.Count);
        Assert.Equal(Paragraph(root).LineBoxes[0].Words[0].Right, pieces[Paragraph(root).LineBoxes[0]].Right, 3);
        Assert.Equal(RectOf(root, "e").Right + 5, pieces[Paragraph(root).LineBoxes[1]].Right, 3);
        Assert.Equal(RectOf(root, "e").Right + 5, Wrapped(root).Left, 3);
    }

    [Fact]
    public async Task BesideALeftFloat_ItStartsAtTheFloatsEdge()
    {
        var root = await LayoutAsync(
            $"<span style='float:left;width:30pt;height:100pt'></span>AAAAAA <span id='e' style='{Blank}'></span>BBBBBB");

        Assert.Equal(Paragraph(root).ClientLeft + 30, RectOf(root, "e").Left, 3);
        Assert.Equal(RectOf(root, "e").Right, Wrapped(root).Left, 3);
    }

    [Fact]
    public async Task InRightToLeftText_ItIsAtTheRightOfTheNextLine()
    {
        var root = await LayoutAsync(
            $"\u05D0\u05D0\u05D0\u05D0\u05D0\u05D0\u05D0\u05D0 <span id='e' style='{Blank}'></span>\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1\u05D1", "direction:rtl;width:150pt");

        Assert.Equal(Paragraph(root).ClientRight, RectOf(root, "e").Right, 3);
        Assert.Equal(RectOf(root, "e").Left, Wrapped(root).Right, 3);
    }

    [Fact]
    public async Task BeforeAnInlineBlockThatWraps_ItGoesWithIt()
    {
        var root = await LayoutAsync(
            $"AAAAAAAA <span id='e' style='{Blank}'></span><span id='b' style='display:inline-block;width:120pt;height:10pt'></span>");

        Assert.Equal(2, Paragraph(root).LineBoxes.Count);
        Assert.Equal(Paragraph(root).ClientLeft, RectOf(root, "e").Left, 3);
        Assert.Equal(RectOf(root, "e").Right, Paragraph(root).LineBoxes[1].Rectangles[LayoutHarness.FindById(root, "b")!].Left, 3);
    }

    [Fact]
    public async Task EndingTheLastLineOfAPage_ItIsNotRepeatedOnTheNextPage()
    {
        // No space before it, so it stays with the word the page ends in, and the flow resumed on the next page passes it by.
        var root = await LayoutAsync($"AAAAAAA<span id='e' style='{Blank}'></span> {Long}", "orphans:1;widows:1", pageHeight: 40);

        var rect = RectOf(root, "e");
        Assert.Equal(Paragraph(root).LineBoxes[0].Words[0].Right, rect.Left, 3);
        Assert.Equal(Paragraph(root).ClientLeft, Paragraph(root).LineBoxes[^1].Words[0].Left, 3);
    }

    [Fact]
    public async Task WhenTheWordsLineGoesToTheNextPage_ItIsThereOnce()
    {
        // The page holds one line: the wrapped word starts the next page, and the flow resumed there passes the empty inline again.
        var root = await LayoutAsync($"AAAAAAAA <span id='e' style='{Blank}'></span>{Long}", "orphans:1;widows:1", pageHeight: 40);

        var rect = RectOf(root, "e");
        Assert.Equal(Paragraph(root).ClientLeft, rect.Left, 3);
        Assert.Equal(rect.Right, Paragraph(root).LineBoxes[^1].Words[0].Left, 3);
    }
}
