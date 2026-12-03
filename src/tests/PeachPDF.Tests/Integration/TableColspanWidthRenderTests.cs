using PeachPDF;
using PeachPDF.Tests.TestSupport;
using System.Threading.Tasks;
using Xunit;

namespace PeachPDF.Tests.Integration
{
    /// <summary>
    /// End-to-end renders of tables whose spanning cell declares a width: the column assertions are in PeachBrackets.Engine.Tests,
    /// these prove each shape renders through the public API (the spanning width must not override the cells below it).
    /// </summary>
    public class TableColspanWidthRenderTests
    {
        [Theory]
        [InlineData("<table style='border-collapse:collapse;width:100%'><tr><td colspan='2' style='width:100%'>Heading</td></tr><tr><td style='width:30%'>Label</td><td style='width:70%'>Value</td></tr></table>")]
        [InlineData("<table><tr><td colspan='2' style='width:300pt'>Heading</td><td>T</td></tr><tr><td style='width:50pt'>A</td><td>B</td><td>T</td></tr></table>")]
        [InlineData("<table><tr><td colspan='2' style='width:300pt'>Heading</td></tr><tr><td>A</td><td>B</td></tr></table>")]
        public async Task SpanningCellWithADeclaredWidth_Renders(string body)
        {
            var result = await new PdfGenerator().GeneratePdf("<!DOCTYPE html><html><body>" + body + "</body></html>", PageSize.A4);

            Assert.NotEmpty(result.Inspect().ContentText(result.Inspect().Pages[0]));
        }
    }
}
