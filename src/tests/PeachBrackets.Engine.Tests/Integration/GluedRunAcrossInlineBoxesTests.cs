using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;
using System.Linq;
using System.Threading.Tasks;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// Text that a line may not end inside is moved to the next line as a whole, also when inline elements split it
    /// (<see href="https://www.w3.org/TR/css-text-3/#line-break-details">css-text-3 §5.1</see>). The font is monospaced with an advance
    /// of 0.6em, so a width is a number of characters.
    /// </summary>
    public class GluedRunAcrossInlineBoxesTests
    {
        private static string Page(string body, string rule = "") =>
            LayoutHarness.Wrap($"<style>{BundledFonts.FontFaceRule(BundledFonts.Otf, "Mono", "font/otf")} {rule}</style>{body}");

        private static string Paragraph(string id, string html, int characters, string style) =>
            FormattableString.Invariant($"<p id='{id}' style='font:10pt Mono; width:{characters * 6 + 1}pt; {style}'>{html}</p>");

        private static async Task<CssBox> LayOut(string html, int characters, string style = "", string rule = "")
        {
            var (root, _) = await LayoutHarness.LayoutAsync(Page(Paragraph("p", html, characters, style), rule));
            return LayoutHarness.FindById(root, "p")!;
        }

        /// <summary>The text of each line, without its spaces.</summary>
        private static string[] Lines(CssBox box) =>
            [.. box.LineBoxes.Select(line => string.Concat(line.Words.Select(word => word.Text)).Replace("\n", "").Replace(" ", ""))];

        private static async Task AssertLines(string html, int characters, string[] expected, string style = "", string rule = "") =>
            Assert.Equal(expected, Lines(await LayOut(html, characters, style, rule)));

        [Theory]
        [InlineData("aaaa bbbb&nbsp;<b>cccccc</b>", "aaaa", "bbbb\u00a0cccccc")]
        [InlineData("aaaa bbbb “<b>cccccc</b>", "aaaabbbb", "“cccccc")]
        [InlineData("aaaa bbbb<b>cccccc</b>", "aaaa", "bbbbcccccc")]
        [InlineData("aaaa <b>bbbb</b>cccccc", "aaaa", "bbbbcccccc")]
        [InlineData("aaaa <b>bbbb</b><i>cccccc</i>", "aaaa", "bbbbcccccc")]
        [InlineData("aaaa <i><b>bbbb</b></i><u><s></s><b>ccc</b></u>ccc", "aaaa", "bbbbcccccc")]
        [InlineData("aaaa bbbb<b>cccc dd</b>", "aaaa", "bbbbcccc", "dd")]
        [InlineData("aaaa bbbb<!-- --><span style='display:none'>x y</span>cccccc", "aaaa", "bbbbcccccc")]
        [InlineData("aaaa bbbb<span style='position:absolute'>x y</span>cccccc", "aaaa", "bbbbcccccc")]
        public async Task TextSplitByElements_MovesToTheNextLineAsAWhole(string html, params string[] lines) =>
            await AssertLines(html, 11, lines);

        [Theory]
        [InlineData("aaaa bbbb[.] cc")]
        [InlineData("aaaa bbbb&nbsp;[cccc] dd")]
        [InlineData("aaaa bbbb “[cccc]” dd")]
        [InlineData("aa ([bbbb cccc]), dddd")]
        [InlineData("aaaa bb[cc][dd][ee]ff gg")]
        [InlineData("aa bb[cc dd]ee ff")]
        [InlineData("aaaa bb&shy;bb[cccc] dd")]
        [InlineData("aa bb/[cc]/dd/[ee] ff")]
        [InlineData("aaaa bbbb[”]")]
        [InlineData("aaaa bbbb”[ ]")]
        [InlineData("aaaa bbbb,[cc] dd")]
        public async Task Elements_DoNotChangeWhereLinesEnd(string text)
        {
            foreach (var style in new[] { "", "hanging-punctuation:allow-end", "hanging-punctuation:last", "direction:rtl", "white-space:pre-wrap", "overflow-wrap:break-word" })
            {
                var plain = await LinesAtEachWidth(text.Replace("[", "").Replace("]", ""), style);
                var split = await LinesAtEachWidth(text.Replace("[", "<span>").Replace("]", "</span>"), style);
                Assert.Equal(plain, split);
            }
        }

        /// <summary>The lines of <paramref name="html"/> in blocks from 3 to 20 characters wide.</summary>
        private static async Task<string[]> LinesAtEachWidth(string html, string style)
        {
            var widths = Enumerable.Range(3, 18).ToArray();
            var (root, _) = await LayoutHarness.LayoutAsync(Page(
                string.Concat(widths.Select(characters => Paragraph($"p{characters}", html, characters, style)))));
            return [.. widths.Select(characters => $"{characters} {style}: {string.Join("|", Lines(LayoutHarness.FindById(root, $"p{characters}")!))}")];
        }

        [Fact]
        public async Task TheEdgesOfTheElements_AreMeasured()
        {
            // 11 characters of text fit, and another two characters of padding do not.
            await AssertLines("aaaa bbb<b>ccc</b>", 11, ["aaaabbbccc"]);
            await AssertLines("aaaa bbb<b style='padding-left:12pt'>ccc</b>", 11, ["aaaa", "bbbccc"]);
            await AssertLines("aaaa bbb<b style='padding-right:12pt'>ccc</b>", 11, ["aaaa", "bbbccc"]);
            await AssertLines("aaaa <i style='padding-right:12pt'><b>bbb</b></i>ccc", 11, ["aaaa", "bbbccc"]);

            // The padding of an element that opens after the place where the line may end is not on the line.
            await AssertLines("aaaa bbb<i>ccc</i> <b style='padding-left:12pt'>dddd</b>", 11, ["aaaabbbccc", "dddd"]);
        }

        [Fact]
        public async Task AParentThatRepeatsItsEdges_IsMeasuredOnce()
        {
            const string html = "aaaa <i style='padding-right:12pt; box-decoration-break:clone'><b>bbb</b></i>ccc";
            await AssertLines(html, 13, ["aaaabbbccc"]);
            await AssertLines(html, 11, ["aaaa", "bbbccc"]);
        }

        [Fact]
        public async Task AWordThatCanBeHyphenated_IsSplitFirst()
        {
            await AssertLines("aaaa bbbb<b>ccc&shy;ccc</b>", 13, ["aaaabbbbccc-", "ccc"]);
            await AssertLines("aaaa bbbb<b>ccc&shy;ccc</b>", 12, ["aaaa", "bbbbcccccc"]);
            await AssertLines("aaaa bb&shy;bb<b>cccc</b>", 11, ["aaaabb-", "bbcccc"]);
            await AssertLines("aaaa bbbb<b>ccc&shy;ccc</b>", 13, ["aaaa", "bbbbcccccc"], "hyphenate-limit-chars:10");

            // The hyphen is not where the stop is, so the stop does not hang.
            await AssertLines("aaaa bbbb<b>ccc&shy;cc.</b>", 12, ["aaaa", "bbbbccccc."], "hanging-punctuation:allow-end");

            // Also when the line may not end before the word, or the word opens the line.
            await AssertLines("aaaa bbbb<b>ccc&shy;ccc</b><i>dddd</i>", 16, ["aaaabbbbccc-", "cccdddd"]);
            await AssertLines("ccc&shy;ccc<i>dddd</i>", 8, ["ccc-", "cccdddd"]);
        }

        [Theory]
        // 13 characters are 79pt, of which 25pt are left where the word in the element starts.
        [InlineData("hyphenate-limit-zone:60pt", "aaaa", "bbbbcccccc")]
        [InlineData("hyphenate-limit-zone:26pt", "aaaa", "bbbbcccccc")]
        [InlineData("hyphenate-limit-zone:24pt", "aaaabbbbccc-", "ccc")]
        [InlineData("hyphenate-limit-zone:40%", "aaaa", "bbbbcccccc")]
        [InlineData("hyphenate-limit-lines:0", "aaaa", "bbbbcccccc")]
        [InlineData("hyphenate-limit-lines:1", "aaaabbbbccc-", "ccc")]
        [InlineData("hyphens:none", "aaaa", "bbbbccc\u00adccc")]
        public async Task AWordThatMayNotBeHyphenatedThere_MovesWithTheText(string limit, params string[] lines) =>
            await AssertLines("aaaa bbbb<b>ccc&shy;ccc</b>", 13, lines, limit);

        [Fact]
        public async Task TheLinesBeforeIt_CountForTheLimitOfHyphenatedLines()
        {
            const string html = "aaaa bb&shy;bbbbb cc<b>dd&shy;dd</b>";
            await AssertLines(html, 8, ["aaaabb-", "bbbbb", "ccdddd"], "hyphenate-limit-lines:1");
            await AssertLines("aaaa bb&shy;bb cc<b>dd&shy;dd</b>", 8, ["aaaabb-", "bb", "ccdddd"], "hyphenate-limit-lines:1");
            await AssertLines("aaaa bb&shy;bb cc<b>dd&shy;dd</b>", 8, ["aaaabb-", "bbccdd-", "dd"]);
        }

        [Fact]
        public async Task TheEdgesBeforeAWord_CountForTheHyphenationZone()
        {
            // 15 characters are 91pt: 37pt are left after the b's, and 25pt inside the padding.
            const string html = "aaaa bbbb<b style='padding-left:12pt'>ccc&shy;ccc</b>";
            await AssertLines(html, 15, ["aaaa", "bbbbcccccc"], "hyphenate-limit-zone:30pt");
            await AssertLines(html, 15, ["aaaabbbbccc-", "ccc"], "hyphenate-limit-zone:20pt");
        }

        [Theory]
        // The bracket or quote that ends the block hangs, so it does not take the text before it along.
        [InlineData("aaaa bbbb<b style='hanging-punctuation:last'>”</b>", "aaaabbbb”")]
        [InlineData("aaaa bbbb<b style='hanging-punctuation:last'>”</b> <!-- --><i> </i><s style='display:none'>x</s>", "aaaabbbb”")]
        [InlineData("aaaa bbbb<b style='hanging-punctuation:last'>”</b> cc", "aaaa", "bbbb”cc")]
        [InlineData("aaaa bbbb<b style='hanging-punctuation:last'>”</b><i> cc</i>", "aaaa", "bbbb”cc")]
        [InlineData("aaaa bbbb<b style='hanging-punctuation:last; padding-right:1pt'>”</b>", "aaaa", "bbbb”")]
        [InlineData("aaaa bbbb<b>”</b>", "aaaa", "bbbb”")]
        public async Task AClosingQuoteAtTheEndOfTheBlock_Hangs(string html, params string[] lines) =>
            await AssertLines(html, 9, lines);

        [Fact]
        public async Task ACharacterFromAFallbackFont_HangsByItsWidthInThatFont()
        {
            // Mono has no glyph for the ideographic stop, and the one of the font it comes from is wider than a character of Mono.
            var rule = BundledFonts.FontFaceRule(BundledFonts.LineBreak, "Cjk", "font/ttf") + " #p { font-family: Mono, Cjk !important }";
            await AssertLines("aaaa bbbb<b>。</b>", 9, ["aaaabbbb。"], "hanging-punctuation:allow-end", rule);
            await AssertLines("aaaa bbbb。", 9, ["aaaabbbb。"], "hanging-punctuation:allow-end", rule);
            await AssertLines("aaaa bbbb<b>。</b>", 9, ["aaaa", "bbbb。"], rule: rule);
        }

        [Fact]
        public async Task AnElementThatTurnsHangingOff_IsMeasuredWhole()
        {
            await AssertLines("aaaa bbbb<b>”</b>", 9, ["aaaabbbb”"], "hanging-punctuation:last");
            await AssertLines("aaaa bbbb<b style='hanging-punctuation:none'>”</b>", 9, ["aaaa", "bbbb”"], "hanging-punctuation:last");
        }

        [Fact]
        public async Task WhatEndsTheText_LeavesItOnItsLine()
        {
            await AssertLines("aaaa bbbb<br><b>cccccc</b>", 11, ["aaaabbbb", "cccccc"]);
            await AssertLines("aaaa bbbb<b> cccccc</b>", 11, ["aaaabbbb", "cccccc"]);
            await AssertLines("aaaa bbbb<b style='display:inline-block; width:36pt'>cc</b>", 11, ["aaaabbbb", "cc"]);
        }

        [Fact]
        public async Task AFirstLineRule_KeepsTheLineItHad()
        {
            // The words that come next are not measured in the style of the rule yet, so they do not move the word before them.
            await AssertLines("aaaa bbbb<b>cccccc</b> dd ee<b>ffffffff</b>", 11, ["aaaabbbbcccccc", "dd", "eeffffffff"],
                rule: "#p::first-line { letter-spacing: 0.1pt }");
        }
    }
}
