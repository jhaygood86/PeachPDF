using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>A cell spanning rows in the first column, read back by pixel. One pixel is one point.</summary>
public class RowspanPlacementPixelTests
{
    private const string Reset = "<style>@page { margin: 0; size: 200pt 100pt } html, body { margin: 0 }</style>";

    private static async Task<PixelBuffer> PaintAsync(string body)
    {
        var (context, document) = await TestDocument.LoadAsync(TestDocument.Wrap(body, Reset));
        return (await TestDocument.PaintAsync(context, document)).ToPixelBuffer();
    }

    private static bool IsInk(PixelBuffer page, int x, int y)
    {
        var span = page.PremultipliedRgba.Span.Slice(((y * page.Width) + x) * 4, 3);
        return span[0] < 100 && span[1] < 100 && span[2] < 100;
    }

    [Fact]
    public async Task ACellBelowARowspan_IsPlacedInTheNextColumn()
    {
        // The spanned slot is inserted before the second row's own cell, which then belongs in the second column.
        var page = await PaintAsync(
            "<style>table { border-spacing: 0 } td { width: 50pt; height: 20pt; padding: 0 }</style>" +
            "<table><tr><td rowspan='2'></td><td></td></tr><tr><td style='background:#000'></td></tr></table>");

        Assert.True(IsInk(page, 75, 30), "the second row's cell should be in the second column");
        Assert.False(IsInk(page, 25, 30), "the first column is the spanning cell's");
    }
}
