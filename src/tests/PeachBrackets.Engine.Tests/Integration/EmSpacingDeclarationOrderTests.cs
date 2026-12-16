using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// An <c>em</c> in <c>word-spacing</c>, <c>letter-spacing</c> or <c>text-indent</c> is measured against the element's own font size
    /// (CSS Values 4 §6.1.1), whichever order the declarations come in and whichever rule supplies each. Declared before
    /// <c>font-size</c>, or by a rule applied earlier, it was measured against the parent's, and the line's baseline moved (issue #2560).
    /// </summary>
    public class EmSpacingDeclarationOrderTests
    {
        private static async Task<CssBox> LayOutAsync(string style, string className = "")
        {
            var (root, _) = await LayoutHarness.LayoutAsync(
                "<!DOCTYPE html><html><head><style>body { margin: 0; font-size: 16pt; font-family: sans-serif } " +
                ".ws { word-spacing: 1em } .ls { letter-spacing: 0.5em } .ti { text-indent: 4em } .fs { font-size: 8pt }</style></head><body>" +
                $"<div id='el' class='{className}' style='{style}'>A B C<span id='child' style='font-size:24pt'>D</span></div></body></html>");

            return LayoutHarness.FindById(root, "el")!;
        }

        [Theory]
        [InlineData("font-size: 8pt; word-spacing: 1em", "")]
        [InlineData("word-spacing: 1em; font-size: 8pt", "")]
        [InlineData("font-size: 8pt", "ws")]
        [InlineData("word-spacing: 1em", "fs")]
        public async Task WordSpacing_InEms_IsMeasuredAgainstTheElementsOwnFontSize(string style, string className)
        {
            var el = await LayOutAsync(style, className);

            Assert.Equal("8pt", el.WordSpacing.ToString());
            Assert.Equal("8pt", LayoutHarness.FindById(el, "child")!.WordSpacing.ToString());
        }

        [Theory]
        [InlineData("font-size: 8pt; letter-spacing: 0.5em", "")]
        [InlineData("letter-spacing: 0.5em; font-size: 8pt", "")]
        [InlineData("font-size: 8pt", "ls")]
        public async Task LetterSpacing_InEms_IsMeasuredAgainstTheElementsOwnFontSize(string style, string className)
        {
            var el = await LayOutAsync(style, className);

            Assert.Equal("4pt", el.LetterSpacing.ToString());
            Assert.Equal("4pt", LayoutHarness.FindById(el, "child")!.LetterSpacing.ToString());
        }

        [Theory]
        [InlineData("font-size: 8pt; text-indent: 4em", "", "32pt")]
        [InlineData("text-indent: 4em; font-size: 8pt", "", "32pt")]
        [InlineData("font-size: 8pt", "ti", "32pt")]
        [InlineData("text-indent: 4em hanging each-line; font-size: 8pt", "", "32pt hanging each-line")]
        public async Task TextIndent_InEms_IsMeasuredAgainstTheElementsOwnFontSize(string style, string className, string expected)
        {
            var el = await LayOutAsync(style, className);

            Assert.Equal(expected, el.TextIndent);
        }

        [Fact]
        public async Task AnAbsoluteLengthAndAnInheritedOne_AreLeftAsTheyAre()
        {
            var el = await LayOutAsync("word-spacing: 3pt; text-indent: 10%; font-size: 8pt; letter-spacing: 1em; letter-spacing: 2pt");

            Assert.Equal("3pt", el.WordSpacing.ToString());
            Assert.Equal("2pt", el.LetterSpacing.ToString());
            Assert.Equal("10%", el.TextIndent);
        }

        [Theory]
        [InlineData("word-spacing: 1em")]
        [InlineData("letter-spacing: 0.5em")]
        [InlineData("text-indent: 4em")]
        public async Task TheLine_HasTheSameBaseline_InTheReportsMarkup(string spacing)
        {
            var (root, _) = await PdfGeneratorLayoutHarness.LayoutAsync(
                "<!DOCTYPE html><html><head><style>@page { size: A4; margin: 0 } body { margin: 0; font-size: 16pt } " +
                "div { position: absolute; left: 20mm; font-family: Arial; line-height: 1; white-space: nowrap }</style></head><body>" +
                $"<div id='after' style='top: 20mm; font-size: 8pt; {spacing}'>A B C</div>" +
                $"<div id='before' style='top: 20mm; {spacing}; font-size: 8pt'>A B C</div></body></html>",
                new PeachPDF.PdfGenerateConfig(), BundledFonts.PinSansSerifAsync);

            var after = LayoutHarness.FindById(root, "after")!;
            var before = LayoutHarness.FindById(root, "before")!;

            Assert.Equal(after.LineBoxes[0].Words[0].Top, before.LineBoxes[0].Words[0].Top, 2);
            Assert.Equal(after.ActualBottom, before.ActualBottom, 2);
        }

        [Theory]
        [InlineData("word-spacing: 1em")]
        [InlineData("letter-spacing: 0.5em")]
        [InlineData("text-indent: 4em")]
        public async Task TheLine_HasTheSameBaseline_WhicheverOrderTheDeclarationsComeIn(string spacing)
        {
            var after = await LayOutAsync($"font-size: 8pt; line-height: 1; {spacing}");
            var before = await LayOutAsync($"{spacing}; font-size: 8pt; line-height: 1");

            Assert.Equal(after.LineBoxes[0].Words[0].Top, before.LineBoxes[0].Words[0].Top, 2);
            Assert.Equal(after.ActualBottom, before.ActualBottom, 2);
        }
    }
}
