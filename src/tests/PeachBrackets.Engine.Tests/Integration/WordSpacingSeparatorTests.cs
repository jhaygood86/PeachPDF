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

    [Theory]
    [InlineData("white-space:pre", "A B")]
    [InlineData("white-space:nowrap", "A&nbsp;B")]
    public async Task InUprightVerticalText_AWordIsLongerDownItsColumn(string style, string text)
    {
        var root = await LayoutAsync(
            "<div style='writing-mode:vertical-rl;text-orientation:upright;height:300pt'>" +
            $"<p id='spaced' style='margin:0;{style};word-spacing:10pt'>{text}</p>" +
            $"<p id='plain' style='margin:0;{style}'>{text}</p></div>");

        Assert.Equal(10, ColumnLength(root, "spaced") - ColumnLength(root, "plain"), 3);
    }

    /// <summary>How long the first column's content is, from its first word's top to its last word's bottom.</summary>
    private static double ColumnLength(CssBox root, string id)
    {
        var words = LayoutHarness.FindById(root, id)!.LineBoxes[0].Words;
        return words.Max(word => word.Bottom) - words.Min(word => word.Top);
    }

    /// <summary>How far the last word of the only line starts from the left edge of its paragraph.</summary>
    private static async Task<double> LastWordOffsetAsync(string style, string text)
    {
        var root = await LayoutAsync($"<p id='p' style='margin:0;white-space:pre;{style}'>{text}</p>");
        var p = LayoutHarness.FindById(root, "p")!;
        return p.LineBoxes[0].Words.Last(word => !string.IsNullOrWhiteSpace(word.Text)).Left - p.ClientLeft;
    }

    [Theory]
    // A length tab-size puts its stops where it says: the text after the tab starts on one exactly, whatever the spacing of the spaces before it.
    [InlineData("tab-size:50pt", "a\tb", 50)]
    [InlineData("tab-size:50pt;word-spacing:10pt", "a\tb", 50)]
    [InlineData("tab-size:50pt;word-spacing:10pt", "a \tb", 50)]
    [InlineData("tab-size:50pt;letter-spacing:3pt", "a\tb", 50)]
    [InlineData("tab-size:50pt", "a\t\tb", 100)]
    public async Task ATab_ReachesItsStopExactly(string style, string text, double expected)
    {
        Assert.Equal(expected, await LastWordOffsetAsync(style, text), 3);
    }

    [Theory]
    // The spaces after a tab are word separators like any others.
    [InlineData("a\t b", 10)]
    [InlineData("a\t  b", 20)]
    [InlineData("a \t b", 10)]
    public async Task ASpaceAfterATab_GetsTheSpacing(string text, double expected)
    {
        var plain = await LastWordOffsetAsync("tab-size:50pt", text);
        Assert.Equal(expected, await LastWordOffsetAsync("tab-size:50pt;word-spacing:10pt", text) - plain, 3);
    }

    [Theory]
    // A number tab-size is a number of spaces with their spacing (CSS Text 3 §4.2).
    [InlineData("word-spacing:10pt", 40)]
    [InlineData("letter-spacing:3pt", 12)]
    [InlineData("word-spacing:10pt;letter-spacing:3pt", 52)]
    public async Task ANumberTabSize_CountsSpacesWithTheirSpacing(string spacing, double expected)
    {
        var plain = await LastWordOffsetAsync("tab-size:4", "\tb");
        Assert.Equal(expected, await LastWordOffsetAsync("tab-size:4;" + spacing, "\tb") - plain, 3);
    }

    [Fact]
    public async Task AStopCloserThanHalfACh_IsPassedOver()
    {
        // The width of "aa", and a stop 1pt past it: too close (half a 20pt digit is about 5pt), so the tab goes on to the second one.
        var width = await LastWordOffsetAsync("", "aa<span></span>&#8203;b");
        Assert.True(width > 10, $"got {width}");

        Assert.Equal(2 * (width + 1), await LastWordOffsetAsync(FormattableString.Invariant($"tab-size:{width + 1}pt"), "aa\tb"), 2);
    }

    [Theory]
    // No stop to reach: the tab takes no room, and nothing divides by zero or runs away.
    [InlineData("tab-size:4;word-spacing:-40pt")]
    [InlineData("tab-size:0")]
    public async Task ANumberTabSizeOfNoWidth_CollapsesTheTab(string style)
    {
        var alone = await LastWordOffsetAsync("", "a&#8203;b");
        Assert.Equal(alone, await LastWordOffsetAsync(style, "a\tb"), 2);
    }

    [Fact]
    public async Task InSidewaysText_TheSpacesBesideATabGetTheSpacing()
    {
        var root = await LayoutAsync(
            "<div style='writing-mode:vertical-rl;height:300pt'>" +
            "<p id='spaced' style='margin:0;white-space:pre;tab-size:50pt;word-spacing:10pt'>A\t B</p>" +
            "<p id='plain' style='margin:0;white-space:pre;tab-size:50pt'>A\t B</p></div>");

        Assert.Equal(10, ColumnLength(root, "spaced") - ColumnLength(root, "plain"), 3);
    }

    [Fact]
    public async Task AWordWithNoSeparator_IsNotWidened()
    {
        Assert.Equal(0, await WidthDifferenceAsync("white-space:pre", "ABC"), 3);
    }
}
