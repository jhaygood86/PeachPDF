using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration;

/// <summary>
/// A middle- or bottom-aligned cell aligns its content by where its last line box ends (CSS 2.1 §10.6.3, §17.5.3). For the lines the
/// cell holds itself, that used to be measured to the bottom of their words' rectangles, which are as tall as the font's own line: under
/// a smaller <c>line-height</c> they reach below the line box, and a relative offset moves them down, so the text sat too high and an
/// offset was undone (issue #2558). The same text in a block child of the cell, measured by its box, is the reference.
/// </summary>
public class CellOwnLineVerticalAlignTests
{
    private static async Task<(double Actual, double Reference)> BaselinesAsync(string align, string cellLineHeight, string content, string referenceContent)
    {
        // The font is pinned: what "no font-family" resolves to differs by platform, and under `normal` the result depends on its metrics.
        var html = LayoutHarness.Wrap(
            $"<style>{BundledFonts.FontFaceRule(BundledFonts.Ttf, "CellAlignTestFont", "font/truetype")}</style>" +
            "<table cellpadding='0' cellspacing='0' style='font-family:CellAlignTestFont'><tr style='height:80pt'>" +
            $"<td id='a' style='vertical-align:{align};width:100pt;font-size:30pt;{cellLineHeight}'>{content}</td>" +
            $"<td id='r' style='vertical-align:{align};width:100pt;font-size:30pt'>{referenceContent}</td>" +
            "</tr></table>");
        var (root, _) = await LayoutHarness.LayoutAsync(html, pageHeight: 600);

        var actual = LayoutHarness.FindById(root, "a")!;
        var reference = LayoutHarness.FindById(root, "rb")!;
        return (actual.LineBoxes[0].BaselineY!.Value, reference.LineBoxes[0].BaselineY!.Value);
    }

    [Theory]
    [InlineData("middle", "0.5")]
    [InlineData("bottom", "0.5")]
    [InlineData("middle", "1")]
    [InlineData("bottom", "1")]
    public async Task ALineHeightOnTheCell_AlignsTheTextAsInABlockChild(string align, string lineHeight)
    {
        var (actual, reference) = await BaselinesAsync(
            align, $"line-height:{lineHeight}", "Ag", $"<div id='rb' style='line-height:{lineHeight}'>Ag</div>");

        Assert.Equal(reference, actual, 1);
    }

    [Theory]
    [InlineData("middle")]
    [InlineData("bottom")]
    public async Task ARelativelyPositionedInline_LeavesTheLineWhereItIsInTheFlow(string align)
    {
        var (actual, reference) = await BaselinesAsync(
            align, "line-height:1", "<span style='position:relative;top:15pt'>Ag</span>", "<div id='rb' style='line-height:1'>Ag</div>");

        Assert.Equal(reference, actual, 1);
    }

    [Fact]
    public async Task UnderNormalLineHeight_TheTextIsAlignedAsInABlockChild()
    {
        var (actual, reference) = await BaselinesAsync("bottom", "", "Ag", "<div id='rb'>Ag</div>");

        // Under normal the words still count, and reach a fraction of a point below the line box the block child is measured by.
        Assert.InRange(actual, reference - 0.25, reference + 0.25);
    }
}
