using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// An inline box whose last content is a forced break ends on the line the break closes, so nothing of it
    /// (end padding, border, margin, font, line-height) reaches the line the break opens.
    /// </summary>
    /// <remarks>
    /// The engine places the break's own word on the line it <i>opens</i>, which made the box look as if it
    /// reached that line. <c>&lt;span&gt;Name&lt;br&gt;&lt;/span&gt;next</c> and
    /// <c>&lt;span&gt;Name&lt;/span&gt;&lt;br&gt;next</c> give the same lines in a browser, so the second markup,
    /// which never had the problem, is the expected value here.
    /// </remarks>
    public class ForcedBreakEndingAnInlineTests
    {
        private const string Block = "width:300pt;font-size:10pt;line-height:15pt";
        private const string Label = "font-size:20pt;line-height:30pt;padding:0 7pt;background:#fff0a8";

        [Theory]
        [InlineData($"<span id='X' style='{Label}'>Name<br></span>next line<br>third", $"<span id='X' style='{Label}'>Name</span><br>next line<br>third")]
        // Text before the box, and white space after the break, as in markup formatted across lines.
        [InlineData($"aa <span id='X' style='{Label}'>Name<br> </span>next line<br>third", $"aa <span id='X' style='{Label}'>Name</span><br>next line<br>third")]
        // An element that is not displayed is no content either.
        [InlineData($"<span id='X' style='{Label}'>Name<br><i style='display:none'>x</i></span>next line<br>third", $"<span id='X' style='{Label}'>Name</span><br>next line<br>third")]
        // The box's ancestors end with it.
        [InlineData($"<b style='border:2pt solid'><span id='X' style='{Label}'>Name<br></span></b>next line<br>third", $"<b style='border:2pt solid'><span id='X' style='{Label}'>Name</span></b><br>next line<br>third")]
        [InlineData($"<span id='X' style='{Label};margin-right:9pt'>Name<br></span>next line<br>third", $"<span id='X' style='{Label};margin-right:9pt'>Name</span><br>next line<br>third")]
        [InlineData($"<span id='X' style='{Label};vertical-align:super'>Name<br></span>next line<br>third", $"<span id='X' style='{Label};vertical-align:super'>Name</span><br>next line<br>third")]
        // Each break but the last still opens a line inside the box.
        [InlineData($"<span id='X' style='{Label}'>Name<br>more<br></span>next line<br>third", $"<span id='X' style='{Label}'>Name<br>more</span><br>next line<br>third")]
        public async Task TheLineAfterTheBreakIsTheSameWhicheverSideOfTheEndTagTheBreakIsOn(string inside, string outside)
        {
            Assert.Equal(await WordsOf(outside), await WordsOf(inside));
        }

        [Fact]
        public async Task TheBoxClosesOnTheLineTheBreakEnds()
        {
            var probe = await LayoutProbe($"<span id='X' style='{Label}'>Name<br></span>next line");
            var label = LayoutHarness.FindById(probe, "X")!;
            var name = probe.LineBoxes[0].Words.Single(w => w.Text == "Name");

            Assert.Same(probe.LineBoxes[0], label.LastHostingLineBox);

            // Closed by its padding on the first line, and not painted at all on the second.
            Assert.Equal(name.Right + 7, probe.LineBoxes[0].Rectangles[label].Right, 3);
            if (probe.LineBoxes[1].Rectangles.TryGetValue(label, out var onTheNextLine))
                Assert.Equal(0, onTheNextLine.Width, 3);
        }

        /// <summary>The break's own word is aligned on the baseline of the line it opens, like the text beside it.</summary>
        [Theory]
        [InlineData("Line1<br>Line2<br>Line3")]
        [InlineData("<span style='padding:0 7pt'>Name<br></span>next line<br>third")]
        // A taller word after the break moves the line's baseline down, and the break's word goes with it.
        [InlineData("Line1<br>Line2 <b style='font-size:20pt'>tall</b><br>Line3")]
        public async Task TheBreaksWordIsLevelWithTheTextOfItsLine(string content)
        {
            var probe = await LayoutProbe(content);

            foreach (var line in probe.LineBoxes.Skip(1))
            {
                Assert.True(line.Words[0].IsLineBreak);
                Assert.Equal(line.Words[1].Top, line.Words[0].Top, 3);
            }
        }

        /// <summary>Content after the break, even an empty box with padding, keeps the box open on the next line.</summary>
        [Theory]
        [InlineData("more")]
        [InlineData("<b style='padding:0 9pt'></b>")]
        public async Task ABoxWithContentAfterTheBreakStillClosesOnTheNextLine(string rest)
        {
            var probe = await LayoutProbe($"<span id='X' style='{Label}'>Name<br>{rest}</span>next line");

            Assert.Same(probe.LineBoxes[1], LayoutHarness.FindById(probe, "X")!.LastHostingLineBox);
            Assert.True(probe.LineBoxes[1].Words.Single(w => w.Text == "next").Left > probe.ClientLeft + 7);
        }

        /// <summary>An empty <c>::after</c> has no tag and no word, like collapsed white space, but it is drawn after the break.</summary>
        [Theory]
        [InlineData("padding:0 9pt", 18)]
        [InlineData("display:inline-block;width:20pt;height:20pt", 20)]
        public async Task AnEmptyPseudoElementAfterTheBreakIsOnTheNextLine(string style, double width)
        {
            var pseudo = $"<style>#X::after {{ content: ''; background: red; {style} }}</style><span id='X' style='{Label}'>Name<br></span>next line";
            var probe = await LayoutProbe(pseudo);
            var label = LayoutHarness.FindById(probe, "X")!;
            var after = label.Boxes.Single(b => b.IsAfterPseudoElement);
            var secondLine = probe.LineBoxes[1];

            Assert.False(probe.LineBoxes[0].Rectangles.ContainsKey(after));
            Assert.Equal(probe.ClientLeft, secondLine.Rectangles[after].Left, 3);
            Assert.Equal(width, secondLine.Rectangles[after].Width, 3);

            // The label goes on around it, and its end padding follows it.
            Assert.Same(secondLine, label.LastHostingLineBox);
            Assert.Equal(probe.ClientLeft + width + 7, secondLine.Words.Single(w => w.Text == "next").Left, 3);

            // The line is as tall as with a real empty element there, so the label's font and line-height count for it.
            Assert.Equal(await WordsOf($"<span id='X' style='{Label}'>Name<br><b style='background:red;{style}'></b></span>next line"), await WordsOf(pseudo));
        }

        private static async Task<(string?, double, double)[]> WordsOf(string content)
        {
            var probe = await LayoutProbe(content);
            return probe.LineBoxes.SelectMany(l => l.Words).Where(w => !w.IsLineBreak)
                .Select(w => (w.Text, System.Math.Round(w.Left, 3), System.Math.Round(w.Top, 3))).ToArray();
        }

        private static async Task<CssBox> LayoutProbe(string content)
        {
            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap($"<div id='probe' style='{Block}'>{content}</div>"));
            return LayoutHarness.FindById(root, "probe")!;
        }
    }
}
