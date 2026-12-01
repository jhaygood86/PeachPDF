using PeachBrackets.Building;
using PeachBrackets.Html;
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

        [Theory]
        [InlineData("color", "red; background-color: blue")]
        [InlineData("padding-left", "4pt\"; padding-top: 9pt")]
        [InlineData("color", "not-a-color")]
        [InlineData("--x", "a; color: red")]
        [InlineData("--x", "{ color: red }")]
        public void AValueThatIsNotOneValueOfItsPropertyIsNotWrittenIntoTheStyle(string property, string value)
        {
            var page = NewPage();

            page.Root.AppendBlock().SetStyle(property, value);

            var element = (DomElement)page.Dom.Document.DocumentElement!.ChildNodes[0];
            Assert.Null(element.GetAttribute("style"));
        }

        [Theory]
        [InlineData("color", "red")]
        [InlineData("color", "inherit")]
        [InlineData("--x", "a b")]
        [InlineData("--x", "\"a;b\"")]
        [InlineData("padding-left", "var(--gap)")]
        [InlineData("font-family", "\"A;B\", serif")]
        public void AValueThatIsOneValueIsWrittenIntoTheStyle(string property, string value)
        {
            var page = NewPage();

            page.Root.AppendBlock().SetStyle(property, value);

            var element = (DomElement)page.Dom.Document.DocumentElement!.ChildNodes[0];
            Assert.Equal(property + ": " + value, element.GetAttribute("style"));
        }
    }
}
