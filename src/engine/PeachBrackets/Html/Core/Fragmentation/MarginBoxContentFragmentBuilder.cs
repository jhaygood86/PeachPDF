using PeachDrawing.Core;
using PeachBrackets.Css;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Fragments;
using PeachBrackets.Html.Utils;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Html.Fragmentation
{
    /// <summary>
    /// A small, purpose-built, single-shot builder that walks an already-laid-out
    /// <see cref="CssBox"/> subtree (post <see cref="RunningElementLayout.LayoutRunningElementFor"/>)
    /// into a matching <see cref="BoxFragment"/> tree, for css-gcpm-3's <c>content: element()</c>.
    /// </summary>
    /// <remarks>
    /// Deliberately not a reuse of <see cref="FragmentEmitter"/>'s pagination-aware <c>Materialize</c>/
    /// <c>BuildDraft</c> machinery - that system is inseparably coupled to multi-pass span/slice
    /// bookkeeping (which slot a rectangle belongs to, whether a box's content is contiguous across
    /// fragmentainers, a frozen slot being re-opened) that is meaningless for a subtree that never
    /// fragments: a running box's isolated layout is always exactly one, whole, unbroken pass. Every
    /// fragment this produces reports <c>IsFirstFragment</c>/<c>IsLastFragment</c> true and an
    /// unbroken <see cref="SliceGeometry"/>, since nothing here is ever sliced by a page/column break.
    /// </remarks>
    internal static class MarginBoxContentFragmentBuilder
    {
        /// <param name="box">The root of the laid-out subtree (the running element itself).</param>
        internal static BoxFragment Build(CssBox box) => Build(box, clip: null);

        /// <param name="box">the box to build a fragment for</param>
        /// <param name="clip">
        /// what the nearest <c>overflow</c>-clipping ancestor inside this subtree imposes on <paramref name="box"/>,
        /// or null when nothing does. A fragment carries its clipping <i>ancestor's</i> clip, not its own (the
        /// painter pushes it before drawing the fragment's content), so the root always starts with none: a
        /// running element or footnote body is not clipped by anything outside itself.
        /// </param>
        private static BoxFragment Build(CssBox box, ClipSource? clip)
        {
            var lines = BuildLines(box);
            var words = box.Words.Select(w => new TextFragment(w.Rectangle, w)).ToList();

            // What this box passes down: its own clip when it has one, else whatever reached it. Only the nearest
            // clipper's, as the page emitter does: an outer clipper's is in force because the painter has pushed it
            // around this whole subtree, and text-overflow measures against the nearest block's own edge anyway.
            // A leaf has nobody to pass a clip to, so it is not derived (it would only allocate a curve and basis).
            var forChildren = box.Boxes.Count > 0 && DomUtils.ClipsItsOverflow(box) ? ClipSource.Of(box) : clip;

            // Floats and absolutely positioned boxes are children like any other: layout placed them, and the painter orders them
            // (CSS 2.1 Appendix E) with this tree's root as the ordering scope. A page float has no page to float to here.
            // An absolutely positioned box is clipped only by an overflow clipper on its containing-block chain, not by one
            // that merely sits between it and its containing block (css-overflow-3 section 3).
            var ownClip = forChildren is not null && !ReferenceEquals(forChildren, clip);
            var children = box.Boxes
                .Where(b => b.DerivedStyle.ActualDisplay != Keywords.None && !b.IsPageFloated && !b.IsRunningPositioned)
                .Select(b => Build(b, ownClip && b.IsAbsolutelyPositioned && !DomUtils.IsOnClippingChainOf(b, box) ? clip : forChildren))
                .ToList();

            return new BoxFragment(
                Rect: box.Bounds,
                Box: box,
                FragmentainerIndex: -1,
                OriginY: 0,
                // An inline-flowed box has no Location of its own, so its whole border box (the `transform` pivot, the
                // `clip-path` reference box) is its line rectangle - as in the page emitter's FragmentEmitter.ExtentOf.
                WholeBoxRect: RenderUtils.ClipSourceBoundsOf(box.Bounds, box.IsInline, box.RectanglesView),
                IsFixed: false,
                IsFirstFragment: true,
                IsLastFragment: true,
                IsMonolithic: false,
                Lines: lines,
                Words: words,
                Children: children,
                OverflowClip: clip?.Rect,
                OverflowClipCurve: clip?.Curve,
                OverflowClipBasis: clip?.Basis);
        }

        /// <summary>
        /// A clipping box's clip, in the shape a <see cref="BoxFragment"/> carries it. Derived by
        /// <see cref="RenderUtils.OverflowClipGeometryOf"/>, the same derivation <see cref="FragmentEmitter"/> uses, so
        /// a footnote body or running element clips exactly as the same box in the page does. An absolutely
        /// positioned descendant takes it only when the clipper is on its containing-block chain.
        /// </summary>
        private sealed record ClipSource(Rect Rect, OverflowClipCurve? Curve, OverflowClipBasis? Basis)
        {
            internal static ClipSource Of(CssBox box)
            {
                var borderBox = RenderUtils.ClipSourceBoundsOf(box.Bounds, box.IsInline, box.RectanglesView);
                var (clipRect, radii, axisOpen) = RenderUtils.OverflowClipGeometryOf(box, borderBox);

                return new ClipSource(
                    clipRect,
                    radii is { } r ? new OverflowClipCurve(clipRect, r) : null,
                    // An opened-out axis has no padding edge to re-snap, so such a clip carries no basis.
                    axisOpen ? null : new OverflowClipBasis(borderBox, clipRect, Band: null));
            }
        }

        private static List<LineFragment> BuildLines(CssBox box)
        {
            if (box.RectangleCount == 0)
            {
                // An inline box that holds no words of its own (a span around an inline-block) has no rectangle and no place: a line of no size at the origin would read as outside
                // every clip, and hide what the box holds. With no line at all it is entered for its children, as the page emitter does.
                if (box.IsInline && box.Bounds is { Width: 0, Height: 0 })
                    return [];

                // Mirrors LineFragment's own documented fallback for a block-level box with no line
                // boxes of its own: one LineFragment covering the border box, with a null Line.
                return [new LineFragment(box.Bounds, null, new SliceGeometry(box.Bounds, box.Bounds, true, true))];
            }

            return [.. box.Rectangles.Select(kv => new LineFragment(kv.Value, kv.Key, new SliceGeometry(kv.Value, kv.Value, true, true)))];
        }
    }
}
