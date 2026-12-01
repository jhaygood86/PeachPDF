using PeachPDF;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using PeachPDF.Tests.TestSupport;
using System.Threading.Tasks;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// A text or anonymous box has no element, so no rule or attribute reaches it and its computed style depends only on the style it
    /// had going into the cascade and its parent's; the cascade keeps the result and hands it to the next such box under a parent of
    /// that style. These check it is shared, and not between parents of different style.
    /// </summary>
    public class InheritedOnlyStyleTests
    {
        private static async Task<(int Verified, CssBox Root)> LayoutVerifiedAsync(string body)
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(body));
            return (0, root);
        }

        [Fact]
        public async Task TextBoxesUnderIdenticalCells_ShareOneComputedStyle()
        {
            var (_, root) = await LayoutVerifiedAsync(
                "<table id='t'><tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr></table>");

            var texts = Descendants(LayoutHarness.FindById(root, "t")!).Where(b => b.HtmlTag is null && b.Text is not null).ToList();

            Assert.Equal(4, texts.Count);
            Assert.All(texts.Skip(1), text => Assert.Same(texts[0].ComputedStyle, text.ComputedStyle));
        }

        [Fact]
        public async Task TextBoxesUnderParentsOfDifferentStyle_DoNotShare()
        {
            var (_, root) = await LayoutVerifiedAsync(
                "<div id='d'><p style='color: red'>a</p><p style='color: blue'>b</p><p>c</p></div>");

            var texts = Descendants(LayoutHarness.FindById(root, "d")!).Where(b => b.HtmlTag is null && b.Text is not null).ToList();

            Assert.Equal(3, texts.Count);
            Assert.Equal(3, texts.Select(t => t.ComputedStyle).Distinct(ReferenceEqualityComparer.Instance).Count());
            Assert.Equal(["rgb(255, 0, 0)", "rgb(0, 0, 255)"], texts.Take(2).Select(t => t.Color));
        }

        [Fact]
        public async Task AParentWithCustomProperties_GivesItsTextBoxesTheSameDictionary()
        {
            var (_, root) = await LayoutVerifiedAsync(
                "<div id='d' style='--c: red'><p>a</p><p>b</p></div>");

            var texts = Descendants(LayoutHarness.FindById(root, "d")!).Where(b => b.HtmlTag is null && b.Text is not null).ToList();

            Assert.Equal(2, texts.Count);
            Assert.Equal("red", texts[0].CustomProperties!["--c"]);
            Assert.Same(texts[0].CustomProperties, texts[1].CustomProperties);
        }

        private static IEnumerable<CssBox> Descendants(CssBox box) =>
            box.Boxes.SelectMany(child => new[] { child }.Concat(Descendants(child)));
    }
}
