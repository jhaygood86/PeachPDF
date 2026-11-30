using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The public DOM's DomParser and XmlSerializer: markup to a document, and a node back to XML.</summary>
public class DomParsingTests
{
    [Fact]
    public void Html_IsParsedAsAPageIs_WithoutRunningScripts()
    {
        var document = new DomParser().ParseFromString("<p id=a>one<b>two</b><script>x()</script>", DomParserType.TextHtml);

        Assert.True(document.IsHtml);
        Assert.Equal("text/html", document.ContentType);
        Assert.Equal("onetwo", document.GetElementById("a")!.TextContent);
        Assert.NotNull(document.Body);
    }

    [Fact]
    public void Xml_CDataSections_AreCDataSectionNodes_IncludingEmptyOnes()
    {
        var document = new DomParser().ParseFromString("<r><![CDATA[<b>&]]><![CDATA[]]></r>", DomParserType.TextXml);

        var children = document.DocumentElement!.ChildNodes;
        Assert.Equal(2, children.Count);
        Assert.All(children, child => Assert.IsType<CDataSection>(child));
        Assert.Equal("<b>&", children[0].TextContent);
        Assert.Equal("#cdata-section", children[0].NodeName);
    }

    [Fact]
    public void Xml_KeepsNamespacesPrefixesAndEveryKindOfNode()
    {
        var document = new DomParser().ParseFromString(
            "<?xml version=\"1.0\"?><!DOCTYPE r><!--c--><r xmlns=\"urn:r\" xmlns:p=\"urn:p\"><p:a p:x=\"1\" y=\"2\">text<![CDATA[<raw>]]></p:a><?pi data?><e/></r>",
            DomParserType.ApplicationXml);

        Assert.False(document.IsHtml);
        Assert.Equal("application/xml", document.ContentType);
        var root = document.DocumentElement!;
        Assert.Equal(("urn:r", null, "r"), (root.NamespaceURI, root.Prefix, root.LocalName));
        var a = (Element)root.FirstChild!;
        Assert.Equal(("urn:p", "p", "a"), (a.NamespaceURI, a.Prefix, a.LocalName));
        Assert.Equal("1", a.GetAttributeNS("urn:p", "x"));
        Assert.Equal("2", a.GetAttribute("y"));
        Assert.Equal("text<raw>", a.TextContent);
        Assert.Equal(NodeType.ProcessingInstruction, root.ChildNodes[1].NodeType);
        Assert.Equal("urn:r", ((Element)root.ChildNodes[2]).NamespaceURI);
    }

    [Fact]
    public void XmlThatIsNotWellFormed_IsADocumentWithOneParserError()
    {
        var document = new DomParser().ParseFromString("<a><b></a>", DomParserType.TextXml);

        var root = document.DocumentElement!;
        Assert.Equal("parsererror", root.LocalName);
        Assert.False(string.IsNullOrEmpty(root.TextContent));
        Assert.Single(document.ChildNodes);
    }

    [Fact]
    public void TheMediaTypes_AreTheStandardsOnes()
    {
        Assert.True(DomParser.TryParseMediaType("image/svg+xml", out var type));
        Assert.Equal(DomParserType.ImageSvgXml, type);
        Assert.False(DomParser.TryParseMediaType("text/plain", out _));
        Assert.Equal("application/xhtml+xml", DomParser.MediaType(DomParserType.ApplicationXhtmlXml));
    }

    [Fact]
    public void XmlSerializer_WritesNamespacesWhereTheyAreNeeded_AndMakesUpPrefixes()
    {
        var document = new Document(isHtml: false);
        var root = document.CreateElementNS("urn:r", "r");
        document.AppendChild(root);
        var child = document.CreateElementNS("urn:p", "p:a");
        child.SetAttributeNS("urn:q", "x", "1&2");
        root.AppendChild(child);
        root.AppendChild(document.CreateElementNS("urn:r", "empty"));
        child.AppendChild(document.CreateTextNode("a<b"));

        Assert.Equal(
            "<r xmlns=\"urn:r\"><p:a xmlns:p=\"urn:p\" xmlns:ns1=\"urn:q\" ns1:x=\"1&amp;2\">a&lt;b</p:a><empty/></r>",
            new XmlSerializer().SerializeToString(root));
    }

    [Fact]
    public void XmlSerializer_WritesHtmlElementsTheXhtmlWay()
    {
        var document = new DomParser().ParseFromString("<p>a<br>b<img src=x></p>", DomParserType.TextHtml);
        var p = document.GetElementsByTagName("p")[0];

        Assert.Equal("<p xmlns=\"http://www.w3.org/1999/xhtml\">a<br />b<img src=\"x\" /></p>", new XmlSerializer().SerializeToString(p));
    }

    [Fact]
    public void ParsedXml_WrittenBack_IsTheSame()
    {
        var xml = "<r xmlns=\"urn:r\" xmlns:p=\"urn:p\"><p:a p:x=\"1\">t</p:a></r>";
        var document = new DomParser().ParseFromString(xml, DomParserType.ApplicationXml);

        Assert.Equal(xml, new XmlSerializer().SerializeToString(document));
    }

    [Fact]
    public void WellFormedSerializing_RefusesWhatXmlCannotHold()
    {
        var document = new Document(isHtml: false);
        var root = document.CreateElementNS(null, "r");
        root.AppendChild(document.CreateComment("a--b"));

        var error = Assert.Throws<DomException>(() => XmlSerializer.Serialize(root, requireWellFormed: true));
        Assert.Equal(DomException.InvalidStateError, error.Name);
        Assert.Equal("<r><!--a--b--></r>", XmlSerializer.Serialize(root, requireWellFormed: false));
    }
}
