using System.Collections.Generic;
using static PeachDrawing.Text.Internal.Text.Shaping.SyllablePattern;

namespace PeachDrawing.Text.Internal.Text.Shaping.Indic
{
    /// <summary>One syllable of a run: <see cref="Length"/> characters starting at <see cref="Start"/>.</summary>
    internal readonly record struct IndicSyllable(int Start, int Length, IndicSyllableType Type);

    /// <summary>
    /// The syllable machine of HarfBuzz's Indic shaper (<c>hb-ot-shaper-indic-machine.rl</c>). Every position is consumed: the
    /// grammar's last rule takes any one character.
    /// </summary>
    internal static class IndicSyllableScanner
    {
        /// <summary>HarfBuzz's <c>HB_MAX_SYLLABLE_LENGTH</c>: a longer syllable is cut, which bounds the work reordering does.</summary>
        public const int MaxSyllableLength = 64;

        private const int JoinerRunRule = 6;

        private static readonly SyllableMachine Machine = Build();

        public static List<IndicSyllable> Scan(IReadOnlyList<byte> categories)
        {
            var syllables = new List<IndicSyllable>();
            var i = 0;
            while (i < categories.Count)
            {
                (int length, int rule) = Machine.Match(categories, i);

                // A run of joiners with nothing to attach to is all emitted at once, one syllable each, except the last, which
                // may start a cluster with what follows. Rescanning from every joiner would take quadratic time.
                if (rule == JoinerRunRule)
                {
                    for (var j = 0; j < length - 1; j++)
                        syllables.Add(new IndicSyllable(i++, 1, IndicSyllableType.NonIndic));
                    continue;
                }

                IndicSyllableType type = rule switch
                {
                    0 => IndicSyllableType.Consonant,
                    1 => IndicSyllableType.Vowel,
                    2 => IndicSyllableType.Standalone,
                    3 => IndicSyllableType.Symbol,
                    5 => IndicSyllableType.Broken,
                    _ => IndicSyllableType.NonIndic,
                };

                for (var cut = 0; cut < length; cut += MaxSyllableLength)
                    syllables.Add(new IndicSyllable(i + cut, System.Math.Min(length - cut, MaxSyllableLength), type));
                i += length;
            }
            return syllables;
        }

        private static SyllableMachine Build()
        {
            static SyllablePattern S(params IndicCategory[] categories)
            {
                var symbols = new int[categories.Length];
                for (var i = 0; i < categories.Length; i++)
                    symbols[i] = (int)categories[i];
                return Any(symbols);
            }

            SyllablePattern c = S(IndicCategory.C, IndicCategory.Ra);
            SyllablePattern nukta = S(IndicCategory.N);
            // ((ZWNJ?.RS)? (N.N?)?)
            SyllablePattern n = Seq(Opt(Seq(Opt(S(IndicCategory.Zwnj)), S(IndicCategory.RS))), Opt(Seq(nukta, Opt(nukta))));
            SyllablePattern z = S(IndicCategory.Zwj, IndicCategory.Zwnj);
            SyllablePattern h = S(IndicCategory.H);
            SyllablePattern zwj = S(IndicCategory.Zwj);
            SyllablePattern reph = Or(Seq(S(IndicCategory.Ra), h), S(IndicCategory.Repha));
            SyllablePattern sm = S(IndicCategory.SM, IndicCategory.SMPst);
            SyllablePattern cn = Seq(c, Opt(zwj), Opt(n));
            SyllablePattern symbol = Seq(S(IndicCategory.Symbol), Opt(nukta));
            SyllablePattern matraGroup = Seq(Star(z), Or(S(IndicCategory.M), Seq(Opt(sm), S(IndicCategory.MPst))), Opt(nukta), Opt(h));
            SyllablePattern syllableTail = Seq(Opt(Seq(Opt(z), sm, Opt(sm), Opt(S(IndicCategory.Zwnj)))), Star(S(IndicCategory.A)));
            SyllablePattern halantGroup = Seq(Opt(z), h, Opt(Seq(zwj, Opt(nukta))));
            SyllablePattern finalHalantGroup = Or(halantGroup, Seq(h, S(IndicCategory.Zwnj)));
            SyllablePattern medialGroup = Opt(S(IndicCategory.CM));
            SyllablePattern halantOrMatraGroup = Or(finalHalantGroup, Star(matraGroup));
            SyllablePattern tail = Seq(Star(Seq(halantGroup, cn)), medialGroup, halantOrMatraGroup, syllableTail);
            SyllablePattern prefix = Opt(S(IndicCategory.Repha, IndicCategory.CS));

            var any = new int[(int)IndicCategory.SMPst + 1];
            for (var i = 0; i < any.Length; i++)
                any[i] = i;

            return new SyllableMachine(any.Length,
            [
                Seq(prefix, cn, tail),
                Seq(Opt(reph), S(IndicCategory.V), Opt(n), Or(zwj, tail)),
                Seq(Or(Seq(prefix, S(IndicCategory.Placeholder)), Seq(Opt(reph), S(IndicCategory.DottedCircle))), Opt(n), tail),
                Seq(symbol, syllableTail),
                S(IndicCategory.SMPst),
                Seq(Opt(reph), Opt(n), tail),
                Seq(z, z, Star(z)),
                Any(any),
            ]);
        }
    }
}
