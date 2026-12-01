using PeachBrackets;
using PeachDrawing;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration;

/// <summary>How long the documents made for <see cref="HtmlDocument.GetDisclosuresAsync"/> live: how many exist at once.</summary>
public class DisclosureTwinLifetimeTests
{
    private const string Html = "<!DOCTYPE html><html><head><style>@page { margin: 0 } summary { display: block; height: 20pt } p { margin: 0; height: 20pt }</style></head><body>"
        + "<details><summary>A</summary><p>a</p></details><details open><summary>B</summary><p>b</p></details><details open><summary>C</summary><p>c</p></details><div id=x style='height:20pt'></div></body></html>";

    private static async Task<(RasterRenderContext Context, HtmlDocument Document, RasterCanvas Measuring)> LoadAsync()
    {
        var context = new RasterRenderContext();
        await using var font = File.OpenRead(BundledFonts.Ttf);
        await context.AddFont(font, "Test Sans");
        var document = await HtmlDocument.LoadAsync(Html, context, new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 200, ViewportHeightPoints = 200 });
        var measuring = context.CreateCanvas(1, 1);
        await document.LayoutAsync(measuring);
        return (context, document, measuring);
    }

    [Fact]
    public async Task TodayEveryDisclosureKeepsADocumentAliveUntilTheNextRequestOrDispose()
    {
        var (_, document, measuring) = await LoadAsync();
        Assert.Equal(0, document.LiveDisclosureTwins);

        Assert.Equal(3, (await document.GetDisclosuresAsync(measuring)).Count);

        // One document for the closed ones opened and one for each open leaf closed.
        Assert.Equal(3, document.LiveDisclosureTwins);
        Assert.Equal(3, document.DisclosureTwinPeak);

        document.Dispose();
        Assert.Equal(0, document.LiveDisclosureTwins);
    }
}
