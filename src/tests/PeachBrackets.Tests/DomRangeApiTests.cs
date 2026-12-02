using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The public DOM's ranges, selection and traversal: boundary setters and their refusals, ranges that follow edits, and walkers that stop at the root.</summary>
public class DomRangeApiTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void ARange_SetsItsBoundariesAroundNodes()
    {
        var document = Parse("<p id=p><i id=a>1</i><b id=b>2</b><u id=c>3</u></p>");
        var range = document.CreateRange();

        range.SetStartAfter(document.GetElementById("a")!);
        range.SetEndBefore(document.GetElementById("c")!);
        Assert.Equal("2", range.ToString());
        Assert.Equal(1, range.StartOffset);
        Assert.Equal(2, range.EndOffset);

        range.SetEndAfter(document.GetElementById("c")!);
        Assert.Equal("23", range.ToString());
        range.SetStartBefore(document.GetElementById("a")!);
        Assert.Equal("123", range.ToString());

        range.Collapse(false);
        Assert.True(range.Collapsed);
        Assert.Equal(3, range.StartOffset);
        range.SelectNodeContents(document.GetElementById("p")!);
        range.Collapse(true);
        Assert.Equal(0, range.EndOffset);
    }

    [Fact]
    public void ARange_RefusesWhatCannotBeABoundary()
    {
        var document = Parse("<p id=p>text</p>");
        var range = document.CreateRange();
        var p = document.GetElementById("p")!;
        var doctype = document.Doctype!;

        Assert.Equal(DomException.InvalidNodeTypeError, Assert.Throws<DomException>(() => range.SetStart(doctype, 0)).Name);
        Assert.Equal(DomException.InvalidNodeTypeError, Assert.Throws<DomException>(() => range.SetEnd(doctype, 0)).Name);
        Assert.Equal(DomException.IndexSizeError, Assert.Throws<DomException>(() => range.SetStart(p, 5)).Name);
        Assert.Equal(DomException.InvalidNodeTypeError, Assert.Throws<DomException>(() => range.SelectNode(document)).Name);
        Assert.Equal(DomException.InvalidNodeTypeError, Assert.Throws<DomException>(() => range.SelectNodeContents(doctype)).Name);
        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => range.CompareBoundaryPoints((RangeBoundaryComparison)9, document.CreateRange())).Name);
    }

    [Fact]
    public void ARange_ComparesPointsAndIntersectsNodes()
    {
        var document = Parse("<p id=p>hello</p><p id=q>world</p>");
        var p = document.GetElementById("p")!;
        var q = document.GetElementById("q")!;
        var range = document.CreateRange();
        range.SelectNodeContents(p);

        Assert.Equal(0, range.ComparePoint(p.FirstChild!, 2));
        Assert.Equal(1, range.ComparePoint(q.FirstChild!, 0));
        Assert.Equal(-1, range.ComparePoint(document.Body!.PreviousSibling!, 0));
        Assert.True(range.IsPointInRange(p.FirstChild!, 1));
        Assert.False(range.IsPointInRange(q.FirstChild!, 1));
        Assert.True(range.IntersectsNode(p));
        Assert.False(range.IntersectsNode(q));

        var elsewhere = Parse("<p id=z>x</p>");
        Assert.False(range.IsPointInRange(elsewhere.GetElementById("z")!, 0));
        Assert.False(range.IntersectsNode(elsewhere.GetElementById("z")!));
        Assert.Equal(DomException.WrongDocumentError, Assert.Throws<DomException>(() => range.ComparePoint(elsewhere.GetElementById("z")!, 0)).Name);
        Assert.Equal(DomException.IndexSizeError, Assert.Throws<DomException>(() => range.ComparePoint(p.FirstChild!, 50)).Name);

        var other = document.CreateRange();
        other.SelectNodeContents(q);
        Assert.Equal(-1, range.CompareBoundaryPoints(RangeBoundaryComparison.StartToStart, other));
        Assert.Equal(1, other.CompareBoundaryPoints(RangeBoundaryComparison.EndToEnd, range));
        Assert.Equal(-1, range.CompareBoundaryPoints(RangeBoundaryComparison.StartToEnd, other));
        Assert.Equal(1, other.CompareBoundaryPoints(RangeBoundaryComparison.EndToStart, range));
    }

    [Fact]
    public void ARange_ReadsAndEditsTheContentsItCovers()
    {
        var document = Parse("<p id=p>hello <b>big</b> world</p>");
        var p = document.GetElementById("p")!;
        var text = (PeachBrackets.Dom.Text)p.FirstChild!;
        var range = document.CreateRange();
        range.SetStart(text, 2);
        range.SetEnd(text, 4);

        Assert.Equal("ll", range.ToString());
        Assert.Equal("ll", range.CloneContents().TextContent);
        Assert.Equal("ll", range.ExtractContents().TextContent);
        Assert.Equal("he", text.Data[..2]);

        range.SetStart(p, 0);
        range.SetEnd(p, 1);
        range.DeleteContents();
        Assert.Equal("<b>big</b> world", p.InnerHtml);

        var doctype = document.Doctype!;
        var covering = document.CreateRange();
        covering.SetStart(document, 0);
        covering.SetEnd(document, 1);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => covering.CloneContents()).Name);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => covering.ExtractContents()).Name);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => covering.DeleteContents()).Name);
        Assert.NotNull(doctype);
    }

    [Fact]
    public void ARange_InsertsAndSurroundsAndRefusesWhatDoesNotFit()
    {
        var document = Parse("<p id=p>hello</p>");
        var p = document.GetElementById("p")!;
        var text = (PeachBrackets.Dom.Text)p.FirstChild!;
        var range = document.CreateRange();
        range.SetStart(text, 2);
        range.SetEnd(text, 4);

        var marker = document.CreateElement("i");
        range.InsertNode(marker);
        Assert.Equal("he<i></i>llo", p.InnerHtml);

        var wrapper = document.CreateElement("b");
        wrapper.AppendChild(document.CreateTextNode("old"));
        range.SelectNodeContents(p.LastChild!);
        range.SurroundContents(wrapper);
        Assert.Contains("<b>", p.InnerHtml);
        Assert.DoesNotContain("old", p.InnerHtml);

        var comment = document.CreateComment("c");
        var inComment = document.CreateRange();
        inComment.SetStart(comment, 0);
        Assert.Equal(DomException.HierarchyRequestError, Assert.Throws<DomException>(() => inComment.InsertNode(document.CreateElement("x"))).Name);

        var mixed = Parse("<p id=m>a<b>bc</b></p>");
        var partial = mixed.CreateRange();
        partial.SetStart(mixed.GetElementById("m")!.FirstChild!, 0);
        partial.SetEnd(mixed.GetElementById("m")!.LastChild!.FirstChild!, 1);
        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => partial.SurroundContents(mixed.CreateElement("s"))).Name);
        Assert.Equal(DomException.InvalidNodeTypeError, Assert.Throws<DomException>(() => range.SurroundContents(document.Doctype!)).Name);
    }

    [Fact]
    public void ALiveRange_FollowsEditsToTheTextAndTheChildrenItPointsInto()
    {
        var document = Parse("<p id=p>hello world</p>");
        var p = document.GetElementById("p")!;
        var text = (PeachBrackets.Dom.Text)p.FirstChild!;
        var range = document.CreateRange();
        range.SetStart(text, 8);
        range.SetEnd(text, 10);

        text.ReplaceData(0, 2, "J");
        Assert.Equal(7, range.StartOffset);
        Assert.Equal(9, range.EndOffset);

        text.ReplaceData(5, 5, "!");
        Assert.Equal(5, range.StartOffset);
        Assert.Equal(5, range.EndOffset);

        range.SetStart(text, 4);
        range.SetEnd(text, 5);
        var tail = text.SplitText(3);
        Assert.Same(tail, range.StartContainer);
        Assert.Equal(1, range.StartOffset);

        range.SetStart(p, 2);
        range.SetEnd(p, 2);
        p.InsertBefore(document.CreateElement("i"), p.FirstChild);
        Assert.Equal(3, range.StartOffset);
        p.RemoveChild(p.FirstChild!);
        Assert.Equal(2, range.StartOffset);

        range.SetStart(tail, 1);
        range.SetEnd(tail, 2);
        p.RemoveChild(tail);
        Assert.Same(p, range.StartContainer);
        Assert.Same(p, range.EndContainer);
    }

    [Fact]
    public void ASelection_MovesItsAnchorAndFocus()
    {
        var document = Parse("<p id=p>hello world</p>");
        var text = (PeachBrackets.Dom.Text)document.GetElementById("p")!.FirstChild!;
        var selection = document.GetSelection()!;

        selection.SetPosition(text, 3);
        Assert.True(selection.IsCollapsed);
        Assert.Equal("Caret", selection.Type);
        Assert.Equal(1, selection.RangeCount);

        selection.Extend(text, 8);
        Assert.Equal("Range", selection.Type);
        Assert.Equal("lo wo", selection.ToString());
        Assert.Equal("forward", selection.Direction);

        selection.Extend(text, 1);
        Assert.Equal("backward", selection.Direction);

        selection.CollapseToEnd();
        Assert.True(selection.IsCollapsed);
        selection.SetBaseAndExtent(text, 2, text, 4);
        selection.CollapseToStart();
        Assert.Equal(2, selection.AnchorOffset);

        selection.Empty();
        Assert.Equal(0, selection.RangeCount);
        Assert.Equal("None", selection.Type);
        Assert.Equal(DomException.InvalidNodeTypeError, Assert.Throws<DomException>(() => selection.SetPosition(document.Doctype!, 0)).Name);
    }

    [Fact]
    public void ATextControlSelection_ChangesWithTheOffsetsAndTheReplacementMode()
    {
        var document = Parse("<input id=a value=abcdef><textarea id=t>0123456789</textarea><input id=c type=checkbox>");
        var input = document.GetElementById("a")!;

        input.SetSelectionRange(1, 3);
        Assert.Equal(1, input.SelectionStart);
        Assert.Equal(3, input.SelectionEnd);
        input.SelectionStart = 2;
        Assert.Equal(2, input.SelectionStart);
        input.SelectionEnd = 5;
        Assert.Equal(5, input.SelectionEnd);
        input.SelectionDirection = "backward";
        Assert.Equal("backward", input.SelectionDirection);

        input.SetRangeText("XY");
        Assert.Equal("abXYf", input.Value);

        input.SetSelectionRange(1, 3);
        input.SetRangeText("--", 1, 3, SelectionMode.Select);
        Assert.Equal("a--Yf", input.Value);
        Assert.Equal(1, input.SelectionStart);
        Assert.Equal(3, input.SelectionEnd);

        var area = document.GetElementById("t")!;
        area.SetSelectionRange(2, 8);
        area.SetRangeText("#", 2, 4, SelectionMode.Start);
        Assert.Equal("01#456789", area.Value);
        Assert.Equal(2, area.SelectionStart);
        area.SetSelectionRange(2, 8);
        area.SetRangeText("##", 0, 1, SelectionMode.Preserve);
        Assert.Equal(3, area.SelectionStart);
        area.SetSelectionRange(2, 8);
        area.SetRangeText("", 4, 6, SelectionMode.End);
        Assert.Equal(4, area.SelectionStart);
        area.SetSelectionRange(5, 5);
        area.SetRangeText("<>", 1, 9, SelectionMode.Preserve);
        Assert.Equal(1, area.SelectionStart);

        Assert.Throws<DomException>(() => area.SetRangeText("x", 5, 2));
        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => document.GetElementById("c")!.SetSelectionRange(0, 0)).Name);
    }

    [Fact]
    public void ATreeWalker_StopsAtItsRootAndKeepsItsFilter()
    {
        var document = Parse("<div id=r><p id=a><i id=i>1</i></p><p id=b>2</p></div><p id=out>3</p>");
        var root = document.GetElementById("r")!;
        var walker = document.CreateTreeWalker(root, NodeFilterShow.Element, node => node is Element { LocalName: "i" } ? NodeFilterResult.Skip : NodeFilterResult.Accept);

        Assert.Same(root, walker.Root);
        Assert.Equal(NodeFilterShow.Element, walker.WhatToShow);
        Assert.NotNull(walker.Filter);
        Assert.Null(walker.ParentNode());
        Assert.Equal("a", ((Element)walker.FirstChild()!).Id);
        Assert.Null(walker.FirstChild());
        Assert.Equal("b", ((Element)walker.NextSibling()!).Id);
        Assert.Null(walker.NextSibling());
        Assert.Equal("a", ((Element)walker.PreviousSibling()!).Id);
        Assert.Null(walker.PreviousSibling());
        walker.CurrentNode = root;
        Assert.Equal("b", ((Element)walker.LastChild()!).Id);
        Assert.Null(walker.NextNode());
        Assert.Equal("a", ((Element)walker.PreviousNode()!).Id);
        Assert.Same(root, walker.PreviousNode());
        Assert.Null(walker.PreviousNode());

        walker.CurrentNode = document.GetElementById("i")!;
        Assert.Equal("a", ((Element)walker.ParentNode()!).Id);
    }

    [Fact]
    public void ANodeIterator_WalksTheTreeInBothDirectionsAndReportsItsReference()
    {
        var document = Parse("<div id=r><p id=a>1</p><p id=b>2</p></div>");
        var root = document.GetElementById("r")!;
        var iterator = document.CreateNodeIterator(root, NodeFilterShow.Element, node => node.NodeName == "P" ? NodeFilterResult.Accept : NodeFilterResult.Skip);

        Assert.Same(root, iterator.Root);
        Assert.Equal(NodeFilterShow.Element, iterator.WhatToShow);
        Assert.NotNull(iterator.Filter);
        Assert.True(iterator.PointerBeforeReferenceNode);
        Assert.Equal("a", ((Element)iterator.NextNode()!).Id);
        Assert.Equal("b", ((Element)iterator.NextNode()!).Id);
        Assert.Null(iterator.NextNode());
        Assert.False(iterator.PointerBeforeReferenceNode);
        Assert.Equal("b", ((Element)iterator.PreviousNode()!).Id);
        Assert.Equal("a", ((Element)iterator.PreviousNode()!).Id);
        Assert.Null(iterator.PreviousNode());
        Assert.NotNull(iterator.ReferenceNode);
        iterator.Detach();
    }
}
