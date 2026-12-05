using PeachBrackets;
using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>Top-level navigation by the engine: a new page from an address, the history carried over to it, back and forward across documents, reload.</summary>
public class TopLevelNavigationTests
{
    private static readonly Dictionary<string, string> Pages = new()
    {
        ["/a.html"] = "<body style=\"margin:0;background:green\"></body>",
        ["/b.html"] = "<body style=\"margin:0;background:red\"></body>",
    };

    private static async Task<(HtmlDocument Document, RasterRenderContext Context)> LoadAsync()
    {
        var context = await TestDocument.NewContextAsync();
        context.PixelsPerPoint = 96.0 / 72.0;
        context.ResourceLoader = uri => ValueTask.FromResult<RNetworkResponse?>(uri.Host == "nav.test" && Pages.TryGetValue(uri.AbsolutePath, out var page)
            ? new RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(page)), new Dictionary<string, string[]>())
            : null);

        var options = new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 75, ViewportHeightPoints = 75 };
        options.SetMargins(0);
        return (await HtmlDocument.LoadAsync("<head><base href=\"https://nav.test/a.html\"></head>" + Pages["/a.html"], context, options), context);
    }

    private static async Task<(byte R, byte G, byte B)> ColorAsync(HtmlDocument document, RasterRenderContext context)
    {
        using (var measuring = context.CreateCanvas(1, 1))
            await document.LayoutAsync(measuring);

        var canvas = context.CreateCanvas(20, 20);
        await document.PaintPageAsync(0, canvas);
        var (r, g, b, _) = TestDocument.Pixel(canvas, 5, 5);
        return (r, g, b);
    }

    [Fact]
    public async Task NavigatingLoadsTheAddressAsANewPageThatSharesAndExtendsTheHistory()
    {
        var (first, context) = await LoadAsync();
        using var _ = first;

        using var second = await first.NavigateAsync(new Uri("https://nav.test/b.html"));

        Assert.NotNull(second);
        Assert.NotSame(first, second);
        Assert.Same(first.History, second.History);
        Assert.Equal(2, second.History.Length);
        Assert.Equal("https://nav.test/b.html", second.History.Current.Address.AbsoluteUri);
        Assert.Equal((255, 0, 0), await ColorAsync(second, context));
        Assert.Equal((0, 128, 0), await ColorAsync(first, context));
    }

    [Fact]
    public async Task GoingBackAcrossDocumentsLoadsTheEarlierPageAndKeepsTheEntries()
    {
        var (first, context) = await LoadAsync();
        using var _ = first;
        using var second = (await first.NavigateAsync(new Uri("https://nav.test/b.html")))!;

        using var back = await second.GoAsync(-1);

        Assert.NotNull(back);
        Assert.NotSame(second, back);
        Assert.Equal((0, 128, 0), await ColorAsync(back, context));
        Assert.Equal(0, back.History.Index);
        Assert.Equal(2, back.History.Length);

        using var forward = await back.GoAsync(1);
        Assert.Equal((255, 0, 0), await ColorAsync(forward!, context));
    }

    [Fact]
    public async Task AnAddressThatCannotBeReadLeavesThePageAndTheHistoryAlone()
    {
        var (first, _) = await LoadAsync();
        using var __ = first;

        Assert.Null(await first.NavigateAsync(new Uri("https://nav.test/missing.html")));
        Assert.Equal(1, first.History.Length);

        Assert.Null(await first.GoAsync(-1));
    }

    [Fact]
    public async Task AFragmentChangeKeepsTheDocumentAndReplaceKeepsTheEntryCount()
    {
        var (first, _) = await LoadAsync();
        using var __ = first;

        Assert.Same(first, await first.NavigateAsync(new Uri("https://nav.test/a.html#x")));
        Assert.Equal(2, first.History.Length);

        using var replaced = await first.NavigateAsync(new Uri("https://nav.test/b.html"), replace: true);
        Assert.Equal(2, replaced!.History.Length);
        Assert.Equal("https://nav.test/b.html", replaced.History.Current.Address.AbsoluteUri);
    }

    [Fact]
    public async Task ReloadLoadsTheCurrentAddressAgainWithTheSameHistory()
    {
        var (first, context) = await LoadAsync();
        using var __ = first;

        using var again = await first.ReloadAsync();

        Assert.NotSame(first, again);
        Assert.Same(first.History, again!.History);
        Assert.Equal(1, again.History.Length);
        Assert.Equal((0, 128, 0), await ColorAsync(again, context));
    }
}
