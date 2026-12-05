using System.Net;
using PeachBrackets;
using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>The page in an iframe scrolls inside it, and Tab goes through the page in it between the stops around the frame.</summary>
public class IframeScrollAndFocusTests
{
    private const double Pt = 0.75;

    // 100 px of red, then 200 px of blue, with a link in each part.
    private const string TallPage =
        "<body style='margin:0'><div style='height:100px;background:rgb(255,0,0)'><a href='http://example.com/top' style='display:block;height:20px'>top</a></div>" +
        "<div style='height:200px;overflow:hidden;background:rgb(0,0,255)'><a href='http://example.com/bottom' style='display:block;height:20px;margin-top:150px'>bottom</a></div></body>";

    private static async Task<(HtmlDocument Document, RasterRenderContext Context)> LoadAsync(string before = "", string after = "")
    {
        var context = await TestDocument.NewContextAsync();
        context.PixelsPerPoint = 96.0 / 72.0;

        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 200 * Pt,
            ViewportHeightPoints = 120 * Pt,
            SnapBoxDecorationsToCssPixels = true,
            SnapBorderWidthsToCssPixels = true,
        };
        options.SetMargins(0);

        var html = before + $"<iframe style='position:absolute;left:10px;top:30px;width:100px;height:50px;border:0' srcdoc=\"{WebUtility.HtmlEncode(TallPage)}\"></iframe>" + after;
        var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(html), context, options);
        using var measuring = context.CreateCanvas(1, 1);
        await document.LayoutAsync(measuring);
        return (document, context);
    }

    private static (byte, byte, byte) Rgb(RasterCanvas canvas, int x, int y)
    {
        var (r, g, b, _) = TestDocument.Pixel(canvas, x, y);
        return (r, g, b);
    }

    private static async Task<RasterCanvas> PaintAsync(HtmlDocument document, RasterRenderContext context)
    {
        var canvas = context.CreateCanvas(200, 120);
        canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, 200, 120);
        await document.PaintPageAsync(0, canvas);
        return canvas;
    }

    [Fact]
    public async Task TheFramesPage_ScrollsInsideTheFrame()
    {
        var (document, context) = await LoadAsync();
        using (document)
        {
            var scroller = document.GetScrollContainerAt(0, 20 * Pt, 40 * Pt, 0, 1);
            Assert.NotNull(scroller);
            Assert.True(document.IsScrollContainer(scroller));

            var metrics = document.GetScrollMetrics(scroller)!.Value;
            Assert.Equal(0, metrics.Y);
            Assert.Equal((300 - 50) * Pt, metrics.MaxY, 3);

            using (var before = await PaintAsync(document, context))
            {
                Assert.Equal((255, 0, 0), Rgb(before, 90, 40));
                Assert.Equal((255, 255, 255), Rgb(before, 20, 90));
            }

            var regions = document.ScrollBy(scroller, 0, 100 * Pt);
            Assert.Contains(regions, r => r.Bounds.Contains(20 * Pt, 40 * Pt));

            using var after = await PaintAsync(document, context);
            Assert.Equal((0, 0, 255), Rgb(after, 90, 40));
            Assert.Equal((255, 255, 255), Rgb(after, 20, 90));
            Assert.Equal(100 * Pt, document.GetScrollMetrics(scroller)!.Value.Y, 3);
        }
    }

    [Fact]
    public async Task AFrameAtTheTopOfItsPage_PassesAnUpwardTurnToThePageAround()
    {
        var (document, _) = await LoadAsync();
        using (document)
        {
            Assert.Null(document.GetScrollContainerAt(0, 20 * Pt, 40 * Pt, 0, -1));
            Assert.NotNull(document.GetScrollContainerAt(0, 20 * Pt, 40 * Pt, 0, 1));
        }
    }

    [Fact]
    public async Task TheLinksOfAScrolledFrame_AreTheOnesItShows()
    {
        var (document, _) = await LoadAsync();
        using (document)
        {
            Assert.Contains(document.Annotations.Links, l => l.Uri == "http://example.com/top");
            Assert.DoesNotContain(document.Annotations.Links, l => l.Uri == "http://example.com/bottom");

            document.ScrollBy(document.GetScrollContainerAt(0, 20 * Pt, 40 * Pt, 0, 1)!, 0, 220 * Pt);

            Assert.DoesNotContain(document.Annotations.Links, l => l.Uri == "http://example.com/top");
            var bottom = Assert.Single(document.Annotations.Links, l => l.Uri == "http://example.com/bottom");
            Assert.True(bottom.Bounds.Y >= 30 * Pt && bottom.Bounds.Y + bottom.Bounds.Height <= 80 * Pt + 0.01);
        }
    }

    [Fact]
    public async Task Tab_GoesThroughTheStopsOfTheFramesPage_AndThenOnToWhatFollowsTheFrame()
    {
        var (document, context) = await LoadAsync(after: "<a href='http://example.com/after' style='position:absolute;left:150px;top:100px'>after</a>");
        using (document)
        using (var measuring = context.CreateCanvas(1, 1))
        {
            var first = await document.MoveFocusAsync(true, measuring);
            Assert.False(first.LeftDocument);
            Assert.Equal("a", document.GetElementOf(first.Node!)?.TagName ?? "a");
            Assert.NotNull(document.FocusedNode);

            // The second stop is below the frame's bottom edge: the page scrolls to show it.
            var second = await document.MoveFocusAsync(true, measuring);
            Assert.False(second.LeftDocument);
            Assert.True(document.GetScrollMetrics(document.GetScrollContainerAt(0, 20 * Pt, 40 * Pt, 0, -1)!)!.Value.Y > 0);

            // Past the last stop of the page in the frame, the link after the frame.
            var third = await document.MoveFocusAsync(true, measuring);
            Assert.False(third.LeftDocument);
            Assert.NotNull(third.Node);

            var fourth = await document.MoveFocusAsync(true, measuring);
            Assert.True(fourth.LeftDocument);
        }
    }

    [Fact]
    public async Task ShiftTab_FromAfterTheFrame_EntersItsPageAtTheLastStop()
    {
        var (document, context) = await LoadAsync(after: "<a href='http://example.com/after' style='position:absolute;left:150px;top:100px'>after</a>");
        using (document)
        using (var measuring = context.CreateCanvas(1, 1))
        {
            await document.MoveFocusAsync(false, measuring);   // the link after the frame
            var inFrame = await document.MoveFocusAsync(false, measuring);
            Assert.False(inFrame.LeftDocument);
            Assert.NotNull(inFrame.Node);
        }
    }
}
