using PeachBrackets.Html.Dom;
using PeachDrawing.Core;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration;

/// <summary>
/// An empty inline element in a vertical writing mode has the border, padding and background of any inline box (CSS 2.1 §10.8, Appendix E), as it does on a
/// horizontal line (<see cref="EmptyInlineDecorationTests"/>): the column states a rectangle for it, along the column where its room was reserved and
/// across it where the same span holding a character is drawn.
/// </summary>
public class VerticalEmptyInlineDecorationTests
{
    private const string Blank = "border-left:2pt solid black;padding-top:30pt;padding-bottom:10pt";

    private static async Task<CssBox> LayoutAsync(string body, string style = "writing-mode:vertical-rl")
    {
        var html = LayoutHarness.Wrap(
            $"<style>{BundledFonts.FontFaceRule(BundledFonts.Ttf, "EmptyInlineFont", "font/truetype")}</style>" +
            $"<div id='d' style='font-family:EmptyInlineFont;font-size:20pt;height:300pt;margin:0;{style}'>{body}</div>");
        var (root, _) = await LayoutHarness.LayoutAsync(html, pageHeight: 600);
        return root;
    }

    private static CssBox Box(CssBox root) => LayoutHarness.FindById(root, "d")!;

    private static Rect RectOf(CssBox root, string id) => Assert.Single(LayoutHarness.FindById(root, id)!.Rectangles.Values);

    private static CssRect WordOf(CssBox root, string text) => Box(root).LineBoxes.SelectMany(line => line.Words).Single(word => word.Text == text);

    [Theory]
    [InlineData("vertical-rl")]
    [InlineData("vertical-lr")]
    [InlineData("sideways-rl")]
    public async Task BetweenTwoWords_ItIsDrawnWhereItsRoomIs_AsWideAsOneHoldingACharacter(string mode)
    {
        var root = await LayoutAsync($"A<span id='e' style='{Blank}'></span>B", $"writing-mode:{mode}");
        var holding = await LayoutAsync($"A<span id='e' style='{Blank}'>x</span>B", $"writing-mode:{mode}");

        var rect = RectOf(root, "e");
        Assert.Equal(WordOf(root, "A").Bottom, rect.Top, 3);
        Assert.Equal(40, rect.Height, 3);
        Assert.Equal(WordOf(root, "B").Top, rect.Bottom, 3);

        Assert.Equal(RectOf(holding, "e").Left, rect.Left, 3);
        Assert.Equal(RectOf(holding, "e").Right, rect.Right, 3);
    }

    [Theory]
    [InlineData("writing-mode:sideways-lr")]
    [InlineData("writing-mode:vertical-rl;direction:rtl")]
    public async Task InABottomToTopColumn_ItIsAboveTheWordBeforeIt(string style)
    {
        // Under direction: rtl the words are Hebrew, so that they run the paragraph's way.
        var (first, second) = style.Contains("direction:rtl") ? ("\u05D0", "\u05D1") : ("A", "B");
        var root = await LayoutAsync($"{first}<span id='e' style='{Blank}'></span>{second}", style);

        var rect = RectOf(root, "e");
        Assert.Equal(WordOf(root, first).Top, rect.Bottom, 3);
        Assert.Equal(40, rect.Height, 3);
        Assert.Equal(WordOf(root, second).Bottom, rect.Top, 3);
    }

    [Fact]
    public async Task BetweenTwoLatinWordsInARightToLeftBox_ItReadsDownWithThem()
    {
        var root = await LayoutAsync($"A<span id='e' style='{Blank}'></span>B", "writing-mode:vertical-rl;direction:rtl");

        Assert.Equal(WordOf(root, "A").Bottom, RectOf(root, "e").Top, 3);
        Assert.Equal(WordOf(root, "B").Top, RectOf(root, "e").Bottom, 3);
    }

    [Theory]
    [InlineData("top", 0)]
    [InlineData("center", 130)]
    [InlineData("end", 260)]
    public async Task AloneInItsBox_ItIsAColumnOfItsOwn_AndIsAligned(string align, double expected)
    {
        var root = await LayoutAsync($"<span id='e' style='{Blank}'></span>", $"writing-mode:vertical-rl;text-align:{(align == "top" ? "start" : align)}");
        var text = await LayoutAsync("A");

        var rect = RectOf(root, "e");
        Assert.Equal(Box(root).ClientTop + expected, rect.Top, 3);
        Assert.Equal(40, rect.Height, 3);
        Assert.Equal(Box(text).ActualRight - Box(text).Location.X, Box(root).ActualRight - Box(root).Location.X, 3);
    }

    [Fact]
    public async Task AloneInARightToLeftBox_TwoRunFromTheBottom()
    {
        var root = await LayoutAsync($"<span id='a' style='{Blank}'></span><span id='b' style='{Blank}'></span>", "writing-mode:vertical-rl;direction:rtl");

        Assert.Equal(Box(root).ClientBottom, RectOf(root, "a").Bottom, 3);
        Assert.Equal(RectOf(root, "a").Top, RectOf(root, "b").Bottom, 3);
    }

    [Fact]
    public async Task AloneInItsBox_WithoutEdges_ItMakesNoColumn()
    {
        var root = await LayoutAsync("<span style='color:red'></span>");

        Assert.Equal(0, Box(root).ActualRight - Box(root).Location.X, 3);
    }

    [Theory]
    [InlineData("<span id='e' style='{0}'></span>A", "A", true)]
    [InlineData("A<span id='e' style='{0}'></span>", "A", false)]
    [InlineData("<span id='o'>A<span id='e' style='{0}'></span></span>", "A", false)]
    [InlineData("A<span id='e' style='{0}'></span><br>B", "A", false)]
    public async Task AtAColumnsEnd_ItsRoomIsKeptWhenTheColumnIsAligned(string body, string word, bool atTheStart)
    {
        foreach (var align in (string[])["start", "center", "end"])
        {
            var root = await LayoutAsync(string.Format(body, Blank), $"writing-mode:vertical-rl;text-align:{align}");

            var rect = RectOf(root, "e");
            var text = WordOf(root, word);
            if (atTheStart) Assert.Equal(text.Top, rect.Bottom, 3);
            else Assert.Equal(text.Bottom, rect.Top, 3);

            var free = 300 - rect.Height - text.Height;
            var expected = Box(root).ClientTop + align switch { "start" => 0, "center" => free / 2, _ => free };
            Assert.Equal(expected, Math.Min(rect.Top, text.Top), 3);
        }
    }

    [Fact]
    public async Task AnAutoHeightBox_IsAsTallAsItsContentWithTheEmptyInlineEndingIt()
    {
        var root = await LayoutAsync($"A<span id='e' style='{Blank}'></span>", "writing-mode:vertical-rl;height:auto");

        Assert.Equal(RectOf(root, "e").Bottom, Box(root).ClientBottom, 3);
    }

    // As on a horizontal line (EmptyInlineWrapTests), and as in Chrome.
    [Theory]
    [InlineData("AAAA <span id='e' style='{0}'></span>BBBB")]
    [InlineData("AAAA<span id='e' style='{0}'></span> BBBB")]
    [InlineData("AAAA<b><span id='e' style='{0}'></span> BBBB</b>")]
    [InlineData("AAAA<b> <span id='e' style='{0}'></span>BBBB</b>")]
    [InlineData("AAAA <b><span id='e' style='{0}'></span></b>BBBB")]
    public async Task WhenTheNextWordWraps_ItEndsTheColumn(string body)
    {
        var root = await LayoutAsync(string.Format(body, Blank), "writing-mode:vertical-rl;height:100pt");

        var (rect, first) = (RectOf(root, "e"), WordOf(root, "AAAA"));
        Assert.Equal(2, Box(root).LineBoxes.Count);
        Assert.InRange(rect.Top, first.Bottom - 0.01, first.Bottom + 10);
        Assert.True(rect.Right > first.Left, $"right {rect.Right}");
        Assert.Equal(Box(root).ClientTop, WordOf(root, "BBBB").Top, 3);
    }

    [Fact]
    public async Task WhiteSpaceEndingAnEndAlignedColumn_KeepsNoRoom()
    {
        var root = await LayoutAsync("AAAA<b> </b>BBBBBBBB", "writing-mode:vertical-rl;height:100pt;text-align:right");
        var plain = await LayoutAsync("AAAA BBBBBBBB", "writing-mode:vertical-rl;height:100pt;text-align:right");

        Assert.Equal(WordOf(plain, "AAAA").Bottom, WordOf(root, "AAAA").Bottom, 3);
    }

    [Fact]
    public async Task ADecoratedInlineHoldingOnlyTheSpace_IsWhereTheColumnBreaks()
    {
        var root = await LayoutAsync(
            $"AAAA<i style='background:red'> </i><b><span id='e' style='{Blank}'></span>BBBB</b>", "writing-mode:vertical-rl;height:100pt");

        Assert.Equal(2, Box(root).LineBoxes.Count);
        Assert.Equal(Box(root).ClientTop, RectOf(root, "e").Top, 3);
        Assert.Equal(WordOf(root, "BBBB").Top, RectOf(root, "e").Bottom, 3);
    }

    [Fact]
    public async Task WhenTheNextWordWraps_ItsThicknessIsOnItsOwnColumn()
    {
        var root = await LayoutAsync("AAAA <span style='font-size:60pt'></span><b><span style='font-size:30pt'></span>BBBBBBBB</b>", "writing-mode:vertical-rl;height:100pt");
        var plain = await LayoutAsync("AAAA<br>BBBBBBBB", "writing-mode:vertical-rl;height:100pt");

        // The second column starts further left by the first one's extra thickness.
        Assert.Equal(2, Box(root).LineBoxes.Count);
        var gap = WordOf(root, "AAAA").Left - WordOf(root, "BBBBBBBB").Left;
        Assert.True(gap > WordOf(plain, "AAAA").Left - WordOf(plain, "BBBBBBBB").Left + 20, $"{gap}");
    }

    [Fact]
    public async Task WhenTheWordAndItAreInOneInlineThatWraps_ItGoesToTheNextColumnWithIt()
    {
        var root = await LayoutAsync($"AAAA <span id='a' style='{Blank}'></span><b><span id='e' style='{Blank}'></span>BBBB</b>", "writing-mode:vertical-rl;height:100pt");

        var rect = RectOf(root, "e");
        Assert.Equal(2, Box(root).LineBoxes.Count);
        Assert.True(RectOf(root, "a").Top >= WordOf(root, "AAAA").Bottom);
        Assert.Equal(Box(root).ClientTop, rect.Top, 3);
        Assert.Equal(WordOf(root, "BBBB").Top, rect.Bottom, 3);
        Assert.True(rect.Right <= WordOf(root, "AAAA").Left + 0.01, $"right {rect.Right}");
    }

    [Fact]
    public async Task AnInlineAroundIt_ReachesOverIt()
    {
        var root = await LayoutAsync($"<span id='o' style='background:yellow;padding-bottom:5pt'>A<span id='e' style='{Blank}'></span></span>B");

        Assert.Equal(WordOf(root, "A").Bottom, RectOf(root, "e").Top, 3);
        Assert.Equal(RectOf(root, "e").Bottom + 5, RectOf(root, "o").Bottom, 3);
        Assert.Equal(WordOf(root, "B").Top, RectOf(root, "o").Bottom, 3);
    }

    [Fact]
    public async Task AnInlineOpeningWithIt_StartsBeforeIt()
    {
        var root = await LayoutAsync($"A<span id='o' style='background:yellow;padding-top:5pt'><span id='e' style='{Blank}'></span>B</span>");

        Assert.Equal(WordOf(root, "A").Bottom, RectOf(root, "o").Top, 3);
        Assert.Equal(RectOf(root, "o").Top + 5, RectOf(root, "e").Top, 3);
        Assert.Equal(WordOf(root, "B").Top, RectOf(root, "e").Bottom, 3);
    }

    [Fact]
    public async Task OneInsideAnother_TakesItsOwnRoomInsideIt()
    {
        var root = await LayoutAsync($"A<span id='o' style='border:1pt solid red;padding:5pt 0'><span id='e' style='{Blank}'></span></span>B");

        Assert.Equal(52, RectOf(root, "o").Height, 3);
        Assert.Equal(RectOf(root, "o").Top + 6, RectOf(root, "e").Top, 3);
        Assert.Equal(WordOf(root, "B").Top, RectOf(root, "o").Bottom, 3);
    }

    [Fact]
    public async Task OneHoldingOnlyASpace_KeepsItsRoom()
    {
        var root = await LayoutAsync($"A<span id='e' style='{Blank}'> </span>B");

        Assert.Equal(40, RectOf(root, "e").Height, 3);
        Assert.Equal(WordOf(root, "B").Top, RectOf(root, "e").Bottom, 3);
    }

    [Fact]
    public async Task AJustifiedColumn_MovesItWithTheWordAfterIt()
    {
        var root = await LayoutAsync($"A <span id='e' style='{Blank}'></span>B C", "writing-mode:vertical-rl;text-align:justify;text-align-last:justify");

        Assert.Equal(WordOf(root, "B").Top, RectOf(root, "e").Bottom, 3);
        Assert.Equal(Box(root).ClientBottom, WordOf(root, "C").Bottom, 3);
    }

    [Fact]
    public async Task BetweenTwoWordsRunningTheOtherWay_ItIsBetweenThemStill()
    {
        // Two Hebrew words in a left-to-right column: the run is reversed, so the second is above the first and the empty inline between them.
        var root = await LayoutAsync($"A \u05D0<span id='e' style='{Blank}'></span>\u05D1 B");

        Assert.Equal(WordOf(root, "\u05D0").Top, RectOf(root, "e").Bottom, 3);
        Assert.Equal(WordOf(root, "\u05D1").Bottom, RectOf(root, "e").Top, 3);
    }

    [Fact]
    public async Task BeforeARunTheOtherWay_ItIsBesideTheWholeRun()
    {
        var root = await LayoutAsync($"A <span id='e' style='{Blank}'></span>\u05D0 \u05D1 B");

        // The run is reversed, so its last word is at the top, right under the empty inline.
        Assert.Equal(WordOf(root, "\u05D1").Top, RectOf(root, "e").Bottom, 3);
    }

    [Fact]
    public async Task ThatDrawsNothing_ItGetsNoRectangle_ButKeepsItsRoom()
    {
        var root = await LayoutAsync("A<span id='e' style='padding-top:40pt'></span>B");

        Assert.Empty(LayoutHarness.FindById(root, "e")!.Rectangles);
        Assert.Equal(WordOf(root, "A").Bottom + 40, WordOf(root, "B").Top, 3);
    }
}
