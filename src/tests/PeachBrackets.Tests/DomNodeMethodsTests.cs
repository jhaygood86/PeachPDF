using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The public DOM's ParentNode and ChildNode methods, slots, and the document's title and class query, as a consumer uses them.</summary>
public class DomNodeMethodsTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    private static string Names(Element parent) => string.Join(",", parent.Children.Select(child => child.Id.Length > 0 ? child.Id : child.LocalName));

    [Fact]
    public void AppendAndPrepend_TakeSeveralNodesAndMoveThoseThatAreInTheTree()
    {
        var document = Parse("<div id=p><i id=a></i><i id=b></i></div><span id=s></span>");
        var parent = document.GetElementById("p")!;
        var x = document.CreateElement("x");
        var y = document.CreateElement("y");

        parent.Append(x, y);
        parent.Prepend(document.GetElementById("s")!);

        Assert.Equal("s,a,b,x,y", Names(parent));
        Assert.Null(document.Body!.QuerySelector(":scope > span"));
    }

    [Fact]
    public void BeforeAfterAndReplaceWith_SkipTheNodesBeingInserted_AndDoNothingWithoutAParent()
    {
        var document = Parse("<div id=p><i id=a></i><i id=b></i><i id=c></i></div>");
        var parent = document.GetElementById("p")!;
        var a = document.GetElementById("a")!;
        var b = document.GetElementById("b")!;
        var c = document.GetElementById("c")!;

        // c goes before b, and a's viable next sibling skips what is being inserted.
        b.Before(c);
        Assert.Equal("a,c,b", Names(parent));

        a.After(b, c);
        Assert.Equal("a,b,c", Names(parent));

        b.ReplaceWith(document.CreateElement("x"), document.CreateElement("y"));
        Assert.Equal("a,x,y,c", Names(parent));

        c.ReplaceWith();
        Assert.Equal("a,x,y", Names(parent));

        var loose = document.CreateElement("loose");
        loose.Before(document.CreateElement("z"));
        loose.ReplaceWith(document.CreateElement("z"));
        Assert.Null(loose.ParentNode);
    }

    [Fact]
    public void CharacterDataHasTheChildNodeMethods()
    {
        var document = Parse("<p id=p>one<b id=b></b></p>");
        var p = document.GetElementById("p")!;
        var text = (PeachBrackets.Dom.Text)p.FirstChild!;

        text.After(document.CreateTextNode("two"));
        text.Before(document.CreateComment("c"));

        Assert.Equal("one" + "two", p.TextContent);
        Assert.IsType<Comment>(p.FirstChild);
        text.ReplaceWith(document.CreateElement("e"));
        Assert.Equal("e", p.Children[0].LocalName);
    }

    [Fact]
    public void ReplaceChildren_IsOneChange_AndRefusesWhatCannotBeAChild()
    {
        var document = Parse("<div id=p><i></i><i></i></div>");
        var parent = document.GetElementById("p")!;
        var records = new List<MutationRecord>();
        document.Mutated += records.Add;

        parent.ReplaceChildren(document.CreateElement("a"), document.CreateTextNode("t"));

        Assert.Equal("a", Names(parent));
        Assert.Equal("t", parent.LastChild!.TextContent);
        var record = Assert.Single(records);
        Assert.Equal(MutationKind.ChildList, record.Kind);
        Assert.Equal(2, record.RemovedNodes.Count);
        Assert.Equal(2, record.AddedNodes.Count);

        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => parent.ReplaceChildren(document.Body!)).Name);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => parent.ReplaceChildren(document)).Name);

        parent.ReplaceChildren();
        Assert.False(parent.HasChildNodes);
    }

    [Fact]
    public void ADocumentHoldsOneElement()
    {
        var document = new Document();
        document.ReplaceChildren(document.CreateElement("html"));
        Assert.Equal("html", document.DocumentElement!.LocalName);

        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => document.ReplaceChildren(document.CreateElement("a"), document.CreateElement("b"))).Name);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => document.ReplaceChildren(document.CreateTextNode("t"))).Name);
    }

    [Fact]
    public void Slots_AssignNamedAndDefaultChildren_AndFlatten()
    {
        var document = Parse("<div id=h><b slot=one id=bi>b</b><i id=ii>i</i>text</div>");
        var host = document.GetElementById("h")!;
        var shadow = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        shadow.InnerHtml = "<slot name=one id=s1></slot><slot id=s2><u id=fallback>f</u></slot>";
        var one = shadow.QuerySelector("#s1")!;
        var rest = shadow.QuerySelector("#s2")!;

        Assert.Equal(["b"], one.AssignedElements().Select(e => e.Id).Select(id => id == "bi" ? "b" : id));
        Assert.Equal(2, rest.AssignedNodes().Count);
        Assert.Equal("ii", rest.AssignedElements().Single().Id);
        Assert.Same(one, document.GetElementById("bi")!.AssignedSlot);
        Assert.Same(rest, ((PeachBrackets.Dom.Text)host.LastChild!).AssignedSlot);
        Assert.Equal("one", one.GetAttribute("name"));
        Assert.Equal("one", document.GetElementById("bi")!.Slot);

        // An empty slot flattens to its fallback content.
        host.ReplaceChildren();
        Assert.Empty(rest.AssignedNodes());
        Assert.Equal("fallback", rest.AssignedElements(new AssignedNodesOptions { Flatten = true }).Single().Id);
    }

    [Fact]
    public void AClosedShadowTree_DoesNotGiveItsSlotToAssignedSlot()
    {
        var document = Parse("<div id=h><b id=bi></b></div>");
        var host = document.GetElementById("h")!;
        host.AttachShadow(new ShadowRootInit(ShadowRootMode.Closed)).InnerHtml = "<slot></slot>";

        Assert.Null(document.GetElementById("bi")!.AssignedSlot);
    }

    [Fact]
    public void ManualAssignment_TakesTheNodesGivenAndOnlyThoseOfTheHost()
    {
        var document = Parse("<div id=h><b id=a></b><i id=b></i></div><p id=other></p>");
        var host = document.GetElementById("h")!;
        var shadow = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open) { SlotAssignment = SlotAssignmentMode.Manual });
        shadow.InnerHtml = "<slot id=s1></slot><slot id=s2></slot>";
        var one = shadow.QuerySelector("#s1")!;
        var two = shadow.QuerySelector("#s2")!;
        var a = document.GetElementById("a")!;
        var b = document.GetElementById("b")!;

        one.Assign(a, document.GetElementById("other")!);
        Assert.Equal([a], one.AssignedNodes());

        // A node given to another slot leaves the first.
        two.Assign(a, b);
        Assert.Empty(one.AssignedNodes());
        Assert.Equal([a, b], two.AssignedNodes());
        Assert.Same(two, a.AssignedSlot);
    }

    [Fact]
    public void AttachShadow_RefusesASecondRoot_ButTakesTheDeclarativeOneOfTheSameModeOnce()
    {
        var document = Document.ParseHtmlUnsafe("<div id=d><template shadowrootmode=open><p>declared</p></template></div><div id=e></div>");
        var d = document.GetElementById("d")!;

        Assert.Equal("declared", d.ShadowRoot!.TextContent);
        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => d.AttachShadow(new ShadowRootInit(ShadowRootMode.Closed))).Name);

        var taken = d.AttachShadow(new ShadowRootInit(ShadowRootMode.Open) { Serializable = true });
        Assert.Same(d.ShadowRoot, taken);
        Assert.Equal(string.Empty, taken.TextContent);
        Assert.True(taken.Serializable);
        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => d.AttachShadow(new ShadowRootInit(ShadowRootMode.Open))).Name);

        var e = document.GetElementById("e")!;
        e.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => e.AttachShadow(new ShadowRootInit(ShadowRootMode.Open))).Name);
    }

    [Fact]
    public void TheDocumentTitle_IsTheFirstTitleWithItsWhiteSpaceCollapsed_AndSetsOrMakesOne()
    {
        var document = Document.ParseHtmlUnsafe("<head><title>  A   long\n title </title></head><body></body>");
        Assert.Equal("A long title", document.Title);

        document.Title = "New";
        Assert.Equal("New", document.Title);
        Assert.Single(document.GetElementsByTagName("title"));

        var untitled = Document.ParseHtmlUnsafe("<head></head><body></body>");
        Assert.Equal(string.Empty, untitled.Title);
        untitled.Title = "Made";
        Assert.Equal("Made", untitled.Head!.QuerySelector("title")!.TextContent);
    }

    [Fact]
    public void GetElementsByClassName_OfADocument_MatchesEveryClassGiven()
    {
        var document = Parse("<p class='a b' id=one></p><p class=a id=two></p><div class='b a c' id=three></div>");

        Assert.Equal(["one", "three"], document.GetElementsByClassName("a b").Select(e => e.Id));
        Assert.Equal(["one", "two", "three"], document.GetElementsByClassName("a").Select(e => e.Id));
        Assert.Empty(document.GetElementsByClassName(""));
    }
}
