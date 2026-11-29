using System;

namespace PeachBrackets.Html.Utils
{
    /// <summary>
    /// A case-folded 32-bit FNV-1a hash of a tag name, id, class name or attribute name.
    /// </summary>
    /// <remarks>
    /// Two names that are equal under <see cref="StringComparison.OrdinalIgnoreCase"/> hash alike, so the hash is a
    /// <b>superset prefilter</b>: a differing hash proves the names differ in every document mode, an equal hash proves nothing.
    /// The final comparison still belongs to the node (<c>NameComparison</c>/<c>ClassAndIdComparison</c>), because standards-mode
    /// class and id values and foreign-content names are case-sensitive. Hash 0 is never produced for a non-empty name, so 0 can
    /// stand for "absent".
    /// </remarks>
    internal static class IdentHash
    {
        private const uint OffsetBasis = 2166136261;
        private const uint Prime = 16777619;

        /// <summary>Salts keep a tag <c>div</c>, a class <c>div</c> and an id <c>div</c> from sharing Bloom filter bits.</summary>
        internal const uint TagSalt = 0x1B873593;
        internal const uint IdSalt = 0xCC9E2D51;
        internal const uint ClassSalt = 0x85EBCA6B;

        /// <summary>The hash of <paramref name="name"/>, folded to a single case; 0 for an empty name.</summary>
        internal static uint Of(ReadOnlySpan<char> name)
        {
            if (name.IsEmpty) return 0;

            var hash = OffsetBasis;
            foreach (var c in name)
            {
                // Same fold as OrdinalIgnoreCase: ASCII to lower, anything else through the invariant upper-case mapping.
                var folded = c < 0x80
                    ? (c is >= 'A' and <= 'Z' ? (char)(c | 0x20) : c)
                    : char.ToUpperInvariant(c);
                hash = (hash ^ (byte)folded) * Prime;
                hash = (hash ^ (byte)(folded >> 8)) * Prime;
            }

            return hash == 0 ? 1u : hash;
        }

        /// <summary>The hash of a name as the given kind of identifier (tag, id or class), for the Bloom filter.</summary>
        internal static uint Salted(uint hash, uint salt) => hash == 0 ? 0 : (hash ^ salt) | 1u;
    }
}
