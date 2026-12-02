using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>Namespace lookup and the namespace-aware queries of the DOM Standard, through the C# API.</summary>
public class DomNamespaceTests
{
    private const string Svg = Namespaces.Svg;

    private static Document Page() => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body></body></html>");

    private static Element Declaring(Document document, string qualifiedName, string? attributeNs, string attribute, string value)
    {
        var element = document.CreateElementNS(null, qualifiedName);
        element.SetAttributeNS(attributeNs, attribute, value);
        return element;
    }

    [Fact]
    public void LookupNamespaceUri_FindsAPrefixOnTheElementItsAncestorsAndItsAttributes()
    {
        var document = Page();
        var root = Declaring(document, "root", Namespaces.Xmlns, "xmlns:a", "urn:a");
        root.SetAttributeNS(Namespaces.Xmlns, "xmlns", "urn:default");
        var child = document.CreateElementNS("urn:b", "b:child");
        var text = document.CreateTextNode("t");
        root.AppendChild(child);
        child.AppendChild(text);
        child.SetAttributeNS(null, "x", "1");

        Assert.Equal("urn:a", root.LookupNamespaceUri("a"));
        Assert.Equal("urn:a", child.LookupNamespaceUri("a"));
        Assert.Equal("urn:a", text.LookupNamespaceUri("a"));
        Assert.Equal("urn:b", child.LookupNamespaceUri("b"));
        Assert.Null(root.LookupNamespaceUri("b"));
        Assert.Equal("urn:default", child.LookupNamespaceUri(null));
        Assert.Equal("urn:default", child.LookupNamespaceUri(string.Empty));
        Assert.Equal("urn:a", child.GetAttributeNodeNS(null, "x")!.LookupNamespaceUri("a"));
        Assert.Null(new DocumentFragment().LookupNamespaceUri("a"));
        Assert.Null(document.Doctype!.LookupNamespaceUri("a"));
        Assert.Null(document.CreateAttribute("loose").LookupNamespaceUri("a"));
        Assert.Equal(Namespaces.Html, document.LookupNamespaceUri(null));
        Assert.Null(new Document().LookupNamespaceUri(null));
    }

    [Fact]
    public void AnEmptyXmlnsDeclaration_UndeclaresTheDefaultNamespace()
    {
        var document = Page();
        var root = Declaring(document, "root", Namespaces.Xmlns, "xmlns", "urn:default");
        var child = Declaring(document, "child", Namespaces.Xmlns, "xmlns", "");
        root.AppendChild(child);

        Assert.Null(child.LookupNamespaceUri(null));
        Assert.True(child.IsDefaultNamespace(null));
        Assert.True(root.IsDefaultNamespace("urn:default"));
        Assert.False(root.IsDefaultNamespace("urn:other"));
    }

    [Fact]
    public void LookupPrefix_FindsADeclarationOrTheElementsOwnPrefix()
    {
        var document = Page();
        var root = Declaring(document, "root", Namespaces.Xmlns, "xmlns:a", "urn:a");
        var child = document.CreateElementNS("urn:b", "b:child");
        root.AppendChild(child);
        var text = document.CreateTextNode("t");
        child.AppendChild(text);

        Assert.Equal("a", child.LookupPrefix("urn:a"));
        Assert.Equal("b", child.LookupPrefix("urn:b"));
        Assert.Equal("a", text.LookupPrefix("urn:a"));
        Assert.Null(root.LookupPrefix("urn:b"));
        Assert.Null(root.LookupPrefix(null));
        Assert.Null(root.LookupPrefix(""));
        Assert.Null(new DocumentFragment().LookupPrefix("urn:a"));
        Assert.Null(document.Doctype!.LookupPrefix("urn:a"));
        Assert.Equal("a", root.OwnerDocument!.CreateElementNS("urn:a", "a:x").LookupPrefix("urn:a"));
    }

    [Fact]
    public void GetElementsByTagNameNS_MatchesNamespaceAndLocalNameWithWildcards()
    {
        var document = Page();
        var body = document.Body!;
        var circle = document.CreateElementNS(Svg, "circle");
        var other = document.CreateElementNS("urn:x", "x:circle");
        var svg = document.CreateElementNS(Svg, "svg");
        svg.AppendChild(circle);
        body.AppendChild(svg);
        body.AppendChild(other);
        var plain = document.CreateElementNS(null, "circle");
        body.AppendChild(plain);

        Assert.Equal([circle], document.GetElementsByTagNameNS(Svg, "circle"));
        Assert.Equal([circle, other, plain], document.GetElementsByTagNameNS("*", "circle"));
        Assert.Equal([svg, circle], body.GetElementsByTagNameNS(Svg, "*"));
        Assert.Equal([plain], body.GetElementsByTagNameNS(null, "circle"));
        Assert.Equal([plain], body.GetElementsByTagNameNS("", "circle"));
        Assert.Empty(body.GetElementsByTagNameNS("urn:none", "*"));
        Assert.Empty(new Document().GetElementsByTagNameNS("*", "*"));
    }

    [Fact]
    public void HasAttributeNS_TellsANamespacedAttributeFromAPlainOne()
    {
        var document = Page();
        var element = document.CreateElement("a");
        element.SetAttributeNS(Namespaces.XLink, "xlink:href", "u");
        element.SetAttribute("href", "v");

        Assert.True(element.HasAttributeNS(Namespaces.XLink, "href"));
        Assert.True(element.HasAttributeNS(null, "href"));
        Assert.False(element.HasAttributeNS("urn:x", "href"));
        Assert.False(element.HasAttributeNS(Namespaces.XLink, "xlink:href"));
    }
}
