using PeachBrackets.Text;
using PeachBrackets.Html.Dom;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using DomElement = PeachBrackets.Dom.Element;
using DomText = PeachBrackets.Dom.Text;

namespace PeachBrackets.Engine.Tests.Html.Core.Text;

public partial class TextEditorDomTests
{
    private static System.Collections.Generic.IEnumerable<PeachBrackets.Dom.Node> Descendants(PeachBrackets.Dom.Node node)
    {
        foreach (var child in node.ChildNodes)
        {
            yield return child;
            foreach (var inner in Descendants(child))
                yield return inner;
        }
    }

    [Fact]
    public async Task SplittingAParagraph_PutsACopyOfItsElementAfterItWithTheTextSplitInTwoNodes()
    {
        var (document, canvas) = await LoadAsync("<p id=a class=x>Hello world</p><p>After</p>");
        var original = document.GetElement("a")!.Box.HtmlTag!.Node!;

        var result = await document.SplitParagraphAsync(new TextPosition(0, 5), canvas);

        Assert.True(result.Applied, result.Reason);
        var clone = Assert.IsType<DomElement>(original.NextSibling);
        Assert.NotSame(original, clone);
        Assert.Equal("p", clone.LocalName);
        Assert.Equal("x", clone.GetAttribute("class"));
        Assert.False(clone.HasAttribute("id"));
        Assert.Equal("a", original.GetAttribute("id"));
        Assert.Equal("Hello", ((DomText)original.FirstChild!).Data);
        Assert.Equal(" world", ((DomText)clone.FirstChild!).Data);
        Assert.Same(clone, result.Block!.Box.HtmlTag!.Node);
        Assert.Same(result.Block.Box, clone.PrimaryBox);
        await AssertDomIsThatOf(document, "<p id=a class=x>Hello</p><p class=x> world</p><p>After</p>");
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task SplittingInsideAnInlineElement_ClonesItAndMovesTheNodesAfterTheSplit()
    {
        var (document, canvas) = await LoadAsync("<p>Lunch <strong id=s>at noon</strong> today</p>");

        var result = await document.SplitParagraphAsync(new TextPosition(0, 9), canvas);

        Assert.True(result.Applied, result.Reason);
        await AssertDomIsThatOf(document, "<p>Lunch <strong id=s>at</strong></p><p><strong> noon</strong> today</p>");
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task SplittingAtTheEndAndAtTheStart_MakesAnEmptyParagraphOnTheRightSide()
    {
        var (document, canvas) = await LoadAsync("<p>one</p><p>two <em>words</em></p>");

        var atEnd = await document.SplitParagraphAsync(new TextPosition(0, 3), canvas);
        Assert.True(atEnd.Applied, atEnd.Reason);
        await AssertDomIsThatOf(document, "<p>one</p><p></p><p>two <em>words</em></p>");
        AssertDomFollowsBoxes(document);

        var run = RunStartingWith(document, "two");
        var atStart = await document.SplitParagraphAsync(new TextPosition(run, 0), canvas);
        Assert.True(atStart.Applied, atStart.Reason);
        await AssertDomIsThatOf(document, "<p>one</p><p></p><p></p><p>two <em>words</em></p>");
        AssertDomFollowsBoxes(document);
    }

    [Theory]
    [InlineData("ul")]
    [InlineData("ol")]
    public async Task SplittingAListItem_MakesANewItemElement(string list)
    {
        var (document, canvas) = await LoadAsync($"<{list}><li>one</li><li>two words</li><li>three</li></{list}>");

        var result = await document.SplitParagraphAsync(new TextPosition(RunStartingWith(document, "two"), 3), canvas);

        Assert.True(result.Applied, result.Reason);
        await AssertDomIsThatOf(document, $"<{list}><li>one</li><li>two</li><li> words</li><li>three</li></{list}>");
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task SplittingAParagraph_KeepsTheEmptyAnchorsItAlreadyHad()
    {
        var (document, canvas) = await LoadAsync("<p>ab <a id=t></a>cd ef</p>");

        var result = await document.SplitParagraphAsync(new TextPosition(0, 5), canvas);

        Assert.True(result.Applied, result.Reason);
        Assert.NotNull(document.GetElement("t"));
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task WhiteSpaceAndCommentsBetweenTheNodes_AreMovedWithTheirNeighbours()
    {
        var (document, canvas) = await LoadAsync("<div>\n  <p>one two <!-- c --> <b>bold</b>\n</p>\n  <p>three</p>\n</div>");
        var first = BodyElement(document).GetElementsByTagName("p")[0];

        var result = await document.SplitParagraphAsync(new TextPosition(0, 3), canvas);

        Assert.True(result.Applied, result.Reason);
        Assert.Equal(3, first.ParentNode!.ChildNodes.OfType<DomElement>().Count());
        Assert.Equal("one", ((DomText)first.FirstChild!).Data);
        Assert.Single(Descendants(first.ParentNode).OfType<PeachBrackets.Dom.Comment>());
        Assert.NotSame(first, Descendants(first.ParentNode).OfType<PeachBrackets.Dom.Comment>().Single().ParentNode);
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task JoiningWithTheNextParagraph_MovesItsNodesAndRemovesItsElement()
    {
        var (document, canvas) = await LoadAsync("<p id=a>one two</p>\n<p id=b>three <em>four</em></p><p>five</p>");
        var removed = document.GetElement("b")!.Box.HtmlTag!.Node!;

        var result = await document.JoinWithNextParagraphAsync(new TextPosition(0, 2), canvas);

        Assert.True(result.Applied, result.Reason);
        Assert.False(removed.IsConnected);
        Assert.Null(document.GetElement("b"));
        var joined = document.GetElement("a")!.Box.HtmlTag!.Node!;
        Assert.Equal("one twothree ", ((DomText)joined.FirstChild!).Data);
        await AssertDomIsThatOf(document, "<p id=a>one twothree <em>four</em></p><p>five</p>");
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task JoiningAListItem_RemovesTheNextItemElement()
    {
        var (document, canvas) = await LoadAsync("<ol><li>one</li><li>two</li><li>three</li><li>four</li></ol>");

        var result = await document.JoinWithNextParagraphAsync(new TextPosition(RunStartingWith(document, "two"), 1), canvas);

        Assert.True(result.Applied, result.Reason);
        await AssertDomIsThatOf(document, "<ol><li>one</li><li>twothree</li><li>four</li></ol>");
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task SplitThenJoin_RestoresTheDocumentsMarkup()
    {
        var (document, canvas) = await LoadAsync("<p>Lunch <strong>at noon</strong> today</p><p>After</p>");
        var before = DomTokens(BodyElement(document));

        var split = await document.SplitParagraphAsync(new TextPosition(0, 9), canvas);
        Assert.True(split.Applied, split.Reason);
        Assert.NotEqual(before, DomTokens(BodyElement(document)));

        var join = await document.JoinWithNextParagraphAsync(new TextPosition(0, 1), canvas);
        Assert.True(join.Applied, join.Reason);

        AssertDomFollowsBoxes(document);
        Assert.Equal(2, BodyElement(document).ChildNodes.OfType<DomElement>().Count());
    }

    [Fact]
    public async Task AParagraphThatIsAnotherNodesBoxesWouldNotMatch_IsRefusedAndLeavesTheDocumentAlone()
    {
        var (document, canvas) = await LoadAsync("<p>one two</p><p>three</p>");
        var paragraph = BodyElement(document).FirstChild!;
        var before = DomTokens(BodyElement(document));
        // A script took the text out of the paragraph's element; the boxes still show it.
        paragraph.RemoveChild(paragraph.FirstChild!);

        var result = await document.SplitParagraphAsync(new TextPosition(0, 3), canvas);

        Assert.False(result.Applied);
        Assert.NotEqual(before, DomTokens(BodyElement(document)));
        Assert.Equal(2, BodyElement(document).ChildNodes.OfType<DomElement>().Count());
    }
}
