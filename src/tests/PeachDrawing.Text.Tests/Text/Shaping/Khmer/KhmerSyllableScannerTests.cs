using PeachDrawing.Text.Unicode;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PeachDrawing.Text.Internal.Text.Shaping.Khmer;
using Xunit;

namespace PeachDrawing.Text.Tests.Text.Shaping.Khmer
{
    /// <summary>
    /// Coverage for <see cref="KhmerSyllableScanner"/>'s grammar (ported from
    /// <c>hb-ot-shaper-khmer-machine.rl</c> - see that class's own remarks) - operates directly on
    /// hand-built <see cref="KhmerCategory"/> sequences (bypassing <see cref="KhmerCategoryClassifier"/>
    /// entirely) so each test isolates one grammar shape.
    /// </summary>
    public class KhmerSyllableScannerTests
    {
        private static List<KhmerSyllable> Scan(params KhmerCategory[] categories) =>
            KhmerSyllableScanner.Scan(categories);

        [Fact]
        public void BareConsonant_IsOneConsonantSyllableOfLengthOne()
        {
            var syllables = Scan(KhmerCategory.C);

            Assert.Equal([new KhmerSyllable(0, 1, KhmerSyllableType.ConsonantSyllable)], syllables);
        }

        [Fact]
        public void CoengRo_StaysInTheSameSyllableAsItsBase()
        {
            // KA + COENG + RO (ក្រ) - C H Ra.
            var syllables = Scan(KhmerCategory.C, KhmerCategory.H, KhmerCategory.Ra);

            Assert.Equal([new KhmerSyllable(0, 3, KhmerSyllableType.ConsonantSyllable)], syllables);
        }

        [Fact]
        public void CoengSubjoinedConsonant_StaysInTheSameSyllableAsItsBase()
        {
            // KA + COENG + SA (ក្ស) - C H C - the (H.cn)* loop inside broken_cluster.
            var syllables = Scan(KhmerCategory.C, KhmerCategory.H, KhmerCategory.C);

            Assert.Equal([new KhmerSyllable(0, 3, KhmerSyllableType.ConsonantSyllable)], syllables);
        }

        [Fact]
        public void MultipleSubjoinedConsonants_AllStayInTheSameSyllable()
        {
            // Base + COENG + C + COENG + C - the (H.cn)* loop repeating twice.
            var syllables = Scan(KhmerCategory.C, KhmerCategory.H, KhmerCategory.C, KhmerCategory.H, KhmerCategory.C);

            Assert.Equal([new KhmerSyllable(0, 5, KhmerSyllableType.ConsonantSyllable)], syllables);
        }

        [Theory]
        [InlineData(KhmerCategory.VPre)]
        [InlineData(KhmerCategory.VAbv)]
        [InlineData(KhmerCategory.VBlw)]
        [InlineData(KhmerCategory.VPst)]
        public void DependentVowelSign_StaysInTheSameSyllableAsItsBase(KhmerCategory vowel)
        {
            var syllables = Scan(KhmerCategory.C, vowel);

            Assert.Equal([new KhmerSyllable(0, 2, KhmerSyllableType.ConsonantSyllable)], syllables);
        }

        [Fact]
        public void TrailingXgroupSign_StaysInTheSameSyllable()
        {
            var syllables = Scan(KhmerCategory.C, KhmerCategory.Xgroup);

            Assert.Equal([new KhmerSyllable(0, 2, KhmerSyllableType.ConsonantSyllable)], syllables);
        }

        [Fact]
        public void TrailingYgroupSign_StaysInTheSameSyllable()
        {
            var syllables = Scan(KhmerCategory.C, KhmerCategory.Ygroup);

            Assert.Equal([new KhmerSyllable(0, 2, KhmerSyllableType.ConsonantSyllable)], syllables);
        }

        [Fact]
        public void JoinerBeforeXgroupSign_IsConsumedTransparently()
        {
            // xgroup = (joiner* . Xgroup)* - a ZWJ directly before an Xgroup sign is part of the group.
            var syllables = Scan(KhmerCategory.C, KhmerCategory.ZWJ, KhmerCategory.Xgroup);

            Assert.Equal([new KhmerSyllable(0, 3, KhmerSyllableType.ConsonantSyllable)], syllables);
        }

        [Fact]
        public void RobatViaJoiner_IsPartOfTheLeadingConsonantUnit()
        {
            // cn = c . ((ZWJ|ZWNJ)? . Robatic)? - consumed entirely by the prefix, never reaching
            // broken_cluster at all.
            var syllables = Scan(KhmerCategory.C, KhmerCategory.ZWJ, KhmerCategory.Robatic);

            Assert.Equal([new KhmerSyllable(0, 3, KhmerSyllableType.ConsonantSyllable)], syllables);
        }

        [Fact]
        public void BareRobat_IsPartOfTheLeadingConsonantUnit()
        {
            var syllables = Scan(KhmerCategory.C, KhmerCategory.Robatic);

            Assert.Equal([new KhmerSyllable(0, 2, KhmerSyllableType.ConsonantSyllable)], syllables);
        }

        [Fact]
        public void TwoBareConsonants_AreTwoSeparateSyllables()
        {
            var syllables = Scan(KhmerCategory.C, KhmerCategory.C);

            Assert.Equal(
            [
                new KhmerSyllable(0, 1, KhmerSyllableType.ConsonantSyllable),
                new KhmerSyllable(1, 1, KhmerSyllableType.ConsonantSyllable),
            ], syllables);
        }

        [Fact]
        public void LeadingBareCoeng_IsABrokenCluster()
        {
            var syllables = Scan(KhmerCategory.H);

            Assert.Equal([new KhmerSyllable(0, 1, KhmerSyllableType.BrokenCluster)], syllables);
        }

        [Fact]
        public void LeadingDependentVowel_IsABrokenCluster()
        {
            var syllables = Scan(KhmerCategory.VAbv);

            Assert.Equal([new KhmerSyllable(0, 1, KhmerSyllableType.BrokenCluster)], syllables);
        }

        [Fact]
        public void ForeignCharacter_IsItsOwnNonKhmerCluster()
        {
            var syllables = Scan(KhmerCategory.Other);

            Assert.Equal([new KhmerSyllable(0, 1, KhmerSyllableType.NonKhmerCluster)], syllables);
        }

        [Fact]
        public void ConsonantThenForeignCharacter_AreTwoSeparateSyllables()
        {
            var syllables = Scan(KhmerCategory.C, KhmerCategory.Other);

            Assert.Equal(
            [
                new KhmerSyllable(0, 1, KhmerSyllableType.ConsonantSyllable),
                new KhmerSyllable(1, 1, KhmerSyllableType.NonKhmerCluster),
            ], syllables);
        }

        [Fact]
        public void JoinerBeforeAboveBaseVowelInMatraGroup_IsConsumedTransparently()
        {
            // matra_group's own "(joiner? . VAbv)?" - a ZWJ directly before an above-base vowel sign
            // is part of the same optional group, not a syllable boundary.
            var syllables = Scan(KhmerCategory.C, KhmerCategory.ZWJ, KhmerCategory.VAbv);

            Assert.Equal([new KhmerSyllable(0, 3, KhmerSyllableType.ConsonantSyllable)], syllables);
        }

        [Fact]
        public void PostMatraCoengConsonant_IsConsumedBySyllableTailsOwnTrailingPair()
        {
            // syllable_tail's own trailing "(H . c)?" - a coeng+consonant pair appearing AFTER the
            // matra_group's own vowel-sign content (so broken_cluster's leading "(H.cn)*" loop, which
            // runs before matra_group is even reached, never gets a chance to claim it first).
            var syllables = Scan(KhmerCategory.C, KhmerCategory.VAbv, KhmerCategory.H, KhmerCategory.C);

            Assert.Equal([new KhmerSyllable(0, 4, KhmerSyllableType.ConsonantSyllable)], syllables);
        }

        [Fact]
        public void LeadingBareRobat_IsABrokenClusterOfLengthOne()
        {
            // broken_cluster's own leading "Robatic?" - a Robat/register-shifter with no base
            // consonant before it at all (malformed, but handled the same way a leading bare coeng is).
            var syllables = Scan(KhmerCategory.Robatic);

            Assert.Equal([new KhmerSyllable(0, 1, KhmerSyllableType.BrokenCluster)], syllables);
        }

        [Fact]
        public void CoengRoFollowedByPreBaseVowel_AllStayInOneSyllable()
        {
            // KA + COENG + RO + VOWEL SIGN E - C H Ra VPre, the exact sequence
            // KhmerReordererTests/the characterization tests verify the reordered glyph order for.
            var syllables = Scan(KhmerCategory.C, KhmerCategory.H, KhmerCategory.Ra, KhmerCategory.VPre);

            Assert.Equal([new KhmerSyllable(0, 4, KhmerSyllableType.ConsonantSyllable)], syllables);
        }

        public static TheoryData<KhmerCategory> Joiners => [KhmerCategory.ZWJ, KhmerCategory.ZWNJ];

        [Theory(Timeout = 30_000)]
        [MemberData(nameof(Joiners))]
        public async Task LoneJoiner_IsItsOwnNonKhmerCluster(KhmerCategory joiner)
        {
            var syllables = await ScanInBackground(TestContext.Current.CancellationToken, joiner);

            Assert.Equal([new KhmerSyllable(0, 1, KhmerSyllableType.NonKhmerCluster)], syllables);
        }

        [Theory(Timeout = 30_000)]
        [MemberData(nameof(Joiners))]
        public async Task TrailingJoinerAfterAConsonant_IsItsOwnNonKhmerCluster(KhmerCategory joiner)
        {
            var syllables = await ScanInBackground(TestContext.Current.CancellationToken, KhmerCategory.C, joiner);

            Assert.Equal(
            [
                new KhmerSyllable(0, 1, KhmerSyllableType.ConsonantSyllable),
                new KhmerSyllable(1, 1, KhmerSyllableType.NonKhmerCluster),
            ], syllables);
        }

        [Theory(Timeout = 60_000)]
        [MemberData(nameof(Joiners))]
        public async Task JoinerInEveryPositionAroundEveryCategory_CoversTheInputOnce(KhmerCategory joiner)
        {
            await Task.Run(() =>
            {
                foreach (var category in Enum.GetValues<KhmerCategory>())
                {
                    KhmerCategory[][] sequences =
                    [
                        [joiner, category],
                        [category, joiner],
                        [joiner, joiner, category],
                        [category, joiner, joiner],
                        [joiner, category, joiner],
                        [category, joiner, category],
                        [category, joiner, joiner, category],
                    ];

                    foreach (var sequence in sequences)
                        AssertCoversInputOnce(sequence, KhmerSyllableScanner.Scan(sequence));
                }
            }, TestContext.Current.CancellationToken);
        }

        [Theory(Timeout = 30_000)]
        [MemberData(nameof(Joiners))]
        public async Task VeryLongJoinerRun_IsScannedInLinearTime(KhmerCategory joiner)
        {
            // A scan that restarted from every joiner would take hours on this, not milliseconds.
            var run = Enumerable.Repeat(joiner, 500_000).ToArray();

            var syllables = await ScanInBackground(TestContext.Current.CancellationToken, run);

            Assert.Equal(run.Length, syllables.Count);
            AssertCoversInputOnce(run, syllables);
        }

        [Theory]
        [InlineData(KhmerCategory.Xgroup)]
        [InlineData(KhmerCategory.VAbv)]
        public void JoinerRunBeforeASign_AttachesWhatTheGrammarAllows(KhmerCategory sign)
        {
            // xgroup takes any number of joiners before an Xgroup sign; matra_group takes only one before an above-base vowel.
            var syllables = Scan(KhmerCategory.ZWJ, KhmerCategory.ZWNJ, KhmerCategory.ZWJ, sign);

            Assert.Equal(
                sign == KhmerCategory.Xgroup
                    ? [new KhmerSyllable(0, 4, KhmerSyllableType.BrokenCluster)]
                    :
                    [
                        new KhmerSyllable(0, 1, KhmerSyllableType.NonKhmerCluster),
                        new KhmerSyllable(1, 1, KhmerSyllableType.NonKhmerCluster),
                        new KhmerSyllable(2, 2, KhmerSyllableType.BrokenCluster),
                    ],
                syllables);
        }

        [Fact(Timeout = 120_000)]
        public async Task EveryShortSequence_HasNonEmptySyllablesCoveringTheInputOnce()
        {
            await Task.Run(() =>
            {
                foreach (var sequence in Sequences(maxLength: 5))
                    AssertCoversInputOnce(sequence, KhmerSyllableScanner.Scan(sequence));
            }, TestContext.Current.CancellationToken);
        }

        [Fact(Timeout = 120_000)]
        public async Task EveryShortSequence_MatchesTheGrammarsLongestMatch()
        {
            await Task.Run(() =>
            {
                foreach (var sequence in Sequences(maxLength: 4))
                    Assert.Equal(LongestMatch(sequence), KhmerSyllableScanner.Scan(sequence));
            }, TestContext.Current.CancellationToken);
        }

        private static Task<List<KhmerSyllable>> ScanInBackground(CancellationToken cancellationToken, params KhmerCategory[] categories) =>
            Task.Run(() => KhmerSyllableScanner.Scan(categories), cancellationToken);

        private static IEnumerable<KhmerCategory[]> Sequences(int maxLength)
        {
            var values = Enum.GetValues<KhmerCategory>();
            IEnumerable<KhmerCategory[]> previous = [[]];
            for (var length = 1; length <= maxLength; length++)
            {
                var next = previous.SelectMany(head => values, (head, value) => (KhmerCategory[])[.. head, value]).ToArray();
                foreach (var sequence in next)
                    yield return sequence;
                previous = next;
            }
        }

        private static void AssertCoversInputOnce(KhmerCategory[] input, List<KhmerSyllable> syllables)
        {
            var next = 0;
            foreach (var syllable in syllables)
            {
                if (syllable.Start != next || syllable.Length < 1)
                    Assert.Fail($"[{string.Join(' ', input.Take(20))}]: syllable at {syllable.Start} of length {syllable.Length}, expected start {next}");
                next += syllable.Length;
            }

            Assert.Equal(input.Length, next);
        }

        /// <summary>HarfBuzz's grammar as regular expressions over one letter per category, matched the way its scanner matches it:
        /// the longest rule wins, the earlier rule on a tie, and any single symbol when no rule matches.</summary>
        private static List<KhmerSyllable> LongestMatch(KhmerCategory[] categories)
        {
            var text = string.Concat(categories.Select(Letter));
            var syllables = new List<KhmerSyllable>();
            for (var start = 0; start < text.Length;)
            {
                var (length, type) = (1, KhmerSyllableType.NonKhmerCluster);
                for (var end = text.Length; end > start; end--)
                {
                    var candidate = text[start..end];
                    if (ConsonantSyllableRule.IsMatch(candidate))
                        (length, type) = (end - start, KhmerSyllableType.ConsonantSyllable);
                    else if (BrokenClusterRule.IsMatch(candidate))
                        (length, type) = (end - start, KhmerSyllableType.BrokenCluster);
                    else
                        continue;
                    break;
                }

                syllables.Add(new KhmerSyllable(start, length, type));
                start += length;
            }

            return syllables;
        }

        private static char Letter(KhmerCategory category) => category switch
        {
            KhmerCategory.C => 'C',
            KhmerCategory.Ra => 'R',
            KhmerCategory.V => 'V',
            KhmerCategory.H => 'H',
            KhmerCategory.ZWJ => 'J',
            KhmerCategory.ZWNJ => 'N',
            KhmerCategory.Robatic => 'B',
            KhmerCategory.Xgroup => 'X',
            KhmerCategory.Ygroup => 'Y',
            KhmerCategory.VPre => 'p',
            KhmerCategory.VAbv => 'a',
            KhmerCategory.VBlw => 'b',
            KhmerCategory.VPst => 's',
            KhmerCategory.Placeholder => 'P',
            KhmerCategory.DottedCircle => 'D',
            _ => 'O',
        };

        private const string Cn = "(?:[CRV](?:[JN]?B)?)";
        private const string Xg = "(?:[JN]*X)*";
        private const string SyllableTail = $"{Xg}p?{Xg}b?{Xg}(?:[JN]?a)?{Xg}s?{Xg}(?:H[CRV])?Y*";
        private const string BrokenClusterPattern = $"B?(?:H{Cn})*(?:H|{SyllableTail})";

        private static readonly Regex ConsonantSyllableRule = new($@"\A(?:{Cn}|[PD]){BrokenClusterPattern}\z");
        private static readonly Regex BrokenClusterRule = new($@"\A{BrokenClusterPattern}\z");
    }
}
