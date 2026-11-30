using PeachBrackets.Css;
using PeachBrackets.Html.Dom;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace PeachBrackets.Html.Parse
{
    /// <summary>
    /// The computed style an element ends up with, by what the cascade was given to make it from: the ordered rules that matched it, its own tag and
    /// attributes, the style it came into the cascade with and whether its parent lays out items. Two elements that agree on all of them get the same style from the same
    /// declarations in the same order, so the second skips applying them. Unlike <see cref="DomParser"/>'s sibling sharing, which decides before
    /// matching and so needs a rule set that cannot tell siblings apart, this one is keyed on the rules that <em>did</em> match, so an element at any
    /// place in the document - with a structural selector or not - can use another's style when the same rules matched it.
    /// </summary>
    /// <remarks>
    /// Styles and rules are compared by reference: computed styles are shared (<see cref="StyleTransitionCache"/>), and an equal style that is not the
    /// same instance only costs a miss. The cache is per document, so a different style sheet, media or container size never meets an entry made for
    /// another; it stops taking entries at <see cref="Capacity"/>, a bound on memory that a document of many different elements would otherwise exceed.
    /// </remarks>
    internal sealed class MatchedPropertiesCache
    {
        internal const int Capacity = 8192;

        private readonly Dictionary<int, List<Entry>> _buckets = [];
        private int _count;

        /// <summary>How many lookups found an entry.</summary>
        internal int Hits { get; private set; }

        /// <summary>How many lookups found none.</summary>
        internal int Misses { get; private set; }

        /// <summary>How many entries the cache holds.</summary>
        internal int Count => _count;

        internal sealed class Entry
        {
            internal Entry(HtmlTag tag, Type boxType, ComputedStyle before, bool parentIsItemContainer, IStyleRule[] uaRules, (IStyleRule Rule, int Rank)[] authorRules, ComputedStyle style, bool? wasBlockLevel, ComputedStyle? elementStyle)
            {
                Tag = tag;
                BoxType = boxType;
                Before = before;
                ParentIsItemContainer = parentIsItemContainer;
                UaRules = uaRules;
                AuthorRules = authorRules;
                Style = style;
                WasBlockLevel = wasBlockLevel;
                ElementStyle = elementStyle;
            }

            internal HtmlTag Tag { get; }
            internal Type BoxType { get; }
            internal ComputedStyle Before { get; }
            /// <summary>Whether the parent was a flex or grid container, the one thing the apply steps read of the parent that its style does not already hand down.</summary>
            internal bool ParentIsItemContainer { get; }
            internal IStyleRule[] UaRules { get; }
            internal (IStyleRule Rule, int Rank)[] AuthorRules { get; }

            /// <summary>The style the first element with this key ended up with.</summary>
            internal ComputedStyle Style { get; }

            /// <summary>What blockification found out about it (<see cref="CssBox.WasBlockLevelBeforeBlockification"/>), which the style does not hold.</summary>
            internal bool? WasBlockLevel { get; }

            /// <summary>The style before box generation adjusted it (<see cref="PeachBrackets.Dom.Element.CascadedStyle"/>).</summary>
            internal ComputedStyle? ElementStyle { get; }
        }

        /// <summary>A hash of the key, from the identity of the rules and styles (the same on every call for the same instances).</summary>
        internal static int HashOf(HtmlTag tag, Type boxType, ComputedStyle before, bool parentIsItemContainer, List<IStyleRule> uaRules, List<CssData.LayeredStyleRule> authorRules)
        {
            var hash = new HashCode();
            hash.Add(tag.Idents.TagHash);
            hash.Add(tag.Idents.IdHash);
            foreach (var classHash in tag.Idents.ClassHashes) hash.Add(classHash);
            hash.Add(boxType);
            hash.Add(RuntimeHelpers.GetHashCode(before));
            hash.Add(parentIsItemContainer);
            foreach (var rule in uaRules) hash.Add(RuntimeHelpers.GetHashCode(rule));
            hash.Add(-1);
            foreach (var layered in authorRules)
            {
                hash.Add(RuntimeHelpers.GetHashCode(layered.Rule));
                hash.Add(layered.LayerRank);
            }

            return hash.ToHashCode();
        }

        internal Entry? Find(int hash, HtmlTag tag, Type boxType, ComputedStyle before, bool parentIsItemContainer, List<IStyleRule> uaRules, List<CssData.LayeredStyleRule> authorRules)
        {
            if (_buckets.TryGetValue(hash, out var bucket))
            {
                foreach (var entry in bucket)
                {
                    if (ReferenceEquals(entry.Before, before) && entry.ParentIsItemContainer == parentIsItemContainer && entry.BoxType == boxType
                        && SameRules(entry, uaRules, authorRules) && entry.Tag.HasSameSignature(tag))
                    {
                        Hits++;
                        return entry;
                    }
                }
            }

            Misses++;
            return null;
        }

        /// <summary>Stores the style an element ended up with. Returns null (and stores nothing) once the cache is full.</summary>
        internal Entry? Add(int hash, HtmlTag tag, Type boxType, ComputedStyle before, bool parentIsItemContainer, List<IStyleRule> uaRules, List<CssData.LayeredStyleRule> authorRules, ComputedStyle style, bool? wasBlockLevel, ComputedStyle? elementStyle)
        {
            if (_count >= Capacity) return null;

            var author = new (IStyleRule Rule, int Rank)[authorRules.Count];
            for (var i = 0; i < author.Length; i++) author[i] = (authorRules[i].Rule, authorRules[i].LayerRank);

            var entry = new Entry(tag, boxType, before, parentIsItemContainer, [.. uaRules], author, style, wasBlockLevel, elementStyle);
            if (!_buckets.TryGetValue(hash, out var bucket)) _buckets[hash] = bucket = [];
            bucket.Add(entry);
            _count++;
            return entry;
        }

        private static bool SameRules(Entry entry, List<IStyleRule> uaRules, List<CssData.LayeredStyleRule> authorRules)
        {
            if (entry.UaRules.Length != uaRules.Count || entry.AuthorRules.Length != authorRules.Count) return false;

            for (var i = 0; i < uaRules.Count; i++)
                if (!ReferenceEquals(entry.UaRules[i], uaRules[i])) return false;

            for (var i = 0; i < authorRules.Count; i++)
            {
                if (!ReferenceEquals(entry.AuthorRules[i].Rule, authorRules[i].Rule) || entry.AuthorRules[i].Rank != authorRules[i].LayerRank) return false;
            }

            return true;
        }
    }
}
