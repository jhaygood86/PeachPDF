using PeachPDF.Rendering;
using PeachDrawing.PDF;
using PeachDrawing.Core;
using PeachBrackets.Css;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using PeachDrawing.PDF.Engine.Drawing;
using PeachPDF.Tests.TestSupport;
using PeachBrackets.Svg;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// End-to-end coverage for CSS <c>image-rendering</c> (CSS Images 3 §5.3): the keyword reaches each image painter as the
    /// sampling it asks the canvas for. A recording graphics captures the <see cref="ImageSampling"/> of every image draw, so
    /// the assertions are on what the painters actually requested, not merely that painting completed.
    /// </summary>
    public class ImageRenderingIntegrationTests
    {
        private const string Png =
            "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAIAAAAmkwkpAAAAE0lEQVR4nGM8YWTEAANMcBZeDgA8MgE0GRiVCQAAAABJRU5ErkJggg==";

        private sealed class SamplingRecorder : TestRecordingGraphics
        {
            public List<ImageSampling> Samplings { get; } = [];

            public override void DrawImage(Image image, Rect destRect, ImageSampling sampling)
            {
                Samplings.Add(sampling);
                base.DrawImage(image, destRect, sampling);
            }

            public override void DrawImage(Image image, Rect destRect, Rect srcRect, ImageSampling sampling)
            {
                Samplings.Add(sampling);
                base.DrawImage(image, destRect, srcRect, sampling);
            }
        }

        private static async Task<SamplingRecorder> PaintAsync(string body)
        {
            var renderContext = new HtmlRenderContext { PixelsPerPoint = 1.0 };
            var container = new HtmlContainerInt(renderContext);
            await container.SetHtml($"<!DOCTYPE html><html><head></head><body style='margin:0'>{body}</body></html>", null);

            var size = new Size(595, 842);
            container.PageSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            container.MaxSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            using var graphics = PdfCanvas.CreateMeasuring(renderContext, size);
            await container.PerformLayout(graphics);

            var recorder = new SamplingRecorder();
            FragmentPaintHarness.PaintBox(container, container.Root!, recorder);
            return recorder;
        }

        private static string Img(string style) => $"<img style='width:40pt;height:40pt;{style}' src='{Png}'>";

        private static string Bg(string style) =>
            $"<div style='width:40pt;height:40pt;background-image:url({Png});{style}'></div>";

        [Theory]
        [InlineData("", ImageSampling.Automatic)]
        [InlineData("image-rendering:auto", ImageSampling.Automatic)]
        [InlineData("image-rendering:smooth", ImageSampling.Bilinear)]
        [InlineData("image-rendering:high-quality", ImageSampling.Bicubic)]
        [InlineData("image-rendering:crisp-edges", ImageSampling.Nearest)]
        [InlineData("image-rendering:pixelated", ImageSampling.Pixelated)]
        [InlineData("image-rendering:bogus", ImageSampling.Automatic)]
        [InlineData("image-rendering:optimizeSpeed", ImageSampling.Nearest)]
        [InlineData("image-rendering:optimizeQuality", ImageSampling.Bilinear)]
        public async Task Img_RequestsTheSamplingItsImageRenderingNames(string style, ImageSampling expected)
        {
            var g = await PaintAsync(Img(style));

            Assert.Equal(expected, Assert.Single(g.Samplings));
        }

        [Fact]
        public async Task ImageRendering_IsInherited()
        {
            var g = await PaintAsync($"<div style='image-rendering:pixelated'>{Img("")}</div>");

            Assert.Equal(ImageSampling.Pixelated, Assert.Single(g.Samplings));
        }

        [Fact]
        public async Task ImageRendering_AChildCanOverrideItsParent()
        {
            var g = await PaintAsync($"<div style='image-rendering:pixelated'>{Img("image-rendering:smooth")}</div>");

            Assert.Equal(ImageSampling.Bilinear, Assert.Single(g.Samplings));
        }

        [Fact]
        public async Task Background_NoRepeat_IsAutomaticUnlessAsked()
        {
            var plain = await PaintAsync(Bg("background-repeat:no-repeat"));
            var pixelated = await PaintAsync(Bg("background-repeat:no-repeat;image-rendering:pixelated"));

            Assert.Equal(ImageSampling.Automatic, Assert.Single(plain.Samplings));
            Assert.Equal(ImageSampling.Pixelated, Assert.Single(pixelated.Samplings));
        }

        [Fact]
        public async Task Background_Repeating_IsCrispByDefaultSoTilesMeetWithoutASeam()
        {
            var g = await PaintAsync(Bg("background-repeat:repeat;background-size:20pt 20pt"));

            // Crisp when enlarged, but still smooth when a tile is shrunk (as it was before the sampling was a parameter).
            Assert.NotEmpty(g.Samplings);
            Assert.All(g.Samplings, s => Assert.Equal(ImageSampling.Pixelated, s));
        }

        [Fact]
        public async Task Background_Repeating_AnExplicitImageRenderingWins()
        {
            var g = await PaintAsync(Bg("background-repeat:repeat;background-size:20pt 20pt;image-rendering:high-quality"));

            Assert.All(g.Samplings, s => Assert.Equal(ImageSampling.Bicubic, s));
        }

        [Fact]
        public async Task BorderImage_IsCrispByDefaultAndHonoursImageRendering()
        {
            var style = $"width:40pt;height:40pt;border:8pt solid black;border-image-source:url({Png});border-image-slice:1;border-image-width:8pt";
            var plain = await PaintAsync($"<div style='{style}'></div>");
            var smooth = await PaintAsync($"<div style='{style};image-rendering:smooth'></div>");

            Assert.NotEmpty(plain.Samplings);
            Assert.All(plain.Samplings, s => Assert.Equal(ImageSampling.Pixelated, s));
            Assert.All(smooth.Samplings, s => Assert.Equal(ImageSampling.Bilinear, s));
        }

        private static string SvgImage(string imageAttrs, string svgAttrs = "", string groupAttrs = "") =>
            $"<svg xmlns='http://www.w3.org/2000/svg' width='40pt' height='40pt' viewBox='0 0 40 40' {svgAttrs}><g {groupAttrs}><image width='40' height='40' href='{Png}' {imageAttrs}/></g></svg>";

        /// <summary>Builds and paints <paramref name="markup"/> as a standalone SVG document (not inline in HTML).</summary>
        private static SamplingRecorder PaintStandaloneSvg(string markup)
        {
            var renderContext = new HtmlRenderContext { PixelsPerPoint = 1.0 };
            var document = SvgTreeBuilder.Build(new XElementSvgSourceNode(XDocument.Parse(markup).Root!), renderContext);
            var recorder = new SamplingRecorder();
            SvgRenderer.RenderInto(recorder, document, new Rect(0, 0, 40, 40));
            return recorder;
        }

        [Theory]
        [InlineData("", ImageSampling.Automatic)]
        [InlineData("image-rendering='pixelated'", ImageSampling.Pixelated)]
        [InlineData("image-rendering='crisp-edges'", ImageSampling.Nearest)]
        [InlineData("style='image-rendering:pixelated'", ImageSampling.Pixelated)]
        [InlineData("image-rendering='optimizeSpeed'", ImageSampling.Nearest)]
        [InlineData("image-rendering='optimizeQuality'", ImageSampling.Bilinear)]
        [InlineData("image-rendering='bogus'", ImageSampling.Automatic)]
        public async Task SvgImage_RequestsTheSamplingItsImageRenderingNames(string imageAttrs, ImageSampling expected)
        {
            var g = await PaintAsync(SvgImage(imageAttrs));

            Assert.Equal(expected, Assert.Single(g.Samplings));
        }

        [Fact]
        public async Task SvgImage_InheritsImageRenderingFromTheSvgAndAGroup()
        {
            var fromSvg = await PaintAsync(SvgImage("", svgAttrs: "image-rendering='pixelated'"));
            var fromGroup = await PaintAsync(SvgImage("", groupAttrs: "style='image-rendering:crisp-edges'"));
            var overridden = await PaintAsync(SvgImage("image-rendering='smooth'", svgAttrs: "image-rendering='pixelated'"));

            Assert.Equal(ImageSampling.Pixelated, Assert.Single(fromSvg.Samplings));
            Assert.Equal(ImageSampling.Nearest, Assert.Single(fromGroup.Samplings));
            Assert.Equal(ImageSampling.Bilinear, Assert.Single(overridden.Samplings));
        }

        [Fact]
        public async Task SvgImage_InheritsImageRenderingFromAnHtmlAncestor()
        {
            var g = await PaintAsync($"<div style='image-rendering:pixelated'>{SvgImage("")}</div>");

            Assert.Equal(ImageSampling.Pixelated, Assert.Single(g.Samplings));
        }

        [Fact]
        public async Task SvgImage_InitialResetsAnInheritedImageRendering()
        {
            var g = await PaintAsync(SvgImage("image-rendering='initial'", svgAttrs: "image-rendering='pixelated'"));

            Assert.Equal(ImageSampling.Automatic, Assert.Single(g.Samplings));
        }

        [Fact]
        public void StandaloneSvgImage_HonoursAndInheritsImageRendering()
        {
            var own = PaintStandaloneSvg(SvgImage("image-rendering='pixelated'"));
            var inherited = PaintStandaloneSvg(SvgImage("", groupAttrs: "image-rendering='pixelated'"));
            var plain = PaintStandaloneSvg(SvgImage(""));

            Assert.Equal(ImageSampling.Pixelated, Assert.Single(own.Samplings));
            Assert.Equal(ImageSampling.Pixelated, Assert.Single(inherited.Samplings));
            Assert.Equal(ImageSampling.Automatic, Assert.Single(plain.Samplings));
        }

        [Fact]
        public void Resolver_MapsEveryKeyword()
        {
            Assert.Equal(ImageSampling.Automatic, ImageRenderingResolver.Resolve(ImageRenderingMode.Auto));
            Assert.Equal(ImageSampling.Nearest, ImageRenderingResolver.Resolve(ImageRenderingMode.Auto, ImageSampling.Nearest));
            Assert.Equal(ImageSampling.Bilinear, ImageRenderingResolver.Resolve(ImageRenderingMode.Smooth, ImageSampling.Nearest));
            Assert.Equal(ImageSampling.Bicubic, ImageRenderingResolver.Resolve(ImageRenderingMode.HighQuality));
            Assert.Equal(ImageSampling.Nearest, ImageRenderingResolver.Resolve(ImageRenderingMode.CrispEdges));
            Assert.Equal(ImageSampling.Pixelated, ImageRenderingResolver.Resolve(ImageRenderingMode.Pixelated));
        }
    }
}
