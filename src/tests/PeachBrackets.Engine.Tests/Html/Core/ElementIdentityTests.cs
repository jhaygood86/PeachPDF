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
}
