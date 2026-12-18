using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>
/// Hard stops in repeating gradients (CSS and SVG <c>spreadMethod</c>), an empty inline-block on a right-aligned line and
/// <c>em</c> letter-spacing, read back by pixel from a painted page. One pixel is one point.
/// </summary>
public class HardStopAndLineAlignmentPixelTests
{
    private const string Reset = "<style>@page { margin: 0; size: 200pt 100pt } html, body { margin: 0 }</style>";

    private static async Task<PixelBuffer> PaintAsync(string body)
    {
        var (context, document) = await TestDocument.LoadAsync(TestDocument.Wrap(body, Reset));
        return (await TestDocument.PaintAsync(context, document)).ToPixelBuffer();
    }

    private static (byte R, byte G, byte B) Pixel(PixelBuffer page, int x, int y)
    {
        var span = page.PremultipliedRgba.Span.Slice(((y * page.Width) + x) * 4, 3);
        return (span[0], span[1], span[2]);
    }

    private static bool IsBlack(PixelBuffer page, int x, int y) => Pixel(page, x, y).R < 60;

    private static bool IsWhite(PixelBuffer page, int x, int y) => Pixel(page, x, y).R > 200;

    private static bool IsRed(PixelBuffer page, int x, int y) => Pixel(page, x, y) is { R: > 200, G: < 60, B: < 60 };

    private static bool IsInk(PixelBuffer page, int x, int y) => Pixel(page, x, y) is not { R: >= 200, G: >= 200, B: >= 200 };

    // A 10pt tile drawn 16 times: 32 expanded stops, past the 16 where List<T>.Sort stops being stable (issue #2568).
    private static string SvgGradient(string spread) =>
        "<svg style='display:block;width:160pt;height:20pt' viewBox='0 0 160 20'><defs>" +
        $"<linearGradient id='g' x1='0' x2='0.0625' y1='0' y2='0' spreadMethod='{spread}'>" +
        "<stop offset='0.5' stop-color='black'/><stop offset='0.5' stop-color='white'/></linearGradient></defs>" +
        "<rect width='160' height='20' fill='url(#g)'/></svg>";

    [Fact]
    public async Task ARepeatSpreadGradient_HasItsHardEdgeInEveryCycle()
    {
        var page = await PaintAsync(SvgGradient("repeat"));

        for (var cycle = 0; cycle < 16; cycle++)
        {
            Assert.True(IsBlack(page, (cycle * 10) + 2, 10), $"cycle {cycle} should start black");
            Assert.True(IsWhite(page, (cycle * 10) + 7, 10), $"cycle {cycle} should end white");
        }
    }

    [Fact]
    public async Task AReflectSpreadGradient_MirrorsItsHardEdgeInEveryOtherCycle()
    {
        var page = await PaintAsync(SvgGradient("reflect"));

        for (var cycle = 0; cycle < 16; cycle++)
        {
            var reflected = cycle % 2 == 1;
            Assert.True(reflected ? IsWhite(page, (cycle * 10) + 2, 10) : IsBlack(page, (cycle * 10) + 2, 10), $"start of cycle {cycle}");
            Assert.True(reflected ? IsBlack(page, (cycle * 10) + 7, 10) : IsWhite(page, (cycle * 10) + 7, 10), $"end of cycle {cycle}");
        }
    }

    [Fact]
    public async Task ARepeatingLinearGradient_HasItsHardEdgeInEveryTile()
    {
        var page = await PaintAsync(
            "<div style='width:160pt;height:20pt;background:repeating-linear-gradient(to right, black 0 5pt, white 5pt 10pt)'></div>");

        for (var tile = 0; tile < 16; tile++)
        {
            Assert.True(IsBlack(page, (tile * 10) + 2, 10), $"tile {tile} should start black");
            Assert.True(IsWhite(page, (tile * 10) + 7, 10), $"tile {tile} should end white");
        }
    }

    [Fact]
    public async Task AnEmptyInlineBlockEndingARightAlignedLine_EndsAtTheContainersRightEdge()
    {
        // Issue #2565: the alignment measured the line by its text only, so the box was pushed past the right edge.
        var page = await PaintAsync(
            "<div style='width:100pt;text-align:right;font-size:10pt;line-height:20pt'>ab" +
            "<span style='display:inline-block;width:20pt;height:8pt;background:rgb(255,0,0)'></span></div>");

        var rows = Enumerable.Range(0, 20).ToList();
        Assert.Contains(rows, y => IsRed(page, 95, y));
        Assert.DoesNotContain(rows, y => IsRed(page, 105, y));
    }

    [Fact]
    public async Task EmLetterSpacing_SpacesTextExactlyAsItsPointValue()
    {
        // Issue #2569: 0.125em at 10pt was rounded to 1.3pt, 0.05pt too much per letter: 2pt over these 40 letters.
        var text = string.Concat(Enumerable.Repeat("abcdefghij", 4));
        var page = await PaintAsync(
            $"<div style='font-size:10pt;line-height:20pt;letter-spacing:0.125em;white-space:nowrap'>{text}</div>" +
            $"<div style='font-size:10pt;line-height:20pt;letter-spacing:1.25pt;white-space:nowrap'>{text}</div>");

        var first = RightmostInk(page, 0);
        Assert.True(first > 0, "the first line must draw something");
        Assert.Equal(first, RightmostInk(page, 20));
    }

    private static int RightmostInk(PixelBuffer page, int top)
    {
        for (var x = page.Width - 1; x >= 0; x--)
        {
            for (var y = top; y < top + 20; y++)
            {
                if (IsInk(page, x, y)) return x;
            }
        }

        return -1;
    }

    [Fact]
    public async Task AnInlineBlockAlignedToTheEnd_StopsAtARightFloat()
    {
        // The float takes the right 50pt of the 200pt line, so the 20pt box ends at 150pt, not under the float.
        var page = await PaintAsync(
            "<div style='text-align:right'><div style='float:right;width:50pt;height:20pt;background:#f00'></div>" +
            "<span style='display:inline-block;width:20pt;height:10pt;background:#000'></span></div>");

        Assert.True(IsBlack(page, 140, 5), "the box should end at the float's left edge");
        Assert.True(IsRed(page, 175, 5), "and leave the float uncovered");
    }
}
