using PeachBrackets.Html.Dom;
using PeachPDF;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// A flex or grid container that fits on its page is as tall as its content wherever on the page it starts. One holding tables
    /// came out up to 20mm too tall when it started in a band above the page foot, although nothing split (issue #2556).
    /// </summary>
    public class FlexGridHeightNearPageFootTests
    {
        private const double Mm = 72 / 25.4;

        private static async Task<(CssBox Panel, CssBox After)> LayOutAsync(double spacerMm, string panelDisplay)
        {
            var (root, _) = await PdfGeneratorLayoutHarness.LayoutAsync(
                "<!DOCTYPE html><html><head><style>@page { size: A4; margin: 10mm } body { margin: 0; font: 10pt Arial } " +
                $".panel {{ display: {panelDisplay}; background: #fc8 }} .panel > div {{ flex: 1 }} " +
                "table { border-collapse: separate; border-spacing: 0; width: 100% } td { border: 0.2mm solid #000; height: 9mm }</style></head><body>" +
                $"<div style='height:{spacerMm}mm'></div>" +
                "<div id='panel' class='panel'>" +
                "<div><table><tr><td>L1</td></tr><tr><td>L2</td></tr><tr><td>L3</td></tr><tr><td>L4</td></tr><tr><td>L5</td></tr><tr><td style='height:22mm'>L6</td></tr></table></div>" +
                "<div><table><tr><td>R1</td></tr><tr><td>R2</td></tr><tr><td>R3</td></tr><tr><td>R4</td></tr><tr><td style='height:27mm'>R5</td></tr></table></div>" +
                "</div><div id='after'>AFTER</div></body></html>",
                new PdfGenerateConfig(), BundledFonts.PinSansSerifAsync);

            return (LayoutHarness.FindById(root, "panel")!, LayoutHarness.FindById(root, "after")!);
        }

        [Theory]
        [InlineData("flex", 140)]
        [InlineData("flex", 150)]
        [InlineData("grid;grid-template-columns:1fr 1fr", 140)]
        public async Task AContainerThatFitsItsPage_IsAsTallAsItsContent(string display, double spacerMm)
        {
            var (control, _) = await LayOutAsync(0, display);
            var (panel, after) = await LayOutAsync(spacerMm, display);

            Assert.Equal(control.Size.Height, panel.Size.Height, 1);
            Assert.Equal(panel.ActualBottom, after.Location.Y, 1);
            Assert.True(panel.ActualBottom < 287 * Mm, "fixture: the container has to fit on the first page");
        }
    }
}
