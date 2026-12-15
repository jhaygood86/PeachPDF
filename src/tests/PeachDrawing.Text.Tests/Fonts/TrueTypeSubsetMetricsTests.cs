using PeachDrawing.Text.Export;
using PeachPDF.Tests.TestSupport;
using System.Text;

namespace PeachDrawing.Text.Tests.Fonts
{
    /// <summary>
    /// The horizontal metrics of an embedded TrueType subset. A PDF takes every advance from the font dictionary's /W array, so the
    /// subset only has to carry metrics for the glyphs it draws: the rest are zero, as in a Chrome or HarfBuzz subset, which costs a
    /// few bytes once compressed instead of the source font's whole <c>hmtx</c>. A CID-keyed subset also ends at the highest glyph it
    /// draws, so <c>maxp</c>, <c>hhea</c>, <c>hmtx</c> and <c>loca</c> all shrink together and stay consistent.
    /// </summary>
    public class TrueTypeSubsetMetricsTests
    {
        private static Typeface Load(string path)
        {
            var set = new FontSet();
            var family = set.AddFile(path, new AddOptions { FamilyName = "Metrics-" + Guid.NewGuid().ToString("N") });
            Assert.True(family.TryMatch(new TypefaceQuery(), out var match));
            return match.Typeface;
        }

        /// <summary>The tables of a TrueType file, and the metrics a renderer resolves from them.</summary>
        private sealed class Sfnt(byte[] bytes)
        {
            private readonly byte[] _b = bytes;
            private readonly Dictionary<string, (int Offset, int Length)> _tables = Read(bytes);

            private static Dictionary<string, (int, int)> Read(byte[] b)
            {
                var tables = new Dictionary<string, (int, int)>();
                int count = (b[4] << 8) | b[5];
                for (int i = 0; i < count; i++)
                {
                    int at = 12 + i * 16;
                    tables[Encoding.ASCII.GetString(b, at, 4)] = (I32(b, at + 8), I32(b, at + 12));
                }

                return tables;
            }

            private static int I32(byte[] b, int at) => (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];
            private int U16(int at) => (_b[at] << 8) | _b[at + 1];
            private int I16(int at) => (short)U16(at);

            public bool Has(string tag) => _tables.ContainsKey(tag);
            public int Length(string tag) => _tables[tag].Length;
            public int NumGlyphs => U16(_tables["maxp"].Offset + 4);
            public int NumberOfHMetrics => U16(_tables["hhea"].Offset + 34);

            /// <summary>The advance and left side bearing of a glyph, past numberOfHMetrics the last advance repeating.</summary>
            public (int Advance, int Lsb) Metrics(int glyph)
            {
                int hmtx = _tables["hmtx"].Offset;
                int n = NumberOfHMetrics;
                int advance = U16(hmtx + 4 * Math.Min(glyph, n - 1));
                int lsb = glyph < n ? I16(hmtx + 4 * glyph + 2) : I16(hmtx + 4 * n + 2 * (glyph - n));
                return (advance, lsb);
            }

            public int[] Loca()
            {
                int loca = _tables["loca"].Offset;
                bool longOffsets = I16(_tables["head"].Offset + 50) != 0;
                int entries = _tables["loca"].Length / (longOffsets ? 4 : 2);
                var offsets = new int[entries];
                for (int i = 0; i < entries; i++)
                    offsets[i] = longOffsets ? I32(_b, loca + i * 4) : U16(loca + i * 2) * 2;
                return offsets;
            }
        }

        /// <summary>Every table of the subset agrees on how many glyphs there are, as a strict parser (OTS, fontTools) requires.</summary>
        private static void AssertConsistent(Sfnt subset)
        {
            int numGlyphs = subset.NumGlyphs;
            int metrics = subset.NumberOfHMetrics;
            Assert.InRange(metrics, 1, numGlyphs);
            Assert.Equal(4 * metrics + 2 * (numGlyphs - metrics), subset.Length("hmtx"));

            int[] loca = subset.Loca();
            Assert.Equal(numGlyphs + 1, loca.Length);
            for (int i = 0; i < numGlyphs; i++)
                Assert.True(loca[i] <= loca[i + 1], $"loca must not decrease at glyph {i}");
            Assert.True(loca[numGlyphs] <= subset.Length("glyf"));
        }

        /// <summary>
        /// The glyphs a subset draws, after the composite closure: those asked for, the components their outlines are made of, and
        /// .notdef.
        /// </summary>
        private static HashSet<int> Drawn(Sfnt subset, IEnumerable<int> asked)
        {
            var drawn = new HashSet<int>(asked) { 0 };
            int[] loca = subset.Loca();
            for (int i = 0; i + 1 < loca.Length; i++)
            {
                if (loca[i + 1] > loca[i])
                    drawn.Add(i);
            }

            return drawn;
        }

        private static int[] GlyphsOf(Typeface face, string text)
        {
            var glyphs = new List<int>();
            foreach (var rune in text.EnumerateRunes())
            {
                Assert.True(face.TryMapRune(rune, out var glyph), $"the font maps {rune}");
                glyphs.Add(glyph);
            }

            return [.. glyphs];
        }

        [Fact]
        public void ACidSubset_KeepsTheMetricsOfTheGlyphsItDraws_AndZeroesTheRest()
        {
            var face = Load(BundledFonts.Ttf);
            var source = new Sfnt(File.ReadAllBytes(BundledFonts.Ttf));
            // 'Å' and 'é' are composites in Source Sans 3, so their components are drawn too
            int[] asked = GlyphsOf(face, "Invoice 42 Åé");

            var subset = new Sfnt(TypefaceExporter.ExportSubset(face, asked, keepCharacterMap: false).Data.ToArray());

            AssertConsistent(subset);
            var drawn = Drawn(subset, asked);
            Assert.Equal(drawn.Max() + 1, subset.NumGlyphs);
            for (int glyph = 0; glyph < subset.NumGlyphs; glyph++)
            {
                if (drawn.Contains(glyph))
                    Assert.Equal(source.Metrics(glyph), subset.Metrics(glyph));
                else
                    Assert.Equal((0, 0), subset.Metrics(glyph));
            }
        }

        [Fact]
        public void ACidSubset_OfAGlyphPastNumberOfHMetrics_KeepsTheAdvanceThatGlyphRepeats()
        {
            // Noto Sans JP's subset has 104 glyphs and 100 full metrics: glyphs 100 to 103 repeat glyph 99's advance
            var face = Load(BundledFonts.Cjk);
            var source = new Sfnt(File.ReadAllBytes(BundledFonts.Cjk));
            Assert.True(source.NumberOfHMetrics < source.NumGlyphs - 1);
            int past = source.NumGlyphs - 2;
            int[] asked = [5, past];

            var subset = new Sfnt(TypefaceExporter.ExportSubset(face, asked, keepCharacterMap: false).Data.ToArray());

            AssertConsistent(subset);
            Assert.Equal(past + 1, subset.NumGlyphs);
            Assert.Equal(source.Metrics(past), subset.Metrics(past));
            Assert.Equal(source.Metrics(5), subset.Metrics(5));
            Assert.Equal((0, 0), subset.Metrics(source.NumberOfHMetrics - 1));
        }

        [Fact]
        public void ASubsetThatKeepsItsCharacterMap_KeepsEveryGlyphIndex_ButZeroesTheMetricsItDoesNotDraw()
        {
            // The character map names glyphs by their index in the source, so the subset cannot end early
            var face = Load(BundledFonts.Ttf);
            var source = new Sfnt(File.ReadAllBytes(BundledFonts.Ttf));
            int[] asked = GlyphsOf(face, "Hi");

            var subset = new Sfnt(TypefaceExporter.ExportSubset(face, asked, keepCharacterMap: true).Data.ToArray());

            AssertConsistent(subset);
            Assert.True(subset.Has("cmap"));
            Assert.Equal(source.NumGlyphs, subset.NumGlyphs);
            var drawn = Drawn(subset, asked);
            for (int glyph = 0; glyph < subset.NumGlyphs; glyph++)
                Assert.Equal(drawn.Contains(glyph) ? source.Metrics(glyph) : (0, 0), subset.Metrics(glyph));
        }

        [Fact]
        public void TheSubsetOfAVariableFontInstance_IsConsistentAndKeepsTheInstanceAdvances()
        {
            var face = Load(BundledFonts.VariableTest);
            var instance = face.WithAxes([new AxisSetting("wght", 800)]);
            Assert.True(face.TryMapRune(new Rune('A'), out var a));
            Assert.True(face.TryMapRune(new Rune(0xC1), out var aacute));
            var full = new Sfnt(TypefaceExporter.ExportSubset(instance, Enumerable.Range(0, new Sfnt(File.ReadAllBytes(BundledFonts.VariableTest)).NumGlyphs).ToArray(), keepCharacterMap: false).Data.ToArray());

            var subset = new Sfnt(TypefaceExporter.ExportSubset(instance, [a, aacute], keepCharacterMap: false).Data.ToArray());

            AssertConsistent(subset);
            foreach (int glyph in Drawn(subset, [a, aacute]))
                Assert.Equal(full.Metrics(glyph), subset.Metrics(glyph));
        }

        [Fact]
        public void ASmallCidSubset_OfALargeFont_IsMuchSmallerThanItsSourceMetrics()
        {
            // Source Sans 3 has about 2,500 glyphs: its hmtx alone is about 10 KB
            var face = Load(BundledFonts.Ttf);
            var source = new Sfnt(File.ReadAllBytes(BundledFonts.Ttf));
            int[] asked = GlyphsOf(face, "Total");

            var subset = new Sfnt(TypefaceExporter.ExportSubset(face, asked, keepCharacterMap: false).Data.ToArray());

            Assert.True(subset.Length("hmtx") * 4 < source.Length("hmtx"), $"hmtx {subset.Length("hmtx")} B of the source's {source.Length("hmtx")} B");
            Assert.True(subset.Length("loca") * 4 < source.Length("loca"), $"loca {subset.Length("loca")} B of the source's {source.Length("loca")} B");
        }
    }
}
