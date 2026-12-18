using System;
using System.Buffers;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// The word-separator characters <c>word-spacing</c> adds space to (CSS Text 3 §7.1): U+0020 SPACE, U+00A0 NO-BREAK SPACE, U+1361 ETHIOPIC
    /// WORDSPACE, U+10100 AEGEAN WORD SEPARATOR LINE, U+10101 AEGEAN WORD SEPARATOR DOT, U+1039F UGARITIC WORD DIVIDER and U+1091F PHOENICIAN
    /// WORD SEPARATOR. The last four are outside the BMP, so they are found by their high surrogate and checked by their low one.
    /// </summary>
    internal static class WordSeparators
    {
        // The BMP separators, and the high surrogates the supplementary ones start with (U+101xx and U+103xx: D800; U+109xx: D802).
        private static readonly SearchValues<char> Starts = SearchValues.Create("  ፡\uD800\uD802");

        /// <summary>
        /// The index of the first word separator in <paramref name="text"/>, or -1, with its length in UTF-16 code units (1, or 2 for a surrogate pair).
        /// </summary>
        public static int IndexOf(ReadOnlySpan<char> text, out int length)
        {
            var searched = 0;
            while (searched < text.Length)
            {
                var found = text[searched..].IndexOfAny(Starts);
                if (found < 0) break;

                var at = searched + found;
                length = LengthAt(text, at);
                if (length > 0) return at;

                searched = at + 1;
            }

            length = 0;
            return -1;
        }

        /// <summary>How many word separators <paramref name="text"/> holds.</summary>
        public static int Count(ReadOnlySpan<char> text)
        {
            var count = 0;
            while (IndexOf(text, out var length) is var at and >= 0)
            {
                count++;
                text = text[(at + length)..];
            }

            return count;
        }

        /// <summary>Whether <paramref name="text"/> holds a word separator.</summary>
        public static bool Contains(ReadOnlySpan<char> text) => IndexOf(text, out _) >= 0;

        // The length of the separator starting at text[at], or 0 when a high surrogate found there does not start one.
        private static int LengthAt(ReadOnlySpan<char> text, int at)
        {
            var c = text[at];
            if (!char.IsHighSurrogate(c)) return 1;
            if (at + 1 >= text.Length || !char.IsLowSurrogate(text[at + 1])) return 0;

            return char.ConvertToUtf32(c, text[at + 1]) is 0x10100 or 0x10101 or 0x1039F or 0x1091F ? 2 : 0;
        }
    }
}
