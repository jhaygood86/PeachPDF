using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The public DOM's selectors and markup (querySelector, matches, closest, innerHTML, outerHTML, setHTMLUnsafe, getHTML, insertAdjacentHTML), as a consumer uses them.</summary>
public class DomMarkupAndQueryTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><body>" + body + "</body></html>");

    [Fact]
    public void QuerySelector_FindsInDocumentOrder_AndTheScopeIsTheElementTheQueryIsMadeOn()
    {
        var document = Parse("<div id=a><p class=x>one</p><section id=s><p class=x>two</p></section></div><p class=x>three</p>");

        Assert.Equal("one", document.QuerySelector("p.x")!.TextContent);
        Assert.Equal(["one", "two", "three"], document.QuerySelectorAll("p.x").Select(p => p.TextContent));

        var section = document.GetElementById("s")!;
        Assert.Equal(["two"], section.QuerySelectorAll(":scope > p").Select(p => p.TextContent));
        Assert.Null(section.QuerySelector("div"));
        Assert.Equal("a", section.Closest("div")!.Id);
        Assert.Same(section, section.Closest("section"));
        Assert.True(section.Matches("div > section"));
        Assert.False(section.Matches("p"));
    }

    [Fact]
    public void ASelectorThatDoesNotParse_IsASyntaxError()
    {
        var document = Parse("<p></p>");

        var error = Assert.Throws<DomException>(() => document.QuerySelector("p["));
        Assert.Equal(DomException.SyntaxError, error.Name);
        Assert.Equal(DomException.SyntaxError, Assert.Throws<DomException>(() => document.DocumentElement!.Matches("!!")).Name);
        Assert.Equal(DomException.SyntaxError, Assert.Throws<DomException>(() => document.DocumentElement!.QuerySelectorAll("p:nope(")).Name);
    }

    [Fact]
    public void AFragmentIsQueried_AndMatchesNothingOutsideIt()
    {
        var document = Parse("");
        var fragment = document.CreateDocumentFragment();
        var item = document.CreateElement("li");
        item.ClassName = "k";
        fragment.AppendChild(item);

        Assert.Same(item, fragment.QuerySelector(".k"));
        Assert.Single(fragment.QuerySelectorAll("li"));
    }

    [Fact]
    public void InnerHtml_IsWhatTheChildrenSerializeTo_AndSettingItReplacesThem()
    {
        var document = Parse("<div id=d><b>bold</b> text</div>");
        var div = document.GetElementById("d")!;

        Assert.Equal("<b>bold</b> text", div.InnerHtml);
        Assert.Equal("<div id=\"d\"><b>bold</b> text</div>", div.OuterHtml);

        div.InnerHtml = "<i>one</i><i>two</i>";
        Assert.Equal(2, div.ChildElementCount);
        Assert.Equal("onetwo", div.TextContent);
    }

    [Fact]
    public void MarkupIsParsedForTheElementItGoesInto()
    {
        var document = Parse("<table id=t><tbody id=b><tr id=r></tr></tbody></table>");

        // A cell is dropped outside a table, and kept in a row.
        document.GetElementById("r")!.InnerHtml = "<td>cell</td>";
        Assert.Equal("td", document.GetElementById("r")!.FirstElementChild!.LocalName);

        var div = document.CreateElement("div");
        document.Body!.AppendChild(div);
        div.InnerHtml = "<td>lost</td>text";
        Assert.Equal("lost" + "text", div.TextContent);
        Assert.Equal(0, div.ChildElementCount);
    }

    [Fact]
    public void OuterHtml_ReplacesTheElement_AndARootCannotBeReplaced()
    {
        var document = Parse("<div id=d><span id=s>x</span></div>");
        var span = document.GetElementById("s")!;

        span.OuterHtml = "<em>1</em><em>2</em>";

        Assert.Equal("<em>1</em><em>2</em>", document.GetElementById("d")!.InnerHtml);
        Assert.Null(span.ParentNode);

        Assert.Equal(DomException.NoModificationAllowedError, Assert.Throws<DomException>(() => document.DocumentElement!.OuterHtml = "<p>").Name);
    }

    [Fact]
    public void InsertAdjacentHtml_PutsTheMarkupAtTheFourPositions()
    {
        var document = Parse("<div id=outer><p id=p>mid</p></div>");
        var p = document.GetElementById("p")!;

        p.InsertAdjacentHtml("beforebegin", "<i>a</i>");
        p.InsertAdjacentHtml("afterbegin", "<i>b</i>");
        p.InsertAdjacentHtml("beforeend", "<i>c</i>");
        p.InsertAdjacentHtml("afterend", "<i>d</i>");

        Assert.Equal("<i>a</i><p id=\"p\"><i>b</i>mid<i>c</i></p><i>d</i>", document.GetElementById("outer")!.InnerHtml);
        Assert.Equal(DomException.SyntaxError, Assert.Throws<DomException>(() => p.InsertAdjacentHtml("middle", "x")).Name);
    }

    [Fact]
    public void SetHtmlUnsafe_MakesADeclarativeShadowRoot_WhereInnerHtmlLeavesATemplate()
    {
        var document = Parse("<div id=h></div><div id=i></div>");
        const string markup = "<template shadowrootmode=open><b>in</b></template>after";

        document.GetElementById("h")!.SetHtmlUnsafe(markup);
        document.GetElementById("i")!.InnerHtml = markup;

        var host = document.GetElementById("h")!;
        Assert.NotNull(host.ShadowRoot);
        Assert.Equal("in", host.ShadowRoot!.TextContent);
        Assert.Equal("after", host.TextContent);
        Assert.Null(document.GetElementById("i")!.ShadowRoot);
        Assert.Equal("template", document.GetElementById("i")!.FirstElementChild!.LocalName);
    }

    [Fact]
    public void GetHtml_WritesTheShadowTreesOfDescendantsThatAreSerializableOrListed()
    {
        var document = Parse("<div id=outer><div id=h></div></div>");
        var host = document.GetElementById("h")!;
        var root = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open) { Serializable = true });
        root.InnerHtml = "<b>in</b>";
        var outer = document.GetElementById("outer")!;

        Assert.Equal("<div id=\"h\"></div>", outer.InnerHtml);
        Assert.Equal("<div id=\"h\"><template shadowrootmode=\"open\" shadowrootserializable=\"\"><b>in</b></template></div>", outer.GetHtml(new GetHtmlOptions { SerializableShadowRoots = true }));
        Assert.Equal("<b>in</b>", root.InnerHtml);

        root.SetHtmlUnsafe("<template shadowrootmode=open>x</template>y");
        Assert.Equal("y", root.TextContent);
    }

    [Fact]
    public void ParseHtmlUnsafe_MakesADocumentWithItsDeclarativeShadowRoots()
    {
        var document = Document.ParseHtmlUnsafe("<div id=h><template shadowrootmode=open><p>shadow</p></template></div>");

        Assert.Equal("shadow", document.GetElementById("h")!.ShadowRoot!.TextContent);
    }
}
