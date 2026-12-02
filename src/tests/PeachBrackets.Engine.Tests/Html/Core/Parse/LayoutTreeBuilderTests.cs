using PeachBrackets.Dom;
using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>The layout tree made from a DOM: each element and the box made for it point at each other, and the boxes are the ones the parser makes.</summary>
    public class LayoutTreeBuilderTests
    {
        private static CssBox Find(CssBox box, string id) =>
            box.Boxes.Select(child => child.HtmlTag?.TryGetAttribute("id") == id ? child : Find(child, id)).FirstOrDefault(found => found is not null)!;

        [Fact]
        public async Task ABoxAndItsElementPointAtEachOther()
        {
            var (root, _) = await LayoutHarness.LayoutAsync("<!DOCTYPE html><div id=a class=c><p id=b>text</p></div>");
            var div = Find(root, "a");
            var paragraph = Find(root, "b");

            var element = Assert.IsType<Element>(div.HtmlTag!.Node);
            Assert.Equal("div", element.LocalName);
            Assert.Equal("a", element.Id);
            Assert.Same(div, element.PrimaryBox);
            Assert.Same(element, paragraph.HtmlTag!.Node!.ParentNode);
            Assert.Equal("text", paragraph.HtmlTag.Node.TextContent);
        }

        [Fact]
        public void TheBoxTreeHasTheSubclassesTheTagsAskFor()
        {
            var document = HtmlDomParser.ParseDocument("<!DOCTYPE html><img src=a.png><input name=n><svg><circle r=1 /></svg><math><mi>x</mi></math><video></video>");
            var root = LayoutTreeBuilder.Build(document, keepTokenText: false);

            var names = Descendants(root).Select(box => box.GetType().Name).ToList();
            Assert.Contains(nameof(CssBoxImage), names);
            Assert.Contains(nameof(CssBoxFormField), names);
            Assert.Contains(nameof(CssBoxSvg), names);
            Assert.Contains(nameof(CssBoxMath), names);
            Assert.Contains(nameof(CssBoxVideo), names);

            var math = Descendants(root).OfType<CssBoxMath>().Single();
            var token = Descendants(math).Single(box => box.HtmlTag?.Name == "mi");
            Assert.True(token.IsWithinForeignContent);
            Assert.Equal("x", token.ForeignText);
        }

        [Fact]
        public void AnElementMadeInAnotherNamespace_IsAPlainBoxWhateverItsNameAsksFor()
        {
            var document = HtmlDomParser.ParseDocument("<!DOCTYPE html><body></body>");
            foreach (var name in new[] { "img", "math", "svg" })
                document.Body!.AppendChild(document.CreateElementNS("urn:x", "x:" + name));
            document.Body!.AppendChild(document.CreateElementNS(Namespaces.MathMl, "mfrac"));
            document.Body!.AppendChild(document.CreateElement("img"));

            var root = LayoutTreeBuilder.Build(document, keepTokenText: false);
            var boxes = Descendants(root).Where(box => box.HtmlTag?.Node is Element { LocalName: not "html" and not "body" and not "head" }).ToList();

            Assert.Equal(["x:img", "x:math", "x:svg", "mfrac", "img"], boxes.Select(box => box.HtmlTag!.Name));
            Assert.All(boxes.Take(4), box => Assert.Equal(typeof(CssBox), box.GetType()));
            Assert.IsType<CssBoxImage>(boxes[4]);
            Assert.Equal("urn:x", ((Element)boxes[0].HtmlTag!.Node!).NamespaceURI);
            Assert.Equal(Namespaces.MathMl, ((Element)boxes[3].HtmlTag!.Node!).NamespaceURI);
        }

        [Fact]
        public void TokenTextIsAChildBoxWhenAScriptReadsTheTree()
        {
            var document = HtmlDomParser.ParseDocument("<math><mi>x</mi></math>");
            var root = LayoutTreeBuilder.Build(document, keepTokenText: true);
            var token = Descendants(root).Single(box => box.HtmlTag?.Name == "mi");

            Assert.Null(token.ForeignText);
            Assert.Equal("x", Assert.Single(token.Boxes).Text);
        }

        [Fact]
        public void ShadowRootsAndTemplateContentAreHeldAsTheBoxTreeHoldsThem()
        {
            var document = HtmlDomParser.ParseDocument("<div id=h><template shadowrootmode=open shadowrootclonable><b>s</b></template><i>light</i></div><template id=t><p>in</p></template>");
            var root = LayoutTreeBuilder.Build(document, keepTokenText: false);
            var host = Find(root, "h");

            Assert.NotNull(host.ShadowRoot);
            Assert.True(host.ShadowRoot!.Clonable);
            Assert.True(host.ShadowRoot.Declarative);
            Assert.Equal("b", Assert.Single(host.ShadowRoot.Root.Boxes).HtmlTag!.Name);
            Assert.Equal("i", Assert.Single(host.Boxes).HtmlTag!.Name);
            Assert.Equal("p", Assert.Single(Find(root, "t").Boxes).HtmlTag!.Name);
        }

        private static System.Collections.Generic.IEnumerable<CssBox> Descendants(CssBox box)
        {
            foreach (var child in box.Boxes)
            {
                yield return child;
                foreach (var inner in Descendants(child)) yield return inner;
            }
        }
    }
}
