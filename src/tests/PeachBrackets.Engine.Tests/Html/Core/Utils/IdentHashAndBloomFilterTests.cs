using PeachBrackets.Html.Utils;

namespace PeachBrackets.Engine.Tests.Html.Core.Utils
{
    public class IdentHashAndBloomFilterTests
    {
        [Theory]
        [InlineData("div", "DIV")]
        [InlineData("Content-Box", "content-box")]
        [InlineData("straße", "STRASSE", false)] // not OrdinalIgnoreCase-equal: must be free to differ
        [InlineData("ÄÖÜ", "äöü")]
        public void Hash_IsEqualForNamesEqualUnderOrdinalIgnoreCase(string a, string b, bool equalNames = true)
        {
            Assert.Equal(equalNames, string.Equals(a, b, StringComparison.OrdinalIgnoreCase));
            if (equalNames) Assert.Equal(IdentHash.Of(a), IdentHash.Of(b));
        }

        [Fact]
        public void Hash_OfDifferentNames_Differs()
        {
            Assert.NotEqual(IdentHash.Of("div"), IdentHash.Of("span"));
            Assert.NotEqual(IdentHash.Of("a"), IdentHash.Of("b"));
        }

        [Fact]
        public void Hash_OfEmpty_IsZeroAndNeverProducedForAName()
        {
            Assert.Equal(0u, IdentHash.Of(""));
            Assert.NotEqual(0u, IdentHash.Of("x"));
        }

        [Fact]
        public void Salting_SeparatesTagClassAndId()
        {
            var h = IdentHash.Of("box");
            Assert.NotEqual(IdentHash.Salted(h, IdentHash.TagSalt), IdentHash.Salted(h, IdentHash.ClassSalt));
            Assert.NotEqual(IdentHash.Salted(h, IdentHash.IdSalt), IdentHash.Salted(h, IdentHash.ClassSalt));
            Assert.Equal(0u, IdentHash.Salted(0, IdentHash.TagSalt));
        }

        [Fact]
        public void Filter_HoldsWhatWasAdded_AndNoFalseNegatives()
        {
            Span<byte> counters = stackalloc byte[AncestorBloomFilter.CounterCount];
            var filter = new AncestorBloomFilter(counters);
            var names = new[] { "html", "body", "main", "ul", "li", "a", "span" };
            foreach (var n in names) filter.Add(IdentHash.Salted(IdentHash.Of(n), IdentHash.TagSalt));

            foreach (var n in names)
                Assert.True(filter.MayContain(AncestorBloomFilter.BitsOf(IdentHash.Salted(IdentHash.Of(n), IdentHash.TagSalt))));
        }

        [Fact]
        public void Filter_AfterRemoval_ReturnsToEmpty()
        {
            Span<byte> counters = stackalloc byte[AncestorBloomFilter.CounterCount];
            var filter = new AncestorBloomFilter(counters);
            var h = IdentHash.Salted(IdentHash.Of("section"), IdentHash.ClassSalt);

            filter.Add(h);
            filter.Add(h);
            filter.Remove(h);
            Assert.NotEqual(0UL, filter.Mask); // still entered once
            filter.Remove(h);
            Assert.Equal(0UL, filter.Mask);
        }

        [Fact]
        public void Filter_RejectsAnIdentifierThePathLacks()
        {
            Span<byte> counters = stackalloc byte[AncestorBloomFilter.CounterCount];
            var filter = new AncestorBloomFilter(counters);
            filter.Add(IdentHash.Salted(IdentHash.Of("div"), IdentHash.TagSalt));

            // With one identifier in a 64-bit filter, most others are definitely absent; at least one of these must be rejected.
            var rejected = 0;
            foreach (var n in new[] { "p", "q", "r", "s", "t", "u", "v", "w" })
                if (!filter.MayContain(AncestorBloomFilter.BitsOf(IdentHash.Salted(IdentHash.Of(n), IdentHash.ClassSalt)))) rejected++;
            Assert.True(rejected > 0);
        }

        [Fact]
        public void Filter_CollisionIsAFalsePositiveOnly_NeverAFalseNegative()
        {
            Span<byte> counters = stackalloc byte[AncestorBloomFilter.CounterCount];
            var filter = new AncestorBloomFilter(counters);
            var rng = new Random(1234);
            var present = new List<uint>();
            for (var i = 0; i < 40; i++)
            {
                var h = IdentHash.Salted(IdentHash.Of("n" + rng.Next()), IdentHash.ClassSalt);
                present.Add(h);
                filter.Add(h);
            }

            // Saturated filter: everything added is still reported present (a false positive for others is acceptable).
            foreach (var h in present) Assert.True(filter.MayContain(AncestorBloomFilter.BitsOf(h)));
        }

        [Fact]
        public void Filter_CounterSaturation_NeverClearsABitStillHeld()
        {
            Span<byte> counters = stackalloc byte[AncestorBloomFilter.CounterCount];
            var filter = new AncestorBloomFilter(counters);
            var h = IdentHash.Salted(IdentHash.Of("div"), IdentHash.TagSalt);

            for (var i = 0; i < 300; i++) filter.Add(h);   // deeper than a byte counter holds
            for (var i = 0; i < 299; i++) filter.Remove(h); // one element of the path is still entered

            Assert.True(filter.MayContain(AncestorBloomFilter.BitsOf(h)));
        }

        [Fact]
        public void Filter_RequiresSixtyFourCounters()
        {
            Assert.Throws<ArgumentException>(() =>
            {
                Span<byte> tooFew = stackalloc byte[8];
                _ = new AncestorBloomFilter(tooFew);
            });
        }
    }
}
