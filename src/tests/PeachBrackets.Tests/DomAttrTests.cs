using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The public DOM's Attr and NamedNodeMap: attributes as nodes that can be made, moved and taken off, and the live map of them.</summary>
public class DomAttrTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void AnAttribute_IsANode_ThatKeepsItsValueOffAnElement()
    {
        var document = Parse("<p id=a></p>");
        var attr = document.CreateAttribute("DATA-X");

        Assert.Equal(("data-x", NodeType.Attribute, string.Empty), (attr.Name, attr.NodeType, attr.Value));
        Assert.Null(attr.OwnerElement);
        Assert.Same(document, attr.OwnerDocument);

        attr.Value = "1";
        Assert.Equal("1", attr.TextContent);
        var element = document.GetElementById("a")!;
        Assert.Null(element.SetAttributeNode(attr));
        Assert.Same(element, attr.OwnerElement);
        Assert.Equal("1", element.GetAttribute("data-x"));
        Assert.Same(attr, element.GetAttributeNode("data-x"));
    }

    [Fact]
    public void AnAttributeOnAnElement_ChangesTheElement_AndRaisesRecords()
    {
        var document = Parse("<p id=a x=1></p>");
        var element = document.GetElementById("a")!;
        var seen = new List<MutationRecord>();
        document.Mutated += seen.Add;

        element.GetAttributeNode("x")!.Value = "2";
        Assert.Equal("2", element.GetAttribute("x"));
        Assert.Equal(("x", "1"), (seen[0].AttributeName, seen[0].OldValue));
    }

    [Fact]
    public void SetAttributeNode_ReplacesTheSameNameAndRefusesAnotherElementsAttribute()
    {
        var document = Parse("<p id=a x=1></p><p id=b></p>");
        var a = document.GetElementById("a")!;
        var b = document.GetElementById("b")!;
        var old = a.GetAttributeNode("x")!;
        var replacement = document.CreateAttribute("x");
        replacement.Value = "9";

        Assert.Same(old, a.SetAttributeNode(replacement));
        Assert.Null(old.OwnerElement);
        Assert.Equal("1", old.Value);
        Assert.Equal("9", a.GetAttribute("x"));
        Assert.Same(replacement, a.SetAttributeNode(replacement));
        Assert.Equal(DomException.InUseAttributeError, Assert.Throws<DomException>(() => b.SetAttributeNode(replacement)).Name);
    }

    [Fact]
    public void RemoveAttributeNode_TakesItOff_AndKeepsTheValue()
    {
        var document = Parse("<p id=a x=1></p>");
        var a = document.GetElementById("a")!;
        var x = a.GetAttributeNode("x")!;

        Assert.Same(x, a.RemoveAttributeNode(x));
        Assert.False(a.HasAttribute("x"));
        Assert.Equal("1", x.Value);
        Assert.Equal(DomException.NotFoundError, Assert.Throws<DomException>(() => a.RemoveAttributeNode(x)).Name);
    }

    [Fact]
    public void NamespacedAttributes_AreFoundByNamespaceAndLocalName()
    {
        var document = new Document(isHtml: false);
        var e = document.CreateElementNS(null, "e");
        var attr = document.CreateAttributeNS("urn:p", "p:x");
        attr.Value = "v";

        e.SetAttributeNode(attr);

        Assert.Equal(("urn:p", "p", "x"), (attr.NamespaceURI, attr.Prefix, attr.LocalName));
        Assert.Same(attr, e.GetAttributeNodeNS("urn:p", "x"));
        Assert.Null(e.GetAttributeNodeNS(null, "x"));
        Assert.Equal(DomException.NamespaceError, Assert.Throws<DomException>(() => document.CreateAttributeNS(null, "p:x")).Name);
    }

    [Fact]
    public void TheAttributesMap_IsLive_AndWorksByNameIndexAndNamespace()
    {
        var document = Parse("<p id=a x=1 y=2></p>");
        var a = document.GetElementById("a")!;
        var map = a.Attributes;

        Assert.Same(map, a.Attributes);
        Assert.Equal(3, map.Length);
        Assert.Equal("x", map[1].Name);
        Assert.Null(map.Item(5));
        Assert.Equal("2", map.GetNamedItem("Y")!.Value);

        a.SetAttribute("z", "3");
        Assert.Equal(4, map.Length);
        Assert.Equal("x", map.RemoveNamedItem("x").Name);
        Assert.Equal(["id", "y", "z"], map.Select(attr => attr.Name));
        Assert.Equal(DomException.NotFoundError, Assert.Throws<DomException>(() => map.RemoveNamedItem("nope")).Name);
    }

    [Fact]
    public void ACloneOfAnAttribute_IsOnNoElement()
    {
        var document = Parse("<p id=a x=1></p>");
        var x = document.GetElementById("a")!.GetAttributeNode("x")!;

        var clone = (Attr)x.CloneNode();

        Assert.Null(clone.OwnerElement);
        Assert.Equal(("x", "1"), (clone.Name, clone.Value));
    }
}
