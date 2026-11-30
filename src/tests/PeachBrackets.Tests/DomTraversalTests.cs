using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The public DOM's TreeWalker and NodeIterator: which nodes they show, the directions they move in, and what a filter can say.</summary>
public class DomTraversalTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    private static string Id(Node? node) => node switch
    {
        null => "null",
        Element element => element.GetAttribute("id") ?? element.LocalName,
        _ => node.NodeName,
    };

    private const string Tree = "<div id=a><p id=b>x<i id=c>y</i></p><p id=d></p></div><div id=e></div>";

    [Fact]
    public void ANodeIterator_GoesOverTheShownNodesInTreeOrder_AndBack()
    {
        var document = Parse(Tree);
        var iterator = document.CreateNodeIterator(document.Body!, NodeFilterShow.Element);

        var forward = new List<string>();
        for (var node = iterator.NextNode(); node is not null; node = iterator.NextNode())
        {
            forward.Add(Id(node));
        }

        Assert.Equal(["body", "a", "b", "c", "d", "e"], forward);
        Assert.False(iterator.PointerBeforeReferenceNode);
        Assert.Equal("e", Id(iterator.ReferenceNode));

        var backward = new List<string>();
        for (var node = iterator.PreviousNode(); node is not null; node = iterator.PreviousNode())
        {
            backward.Add(Id(node));
        }

        Assert.Equal(["e", "d", "c", "b", "a", "body"], backward);
        Assert.True(iterator.PointerBeforeReferenceNode);
    }

    [Fact]
    public void AFilter_DecidesWhatIsShown_AndWhatIsRejectedHidesItsSubtreeFromAWalker()
    {
        var document = Parse(Tree);
        var walker = document.CreateTreeWalker(document.Body!, NodeFilterShow.Element, node => Id(node) switch
        {
            "b" => NodeFilterResult.Reject,
            "d" => NodeFilterResult.Skip,
            _ => NodeFilterResult.Accept,
        });

        var seen = new List<string>();
        for (var node = walker.NextNode(); node is not null; node = walker.NextNode())
        {
            seen.Add(Id(node));
        }

        // b is rejected with c below it; d is skipped but has nothing below.
        Assert.Equal(["a", "e"], seen);
    }

    [Fact]
    public void ASkippedNodeStillLetsAWalkerLookBelowIt()
    {
        var document = Parse(Tree);
        var walker = document.CreateTreeWalker(document.Body!, NodeFilterShow.Element, node => Id(node) == "b" ? NodeFilterResult.Skip : NodeFilterResult.Accept);

        walker.CurrentNode = document.GetElementById("a")!;
        Assert.Equal("c", Id(walker.FirstChild()));
        Assert.Equal("c", Id(walker.CurrentNode));
        Assert.Equal("a", Id(walker.ParentNode()));
    }

    [Fact]
    public void AWalker_MovesToSiblingsParentsAndChildren_AndStaysInsideItsRoot()
    {
        var document = Parse(Tree);
        var a = document.GetElementById("a")!;
        var walker = document.CreateTreeWalker(a, NodeFilterShow.Element);

        Assert.Equal("b", Id(walker.FirstChild()));
        Assert.Equal("d", Id(walker.NextSibling()));
        Assert.Null(walker.NextSibling());
        Assert.Equal("b", Id(walker.PreviousSibling()));
        Assert.Equal("c", Id(walker.LastChild()));
        Assert.Equal("b", Id(walker.ParentNode()));
        Assert.Equal("a", Id(walker.ParentNode()));

        // The root has no parent in the walk, and no sibling.
        Assert.Null(walker.ParentNode());
        Assert.Null(walker.NextSibling());
        Assert.Equal("a", Id(walker.CurrentNode));
        Assert.Equal("d", Id(walker.LastChild()));
        Assert.Equal("c", Id(walker.PreviousNode()));
        Assert.Equal("d", Id(walker.NextNode()));
    }

    [Fact]
    public void WhatToShow_PicksTheKindsOfNode()
    {
        var document = Parse("<p id=p>hello<!--note--><b>bold</b></p>");
        var p = document.GetElementById("p")!;

        var texts = document.CreateNodeIterator(p, NodeFilterShow.Text);
        Assert.Equal("hello", ((PeachBrackets.Dom.Text)texts.NextNode()!).Data);
        Assert.Equal("bold", ((PeachBrackets.Dom.Text)texts.NextNode()!).Data);
        Assert.Null(texts.NextNode());

        var comments = document.CreateTreeWalker(p, NodeFilterShow.Comment);
        Assert.Equal(NodeType.Comment, comments.NextNode()!.NodeType);
        Assert.Equal(NodeFilterShow.Comment, comments.WhatToShow);
        Assert.Same(p, comments.Root);
    }

    [Fact]
    public void AFilterThatTraversesWithItself_IsRefused()
    {
        var document = Parse(Tree);
        TreeWalker? walker = null;
        walker = document.CreateTreeWalker(document.Body!, NodeFilterShow.Element, _ =>
        {
            walker!.NextNode();
            return NodeFilterResult.Accept;
        });

        var error = Assert.Throws<DomException>(() => walker.NextNode());
        Assert.Equal(DomException.InvalidStateError, error.Name);
    }
}
