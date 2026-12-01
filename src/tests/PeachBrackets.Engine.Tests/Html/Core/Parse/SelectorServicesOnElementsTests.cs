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
    }
}
