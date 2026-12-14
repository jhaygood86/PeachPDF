using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Text;
using PeachDrawing.Text.Internal.Fonts.OpenType;
using PeachDrawing.Text.Shaping;

namespace PeachDrawing.Text.Internal.Text.Shaping.Indic
{
    /// <summary>
    /// HarfBuzz's Indic shaper (<c>hb-ot-shaper-indic.cc</c>), used for Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil,
    /// Telugu, Kannada and Malayalam in a font whose script tag is not one the Universal Shaping Engine takes.
    /// </summary>
    /// <remarks>
    /// The glyphs carry a <see cref="ShapingGlyphState"/> while they are shaped, and each basic feature is applied only to the
    /// glyphs the initial reordering marked for it, and only within a syllable.
    /// </remarks>
    internal static class IndicShaper
    {
        private const uint Global = ShapingGlyphState.GlobalMask;
        private const uint Rphf = 2, Pref = 4, Blwf = 8, Abvf = 16, Half = 32, Pstf = 64, Init = 128;

        private enum RephMode { Implicit, Explicit, LogicalRepha }

        private sealed record Config(int Virama, IndicPosition RephPosition, RephMode RephMode, bool PostBaseBlwfOnly);

        private static Config ConfigOf(string scriptTag) => scriptTag switch
        {
            "deva" => new(0x094D, IndicPosition.BeforePost, RephMode.Implicit, false),
            "beng" => new(0x09CD, IndicPosition.AfterSub, RephMode.Implicit, false),
            "guru" => new(0x0A4D, IndicPosition.BeforeSub, RephMode.Implicit, false),
            "gujr" => new(0x0ACD, IndicPosition.BeforePost, RephMode.Implicit, false),
            "orya" => new(0x0B4D, IndicPosition.AfterMain, RephMode.Implicit, false),
            "taml" => new(0x0BCD, IndicPosition.AfterPost, RephMode.Implicit, false),
            "telu" => new(0x0C4D, IndicPosition.AfterPost, RephMode.Explicit, true),
            "knda" => new(0x0CCD, IndicPosition.AfterPost, RephMode.Implicit, true),
            _ => new(0x0D4D, IndicPosition.AfterMain, RephMode.LogicalRepha, false),
        };

        /// <summary>Everything the reordering passes need to know about the font and script being shaped.</summary>
        private sealed class Plan
        {
            public required GsubTable Gsub;
            public required GdefTable? Gdef;
            public required string Script;
            public required Config Config;
            public required bool OldSpec;
            public required bool HasScript;
            public required bool ZeroContext;
            public required int ViramaGlyph;
            public required IReadOnlyList<int> Rphf, Pref, Blwf, Pstf, Vatu;

            public bool WouldSubstitute(IReadOnlyList<int> lookups, ReadOnlySpan<int> glyphs)
            {
                foreach (int lookup in lookups)
                {
                    if (GsubShaper.WouldSubstitute(Gsub, lookup, glyphs, ZeroContext))
                        return true;
                }
                return false;
            }
        }

        private static ShapingGlyphState State(PlacedGlyph glyph) => glyph.State!;

        /// <summary>A ligated glyph is no longer any one of the characters it was made of.</summary>
        private static bool Is(PlacedGlyph glyph, IndicCategory category) => !State(glyph).Ligated && State(glyph).Category == (byte)category;

        private static IndicCategory CategoryOf(PlacedGlyph glyph) => (IndicCategory)State(glyph).Category;

        private static IndicPosition PositionOf(PlacedGlyph glyph) => (IndicPosition)State(glyph).Position;

        private static void SetPosition(PlacedGlyph glyph, IndicPosition position) => State(glyph).Position = (byte)position;

        private static bool IsConsonant(PlacedGlyph glyph) => !State(glyph).Ligated
            && CategoryOf(glyph) is IndicCategory.C or IndicCategory.CS or IndicCategory.Ra or IndicCategory.CM
                or IndicCategory.V or IndicCategory.Placeholder or IndicCategory.DottedCircle;

        private static bool IsJoiner(PlacedGlyph glyph) => !State(glyph).Ligated && CategoryOf(glyph) is IndicCategory.Zwj or IndicCategory.Zwnj;

        private static bool IsHalant(PlacedGlyph glyph) => Is(glyph, IndicCategory.H);

        private static bool IsMatra(PlacedGlyph glyph) => CategoryOf(glyph) is IndicCategory.M or IndicCategory.MPst;

        private static bool LigatedAndDidNotMultiply(PlacedGlyph glyph) => State(glyph) is { Ligated: true, Multiplied: false };

        /// <summary>
        /// Shapes <paramref name="glyphs"/>, the character-to-glyph mapping of <paramref name="text"/>, with the features of the
        /// font's <paramref name="chosenScript"/> and the caller's own features in <paramref name="userLookups"/>.
        /// </summary>
        public static void Shape(OpenTypeDescriptor descriptor, GsubTable gsub, GdefTable? gdef, string text, List<PlacedGlyph> glyphs,
            string scriptTag, string? chosenScript, IReadOnlyList<string> scriptPreference, string? languageTag,
            IReadOnlyList<KeyValuePair<int, int>> userLookups)
        {
            Config config = ConfigOf(scriptTag);
            bool oldSpec = chosenScript?.EndsWith('2') != true;

            // A font with none of the script tags looked for gets no substitutions at all, though the text is still reordered.
            int[] Lookups(string tag) => chosenScript is null ? [] : LookupsOf(gsub, scriptTag, scriptPreference, languageTag, tag);

            var plan = new Plan
            {
                Gsub = gsub,
                Gdef = gdef,
                HasScript = chosenScript is not null,
                Script = scriptTag,
                Config = config,
                OldSpec = oldSpec,
                ZeroContext = !oldSpec && scriptTag != "mlym",
                ViramaGlyph = descriptor.CharCodeToGlyphIndex(new Rune(config.Virama)),
                Rphf = Lookups("rphf"),
                Pref = Lookups("pref"),
                Blwf = Lookups("blwf"),
                Pstf = Lookups("pstf"),
                Vatu = Lookups("vatu"),
            };

            List<IndicChar> chars = IndicPreprocessor.Prepare(descriptor, text, glyphs);
            SetUp(glyphs, chars);

            var perSyllable = new LookupScope(Global, PerSyllable: true, AutoZwnj: true, AutoZwj: true);
            var anywhere = perSyllable with { PerSyllable = false };
            Apply(plan, glyphs, [("rvrn", anywhere)], scriptPreference, languageTag);
            Apply(plan, glyphs, [("locl", perSyllable), ("ccmp", perSyllable)], scriptPreference, languageTag);

            InitialReorder(plan, descriptor, glyphs);

            var manual = new LookupScope(Global, PerSyllable: true, AutoZwnj: false, AutoZwj: false);
            foreach ((string tag, uint mask) in (ReadOnlySpan<(string, uint)>)
                [("nukt", Global), ("akhn", Global), ("rphf", Rphf), ("rkrf", Global), ("pref", Pref), ("blwf", Blwf),
                    ("abvf", Abvf), ("half", Half), ("pstf", Pstf), ("vatu", Global), ("cjct", Global)])
            {
                Apply(plan, glyphs, [(tag, manual with { Mask = mask })], scriptPreference, languageTag);
            }

            FinalReorder(plan, glyphs);

            Apply(plan, glyphs,
                [("init", manual with { Mask = Init }), ("pres", manual), ("abvs", manual), ("blws", manual), ("psts", manual), ("haln", manual),
                    ("abvm", anywhere), ("blwm", anywhere), ("rlig", anywhere), ("rclt", anywhere)],
                scriptPreference, languageTag, userLookups);
        }

        // Reading a feature's lookups walks the font's tables under its lock, and a word asks for two dozen features.
        private static readonly ConditionalWeakTable<GsubTable, ConcurrentDictionary<(string Script, string? Language, string Feature), int[]>> FeatureLookups = [];

        private static int[] LookupsOf(GsubTable gsub, string scriptTag, IReadOnlyList<string> scriptPreference, string? languageTag, string tag) =>
            FeatureLookups.GetOrCreateValue(gsub).GetOrAdd((scriptTag, languageTag, tag),
                static (key, state) => [.. state.gsub.GetActiveLookupIndices(state.scriptPreference, key.Language, new HashSet<string> { key.Feature })],
                (gsub, scriptPreference));

        /// <summary>Applies the lookups of one stage's features together, in the font's lookup order.</summary>
        private static void Apply(Plan plan, List<PlacedGlyph> glyphs, ReadOnlySpan<(string Tag, LookupScope Scope)> features,
            IReadOnlyList<string> scriptPreference, string? languageTag, IReadOnlyList<KeyValuePair<int, int>>? userLookups = null)
        {
            var stage = new SortedDictionary<int, (LookupScope Scope, int Alternate)>();

            void Add(int lookup, LookupScope scope, int alternate)
            {
                stage[lookup] = stage.TryGetValue(lookup, out var existing)
                    ? (existing.Scope with
                    {
                        Mask = existing.Scope.Mask | scope.Mask,
                        AutoZwj = existing.Scope.AutoZwj && scope.AutoZwj,
                        AutoZwnj = existing.Scope.AutoZwnj && scope.AutoZwnj,
                    }, existing.Alternate)
                    : (scope, alternate);
            }

            foreach ((string tag, LookupScope scope) in features)
            {
                if (!plan.HasScript)
                    break;

                foreach (int lookup in LookupsOf(plan.Gsub, plan.Script, scriptPreference, languageTag, tag))
                    Add(lookup, scope, 0);
            }

            if (userLookups is not null && plan.HasScript)
            {
                foreach ((int lookup, int alternate) in userLookups)
                    Add(lookup, new LookupScope(Global, PerSyllable: false, AutoZwnj: true, AutoZwj: true), alternate);
            }

            foreach ((int lookup, (LookupScope scope, int alternate)) in stage)
                GsubShaper.ApplyScopedLookup(plan.Gsub, lookup, alternate, glyphs, plan.Gdef, scope);
        }

        /// <summary>Gives every glyph its category, position and syllable.</summary>
        private static void SetUp(List<PlacedGlyph> glyphs, List<IndicChar> chars)
        {
            var categories = new byte[chars.Count];
            var positions = new byte[chars.Count];
            for (var i = 0; i < chars.Count; i++)
            {
                (IndicCategory category, IndicPosition position) = IndicClassifier.Classify(chars[i].Codepoint);
                categories[i] = (byte)category;
                positions[i] = (byte)position;
            }

            glyphs.Clear();
            var serial = 0;
            foreach (IndicSyllable syllable in IndicSyllableScanner.Scan(categories))
            {
                serial++;
                for (int i = syllable.Start; i < syllable.Start + syllable.Length; i++)
                {
                    int codepoint = chars[i].Codepoint;
                    glyphs.Add(chars[i].Glyph with
                    {
                        State = new ShapingGlyphState
                        {
                            Syllable = serial,
                            SyllableType = (byte)syllable.Type,
                            Category = categories[i],
                            Position = positions[i],
                            IsZwj = codepoint == 0x200D,
                            IsZwnj = codepoint == 0x200C,
                            IsDefaultIgnorable = UnicodeDefaultIgnorables.IsDefaultIgnorable(codepoint),
                            IsWordCharacter = IsWordCharacter(codepoint),
                        },
                    });
                }
            }
        }

        private static bool IsWordCharacter(int codepoint) => Rune.GetUnicodeCategory(new Rune(codepoint)) is
            UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate
            or UnicodeCategory.LowercaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
            or UnicodeCategory.TitlecaseLetter or UnicodeCategory.UppercaseLetter or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark or UnicodeCategory.NonSpacingMark;

        /// <summary>The end of the syllable that starts at <paramref name="start"/>.</summary>
        private static int SyllableEnd(List<PlacedGlyph> glyphs, int start)
        {
            int end = start + 1;
            while (end < glyphs.Count && State(glyphs[end]).Syllable == State(glyphs[start]).Syllable)
                end++;
            return end;
        }

        private static void InitialReorder(Plan plan, OpenTypeDescriptor descriptor, List<PlacedGlyph> glyphs)
        {
            UpdateConsonantPositions(plan, glyphs);
            InsertDottedCircles(descriptor, glyphs);

            for (var start = 0; start < glyphs.Count;)
            {
                int end = SyllableEnd(glyphs, start);
                if ((IndicSyllableType)State(glyphs[start]).SyllableType is not (IndicSyllableType.Symbol or IndicSyllableType.NonIndic))
                    InitialReorderSyllable(plan, glyphs, start, end);
                start = end;
            }
        }

        /// <summary>Asks the font which forms each consonant has after a virama, which is where it sits in a syllable.</summary>
        private static void UpdateConsonantPositions(Plan plan, List<PlacedGlyph> glyphs)
        {
            if (plan.ViramaGlyph == 0)
                return;

            var cache = new Dictionary<int, IndicPosition>();
            foreach (PlacedGlyph glyph in glyphs)
            {
                if (PositionOf(glyph) != IndicPosition.BaseC)
                    continue;

                if (!cache.TryGetValue(glyph.GlyphIndex, out IndicPosition position))
                    cache[glyph.GlyphIndex] = position = ConsonantPosition(plan, glyph.GlyphIndex);
                SetPosition(glyph, position);
            }
        }

        private static IndicPosition ConsonantPosition(Plan plan, int consonant)
        {
            // Both orders are asked: virama then consonant is the new specification's, and many fonts only have the old one's.
            int[] glyphs = [plan.ViramaGlyph, consonant, plan.ViramaGlyph];

            bool Forms(IReadOnlyList<int> lookups) =>
                plan.WouldSubstitute(lookups, glyphs.AsSpan(0, 2)) || plan.WouldSubstitute(lookups, glyphs.AsSpan(1));

            if (Forms(plan.Blwf) || Forms(plan.Vatu))
                return IndicPosition.BelowC;
            if (Forms(plan.Pstf) || Forms(plan.Pref))
                return IndicPosition.PostC;
            return IndicPosition.BaseC;
        }

        /// <summary>A syllable with no base gets a dotted circle to sit on, after any leading repha.</summary>
        private static void InsertDottedCircles(OpenTypeDescriptor descriptor, List<PlacedGlyph> glyphs)
        {
            int circle = descriptor.CharCodeToGlyphIndex(new Rune(0x25CC));
            if (circle == 0)
                return;

            var result = new List<PlacedGlyph>(glyphs.Count + 1);
            var lastSyllable = 0;
            int circleAt = -1;
            PlacedGlyph? pending = null;
            for (var i = 0; i < glyphs.Count; i++)
            {
                ShapingGlyphState state = State(glyphs[i]);
                if (state.Syllable != lastSyllable && (IndicSyllableType)state.SyllableType == IndicSyllableType.Broken)
                {
                    lastSyllable = state.Syllable;
                    circleAt = i;
                    while (circleAt < glyphs.Count && State(glyphs[circleAt]).Syllable == lastSyllable
                        && State(glyphs[circleAt]).Category == (byte)IndicCategory.Repha)
                    {
                        circleAt++;
                    }
                    if (circleAt + 1 < glyphs.Count && State(glyphs[circleAt]).Category == (byte)IndicCategory.Ra
                        && State(glyphs[circleAt + 1]).Syllable == lastSyllable && State(glyphs[circleAt + 1]).Category == (byte)IndicCategory.H)
                    {
                        circleAt += 2;
                    }

                    pending = new PlacedGlyph(circle, glyphs[i].ClusterStart, 0)
                    {
                        State = new ShapingGlyphState
                        {
                            Syllable = lastSyllable,
                            SyllableType = state.SyllableType,
                            Mask = state.Mask,
                            Category = (byte)IndicCategory.DottedCircle,
                            Position = (byte)IndicPosition.End,
                        },
                    };
                }

                if (pending is { } circleGlyph && i == circleAt)
                {
                    result.Add(circleGlyph);
                    pending = null;
                }
                result.Add(glyphs[i]);
            }
            if (pending is { } last)
                result.Add(last);

            glyphs.Clear();
            glyphs.AddRange(result);
        }

        private static void InitialReorderSyllable(Plan plan, List<PlacedGlyph> glyphs, int start, int end)
        {
            Config config = plan.Config;

            // For compatibility with legacy Kannada text, Ra+virama+ZWJ behaves like Ra+ZWJ+virama.
            if (plan.Script == "knda" && start + 3 <= end && Is(glyphs[start], IndicCategory.Ra) && Is(glyphs[start + 1], IndicCategory.H)
                && Is(glyphs[start + 2], IndicCategory.Zwj))
            {
                (glyphs[start + 1], glyphs[start + 2]) = (glyphs[start + 2], glyphs[start + 1]);
            }

            // 1. Find the base consonant.
            int baseIndex = end;
            var hasReph = false;
            int limit = start;

            if (plan.Rphf.Count > 0 && start + 3 <= end
                && (config.RephMode == RephMode.Implicit && !IsJoiner(glyphs[start + 2])
                    || config.RephMode == RephMode.Explicit && CategoryOf(glyphs[start + 2]) == IndicCategory.Zwj))
            {
                int[] reph = [glyphs[start].GlyphIndex, glyphs[start + 1].GlyphIndex, glyphs[start + 2].GlyphIndex];
                if (plan.WouldSubstitute(plan.Rphf, reph.AsSpan(0, 2))
                    || config.RephMode == RephMode.Explicit && plan.WouldSubstitute(plan.Rphf, reph))
                {
                    limit += 2;
                    while (limit < end && IsJoiner(glyphs[limit]))
                        limit++;
                    baseIndex = start;
                    hasReph = true;
                }
            }
            else if (config.RephMode == RephMode.LogicalRepha && CategoryOf(glyphs[start]) == IndicCategory.Repha)
            {
                limit += 1;
                while (limit < end && IsJoiner(glyphs[limit]))
                    limit++;
                baseIndex = start;
                hasReph = true;
            }

            {
                // The last consonant without a below-base or post-base form; a post-base one has to follow the below-base ones.
                int i = end;
                var seenBelow = false;
                do
                {
                    i--;
                    if (IsConsonant(glyphs[i]))
                    {
                        if (PositionOf(glyphs[i]) != IndicPosition.BelowC && (PositionOf(glyphs[i]) != IndicPosition.PostC || seenBelow))
                        {
                            baseIndex = i;
                            break;
                        }
                        if (PositionOf(glyphs[i]) == IndicPosition.BelowC)
                            seenBelow = true;
                        baseIndex = i;
                    }
                    else if (start < i && CategoryOf(glyphs[i]) == IndicCategory.Zwj && CategoryOf(glyphs[i - 1]) == IndicCategory.H)
                    {
                        // A ZWJ after a virama stops the search and asks for an explicit half form.
                        break;
                    }
                }
                while (i > limit);
            }

            // With no other consonant, the reph is not formed and the Ra is the base.
            if (hasReph && baseIndex == start && limit - baseIndex <= 2)
                hasReph = false;

            // 2. and 3. Give every character the position it sorts to.
            for (int i = start; i < baseIndex; i++)
                State(glyphs[i]).Position = Math.Min((byte)IndicPosition.PreC, State(glyphs[i]).Position);
            if (baseIndex < end)
                SetPosition(glyphs[baseIndex], IndicPosition.BaseC);
            if (hasReph)
                SetPosition(glyphs[start], IndicPosition.RaToBecomeReph);

            // Old-specification fonts want the first post-base virama after the last consonant.
            if (plan.OldSpec)
            {
                bool noDoubleHalants = plan.Script == "knda";
                for (int i = baseIndex + 1; i < end; i++)
                {
                    if (CategoryOf(glyphs[i]) != IndicCategory.H)
                        continue;

                    int j;
                    for (j = end - 1; j > i; j--)
                    {
                        if (IsConsonant(glyphs[j]) || noDoubleHalants && CategoryOf(glyphs[j]) == IndicCategory.H)
                            break;
                    }
                    if (CategoryOf(glyphs[j]) != IndicCategory.H && j > i)
                        Move(glyphs, i, j);
                    break;
                }
            }

            // Joiners, nuktas, viramas and the like move with the character before them.
            var last = IndicPosition.Start;
            for (int i = start; i < end; i++)
            {
                IndicCategory category = CategoryOf(glyphs[i]);
                if (category is IndicCategory.Zwj or IndicCategory.Zwnj or IndicCategory.N or IndicCategory.RS or IndicCategory.CM or IndicCategory.H)
                {
                    SetPosition(glyphs[i], last);
                    if (category == IndicCategory.H && last == IndicPosition.PreM)
                    {
                        // A virama does not move with a left vowel sign.
                        for (int j = i; j > start; j--)
                        {
                            if (PositionOf(glyphs[j - 1]) != IndicPosition.PreM)
                            {
                                SetPosition(glyphs[i], PositionOf(glyphs[j - 1]));
                                break;
                            }
                        }
                    }
                }
                else if (PositionOf(glyphs[i]) != IndicPosition.Smvd)
                {
                    if (category == IndicCategory.MPst && i > start && CategoryOf(glyphs[i - 1]) == IndicCategory.SM)
                        SetPosition(glyphs[i - 1], PositionOf(glyphs[i]));
                    last = PositionOf(glyphs[i]);
                }
            }

            // A post-base consonant owns everything since the consonant or vowel sign before it.
            int previous = baseIndex;
            for (int i = baseIndex + 1; i < end; i++)
            {
                if (IsConsonant(glyphs[i]))
                {
                    for (int j = previous + 1; j < i; j++)
                    {
                        if (PositionOf(glyphs[j]) < IndicPosition.Smvd)
                            SetPosition(glyphs[j], PositionOf(glyphs[i]));
                    }
                    previous = i;
                }
                else if (IsMatra(glyphs[i]))
                {
                    previous = i;
                }
            }

            Sort(glyphs, start, end);

            // Left vowel signs end up in reverse order, each keeping its own marks after it.
            int firstLeft = end, lastLeft = end;
            baseIndex = end;
            for (int i = start; i < end; i++)
            {
                if (PositionOf(glyphs[i]) == IndicPosition.BaseC)
                {
                    baseIndex = i;
                    break;
                }
                if (PositionOf(glyphs[i]) == IndicPosition.PreM)
                {
                    if (firstLeft == end)
                        firstLeft = i;
                    lastLeft = i;
                }
            }
            if (firstLeft < lastLeft)
            {
                glyphs.Reverse(firstLeft, lastLeft + 1 - firstLeft);
                int i = firstLeft;
                for (int j = i; j <= lastLeft; j++)
                {
                    if (IsMatra(glyphs[j]))
                    {
                        glyphs.Reverse(i, j + 1 - i);
                        i = j + 1;
                    }
                }
            }

            // Mark what each feature may apply to.
            for (int i = start; i < end && PositionOf(glyphs[i]) == IndicPosition.RaToBecomeReph; i++)
                State(glyphs[i]).Mask |= Rphf;

            uint mask = Half;
            if (!plan.OldSpec && !config.PostBaseBlwfOnly)
                mask |= Blwf;
            for (int i = start; i < baseIndex; i++)
                State(glyphs[i]).Mask |= mask;
            for (int i = baseIndex + 1; i < end; i++)
                State(glyphs[i]).Mask |= Blwf | Abvf | Pstf;

            // Old-specification Devanagari: a Ra before the base still takes its below-base form, unless a ZWJ asks for the eyelash.
            if (plan.OldSpec && plan.Script == "deva")
            {
                for (int i = start; i + 1 < baseIndex; i++)
                {
                    if (CategoryOf(glyphs[i]) == IndicCategory.Ra && CategoryOf(glyphs[i + 1]) == IndicCategory.H
                        && (i + 2 == baseIndex || CategoryOf(glyphs[i + 2]) != IndicCategory.Zwj))
                    {
                        State(glyphs[i]).Mask |= Blwf;
                        State(glyphs[i + 1]).Mask |= Blwf;
                    }
                }
            }

            if (plan.Pref.Count > 0 && baseIndex + 2 < end)
            {
                for (int i = baseIndex + 1; i + 1 < end; i++)
                {
                    int[] pair = [glyphs[i].GlyphIndex, glyphs[i + 1].GlyphIndex];
                    if (plan.WouldSubstitute(plan.Pref, pair))
                    {
                        State(glyphs[i]).Mask |= Pref;
                        State(glyphs[i + 1]).Mask |= Pref;
                        break;
                    }
                }
            }

            // A ZWNJ keeps the letters before it from taking their half forms.
            for (int i = start + 1; i < end; i++)
            {
                if (!Is(glyphs[i], IndicCategory.Zwnj))
                    continue;

                int j = i;
                do
                {
                    j--;
                    State(glyphs[j]).Mask &= ~Half;
                }
                while (j > start && !IsConsonant(glyphs[j]));
            }
        }

        private static void FinalReorder(Plan plan, List<PlacedGlyph> glyphs)
        {
            for (var start = 0; start < glyphs.Count;)
            {
                int end = SyllableEnd(glyphs, start);
                FinalReorderSyllable(plan, glyphs, start, end);
                start = end;
            }
        }

        private static void FinalReorderSyllable(Plan plan, List<PlacedGlyph> glyphs, int start, int end)
        {
            // A virama that was ligated and then taken apart again is a virama again.
            if (plan.ViramaGlyph != 0)
            {
                for (int i = start; i < end; i++)
                {
                    ShapingGlyphState state = State(glyphs[i]);
                    if (glyphs[i].GlyphIndex == plan.ViramaGlyph && state is { Ligated: true, Multiplied: true })
                    {
                        state.Category = (byte)IndicCategory.H;
                        state.Ligated = state.Multiplied = false;
                    }
                }
            }

            bool tryPref = plan.Pref.Count > 0;
            bool noHalfForms = plan.Script is "mlym" or "taml";

            // Find the base again.
            int baseIndex;
            for (baseIndex = start; baseIndex < end; baseIndex++)
            {
                if (PositionOf(glyphs[baseIndex]) < IndicPosition.BaseC)
                    continue;

                if (tryPref && baseIndex + 1 < end)
                {
                    for (int i = baseIndex + 1; i < end; i++)
                    {
                        if ((State(glyphs[i]).Mask & Pref) == 0)
                            continue;

                        if (!(State(glyphs[i]).Substituted && LigatedAndDidNotMultiply(glyphs[i])))
                        {
                            // A candidate for the pre-base form that did not form: the base is around here.
                            baseIndex = i;
                            while (baseIndex < end && IsHalant(glyphs[baseIndex]))
                                baseIndex++;
                            if (baseIndex < end)
                                SetPosition(glyphs[baseIndex], IndicPosition.BaseC);
                            tryPref = false;
                        }
                        break;
                    }
                    if (baseIndex == end)
                        break;
                }

                if (plan.Script == "mlym")
                {
                    // Skip over below-base forms that did not form.
                    for (int i = baseIndex + 1; i < end; i++)
                    {
                        while (i < end && IsJoiner(glyphs[i]))
                            i++;
                        if (i == end || !IsHalant(glyphs[i]))
                            break;
                        i++;
                        while (i < end && IsJoiner(glyphs[i]))
                            i++;
                        if (i < end && IsConsonant(glyphs[i]) && PositionOf(glyphs[i]) == IndicPosition.BelowC)
                        {
                            baseIndex = i;
                            SetPosition(glyphs[baseIndex], IndicPosition.BaseC);
                        }
                    }
                }

                if (start < baseIndex && PositionOf(glyphs[baseIndex]) > IndicPosition.BaseC)
                    baseIndex--;
                break;
            }

            if (baseIndex == end && start < baseIndex && Is(glyphs[baseIndex - 1], IndicCategory.Zwj))
                baseIndex--;
            if (baseIndex < end)
            {
                while (start < baseIndex && (Is(glyphs[baseIndex], IndicCategory.N) || IsHalant(glyphs[baseIndex])))
                    baseIndex--;
            }

            // Move a left vowel sign as close to the base as the forms that were made allow.
            if (start + 1 < end && start < baseIndex)
            {
                int newPosition = baseIndex == end ? baseIndex - 2 : baseIndex - 1;

                if (!noHalfForms)
                {
                    while (true)
                    {
                        while (newPosition > start && !(Is(glyphs[newPosition], IndicCategory.M)
                            || Is(glyphs[newPosition], IndicCategory.MPst) || IsHalant(glyphs[newPosition])))
                        {
                            newPosition--;
                        }

                        if (!IsHalant(glyphs[newPosition]) || PositionOf(glyphs[newPosition]) == IndicPosition.PreM)
                        {
                            newPosition = start;
                            break;
                        }

                        // A ZWJ after the virama keeps the vowel sign from moving past it.
                        if (newPosition + 1 < end && CategoryOf(glyphs[newPosition + 1]) == IndicCategory.Zwj && newPosition > start)
                        {
                            newPosition--;
                            continue;
                        }
                        break;
                    }
                }

                if (start < newPosition && PositionOf(glyphs[newPosition]) != IndicPosition.PreM)
                {
                    for (int i = newPosition; i > start; i--)
                    {
                        if (PositionOf(glyphs[i - 1]) != IndicPosition.PreM)
                            continue;

                        int oldPosition = i - 1;
                        if (oldPosition < baseIndex && baseIndex <= newPosition)
                            baseIndex--;
                        Move(glyphs, oldPosition, newPosition);
                        newPosition--;
                    }
                }
            }

            ReorderReph(plan, glyphs, start, end, ref baseIndex);

            // Move a pre-base-reordering consonant in front of the base.
            if (tryPref && baseIndex + 1 < end)
            {
                for (int i = baseIndex + 1; i < end; i++)
                {
                    if ((State(glyphs[i]).Mask & Pref) == 0)
                        continue;

                    if (LigatedAndDidNotMultiply(glyphs[i]))
                    {
                        int newPosition = baseIndex;
                        if (!noHalfForms)
                        {
                            while (newPosition > start && !(Is(glyphs[newPosition - 1], IndicCategory.M)
                                || Is(glyphs[newPosition - 1], IndicCategory.MPst) || IsHalant(glyphs[newPosition - 1])))
                            {
                                newPosition--;
                            }
                        }
                        if (newPosition > start && IsHalant(glyphs[newPosition - 1]) && newPosition < end && IsJoiner(glyphs[newPosition]))
                            newPosition++;

                        Move(glyphs, i, newPosition);
                    }
                    break;
                }
            }

            // A left vowel sign that starts a word takes its initial form.
            if (PositionOf(glyphs[start]) == IndicPosition.PreM && (start == 0 || !State(glyphs[start - 1]).IsWordCharacter))
                State(glyphs[start]).Mask |= Init;
        }

        private static void ReorderReph(Plan plan, List<PlacedGlyph> glyphs, int start, int end, ref int baseIndex)
        {
            // A reph written as Ra+virama moves only if it ligated into one; an encoded repha moves only if it did not.
            if (!(start + 1 < end && PositionOf(glyphs[start]) == IndicPosition.RaToBecomeReph
                && (CategoryOf(glyphs[start]) == IndicCategory.Repha) ^ LigatedAndDidNotMultiply(glyphs[start])))
            {
                return;
            }

            int newPosition = RephTarget(plan.Config.RephPosition, glyphs, start, end, baseIndex);
            Move(glyphs, start, newPosition);
            if (start < baseIndex && baseIndex <= newPosition)
                baseIndex--;
        }

        private static int RephTarget(IndicPosition rephPosition, List<PlacedGlyph> glyphs, int start, int end, int baseIndex)
        {
            // After the first explicit virama before the base, and after a joiner that follows it.
            int explicitHalant = start + 1;
            while (explicitHalant < baseIndex && !IsHalant(glyphs[explicitHalant]))
                explicitHalant++;
            if (explicitHalant < baseIndex)
                return explicitHalant + 1 < baseIndex && IsJoiner(glyphs[explicitHalant + 1]) ? explicitHalant + 1 : explicitHalant;

            int newPosition;
            if (rephPosition == IndicPosition.AfterMain)
            {
                newPosition = baseIndex;
                while (newPosition + 1 < end && PositionOf(glyphs[newPosition + 1]) <= IndicPosition.AfterMain)
                    newPosition++;
                if (newPosition < end)
                    return newPosition;
            }

            if (rephPosition == IndicPosition.AfterSub)
            {
                newPosition = baseIndex;
                while (newPosition + 1 < end
                    && PositionOf(glyphs[newPosition + 1]) is not (IndicPosition.PostC or IndicPosition.AfterPost or IndicPosition.Smvd))
                {
                    newPosition++;
                }
                if (newPosition < end)
                    return newPosition;
            }

            // Otherwise the end of the syllable, before its modifiers.
            newPosition = end - 1;
            while (newPosition > start && PositionOf(glyphs[newPosition]) == IndicPosition.Smvd)
                newPosition--;
            if (IsHalant(glyphs[newPosition]))
            {
                // Before the virama of a vowel sign, so that the two can interact.
                for (int i = baseIndex + 1; i < newPosition; i++)
                {
                    if (IsMatra(glyphs[i]))
                        newPosition--;
                }
            }
            return newPosition;
        }

        /// <summary>Moves one glyph, sliding the ones between along.</summary>
        private static void Move(List<PlacedGlyph> glyphs, int from, int to)
        {
            // Only the glyphs between move: removing and inserting would shift the whole rest of the run.
            Span<PlacedGlyph> span = CollectionsMarshal.AsSpan(glyphs);
            PlacedGlyph glyph = span[from];
            if (from < to)
                span[(from + 1)..(to + 1)].CopyTo(span[from..]);
            else
                span[to..from].CopyTo(span[(to + 1)..]);
            span[to] = glyph;
        }

        /// <summary>A stable sort of one syllable by position.</summary>
        private static void Sort(List<PlacedGlyph> glyphs, int start, int end)
        {
            for (int i = start + 1; i < end; i++)
            {
                PlacedGlyph glyph = glyphs[i];
                int j = i - 1;
                while (j >= start && PositionOf(glyphs[j]) > PositionOf(glyph))
                {
                    glyphs[j + 1] = glyphs[j];
                    j--;
                }
                glyphs[j + 1] = glyph;
            }
        }
    }
}
