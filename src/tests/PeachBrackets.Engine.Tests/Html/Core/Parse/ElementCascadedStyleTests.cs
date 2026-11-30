using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using Xunit;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse;

public class ElementCascadedStyleTests
{
    private static IEnumerable<CssBox> All(CssBox box)
    {
        yield return box;
        foreach (var child in box.Boxes)
        {
            foreach (var inner in All(child))
                yield return inner;
        }
    }

    private static CssBox ById(CssBox root, string id) => All(root).First(b => b.HtmlTag?.TryGetAttribute("id") == id);

    // A property of a style as the box would read it: the box takes the style on for a moment.
    private static string? ValueIn(CssBox box, ComputedStyle style, string property)
    {
        var own = box.ComputedStyle;
        box.AdoptComputedStyle(style);
        try
        {
            return CssUtils.GetPropertyValue(box, property);
        }
        finally
        {
            box.AdoptComputedStyle(own);
        }
    }

    [Fact]
    public async Task APlainBlockHasTheStyleItsBoxHas()
    {
        var (root, _) = await LayoutHarness.LayoutAsync("<html><body><div id=a style='width:40px;color:rgb(1,2,3)'>x</div></body></html>");
        var box = ById(root, "a");
        var element = box.HtmlTag!.Node!;

        Assert.NotNull(element.CascadedStyle);
        foreach (var name in new[] { "display", "position", "float", "width", "color", "margin-top" })
            Assert.Equal(CssUtils.GetPropertyValue(box, name), ValueIn(box, element.CascadedStyle!, name));
    }

    [Fact]
    public async Task APositionedBoxIsBlockifiedOnTheBoxAndNotOnTheElement()
    {
        var (root, _) = await LayoutHarness.LayoutAsync("<html><body><div><span id=a style='position:absolute;float:left'>x</span></div></body></html>");
        var box = ById(root, "a");
        var element = box.HtmlTag!.Node!;

        Assert.Equal("inline", ValueIn(box, element.CascadedStyle!, "display"));
        Assert.Equal("left", ValueIn(box, element.CascadedStyle!, "float"));
        Assert.Equal("block", CssUtils.GetPropertyValue(box, "display"));
        Assert.Equal("none", CssUtils.GetPropertyValue(box, "float"));
    }

    [Fact]
    public async Task AnItemOfAFlexContainerIsBlockifiedOnTheBoxAndNotOnTheElement()
    {
        var (root, _) = await LayoutHarness.LayoutAsync("<html><body><div style='display:flex'><span id=a>x</span></div></body></html>");
        var box = ById(root, "a");

        Assert.Equal("inline", ValueIn(box, box.HtmlTag!.Node!.CascadedStyle!, "display"));
        Assert.Equal("block", CssUtils.GetPropertyValue(box, "display"));
    }

    [Fact]
    public async Task ElementsThatShareAStyleEachHaveTheirStyleOnTheElement()
    {
        var (root, _) = await LayoutHarness.LayoutAsync("<html><body><ul><li id=a>1</li><li id=b>2</li><li id=c>3</li></ul><p id=p1>x</p><p id=p2>y</p></body></html>");

        foreach (var id in new[] { "a", "b", "c", "p1", "p2" })
        {
            var box = ById(root, id);
            Assert.NotNull(box.HtmlTag!.Node!.CascadedStyle);
            Assert.Equal(CssUtils.GetPropertyValue(box, "display"), ValueIn(box, box.HtmlTag.Node.CascadedStyle!, "display"));
        }
    }

    [Fact]
    public async Task APseudoElementHasItsStyleOnItsElementByName()
    {
        var (root, _) = await LayoutHarness.LayoutAsync("<html><head><style>#a::before{content:'x';color:rgb(9,9,9)} #a::after{content:'y'}</style></head><body><p id=a>t</p></body></html>");
        var element = ById(root, "a").HtmlTag!.Node!;

        Assert.NotNull(element.PseudoCascadedStyles);
        Assert.True(element.PseudoCascadedStyles!.ContainsKey("before"));
        Assert.True(element.PseudoCascadedStyles.ContainsKey("after"));
        var before = All(root).First(b => b.IsBeforePseudoElement);
        Assert.Equal(CssUtils.GetPropertyValue(before, "color"), ValueIn(before, element.PseudoCascadedStyles["before"], "color"));
    }
}
