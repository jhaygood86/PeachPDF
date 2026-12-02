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
    public async Task AtMostOneExtraDocumentIsAliveWhateverTheNumberOfDisclosures()
    {
        var (context, document, measuring) = await LoadAsync();
        Assert.Equal(0, document.LiveDisclosureTwins);

        var found = await document.GetDisclosuresAsync(measuring);
        Assert.Equal(3, found.Count);

        // One document for the closed ones opened and one for each open leaf closed, one at a time: the one that painted last stays for the next paint.
        Assert.Equal(1, document.LiveDisclosureTwins);
        Assert.Equal(1, document.DisclosureTwinPeak);

        foreach (var disclosure in found)
        {
            await document.PaintDisclosureAsync(disclosure, context.CreateCanvas(200, 100));
            Assert.Equal(1, document.LiveDisclosureTwins);
        }

        Assert.Equal(1, document.DisclosureTwinPeak);

        document.Dispose();
        Assert.Equal(0, document.LiveDisclosureTwins);
    }

    [Fact]
    public async Task ARelayoutDropsTheTwinAndItsDisclosures()
    {
        var (context, document, measuring) = await LoadAsync();
        var first = (await document.GetDisclosuresAsync(measuring))[0];
        Assert.Equal(1, document.LiveDisclosureTwins);

        await document.SetAttributeAsync(document.GetElement("x")!, "class", "y", measuring);

        Assert.Equal(0, document.LiveDisclosureTwins);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await document.PaintDisclosureAsync(first, context.CreateCanvas(10, 10)));
        Assert.Equal(3, (await document.GetDisclosuresAsync(measuring)).Count);
        Assert.Equal(1, document.LiveDisclosureTwins);
        Assert.Equal(1, document.DisclosureTwinPeak);
    }
}
