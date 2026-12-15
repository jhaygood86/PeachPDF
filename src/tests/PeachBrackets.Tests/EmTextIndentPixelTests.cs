using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>An <c>em</c> <c>text-indent</c> declared before the <c>font-size</c> it measures, read back by pixel. One pixel is one point.</summary>
public class EmTextIndentPixelTests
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
    public async Task AnEmTextIndent_MeasuresTheFontSizeDeclaredAfterIt()
    {
        // 2em of 20pt is 40pt, whichever order the two are declared in (issue #2560); against the inherited 12pt it was 24pt.
        var page = await PaintAsync(
            "<style>p { margin: 0; text-indent: 2em; font-size: 20pt }</style>" +
            "<p><span style='display:inline-block;width:10pt;height:10pt;background:#000'></span></p>");

        Assert.False(IsInk(page, 35, 10), "the indent should reach past 35pt");
        Assert.True(IsInk(page, 45, 10), "the box should start at 40pt");
    }
}
