using PeachDrawing.Text.Shaping;
using PeachDrawing.Text.Internal.Fonts;
using System.IO;
using System.Linq;
using PeachDrawing.Text.Internal.Fonts.OpenType;
using PeachPDF.Tests.TestSupport;
using PeachDrawing.Text.Internal.Text;
using PeachDrawing.Text.Internal.Text.Shaping.Use;
using Xunit;

namespace PeachDrawing.Text.Tests.Text.Shaping.Use
{
    /// <summary>
    /// ZWJ in Indic text as a caller shapes it (script tag and categories), against real HarfBuzz's glyphs (via <c>uharfbuzz</c>)
    /// for the same font files. HarfBuzz keeps a zero-advance glyph for the joiner, which this port leaves out; the other glyph ids and their
    /// order are HarfBuzz's.
    /// </summary>
    public class UseJoinerShapingCharacterizationTests
    {
        private static int[] ShapeGlyphIds(string font, string scriptTag, int[] codepoints)
        {
            var face = FontFileData.GetOrCreateFrom(File.ReadAllBytes(font)).Fontface;
            var descriptor = new OpenTypeDescriptor("joiner-test", "joiner-test", face);
            var text = string.Concat(codepoints.Select(cp => new System.Text.Rune(cp).ToString()));
            var categories = codepoints.Select(cp => UseCategoryClassifier.Classify(cp)).ToList();
            return [.. descriptor.Shape(text, new ShapeSettings(ScriptTag: scriptTag, UseCategories: categories)).Select(g => g.GlyphIndex)];
        }

        // KA, virama, ZWJ, SSA (and vowel sign I): the joiner asks for the half form, and the pre-base vowel still moves to the
        // front of the whole syllable. RA, virama, ZWJ, KA must not form a reph.
        [Theory]
        [InlineData(new[] { 0x915, 0x94D, 0x200D, 0x937 }, new[] { 20, 10 })]
        [InlineData(new[] { 0x915, 0x94D, 0x200D, 0x937, 0x93F }, new[] { 71, 20, 10 })]
        [InlineData(new[] { 0x915, 0x94D, 0x200D }, new[] { 20 })]
        [InlineData(new[] { 0x930, 0x94D, 0x200D, 0x915 }, new[] { 9, 15, 6 })]
        [InlineData(new[] { 0x930, 0x200D, 0x94D, 0x915 }, new[] { 9, 15, 6 })]
        [InlineData(new[] { 0x200D, 0x915 }, new[] { 6 })]
        public void Devanagari(int[] codepoints, int[] expected) =>
            Assert.Equal(expected, ShapeGlyphIds(BundledFonts.Devanagari, "deva", codepoints));

        [Theory]
        [InlineData(new[] { 0x995, 0x9CD, 0x200D, 0x9B7 }, new[] { 26, 11 })]
        [InlineData(new[] { 0x995, 0x9CD, 0x200D, 0x9B7, 0x9BF }, new[] { 57, 26, 11 })]
        [InlineData(new[] { 0x9B0, 0x9CD, 0x200D, 0x995 }, new[] { 10, 16, 6 })]
        public void Bengali(int[] codepoints, int[] expected) =>
            Assert.Equal(expected, ShapeGlyphIds(BundledFonts.Bengali, "beng", codepoints));

        [Theory]
        [InlineData(new[] { 0xA95, 0xACD, 0x200D, 0xAB7 }, new[] { 24, 9 })]
        [InlineData(new[] { 0xA95, 0xACD, 0x200D, 0xAB7, 0xABF }, new[] { 66, 24, 9 })]
        [InlineData(new[] { 0xAB0, 0xACD, 0x200D, 0xA95 }, new[] { 27, 5 })]
        [InlineData(new[] { 0xAB0, 0x200D, 0xACD, 0xA95 }, new[] { 8, 14, 5 })]
        public void Gujarati(int[] codepoints, int[] expected) =>
            Assert.Equal(expected, ShapeGlyphIds(BundledFonts.Gujarati, "gujr", codepoints));

        [Theory]
        [InlineData(new[] { 0xB95, 0xBCD, 0x200D, 0xBB7 }, new[] { 14, 8 })]
        [InlineData(new[] { 0xBB0, 0xBCD, 0x200D, 0xB95 }, new[] { 16, 5 })]
        [InlineData(new[] { 0xB95, 0xBCD, 0xBB0, 0xBC6 }, new[] { 14, 11, 7 })]
        public void Tamil(int[] codepoints, int[] expected) =>
            Assert.Equal(expected, ShapeGlyphIds(BundledFonts.Tamil, "taml", codepoints));
    }
}
