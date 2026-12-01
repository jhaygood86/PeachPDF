using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html.Parse;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// The cascade's writing phases run on a <see cref="PeachBrackets.Html.Dom.StyleBuilder"/>, which holds the style of an element and no box. In the check mode every element's style is made
    /// again that way and compared, property by property, with the one its box got (a difference throws), so these pages are a comparison of the two; the expectations say
    /// that the comparison happened.
    /// </summary>
    public class StyleBuilderCascadeTests
    {
        private static async Task<DomParser.SharedStyleCheck> CheckAsync(string html)
        {
            var check = new DomParser.SharedStyleCheck();
            DomParser.VerifySharedStyles.Value = check;
            try
            {
                await LayoutHarness.LayoutAsync(html);
                return check;
            }
            finally
            {
                DomParser.VerifySharedStyles.Value = null;
            }
        }

        [Fact]
        public async Task InheritedValuesDeclarationsAndVariables_AreTheSameOnABuilder()
        {
            var check = await CheckAsync(LayoutHarness.Wrap(
                "<style>:root { --gap: 4pt; --c: #336699 } .a { color: var(--c); margin: var(--gap) 1em; font: bold 14pt/1.5 serif }" +
                " .b { font-size: 120%; line-height: 2; border: 1px solid currentcolor; background: color-mix(in srgb, currentcolor, white) } p::before { content: 'x' }</style>" +
                "<div class=a style='padding: 2em'><p class=b>text <span style='font-weight: bolder'>more</span> <em>and</em></p><ul><li>one<li>two</ul></div>"));

            Assert.True(check.VerifiedBuilders > 5, $"{check.VerifiedBuilders} elements were checked on a builder");
        }

        [Fact]
        public async Task LegacyAttributesAndQuirksRules_AreTheSameOnABuilder()
        {
            var check = await CheckAsync(
                "<table border=1 cellpadding=3 align=center><tr><th>h<td bgcolor=#eee align=right width=40>c</table><center><table><tr><td><font size=5 color=red face=serif>big</font></table></center>" +
                "<img src=x.png align=left width=10 height=10><hr align=left size=3><br clear=all><ol type=a><li>x</ol>");

            Assert.True(check.VerifiedBuilders > 5, $"{check.VerifiedBuilders} elements were checked on a builder");
        }
    }
}
