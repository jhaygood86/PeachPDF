using PeachPDF;
using PeachBrackets.Engine.Tests.TestSupport;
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

        [Theory]
        [InlineData("height:900pt;overflow:clip")]
        [InlineData("height:900pt;overflow-y:clip")]
        [InlineData("height:900pt;overflow:hidden")]
        [InlineData("height:900pt;contain:paint")]
        [InlineData("height:900pt;overflow:clip;overflow-clip-margin:6pt")]
        [InlineData("height:900pt;overflow:hidden;content-visibility:auto")]
        [InlineData("height:1500pt;max-height:900pt;overflow:hidden")]
        [InlineData("width:400pt;aspect-ratio:400/900;overflow:hidden")]
        public async Task AClippingBoxTallerThanAPage_KeepsEveryPageItsContentIsOn(string style)
        {
            // The box's own bottom is not applied until it is complete, so the clip read off its live bounds while its first pages were
            // frozen ran from its top to its top, and those pages were left empty or not made at all.
            var rows = string.Concat(Enumerable.Range(1, 100).Select(i => $"<div>w{i}_0</div>"));
            var (painted, pages) = await PaintedWords.LayOutAndPaintAsync(
                "<!DOCTYPE html><html><head><style>@page { size: 400pt 300pt; margin: 0 } body { margin: 0; font: 10pt/12pt sans-serif }</style></head>" +
                $"<body><div style='{style}'>{rows}</div><div>w999_0</div></body></html>");

            Assert.Equal(4, pages);
            foreach (var row in Enumerable.Range(1, 75))
                Assert.Contains($"w{row}_0", painted);
            Assert.Contains("w999_0", painted);
        }

        [Fact]
        public async Task AClippingTableCellTallerThanAPage_KeepsEveryPage()
        {
            // A cell's height is a minimum: its row makes it as tall as its content, so a declared height says nothing about where it clips.
            var rows = string.Concat(Enumerable.Range(1, 60).Select(i => $"<div>w{i}_0</div>"));
            var (painted, pages) = await PaintedWords.LayOutAndPaintAsync(
                "<!DOCTYPE html><html><head><style>@page { size: 400pt 300pt; margin: 0 } body { margin: 0; font: 10pt/12pt sans-serif }</style></head>" +
                $"<body><table><tr><td style='height:15pt;overflow:hidden'>{rows}</td></tr></table></body></html>");

            Assert.True(pages >= 3, $"{pages} pages");
            foreach (var row in Enumerable.Range(1, 60))
                Assert.Contains($"w{row}_0", painted);
        }
    }
}
