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
    private static async Task<RasterCanvas> RenderAsync(string body, int width = 200, int height = 40)
    {
        var context = await TestDocument.NewContextAsync();
        context.PixelsPerPoint = 96.0 / 72.0;

        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = width * 0.75,
            ViewportHeightPoints = height * 0.75,
        };
        options.SetMargins(0);

        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body), context, options);
        using (var measuring = context.CreateCanvas(1, 1))
        {
            await document.LayoutAsync(measuring);
        }

        var canvas = context.CreateCanvas(width, height);
        canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, width, height);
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

    [Fact]
    public async Task AnUnderlineSkipsTheDescendersOfAWordMovedAlongByTheSpacing()
    {
        // The underline is broken where descenders cross it, measured where each piece of a word holding a no-break space is drawn: under the second "gy" it is broken
        // exactly as under the same word drawn without the spacing, not one word-spacing to its left.
        const string Style = "margin:0;font-size:32px;text-decoration:underline;text-decoration-skip-ink:auto";
        using var spaced = await RenderAsync($"<p style='{Style};word-spacing:40px'>gy&nbsp;gy</p>");
        using var plain = await RenderAsync($"<p style='{Style}'>gy&nbsp;gy</p>");

        var row = UnderlineRow(plain);
        var spacedStart = SecondWordStart(spaced, row);
        var plainStart = SecondWordStart(plain, row);
        Assert.InRange(spacedStart - plainStart, 38, 42);

        var differences = Enumerable.Range(0, 30).Count(i => IsInk(spaced, spacedStart + i, row) != IsInk(plain, plainStart + i, row));
        Assert.True(differences <= 2, $"{differences} columns of the underline under the second word differ");
    }

    // The row with the most ink: the underline.
    private static int UnderlineRow(RasterCanvas canvas) =>
        Enumerable.Range(0, 40).MaxBy(y => Enumerable.Range(0, 200).Count(x => IsInk(canvas, x, y)));

    // The first column of the second word: the first inked column, above the underline, after a run of at least 8 empty ones.
    private static int SecondWordStart(RasterCanvas canvas, int underline)
    {
        bool Inked(int x) => Enumerable.Range(0, underline - 1).Any(y => IsInk(canvas, x, y));
        var first = Enumerable.Range(0, 200).First(Inked);
        var empty = 0;
        for (var x = first; x < 200; x++)
        {
            if (!Inked(x)) { empty++; continue; }
            if (empty >= 8) return x;
            empty = 0;
        }

        return -1;
    }

    private static bool IsInk(RasterCanvas canvas, int x, int y)
    {
        var (r, g, b, _) = TestDocument.Pixel(canvas, x, y);
        return r < 128 && g < 128 && b < 128;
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

    // The first and last rows holding ink in a 60x200 canvas, or (-1, -1) when there is none.
    private static (int Top, int Bottom) InkRows(RasterCanvas canvas)
    {
        int top = -1, bottom = -1;
        for (var y = 0; y < 200; y++)
        {
            if (!Enumerable.Range(0, 60).Any(x => IsInk(canvas, x, y))) continue;
            if (top < 0) top = y;
            bottom = y;
        }

        return (top, bottom);
    }

    [Theory]
    [InlineData("writing-mode:vertical-rl;text-orientation:sideways")]
    // sideways-lr turns the run the other way, here underlined with skip-ink.
    [InlineData("writing-mode:sideways-lr;text-decoration:underline;text-decoration-skip-ink:auto")]
    public async Task InSidewaysText_TheRunIsLongerByTheSpacing(string mode)
    {
        using var spaced = await RenderAsync($"<p style='margin:0;font-size:16px;{mode};word-spacing:40px'>gy&nbsp;gy</p>", 60, 200);
        using var plain = await RenderAsync($"<p style='margin:0;font-size:16px;{mode}'>gy&nbsp;gy</p>", 60, 200);

        var (spacedTop, spacedBottom) = InkRows(spaced);
        var (plainTop, plainBottom) = InkRows(plain);
        Assert.True(plainTop >= 0, "nothing drawn");

        Assert.InRange((spacedBottom - spacedTop) - (plainBottom - plainTop), 38, 42);
    }

    [Fact]
    public async Task WithLetterSpacing_TheSeparatorIsStillWidenedByTheWordSpacing()
    {
        using var spaced = await RenderAsync("<p style='margin:0;font-size:16px;letter-spacing:6px;word-spacing:40px'>A&nbsp;B</p>");
        using var plain = await RenderAsync("<p style='margin:0;font-size:16px;letter-spacing:6px'>A&nbsp;B</p>");

        Assert.InRange(RightmostInk(spaced) - RightmostInk(plain), 38, 42);
    }

    [Fact]
    public async Task AWordBrokenByOverflowWrap_IsMeasuredWithItsSpacing()
    {
        // Too wide for its 80px box, the word is broken; each piece is measured with the spacing it is drawn with, so none is drawn past the box.
        using var canvas = await RenderAsync(
            "<p style='margin:0;width:80px;font-size:16px;overflow-wrap:anywhere;word-spacing:30px'>AA&nbsp;BB&nbsp;CC&nbsp;DD</p>", 200, 120);

        var rightmost = -1;
        for (var x = 199; x >= 0 && rightmost < 0; x--)
        {
            if (Enumerable.Range(0, 120).Any(y => IsInk(canvas, x, y))) rightmost = x;
        }

        Assert.InRange(rightmost, 20, 82);
    }

    [Theory]
    // Negative spacing pulls the letters after each separator back over the ones before (CSS Text 3 §7.1 allows it): the word is still drawn,
    // its letters overlapping, as on main and in browsers, not dropped because its measured width went below zero.
    [InlineData("a&nbsp;&nbsp;&nbsp;b")]
    [InlineData("<span style='white-space:pre'>a   b</span>")]
    public async Task UnderNegativeSpacing_TheWordIsStillDrawn(string text)
    {
        using var canvas = await RenderAsync($"<p style='margin:0;padding-left:60px;font-size:16px;word-spacing:-30px'>{text}</p>");

        Assert.True(RightmostInk(canvas) > 0, "nothing drawn");
    }
}
