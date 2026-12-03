using PeachBrackets;
using PeachDrawing;
using PeachDrawing.Core;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration;

/// <summary>The disclosures of a document are read from the document itself, which is the same document after each call: there is no second one.</summary>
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

    private static string Signature(HtmlDocument document) =>
        string.Join("|", document.Pages.Select(page => $"{page.WidthPoints}x{page.HeightPoints}")) + $";{document.ContentExtent}";

    [Fact]
    public async Task TheDocumentIsTheSameAfterAskingForTheDisclosuresAndPaintingEachOfThem()
    {
        var (context, document, measuring) = await LoadAsync();
        var before = Signature(document);
        var pixels = new List<byte[]>();
        for (var i = 0; i < document.Pages.Count; i++)
            pixels.Add(await PagePixelsAsync(context, document, i));

        var found = await document.GetDisclosuresAsync(measuring);
        Assert.Equal(3, found.Count);
        Assert.Equal(before, Signature(document));

        foreach (var disclosure in found)
        {
            await document.PaintDisclosureAsync(disclosure, context.CreateCanvas(200, 100));
            Assert.Equal(before, Signature(document));
        }

        for (var i = 0; i < document.Pages.Count; i++)
        {
            var after = await PagePixelsAsync(context, document, i);
            Assert.True(pixels[i].SequenceEqual(after), $"page {i} is painted differently");
        }
    }

    [Fact]
    public async Task DisclosuresVisitedInTheirStateLookAsWhenPaintedOneByOneAndTheDocumentIsPutBack()
    {
        var (context, document, measuring) = await LoadAsync();
        var before = Signature(document);

        async Task<byte[]> DrawAsync(Func<Canvas, ValueTask> draw)
        {
            var canvas = context.CreateCanvas(200, 100);
            await draw(canvas);
            return canvas.ToPixelBuffer().PremultipliedRgba.ToArray();
        }

        // Visited before the document was ever listed: each state is laid out once and drawn from inside the visit.
        var together = new List<byte[]>();
        var visited = await document.VisitDisclosuresAsync(measuring, async disclosure =>
        {
            together.Add(await DrawAsync(canvas => document.PaintDisclosureAsync(disclosure, canvas)));
            if (disclosure.InitiallyOpen)
                together.Add(await DrawAsync(canvas => document.PaintDisclosureHeadingAsync(disclosure, canvas)));
        });

        Assert.Equal(3, visited.Count);
        Assert.Equal(before, Signature(document));

        // Drawn one by one afterwards, each putting the document in its state and back.
        var apart = new List<byte[]>();
        foreach (var disclosure in visited)
        {
            apart.Add(await DrawAsync(canvas => document.PaintDisclosureAsync(disclosure, canvas)));
            if (disclosure.InitiallyOpen)
                apart.Add(await DrawAsync(canvas => document.PaintDisclosureHeadingAsync(disclosure, canvas)));
        }

        Assert.Equal(apart.Count, together.Count);
        for (var i = 0; i < apart.Count; i++)
            Assert.True(apart[i].SequenceEqual(together[i]), $"drawing {i} differs");

        // Visited again from the listing it already has.
        var again = new List<byte[]>();
        await document.VisitDisclosuresAsync(measuring, async disclosure =>
        {
            again.Add(await DrawAsync(canvas => document.PaintDisclosureAsync(disclosure, canvas)));
            if (disclosure.InitiallyOpen)
                again.Add(await DrawAsync(canvas => document.PaintDisclosureHeadingAsync(disclosure, canvas)));
        });

        Assert.Equal(apart.Count, again.Count);
        for (var i = 0; i < apart.Count; i++)
            Assert.True(apart[i].SequenceEqual(again[i]), $"revisited drawing {i} differs");

        Assert.Equal(before, Signature(document));
    }

    [Fact]
    public async Task ARelayoutDropsTheDisclosures()
    {
        var (context, document, measuring) = await LoadAsync();
        var first = (await document.GetDisclosuresAsync(measuring))[0];

        await document.SetAttributeAsync(document.GetElement("x")!, "class", "y", measuring);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await document.PaintDisclosureAsync(first, context.CreateCanvas(10, 10)));
        Assert.Equal(3, (await document.GetDisclosuresAsync(measuring)).Count);
    }

    private static async Task<byte[]> PagePixelsAsync(RasterRenderContext context, HtmlDocument document, int index)
    {
        var page = document.Pages[index];
        var canvas = context.CreateCanvas((int)Math.Ceiling(page.WidthPoints), (int)Math.Ceiling(page.HeightPoints));
        canvas.DrawRectangle(canvas.GetSolidBrush(PeachDrawing.Core.PaintColor.White), 0, 0, page.WidthPoints, page.HeightPoints);
        await document.PaintPageAsync(index, canvas);
        return canvas.ToPixelBuffer().PremultipliedRgba.ToArray();
    }
}
