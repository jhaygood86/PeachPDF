using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// A percentage <c>height</c> on an image resolves against its containing block's height when that is definite (CSS 2.1 §10.5),
    /// whatever the image's display. It worked for an inline image only: a block or floated one kept its natural size or its
    /// ratio's, and an absolutely positioned one was not drawn (issue #2563).
    /// </summary>
    public class ImagePercentageHeightTests
    {
        private const string Png =
            "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAYAAACp8Z5+AAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAASSURBVBhXY/jPwPAfGTOQLgAAPEAf4VUKBeIAAAAASUVORK5CYII=";

        private static async Task<CssRectImage> LayOutAsync(string imgStyle)
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<div style='position:relative;width:90pt;height:36pt'><img id='el' src='{Png}' style='{imgStyle}'></div>"));
            return ((CssBoxImage)LayoutHarness.FindById(root, "el")!).ReplacedWord;
        }

        [Theory]
        [InlineData("display:block;width:100%;height:100%", 90, 36)]
        [InlineData("display:block;height:100%", 36, 36)]
        [InlineData("height:100%", 36, 36)]
        [InlineData("float:left;height:100%", 36, 36)]
        [InlineData("display:block;height:50%", 18, 18)]
        [InlineData("position:absolute;left:0;top:0;height:100%", 36, 36)]
        public async Task APercentageHeight_ResolvesAgainstTheContainingBlock(string imgStyle, double width, double height)
        {
            var word = await LayOutAsync(imgStyle);

            Assert.Equal(width, word.Width, 1);
            Assert.Equal(height, word.Height, 1);
        }

        [Theory]
        [InlineData("position:absolute;left:0;top:0;height:100%", 36)]
        [InlineData("display:block;width:100%;height:100%", 90)]
        public async Task AnImageWithAPercentageHeight_IsDrawnInsideItsFrame(string imgStyle, double width)
        {
            var (root, container) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<div id='f' style='position:relative;width:90pt;height:36pt'><img id='el' src='{Png}' style='{imgStyle}'></div>"));
            var frame = LayoutHarness.FindById(root, "f")!;

            var g = new TestRecordingGraphics();
            FragmentPaintHarness.PaintBox(container, LayoutHarness.FindById(root, "el")!, g);

            var draw = Assert.Single(g.DrawImageCalls);
            Assert.Equal(width, draw.DestRect.Width, 1);
            Assert.Equal(36, draw.DestRect.Height, 1);
            Assert.Equal(frame.Location.Y, draw.DestRect.Y, 1);
            Assert.Equal(frame.Location.X, draw.DestRect.X, 1);
        }

        [Fact]
        public async Task AnImageInAnAnonymousTableCell_ResolvesAgainstTheCell()
        {
            // An anonymous table cell is a box of its own, not a wrapper to look through (CSS 2.1 §9.2.1.1 skips anonymous block boxes only):
            // its height is auto, so the percentage is not definite and the image keeps its natural size, as in browsers.
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<div style='display:table;height:200pt'><img id='el' src='{Png}' style='height:50%'></div>"));
            var word = ((CssBoxImage)LayoutHarness.FindById(root, "el")!).ReplacedWord;

            Assert.Equal(3, word.Height, 1);
            Assert.Equal(3, word.Width, 1);
        }

        [Theory]
        // The item's height is the one its content gave it, the image included: the percentage is cyclic and behaves as auto
        // (WPT css-flexbox/percentage-heights-024).
        [InlineData("", 3)]
        // The item has a height of its own, which the image in its anonymous block resolves against (percentage-heights-020).
        [InlineData("height:150pt", 150)]
        public async Task AnImageBesideABlockInAColumnFlexItem_ResolvesOnlyAgainstAHeightTheItemHasOfItsOwn(string itemStyle, double height)
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<div style='display:flex;flex-direction:column'><div style='{itemStyle}'>" +
                $"<img id='el' src='{Png}' style='height:100%'><div style='height:225pt'></div></div></div>"));
            var word = ((CssBoxImage)LayoutHarness.FindById(root, "el")!).ReplacedWord;

            Assert.Equal(height, word.Height, 1);
        }

        [Theory]
        [InlineData("<div style='width:225pt;aspect-ratio:16/9;overflow:hidden'>{0}</div>", "display:block;width:100%;height:100%;object-fit:cover")]
        [InlineData("<div style='position:relative;height:150pt'><div style='position:absolute;top:0;left:0;width:100%;height:100%'>{0}</div></div>", "display:block;width:100%;height:100%")]
        [InlineData("<div style='position:relative;height:150pt'><div style='position:absolute;top:0;left:0;width:100%;height:50%'>{0}</div></div>", "display:block;height:100%")]
        [InlineData("<div style='display:inline-block;width:150pt;aspect-ratio:2'>{0}</div>", "display:block;width:100%;height:100%")]
        [InlineData("<table style='height:150pt'><tr><td style='height:100%'>{0}</td></tr></table>", "display:block;height:100%")]
        [InlineData("<div style='display:grid'><div>{0}</div></div>", "position:absolute;height:100%")]
        public async Task AnImageWhoseBasisHasNoHeightYet_IsStillDrawn(string frame, string imgStyle)
        {
            // A basis whose height is resolved only after the image is measured used to give the percentage a zero height, and the image was
            // not drawn at all; it keeps its natural size instead, as an indefinite basis leaves it.
            var (root, container) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                string.Format(frame, $"<img id='el' src='{Png}' style='{imgStyle}'>")));
            var image = LayoutHarness.FindById(root, "el")!;

            Assert.True(((CssBoxImage)image).ReplacedWord.Height > 0);

            var g = new TestRecordingGraphics();
            FragmentPaintHarness.PaintBox(container, image, g);
            var draw = Assert.Single(g.DrawImageCalls);
            Assert.True(draw.DestRect.Width > 0 && draw.DestRect.Height > 0, $"drawn at {draw.DestRect}");
        }

        [Theory]
        [InlineData("display:block;height:100%")]
        [InlineData("float:left;height:100%")]
        public async Task AnImageInAFlexItemGrowingIntoTheContainersMinHeight_KeepsItsNaturalSize(string imgStyle)
        {
            // The container's height is auto, so the item's flexed height is not definite (css-flexbox-1 §9.8) and the percentage behaves as auto.
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<div style='display:flex;flex-direction:column;min-height:90pt'><div style='flex:1'><img id='el' src='{Png}' style='{imgStyle}'></div></div>"));
            var word = ((CssBoxImage)LayoutHarness.FindById(root, "el")!).ReplacedWord;

            Assert.Equal(3, word.Height, 1);
        }

        [Fact]
        public async Task AnAbsoluteImageWithNoPositionedAncestor_DoesNotResolveAgainstItsFlexItem()
        {
            // Its containing block is the initial one, not the flex item around it.
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<div style='display:flex;height:60pt'><div style='width:90pt'><img id='el' src='{Png}' style='position:absolute;top:0;height:100%'></div></div>"));
            var word = ((CssBoxImage)LayoutHarness.FindById(root, "el")!).ReplacedWord;

            Assert.True(word.Height > 100, $"height {word.Height}");
        }

        [Theory]
        [InlineData("height:75pt;padding:15pt", "display:block;height:100%", 75)]
        [InlineData("height:75pt;padding:15pt", "height:100%", 75)]
        [InlineData("height:75pt;border:15pt solid", "float:left;height:100%", 75)]
        [InlineData("height:75pt;padding:15pt;box-sizing:border-box", "display:block;height:100%", 45)]
        // An absolutely positioned image refers to its positioned ancestor's padding box (CSS 2.1 §10.1).
        [InlineData("position:relative;height:75pt;padding:15pt;border:6pt solid", "position:absolute;top:0;height:100%", 105)]
        public async Task APercentageHeight_RefersToTheContentBoxNotTheBorderBox(string divStyle, string imgStyle, double height)
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<div style='{divStyle}'><img id='el' src='{Png}' style='{imgStyle}'></div>"));
            var word = ((CssBoxImage)LayoutHarness.FindById(root, "el")!).ReplacedWord;

            Assert.Equal(height, word.Height, 1);
        }

        [Fact]
        public async Task AnSvgImageInAnAbsoluteWrapperWithAPercentageHeight_IsStillDrawn()
        {
            const string svg = "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='10' height='10'%3E%3Crect width='10' height='10'/%3E%3C/svg%3E";
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                "<div style='position:relative;height:150pt'><div style='position:absolute;top:0;left:0;width:100%;height:50%'>" +
                $"<img id='el' src=\"{svg}\" style='display:block;height:100%'></div></div>"));
            var word = ((CssBoxImage)LayoutHarness.FindById(root, "el")!).ReplacedWord;

            Assert.True(word.Height > 0 && word.Width > 0, $"{word.Width}x{word.Height}");
        }

        [Theory]
        [InlineData("height:calc(100% - 1pt)")]
        [InlineData("flex-basis:calc(50% + 1pt)")]
        public async Task AnImageInAFlexItemWithAPercentageCalc_KeepsItsNaturalSize(string itemStyle)
        {
            // A calc() with a percentage is no more definite than the percentage in a container whose height is auto.
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<div style='display:flex;flex-direction:column;min-height:90pt'><div style='flex-grow:1;{itemStyle}'><img id='el' src='{Png}' style='display:block;height:100%'></div></div>"));
            var word = ((CssBoxImage)LayoutHarness.FindById(root, "el")!).ReplacedWord;

            Assert.Equal(3, word.Height, 1);
        }

        [Fact]
        public async Task AFixedImage_ResolvesAgainstThePageArea()
        {
            var (root, _) = await PdfGeneratorLayoutHarness.LayoutAsync(
                "<!DOCTYPE html><html><head><style>@page { size: 400pt 300pt; margin: 0 } body { margin: 0 }</style></head><body>" +
                $"<div style='height:100pt'><img id='el' src='{Png}' style='position:fixed;top:0;left:0;height:50%'></div></body></html>",
                new PeachPDF.PdfGenerateConfig());
            var word = ((CssBoxImage)LayoutHarness.FindById(root, "el")!).ReplacedWord;

            Assert.Equal(150, word.Height, 1);
        }
    }
}
