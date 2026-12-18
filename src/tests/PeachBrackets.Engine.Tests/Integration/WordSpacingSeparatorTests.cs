using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration;

/// <summary>
/// <c>word-spacing</c> adds its length to every U+0020 SPACE and U+00A0 NO-BREAK SPACE left in the text after white-space processing
/// (CSS Text 3 §7.1), not only to the collapsed space between two words: a space <c>white-space: pre</c> or <c>pre-wrap</c> keeps, and an
/// <c>&amp;nbsp;</c>, are part of a word's text, and used to keep their natural width (issue #2561). Each test compares a line with
/// <c>word-spacing: 10pt</c> against the same line without it, so the kerning of the font cancels out.
/// </summary>
public class WordSpacingSeparatorTests
{
    // The font is pinned so the measurements are the same on every platform.
    private static async Task<CssBox> LayoutAsync(string body)
    {
        var html = LayoutHarness.Wrap(
            $"<style>{BundledFonts.FontFaceRule(BundledFonts.Ttf, "WordSpacingFont", "font/truetype")}</style>" +
            $"<div style='font-family:WordSpacingFont;font-size:20pt;width:400pt'>{body}</div>");
        var (root, _) = await LayoutHarness.LayoutAsync(html, pageHeight: 600);
        return root;
    }

    /// <summary>How wide the first line's content is: from its first word's left edge to its last word's right edge.</summary>
    private static double ContentWidth(CssBox root, string id)
    {
        var words = LayoutHarness.FindById(root, id)!.LineBoxes[0].Words;
        return words.Max(word => word.Right) - words.Min(word => word.Left);
    }

    /// <summary>How much wider <paramref name="text"/> is under <c>word-spacing: 10pt</c> than without it, styled by <paramref name="style"/>.</summary>
    private static async Task<double> WidthDifferenceAsync(string style, string text)
    {
        var root = await LayoutAsync(
            $"<p id='spaced' style='margin:0;{style};word-spacing:10pt'>{text}</p>" +
            $"<p id='plain' style='margin:0;{style}'>{text}</p>");

        return ContentWidth(root, "spaced") - ContentWidth(root, "plain");
    }

    [Theory]
    [InlineData("white-space:nowrap", "A B C")]
    [InlineData("white-space:pre", "A B C")]
    [InlineData("white-space:pre-wrap", "A B C")]
    [InlineData("white-space:nowrap", "A&nbsp;B&nbsp;C")]
    [InlineData("white-space:normal", "A&nbsp;B&nbsp;C")]
    [InlineData("white-space:pre", "A&nbsp;B&nbsp;C")]
    // The other word separators §7.1 lists, two of them outside the BMP: U+1361 ETHIOPIC WORDSPACE and U+10101 AEGEAN WORD SEPARATOR DOT.
    [InlineData("white-space:nowrap", "A&#x1361;B&#x1361;C")]
    [InlineData("white-space:nowrap", "A&#x10101;B&#x10101;C")]
    public async Task EachSeparatorBetweenTheLetters_GetsTheSpacing(string style, string text)
    {
        Assert.Equal(20, await WidthDifferenceAsync(style, text), 3);
    }

    [Fact]
    public async Task PreservedRunsOfSpaces_GetTheSpacingOncePerSpace()
    {
        Assert.Equal(30, await WidthDifferenceAsync("white-space:pre", "A   B"), 3);
    }

    [Fact]
    public async Task ANegativeWordSpacing_NarrowsANoBreakSpace()
    {
        var root = await LayoutAsync(
            "<p id='spaced' style='margin:0;word-spacing:-2pt'>A&nbsp;B</p>" +
            "<p id='plain' style='margin:0'>A&nbsp;B</p>");

        Assert.Equal(-2, ContentWidth(root, "spaced") - ContentWidth(root, "plain"), 3);
    }

    [Fact]
    public async Task AFirstLineRule_SpacesTheFirstLinesSeparatorsByItsOwnWordSpacing()
    {
        var root = await LayoutAsync(
            "<style>#spaced::first-line{word-spacing:10pt}</style>" +
            "<p id='spaced' style='margin:0;white-space:pre'>A B</p>" +
            "<p id='plain' style='margin:0;white-space:pre'>A B</p>");

        Assert.Equal(10, ContentWidth(root, "spaced") - ContentWidth(root, "plain"), 3);
    }

    [Fact]
    public async Task InAVerticalWritingMode_ASidewaysWordIsLongerDownItsColumn()
    {
        var root = await LayoutAsync(
            "<div style='writing-mode:vertical-rl;height:300pt'>" +
            "<p id='spaced' style='margin:0;white-space:pre;word-spacing:10pt'>A B</p>" +
            "<p id='plain' style='margin:0;white-space:pre'>A B</p></div>");

        static double Length(CssBox root, string id)
        {
            var words = LayoutHarness.FindById(root, id)!.LineBoxes[0].Words;
            return words.Max(word => word.Bottom) - words.Min(word => word.Top);
        }

        Assert.Equal(10, Length(root, "spaced") - Length(root, "plain"), 3);
    }

    [Fact]
    public async Task APreservedTab_StillReachesItsTabStop()
    {
        // A tab is expanded into filler spaces up to its stop; word-spacing adds to none of them (a tab is not a word separator), so the text after
        // it lines up the same with and without it.
        Assert.Equal(0, await WidthDifferenceAsync("white-space:pre;tab-size:4", "a\tb"), 3);
    }

    [Fact]
    public async Task AWordWithNoSeparator_IsNotWidened()
    {
        Assert.Equal(0, await WidthDifferenceAsync("white-space:pre", "ABC"), 3);
    }
}
