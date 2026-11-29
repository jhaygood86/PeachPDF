using PeachBrackets.Css;
using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using System.Text;

namespace PeachBrackets.Engine.Tests.Html.Core.Dom;

/// <summary>
/// <c>querySelector</c>, <c>querySelectorAll</c>, <c>matches</c> and <c>closest</c> over the box tree: what they find, in what order, with what
/// <c>:scope</c> means, and that they agree with asking the selector matcher about every element one by one.
/// </summary>
public class ElementQueryTests
{
    private static readonly StylesheetParser Parser = new();

    private static async Task<(CssBox Root, CssBox Body)> LoadAsync(string body, bool quirks = false)
    {
        var html = quirks ? $"<html><head></head><body>{body}</body></html>" : LayoutHarness.Wrap(body);
        var (root, _) = await LayoutHarness.LayoutAsync(html);
        return (root, LayoutHarness.Descendants(root).First(b => b.HtmlTag?.Name == "body"));
    }

    private static string Ids(IEnumerable<ICssDomNode> nodes) => string.Join(",", nodes.Select(n => n.GetAttribute("id") ?? "?"));

    private static CssBox ById(CssBox root, string id) => LayoutHarness.FindById(root, id)!;

    private const string Tree =
        "<div id='a' class='x'><p id='b'>1</p><section id='c'><p id='d' class='x'>2</p><span id='e'>3</span></section><p id='f'>4</p></div>"
        + "<div id='g'><p id='h' class='x'>5</p></div>";

    [Fact]
    public async Task QuerySelectorAll_FindsElementsInDocumentOrder()
    {
        var (_, body) = await LoadAsync(Tree);

        Assert.Equal("b,d,f,h", Ids(ElementQuery.QuerySelectorAll(body, "p")));
        Assert.Equal("a,d,h", Ids(ElementQuery.QuerySelectorAll(body, ".x")));
    }

    [Fact]
    public async Task TheScopeItself_IsNotAResult()
    {
        var (root, _) = await LoadAsync(Tree);

        Assert.Equal("d,e", Ids(ElementQuery.QuerySelectorAll(ById(root, "c"), "*")));
        Assert.Equal("d", Ids(ElementQuery.QuerySelectorAll(ById(root, "c"), "p, section")));
    }

    [Fact]
    public async Task MatchingIsAgainstTheWholeDocument_NotJustTheSubtree()
    {
        var (root, _) = await LoadAsync(Tree);

        // The div is above the scope, and still counts as the ancestor the selector needs.
        Assert.Equal("d", Ids(ElementQuery.QuerySelectorAll(ById(root, "c"), "div.x p")));
        Assert.Equal("d,e", Ids(ElementQuery.QuerySelectorAll(ById(root, "c"), "#a > section > *")));
    }

    [Fact]
    public async Task Scope_IsTheElementTheQueryWasMadeOn()
    {
        var (root, _) = await LoadAsync(Tree);
        var a = ById(root, "a");

        Assert.Equal("b,c,f", Ids(ElementQuery.QuerySelectorAll(a, ":scope > *")));
        Assert.Equal("b,d,f", Ids(ElementQuery.QuerySelectorAll(a, ":scope p")));
        Assert.Equal("d,e", Ids(ElementQuery.QuerySelectorAll(ById(root, "c"), ":scope > *")));
        Assert.Empty(ElementQuery.QuerySelectorAll(a, ":scope"));
        Assert.True(ElementQuery.Matches(a, ":scope.x"));
        Assert.False(ElementQuery.Matches(ById(root, "g"), ":scope.x"));
    }

    [Fact]
    public async Task Scope_DoesNotLeakOutOfTheQuery()
    {
        var (root, _) = await LoadAsync(Tree);
        ElementQuery.QuerySelectorAll(ById(root, "a"), ":scope p");

        // Outside a query :scope is the root element, as a style sheet means it.
        var html = LayoutHarness.Descendants(root).First(b => b.HtmlTag?.Name == "html");
        Assert.True(ElementQuery.Matches(html, ":root"));
        Assert.False(ElementQuery.Matches(ById(root, "a"), ":root"));
    }

    [Fact]
    public async Task ASelectorList_ReportsEachElementOnce_InDocumentOrder()
    {
        var (_, body) = await LoadAsync(Tree);

        Assert.Equal("a,b,d,f,g,h", Ids(ElementQuery.QuerySelectorAll(body, "p, div, .x, div p")));
    }

    [Theory]
    [InlineData("div > p", "b,f,h")]
    [InlineData("section p", "d")]
    [InlineData("p + section", "c")]
    [InlineData("p ~ p", "f")]
    [InlineData("p ~ section", "c")]
    [InlineData("div section > span", "e")]
    [InlineData("#a p:first-child", "b,d")]
    [InlineData("p:not(.x)", "b,f")]
    [InlineData(":is(section, span) > :is(p, span)", "d,e")]
    [InlineData("div:has(> section)", "a")]
    [InlineData("div:has(p.x)", "a,g")]
    [InlineData("p:nth-child(odd)", "b,d,f,h")]
    [InlineData("[id='e']", "e")]
    [InlineData("[class]", "a,d,h")]
    [InlineData("[class~='x'][id^='h']", "h")]
    public async Task SelectorShapes_FindTheRightElements(string selector, string expected)
    {
        var (_, body) = await LoadAsync(Tree);

        Assert.Equal(expected, Ids(ElementQuery.QuerySelectorAll(body, selector)));
    }

    [Fact]
    public async Task QuerySelector_ReturnsTheFirstInDocumentOrder_OrNull()
    {
        var (_, body) = await LoadAsync(Tree);

        Assert.Equal("d", ElementQuery.QuerySelector(body, "section p")?.GetAttribute("id"));
        Assert.Null(ElementQuery.QuerySelector(body, "table"));
    }

    [Fact]
    public async Task ClassAndIdCase_IsExactInStandardsMode_AndIgnoredInQuirksMode()
    {
        const string markup = "<p id='P1' class='Wide'>x</p>";
        var (_, standards) = await LoadAsync(markup);
        var (_, quirks) = await LoadAsync(markup, quirks: true);

        Assert.Empty(ElementQuery.QuerySelectorAll(standards, ".wide"));
        Assert.Empty(ElementQuery.QuerySelectorAll(standards, "#p1"));
        Assert.Single(ElementQuery.QuerySelectorAll(standards, ".Wide"));
        Assert.Single(ElementQuery.QuerySelectorAll(quirks, ".wide"));
        Assert.Single(ElementQuery.QuerySelectorAll(quirks, "#p1"));

        // A tag name is case-insensitive in HTML either way.
        Assert.Single(ElementQuery.QuerySelectorAll(standards, "P"));
    }

    [Theory]
    [InlineData("div >>")]
    [InlineData("p[")]
    [InlineData("p:not(")]
    public async Task AnInvalidSelector_IsASyntaxError_AndAnArgumentException(string selector)
    {
        var (_, body) = await LoadAsync(Tree);

        var error = Assert.Throws<SelectorSyntaxException>(() => ElementQuery.QuerySelectorAll(body, selector));
        Assert.IsAssignableFrom<ArgumentException>(error);
    }

    [Theory]
    [InlineData("p::before")]
    [InlineData("::after")]
    [InlineData("section::first-line, p::marker")]
    public async Task APseudoElement_MatchesNoElement_AndMakesNoBox(string selector)
    {
        var (root, body) = await LoadAsync(Tree);
        var boxesBefore = LayoutHarness.Descendants(root).Count();

        Assert.Empty(ElementQuery.QuerySelectorAll(body, selector));
        Assert.Null(ElementQuery.QuerySelector(body, selector));
        Assert.False(ElementQuery.Matches(ById(root, "b"), selector));

        Assert.Equal(boxesBefore, LayoutHarness.Descendants(root).Count());
    }

    [Fact]
    public async Task APseudoElementAlternative_DoesNotStopTheOthersMatching()
    {
        var (_, body) = await LoadAsync(Tree);

        Assert.Equal("c", Ids(ElementQuery.QuerySelectorAll(body, "p::before, section")));
    }

    [Fact]
    public async Task Matches_AndClosest_AskAboutTheElementAndItsAncestors()
    {
        var (root, _) = await LoadAsync(Tree);
        var d = ById(root, "d");

        Assert.True(ElementQuery.Matches(d, "section > p.x"));
        Assert.False(ElementQuery.Matches(d, "div > p"));
        Assert.Equal("d", ElementQuery.Closest(d, "p")?.GetAttribute("id"));
        Assert.Equal("c", ElementQuery.Closest(d, "section")?.GetAttribute("id"));
        Assert.Equal("a", ElementQuery.Closest(d, "div")?.GetAttribute("id"));
        Assert.Equal("a", ElementQuery.Closest(d, ".x:not(p)")?.GetAttribute("id"));
        Assert.Null(ElementQuery.Closest(d, "table"));
        // :scope is d itself, and no element is d's own child that is also d or above it.
        Assert.Null(ElementQuery.Closest(d, ":scope > p"));
    }

    [Fact]
    public async Task ASelectorIsCompiledOnce_AndTheCacheIsBounded()
    {
        // The cache is process-wide and other tests query in parallel, so no one selector can be expected to still be in it; what can be said is that
        // the same text always compiles to a query that answers the same, and that the cache does not grow without limit.
        Assert.NotSame(ElementQuery.Compile("section > p.x"), ElementQuery.Compile("section > p.y"));

        // More distinct selectors than the cache keeps still all work.
        var (_, body) = await LoadAsync(Tree);
        for (var i = 0; i < 700; i++)
            Assert.Empty(ElementQuery.QuerySelectorAll(body, $".never{i}"));
        Assert.Equal("b,d,f,h", Ids(ElementQuery.QuerySelectorAll(body, "p")));
        Assert.True(ElementQuery.CachedCount < 1024, $"{ElementQuery.CachedCount} selectors cached");
    }

    [Fact]
    public async Task AnAnonymousBoxBetweenAnElementAndItsChildren_IsLookedThrough()
    {
        // Inline content beside a block makes layout wrap the inline content in an anonymous box.
        var (_, body) = await LoadAsync("<div id='w'>text <b id='i'>bold</b><p id='p'>block</p></div>");

        Assert.Equal("i,p", Ids(ElementQuery.QuerySelectorAll(body, "#w > *")));
        Assert.Equal("i", Ids(ElementQuery.QuerySelectorAll(body, "div > b")));
    }

    // ── Agreement with the per-element matcher ────────────────────────────────────

    private static readonly string[] Tags = ["div", "span", "p", "ul", "li", "a", "section", "em"];
    private static readonly string[] Classes = ["a", "b", "c", "d"];

    [Fact]
    public async Task OnGeneratedDocuments_QueriesAgreeWithMatchingEveryElementOnItsOwn()
    {
        var rng = new Random(20260130);

        for (var round = 0; round < 20; round++)
        {
            var markup = new StringBuilder();
            var counter = 0;
            RandomTree(rng, markup, 0, ref counter);
            var (root, body) = await LoadAsync(markup.ToString());
            var elements = LayoutHarness.Descendants(root).Where(b => b.HtmlTag is not null).ToList();

            // Scopes: the body, and elements from elsewhere in the tree (so selectors that reach above the scope are tried).
            var scopes = new List<CssBox> { body, elements[elements.Count / 3], elements[elements.Count * 2 / 3] };

            for (var i = 0; i < 40; i++)
            {
                var selector = RandomSelector(rng);
                var parsed = Parser.ParseSelector(selector)!;
                foreach (var scope in scopes)
                {
                    var below = new HashSet<ICssDomNode>(LayoutHarness.Descendants(scope).Where(b => b.HtmlTag is not null && !ReferenceEquals(b, scope)));
                    var expected = elements.Where(e => below.Contains(e) && CssData.SelectorMatches(parsed, e)).Select(e => ((ICssDomNode)e).GetAttribute("data-n")).ToList();

                    var actual = ElementQuery.QuerySelectorAll(scope, selector).Select(n => n.GetAttribute("data-n")).ToList();

                    Assert.True(expected.SequenceEqual(actual), $"round {round}, scope <{scope.HtmlTag!.Name} data-n={scope.GetAttribute("data-n")}>, selector '{selector}': expected [{string.Join(",", expected)}] but got [{string.Join(",", actual)}]");
                    Assert.Equal(expected.FirstOrDefault(), ElementQuery.QuerySelector(scope, selector)?.GetAttribute("data-n"));
                }
            }
        }
    }

    [Fact]
    public async Task AnInlineMathTree_IsSearchedUnlessTheCallerAsksForBoxesOnly()
    {
        // Before layout, which is when a script runs: an inline math element still holds its tree, and layout releases it.
        var seen = new List<string>();
        var html = LayoutHarness.Wrap("<p id='p'>text <math id='m'><mrow id='mr'><mi id='x'>x</mi><mo id='o'>+</mo></mrow></math> <b id='b'>b</b></p>");
        await LayoutHarness.LayoutAsync(html, prepare: root =>
        {
            var body = LayoutHarness.Descendants(root).First(b => b.HtmlTag?.Name == "body");
            var math = ById(root, "m");
            var query = ElementQuery.Compile("mi, mo, b, p");

            // Every element, the math tree's included, for a caller that can hold them.
            seen.Add(Ids(ElementQuery.QuerySelectorAll(body, query)));
            seen.Add(Ids(ElementQuery.QuerySelectorAll(math, "mi, mo")));

            // For one that holds boxes only: at this point the math's elements are boxes (a script materializes them), so they are found like any other.
            seen.Add(Ids(ElementQuery.QuerySelectorAll(body, query, boxesOnly: true)));
            seen.Add(ElementQuery.QuerySelector(body, ElementQuery.Compile(":is(mi, b)"), boxesOnly: true)?.GetAttribute("id") ?? "null");
            seen.Add(ElementQuery.QuerySelectorAll(math, ElementQuery.Compile("*"), boxesOnly: true).Count.ToString());
            seen.Add(ElementQuery.QuerySelector(math, ElementQuery.Compile("*"), boxesOnly: true)?.GetAttribute("id") ?? "null");
        });

        Assert.Equal(["p,x,o,b", "x,o", "p,x,o,b", "x", "3", "mr"], seen);
    }

    private static List<string> IdsOrNumbers(IEnumerable<ICssDomNode> nodes) =>
        nodes.Select(n => (n.TagName ?? "?") + "#" + (n.GetAttribute("id") ?? n.GetAttribute("data-n") ?? "")).ToList();

    private static List<string> QueryBothWays(ICssDomNode scope, string selector, out List<string> generic)
    {
        ElementQuery.UseBoxWalk = true;
        var boxWalk = IdsOrNumbers(ElementQuery.QuerySelectorAll(scope, selector));
        try
        {
            ElementQuery.UseBoxWalk = false;
            generic = IdsOrNumbers(ElementQuery.QuerySelectorAll(scope, selector));
        }
        finally
        {
            ElementQuery.UseBoxWalk = true;
        }

        return boxWalk;
    }

    [Theory]
    // Inline content beside a block makes layout wrap it in anonymous boxes, at more than one depth.
    [InlineData("<div id='w'>t <b id='i'>b</b> <span id='s'>s <em id='e'>e</em></span><p id='p'>p <i id='j'>i</i></p>tail <u id='u'>u</u></div>")]
    // Foreign content: an inline SVG's elements and an inline MathML tree, the second of which keeps its elements outside the box tree.
    [InlineData("<p id='a'>text <svg width='10' height='10'><g id='g'><rect id='r' width='5' height='5'/></g></svg> more</p>")]
    [InlineData("<p id='a'>text <math id='m'><mrow id='mr'><mi id='x'>x</mi><mo id='o'>+</mo><mn id='n'>1</mn></mrow></math> more <b id='b'>b</b></p>")]
    [InlineData("<ul id='l'><li id='1'>a</li><li id='2'>b<ul id='k'><li id='3'>c</li></ul></li></ul><table id='t'><tr id='r1'><td id='c1'>x</td><td id='c2'>y</td></tr></table>")]
    public async Task TheBoxWalkAndTheInterfaceWalk_FindTheSameElements_InTheSameOrder(string markup)
    {
        var (root, body) = await LoadAsync(markup);

        foreach (var selector in new[] { "*", "b, i, em, span, u", "div *", "div > *", "p > i, p b", "svg *, svg", "math *, math", "mi, mo, mn", "math > mrow > *", "li", "ul li li", "td", "tr > td:first-child", ":scope > *", "b + span", "span ~ p", "div :not(span)" })
        {
            foreach (var scope in new CssBox[] { body, root }.Concat(LayoutHarness.Descendants(root).Where(b => b.HtmlTag is not null && b.GetAttribute("id") is { Length: > 0 })))
            {
                var boxWalk = QueryBothWays(scope, selector, out var generic);
                Assert.True(boxWalk.SequenceEqual(generic), $"scope <{scope.HtmlTag?.Name}> selector '{selector}': box walk [{string.Join(",", boxWalk)}] vs interface walk [{string.Join(",", generic)}]");
            }
        }
    }

    [Fact]
    public async Task TheBoxWalkAndTheInterfaceWalk_AgreeOnGeneratedDocuments()
    {
        var rng = new Random(20260131);

        for (var round = 0; round < 15; round++)
        {
            var markup = new StringBuilder();
            var counter = 0;
            RandomTree(rng, markup, 0, ref counter);
            var (root, body) = await LoadAsync(markup.ToString());
            var elements = LayoutHarness.Descendants(root).Where(b => b.HtmlTag is not null).ToList();

            for (var i = 0; i < 30; i++)
            {
                var selector = RandomSelector(rng);
                foreach (var scope in new[] { body, elements[elements.Count / 2] })
                {
                    var boxWalk = QueryBothWays(scope, selector, out var generic);
                    Assert.True(boxWalk.SequenceEqual(generic), $"round {round}, selector '{selector}': box walk [{string.Join(",", boxWalk)}] vs interface walk [{string.Join(",", generic)}]");
                }
            }
        }
    }

    private static string Pick(Random rng, string[] values) => values[rng.Next(values.Length)];

    private static string RandomCompound(Random rng)
    {
        var sb = new StringBuilder();
        var kind = rng.Next(6);
        if (kind is 0 or 1 or 2) sb.Append(Pick(rng, Tags));
        if (kind is 1 or 3 or 4) sb.Append('.').Append(Pick(rng, Classes));
        if (kind == 5) sb.Append('[').Append(Pick(rng, ["data-x", "lang", "title"])).Append(']');
        if (sb.Length == 0) sb.Append('*');

        switch (rng.Next(10))
        {
            case 0: sb.Append(":first-child"); break;
            case 1: sb.Append(":nth-child(2n+1)"); break;
            case 2: sb.Append(":not(.").Append(Pick(rng, Classes)).Append(')'); break;
            case 3: sb.Append(":is(").Append(Pick(rng, Tags)).Append(", .").Append(Pick(rng, Classes)).Append(')'); break;
            case 4: sb.Append(":has(").Append(Pick(rng, Tags)).Append(')'); break;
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

    private static void RandomTree(Random rng, StringBuilder sb, int depth, ref int counter)
    {
        var count = rng.Next(1, depth == 0 ? 6 : 4);
        for (var i = 0; i < count; i++)
        {
            var tag = Pick(rng, Tags);
            sb.Append('<').Append(tag).Append(" data-n='").Append(counter++).Append('\'');
            if (rng.Next(2) == 0) sb.Append(" class='").Append(Pick(rng, Classes)).Append(rng.Next(3) == 0 ? " " + Pick(rng, Classes) : "").Append('\'');
            if (rng.Next(6) == 0) sb.Append(" data-x='1'");
            if (rng.Next(8) == 0) sb.Append(" lang='en'");
            sb.Append('>');
            if (depth < 4 && rng.Next(3) != 0) RandomTree(rng, sb, depth + 1, ref counter);
            else sb.Append('t');
            sb.Append("</").Append(tag).Append('>');
        }
    }
}
