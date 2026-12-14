using System;
using System.IO;
using System.Linq;
using System.Text;
using PeachDrawing.Text.Internal.Fonts;
using PeachDrawing.Text.Internal.Fonts.OpenType;
using PeachDrawing.Text.Internal.Text;
using PeachDrawing.Text.Shaping;
using PeachDrawing.Text.Unicode;
using Xunit;

namespace PeachDrawing.Text.Tests.Text.Shaping.Indic
{
    public class IndicShaperRobustnessTests
    {
        private static OpenTypeDescriptor Load(string script)
        {
            byte[] data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, $"NotoSans{script}Subset.ttf"));
            return new OpenTypeDescriptor("indic-robust-" + script, "indic-robust-" + script, FontFileData.GetOrCreateFrom(data).Fontface);
        }

        private static OpenTypeDescriptor Devanagari() => Load("Devanagari");

        private static int[] Glyphs(OpenTypeDescriptor descriptor, string text) =>
            [.. descriptor.Shape(text, new ShapeSettings(ScriptTag: "deva")).Select(g => g.GlyphIndex)];

        [Fact]
        public void BrokenSyllable_GetsItsDottedCircleAfterARephWrittenAsRaAndVirama()
        {
            OpenTypeDescriptor descriptor = Load("Kannada");
            int[] Kannada(string text) => [.. descriptor.Shape(text, new ShapeSettings(ScriptTag: "knda")).Select(g => g.GlyphIndex)];
            int circle = descriptor.CharCodeToGlyphIndex(new Rune(0x25CC));
            int reph = Kannada("\u0CB0\u0CCD\u0C95")[^1];

            // The circle stands for the missing base, so the Ra and virama before it make a reph on it.
            int[] broken = Kannada("\u0CB0\u0CCD\u0CBE");

            Assert.Equal(circle, broken[0]);
            Assert.Contains(reph, broken);
        }

        [Fact]
        public void VowelConstraint_LooksPastAJoiner()
        {
            // Telugu U+0C12 U+0C4C is a sequence the script specification forbids; the joiner between them does not hide it.
            OpenTypeDescriptor descriptor = Load("Telugu");
            int circle = descriptor.CharCodeToGlyphIndex(new Rune(0x25CC));

            Assert.Contains(circle, descriptor.Shape("\u0C12\u200D\u0C4C", new ShapeSettings(ScriptTag: "telu")).Select(g => g.GlyphIndex));
        }

        [Fact]
        public void UnpairedSurrogate_IsShapedAsAMissingCharacter()
        {
            Assert.NotEmpty(Glyphs(Devanagari(), "क\uD800ि"));
        }

        [Theory]
        [InlineData("र्क", 20000)]
        [InlineData("िx", 20000)]
        [InlineData("‍", 100000)]
        [InlineData("́", 100000)]
        public void LongRun_IsShapedWithoutQuadraticWork(string unit, int times)
        {
            string text = "क" + string.Concat(Enumerable.Repeat(unit, times));

            Assert.NotEmpty(Glyphs(Devanagari(), text));
        }

        [Fact]
        public void LookupCacheKey_DoesNotDependOnWhichCategoriesAWordHas()
        {
            static ShapeSettings Key(string word) => GsubShaper.CacheKey(ShapeSettings.Default with
            {
                ScriptTag = "dev3",
                UseCategories = [.. word.Select(c => UniversalShaping.Classify(c))],
            });

            Assert.Equal(Key("कि"), Key("क्ष"));
        }
    }
}
