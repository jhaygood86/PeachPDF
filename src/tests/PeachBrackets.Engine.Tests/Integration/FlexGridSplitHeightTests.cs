using PeachBrackets.Html.Dom;
using PeachPDF;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// A flex or grid container whose items' content splits across pages grows by the space the break leaves unused at the page foot
    /// (css-break-3 §5.3), so the content after it follows its last row. It kept its unpaginated height, and the block after it was drawn
    /// over the last row (issue #2552).
    /// </summary>
    public class FlexGridSplitHeightTests
    {
        private const string Short = "<div><table><tr><td>L1</td></tr><tr><td>L2</td></tr><tr><td>L3</td></tr></table></div>";

        private const string Tall = "<div><table><tr><td>R1</td></tr><tr><td>R2</td></tr><tr><td>R3</td></tr><tr><td>R4</td></tr><tr><td>R5</td></tr><tr><td>R6</td></tr><tr><td id='last'>R7</td></tr></table></div>";

        private static async Task<(CssBox Panel, CssBox LastRow, CssBox After)> LayOutAsync(string panelStyle, bool tallFirst)
        {
            var (root, _) = await PdfGeneratorLayoutHarness.LayoutAsync(
                "<!DOCTYPE html><html><head><style>@page { size: A4; margin: 10mm } body { margin: 0; font: 10pt Arial } " +
                $".panel {{ {panelStyle}; background: #fc8 }} .panel > div {{ flex: 1 }} " +
                "table { border-collapse: separate; border-spacing: 0; width: 100% } td { border: 0.2mm solid #000; height: 9mm }</style></head><body>" +
                "<div style='height:250mm'>spacer</div><div id='panel' class='panel'>" +
                (tallFirst ? Tall + Short : Short + Tall) +
                "</div><div id='after'>AFTER</div></body></html>",
                new PdfGenerateConfig(), BundledFonts.PinSansSerifAsync);

            return (LayoutHarness.FindById(root, "panel")!, LayoutHarness.FindById(root, "last")!, LayoutHarness.FindById(root, "after")!);
        }

        [Theory]
        [InlineData("display:flex", false)]
        [InlineData("display:flex", true)]
        [InlineData("display:grid;grid-template-columns:1fr 1fr", false)]
        [InlineData("display:grid;grid-template-columns:1fr 1fr", true)]
        public async Task TheBlockAfterASplitContainer_FollowsItsLastRow(string panelStyle, bool tallFirst)
        {
            var (panel, lastRow, after) = await LayOutAsync(panelStyle, tallFirst);

            Assert.True(lastRow.ActualBottom <= panel.ActualBottom + 0.01, $"panel ends at {panel.ActualBottom:F2}, its last row at {lastRow.ActualBottom:F2}");
            Assert.True(lastRow.ActualBottom <= after.Location.Y + 0.01, $"AFTER starts at {after.Location.Y:F2}, the last row ends at {lastRow.ActualBottom:F2}");
        }
    }
}
