using System.Linq;
using System.Threading.Tasks;
using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html.Utils;
using Xunit;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse;

/// <summary>The <c>::marker</c> of a <c>::before</c> that is a list item: a pseudo-element of a pseudo-element, which is matched as one of the pseudo-element it hangs on.</summary>
public class NestedPseudoElementTests
{
    [Fact]
    public async Task TheMarkerOfABeforeBox_IsStyledByTheRulesThatNameMarkersAndReachItsAncestors()
    {
        const string html = "<html><head><style>p::before{content:'x';display:list-item;color:red;font-size:20pt} ::marker{color:blue;font-size:5pt} p::marker{color:green} *::marker{letter-spacing:3pt} body ::marker{word-spacing:2pt}</style></head><body><p>a</p></body></html>";
        var (root, _) = await LayoutHarness.LayoutAsync(html);

        var marker = LayoutHarness.Descendants(root).Single(box => box.IsMarkerPseudoElement && box.ParentBox!.IsBeforePseudoElement);

        // It is the marker of the ::before, not of the p: `p::marker` and `*::marker` do not reach it, `::marker` and `body ::marker` do.
        Assert.NotNull(marker.PseudoSource);
        Assert.NotNull(marker.PseudoSource!.Via);
        Assert.Equal("rgb(0, 0, 255)", marker.Color);
        Assert.Equal("5pt", CssUtils.GetPropertyValue(marker, "font-size"));
        Assert.Equal("normal", CssUtils.GetPropertyValue(marker, "letter-spacing"));
        Assert.Equal("2pt", CssUtils.GetPropertyValue(marker, "word-spacing"));
    }

    [Fact]
    public async Task TheMarkerOfABeforeBox_InheritsFromTheBefore()
    {
        var (root, _) = await LayoutHarness.LayoutAsync("<html><body><style>p::before{content:'x';display:list-item;color:red;letter-spacing:4pt}</style><p>a</p></body></html>");

        var marker = LayoutHarness.Descendants(root).Single(box => box.IsMarkerPseudoElement && box.ParentBox!.IsBeforePseudoElement);

        Assert.Equal("4pt", CssUtils.GetPropertyValue(marker, "letter-spacing"));
    }
}
