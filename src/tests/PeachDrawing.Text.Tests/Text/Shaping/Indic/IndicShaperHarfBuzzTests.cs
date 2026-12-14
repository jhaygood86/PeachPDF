using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PeachDrawing.Text.Internal.Fonts;
using PeachDrawing.Text.Internal.Fonts.OpenType;
using PeachDrawing.Text.Shaping;
using Xunit;

namespace PeachDrawing.Text.Tests.Text.Shaping.Indic
{
    /// <summary>
    /// The nine Indic scripts against HarfBuzz's glyphs and positions for the same font bytes: with the fonts as bundled (their
    /// version 2 script tags), with only the old tag (the old specification), with a version 3 tag (the Universal Shaping
    /// Engine), with only the default script (the default shaper) and with no script tag looked for at all.
    /// </summary>
    public partial class IndicShaperHarfBuzzTests
    {
        private static readonly Dictionary<string, string> Fonts = new()
        {
            ["deva"] = "Devanagari", ["beng"] = "Bengali", ["guru"] = "Gurmukhi", ["gujr"] = "Gujarati", ["orya"] = "Oriya",
            ["taml"] = "Tamil", ["telu"] = "Telugu", ["knda"] = "Kannada", ["mlym"] = "Malayalam",
        };

        [Theory]
        [InlineData(nameof(Bundled))]
        [InlineData(nameof(OldSpec))]
        [InlineData(nameof(VersionThree))]
        [InlineData(nameof(DefaultShaper))]
        [InlineData(nameof(NoScript))]
        [InlineData(nameof(Sweep))]
        public void MatchesHarfBuzz(string variant)
        {
            var cases = variant switch
            {
                nameof(OldSpec) => OldSpec,
                nameof(VersionThree) => VersionThree,
                nameof(DefaultShaper) => DefaultShaper,
                nameof(NoScript) => NoScript,
                nameof(Sweep) => Sweep,
                _ => Bundled,
            };
            var descriptors = new Dictionary<string, OpenTypeDescriptor>();
            var failures = new List<string>();
            foreach (var (script, hex, expected) in cases)
            {
                if (!descriptors.TryGetValue(script, out var descriptor))
                    descriptors[script] = descriptor = Load(variant, script);

                string actual = Shape(descriptor, script, hex);
                if (actual != expected)
                    failures.Add($"{script} {hex}: expected {expected}, got {actual}");
            }

            Assert.True(failures.Count == 0, $"{failures.Count} of {cases.Length}:\n" + string.Join('\n', failures.Take(60)));
        }

        private static OpenTypeDescriptor Load(string variant, string script)
        {
            byte[] data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, $"NotoSans{Fonts[script]}Subset.ttf"));
            if (Renames.TryGetValue($"{variant}/{script}", out var renames))
                RenameScripts(data, renames);
            var name = $"indic-{variant}-{script}";
            return new OpenTypeDescriptor(name, name, FontFileData.GetOrCreateFrom(data).Fontface);
        }

        private static void RenameScripts(byte[] data, (string From, string To)[] renames)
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
                    string tag = Encoding.ASCII.GetString(data, record, 4);
                    foreach (var (from, to) in renames)
                    {
                        if (tag == from)
                            Encoding.ASCII.GetBytes(to).CopyTo(data, record);
                    }
                }
            }
        }

        private static string Shape(OpenTypeDescriptor descriptor, string script, string hex)
        {
            string text = string.Concat(hex.Split(' ').Select(h => new Rune(Convert.ToInt32(h, 16)).ToString()));
            int zwj = descriptor.CharCodeToGlyphIndex(new Rune(0x200D)), zwnj = descriptor.CharCodeToGlyphIndex(new Rune(0x200C));
            return string.Join(' ', descriptor.Shape(text, new ShapeSettings(ScriptTag: script))
                .Where(g => g.GlyphIndex == 0 || g.GlyphIndex != zwj && g.GlyphIndex != zwnj)
                .Select(g => $"{g.GlyphIndex},{(int)g.XOffset},{(int)g.YOffset},{(int)(descriptor.GlyphIndexToWidth(g.GlyphIndex) + g.XAdvanceDelta)}"));
        }
    }
}
