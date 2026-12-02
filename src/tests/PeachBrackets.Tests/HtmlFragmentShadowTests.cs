using PeachBrackets.Building;

namespace PeachBrackets.Tests;

/// <summary>An HTML fragment a document builder splices in: a shadow tree in it is flattened with the rest, and only the slots no shadow tree owns are holes for the caller.</summary>
public class HtmlFragmentShadowTests
{
    // The fragment is a shadow tree of the block that hosts it, which becomes the block's children when the page is loaded.
    private static async Task<DeclarativePage> NewPageAsync()
    {
        var context = await TestDocument.NewContextAsync();
        return new DocumentBuildContext(context).CreatePage();
    }

    private static IEnumerable<string?> Texts(DocumentNode node)
    {
        yield return node.Text;
        foreach (var child in node.Children)
        {
            foreach (var text in Texts(child))
                yield return text;
        }
    }

    [Fact]
    public async Task AFragmentWithNoShadowTree_IsSplicedAsItIs()
    {
        var page = await NewPageAsync();

        var block = page.Root.AppendHtmlFragment("<p id=\"a\">plain</p>");
        await HtmlDocument.CreateAsync(page);

        Assert.Contains("plain", Texts(block));
    }

    [Fact]
    public async Task AShadowTreeInAFragment_ShowsItsOwnContent_AndASlotItOwnsIsNotAHoleForTheCaller()
    {
        var page = await NewPageAsync();
        var holes = new List<string>();

        var block = page.Root.AppendHtmlFragment(
            "<div><template shadowrootmode=\"open\"><style>p { color: red }</style><slot name=\"n\"></slot><p>inside</p></template><b slot=\"n\">given</b><i>not shown</i></div><slot name=\"hole\">fallback</slot>",
            styleSheet: null,
            fillSlot: (slot, into) =>
            {
                holes.Add(slot.Name);
                into.AppendText("filled");
                return true;
            });

        await HtmlDocument.CreateAsync(page);

        var texts = Texts(block).ToList();
        Assert.Equal(["hole"], holes);
        Assert.Contains("inside", texts);
        Assert.Contains("given", texts);
        Assert.Contains("filled", texts);
        Assert.DoesNotContain("fallback", texts);
        Assert.DoesNotContain("not shown", texts);
    }
}
