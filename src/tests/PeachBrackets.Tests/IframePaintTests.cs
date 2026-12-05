using PeachBrackets;
using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>An iframe shows the page it names or holds: loaded and laid out apart from the page that embeds it, and painted onto the same canvas.</summary>
public class IframePaintTests
{
    private static readonly (byte, byte, byte) White = (255, 255, 255);
    private static readonly (byte, byte, byte) Red = (255, 0, 0);

    private static async Task<RasterCanvas> RenderAsync(string body, int width = 200, int height = 120)
    {
        var context = await TestDocument.NewContextAsync();
        context.PixelsPerPoint = 96.0 / 72.0;

        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = width * 0.75,
            ViewportHeightPoints = height * 0.75,
            SnapBoxDecorationsToCssPixels = true,
            SnapBorderWidthsToCssPixels = true,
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

    private static (byte R, byte G, byte B) Rgb(RasterCanvas canvas, int x, int y)
    {
        var (r, g, b, _) = TestDocument.Pixel(canvas, x, y);
        return (r, g, b);
    }

    private const string RedPage = "<body style=\"margin:0;background:red\"></body>";

    // A frame whose page the network serves, with the headers it is served with.
    private static Task<RasterCanvas> RenderServedAsync(string frameSrc, params (string Name, string Value)[] headers) => RenderServedByAsync(frameSrc, string.Empty, null, headers);

    // The same, with a head the embedding page has (a meta policy) and the headers of the embedding page's own response.
    private static async Task<RasterCanvas> RenderServedByAsync(string frameSrc, string embedderHead, Dictionary<string, string[]>? embedderHeaders, params (string Name, string Value)[] headers)
    {
        var context = await TestDocument.NewContextAsync();
        context.PixelsPerPoint = 96.0 / 72.0;
        context.ResourceLoader = uri => ValueTask.FromResult<RNetworkResponse?>(uri.Host == "frames.test"
            ? new RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(RedPage)), headers.ToDictionary(h => h.Name, h => new[] { h.Value })) { FinalAddress = null }
            : null);

        var options = new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 150, ViewportHeightPoints = 90, SnapBoxDecorationsToCssPixels = true, ResponseHeaders = embedderHeaders };
        options.SetMargins(0);
        using var document = await HtmlDocument.LoadAsync(
            TestDocument.Wrap($"<iframe style='position:absolute;left:0;top:0;width:30px;height:30px;border:0' src='{frameSrc}'></iframe>", "<base href='https://pub.test/page.html'>" + embedderHead), context, options);
        using (var measuring = context.CreateCanvas(1, 1))
            await document.LayoutAsync(measuring);

        var canvas = context.CreateCanvas(200, 120);
        canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, 200, 120);
        await document.PaintPageAsync(0, canvas);
        return canvas;
    }

    [Theory]
    [InlineData("X-Frame-Options", "DENY", false)]
    [InlineData("X-Frame-Options", "SAMEORIGIN", false)]
    [InlineData("X-Frame-Options", "ALLOW-FROM https://pub.test", true)]
    [InlineData("Content-Security-Policy", "frame-ancestors 'none'", false)]
    [InlineData("Content-Security-Policy", "frame-ancestors https://pub.test", true)]
    [InlineData("Content-Security-Policy", "frame-ancestors 'self'", false)]
    [InlineData("Content-Security-Policy", "frame-ancestors *.example.com", false)]
    [InlineData("Content-Security-Policy", "frame-ancestors https://*.test", true)]
    [InlineData("Content-Security-Policy", "default-src 'self'", true)]
    public async Task AFramesResponse_SaysWhetherThePageMayShowIt(string header, string value, bool shown)
    {
        using var canvas = await RenderServedAsync("https://frames.test/f.html", (header, value));

        Assert.Equal(shown ? Red : White, Rgb(canvas, 15, 15));
    }

    [Theory]
    [InlineData("frame-src https://frames.test", true)]
    [InlineData("frame-src https://other.test", false)]
    [InlineData("frame-src 'none'", false)]
    [InlineData("child-src https://frames.test", true)]
    [InlineData("child-src https://other.test", false)]
    [InlineData("default-src https://other.test", false)]
    [InlineData("default-src https://other.test; frame-src https://frames.test", true)]
    [InlineData("frame-src https://frames.test/other/", false)]
    [InlineData("frame-src https://frames.test/f.html", true)]
    [InlineData("img-src 'none'", true)]
    public async Task APagesMetaPolicy_SaysWhichAddressesItMayFrame(string policy, bool shown)
    {
        using var canvas = await RenderServedByAsync("https://frames.test/f.html", $"<meta http-equiv='Content-Security-Policy' content=\"{policy}\">", null);

        Assert.Equal(shown ? Red : White, Rgb(canvas, 15, 15));
    }

    [Fact]
    public async Task APagesResponsePolicy_SaysWhichAddressesItMayFrame()
    {
        using var blocked = await RenderServedByAsync("https://frames.test/f.html", string.Empty, new() { ["Content-Security-Policy"] = ["frame-src 'self'"] });
        using var allowed = await RenderServedByAsync("https://frames.test/f.html", string.Empty, new() { ["content-security-policy"] = ["frame-src 'self' https://frames.test"] });

        Assert.Equal(White, Rgb(blocked, 15, 15));
        Assert.Equal(Red, Rgb(allowed, 15, 15));
    }

    [Fact]
    public async Task APagesFrameSource_IsNotCheckedForADocumentMadeInPlace()
    {
        using var canvas = await RenderAsync($"<meta http-equiv='Content-Security-Policy' content=\"frame-src 'none'\"><iframe style='position:absolute;left:10px;top:10px;width:50px;height:40px;border:0' srcdoc='{RedPage}'></iframe>");

        Assert.Equal(Red, Rgb(canvas, 11, 11));
    }

    [Fact]
    public async Task APagesPolicies_AreReadableAsTheDocumentHasThem()
    {
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions { MediaType = MediaType.Screen, ResponseHeaders = new Dictionary<string, string[]> { ["Content-Security-Policy"] = ["frame-src 'none'"] } };
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap("<p>x</p>", "<meta http-equiv='Content-Security-Policy' content=\"default-src 'self'\">"), context, options);

        Assert.False(document.ContentSecurityPolicy.IsEmpty);
        Assert.False(document.ContentSecurityPolicy.AllowsFrameSource(new Uri("https://a.test/x"), new Uri("https://pub.test/")));
    }

    [Fact]
    public async Task FrameAncestors_WinsOverXFrameOptions_WhenBothAreSent()
    {
        using var canvas = await RenderServedAsync("https://frames.test/f.html", ("X-Frame-Options", "DENY"), ("Content-Security-Policy", "frame-ancestors https://pub.test"));

        Assert.Equal(Red, Rgb(canvas, 15, 15));
    }

    [Fact]
    public async Task ASrcdocFrame_ShowsItsPageInsideItsContentBox()
    {
        using var canvas = await RenderAsync($"<iframe style='position:absolute;left:10px;top:10px;width:50px;height:40px;border:0' srcdoc='{RedPage}'></iframe>");

        Assert.Equal(Red, Rgb(canvas, 11, 11));
        Assert.Equal(Red, Rgb(canvas, 58, 48));
        Assert.Equal(White, Rgb(canvas, 9, 9));
        Assert.Equal(White, Rgb(canvas, 61, 30));
        Assert.Equal(White, Rgb(canvas, 30, 51));
    }

    [Fact]
    public async Task ADataUrlFrame_ShowsItsPage()
    {
        var url = "data:text/html," + Uri.EscapeDataString("<body style='margin:0;background:red'></body>");
        using var canvas = await RenderAsync($"<iframe style='position:absolute;left:0;top:0;width:30px;height:30px;border:0' src=\"{url}\"></iframe>");

        Assert.Equal(Red, Rgb(canvas, 15, 15));
        Assert.Equal(White, Rgb(canvas, 40, 15));
    }

    [Fact]
    public async Task AFrameThatShowsItsEmbedder_IsLeftEmpty()
    {
        // srcdoc holding another iframe of itself would not end; the depth limit stops it, and the page still renders.
        using var canvas = await RenderAsync("<iframe style='position:absolute;left:0;top:0;width:60px;height:60px;border:0' srcdoc=\"&lt;iframe srcdoc='x' style='width:20px;height:20px;border:0'&gt;&lt;/iframe&gt;\"></iframe>");

        Assert.Equal(White, Rgb(canvas, 100, 100));
    }

    [Fact]
    public async Task ANestedFrame_IsClippedToItsParentFrame()
    {
        var inner = "<iframe style='position:absolute;left:0;top:0;width:100px;height:100px;border:0' srcdoc=\"" + RedPage.Replace("\"", "&quot;") + "\"></iframe>";
        var outer = System.Net.WebUtility.HtmlEncode("<body style='margin:0'>" + inner + "</body>");
        using var canvas = await RenderAsync($"<iframe style='position:absolute;left:10px;top:10px;width:40px;height:40px;border:0' srcdoc=\"{outer}\"></iframe>");

        Assert.Equal(Red, Rgb(canvas, 20, 20));
        Assert.Equal(White, Rgb(canvas, 60, 20));
        Assert.Equal(White, Rgb(canvas, 20, 60));
    }

    [Fact]
    public async Task ANestedFrame_PaintsItsText()
    {
        var inner = "<iframe width='100' height='60' style='border:2px dashed #2874a6' srcdoc=\"" + "<body style='margin:0;font:40px sans-serif'>MMMM</body>" + "\"></iframe>";
        var outer = System.Net.WebUtility.HtmlEncode("<body style='margin:0'>" + inner + "</body>");
        using var canvas = await RenderAsync($"<iframe style='position:absolute;left:0;top:0;width:150px;height:80px;border:0' srcdoc=\"{outer}\"></iframe>", 200, 120);

        var dark = false;
        for (var y = 0; y < 60 && !dark; y++)
            for (var x = 0; x < 100 && !dark; x++)
                dark = Rgb(canvas, x, y).R < 100;

        Assert.True(dark, "the text of the nested frame was not painted");
    }

    [Fact]
    public async Task AnInlineFrame_IsLoadedAtItsWidthAndShowsItsPage()
    {
        // An inline frame has no box width (the line holds it as a word), so the width its page is laid out at has to come from the word.
        using var canvas = await RenderAsync($"<iframe width='80' height='40' style='border:2px solid blue' srcdoc='{RedPage}'></iframe>");

        Assert.Equal(Red, Rgb(canvas, 30, 20));
        Assert.Equal(Red, Rgb(canvas, 78, 38));
    }

    [Fact]
    public async Task Frames_DescribesEachFrameAndTheFramesInsideIt()
    {
        var inner = "<iframe width='40' height='30' srcdoc=\"<p>deep</p>\"></iframe>";
        var outer = System.Net.WebUtility.HtmlEncode("<body>" + inner + "<p>hi</p></body>");
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 150, ViewportHeightPoints = 90, RecordTextRuns = true };
        options.SetMargins(0);
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap($"<iframe width='100' height='80' srcdoc=\"{outer}\"></iframe><iframe width='10' height='10'></iframe>"), context, options);
        using (var measuring = context.CreateCanvas(1, 1))
            await document.LayoutAsync(measuring);

        Assert.Equal(2, document.Frames.Count);
        var first = document.Frames[0];
        Assert.Equal("srcdoc", first.Source);
        Assert.True(first.Loaded);
        Assert.Single(first.Children);
        Assert.Equal("srcdoc", first.Children[0].Source);
        Assert.True(first.Children[0].TextRuns > 0);
        Assert.False(document.Frames[1].Loaded);
    }
}
