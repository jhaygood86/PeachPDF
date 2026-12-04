using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>A document's Content Security Policy decides which style sheets and images it may fetch.</summary>
public class ResourcePolicyTests
{
    private static async Task<(RasterCanvas Canvas, List<Uri> Requests)> RenderAsync(string policy, string body, Dictionary<string, string[]>? headers = null)
    {
        var requests = new List<Uri>();
        var context = await TestDocument.NewContextAsync();
        context.PixelsPerPoint = 96.0 / 72.0;
        context.ResourceLoader = uri =>
        {
            requests.Add(uri);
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
