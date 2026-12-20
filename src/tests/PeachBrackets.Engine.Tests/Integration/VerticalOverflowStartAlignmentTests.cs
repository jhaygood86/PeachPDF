using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration;

/// <summary>
/// A column of a vertical writing mode that is longer than its box is start-aligned whatever <c>text-align</c> says, so it spills past
/// its end edge only (CSS Text 3 §6.1), as a horizontal line is. Under <c>end</c> or <c>center</c> it used to spill past its start edge
/// too (issue #2571). The start edge is the physical top, or the bottom under <c>direction: rtl</c>.
/// </summary>
public class VerticalOverflowStartAlignmentTests
{
    private const string Long = "MMMMMMMMMMMMMMMMMMMM";

    // The font is pinned so the measurements are the same on every platform.
    private static async Task<(CssBox Box, double Top, double Bottom)> ColumnAsync(string style, string text = Long)
    {
        var html = LayoutHarness.Wrap(
            $"<style>{BundledFonts.FontFaceRule(BundledFonts.Ttf, "VerticalAlignFont", "font/truetype")}</style>" +
            $"<div id='p' style='font-family:VerticalAlignFont;font-size:20pt;writing-mode:vertical-rl;height:100pt;white-space:nowrap;{style}'>{text}</div>");
        var (root, _) = await LayoutHarness.LayoutAsync(html, pageHeight: 600);

        var box = LayoutHarness.FindById(root, "p")!;
        var words = box.LineBoxes.First(line => line.Words.Count > 0).Words;
        return (box, words.Min(word => word.Top), words.Max(word => word.Bottom));
    }

    [Theory]
    [InlineData("text-align:end")]
    [InlineData("text-align:right")]
    [InlineData("text-align:center")]
    [InlineData("text-align:justify;text-align-last:end")]
    public async Task AnOverflowingColumn_StartsAtTheTop_AndSpillsPastTheBottom(string style)
    {
        var (box, top, bottom) = await ColumnAsync(style);

        Assert.Equal(box.ClientTop, top, 3);
        Assert.True(bottom > box.ClientBottom + 1, $"the column does not overflow: bottom {bottom} against {box.ClientBottom}");
    }

    [Theory]
    [InlineData("text-align:end")]
    [InlineData("text-align:left")]
    [InlineData("text-align:center")]
    public async Task UnderRightToLeft_AnOverflowingColumn_StartsAtTheBottom_AndSpillsPastTheTop(string style)
    {
        var (box, top, bottom) = await ColumnAsync("direction:rtl;" + style);

        Assert.Equal(box.ClientBottom, bottom, 3);
        Assert.True(top < box.ClientTop - 1, $"the column does not overflow: top {top} against {box.ClientTop}");
    }

    [Fact]
    public async Task AColumnThatFits_IsStillAlignedAsDeclared()
    {
        var (box, top, bottom) = await ColumnAsync("text-align:end", "MM");

        Assert.Equal(box.ClientBottom, bottom, 3);
        Assert.True(top > box.ClientTop + 1, $"top {top}");
    }
}
