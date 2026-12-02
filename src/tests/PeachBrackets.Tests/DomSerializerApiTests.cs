using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>Writing the DOM back as markup: the XML serializer's well-formedness checks and its choices of prefixes, and the HTML serializer's document types and shadow roots.</summary>
public class DomSerializerApiTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void ADocumentType_IsWrittenWithItsIdentifiers()
    {
        var document = new Document();
        Assert.Equal("<!DOCTYPE html>", XmlSerializer.Serialize(document.CreateDocumentType("html"), requireWellFormed: true));
        Assert.Equal("<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0//EN\" \"x.dtd\">", XmlSerializer.Serialize(document.CreateDocumentType("html", "-//W3C//DTD XHTML 1.0//EN", "x.dtd"), requireWellFormed: true));
        Assert.Equal("<!DOCTYPE html SYSTEM \"x.dtd\">", XmlSerializer.Serialize(document.CreateDocumentType("html", string.Empty, "x.dtd"), requireWellFormed: true));

        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => XmlSerializer.Serialize(document.CreateDocumentType("html", "bad^id", string.Empty), requireWellFormed: true)).Name);
        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => XmlSerializer.Serialize(document.CreateDocumentType("html", "ok", "has\"both'quotes"), requireWellFormed: true)).Name);
        Assert.Contains("bad^id", XmlSerializer.Serialize(document.CreateDocumentType("html", "bad^id", string.Empty), requireWellFormed: false));
    }

    [Fact]
    public void WellFormedXml_RefusesWhatXmlCannotSay()
    {
        var document = DomParser.ParseXml("<r/>");
        var root = document.CreateElementNS("urn:x", "root");
        var bad = Assert.Throws<DomException>(() => XmlSerializer.Serialize(document.CreateCDataSection(""), requireWellFormed: true));
        Assert.Equal(DomException.InvalidStateError, bad.Name);
        Assert.Throws<DomException>(() => XmlSerializer.Serialize(document.CreateCDataSection("\u0001"), requireWellFormed: true));
        Assert.Throws<DomException>(() => XmlSerializer.Serialize(document.CreateTextNode("\u0002"), requireWellFormed: true));
        Assert.Throws<DomException>(() => XmlSerializer.Serialize(document.CreateComment("a--b"), requireWellFormed: true));
        Assert.Throws<DomException>(() => XmlSerializer.Serialize(document.CreateComment("ends-"), requireWellFormed: true));
        Assert.Throws<DomException>(() => XmlSerializer.Serialize(document.CreateProcessingInstruction("a:b", "x"), requireWellFormed: true));
        Assert.Throws<DomException>(() => XmlSerializer.Serialize(document.CreateProcessingInstruction("XML", "x"), requireWellFormed: true));
        Assert.Throws<DomException>(() => XmlSerializer.Serialize(document.CreateProcessingInstruction("t", "a?>b"), requireWellFormed: true));
        Assert.Throws<DomException>(() => XmlSerializer.Serialize(document.CreateElementNS("urn:x", "1bad"), requireWellFormed: true));

        Assert.Equal("<![CDATA[ok]]>", XmlSerializer.Serialize(document.CreateCDataSection("ok"), requireWellFormed: true));
        Assert.Equal("<?t?>", XmlSerializer.Serialize(document.CreateProcessingInstruction("t", string.Empty), requireWellFormed: true));
        Assert.Equal("<?t a b?>", XmlSerializer.Serialize(document.CreateProcessingInstruction("t", "a b"), requireWellFormed: true));
        Assert.Equal("a &amp; &lt;b&gt; 😀", XmlSerializer.Serialize(document.CreateTextNode("a & <b> 😀"), requireWellFormed: true));
        Assert.NotNull(root);
    }

    [Fact]
    public void TheXmlSerializer_ChoosesPrefixesAndDeclaresNamespaces()
    {
        var document = new Document();
        var root = document.CreateElementNS("urn:a", "a:root");
        var child = document.CreateElementNS("urn:b", "child");
        var grandchild = document.CreateElementNS("urn:a", "grand");
        var same = document.CreateElementNS("urn:b", "b:same");
        root.AppendChild(child);
        child.AppendChild(grandchild);
        child.AppendChild(same);
        child.SetAttributeNS("urn:c", "c:attr", "1");
        child.SetAttributeNS("urn:d", "plain", "2");
        child.SetAttributeNS("http://www.w3.org/2000/xmlns/", "xmlns:z", "urn:z");

        var xml = new XmlSerializer().SerializeToString(root);

        Assert.StartsWith("<a:root xmlns:a=\"urn:a\">", xml);
        Assert.Contains("<child xmlns=\"urn:b\"", xml);
        Assert.True(xml.Contains("attr=\"1\"", StringComparison.Ordinal), xml);
        Assert.Contains("xmlns:z=\"urn:z\"", xml);
        Assert.Contains("<same", xml);

        var reparsed = DomParser.ParseXml(xml);
        Assert.Equal("urn:b", reparsed.DocumentElement!.FirstElementChild!.NamespaceURI);
    }

    [Fact]
    public void AnXmlNamespaceDeclaration_OnTheElementIsKeptAndAnEmptyOneUndeclares()
    {
        var document = DomParser.ParseXml("<root xmlns='urn:a'><inner xmlns=''><deep/></inner><other xmlns='urn:a'/></root>");
        var xml = new XmlSerializer().SerializeToString(document);

        Assert.Contains("<inner xmlns=\"\">", xml);
        Assert.Contains("<other/>", xml.Replace(" xmlns=\"urn:a\"", string.Empty));
        Assert.Equal(xml, new XmlSerializer().SerializeToString(DomParser.ParseXml(xml)));
    }

    [Fact]
    public void TheHtmlSerializer_WritesAttributesTextAndTemplatesAsTheStandardSays()
    {
        var document = Parse("<pre id=p></pre><p id=q title=\"a &quot;b&quot; &amp; c\">x &lt; y &nbsp;z</p><textarea id=t></textarea><template id=m><b>in</b></template>");
        document.GetElementById("p")!.TextContent = "\nfirst";
        document.GetElementById("t")!.TextContent = "\nrow";

        Assert.Equal("<pre id=\"p\">\n\nfirst</pre>", document.GetElementById("p")!.OuterHtml);
        Assert.Equal("<p id=\"q\" title=\"a &quot;b&quot; &amp; c\">x &lt; y &nbsp;z</p>", document.GetElementById("q")!.OuterHtml);
        Assert.Equal("<textarea id=\"t\">\n\nrow</textarea>", document.GetElementById("t")!.OuterHtml);
        Assert.Equal("<b>in</b>", document.GetElementById("m")!.InnerHtml);
    }
}
