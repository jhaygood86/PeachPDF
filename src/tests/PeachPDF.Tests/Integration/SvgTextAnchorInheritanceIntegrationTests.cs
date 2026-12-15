using PeachPDF.Tests.TestSupport;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace PeachPDF.Tests.Integration
{
    /// <summary>
    /// End-to-end coverage that <c>text-anchor</c> is inherited (SVG 2 §11.10.1) through a real <see cref="PdfGenerator"/> render: a
    /// <c>&lt;tspan&gt;</c> without its own value is drawn exactly as if it declared its <c>&lt;text&gt;</c>'s anchor, so the two drawings
    /// are identical, and differ from start-anchored text. Pins the bundled Source Sans 3, so the advances that the
    /// anchoring shifts by do not depend on the machine's fonts.
    /// </summary>
    public class SvgTextAnchorInheritanceIntegrationTests
    {
        /// <summary>The drawing an inline <c>&lt;svg&gt;</c> becomes: the content of the form XObjects it is painted into, in object order.</summary>
        private static async Task<string> RenderSvgContent(string svgContent, string css = "")
        {
            var family = TypefaceFixtures.FamilyNameOf(BundledFonts.Ttf);
            var generator = new PdfGenerator();
            await using (var stream = File.OpenRead(BundledFonts.Ttf))
                await generator.AddFontFromStream(stream);

            var svg = $"""<svg xmlns="http://www.w3.org/2000/svg" width="400" height="120" viewBox="0 0 400 120" font-family="{family}" font-size="20">{svgContent}</svg>""";
            var html = $"<!DOCTYPE html><html><head><style>body {{ margin: 0; }} {css}</style></head><body>{svg}</body></html>";
            var document = await generator.GeneratePdf(html, new PdfGenerateConfig { PageSize = PageSize.A4, CompressContentStreams = false });

            var file = document.Inspect();
            var forms = file.Objects.OrderBy(o => o.Key).Select(o => o.Value).OfType<PdfStreamObject>()
                .Where(s => s["/Subtype"] is PdfName { Value: "/Form" }).Select(s => s.DecodedText).ToList();
            Assert.NotEmpty(forms);
            return string.Concat(forms);
        }

        [Theory]
        [InlineData("middle")]
        [InlineData("end")]
        public async Task ATspanWithoutItsOwnAnchor_IsDrawnWithItsTextsAnchor(string anchor)
        {
            var inherited = await RenderSvgContent($"""<text text-anchor="{anchor}" y="50"><tspan x="200">Anchored</tspan><tspan x="200" dy="24">2nd</tspan></text>""");
            var own = await RenderSvgContent($"""<text y="50"><tspan x="200" text-anchor="{anchor}">Anchored</tspan><tspan x="200" dy="24" text-anchor="{anchor}">2nd</tspan></text>""");
            var start = await RenderSvgContent("""<text y="50"><tspan x="200">Anchored</tspan><tspan x="200" dy="24">2nd</tspan></text>""");

            Assert.Equal(own, inherited);
            Assert.NotEqual(start, inherited);
        }

        [Fact]
        public async Task ATextWithoutItsOwnAnchor_TakesAnAncestorGroups()
        {
            var inherited = await RenderSvgContent("""<g text-anchor="middle"><text x="200" y="50">Anchored</text></g>""");
            var own = await RenderSvgContent("""<g><text x="200" y="50" text-anchor="middle">Anchored</text></g>""");

            Assert.Equal(own, inherited);
        }

        [Theory]
        [InlineData("start")]
        [InlineData("initial")]
        public async Task ATspansStartOrInitial_OverridesTheInheritedAnchor(string value)
        {
            var overridden = await RenderSvgContent($"""<text text-anchor="middle" y="50"><tspan x="200" text-anchor="{value}">Anchored</tspan></text>""");
            var start = await RenderSvgContent("""<text y="50"><tspan x="200">Anchored</tspan></text>""");

            Assert.Equal(start, overridden);
        }

        [Fact]
        public async Task InitialFromAStylesheet_ResetsTheInheritedAnchorToStart()
        {
            var reset = await RenderSvgContent("""<g text-anchor="middle"><text class="k" x="200" y="50">Anchored</text></g>""", ".k { text-anchor: initial }");
            var start = await RenderSvgContent("""<g><text class="k" x="200" y="50">Anchored</text></g>""");

            Assert.Equal(start, reset);
        }
    }
}
