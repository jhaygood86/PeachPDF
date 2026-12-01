using PeachBrackets.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using PeachBrackets.Html.Dom;
using DomElement = PeachBrackets.Dom.Element;
using DomText = PeachBrackets.Dom.Text;

namespace PeachBrackets.Engine.Tests.Html.Core.Text;

public partial class TextEditorDomTests
{
    [Fact]
    public async Task WrappingARange_MakesTheElementInTheDomAroundTheNodeCutOutOfTheText()
    {
        var (document, canvas) = await LoadAsync("<p>The quick brown fox</p>");

        var result = await document.WrapRangeAsync(new TextPosition(0, 4), new TextPosition(0, 9), "strong", null, canvas);

        Assert.True(result.Applied, result.Reason);
        var paragraph = BodyElement(document).FirstChild!;
        Assert.Equal(3, paragraph.ChildNodes.Count);
        Assert.Equal("The ", ((DomText)paragraph.FirstChild!).Data);
        var strong = Assert.IsType<DomElement>(paragraph.FirstChild!.NextSibling);
        Assert.Equal("strong", strong.LocalName);
        Assert.Equal("quick", strong.TextContent);
        Assert.Equal(" brown fox", ((DomText)paragraph.LastChild!).Data);
        Assert.Same(strong, result.Block!.Box.HtmlTag!.Node);
        Assert.Same(result.Block.Box, strong.PrimaryBox);
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task WrappingWithAttributes_PutsThemOnTheElementAndTheBox()
    {
        var (document, canvas) = await LoadAsync("<p>The quick brown fox</p>");
        var attributes = new Dictionary<string, string> { ["href"] = "https://example.com/", ["data-x"] = "1" };

        var result = await document.WrapRangeAsync(new TextPosition(0, 4), new TextPosition(0, 9), "a", attributes, canvas);

        Assert.True(result.Applied, result.Reason);
        var link = BodyElement(document).GetElementsByTagName("a").Single();
        Assert.Equal("https://example.com/", link.GetAttribute("href"));
        Assert.Equal("1", link.GetAttribute("data-x"));
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task WrappingTheWholeTextAndTheEnds_LeavesNoEmptyTextNodes()
    {
        var (document, canvas) = await LoadAsync("<p>Hello brave new world</p>");

        Assert.True((await document.WrapRangeAsync(new TextPosition(0, 0), new TextPosition(0, 5), "em", null, canvas)).Applied);
        AssertDomFollowsBoxes(document);
        var tail = document.TextRuns.Count - 1;
        var at = document.TextRuns[tail].Text.IndexOf("new world", System.StringComparison.Ordinal);
        Assert.True((await document.WrapRangeAsync(new TextPosition(tail, at), new TextPosition(tail, document.TextRuns[tail].Text.Length), "u", null, canvas)).Applied);

        await AssertDomIsThatOf(document, "<p><em>Hello</em> brave <u>new world</u></p>");
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task UnwrappingAnElement_PutsItsNodesBackAndJoinsTheTextAroundThem()
    {
        var (document, canvas) = await LoadAsync("<p>one <strong id=s>two</strong> three</p>");
        var strong = document.GetElement("s")!.Box.HtmlTag!.Node!;
        var paragraph = strong.ParentNode!;

        var result = await document.UnwrapElementAsync(document.GetElement("s")!, canvas);

        Assert.True(result.Applied, result.Reason);
        Assert.False(strong.IsConnected);
        Assert.Null(document.GetElement("s"));
        var only = Assert.Single(paragraph.ChildNodes);
        Assert.Equal("one two three", ((DomText)only).Data);
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task WrapThenUnwrap_RestoresTheMarkup()
    {
        var (document, canvas) = await LoadAsync("<p>The quick brown fox</p><p>after</p>");
        var before = DomTokens(BodyElement(document));

        var wrapped = await document.WrapRangeAsync(new TextPosition(0, 4), new TextPosition(0, 9), "em", null, canvas);
        Assert.True(wrapped.Applied, wrapped.Reason);
        Assert.NotEqual(before, DomTokens(BodyElement(document)));

        var unwrapped = await document.UnwrapElementAsync(wrapped.Block!, canvas);
        Assert.True(unwrapped.Applied, unwrapped.Reason);

        Assert.Equal(before, DomTokens(BodyElement(document)));
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task EditsOneAfterAnother_KeepTheDomAndTheBoxesInStep()
    {
        var (document, canvas) = await LoadAsync("<p>alpha beta gamma</p><p>delta</p><ul><li>x</li></ul>");

        Assert.True((await document.InsertTextAsync(new TextPosition(0, 5), "!", canvas)).Applied);
        AssertDomFollowsBoxes(document);
        var split = await document.SplitParagraphAsync(new TextPosition(0, 7), canvas);
        Assert.True(split.Applied, split.Reason);
        AssertDomFollowsBoxes(document);
        var wrapped = await document.WrapRangeAsync(new TextPosition(1, 1), new TextPosition(1, 4), "b", null, canvas);
        Assert.True(wrapped.Applied, wrapped.Reason);
        AssertDomFollowsBoxes(document);
        Assert.True((await document.DeleteTextAsync(new TextPosition(1, 0), new TextPosition(1, 2), canvas)).Applied);
        AssertDomFollowsBoxes(document);
        var join = await document.JoinWithNextParagraphAsync(new TextPosition(0, 1), canvas);
        Assert.True(join.Applied, join.Reason);
        AssertDomFollowsBoxes(document);
        Assert.True((await document.UnwrapElementAsync(wrapped.Block!, canvas)).Applied);
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task AfterEdits_EveryElementBoxIsStyledFromItsElement_AndTheNewOnesHaveAStyle()
    {
        var head = Head + "<style>p:last-child { color: rgb(200, 0, 0) } p:first-child { margin-bottom: 20pt }</style>";
        var (document, canvas) = await LoadAsync("<p>one</p><p>Hello world</p>", head);

        var split = await document.SplitParagraphAsync(new TextPosition(1, 5), canvas);
        Assert.True(split.Applied, split.Reason);
        var wrapped = await document.WrapRangeAsync(new TextPosition(0, 0), new TextPosition(0, 2), "em", null, canvas);
        Assert.True(wrapped.Applied, wrapped.Reason);

        var container = document.Container;
        var cascade = new PeachBrackets.Html.Parse.ElementCascade(container, container.CssData!, container.PreviousPassContainerSizes);
        var elementBoxes = new List<CssBox>();
        void Collect(CssBox box)
        {
            if (box.HtmlTag?.Node is not null && !box.IsPseudoElement) elementBoxes.Add(box);
            foreach (var child in box.Boxes) Collect(child);
        }

        Collect(container.Root!);
        Assert.NotEmpty(elementBoxes);
        Assert.All(elementBoxes, box => Assert.True(cascade.CanStyle(box), $"<{box.HtmlTag!.Name}> is not styled from its element."));

        // The last paragraph is the second half of the one that was split: :last-child matched it through the DOM.
        var last = ((DomElement)BodyElement(document).LastChild!).PrimaryBox!;
        Assert.Equal("rgb(200, 0, 0)", last.Color);
        Assert.NotEqual("rgb(200, 0, 0)", ((DomElement)BodyElement(document).FirstChild!).PrimaryBox!.Color);
    }
}
