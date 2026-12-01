using PeachBrackets.Dom;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using PeachPDF;
using System.Linq;
using System.Threading.Tasks;
using static PeachBrackets.Engine.Tests.TestSupport.LayoutHarness;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// The DOM an XHTML document is parsed into (<see cref="XhtmlDomParser"/>): the elements, namespaces and nodes the layout is made from.
    /// </summary>
    public class XhtmlDomParserTests
    {
        private const string Ns = "http://www.w3.org/1999/xhtml";

        private static string Page(string body, string head = "") =>
            $"<html xmlns=\"{Ns}\"><head><title>t</title>{head}</head><body>{body}</body></html>";

        private static Element ById(Document document, string id) => document.DocumentElement!.DescendantElements().Append(document.DocumentElement).First(e => e.GetAttribute("id") == id);

        [Fact]
        public void TheDocumentIsXhtmlAndNeverInQuirksMode()
        {
            var document = XhtmlDomParser.ParseDocument(Page("x"));

            Assert.Equal(DocumentMode.NoQuirks, document.Mode);
            Assert.Equal("application/xhtml+xml", document.ContentType);
            Assert.Equal("html", document.DocumentElement!.LocalName);
            Assert.Equal(Namespaces.Html, document.DocumentElement.NamespaceURI);
        }

        [Fact]
        public void HtmlNamesAreLowercaseAndTheirPrefixesAreDropped()
        {
            var document = XhtmlDomParser.ParseDocument($"<h:html xmlns:h=\"{Ns}\"><h:body><h:DIV CLASS=\"k\" ID=\"a\">x</h:DIV></h:body></h:html>");

            var div = ById(document, "a");
            Assert.Equal("div", div.LocalName);
            Assert.Null(div.Prefix);
            Assert.Equal("k", div.GetAttribute("class"));
        }

        [Fact]
        public void AnSvgOrMathWithNoNamespaceIsMadeInItsOwnAndKeepsTheCaseInsideIt()
        {
            var document = XhtmlDomParser.ParseDocument(Page(
                "<svg viewBox=\"0 0 1 1\"><linearGradient id=\"g\"/></svg><math><mi id=\"m\">x</mi></math><div id=\"d\"/>"));

            var svg = document.GetElementsByTagName("svg").Single();
            Assert.Equal(Namespaces.Svg, svg.NamespaceURI);
            // The root of an inline SVG with no namespace of its own is read as HTML, whose attribute names are lowercase (what is inside it keeps its case).
            Assert.Equal("0 0 1 1", svg.GetAttribute("viewbox"));
            var gradient = ById(document, "g");
            Assert.Equal("linearGradient", gradient.LocalName);
            Assert.Equal(Namespaces.Svg, gradient.NamespaceURI);
            Assert.Equal(Namespaces.MathMl, ById(document, "m").NamespaceURI);
            Assert.Equal(Namespaces.Html, ById(document, "d").NamespaceURI);
        }

        [Fact]
        public void ForeignObjectTakesHtmlBack()
        {
            var document = XhtmlDomParser.ParseDocument(Page("<svg><foreignObject><DIV id=\"x\">y</DIV></foreignObject></svg>"));

            var div = ById(document, "x");
            Assert.Equal("div", div.LocalName);
            Assert.Equal(Namespaces.Html, div.NamespaceURI);
        }

        [Fact]
        public void AnElementInAnotherNamespaceKeepsItsQualifiedName()
        {
            var document = XhtmlDomParser.ParseDocument(Page("<x:Thing xmlns:x=\"urn:x\" id=\"t\" x:a=\"1\"/>"));

            var thing = ById(document, "t");
            Assert.Equal("urn:x", thing.NamespaceURI);
            Assert.Equal("x:Thing", thing.QualifiedName);
            Assert.Equal("1", thing.GetAttributeNS("urn:x", "a"));
        }

        [Fact]
        public void TheFirstOfTwoAttributesOfOneNameWinsAndXlinkIsNormalized()
        {
            var document = XhtmlDomParser.ParseDocument(Page(
                "<div ID=\"a\" id=\"b\">x</div><svg xmlns:l=\"http://www.w3.org/1999/xlink\"><use id=\"u\" l:href=\"#z\"/></svg>"));

            Assert.Equal("a", document.GetElementsByTagName("div").Single().GetAttribute("id"));
            Assert.Equal("#z", ById(document, "u").GetAttribute("xlink:href"));
        }

        [Fact]
        public void CommentsAndInstructionsAreDroppedAndTextIsOneNode()
        {
            var document = XhtmlDomParser.ParseDocument("<!-- c -->\n" + Page("<p id=\"p\">a<!-- c -->b<![CDATA[<c>]]>d<?pi x?>e</p>") + "\n<!-- d -->");

            var paragraph = ById(document, "p");
            var text = Assert.IsType<PeachBrackets.Dom.Text>(Assert.Single(paragraph.ChildNodes));
            Assert.Equal("ab<c>de", text.Data);
            Assert.DoesNotContain(document.ChildNodes, n => n is Comment or ProcessingInstruction or PeachBrackets.Dom.Text);
        }

        [Fact]
        public void ATemplatesChildrenAreItsContent()
        {
            var document = XhtmlDomParser.ParseDocument(Page("<template id=\"t\"><p>x</p></template>"));

            var template = ById(document, "t");
            Assert.Empty(template.ChildNodes);
            Assert.Equal("p", Assert.IsType<Element>(Assert.Single(template.Content!.ChildNodes)).LocalName);
        }

        [Fact]
        public void TheDoctypeIsKeptWithoutTheAddressTheEntitiesWereReachedBy()
        {
            var plain = XhtmlDomParser.ParseDocument("<!DOCTYPE html>" + Page("x"));
            var strict = XhtmlDomParser.ParseDocument(
                "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Strict//EN\" \"http://www.w3.org/TR/xhtml1/DTD/xhtml1-strict.dtd\">" + Page("x"));

            Assert.Equal("html", plain.Doctype!.Name);
            Assert.Equal(string.Empty, plain.Doctype.SystemId);
            Assert.Equal("-//W3C//DTD XHTML 1.0 Strict//EN", strict.Doctype!.PublicId);
            Assert.Equal("http://www.w3.org/TR/xhtml1/DTD/xhtml1-strict.dtd", strict.Doctype.SystemId);
        }

        [Fact]
        public void NamedEntitiesAreTextAndAnUnknownOneIsAnError()
        {
            var document = XhtmlDomParser.ParseDocument("<!DOCTYPE html>" + Page("<p id=\"p\">&nbsp;&copy;</p>"));

            Assert.Equal(" ©", ById(document, "p").TextContent);
            Assert.Throws<HtmlRenderException>(() => XhtmlDomParser.ParseDocument("<!DOCTYPE html>" + Page("<p>&nosuch;</p>")));
        }

        [Fact]
        public void ADocumentThatIsNotWellFormedOrNotHtmlOrTooDeepIsAnError()
        {
            Assert.Equal(HtmlRenderErrorType.HtmlParsing, Assert.Throws<HtmlRenderException>(() => XhtmlDomParser.ParseDocument("<html><p></html>")).RenderErrorType);
            Assert.Contains("<html>", Assert.Throws<HtmlRenderException>(() => XhtmlDomParser.ParseDocument("<svg xmlns=\"http://www.w3.org/2000/svg\"/>")).Message);
            Assert.Throws<HtmlRenderException>(() => XhtmlDomParser.ParseDocument(Page(string.Concat(Enumerable.Repeat("<template>", HtmlParser.MaxElementDepth + 5)))));
        }

        [Fact]
        public void TheLanguageIsReadFromXmlLangWhenThereIsNoLang()
        {
            var document = XhtmlDomParser.ParseDocument($"<html xmlns=\"{Ns}\" xml:lang=\"fr\"><body><p id=\"a\" lang=\"de\" xml:lang=\"en\"/><p id=\"b\" xml:lang=\"it\"/></body></html>");

            Assert.Equal("fr", document.DocumentElement!.GetAttribute("xml:lang"));
            Assert.Null(document.DocumentElement.GetAttribute("lang"));
            Assert.Equal("fr", ((ICssDomNode)document.DocumentElement).GetAttribute("lang"));
            Assert.Equal("de", ((ICssDomNode)ById(document, "a")).GetAttribute("lang"));
            Assert.Equal("it", ((ICssDomNode)ById(document, "b")).GetAttribute("lang"));
        }

        [Fact]
        public async Task AStyleRuleForALanguageMatchesXmlLang()
        {
            var xhtml = Page("<p id=\"a\">x</p><p id=\"b\" xml:lang=\"de\">y</p>", head: "<style>p:lang(fr) { color: rgb(1, 2, 3) }</style>")
                .Replace("<html ", "<html xml:lang=\"fr\" ");
            var (root, container) = await LayoutAsync(xhtml, margin: 0, configureContainer: c => c.DocumentSyntax = DocumentSyntax.Xml);

            Assert.Equal("fr", container.DocumentLanguage);
            Assert.Equal("rgb(1, 2, 3)", Find(root, "a").Color);
            Assert.NotEqual("rgb(1, 2, 3)", Find(root, "b").Color);
        }

        [Fact]
        public void AnHtmlReplacedNameInsideAnSvgIsAnElementOfTheSvgAndAPlainBox()
        {
            var document = XhtmlDomParser.ParseDocument(Page("<svg><img id=\"i\" src=\"x.png\"/><input id=\"n\"/></svg><img id=\"o\" src=\"x.png\"/>"));

            Assert.Equal(Namespaces.Svg, ById(document, "i").NamespaceURI);

            var root = LayoutTreeBuilder.Build(document, new LayoutTreeOptions { Xml = true });
            Assert.IsNotType<CssBoxImage>(Find(root, "i"));
            Assert.IsNotType<CssBoxFormField>(Find(root, "n"));
            Assert.IsType<CssBoxImage>(Find(root, "o"));
        }

        [Fact]
        public void AnElementThatDeclaresTheHtmlNamespaceInsideMathMlIsHtml()
        {
            var document = XhtmlDomParser.ParseDocument(Page(
                "<math><mtd><img xmlns=\"http://www.w3.org/1999/xhtml\" id=\"i\" src=\"x.png\"/><h:img xmlns:h=\"http://www.w3.org/1999/xhtml\" id=\"j\"/></mtd></math>"));

            Assert.Equal(Namespaces.Html, ById(document, "i").NamespaceURI);
            Assert.Equal(Namespaces.Html, ById(document, "j").NamespaceURI);
            Assert.IsType<CssBoxImage>(Find(LayoutTreeBuilder.Build(document, new LayoutTreeOptions { Xml = true }), "i"));
        }

        private static CssBox Find(CssBox box, string id) =>
            new[] { box }.Concat(All(box)).First(b => b.HtmlTag?.TryGetAttribute("id") == id);

        private static System.Collections.Generic.IEnumerable<CssBox> All(CssBox box) => box.Boxes.SelectMany(c => new[] { c }.Concat(All(c)));
    }
}
