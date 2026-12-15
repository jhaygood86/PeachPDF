using PeachPDF.Tests.TestSupport;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// An auto-width flex item's content size counts every space on its line, including the ones no
    /// word's width holds: a space right after an inline element's start or end tag, and a
    /// white-space-only inline box between two others. Each used to be left out, so the item came out
    /// one space short per such gap and its last word wrapped (issue #2557).
    /// </summary>
    public class FlexItemElementBoundarySpaceTests
    {
        private static async Task<(double Width, int Lines)> ItemAsync(string content)
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<div style='display:flex;width:400pt;font-size:12pt'><div id='i'>{content}</div></div>"));

            var item = LayoutHarness.FindById(root, "i")!;
            return (item.ActualRight - item.Location.X, item.LineBoxes.Count);
        }

        [Theory]
        [InlineData("Text with <b>bold</b> words")]
        [InlineData("Text <span>with</span> <span>several</span> <span>spans</span> here")]
        [InlineData("Text with<span> a span </span>words")]
        [InlineData("<span>Text</span> with words")]
        [InlineData("Text with<b> bold</b> words")]
        public async Task AnItemWithInlineElements_StaysOnOneLine(string content)
        {
            var (_, lines) = await ItemAsync(content);

            Assert.Equal(1, lines);
        }

        [Fact]
        public async Task SpansAroundWords_DoNotChangeTheItemsWidth()
        {
            var (plain, _) = await ItemAsync("Text with several spans here");
            var (spans, _) = await ItemAsync("Text <span>with</span> <span>several</span> <span>spans</span> here");

            Assert.Equal(plain, spans, 1);
        }

        [Fact]
        public async Task ASpaceInsideTheElementAtItsEnd_IsCountedOnce()
        {
            var (inside, lines) = await ItemAsync("Text with <b>bold </b>words");
            var (outside, _) = await ItemAsync("Text with <b>bold</b> words");

            Assert.Equal(1, lines);
            Assert.Equal(inside, outside, 1);
        }
    }
}
