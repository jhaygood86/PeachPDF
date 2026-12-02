using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The public DOM: the tree, attribute, document and shadow root operations the DOM standard defines, as a consumer uses them.</summary>
public class DomTests
{
    private static (Document Document, Element Root) NewHtml()
    {
        var document = new Document();
        var html = document.CreateElement("HTML");
        document.AppendChild(html);
        return (document, html);
    }

    [Fact]
    public void AnHtmlDocumentLowercasesNamesAndUppercasesTagNames()
    {
        var (document, html) = NewHtml();
        var div = document.CreateElement("DiV");
        div.SetAttribute("DATA-X", "1");

        Assert.Equal("div", div.LocalName);
        Assert.Equal("DIV", div.TagName);
        Assert.Equal(Namespaces.Html, div.NamespaceURI);
        Assert.Equal("1", div.GetAttribute("data-x"));
        Assert.Equal("1", div.GetAttribute("Data-X"));
        Assert.Equal(["data-x"], div.GetAttributeNames());
        Assert.Equal("html", html.LocalName);
    }

    [Fact]
    public void AnXmlDocumentKeepsCaseAndHasNoNamespaceByDefault()
    {
        var document = new Document(isHtml: false);
        var element = document.CreateElement("Item");
        element.SetAttribute("Key", "v");

        Assert.Equal("Item", element.TagName);
        Assert.Null(element.NamespaceURI);
        Assert.Null(element.GetAttribute("key"));
        Assert.Equal("v", element.GetAttribute("Key"));
    }

    [Fact]
    public void TheTreeIsNavigableBothWays()
    {
        var (document, html) = NewHtml();
        var a = document.CreateElement("a");
        var b = document.CreateElement("b");
        var c = document.CreateTextNode("t");
        html.AppendChild(a);
        html.AppendChild(c);
        html.InsertBefore(b, c);

        Assert.Equal([a, b, c], html.ChildNodes);
        Assert.Same(a, html.FirstChild);
        Assert.Same(c, html.LastChild);
        Assert.Same(b, a.NextSibling);
        Assert.Same(b, c.PreviousSibling);
        Assert.Null(a.PreviousSibling);
        Assert.Null(c.NextSibling);
        Assert.Same(html, b.ParentNode);
        Assert.Same(html, b.ParentElement);
        Assert.Same(document, html.ParentNode);
        Assert.Null(html.ParentElement);
        Assert.Equal([a, b], html.Children);
        Assert.Same(b, a.NextElementSibling);
        Assert.Same(a, b.PreviousElementSibling);
        Assert.Equal(2, html.ChildElementCount);
        Assert.True(document.Contains(c));
        Assert.False(a.Contains(b));
        Assert.True(a.Contains(a));
        Assert.Same(document, c.GetRootNode());
        Assert.True(c.IsConnected);
    }

    [Fact]
    public void AppendingANodeMovesItFromItsOldParent()
    {
        var (document, html) = NewHtml();
        var first = document.CreateElement("div");
        var second = document.CreateElement("div");
        var child = document.CreateElement("p");
        html.AppendChild(first);
        html.AppendChild(second);
        first.AppendChild(child);
        second.AppendChild(child);

        Assert.Empty(first.ChildNodes);
        Assert.Equal([child], second.ChildNodes);
        Assert.Same(second, child.ParentNode);
    }

    [Fact]
    public void AFragmentAddsItsChildrenAndIsLeftEmpty()
    {
        var (document, html) = NewHtml();
        var fragment = document.CreateDocumentFragment();
        var x = document.CreateElement("x");
        var y = document.CreateElement("y");
        fragment.AppendChild(x);
        fragment.AppendChild(y);
        var anchor = document.CreateElement("z");
        html.AppendChild(anchor);

        html.InsertBefore(fragment, anchor);

        Assert.Equal([x, y, anchor], html.ChildNodes);
        Assert.Empty(fragment.ChildNodes);
    }

    [Fact]
    public void RemoveAndReplaceChange_TheChildList()
    {
        var (document, html) = NewHtml();
        var a = document.CreateElement("a");
        var b = document.CreateElement("b");
        var c = document.CreateElement("c");
        html.AppendChild(a);
        html.AppendChild(b);

        Assert.Same(a, html.ReplaceChild(c, a));
        Assert.Equal([c, b], html.ChildNodes);
        Assert.Null(a.ParentNode);

        Assert.Same(c, html.RemoveChild(c));
        Assert.Equal([b], html.ChildNodes);

        b.Remove();
        Assert.Empty(html.ChildNodes);
    }

    [Fact]
    public void InvalidHierarchiesThrowTheStandardsErrors()
    {
        var (document, html) = NewHtml();
        var div = document.CreateElement("div");
        var inner = document.CreateElement("p");
        html.AppendChild(div);
        div.AppendChild(inner);

        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => inner.AppendChild(div)).Name);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => div.AppendChild(div)).Name);
        Assert.Equal(DomException.NotFoundError, Assert.Throws<DomException>(() => div.RemoveChild(html)).Name);
        Assert.Equal(DomException.NotFoundError, Assert.Throws<DomException>(() => div.InsertBefore(document.CreateElement("q"), html)).Name);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => document.AppendChild(document.CreateElement("second"))).Name);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => document.AppendChild(document.CreateTextNode("t"))).Name);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => div.AppendChild(document.CreateDocumentType("html"))).Name);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => div.AppendChild(new Document())).Name);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => document.CreateTextNode("t").AppendChild(document.CreateElement("x"))).Name);
    }

    [Fact]
    public void ADocumentTypeMustComeBeforeTheElement()
    {
        var (document, html) = NewHtml();
        var doctype = document.CreateDocumentType("html");

        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => document.AppendChild(doctype)).Name);
        document.InsertBefore(doctype, html);

        Assert.Same(doctype, document.Doctype);
        Assert.Same(html, document.DocumentElement);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => document.InsertBefore(document.CreateDocumentType("again"), html)).Name);
    }

    [Fact]
    public void TextContentReadsAndReplaces()
    {
        var (document, html) = NewHtml();
        var p = document.CreateElement("p");
        html.AppendChild(p);
        p.AppendChild(document.CreateTextNode("Hello "));
        var b = document.CreateElement("b");
        b.AppendChild(document.CreateTextNode("world"));
        p.AppendChild(b);
        p.AppendChild(document.CreateComment("not text"));

        Assert.Equal("Hello world", p.TextContent);
        Assert.Null(document.TextContent);

        p.TextContent = "new";

        Assert.Equal("new", p.TextContent);
        var only = Assert.Single(p.ChildNodes);
        Assert.IsType<Dom.Text>(only);
        Assert.Null(b.ParentNode);

        p.TextContent = "";
        Assert.Empty(p.ChildNodes);
    }

    [Fact]
    public void CloneNodeCopiesAttributesAndOnlyWhenDeepTheDescendants()
    {
        var (document, html) = NewHtml();
        var div = document.CreateElement("div");
        div.SetAttribute("id", "d");
        div.AppendChild(document.CreateTextNode("t"));
        html.AppendChild(div);

        var shallow = (Element)div.CloneNode();
        var deep = (Element)div.CloneNode(deep: true);

        Assert.Equal("d", shallow.Id);
        Assert.Empty(shallow.ChildNodes);
        Assert.Null(shallow.ParentNode);
        Assert.Equal("t", deep.TextContent);
        Assert.NotSame(div.FirstChild, deep.FirstChild);
        Assert.Same(document, deep.OwnerDocument);

        shallow.SetAttribute("id", "other");
        Assert.Equal("d", div.Id);
    }

    [Fact]
    public void NamespacedAttributesAndElementsAreValidated()
    {
        var document = new Document(isHtml: false);
        var svg = document.CreateElementNS(Namespaces.Svg, "svg:rect");
        svg.SetAttributeNS(Namespaces.XLink, "xlink:href", "#a");

        Assert.Equal("svg", svg.Prefix);
        Assert.Equal("rect", svg.LocalName);
        Assert.Equal("svg:rect", svg.TagName);
        Assert.Equal("#a", svg.GetAttributeNS(Namespaces.XLink, "href"));
        Assert.Equal("#a", svg.GetAttribute("xlink:href"));
        svg.RemoveAttributeNS(Namespaces.XLink, "href");
        Assert.False(svg.HasAttributes);
        Assert.Equal(DomException.NamespaceError, Assert.Throws<DomException>(() => document.CreateElementNS(null, "p:x")).Name);
        Assert.Equal(DomException.NamespaceError, Assert.Throws<DomException>(() => document.CreateElementNS(Namespaces.Svg, "xml:x")).Name);
        Assert.Equal(DomException.InvalidCharacterError, Assert.Throws<DomException>(() => document.CreateElement("1bad")).Name);
        Assert.Equal(DomException.InvalidCharacterError, Assert.Throws<DomException>(() => svg.SetAttribute("a b", "")).Name);
    }

    [Fact]
    public void MutationsAreReportedAsStandardRecords()
    {
        var (document, html) = NewHtml();
        var records = new List<MutationRecord>();
        var versionBefore = document.Version;
        document.Mutated += records.Add;
        var div = document.CreateElement("div");
        var text = document.CreateTextNode("a");

        html.AppendChild(div);
        div.AppendChild(text);
        div.SetAttribute("class", "x");
        div.SetAttribute("class", "y");
        div.RemoveAttribute("class");
        text.Data = "b";
        div.RemoveChild(text);

        Assert.Equal(
            [MutationKind.ChildList, MutationKind.ChildList, MutationKind.Attributes, MutationKind.Attributes, MutationKind.Attributes, MutationKind.CharacterData, MutationKind.ChildList],
            records.Select(r => r.Kind));
        Assert.Same(div, records[0].AddedNodes[0]);
        Assert.Same(html, records[0].Target);
        Assert.Equal("class", records[2].AttributeName);
        Assert.Null(records[2].OldValue);
        Assert.Equal("x", records[3].OldValue);
        Assert.Equal("y", records[4].OldValue);
        Assert.Equal("a", records[5].OldValue);
        Assert.Same(text, records[6].RemovedNodes[0]);
        Assert.Equal(versionBefore + 7, document.Version);
    }

    [Fact]
    public void CompareDocumentPositionUsesTheStandardsBits()
    {
        var (document, html) = NewHtml();
        var a = document.CreateElement("a");
        var b = document.CreateElement("b");
        html.AppendChild(a);
        html.AppendChild(b);
        var inner = document.CreateElement("i");
        a.AppendChild(inner);
        var lone = document.CreateElement("lone");

        Assert.Equal(0, a.CompareDocumentPosition(a));
        Assert.Equal(4, a.CompareDocumentPosition(b));
        Assert.Equal(2, b.CompareDocumentPosition(a));
        Assert.Equal(16 | 4, a.CompareDocumentPosition(inner));
        Assert.Equal(8 | 2, inner.CompareDocumentPosition(a));
        Assert.Equal(1, a.CompareDocumentPosition(lone) & 1);
    }

    [Fact]
    public void ImportCopiesAndAdoptMoves_BetweenDocuments()
    {
        var (one, html) = NewHtml();
        var (two, _) = NewHtml();
        var div = one.CreateElement("div");
        html.AppendChild(div);

        var copy = two.ImportNode(div, deep: true);
        Assert.Same(two, copy.OwnerDocument);
        Assert.Same(html, div.ParentNode);

        Assert.Same(div, two.AdoptNode(div));
        Assert.Null(div.ParentNode);
        Assert.Same(two, div.OwnerDocument);
        two.DocumentElement!.AppendChild(div);
        Assert.Same(two, div.OwnerDocument);
    }

    [Fact]
    public void LookupsFindElementsInTreeOrder()
    {
        var (document, html) = NewHtml();
        var a = document.CreateElement("div");
        a.SetAttribute("id", "x");
        a.SetAttribute("class", "one two");
        var b = document.CreateElement("span");
        b.SetAttribute("class", "two");
        html.AppendChild(a);
        a.AppendChild(b);

        Assert.Same(a, document.GetElementById("x"));
        Assert.Null(document.GetElementById("missing"));
        Assert.Equal([html, a, b], document.GetElementsByTagName("*"));
        Assert.Equal([b], html.GetElementsByTagName("SPAN"));
        Assert.Equal([a, b], html.GetElementsByClassName("two"));
        Assert.Equal([a], html.GetElementsByClassName("one two"));
    }

    [Fact]
    public void ShadowRootsAttachToValidHostsAndStayClosedWhenClosed()
    {
        var (document, html) = NewHtml();
        var div = document.CreateElement("div");
        var custom = document.CreateElement("my-widget");
        var input = document.CreateElement("input");
        html.AppendChild(div);

        var open = div.AttachShadow(new ShadowRootInit(ShadowRootMode.Open) { Clonable = true });
        var closed = custom.AttachShadow(new ShadowRootInit(ShadowRootMode.Closed));

        Assert.Same(open, div.ShadowRoot);
        Assert.Same(div, open.Host);
        Assert.True(open.Clonable);
        Assert.Null(custom.ShadowRoot);
        Assert.Equal(ShadowRootMode.Closed, closed.Mode);
        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => div.AttachShadow(new ShadowRootInit(ShadowRootMode.Open))).Name);
        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => input.AttachShadow(new ShadowRootInit(ShadowRootMode.Open))).Name);

        var inside = document.CreateElement("p");
        open.AppendChild(inside);
        Assert.Same(open, inside.GetRootNode());
        Assert.Same(document, inside.GetRootNode(composed: true));
        Assert.True(inside.IsConnected);
        Assert.False(div.Contains(inside));
    }

    [Fact]
    public void ATemplateHoldsItsContentInAFragment()
    {
        var (document, html) = NewHtml();
        var template = document.CreateElement("template");
        html.AppendChild(template);

        Assert.NotNull(template.Content);
        template.Content!.AppendChild(document.CreateElement("p"));
        Assert.Empty(template.ChildNodes);
        Assert.Null(document.CreateElement("div").Content);
        Assert.Single(((Element)template.CloneNode(deep: true)).Content!.ChildNodes);
    }

    [Fact]
    public void CharacterDataEditsByOffset()
    {
        var document = new Document();
        var text = document.CreateTextNode("hello");

        text.AppendData(" world");
        text.ReplaceData(0, 5, "HELLO");

        Assert.Equal("HELLO world", text.Data);
        Assert.Equal(11, text.Length);
        Assert.Equal("LLO w", text.SubstringData(2, 5));
        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => text.SubstringData(99, 1)).Name);
        Assert.Equal(NodeType.Text, text.NodeType);
        Assert.Equal("#text", text.NodeName);
        Assert.Equal("pi", document.CreateProcessingInstruction("pi", "d").NodeName);
        Assert.Equal(DomException.InvalidCharacterError, Assert.Throws<DomException>(() => document.CreateProcessingInstruction("pi", "a?>b")).Name);
    }
}
