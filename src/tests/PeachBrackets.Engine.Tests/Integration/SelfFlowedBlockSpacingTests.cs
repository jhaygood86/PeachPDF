using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// A block that holds its words itself (a <c>display: block</c> <c>&lt;math&gt;</c>, whose formula is one word on its own line)
    /// starts its line at its content edge: its own margin, border and padding are outside the line already. The flow added them a
    /// second time, which centering an overflowing line happened to take back; once that line was start-aligned (CSS Text 3 §6.1)
    /// the formula of a padded block <c>&lt;math&gt;</c> sat one padding past its content edge (WPT
    /// <c>mathml/relations/css-styling/display-with-overflow.html</c>).
    /// </summary>
    public class SelfFlowedBlockSpacingTests
    {
        private static async Task<(CssBox Math, CssRect Word)> LayOutMath(string style)
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                $"<math id='m' display='block' style='{style}'><mn>1234567890</mn></math>"));

            var math = LayoutHarness.FindById(root, "m")!;
            var word = Assert.Single(Assert.Single(math.LineBoxes).Words);
            return (math, word);
        }

        [Theory]
        [InlineData("ltr")]
        [InlineData("rtl")]
        public async Task AnOverflowingFormula_SitsAtItsContentEdge(string direction)
        {
            var (math, word) = await LayOutMath($"direction:{direction};width:15pt;padding:3.75pt;border-left:2pt solid;margin-left:4pt;font-size:30pt");

            Assert.True(math is CssBoxMath { Layout: { } layout } && layout.InlineSize > math.ClientRight - math.ClientLeft,
                "fixture must actually overflow the box for this test to be meaningful");

            // The word stands for the box's content (the formula is placed inside it, safely centered); it is as wide as that content.
            Assert.Equal(math.ClientLeft, word.Left, 2);
            Assert.Equal(math.ClientRight, word.Right, 2);
        }

        [Fact]
        public async Task AFormulaThatFits_IsNotMovedByItsOwnPadding()
        {
            var (math, word) = await LayOutMath("width:300pt;padding:0 10pt;font-size:12pt");

            Assert.Equal(math.ClientLeft, word.Left, 2);
        }

        [Fact]
        public async Task ARightAlignedFormula_EndsAtItsContentEdge_NotItsPaddingBeforeIt()
        {
            // An auto-width formula is a word as wide as the formula, which text-align moves; flushed right it ends at the content
            // edge: the line's right, its container's content edge less the box's own padding and border. (The box's Size is the
            // formula's, so the content edge is read from the container.) Counting the box's padding and border once more past the
            // word ended it that much short of the edge.
            var (math, word) = await LayOutMath("text-align:right;padding:0 10pt;border-right:3pt solid;font-size:12pt");

            var contentRight = math.ParentBox!.ClientRight - math.ActualMarginRight - math.ActualBorderRightWidth - math.ActualPaddingRight;
            Assert.True(word.Left > math.ParentBox.ClientLeft + 100, "fixture must leave room to align the formula in");
            Assert.Equal(contentRight, word.Right, 2);
        }

        [Fact]
        public async Task ALeftAlignedFormula_StartsAtItsContentEdge()
        {
            var (math, word) = await LayOutMath("text-align:left;padding:0 10pt;border-left:3pt solid;margin-left:5pt;font-size:12pt");

            Assert.Equal(math.ClientLeft, word.Left, 2);
        }
    }
}
