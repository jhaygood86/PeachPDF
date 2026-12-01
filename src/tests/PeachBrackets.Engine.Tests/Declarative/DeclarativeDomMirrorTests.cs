using PeachBrackets.Building;
using PeachBrackets.Html;
using PeachBrackets.Html.Parse;
using PeachPDF.Rendering;
using Xunit;
using DomElement = PeachBrackets.Dom.Element;
using DomText = PeachBrackets.Dom.Text;

namespace PeachBrackets.Engine.Tests.Declarative
{
    /// <summary>The DOM a declarative page keeps beside its boxes: what each builder call leaves in it.</summary>
    public class DeclarativeDomMirrorTests
    {
        private static DeclarativePage NewPage() => new DocumentBuildContext(new HtmlRenderContext()).CreatePage();

        [Fact]
        public void ThePageRootIsTheDocumentsOneElementAndIsABlock()
        {
            var page = NewPage();

            var root = Assert.IsAssignableFrom<DomElement>(page.Dom.Document.DocumentElement);
            Assert.Equal("display: block", root.GetAttribute("style"));
            Assert.Empty(root.ChildNodes);
        }

        [Fact]
        public void ANodeIsAnElementWhoseStyleAttributeHoldsTheDeclarationsInTheOrderTheyWereSet()
        {
            var page = NewPage();

            var block = page.Root.AppendBlock();
            block.SetStyle("color", "red");
            block.SetStyle("padding-left", "4pt");
            block.SetStyle("color", "blue");
            block.SetTextAlign("center");

            var element = Assert.IsAssignableFrom<DomElement>(Assert.Single(page.Dom.Document.DocumentElement!.ChildNodes));
            Assert.Equal("div", element.LocalName);
            Assert.Equal("color: red; padding-left: 4pt; color: blue; text-align-all: center; text-align-last: auto", element.GetAttribute("style"));
        }

        [Fact]
        public void TextIsATextNodeOfItsElementAndIsReplacedWhenTheNodesTextChanges()
        {
            var page = NewPage();

            var text = page.Root.AppendText("one");
            var element = (DomElement)page.Dom.Document.DocumentElement!.ChildNodes[0];
            Assert.Equal("one", Assert.IsType<DomText>(Assert.Single(element.ChildNodes)).Data);

            text.Text = "two";
            Assert.Equal("two", Assert.IsType<DomText>(Assert.Single(element.ChildNodes)).Data);

            text.Text = null;
            Assert.Empty(element.ChildNodes);
        }

        [Fact]
        public void AnElementKeepsItsNameAndAttributesAndCanBeRenamedAndGivenClasses()
        {
            var page = NewPage();

            var cell = page.Root.AppendElement("td", new Dictionary<string, string> { ["colspan"] = "2" });
            cell.AppendText("inside");
            cell.AddClass("a");
            cell.AddClass("b");
            cell.SetTagName("th");
            cell.SetAttribute("id", "x");

            var element = (DomElement)page.Dom.Document.DocumentElement!.ChildNodes[0];
            Assert.Equal("th", element.LocalName);
            Assert.Equal("2", element.GetAttribute("colspan"));
            Assert.Equal("a b", element.GetAttribute("class"));
            Assert.Equal("x", element.GetAttribute("id"));
            Assert.Equal("inside", Assert.IsType<DomText>(Assert.Single(((DomElement)element.ChildNodes[0]).ChildNodes)).Data);
        }

        [Fact]
        public void AListItemAndAnImageAreElementsToo()
        {
            var page = NewPage();

            page.Root.AppendListItem().AppendText("item");
            page.Root.AppendImage(new Dictionary<string, string> { ["alt"] = "a picture" });

            var children = page.Dom.Document.DocumentElement!.ChildNodes.OfType<DomElement>().ToList();
            Assert.Equal("div", children[0].LocalName);
            Assert.Equal("display: list-item", children[0].GetAttribute("style"));
            Assert.Equal("img", children[1].LocalName);
            Assert.Equal("a picture", children[1].GetAttribute("alt"));
        }

        [Fact]
        public void ABoxWithoutANodeInTheDomIgnoresTheCallsThatWouldWriteOne()
        {
            var context = new DocumentBuildContext(new HtmlRenderContext());
            var page = context.CreatePage();

            // The boxes of an HTML fragment are made by the fragment's own parser and have no node here; a call on one still reaches its box.
            var fragment = page.Root.AppendHtmlFragment("<p>one <b>two</b></p>");
            var inner = fragment.Children.Single().Children[0];
            inner.SetStyle("color", "red");
            inner.Text = "changed";

            Assert.Equal("changed", inner.Text);
            Assert.Single(page.Dom.Document.DocumentElement!.ChildNodes);
        }

        [Fact]
        public void TheLayoutTreeOfThePageHasTheRootAsItsRootBoxAndAnElementWithOnlyTextHoldsTheText()
        {
            var page = NewPage();
            page.Root.AppendText("alone");
            page.Root.AppendBlock();

            // Text beside an element, which the builders never make but a DOM may hold.
            var document = page.Dom.Document;
            var mixed = (DomElement)document.DocumentElement!.ChildNodes[1];
            mixed.AppendChild(document.CreateTextNode("one"));
            mixed.AppendChild(document.CreateElement("span"));

            var root = LayoutTreeBuilder.Build(document, new LayoutTreeOptions { DeclarativeRoot = true });

            Assert.Null(root.HtmlTag);
            Assert.Equal(2, root.Boxes.Count);
            Assert.Equal("alone", root.Boxes[0].Text);
            Assert.Empty(root.Boxes[0].Boxes);

            // Text beside an element is its own box, as in HTML; only the lone run is held by its element.
            Assert.Null(root.Boxes[1].Text);
            Assert.Equal(2, root.Boxes[1].Boxes.Count);
            Assert.Equal("one", root.Boxes[1].Boxes[0].Text);
            Assert.Null(root.Boxes[1].Boxes[0].HtmlTag);
            Assert.Equal("span", root.Boxes[1].Boxes[1].HtmlTag!.Name);
        }

        [Fact]
        public void WithoutTheOptionTheDocumentElementIsABoxOfItsOwnAndATextRunIsAChildBox()
        {
            var page = NewPage();
            page.Root.AppendText("alone");

            var root = LayoutTreeBuilder.Build(page.Dom.Document, new LayoutTreeOptions());

            var rootElementBox = Assert.Single(root.Boxes);
            Assert.Equal("div", rootElementBox.HtmlTag!.Name);
            var block = Assert.Single(rootElementBox.Boxes);
            Assert.Null(block.Text);
            Assert.Equal("alone", Assert.Single(block.Boxes).Text);
        }
    }
}
