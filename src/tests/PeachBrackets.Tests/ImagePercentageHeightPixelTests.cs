using PeachDrawing.Core;
using PeachDrawing;

namespace PeachBrackets.Tests;

/// <summary>A block image with a percentage height, read back by pixel. One pixel is one point.</summary>
public class ImagePercentageHeightPixelTests
{
    private const string Square = "<svg xmlns='http://www.w3.org/2000/svg' width='4' height='4'><rect width='4' height='4'/></svg>";

    [Fact]
    public async Task ABlockImage_TakesItsPercentageHeightFromTheBoxItsAnonymousWrapperIsIn()
    {
        var context = await TestDocument.NewContextAsync();
        context.ResourceLoader = uri => ValueTask.FromResult<RNetworkResponse?>(uri.Host == "img.test"
            ? new RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Square)), new Dictionary<string, string[]> { ["Content-Type"] = ["image/svg+xml"] })
            : null);

        // The anonymous block around a block image is ignored when resolving its percentage (CSS 2.1 §9.2.1.1, issue #2563):
        // 100% of the 40pt box, not the 3pt natural size.
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(
            "<div style='height:40pt'><img src='https://img.test/a.svg' style='display:block;height:100%'></div>",
            "<style>@page { margin: 0; size: 200pt 100pt } html, body { margin: 0 }</style>"), context);
        using (var measuring = context.CreateCanvas(1, 1))
            await document.LayoutAsync(measuring);
        using var canvas = await TestDocument.PaintAsync(context, document);

        Assert.True(TestDocument.HasInk(canvas, 20, 30, 1, 1), "the image should be 40pt tall");
        Assert.False(TestDocument.HasInk(canvas, 20, 45, 1, 1), "and no taller");
    }

    private static async Task<RasterCanvas> PaintAsync(string body, string page = "200pt 100pt")
    {
        var context = await TestDocument.NewContextAsync();
        context.ResourceLoader = uri => ValueTask.FromResult<RNetworkResponse?>(uri.Host == "img.test"
            ? new RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Square)), new Dictionary<string, string[]> { ["Content-Type"] = ["image/svg+xml"] })
            : null);
        var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body,
            $"<style>@page {{ margin: 0; size: {page} }} html, body {{ margin: 0 }}</style>"), context);
        using (var measuring = context.CreateCanvas(1, 1))
            await document.LayoutAsync(measuring);
        return await TestDocument.PaintAsync(context, document);
    }

    [Fact]
    public async Task AnAbsoluteImage_TakesItsPercentageHeightFromItsPositionedAncestor()
    {
        using var canvas = await PaintAsync(
            "<div style='position:relative;height:40pt'><img src='https://img.test/a.svg' style='position:absolute;top:0;left:0;height:100%'></div>");

        Assert.True(TestDocument.HasInk(canvas, 20, 30, 1, 1), "the image should be 40pt tall");
        Assert.False(TestDocument.HasInk(canvas, 20, 45, 1, 1), "and no taller");
    }

    [Fact]
    public async Task AFixedImage_TakesItsPercentageHeightFromThePage()
    {
        using var canvas = await PaintAsync(
            "<div style='height:20pt'><img src='https://img.test/a.svg' style='position:fixed;top:0;left:0;height:50%'></div>");

        Assert.True(TestDocument.HasInk(canvas, 20, 45, 1, 1), "the image should be half the 100pt page tall");
        Assert.False(TestDocument.HasInk(canvas, 20, 55, 1, 1), "and no taller");
    }

    [Fact]
    public async Task AMissingImageInAPercentageHeightCell_DoesNotGrowTheTable()
    {
        // WPT css-tables/percent-height-replaced-in-percent-cell: the table stays 60pt tall.
        using var canvas = await PaintAsync(
            "<table style='width:60pt;height:60pt;background:#000;border-spacing:0'><tr><td style='height:15pt;padding:0'></td></tr>" +
            "<tr><td style='height:100%;padding:0'><img style='width:100%;height:100%;visibility:hidden'></td></tr></table>");

        Assert.True(TestDocument.HasInk(canvas, 30, 55, 1, 1), "the table should be 60pt tall");
        Assert.False(TestDocument.HasInk(canvas, 30, 65, 1, 1), "and no taller");
    }
}
