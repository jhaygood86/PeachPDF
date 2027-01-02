using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;
using System.Threading.Tasks;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// Whitespace-only text boxes between tags are kept only where CSS 2.1 §16.6.1 can make them visible. The pass that decides
    /// removes them in one compaction instead of shifting the child list for each, so these pin which survive.
    /// </summary>
    public class CorrectTextBoxesTests
    {
        private static async Task<List<string>> ChildKinds(string innerHtml)
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap($"<div id='d'>{innerHtml}</div>"));
            var div = LayoutHarness.FindById(root, "d")!;

            return [.. div.Boxes.Select(b => b.HtmlTag?.Name ?? (string.IsNullOrWhiteSpace(b.Text) ? "ws" : "text"))];
        }

        [Fact]
        public async Task WhitespaceBetweenTwoInlineBoxes_IsKept()
        {
            Assert.Equal(["span", "ws", "span"], await ChildKinds("<span>a</span> <span>b</span>"));
        }

        [Fact]
        public async Task WhitespaceBesideABlockBox_IsDropped()
        {
            // The inline run beside a block is wrapped in an anonymous box (no tag, so "ws" here); the gap itself is gone.
            Assert.Equal(["ws", "p"], await ChildKinds("<span>a</span> <p>b</p>"));
            Assert.Equal(["p", "ws"], await ChildKinds("<p>b</p> <span>a</span>"));
            Assert.Equal(["p", "p"], await ChildKinds("<p>a</p>\n  <p>b</p>\n"));
        }

        [Fact]
        public async Task SeveralWhitespaceRunsInOneParent_AreDecidedIndependently()
        {
            // inline gap inline | block gap block | inline gap block: only the first gap survives, inside the anonymous
            // wrapper of the leading inline run; the two inline runs beside blocks are wrapped the same way.
            Assert.Equal(
                ["ws", "p", "p", "ws", "p"],
                await ChildKinds("<span>a</span> <span>b</span> <p>c</p> <p>d</p> <span>e</span> <p>f</p> "));
        }

        [Fact]
        public async Task ALongRunOfWhitespaceSeparatedInlineBoxes_KeepsEveryGap()
        {
            var html = string.Concat(Enumerable.Range(0, 200).Select(i => $"<b>{i}</b> "));

            var kinds = await ChildKinds(html);

            Assert.Equal(200, kinds.Count(k => k == "b"));
            Assert.Equal(199, kinds.Count(k => k == "ws"));
        }

        [Fact]
        public async Task WhitespaceInAPreformattedParent_IsKept()
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap("<pre id='p'><p>a</p> <p>b</p></pre>"));
            var pre = LayoutHarness.FindById(root, "p")!;

            // <p>, the whitespace between the paragraphs (in an anonymous box of its own), <p>.
            Assert.Equal(3, pre.Boxes.Count);
        }

        private static async Task<List<string>> WordsWithPositions(string rule, string body)
        {
            var (root, _) = await LayoutHarness.LayoutAsync($"<!DOCTYPE html><html><head><style>{rule}</style></head><body>{body}</body></html>");

            return [.. LayoutHarness.Descendants(root).SelectMany(b => b.Words).Where(w => !string.IsNullOrWhiteSpace(w.Text))
                .Select(w => FormattableString.Invariant($"{w.Text}@{w.Left:0.##},{w.Top:0.##}"))];
        }

        public static TheoryData<string, string> RulesThatGenerateNoBox()
        {
            string[] rules =
            [
                "*, *::before, *::after { box-sizing: border-box }",
                "*::before { content: none }",
                "*::before { display: none }",
                "*::marker { color: red }",
            ];
            string[] bodies =
            [
                // An inline box keeps the space at its start and end, and one that holds only a space keeps that.
                "<p>a<span> <i>b</i></span></p>",
                "<p>a<span><i>b</i> </span>c</p>",
                "<p>a<span> </span>b</p>",
                "<p>a<b><i> <u>b</u></i></b></p>",
                "<p>a<a href='#'> <span>b</span></a> c</p>",
                "<p>\n<span style='display:inline-block'>a</span>\n<span style='display:inline-block'> <b>b</b></span> c</p>",
                // A block drops it.
                "<div>\n<p>a</p>\n<p>b</p>\n</div>",
                "<ul>\n<li>\na</li>\n<li> <b>b</b></li>\n</ul>",
            ];

            var data = new TheoryData<string, string>();
            foreach (var rule in rules)
                foreach (var body in bodies) data.Add(rule, body);

            return data;
        }

        public static TheoryData<string, string> ThingsWithoutABox()
        {
            string[] bodies =
            [
                "<p><b>a</b>\n@\n<i>b</i></p>",
                "<p><b>a</b>@ <i>b</i> <b>a</b> @<i>b</i>@<b>c</b></p>",
                "<p>a<span>\n@\n<i>b</i></span></p>",
                "<p>a<span><i>b</i>\n@\n</span>c</p>",
                "<p>a<span>\n@\n</span>b</p>",
                "<p>\n@\n<span style='display:inline-block'>a</span>\n@\n<a href='#'>\n@\n<span>b</span>\n@\n</a>\n@\nc</p>",
                "<div>\n@\n<p>a</p>\n@\n<p>b</p>\n@\n<b>c</b>\n@\n<p>d</p>\n@\n</div>",
                "<p>a</p><div style='border:1px solid'>\n@\n</div><p>b</p>",
                "<div style='display:flex'>\n@\n<span>a</span>\n@\n<span>b</span>\n@\n</div>",
                "<ul>\n@\n<li>\n@\na</li>\n@\n<li>b</li>\n@\n</ul>",
                "<p style='white-space:pre-line'><b>a</b> @\nb</p>",
                "<p style='white-space:pre-line'><b>a</b>\n@\n<i>b</i></p>",
                "<p><span style='display:inline-table'>word @ </span>x</p>",
            ];

            var data = new TheoryData<string, string>();
            foreach (var thing in new[] { "<!-- c -->", "<template>t</template>", "<script>1</script>", "<span hidden>h</span>" })
                foreach (var body in bodies) data.Add(thing, body);

            return data;
        }

        [Theory]
        [MemberData(nameof(RulesThatGenerateNoBox))]
        public async Task APseudoElementThatGeneratesNoBox_DoesNotChangeWhichWhitespaceIsKept(string rule, string body)
        {
            Assert.Equal(await WordsWithPositions("", body), await WordsWithPositions(rule, body));
        }

        /// <summary>A space that starts an inline-block starts its first line, so it is dropped (css-text-3 §4.1.2), after text on the line around it too.</summary>
        [Theory]
        [InlineData("<button>@Save</button>")]
        [InlineData("<span style='display:inline-block'>@Save</span> x")]
        [InlineData("<span style='display:inline-block'>@<b>@Save</b></span> x")]
        [InlineData("<span style='display:inline-block'>@<span style='display:inline-block'>@Save</span></span> x")]
        public async Task ASpaceThatStartsAnInlineBlock_IsDropped(string body)
        {
            var expected = await WordsWithPositions("", "<p>Go " + body.Replace("@", "") + "</p>");

            foreach (var space in new[] { " ", "\n<!-- c -->\n", "\n<i hidden>h</i>\n" })
                Assert.Equal(expected, await WordsWithPositions("", "<p>Go " + body.Replace("@", space) + "</p>"));
        }

        /// <summary>
        /// White space on both sides of a comment, or of an element that is not displayed, is one run: it is kept or dropped for what is around it. The
        /// space next to such an element was dropped, so the words on either side of a script ran together.
        /// </summary>
        [Theory]
        [MemberData(nameof(ThingsWithoutABox))]
        public async Task WhatHasNoBox_DoesNotChangeWhichWhitespaceIsKept(string thing, string body)
        {
            Assert.Equal(await WordsWithPositions("", body.Replace("@", "")), await WordsWithPositions("", body.Replace("@", thing)));
        }

        [Fact]
        public async Task AMarkerRule_MakesNoSecondMarkerForAnElementWithoutABoxInAListItem()
        {
            var (root, _) = await LayoutHarness.LayoutAsync(
                "<!DOCTYPE html><html><head><style>*::marker { color: red } #q::before { content: 'a'; display: list-item }</style></head><body><ul><li id='item'><div style='display:contents'>b</div></li></ul><p id='q'>c</p></body></html>");

            Assert.Single(LayoutHarness.FindById(root, "item")!.Boxes, b => b.IsMarkerPseudoElement);
            // A ::before that is a list item has a marker of its own.
            Assert.Single(LayoutHarness.Descendants(LayoutHarness.FindById(root, "q")!), b => b.IsMarkerPseudoElement);
        }

        [Fact]
        public async Task AListItemWithoutABox_HasNoMarker_WithoutAnyRuleForIt()
        {
            // The user agent style sheet's own li::marker rule makes the pseudo-element's box. An element with display: contents has no box for the
            // marker to belong to, and its marker was laid out in the list as a stray "0.".
            var (root, _) = await LayoutHarness.LayoutAsync(
                "<!DOCTYPE html><html><body><ol id='list'><li style='display:contents'>a</li><li id='item'>b</li></ol></body></html>");

            var marker = Assert.Single(LayoutHarness.Descendants(LayoutHarness.FindById(root, "list")!), b => b.IsMarkerPseudoElement);
            Assert.Same(LayoutHarness.FindById(root, "item"), marker.ParentBox);
        }

        [Fact]
        public async Task AMarkerRule_MakesAMarkerOnlyOnAListItem()
        {
            // css-lists-3 §3.1: ::marker is on list items alone, however broad the selector.
            var (root, _) = await LayoutHarness.LayoutAsync(
                "<!DOCTYPE html><html><head><style>*::marker { color: red }</style></head><body><div id='d'>a</div><ul><li id='item'>b</li><li id='plain' style='display:block'>c</li></ul></body></html>");

            Assert.DoesNotContain(LayoutHarness.FindById(root, "d")!.Boxes, b => b.IsMarkerPseudoElement);
            Assert.DoesNotContain(LayoutHarness.FindById(root, "plain")!.Boxes, b => b.IsMarkerPseudoElement);
            Assert.Contains(LayoutHarness.FindById(root, "item")!.Boxes, b => b.IsMarkerPseudoElement);
        }
    }
}
