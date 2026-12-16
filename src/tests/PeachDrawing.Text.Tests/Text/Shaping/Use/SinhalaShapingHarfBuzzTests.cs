using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PeachDrawing.Text.Internal.Fonts;
using PeachDrawing.Text.Internal.Fonts.OpenType;
using PeachDrawing.Text.Shaping;
using PeachDrawing.Text.Unicode;
using Xunit;

namespace PeachDrawing.Text.Tests.Text.Shaping.Use
{
    /// <summary>Sinhala, which the Universal Shaping Engine shapes, against HarfBuzz's glyphs and positions for the same font bytes.</summary>
    public partial class SinhalaShapingHarfBuzzTests
    {
        [Fact]
        public void MatchesHarfBuzz()
        {
            var descriptor = Load("sinhala");
            var failures = new List<string>();
            foreach (var (hex, expected) in Cases)
            {
                string actual = Shape(descriptor, Decode(hex));
                if (actual != expected)
                    failures.Add($"{hex}: expected {expected}, got {actual}");
            }

            Assert.True(failures.Count == 0, $"{failures.Count} of {Cases.Length}:\n" + string.Join('\n', failures.Take(60)));
        }

        [Fact]
        public void TwoPartVowelIsSplitAroundItsConsonant()
        {
            var descriptor = Load("sinhala");
            int kombuva = descriptor.CharCodeToGlyphIndex(new Rune(0x0DD9));
            int ka = descriptor.CharCodeToGlyphIndex(new Rune(0x0D9A));
            int aelaPilla = descriptor.CharCodeToGlyphIndex(new Rune(0x0DCF));

            var glyphs = descriptor.Shape(Decode("0D9A 0DDC"), Settings("කො"));

            Assert.Equal([kombuva, ka, aelaPilla], glyphs.Select(g => g.GlyphIndex));
        }

        /// <summary>As in HarfBuzz, a font made for no script in particular gets no Universal Shaping Engine.</summary>
        [Fact]
        public void FontWithOnlyADefaultScriptIsNotReordered()
        {
            var descriptor = Load("sinhala-default", renameSinhalaTo: "DFLT");
            int ka = descriptor.CharCodeToGlyphIndex(new Rune(0x0D9A));

            var glyphs = descriptor.Shape(Decode("0D9A 0DD9"), Settings("කෙ"));

            Assert.Equal(ka, glyphs[0].GlyphIndex);
        }

        private static OpenTypeDescriptor Load(string name, string? renameSinhalaTo = null)
        {
            byte[] data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "NotoSansSinhalaSubset.ttf"));
            if (renameSinhalaTo is not null)
                RenameScript(data, "sinh", renameSinhalaTo);
            return new OpenTypeDescriptor(name, name, FontFileData.GetOrCreateFrom(data).Fontface);
        }

        private static void RenameScript(byte[] data, string from, string to)
        {
            static int U16(byte[] d, int at) => d[at] << 8 | d[at + 1];
            static int U32(byte[] d, int at) => U16(d, at) << 16 | U16(d, at + 2);

            for (var i = 0; i < U16(data, 4); i++)
            {
                int entry = 12 + 16 * i;
                if (Encoding.ASCII.GetString(data, entry, 4) != "GSUB")
                    continue;

                int table = U32(data, entry + 8);
                int scripts = table + U16(data, table + 4);
                for (var j = 0; j < U16(data, scripts); j++)
                {
                    int record = scripts + 2 + 6 * j;
                    if (Encoding.ASCII.GetString(data, record, 4) == from)
                        Encoding.ASCII.GetBytes(to).CopyTo(data, record);
                }
            }
        }

        private static string Decode(string hex) => string.Concat(hex.Split(' ').Select(h => new Rune(Convert.ToInt32(h, 16)).ToString()));

        private static ShapeSettings Settings(string text) =>
            new(ScriptTag: "sinh", UseCategories: text.EnumerateRunes().Select(r => UniversalShaping.Classify(r.Value)).ToArray());

        private static string Shape(OpenTypeDescriptor descriptor, string text)
        {
            int zwj = descriptor.CharCodeToGlyphIndex(new Rune(0x200D)), zwnj = descriptor.CharCodeToGlyphIndex(new Rune(0x200C));
            return string.Join(' ', descriptor.Shape(text, Settings(text))
                .Where(g => g.GlyphIndex == 0 || g.GlyphIndex != zwj && g.GlyphIndex != zwnj)
                .Select(g => $"{g.GlyphIndex},{(int)g.XOffset},{(int)g.YOffset},{(int)(descriptor.GlyphIndexToWidth(g.GlyphIndex) + g.XAdvanceDelta)}"));
        }
    }
}
