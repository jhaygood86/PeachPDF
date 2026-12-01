using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;
using DomText = PeachBrackets.Dom.Text;

namespace PeachBrackets.Engine.Tests.Html.Core.Text;

/// <summary>A text box knows the DOM text node it was made from, and where in its data its own text starts.</summary>
public class TextOriginTests
{
    internal static void CollectTextBoxes(CssBox box, List<CssBox> into)
    {
        if (box.Text is not null && box.HtmlTag is null && !box.IsPseudoElement && box is not CssBoxMarker && !box.IsWithinForeignContent && box.Boxes.Count == 0)
            into.Add(box);

        foreach (var child in box.Boxes)
            CollectTextBoxes(child, into);
    }

    // The data of the nodes a box was made of, joined.
    internal static string DataOf(CssBox box)
    {
        var origin = box.TextOrigin!;
        var data = origin.Node.Data;
        DomText? node = origin.Node;
        for (var i = 1; i < origin.Count; i++)
        {
            node = node!.NextSibling as DomText;
            data += node!.Data;
        }

        return data;
    }

    internal static void AssertEveryTextBoxIsLinked(CssBox root)
    {
        var boxes = new List<CssBox>();
        CollectTextBoxes(root, boxes);
        Assert.NotEmpty(boxes);

        foreach (var box in boxes)
        {
            Assert.True(box.TextOrigin is not null, $"The text box \"{box.Text}\" has no text node.");
            var data = DataOf(box);
            Assert.True(box.TextOrigin!.Offset >= 0 && box.TextOrigin.Offset + box.Text!.Length <= data.Length, $"\"{box.Text}\" is not inside \"{data}\".");
            Assert.Equal(box.Text, data.Substring(box.TextOrigin.Offset, box.Text.Length));
        }
    }

    [Theory]
    [InlineData("<html><body><p>one</p><p>two <b>bold</b> <i>it</i> end</p></body></html>")]
    [InlineData("<html><body><p>a   b\n  c &amp; d &lt; e</p><div>  lead <span> x </span> y  </div></body></html>")]
    [InlineData("<html><head><style>p::first-letter { color: red }</style></head><body><p>\"Hello world</p><p>  Second</p></body></html>")]
    [InlineData("<html><body><p>one<!-- c -->two</p><pre>\n  keep   this\n</pre></body></html>")]
    [InlineData("<html><body><ul><li>a</li><li><a href=x>b</a> c</li></ul><table><tr><td>cell</td><td>cell2</td></tr></table></body></html>")]
    [InlineData("<html><body><p>café שלום text</p><p style='white-space: pre'>  a  b  </p></body></html>")]
    public async Task EveryTextBoxOfALoadedPageMapsToTheTextNodeItWasMadeFrom(string html)
    {
        var (root, _) = await LayoutHarness.LayoutAsync(html);

        AssertEveryTextBoxIsLinked(root);
    }

    [Fact]
    public async Task AnXhtmlPageHasTextNodesForItsText()
    {
        var xhtml = "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p id=\"a\">one <b>two</b> three</p><p>four</p></body></html>";
        var (root, container) = await LayoutHarness.LayoutAsync(xhtml, configureContainer: c => c.DocumentSyntax = PeachBrackets.DocumentSyntax.Xml);

        AssertEveryTextBoxIsLinked(root);
        await container.ReparseAsync();
        AssertEveryTextBoxIsLinked(container.Root!);
    }

    [Fact]
    public async Task TheLeadingSpaceALoadRemoved_IsSkippedByTheOffset()
    {
        var (root, _) = await LayoutHarness.LayoutAsync("<html><body><p>a <b> b</b> c</p></body></html>");
        var boxes = new List<CssBox>();
        CollectTextBoxes(root, boxes);

        var collapsed = Assert.Single(boxes, b => b.LeadingWhitespaceCollapsed);
        Assert.Equal("b", collapsed.Text);
        Assert.Equal(1, collapsed.TextOrigin!.Offset);
    }
}
