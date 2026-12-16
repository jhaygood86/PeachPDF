using System;
using System.Collections.Generic;
using System.Text;
using PeachDrawing.Text.Internal.Fonts.OpenType;
using PeachDrawing.Text.Shaping;

namespace PeachDrawing.Text.Internal.Text.Shaping.Indic
{
    /// <summary>One character on its way to the Indic shaper, with the glyph it maps to.</summary>
    internal readonly record struct IndicChar(int Codepoint, PlacedGlyph Glyph);

    /// <summary>
    /// What HarfBuzz does to Indic text before any lookup: the vowel constraints of the script development specifications, and a
    /// normalization that leaves split vowel signs decomposed and recomposes only base letters.
    /// </summary>
    internal static class IndicPreprocessor
    {
        private const int DottedCircle = 0x25CC;

        public static List<IndicChar> Prepare(OpenTypeDescriptor descriptor, string text, List<PlacedGlyph> glyphs)
        {
            var chars = new List<IndicChar>(glyphs.Count);
            foreach (PlacedGlyph glyph in glyphs)
                chars.Add(new IndicChar(Rune.TryGetRuneAt(text, glyph.ClusterStart, out Rune rune) ? rune.Value : Rune.ReplacementChar.Value, glyph));

            InsertVowelConstraints(descriptor, chars);
            Decompose(descriptor, chars);
            ReorderMarks(chars);
            Recompose(descriptor, chars);
            return chars;
        }

        private static int GlyphOf(OpenTypeDescriptor descriptor, int codepoint) => descriptor.CharCodeToGlyphIndex(new Rune(codepoint));

        private static void InsertVowelConstraints(OpenTypeDescriptor descriptor, List<IndicChar> chars)
        {
            int circle = GlyphOf(descriptor, DottedCircle);
            List<int>? before = null;
            for (var i = 0; i < chars.Count; i++)
            {
                int first = chars[i].Codepoint;
                if (UnicodeDefaultIgnorables.IsDefaultIgnorable(first))
                    continue;

                // As in HarfBuzz, what draws nothing by default does not stand between the two characters.
                int next = NextVisible(chars, i);
                if (next < 0)
                    break;

                int second = chars[next].Codepoint;
                if (first == 0x0930 && second == 0x094D && NextVisible(chars, next) is var third and >= 0 && chars[third].Codepoint == 0x0907)
                    next = third;
                else if (!IsForbiddenVowelSequence(first, second))
                    continue;

                (before ??= []).Add(next);
                i = next - 1;
            }
            if (before is null)
                return;

            var result = new List<IndicChar>(chars.Count + before.Count);
            var due = 0;
            for (var i = 0; i < chars.Count; i++)
            {
                if (due < before.Count && before[due] == i)
                {
                    result.Add(new IndicChar(DottedCircle, new PlacedGlyph(circle, chars[i].Glyph.ClusterStart, 0)));
                    due++;
                }
                result.Add(chars[i]);
            }
            chars.Clear();
            chars.AddRange(result);
        }

        private static int NextVisible(List<IndicChar> chars, int from)
        {
            for (int i = from + 1; i < chars.Count; i++)
            {
                if (!UnicodeDefaultIgnorables.IsDefaultIgnorable(chars[i].Codepoint))
                    return i;
            }
            return -1;
        }

        private static bool IsForbiddenVowelSequence(int first, int second) => first switch
        {
            0x0905 => second is 0x093A or 0x093B or 0x093E or 0x0945 or 0x0946 or 0x0949 or 0x094A or 0x094B or 0x094C or 0x094F or 0x0956 or 0x0957,
            0x0906 => second is 0x093A or 0x0945 or 0x0946 or 0x0947 or 0x0948,
            0x0909 => second == 0x0941,
            0x090F => second is 0x0945 or 0x0946 or 0x0947,
            0x0985 => second == 0x09BE,
            0x098B => second == 0x09C3,
            0x098C => second == 0x09E2,
            0x0A05 => second is 0x0A3E or 0x0A48 or 0x0A4C,
            0x0A72 => second is 0x0A3F or 0x0A40 or 0x0A47,
            0x0A73 => second is 0x0A41 or 0x0A42 or 0x0A4B,
            0x0A85 => second is 0x0ABE or 0x0AC5 or 0x0AC7 or 0x0AC8 or 0x0AC9 or 0x0ACB or 0x0ACC,
            0x0AC5 => second == 0x0ABE,
            0x0B05 => second == 0x0B3E,
            0x0B0F or 0x0B13 => second == 0x0B57,
            0x0B85 => second == 0x0BC2,
            0x0C12 => second is 0x0C4C or 0x0C55,
            0x0C3F or 0x0C46 or 0x0C4A => second == 0x0C55,
            0x0C89 or 0x0C8B => second == 0x0CBE,
            0x0C92 => second == 0x0CCC,
            0x0D07 or 0x0D09 => second == 0x0D57,
            0x0D0E => second == 0x0D46,
            0x0D12 => second is 0x0D3E or 0x0D57,
            0x0D85 => second is 0x0DCF or 0x0DD0 or 0x0DD1,
            0x0D8B or 0x0D8F or 0x0D94 => second == 0x0DDF,
            0x0D8D => second == 0x0DD8,
            0x0D91 => second is 0x0DCA or 0x0DD9 or 0x0DDA or 0x0DDC or 0x0DDD or 0x0DDE,
            _ => false,
        };

        /// <summary>The canonical decompositions of the Indic blocks, except the four letters HarfBuzz keeps whole. They are
        /// fixed by Unicode's stability policy, and listed here so that they do not depend on the runtime's globalization data.</summary>
        private static (int First, int Second)? DecompositionOf(int codepoint) => codepoint switch
        {
            0x0929 => (0x0928, 0x093C),
            0x0934 => (0x0933, 0x093C),
            0x0958 => (0x0915, 0x093C),
            0x0959 => (0x0916, 0x093C),
            0x095A => (0x0917, 0x093C),
            0x095B => (0x091C, 0x093C),
            0x095C => (0x0921, 0x093C),
            0x095D => (0x0922, 0x093C),
            0x095E => (0x092B, 0x093C),
            0x095F => (0x092F, 0x093C),
            0x09CB => (0x09C7, 0x09BE),
            0x09CC => (0x09C7, 0x09D7),
            0x09DF => (0x09AF, 0x09BC),
            0x0A33 => (0x0A32, 0x0A3C),
            0x0A36 => (0x0A38, 0x0A3C),
            0x0A59 => (0x0A16, 0x0A3C),
            0x0A5A => (0x0A17, 0x0A3C),
            0x0A5B => (0x0A1C, 0x0A3C),
            0x0A5E => (0x0A2B, 0x0A3C),
            0x0B48 => (0x0B47, 0x0B56),
            0x0B4B => (0x0B47, 0x0B3E),
            0x0B4C => (0x0B47, 0x0B57),
            0x0B5C => (0x0B21, 0x0B3C),
            0x0B5D => (0x0B22, 0x0B3C),
            0x0BCA => (0x0BC6, 0x0BBE),
            0x0BCB => (0x0BC7, 0x0BBE),
            0x0BCC => (0x0BC6, 0x0BD7),
            0x0C48 => (0x0C46, 0x0C56),
            0x0CC0 => (0x0CBF, 0x0CD5),
            0x0CC7 => (0x0CC6, 0x0CD5),
            0x0CC8 => (0x0CC6, 0x0CD6),
            0x0CCA => (0x0CC6, 0x0CC2),
            0x0CCB => (0x0CCA, 0x0CD5),
            0x0D4A => (0x0D46, 0x0D3E),
            0x0D4B => (0x0D47, 0x0D3E),
            0x0D4C => (0x0D46, 0x0D57),
            0x0DDA => (0x0DD9, 0x0DCA),
            0x0DDC => (0x0DD9, 0x0DCF),
            0x0DDD => (0x0DDC, 0x0DCA),
            0x0DDE => (0x0DD9, 0x0DDF),
            _ => null,
        };

        private static void Decompose(OpenTypeDescriptor descriptor, List<IndicChar> chars)
        {
            List<IndicChar>? result = null;
            var pending = new Stack<IndicChar>();
            for (var i = 0; i < chars.Count; i++)
            {
                pending.Push(chars[i]);
                while (pending.Count > 0)
                {
                    IndicChar current = pending.Pop();
                    if (DecompositionOf(current.Codepoint) is var (first, second)
                        && GlyphOf(descriptor, first) is var firstGlyph && GlyphOf(descriptor, second) is var secondGlyph
                        && (firstGlyph != 0 || DecompositionOf(first) is not null) && secondGlyph != 0)
                    {
                        result ??= chars.GetRange(0, i);
                        PlacedGlyph whole = current.Glyph;
                        pending.Push(new IndicChar(second, new PlacedGlyph(secondGlyph, whole.ClusterStart + whole.ClusterLength, 0)));
                        pending.Push(new IndicChar(first, whole with { GlyphIndex = firstGlyph })); // The first part may itself decompose.
                    }
                    else
                    {
                        result?.Add(current);
                    }
                }
            }
            if (result is null)
                return;

            chars.Clear();
            chars.AddRange(result);
        }

        /// <summary>The canonical combining classes of the marks Indic text uses, with HarfBuzz's substitute for the two Telugu
        /// length marks, which sorts them before a virama.</summary>
        private static int CombiningClass(int codepoint) => codepoint switch
        {
            0x093C or 0x09BC or 0x0A3C or 0x0ABC or 0x0B3C or 0x0C3C or 0x0CBC => 7,
            0x094D or 0x09CD or 0x0A4D or 0x0ACD or 0x0B4D or 0x0BCD or 0x0C4D or 0x0CCD or 0x0D3B or 0x0D3C or 0x0D4D or 0x0DCA => 9,
            0x0C55 => 4,
            0x0C56 => 5,
            0x1CD4 or (>= 0x1CE2 and <= 0x1CE8) => 1,
            0x0952 or (>= 0x1CD5 and <= 0x1CD9) or (>= 0x1CDC and <= 0x1CDF) or 0x1CED => 220,
            0x0951 or 0x0953 or 0x0954 or 0x09FE or (>= 0x1CD0 and <= 0x1CD2) or 0x1CDA or 0x1CDB or 0x1CE0 or 0x1CF4 or 0x1CF8 or 0x1CF9
                or (>= 0xA8E0 and <= 0xA8F1) => 230,
            _ => 0,
        };

        /// <summary>Canonical ordering: adjacent marks with a combining class are sorted by it, so a nukta comes before a virama.</summary>
        private static void ReorderMarks(List<IndicChar> chars)
        {
            for (var i = 1; i < chars.Count; i++)
            {
                int cls = CombiningClass(chars[i].Codepoint);
                if (cls == 0)
                    continue;

                // Bounded like a syllable, so that a long run of marks is not sorted in quadratic time.
                for (int j = i; j > 0 && i - j < IndicSyllableScanner.MaxSyllableLength && CombiningClass(chars[j - 1].Codepoint) > cls; j--)
                    (chars[j - 1], chars[j]) = (chars[j], chars[j - 1]);
            }
        }

        private static int? CompositionOf(int first, int second) => (first, second) switch
        {
            (0x0928, 0x093C) => 0x0929,
            (0x0930, 0x093C) => 0x0931,
            (0x0933, 0x093C) => 0x0934,
            (0x09AF, 0x09BC) => 0x09DF,
            (0x0B92, 0x0BD7) => 0x0B94,
            _ => null,
        };

        private static void Recompose(OpenTypeDescriptor descriptor, List<IndicChar> chars)
        {
            var kept = 0;
            for (var i = 0; i < chars.Count; i++)
            {
                IndicChar current = chars[i];
                while (i + 1 < chars.Count && CompositionOf(current.Codepoint, chars[i + 1].Codepoint) is { } composed
                    && GlyphOf(descriptor, composed) is var glyph and not 0)
                {
                    PlacedGlyph first = current.Glyph, second = chars[++i].Glyph;
                    int end = Math.Max(first.ClusterStart + first.ClusterLength, second.ClusterStart + second.ClusterLength);
                    current = new IndicChar(composed, first with { GlyphIndex = glyph, ClusterLength = end - first.ClusterStart });
                }
                chars[kept++] = current;
            }
            chars.RemoveRange(kept, chars.Count - kept);
        }
    }
}
