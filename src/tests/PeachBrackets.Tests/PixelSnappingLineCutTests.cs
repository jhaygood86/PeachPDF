using PeachDrawing;

namespace PeachBrackets.Tests;

/// <summary>An inline box that wraps onto another line is painted with the end of each line on a whole pixel, like any edge of a painted rectangle; and a body's overflow is the viewport's.</summary>
public class PixelSnappingLineCutTests
{
    private static async Task<RasterCanvas> PaintAsync(string html)
    {
        var options = new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 300, ViewportHeightPoints = 200, SnapBoxDecorationsToCssPixels = true, SnapBorderWidthsToCssPixels = true };
        options.SetMargins(0);
        var (context, document) = await TestDocument.LoadAsync(html, options);
        return await TestDocument.PaintAsync(context, document);
    }

    [Fact]
    public async Task TheEndOfALineOfABrokenInlineBox_IsNotAntiAliased()
    {
        var canvas = await PaintAsync(TestDocument.Wrap("<span style='background: #00f; font-size: 30px'>Hello wide<br>Hi there</span>"));

        // The first line's last painted column is fully blue and the next one is fully white: no column of partial coverage between them.
        var y = 8;
        var last = -1;
        for (var x = 0; x < 250; x++)
        {
            var (r, g, b, _) = TestDocument.Pixel(canvas, x, y);
            if (b > 200 && r < 100) last = x;
        }

        Assert.True(last > 20);
        Assert.Equal((0, 0, 255), (TestDocument.Pixel(canvas, last, y).R, TestDocument.Pixel(canvas, last, y).G, TestDocument.Pixel(canvas, last, y).B));
        Assert.Equal((255, 255, 255), (TestDocument.Pixel(canvas, last + 1, y).R, TestDocument.Pixel(canvas, last + 1, y).G, TestDocument.Pixel(canvas, last + 1, y).B));
    }

    [Fact]
    public async Task ABodyWithOverflowHidden_DoesNotClipItsOwnContent_TheViewportDoes()
    {
        var canvas = await PaintAsync($"<!DOCTYPE html><style>html, body {{ margin: 0 }} body {{ overflow: hidden; padding-top: 20px; font-family: {TestDocument.Family} }} span {{ background: #00f; font-size: 60px; line-height: 10px }}</style><body><span>HH</span></body>");

        // The inline box is taller than its 10 px line and reaches above the body's own top edge (20 px): the viewport, not the body, is what clips it.
        // Left of the first glyph's side bearing, so the glyph itself (which is black) is never what is sampled.
        var (r, g, b, _) = TestDocument.Pixel(canvas, 1, 5);
        Assert.Equal((0, 0, 255), (r, g, b));
    }
}
