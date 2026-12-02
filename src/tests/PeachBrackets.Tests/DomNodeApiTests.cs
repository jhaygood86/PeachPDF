using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The small corners of the public DOM: attribute nodes and the attribute map, text and processing instructions, node equality, and the document's child rules.</summary>
public class DomNodeApiTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void TheAttributeMap_FindsSetsAndRemovesAttributesByName()
    {
        var document = Parse("<div id=a data-x=1></div>");
        var div = document.GetElementById("a")!;
        var map = div.Attributes;

        Assert.Equal("1", map.GetNamedItem("data-x")!.Value);
        Assert.True(map.GetNamedItem("data-x")!.Specified);
        Assert.Equal("data-x", map.GetNamedItem("data-x")!.NodeName);
        Assert.Null(map.GetNamedItemNS(Namespaces.Xml, "lang"));

        var lang = document.CreateAttributeNS(Namespaces.Xml, "xml:lang");
        lang.Value = "fr";
        Assert.Null(map.SetNamedItemNS(lang));
        Assert.Equal("fr", map.GetNamedItemNS(Namespaces.Xml, "lang")!.Value);

        var replacement = document.CreateAttribute("data-x");
        replacement.Value = "2";
        Assert.Equal("1", map.SetNamedItem(replacement)!.Value);
        Assert.Equal("2", div.GetAttribute("data-x"));

        Assert.Equal("fr", map.RemoveNamedItemNS(Namespaces.Xml, "lang").Value);
        Assert.Equal("2", map.RemoveNamedItem("data-x").Value);
        Assert.Equal(DomException.NotFoundError, Assert.Throws<DomException>(() => map.RemoveNamedItem("data-x")).Name);
        Assert.Equal(DomException.NotFoundError, Assert.Throws<DomException>(() => map.RemoveNamedItemNS(null, "nothing")).Name);

        using var each = ((System.Collections.IEnumerable)map).GetEnumerator() as IDisposable;
        Assert.Equal(["id"], map.Select(attribute => attribute.Name));
    }

    [Fact]
    public void AnAttributeNode_TakesATextContentAndTheNodeAPIsOfElements()
    {
        var document = Parse("<p id=a></p>");
        var p = document.GetElementById("a")!;
        var attribute = document.CreateAttribute("title");
        attribute.TextContent = "hello";
        Assert.Equal("hello", attribute.Value);
        attribute.TextContent = null!;
        Assert.Equal(string.Empty, attribute.Value);

        Assert.Null(p.SetAttributeNodeNS(attribute));
        Assert.Same(p, attribute.OwnerElement);
        Assert.True(p.ToggleAttribute("hidden"));
        Assert.True(p.ToggleAttribute("hidden", true));
        Assert.False(p.ToggleAttribute("hidden"));
        Assert.False(p.ToggleAttribute("hidden", false));
        Assert.True(p.ToggleAttribute("hidden", true));
        Assert.False(p.ToggleAttribute("hidden", false));
        Assert.False(p.HasAttribute("hidden"));
    }

    [Fact]
    public void TextNodes_ReadTheirNeighboursAsWholeText()
    {
        var document = Parse("<p id=a></p>");
        var p = document.GetElementById("a")!;
        var one = document.CreateTextNode("one ");
        var two = document.CreateTextNode("two ");
        var three = document.CreateTextNode("three");
        p.AppendChild(one);
        p.AppendChild(two);
        p.AppendChild(document.CreateComment("between"));
        p.AppendChild(three);

        Assert.Equal("one two ", one.WholeText);
        Assert.Equal("one two ", two.WholeText);
        Assert.Equal("three", three.WholeText);
    }

    [Fact]
    public void ACommentAndAProcessingInstruction_CloneAndCompareByTheirData()
    {
        var document = Parse(string.Empty);
        var comment = new Comment("note");
        Assert.Equal("#comment", comment.NodeName);
        Assert.Equal(NodeType.Comment, comment.NodeType);

        var instruction = document.CreateProcessingInstruction("xml-stylesheet", "href=a.css");
        var copy = (ProcessingInstruction)instruction.CloneNode();
        Assert.Equal("xml-stylesheet", copy.Target);
        Assert.Equal("href=a.css", copy.Data);
        Assert.True(instruction.IsEqualNode(copy));
        copy.Data = "href=b.css";
        Assert.False(instruction.IsEqualNode(copy));
        Assert.False(instruction.IsEqualNode(document.CreateProcessingInstruction("other", "href=a.css")));

        var cloned = (Comment)comment.CloneNode();
        Assert.True(comment.IsEqualNode(cloned));
        Assert.False(comment.IsEqualNode(new Comment("different")));
        Assert.False(comment.IsEqualNode(instruction));
        Assert.False(comment.IsEqualNode(null!));
    }

    [Fact]
    public void IsEqualNode_ComparesTypesElementsAttributesAndChildren()
    {
        var document = Parse("<div id=a class=c><b>x</b></div><div id=b class=c><b>x</b></div><div id=c class=d><b>x</b></div><div id=d class=c><i>x</i></div>");
        var a = document.GetElementById("a")!;

        Assert.True(a.IsEqualNode(a.CloneNode(true)));
        Assert.False(a.IsEqualNode(a.CloneNode(false)));
        Assert.False(a.IsEqualNode(document.GetElementById("b")!));
        Assert.False(a.IsEqualNode(document.GetElementById("d")!));
        Assert.False(document.GetElementById("c")!.IsEqualNode(document.GetElementById("b")!));

        var one = document.CreateDocumentType("html", "-//W3C//DTD", "x.dtd");
        Assert.True(one.IsEqualNode(document.CreateDocumentType("html", "-//W3C//DTD", "x.dtd")));
        Assert.False(one.IsEqualNode(document.CreateDocumentType("html", "-//W3C//DTD", "y.dtd")));
        Assert.False(one.IsEqualNode(document.CreateDocumentType("svg", "-//W3C//DTD", "x.dtd")));

        var paragraph = document.CreateElement("p");
        var other = document.CreateElementNS(Namespaces.Svg, "p");
        Assert.False(paragraph.IsEqualNode(other));
    }

    [Fact]
    public void ReplaceChild_MovesTheNewNodeAndRefusesAStranger()
    {
        var document = Parse("<div id=a><i>1</i></div><div id=b><b>2</b></div>");
        var a = document.GetElementById("a")!;
        var b = document.GetElementById("b")!;
        var italic = a.FirstChild!;
        var bold = b.FirstChild!;

        Assert.Same(italic, a.ReplaceChild(bold, italic));
        Assert.Equal("<b>2</b>", a.InnerHtml);
        Assert.Equal(string.Empty, b.InnerHtml);
        Assert.Equal(DomException.NotFoundError, Assert.Throws<DomException>(() => a.ReplaceChild(document.CreateElement("p"), italic)).Name);
    }

    [Fact]
    public void ATemplate_ClonesItsContentOnlyWhenTheCopyIsDeep()
    {
        var document = Parse("<template id=t><p>inside</p></template>");
        var template = document.GetElementById("t")!;

        Assert.Equal("<p>inside</p>", ((Element)template.CloneNode(true)).InnerHtml);
        Assert.Equal(string.Empty, ((Element)template.CloneNode(false)).InnerHtml);
    }

    [Fact]
    public void ADocument_RefusesChildrenItCannotHold()
    {
        var document = new Document();
        var doctype = document.CreateDocumentType("html");
        var html = document.CreateElement("html");

        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => document.AppendChild(document.CreateTextNode("text"))).Name);
        document.AppendChild(html);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => document.AppendChild(document.CreateElement("second"))).Name);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => document.AppendChild(doctype)).Name);
        document.InsertBefore(doctype, html);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => document.AppendChild(document.CreateDocumentType("again"))).Name);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => document.InsertBefore(document.CreateElement("early"), doctype)).Name);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => html.AppendChild(document.CreateDocumentType("inside"))).Name);

        var fragment = document.CreateDocumentFragment();
        fragment.AppendChild(document.CreateTextNode("loose"));
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => document.ReplaceChild(fragment, html)).Name);
    }

    [Fact]
    public void ALanguageDeclaredOnlyWithAnXmlAttribute_IsStillTheLanguageOfAnXhtmlDocument()
    {
        var document = DomParser.ParseXml("<html xmlns='http://www.w3.org/1999/xhtml'><body><p id='a' xml:lang='de'>x</p></body></html>", "application/xhtml+xml");

        Assert.NotNull(document.QuerySelector("p:lang(de)"));
        Assert.Null(document.QuerySelector("p:lang(fr)"));
    }
}
