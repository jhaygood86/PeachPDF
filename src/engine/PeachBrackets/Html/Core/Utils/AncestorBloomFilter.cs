using System;

namespace PeachBrackets.Html.Utils
{
    /// <summary>
    /// A counting Bloom filter over the tag, id and class hashes of the elements currently on the path from the root to the box being
    /// styled. A rule whose ancestor compounds need identifiers the path does not hold cannot match, and the filter says so with two
    /// integer operations instead of a walk up the tree.
    /// </summary>
    /// <remarks>
    /// <para>The filter holds 64 bits (<see cref="Mask"/>) over 64 reference counters supplied by the caller (<c>stackalloc byte[64]</c>),
    /// so entering and leaving an element is allocation-free. Each identifier sets two bits. Leaving an element decrements its counters
    /// and clears a bit only when its counter reaches zero.</para>
    /// <para>A counter that reaches 255 is <b>sticky</b>: it is never decremented again, which can only leave a bit set that should be
    /// clear (a false positive, which the real matcher then rejects) and never the reverse. A false negative would drop a matching
    /// rule, so this is the direction the filter must err in.</para>
    /// </remarks>
    internal ref struct AncestorBloomFilter
    {
        /// <summary>The number of counters the caller must supply.</summary>
        internal const int CounterCount = 64;

        private const byte Saturated = 255;

        private readonly Span<byte> _counters;

        /// <summary>Creates a filter over <paramref name="counters"/>, which must be 64 zeroed bytes.</summary>
        internal AncestorBloomFilter(Span<byte> counters)
        {
            if (counters.Length < CounterCount) throw new ArgumentException("A filter needs 64 counters.", nameof(counters));
            _counters = counters;
            Mask = 0;
        }

        /// <summary>The bits currently set.</summary>
        internal ulong Mask { get; private set; }

        /// <summary>
        /// Whether this is the default value, which holds nothing and says nothing: for a caller that starts below the root and has not seeded the
        /// path above it. <see cref="MaskForMatching"/> of it is all ones, so no rule is ruled out.
        /// </summary>
        internal readonly bool IsUnknown => _counters.IsEmpty;

        /// <summary>The mask a matcher should test rules against: <see cref="Mask"/>, or all ones when the path is not known.</summary>
        internal readonly ulong MaskForMatching => _counters.IsEmpty ? ulong.MaxValue : Mask;

        /// <summary>The two bits an identifier hash sets.</summary>
        internal static ulong BitsOf(uint hash)
        {
            if (hash == 0) return 0;
            return (1UL << (int)(hash & 63)) | (1UL << (int)((hash * 0x9E3779B1u) >> 26));
        }

        /// <summary>Counts an identifier of an element that was entered.</summary>
        internal void Add(uint hash)
        {
            if (hash == 0 || _counters.IsEmpty) return;
            Increment((int)(hash & 63));
            Increment((int)((hash * 0x9E3779B1u) >> 26));
        }

        /// <summary>Uncounts an identifier of an element that was left.</summary>
        internal void Remove(uint hash)
        {
            if (hash == 0 || _counters.IsEmpty) return;
            Decrement((int)(hash & 63));
            Decrement((int)((hash * 0x9E3779B1u) >> 26));
        }

        /// <summary>
        /// Whether every bit of <paramref name="required"/> is set, so the path <b>may</b> hold all the identifiers the mask was built from.
        /// False proves it does not.
        /// </summary>
        internal readonly bool MayContain(ulong required) => (MaskForMatching & required) == required;

        /// <summary>Counts the tag, id and class identifiers of an element that was entered.</summary>
        internal void Enter(uint tagHash, uint idHash, uint[] classHashes)
        {
            Add(IdentHash.Salted(tagHash, IdentHash.TagSalt));
            Add(IdentHash.Salted(idHash, IdentHash.IdSalt));
            foreach (var hash in classHashes) Add(IdentHash.Salted(hash, IdentHash.ClassSalt));
        }

        /// <summary>Uncounts what <see cref="Enter"/> counted.</summary>
        internal void Leave(uint tagHash, uint idHash, uint[] classHashes)
        {
            Remove(IdentHash.Salted(tagHash, IdentHash.TagSalt));
            Remove(IdentHash.Salted(idHash, IdentHash.IdSalt));
            foreach (var hash in classHashes) Remove(IdentHash.Salted(hash, IdentHash.ClassSalt));
        }

        private void Increment(int slot)
        {
            ref var counter = ref _counters[slot];
            if (counter != Saturated) counter++;
            Mask |= 1UL << slot;
        }

        private void Decrement(int slot)
        {
            ref var counter = ref _counters[slot];
            if (counter == Saturated || counter == 0) return;
            if (--counter == 0) Mask &= ~(1UL << slot);
        }
    }
}
