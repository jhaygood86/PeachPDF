using PeachBrackets;
using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>
/// <c>word-spacing</c> widens a no-break space and a space <c>white-space: pre</c> keeps (CSS Text 3 §7.1), and the text is drawn with
/// those gaps, not only measured with them (issue #2561).
/// </summary>
public class WordSpacingSeparatorPaintTests
{
    private static async Task<RasterCanvas> RenderAsync(string body)
    {
        var context = await TestDocument.NewContextAsync();
        context.PixelsPerPoint = 96.0 / 72.0;

        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 200 * 0.75,
            ViewportHeightPoints = 40 * 0.75,
        };
        options.SetMargins(0);

        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body), context, options);
        using (var measuring = context.CreateCanvas(1, 1))
        {
            await document.LayoutAsync(measuring);
        }

        var canvas = context.CreateCanvas(200, 40);
        canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, 200, 40);
        await document.PaintPageAsync(0, canvas);
        return canvas;
    }

    // The rightmost column holding ink, or -1 when there is none.
    private static int RightmostInk(RasterCanvas canvas)
    {
        for (var x = 199; x >= 0; x--)
        {
            for (var y = 0; y < 40; y++)
            {
                var (r, g, b, _) = TestDocument.Pixel(canvas, x, y);
                if (r < 128 && g < 128 && b < 128) return x;
            }
        }

        return -1;
    }

    [Theory]
    [InlineData("A&nbsp;B")]
    [InlineData("<span style='white-space:pre'>A B</span>")]
    public async Task TheLetterAfterTheSeparator_IsDrawnFurtherAlongByTheSpacing(string text)
    {
        using var spaced = await RenderAsync($"<p style='margin:0;font-size:16px;word-spacing:40px'>{text}</p>");
        using var plain = await RenderAsync($"<p style='margin:0;font-size:16px'>{text}</p>");

        var plainEnd = RightmostInk(plain);
        Assert.True(plainEnd > 0, "nothing drawn");
        Assert.InRange(RightmostInk(spaced) - plainEnd, 38, 42);
    }
}
