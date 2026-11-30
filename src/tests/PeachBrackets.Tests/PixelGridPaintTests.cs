using PeachDrawing;
using PeachDrawing.Core;
using System.Numerics;

namespace PeachBrackets.Tests;

/// <summary>
/// Box edges and text baselines land on whole CSS pixels when the page is drawn on the device's pixel grid: untransformed, or moved by whole pixels (a host that scrolls
/// by drawing the page under a translation). Under any other transform nothing is snapped.
/// </summary>
public class PixelGridPaintTests
{
    private const double PointsPerCssPixel = 0.75;

    private const string FractionalBox =
        "<div style='margin: 10.3pt 0 0 10.3pt; width: 100.2pt; height: 30.1pt; border: 1px solid rgb(10, 20, 30); background: rgb(255, 0, 0)'>x</div>";

    private static async Task<RasterCanvas> PaintAsync(string body, Matrix3x2 transform, int extraPoints = 0)
    {
        var (context, document) = await TestDocument.LoadAsync(
            TestDocument.Wrap(body), new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 300, SnapBoxDecorationsToCssPixels = true });
        using (document)
        {
            var page = document.Pages[0];
            var width = (int)Math.Ceiling(page.WidthPoints) + extraPoints;
            var height = (int)Math.Ceiling(page.HeightPoints) + extraPoints;
            var canvas = context.CreateCanvas(width, height);
            canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, width, height);
            canvas.PushTransform(transform);
            await document.PaintPageAsync(0, canvas);
            canvas.PopTransform();
            return canvas;
        }
    }

    [Fact]
    public async Task APageMovedByWholePixels_IsThePageSnappedWhereItIs_JustMoved()
    {
        using var plain = await PaintAsync(FractionalBox, Matrix3x2.Identity, extraPoints: 30);
        // 12 CSS pixels, a whole number of them.
        var shift = 12 * PointsPerCssPixel;
        using var moved = await PaintAsync(FractionalBox, Matrix3x2.CreateTranslation((float)shift, (float)shift), extraPoints: 30);

        var different = 0;
        for (var y = 0; y < 60; y++)
        {
            for (var x = 0; x < 120; x++)
            {
                if (TestDocument.Pixel(plain, x, y) != TestDocument.Pixel(moved, x + (int)shift, y + (int)shift))
                    different++;
            }
        }

        Assert.True(TestDocument.HasInk(plain, 10, 10, 100, 30));
        Assert.Equal(0, different);
    }

    [Fact]
    public async Task APageUnderAnyOtherTransform_IsStillDrawn()
    {
        foreach (var transform in new[]
        {
            Matrix3x2.CreateTranslation((float)(0.5 * PointsPerCssPixel), (float)(0.25 * PointsPerCssPixel)),
            Matrix3x2.CreateRotation(0.05f),
        })
        {
            using var canvas = await PaintAsync(FractionalBox, transform, extraPoints: 80);
            Assert.True(TestDocument.HasInk(canvas, 12, 12, 100, 30), transform.ToString());
        }
    }

    [Fact]
    public async Task APageUnderAScale_IsPaintedWithoutSnapping()
    {
        using var canvas = await PaintAsync(FractionalBox, Matrix3x2.CreateScale(1.5f), extraPoints: 200);

        Assert.True(TestDocument.HasInk(canvas, 0, 0, 380, 200));
    }

    [Fact]
    public async Task TheHtmlInAFormulasToken_IsDrawnOnTheGrid_AndAlsoUnderATranslationOrAScale()
    {
        const string Body = "<math style='font-size: 30px'><mtext><span>hello</span></mtext></math>";
        foreach (var transform in new[]
        {
            Matrix3x2.Identity,
            Matrix3x2.CreateTranslation(0, (float)(3.3 * PointsPerCssPixel)),
            Matrix3x2.CreateScale(2f),
        })
        {
            using var canvas = await PaintAsync(Body, transform, extraPoints: 200);
            Assert.True(TestDocument.HasInk(canvas, 0, 0, 200, 80));
        }
    }

    [Fact]
    public async Task ABrokenInlineBox_WithABackgroundThatDependsOnItsWholeExtent_IsDrawnInEachOfItsLines()
    {
        const string Body = "<div style='width: 100pt'><span style='background: linear-gradient(to right, rgb(255, 0, 0), rgb(0, 0, 255))'>aaa bbb ccc ddd eee fff ggg hhh iii jjj kkk</span></div>";
        using var canvas = await PaintAsync(Body, Matrix3x2.Identity);

        var (r, _, b, _) = TestDocument.Pixel(canvas, 2, 8);
        Assert.True(r > 100 || b > 100, "the first line has the gradient behind it");
        Assert.True(TestDocument.HasInk(canvas, 0, 20, 100, 20), "a later line is drawn too");
    }
}
