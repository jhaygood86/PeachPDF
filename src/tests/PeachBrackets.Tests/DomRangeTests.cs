using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The public DOM's Range: boundary points, comparison, deleting, extracting, cloning and inserting content, and following changes to the tree.</summary>
public class DomRangeTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    private static PeachBrackets.Dom.Text TextOf(Document document, string id) => (PeachBrackets.Dom.Text)document.GetElementById(id)!.FirstChild!;

    [Fact]
    public void ANewRange_IsCollapsedAtTheStartOfTheDocument()
    {
        var document = Parse("<p>x</p>");
        var range = document.CreateRange();

        Assert.True(range.Collapsed);
        Assert.Same(document, range.StartContainer);
        Assert.Equal(0, range.StartOffset);
        Assert.Same(document, range.CommonAncestorContainer);
    }

    [Fact]
    public void SetStartAndSetEnd_MoveThePoints_AndTheOtherPointFollowsWhenItWouldBeOutOfOrder()
    {
        var document = Parse("<p id=a>hello</p><p id=b>world</p>");
        var a = TextOf(document, "a");
        var b = TextOf(document, "b");
        var range = document.CreateRange();

        range.SetStart(a, 1);
        range.SetEnd(b, 3);
        Assert.Equal((a, 1, b, 3), (range.StartContainer, range.StartOffset, range.EndContainer, range.EndOffset));
        Assert.Same(document.Body, range.CommonAncestorContainer);

        range.SetStart(b, 4);
        Assert.Equal((b, 4), (range.EndContainer, range.EndOffset));
        Assert.True(range.Collapsed);

        range.SetEnd(a, 0);
        Assert.Equal((a, 0), (range.StartContainer, range.StartOffset));
    }

    [Fact]
    public void ABoundaryThatCannotBe_IsRefused()
    {
        var document = Parse("<p id=a>hello</p>");
        var range = document.CreateRange();

        Assert.Equal(DomException.IndexSizeError, Assert.Throws<DomException>(() => range.SetStart(TextOf(document, "a"), 6)).Name);
        Assert.Equal(DomException.InvalidNodeTypeError, Assert.Throws<DomException>(() => range.SetStart(document.Doctype!, 0)).Name);
        Assert.Equal(DomException.InvalidNodeTypeError, Assert.Throws<DomException>(() => range.SetStartBefore(document)).Name);
    }

    [Fact]
    public void SelectNodeAndSelectNodeContents_CoverTheNodeAndItsContent()
    {
        var document = Parse("<div id=d><b>one</b><i>two</i></div>");
        var div = document.GetElementById("d")!;
        var range = document.CreateRange();

        range.SelectNode(div.FirstChild!);
        Assert.Equal((div, 0, div, 1), (range.StartContainer, range.StartOffset, range.EndContainer, range.EndOffset));

        range.SelectNodeContents(div);
        Assert.Equal((div, 0, div, 2), (range.StartContainer, range.StartOffset, range.EndContainer, range.EndOffset));
        range.Collapse(toStart: true);
        Assert.True(range.Collapsed);
        Assert.Equal(0, range.EndOffset);
    }

    [Fact]
    public void CompareBoundaryPointsAndComparePoint_PutPointsInOrder()
    {
        var document = Parse("<p id=a>hello</p><p id=b>world</p>");
        var a = TextOf(document, "a");
        var b = TextOf(document, "b");
        var first = document.CreateRange();
        first.SetStart(a, 0);
        first.SetEnd(a, 5);
        var second = document.CreateRange();
        second.SetStart(a, 2);
        second.SetEnd(b, 2);

        Assert.Equal(-1, first.CompareBoundaryPoints(RangeBoundaryComparison.StartToStart, second));
        Assert.Equal(-1, first.CompareBoundaryPoints(RangeBoundaryComparison.EndToEnd, second));
        Assert.Equal(1, first.CompareBoundaryPoints(RangeBoundaryComparison.StartToEnd, second));
        Assert.Equal(-1, second.ComparePoint(a, 1));
        Assert.Equal(0, second.ComparePoint(a, 3));
        Assert.Equal(1, second.ComparePoint(b, 4));
        Assert.True(second.IsPointInRange(b, 2));
        Assert.False(second.IsPointInRange(b, 3));
        Assert.True(second.IntersectsNode(document.GetElementById("b")!));
        Assert.False(first.IntersectsNode(document.GetElementById("b")!));
        Assert.Equal(DomException.WrongDocumentError, Assert.Throws<DomException>(() => first.CompareBoundaryPoints(RangeBoundaryComparison.StartToStart, Parse("<p></p>").CreateRange())).Name);
    }

    [Fact]
    public void ToString_IsTheTextBetweenThePoints()
    {
        var document = Parse("<p id=a>hello</p><p id=b><i>big</i> world</p>");
        var range = document.CreateRange();
        range.SetStart(TextOf(document, "a"), 2);
        range.SetEnd(document.GetElementById("b")!.LastChild!, 3);

        Assert.Equal("llobig wo", range.ToString());
    }

    [Fact]
    public void CloneContents_CopiesWhatIsCovered_AndLeavesTheTree()
    {
        var document = Parse("<div id=d><p id=a>hello</p><p id=b>world</p></div>");
        var range = document.CreateRange();
        range.SetStart(TextOf(document, "a"), 2);
        range.SetEnd(TextOf(document, "b"), 3);

        var fragment = range.CloneContents();

        Assert.Equal("<p id=\"a\">llo</p><p id=\"b\">wor</p>", string.Concat(fragment.ChildNodes.Select(node => ((Element)node).OuterHtml)));
        Assert.Equal("hello", document.GetElementById("a")!.TextContent);
    }

    [Fact]
    public void ExtractContents_TakesItOut_AndCollapsesTheRangeWhereItWas()
    {
        var document = Parse("<div id=d><p id=a>hello</p><p id=b>world</p></div>");
        var range = document.CreateRange();
        range.SetStart(TextOf(document, "a"), 2);
        range.SetEnd(TextOf(document, "b"), 3);

        var fragment = range.ExtractContents();

        Assert.Equal("llo" + "wor", fragment.TextContent);
        Assert.Equal("he", document.GetElementById("a")!.TextContent);
        Assert.Equal("ld", document.GetElementById("b")!.TextContent);
        Assert.True(range.Collapsed);
        Assert.Same(document.GetElementById("d"), range.StartContainer);
        Assert.Equal(1, range.StartOffset);
    }

    [Fact]
    public void DeleteContents_RemovesWhollyCoveredNodes()
    {
        var document = Parse("<div id=d><b id=x>1</b><i id=y>2</i><u id=z>3</u></div>");
        var d = document.GetElementById("d")!;
        var range = document.CreateRange();
        range.SetStart(d, 1);
        range.SetEnd(d, 3);

        range.DeleteContents();

        Assert.Equal("<b id=\"x\">1</b>", d.InnerHtml);
        Assert.True(range.Collapsed);
    }

    [Fact]
    public void InsertNode_SplitsTextAtTheStart_AndASurroundedRangeCoversTheNewParent()
    {
        var document = Parse("<p id=p>hello world</p>");
        var p = document.GetElementById("p")!;
        var range = document.CreateRange();
        range.SetStart(p.FirstChild!, 6);
        range.SetEnd(p.FirstChild!, 11);

        range.SurroundContents(document.CreateElement("b"));

        Assert.Equal("hello <b>world</b>", p.InnerHtml);
        Assert.Equal((p, 1, p, 2), (range.StartContainer, range.StartOffset, range.EndContainer, range.EndOffset));

        var collapsed = document.CreateRange();
        collapsed.SetStart(p.FirstChild!, 2);
        collapsed.InsertNode(document.CreateElement("i"));
        Assert.Equal("he<i></i>llo <b>world</b>", p.InnerHtml);
    }

    [Fact]
    public void SurroundContents_RefusesAPartiallyCoveredElement()
    {
        var document = Parse("<p id=p>a<b id=b>bold</b>c</p>");
        var range = document.CreateRange();
        range.SetStart(TextOf(document, "p"), 0);
        range.SetEnd(TextOf(document, "b"), 2);

        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => range.SurroundContents(document.CreateElement("u"))).Name);
    }

    [Fact]
    public void ALiveRange_FollowsInsertionsRemovalsAndChangesToText()
    {
        var document = Parse("<div id=d><b id=x>1</b><i id=y>hello</i></div>");
        var d = document.GetElementById("d")!;
        var y = TextOf(document, "y");
        var range = document.CreateRange();
        range.SetStart(d, 1);
        range.SetEnd(y, 4);

        // A node inserted before the points moves them along.
        d.InsertBefore(document.CreateElement("s"), d.FirstChild);
        Assert.Equal(2, range.StartOffset);

        // Text changed before the end point moves it.
        y.ReplaceData(0, 2, "HE-");
        Assert.Equal(5, range.EndOffset);
        y.AppendData("!!");
        Assert.Equal(5, range.EndOffset);

        // A point inside a removed node moves to where the node was.
        range.SetEnd(y, 3);
        d.RemoveChild(document.GetElementById("y")!);
        Assert.Same(d, range.EndContainer);
        Assert.Equal(2, range.EndOffset);

        // Setting the data replaces all of it: a point in the text goes to its start.
        var text = TextOf(document, "x");
        var inText = document.CreateRange();
        inText.SetStart(text, 1);
        text.Data = "changed";
        Assert.Equal(0, inText.StartOffset);
    }

    [Fact]
    public void SplitText_MovesThePointsPastTheSplit_ToTheNewNode()
    {
        var document = Parse("<p id=p>hello world</p>");
        var p = document.GetElementById("p")!;
        var text = (PeachBrackets.Dom.Text)p.FirstChild!;
        var range = document.CreateRange();
        range.SetStart(text, 3);
        range.SetEnd(text, 8);
        var after = document.CreateRange();
        after.SetStart(p, 1);

        var tail = text.SplitText(5);

        Assert.Equal("hello", text.Data);
        Assert.Equal(" world", tail.Data);
        Assert.Same(text, range.StartContainer);
        Assert.Equal((tail, 3), (range.EndContainer, range.EndOffset));
        Assert.Equal(2, after.StartOffset);
        Assert.Equal(DomException.IndexSizeError, Assert.Throws<DomException>(() => text.SplitText(9)).Name);
    }

    [Fact]
    public void CloneRange_IsAnotherLiveRangeWithTheSamePoints_AndAStaticRangeKeepsItsOwn()
    {
        var document = Parse("<div id=d><b></b></div>");
        var d = document.GetElementById("d")!;
        var range = document.CreateRange();
        range.SelectNodeContents(d);
        var clone = range.CloneRange();
        var fixedRange = new StaticRange(d, 0, d, 1);

        d.InsertBefore(document.CreateElement("i"), d.FirstChild);

        Assert.Equal(2, range.EndOffset);
        Assert.Equal(2, clone.EndOffset);
        Assert.Equal(1, fixedRange.EndOffset);
        Assert.Throws<DomException>(() => new StaticRange(document.Doctype!, 0, d, 0));
    }

    [Fact]
    public void CreateContextualFragment_ParsesMarkupForTheStartNode()
    {
        var document = Parse("<table id=t><tbody id=b><tr id=r></tr></tbody></table>");
        var range = document.CreateRange();
        range.SelectNodeContents(document.GetElementById("r")!);

        var fragment = range.CreateContextualFragment("<td>cell</td>");

        Assert.Equal("td", ((Element)fragment.FirstChild!).LocalName);
    }
}
