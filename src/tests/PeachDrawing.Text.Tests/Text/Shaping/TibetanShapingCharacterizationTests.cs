using PeachDrawing.Text.Shaping;
using PeachDrawing.Text.Internal.Fonts;
using System.IO;
using System.Linq;
using PeachDrawing.Text.Internal.Fonts.OpenType;
using PeachPDF.Tests.TestSupport;
using Xunit;

namespace PeachDrawing.Text.Tests.Text.Shaping
{
    /// <summary>
    /// Real-font characterization for Tibetan stacking: PeachBrackets shapes a Tibetan run with the
    /// "tibt" script tag and no USE categories, and the font's subjoined-consonant ligatures live in
    /// abvs/blws. Every expected glyph ID was cross-checked against HarfBuzz (HarfBuzzSharp 8.3.1.1)
    /// for this exact font file.
    /// </summary>
    public class TibetanShapingCharacterizationTests
    {
        private static int[] ShapeGlyphIds(string text)
        {
            var face = FontFileData.GetOrCreateFrom(File.ReadAllBytes(BundledFonts.Tibetan)).Fontface;
            var descriptor = new OpenTypeDescriptor("tibetan-test", "tibetan-test", face);
            return [.. descriptor.Shape(text, new ShapeSettings(ScriptTag: "tibt")).Select(g => g.GlyphIndex)];
        }

        [Fact]
        public void SubjoinedKaUnderSa_StacksIntoOneGlyph()
        {
            // SA + SUBJOINED KA (སྐ) - HarfBuzz: [glyph 40].
            Assert.Equal([40], ShapeGlyphIds("\u0F66\u0F90"));
        }

        [Fact]
        public void SubjoinedKaUnderRa_UsesTheRagoGlyph()
        {
            // RA + SUBJOINED KA (རྐ) - HarfBuzz: [glyph 33].
            Assert.Equal([33], ShapeGlyphIds("\u0F62\u0F90"));
        }

        [Fact]
        public void StackWithVowelSignU_LigatesTheWholeStack()
        {
            // SA + SUBJOINED KA + VOWEL SIGN U (སྐུ) - HarfBuzz: [glyph 41].
            Assert.Equal([41], ShapeGlyphIds("\u0F66\u0F90\u0F74"));
        }

        [Fact]
        public void Word_MatchesHarfBuzz()
        {
            // བོད་སྐད - HarfBuzz: [5, 48, 4, 44, 40, 4].
            Assert.Equal([5, 48, 4, 44, 40, 4], ShapeGlyphIds("\u0F56\u0F7C\u0F51\u0F0B\u0F66\u0F90\u0F51"));
        }
    }
}
