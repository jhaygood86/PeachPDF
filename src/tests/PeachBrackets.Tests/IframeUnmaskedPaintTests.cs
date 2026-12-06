using PeachBrackets;
using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>
/// What a page of an iframe shows when it is really drawn: a fragment in its address, content that spills out of a box placed off the page, and a root background
/// that is placed against the root element and painted over the whole canvas.
/// </summary>
public class IframeUnmaskedPaintTests
{
    private static async Task<RasterCanvas> RenderAsync(string body, Func<string, string?>? serve = null, int width = 200, int height = 120)
    {
        var context = await TestDocument.NewContextAsync();
        context.PixelsPerPoint = 96.0 / 72.0;
        if (serve is not null)
        {
            context.ResourceLoader = uri => ValueTask.FromResult<RNetworkResponse?>(serve(uri.AbsolutePath) is { } page
                ? new RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(page)), new Dictionary<string, string[]>()) { FinalAddress = null }
                : null);
        }

        var options = new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = width * 0.75, ViewportHeightPoints = height * 0.75, SnapBoxDecorationsToCssPixels = true };
        options.SetMargins(0);
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body, "<base href='https://pub.test/page.html'>"), context, options);
        using (var measuring = context.CreateCanvas(1, 1))
            await document.LayoutAsync(measuring);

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

    private const string Frame = "<iframe style='position:absolute;left:0;top:0;width:100px;height:60px;border:0' src='frame.html#target'></iframe>";

    [Theory]
    [InlineData("<div style='height:200px;background:rgb(255,0,0)'></div><div id=target style='height:200px;background:rgb(0,128,0)'></div>")]
    [InlineData("<div style='height:200px;background:rgb(255,0,0)'></div><math><mtext id=target style='background:rgb(0,128,0)'>PASS</mtext></math><div style='height:200px'></div>")]
    public async Task AFrameWhoseAddressNamesAFragment_StartsAtThatElement(string page)
    {
        var canvas = await RenderAsync(Frame, _ => "<body style='margin:0'>" + page + "</body>");

        var (r, g, _) = Rgb(canvas, 2, 2);
        Assert.True(g > r, $"the frame shows the element the fragment names, not the top of its page: ({r}, {g})");
    }

    [Fact]
    public async Task AFrameWhoseFragmentNamesNothing_StartsAtTheTop()
    {
        var canvas = await RenderAsync(Frame, _ => "<body style='margin:0'><div style='height:200px;background:rgb(255,0,0)'></div></body>");

        Assert.Equal((255, 0, 0), Rgb(canvas, 2, 2));
    }

    [Fact]
    public async Task AFrameWhoseFragmentIsTheTopOfThePage_DoesNotScroll()
    {
        var canvas = await RenderAsync(Frame, _ => "<body style='margin:0'><div id=target style='height:200px;background:rgb(255,0,0)'></div><div style='height:200px;background:rgb(0,128,0)'></div></body>");

        Assert.Equal((255, 0, 0), Rgb(canvas, 2, 2));
    }

    [Theory]
    [InlineData("display:grid;grid:50px 50px / 100px 100px")]
    [InlineData("display:flex;height:50px;width:100px")]
    [InlineData("height:50px;width:100px;background:rgb(0,0,255)")]
    public async Task ContentThatSpillsOutOfABoxPlacedOffThePage_StillPaintsWhereItIsVisible(string box)
    {
        var canvas = await RenderAsync(
            $"<style>body{{margin:0}} .g{{{box};margin-left:-300px;margin-top:-200px}}</style><div class=g><div><div style='background:rgb(0,128,0);width:800px;height:600px'></div></div></div>");

        Assert.Equal((0, 128, 0), Rgb(canvas, 20, 20));
    }

    [Fact]
    public async Task AnOffPageBoxThatClipsWhatSpillsOut_PaintsNothingOfIt()
    {
        var canvas = await RenderAsync(
            "<style>body{margin:0} .g{height:50px;width:100px;overflow:hidden;margin-left:-300px;margin-top:-200px}</style><div class=g><div style='background:rgb(0,128,0);width:800px;height:600px'></div></div>");

        Assert.Equal((255, 255, 255), Rgb(canvas, 20, 20));
    }

    // The root element sits 50px in from the frame's edge and is as tall as 300px: the gradient is as tall as it, started at its top, and repeats over the canvas
    // around it, so the first 50px of the frame show the end of the tile before.
    private const string RootBackground =
        "<iframe style='position:absolute;left:0;top:0;width:200px;height:150px;border:0' srcdoc=\"<!doctype html><style>html{background:linear-gradient(rgb(0,0,255),rgb(255,255,0));height:300px;margin:50px;overflow:hidden}</style>\"></iframe>";

    [Fact]
    public async Task TheRootBackgroundOfAFrame_IsPlacedAgainstTheRootElementAndRepeatsOverTheCanvas()
    {
        var canvas = await RenderAsync(RootBackground);

        var (aboveR, _, aboveB) = Rgb(canvas, 5, 5);     // the end of the tile before the root element's: yellow
        var (startR, _, startB) = Rgb(canvas, 100, 55);   // the start of the root element's: blue
        Assert.True(aboveR > 200 && aboveB < 100, $"({aboveR}, {aboveB})");
        Assert.True(startR < 60 && startB > 190, $"({startR}, {startB})");
    }

    [Fact]
    public async Task ABackgroundThatDoesNotRepeat_KeepsItsOneBrushOverTheCanvas()
    {
        var canvas = await RenderAsync(RootBackground.Replace("overflow:hidden", "overflow:hidden;background-repeat:no-repeat"));

        var (startR, _, startB) = Rgb(canvas, 100, 55);
        Assert.True(startR < 60 && startB > 190, $"({startR}, {startB})");
    }
}
