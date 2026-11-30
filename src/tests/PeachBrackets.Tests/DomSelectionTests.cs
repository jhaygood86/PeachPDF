using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The public DOM's Selection: its one live range, anchor and focus, direction, and the operations that move them.</summary>
public class DomSelectionTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    private static PeachBrackets.Dom.Text TextOf(Document document, string id) => (PeachBrackets.Dom.Text)document.GetElementById(id)!.FirstChild!;

    [Fact]
    public void ANewSelection_IsEmpty_AndTheDocumentHasOne()
    {
        var document = Parse("<p>x</p>");
        var selection = document.GetSelection();

        Assert.Same(selection, document.GetSelection());
        Assert.Equal((0, "None", "none", true), (selection.RangeCount, selection.Type, selection.Direction, selection.IsCollapsed));
        Assert.Null(selection.AnchorNode);
        Assert.Equal(string.Empty, selection.ToString());
        Assert.Equal(DomException.IndexSizeError, Assert.Throws<DomException>(() => selection.GetRangeAt(0)).Name);
        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => selection.CollapseToStart()).Name);
    }

    [Fact]
    public void SetBaseAndExtent_MakesAForwardOrBackwardSelection()
    {
        var document = Parse("<p id=a>hello</p><p id=b>world</p>");
        var a = TextOf(document, "a");
        var b = TextOf(document, "b");
        var selection = document.GetSelection();

        selection.SetBaseAndExtent(a, 1, b, 3);
        Assert.Equal(("Range", "forward", a, 1, b, 3), (selection.Type, selection.Direction, selection.AnchorNode, selection.AnchorOffset, selection.FocusNode, selection.FocusOffset));
        Assert.Equal("elloworld".Replace("world", "wor"), selection.ToString());

        selection.SetBaseAndExtent(b, 3, a, 1);
        Assert.Equal(("backward", b, a), (selection.Direction, selection.AnchorNode, selection.FocusNode));
        Assert.Equal(1, selection.RangeCount);
        Assert.Equal((a, 1, b, 3), (selection.GetRangeAt(0).StartContainer, selection.GetRangeAt(0).StartOffset, selection.GetRangeAt(0).EndContainer, selection.GetRangeAt(0).EndOffset));
    }

    [Fact]
    public void CollapseExtendAndTheCollapseToMethods_MoveTheFocusAndTheAnchor()
    {
        var document = Parse("<p id=a>hello world</p>");
        var a = TextOf(document, "a");
        var selection = document.GetSelection();

        selection.Collapse(a, 2);
        Assert.Equal(("Caret", true), (selection.Type, selection.IsCollapsed));

        selection.Extend(a, 7);
        Assert.Equal((2, 7), (selection.AnchorOffset, selection.FocusOffset));
        Assert.Equal("forward", selection.Direction);

        selection.Extend(a, 0);
        Assert.Equal((2, 0), (selection.AnchorOffset, selection.FocusOffset));
        Assert.Equal("backward", selection.Direction);

        selection.CollapseToEnd();
        Assert.Equal((2, 2), (selection.AnchorOffset, selection.FocusOffset));

        selection.Collapse(null);
        Assert.Equal(0, selection.RangeCount);
    }

    [Fact]
    public void ARangeThatIsAdded_IsTheSelection_AndFollowsChangesToTheTree()
    {
        var document = Parse("<div id=d><b id=x>1</b><i id=y>2</i></div>");
        var d = document.GetElementById("d")!;
        var range = document.CreateRange();
        range.SelectNodeContents(d);
        var selection = document.GetSelection();

        selection.AddRange(range);
        Assert.Same(range, selection.GetRangeAt(0));

        // Only one range is held.
        var other = document.CreateRange();
        selection.AddRange(other);
        Assert.Same(range, selection.GetRangeAt(0));

        d.InsertBefore(document.CreateElement("u"), d.FirstChild);
        Assert.Equal(3, selection.FocusOffset);
        Assert.Throws<DomException>(() => selection.RemoveRange(other));
        selection.RemoveRange(range);
        Assert.Equal(0, selection.RangeCount);
    }

    [Fact]
    public void SelectAllChildren_AndContainsNode_AndDeleteFromDocument()
    {
        var document = Parse("<div id=d><b id=x>1</b><i id=y>2</i></div><p id=p>z</p>");
        var d = document.GetElementById("d")!;
        var selection = document.GetSelection();

        selection.SelectAllChildren(d);
        Assert.True(selection.ContainsNode(document.GetElementById("x")!));
        Assert.False(selection.ContainsNode(document.GetElementById("p")!));
        Assert.False(selection.ContainsNode(d));
        Assert.True(selection.ContainsNode(d, allowPartialContainment: true));

        selection.DeleteFromDocument();
        Assert.Equal(string.Empty, d.InnerHtml);
        Assert.Equal("Caret", selection.Type);
    }

    [Fact]
    public void APointThatCannotBe_IsRefused_AndOneInAnotherTreeIsIgnored()
    {
        var document = Parse("<p id=a>hello</p>");
        var selection = document.GetSelection();

        Assert.Equal(DomException.IndexSizeError, Assert.Throws<DomException>(() => selection.Collapse(TextOf(document, "a"), 6)).Name);
        Assert.Equal(DomException.InvalidNodeTypeError, Assert.Throws<DomException>(() => selection.Collapse(document.Doctype!, 0)).Name);

        selection.Collapse(document.CreateElement("div"), 0);
        Assert.Equal(0, selection.RangeCount);
    }
}
