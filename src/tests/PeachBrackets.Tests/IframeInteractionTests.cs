using System.Net;
using PeachBrackets;
using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>What a pointer does over an iframe is done to the page the frame shows, with the point moved into that page.</summary>
public class IframeInteractionTests
{
    private const double Pt = 0.75;

    // The frame's content box starts at (10px, 10px) and is 120x80 px; the page inside has a link in its corner and a check box under it.
    private const string FramePage =
        "<style>a{display:block;width:40px;height:20px;background:rgb(0,0,255)} a:hover{background:rgb(255,0,0)}</style>" +
        "<body style='margin:0'><a href='http://example.com/target'>go</a><input type=checkbox id=box style='display:block;margin:0'></body>";

    private static async Task<(HtmlDocument Document, PeachDrawing.RasterRenderContext Context)> LoadAsync()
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
            CollectFormFields = false,
        };
        options.SetMargins(0);

        var html = $"<iframe style='position:absolute;left:10px;top:10px;width:120px;height:80px;border:0' srcdoc=\"{WebUtility.HtmlEncode(FramePage)}\"></iframe>";
        var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(html), context, options);
        using var measuring = context.CreateCanvas(1, 1);
        await document.LayoutAsync(measuring);
        return (document, context);
    }

    [Fact]
    public async Task TheCursorOverALinkInAFrame_IsThePointer()
    {
        var (document, _) = await LoadAsync();
        using (document)
        {
            Assert.Equal(CursorShape.Pointer, document.GetCursorAt(0, 20 * Pt, 15 * Pt).Shape);
            Assert.Equal(CursorShape.Default, document.GetCursorAt(0, 100 * Pt, 100 * Pt).Shape);
        }
    }

    [Fact]
    public async Task TheElementAtAPointInAFrame_IsTheFramesElement()
    {
        var (document, _) = await LoadAsync();
        using (document)
        {
            var element = document.GetElementAt(0, 20 * Pt, 15 * Pt);
            Assert.NotNull(element);
            Assert.Equal("a", element.TagName);
        }
    }

    [Fact]
    public async Task ALinkInAFrame_IsAClickableLinkOfTheEmbeddingPage()
    {
        var (document, _) = await LoadAsync();
        using (document)
        {
            var link = Assert.Single(document.Annotations.Links, l => l.Uri == "http://example.com/target");
            Assert.Equal(0, link.PageIndex);
            Assert.True(link.Bounds.Contains(20 * Pt, 15 * Pt));
            Assert.False(link.Bounds.Contains(5 * Pt, 5 * Pt));
        }
    }

    [Fact]
    public async Task HoveringALinkInAFrame_AppliesItsHoverRuleAndNamesTheRegionToRepaint()
    {
        var (document, context) = await LoadAsync();
        using (document)
        {
            using var measuring = context.CreateCanvas(1, 1);
            var result = await document.SetPointerStateAsync(0, 20 * Pt, 15 * Pt, pressed: false, measuring);

            Assert.True(result.Applied);
            Assert.Contains(result.DirtyRegions, r => r.Bounds.Contains(20 * Pt, 15 * Pt));

            using var canvas = context.CreateCanvas(200, 120);
            await document.PaintPageAsync(0, canvas);
            var (red, green, blue, _) = TestDocument.Pixel(canvas, 20, 15);
            Assert.Equal((255, 0, 0), (red, green, blue));

            // The pointer leaves the frame: the page in it is no longer hovered.
            var left = await document.SetPointerStateAsync(0, 180 * Pt, 110 * Pt, pressed: false, measuring);
            Assert.Contains(left.DirtyRegions, r => r.Bounds.Contains(20 * Pt, 15 * Pt));
            using var after = context.CreateCanvas(200, 120);
            await document.PaintPageAsync(0, after);
            var (r2, g2, b2, _) = TestDocument.Pixel(after, 20, 15);
            Assert.Equal((0, 0, 255), (r2, g2, b2));
        }
    }

    [Fact]
    public async Task ACheckBoxInAFrame_IsActivatedInTheFramesPage()
    {
        var (document, _) = await LoadAsync();
        using (document)
        {
            // The box is under the link: 20px down in the frame, 10px of margin and border from the page.
            var element = document.GetElementAt(0, 14 * Pt, 35 * Pt);
            Assert.NotNull(element);
            Assert.Equal("input", element.TagName);

            Assert.False(document.GetFormState(element)!.Value.Checked);
            var result = document.Activate(element);
            Assert.True(result.Applied);
            Assert.True(document.GetFormState(element)!.Value.Checked);
        }
    }
}
