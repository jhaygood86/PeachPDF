using PeachDrawing.Text.Shaping;
using PeachDrawing.Text.Internal.Fonts;
using System.Collections.Generic;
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
    /// The Devanagari features HarfBuzz's Indic shaper confines to part of a syllable, shaped with a
    /// font (<see cref="BundledFonts.IndicMaskedFeatures"/>) whose `half`, `pstf` and `rphf` lookups
    /// have no context of their own, as Nirmala UI's do: only the shaper keeps them where they belong.
    /// Every expected glyph sequence is HarfBuzz's own output for this font.
    /// </summary>
    public class IndicMaskedFeatureTests
    {
        private const int Ka = 0x0915;
        private const int Ssa = 0x0937;
        private const int Ra = 0x0930;
        private const int Ya = 0x092F;
        private const int Virama = 0x094D;
        private const int Visarga = 0x0903;
        private const int Ta = 0x0924;
        private const int Pa = 0x092A;
        private const int Nukta = 0x093C;
        private const int Zwj = 0x200D;
        private const int Zwnj = 0x200C;

        private const int KaGlyph = 1;
        private const int SsaGlyph = 2;
        private const int RaGlyph = 3;
        private const int YaGlyph = 4;
        private const int ViramaGlyph = 5;
        private const int VisargaGlyph = 6;
        private const int KaHalfGlyph = 7;
        private const int RephGlyph = 9;
        private const int YaPstfGlyph = 10;
        private const int KaRaGlyph = 11;
        private const int TaGlyph = 12;
        private const int PaGlyph = 13;
        private const int NuktaGlyph = 14;
        private const int TaHalfGlyph = 15;
        private const int PaHalfGlyph = 16;

        private static IReadOnlyList<PlacedGlyph> Shape(params int[] codepoints)
        {
            var face = FontFileData.GetOrCreateFrom(File.ReadAllBytes(BundledFonts.IndicMaskedFeatures)).Fontface;
            var descriptor = new OpenTypeDescriptor("indic-masked-test", "indic-masked-test", face);
            var text = string.Concat(codepoints.Select(cp => new System.Text.Rune(cp).ToString()));
            var categories = codepoints.Select(cp => UseCategoryClassifier.Classify(cp)).ToList();
            return descriptor.Shape(text, new ShapeSettings(ScriptTag: "deva", UseCategories: categories));
        }

        private static int[] GlyphIds(params int[] codepoints) => [.. Shape(codepoints).Select(g => g.GlyphIndex)];

        [Fact]
        public void ConsonantBeforeAnotherConsonant_TakesItsHalfForm()
        {
            Assert.Equal([KaHalfGlyph, SsaGlyph], GlyphIds(Ka, Virama, Ssa));
        }

        [Fact]
        public void WordFinalVirama_StaysAVisibleVirama()
        {
            // महान् and तत् end in a consonant with a visible virama, not a half form.
            Assert.Equal([KaGlyph, ViramaGlyph], GlyphIds(Ka, Virama));
        }

        [Fact]
        public void ViramaBeforeZwnj_StaysAVisibleVirama()
        {
            // क्‌ष: the ZWNJ ends the syllable, so the ka is a base with a visible virama.
            Assert.Equal([KaGlyph, ViramaGlyph, SsaGlyph], GlyphIds(Ka, Virama, Zwnj, Ssa));
        }

        [Fact]
        public void ViramaBeforeZwj_AsksForTheHalfForm()
        {
            Assert.Equal([KaHalfGlyph, SsaGlyph], GlyphIds(Ka, Virama, Zwj, Ssa));
        }

        [Fact]
        public void ZwjBetweenViramaAndRa_BlocksTheRakarConjunct()
        {
            Assert.Equal([KaRaGlyph], GlyphIds(Ka, Virama, Ra));
            Assert.Equal([KaHalfGlyph, RaGlyph], GlyphIds(Ka, Virama, Zwj, Ra));
        }

        [Fact]
        public void LeadingRaBeforeAConsonant_BecomesARephAfterTheBase()
        {
            Assert.Equal([KaGlyph, RephGlyph], GlyphIds(Ra, Virama, Ka));
        }

        [Fact]
        public void WordFinalRaVirama_IsNoReph()
        {
            Assert.Equal([RaGlyph, ViramaGlyph], GlyphIds(Ra, Virama));
        }

        [Fact]
        public void YaAfterTheBase_TakesItsPostBaseForm()
        {
            Assert.Equal([KaGlyph, YaPstfGlyph], GlyphIds(Ka, Virama, Ya));
        }

        [Fact]
        public void YaBeforeTheBase_TakesNoPostBaseForm()
        {
            // क्य्ष: the ssa is the base, so the ya before it keeps its virama.
            Assert.Equal([KaHalfGlyph, YaGlyph, ViramaGlyph, SsaGlyph], GlyphIds(Ka, Virama, Ya, Virama, Ssa));
        }

        [Theory]
        [InlineData(new[] { Ta, Virama, Ssa }, new[] { TaHalfGlyph, ViramaGlyph, SsaGlyph })]
        [InlineData(new[] { Ta, Virama }, new[] { TaGlyph, ViramaGlyph })]
        public void AHalfFormFromASingleSubstitution_IsTakenOnlyBeforeTheBase(int[] codepoints, int[] expected)
        {
            Assert.Equal(expected, GlyphIds(codepoints));
        }

        [Theory]
        [InlineData(new[] { Pa, Virama, Ssa }, new[] { PaHalfGlyph, ViramaGlyph, SsaGlyph })]
        [InlineData(new[] { Pa, Virama }, new[] { PaGlyph, ViramaGlyph })]
        public void AHalfFormFromAChainingContext_IsTakenOnlyBeforeTheBase(int[] codepoints, int[] expected)
        {
            Assert.Equal(expected, GlyphIds(codepoints));
        }

        [Fact]
        public void NuktaBetweenTheConsonantAndItsVirama_StillLeavesItBeforeTheBase()
        {
            Assert.Equal([TaHalfGlyph, NuktaGlyph, ViramaGlyph, SsaGlyph], GlyphIds(Ta, Nukta, Virama, Ssa));
        }

        [Fact]
        public void Visarga_KeepsItsOwnAdvance()
        {
            // HarfBuzz's Indic shaper zeroes no mark's advance, so कः is as wide as ka plus the visarga.
            var visarga = Shape(Ka, Visarga)[1];

            Assert.Equal(VisargaGlyph, visarga.GlyphIndex);
            Assert.Equal(0, visarga.XAdvanceDelta);
            Assert.Equal(0, visarga.XOffset);
        }
    }
}
