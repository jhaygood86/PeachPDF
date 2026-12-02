using PeachBrackets.Dom;
using PeachBrackets.Html.Dom;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace PeachBrackets.Html
{
    /// <summary>
    /// The element children of one parent, indexed once so the structural selectors (<c>:nth-child</c> and its
    /// <c>-last-</c>/<c>-of-type</c> forms, the <c>+</c> and <c>~</c> combinators, <c>:has(+ S)</c>) answer "where does this
    /// element sit among its siblings" in O(1) instead of scanning the parent's children for every element they test.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Without it each of the N rows of a table asks the question of an N-wide parent, so a zebra-striped
    /// <c>tr:nth-child(even)</c> table costs O(N²) time and allocates an N-element list per row; at 30,000 rows that
    /// was most of the cascade. One index per parent makes it O(N) in total.
    /// </para>
    /// <para>
    /// Keyed by the parent's child list. A DOM node's list (<see cref="ChildNodeList"/>) counts its own insertions and
    /// removals, so its index is exactly as old as the list's version: a change anywhere retires it. A box's
    /// <see cref="CssBox.Boxes"/> list is mutated freely with no single choke point to invalidate from, so an index over
    /// one proves itself on every use instead: the child count and the first and last element must be unchanged (the
    /// cascade only ever grows that list, by synthesizing <c>::before</c>/<c>::after</c>/<c>::marker</c> boxes, and
    /// those have no tag so they are not siblings in the sense of any selector here, but they do change the count and
    /// so retire the index conservatively) and the element found at the answered position must be the one asked about.
    /// Only a list that swaps one element for another while keeping its size would go unnoticed, which nothing in the
    /// cascade does.
    /// </para>
    /// <para>
    /// Parents narrower than <see cref="MinChildren"/> are not indexed: scanning a handful of siblings is cheaper than
    /// building a map, and it keeps the common case allocation-free. SVG nodes are not indexed either, since their
    /// <c>Children</c> is rebuilt on every access and there is no stable list to key on.
    /// </para>
    /// </remarks>
    internal sealed class SiblingIndex
    {
        /// <summary>The narrowest parent worth indexing.</summary>
        internal const int MinChildren = 16;

        private static readonly ConditionalWeakTable<object, SiblingIndex> Cache = [];

        private readonly IReadOnlyList<ICssDomNode> _children;
        private readonly int _childCount;

        // For a DOM parent the child list's version when indexed, which is exact; -1 for a box list, which has none.
        private readonly int _version;
        private readonly Dictionary<ICssDomNode, int> _position;
        private readonly int[] _childSlot;

        // Position among same-tag siblings, and how many there are, filled on first use: only the -of-type
        // selectors need them and most documents never write one.
        // Published as one object so a reader never sees the positions without the counts.
        private TypeTables? _typeTables;
        private readonly StringComparer _tagComparer;

        private SiblingIndex(IReadOnlyList<ICssDomNode> children, int version, StringComparison tagComparison)
        {
            _children = children;
            _childCount = children.Count;
            _version = version;
            _tagComparer = StringComparer.FromComparison(tagComparison);

            var elements = new List<ICssDomNode>(children.Count);
            var slots = new List<int>(children.Count);
            for (var i = 0; i < children.Count; i++)
            {
                if (children[i].TagName is null) continue;
                elements.Add(children[i]);
                slots.Add(i);
            }

            Elements = elements;
            _childSlot = [.. slots];
            _position = new Dictionary<ICssDomNode, int>(elements.Count, ReferenceEqualityComparer.Instance);
            for (var i = 0; i < elements.Count; i++) _position[elements[i]] = i;
        }

        /// <summary>
        /// Whether the list still looks like the one indexed. A DOM child list counts its own changes, so the version
        /// says. A box list does not: it must have the same size and its first and last element still where they were.
        /// Neither of those proves the middle unchanged, which is why <see cref="IndexOf"/> checks each answer too.
        /// </summary>
        private bool StillDescribes(IReadOnlyList<ICssDomNode> list, int version)
        {
            if (version != _version) return false;
            if (list.Count != _childCount) return false;
            if (version >= 0 || Elements.Count == 0) return true;

            var first = _childSlot[0];
            var last = _childSlot[^1];
            return ReferenceEquals(list[first], Elements[0]) && ReferenceEquals(list[last], Elements[^1]);
        }

        /// <summary>The element children (those with a tag) in document order.</summary>
        internal List<ICssDomNode> Elements { get; }

        /// <summary>
        /// The index for <paramref name="children"/>, or <c>null</c> when it is not worth having or cannot be kept:
        /// not an HTML box's own child list or a DOM node's, or too short to matter.
        /// </summary>
        internal static SiblingIndex? For(IReadOnlyList<ICssDomNode> children, StringComparison tagComparison)
        {
            int version;
            if (children is List<CssBox>) version = -1;
            else if (children is ChildNodeList nodes) version = nodes.Version;
            else return null;

            if (children.Count < MinChildren) return null;

            if (Cache.TryGetValue(children, out var index) && index.StillDescribes(children, version)) return index;

            index = new SiblingIndex(children, version, tagComparison);
            Cache.AddOrUpdate(children, index);
            return index;
        }

        /// <summary>
        /// <paramref name="node"/>'s position among the elements, or -1 when it is not one of them (a text node, or
        /// not a child of this parent).
        /// </summary>
        internal int IndexOf(ICssDomNode node)
        {
            if (!_position.TryGetValue(node, out var at)) return -1;

            // Proves the index still describes the list: the child must still sit where it was indexed.
            var slot = _childSlot[at];
            return slot < _children.Count && ReferenceEquals(_children[slot], node) ? at : -1;
        }

        /// <summary>
        /// <paramref name="node"/>'s 0-based position among the siblings sharing its tag name, and how many such
        /// siblings there are; <c>(-1, 0)</c> when it is not an element of this parent.
        /// </summary>
        internal (int Position, int Count) TypePositionOf(ICssDomNode node)
        {
            var at = IndexOf(node);
            if (at < 0) return (-1, 0);

            var tables = _typeTables;
            if (tables is null)
            {
                var counts = new Dictionary<string, int>(_tagComparer);
                var positions = new int[Elements.Count];

                for (var i = 0; i < Elements.Count; i++)
                {
                    var tag = Elements[i].TagName!;
                    counts.TryGetValue(tag, out var seen);
                    positions[i] = seen;
                    counts[tag] = seen + 1;
                }

                tables = _typeTables = new TypeTables(positions, counts);
            }

            return (tables.Positions[at], tables.Counts[node.TagName!]);
        }

        private sealed record TypeTables(int[] Positions, Dictionary<string, int> Counts);
    }
}
