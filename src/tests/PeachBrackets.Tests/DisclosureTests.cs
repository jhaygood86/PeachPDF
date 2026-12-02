using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>
/// What <see cref="HtmlDocument.GetDisclosuresAsync"/> offers and what <see cref="HtmlDocument.PaintDisclosureAsync"/> draws, checked against documents
/// loaded the way the reader's choice would make them: the content of a closed <c>details</c> is a region of the same page loaded with it open, and the
/// content of an open one is a region of the page loaded with it closed. Each number is read off a reference document, never written down.
/// </summary>
public class DisclosureTests
{
    private const string Head = "<style>summary { display: block; background: rgb(0,0,255); height: 20pt } p { margin: 0; height: 20pt; background: rgb(255,0,0) } .g { background: rgb(0,255,0) } .after { height: 20pt; background: rgb(0,255,0) }</style>";

    private static HtmlDocumentOptions Screen() => new() { MediaType = MediaType.Screen, ViewportHeightPoints = 200 };

    private static async Task<(RasterRenderContext Context, HtmlDocument Document, RasterCanvas Measuring)> LoadAsync(string body, HtmlDocumentOptions? options = null)
    {
        var (context, document) = await TestDocument.LoadAsync(TestDocument.Wrap("<style>@page { margin: 0 }</style>" + body, Head), options ?? Screen());
        return (context, document, context.CreateCanvas(1, 1));
    }

    private static byte[] Crop(RasterCanvas canvas, Rect region)
    {
        var buffer = canvas.ToPixelBuffer();
        var x = (int)Math.Round(region.X);
        var y = (int)Math.Round(region.Y);
        var width = (int)Math.Round(region.Width);
        var height = (int)Math.Round(region.Height);
        var bytes = new byte[width * height * 4];
        for (var row = 0; row < height; row++)
            buffer.PremultipliedRgba.Span.Slice(((y + row) * buffer.Width + x) * 4, width * 4).CopyTo(bytes.AsSpan(row * width * 4, width * 4));

        return bytes;
    }

    private static byte[] Whole(RasterCanvas canvas) => Crop(canvas, new Rect(0, 0, canvas.ToPixelBuffer().Width, canvas.ToPixelBuffer().Height));

    private static async Task<RasterCanvas> ContentOfAsync(RasterRenderContext context, HtmlDocument document, PageDisclosure disclosure)
    {
        var canvas = context.CreateCanvas((int)Math.Round(disclosure.ContentBounds.Width), (int)Math.Round(disclosure.ContentBounds.Height));
        await document.PaintDisclosureAsync(disclosure, canvas);
        return canvas;
    }

    private static async Task<RasterCanvas> HeadingOfAsync(RasterRenderContext context, HtmlDocument document, PageDisclosure disclosure)
    {
        var canvas = context.CreateCanvas((int)Math.Round(disclosure.ToggleBounds.Width), (int)Math.Round(disclosure.ToggleBounds.Height));
        await document.PaintDisclosureHeadingAsync(disclosure, canvas);
        return canvas;
    }

    [Fact]
    public async Task AClosedDetailsIsOfferedWithTheBoundsAndPixelsOfTheOpenPage()
    {
        const string Rest = "<div class=after id=after></div>";
        var (context, closed, measuring) = await LoadAsync("<details><summary>T</summary><p>c</p></details>" + Rest);
        var (openContext, open, openMeasuring) = await LoadAsync("<details open><summary>T</summary><p>c</p></details>" + Rest);

        var disclosure = Assert.Single(await closed.GetDisclosuresAsync(measuring));
        var opened = open.GetElementBounds("after")!.Value;
        var closedAfter = closed.GetElementBounds("after")!.Value;

        Assert.False(disclosure.InitiallyOpen);
        Assert.Equal(0, disclosure.PageIndex);
        Assert.Equal(0, disclosure.ToggleBounds.Y);
        Assert.Equal(20, disclosure.ToggleBounds.Height);
        Assert.Equal(40, disclosure.ContentBounds.Height);
        Assert.Equal(opened.Y - closedAfter.Y, disclosure.ContentBounds.Height - disclosure.ToggleBounds.Height);
        Assert.Equal(Crop(await TestDocument.PaintAsync(openContext, open), disclosure.ContentBounds), Whole(await ContentOfAsync(context, closed, disclosure)));
    }

    [Fact]
    public async Task AnOpenLeafDetailsIsOfferedWithTheClosedPageAsItsContent()
    {
        const string Rest = "<div class=after></div><div class=after></div>";
        var (context, open, measuring) = await LoadAsync("<details open><summary>T</summary><p>c</p></details>" + Rest);
        var (closedContext, closed, _) = await LoadAsync("<details><summary>T</summary><p>c</p></details>" + Rest);

        var disclosure = Assert.Single(await open.GetDisclosuresAsync(measuring));
        var closedPage = await TestDocument.PaintAsync(closedContext, closed);

        Assert.True(disclosure.InitiallyOpen);
        Assert.Equal(0, disclosure.ToggleBounds.Y);
        Assert.Equal(20, disclosure.ToggleBounds.Height);
        Assert.Equal(disclosure.ToggleBounds.Bottom, disclosure.ContentBounds.Y);
        Assert.Equal(Crop(closedPage, disclosure.ContentBounds), Whole(await ContentOfAsync(context, open, disclosure)));
        Assert.Equal(Crop(closedPage, disclosure.ToggleBounds), Whole(await HeadingOfAsync(context, open, disclosure)));
    }

    [Fact]
    public async Task EachClosedDetailsOpensAloneAndTheOpenOnesComeFirst()
    {
        const string Body = "<details id=a><summary>A</summary><p>a</p></details><details id=b open><summary>B</summary><p>b</p></details><details id=c><summary>C</summary><p>c</p></details><div class=after></div>";
        var (context, document, measuring) = await LoadAsync(Body);

        var found = await document.GetDisclosuresAsync(measuring);

        Assert.Equal([true, false, false], found.Select(d => d.InitiallyOpen));
        Assert.Equal(20, found[0].ToggleBounds.Y);

        // Opening one leaves the others as they are in the page: its reference has only its own details open.
        foreach (var (disclosure, id) in found.Skip(1).Zip(new[] { "a", "c" }))
        {
            var reference = Body.Replace($"id={id}>", $"id={id} open>");
            var (referenceContext, referenceDocument, _) = await LoadAsync(reference);
            Assert.Equal(Crop(await TestDocument.PaintAsync(referenceContext, referenceDocument), disclosure.ContentBounds), Whole(await ContentOfAsync(context, document, disclosure)));
        }
    }

    [Fact]
    public async Task ADetailsInsideAClosedOneIsNotOfferedAndAnOpenOneHoldingAnotherIsNot()
    {
        var (context, nested, measuring) = await LoadAsync("<details><summary>A</summary><details><summary>B</summary><p>x</p></details></details><div class=after></div>");
        var (referenceContext, reference, _) = await LoadAsync("<details open><summary>A</summary><details><summary>B</summary><p>x</p></details></details><div class=after></div>");

        var disclosure = Assert.Single(await nested.GetDisclosuresAsync(measuring));

        // The inner one is closed in the opened outer, as the page it is part of has it.
        Assert.Equal(40, disclosure.ContentBounds.Height);
        Assert.Equal(Crop(await TestDocument.PaintAsync(referenceContext, reference), disclosure.ContentBounds), Whole(await ContentOfAsync(context, nested, disclosure)));

        var (_, holder, holderMeasuring) = await LoadAsync("<details open><summary>A</summary><details open><summary>B</summary><p>x</p></details></details>");
        Assert.Empty(await holder.GetDisclosuresAsync(holderMeasuring));
    }

    [Fact]
    public async Task AnOpenDetailsInsideAnOpenOneIsNotOfferedForCollapsing()
    {
        // Only a leaf that is not inside another details is offered, so the page with an open one nested in an open one offers nothing.
        var (_, open, measuring) = await LoadAsync("<details open><summary>A</summary><details open><summary>B</summary><p>x</p></details></details><div class=after></div>");

        Assert.Empty(await open.GetDisclosuresAsync(measuring));
    }

    [Fact]
    public async Task ADetailsOnALaterPageIsOfferedOnThatPage()
    {
        var options = new HtmlDocumentOptions { MediaType = MediaType.Print, PageWidthPoints = 200, PageHeightPoints = 100 };
        options.SetMargins(0);
        const string Body = "<div class=after></div><div class=after></div><div class=after></div><div class=after></div><div class=after></div><details><summary>T</summary><p>c</p></details>";
        var (context, document, measuring) = await LoadAsync(Body, options);

        var disclosure = Assert.Single(await document.GetDisclosuresAsync(measuring));
        var referenceOptions = new HtmlDocumentOptions { MediaType = MediaType.Print, PageWidthPoints = 200, PageHeightPoints = 100 };
        referenceOptions.SetMargins(0);
        var (referenceContext, reference, _) = await LoadAsync(Body.Replace("<details>", "<details open>"), referenceOptions);

        Assert.True(disclosure.PageIndex >= 1, "the details is not on the first page");
        Assert.Equal(Crop(await TestDocument.PaintAsync(referenceContext, reference, disclosure.PageIndex), disclosure.ContentBounds), Whole(await ContentOfAsync(context, document, disclosure)));
    }

    [Fact]
    public async Task TheHostsOpenChangeMovesTheOtherDisclosuresAndIsKept()
    {
        const string Body = "<details id=a><summary>A</summary><p>a</p></details><details id=b><summary>B</summary><p>b</p></details><div class=after></div>";
        var (context, document, measuring) = await LoadAsync(Body);
        await document.SetOpenAsync(document.GetElement("a")!, true, measuring);
        var (referenceContext, reference, _) = await LoadAsync(Body.Replace("id=a>", "id=a open>").Replace("id=b>", "id=b open>"));

        var found = await document.GetDisclosuresAsync(measuring);

        // The first is open now and is offered for collapsing; the second sits under its content and opens in that page.
        Assert.Equal([true, false], found.Select(d => d.InitiallyOpen));
        Assert.Equal(document.GetElementBounds("b")!.Value.Y, found[1].ToggleBounds.Y);
        Assert.Equal(Crop(await TestDocument.PaintAsync(referenceContext, reference), found[1].ContentBounds), Whole(await ContentOfAsync(context, document, found[1])));
    }

    [Fact]
    public async Task ADisclosureAfterAnAttributeEditShowsTheEdit()
    {
        // The twin is made from the source and the host's edits to the page: the class the host gave the details makes its paragraph green when opened.
        const string Style = "<style>.hot p { background: rgb(0,255,0) }</style>";
        const string Rest = "<div class=after></div>";
        var (context, document, measuring) = await LoadAsync(Style + "<details id=d><summary>T</summary><p>c</p></details>" + Rest);
        Assert.True((await document.AddClassAsync(document.GetElement("d")!, "hot", measuring)).Applied);
        var (referenceContext, reference, _) = await LoadAsync(Style + "<details class=hot open><summary>T</summary><p>c</p></details>" + Rest);

        var disclosure = Assert.Single(await document.GetDisclosuresAsync(measuring));

        Assert.Equal(Crop(await TestDocument.PaintAsync(referenceContext, reference), disclosure.ContentBounds), Whole(await ContentOfAsync(context, document, disclosure)));
    }

    [Fact]
    public async Task AnEditToAnOpenDetailsShowsInTheCollapsedPage()
    {
        // The collapsed page is the page as it is now but for the one details: the class the host gave the one after it is in it.
        const string Style = "<style>.hot { background: rgb(255,255,0) }</style>";
        var (context, document, measuring) = await LoadAsync(Style + "<details open><summary>T</summary><p>c</p></details><div id=x class=after></div>");
        Assert.True((await document.AddClassAsync(document.GetElement("x")!, "hot", measuring)).Applied);
        var (referenceContext, reference, _) = await LoadAsync(Style + "<details><summary>T</summary><p>c</p></details><div class='after hot'></div>");

        var disclosure = Assert.Single(await document.GetDisclosuresAsync(measuring));

        Assert.Equal(Crop(await TestDocument.PaintAsync(referenceContext, reference), disclosure.ContentBounds), Whole(await ContentOfAsync(context, document, disclosure)));
    }

    [Fact]
    public async Task ADocumentWithNoDetailsOrNoLayoutIsRefusedOrEmpty()
    {
        var (_, plain, measuring) = await LoadAsync("<p>x</p>");
        Assert.Empty(await plain.GetDisclosuresAsync(measuring));

        var (_, unlaidOut) = await TestDocument.LoadAsync(TestDocument.Wrap("<details><summary>T</summary></details>", Head), Screen(), layout: false);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await unlaidOut.GetDisclosuresAsync(measuring));
    }

    [Fact]
    public async Task ARelaidOutDocumentOffersTheSameDisclosuresAgain()
    {
        var (context, document, measuring) = await LoadAsync("<details><summary>T</summary><p>c</p></details><div id=x class=after></div>");
        var first = Assert.Single(await document.GetDisclosuresAsync(measuring));
        var before = Whole(await ContentOfAsync(context, document, first));

        await document.AddClassAsync(document.GetElement("x")!, "g", measuring);
        var second = Assert.Single(await document.GetDisclosuresAsync(measuring));

        Assert.NotSame(first, second);
        Assert.Equal(first.ContentBounds, second.ContentBounds);
        Assert.Equal(before, Whole(await ContentOfAsync(context, document, second)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await document.PaintDisclosureAsync(first, context.CreateCanvas(10, 10)));
    }
}
