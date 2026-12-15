using PeachPDF;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// Content an <c>overflow: hidden</c> box clips away is not printed, so it cannot make a page: a page-sized sheet whose content
    /// reached past its bottom used to add a blank page after it (issue #2567). Content the clip does not apply to still does.
    /// </summary>
    public class ClippedOverflowPageCountTests
    {
        private const string Box = "<div style='position:absolute;left:20pt;top:280pt;width:100pt;height:40pt;background:#000'></div>";

        private static async Task<int> PageCountAsync(string body)
        {
            var (_, container) = await PdfGeneratorLayoutHarness.LayoutAsync(
                "<!DOCTYPE html><html><head><style>@page { size: 400pt 300pt; margin: 0 } body { margin: 0; font: 10pt/12pt sans-serif } " +
                ".sheet { position: relative; height: 300pt; overflow: hidden } .sheet + .sheet { break-before: page }</style></head>" +
                $"<body>{body}</body></html>",
                new PdfGenerateConfig());

            return container.FragmentTree!.Fragmentainers.Count;
        }

        [Theory]
        [InlineData("<div class='sheet'>Sheet 1" + Box + "</div><div class='sheet'>Sheet 2" + Box + "</div>", 2)]
        [InlineData("<div class='sheet'>Sheet" + Box + "</div>", 1)]
        [InlineData("<div class='sheet'>Sheet<div style='height:400pt;margin-top:260pt;background:#000'></div></div>", 1)]
        [InlineData("<div class='sheet'>Sheet<div style='margin-top:400pt'>x</div></div>", 1)]
        [InlineData("<div class='sheet' style='position:static;transform:translateZ(0)'>Sheet" + Box + "</div>", 1)]
        public async Task ContentPastAClippingSheet_AddsNoPage(string body, int pages)
        {
            Assert.Equal(pages, await PageCountAsync(body));
        }

        [Theory]
        // Not clipped: the sheet's overflow is visible.
        [InlineData("<div class='sheet' style='overflow:visible'>Sheet" + Box + "</div>")]
        // Not clipped: the box's containing block is the page, outside the sheet that would clip it.
        [InlineData("<div class='sheet' style='position:static'>Sheet" + Box + "</div>")]
        // Clipped in the inline axis only: the block axis is visible.
        [InlineData("<div class='sheet' style='overflow:visible;overflow-x:clip'>Sheet" + Box + "</div>")]
        // Inside the clip's overflow-clip-margin, so drawn.
        [InlineData("<div class='sheet' style='overflow:clip;overflow-clip-margin:30pt'>Sheet<div style='position:absolute;left:20pt;top:295pt;width:100pt;height:40pt;background:#000'></div></div>")]
        public async Task ContentTheClipDoesNotApplyTo_StillMakesAPage(string body)
        {
            Assert.Equal(2, await PageCountAsync(body));
        }
    }
}
