using PeachBrackets;
using PeachDrawing;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Html;

/// <summary>Paths taken to keep a document's work from allocating: each must give what the plain path gives.</summary>
public class AllocationPathTests
{
    private static async Task<(RasterRenderContext Context, HtmlDocument Document, RasterCanvas Measuring)> LoadAsync(string html)
    {
        var context = new RasterRenderContext();
        await using var font = File.OpenRead(BundledFonts.Ttf);
        await context.AddFont(font, "Test Sans");
        var document = await HtmlDocument.LoadAsync(html, context, new HtmlDocumentOptions { PageWidthPoints = 300, PageHeightPoints = 200 });
        var measuring = context.CreateCanvas(1, 1);
        await document.LayoutAsync(measuring);
        return (context, document, measuring);
    }

    private static async Task<byte[]> PixelsAsync(RasterRenderContext context, HtmlDocument document)
    {
        var page = document.Pages[0];
        var canvas = context.CreateCanvas((int)Math.Ceiling(page.WidthPoints), (int)Math.Ceiling(page.HeightPoints));
        canvas.DrawRectangle(canvas.GetSolidBrush(PeachDrawing.Core.PaintColor.White), 0, 0, page.WidthPoints, page.HeightPoints);
        await document.PaintPageAsync(0, canvas);
        return canvas.ToPixelBuffer().PremultipliedRgba.ToArray();
    }

    private const string Box = "<div id=b style='width:100pt;height:40pt;background:#369'></div>";

    [Fact]
    public async Task AStylesheetWithAHugeDataUrlIsFollowedByOneThatParsesAsIfItWereFirst()
    {
        var huge = new string('A', 40_000);
        var (_, first, _) = await LoadAsync($"<html><head><style>.x {{ background: url(data:image/png;base64,{huge}) }} #b {{ margin: 0 }}</style></head><body style='margin:0'>{Box}<p class=x></p></body></html>");
        var (contextB, second, _) = await LoadAsync($"<html><head><style>#b {{ margin: 0 }}</style></head><body style='margin:0'>{Box}</body></html>");
        var (contextC, third, _) = await LoadAsync($"<html><head><style>#b {{ margin: 0 }}</style></head><body style='margin:0'>{Box}</body></html>");

        Assert.Single(first.Pages);
        Assert.True(first.GetElement("b") is not null);
        Assert.Equal(await PixelsAsync(contextB, second), await PixelsAsync(contextC, third));
    }

    [Fact]
    public async Task TwoFontFaceRulesWithTheSameSourceAreBothUsable()
    {
        var css = "@font-face { font-family: 'Same'; src: local('Test Sans') } @font-face { font-family: 'Twin'; src: local('Test Sans') } p { margin: 0; font-size: 12pt }";
        var (contextA, a, _) = await LoadAsync($"<html><head><style>{css} p {{ font-family: 'Same' }}</style></head><body style='margin:0'><p>hello world</p></body></html>");
        var (contextB, b, _) = await LoadAsync($"<html><head><style>{css} p {{ font-family: 'Twin' }}</style></head><body style='margin:0'><p>hello world</p></body></html>");

        Assert.Equal(await PixelsAsync(contextA, a), await PixelsAsync(contextB, b));
    }

    [Fact]
    public async Task ElementsThatShareAStyleAttributeAndOnesThatDoNotAllPaintTheirOwn()
    {
        const string Svg = "<svg width=120 height=40 xmlns='http://www.w3.org/2000/svg'>"
            + "<rect width=40 height=40 style='fill:#f00;stroke:#000'/><rect x=40 width=40 height=40 style='fill:#f00;stroke:#000'/>"
            + "<rect x=80 width=40 height=40 style='fill:#00f'/><rect x=80 width=10 height=10 style=''/><rect width=1 height=1 style='fill:'/></svg>";
        var (context, document, _) = await LoadAsync($"<html><body style='margin:0'>{Svg}</body></html>");
        var (contextB, again, _) = await LoadAsync($"<html><body style='margin:0'>{Svg}</body></html>");

        var pixels = await PixelsAsync(context, document);
        Assert.Equal(pixels, await PixelsAsync(contextB, again));
        Assert.Contains(pixels, b => b != 255);
    }

    [Fact]
    public async Task LayingOutDoesNotLeaveATransitionBehindAndAChangedStyleStillReachesThePage()
    {
        var html = "<html><head><style>#b { margin: 0; width: 100pt; height: 40pt; background: #f00; transition: background-color 1s } #b.on { background: #00f }</style></head><body style='margin:0'><div id=b></div></body></html>";
        var (context, document, measuring) = await LoadAsync(html);
        var before = await PixelsAsync(context, document);

        await document.SetAttributeAsync(document.GetElement("b")!, "class", "on", measuring);
        var after = await PixelsAsync(context, document);

        Assert.NotEqual(before, after);
    }
}
