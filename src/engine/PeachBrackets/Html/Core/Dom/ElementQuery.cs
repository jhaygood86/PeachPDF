using PeachBrackets.Css;
using PeachBrackets.Html.Dom;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace PeachBrackets.Html
{
    /// <summary>A selector the <see cref="ElementQuery"/> was given that is not a valid selector list (a DOM <c>SyntaxError</c>).</summary>
    internal sealed class SelectorSyntaxException(string selectors)
        : ArgumentException($"'{selectors}' is not a valid selector.", nameof(selectors));

    /// <summary>
    /// <c>querySelector</c>, <c>querySelectorAll</c>, <c>matches</c> and <c>closest</c> over any <see cref="ICssDomNode"/> tree: the box tree of an HTML
    /// document, or an SVG one. A selector list is parsed and compiled once (see <see cref="Compile"/>) and matched by the same flat, right-to-left
    /// chains the cascade uses, so an element that cannot match is turned away by comparing the hashes of its tag, id and classes, before any compound is
    /// asked in full.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Elements are walked in document order, looking through the anonymous boxes layout wraps content in. Matching is against the whole document, not the
    /// subtree: <c>div p</c> queried on a <c>p</c>'s parent <c>section</c> still finds a <c>p</c> whose <c>div</c> is above the <c>section</c>.
    /// <c>:scope</c> is the element the query was made on.
    /// </para>
    /// <para>
    /// No ancestor filter (<see cref="PeachBrackets.Html.Utils.AncestorBloomFilter"/>) is kept while walking, though the cascade keeps one. It was tried and measured:
    /// a query asks one selector of each element, and the filter's cost per element (counting its names in and out) was more than the ancestor walk it saved
    /// (roughly 0.5 ms of 2 ms over 19,000 elements for <c>h2 + ul li</c>), where the cascade asks thousands of rules of each element and shares the one filter.
    /// </para>
    /// </remarks>
    internal static class ElementQuery
    {
        // A page asks for a handful of selectors, over and over; a script that builds selectors from data could ask for endlessly many.
        private const int CacheLimit = 512;

        /// <summary>
        /// Whether a query over a box tree walks the boxes themselves (true) or goes through <see cref="ICssDomNode.Children"/> at every level (false). The
        /// two find the same elements; the first looks through anonymous boxes itself and reads each tag's cached identifiers directly, so it costs
        /// no interface call per element. The switch is for the tests and the benchmark that compare them.
        /// </summary>
        internal static bool UseBoxWalk { get; set; } = true;

        private static readonly ConcurrentDictionary<string, CompiledQuery> Cache = new(StringComparer.Ordinal);

        /// <summary>How many compiled selectors are cached now.</summary>
        internal static int CachedCount => Cache.Count;

        // One parser for every query, used under its lock: a parser holds the state of the text it is reading.
        private static readonly StylesheetParser SelectorParser = new();
        private static readonly object ParserLock = new();

        /// <summary>A parsed and compiled selector list.</summary>
        internal sealed class CompiledQuery(CssData.CompiledSelector[] alternatives)
        {
            internal CssData.CompiledSelector[] Alternatives { get; } = alternatives;

            /// <summary>Whether <paramref name="node"/> matches any alternative.</summary>
            internal bool Matches(ICssDomNode node)
            {
                foreach (var alternative in Alternatives)
                {
                    if (CssData.MatchesChain(alternative.Chain, node)) return true;
                }

                return false;
            }

            /// <summary>
            /// Whether the element of <paramref name="box"/> matches any alternative, the subject's identifiers being asked of its tag's own cache before
            /// anything else is. The same answer as <see cref="Matches(ICssDomNode)"/>.
            /// </summary>
            internal bool Matches(CssBox box, HtmlTag.TagIdents idents)
            {
                foreach (var alternative in Alternatives)
                {
                    var chain = alternative.Chain;
                    if (chain.Length > 0 && !chain[0].MayMatch(idents)) continue;

                    if (CssData.MatchesChain(chain, box, subjectPrefiltered: true)) return true;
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
            // Full: start again rather than stop caching, so a host that has seen many selectors still keeps the ones it uses now.
            if (Cache.Count >= CacheLimit) Cache.Clear();
            Cache.TryAdd(selectors, compiled);
            return compiled;
        }

        /// <summary>Whether <paramref name="element"/> is an element the selector list matches, with <c>:scope</c> being the element itself.</summary>
        internal static bool Matches(ICssDomNode element, string selectors) => Matches(element, Compile(selectors));

        internal static bool Matches(ICssDomNode element, CompiledQuery query)
        {
            if (element.TagName is null) return false;
            using var scope = CssData.BindScope(element);
            return query.Matches(element);
        }

        /// <summary>The closest element at or above <paramref name="element"/> that the selector list matches, with <c>:scope</c> being <paramref name="element"/>.</summary>
        internal static ICssDomNode? Closest(ICssDomNode element, string selectors)
        {
            var query = Compile(selectors);
            using var scope = CssData.BindScope(element);
            for (var node = element; node is not null; node = node.Parent)
            {
                if (node.TagName is not null && query.Matches(node)) return node;
            }

            return null;
        }

        /// <summary>The first element below <paramref name="scope"/>, in document order, that the selector list matches; null when none does.</summary>
        internal static ICssDomNode? QuerySelector(ICssDomNode scope, string selectors) => QuerySelector(scope, Compile(selectors));

        /// <param name="scope">The element the query is made on.</param>
        /// <param name="query">The compiled selector list.</param>
        /// <param name="boxesOnly">Whether to leave out elements that are not boxes: those of an inline <c>&lt;math&gt;</c>, which a caller that holds boxes (a script) cannot hold.</param>
        internal static ICssDomNode? QuerySelector(ICssDomNode scope, CompiledQuery query, bool boxesOnly = false)
        {
            var found = Search(scope, query, firstOnly: true, boxesOnly);
            return found.Count > 0 ? found[0] : null;
        }

        /// <summary>Every element below <paramref name="scope"/> that the selector list matches, in document order (the scope itself is not one).</summary>
        internal static List<ICssDomNode> QuerySelectorAll(ICssDomNode scope, string selectors) => Search(scope, Compile(selectors), firstOnly: false, boxesOnly: false);

        /// <inheritdoc cref="QuerySelector(ICssDomNode, CompiledQuery, bool)"/>
        internal static List<ICssDomNode> QuerySelectorAll(ICssDomNode scope, CompiledQuery query, bool boxesOnly = false) => Search(scope, query, firstOnly: false, boxesOnly);

        private static List<ICssDomNode> Search(ICssDomNode scope, CompiledQuery query, bool firstOnly, bool boxesOnly)
        {
            var results = new List<ICssDomNode>();
            if (query.Alternatives.Length == 0) return results;

            using var binding = CssData.BindScope(scope);
            if (UseBoxWalk && scope is CssBox box && (boxesOnly || box is not CssBoxMath))
                WalkBoxes(box, query, firstOnly, boxesOnly, results);
            else
                Walk(scope, query, firstOnly, results);
            return results;
        }

        // The walk over a box tree: an element is a box with a source element; an anonymous box holding boxes (what layout wraps inline content in)
        // is looked through, its boxes standing where the wrapper does; anything else (text, a generated box, an empty anonymous one) is no element
        // and has none below it. This is what ICssDomNode.Children makes of the same boxes (SelectorChildrenView), without building or checking
        // the view. An inline <math> keeps its elements outside the box tree and is walked through the interface.
        private static bool WalkBoxes(CssBox parent, CompiledQuery query, bool firstOnly, bool boxesOnly, List<ICssDomNode> results)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            var boxes = parent.Boxes;
            for (var i = 0; i < boxes.Count; i++)
            {
                var child = boxes[i];
                if (child.HtmlTag is not { } tag)
                {
                    if (child.IsAnonymousWrapper && WalkBoxes(child, query, firstOnly, boxesOnly, results)) return true;
                    continue;
                }

                if (query.Matches(child, tag.Idents))
                {
                    results.Add(child);
                    if (firstOnly) return true;
                }

                // An inline <math> that still holds its source keeps its elements outside the box tree: a boxes-only query takes the boxes it has (none
                // then; the elements of a math a script has materialized are boxes) and any other walks the source through the interface.
                if (child is CssBoxMath && !boxesOnly)
                {
                    if (Walk(child, query, firstOnly, results)) return true;
                }
                else if (WalkBoxes(child, query, firstOnly, boxesOnly, results))
                {
                    return true;
                }
            }

            return false;
        }

        // The walk through ICssDomNode.Children, for a tree that is not a box tree (an SVG document) and for an inline <math>.
        private static bool Walk(ICssDomNode parent, CompiledQuery query, bool firstOnly, List<ICssDomNode> results)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            var children = parent.Children;
            for (var i = 0; i < children.Count; i++)
            {
                var child = children[i];
                if (child.TagName is null) continue;

                if (query.Matches(child))
                {
                    results.Add(child);
                    if (firstOnly) return true;
                }

                if (Walk(child, query, firstOnly, results)) return true;
            }

            return false;
        }
    }
}
