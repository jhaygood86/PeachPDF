using PeachBrackets.Css;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Html
{
    /// <summary>A selector the <see cref="ElementQuery"/> was given that is not a valid selector list (a DOM <c>SyntaxError</c>).</summary>
    internal sealed class SelectorSyntaxException(string selectors)
        : ArgumentException($"'{selectors}' is not a valid selector.", nameof(selectors));

    /// <summary>
    /// <c>querySelector</c>, <c>querySelectorAll</c>, <c>matches</c> and <c>closest</c> over any <see cref="ICssDomNode"/> tree: the box tree of an HTML
    /// document, or an SVG one. A selector list is parsed and compiled once (see <see cref="Compile"/>) and matched by the same flat, right-to-left
    /// chains the cascade uses, so a query is answered with hash comparisons before any compound is asked in full, and the walk keeps an
    /// <see cref="AncestorBloomFilter"/> so a selector that needs an ancestor the path does not have costs no walk up the tree.
    /// </summary>
    /// <remarks>
    /// Elements are walked in document order through <see cref="ICssDomNode.Children"/>, which looks through the anonymous boxes layout wraps content in.
    /// Matching is against the whole document, not the subtree: <c>div p</c> queried on a <c>p</c>'s parent <c>section</c> still finds a <c>p</c> whose
    /// <c>div</c> is above the <c>section</c>. <c>:scope</c> is the element the query was made on.
    /// </remarks>
    internal static class ElementQuery
    {
        // A page asks for a handful of selectors, over and over; a script that builds selectors from data could ask for endlessly many.
        private const int CacheLimit = 512;

        private static readonly ConcurrentDictionary<string, CompiledQuery> Cache = new(StringComparer.Ordinal);

        // One parser for every query, used under its lock: a parser holds the state of the text it is reading.
        private static readonly StylesheetParser SelectorParser = new();
        private static readonly object ParserLock = new();

        /// <summary>A parsed and compiled selector list.</summary>
        internal sealed class CompiledQuery
        {
            internal CompiledQuery(CssData.CompiledSelector[] alternatives)
            {
                Alternatives = alternatives;
                NeedsAncestors = alternatives.Any(a => a.AncestorMask != 0);
            }

            internal CssData.CompiledSelector[] Alternatives { get; }

            /// <summary>Whether any alternative needs a particular ancestor, so the walk has a use for the ancestor filter; a selector of the element's own names does not.</summary>
            internal bool NeedsAncestors { get; }

            /// <summary>Whether <paramref name="node"/> matches any alternative. <paramref name="ancestorMask"/> is the filter of the path above it, all ones when unknown.</summary>
            internal bool Matches(ICssDomNode node, ulong ancestorMask)
            {
                foreach (var alternative in Alternatives)
                {
                    if ((ancestorMask & alternative.AncestorMask) == alternative.AncestorMask && CssData.MatchesChain(alternative.Chain, node))
                        return true;
                }

                return false;
            }
        }

        /// <summary>Parses and compiles a selector list; the same text gives the same <see cref="CompiledQuery"/> while it is kept.</summary>
        /// <exception cref="SelectorSyntaxException">the text is not a valid selector list</exception>
        internal static CompiledQuery Compile(string selectors)
        {
            ArgumentNullException.ThrowIfNull(selectors);
            if (Cache.TryGetValue(selectors, out var cached)) return cached;

            ISelector? parsed;
            lock (ParserLock) parsed = SelectorParser.ParseSelector(selectors);
            if (parsed is null) throw new SelectorSyntaxException(selectors);
            var compiled = new CompiledQuery(CssData.CompileForQuery(parsed));
            if (Cache.Count < CacheLimit) Cache.TryAdd(selectors, compiled);
            return compiled;
        }

        /// <summary>Whether <paramref name="element"/> is an element the selector list matches, with <c>:scope</c> being the element itself.</summary>
        internal static bool Matches(ICssDomNode element, string selectors) => Matches(element, Compile(selectors));

        internal static bool Matches(ICssDomNode element, CompiledQuery query)
        {
            if (element.TagName is null) return false;
            using var scope = CssData.BindScope(element);
            return query.Matches(element, ulong.MaxValue);
        }

        /// <summary>The closest element at or above <paramref name="element"/> that the selector list matches, with <c>:scope</c> being <paramref name="element"/>.</summary>
        internal static ICssDomNode? Closest(ICssDomNode element, string selectors)
        {
            var query = Compile(selectors);
            using var scope = CssData.BindScope(element);
            for (var node = element; node is not null; node = node.Parent)
            {
                if (node.TagName is not null && query.Matches(node, ulong.MaxValue)) return node;
            }

            return null;
        }

        /// <summary>The first element below <paramref name="scope"/>, in document order, that the selector list matches; null when none does.</summary>
        internal static ICssDomNode? QuerySelector(ICssDomNode scope, string selectors) => QuerySelector(scope, Compile(selectors));

        internal static ICssDomNode? QuerySelector(ICssDomNode scope, CompiledQuery query)
        {
            var found = Search(scope, query, firstOnly: true);
            return found.Count > 0 ? found[0] : null;
        }

        /// <summary>Every element below <paramref name="scope"/> that the selector list matches, in document order (the scope itself is not one).</summary>
        internal static List<ICssDomNode> QuerySelectorAll(ICssDomNode scope, string selectors) => Search(scope, Compile(selectors), firstOnly: false);

        internal static List<ICssDomNode> QuerySelectorAll(ICssDomNode scope, CompiledQuery query) => Search(scope, query, firstOnly: false);

        private static List<ICssDomNode> Search(ICssDomNode scope, CompiledQuery query, bool firstOnly)
        {
            var results = new List<ICssDomNode>();
            if (query.Alternatives.Length == 0) return results;

            // The filter holds the names of everything above the node being asked about: seeded with the scope and its ancestors, then kept as the walk goes
            // down and back up. The scope's own ancestors count for a selector that reaches above it.
            Span<byte> counters = stackalloc byte[AncestorBloomFilter.CounterCount];
            var filter = new AncestorBloomFilter(counters);
            for (var ancestor = scope; ancestor is not null; ancestor = ancestor.Parent)
                filter.Enter(ancestor.TagHash, ancestor.IdHash, ancestor.ClassHashes);

            using var binding = CssData.BindScope(scope);
            if (query.NeedsAncestors)
                WalkWithFilter(scope, query, ref filter, firstOnly, results);
            else
                Walk(scope, query, firstOnly, results);
            return results;
        }

        // A selector that asks only about the element itself needs no path, so the walk does not keep one.
        private static bool Walk(ICssDomNode parent, CompiledQuery query, bool firstOnly, List<ICssDomNode> results)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            var children = parent.Children;
            for (var i = 0; i < children.Count; i++)
            {
                var child = children[i];
                if (child.TagName is null) continue;

                if (query.Matches(child, ulong.MaxValue))
                {
                    results.Add(child);
                    if (firstOnly) return true;
                }

                if (Walk(child, query, firstOnly, results)) return true;
            }

            return false;
        }

        private static bool WalkWithFilter(ICssDomNode parent, CompiledQuery query, ref AncestorBloomFilter filter, bool firstOnly, List<ICssDomNode> results)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            var children = parent.Children;
            for (var i = 0; i < children.Count; i++)
            {
                var child = children[i];
                if (child.TagName is null) continue;

                if (query.Matches(child, filter.MaskForMatching))
                {
                    results.Add(child);
                    if (firstOnly) return true;
                }

                var tag = child.TagHash;
                var id = child.IdHash;
                var classes = child.ClassHashes;
                filter.Enter(tag, id, classes);
                try
                {
                    if (WalkWithFilter(child, query, ref filter, firstOnly, results)) return true;
                }
                finally
                {
                    filter.Leave(tag, id, classes);
                }
            }

            return false;
        }
    }
}
