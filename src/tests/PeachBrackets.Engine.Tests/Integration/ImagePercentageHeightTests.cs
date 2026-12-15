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
    }
}
