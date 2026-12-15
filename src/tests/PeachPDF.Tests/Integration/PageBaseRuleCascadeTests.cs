using PeachDrawing.PDF;

namespace PeachPDF.Tests.Integration
{
    /// <summary>
    /// Selector-less <c>@page</c> rules cascade declaration by declaration (css-page-3 §4.4): a later one adds to an earlier one
    /// instead of replacing it, so a template's footer survives a stylesheet that only sets the margins (issue #2553). Read back
    /// from the text the saved PDF draws.
    /// </summary>
    public class PageBaseRuleCascadeTests
    {
        private const string TwoBaseRules = """
            @page { size: 300pt 300pt; margin: 40pt; @bottom-center { content: "Footer"; } }
            @page { margin-left: 30pt; @top-center { content: "Header"; } }
            """;

        private static string TextOfFirstPage(PeachPdfDocument document)
        {
            using var stream = new MemoryStream();
            document.Save(stream);
            return PdfPageSource.Open(stream.ToArray()).GetText(0).Text;
        }

        [Fact]
        public async Task AnHtmlDocument_DrawsTheMarginBoxesOfBothBaseRules()
        {
            var document = await new PdfGenerator().GeneratePdf(
                $"<!DOCTYPE html><html><head><style>{TwoBaseRules}</style></head><body>Body</body></html>",
                new PdfGenerateConfig { PageSize = PageSize.A4 });

            var text = TextOfFirstPage(document);

            Assert.Contains("Footer", text);
            Assert.Contains("Header", text);
        }

        [Fact]
        public async Task ADeclarativeDocumentsStylesheet_DrawsTheMarginBoxesOfBothBaseRules()
        {
            var generator = new PdfGenerator();
            var stylesheet = await generator.ParseStyleSheet(TwoBaseRules);
            var document = await generator.CreateDocument(doc =>
            {
                doc.Stylesheet(stylesheet);
                doc.Page(page => page.Content(c => c.Text("Body")));
            });

            var text = TextOfFirstPage(document);

            Assert.Contains("Footer", text);
            Assert.Contains("Header", text);
        }
    }
}
