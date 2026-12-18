using PeachPDF.Rendering;
using PeachDrawing.PDF;
using PeachDrawing.Core;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// An image is drawn at the exact position of its content box, like the box's border and background. Its origin used to be
    /// rounded down to a whole point, so it was drawn up to 1pt up and left of its box, over the border it sits in (issue #2562).
    /// </summary>
    public class ImageContentOriginTests
    {
        private const string Png =
            "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAYAAACp8Z5+AAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAASSURBVBhXY/jPwPAfGTOQLgAAPEAf4VUKBeIAAAAASUVORK5CYII=";

        [Theory]
        [InlineData("<div style='margin:10.4pt 0 0 11.3pt;border:0.75pt solid blue;width:200pt'><img id='el' src='" + Png + "' style='display:block;width:60pt;height:30pt'></div>", 12.05, 11.15)]
        [InlineData("<img id='el' src='" + Png + "' style='position:absolute;left:13.6pt;top:50.7pt;width:60pt;height:30pt'>", 13.6, 50.7)]
        public async Task AnImage_IsDrawnAtTheExactCornerOfItsContentBox(string body, double x, double y)
        {
            var (_, draw) = await PaintAsync(body);

            Assert.Equal(x, draw.DestRect.X, 3);
            Assert.Equal(y, draw.DestRect.Y, 3);
        }

        [Fact]
        public async Task AnInlineImage_IsDrawnInsideItsBorderAndPadding()
        {
            var (img, draw) = await PaintAsync(
                "<p style='margin:7.3pt 0 0 9.55pt'>text <img id='el' src='" + Png + "' style='width:20pt;height:10pt;border:1.3pt solid red;padding:0.4pt'></p>");

            var word = ((CssBoxImage)img).ReplacedWord;
            Assert.Equal(word.Left, draw.DestRect.X, 3);
            Assert.Equal(word.Top + 1.3 + 0.4, draw.DestRect.Y, 3);
            Assert.NotEqual(System.Math.Floor(draw.DestRect.Y), draw.DestRect.Y);
        }

        private static async Task<(CssBox Image, TestRecordingGraphics.DrawImageCall Draw)> PaintAsync(string body)
        {
            var (root, container) = await BuildAndLayout($"<!DOCTYPE html><html><head></head><body style='margin:0'>{body}</body></html>");
            var img = LayoutHarness.FindById(root, "el")!;

            var g = new TestRecordingGraphics();
            FragmentPaintHarness.PaintBox(container, img, g);
            return (img, Assert.Single(g.DrawImageCalls));
        }

        private static async Task<(CssBox root, HtmlContainerInt container)> BuildAndLayout(string html)
        {
            var renderContext = new HtmlRenderContext { PixelsPerPoint = 1.0 };
            var container = new HtmlContainerInt(renderContext);
            await container.SetHtml(html, null);

            var size = new Size(595, 842);
            container.PageSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            container.MaxSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);

            using var graphics = PdfCanvas.CreateMeasuring(renderContext, size);
            await container.PerformLayout(graphics);

            Assert.NotNull(container.Root);
            return (container.Root!, container);
        }
    }
}
