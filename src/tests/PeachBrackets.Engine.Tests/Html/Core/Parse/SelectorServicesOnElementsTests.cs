using PeachBrackets.Css;
using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// What a selector asks of the page that is not in the markup (an interaction, the mode, a container's size, the tree a rule is scoped to) is answered for an element as it is for the box that stands
    /// for it: each test lays a page out, takes the box and the element it was made from, and checks the two agree.
    /// </summary>
    public class SelectorServicesOnElementsTests
    {
        private static bool BoxMatches(string selector, CssBox box) => CssData.SelectorMatches(new StylesheetParser().ParseSelector(selector)!, box);

        private static bool ElementMatches(string selector, PeachBrackets.Dom.Element element) => CssData.SelectorMatches(new StylesheetParser().ParseSelector(selector)!, element);

        private static CssBox Find(CssBox root, string id) => LayoutHarness.Descendants(root).First(box => box.HtmlTag?.TryGetAttribute("id") == id);

        [Fact]
        public async Task TheInteractionStateOfThePage_IsAnsweredForAnElementAsForItsBox()
        {
            var (root, container) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap("<div id=a><span id=b>x</span></div><p id=c>y</p>"));
            var span = Find(root, "b");
            var p = Find(root, "c");
            var spanElement = span.HtmlTag!.Node!;
            Assert.Same(container, spanElement.OwnerDocument!.LayoutContainer);

            container.Interaction = new InteractionState { Hover = { spanElement }, Active = { spanElement } };

            foreach (var (selector, expected) in new[] { (":hover", true), ("span:hover", true), (":active", true), (":focus", false), ("p:hover", false) })
            {
                Assert.Equal(expected, BoxMatches(selector, span) || (selector.StartsWith('p') && BoxMatches(selector, p)));
                Assert.Equal(BoxMatches(selector, span), ElementMatches(selector, spanElement));
            }

            Assert.False(ElementMatches(":hover", p.HtmlTag!.Node!));
        }
        [Fact]
        public async Task TheQuirksModeSiblingPseudoClasses_AreAnsweredForAnElementAsForItsBox()
        {
            var (root, _) = await LayoutHarness.LayoutAsync(
                "<div id=a>  <p id=b>x</p>  <p id=c></p> text <p id=d> </p><!-- c --><span id=e></span></div>");

            foreach (var id in new[] { "a", "b", "c", "d", "e" })
            {
                var box = Find(root, id);
                var element = box.HtmlTag!.Node!;
                foreach (var name in new[] { PseudoClassNames.QuirkNoSubstantialPrevious, PseudoClassNames.QuirkNoSubstantialFollowing, PseudoClassNames.QuirkBlank })
                {
                    var selector = ":" + name;
                    Assert.True(BoxMatches(selector, box) == ElementMatches(selector, element), $"{selector} on #{id}: box {BoxMatches(selector, box)}, element {ElementMatches(selector, element)}");
                }
            }
        }

        [Fact]
        public void ASlotOfAShadowTreeThatHasAHost_IsAShadowSlotAndOneAnywhereElseIsNot()
        {
            var document = HtmlDomParser.ParseDocument("<div id=host></div><slot id=loose></slot>");
            var host = document.GetElementById("host")!;
            var shadow = host.AttachShadow(new PeachBrackets.Dom.ShadowRootInit { Mode = PeachBrackets.Dom.ShadowRootMode.Open });
            var inner = document.CreateElement("slot");
            shadow.AppendChild(inner);
            var selector = ":" + PseudoClassNames.ShadowSlot;

            Assert.True(ElementMatches(selector, inner));
            Assert.False(ElementMatches(selector, document.GetElementById("loose")!));
            Assert.False(ElementMatches(selector, host));
        }
        [Fact]
        public async Task InQuirksMode_HoverAndActiveSelectOnlyAnElementThatIsALink_ForAnElementAsForItsBox()
        {
            var (root, container) = await LayoutHarness.LayoutAsync("<a id=l href='/x'>x</a><span id=s>y</span>");
            var link = Find(root, "l");
            var span = Find(root, "s");
            container.Interaction = new InteractionState { Hover = { link.HtmlTag!.Node!, span.HtmlTag!.Node! } };
            var parser = new StylesheetParser();

            foreach (var (box, expected) in new[] { (link, true), (span, false) })
            {
                var selector = parser.ParseSelector(":hover")!;
                Assert.Equal(expected, CssData.RuleSelectorMatches(selector, box));
                Assert.Equal(expected, CssData.RuleSelectorMatches(selector, box.HtmlTag!.Node!));
            }
        }
        [Fact]
        public async Task TheHostSelectorsOfAShadowTree_MatchAnElementAsTheyMatchItsBox()
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                "<section id=outer class=x><div id=h class='a b'><template shadowrootmode=open><div id=in><span id=s>t</span></div><slot id=sl></slot></template><i id=light>l</i></div></section>"));
            var hostBox = Find(root, "h");
            var scope = hostBox.ShadowRoot!;
            Assert.NotNull(scope.DomRoot);
            var host = hostBox.HtmlTag!.Node!;
            var inner = scope.DomRoot!.GetElementById("in")!;
            var span = scope.DomRoot.GetElementById("s")!;
            var light = host.OwnerDocument!.GetElementById("light")!;

            var saved = ShadowStyleMatching.State;
            ShadowStyleMatching.State = new ShadowMatchState { RuleScope = scope };
            try
            {
                foreach (var (selector, onHost, onInner) in new[] { (":host", true, false), (":host(.a)", true, false), (":host(.zzz)", false, false), (":host-context(.x)", true, false),
                    (":host-context(section)", true, false), (":host-context(.nope)", false, false), (":host > div", false, true), (":host .a", false, false) })
                {
                    var parsed = new StylesheetParser().ParseSelector(selector)!;
                    Assert.Equal(onHost, CssData.SelectorMatches(parsed, host));
                    Assert.Equal(onHost, CssData.SelectorMatches(parsed, hostBox));
                    Assert.Equal(onInner, CssData.SelectorMatches(parsed, inner));
                    Assert.Equal(onInner, CssData.SelectorMatches(parsed, Find(root, "h").ShadowRoot!.Root.Boxes.First(b => b.HtmlTag?.TryGetAttribute("id") == "in")));
                    Assert.False(CssData.SelectorMatches(parsed, light));
                }

                // The slotted node is the one the cascade says is assigned; ::slotted(i) is a match for it and for no other.
                ShadowStyleMatching.State = new ShadowMatchState { RuleScope = scope, Slotted = light };
                var slotted = new StylesheetParser().ParseSelector("::slotted(i)")!;
                Assert.True(CssData.SelectorMatches(slotted, scope.DomRoot.GetElementById("sl")!));
                ShadowStyleMatching.State = new ShadowMatchState { RuleScope = scope, Slotted = span };
                Assert.False(CssData.SelectorMatches(slotted, scope.DomRoot.GetElementById("sl")!));
            }
            finally
            {
                ShadowStyleMatching.State = saved;
            }
        }
        [Fact]
        public async Task TheTreeAnElementIsMatchedByIsTheOneItsBoxIs()
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                "<div id=h><template shadowrootmode=open><p id=in>x</p></template><i id=light>l</i></div><b id=plain>b</b>"));
            var scope = Find(root, "h").ShadowRoot!;
            var inner = scope.DomRoot!.GetElementById("in")!;
            var light = scope.DomRoot.Host.OwnerDocument!.GetElementById("light")!;

            Assert.Same(scope, ShadowStyleMatching.TreeScopeOf(inner));
            Assert.Same(scope, ShadowStyleMatching.TreeScopeOf(Find(root, "h").ShadowRoot!.Root.Boxes.First(box => box.HtmlTag?.TryGetAttribute("id") == "in")));
            Assert.Null(ShadowStyleMatching.TreeScopeOf(light));
            Assert.Null(ShadowStyleMatching.TreeScopeOf(Find(root, "plain").HtmlTag!.Node!));
            Assert.Null(ShadowStyleMatching.TreeScopeOf(Find(root, "plain")));
        }
        [Fact]
        public async Task TheRulesThatCrossAShadowBoundary_AreTheSameForAnElementAsForItsBox()
        {
            var (root, container) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                "<style>x-card::part(label) { color: red } x-card::part(outer) { color: blue }</style>" +
                "<x-card id=h class=k><template shadowrootmode=open><style>:host { display: block } :host(.k) { margin: 1px } ::slotted(i) { color: green } ::slotted(b) { color: teal }</style>" +
                "<span id=lab part='label'>l</span><slot id=sl></slot><x-inner id=nested><template shadowrootmode=open><em id=deep part='inner'>d</em></template></x-inner></template>" +
                "<i id=a>a</i><b id=b>b</b><u id=c>c</u></x-card>"));
            var media = MediaQueryContext.FromContainer(container, container.Media);
            var documentData = container.CssData;
            var elements = LayoutHarness.Descendants(root).Where(box => box.HtmlTag?.Node is not null).ToList();
            elements.AddRange(LayoutHarness.Descendants(Find(root, "h").ShadowRoot!.Root).Where(box => box.HtmlTag?.Node is not null));
            var compared = 0;
            var withRules = 0;

            foreach (var box in elements.DistinctBy(b => b.HtmlTag!.Node))
            {
                var element = box.HtmlTag!.Node!;
                var onBox = DomParser.AddShadowRules(media, box, documentData!, null, [], []);
                var onElement = DomParser.AddShadowRulesOfElement(media, element, documentData!, null, [], []);
                string Texts(List<CssData.LayeredStyleRule> rules) => string.Join("|", rules.Select(rule => rule.Rule.SelectorText));
                Assert.True(Texts(onBox.Normal) == Texts(onElement.Normal) && Texts(onBox.Important) == Texts(onElement.Important),
                    $"<{box.HtmlTag.Name} id={box.HtmlTag.TryGetAttribute("id")}>: boxes [{Texts(onBox.Normal)}] elements [{Texts(onElement.Normal)}]");
                compared++;
                if (onBox.Normal.Count + onBox.Important.Count > 0) withRules++;
            }

            Assert.True(compared > 5 && withRules >= 3, $"{compared} elements compared, {withRules} had rules from across a boundary");
        }
        [Fact]
        public async Task TheContainerQueriesOfARule_AreAnsweredForAnElementAsForItsBox()
        {
            var (root, container) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                "<style>#c { container-type: inline-size; width: 300px } .m { container: side / inline-size; width: 100px } .n { container-type: normal }" +
                " @container (min-width: 200px) { .q { color: red } } @container (min-width: 400px) { .q { color: blue } } @container side (max-width: 150px) { .r { color: green } }" +
                " @container style(--theme: dark) { .s { color: teal } } @container (min-width: 200px) and style(--theme: dark) { .t { color: navy } } @container nothing (min-width: 1px) { .u { color: gray } }</style>" +
                "<div id=c style='--theme: dark'><span id=q class=q>q</span><div class=m><p id=r class=r>r</p><p id=n class=n><b id=nb class='q r'>x</b></p></div><i id=s class=s>s</i><u id=t class=t>t</u><s id=u class=u>u</s></div>"));
            var media = MediaQueryContext.FromContainer(container, container.Media);
            var sizes = container.PreviousPassContainerSizes;
            Assert.NotNull(sizes);
            var compared = 0;
            var matched = 0;

            foreach (var box in LayoutHarness.Descendants(root).Where(b => b.HtmlTag?.Node is not null))
            {
                var element = box.HtmlTag!.Node!;
                string Texts(IEnumerable<CssData.LayeredStyleRule> rules) => string.Join("|", rules.Select(rule => rule.Rule.SelectorText));
                var onBox = container.CssData!.GetAuthorStyleRulesForCascade(media, box, sizes);
                var onElement = container.CssData.GetAuthorStyleRulesForCascade(media, element, sizes);
                Assert.True(Texts(onBox.Normal) == Texts(onElement.Normal), $"<{box.HtmlTag.Name} id={box.HtmlTag.TryGetAttribute("id")}>: boxes [{Texts(onBox.Normal)}] elements [{Texts(onElement.Normal)}]");
                compared++;
                if (onBox.Normal.Count > 0) matched++;
            }

            Assert.True(compared > 8 && matched >= 4, $"{compared} elements compared, {matched} had rules");
        }
        [Fact]
        public async Task TheRulesThatReadTheInteractionState_AreNotedForAnElementAsForItsBox()
        {
            var (root, container) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                "<style>a:hover { color: red } .w:hover .v { color: blue } ul:has(:focus) li { color: green } p:focus-within { color: teal } .plain { color: gray }</style>" +
                "<a id=a href='/x'>a</a><div class=w id=w><span class=v id=v>v</span></div><ul id=u><li id=l1><input id=in></li><li id=l2>2</li></ul><p id=p><b id=b>b</b></p><i class=plain id=i>i</i>"));
            var media = MediaQueryContext.FromContainer(container, container.Media);
            var any = 0;
            var relational = 0;

            foreach (var box in LayoutHarness.Descendants(root).Where(b => b.HtmlTag?.Node is not null))
            {
                var element = box.HtmlTag!.Node!;
                container.CssData!.GetAuthorStyleRulesForCascade(media, element, container.PreviousPassContainerSizes);
                container.CssData.GetUserAgentStyleRules(media, element, container.PreviousPassContainerSizes);
                var id = box.HtmlTag.TryGetAttribute("id");
                Assert.True(box.HasStatefulCandidates == element.HasStatefulCandidates, $"<{box.HtmlTag.Name}> #{id}: box {box.HasStatefulCandidates}, element {element.HasStatefulCandidates}");
                Assert.True(box.HasRelationalStatefulCandidates == element.HasRelationalStatefulCandidates, $"#{id} relational: box {box.HasRelationalStatefulCandidates}, element {element.HasRelationalStatefulCandidates}");
                if (element.HasStatefulCandidates) any++;
                if (element.HasRelationalStatefulCandidates) relational++;
            }

            Assert.True(any >= 4 && relational >= 2, $"{any} elements had candidates, {relational} relational");
        }
        [Fact]
        public async Task ThePseudoElementsAnElementHas_AreTheOnesItsBoxHasBoxesFor()
        {
            var (root, container) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                "<style>p::before { content: 'a' } .x::after { content: 'b' } .x::before { content: 'c' } li::marker { color: red } #none::before { content: none } div > span::after { content: 'd' } *.never::before { content: 'e' }</style>" +
                "<p id=p>p</p><div id=d><span id=s class=x>s</span><span id=t>t</span></div><ul><li id=l>l</li></ul><i id=none>n</i><b id=never class=never>w</b>"));
            var media = MediaQueryContext.FromContainer(container, container.Media);
            var withNames = 0;

            foreach (var box in LayoutHarness.Descendants(root).Where(b => b.HtmlTag?.Node is not null))
            {
                var element = box.HtmlTag!.Node!;
                container.CssData!.GetUserAgentStyleRules(media, element, container.PreviousPassContainerSizes);
                container.CssData.GetAuthorStyleRulesForCascade(media, element, container.PreviousPassContainerSizes);
                var onBox = box.Boxes.Where(b => b.IsPseudoElement).Select(b => b.IsBeforePseudoElement ? "before" : b.IsAfterPseudoElement ? "after" : b.IsMarkerPseudoElement ? "marker" : "other").OrderBy(n => n).ToList();
                var onElement = (element.PseudoElements ?? []).Select(pseudo => pseudo.Name).Where(n => n is "before" or "after" or "marker").OrderBy(n => n).ToList();

                // A pseudo-element whose content is none has no box, whatever rule named it.
                if (box.HtmlTag.TryGetAttribute("id") == "none") onElement.Remove("before");
                Assert.True(onBox.SequenceEqual(onElement), $"#{box.HtmlTag.TryGetAttribute("id")}: boxes [{string.Join(",", onBox)}] element [{string.Join(",", onElement)}]");
                if (onElement.Count > 0) withNames++;
            }

            Assert.True(withNames >= 5, $"{withNames} elements had pseudo-elements");
        }
        [Fact]
        public async Task AnElementIsNotSaidToHaveAPseudoElementByARuleItsAncestorsReject()
        {
            var (root, container) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                "<style>.nose div:hover ::before { color: red } .nose p::after { color: blue } p::before { content: 'x' }</style><p id='p'>text</p><div id='d'>div</div><span id='s'>span</span>"));
            var media = MediaQueryContext.FromContainer(container, container.Media);
            var named = new List<string>();

            foreach (var box in LayoutHarness.Descendants(root).Where(b => b.HtmlTag?.Node is not null))
            {
                var element = box.HtmlTag!.Node!;
                container.CssData!.GetUserAgentStyleRules(media, element, container.PreviousPassContainerSizes);
                container.CssData.GetAuthorStyleRulesForCascade(media, element, container.PreviousPassContainerSizes);
                foreach (var name in (element.PseudoElements ?? []).Select(pseudo => pseudo.Name).Where(n => n is "before" or "after" or "marker" or "first-letter"))
                    named.Add($"{box.HtmlTag.Name}::{name}");
            }

            Assert.Equal(["p::before"], named);
        }
        [Fact]
        public void AnAnchorWithAHref_IsALinkInHtmlSvgAndMathMl_AndNowhereElse()
        {
            var document = HtmlDomParser.ParseDocument("<!DOCTYPE html><a id=h href=x>a</a><a id=n>a</a><svg><a id=s href=x></a></svg><math><a id=m href=x></a></math><span id=o href=x></span>");

            foreach (var (id, expected) in new[] { ("h", true), ("n", false), ("s", true), ("m", true), ("o", false) })
                Assert.Equal(expected, ElementMatches(":link", document.GetElementById(id)!));
        }
    }
}
