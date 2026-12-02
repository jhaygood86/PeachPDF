using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>Documents, fragments and doctypes as nodes, the names the factory methods accept, cloning a document and importing nodes.</summary>
public class DomDocumentApiTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void TheNodesThatHaveNoTextContent_IgnoreItBeingSet()
    {
        var document = Parse("<p>x</p>");
        var doctype = document.Doctype!;

        Assert.Null(document.TextContent);
        document.TextContent = "ignored";
        Assert.Equal("#document", document.NodeName);
        Assert.Equal(NodeType.Document, document.NodeType);
        Assert.Null(doctype.TextContent);
        doctype.TextContent = "ignored";
        Assert.Equal("html", doctype.NodeName);
        Assert.Equal("x", document.Body!.TextContent);

        var fragment = new DocumentFragment();
        Assert.Equal("#document-fragment", fragment.NodeName);
        Assert.Equal(NodeType.DocumentFragment, fragment.NodeType);
        Assert.Null(fragment.OwnerDocument);
        Assert.Null(fragment.GetElementById(string.Empty));
    }

    [Fact]
    public void ClonedDocumentsAndDoctypes_KeepWhatTheyAre()
    {
        var document = Parse("<p>x</p>");
        var doctype = (DocumentType)document.Doctype!.CloneNode();

        Assert.Equal("html", doctype.Name);
        var shallow = (Document)document.CloneNode();
        Assert.Equal(document.ContentType, shallow.ContentType);
        Assert.Equal(document.Mode, shallow.Mode);
        Assert.Null(shallow.DocumentElement);
        var deep = (Document)document.CloneNode(true);
        Assert.Equal("<p>x</p>", deep.GetElementsByTagName("p").Single().OuterHtml);
    }

    [Fact]
    public void ImportingANodeCopiesItIntoTheDocument_ButNotADocumentOrAShadowRoot()
    {
        var document = Parse("<div id=h></div>");
        var other = Parse("<p id=p>x<b>y</b></p>");
        var imported = (Element)document.ImportNode(other.GetElementById("p")!, deep: true);

        Assert.Same(document, imported.OwnerDocument);
        Assert.Equal("x<b>y</b>", imported.InnerHtml);
        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => document.ImportNode(other)).Name);
        var shadow = document.GetElementById("h")!.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => document.ImportNode(shadow)).Name);
        Assert.Throws<ArgumentNullException>(() => document.ImportNode(null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1a")]
    [InlineData("a b")]
    [InlineData("a>b")]
    public void AttributeNamesThatAreNotXmlNames_AreRefused(string name)
    {
        var document = Parse(string.Empty);

        Assert.Equal(DomException.InvalidCharacterError, Assert.Throws<DomException>(() => document.CreateAttribute(name)).Name);
    }

    [Fact]
    public void AttributeNamesWithALoneSurrogate_AreRefused()
    {
        var document = Parse(string.Empty);

        Assert.Equal(DomException.InvalidCharacterError, Assert.Throws<DomException>(() => document.CreateAttribute(new string((char)0xD800, 1))).Name);
        Assert.Equal(DomException.InvalidCharacterError, Assert.Throws<DomException>(() => document.CreateAttribute("a" + (char)0xDC00 + "b")).Name);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("_a-b.c")]
    [InlineData("data-x")]
    [InlineData("élément")]
    [InlineData("a𝐀b")]
    [InlineData("n·m")]
    public void AttributeNamesThatAreXmlNames_AreAccepted(string name) =>
        Assert.Equal(name, Parse(string.Empty).CreateAttribute(name).Name);

    [Theory]
    [InlineData("")]
    [InlineData("a b")]
    [InlineData(":")]
    [InlineData("1x")]
    public void QualifiedNamesThatAreNotValid_AreRefused(string name)
    {
        var document = Parse(string.Empty);

        Assert.Equal(DomException.InvalidCharacterError, Assert.Throws<DomException>(() => document.CreateElementNS("urn:x", name)).Name);
    }

    [Fact]
    public void ACDataSectionIsForXmlDocumentsOnly_AndCannotHoldItsOwnEnd()
    {
        var html = Parse(string.Empty);
        var xml = DomParser.ParseXml("<r/>");

        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => html.CreateCDataSection("x")).Name);
        Assert.Equal(DomException.InvalidCharacterError, Assert.Throws<DomException>(() => xml.CreateCDataSection("a]]>b")).Name);
        Assert.Equal("#cdata-section", xml.CreateCDataSection("ok").NodeName);
    }
}
