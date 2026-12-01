#nullable enable

using System.Linq;
using PeachBrackets.Css;
using PeachBrackets.Html.Dom;

namespace PeachBrackets.Html
{
    /// <summary>
    /// Evaluates an <c>@container</c> rule's enclosing-container chain (<see cref="CssData.ContainerCondition"/>[])
    /// against a specific candidate box, per CSS Containment 3 SS7. The per-element analogue of
    /// <see cref="MediaQueryMatcher"/>: where <c>@media</c>'s truthiness is a single fact resolved once
    /// per render (page geometry doesn't vary per box), <c>@container</c>'s truthiness depends on which
    /// ancestor the candidate box's own nearest matching query container resolves to
    /// (<see cref="CssBox.FindNearestQueryContainer"/>), so this is evaluated per candidate box, in
    /// <see cref="CssData"/>'s <c>GatherMatchedRules.Collect</c>.
    /// </summary>
    /// <remarks>
    /// A size condition's grammar is the same <see cref="MediaList"/>/<see cref="Medium"/>/<see cref="MediaFeature"/>
    /// tree <c>@media</c> already parses through (<c>ContainerRule</c> reuses <c>FillMediaList</c>
    /// wholesale) - conjunctive nesting levels, comma-OR within a level, <c>not</c> via
    /// <c>Medium.IsInverse</c>, exactly mirroring <see cref="MediaQueryMatcher.Matches"/>'s shape. A
    /// <c>Medium.Type</c> is never meaningfully set for a container condition (there is no container
    /// "type" keyword the way <c>screen</c>/<c>print</c> exist for <c>@media</c>), so it is not checked
    /// here.
    /// </remarks>
    internal static class ContainerQueryMatcher
    {
        /// <summary>Whether a container query is asked of <paramref name="node"/> at all: an HTML box or element (an SVG node has no query container, and skips the check as a rule with no <c>@container</c> does).</summary>
        internal static bool AppliesTo(ICssDomNode node) => node is CssBox || node is PeachBrackets.Dom.Element { IsHtmlElement: true } || node is PeachBrackets.Dom.PseudoElement { Originating.IsHtmlElement: true };

        /// <summary>A query container found for a node: the style it has, and what its size was recorded under.</summary>
        internal readonly record struct QueryContainer(StyleCarrier Style, CssBox? Box, PeachBrackets.Dom.Element? Element);

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PeachBrackets.Dom.Element, StyleBuilder> ElementStyles = new();

        /// <summary>The style an element computed to, as a carrier the style conditions can read; null when the element has not been styled yet.</summary>
        internal static StyleCarrier? StyleOf(PeachBrackets.Dom.Element element)
        {
            if (element.CascadedStyle is not { } style)
                return null;

            var carrier = ElementStyles.GetValue(element, key => new StyleBuilder(key.OwnerDocument?.LayoutContainer, null, key, null, false));
            if (!ReferenceEquals(carrier.ComputedStyle, style))
                carrier.AdoptComputedStyle(style);

            return carrier;
        }

        // The parent an element's box has in the flattened tree: the slot it is assigned to, else the host when its parent is a shadow root.
        private static PeachBrackets.Dom.Element? FlatParent(PeachBrackets.Dom.Element element) =>
            element.AssignedSlot ?? (element.ParentNode is PeachBrackets.Dom.ShadowRoot root ? root.Host : element.ParentNode as PeachBrackets.Dom.Element);

        /// <summary>
        /// The nearest ancestor eligible as a query container for <paramref name="node"/> (CSS Containment 3 §7.2), as <see cref="CssBox.FindNearestQueryContainer"/> finds it for a box and by the same
        /// rule for an element, through the style the ancestors computed to.
        /// </summary>
        internal static QueryContainer? FindContainer(ICssDomNode node, string? name, CssBox.QueryKind kind)
        {
            if (node is CssBox box)
                return box.FindNearestQueryContainer(name, kind) is { } found ? new QueryContainer(found, found, null) : null;

            // A pseudo-element is a child of its element, which can be the container: the search starts at the element, as it does from a pseudo-element's box at its parent box.
            PeachBrackets.Dom.Element? start;
            if (node is PeachBrackets.Dom.PseudoElement virtualPseudo) start = virtualPseudo.Originating;
            else if (node is PeachBrackets.Dom.Element element) start = FlatParent(element);
            else return null;

            for (var candidate = start; candidate is not null; candidate = FlatParent(candidate))
            {
                if (StyleOf(candidate) is not { } style)
                    continue;

                var eligible = kind != CssBox.QueryKind.Size || style.ContainerType.Value is PeachBrackets.Css.ContainerType.Size or PeachBrackets.Css.ContainerType.InlineSize;
                if (eligible && (name is null || ContainerNameMatches(style.ContainerName, name)))
                    return new QueryContainer(style, null, candidate);
            }

            return null;
        }

        private static bool ContainerNameMatches(string containerName, string queriedName)
        {
            if (string.IsNullOrEmpty(containerName) || containerName == Keywords.None) return false;

            foreach (var part in containerName.Split(' ', System.StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.Equals(part, queriedName, System.StringComparison.Ordinal)) return true;
            }

            return false;
        }

        internal static bool Matches(CssData.ContainerCondition[]? enclosingContainers, ICssDomNode node, ContainerQuerySizes? sizes)
        {
            if (enclosingContainers is null) return true;

            foreach (var level in enclosingContainers)
            {
                var result = level switch
                {
                    { Mixed: { } mixed } => mixed.Evaluate(node, level.Name, sizes),
                    { StyleCondition: { } styleCondition } => EvaluateStyle(styleCondition, node, level.Name),
                    { SizeCondition: { } sizeCondition } => EvaluateSize(sizeCondition, node, level.Name, sizes),
                    _ => false,
                };

                if (result != true) return false;
            }

            return true;
        }

        /// <summary>
        /// A <c>style()</c> query against the nearest style container. CSS Containment 3 §7.2: no eligible container at all is
        /// the "unknown" state (<c>null</c>), which is falsy for @container - a deliberate divergence from @media's
        /// permissive-on-missing-geometry stance (a missing container here is invalid authoring, not a missing render context).
        /// </summary>
        internal static bool? EvaluateStyle(IStyleQueryCondition condition, ICssDomNode node, string? containerName)
        {
            var styleContainer = FindContainer(node, containerName, CssBox.QueryKind.Style);
            return styleContainer is null ? null : condition.Check(styleContainer.Value.Style);
        }

        /// <summary>A size-feature query against the nearest size container; <c>null</c> (unknown) when there is none or it has no size data yet.</summary>
        internal static bool? EvaluateSize(MediaList condition, ICssDomNode node, string? containerName, ContainerQuerySizes? sizes)
        {
            var sizeContainer = FindContainer(node, containerName, CssBox.QueryKind.Size);
            if (sizeContainer is null) return null;

            // No size data yet (the convergence loop's bootstrap pass) or this container isn't a
            // size-tracking one after all (shouldn't happen given FindNearestQueryContainer's own
            // Size-kind filter, but the lookup can still miss if a size box hasn't been visited by
            // BuildContainerQuerySizes for some reason) - falsy either way, not permissive.
            ContainerQueryContext ctx = default;
            if (sizes is null || !(sizeContainer.Value.Box is { } sizeBox ? sizes.TryGet(sizeBox, out ctx) : sizes.TryGet(sizeContainer.Value.Element!, out ctx))) return null;

            foreach (var medium in condition)
            {
                var matches = medium.Features.All(feature => FeatureMatches(feature, ctx));
                if (medium.IsInverse) matches = !matches;
                if (matches) return true;
            }

            return false;
        }

        /// <summary>
        /// The container-valid feature subset (CSS Containment 3 SS7.3) - narrower than <c>@media</c>'s:
        /// no <c>color</c>/<c>resolution</c>/<c>hover</c>/etc., since those describe the output device,
        /// not a container's own box. <c>width</c>/<c>aspect-ratio</c>/<c>orientation</c> are always
        /// physical (never adjusted for the container's own <c>writing-mode</c>); <c>inline-size</c>/
        /// <c>block-size</c> follow the container's own inline/block axis instead, rotating onto the
        /// orthogonal physical axis under <c>vertical-rl</c>/<c>vertical-lr</c> (CSS Writing Modes 4
        /// §7.1) - <c>width</c>/<c>inline-size</c> and <c>height</c>/<c>block-size</c> only coincide
        /// under the container's default <c>horizontal-tb</c>. <c>height</c>/<c>block-size</c>/
        /// <c>aspect-ratio</c>/<c>orientation</c> are false (not permissive) against an
        /// <c>inline-size</c>-only container, since it tracks only its own inline axis
        /// (<see cref="ContainerQueryContext.HeightPt"/>/<see cref="ContainerQueryContext.BlockSizePt"/>
        /// are both <c>null</c> there).
        /// </summary>
        private static bool FeatureMatches(MediaFeature feature, ContainerQueryContext ctx)
        {
            var name = feature.Name.ToLowerInvariant();
            if (name.StartsWith("min-", System.StringComparison.Ordinal)) name = name[4..];
            else if (name.StartsWith("max-", System.StringComparison.Ordinal)) name = name[4..];

            switch (name)
            {
                case "width":
                    return MediaQueryMatcher.CompareLength(feature, ctx.WidthPt, ctx.PixelsPerPoint);

                case "inline-size":
                    return MediaQueryMatcher.CompareLength(feature, ctx.InlineSizePt, ctx.PixelsPerPoint);

                case "height":
                    return ctx.HeightPt is { } heightPt && MediaQueryMatcher.CompareLength(feature, heightPt, ctx.PixelsPerPoint);

                case "block-size":
                    return ctx.BlockSizePt is { } blockPt && MediaQueryMatcher.CompareLength(feature, blockPt, ctx.PixelsPerPoint);

                case "aspect-ratio":
                    if (ctx.HeightPt is not { } aspectHeight || aspectHeight <= 0) return false;
                    if (feature.AsRatio() is not { } ratio) return false;
                    return MediaQueryMatcher.CompareNumeric(ctx.WidthPt / aspectHeight, ratio, feature.Comparison);

                case "orientation":
                    if (ctx.HeightPt is not { } orientationHeight) return false;
                    var orientation = ctx.WidthPt > orientationHeight ? "landscape" : "portrait";
                    return !feature.HasValue
                        || string.Equals(feature.Value, orientation, System.StringComparison.OrdinalIgnoreCase);

                default:
                    // Any other feature (color, resolution, hover, ...) is @media-only.
                    return false;
            }
        }
    }
}
