using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using System.Linq;
using Xunit;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// The flat tree (<see cref="ShadowTrees.Flatten"/>): what layout builds boxes from, with the DOM kept for what a selector or a script asks.
    /// </summary>
    public class ShadowTreeFlatteningTests
    {
        private static CssBox Find(CssBox box, string id) =>
            box.DomChildrenOrBoxes.Concat(box.ShadowRoot?.Root.Boxes ?? [])
                .Select(child => child.HtmlTag?.TryGetAttribute("id") == id ? child : Find(child, id)).FirstOrDefault(found => found is not null)!;

        private static string Names(System.Collections.Generic.IEnumerable<CssBox> boxes) =>
            string.Join(",", boxes.Select(b => b.HtmlTag?.Name ?? ("#" + b.Text)));

        private static CssBox Flat(string html)
        {
            var root = HtmlParser.ParseDocument(html);
            ShadowTrees.Flatten(root);
            return root;
        }

        [Fact]
        public void TheHostsBoxes_AreItsShadowTrees_AndItsLightChildrenAreItsDomChildren()
        {
            var host = Find(Flat("<div id=h><template shadowrootmode=open><p id=in>x</p></template><span id=light>y</span></div>"), "h");

            Assert.Equal("p", Names(host.Boxes));
            Assert.Equal("span", Names(host.DomChildren!));
            Assert.Equal("span", Names(host.DomChildrenOrBoxes));
            Assert.Same(host, host.Boxes[0].ParentBox);
        }

        [Fact]
        public void ANodeAssignedToASlot_IsTheSlotsBox_AndStillTheHostsChildInTheDom()
        {
            var root = Flat("<div id=h><template shadowrootmode=open><p><slot id=s></slot></p></template><span id=light>y</span></div>");
            var host = Find(root, "h");
            var slot = Find(root, "s");
            var light = Find(root, "light");

            Assert.True(slot.IsShadowSlot);
            Assert.Same(slot, light.ParentBox);
            Assert.Same(slot, light.AssignedSlot);
            Assert.Same(host, ((ICssDomNode)light).Parent);
            Assert.Equal("span", Names(slot.Boxes));
        }

        [Fact]
        public void TheFallbackOfASlotThatHasAssignedNodes_IsOutOfTheFlatTree_AndTheSlotsDomChildren()
        {
            var root = Flat("<div id=h><template shadowrootmode=open><slot id=s><i id=fb>fallback</i></slot></template><b>given</b></div>");
            var slot = Find(root, "s");
            var fallback = slot.DomChildren!.Single();

            Assert.Equal("b", Names(slot.Boxes));
            Assert.Null(fallback.ParentBox);
            Assert.Same(slot, ((ICssDomNode)fallback).Parent);
        }

        [Fact]
        public void ASlotWithNothingAssigned_KeepsItsFallbackAsItsBoxes()
        {
            var root = Flat("<div id=h><template shadowrootmode=open><slot id=s name=x><i>fallback</i></slot></template><b>given</b></div>");
            var slot = Find(root, "s");

            Assert.Equal("i", Names(slot.Boxes));
            Assert.Null(slot.DomChildren);
        }

        [Fact]
        public void ALightChildNoSlotTakes_IsInNoBoxesList_ButIsStillTheHostsDomChild()
        {
            var root = Flat("<div id=h><template shadowrootmode=open><slot name=x></slot></template><b id=lost>given</b></div>");
            var host = Find(root, "h");
            var lost = host.DomChildren!.Single();

            Assert.Null(lost.ParentBox);
            Assert.Null(lost.AssignedSlot);
            Assert.Same(host, ((ICssDomNode)lost).Parent);
            Assert.DoesNotContain(lost, host.Boxes);
        }

        [Fact]
        public void ASlotNamedByTheSlotAttribute_IsTheFirstOneInTreeOrder_AndTextGoesToTheDefaultSlot()
        {
            var root = Flat("<div id=h><template shadowrootmode=open><slot id=a name=x></slot><slot id=b name=x></slot><slot id=d></slot></template><i slot=x>1</i>text<i slot=x>2</i></div>");

            Assert.Equal("i,i", Names(Find(root, "a").Boxes));
            Assert.Empty(Find(root, "b").Boxes);
            Assert.Equal("#text", Names(Find(root, "d").Boxes));
        }

        [Fact]
        public void ASelectorSeesTheDomsSiblings_NotTheFlatTrees()
        {
            var root = Flat("<div id=h><template shadowrootmode=open><b id=first></b><slot></slot><u id=last></u></template><i id=a></i><i id=b></i></div>");
            var host = Find(root, "h");

            Assert.Equal(["i", "i"], ((ICssDomNode)host).Children.Select(c => c.TagName));
            Assert.True(((ICssDomNode)host).IsEmpty is false);
            // The shadow tree's top-level boxes have the shadow root box as their parent, which is the box that lists them.
            var first = Find(root, "first");
            Assert.Same(host.ShadowRoot!.Root, ((ICssDomNode)first).Parent);
            Assert.Equal(["b", "slot", "u"], ((ICssDomNode)first).Parent!.Children.Select(c => c.TagName));
        }

        [Fact]
        public void TheTreeScope_IsTheShadowTreeForItsBoxesAndForTheHostsLightChildren_OfTheHostsOwnTree()
        {
            var root = Flat("<div id=h><template shadowrootmode=open><p id=in><template shadowrootmode=open></template></p></template><span id=light></span></div>");
            var host = Find(root, "h");

            Assert.Null(host.TreeScope);
            Assert.Same(host.ShadowRoot, Find(root, "in").TreeScope);
            Assert.Null(Find(root, "light").TreeScope);
        }

        [Fact]
        public void ADocumentWithNoShadowTree_IsLeftAsItIs()
        {
            var root = HtmlParser.ParseDocument("<div id=h><slot id=s><i>x</i></slot></div>");
            var before = Names(root.Boxes);
            ShadowTrees.Flatten(root);

            Assert.Equal(before, Names(root.Boxes));
            Assert.False(Find(root, "s").IsShadowSlot);
        }

        [Fact]
        public void DisposingAFlatTree_DisposesEachBoxOnce_IncludingTheOnesOutOfIt()
        {
            var root = Flat("<div id=h><template shadowrootmode=open><slot><i>fallback</i></slot></template><b>a</b><u slot=none>lost</u></div>");

            root.Dispose();
        }
    }
}
