using PeachBrackets.Text;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachDrawing.Core;
using PeachDrawing.PDF;
using PeachPDF.Rendering;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;
using DomElement = PeachBrackets.Dom.Element;
using DomNode = PeachBrackets.Dom.Node;
using DomText = PeachBrackets.Dom.Text;

namespace PeachBrackets.Engine.Tests.Html.Core.Text;

/// <summary>
/// The text editor changes the DOM together with the boxes: after each edit the DOM holds what the box tree shows, every box that stands for an element has that element, and
/// every text box has the text node its text is the data of.
/// </summary>
public partial class TextEditorDomTests
{
    private const string Head = "<style>body { font-size: 14pt } p { margin: 6pt 0 }</style>";

    private static async Task<(HtmlDocument Document, Canvas Canvas)> LoadAsync(string body, string head = Head)
    {
        var context = new HtmlRenderContext();
        var size = new Size(300, 600);
        var document = await HtmlDocument.LoadAsync(
            $"<!DOCTYPE html><html><head>{head}</head><body>{body}</body></html>", context,
            new HtmlDocumentOptions { RecordTextRuns = true, EnableIncrementalUpdates = true, PageWidthPoints = size.Width, PageHeightPoints = size.Height });
        var canvas = PdfCanvas.CreateMeasuring(context, size);
        await document.LayoutAsync(canvas);
        return (document, canvas);
    }

    private static CssBox? FindBody(CssBox box)
    {
        if (box.HtmlTag is { Name: "body" }) return box;

        foreach (var child in box.Boxes)
        {
            if (FindBody(child) is { } found) return found;
        }

        return null;
    }

    private static DomElement BodyElement(HtmlDocument document) => FindBody(document.Container.Root!)!.HtmlTag!.Node!;

    // The markup the DOM describes, as a list of tokens: elements with their attributes, and each run of text with its white space collapsed.
    private static List<string> DomTokens(DomNode node)
    {
        var tokens = new List<string>();
        foreach (var child in node.ChildNodes)
            AddDomTokens(child, tokens);

        return Normalize(tokens);
    }

    private static void AddDomTokens(DomNode node, List<string> tokens)
    {
        switch (node)
        {
            case DomElement element:
                tokens.Add(Open(element.LocalName, element.AttributeList.Select(a => (a.Name, a.Value))));
                foreach (var child in element.ChildNodes)
                    AddDomTokens(child, tokens);

                tokens.Add("</" + element.LocalName + ">");
                break;
            case DomText text:
                tokens.Add("#" + text.Data);
                break;
        }
    }

    // The markup the boxes show.
    private static List<string> BoxTokens(CssBox box)
    {
        var tokens = new List<string>();
        AddBoxTokens(box, tokens);
        return Normalize(tokens);
    }

    private static void AddBoxTokens(CssBox box, List<string> tokens)
    {
        foreach (var child in box.Boxes)
        {
            if (child.IsPseudoElement || child is CssBoxMarker) continue;

            if (child.HtmlTag is { } tag)
            {
                tokens.Add(Open(tag.Name, (tag.Attributes ?? []).Select(a => (a.Key, a.Value))));
                AddBoxTokens(child, tokens);
                tokens.Add("</" + tag.Name + ">");
            }
            else if (child.Text is not null)
            {
                tokens.Add("#" + child.Text);
            }
            else
            {
                AddBoxTokens(child, tokens);
            }
        }
    }

    private static string Open(string name, IEnumerable<(string Name, string Value)> attributes) =>
        "<" + name + string.Concat(attributes.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(a => $" {a.Name.ToLowerInvariant()}=\"{a.Value}\"")) + ">";

    // Adjacent texts are one; white space is collapsed and trimmed; a text of nothing is none.
    private static List<string> Normalize(List<string> tokens)
    {
        var merged = new List<string>();
        foreach (var token in tokens)
        {
            if (token.StartsWith('#') && merged.Count > 0 && merged[^1].StartsWith('#'))
                merged[^1] += token[1..];
            else
                merged.Add(token);
        }

        var result = new List<string>();
        foreach (var token in merged)
        {
            if (!token.StartsWith('#')) { result.Add(token); continue; }

            var text = Regex.Replace(token[1..], @"\s+", " ").Trim();
            if (text.Length > 0) result.Add("#" + text);
        }

        return result;
    }

    // What every edit must leave true.
    private static void AssertDomFollowsBoxes(HtmlDocument document)
    {
        var body = FindBody(document.Container.Root!)!;
        Assert.Equal(BoxTokens(body), DomTokens(body.HtmlTag!.Node!));
        AssertLinked(document.Container.Root!);
    }

    // Every element box has its element, and the element's parent is the element of the box's parent; every text box has its node and its text is that data from the offset on.
    private static void AssertLinked(CssBox box)
    {
        foreach (var child in box.Boxes)
        {
            if (child.IsPseudoElement || child is CssBoxMarker) continue;

            if (child.HtmlTag is { } tag && child.HtmlTag.Name is not ("html"))
            {
                Assert.True(tag.Node is not null, $"The box of <{tag.Name}> has no element.");
                if (box.HtmlTag?.Node is { } parentElement)
                    Assert.Same(parentElement, tag.Node!.ParentNode);
            }
            else if (child.HtmlTag is null && child.Text is not null && child.Boxes.Count == 0)
            {
                Assert.True(child.TextOrigin is not null, $"The text box \"{child.Text}\" has no text node.");
                var data = TextOriginTests.DataOf(child);
                Assert.Equal(child.Text, data.Substring(child.TextOrigin!.Offset, child.Text.Length));
                if (box.HtmlTag?.Node is { } parentElement)
                    Assert.Same(parentElement, child.TextOrigin.Node.ParentNode);
            }

            AssertLinked(child);
        }
    }

    private static async Task AssertDomIsThatOf(HtmlDocument edited, string expectedBody, string head = Head)
    {
        var (fresh, _) = await LoadAsync(expectedBody, head);
        Assert.Equal(DomTokens(BodyElement(fresh)), DomTokens(BodyElement(edited)));
    }

    private static int RunStartingWith(HtmlDocument document, string prefix) =>
        Enumerable.Range(0, document.TextRuns.Count).First(i => document.TextRuns[i].Text.StartsWith(prefix, StringComparison.Ordinal));

    [Fact]
    public async Task InsertingText_ChangesTheDataOfItsTextNode()
    {
        var (document, canvas) = await LoadAsync("<p>Hello world</p>");
        var node = (DomText)BodyElement(document).FirstChild!.FirstChild!;

        var result = await document.InsertTextAsync(new TextPosition(0, 5), " big", canvas);

        Assert.True(result.Applied, result.Reason);
        Assert.Equal("Hello big world", node.Data);
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task DeletingAndReplacing_ChangeTheDataOfTheirTextNode()
    {
        var (document, canvas) = await LoadAsync("<p>Hello world</p>");
        var node = (DomText)BodyElement(document).FirstChild!.FirstChild!;

        Assert.True((await document.DeleteTextAsync(new TextPosition(0, 1), new TextPosition(0, 4), canvas)).Applied);
        Assert.Equal("Ho world", node.Data);
        Assert.True((await document.ReplaceTextAsync(new TextPosition(0, 3), new TextPosition(0, 8), "there", canvas)).Applied);
        Assert.Equal("Ho there", node.Data);
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task ARangeAcrossInlineElements_ChangesEachNodeItTouches()
    {
        var (document, canvas) = await LoadAsync("<p>Lunch at <strong>noon</strong> today</p>");

        var result = await document.DeleteTextAsync(new TextPosition(0, 7), new TextPosition(0, 11), canvas);

        Assert.True(result.Applied, result.Reason);
        await AssertDomIsThatOf(document, "<p>Lunch a<strong>on</strong> today</p>");
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task ARangeAcrossParagraphs_ChangesBothParagraphsAndTheTextBetween()
    {
        var (document, canvas) = await LoadAsync("<p>one two</p><p>three four</p>");

        var result = await document.DeleteTextAsync(new TextPosition(0, 4), new TextPosition(1, 6), canvas);

        Assert.True(result.Applied, result.Reason);
        await AssertDomIsThatOf(document, "<p>one </p><p>four</p>");
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task DeletingAllTheTextOfAnInlineElement_RemovesItsTextNode()
    {
        var (document, canvas) = await LoadAsync("<p>a <strong>bold</strong> b</p>");
        var at = document.TextRuns[0].Text.IndexOf("bold", StringComparison.Ordinal);

        var result = await document.DeleteTextAsync(new TextPosition(0, at), new TextPosition(0, at + 4), canvas);

        Assert.True(result.Applied, result.Reason);
        Assert.Empty(BodyElement(document).GetElementsByTagName("strong").Single().ChildNodes);
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task DeletingWholeParagraphsOfText_RemovesTheirNodes()
    {
        var (document, canvas) = await LoadAsync("<p>one</p><p>two</p><p>three</p>");

        var result = await document.DeleteTextAsync(new TextPosition(0, 0), new TextPosition(1, 3), canvas);

        Assert.True(result.Applied, result.Reason);
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task GivingAnElementSomeText_MakesItATextNode_AndAppendsToTheLastOne()
    {
        var (document, canvas) = await LoadAsync("<p id=e></p><p id=a>one</p>");

        Assert.True((await document.InsertTextAsync(document.GetElement("e")!, "typed here", canvas)).Applied);
        Assert.True((await document.InsertTextAsync(document.GetElement("a")!, " more", canvas)).Applied);

        await AssertDomIsThatOf(document, "<p id=e>typed here</p><p id=a>one more</p>");
        AssertDomFollowsBoxes(document);
    }

    [Fact]
    public async Task TheSpaceLoadingCollapsed_IsPutBackInTheNodeWithTheBox()
    {
        var (document, canvas) = await LoadAsync("<p>ab <b> cd</b></p>");

        var result = await document.DeleteTextAsync(new TextPosition(0, 2), new TextPosition(0, 3), canvas);

        Assert.True(result.Applied, result.Reason);
        AssertDomFollowsBoxes(document);
        var bold = BodyElement(document).GetElementsByTagName("b").Single();
        Assert.Equal(" cd", ((DomText)bold.FirstChild!).Data);
    }

    [Fact]
    public async Task TypingOneCharacterAtATime_KeepsTheNodeAndTheBoxInStep()
    {
        var (document, canvas) = await LoadAsync("<p>ab</p>");
        var caret = new TextPosition(0, 1);

        foreach (var typed in "xyz")
        {
            var result = await document.InsertTextAsync(caret, typed.ToString(), canvas);
            Assert.True(result.Applied, result.Reason);
            caret = result.Caret!.Value;
            AssertDomFollowsBoxes(document);
        }

        Assert.Equal("axyzb", ((DomText)BodyElement(document).FirstChild!.FirstChild!).Data);
    }

    [Fact]
    public async Task TextTheDocumentsScriptSplitIntoTwoNodes_IsJoinedIntoOneWhenEdited()
    {
        var (document, canvas) = await LoadAsync("<p>one two</p>");
        var paragraph = BodyElement(document).FirstChild!;
        ((DomText)paragraph.FirstChild!).Data = "one ";
        // Another node after the first, as a script's createTextNode would leave: the box made of both is edited as one.
        paragraph.AppendChild(paragraph.OwnerDocument!.CreateTextNode("two"));
        var box = FindBody(document.Container.Root!)!.Boxes[0].Boxes[0];
        box.TextOrigin!.Count = 2;

        var result = await document.InsertTextAsync(new TextPosition(0, 4), "and ", canvas);

        Assert.True(result.Applied, result.Reason);
        Assert.Single(paragraph.ChildNodes);
        Assert.Equal("one and two", ((DomText)paragraph.FirstChild!).Data);
        AssertDomFollowsBoxes(document);
    }
}
