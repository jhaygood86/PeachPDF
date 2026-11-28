using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using System.Linq;
using Xunit;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// <c>&lt;template shadowrootmode&gt;</c> (HTML Standard 13.2.6.4.4): the template's content is the shadow tree of the element it is a child of, and the
    /// template element itself is not part of the document.
    /// </summary>
    public class DeclarativeShadowRootParsingTests
    {
        private static CssBox Find(CssBox box, string id) =>
            box.Boxes.Select(child => child.HtmlTag?.TryGetAttribute("id") == id ? child : Find(child, id)).FirstOrDefault(found => found is not null)!;

        [Theory]
        [InlineData("open", false)]
        [InlineData("closed", true)]
        [InlineData("OPEN", false)]
        public void ATemplateWithAMode_BecomesTheShadowRootOfItsParent(string mode, bool closed)
        {
            var root = HtmlParser.ParseDocument($"<div id=h><template shadowrootmode={mode}><p id=in>x</p></template><span id=light>y</span></div>");
            var host = Find(root, "h");

            var shadow = Assert.IsType<ShadowRootInfo>(host.ShadowRoot);
            Assert.Equal(closed ? ShadowRootMode.Closed : ShadowRootMode.Open, shadow.Mode);
            Assert.Same(host, shadow.Host);
            Assert.Same(shadow, shadow.Root.OwnedShadowRoot);

            // The host keeps its light children and no template; the tree's boxes are under the root, not the host.
            Assert.Equal(["span"], host.Boxes.Select(b => b.HtmlTag!.Name));
            Assert.Equal(["p"], shadow.Root.Boxes.Select(b => b.HtmlTag!.Name));
        }

        [Fact]
        public void TheFlagsOfTheTemplate_AreTheShadowRoots()
        {
            var root = HtmlParser.ParseDocument("<div id=h><template shadowrootmode=open shadowrootdelegatesfocus shadowrootclonable shadowrootserializable shadowrootslotassignment=manual></template></div>");
            var shadow = Find(root, "h").ShadowRoot!;

            Assert.True(shadow.DelegatesFocus);
            Assert.True(shadow.Clonable);
            Assert.True(shadow.Serializable);
            Assert.True(shadow.ManualSlotAssignment);
        }

        [Theory]
        [InlineData("<div id=h><template shadowrootmode=bogus><p>x</p></template></div>")]
        [InlineData("<div id=h><template><p>x</p></template></div>")]
        [InlineData("<a id=h><template shadowrootmode=open><p>x</p></template></a>")]
        [InlineData("<svg id=h><template shadowrootmode=open></template></svg>")]
        public void ATemplateThatCannotBeAShadowRoot_StaysATemplate(string html)
        {
            var host = Find(HtmlParser.ParseDocument(html), "h");

            Assert.Null(host.ShadowRoot);
            Assert.Equal(["template"], host.Boxes.Select(b => b.HtmlTag!.Name));
        }

        [Fact]
        public void TheFirstTemplateWins_AndTheSecondStaysATemplate()
        {
            var host = Find(HtmlParser.ParseDocument("<div id=h><template shadowrootmode=open><i>1</i></template><template shadowrootmode=open><b>2</b></template></div>"), "h");

            Assert.Equal(["i"], host.ShadowRoot!.Root.Boxes.Select(b => b.HtmlTag!.Name));
            Assert.Equal(["template"], host.Boxes.Select(b => b.HtmlTag!.Name));
        }

        [Fact]
        public void ACustomElement_CanBeAHost_AndAShadowTreeCanHoldHosts()
        {
            var root = HtmlParser.ParseDocument("<my-card id=h><template shadowrootmode=open><div id=inner><template shadowrootmode=closed><b>x</b></template></div></template></my-card>");
            var host = Find(root, "h");
            var inner = Find(host.ShadowRoot!.Root, "inner");

            Assert.Equal(ShadowRootMode.Closed, inner.ShadowRoot!.Mode);
            Assert.Equal(["b"], inner.ShadowRoot.Root.Boxes.Select(b => b.HtmlTag!.Name));
        }

        [Fact]
        public void AFragmentParse_CanLeaveDeclarativeShadowRootsOff()
        {
            var root = HtmlParser.ParseDocument("<div id=h><template shadowrootmode=open></template></div>", out _, allowDeclarativeShadowRoots: false);

            Assert.Null(Find(root, "h").ShadowRoot);
        }

        [Theory]
        [InlineData("template")]
        [InlineData("shadow")]
        public void ARawTextElementInATemplate_IsEndedByItsEndTag(string kind)
        {
            // The end tag of a style (or script, or title) inside template content must end it, or what follows becomes its child.
            var html = kind == "template"
                ? "<div id=h><template id=t><style>p { margin: 0 }</style><p>x</p></template></div>"
                : "<div id=h><template shadowrootmode=open><style>p { margin: 0 }</style><p>x</p></template></div>";
            var host = Find(HtmlParser.ParseDocument(html), "h");
            var content = kind == "template" ? host.Boxes[0] : host.ShadowRoot!.Root;

            Assert.Equal(["style", "p"], content.Boxes.Select(b => b.HtmlTag!.Name));
        }

        [Theory]
        [InlineData("my-element", true)]
        [InlineData("x-1.a_b", true)]
        [InlineData("font-face", false)]
        [InlineData("annotation-xml", false)]
        [InlineData("nohyphen", false)]
        [InlineData("-x", false)]
        [InlineData("a-", true)]
        [InlineData("My-Element", false)]
        [InlineData("ab", false)]
        public void CustomElementNames_AreValidatedLikeTheStandardsProduction(string name, bool valid) =>
            Assert.Equal(valid, ShadowRootInfo.IsValidCustomElementName(name));
    }
}
