using PeachDrawing.PDF.Engine;
using PeachPDF.Tests.TestSupport;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace PeachPDF.Tests.Integration
{
    /// <summary>
    /// How a word separator reaches the PDF: shown straight after the word before it, from where that
    /// word left the pen, so the following word's <c>Td</c> - relative to the text line, which showing
    /// text does not move - is the one written without separators; and mapped to U+0020 even where the
    /// font draws U+00A0 with the same glyph. The painter-level placement is covered by
    /// <see cref="WordSeparatorGlyphTests"/>.
    /// </summary>
    public class WordSeparatorPdfOutputTests
    {
        // Liberation Sans puts the space at glyph 3.
        private const string SpaceShow = "<0003> Tj";

        private static readonly Regex TextLineMove = new(@"-?[\d.]+ -?[\d.]+ Td", RegexOptions.Compiled);

        [Fact]
        public async Task Separator_IsShownStraightAfterThePreviousWord_WithoutATdOfItsOwn()
        {
            var pdf = await RenderAsync("<p>Premium Widget costs</p>");

            Assert.Equal(2, Count(pdf, SpaceShow));
            Assert.Equal(3, TextLineMove.Matches(pdf).Count);
            Assert.Matches(@"Td <[0-9A-F]+> Tj\n<0003> Tj\n-?[\d.]+ -?[\d.]+ Td <[0-9A-F]+> Tj\n<0003> Tj\n", pdf);
        }

        [Fact]
        public async Task JustifiedLines_ShowEverySeparatorAtThePen()
        {
            // The widened gap is all after the space, so the space still starts where the word ends.
            var pdf = await RenderAsync(
                """<p style="width:150pt; text-align:justify">Pack my box with five dozen liquor jugs before noon today, please.</p>""");

            // Three lines - "Pack my box with five", "dozen liquor jugs before", "noon today, please." -
            // and no separator in front of the word that opens one.
            Assert.Equal(9, Count(pdf, SpaceShow));
            Assert.DoesNotContain("Td " + SpaceShow, pdf);
        }

        [Fact]
        public async Task ArabicLetterDrawnWithSeparateDotGlyphs_CarriesItsExactTextAsActualText()
        {
            // BEH, YEH and TEH share one body glyph and differ in their dot glyphs, so one ToUnicode destination
            // per glyph cannot tell them apart; each run says what it is instead.
            var pdf = await RenderAsync("<p dir=\"rtl\">بيت</p><p>abc</p>", BundledFonts.Arabic);
            var content = Content(pdf);

            Assert.Contains("/Span<</ActualText <FEFF0628064A062A>>>BDC\n", content);
            Assert.Equal(1, Count(content, "/ActualText"));
            Assert.Equal(1, Count(content, "EMC\n"));
        }

        [Fact]
        public async Task ArabicLettersSharingABodyGlyph_AreDrawnWithACodeEachAndMappedBackThroughCidToGidMap()
        {
            // BEH, YEH and TEH can share one body glyph; with one ToUnicode destination per code, extraction swapped them. The
            // later ones are written with codes of their own, which the descendant font maps back to the glyph.
            var pdf = await RenderAsync("<p dir=\"rtl\">\u0628 \u0628\u0644 \u0644\u0628\u0644 \u0644\u0628</p><p dir=\"rtl\">\u062A \u062A\u0644 \u0644\u062A\u0644 \u0644\u062A</p><p dir=\"rtl\">\u062B \u062B\u0644 \u0644\u062B\u0644 \u0644\u062B</p><p dir=\"rtl\">\u0646 \u0646\u0644 \u0644\u0646\u0644 \u0644\u0646</p><p dir=\"rtl\">\u064A \u064A\u0644 \u0644\u064A\u0644 \u0644\u064A</p>", BundledFonts.Arabic);

            Assert.Matches(@"/CIDToGIDMap \d+ 0 R", pdf);
            Assert.Matches(@"<FFFF><FFFF><[0-9A-F]{4}>", pdf);
        }

        [Fact]
        public async Task SeparatorAfterAnInlineBackground_IsPositionedOnItsOwn()
        {
            // The span's background is drawn between "a" and the separator in front of "b", so the
            // pen "a" left is no longer the current text position to continue from.
            var pdf = await RenderAsync("""<p>a <span style="background:yellow">b</span></p>""");

            Assert.Equal(1, Count(pdf, SpaceShow));
            Assert.Contains("Td " + SpaceShow, pdf);
        }

        [Fact]
        public async Task SeparatorAfterAHiddenWord_IsPositionedOnItsOwn()
        {
            // "b" draws nothing, so "a" left the pen in the a|b gap; the space in front of "c" belongs in
            // the b|c gap and must not continue from there.
            var pdf = await RenderAsync("""<p>a <span style="visibility:hidden">bbbb</span> c</p>""");

            Assert.Equal(1, Count(pdf, SpaceShow));
            Assert.Contains("Td " + SpaceShow, pdf);
        }

        [Fact]
        public async Task SeparatorAfterASyntheticItalicSwitch_StaysAtThePen()
        {
            // The first word in and the first word out of synthetic italic each set the text matrix with
            // Tm rather than Td; the pen they leave is still continued from. Source Sans 3 has no italic
            // face anywhere, so the italic is synthesized (its space is glyph 1).
            var pdf = await RenderAsync("<p>a <em>b c</em> d e</p>", BundledFonts.Ttf);

            Assert.Equal(4, Count(pdf, "<0001> Tj"));
            Assert.DoesNotContain("Td <0001> Tj", pdf);
            Assert.Equal(2, Regex.Matches(pdf, @"Tm\n<[0-9A-F]+> Tj\n<0001> Tj\n").Count);
        }

        [Fact]
        public async Task SeparatorBeforeARaisedWord_IsPositionedOnItsOwn()
        {
            // Half an em up is further than a separator may sit from the pen's baseline, so it gets its
            // own position on the raised word's baseline.
            var pdf = await RenderAsync("""<p>a <span style="vertical-align:6pt">b</span></p>""");

            Assert.Contains("Td " + SpaceShow, pdf);
        }

        [Fact]
        public async Task SeparatorBeforeASlightlyRaisedWord_StaysAtThePen()
        {
            // A raise of less than a quarter of an em (2.75pt at the 11pt default): an inkless glyph that
            // close still reads as part of the line, and continuing the pen keeps the next Td unchanged.
            // (vertical-align: super is a third of an em, as in the browsers, so it is no longer "slight".)
            var pdf = await RenderAsync("""<p>a <span style="vertical-align:1.5pt">b</span></p>""");

            Assert.Matches(@"Td <0044> Tj\n<0003> Tj\n", pdf);
        }

        [Fact]
        public async Task KernedWord_LeavesThePenWhereItsSeparatorStarts()
        {
            // "AV" kerns, so "AVA" is drawn glyph by glyph; the separator after it continues from the
            // last of those glyphs.
            var pdf = await RenderAsync("<p>AVA bb</p>");

            Assert.True(TextLineMove.Matches(pdf).Count > 2, "the kerned word must be drawn glyph by glyph");
            Assert.Matches(@"Td <[0-9A-F]{4}> Tj\n<0003> Tj\n", pdf);
            Assert.DoesNotContain("Td " + SpaceShow, pdf);
        }

        [Theory]
        // the no-break space drawn after the ordinary spaces...
        [InlineData("<p>first second third&nbsp;fourth fifth</p><p>sixth seventh&nbsp;eighth</p>")]
        // ...and before them
        [InlineData("<p>first&nbsp;second third fourth fifth</p><p>sixth seventh eighth</p>")]
        public async Task NoBreakSpaceSharingTheSpaceGlyph_LeavesWordBreaksMappedToSpace(string body)
        {
            // Source Sans 3 draws U+00A0 with its space glyph (glyph 1). That glyph has one ToUnicode
            // destination, and every word separator is shown with it: were it U+00A0, every word break
            // of the document would extract as one.
            var pdf = await RenderAsync(body, BundledFonts.Ttf);

            var toUnicode = Regex.Match(pdf, @"beginbfrange(.*?)endbfrange", RegexOptions.Singleline).Groups[1].Value;
            Assert.Contains("<0001><0001><0020>", toUnicode);
            Assert.DoesNotContain("<00A0>", toUnicode);
            // Four word separators and two no-break spaces, all the one glyph.
            Assert.Equal(6, Count(pdf, "<0001> Tj"));
        }

        [Fact]
        public async Task TaggedPdf_ShowsEverySeparatorInsideMarkedContent()
        {
            var pdf = await RenderAsync("<p>a b</p><p>c <em>d</em> e</p>", tagged: true);

            // a␠b, c␠d and d␠e.
            Assert.Equal(3, Count(pdf, SpaceShow));
            var depth = 0;
            foreach (var line in Content(pdf).Split('\n'))
            {
                if (line.EndsWith("BDC")) depth++;
                else if (line == "EMC") depth--;
                else if (line.EndsWith(" Tj")) Assert.True(depth > 0, $"'{line}' is outside marked content");
            }

            Assert.Equal(0, depth);
        }

        [Fact]
        public async Task SeparatorBetweenANumberAndARightToLeftRun_FollowsTheNumberInItsTextRun()
        {
            // The run after "42" is right-to-left, so its first word is painted at the far end of it. The
            // space is anchored beside "42" (where the layout reserved it) and so continues that word's own
            // text-showing operator; anchored against the next word it needed a Td of its own.
            var pdf = await RenderAsync("""<p>42 <bdo dir="rtl">ab cd</bdo></p>""");

            Assert.Equal(2, Count(pdf, SpaceShow));
            Assert.Matches(@"Td <[0-9A-F]+> Tj\n<0003> Tj\n", pdf);
        }

        [Fact]
        public async Task SeparatorBetweenANumberAndARightToLeftRun_InARightToLeftParagraph_IsStillShown()
        {
            var pdf = await RenderAsync("""<p dir="rtl">42 <bdo dir="rtl">ab cd</bdo></p>""");

            Assert.Equal(2, Count(pdf, SpaceShow));
        }

        [Fact]
        public async Task LetterSpacing_MovesEachGlyphOfAKernedWord()
        {
            // A kerned word is shown one absolutely placed glyph at a time (a Tc cannot move the next one), so its
            // letter-spacing has to be in each placement: layout counts it in the word's width (issue: the next
            // word overran a kerned word drawn wider than it was laid out).
            var plain = Content(await RenderAsync("<p style=\"letter-spacing:0\">AVATAR</p>"));
            var tight = Content(await RenderAsync("<p style=\"letter-spacing:-4px\">AVATAR</p>"));

            var plainMoves = GlyphMoves(plain);
            var tightMoves = GlyphMoves(tight);

            Assert.True(plainMoves.Count >= 5, "the kerned word is placed glyph by glyph");
            Assert.Equal(plainMoves.Count, tightMoves.Count);
            for (var i = 1; i < plainMoves.Count; i++)
                Assert.Equal(-3d, tightMoves[i] - plainMoves[i], 2); // -4px = -3pt
        }

        private static List<double> GlyphMoves(string content) =>
            Regex.Matches(content, @"(-?[\d.]+) -?[\d.]+ Td <[0-9A-F]{4}> Tj")
                .Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
                .ToList();

        // ─── Helpers ─────────────────────────────────────────────────────────────

        private static async Task<string> RenderAsync(string body, string? fontPath = null, bool tagged = false)
        {
            fontPath ??= BundledFonts.LiberationSans;
            var generator = new PdfGenerator();
            await using (var stream = File.OpenRead(fontPath))
                await generator.AddFontFromStream(stream);
            var family = TypefaceFixtures.FamilyNameOf(fontPath);

            var html = $"<!DOCTYPE html><html><head><style>body {{ font-family: '{family}'; font-size: 12pt }}</style></head><body>{body}</body></html>";
            var config = new PdfGenerateConfig { PageSize = PageSize.A4, CompressContentStreams = false, EnableTaggedPdf = tagged };
            using var output = new MemoryStream();
            (await generator.GeneratePdf(html, config)).Save(output);
            return Encoding.Latin1.GetString(output.ToArray());
        }

        /// <summary>Every page content stream holding text, joined.</summary>
        private static string Content(string pdf) =>
            string.Join("\n", Regex.Matches(pdf, @"stream\r?\n(.*?)endstream", RegexOptions.Singleline)
                .Select(m => m.Groups[1].Value)
                .Where(s => s.Contains("BT\n")));

        private static int Count(string text, string token) => Regex.Matches(text, Regex.Escape(token)).Count;
    }
}
