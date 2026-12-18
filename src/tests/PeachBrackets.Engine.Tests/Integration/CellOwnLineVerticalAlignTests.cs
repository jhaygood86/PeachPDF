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

    [Theory]
    [InlineData("", "inline-table")]
    [InlineData("line-height:1", "inline-table")]
    [InlineData("", "inline-flex")]
    [InlineData("line-height:1", "inline-flex")]
    public async Task ABoxReachingBelowTheBaseline_EndsABottomAlignedCellsContent(string lineHeight, string display)
    {
        // An atomic inline reaches as far below the baseline as its own box, whatever the line-height, so in a bottom-aligned cell it is what
        // meets the cell's bottom: leaving it out moved the content down by part of that reach, past the cell and over the next row.
        var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
            "<table cellpadding='0' cellspacing='0'><tr style='height:120pt'>" +
            $"<td id='cell' style='vertical-align:bottom;width:100pt;font-size:12pt;{lineHeight}'>Ag " +
            $"<span id='box' style='display:{display};width:40pt;height:60pt;font-size:10pt'>Box</span></td></tr></table>"), pageHeight: 600);

        var cell = LayoutHarness.FindById(root, "cell")!;
        var box = LayoutHarness.FindById(root, "box")!;
        Assert.Equal(cell.ClientBottom, box.ActualBottom, 1);
    }

    [Theory]
    [InlineData("", "display:inline-block;width:45pt;height:36pt")]
    [InlineData("line-height:1.2", "display:inline-block;width:45pt;height:36pt")]
    [InlineData("", "display:inline-table;width:45pt;height:36pt")]
    public async Task ACellThatSizesItsRow_IsNotMovedByMiddleAlignment(string lineHeight, string boxStyle)
    {
        // The row is as tall as this cell's content, so middle alignment has nothing to move: the line sits where vertical-align: top puts it.
        // Measuring the content short of a tall box below the baseline pushed it down, over the next row.
        async Task<double> BaselineAsync(string align)
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<table style='border-collapse:collapse;font-size:10.5pt;{lineHeight}'>" +
                $"<tr><td id='first' style='border:1px solid;vertical-align:{align}'>Item <span style='{boxStyle}'>Box</span></td></tr>" +
                "<tr><td style='border:1px solid'>Next row</td></tr></table>"), pageHeight: 600);

            var first = LayoutHarness.FindById(root, "first")!;
            return first.LineBoxes[0].BaselineY!.Value - first.Location.Y;
        }

        // Under a declared line-height the text's rectangles reach a fraction of a point above the line box the row was sized by, so the content is
        // measured that much taller and moves by half of it; the regression this guards against moved it by twelve points.
        var top = await BaselineAsync("top");
        Assert.InRange(await BaselineAsync("middle"), top - 0.5, top + 0.5);
    }

    [Fact]
    public async Task UnderNormalLineHeight_TheTextIsAlignedAsInABlockChild()
    {
        var (actual, reference) = await BaselinesAsync("bottom", "", "Ag", "<div id='rb'>Ag</div>");

        // Under normal the words still count, and reach a fraction of a point below the line box the block child is measured by.
        Assert.InRange(actual, reference - 0.25, reference + 0.25);
    }
}
