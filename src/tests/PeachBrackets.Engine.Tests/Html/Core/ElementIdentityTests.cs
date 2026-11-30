using System.Threading.Tasks;
using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html.Dom;
using Xunit;

namespace PeachBrackets.Engine.Tests.Html.Core;

public class ElementIdentityTests
{
    private static CssBox? BoxById(CssBox box, string id)
    {
        if (box.HtmlTag?.TryGetAttribute("id") == id)
            return box;

        foreach (var child in box.Boxes)
        {
            if (BoxById(child, id) is { } found)
                return found;
        }

        return null;
    }

    [Fact]
    public async Task AReloadOfTheSameMarkupMakesItsBoxesFromTheSameElements()
    {
        var (root, container) = await LayoutHarness.LayoutAsync("<html><body><p id=a>one</p><div id=b><span id=c>two</span></div></body></html>");
        var before = new[] { "a", "b", "c" }.Select(id => BoxById(root, id)!.HtmlTag!.Node).ToArray();
        Assert.All(before, Assert.NotNull);

        await container.ReparseAsync();

        var after = new[] { "a", "b", "c" }.Select(id => BoxById(container.Root!, id)!).ToArray();
        Assert.All(after, box => Assert.NotSame(root, box));
        for (var i = 0; i < before.Length; i++)
        {
            Assert.Same(before[i], after[i].HtmlTag!.Node);
            Assert.Same(after[i], ((PeachBrackets.Dom.Element)before[i]!).PrimaryBox);
        }
    }

    [Fact]
    public async Task LoadingOtherMarkupDropsTheElementsOfTheOldMarkup()
    {
        var (root, container) = await LayoutHarness.LayoutAsync("<html><body><p id=a>one</p></body></html>");
        var old = BoxById(root, "a")!.HtmlTag!.Node;

        await container.SetHtml("<html><body><p id=a>two</p></body></html>");

        Assert.NotSame(old, BoxById(container.Root!, "a")!.HtmlTag!.Node);
    }

    [Fact]
    public async Task AnXhtmlPageHasElementsAndKeepsThemAcrossAReload()
    {
        var xhtml = "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p id=\"a\" class=\"x\">one</p><div id=\"b\"><br/><span id=\"c\">two</span></div></body></html>";
        var (root, container) = await LayoutHarness.LayoutAsync(xhtml, configureContainer: c => c.DocumentSyntax = PeachBrackets.DocumentSyntax.Xml);
        var before = new[] { "a", "b", "c" }.Select(id => BoxById(root, id)!.HtmlTag!.Node).ToArray();
        Assert.All(before, node => Assert.NotNull(node));
        Assert.Equal("x", ((PeachBrackets.Dom.Element)before[0]!).GetAttribute("class"));
        Assert.Equal("div", ((PeachBrackets.Dom.Element)before[1]!).LocalName);
        Assert.Same(before[1], ((PeachBrackets.Dom.Element)before[2]!).ParentNode);

        await container.ReparseAsync();

        for (var i = 0; i < before.Length; i++)
            Assert.Same(before[i], BoxById(container.Root!, new[] { "a", "b", "c" }[i])!.HtmlTag!.Node);
    }

    [Fact]
    public async Task AnAccessibilityIdIsTheElementsPlaceTheFirstTime_AndDoesNotChangeAfter()
    {
        var (root, container) = await LayoutHarness.LayoutAsync("<html><body><p id=a>one</p><p id=b>two</p></body></html>");
        var a = BoxById(root, "a")!.HtmlTag!;
        var b = BoxById(root, "b")!.HtmlTag!;

        var first = container.AccessibilityIdOf(a.Node!, a.SourceOrdinal);
        Assert.Equal("e" + a.SourceOrdinal, first);

        // Something is put before a, so b is now where a was: b takes another id, and a keeps its own.
        var other = container.AccessibilityIdOf(b.Node!, a.SourceOrdinal);
        Assert.NotEqual(first, other);
        Assert.Equal(first, container.AccessibilityIdOf(a.Node!, a.SourceOrdinal + 5));
        Assert.Same(a.Node, container.ElementOfAccessibilityId(first));
        Assert.Same(b.Node, container.ElementOfAccessibilityId(other));
        Assert.Null(container.ElementOfAccessibilityId("e99999"));
    }
}
