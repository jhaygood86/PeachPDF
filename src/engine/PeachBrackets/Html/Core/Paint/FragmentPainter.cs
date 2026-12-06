using PeachBrackets.Tagging;
using PeachPDF;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Fragments;
using PeachBrackets.Html.Handlers;
using PeachBrackets.Html.Paint.Content;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace PeachBrackets.Html.Paint
{
    /// <summary>
    /// The paint phase. Consumes one <see cref="FragmentainerFragment"/> — one page of the immutable
    /// fragment tree layout produced — and draws it to an <see cref="Canvas"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>All geometry comes from fragments.</b> A <see cref="CssBox"/> reached through
    /// <see cref="BoxFragment.Box"/> supplies computed style and nothing else; fragment rectangles are
    /// already fragmentainer-local, so there is no page offset to apply anywhere in here.
    /// </para>
    /// <para>
    /// One painter instance paints one page. Per-page state — which fragments have already been drawn
    /// — is the painter's own, so nothing about painting is recorded on the box tree or the container.
    /// Replaced elements (images, inline SVG, form fields), list markers and repeated table headers
    /// are painted by an <see cref="IFragmentContentPainter"/> selected from the box's type; see
    /// <see cref="FragmentContentPainters"/>. A box whose content the generic paint CAN express has
    /// no painter — an <c>&lt;hr&gt;</c>, whose rule is simply its own border, is the example to
    /// reach for before adding one.
    /// </para>
    /// </remarks>
    internal sealed partial class FragmentPainter(HtmlContainerInt container)
    {
        /// <summary>
        /// Tolerance for treating a clip intersection as empty. A rectangle that merely touches the
        /// clip edge - a box relocated to the next page's content top sits exactly flush against the
        /// previous page's clip bottom - is not actually visible, and floating-point rounding across
        /// the several steps such a box's Y goes through can land either side of exact zero.
        /// </summary>
        private const double VisibilityClipEpsilon = 1e-6;

        /// <summary>
        /// Fragments already painted on this page. A fragment can be reached twice in one page walk —
        /// once nested, once hoisted out for stacking-context ordering — and must only paint the first
        /// time. Reference identity is deliberate: two structurally equal fragments (a rowspan cell
        /// shown in each row it spans) are genuinely separate things to paint.
        /// </summary>
        private readonly HashSet<BoxFragment> _painted = [with(ReferenceEqualityComparer.Instance)];

        /// <summary>
        /// Lines whose <c>text-overflow: ellipsis</c> truncation has already been painted this page. A
        /// line box is shared by every sibling <see cref="CssBox"/> that contributes words to it (plain
        /// text next to a <c>&lt;b&gt;</c>/<c>&lt;span&gt;</c>/inline image run) - <see cref="PaintWords"/>
        /// is called once per box, not once per line, so without this a second box past the truncation
        /// point would independently rediscover "my own words don't fit" and draw its own extra ellipsis.
        /// Cleared per page implicitly: a new <see cref="FragmentPainter"/> instance paints each page (see
        /// <c>FragmentPaintHarness.PaintPage</c>/production's own per-page construction).
        /// </summary>
        private readonly HashSet<CssLineBox> _linesAlreadyTruncated = [with(ReferenceEqualityComparer.Instance)];

        /// <summary>
        /// Where each <c>text-overflow: ellipsis</c> line is cut (null for one that is not), asked by the
        /// text decoration painter - see <see cref="EllipsisCutOf"/>. Filled lazily, so a page with no
        /// decorated text never builds the index below (one walk of the page's fragment tree otherwise).
        /// </summary>
        private readonly Dictionary<CssLineBox, EllipsisCut?> _ellipsisCuts = [with(ReferenceEqualityComparer.Instance)];

        private Dictionary<CssLineBox, List<BoxFragment>>? _ellipsisLineFragments;

        /// <summary>
        /// The root of a fragment tree painted on its own - a footnote body or a margin box's content, neither of
        /// which is part of the page's tree (<see cref="_pageRoot"/> stays null for them). The cut lookup indexes
        /// whichever of the two it has.
        /// </summary>
        private BoxFragment? _detachedRoot;

        /// <summary>
        /// Paints a fragment tree that is not part of a page's own - a footnote body or a margin box's content - so
        /// that what needs the whole tree around a fragment (a decoration finding where its line was truncated) has
        /// one. Everything else is <see cref="PaintFragment"/>. Use a painter that is not in the middle of a page
        /// walk: the per-tree line state it resets is the painter's own, not the tree's.
        /// </summary>
        /// <param name="g">the device to draw into</param>
        /// <param name="root">the root fragment of the detached tree</param>
        internal void PaintDetached(Canvas g, BoxFragment root)
        {
            ResetDetachedState(root);
            _recordsPlacements = true;

            try
            {
                PaintFragment(g, root);
            }
            finally
            {
                ResetDetachedState(null);
            }
        }

        /// <summary>
        /// Per-tree state must not outlive the tree: one painter paints every margin box of a page, and a running
        /// element shown in two of them is laid out again for each, so a line's cut or its already-truncated mark from
        /// the first must not decide the second (or a later page walk on the same painter).
        /// </summary>
        private void ResetDetachedState(BoxFragment? root)
        {
            _detachedRoot = root;
            _ellipsisLineFragments = null;
            _ellipsisCuts.Clear();
            _linesAlreadyTruncated.Clear();
        }

        /// <summary>
        /// Paints one page: the fragmentainer's whole fragment subtree, clipped to the page's content
        /// window plus the room an outline on this page needs to spill into the page margin.
        /// </summary>
        /// <remarks>
        /// This is the only page-level clip <c>Canvas.PushClip</c> pushes for page content - and that
        /// is exactly what lets a <c>position: fixed</c> box's own paint reach its spec-correct containing block (the
        /// page box, margins included, per CSS2.1 §10.1): <c>Canvas.SuspendClipping</c> pops the clip
        /// stack down to exactly one entry, which is always the unconditionally-infinite clip
        /// <c>PeachDrawing.PDF.PdfCanvas</c>'s constructor pushes before this method ever
        /// runs - not "one level below whatever is on top" - so a single push here is already as far out
        /// as suspension can ever reach; a second, wider clip pushed above it would be popped by the same
        /// loop and change nothing. What DOES need to be single-level is that this push go through
        /// <c>Canvas.PushClip</c> at all: an earlier version of <c>PdfGenerator</c> intersected
        /// the equivalent window directly on the raw <c>PdfGraphics</c> object, ahead of and invisible to
        /// this abstraction's own clip stack - <c>SuspendClipping</c> could never undo that one, so a fixed
        /// box's own geometry inside the page's margins was silently discarded on every page. See issue
        /// #880.
        /// </remarks>
        /// <summary>
        /// Paints only the boxes a continuous document's viewport holds in place (<see cref="DocumentPaintLayer.ViewportAttached"/>), each with everything
        /// under it, where they are on the surface. There is no page clip: the layer they are drawn on is the viewport.
        /// </summary>
        internal void PaintAttached(Canvas g, FragmentainerFragment fragmentainer)
        {
            _pageRoot = fragmentainer.Root;
            _slot = fragmentainer.SlotIndex;
            _recordsPlacements = true;
            foreach (var fragment in container.View.AttachedRoots)
                PaintFragment(g, fragment);
        }

        /// <summary>
        /// Paints only the animated boxes drawn apart from the page (<see cref="DocumentPaintLayer.Animated"/>). Each is under a chain of ancestors that are not stacking contexts
        /// (see <c>AnimationClock.OverlayFor</c>): nothing above it transforms or composites it, and the overflow clips of the ancestors are applied around it.
        /// </summary>
        internal void PaintAnimated(Canvas g, FragmentainerFragment fragmentainer, IReadOnlyList<StackingOrder.StackingParticipant> roots)
        {
            _pageRoot = fragmentainer.Root;
            _slot = fragmentainer.SlotIndex;
            _recordsPlacements = true;
            foreach (var participant in roots)
                PaintStackingParticipant(g, participant);
        }

        internal void Paint(Canvas g, FragmentainerFragment fragmentainer)
        {
            var pageClip = container.PageClipOverride ?? container.PageBoxRect;
#if DEBUG
            TracePage(fragmentainer, pageClip);
#endif
            var statsStarted = PaintStatistics.Start();
            var reach = MeasurePaintReach(g, fragmentainer.Root, pageClip);
            var reachMs = PaintStatistics.Enabled ? PaintStatistics.MillisecondsSince(statsStarted) : 0;
            if (reach.Outline > 0 || reach.MarkerLeft > 0)
            {
                // The page's ordinary content clip starts at the content-area edge. An outline is
                // explicitly allowed to paint outside the border box and therefore into the page
                // margin; clipping it to the ordinary window reduces a declared multi-point band to
                // an antialiased hairline when the element starts at that edge. An outside marker hangs
                // off the item's inline-start edge (CSS Lists 3 §3.1 - it is positioned outside the
                // principal box, in whatever room the item's own margin or padding leaves), so an item
                // at the content edge - a list with no padding, or a `display: contents` list whose own
                // box, and with it the indent, is gone - hangs into the margin, and clipping it to the
                // ordinary window deleted the marker outright. Widen only the page-level clip here. Any
                // ancestor/own overflow clips pushed below still constrain all of it normally.
                pageClip = Rect.FromLTRB(
                    pageClip.Left - reach.Outline - reach.MarkerLeft,
                    pageClip.Top - reach.Outline,
                    pageClip.Right + reach.Outline,
                    pageClip.Bottom + reach.Outline);
            }

            g.PushClip(pageClip);

            _pageRoot = fragmentainer.Root;
            _slot = fragmentainer.SlotIndex;
            _recordsPlacements = true;
            PaintFragment(g, fragmentainer.Root);

            g.PopClip();
            if (PaintStatistics.Enabled)
                PaintStatistics.Report(reachMs, PaintStatistics.MillisecondsSince(statsStarted));
        }

        /// <summary>
        /// How far painted content reaches past the page-level clip: the widest outline in every direction,
        /// and how far an outside marker overhangs the window on the left. Only the left: a marker is always
        /// laid out on the left of its item (<c>CssBoxMarker.PerformLayoutImp</c> does not mirror it for
        /// <c>direction: rtl</c>), so nothing hangs past the right edge.
        /// </summary>
        private readonly record struct PaintReach(double Outline, double MarkerLeft)
        {
            internal PaintReach Union(PaintReach other) => new(
                Math.Max(Outline, other.Outline),
                Math.Max(MarkerLeft, other.MarkerLeft));
        }

        private static PaintReach MeasurePaintReach(Canvas g, BoxFragment fragment, Rect pageClip)
        {
            PaintStatistics.Add(ref PaintStatistics.ReachNodes);
            var outline = fragment.Lines.Count > 0
                ? OutlineDrawHandler.OutwardReach(g, fragment.Box)
                : 0;

            var reach = new PaintReach(outline, 0);

            if (fragment.Box is CssBoxMarker marker && CssBox.IsOutsideMarker(marker) && TryGetMarkerInk(fragment, marker, out var ink))
            {
                // Capped at the sheet's own edge: a marker hung far off it (`left: -9999px` around a list, the
                // usual visually-hidden idiom) has nothing to show there, and widening the clip by thousands
                // of points would let everything else that overhangs the margin on this page paint too.
                reach = reach with { MarkerLeft = Math.Min(pageClip.Left, Math.Max(0, pageClip.Left - ink.Left)) };
            }

            foreach (var child in fragment.Children)
                reach = reach.Union(MeasurePaintReach(g, child, pageClip));

            return reach;
        }

        /// <summary>
        /// The rectangle an outside marker's own content paints into - the same one
        /// <see cref="MarkerFragmentPainter"/> draws at - or false for a marker that draws nothing on this
        /// page (<c>list-style-type: none</c>, or its word landed in another fragmentainer).
        /// </summary>
        private static bool TryGetMarkerInk(BoxFragment fragment, CssBoxMarker marker, out Rect ink)
        {
            if (marker.ContentImage is not null)
            {
                ink = fragment.PrimaryRect;
                return ink is { Width: > 0, Height: > 0 };
            }

            if (marker.Words.Count > 0 && fragment.TryGetWordRect(marker.Words[0], out ink))
                return true;

            ink = Rect.Empty;
            return false;
        }

        /// <summary>
        /// Whether <paramref name="matrix"/> can be pushed onto the canvas: finite, with a determinant the PDF writer's CTM inversion
        /// (<c>Matrix3x2.HasInverse</c>, which treats anything under ten times double epsilon as zero) will accept. The cut-off is a
        /// little looser than the writer's, so a single matrix this lets through is never one the writer rejects on its own; a scale small
        /// enough to fall between the two has no visible area anyway. It is a per-element check: the writer inverts the cumulative CTM, which
        /// it tolerates being singular (<c>PdfGraphicsState.RealizeCtm</c>). Computed in double, since the float determinant of a small
        /// but real scale underflows.
        /// </summary>
        internal static bool IsInvertible(in Matrix3x2 matrix)
        {
            var determinant = (double)matrix.M11 * matrix.M22 - (double)matrix.M12 * matrix.M21;
            return float.IsFinite(matrix.M11) && float.IsFinite(matrix.M12) && float.IsFinite(matrix.M21) && float.IsFinite(matrix.M22) &&
                   float.IsFinite(matrix.M31) && float.IsFinite(matrix.M32) && Math.Abs(determinant) >= 1e-12;
        }

        /// <summary>
        /// Tells the box's own container (the one the link and widget collectors read; a running element's content is painted by another
        /// painter than the one that owns its boxes) that nothing was drawn for <paramref name="box"/> and its subtree.
        /// </summary>
        private void NoteNotRendered(CssBox box) => (box.HtmlContainer ?? container).NoteNotRendered(box);

        /// <summary>
        /// Whether the full 4x4 <paramref name="matrix"/> has an inverse (finite, with a determinant of at least <c>1e-18</c>, computed in
        /// double for the reason <see cref="IsInvertible"/> is). The cut-off is lower than the 2D one because a determinant over three scaled
        /// axes is the cube of the scale, not the square (<c>1e-18</c> is a uniform scale of <c>1e-6</c>): this test is after a matrix that
        /// is singular, not one that is merely small, which the element's own 2D checks still judge. css-transforms-1 §"Transform Rendering" speaks of the element's
        /// transformation matrix, which for a 3D transform is this one: <c>scaleZ(0)</c>, <c>scale3d(1, 1, 0)</c> or a <c>matrix3d</c> with a
        /// zero z-row is not invertible and renders nothing, although its projection onto the z=0 plane may be perfectly invertible. The
        /// converse does not hold - <c>rotateX(90deg)</c> is a rotation, invertible in 4x4, while its projection is edge-on - which is why
        /// the 2D checks stay for the element's own plane.
        /// </summary>
        internal static bool IsInvertible4(in Matrix4x4 matrix)
        {
            double a11 = matrix.M11, a12 = matrix.M12, a13 = matrix.M13, a14 = matrix.M14;
            double a21 = matrix.M21, a22 = matrix.M22, a23 = matrix.M23, a24 = matrix.M24;
            double a31 = matrix.M31, a32 = matrix.M32, a33 = matrix.M33, a34 = matrix.M34;
            double a41 = matrix.M41, a42 = matrix.M42, a43 = matrix.M43, a44 = matrix.M44;

            // Laplace expansion along the first row, over the 2x2 minors of the lower two rows.
            var s0 = a33 * a44 - a34 * a43;
            var s1 = a32 * a44 - a34 * a42;
            var s2 = a32 * a43 - a33 * a42;
            var s3 = a31 * a44 - a34 * a41;
            var s4 = a31 * a43 - a33 * a41;
            var s5 = a31 * a42 - a32 * a41;

            var determinant =
                a11 * (a22 * s0 - a23 * s1 + a24 * s2) -
                a12 * (a21 * s0 - a23 * s3 + a24 * s4) +
                a13 * (a21 * s1 - a22 * s3 + a24 * s5) -
                a14 * (a21 * s2 - a22 * s4 + a23 * s5);

            return double.IsFinite(determinant) && Math.Abs(determinant) >= 1e-18 &&
                   float.IsFinite(matrix.M41) && float.IsFinite(matrix.M42) && float.IsFinite(matrix.M43);
        }

        /// <summary>
        /// The thickness, in layout units, below which a transformed element is not painted: 0.017 CSS px, where Chrome stops drawing an
        /// edge-on plane (<c>rotateY(89.99deg)</c> of a 100px box shows nothing; 89.9deg still shows a faint line).
        /// </summary>
        private const double MinVisibleThickness = 0.017 * Length.PointsPerPx;

        /// <summary>
        /// Below this determinant a matrix is close enough to singular for its thickness to be worth working out (see
        /// <see cref="HasVisibleThickness"/>): anything larger keeps a visible area for every box a page can hold, and is not measured.
        /// </summary>
        private const double NearlySingularDeterminant = 1e-3;

        /// <summary>
        /// Whether a <paramref name="width"/> x <paramref name="height"/> rectangle is still more than a hairline thick once
        /// <paramref name="matrix"/> has transformed it - false for a plane turned edge-on (its image is a sliver of no visible area, which
        /// a renderer would still stroke as a one-pixel line) and for one scaled down to a speck.
        /// </summary>
        /// <remarks>
        /// <see cref="IsInvertible"/> alone cannot decide this: an absolute determinant tells a collapsed matrix from a merely small one but
        /// not how much of a box is left. The float <c>cos(90deg)</c> is about 4e-8, so <c>rotateX(90deg)</c> has a determinant far above any
        /// cut-off that spares a legitimate small scale, yet a 100px box turned to it is 4e-6px thick. The thickness is the image's area
        /// over its longest edge, which is the width of the parallelogram across its narrow direction and does not depend on where the box
        /// sits (a linear map moves a rectangle without reshaping what it does to its size).
        /// </remarks>
        internal static bool HasVisibleThickness(in Matrix3x2 matrix, double width, double height)
        {
            var determinant = Math.Abs((double)matrix.M11 * matrix.M22 - (double)matrix.M12 * matrix.M21);
            if (determinant >= NearlySingularDeterminant)
                return true;

            var widthEdge = Math.Sqrt((double)matrix.M11 * matrix.M11 + (double)matrix.M12 * matrix.M12) * width;
            var heightEdge = Math.Sqrt((double)matrix.M21 * matrix.M21 + (double)matrix.M22 * matrix.M22) * height;
            var longestEdge = Math.Max(widthEdge, heightEdge);

            return longestEdge > 0 && determinant * width * height / longestEdge >= MinVisibleThickness;
        }

        /// <summary>
        /// Whether the element's own <c>transform</c> leaves anything to paint: <see cref="IsInvertible"/>, and - for a matrix near enough to
        /// singular to matter - a visible thickness for the extent of everything the element paints.
        /// </summary>
        private static bool LeavesVisibleArea(in Matrix3x2 matrix, BoxFragment fragment)
        {
            if (!IsInvertible(matrix))
                return false;

            var determinant = Math.Abs((double)matrix.M11 * matrix.M22 - (double)matrix.M12 * matrix.M21);
            if (determinant >= NearlySingularDeterminant)
                return true;

            // Nothing with an extent (so nothing to cull on): left to the ordinary paint, as before.
            return SubtreeExtent(fragment) is not { } extent || HasVisibleThickness(matrix, extent.Width, extent.Height);
        }

        /// <summary>
        /// Pushes <paramref name="matrix"/> unless it has no inverse (<see cref="IsInvertible"/>), in which case nothing under it is visible.
        /// The transforms this painter pushes for an element's box (beyond its own <c>transform</c>) go through here. Pushes made elsewhere -
        /// SVG content, image orientation, pattern tiles - are not guarded by it; for those the PDF writer's tolerance of a singular
        /// CTM (<c>PdfGraphicsState.RealizeCtm</c>) is what keeps a degenerate matrix from aborting the document.
        /// </summary>
        /// <returns>true when the matrix was pushed, and the caller owes a <see cref="Canvas.PopTransform"/></returns>
        internal static bool TryPushTransform(Canvas g, in Matrix3x2 matrix)
        {
            if (!IsInvertible(matrix))
                return false;

            g.PushTransform(matrix);
            return true;
        }

        /// <summary>Paints <paramref name="fragment"/> with its clips and effects under <paramref name="matrix"/>, or not at all when that has no inverse.</summary>
        internal void PaintUnderTransform(Canvas g, BoxFragment fragment, in Matrix3x2 matrix)
        {
            if (!TryPushTransform(g, matrix))
                return;

            PaintClippedWithEffects(g, fragment);
            g.PopTransform();
        }

        /// <summary><see cref="PaintUnderTransform"/>, with the placement of the fragment and what it holds recorded under <paramref name="matrix"/>.</summary>
        private void PaintUnderMap(Canvas g, BoxFragment fragment, in Matrix3x2 matrix)
        {
            if (!IsInvertible(matrix))
            {
                RecordHiddenSubtree(fragment); // nothing is drawn, so nothing to click
                return;
            }

            var saved = EnterMap(HomographyOf(matrix));
            try
            {
                RecordPlacement(fragment);
                PaintUnderTransform(g, fragment, matrix);
            }
            finally
            {
                LeaveMap(saved);
            }
        }

        private static bool IsPartOfPicture(CssBox box, CssBox pictured)
        {
            for (var current = box; current is not null; current = current.ParentBox)
            {
                if (ReferenceEquals(current, pictured))
                    return !IsInsideAnotherCanvas(box, pictured);
            }

            for (var current = pictured; current is not null; current = current.ParentBox)
            {
                if (ReferenceEquals(current, box))
                    return true;
            }

            return false;
        }

        // What a canvas nested in the picture holds is not painted with it (the canvas is, as what a script drew): not its children, and not what they positioned out into the stacking context around.
        private static bool IsInsideAnotherCanvas(CssBox box, CssBox pictured)
        {
            if (ReferenceEquals(box, pictured))
                return false;

            for (var current = box.ParentBox; current is not null && !ReferenceEquals(current, pictured); current = current.ParentBox)
            {
                if (current is CssBoxDrawableCanvas)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Paints one box fragment — the portion of a box that lives in a single fragmentainer (CSS
        /// Fragmentation Level 3 §2) — establishing the whole-element effects (<c>transform</c>,
        /// <c>clip-path</c>, <c>opacity</c>) around it.
        /// </summary>
        internal void PaintFragment(Canvas g, BoxFragment fragment)
        {
            PaintStatistics.Add(ref PaintStatistics.FragmentsEntered);
            PeachBrackets.Utilities.StackGuard.Ensure();

            var box = fragment.Box;

            // Colours read while painting this box (gradients, shadows) belong to its colour scheme.
            using var colorScheme = ColorSchemeScope.Enter(box.UsesDarkColorScheme);

#if DEBUG
            if (EngineTrace.Enabled) Console.WriteLine($"paint: {box}");
#endif

            // A backdrop repaint (see FragmentPainter.Backdrop.cs) ends where the element it is repainting for begins.
            if (_stopped)
                return;

            if (ReferenceEquals(fragment, _stopAt))
            {
                _stopped = true;
                return;
            }

            // Another plane of the 3D rendering context being painted: the context composes it, this plane's own painting must not.
            if (_contextMembers is not null && _contextMembers.Contains(fragment))
                return;

            // A picture of one element holds that element and what is inside it: the boxes that are neither it, nor inside it, nor above it (which stay only to hold it) are not painted.
            if (container.ProbeRenderRoot is { } pictured && !IsPartOfPicture(box, pictured))
                return;

            // A box the viewport holds in place is drawn by its own layer: the scrolled surface leaves it out, so it is never drawn into content
            // that moves before the box can be put back.
            if (container.View.Layer == DocumentPaintLayer.Content && container.View.IsAttached(box))
                return;

            // The same for a box the animated layer draws: it is composited over the content each frame, so the content must not hold a copy of it.
            if (container.View.Layer == DocumentPaintLayer.Content && container.OverlayBoxes is { } overlay && overlay.Contains(box))
                return;

            try
            {
                if (box.DerivedStyle.ActualDisplay == Keywords.None || box.Visibility.Value != Visibility.Visible) return;

                // css-transforms-1 §"Transform Rendering": an element whose transformation matrix is not invertible - the 4x4, so a
                // transform that is flat in x/y but collapses z counts - has no visible area and is not rendered, and neither is anything in
                // its subtree. This comes before the 3D rendering context is composed: a collapsed root has no picture to compose.
                if (box.ActualTransform4 is { } transform4 && !IsInvertible4(transform4)) return;

                // use initial clip to draw blocks with Position = fixed. I.e. ignore page margins
                if (box.Position.Value == PositionMode.Fixed)
                {
                    g.SuspendClipping();
                }

                // A fixed or stuck box of a continuous document is drawn where the viewport has put it: a translation in front of everything the box does.
                // It is not entered in the placement map: that is written once per box and read much later, and the displacement changes with every scroll, so
                // what is written over the box (links, form widgets) adds the viewport's displacement itself.
                var viewShifted = false;
                if (!container.View.IsEmpty && container.View.TryGetEntryShift(box, out var viewShift))
                {
                    g.PushTransform(Matrix3x2.CreateTranslation((float)viewShift.Dx, (float)viewShift.Dy));
                    viewShifted = true;

                    // The clip the canvas holds was pushed in the frame before this translation, so inside it a fragment cannot be compared with it, whether or
                    // not anything is scrolled: a sticky box held by its container's scrollport is moved into the clip from outside it.
                    _scrollFrames++;
                }

                // A fragment only exists where its box has something in this fragmentainer, so the
                // cheap early-out is now just "is any of it inside the current clip" - the clip being
                // narrower than the page band whenever an ancestor's overflow or a clip-path is active.
                // A fragment that carries only descendants (no decoration rectangles of its own) must
                // always be entered: a hoisted out-of-flow descendant can paint well outside this
                // fragment's own rectangle and is only reached through this call.
                // A box whose own rectangles are all outside the clip may still have visible overflow: a descendant that spills out of it (a grid
                // whose area is off the page and whose item is larger than the area) is painted unless the box itself clips what spills (CSS Overflow 3 section 3),
                // and each descendant is culled on its own rectangles.
                var visible = fragment.Lines.Count == 0 || IsAnyRectVisible(fragment, ClipForCulling(g))
                    || (fragment.OverflowClip is null && fragment.Children.Count > 0);

                // A 3D rendering context (transform-style: preserve-3d) is composed as a whole, planes depth-tested against each other.
                var paintedAsContext = visible && !_textOnly && TryPaintContext3D(g, fragment);

                // Skipped as outside the clip (a carousel track translated out of its overflow box): nothing under it is drawn on this page, and
                // under a transform "not recorded" would read as "not moved" and leave its links at the layout rectangle.
                if (!visible && (_mapped || box.IsTransformed))
                    RecordHiddenSubtree(fragment);

                // Its text is not drawn either, and it never reaches the word loop that reports a word the clip cuts, so a word lost past the edge of
                // the page would go unreported.
                if (!visible && !_textOnly)
                    RecordWordsPastPageEnd(fragment);

                if (visible && !paintedAsContext)
                {
                    // A transform that is not affine once projected onto the element's plane (perspective, or a 3D transform under a
                    // parent's perspective) cannot be a PDF `cm`: the element is painted untransformed into a bitmap and warped.
                    var projective = _textOnly ? null : ResolveProjective(fragment);
                    var transformed = box.IsTransformed && projective is null;

                    // css-transforms-1 §"Transform Rendering": an element whose matrix is not invertible has no visible area and is not
                    // rendered (its layout box is unchanged). The PDF writer inverts the CTM it realizes, so pushing it would throw.
                    var degenerate = transformed && !LeavesVisibleArea(box.ActualTransformMatrix, fragment);
                    if (degenerate)
                    {
                        transformed = false;
                        NoteNotRendered(box);
                    }

                    var enclosingMap = default(MapState);
                    if (transformed)
                    {
                        // ActualTransformMatrix is cached treating the box's own top-left as local
                        // (0, 0), so re-anchor the pivot to where the box sits on this page. The whole
                        // (unfragmented) border box is deliberately used rather than this fragment's
                        // own rectangle: per-fragment transform origins are a separate change.
                        var rebased = box.ActualTransformMatrix.RebaseOrigin(fragment.WholeBoxRect.X, fragment.WholeBoxRect.Y);
                        g.PushTransform(rebased);
                        enclosingMap = EnterMap(HomographyOf(rebased));
                    }

                    if (degenerate)
                    {
                        // Not rendered: the element and its whole subtree have no visible area.
                    }
                    else if (projective is { Affine: { } affine })
                    {
                        // Affine once the parent's perspective is in: a plain transform after all (a plane brought nearer is just larger).
                        PaintUnderMap(g, fragment, affine);
                    }
                    else if (projective is { } warp)
                    {
                        if (!PaintProjective(g, fragment, warp))
                        {
                            // No raster context (a measure-only pass): the affine linearisation of the transform is the best that is left.
                            PaintUnderMap(g, fragment, box.ActualTransformMatrix.RebaseOrigin(fragment.WholeBoxRect.X, fragment.WholeBoxRect.Y));
                        }
                    }
                    else
                    {
                        RecordPlacement(fragment);
                        PaintClippedWithEffects(g, fragment);
                    }

                    if (transformed)
                    {
                        g.PopTransform();
                        LeaveMap(enclosingMap);
                    }
                }

                if (viewShifted)
                {
                    g.PopTransform();
                    _scrollFrames--;
                }

                // Restore clips
                if (box.Position.Value == PositionMode.Fixed)
                {
                    g.ResumeClipping();
                }
            }
            catch (PeachDrawing.Core.CanvasConstraintException)
            {
                // A PDF/A or PDF/X conformance rejection (the document uses a feature/color that the
                // requested conformance level forbids) is a deliberate validation failure, not an
                // unexpected paint error - let it propagate as the InvalidOperationException it is,
                // rather than folding it into a generic HtmlRenderException the way the catch below would.
                throw;
            }
            catch (Exception ex) when (HtmlContainerInt.IsWrappableFailure(ex))
            {
                if (box.HtmlContainer is { } container)
                    throw container.RenderError(HtmlRenderErrorType.Paint, "Exception in box paint", ex);
            }
            finally
            {
                // A flatten repaint ends when the box it is repainting for has been painted.
                if (ReferenceEquals(fragment, _stopAfter))
                    _stopped = true;
            }
        }

        /// <summary>
        /// Paints one fragment inside its own clips - <c>clip-path</c>, the legacy <c>clip</c> - and with its group effects (opacity, blend
        /// mode, filter): everything an element does between "its transform is in place" and "its transform is undone".
        /// </summary>
        private void PaintClippedWithEffects(Canvas g, BoxFragment fragment)
        {
            // -webkit-box-reflect: the mirrored copy goes first, under the box itself.
            if (!_textOnly && !ReferenceEquals(_reflectionOf, fragment) && HasReflection(fragment.Box))
                PaintReflection(g, fragment);

            var box = fragment.Box;

            // clip-path clips the entire element rendering (background, border, content, children).
            // It is established inside the transform push so the clip and the content it clips are
            // transformed together (CSS Masking 1: the clip is in the element's local coordinate
            // system, which any `transform` then maps). The whole (unfragmented) border box is
            // passed for the same reason as the transform pivot above; CssClipPathResolver itself
            // resolves the actual reference box from there, honoring an optional `<geometry-box>`
            // keyword in the value (border-box is only the default when one isn't present).
            var clipped = false;
            if (!_textOnly && box.ClipPath != Keywords.None && !string.IsNullOrEmpty(box.ClipPath))
            {
                if (CssClipPathResolver.TryBuildClipPath(g, box.ClipPath, fragment.WholeBoxRect, box, out var clipGeometry, out _)
                    && clipGeometry is not null)
                {
                    g.PushClip(clipGeometry);
                    clipped = true;
                }
            }

            // Legacy CSS 2.1 `clip` (§11.1.2): "Applies to: absolutely positioned elements" - no
            // independent `overflow` requirement (confirmed against the spec text directly), so
            // this is gated on `position` alone, matching real browsers too. Order relative to the
            // `clip-path` push above is not load-bearing - clip-stack intersection is commutative -
            // this is appended after purely for readability alongside the existing block.
            var legacyClipPushed = 0;
            var isAbsolutelyPositioned = box.Position.Value is PositionMode.Absolute or PositionMode.Fixed;
            if (!_textOnly && isAbsolutelyPositioned && box.Clip != Keywords.Auto && !string.IsNullOrEmpty(box.Clip))
            {
                if (CssClipRectResolver.TryBuildClipRect(box.Clip, fragment.WholeBoxRect, box, out var clipRect))
                {
                    legacyClipPushed = RenderUtils.ClipGraphicsByOverflow(g, clipRect, null);
                }
            }

            // The fast (untiled) path only applies when nothing needs group compositing: full
            // opacity, a normal blend mode, and no filter function that actually changes the
            // result (a filter list of only documented no-ops - grayscale()/hue-rotate()/etc. -
            // takes this path too, same as `filter: blur()` always has).
            var filter = FilterEffectResolver.Resolve(box.ActualFilterFunctions);
            if (_textOnly)
            {
                // The visible content was drawn already; this pass only supplies its text, so no effect applies.
                PaintTagged(g, fragment);
            }
            else if (HasMask(box) && filter is { RequiresRaster: false, HasColorMatrix: false, OpacityMultiplier: >= 1.0 } && PaintMasked(g, fragment))
            {
                // Painted through its mask-image: the content in one tile, the mask in another.
            }
            else if (TryFlatten(g, fragment, filter))
            {
                // Needs transparency the document forbids: painted as an opaque bitmap in its place.
            }
            else if (filter is { RequiresRaster: false, HasColorMatrix: false, OpacityMultiplier: >= 1.0 } && box.ActualMixBlendMode == BlendMode.Normal
                     && TryPaintRetained(g, fragment))
            {
                // Animated by transform or opacity: what it paints is kept as a layer, and only drawn again here with the current opacity.
            }
            else if ((filter.RequiresRaster || (g.PrefersRasterGroups && NeedsGroupCompositing(box, filter))) &&
                     PaintRasterized(g, fragment, filter))
            {
                // Rendered to a bitmap, filtered and drawn (blur, grayscale, ...): nothing left to paint.
            }
            else if (box.IsOpaque && box.ActualMixBlendMode == BlendMode.Normal && !DomUtils.NeedsIsolatedGroup(box) &&
                filter is { OpacityMultiplier: >= 1.0, HasColorMatrix: false })
            {
                PaintTagged(g, fragment);
            }
            else
            {
                PaintWithOpacity(g, fragment, filter);
            }

            for (var i = 0; i < legacyClipPushed; i++)
                g.PopClip();

            if (clipped)
                g.PopClip();

        }

        /// <summary>
        /// Whether the element needs group compositing - opacity, a blend mode or a colour function - which a graphics that
        /// composites bitmaps directly (<see cref="Canvas.PrefersRasterGroups"/>) does in a tight bitmap of the element.
        /// </summary>
        private static bool NeedsGroupCompositing(CssBox box, FilterEffectResolver.Resolved filter) =>
            !box.IsOpaque || box.ActualMixBlendMode != BlendMode.Normal || filter.OpacityMultiplier < 1.0 || filter.HasColorMatrix
            || DomUtils.NeedsIsolatedGroup(box);

        /// <summary>
        /// Whether any of <paramref name="fragment"/>'s own decoration rectangles survives
        /// <paramref name="clip"/>. Checked per rectangle rather than against their union, so a
        /// fragment whose rectangles are far apart on the line cannot be kept alive by empty space
        /// between them.
        /// </summary>
        private static bool IsAnyRectVisible(BoxFragment fragment, Rect clip)
        {
            foreach (var line in fragment.Lines)
            {
                if (IsRectVisible(line.Rect, clip)) return true;
            }

            return false;
        }

        /// <summary>
        /// Paints a fragment (and, via <see cref="PaintTagged"/>, its whole subtree) into an offscreen
        /// tile sized to the current page's visible clip, then composites that tile onto
        /// <paramref name="g"/> as a single flattened result at <c>ActualOpacity</c> (further scaled by
        /// <paramref name="filter"/>'s own <c>filter: opacity()</c> contribution), through
        /// <c>ActualMixBlendMode</c>, and - when <paramref name="filter"/> carries a channel-independent
        /// color matrix (<c>brightness()</c>/<c>contrast()</c>/<c>invert()</c>) - recolored first via a
        /// second tile pass. The CSS <c>opacity</c> property is a group effect (it applies once to the
        /// element and everything painted inside it, not to each descendant's own paint calls
        /// independently), and this is what makes overlapping content within the box composite correctly
        /// instead of double-blending where it overlaps.
        /// </summary>
        /// <remarks>
        /// The tile is sized to the whole current page-visible rect (not a tight bounding box of this
        /// box's own content) so that the subtree can keep painting at its normal page coordinates
        /// unmodified - the box's own possible multiple decoration rectangles (line wraps) and any
        /// overflowing/absolutely-positioned descendants all land correctly inside the tile with no
        /// extra translation math, at the cost of a somewhat larger-than-necessary Form XObject. Any
        /// transform already pushed onto <paramref name="g"/> for this same box (see the caller in
        /// <see cref="PaintFragment"/>) is left active and applies to the tile's placement
        /// automatically, since PDF's own <c>cm</c> operator concatenates - no separate
        /// transform-folding is needed here.
        /// </remarks>
        private void PaintWithOpacity(Canvas g, BoxFragment fragment, FilterEffectResolver.Resolved filter)
        {
            var opacity = fragment.Box.ActualOpacity * filter.OpacityMultiplier;

            // A fixed box paints with the clips suspended, leaving the canvas's initial clip, which a PDF canvas holds as unbounded. A layer
            // sized to "the clip" would then be astronomically large (a /BBox of double.MaxValue that PDF/A rejects and nothing paints
            // into), so it is sized to the box's own subtree instead.
            Rect? bounds = null;
            if (g.GetClip().Width > UnboundedClipThreshold && SubtreeExtent(fragment) is { } extent)
                bounds = Inflate(extent, 2);

            var options = new LayerOptions(
                opacity,
                ToRBlendMode(fragment.Box.ActualMixBlendMode),
                filter.HasColorMatrix ? filter.ColorMatrix : null,
                Bounds: bounds);

            using var layer = g.BeginLayer(options);
            if (layer is null)
            {
                // No page/document context to own a Form XObject in (e.g. a measure-only pass) -
                // opacity/blend-mode/filter have no visual effect there anyway, so just paint directly.
                PaintTagged(g, fragment);
                return;
            }

            PaintTagged(layer.Canvas, fragment);
        }

        /// <summary>
        /// Maps the CSS-namespace <see cref="BlendMode"/> (the enum-keyword source generator's
        /// <c>enumType</c> codegen hardcodes <c>PeachBrackets.Css</c> as its namespace, so <c>mix-blend-mode</c>
        /// can't bind directly to <see cref="PaintBlendMode"/> despite the two enums being identical in shape)
        /// onto the <see cref="PaintBlendMode"/> the PDF-writing layer actually understands. The one call site
        /// that needs this conversion, per CLAUDE.md's guidance to map at paint time rather than duplicate
        /// <c>PaintBlendMode</c> a second time under a different name.
        /// </summary>
        private static PaintBlendMode ToRBlendMode(BlendMode mode) => mode switch
        {
            BlendMode.Normal => PaintBlendMode.Normal,
            BlendMode.Multiply => PaintBlendMode.Multiply,
            BlendMode.Screen => PaintBlendMode.Screen,
            BlendMode.Overlay => PaintBlendMode.Overlay,
            BlendMode.Darken => PaintBlendMode.Darken,
            BlendMode.Lighten => PaintBlendMode.Lighten,
            BlendMode.ColorDodge => PaintBlendMode.ColorDodge,
            BlendMode.ColorBurn => PaintBlendMode.ColorBurn,
            BlendMode.HardLight => PaintBlendMode.HardLight,
            BlendMode.SoftLight => PaintBlendMode.SoftLight,
            BlendMode.Difference => PaintBlendMode.Difference,
            BlendMode.Exclusion => PaintBlendMode.Exclusion,
            BlendMode.Hue => PaintBlendMode.Hue,
            BlendMode.Saturation => PaintBlendMode.Saturation,
            BlendMode.Color => PaintBlendMode.Color,
            BlendMode.Luminosity => PaintBlendMode.Luminosity,
            _ => PaintBlendMode.Normal,
        };

        /// <summary>
        /// Paints one fragment's content, wrapped in tagged-PDF structure-tree/marked-content
        /// bookkeeping when tagging is enabled (<c>HtmlContainer.StructureTagBuilder</c> is non-null).
        /// This is the single choke point all tagging flows through, mirroring how
        /// <see cref="PaintFragment"/> already wraps the same content for transform/opacity handling.
        /// When tagging is disabled this adds one null check and otherwise behaves exactly as calling
        /// <see cref="PaintContent"/> directly would.
        /// </summary>
        /// <summary>Lets a fragment and everything under it be painted again: the elements of a formula are painted in two sweeps, which the painter's once-only guard would otherwise stop.</summary>
        internal void ForgetPainted(BoxFragment fragment)
        {
            _painted.Remove(fragment);
            foreach (var child in fragment.Children)
                ForgetPainted(child);
        }

        private void PaintTagged(Canvas g, BoxFragment fragment)
        {
            // Mirrors PaintBoxContent's own early-out: skip classification/tagging entirely for a
            // fragment that has already been painted on this page.
            if (!_painted.Add(fragment))
                return;

            var box = fragment.Box;
            // The bitmap pass creates no structure elements: the overlay pass that follows it tags the same boxes (see
            // PaintSelectableText), and two sets of elements for one box would be wrong.
            var builder = _taggingSuppressed ? null : box.HtmlContainer?.StructureTagBuilder;

            // Outside the structure element this box opens below, so a scope's outlines - which belong
            // to many boxes, most of them already closed - are never drawn into one box's marked content.
            var outerOutlineScope = OpenOutlineScope(fragment);
            var completed = false;

            try
            {
                PaintTaggedContent(g, fragment, builder);
                completed = true;
            }
            finally
            {
                // PaintFragment can swallow a paint error and carry on with the next sibling; the
                // enclosing scope must get its own collector back either way, but a failed paint's
                // outlines are not drawn.
                CloseOutlineScope(g, outerOutlineScope, builder, draw: completed);
            }
        }

        /// <summary>
        /// <see cref="PaintTagged"/>'s structure-tree bookkeeping around one fragment's content.
        /// </summary>
        /// <summary>
        /// Opens the structure elements of the <c>display: contents</c> ancestors <paramref name="lifted"/> a box was lifted out of; only
        /// those that map to a grouping element have one.
        /// </summary>
        private static IDisposable? OpenPhantomAncestors(IStructureTagSink builder, IReadOnlyList<CssBox> lifted)
        {
            List<PhantomAncestor>? ancestors = null;

            foreach (var ancestor in lifted)
            {
                var classification = StructureTagMapper.Classify(ancestor);
                if (classification.Kind != StructureTagKind.Grouping) continue;

                (ancestors ??= []).Add(new PhantomAncestor(StructureNode.Of(ancestor), classification.StructureType!));
            }

            return ancestors is null ? null : builder.OpenPhantomAncestors(ancestors);
        }

        /// <summary>
        /// Opens an artifact around pure decoration (a background) in a tagged document, unless tagging is suppressed or the
        /// drawing already lands inside a marked-content sequence (which cannot nest). Null when nothing needs opening.
        /// </summary>
        private IDisposable? OpenDecorationArtifact(Canvas g, CssBox box) =>
            !_taggingSuppressed && box.HtmlContainer?.StructureTagBuilder is { IsInMarkedContent: false } builder
                ? builder.OpenArtifact(g)
                : null;

        private void PaintTaggedContent(Canvas g, BoxFragment fragment, IStructureTagSink? builder)
        {
            var box = fragment.Box;
            if (builder == null)
            {
                PaintContent(g, fragment);
                return;
            }

            // The display: contents elements this box was lifted out of still have structure elements of
            // their own, and this box's must nest inside them.
            using var phantomAncestors = box.DisplayContentsAncestors is { Count: > 0 } lifted
                ? OpenPhantomAncestors(builder, lifted)
                : null;

            // A rowspan cell's parts can be painted with its row group rather than inside its row (FragmentEmitter
            // .AddRowSpanningCell), and its element belongs in its row's either way. Re-entering the row it is painted in
            // already changes nothing.
            using var ownRow = box.IsRowSpanningCell && box.ParentBox is { } row ? OpenPhantomAncestors(builder, [row]) : null;

            var classification = StructureTagMapper.Classify(box);
            switch (classification.Kind)
            {
                case StructureTagKind.Artifact:
                    using (builder.OpenArtifact(g))
                        PaintContent(g, fragment);
                    break;

                case StructureTagKind.Grouping when classification.StructureType == Keywords.Li:
                    PaintListItem(g, fragment, builder);
                    break;

                case StructureTagKind.Grouping:
                    using (builder.OpenGroupingElement(StructureNode.Of(box), classification.StructureType!, StructureTagMapper.DetailsFor(box, classification)))
                        PaintContent(g, fragment);
                    break;

                case StructureTagKind.Content:
                    using (builder.OpenContentElement(g, StructureNode.Of(box), classification.StructureType!, classification.AltText, StructureTagMapper.DetailsFor(box, classification)))
                    {
                        // Attach the original MathML source as a PDF 2.0 Associated File on this
                        // formula's own structure element - see StructureTagBuilder.AttachMathMlSource
                        // and the -peachpdf-pdf-tag-type: Formula mapping in docs/html-css-support.md.
                        // Gated on the box actually resolving to a tagged content element (not just
                        // "is a CssBoxMath") - an author who suppresses tagging entirely
                        // (-peachpdf-pdf-tag-type: none, StructureTagKind.None) never reaches this
                        // case at all. An author who retargets the type to something other than
                        // Formula still gets the source attached to whatever element they chose - the
                        // source is still accurate supplementary content for it either way.
                        if (box is CssBoxMath mathBox && mathBox.SerializedSource is { } mathMl)
                            builder.AttachMathMlSource(StructureNode.Of(box), mathMl);

                        PaintContent(g, fragment);
                    }
                    break;

                default:
                    PaintContent(g, fragment);
                    break;
            }
        }

        /// <summary>
        /// Paints a tagged &lt;li&gt;'s marker and body as separate sibling structure elements under
        /// "/LI" - "/Lbl" (the marker, via the synthesized <c>::marker</c> child from
        /// <see cref="CssBox.IsMarkerPseudoElement"/>, defaulting to "Lbl" per the UA stylesheet's
        /// <c>li::marker</c> rule, or suppressed if an author set
        /// <c>li::marker { -peachpdf-pdf-tag-type: none }</c>) and "/LBody" (everything else - not
        /// itself a separate CSS signal, inferred as "whatever isn't the marker" per the design
        /// decision this implements). The struct element for "/Lbl" is opened, and its own content
        /// painted, before "/LBody"'s so the two land in that order under "/LI"'s "/K" (correct
        /// reading order) - the marker's own on-page paint position is unaffected by this call-order
        /// swap, since it's driven entirely by pre-computed layout coordinates, not paint order.
        /// </summary>
        private void PaintListItem(Canvas g, BoxFragment fragment, IStructureTagSink builder)
        {
            using (builder.OpenGroupingElement(StructureNode.Of(fragment.Box), Keywords.Li))
            {
                var markerFragment = FindMarkerFragment(fragment);
                if (markerFragment is not null)
                {
                    var markerBox = markerFragment.Box;
                    var markerClassification = StructureTagMapper.Classify(markerBox);
                    if (markerClassification.Kind == StructureTagKind.None)
                    {
                        PaintContent(g, markerFragment);
                    }
                    else
                    {
                        using (builder.OpenContentElement(g, StructureNode.Of(markerBox), markerClassification.StructureType ?? Keywords.Lbl))
                            PaintContent(g, markerFragment);
                    }
                }

                using (builder.OpenListItemBodyElement(StructureNode.Of(fragment.Box)))
                    PaintBoxContent(g, fragment, paintMarkers: false);
            }
        }

        /// <summary>
        /// This fragment's <c>::marker</c> child fragment, if the marker appears on this page at all.
        /// </summary>
        private static BoxFragment? FindMarkerFragment(BoxFragment fragment)
        {
            foreach (var child in fragment.Children)
            {
                if (child.Box.IsMarkerPseudoElement) return child;
            }

            return null;
        }

        /// <summary>
        /// Paints a fragment's own content, routed to the box type's
        /// <see cref="IFragmentContentPainter"/> if it has one and to the generic box paint
        /// (<see cref="PaintBoxContent"/>) otherwise. This is the type-dispatch seam that
        /// replaced-element subclasses used to provide by overriding a virtual paint method on the box.
        /// </summary>
        internal void PaintContent(Canvas g, BoxFragment fragment)
        {
            if (FragmentContentPainters.For(fragment.Box) is { } contentPainter)
            {
                // Replaced content (images, SVG, MathML, form fields) has no text this pass can supply.
                if (_textOnly && contentPainter is not MarkerFragmentPainter)
                    return;

                contentPainter.Paint(this, g, fragment);
            }
            else
                PaintBoxContent(g, fragment);
        }

        /// <summary>
        /// The generic box paint: this fragment's own decoration rectangles (shadows, background,
        /// borders), its words, its text decoration, then its children in CSS 2.1 Appendix E order.
        /// </summary>
        /// <param name="g">the device to draw to</param>
        /// <param name="fragment">the fragment being painted, the source of all geometry</param>
        /// <param name="paintMarkers">
        /// false only on the tagged-PDF &lt;li&gt; path, which paints the marker itself as a separate
        /// sibling structure element ("/Lbl") ahead of the list item's body ("/LBody").
        /// </param>
        internal void PaintBoxContent(Canvas g, BoxFragment fragment, bool paintMarkers = true)
        {
            var box = fragment.Box;

            if (box.DerivedStyle.ActualDisplay == Keywords.None || HidesAsAnEmptyCell(box)) return;

            var entryDeferred = _deferredClips;
            var clipScope = PushClipsFor(g, fragment);

            // This fragment's own decoration rectangles - one per line box it spans on this page, or a
            // single whole-border-box rectangle for a block-level box. Already fragmentainer-local.
            var lines = fragment.Lines;
            var clip = ClipForCulling(g);

            // Outline is drawn last - CSS Basic User Interface 4 §3.1: "the outline ... is drawn 'over' a
            // box, i.e., the outline is always on top" of that box's own content. So the per-line
            // geometry this box's outline needs is captured here, alongside border's own (which paints
            // immediately, unlike outline), and handed on once this box's text/decorations/descendants
            // have all painted, below - to be drawn later still, once the enclosing outline scope has
            // painted everything else (see FragmentPainter.Outlines.cs).
            List<OutlineRect>? outlinePaints = null;

            // Only a box whose outline can draw anything collects the rectangles for it: nearly none has one, and a list with an array
            // behind it for every rectangle of every box was a few percent of a table-heavy document's allocation.
            var collectsOutline = box.OutlineStyle.Value is not (OutlineStyle.None or OutlineStyle.Hidden);

            // A text-only pass paints no shadows, backgrounds, borders or outlines.
            for (var i = 0; !_textOnly && FormulaPhase != FormulaPhase.Content && i < lines.Count; i++)
            {
                var actualRect = lines[i].Rect;

                // Snapping moves each edge by up to half a CSS pixel, so a box that only just misses the
                // clip can have a snapped edge inside it.
                var cullRect = container.SnapBoxDecorationsToCssPixels
                    ? DecorationPixelSnapping.CullingBounds(g, actualRect)
                    : actualRect;
                if (!IsRectVisible(cullRect, clip)) continue;

                // Where this rectangle's decorations resolve, per box-decoration-break (css-break-3 §6.2).
                // Culling above stays on the rectangle itself: the decoration area may be the whole
                // unbroken box, which is far wider than what is visible here.
                var geometry = BoxDecorationGeometry.For(box, lines[i]);
                var unsnappedBottom = geometry.DecorationRect.Bottom;

                // Opt-in (PdfGenerateConfig.SnapBoxDecorationsToCssPixels): snapped once here so the
                // background, border, outline and shadows below all share the same edges, rather than
                // each snapping on its own and drifting apart (see DecorationPixelSnapping).
                if (container.SnapBoxDecorationsToCssPixels)
                    geometry = DecorationPixelSnapping.Snap(g, geometry);

                // Outset (drop) shadows paint BEFORE the background so they sit behind the box
                // (CSS Backgrounds & Borders 3 §5). box-shadow lives in the same style area
                // AdoptBorderAndBackgroundFrom copies onto a table's grid decoration box (issue #721),
                // so it's suppressed on this box alongside the border stroke itself, not on its own
                // flag - painting it here too would double the shadow (once at this box's own,
                // caption-inclusive rect, once at the decoration box's grid-only one).
                if (box.ActualBackdropFilterFunctions.Count > 0)
                    PaintBackdropFilter(g, fragment, geometry);

                if (!box.SuppressOwnBorderPaint && BoxDecorationGeometry.HasBoxShadow(box))
                {
                    using (OpenDecorationArtifact(g, box))
                        PaintBoxShadows(g, box, geometry, inset: false);
                }

                // filter: drop-shadow() paints at the same point box-shadow's own outset layers do -
                // behind the box's background (CSS Backgrounds & Borders 3 §5's ordering, which this
                // approximation borrows wholesale).
                if (box.ActualFilterFunctions.Count > 0)
                    PaintFilterDropShadows(g, box, geometry);

                // A box whose background was "promoted" to fill the whole page canvas (see
                // HtmlContainerInt.ResolveCanvasBackground / PaintCanvasBackground) already had it
                // painted for every page - skip this box's own normal paint pass so it isn't painted
                // twice. A table track's background covers only the cells that originate in it (see
                // FragmentPainter.TableBackgrounds).
                if (!box.SuppressOwnBackgroundPaint && IsTableTrack(box))
                {
                    // A table box has one rectangle per page; the guard only keeps the areas from being painted once per rectangle.
                    if (i == 0)
                    {
                        using (HasBackground(box) ? OpenDecorationArtifact(g, box) : null)
                            PaintTrackBackgroundOverItsCells(g, fragment, geometry);
                    }
                }
                else if (!box.SuppressOwnBackgroundPaint)
                {
                    // A sliced background is painted over the whole unbroken box, so this clip is what
                    // keeps it out of the space beside this rectangle - which belongs to other content.
                    if (geometry.NeedsClip) g.PushClip(geometry.ClipRect);

                    // The fill is drawn, not content: an artifact in a tagged document.
                    var firstLineStyle = GetFirstLineStyleForRect(lines[i].Line);
                    var paintsBackground = HasBackground(firstLineStyle ?? box) || (i == 0 && HasTrackBackgroundsBeneathCell(g, fragment));
                    using (paintsBackground ? OpenDecorationArtifact(g, box) : null)
                    {
                        if (i == 0) PaintTrackBackgroundsBeneathCell(g, fragment);
                        PaintBackground(g, box, geometry, firstLineStyle, fragment);
                    }

                    if (geometry.NeedsClip) g.PopClip();
                }

                // Inset shadows paint AFTER (over) the background, clipped to the padding box. See the
                // outset call above for why this is gated on SuppressOwnBorderPaint too.
                if (!box.SuppressOwnBorderPaint && BoxDecorationGeometry.HasBoxShadow(box))
                {
                    using (OpenDecorationArtifact(g, box))
                        PaintBoxShadows(g, box, geometry, inset: true);
                }

                // For multi-page tables, draw the outer bottom border at the page-break Y on
                // intermediate pages (instead of at the rectangle's bottom, which is off-page).
                // The page clip already constrains the side-border top to MarginTop. Keyed purely on
                // PageBreakBottoms rather than also requiring a Table/InlineTable display - only
                // CssLayoutEngineTable ever sets it, on the table box itself and (for a captioned
                // table, see CssBox.TableGridDecorationBox) on its grid decoration box, whose own
                // display is deliberately not "table" (issue #721).
                var rectForBorders = geometry.DecorationRect;
                if (box.PageBreakBottoms != null && box.HtmlContainer != null)
                {
                    // PageBreakBottoms is keyed by pagination slot, which is exactly what the fragment
                    // records - no re-deriving the slot from a scroll offset.
                    if (box.PageBreakBottoms.TryGetValue(fragment.FragmentainerIndex, out var pageBreakBottom))
                    {
                        var pageBreakBottomVisual = pageBreakBottom - fragment.OriginY;
                        // Against the bottom layout gave, not the snapped one: whether the table is cut
                        // here is a fact about layout, which snapping must not change.
                        if (pageBreakBottomVisual < unsnappedBottom)
                        {
                            // The cut is a page break, not an edge of the table: it stays at the Y layout
                            // gave, which is also where the page clip cuts, so the closed bottom border is
                            // never clipped short by it or left short of it.
                            rectForBorders = new Rect(
                                rectForBorders.Left,
                                rectForBorders.Top,
                                rectForBorders.Width,
                                pageBreakBottomVisual - rectForBorders.Top);
                        }
                    }
                }

                if (geometry.NeedsClip) g.PushClip(geometry.ClipRect);

                // A captioned table's own border is suppressed - its grid decoration box paints the
                // border instead, at the grid's own rect (CssBox.SuppressOwnBorderPaint, issue #721).
                if (!box.SuppressOwnBorderPaint)
                {
                    // border-image (CSS Backgrounds & Borders 3 §13) replaces the ordinary border-style
                    // stroke entirely once its source resolves to a real, loaded image - falls back to
                    // BordersDrawHandler whenever there is no border-image-source, or its image failed to
                    // load (TryDrawBorderImage returns false either way, same as border-image not being
                    // declared at all).
                    if (!BorderImageDrawHandler.TryDrawBorderImage(g, box, rectForBorders))
                    {
                        BordersDrawHandler.DrawBoxBorders(g, box, rectForBorders,
                            geometry.HasLeftEdge, geometry.HasRightEdge, geometry.HasTopEdge, geometry.HasBottomEdge);
                    }
                }

                if (geometry.NeedsClip) g.PopClip();

                // Unlike backgrounds and borders, an outline spills outside the rectangle it is
                // built from. Building it from the unbroken strip and then clipping it to this line
                // makes the path and clip disagree by exactly that spill: the real outside edge is
                // clipped away while an edge inside the slice can remain visible. Resolve the
                // outline against the slice itself instead. The physical-edge flags below decide
                // which of this rectangle's edges are real ones to expand outward from.
                var outlineRect = geometry.NeedsClip ? geometry.ClipRect : rectForBorders;

                // CSS Basic User Interface 4 §3.1 recommends a fragmented outline be a fully connected
                // shape rather than one left open at every wrap - unlike border/background, which
                // box-decoration-break's `slice` (css-break-3 §6.2, which does not govern outline at
                // all) deliberately keeps those same inline-axis edges open, matching how a wrapped
                // inline actually looks in every UA. Close them for the outline only - geometry's own
                // HasLeftEdge/HasRightEdge above already painted the border/background with the real,
                // open flags, so this doesn't touch that. Closing each rectangle is also what lets the
                // deferred pass below union them: a fragment contributes its whole rectangle to that
                // region, not a three-sided piece of one. The inline axis' ends are the left and
                // right edges of a horizontal line and the top and bottom edges of a vertical column
                // (IsVerticalDecorationGeometry), and those are the ones closed.
                var inlineEndsAreTopAndBottom = IsVerticalDecorationGeometry(box);
                if (collectsOutline)
                {
                    (outlinePaints ??= []).Add(new OutlineRect(
                        outlineRect,
                        geometry.HasLeftEdge || !inlineEndsAreTopAndBottom,
                        geometry.HasRightEdge || !inlineEndsAreTopAndBottom,
                        geometry.HasTopEdge || inlineEndsAreTopAndBottom,
                        geometry.HasBottomEdge || inlineEndsAreTopAndBottom));
                }
            }

            if (!_textOnly && (box.ColumnRuleSegments is { Count: > 0 } || box.BlockAxisColumnRuleSegments is { Count: > 0 })
                && box.ActualColumnRuleWidth > 0)
            {
                PaintColumnRules(g, box, fragment.OriginY, clip, container.SnapBoxDecorationsToCssPixels);
            }

            PaintWords(g, box, fragment);

            // A block container's own decoration area is one rectangle - its border box - which is the
            // right area for its background and border but never for its text decoration: css-text-decor-3
            // §2.4 propagates a block container's decoration to the anonymous inline box wrapping its
            // in-flow inline content, so the line spans that content, not the box's full width. The
            // per-line rectangles a line-hosted box carries already are that content, so only the
            // one-rectangle (Line: null) case needs the content found for it. An atomic inline
            // (inline-block, inline-table, inline-flex, inline-grid) is a block container too, though: its
            // one rectangle is its border box on the *parent's* line, so it carries a line box and would
            // otherwise be underlined across its whole content box, text or no text - an icon-only
            // `a { display: inline-block }` drew a stray line over its own background. Its own text still
            // gets §2.4's propagated decoration, which is why it takes the same path; an empty one finds
            // no content and draws nothing. A form control draws no decoration either: a browser underlines
            // the control's text, but a control's value is never page content here (the phantom word
            // only gives it a size; the text a reader shows is the widget's own appearance stream), so
            // there is no text for a line to sit under and a per-own-line one only ran across the empty
            // box. The other replaced kinds (<img>, <svg>, <math>...) never
            // reach this code, so they need no say here.
            // The line is drawn, not text, so in a tagged document it is an artifact: the text it decorates is already content.
            var decorationBuilder = _taggingSuppressed ? null : box.HtmlContainer?.StructureTagBuilder;
            var decorationArtifact = decorationBuilder is { IsInMarkedContent: false } && DecorationsWorthCollecting(box) ? decorationBuilder.OpenArtifact(g) : null;

            if (_textOnly)
            {
                // Text decorations (underline, line-through) are drawn shapes, not text.
            }
            else if (box is CssBoxFormField)
            {
                // No text on the page to decorate - see above.
            }
            else if (lines is [{ Line: null }]
                || (DecorationsWorthCollecting(box) && DomUtils.IsAtomicInline(box)))
            {
                PaintPropagatedDecoration(g, box, fragment, clip);
            }
            else
            {
                // The box's own per-line rectangles already are the decoration area, so no span has to be
                // collected - but what those rectangles cover still decides where the line breaks: the
                // atomic inlines inside it, which §2.4 does not decorate, and the glyph ink an underline
                // or overline skips. Gathered once for the whole box rather than per line.
                var content = DecorationsWorthCollecting(box)
                    ? DecorationContent.Of(fragment, collectSpans: false, TextEmphasisGrammar.ParseSkip(fragment.Box.TextDecorationSkip))
                    : null;

                for (var i = 0; i < lines.Count; i++)
                {
                    var actualRect = lines[i].Rect;

                    if (IsRectVisible(actualRect, clip))
                    {
                        // Text decoration is drawn over the rectangle itself, never the unbroken box: an
                        // underline belongs to the line it underlines. Only whether to inset it by the box's own
                        // padding and border is a §6.2 question, which is what the edge flags answer.
                        var geometry = BoxDecorationGeometry.For(box, lines[i]);

                        PaintDecoration(g, box, actualRect, geometry.HasLeftEdge, geometry.HasRightEdge,
                            GetFirstLineStyleForRect(lines[i].Line), ownDecorationArea: true,
                            content, lines[i].Line,
                            content is null ? null : EllipsisCutOf(g, lines[i].Line));
                    }
                }
            }

            decorationArtifact?.Dispose();

            // Positive z-index layers are Appendix E step 9: over everything else this box paints - its
            // collapsed borders and marker below included - so they are set aside and painted last.
            List<List<StackingOrder.StackingParticipant>>? raisedLayers = null;

            var layers = _ownOnly ? [] : StackingOrder.ByLayers(StackingOrder.Flatten(fragment, ReferenceEquals(fragment, _detachedRoot))).ToList();

            // The clips pushed above are canvas state that everything painted below inherits, but an
            // out-of-flow participant whose containing-block chain skips a clipping box is not clipped by it
            // (CSS Overflow 3 §3; issue #1315). When one is among the layers, the box's clips are lifted off
            // the canvas for the layers and held as deferred entries, and each participant pushes the ones its
            // own chain passes through (see PaintStackingParticipant).
            var held = layers.Count == 0 ? null : EntriesEscapedBy(fragment, clipScope, layers);
            if (held is not null)
            {
                PopClips(g, clipScope);
                _deferredClips = Combine(entryDeferred, held);
            }
            else if (clipScope.Deferred is { } alreadyPushed)
            {
                _deferredClips = Without(entryDeferred, alreadyPushed);
            }

            foreach (var layerBoxes in layers)
            {
                if (StackingOrder.LayerOf(layerBoxes[0]) > 0)
                    (raisedLayers ??= []).Add(layerBoxes);
                else
                    PaintLayer(g, layerBoxes);
            }

            _deferredClips = entryDeferred;
            if (held is not null) clipScope = PushClipsFor(g, fragment);

            // CSS 2.1 §17.6.2's resolved borders are drawn once per grid-line run, after every
            // table-internal background and content has painted - which is the whole fix (issue #735):
            // boxes paint in tree order, so a later row's opaque cell background would otherwise erase
            // the border the row above it shares with it. Before the outline pass, because an outline is
            // always on top (CSS UI 4 §3.1).
            if (!_textOnly && !_stopped && box.CollapsedBorderSegments is { Count: > 0 })
            {
                // The grid lines are drawn, not content: an artifact in a tagged document.
                var borderBuilder = _taggingSuppressed ? null : box.HtmlContainer?.StructureTagBuilder;
                using (borderBuilder is { IsInMarkedContent: false } ? borderBuilder.OpenArtifact(g) : null)
                {
                    PaintCollapsedTableBorders(g, box, fragment.OriginY, clip, container.SnapBoxDecorationsToCssPixels);
                }
            }

            // Before this box's own overflow clip is popped: a deferred outline records it for replay.
            if (outlinePaints is not null && !_stopped)
            {
                AddOutlineDescendantRects(fragment, outlinePaints);
                PaintOrDeferOutline(g, box, outlinePaints);
            }

            // A scroll container shows how far it is scrolled over its content, inside whatever clips the container itself.
            if (!_textOnly && !_stopped && box.Overflow.Value is Overflow.Auto or Overflow.Scroll && container.Continuous)
                PaintScrollbars(g, fragment);

            PopClips(g, clipScope);

            if (paintMarkers && !_stopped)
            {
                var markerFragment = FindMarkerFragment(fragment);
                if (markerFragment != null)
                {
                    PaintContent(g, markerFragment);
                }
            }

            if (!_textOnly && !_stopped)
                PaintContentImage(g, box, fragment);

            if (raisedLayers is null || _stopped) return;

            // The scope this box opened draws its outlines here, under its raised layers - an overlay
            // covers a ring - and over the rest of its content (see FragmentPainter.Outlines.cs).
            if (OwnsOutlineScope(fragment))
                DrawScopeOutlinesSoFar(g, box.HtmlContainer?.StructureTagBuilder);

            // As for the layers above: with a clipping box to name, the box's clip is deferred and each
            // participant pushes it if its chain passes through the box; a clip that is only a fragmentainer
            // band has no box to be off the chain of and covers them all.
            var (raisedClip, raisedClipCurve) = OverflowClipOf(g, fragment);
            var raisedClipper = raisedClip is null ? null : DomUtils.ClippingBoxOf(box);
            var raisedClipsPushed = raisedClip is not null && raisedClipper is null
                ? RenderUtils.ClipGraphicsByOverflow(g, raisedClip, raisedClipCurve)
                : 0;
            if (raisedClipper is not null)
                _deferredClips = Combine(entryDeferred, [new ClipEntry(raisedClipper, raisedClip!.Value, raisedClipCurve)]);

            foreach (var layerBoxes in raisedLayers)
                PaintLayer(g, layerBoxes);

            _deferredClips = entryDeferred;

            for (var i = 0; i < raisedClipsPushed; i++)
                g.PopClip();
        }

        /// <summary>
        /// Paints one z-index layer of a stacking context's participants, in CSS 2.1 Appendix E's
        /// block / float / inline / positioned order.
        /// </summary>
        private void PaintLayer(Canvas g, List<StackingOrder.StackingParticipant> layerBoxes)
        {
            // Split paint to handle z-order, per CSS2.1 Appendix E's within-a-stacking-context
            // order: in-flow block-level descendants, then non-positioned floats, then in-flow
            // inline-level descendants (text and inline replaced content), then positioned
            // descendants. Block and inline normal-flow content used to share a single pass here
            // (painted in tree order with no float-relative ordering guarantee at all) - Acid2's own
            // ".eyes" trap (a block, a float, and an inline replaced <object> as siblings, each
            // required to paint in a different layer) depends on inline being its own later pass.
            //
            // A plain (non-inline-itself) box whose entire content is inline - e.g. Acid2's own
            // "#eyes-a" div, a block wrapper around nothing but its resolved inline <object> image -
            // is treated as belonging to the inline pass too, via StackingOrder.ActsAsInline. Its
            // own recursive paint call is what actually paints its inline child (through ITS OWN
            // nested stacking loop), so deferring that whole call to this stacking context's inline
            // pass is what makes the child paint after this context's float pass, matching Appendix
            // E, without needing to hoist the descendant out of its normal DOM position/ancestor at
            // all (unlike the out-of-flow float/absolute/fixed hoisting StackingOrder.Flatten
            // already does - that mechanism moves a box's paint call across ancestor boundaries
            // entirely, which isn't needed or wanted here since "#eyes-a" itself already belongs to
            // this stacking context's own direct children).
            foreach (var p in layerBoxes)
            {
                if (!StackingOrder.ActsAsInline(p.Box) && !PaintsWithPositioned(p.Box) && !p.Box.IsFloated)
                    PaintStackingParticipant(g, p);
            }

            foreach (var p in layerBoxes)
            {
                // Appendix E step 5 is NON-positioned floats only. A float that is also positioned
                // belongs to step 8 below, in tree order with every other positioned box - painting it
                // here let a later positioned sibling or ancestor's background cover it.
                if (p.Box.IsFloated && !PaintsWithPositioned(p.Box))
                    PaintStackingParticipant(g, p);
            }

            foreach (var p in layerBoxes)
            {
                if (StackingOrder.ActsAsInline(p.Box) && !PaintsWithPositioned(p.Box) && !p.Box.IsFloated)
                    PaintStackingParticipant(g, p);
            }

            foreach (var p in layerBoxes)
            {
                // CSS 2.1 Appendix E step 8 is one tree-order bucket for every positioned
                // descendant at stack level 0. Splitting absolute/fixed/relative into separate
                // passes reorders otherwise-equal siblings by positioning scheme.
                if (PaintsWithPositioned(p.Box))
                    PaintStackingParticipant(g, p);
            }
        }

        /// <summary>
        /// Whether <paramref name="box"/> paints in Appendix E step 8, in tree order with the positioned descendants.
        /// That is every positioned box and also every box that is a stacking context for another reason - a
        /// non-positioned element with <c>opacity</c> below 1, a <c>transform</c>, a <c>filter</c>, a blend mode -
        /// which paints "on the same layer, within its parent stacking context, as positioned elements with stack level 0"
        /// (<see href="https://www.w3.org/TR/css-color-3/#transparency">CSS Color 3 §3.2</see>; CSS Transforms 1 §2 and Filter Effects 1 §3
        /// say the same of theirs). Left in the block or inline pass instead, such a box painted <em>before</em> the
        /// positioned boxes that precede it in tree order, so their backgrounds covered it: a half-transparent
        /// <c>&lt;img&gt;</c> inside a positioned header vanished altogether.
        /// </summary>
        private static bool PaintsWithPositioned(CssBox box) => box.IsPositioned || DomUtils.IsStackingContextBox(box);

        /// <summary>
        /// Paints one stacking-context participant discovered by <see cref="StackingOrder.Flatten"/>.
        /// A hoisted participant (non-empty <see cref="StackingOrder.StackingParticipant.ClipAncestors"/>)
        /// paints via this fragment's own paint loop rather than the ordinary nested parent-to-child
        /// cascade, so its ancestors' own <c>overflow: hidden</c> clipping - normally picked up "for
        /// free" from still being active on the graphics clip stack during natural nested painting - is
        /// never applied on its own. Re-apply it explicitly here instead, scoped to exactly this
        /// participant's own paint call. A no-op for a direct plain child (empty ClipAncestors).
        /// </summary>
        private void PaintStackingParticipant(Canvas g, StackingOrder.StackingParticipant participant)
        {
            var fragment = participant.Fragment;
            var box = participant.Box;
            var pushedClips = 0;
            var recordedClips = 0;
            List<ClipEntry>? pending = null;

            // A clip whose clipping box this participant's subtree escapes somewhere is not pushed around it:
            // pushed here, it would clip the escaping box, and for a group (opacity, mix-blend-mode) it would
            // clip the composite of the whole group. It stays pending for the participant's own paint, which
            // pushes it inside the group, around only the content that is clipped.
            void Apply(ClipEntry entry)
            {
                if (HasEscapingDescendant(fragment, entry.Clipper))
                {
                    (pending ??= []).Add(entry);
                    return;
                }

                pushedClips += RenderUtils.ClipGraphicsByOverflow(g, entry.Rect, entry.Curve, entry.Curve is null || FragmentMayDrawText(fragment));
                if (PushOverflowClip(entry.Rect, entry.Curve)) recordedClips++;
            }

            // Ancestors hoisted past: an overflow box that does not clip this participant is skipped
            // (as RenderUtils.PushAncestorOverflowClips does; the participant's chain must pass through it).
            foreach (var ancestor in participant.ClipAncestors)
            {
                if (!DomUtils.ClipsItsOverflow(ancestor.Box) || !DomUtils.IsOnClippingChainOf(box, ancestor.Box)) continue;

                if (RenderUtils.ResolveOverflowClip(g, ancestor, container.SnapBoxDecorationsToCssPixels) is var (rect, curve))
                    Apply(new ClipEntry(ancestor.Box, rect, curve));
            }

            var saved = _deferredClips;
            if (saved.Count > 0)
            {
                var keep = new List<ClipEntry>(saved.Count);
                foreach (var entry in saved)
                {
                    if (DomUtils.IsOnClippingChainOf(box, entry.Clipper)) Apply(entry);
                    else keep.Add(entry);
                }

                _deferredClips = keep;
            }

            if (pending is not null) _deferredClips = Combine(_deferredClips, pending);

            PaintFragment(g, fragment);

            _deferredClips = saved;

            for (var i = 0; i < recordedClips; i++)
                PopOverflowClip(true);

            for (var i = 0; i < pushedClips; i++)
                g.PopClip();
        }

        /// <summary>
        /// The <c>overflow</c> clip to push for <paramref name="fragment"/>: the clipping ancestor's padding
        /// box (and its rounded curve, if any), moved with the ancestor's decorations when
        /// <see cref="HtmlContainerInt.SnapBoxDecorationsToCssPixels"/> is on, so content clipped by it does
        /// not cover part of the snapped border or leave a sliver of the background.
        /// </summary>
        /// <remarks>
        /// The padding box is the <i>snapped border box</i> inset by the border's own widths, not a snapping
        /// of the padding box: the border is drawn at its true width inside the snapped outer edge, so
        /// that is where its inner edge is, and the two agree for any border width, not only whole pixels.
        /// The fragmentainer band the clip may also have been intersected with is a page or column cut,
        /// not an edge of the ancestor, and is applied afterwards, unsnapped. A clip with no recorded
        /// basis is left as layout gave it.
        /// </remarks>
        internal (Rect? Clip, OverflowClipCurve? Curve) OverflowClipOf(Canvas g, BoxFragment fragment)
        {
            if (!container.SnapBoxDecorationsToCssPixels || fragment.OverflowClipBasis is not { } basis)
                return (fragment.OverflowClip, fragment.OverflowClipCurve);

            var (_, padding) = DecorationPixelSnapping.SnapPaddingBox(g, basis.BorderBox, basis.PaddingBox);

            Rect? clip = basis.Band is { } band ? Rect.Intersect(padding, band) : padding;
            var curve = fragment.OverflowClipCurve is { } c ? c with { Rect = padding } : null;
            return (clip, curve);
        }

        /// <summary>
        /// Whether <paramref name="rect"/> survives <paramref name="clip"/>. A rect merely touching the
        /// clip edge isn't actually visible - see <see cref="VisibilityClipEpsilon"/>.
        /// </summary>
        private static bool IsRectVisible(Rect rect, Rect clip)
        {
            rect.X -= 2;
            rect.Width += 2;
            clip.Intersect(rect);

            return clip.Width > VisibilityClipEpsilon && clip.Height > VisibilityClipEpsilon;
        }

        /// <summary>
        /// Resolves the <c>::first-line</c> style (if any) that applies to a rectangle painted for
        /// <paramref name="lineBox"/> - true exactly when the line's own owner (the block establishing
        /// that inline formatting context - see <see cref="CssLineBox.OwnerBox"/>) has a resolved
        /// first-line style and this is genuinely that owner's first line. Used to make
        /// <see cref="PaintBackground"/>/<see cref="PaintDecoration"/> first-line-aware without either
        /// method needing to know its own relationship to the block establishing its inline formatting
        /// context - the line box already knows.
        /// </summary>
        private static CssBox? GetFirstLineStyleForRect(CssLineBox? lineBox) =>
            lineBox is not null && lineBox.OwnerBox.ResolvedFirstLineStyle is not null && lineBox == lineBox.OwnerBox.LineBoxes.FirstOrDefault()
                ? lineBox.OwnerBox.ResolvedFirstLineStyle
                : null;
    }
}
