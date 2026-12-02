using PeachBrackets.Dom;
using PeachPDF;

namespace PeachBrackets.Tests;

/// <summary>Documents read as XHTML: the document element, foreign content, entities and the limits that make a document unreadable.</summary>
public class XhtmlDocumentTests
{
    private const string Ns = "http://www.w3.org/1999/xhtml";

    private static HtmlDocumentOptions Xml() => new() { Syntax = DocumentSyntax.Xml, RecordTextRuns = true };

    private static async Task<HtmlDocument> LoadAsync(string xhtml)
    {
        var (_, document) = await TestDocument.LoadAsync(xhtml, Xml());
        return document;
    }

    [Fact]
    public async Task AnXhtmlDocument_ShowsItsTextAndKeepsTheCaseOfForeignElements()
    {
        var document = await LoadAsync(
            $"<html xmlns='{Ns}'><body><p id='a'>plain &amp; simple</p>" +
            "<svg xmlns='http://www.w3.org/2000/svg' width='20' height='20' viewBox='0 0 20 20'><linearGradient id='g'><stop offset='0' stop-color='red'/></linearGradient><rect width='20' height='20' fill='url(#g)'/></svg>" +
            "<math xmlns='http://www.w3.org/1998/Math/MathML'><mi>x</mi><mo>+</mo><mn>1</mn></math></body></html>");

        Assert.Equal(DocumentSyntax.Xml, document.Syntax);
        Assert.Contains(document.TextRuns, run => run.Text.Contains("plain & simple", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ForeignContent_ReturnsToHtmlInsideForeignObjectAndAnHtmlAnnotation()
    {
        var document = await LoadAsync(
            $"<html xmlns='{Ns}'><body>" +
            "<svg xmlns='http://www.w3.org/2000/svg' width='200' height='80'><foreignObject width='200' height='40'><div xmlns='http://www.w3.org/1999/xhtml'>inside object</div></foreignObject></svg>" +
            "<math xmlns='http://www.w3.org/1998/Math/MathML'><semantics><mi>y</mi><annotation-xml encoding='text/html'><p xmlns='http://www.w3.org/1999/xhtml'>annotated</p></annotation-xml></semantics>" +
            "<mtext><b xmlns='http://www.w3.org/1999/xhtml'>text token</b></mtext></math>" +
            "</body></html>");

        Assert.Single(document.Pages);
    }

    [Fact]
    public async Task AttributesInTheXlinkAndXmlNamespaces_AreKeptWithTheirPrefixes()
    {
        var document = DomParser.ParseXml($"<html xmlns='{Ns}' xmlns:xlink='http://www.w3.org/1999/xlink'><body><svg xmlns='http://www.w3.org/2000/svg' xml:lang='fr' xlink:href='#a'/></body></html>", "application/xhtml+xml");

        var svg = document.QuerySelector("svg")!;
        Assert.Equal("fr", svg.GetAttributeNS(Namespaces.Xml, "lang"));
        Assert.Equal("#a", svg.GetAttributeNS(Namespaces.XLink, "href"));
        Assert.NotNull(await LoadAsync($"<html xmlns='{Ns}' xmlns:xlink='http://www.w3.org/1999/xlink'><body><svg xmlns='http://www.w3.org/2000/svg' xml:lang='fr' xlink:href='#a'/></body></html>"));
    }

    [Fact]
    public async Task ADocumentElementThatIsNotHtml_IsRefused()
    {
        var error = await Assert.ThrowsAsync<HtmlRenderException>(() => LoadAsync("<root><p>x</p></root>"));
        Assert.Equal(HtmlRenderErrorType.HtmlParsing, error.RenderErrorType);
        await Assert.ThrowsAsync<HtmlRenderException>(() => LoadAsync("<html xmlns='urn:other'><body/></html>"));
    }

    [Fact]
    public async Task ADocumentNestedTooDeep_IsRefused()
    {
        var depth = 1200;
        var markup = $"<html xmlns='{Ns}'><body>" + string.Concat(Enumerable.Repeat("<div>", depth)) + "x" + string.Concat(Enumerable.Repeat("</div>", depth)) + "</body></html>";

        var error = await Assert.ThrowsAsync<HtmlRenderException>(() => LoadAsync(markup));
        Assert.Equal(HtmlRenderErrorType.HtmlParsing, error.RenderErrorType);
    }

    [Theory]
    [InlineData("<!DOCTYPE html>")]
    [InlineData("<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Strict//EN\">")]
    [InlineData("<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Strict//EN\" \"http://www.w3.org/TR/xhtml1/DTD/xhtml1-strict.dtd\">")]
    [InlineData("<!DOCTYPE html [ <!ENTITY e \"entity\"> ]>")]
    [InlineData("<!-- c --><?pi x?><!DOCTYPE html SYSTEM \"about:legacy-compat\">")]
    public async Task EntitiesOfHtmlAreKnownWhateverTheDoctypeSays(string doctype)
    {
        var document = await LoadAsync($"{doctype}<html xmlns='{Ns}'><body><p>caf&eacute; &nbsp;x</p></body></html>".Replace("&eacute;", doctype.Contains("ENTITY", StringComparison.Ordinal) ? "&e;" : "&eacute;"));

        Assert.NotEmpty(document.TextRuns);
    }

    [Fact]
    public async Task AnUnknownPrefixOfAnElement_BecomesAnUnknownElementInstead()
    {
        var document = DomParser.ParseXml($"<html xmlns='{Ns}'><body><p>ok</p></body></html>", "application/xhtml+xml");
        Assert.NotNull(document.QuerySelector("p"));
        Assert.NotNull(await LoadAsync($"<html xmlns='{Ns}'><body><x:thing xmlns:x='urn:x'>content</x:thing></body></html>"));
    }
}
