using PeachBrackets.Dom;
using PeachBrackets.Html.Parse;
using Xunit;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// <see cref="Document.LayoutVersion"/> moves for the changes that can change what is laid out, and stays where it is for the ones made to nodes that are in
    /// no document, which is what lets a laid-out copy of the document be reused while a script builds a subtree.
    /// </summary>
    public class DocumentLayoutVersionTests
    {
        private static Document Load() => HtmlDomParser.ParseDocument("<!DOCTYPE html><html><body><div id=a><p id=b>text</p></div><section id=host></section></body></html>");

        [Fact]
        public void ChangesToADetachedSubtreeDoNotMoveIt()
        {
            var document = Load();
            var before = document.LayoutVersion;

            var built = document.CreateElement("ul");
            built.SetAttribute("class", "x");
            var item = document.CreateElement("li");
            item.AppendChild(document.CreateTextNode("one"));
            built.AppendChild(item);
            ((CharacterData)item.FirstChild!).Data = "two";

            Assert.Equal(before, document.LayoutVersion);
            Assert.True(document.Version > 0);
        }

        [Fact]
        public void ChangesToTheDocumentMoveIt()
        {
            var document = Load();
            var a = document.GetElementById("a")!;

            var before = document.LayoutVersion;
            a.SetAttribute("class", "x");
            Assert.True(document.LayoutVersion > before);

            before = document.LayoutVersion;
            ((CharacterData)document.GetElementById("b")!.FirstChild!).Data = "other";
            Assert.True(document.LayoutVersion > before);

            before = document.LayoutVersion;
            a.AppendChild(document.CreateElement("span"));
            Assert.True(document.LayoutVersion > before);
        }

        [Fact]
        public void InsertingADetachedSubtreeMovesItWhenItReachesTheDocument()
        {
            var document = Load();
            var built = document.CreateElement("ul");
            var before = document.LayoutVersion;

            document.GetElementById("a")!.AppendChild(built);

            Assert.True(document.LayoutVersion > before);
        }

        [Fact]
        public void TakingANodeOutOfTheDocumentMovesItEvenWhenItGoesToADetachedParent()
        {
            var document = Load();
            var holder = document.CreateElement("div");
            var before = document.LayoutVersion;

            holder.AppendChild(document.GetElementById("b")!);

            Assert.True(document.LayoutVersion > before);
        }

        [Fact]
        public void ChangesInAShadowTreeMoveItThroughTheHost()
        {
            var document = Load();
            var shadow = document.GetElementById("host")!.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
            var before = document.LayoutVersion;

            shadow.AppendChild(document.CreateElement("p"));

            Assert.True(document.LayoutVersion > before);
        }
    }
}
