using PeachDrawing;
using PeachBrackets;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary><c>loading=lazy</c> iframes of a screen document: not fetched until the viewport comes near.</summary>
public class LazyFrameTests
{
    private static async Task<(HtmlDocument Document, RasterRenderContext Context, List<Uri> Requested)> LoadAsync(string frameAttributes, string spacer = "5000px")
    {
        var context = await TestDocument.NewContextAsync();
        context.PixelsPerPoint = 96.0 / 72.0;
        var requested = new List<Uri>();
        context.ResourceLoader = uri =>
        {
            requested.Add(uri);
            return ValueTask.FromResult<RNetworkResponse?>(new RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<body style='background:red'></body>")), new Dictionary<string, string[]>()));
        };

        var options = new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 150, ViewportHeightPoints = 75 };
        options.SetMargins(0);
        var document = await HtmlDocument.LoadAsync(TestDocument.Wrap($"<div style='height:{spacer}'></div><iframe {frameAttributes} src='https://lazy.test/f.html' style='width:100px;height:50px;border:0'></iframe>", "<base href='https://lazy.test/p.html'>"), context, options);
        using var canvas = context.CreateCanvas(1, 1);
        await document.LayoutAsync(canvas);
        return (document, context, requested);
    }

    [Fact]
    public async Task AFarLazyFrameIsNotFetchedUntilTheViewportComesNearAndThenIsLoaded()
    {
        var (document, context, requested) = await LoadAsync("loading=lazy");
        using var _ = document;

        Assert.Empty(requested);
        Assert.True(document.HasDeferredFrames);
        Assert.Equal("deferred", Assert.Single(document.Frames).Source);
        Assert.False(Assert.Single(document.Frames).Loaded);

        using var canvas = context.CreateCanvas(1, 1);
        Assert.Empty(await document.LoadDeferredFramesAsync(canvas));
        Assert.Empty(requested);

        document.SetViewport(new PeachDrawing.Core.Rect(0, 3000, 150, 75));
        var regions = await document.LoadDeferredFramesAsync(canvas);

        Assert.Equal([new Uri("https://lazy.test/f.html")], requested);
        Assert.NotEmpty(regions);
        Assert.False(document.HasDeferredFrames);
        Assert.True(Assert.Single(document.Frames).Loaded);
    }

    [Theory]
    [InlineData("", "5000px")]
    [InlineData("loading=eager", "5000px")]
    [InlineData("loading=lazy", "10px")]
    public async Task AFrameThatIsNotLazyOrIsNearTheViewportLoadsWithTheDocument(string attributes, string spacer)
    {
        var (document, _, requested) = await LoadAsync(attributes, spacer);
        using var _1 = document;

        Assert.Single(requested);
        Assert.False(document.HasDeferredFrames);
    }
}
