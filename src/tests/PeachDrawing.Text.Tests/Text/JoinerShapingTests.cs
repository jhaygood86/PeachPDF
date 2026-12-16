using System.Linq;
using PeachDrawing.Text.Shaping;
using PeachPDF.Tests.TestSupport;
using Xunit;

namespace PeachDrawing.Text.Tests.Text
{
    /// <summary>
    /// A ZWJ or ZWNJ the font has its own glyph for, which in many fonts is a visible mark: it is drawn only if a lookup
    /// substituted it.
    /// </summary>
    public class JoinerShapingTests
    {
        [Theory]
        [InlineData("\u200C")]
        [InlineData("\u200D")]
        public void MappedJoinerThatNothingSubstitutesIsNotEmitted(string joiner)
        {
            var typeface = TypefaceFixtures.Shared(BundledFonts.Math);
            // The premise: without a glyph of its own the joiner would be hidden whatever this test is about.
            Assert.True(typeface.TryMapRune(new System.Text.Rune(joiner[0]), out var mapped) && mapped != 0);

            var plain = typeface.ShapeGlyphs("ab", ShapeSettings.Default);
            var joined = typeface.ShapeGlyphs("a" + joiner + "b", ShapeSettings.Default);

            Assert.Equal(plain.Select(g => (g.GlyphIndex, g.XAdvanceDelta, g.XOffset)), joined.Select(g => (g.GlyphIndex, g.XAdvanceDelta, g.XOffset)));
            Assert.Equal([0, 2], joined.Select(g => g.ClusterStart));
        }

        [Fact]
        public void JoinerThatALigatureConsumesStillJoinsAndAnUnusedOneIsNotEmitted()
        {
            var typeface = TypefaceFixtures.Shared(BundledFonts.ColorEmojiSequences);
            const string whiteFlag = "\U0001F3F3️";
            const string rainbow = "\U0001F308";

            // White flag, ZWJ, rainbow is one glyph of the font's.
            var sequence = typeface.ShapeGlyphs(whiteFlag + "\u200D" + rainbow, ShapeSettings.Default);
            Assert.Single(sequence);

            // Rainbow, ZWJ, rainbow is no sequence of the font's, so only the two pictures are left.
            var unused = typeface.ShapeGlyphs(rainbow + "\u200D" + rainbow, ShapeSettings.Default);
            var picture = Assert.Single(typeface.ShapeGlyphs(rainbow, ShapeSettings.Default)).GlyphIndex;
            Assert.Equal([picture, picture], unused.Select(g => g.GlyphIndex));
        }

        [Theory]
        [InlineData("\u200C")]
        [InlineData("\u200D")]
        public void KerningLooksPastAJoinerThatIsNotDrawn(string joiner)
        {
            var typeface = TypefaceFixtures.Shared(BundledFonts.Math);
            var kerned = typeface.ShapeGlyphs("AV", ShapeSettings.Default);
            // The premise: the font kerns this pair.
            Assert.NotEqual(0, kerned[0].XAdvanceDelta);

            var joined = typeface.ShapeGlyphs("A" + joiner + "V", ShapeSettings.Default);

            Assert.Equal(kerned.Select(g => (g.GlyphIndex, g.XAdvanceDelta)), joined.Select(g => (g.GlyphIndex, g.XAdvanceDelta)));
        }

        [Fact]
        public void MappedSoftHyphenIsStillEmitted()
        {
            var typeface = TypefaceFixtures.Shared(BundledFonts.Math);
            Assert.True(typeface.TryMapRune(new System.Text.Rune(0x00AD), out var softHyphen) && softHyphen != 0);

            var glyphs = typeface.ShapeGlyphs("a\u00ADb", ShapeSettings.Default);

            Assert.Equal(3, glyphs.Count);
            Assert.Equal(softHyphen, glyphs[1].GlyphIndex);
        }
    }
}
