using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using System.Text;

namespace PeachBrackets.Engine.Tests.CSS;

/// <summary>
/// The indexed rule set must find exactly the rules the string-keyed index finds, for every element, whatever the selector shape. The old
/// gather stays in the engine as the oracle for these tests until the indexed one has replaced it.
/// </summary>
public class IndexedRuleSetEquivalenceTests
{
    private static readonly string[] Tags = ["div", "span", "p", "ul", "li", "a", "section", "em"];
    private static readonly string[] Classes = ["a", "b", "c", "d", "Wide"];

    private static async Task<(CssData Data, MediaQueryContext Media, List<CssBox> Elements)> LoadAsync(string css, string body)
    {
        var (root, container) = await LayoutHarness.LayoutAsync($"<html><head><style>{css}</style></head><body>{body}</body></html>");
        var elements = LayoutHarness.Descendants(root).Where(b => b.HtmlTag is not null).ToList();
        return (container.CssData!, MediaQueryContext.FromContainer(container, null), elements);
    }

    private static HashSet<int> Orders(IEnumerable<CssData.IndexedRule> rules) => rules.Select(r => r.DocumentOrder).ToHashSet();

    private static ulong AncestorMaskOf(ICssDomNode node)
    {
        var filterCounters = new byte[AncestorBloomFilter.CounterCount];
        var filter = new AncestorBloomFilter(filterCounters);
        for (var ancestor = node.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            filter.Add(IdentHash.Salted(ancestor.TagHash, IdentHash.TagSalt));
            filter.Add(IdentHash.Salted(ancestor.IdHash, IdentHash.IdSalt));
            foreach (var c in ancestor.ClassHashes) filter.Add(IdentHash.Salted(c, IdentHash.ClassSalt));
        }

        return filter.Mask;
    }

    private static void AssertSameRules(CssData data, MediaQueryContext media, IEnumerable<CssBox> elements, string label)
    {
        foreach (var box in elements)
        {
            ICssDomNode node = box;
            foreach (bool? ua in new bool?[] { null, true, false })
            {
                var old = Orders(data.GatherMatchedRulesLegacy(media, node, ua, firstLineOnly: false));
                var indexed = Orders(data.GatherMatchedRulesIndexed(media, node, ua, firstLineOnly: false));
                Assert.True(old.SetEquals(indexed), $"{label}: <{node.TagName} id={node.GetAttribute("id")} class={node.GetAttribute("class")}> ua={ua}: old [{string.Join(",", old.Order())}] vs indexed [{string.Join(",", indexed.Order())}]");

                // The ancestor filter must never drop a rule that matches.
                var filtered = Orders(data.GatherMatchedRulesIndexed(media, node, ua, firstLineOnly: false, ancestorMask: AncestorMaskOf(node)));
                Assert.True(old.SetEquals(filtered), $"{label}: with the ancestor filter, <{node.TagName}> ua={ua}: old [{string.Join(",", old.Order())}] vs filtered [{string.Join(",", filtered.Order())}]");
            }
        }
    }

    [Theory]
    [InlineData("#t { color: red }", "<div id='t'>x</div><div id='T'>y</div>")]
    [InlineData(".a.b { color: red }", "<div class='a b'>x</div><div class='a'>y</div>")]
    [InlineData("div, .foo, #bar { color: red }", "<div class='foo'>x</div><p id='bar'>y</p><span>z</span>")]
    [InlineData("div > p span { color: red }", "<div><p><b><span>x</span></b></p></div><p><span>y</span></p>")]
    [InlineData("h1 + p, h1 ~ em { color: red }", "<h1>t</h1><p>a</p><em>b</em><p>c</p>")]
    [InlineData("[data-x] { color: red } a[href^='http'] { color: blue } [lang|=en] { color: green }", "<a href='http://x' data-x='1'>l</a><p lang='en-US'>t</p>")]
    [InlineData("li:first-child, li:nth-child(2n) { color: red } p:not(.a) { color: blue } :is(em, b) i { color: green }", "<ul><li>1</li><li>2</li><li>3</li></ul><p class='a'>x</p><p>y</p><em><i>z</i></em>")]
    [InlineData("section:has(> p.a) { color: red } * { margin: 0 }", "<section><p class='a'>x</p></section><section><p>y</p></section>")]
    [InlineData("@media print { .m { color: red } } @layer base { div { color: blue } } @layer over { div.m { color: green } }", "<div class='m'>x</div>")]
    [InlineData(".Wide { color: red }", "<div class='wide'>x</div><div class='Wide'>y</div>")]
    public async Task HandWrittenCases_FindTheSameRules(string css, string body)
    {
        var (data, media, elements) = await LoadAsync(css, body);
        AssertSameRules(data, media, elements, css);
    }

    [Fact]
    public async Task EveryRuleSitsInExactlyOneBucket_PerAlternative()
    {
        var (data, _, _) = await LoadAsync("a, .b, #c, [d], * , p > span { color: red }", "<p>x</p>");
        var set = data.IndexedRuleSet;

        var total = set.UniversalRules.Count + set.IdRules.Values.Sum(l => l.Count) + set.ClassRules.Values.Sum(l => l.Count)
                    + set.TagRules.Values.Sum(l => l.Count) + set.AttributeRules.Values.Sum(l => l.Count);
        Assert.Equal(set.Count, total);

        var ids = set.UniversalRules.Concat(set.IdRules.Values.SelectMany(l => l)).Concat(set.ClassRules.Values.SelectMany(l => l))
            .Concat(set.TagRules.Values.SelectMany(l => l)).Concat(set.AttributeRules.Values.SelectMany(l => l)).Select(r => r.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public async Task BucketPriority_IsIdThenClassThenTagThenAttribute()
    {
        var (data, _, _) = await LoadAsync("p.k#i[x] { color: red } p.k[x] { color: red } p[x] { color: red } [x] { color: red } p { color: red }", "<p>x</p>");
        var set = data.IndexedRuleSet;

        bool InBucket(Dictionary<uint, List<CssData.RuleData>> bucket, string text) =>
            bucket.Values.SelectMany(l => l).Any(r => r.Alternative.Text == text);

        Assert.True(InBucket(set.IdRules, "p.k#i[x]"));
        Assert.True(InBucket(set.ClassRules, "p.k[x]"));
        Assert.True(InBucket(set.TagRules, "p[x]"));
        Assert.True(InBucket(set.TagRules, "p"));
        Assert.True(InBucket(set.AttributeRules, "[x]"));
    }

    [Fact]
    public async Task AListRuleBecomesOneEntryPerAlternative_ThatAppliesOnce()
    {
        var (data, media, elements) = await LoadAsync("div, .foo { color: red }", "<div class='foo'>x</div>");
        var div = elements.First(b => b.HtmlTag!.Name == "div" && b.HtmlTag.Attributes!.ContainsKey("class"));

        var matched = data.GatherMatchedRulesIndexed(media, div, userAgentOnly: false, firstLineOnly: false);
        Assert.Single(matched, r => r.Rule.Selector is PeachBrackets.Css.ListSelector);

        var entries = data.IndexedRuleSet.TagRules.Values.Concat(data.IndexedRuleSet.ClassRules.Values).SelectMany(l => l)
            .Where(r => !r.Indexed.IsUserAgent && r.Indexed.Rule.Selector is PeachBrackets.Css.ListSelector).ToList();
        Assert.Equal(2, entries.Count);
        Assert.Single(entries.Select(r => r.Indexed.DocumentOrder).Distinct());
    }

    [Fact]
    public async Task GeneratedDocumentsAndSelectors_FindTheSameRules()
    {
        var rng = new Random(20260129);

        for (var round = 0; round < 25; round++)
        {
            var css = new StringBuilder();
            for (var i = 0; i < 40; i++) css.Append(RandomSelector(rng)).Append(" { color: red }\n");

            var body = new StringBuilder();
            RandomTree(rng, body, depth: 0);

            var (data, media, elements) = await LoadAsync(css.ToString(), body.ToString());
            AssertSameRules(data, media, elements, $"round {round}\n{css}\n{body}");
        }
    }

    private static string Pick(Random rng, string[] values) => values[rng.Next(values.Length)];

    private static string RandomCompound(Random rng)
    {
        var sb = new StringBuilder();
        var kind = rng.Next(7);
        if (kind is 0 or 1 or 2) sb.Append(Pick(rng, Tags));
        if (kind is 1 or 3 or 4) sb.Append('.').Append(Pick(rng, Classes));
        if (kind == 4) sb.Append('.').Append(Pick(rng, Classes));
        if (kind == 5) sb.Append("#i").Append(rng.Next(4));
        if (kind == 6) sb.Append('[').Append(Pick(rng, ["data-x", "href", "lang", "title"])).Append(']');
        if (sb.Length == 0) sb.Append('*');

        switch (rng.Next(12))
        {
            case 0: sb.Append(":first-child"); break;
            case 1: sb.Append(":nth-child(2n+1)"); break;
            case 2: sb.Append(":not(.").Append(Pick(rng, Classes)).Append(')'); break;
            case 3: sb.Append(":is(").Append(Pick(rng, Tags)).Append(", .").Append(Pick(rng, Classes)).Append(')'); break;
            case 4: sb.Append(":empty"); break;
        }

        return sb.ToString();
    }

    private static string RandomSelector(Random rng)
    {
        string One()
        {
            var sb = new StringBuilder(RandomCompound(rng));
            for (var n = rng.Next(4); n > 0; n--)
                sb.Insert(0, RandomCompound(rng) + Pick(rng, [" ", " > ", " + ", " ~ ", " "]));
            return sb.ToString();
        }

        var list = One();
        if (rng.Next(5) == 0) list += ", " + One();
        return list;
    }

    private static void RandomTree(Random rng, StringBuilder sb, int depth)
    {
        var count = rng.Next(1, depth == 0 ? 6 : 4);
        for (var i = 0; i < count; i++)
        {
            var tag = Pick(rng, Tags);
            sb.Append('<').Append(tag);
            if (rng.Next(2) == 0) sb.Append(" class='").Append(Pick(rng, Classes)).Append(rng.Next(3) == 0 ? " " + Pick(rng, Classes) : "").Append('\'');
            if (rng.Next(6) == 0) sb.Append(" id='i").Append(rng.Next(4)).Append('\'');
            if (rng.Next(6) == 0) sb.Append(" data-x='1'");
            if (rng.Next(8) == 0) sb.Append(" lang='en'");
            sb.Append('>');
            if (depth < 4 && rng.Next(3) != 0) RandomTree(rng, sb, depth + 1);
            else sb.Append("t");
            sb.Append("</").Append(tag).Append('>');
        }
    }
}
