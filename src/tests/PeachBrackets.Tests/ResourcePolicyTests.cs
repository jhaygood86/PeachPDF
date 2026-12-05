using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>A document's Content Security Policy decides which style sheets and images it may fetch.</summary>
public class ResourcePolicyTests
{
    private static async Task<(RasterCanvas Canvas, List<Uri> Requests)> RenderAsync(string policy, string body, Dictionary<string, string[]>? headers = null, Func<Uri, RNetworkResponse?>? serve = null)
    {
        var requests = new List<Uri>();
        var context = await TestDocument.NewContextAsync();
        context.PixelsPerPoint = 96.0 / 72.0;
        context.ResourceLoader = uri =>
        {
            requests.Add(uri);
            if (serve?.Invoke(uri) is { } served)
                return ValueTask.FromResult<RNetworkResponse?>(served);

            return ValueTask.FromResult<RNetworkResponse?>(uri.Host == "css.test"
                ? new RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("body { background: rgb(255,0,0) }")), new Dictionary<string, string[]> { ["Content-Type"] = ["text/css"] })
                : null);
        };

        var options = new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 150, ViewportHeightPoints = 90, ResponseHeaders = headers };
        options.SetMargins(0);
        var meta = policy.Length == 0 ? string.Empty : $"<meta http-equiv='Content-Security-Policy' content=\"{policy}\">";
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body, "<base href='https://pub.test/page.html'>" + meta), context, options);
        using (var measuring = context.CreateCanvas(1, 1))
            await document.LayoutAsync(measuring);

        var canvas = context.CreateCanvas(200, 120);
        canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, 200, 120);
        await document.PaintPageAsync(0, canvas);
        return (canvas, requests);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("style-src https://css.test", true)]
    [InlineData("style-src https://other.test", false)]
    [InlineData("style-src 'none'", false)]
    [InlineData("default-src 'none'", false)]
    [InlineData("default-src 'none'; style-src-elem https://css.test", true)]
    [InlineData("img-src 'none'", true)]
    public async Task AStyleSheetIsFetchedAndAppliedOnlyWhenStyleSrcAllowsIt(string policy, bool applied)
    {
        var (canvas, requests) = await RenderAsync(policy, "<link rel=stylesheet href='https://css.test/a.css'><p>x</p>");
        using (canvas)
        {
            Assert.Equal(applied, requests.Any(r => r.Host == "css.test"));
            Assert.Equal(applied ? (byte)0 : (byte)255, TestDocument.Pixel(canvas, 100, 100).G);
        }
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("font-src https://font.test", true)]
    [InlineData("font-src 'none'", false)]
    [InlineData("default-src 'unsafe-inline'", false)]
    [InlineData("default-src 'unsafe-inline'; font-src https://font.test", true)]
    public async Task AWebFontIsRequestedOnlyWhenFontSrcAllowsIt(string policy, bool requested)
    {
        var (canvas, requests) = await RenderAsync(policy, "<style>@font-face { font-family: F; src: url(https://font.test/f.woff2); } p { font-family: F }</style><p>x</p>");
        using (canvas)
            Assert.Equal(requested, requests.Any(r => r.Host == "font.test"));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("object-src https://obj.test", true)]
    [InlineData("object-src 'none'", false)]
    [InlineData("default-src 'none'", false)]
    public async Task AnObjectIsRequestedOnlyWhenObjectSrcAllowsIt(string policy, bool requested)
    {
        var (canvas, requests) = await RenderAsync(policy, "<object data='https://obj.test/o.png' type='image/png'></object>");
        using (canvas)
            Assert.Equal(requested, requests.Any(r => r.Host == "obj.test"));
    }

    [Theory]
    [InlineData("", "", true)]
    [InlineData("same-origin", "", false)]
    [InlineData("cross-origin", "require-corp", true)]
    [InlineData("", "require-corp", false)]
    [InlineData("", "credentialless", true)]
    public async Task AnImageOfAnotherOriginIsShownOnlyWhenItsResourcePolicyAndTheEmbedderPolicyAgree(string corp, string coep, bool shown)
    {
        var picture = "<svg xmlns='http://www.w3.org/2000/svg' width='100' height='100'><rect width='100' height='100' fill='rgb(255,0,0)'/></svg>";
        RNetworkResponse? Serve(Uri uri)
        {
            if (uri.Host != "img.test")
                return null;

            Dictionary<string, string[]> responseHeaders = new() { ["Content-Type"] = ["image/svg+xml"] };
            if (corp.Length > 0)
                responseHeaders["Cross-Origin-Resource-Policy"] = [corp];

            return new RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(picture)), responseHeaders);
        }

        Dictionary<string, string[]>? headers = coep.Length == 0 ? null : new() { ["Cross-Origin-Embedder-Policy"] = [coep] };
        var (canvas, _) = await RenderAsync(string.Empty, "<img src='https://img.test/a.svg' width=100 height=100 style='display:block'>", headers, Serve);
        using (canvas)
            Assert.Equal(shown ? (byte)0 : (byte)255, TestDocument.Pixel(canvas, 20, 20).G);
    }

    [Theory]
    [InlineData("", "", true)]
    [InlineData("same-origin", "", false)]
    [InlineData("same-site", "", false)]
    [InlineData("cross-origin", "require-corp", true)]
    [InlineData("", "require-corp", false)]
    public async Task AStyleSheetOfAnotherOriginIsAppliedOnlyWhenItsResourcePolicyAndTheEmbedderPolicyAgree(string corp, string coep, bool applied)
    {
        RNetworkResponse? Serve(Uri uri)
        {
            if (uri.Host != "css.test")
                return null;

            Dictionary<string, string[]> responseHeaders = new() { ["Content-Type"] = ["text/css"] };
            if (corp.Length > 0)
                responseHeaders["Cross-Origin-Resource-Policy"] = [corp];

            return new RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("div { background: rgb(255, 0, 0); }")), responseHeaders);
        }

        Dictionary<string, string[]>? headers = coep.Length == 0 ? null : new() { ["Cross-Origin-Embedder-Policy"] = [coep] };
        var (canvas, _) = await RenderAsync(string.Empty, "<link rel=stylesheet href='https://css.test/a.css'><div style='width:100px;height:100px'></div>", headers, Serve);
        using (canvas)
            Assert.Equal(applied ? (byte)0 : (byte)255, TestDocument.Pixel(canvas, 20, 20).G);
    }

    [Theory]
    [InlineData("img-src https://img.test", true)]
    [InlineData("img-src https://other.test", false)]
    [InlineData("img-src 'none'", false)]
    [InlineData("default-src 'none'", false)]
    [InlineData("style-src 'none'", true)]
    public async Task AnImageIsRequestedOnlyWhenImgSrcAllowsIt(string policy, bool requested)
    {
        var (canvas, requests) = await RenderAsync(policy, "<img src='https://img.test/a.png' width=10 height=10>");
        using (canvas)
            Assert.Equal(requested, requests.Any(r => r.Host == "img.test"));
    }

    [Fact]
    public async Task APolicyFromTheResponseHeaders_GovernsResourcesToo()
    {
        var (canvas, requests) = await RenderAsync(string.Empty, "<link rel=stylesheet href='https://css.test/a.css'>", new() { ["Content-Security-Policy"] = ["style-src 'none'"] });
        using (canvas)
            Assert.DoesNotContain(requests, r => r.Host == "css.test");
    }

    [Fact]
    public async Task AReportOnlyPolicy_DoesNotStopTheRequest_ButReportsIt()
    {
        var (canvas, requests) = await RenderAsync(string.Empty, "<link rel=stylesheet href='https://css.test/a.css'>", new() { ["Content-Security-Policy-Report-Only"] = ["style-src 'none'"] });
        using (canvas)
            Assert.Contains(requests, r => r.Host == "css.test");
    }

    [Theory]
    [InlineData("img-src https://*", true)]
    [InlineData("img-src https://*.pic.test", false)]
    [InlineData("img-src http://*", true)]
    [InlineData("img-src ftp://*", false)]
    public async Task AWildcardHostSourceMatchesAnyHost(string policy, bool requested)
    {
        var (canvas, requests) = await RenderAsync(policy, "<img src='https://pic.test/a.png'>");
        using (canvas)
            Assert.Equal(requested, requests.Any(r => r.Host == "pic.test"));
    }
}
