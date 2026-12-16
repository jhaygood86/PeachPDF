using PeachBrackets;
using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>
/// An empty inline element's border and background are painted, across the padding the line reserved for it: the usual "fill in here" or
/// signature line drawn as an empty span with a bottom border (CSS 2.1 §10.8, Appendix E; issue #2566).
/// </summary>
public class EmptyInlinePaintTests
{
    private static async Task<RasterCanvas> RenderAsync(string body)
    {
        var context = await TestDocument.NewContextAsync();
        context.PixelsPerPoint = 96.0 / 72.0;

        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 200 * 0.75,
            ViewportHeightPoints = 60 * 0.75,
        };
        options.SetMargins(0);

        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body), context, options);
        using (var measuring = context.CreateCanvas(1, 1))
        {
            await document.LayoutAsync(measuring);
        }

        var canvas = context.CreateCanvas(200, 60);
        canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, 200, 60);
        await document.PaintPageAsync(0, canvas);
        return canvas;
    }

    private static bool IsGreen(RasterCanvas canvas, int x, int y)
    {
        var (r, g, b, _) = TestDocument.Pixel(canvas, x, y);
        return r < 40 && g > 100 && b < 40;
    }

    // The smallest rectangle holding every green pixel, as (left, top, right, bottom), inclusive.
    private static (int Left, int Top, int Right, int Bottom)? GreenBounds(RasterCanvas canvas)
    {
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (var y = 0; y < 60; y++)
        {
            for (var x = 0; x < 200; x++)
            {
                if (!IsGreen(canvas, x, y)) continue;

                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
            }
        }

        return right < 0 ? null : (left, top, right, bottom);
    }

    [Fact]
    public async Task AnEmptySpansBottomBorder_IsAnUnderlineAfterTheTextBeforeIt()
    {
        using var canvas = await RenderAsync(
            "<p style='margin:0;font-size:16px'>A<span style='border-bottom:4px solid rgb(0,128,0);padding-left:80px'></span>B</p>");

        var bounds = GreenBounds(canvas);
        Assert.NotNull(bounds);
        var (left, top, right, bottom) = bounds.Value;

        // After the "A", across the 80px of padding, and below the text on the line rather than at the top of the page.
        Assert.InRange(left, 5, 15);
        Assert.InRange(right - left + 1, 78, 82);
        Assert.InRange(top, 15, 30);
        Assert.InRange(bottom - top + 1, 3, 5);
    }

    [Fact]
    public async Task AnEmptySpansBackground_FillsItsPaddingOnTheLine()
    {
        using var canvas = await RenderAsync(
            "<p style='margin:0;font-size:16px'>A<span style='background:rgb(0,128,0);padding-left:80px'></span>B</p>");

        var bounds = GreenBounds(canvas);
        Assert.NotNull(bounds);
        var (left, top, right, bottom) = bounds.Value;

        Assert.InRange(left, 5, 15);
        Assert.InRange(right - left + 1, 78, 82);

        // The span's content area: as tall as a line of its text, on the line.
        Assert.InRange(top, 0, 8);
        Assert.InRange(bottom, 15, 30);
    }
}
