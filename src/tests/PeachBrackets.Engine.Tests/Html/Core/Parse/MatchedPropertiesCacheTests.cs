using PeachBrackets.Css;
using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// An element takes the style another element was given when the same rules matched it, whatever its place in the document
    /// (<see cref="MatchedPropertiesCache"/>). The check mode applies the declarations on every hit anyway and throws if the style differs, so
    /// rendering a document in it is a comparison of the cached style with the real one; the expectations here say where a hit must and must not happen.
    /// </summary>
    public class MatchedPropertiesCacheTests
    {
        private static async Task<(DomParser.SharedStyleCheck Check, CssBox Root)> RenderVerifiedAsync(string body)
        {
            var check = new DomParser.SharedStyleCheck();
            DomParser.VerifySharedStyles.Value = check;
            try
            {
                var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(body));
                return (check, root);
            }
            finally
            {
                DomParser.VerifySharedStyles.Value = null;
            }
        }

        private static List<string> Snapshot(CssBox root) =>
            LayoutHarness.Descendants(root)
                .Select(box => (box.HtmlTag?.Name ?? "-") + ":" + string.Join(";", CssUtils.SnapshotProperties(box).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value))
                               + "|" + string.Join(";", (CssUtils.SnapshotCustomProperties(box) ?? []).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)))
                .ToList();

        [Fact]
        public async Task ElementsUnderDifferentParents_TakeTheStyleOfAnEarlierOneWithTheSameRules()
        {
            var body = "<style>.a { color: red } p { margin: 0 }</style>"
                + string.Concat(Enumerable.Range(0, 6).Select(i => $"<div><p class='a'>{i}</p></div>"));

            var (check, _) = await RenderVerifiedAsync(body);

            Assert.True(check.VerifiedMatched >= 5, $"expected the later paragraphs to hit, got {check.VerifiedMatched}");
        }

        [Fact]
        public async Task ElementsASiblingSharingRuleSetCouldNotTellApart_StillShareWhenTheSameRulesMatched()
        {
            // :nth-child makes sibling sharing give up; the matched rules decide here, so two odd items under different lists still share.
            var body = "<style>li:nth-child(odd) { color: red } li { margin: 0 }</style>"
                + "<ul><li>1</li><li>2</li><li>3</li></ul><ul><li>1</li><li>2</li><li>3</li></ul><ul><li>1</li><li>2</li><li>3</li></ul>";

            var (check, _) = await RenderVerifiedAsync(body);

            Assert.True(check.VerifiedMatched > 0);
        }

        [Fact]
        public async Task ElementsWithDifferentRulesMatched_DoNotShare()
        {
            var body = "<style>.a { color: red } .b { color: blue }</style><div><p class='a'>1</p></div><div><p class='b'>2</p></div>";

            var (check, root) = await RenderVerifiedAsync(body);

            var paragraphs = LayoutHarness.Descendants(root).Where(b => b.HtmlTag?.Name == "p").ToList();
            Assert.Equal(2, paragraphs.Count);
            Assert.NotEqual(paragraphs[0].Color, paragraphs[1].Color);
            Assert.DoesNotContain("p", check.MatchedTags);
        }

        [Theory]
        [InlineData("<div><p style='color: red'>1</p></div><div><p style='color: red'>2</p></div><div><p style='color: red'>3</p></div>")]
        [InlineData("<table><tr><td>a</td><td>a</td></tr></table><table><tr><td>a</td><td>a</td></tr></table>")]
        [InlineData("<style>:root { --c: red } p { color: var(--c) }</style><div style='--x: 1'><p>1</p></div><div style='--x: 1'><p>2</p></div>")]
        [InlineData("<style>li { margin-left: calc(sibling-index() * 4pt); width: calc(sibling-count() * 3pt) }</style><ul><li>1</li><li>2</li><li>3</li></ul><ul><li>1</li><li>2</li><li>3</li></ul>")]
        public async Task AnElementWhoseStyleHasMoreToItThanTheKey_NeverTakesOneFromTheCache(string body)
        {
            var (check, _) = await RenderVerifiedAsync(body);

            // Wrappers of the same kind (a div, a tr) may well hit; the element the test is about must not.
            Assert.DoesNotContain("p", check.MatchedTags);
            Assert.DoesNotContain("td", check.MatchedTags);
            Assert.DoesNotContain("table", check.MatchedTags);
            Assert.DoesNotContain("li", check.MatchedTags);
        }

        [Theory]
        [MemberData(nameof(SiblingStyleSharingTests.Documents), MemberType = typeof(SiblingStyleSharingTests))]
        public async Task EveryDocumentOfTheSiblingSharingCorpus_AgreesWithTheCascade(string name, string body)
        {
            var (check, _) = await RenderVerifiedAsync(body);

            Assert.True(check.VerifiedMatched >= 0, name);
        }

        [Theory]
        [MemberData(nameof(SiblingStyleSharingTests.Documents), MemberType = typeof(SiblingStyleSharingTests))]
        public async Task RenderingWithTheCacheOnAndOff_GivesTheSameStyles(string name, string body)
        {
            var (withCache, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(body));
            var on = Snapshot(withCache);

            DomParser.DisableMatchedPropertiesCache.Value = true;
            try
            {
                var (withoutCache, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(body));
                Assert.Equal(Snapshot(withoutCache), on);
            }
            finally
            {
                DomParser.DisableMatchedPropertiesCache.Value = false;
            }

            Assert.NotEmpty(on);
            Assert.NotNull(name);
        }

        [Fact]
        public async Task ARuleWhoseAncestorsCannotMatch_MakesNoGeneratedBox_OnTheElementItsSubjectWouldMatch()
        {
            // `.nose div:hover ::before` is `.nose div:hover *::before`: the universal subject matches every element, and matching a pseudo-element subject
            // makes the box. Checked in the order subject first, then ancestors, it left an empty generated box on every element the rule then rejected for
            // lacking a .nose above it (Acid2 got thirteen in its <head>). The ancestor filter turns the rule away before its subject is asked.
            // Verify mode also runs the string-keyed gather, which asks the subject first and makes those boxes, so there is nothing to pin.
            if (CssData.VerifyIndexedRuleSet) return;

            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                "<style>.nose div:hover ::before { color: red } p::before { content: 'x' }</style><p id='p'>text</p><div id='d'>div</div><span id='s'>span</span>"));

            var generated = LayoutHarness.Descendants(root).Where(b => b.IsPseudoElement).ToList();

            // Only the one a rule really applies to: p::before.
            Assert.Single(generated);
            Assert.Equal("p", generated[0].ParentBox?.HtmlTag?.Name);
        }

        [Fact]
        public void TheCache_CountsHitsAndMisses_AndMatchesOnEveryPartOfTheKey()
        {
            var cache = new MatchedPropertiesCache();
            var tag = new HtmlTag("p", false, new Dictionary<string, string> { ["class"] = "a" });
            var before = ComputedStyle.Default;
            var result = ComputedStyle.Default;
            List<IStyleRule> ua = [];
            List<CssData.LayeredStyleRule> author = [];

            var hash = MatchedPropertiesCache.HashOf(tag, typeof(CssBox), before, false, ua, author);
            Assert.Null(cache.Find(hash, tag, typeof(CssBox), before, false, ua, author));
            Assert.NotNull(cache.Add(hash, tag, typeof(CssBox), before, false, ua, author, result, true, null));

            var sameTagAgain = new HtmlTag("p", false, new Dictionary<string, string> { ["class"] = "a" });
            Assert.NotNull(cache.Find(hash, sameTagAgain, typeof(CssBox), before, false, ua, author));

            var otherAttributes = new HtmlTag("p", false, new Dictionary<string, string> { ["class"] = "a", ["title"] = "t" });
            Assert.Null(cache.Find(hash, otherAttributes, typeof(CssBox), before, false, ua, author));
            Assert.Null(cache.Find(hash, tag, typeof(CssBoxImage), before, false, ua, author));
            Assert.Null(cache.Find(hash, tag, typeof(CssBox), before, true, ua, author));

            Assert.Equal(1, cache.Hits);
            Assert.Equal(4, cache.Misses);
            Assert.Equal(1, cache.Count);
        }

        [Fact]
        public void TheCache_StopsTakingEntriesWhenFull()
        {
            var cache = new MatchedPropertiesCache();
            var tag = new HtmlTag("p", false);
            List<IStyleRule> ua = [];
            List<CssData.LayeredStyleRule> author = [];

            for (var i = 0; i < MatchedPropertiesCache.Capacity; i++)
                Assert.NotNull(cache.Add(i, tag, typeof(CssBox), ComputedStyle.Default, false, ua, author, ComputedStyle.Default, null, null));

            Assert.Null(cache.Add(-1, tag, typeof(CssBox), ComputedStyle.Default, false, ua, author, ComputedStyle.Default, null, null));
            Assert.Equal(MatchedPropertiesCache.Capacity, cache.Count);
        }
    }
}
