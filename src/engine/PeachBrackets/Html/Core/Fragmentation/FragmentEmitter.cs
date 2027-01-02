using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Fragments;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace PeachBrackets.Html.Fragmentation
{
    /// <summary>
    /// Layout's fragment output, collected as layout produces it: the driver
    /// (<c>HtmlContainerInt.LayoutDocument</c>) hands each fragmentainer pass's slots over as that pass
    /// ends, and <see cref="Finish"/> materializes the immutable <see cref="FragmentTree"/> everything
    /// downstream consumes (CSS Fragmentation Level 3 §2).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Which slots exist is now a structural fact of the driver, not a geometric rediscovery.</b> The
    /// retired <c>FragmentTreeBuilder</c> walked the finished box tree once at the end and derived the slot
    /// list from <c>ActualSize.Height</c>, so the tree was reconstructed from layout's side effects rather
    /// than being layout's own output, and the two models could in principle disagree. A pass now states
    /// the slots it filled, and the geometric question survives in exactly one place: after the <i>final</i>
    /// pass, the highest band any geometry reaches — because a monolithic subtree laid out in one pass can
    /// cover bands past the one it started in without producing any break record at all.
    /// </para>
    /// <para>
    /// <b>Emission is per pass, not per box</b>, and deliberately so. Several mechanisms relocate a box
    /// after its own <c>PerformLayoutImp</c> has returned — the flex and grid engines translate placed
    /// items, the columns engine re-bands children, the table engine's post-check moves the whole table —
    /// so a fragment emitted from a box's own epilogue would capture geometry the box is about to leave.
    /// Every one of those movers is bounded within the pass that discovered it, which is what makes the end
    /// of a pass the earliest point its content can be frozen.
    /// </para>
    /// <para>
    /// <b>First/last comes from the break record where there is one.</b> At the end of a pass the outgoing
    /// token names exactly the boxes continuing into the next fragmentainer, and the incoming one exactly
    /// those continuing from the previous — the spec's own notion of a fragment's edges rather than an
    /// inference from rectangles. Monolithic subtrees appear in no record, so their span comes from the
    /// slots they were emitted in; the two sources are intersected rather than chosen between, so a box
    /// that both breaks and carries monolithic descendants cannot be told it is first in a fragmentainer it
    /// continued into. (These flags are informational — the edges a <c>box-decoration-break</c> value
    /// applies at live on <see cref="LineFragment.Slice"/>, per rectangle.)
    /// </para>
    /// </remarks>
    internal sealed class FragmentEmitter(HtmlContainerInt container)
    {
        /// <summary>
        /// Defensive backstop on the emitted slot range, behind <see cref="PageGeometryTable"/>'s own
        /// minimum-band clamp. Mirrors the cap the retired candidate-slot walk used.
        /// </summary>
        private const int MaxSlots = 100_000;

        /// <summary>
        /// Minimum overlap between a rectangle and a content band for the rectangle to be considered
        /// part of that band. Matches <c>CssBox.IsRectVisible</c>'s own epsilon, so the fragment tree
        /// contains exactly the rectangles the painter would have drawn — a rectangle that merely
        /// touches a band edge belongs to the neighbouring band alone, not to both.
        /// </summary>
        private const double BandOverlapEpsilon = 1e-6;

        /// <summary>
        /// Tolerance for deciding that a decoration rectangle's edge coincides with the unbroken box's own
        /// edge — that is, that it is a real box edge rather than a fragmentation break
        /// (<see cref="SliceGeometry.HasLeftEdge"/>). Deliberately <see cref="Rect"/>'s own equality
        /// tolerance rather than <see cref="BandOverlapEpsilon"/>'s overlap one: paint compares the strip to
        /// the rectangle with <c>==</c> to decide whether anything needs slicing at all, so a finer tolerance
        /// here could call an edge broken on a rectangle paint had already judged unbroken.
        /// </summary>
        private const double EdgeEpsilon = 0.001;

        /// <summary>
        /// Identifies a box within the emission walk. A repeating table header's source subtree is reached
        /// through a recorded <see cref="CapturedInstance"/> and appears once per page at a different
        /// position each time, so the same <see cref="CssBox"/> can carry several unrelated spans -
        /// <see cref="EnclosingContext"/> (that instance's own <see cref="CapturedInstance.Self"/>)
        /// disambiguates them, the same way it already disambiguates one multi-column column's fragments
        /// from another's.
        /// </summary>
        /// <remarks>
        /// <see cref="Instance"/> names which of a slot's captured instances the fragment belongs to, 0
        /// for the page itself. Two columns of one page are two fragmentainers of the same slot, so a box
        /// appearing in both produces two fragments that a (box, slot) pair alone could not tell apart.
        /// <see cref="EnclosingContext"/> extends this one level of disambiguation to arbitrary nesting
        /// depth: <see cref="Instance"/> alone restarts at 1 on every call to <see cref="ChildrenOf"/>, so
        /// a box nested one level deep - re-filled once per <i>outer</i> column - hands out the same
        /// <c>Instance</c> numbers under every outer column it is filled in, and without this field two
        /// simultaneous, unrelated fragments (one per outer column, both instance 1) would collide on the
        /// same key and have their decoration rectangles merged in <see cref="_rectangles"/>. It is the
        /// enclosing capture's own <see cref="CapturedInstance.Self"/> that was active when this
        /// fragment's own <c>Instance</c> was assigned - null wherever <see cref="Instance"/> alone is
        /// already unique (the page level, and the degenerate page-grid-resumption keys that never carry
        /// a real instance either).
        /// </remarks>
        /// <param name="Box">The box this key identifies a fragment of.</param>
        /// <param name="Instance">See this type's own remarks on <see cref="Instance"/>.</param>
        /// <param name="EnclosingContext">See this type's own remarks on <see cref="EnclosingContext"/>.</param>
        /// <param name="RepeatingGroupInstance">
        /// Null for every fragment except a repeating group's, where it is that instance's own
        /// <see cref="CapturedInstance.Self"/> - the same value <see cref="EnclosingContext"/> carries for
        /// such a fragment, named separately because the two answer different questions. A box split
        /// across multi-column columns is genuinely one box's content divided between fragments, which
        /// <see cref="_boxFragments"/> must concatenate - so their key must
        /// stay the <i>same</i> across a box's own column instances, the way the removed proxy-owner field
        /// naturally did (always null for multi-column). A repeating group's source root, read through a
        /// <i>different</i> page's instance, is the opposite: content repeated wholesale, never divided -
        /// concatenating two pages' worth into one "unbroken strip" would be nonsense, so their key must
        /// differ per page instead. <see cref="EnclosingContext"/> cannot serve both: it is deliberately
        /// unique per multi-column instance too (to separate nested captures - see its own remarks), which
        /// is exactly the wrong answer for <see cref="_boxFragments"/>.
        /// </param>
        private readonly record struct FragmentKey(
            CssBox Box, int Instance, FragmentainerContext? EnclosingContext = null,
            FragmentainerContext? RepeatingGroupInstance = null);

        /// <summary>
        /// One emitted pagination slot: its index and the document-space band layout paginated against.
        /// Slots are named by grid index so a per-page <c>@page</c> margin override can give each its own
        /// band top and height.
        /// </summary>
        private readonly record struct Slot(
            int Index, double BandTop, double BandBottom, PageBandGeometry Geometry, double LocalOriginY);

        /// <summary>
        /// The area of one fragmentainer that geometry is measured against — the question "does this
        /// rectangle belong here?", which is what separates one fragment of a box from another.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>A page asks it of the block axis alone, and a column of both.</b> Every fragmentainer of the
        /// page grid differs from the last in the block axis only — CSS Fragmentation Level 3 §2 shares one
        /// inline size and position across a box's fragments — so <see cref="Left"/>/<see cref="Right"/> are
        /// null for a page and the test reduces exactly to the band-overlap rule the emitter has always
        /// used. A multi-column column is a fragmentainer that differs from its neighbours in the
        /// <i>inline</i> axis while sitting inside one page band, so for it the block axis cannot answer at
        /// all and both are needed.
        /// </para>
        /// <para>
        /// The block-axis rule is a minimum-overlap one, matching <c>CssBox.IsRectVisible</c>'s epsilon so
        /// the tree holds exactly the rectangles the painter would draw. The inline-axis rule adds a
        /// degenerate case the block axis never had to consider: a zero-width rectangle overlaps nothing, so
        /// it is placed by its own left edge instead. Columns are disjoint and content is laid out inside
        /// one, so no rectangle is claimed twice unless it genuinely spills across a column gap.
        /// </para>
        /// <para>
        /// <c>BlockAxisIsHorizontal</c> says the container's fragmentainers follow one another along the
        /// <i>inline</i> axis of a vertical writing mode (the strips of a vertical multi-column container),
        /// so a box cut between two of them is cut across its physical width, and the edges a slice leaves
        /// open are the left and right ones rather than the top and bottom.
        /// </para>
        /// </remarks>
        private readonly record struct FragmentRegion(
            double Top, double Bottom, double? Left, double? Right,
            double? EarlierColumnRight = null, BoxGeometrySnapshot? EarlierGeometry = null,
            bool BlockAxisIsHorizontal = false)
        {
            /// <summary>
            /// Whether <paramref name="rect"/>, a word of <paramref name="box"/>, is the previous column's rather than this one's.
            /// </summary>
            /// <remarks>
            /// A word wider than its column spills into the next column's extent. It belongs to the column it starts in, so
            /// one that starts inside an earlier column's extent, of a box that column holds too, is that column's, or it is
            /// emitted twice. A box only this column holds (a float that overflows its column leftward) is this one's
            /// wherever it lies, and so is a word that starts in the gap between the columns.
            /// </remarks>
            internal bool YieldsToEarlierColumn(CssBox box, Rect rect) =>
                EarlierColumnRight is { } earlierRight
                && rect.Left < earlierRight - EdgeEpsilon
                && EarlierGeometry is { } earlier
                && earlier.Holds(box);

            internal bool Contains(Rect rect) =>
                Math.Min(rect.Bottom, Bottom) - Math.Max(rect.Top, Top) > BandOverlapEpsilon
                && ContainsInlineAxis(rect);

            private bool ContainsInlineAxis(Rect rect)
            {
                if (Left is not { } left || Right is not { } right) return true;

                // A column the gaps left no width (a narrow container with several columns): the text laid out in it overflows, as in a browser, and
                // belongs to the column it starts in. No width means no overlap with any word, so the start decides.
                if (right - left <= BandOverlapEpsilon) return rect.Left >= left - EdgeEpsilon && rect.Left <= right + EdgeEpsilon;

                return rect.Width > BandOverlapEpsilon
                    ? Math.Min(rect.Right, right) - Math.Max(rect.Left, left) > BandOverlapEpsilon
                    : rect.Left >= left - EdgeEpsilon && rect.Left <= right + EdgeEpsilon;
            }

            /// <summary>This region's block-axis extent, with <paramref name="rect"/>'s inline axis kept.</summary>
            internal Rect BlockCut(Rect rect, double topInset, double bottomInset)
            {
                var top = Math.Max(rect.Top, Top + topInset);
                var bottom = Math.Min(rect.Bottom, Bottom - bottomInset);

                return bottom > top ? new Rect(rect.X, top, rect.Width, bottom - top) : rect;
            }
        }

        /// <summary>
        /// One captured occurrence of a subtree's geometry, handed over explicitly by whichever engine
        /// filled it, rather than discovered by the emitter walking the live tree for a special box kind.
        /// Two unrelated engines record these: a multi-column column
        /// (<see href="https://www.w3.org/TR/css-break-3/#fragmentainer">§2</see>: "a column in multi-column
        /// layout, or a page in paged media") and a repeating table <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c>
        /// group, once per page it repeats onto (<see cref="DetachedSourceRoot"/>).
        /// </summary>
        /// <remarks>
        /// This is layout <i>telling</i> the emitter where the content it placed went, rather than the
        /// emitter reading where the boxes currently are. For a multi-column column that has to be true: a
        /// box continuing from one column into the next is laid out again at the next column's inline
        /// position, so by the end of the page pass its live geometry describes only its last fragment. For
        /// a repeating group it is true for a different reason: the source subtree is detached from the live
        /// tree entirely and repositioned once per page it repeats onto, so there is no single "live"
        /// position to read at all. Either way the captured snapshot is the geometry as it stood when this
        /// instance was filled, and <see cref="FragmentRegion"/> is what tells this instance's own
        /// rectangles from the ones a neighbouring instance contributed to the same box.
        /// </remarks>
        /// <remarks>
        /// <see cref="Continuing"/> holds the boxes that did not finish here and carry on into the next one.
        /// Their own height has not been applied at capture time — a box only reaches its epilogue on the pass
        /// that completes it — so their decoration area is the content they placed here rather than the
        /// zero-height box they still report. The page grid needs no equivalent: there a continuing box's
        /// bounds are cut to the band, which is exactly what cannot separate two fragmentainers sharing one.
        /// Always empty for a repeating-group instance — a repeated header/footer is laid out complete on
        /// every page it appears on, never split across two.
        /// </remarks>
        /// <remarks>
        /// <see cref="ContinuedFrom"/> is the previous instance's <see cref="Continuing"/> — the boxes
        /// this one <i>resumes</i>. Kept here rather than re-derived because §6.2's block-axis edges are a
        /// break fact and this is where that fact lives for a nested context: a box that carries on past a
        /// column and one that ends there have the same block extent, so nothing downstream can tell them
        /// apart.
        /// </remarks>
        /// <remarks>
        /// <see cref="Self"/> is the fragmentainer context this capture was itself filled under — the
        /// specific column instance <see cref="CssLayoutEngineColumns.FillColumns"/> entered to produce it,
        /// or (for a repeating group) the page-level context the table itself is laid out under.
        /// <see cref="ParentContext"/> is whatever was active immediately before <see cref="Self"/> was
        /// entered — null for a capture recorded at the page level. Two different fills of the same
        /// <i>inner</i> multi-column container, one per <i>outer</i> column, are otherwise indistinguishable:
        /// both land under the same <c>(CssBox, Slot)</c> key in <see cref="_capturedInstances"/>, and a
        /// deeper capture's own <see cref="ParentContext"/> is what lets <see cref="ChildrenOf"/> tell which
        /// outer column's fill it belongs to, by comparing it against the outer capture's own
        /// <see cref="Self"/>.
        /// </remarks>
        /// <param name="Region">This instance's own rectangle, telling its fragments from a neighbour's.</param>
        /// <param name="Geometry">The subtree's geometry as captured for this instance.</param>
        /// <param name="Continuing">See this type's own remarks on <see cref="Continuing"/>.</param>
        /// <param name="ContinuedFrom">See this type's own remarks on <see cref="ContinuedFrom"/>.</param>
        /// <param name="Self">See this type's own remarks on <see cref="Self"/>.</param>
        /// <param name="ParentContext">See this type's own remarks on <see cref="ParentContext"/>.</param>
        /// <param name="ContextRoot">The multi-column container this instance is a column of, when it is one.</param>
        /// <param name="DetachedSourceRoot">
        /// Null for an ordinary multi-column capture, whose held children are found by filtering the
        /// container's own <see cref="CssBox.Boxes"/> through <see cref="BoxGeometrySnapshot.Holds"/> (its
        /// content is genuinely divided across columns). Non-null for a repeating group: the detached
        /// <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c> source subtree this instance captured wholesale - there
        /// is no membership question to ask, since the whole source is the content, so
        /// <see cref="ChildrenOf"/> yields it directly instead of filtering <see cref="CssBox.Boxes"/>.
        /// </param>
        private readonly record struct CapturedInstance(
            FragmentRegion Region,
            BoxGeometrySnapshot Geometry,
            IReadOnlySet<CssBox> Continuing,
            IReadOnlySet<CssBox> ContinuedFrom,
            FragmentainerContext Self,
            FragmentainerContext? ParentContext,
            CssBox? DetachedSourceRoot = null,
            CssBox? ContextRoot = null);

        /// <summary>
        /// A fragment before its first/last flags are known — which cannot be until every slot has been
        /// emitted, so the tree is collected as mutable drafts and materialized once at the end.
        /// </summary>
        private sealed class Draft(
            FragmentKey key, CssBox box, Slot slot, FragmentRegion region, BoxGeometrySnapshot? snapshot, double originY)
        {
            internal FragmentKey Key { get; } = key;
            internal CssBox Box { get; } = box;
            internal Slot Slot { get; } = slot;

            /// <summary>
            /// The fragmentainer area this fragment's geometry belongs to — the page band, or the column
            /// band and inline span of the nested fragmentainer it was captured in.
            /// </summary>
            internal FragmentRegion Region { get; } = region;

            internal BoxGeometrySnapshot? Snapshot { get; } = snapshot;
            internal double OriginY { get; } = originY;

            internal bool IsFixed { get; set; }
            internal bool IsMonolithic { get; set; }

            /// <summary>
            /// Whether the box's decoration area runs to the bottom of what it actually placed here rather
            /// than to the bottom it currently reports, for either of two reasons: it continues past a
            /// nested fragmentainer without having had its own height applied yet (see
            /// <see cref="CapturedInstance.Continuing"/>), or - on the page grid - its own declared bounds
            /// were pinned by an item-content commit pass before the content that overflows past them was
            /// known, so they simply do not reach the region its later content genuinely landed in (issue
            /// <see href="https://github.com/jhaygood86/PeachPDF/issues/569">#569</see>).
            /// </summary>
            internal bool BoundsEndAtItsContent { get; set; }

            /// <summary>
            /// Which of <see cref="BoundsEndAtItsContent"/>'s two reasons applies: true when this is a
            /// captured instance still continuing through a nested fragmentainer, whose own bounds have not
            /// had its height applied yet and so describe nothing about this fragment at all. False when it
            /// is only the page-grid/issue-#569 arm, where the box's bounds <i>are</i> its real, finished
            /// ones and the extension is a correction for a height an item-content commit pass pinned early.
            /// <see cref="ExtentOf"/> needs the distinction: only the pinned arm may ignore an inline-level
            /// child's own (font-content-area) box, because there the box's own bounds already record the
            /// line boxes that child sits on. A continuing capture has no such bounds to fall back on.
            /// </summary>
            internal bool BoundsStatedByACapturedContinuation { get; set; }

            /// <summary>
            /// Whether the box carries on past this fragmentainer, and whether it resumes one it began in
            /// earlier — §6.2's block-axis edges (<see cref="SliceGeometry.HasTopEdge"/>). Read from the
            /// break record rather than from geometry, which cannot answer it inside a nested context.
            /// </summary>
            internal bool ContinuesIntoTheNext { get; set; }

            /// <inheritdoc cref="ContinuesIntoTheNext"/>
            internal bool ContinuedFromThePrevious { get; set; }

            /// <summary>
            /// Whether the box's own decoration area is its border box rather than a set of per-line
            /// rectangles — a block-level box, which is one rectangle. Resolved at materialization from the
            /// box's final bounds, because a box that continues into a later fragmentainer has not had its
            /// height applied yet on the pass that freezes this slot.
            /// </summary>
            internal bool UsesOwnBounds { get; set; }

            /// <summary>
            /// The geometry layout <i>stated</i> for a fragment that holds none of the box's content, or
            /// null for an ordinary fragment. Read in place of the box's own bounds wherever this
            /// fragment's extent is asked for, because the box's bounds describe a different
            /// fragmentainer entirely. See <see cref="_continuationShells"/>.
            /// </summary>
            internal Rect? ShellRect
            {
                get => _rare is null ? default : _rare.ShellRect;
                set
                {
                    if (_rare is null)
                    {
                        if (EqualityComparer<Rect?>.Default.Equals(value, default)) return;
                        _rare = new DraftRare();
                    }

                    _rare.ShellRect = value;
                }
            }

            /// <summary>
            /// The band a displaced fragment is confined to, in document space, or null for an ordinary
            /// fragment — see <see cref="RecordFragmentDisplacement"/>. Intersected into the fragment's
            /// <see cref="BoxFragment.OverflowClip"/>, because a displaced box's rectangle still spans its
            /// whole height and would otherwise redraw, under the repeated header, the strip an earlier
            /// band already showed.
            /// </summary>
            internal Rect? ConfinedTo
            {
                get => _rare is null ? default : _rare.ConfinedTo;
                set
                {
                    if (_rare is null)
                    {
                        if (EqualityComparer<Rect?>.Default.Equals(value, default)) return;
                        _rare = new DraftRare();
                    }

                    _rare.ConfinedTo = value;
                }
            }

            /// <summary>
            /// How far lower than its own geometry this fragment draws — see
            /// <see cref="RecordFragmentDisplacement"/>, and 0 for an ordinary fragment.
            /// </summary>
            /// <remarks>
            /// Kept on the draft because the whole-box questions are resolved at <i>materialization</i>
            /// (see the invariant "everything defined over the whole box is resolved at materialization"),
            /// and every one of them is a membership question that has to be asked of where the geometry
            /// <b>lands</b>. With the shift reachable only inside <c>BuildDraft</c>, a displaced box whose
            /// last strip was shorter than the gaps above it tested as being in no band at all and lost
            /// its background and borders on that page entirely.
            /// </remarks>
            internal double Shift
            {
                get => _rare is null ? default : _rare.Shift;
                set
                {
                    if (_rare is null)
                    {
                        if (EqualityComparer<double>.Default.Equals(value, default)) return;
                        _rare = new DraftRare();
                    }

                    _rare.Shift = value;
                }
            }

            /// <summary>
            /// The box whose run this fragment is a slice of, or null for an ordinary fragment — see
            /// <see cref="ClipIsInsideTheDisplacedRun"/>, its only reader.
            /// </summary>
            internal CssBox? DisplacementRoot
            {
                get => _rare is null ? default : _rare.DisplacementRoot;
                set
                {
                    if (_rare is null)
                    {
                        if (EqualityComparer<CssBox?>.Default.Equals(value, default)) return;
                        _rare = new DraftRare();
                    }

                    _rare.DisplacementRoot = value;
                }
            }

            /// <summary>
            /// How far this fragment's <c>position: fixed</c> subtree draws from its own (single,
            /// globally-resolved) <see cref="CssBox.Location"/>, on THIS slot specifically — 0 for an
            /// ordinary fragment, and 0 for a fixed one too whenever its percentage <c>left</c>/<c>top</c>
            /// (if any) resolves to the same value on every page. A fixed box's own <c>Location</c> is
            /// computed once, against the document's base page area (<c>CommitBlockChildOffset</c>); a
            /// percentage offset is spec-required to resolve against EACH page's own area instead
            /// (CSS2.1 §10.1 / CSS Position 3), so a mixed-page-size document needs this per-slot
            /// correction on top of the single shared geometry every other slot's copy of the same fixed
            /// subtree also reads. Applied directly to document-space rects (not through
            /// <see cref="Localize"/>/<see cref="Displaced"/>): a fixed fragment's own <c>Shift</c> and
            /// <c>OriginY</c> are always 0, so document space already IS this fragment's local space.
            /// </summary>
            internal double FixedOffsetX
            {
                get => _rare is null ? default : _rare.FixedOffsetX;
                set
                {
                    if (_rare is null)
                    {
                        if (EqualityComparer<double>.Default.Equals(value, default)) return;
                        _rare = new DraftRare();
                    }

                    _rare.FixedOffsetX = value;
                }
            }

            /// <inheritdoc cref="FixedOffsetX"/>
            internal double FixedOffsetY
            {
                get => _rare is null ? default : _rare.FixedOffsetY;
                set
                {
                    if (_rare is null)
                    {
                        if (EqualityComparer<double>.Default.Equals(value, default)) return;
                        _rare = new DraftRare();
                    }

                    _rare.FixedOffsetY = value;
                }
            }

            /// <summary>
            /// How far wider/taller this fragment's <c>position: fixed</c> subtree's own extent
            /// (<see cref="FragmentEmitter.ExtentOf"/>) is on THIS slot than the single, globally-resolved
            /// size <see cref="CssBox.ActualWidth"/>/<see cref="CssBox.ActualHeight"/> already carries — 0
            /// for an ordinary fragment, and 0 for a fixed one too whenever its percentage
            /// <c>width</c>/<c>height</c> (if any) resolves to the same value on every page. Mirrors
            /// <see cref="FixedOffsetX"/>/<see cref="FixedOffsetY"/> exactly, for the box's SIZE rather
            /// than its position: a percentage width/height on a fixed box is spec-required to resolve
            /// against EACH page's own area (CSS2.1 §10.1 / CSS Position 3), same as a percentage offset,
            /// but the box's own content (lines/words, an internal wrapping algorithm) is laid out once and
            /// is NOT re-flowed to the new size — only its own outer extent is, which is exactly what feeds
            /// its background/border/clip/replaced-content painting. A non-replaced fixed box with
            /// percentage sizing and its own text/child content therefore gets a correctly resized frame
            /// with content that does not re-wrap to fit it (an accepted gap - see
            /// docs/html-css-support.md's `position: fixed` per-page notes).
            /// </summary>
            internal double FixedSizeDeltaWidth
            {
                get => _rare is null ? default : _rare.FixedSizeDeltaWidth;
                set
                {
                    if (_rare is null)
                    {
                        if (EqualityComparer<double>.Default.Equals(value, default)) return;
                        _rare = new DraftRare();
                    }

                    _rare.FixedSizeDeltaWidth = value;
                }
            }

            /// <inheritdoc cref="FixedSizeDeltaWidth"/>
            internal double FixedSizeDeltaHeight
            {
                get => _rare is null ? default : _rare.FixedSizeDeltaHeight;
                set
                {
                    if (_rare is null)
                    {
                        if (EqualityComparer<double>.Default.Equals(value, default)) return;
                        _rare = new DraftRare();
                    }

                    _rare.FixedSizeDeltaHeight = value;
                }
            }

            /// <summary>
            /// How much wider this fragment's own outer frame is on THIS slot than the single,
            /// globally-resolved <see cref="CssBox.Size"/> already carries — 0 outside a mixed-page-size
            /// document, and 0 for a box that isn't eligible at all (issue #876). Unlike
            /// <see cref="FixedSizeDeltaWidth"/> (a fixed box's own content is never re-flowed to its
            /// resized frame), this box's own text/inline content ALREADY re-wraps per fragment
            /// (<c>CssLayoutEngine.LineContentRightOf</c>, issue #143's own line-level layer) - only its
            /// outer border/background box was still pinned to whichever page originally placed it. This
            /// field is what catches the frame up to content that was already correct, computed by
            /// <see cref="ComputeInlineExtentDelta"/> using the exact same eligibility test
            /// (<c>CssLayoutEngine.IsUnconstrainedMainColumn</c>) and formula (<c>CssLayoutEngine.GetBoxWidth</c>'s
            /// own auto-width branch) the box's single global width was originally resolved with, just
            /// substituting THIS slot's own content-right edge for the document-wide one. There is no
            /// block-axis (height) counterpart: a box's height is already free to vary per fragment via
            /// <see cref="BoundsEndAtItsContent"/> - only the inline axis lacked a per-fragment seam.
            /// </summary>
            internal double InlineExtentDeltaWidth
            {
                get => _rare is null ? default : _rare.InlineExtentDeltaWidth;
                set
                {
                    if (_rare is null)
                    {
                        if (EqualityComparer<double>.Default.Equals(value, default)) return;
                        _rare = new DraftRare();
                    }

                    _rare.InlineExtentDeltaWidth = value;
                }
            }

            /// <summary>
            /// The box's own per-line decoration rectangles that landed in this slot, in document space.
            /// Kept raw because <see cref="SliceGeometry"/> is defined over <i>every</i> rectangle the box
            /// produces across every fragmentainer, and a later pass can still add one.
            /// </summary>
            /// <summary>
            /// What only a displaced, fixed-position or continuation-shell fragment carries - the members above that read and write
            /// through it. Nearly every draft has none of it, and a draft is built for every box in every fragmentainer it
            /// lands in, so holding these inline was about 140 bytes in each of them.
            /// </summary>
            private DraftRare? _rare;

            private sealed class DraftRare
            {
                internal Rect? ShellRect;
                internal Rect? ConfinedTo;
                internal double Shift;
                internal CssBox? DisplacementRoot;
                internal double FixedOffsetX;
                internal double FixedOffsetY;
                internal double FixedSizeDeltaWidth;
                internal double FixedSizeDeltaHeight;
                internal double InlineExtentDeltaWidth;
            }

            // The extent and the fragmentainer-local rectangle, once worked out (see FragmentEmitter._cacheEpoch).
            internal Rect Extent;
            internal int ExtentEpoch;
            internal Rect LocalRect;
            internal int LocalRectEpoch;

            internal (CssLineBox Line, Rect Rect)[] Lines { get; private set; } = NoLines;

            internal TextFragment[] Words { get; private set; } = NoWords;
            internal Draft[] Children { get; private set; } = NoChildren;

            // A draft is complete once built and its three sequences are only read afterwards, so one with nothing in it is a shared
            // empty array rather than one per draft: most boxes hold no line rectangles, or no words, or no child boxes.
            private static readonly (CssLineBox Line, Rect Rect)[] NoLines = [];
            private static readonly TextFragment[] NoWords = [];
            private static readonly Draft[] NoChildren = [];

            /// <summary>
            /// Takes what the draft was built from, as arrays of exactly their length: the lists they were gathered in are scratch that
            /// <c>BuildDraftCore</c> reuses for the next box, and a list kept per draft grew by doubling and held a spare half.
            /// </summary>
            internal void Adopt(List<(CssLineBox Line, Rect Rect)> lines, List<TextFragment> words, List<Draft> children)
            {
                if (lines.Count > 0) Lines = [.. lines];
                if (words.Count > 0) Words = [.. words];
                if (children.Count > 0) Children = [.. children];
            }

            /// <summary>Keeps the box's own decoration and drops what it contains: its words and child boxes.</summary>
            internal void DropContent()
            {
                Words = NoWords;
                Children = NoChildren;
            }

            /// <summary>Keeps what the box contains and drops its own decoration: its rectangles, stated or from its bounds.</summary>
            internal void DropDecoration()
            {
                Lines = NoLines;
                UsesOwnBounds = false;
            }
        }

        private readonly SortedDictionary<int, (Slot Slot, Draft Root, bool HasPrintableContent)> _emitted = [];
        private readonly Dictionary<FragmentKey, (int First, int Last)> _spans = [];

        /// <summary>
        /// Where each box's fragments begin and end in fill order, ignoring which nested fragmentainer they
        /// landed in — the question <see cref="_spans"/> cannot answer, since two columns of one slot are two
        /// keys. A break edge only exists where there is a fragment on the other side of it, and that is what
        /// this says. Keyed by <see cref="FragmentKey.RepeatingGroupInstance"/>, not
        /// <see cref="FragmentKey.EnclosingContext"/> - see that field's own remarks for why this dictionary
        /// specifically needs the coarser key.
        /// </summary>
        private readonly Dictionary<(CssBox Box, FragmentainerContext? RepeatingGroupInstance), BoxFragments> _boxFragments = [];

        /// <summary>
        /// What <see cref="_boxFragments"/> keeps of one box: where its fragments begin and end in fill order and, once there is
        /// more than one, every one of them in fill order - what §6.2's <b>block-axis</b> strip is the concatenation of inside a
        /// nested fragmentainer. Kept as drafts rather than as extents so the measurement can be taken lazily: an extent is a
        /// question about a draft's whole subtree, and the subtree is complete only once every slot has been emitted. Nearly every box
        /// has one fragment, which is held by its entry and needs no list.
        /// </summary>
        private struct BoxFragments
        {
            internal (int Slot, int Instance) First;
            internal (int Slot, int Instance) Last;
            internal Draft Only;
            internal List<Draft>? All;
        }

        /// <summary>
        /// Bumped when the memoized extents and fragmentainer-local rectangles on the drafts (<see cref="Draft.Extent"/>,
        /// <see cref="Draft.LocalRect"/>) are discarded: a value is the current one when its epoch is. Both are computed over the
        /// <i>draft</i> tree rather than over materialized fragments, which is what makes the whole set available before the first
        /// fragment is built — the concatenated strip needs the extent of a box's other fragments, and those are materialized
        /// later in the same walk.
        /// </summary>
        private int _cacheEpoch = 1;
        private readonly HashSet<(FragmentKey Key, int Slot)> _continuedFrom = [];
        private readonly HashSet<(FragmentKey Key, int Slot)> _continuesInto = [];
        private readonly Dictionary<FragmentKey, Dictionary<CssLineBox, Rect>> _rectangles = [];
        private readonly HashSet<CssBox> _frozen = [with(ReferenceEqualityComparer.Instance)];
        private readonly SortedSet<int> _stale = [];
        private readonly Dictionary<(CssBox Root, int Slot), List<CapturedInstance>> _capturedInstances = [];

        /// <summary>
        /// Every box that has ever owned a <see cref="CapturedInstance"/>, at any slot, for the life of
        /// this emitter - a container's coverage of captured instances across slots is not guaranteed
        /// contiguous (a multi-column container inside another engine's own fragmenting content can
        /// legitimately have no instance recorded for one slot and a real one again at a later slot, e.g.
        /// spanning a table cell's own resumed pass), so an "emitted nothing" mark ever recorded on such a
        /// box while it fell through to its plain <see cref="CssBox.Boxes"/> for lack of an instance at one
        /// particular slot must never be trusted by <see cref="ChildrenOf"/>'s own live-child cursor - only
        /// by the ordinary, always-re-checked-per-visit path <c>BuildDraft</c> itself already uses. Checked
        /// there, not by excluding such boxes from earning a mark in the first place, since the mark is
        /// still safe for a normal <c>BuildDraft</c> call to consult (it re-derives <c>ownPrunable</c> fresh
        /// every visit); only the cursor's blind, no-BuildDraft-call skip needs the extra caution.
        /// </summary>
        private readonly HashSet<CssBox> _capturedInstanceOwners = [with(ReferenceEqualityComparer.Instance)];

        /// <summary>
        /// Every ancestor of every box in <see cref="_capturedInstanceOwners"/>, for the life of this
        /// emitter - a superset that answers "does this box's own subtree contain a captured-instance
        /// owner anywhere", not just "is this box itself one". <see cref="ChildrenOf"/>'s own geometric
        /// "ahead of this slot" skip needs this: a normal-flow ancestor that is not itself a captured
        /// instance owner can still have one nested inside it (a card wrapping a table with a repeating
        /// header, say), and that owner's own captured geometry at a slot the ancestor's settled position
        /// no longer overlaps can be a leftover of an abandoned layout attempt that has not been
        /// superseded for that exact (box, slot) pair the way the box's own ordinary geometry has -
        /// skipping the ancestor's visit entirely would never let BuildDraft's own per-visit recursion
        /// discover it (found empirically: RepeatingTableRelayoutTests.ACardHoldingARepeatingHeaderTable_IsRelocatedWithoutCarryingAGap,
        /// where a break-inside:avoid card relocated flush onto the next slot's own top still produced
        /// content at the earlier slot in the unpruned reference walk). A separate set from
        /// <see cref="_capturedInstanceOwners"/> rather than folding ancestors into it directly, so the
        /// existing, already-validated live-child cursor's own distrust of an owner keeps meaning
        /// precisely "this exact box", not "this box or anything below it" - the cursor's blind skip and
        /// this filter's per-visit one have different enough safety margins that widening one silently
        /// widening the other is not obviously safe either.
        /// </summary>
        private readonly HashSet<CssBox> _capturedInstanceOwnerAncestors = [with(ReferenceEqualityComparer.Instance)];

        /// <summary>
        /// Walks from <paramref name="owner"/> up through every <see cref="CssBox.ParentBox"/>, adding each
        /// to <see cref="_capturedInstanceOwnerAncestors"/>, stopping as soon as one is already present
        /// (everything above it was added on an earlier call already). Called wherever a box is added to
        /// <see cref="_capturedInstanceOwners"/>.
        /// </summary>
        private void MarkCapturedInstanceOwnerAncestors(CssBox owner)
        {
            for (var ancestor = owner.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if (!_capturedInstanceOwnerAncestors.Add(ancestor)) break;
            }
        }

        /// <summary>
        /// Where a box's <i>content-free</i> continuation sits — the geometry of a fragment holding none of
        /// the box's own content, in document space, stated by layout because nothing can read it off the
        /// box. <see href="https://www.w3.org/TR/css-tables-3/#fragmentation">css-tables-3 §6.1</see>'s
        /// finished table cell is the case this exists for: the cells of one row are §2.1 parallel flows, so
        /// a row can continue with one of its cells already complete, and that cell's box continues with the
        /// row while its single <see cref="CssBox.Location"/> keeps describing the fragmentainer that placed
        /// it.
        /// </summary>
        /// <remarks>
        /// The slot key is what <see cref="ClearContinuationShells"/> sweeps by, and is <b>never</b> used to
        /// decide which fragmentainer a shell belongs to: the table row loop's own band counter is stale by
        /// construction (see <see cref="TableRowCursor"/>'s remarks), so membership is asked of the
        /// rectangle through <see cref="FragmentRegion.Contains"/> exactly as it is for every other piece of
        /// geometry here. Staleness in the key is harmless in the direction it errs — a low counter clears
        /// more than it had to, and the pass doing the clearing re-records.
        /// </remarks>
        private readonly Dictionary<CssBox, SortedDictionary<int, Rect>> _continuationShells =
            [with(ReferenceEqualityComparer.Instance)];

        /// <summary>
        /// How far a box's own geometry is displaced in a given fragmentainer, and the content band that
        /// fragment is confined to — <see cref="RecordFragmentDisplacement"/>.
        /// </summary>
        /// <remarks>
        /// Unlike <see cref="_continuationShells"/>, the slot key here <i>is</i> membership: a displacement
        /// says where a box draws in one named fragmentainer, and the whole point is that the same
        /// rectangle draws somewhere different in the next one. There is nothing for
        /// <see cref="FragmentRegion.Contains"/> to decide from, because the un-displaced geometry is the
        /// same in every band.
        /// </remarks>
        private readonly Dictionary<CssBox, Dictionary<int, (CssBox Root, double Shift, Rect Band)>> _displacements =
            [with(ReferenceEqualityComparer.Instance)];

        /// <summary>
        /// How far a box's border box is displaced and resized, along the inline axis, in a given
        /// fragmentainer - <see cref="RecordInlineFrame"/>. The slot key is membership, exactly as for
        /// <see cref="_displacements"/>: it says which fragmentainer the frame applies to, and the box's own
        /// live geometry (which describes the fragmentainer that placed it) is the same in every slot.
        /// </summary>
        private readonly Dictionary<CssBox, Dictionary<int, (double X, double Width)>> _inlineFrames =
            [with(ReferenceEqualityComparer.Instance)];

        private int _lastEmittedSlot = -1;

        /// <summary>
        /// The last slot emitted so far, or -1 before the first: a box placed after it lands where nothing is
        /// frozen yet, so there is nothing to re-open for it.
        /// </summary>
        internal int LastEmittedSlot => _lastEmittedSlot;

#if DEBUG
        /// <summary>
        /// Diagnostic-only invariant check for issue
        /// <see href="https://github.com/jhaygood86/PeachPDF/issues/1047">#1047</see>: which fragmentainer
        /// slot currently owns each word this emitter has frozen into <see cref="_emitted"/>, and which
        /// call site froze it there. Kept in lockstep with <see cref="_emitted"/> itself by
        /// <see cref="ClaimWordsFor"/>/<see cref="ReleaseWordClaims"/> - every write that adds or replaces a
        /// slot's draft claims that draft's words here, and every write that removes a slot (a rebuild in
        /// <see cref="EmitSlot"/>, or <see cref="InvalidateFrom"/> un-freezing it) releases them first - so a
        /// word claimed by two slots AT ONCE throws immediately, naming both the slot and the call site that
        /// froze it each time. This is a narrower, faster restatement of the same invariant
        /// <c>UnreachedWordClaimTests</c>/<c>EarlyBreakLayoutIntegrationTests</c> check by walking the
        /// <i>finished</i> <see cref="FragmentTree"/> after the fact — this version fires the instant the
        /// second, conflicting freeze happens, which is what makes it useful for localizing the exact call
        /// path rather than only confirming the symptom exists (see
        /// <c>.claude/invariants/fragmentation-a-pass-output-is-not-final-and-three-mechanisms-retract-work.md</c>'s
        /// closing line, "every word claimed exactly once"). Compiled out of Release builds entirely - the
        /// same cost/audience tradeoff as the <c>Console.WriteLine</c> pass-start trace in
        /// <c>CssBox.DriveBlockChildPass</c>, a debugging aid rather than a production guard.
        /// <para>
        /// Gated additionally, even in DEBUG, on <see cref="HtmlContainerInt.VerifyWordClaims"/> (default
        /// off) - EVERY read and write below checks it first. Not because the ledger itself is expensive
        /// (it costs one dictionary lookup per word, the same order as building the draft it walks), but
        /// because turning it on for the whole existing suite while building this diagnostic found the
        /// same <c>ClaimsLine</c>/<c>FallsPast</c> straddle tie-break already disagreeing in a handful of
        /// OTHER, unrelated fixtures it was never meant to adjudicate (table rowspan continuations, a
        /// multi-column child kept by the no-progress backstop, a flex/grid wrapping column) - each a real,
        /// separate finding, not a flaw in the ledger, but well outside issue #1047's own scope to fix
        /// here. Opt-in keeps this diagnostic precise for the shape #1047 is about without either turning
        /// those fixtures into unplanned bug reports or trying to special-case every one of them away.
        /// </para>
        /// </summary>
        private readonly Dictionary<CssRect, (int Slot, string Site)> _wordClaimSite =
            [with(ReferenceEqualityComparer.Instance)];

        /// <summary>
        /// Releases every word in <paramref name="root"/>'s subtree that is currently claimed for
        /// <paramref name="slot"/> - the other half of <see cref="ClaimWordsFor"/>, called wherever
        /// <see cref="_emitted"/> loses the entry that claimed them, so the ledger never outlives the freeze
        /// it describes. A no-op for a word claimed by some OTHER slot (nothing to release) or not claimed
        /// at all.
        /// </summary>
        private void ReleaseWordClaims(int slot, Draft root)
        {
            foreach (var word in WordsOf(root))
            {
                if (_wordClaimSite.TryGetValue(word, out var owner) && owner.Slot == slot)
                {
                    _wordClaimSite.Remove(word);
                }
            }
        }

        /// <summary>
        /// Claims every word in <paramref name="root"/>'s subtree for <paramref name="slot"/>, throwing the
        /// instant one is already claimed by a DIFFERENT slot whose claim was never released first.
        /// <paramref name="site"/> names the call path making this claim, so the exception's message can
        /// name both the call path that froze the word first and the one that froze it again.
        /// </summary>
        private void ClaimWordsFor(int slot, Draft root, string site)
        {
            foreach (var word in WordsOf(root))
            {
                if (_wordClaimSite.TryGetValue(word, out var owner) && owner.Slot != slot)
                {
                    throw new InvalidOperationException(
                        $"Fragment double-claim (issue #1047): word '{word.Text}' owned by {word.OwnerBox} " +
                        $"(current document Y={word.Top:F2}) was frozen at slot {owner.Slot} via " +
                        $"[{owner.Site}], and is now ALSO being frozen at slot {slot} via [{site}] - slot " +
                        $"{owner.Slot}'s claim was never released before this one was made. Every word must " +
                        "be claimed by exactly one fragmentainer slot at a time - see the invariant "
                        + "'every word claimed exactly once' in "
                        + "fragmentation-a-pass-output-is-not-final-and-three-mechanisms-retract-work.md.");
                }

                _wordClaimSite[word] = (slot, site);
            }
        }

        /// <summary>
        /// Every word <paramref name="draft"/>'s subtree holds, depth-first - excluding a draft this
        /// invariant does not apply to, because it is one of several kinds this same
        /// <c>FragmentEmitter.ClaimsLine</c> straddle tie-break is already known (from this very
        /// instrumentation - see the type's own remarks) to grant more than one slot deliberately, or
        /// where "more than one slot" is by design rather than by the tie-break at all:
        /// <list type="bullet">
        /// <item>a repeating <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c>'s own detached source content
        /// (<see cref="CssBox.IsInDetachedRepeatingGroup"/>) - the same source word is walked and given a
        /// fresh, page-local <see cref="TextFragment"/> once per page the group repeats onto, with
        /// <see cref="CapturedInstance"/>/<see cref="CssProxyBox"/> owning the "which page(s)" question;</item>
        /// <item><c>position: fixed</c> content (<see cref="CssBox.IsFixed"/>) - CSS Position 3 repeats it
        /// at unshifted document coordinates on every page by definition, which is exactly what
        /// <see cref="ClaimsLine"/>'s own <c>isFixed</c> exemption already carves out of the ordinary
        /// one-slot tie-break;</item>
        /// <item>a captured instance's own draft (<c>Key.Instance != 0</c>, a multi-column column or a
        /// repeating-group page) - a box continuing from one captured instance into the next is
        /// deliberately re-walked from that instance's own <see cref="BoxGeometrySnapshot"/>, and this
        /// invariant's per-slot scope was never validated against that nesting;</item>
        /// <item>a monolithic draft (<see cref="Draft.IsMonolithic"/>) - <c>MonolithicContent</c>'s own
        /// "clip to the first fragmentainer, do not repeat" rule and this ledger's own straddle handling
        /// were not designed together, and this instrumentation found live cases (table rowspan
        /// continuations, a scroll container spanning several pages, a multi-column child's own kept
        /// content) where they currently disagree - each a real finding on its own, but a materially
        /// different shape from issue #1047's, and out of this diagnostic's scope.</item>
        /// </list>
        /// Excluding these keeps this ledger a precise, false-positive-free statement of issue #1047's own
        /// mechanism; each excluded case is worth its own, separate follow-up.
        /// </summary>
        private static IEnumerable<CssRect> WordsOf(Draft draft) => WordsOf(draft, underCapturedOrMonolithic: false);

        private static IEnumerable<CssRect> WordsOf(Draft draft, bool underCapturedOrMonolithic)
        {
            // Inherited rather than re-tested per level: a descendant's own draft is not itself the
            // captured instance or the monolithic subtree root, but it is just as much a live case this
            // instrumentation found the FallsPast tie-break disagreeing with as the root is - excluding
            // only the root and still walking into an excluded subtree's ordinary-looking children would
            // silently let their words back into the ledger.
            var excluded = underCapturedOrMonolithic || draft.Key.Instance != 0 || draft.IsMonolithic;

            if (!excluded)
            {
                foreach (var word in draft.Words)
                {
                    if (!word.Word.OwnerBox.IsInDetachedRepeatingGroup && !word.Word.OwnerBox.IsFixed)
                        yield return word.Word;
                }
            }

            foreach (var child in draft.Children)
            {
                foreach (var word in WordsOf(child, excluded))
                {
                    yield return word;
                }
            }
        }
#endif

        /// <summary>
        /// Differential self-check: build every slot's draft tree <i>twice</i> — once with pruning
        /// allowed and once with it forced off — and throw unless the two are identical. Off unless
        /// <c>PEACHPDF_VERIFY_FRAGMENT_PRUNING=1</c> is set in the environment.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A static read once from the environment rather than the per-instance "Test-only override"
        /// idiom <see cref="HtmlContainerInt.MaxFragmentainersOverride"/> uses, and deliberately so:
        /// the point is to run the <i>whole</i> existing suite under it, and every test builds its own
        /// container, so a per-instance switch would have to be threaded through every construction
        /// site to be useful.
        /// </para>
        /// <para>
        /// Pruning is an optimization that must be invisible: it may only ever decline to walk a
        /// subtree that would have produced nothing. That is a property no assertion about a
        /// <i>particular</i> document can establish, but one this check establishes over every fixture
        /// the suite already has.
        /// </para>
        /// </remarks>
        internal static readonly bool VerifyPruningAgainstFullWalk =
            Environment.GetEnvironmentVariable("PEACHPDF_VERIFY_FRAGMENT_PRUNING") == "1";

        /// <summary>
        /// Whether this render checks itself — the environment-wide switch, or one container's own
        /// <see cref="HtmlContainerInt.VerifyFragmentPruningOverride"/>.
        /// </summary>
        private bool VerifiesPruning =>
            container.VerifyFragmentPruningOverride ?? VerifyPruningAgainstFullWalk;

        /// <summary>
        /// Set while the verification build above is running, and by the emission paths that may not
        /// write at all (<see cref="EmitReservedBlankSlots"/>, <see cref="Finish"/>'s stale-slot
        /// replay), to make <see cref="BuildDraft"/> withhold new "emitted nothing" observations for the
        /// slot being built.
        /// </summary>
        /// <remarks>
        /// Withholding <i>new</i> observations is the only thing every one of those callers actually
        /// needs. <see cref="CssBox.EmittedNothingAtOrBefore"/> only ever lets a mark recorded while
        /// processing slot <c>S</c> suppress a later query at a slot <c>&gt;= S</c> — a direction that
        /// makes writing safe within a single out-of-order sweep only in ascending order (an earlier,
        /// low-slot mark can help a later, high-slot query in the same sweep), which is exactly the
        /// order <see cref="Finish"/>'s replay was found unsafe to write in (see its own remarks; a
        /// descending reordering removes that risk but was measured to help nothing in return, since a
        /// mark made late in a descending sweep has nothing lower left to suppress). Reading an
        /// <i>existing</i>, already-validated observation (see <see cref="InvalidationHistory"/>) is
        /// gated separately, by <see cref="_forcingUnprunedReferenceWalk"/>: it describes ground behind
        /// every slot any of these callers could still be touching, which is sound out of order as much
        /// as in it.
        /// </remarks>
        private bool _pruningSuspended;

        /// <summary>
        /// Set only while <see cref="VerifyAgainstTheFullWalk"/>'s own reference <see cref="BuildDraft"/>
        /// call is running, to force it to walk every subtree regardless of any existing observation —
        /// the comparison is worthless if the "full" build is allowed to reach the same conclusions the
        /// pruned build already did.
        /// </summary>
        private bool _forcingUnprunedReferenceWalk;

        /// <summary>
        /// Whether the <see cref="EmitPass"/> call currently running is the last one <c>LayoutDocument</c>
        /// will make for this layout generation - its own <c>outgoing</c> token is null, so the document
        /// concluded and nothing will call <c>Root.PerformLayout</c> again. Read by <see cref="BuildDraft"/>'s
        /// own "nothing here" offer to admit a box that has been reached and positioned (not
        /// <see cref="CssBox.NeverTouchedThisLayout"/>) but has not yet held a fragment anywhere
        /// (<c>!_frozen.Contains(box)</c>) - ordinarily excluded, since for such a box "nothing here" is
        /// indistinguishable from "not here yet, content still to come later in this very pass" (see that
        /// offer's own remarks) - once its own settled geometry additionally proves it starts strictly
        /// after the slot being built, which only this flag can make a safe conclusion rather than a
        /// guess about a position a later pass could still move (see
        /// <see cref="CommitGeometricallySettledObservations"/>'s own remarks on the same distinction).
        /// Set and cleared around <see cref="EmitPass"/>'s own body rather than threaded as a parameter
        /// through every <see cref="BuildDraft"/>/<see cref="ChildrenOf"/> call in between, the same way
        /// <see cref="_pruningSuspended"/>/<see cref="_forcingUnprunedReferenceWalk"/> already are.
        /// </summary>
        private bool _currentPassIsFinal;

        /// <summary>
        /// The <c>fromSlot</c> of the <see cref="EmitPass"/> call currently sweeping several slots in one
        /// ascending loop, or <see langword="null"/> outside of one (an isolated single-slot
        /// <see cref="EmitSlot"/> call from <see cref="CatchUpStaleSlotsBehind"/>, <see cref="Finish"/>'s
        /// replay, or <see cref="EmitReservedBlankSlots"/>). Read by <see cref="ClaimsLine"/>'s own
        /// straddle tie-break (<see href="https://github.com/jhaygood86/PeachPDF/issues/1047">#1047</see>):
        /// that tie-break exists to rescue a line whose nominal slot (<c>SlotStartingAt(lineTop)</c>) is
        /// unreachable because it was already frozen by an earlier, separate emission (issue #1054's
        /// negative-leading escape past an already-closed page) — not to grant a bonus claim on top of one
        /// the current sweep's own ordinary test already gave the line, or will once its own turn comes.
        /// A nominal slot at or after this sweep's own <c>fromSlot</c> means exactly that: some slot in
        /// *this* sweep can (or already did) answer for it through the ordinary test, so the nominal slot
        /// is merely disagreeing with the slot being asked about, not unreachable — only a nominal slot
        /// strictly before <c>fromSlot</c> was genuinely closed out before this sweep began. Set and cleared
        /// around <see cref="EmitPass"/>'s own body rather than threaded as a parameter through every
        /// <see cref="BuildDraft"/>/<see cref="ChildrenOf"/> call in between, the same way
        /// <see cref="_pruningSuspended"/>/<see cref="_currentPassIsFinal"/> already are.
        /// </summary>
        private int? _currentPassFromSlot;

        /// <summary>
        /// <see cref="_frozen"/> as it stood before the slot currently being emitted began, so the
        /// verification build can be run against the same starting state the pruned one saw. Only
        /// maintained when <see cref="VerifyPruningAgainstFullWalk"/> is on.
        /// </summary>
        private readonly HashSet<CssBox> _frozenBeforeSlot = [with(ReferenceEqualityComparer.Instance)];

        /// <summary>
        /// Boxes the slot being walked found nothing for, and boxes it found something for. Both are
        /// per slot, and the observation kept is the difference — see <see cref="RecordEmptyObservations"/>.
        /// </summary>
        private readonly HashSet<CssBox> _emptyHereThisSlot = [with(ReferenceEqualityComparer.Instance)];

        /// <inheritdoc cref="_emptyHereThisSlot"/>
        private readonly HashSet<CssBox> _producedSomethingThisSlot = [with(ReferenceEqualityComparer.Instance)];

        /// <summary>
        /// One <see cref="InvalidationHistory"/> per top-level section (see <see cref="ScopeOwnerOf"/>),
        /// rather than one for the whole document, so a reopening only ever retires marks belonging to
        /// its own scope instead of every box in the document whose recorded slot happens to be at or
        /// after the reopening's own. A single global history made one relocation's reopening (e.g. a
        /// <c>break-inside: avoid</c> table pushed to the next page) collaterally retire every unrelated
        /// section's marks too, forcing <c>BuildDraft</c> to re-walk the whole document from scratch on
        /// every subsequent <see cref="CatchUpStaleSlotsBehind"/> call - the O(pages) catch-up calls times
        /// O(pages) stale slots times O(document size) per walk composing into the cubic pagination cost
        /// reported in <see href="https://github.com/jhaygood86/PeachPDF/issues/917">#917</see>. Sound
        /// because every box a relocation actually affects fires its own reposition and immediately
        /// discards its own and its ancestors' marks (<see cref="CssBox.DiscardEmittedNothing"/>) - a
        /// document-wide history was never needed to catch a box whose own subtree moved, only ever
        /// (over-)catching boxes elsewhere that a mover never touched.
        /// </summary>
        private readonly Dictionary<CssBox, InvalidationHistory> _invalidationHistoryByScope =
            [with(ReferenceEqualityComparer.Instance)];

        /// <summary>
        /// The <see cref="InvalidationHistory"/> scoped to <paramref name="scopeOwner"/>, created empty on
        /// first use.
        /// </summary>
        private InvalidationHistory HistoryFor(CssBox scopeOwner)
        {
            if (!_invalidationHistoryByScope.TryGetValue(scopeOwner, out var history))
            {
                _invalidationHistoryByScope[scopeOwner] = history = new InvalidationHistory();
            }

            return history;
        }

        /// <summary>
        /// The scope <paramref name="box"/>'s "emitted nothing" observation is checked against - the box just
        /// below the <i>highest</i> ancestor that has more than one child producing anything (the document root,
        /// for a document of several top-level sections; otherwise the first level at which the content
        /// actually branches), or its top-level ancestor when nothing above it branches (or when it was reached
        /// from outside the layout tree entirely).
        /// </summary>
        /// <remarks>
        /// <para>
        /// Used to be simply the box's ancestor that is a direct child of the document root, which for any HTML
        /// document is <c>&lt;html&gt;</c>: one scope for everything, so a reopening - which a document under the
        /// default <c>orphans</c>/<c>widows</c> has at about every page break, at some page heights - retired
        /// the pruning marks of every box and each emission walked the whole tree (172 MB against 21 MB for the
        /// same 1000 paragraphs at 842pt against 820pt). A flat list of paragraphs now has one scope each.
        /// Anything that compares a child's mark with a scope must derive the child's own scope with this method,
        /// never reuse its parent's - see <see cref="OrdinaryChildrenStart"/>.
        /// </para>
        /// <para>
        /// A cheap, shallow walk bounded by DOM nesting depth, not document size (counting an ancestor's
        /// children stops at the second visible one). Deliberately not cached on <see cref="CssBox"/> - see the
        /// type's own remarks for why a box's scope, once assigned, must be re-derived rather than trusted, and
        /// this walk is cheap enough that doing so on every call was not worth the extra invalidation surface a
        /// cached field would need. A scope that changes between the write of a mark and its read (a child added
        /// to a once-single-child ancestor) makes the mark unusable, never wrong:
        /// <see cref="CssBox.EmittedNothingAtOrBefore"/> compares the scope it was written under.
        /// </para>
        /// </remarks>
        private static CssBox ScopeOwnerOf(CssBox box)
        {
            var current = box;
            CssBox? belowHighestBranch = null;

            while (current.EffectiveParentBox is { IsRoot: false } parent)
            {
                // Overwritten on the way up, so what is left is the box just under the HIGHEST ancestor that has
                // more than one child of its own to scope between.
                if (Branches(parent)) belowHighestBranch = current;

                current = parent;
            }

            // The document root itself branches (several top-level sections): each is its own scope, as before.
            if (current.EffectiveParentBox is { IsRoot: true } root && Branches(root)) return current;

            return belowHighestBranch ?? current;
        }

        /// <summary>Whether <paramref name="parent"/> has two or more children that produce anything at all, so that scoping below it separates something.</summary>
        private static bool Branches(CssBox parent)
        {
            var children = parent.Boxes;
            if (children.Count < 2) return false;

            var visible = 0;
            foreach (var child in children)
            {
                if (child.DerivedStyle.ActualDisplay != Keywords.None && ++visible == 2) return true;
            }

            return false;
        }

        /// <summary>
        /// Whether an "emitted nothing here" observation about <paramref name="box"/> could be relied on
        /// in a later slot at all.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The observation says "this subtree's fragments are all behind us". Three things break that,
        /// and each is excluded here rather than hedged against later:
        /// </para>
        /// <list type="bullet">
        /// <item>
        /// <b>Out-of-flow and fixed content</b> does not sit in its DOM ancestor's run at all — an
        /// absolutely-positioned descendant can be pages away from the box that contains it, and a fixed
        /// one repeats on every page — so an ancestor's fragments are not a contiguous span.
        /// </item>
        /// <item>
        /// <b>A box reached through a <i>multi-column</i> capture</b> (<paramref name="capture"/> non-null
        /// and <see cref="CapturedInstance.DetachedSourceRoot"/> null) is one subtree standing in for
        /// content that recurs at several unrelated spans within the <i>same</i> slot - a multi-column
        /// container's child once per column - each visited against a different snapshot, at a different
        /// position, without any write to the box itself. A <i>repeating-group</i> capture
        /// (<c>DetachedSourceRoot</c> non-null) is not this: the whole detached source subtree is repeated
        /// <b>verbatim</b> on every page it spans rather than divided across them, so "no instance was
        /// recorded for this source root at slot k" means the table's repeating span has genuinely ended
        /// by k - exactly the same contiguity guarantee ordinary content already relies on.
        /// </item>
        /// <item>
        /// <b>A displaced box</b> draws somewhere its own geometry does not say, decided per slot.
        /// </item>
        /// </list>
        /// <para>
        /// <see cref="CssBoxMarker"/> is excluded as well: it is laid out by one explicit call rather
        /// than through the block-children loop, so it is the one ordinary box kind whose visits do not
        /// line up with the walk that would observe it.
        /// </para>
        /// </remarks>
        private static bool MayBeObservedEmpty(
            CssBox box, CapturedInstance? capture, bool isFixed,
            (CssBox Root, double Shift, Rect Band)? displacement) =>
            capture is not { DetachedSourceRoot: null }
            && displacement is null
            && !box.IsRoot
            && ContentStaysInOneRun(box, isFixed);

        /// <summary>
        /// Whether <paramref name="box"/>'s own content occupies one contiguous run of fragmentainers,
        /// which is what makes "there is none of it here" say anything about the fragmentainers after
        /// this one.
        /// </summary>
        /// <remarks>
        /// Unlike the per-visit conditions in <see cref="MayBeObservedEmpty"/>, this is a fact about the
        /// box itself, so it — and only it — is what propagates to ancestors. The distinction matters:
        /// the children of a multi-column container are each visited once per column and so can never
        /// be observed individually, but that says nothing about whether the <i>container</i>'s own
        /// content is contiguous, and the container is exactly the box worth skipping. Letting the
        /// per-visit exclusion propagate made every multi-column container unprunable — which on a
        /// document that is mostly multi-column is the entire optimization.
        /// </remarks>
        private static bool ContentStaysInOneRun(CssBox box, bool isFixed) =>
            !isFixed
            && !box.IsOutOfFlow
            && box is not CssSpacingBox and not CssBoxMarker;

        /// <summary>
        /// Boxes found empty in an unbroken run of slots since the earliest one this still remembers for
        /// them, pending <see cref="CommitRemainingObservations"/>.
        /// </summary>
        /// <remarks>
        /// Committing as soon as a box is frozen (has produced a fragment somewhere) and observed empty,
        /// rather than waiting for the walk's own true end, was tried and found unsound: a table under a
        /// css-break-3 §4.3 keep-with-next precheck can show nothing for one slot and real content again
        /// for a later one within the very same still-open pass, so "frozen and empty" does not, by
        /// itself, rule out "content simply further down" the way it does once the whole range being
        /// walked is known to hold nothing more - see
        /// <c>PageBreakTableKeepWithNextIntegrationTests.GapOneThenGapTwo_BothPrechecksFireForSameTable_ComposeWithoutDoubleCounting</c>,
        /// which the pruning-parity oracle caught this against.
        /// </remarks>
        private readonly Dictionary<CssBox, int> _emptySincePass = [with(ReferenceEqualityComparer.Instance)];

        /// <summary>
        /// Keeps, as a candidate observation, the part of this slot's walk that found nothing — everything
        /// the walk saw empty and never afterwards saw hold anything — pending <see cref="CommitRemainingObservations"/>.
        /// </summary>
        private void RecordEmptyObservations(int slotIndex)
        {
            foreach (var box in _emptyHereThisSlot)
            {
                if (_producedSomethingThisSlot.Contains(box)) continue;
                if (!_emptySincePass.ContainsKey(box)) _emptySincePass[box] = slotIndex;
            }

            foreach (var box in _producedSomethingThisSlot)
            {
                _emptySincePass.Remove(box);
            }

            _emptyHereThisSlot.Clear();
            _producedSomethingThisSlot.Clear();
        }

        /// <summary>
        /// Writes every candidate <see cref="RecordEmptyObservations"/> has accumulated as a mark, or
        /// discards them all, then clears the accumulated state either way.
        /// </summary>
        /// <param name="commit">
        /// false discards without writing - the walk never reached the layout frontier (a redo of an
        /// already-frozen range) or comes from a caller that may not draw new conclusions at all
        /// (<see cref="Finish"/>'s replay, <see cref="EmitReservedBlankSlots"/>): only once a whole
        /// contiguous range has been walked with nothing left over is it safe to conclude a box that
        /// shows nothing is done for good rather than simply not reached yet, or between two real runs -
        /// see <see cref="_emptySincePass"/>'s own remarks for the case that rules out committing any
        /// earlier.
        /// </param>
        /// <param name="rangeBottom">
        /// where the walked range ends, in document space. A box is only concluded done when its own content
        /// ends there or above: one whose content lies further down is empty in this range because it has
        /// not got there yet, not because it has finished. Measured: a <c>flow-root</c> box inside a capped
        /// scroll container, laid out in one piece, was empty on page 2 with its only line at 445.6pt on
        /// page 3, and the mark pruned that line from page 3.
        /// </param>
        private void CommitRemainingObservations(bool commit, double rangeBottom = double.MaxValue)
        {
            if (commit)
            {
                foreach (var (box, sinceSlot) in _emptySincePass)
                {
                    // A box whose content ends below the walked range has not finished; one with no geometry
                    // of its own at all has nothing to lose and may be marked.
                    if (SettledBottomOf(box) is { } bottom && bottom > rangeBottom) continue;

                    // Nor has a box the pass stopped inside, whatever its bottom reads: its height is only
                    // applied on the pass that completes it, so until then its ActualBottom is its top. A
                    // flow-root box laid out up to its first line read 329.1pt on a page ending at 340pt, was
                    // marked "nothing from page 2 on", and its flex item's text was pruned from the pages after.
                    // CommitGeometricallySettledObservations excludes the chain for the same reason.
                    if (_continuesInto.Contains((new FragmentKey(box, 0), sinceSlot))) continue;

                    var scopeOwner = ScopeOwnerOf(box);
                    box.RecordEmittedNothingAt(sinceSlot, scopeOwner, HistoryFor(scopeOwner).Count);
                }
            }

            _emptySincePass.Clear();
        }

        /// <summary>
        /// Where <paramref name="box"/>'s laid-out content ends, for the "has it already ended above this slot"
        /// questions <see cref="CommitGeometricallySettledObservations"/> and
        /// <see cref="CommitRemainingObservations"/> ask, or null when there is nothing to judge by.
        /// </summary>
        /// <remarks>
        /// A block's <see cref="CssBox.ActualBottom"/> is where its border box ends. A plain inline box's is not
        /// geometry at all: the inline flow never places an inline box itself, only its line rectangles and
        /// words, so its <c>Location</c> stays at 0 and its <c>ActualBottom</c> holds whatever an earlier
        /// sizing left there. Read as a bottom, that proved an inline box inside a float finished at 57.5pt
        /// while its words were at 346pt, two pages later, and the mark it earned pruned those words from the
        /// page that holds them. So an inline box is judged by its own line rectangles and words, and those of
        /// the inline boxes inside it; one with none of either has nothing to conclude from.
        /// </remarks>
        /// <param name="box">the box an "emitted nothing" mark is about to be written for</param>
        /// <returns>the lowest edge of its content in document space, or null when it has none to measure</returns>
        private static double? SettledBottomOf(CssBox box)
        {
            if (!box.IsInline || DomUtils.IsAtomicInline(box))
            {
                // A box with a height of its own ends where that height does, and its lines can run on below it: the
                // line of a box beside a float that is too narrow for it is placed below the float, far under the box.
                // Judged by its ActualBottom alone, such a box was concluded to be behind the slots its box lies in
                // while the line it still held was in a later one, and the line was pruned from it.
                return box.Height is Keywords.Auto && !CssValueParser.IsValidLength(box.MaxHeight)
                    ? box.ActualBottom
                    : CssBox.GetMaximumBottom(box, box.ActualBottom);
            }

            double? bottom = null;
            AddInlineContent(box, ref bottom);
            return bottom;

            static void AddInlineContent(CssBox inline, ref double? bottom)
            {
                foreach (var rect in inline.Rectangles.Values)
                {
                    bottom = Math.Max(bottom ?? double.MinValue, rect.Bottom);
                }

                foreach (var word in inline.Words)
                {
                    bottom = Math.Max(bottom ?? double.MinValue, word.Bottom);
                }

                foreach (var child in inline.Boxes)
                {
                    if (child.IsInline && !DomUtils.IsAtomicInline(child))
                    {
                        AddInlineContent(child, ref bottom);
                    }
                    else
                    {
                        bottom = Math.Max(bottom ?? double.MinValue, child.ActualBottom);
                    }
                }
            }
        }

        /// <summary>
        /// Commits every candidate in <see cref="_emptySincePass"/> whose own settled geometry <i>proves</i>
        /// it is already behind <paramref name="slotIndex"/>, without waiting for <see cref="EmitPass"/>'s
        /// own range to finish - the dominant fix for
        /// <see href="https://github.com/jhaygood86/PeachPDF/issues/917">#917</see>'s pagination cost.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Why this is safe where committing on "frozen and empty" alone was not</b> (the attempt
        /// <see cref="_emptySincePass"/>'s own remarks record as unsound, caught by
        /// <c>PageBreakTableKeepWithNextIntegrationTests.GapOneThenGapTwo_BothPrechecksFireForSameTable_ComposeWithoutDoubleCounting</c>):
        /// that attempt inferred "done for good" from box state (<c>_frozen</c> membership) that can
        /// describe a stale, since-superseded position. This instead reads each candidate box's own
        /// <see cref="CssBox.ActualBottom"/> - a fact about geometry, not history - and only within
        /// <see cref="EmitPass"/>'s own caller, whose whole <c>[fromSlot, throughSlot]</c> range
        /// <c>Root.PerformLayout</c> already completed <i>before</i> <see cref="EmitPass"/> was ever called.
        /// Nothing moves such a box again within this same pass, so if its settled bottom
        /// already sits above this slot's own top, that is a proof, not an inference: the box's content
        /// genuinely ends before <paramref name="slotIndex"/>, exactly as it will still read once the whole
        /// pass finishes. <see cref="CatchUpStaleSlotsBehind"/> and <see cref="Finish"/>'s replay call
        /// neither this method nor anything like it, and must not: their own "range" is a scattered set of
        /// slots with no such guarantee that the boxes in between are settled.
        /// </para>
        /// <para>
        /// <b>Excludes a box whose <c>ActualBottom</c> is not trustworthy at all</b> -
        /// <see cref="CssBox.ItemContentSizeEverPinned"/> - rather than assume the pin cannot matter here.
        /// A flex/grid item's content-box size, once pinned by a fresh <c>ItemContentCommit.CommitLayout</c>,
        /// can understate the item's true content span for as long as content overflowing past that pin
        /// keeps fragmenting into later slots (issue #569) - the identical gap
        /// <see cref="Draft.BoundsEndAtItsContent"/> exists to paper over for a materialized fragment's own
        /// decoration. A geometric proof has no equivalent fallback: reading a pinned <c>ActualBottom</c> at
        /// face value could commit "done for good" on a box that is about to prove otherwise two slots from
        /// now. Left in <see cref="_emptySincePass"/>, such a box still reaches the always-safe
        /// <see cref="CommitRemainingObservations"/> at this pass's true end.
        /// </para>
        /// <para>
        /// <b>Excludes a box that continues into the next pass</b> - found empirically too, and the one that
        /// dropped real text from a shipped release: a box named by the pass's outgoing
        /// <see cref="BreakToken"/> chain (<see cref="_continuesInto"/>) has not reached its epilogue, so its
        /// height has not been applied and its <see cref="CssBox.ActualBottom"/> understates where its
        /// content will end by however much is still to come. A reserved blank slot (a directional break
        /// stepping over a page) sits in the same sweep as the pass's real content, and an empty slot there
        /// read <c>&lt;html&gt;</c>/<c>&lt;body&gt;</c>'s not-yet-applied bottom as "ended above this slot",
        /// recorded them as emitted-nothing, and the pruning that observation feeds dropped every later
        /// slot of the document. A stale <see cref="_continuesInto"/> mark can only make this exclusion
        /// more conservative, never less, so it costs correctness nothing.
        /// </para>
        /// <para>
        /// <b>Requires <see cref="_frozen"/> membership too</b> - found empirically, not anticipated up
        /// front: <see cref="CssBox.ActualBottom"/> defaults to <c>0</c> for a box the layout frontier has
        /// not reached <i>at all</i> yet (<see cref="CssBox.NeverTouchedThisLayout"/>, the other half of the
        /// same caller-side gate that admits a box to <see cref="_emptySincePass"/> in the first place - see
        /// its own call site's remarks). <c>0</c> trivially satisfies <c>ActualBottom &lt;= slotTop</c> for
        /// every non-negative <paramref name="slotIndex"/>, which proved every not-yet-reached box "done"
        /// before it was ever laid out. Only <see cref="_frozen"/> membership means <c>ActualBottom</c>
        /// describes a box that has genuinely been laid out somewhere, which is the one thing this proof's
        /// geometric reading requires.
        /// </para>
        /// <para>
        /// <b>Requires <see cref="FragmentainerContext.IsFragmenting"/> too</b> - the second thing found
        /// empirically, both caught by the same fixture
        /// (<c>NoProgressBackstopTests.TheRecovery_KeepsAMulticolChildsContent</c>, which failed by
        /// dropping real content - items past the fourteenth of a sixty-item multi-column block - not by a
        /// pruning-parity divergence). <c>HtmlContainerInt.LayoutTheRemainderMonolithically</c>'s
        /// last-resort recovery pass suppresses real pagination
        /// (<c>FragmentainerContext.IsFragmenting</c> false) while still laying out content taller than one
        /// page, and a multi-column container's content reached through it is visited as ordinary,
        /// uncaptured content - no <see cref="CapturedInstance"/> is ever recorded while breaking is
        /// suppressed - yet its live position is still whatever the columns engine's own repeated
        /// <c>PlaceColumn</c> translation last left it at, which is only ever correct for a single-page
        /// document (two columns sharing one page-height band), not a monotonic document-space position
        /// once several such bands exist. Two side-by-side columns' own first items reported the identical
        /// <c>ActualBottom</c>, and this proof read that as "both done by page 0", dropping every later item
        /// real pagination would have placed further down. Excluding a suppressed context costs this fix
        /// nothing on the ordinary large-paginated-document case it targets:
        /// <see cref="HtmlContainerInt.LastResortRelayouts"/> is meant to almost never fire at all.
        /// </para>
        /// </remarks>
        /// <param name="slotIndex">the slot <see cref="EmitPass"/> just emitted.</param>
        private void CommitGeometricallySettledObservations(int slotIndex)
        {
            if (_emptySincePass.Count == 0) return;

            // Suppressed only for HtmlContainerInt.LayoutTheRemainderMonolithically's last-resort recovery
            // pass - the one caller where "Root.PerformLayout already completed for this whole range"
            // does not mean every box's own ActualBottom is trustworthy geometry. That pass suppresses real
            // pagination (FragmentainerContext.IsFragmenting false) but still lays out content taller than
            // one page, and content inside a multi-column container reached this way is visited as
            // ordinary, uncaptured content (no CapturedInstance is ever recorded when breaking is
            // suppressed) while its live position is still whatever the columns engine's own repeated
            // PlaceColumn translation last left it at - multiple columns sharing one page-height band, not
            // a single monotonic document position. Found empirically: two side-by-side columns' first
            // items reported the identical ActualBottom, which this proof read as "both done by page 0",
            // silently dropping every later item real pagination would have placed further down
            // (NoProgressBackstopTests.TheRecovery_KeepsAMulticolChildsContent). Rare by construction
            // (HtmlContainerInt.LastResortRelayouts is meant to almost never fire), so excluding it costs
            // this fix nothing on the ordinary large-paginated-document case it targets.
            if (container.CurrentFragmentainer is not { IsFragmenting: true }) return;

            var slotTop = container.PageTopOf(slotIndex);
            List<CssBox>? settled = null;

            foreach (var (box, sinceSlot) in _emptySincePass)
            {
                // A box the layout frontier has not reached at all yet defaults ActualBottom to 0 -
                // trivially "at or before" any slotTop, which would prove every not-yet-reached box done
                // before it is even laid out. Only _frozen membership means ActualBottom reflects a real,
                // laid-out position at all; box.NeverTouchedThisLayout is exactly the other half of
                // MayBeObservedEmpty's caller-side gate this proof must not skip.
                //
                // A box the pass being emitted stops inside is not settled either: it continues into the
                // next pass, so it has no final bottom yet - its height is only applied in its epilogue,
                // on the pass that completes it, and until then ActualBottom is a stale intermediate value
                // (a couple of dozen points for <html>/<body> of a document still ten pages from its end).
                // The outgoing break chain was recorded in _continuesInto for every slot of this pass
                // before the walk began, so membership here is exact.
                if (!_frozen.Contains(box) || box.ItemContentSizeEverPinned
                    || SettledBottomOf(box) is not { } bottom || bottom > slotTop
                    || _continuesInto.Contains((new FragmentKey(box, 0), slotIndex)))
                    continue;

                var scopeOwner = ScopeOwnerOf(box);
                box.RecordEmittedNothingAt(sinceSlot, scopeOwner, HistoryFor(scopeOwner).Count);
                (settled ??= []).Add(box);
            }

            if (settled is null) return;

            foreach (var box in settled) _emptySincePass.Remove(box);
        }

        /// <summary>The empty box set the first nested fragmentainer of a slot resumes nothing from.</summary>
        private static readonly IReadOnlySet<CssBox> NoBoxes = new HashSet<CssBox>(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Hands over one nested fragmentainer <paramref name="contextRoot"/> has just finished filling
        /// inside pagination slot <paramref name="slot"/>.
        /// </summary>
        /// <param name="contextRoot">the box that owns the nested fragmentation context</param>
        /// <param name="slot">the pagination slot the nested fragmentainer sits in</param>
        /// <param name="band">its block-axis extent in document space</param>
        /// <param name="inline">its inline-axis extent in document space</param>
        /// <param name="geometry">
        /// the subtree's geometry as it stood when the fragmentainer was filled, which is the only point at
        /// which it can be recorded — content continuing into the next one is laid out again there.
        /// </param>
        /// <param name="continuing">the boxes that carry on into the next fragmentainer</param>
        /// <param name="self">
        /// the fragmentainer context this fill was entered under — see
        /// <see cref="CapturedInstance"/>'s own remarks.
        /// </param>
        /// <param name="parentContext">
        /// the fragmentainer that was active immediately before <paramref name="self"/> was entered, or null
        /// at the page level — see <see cref="CapturedInstance"/>'s own remarks.
        /// </param>
        /// <param name="blockAxisIsHorizontal">
        /// whether the fragmentainers follow one another along the inline axis of a vertical writing mode, so a
        /// box cut between them is cut across its width — see <see cref="FragmentRegion"/>.
        /// </param>
        internal void RecordCapturedInstance(
            CssBox contextRoot,
            int slot,
            (double Top, double Bottom) band,
            (double Left, double Right) inline,
            BoxGeometrySnapshot geometry,
            IReadOnlySet<CssBox> continuing,
            FragmentainerContext self,
            FragmentainerContext? parentContext,
            bool blockAxisIsHorizontal = false)
        {
            if (!_capturedInstances.TryGetValue((contextRoot, slot), out var fragmentainers))
            {
                _capturedInstances[(contextRoot, slot)] = fragmentainers = [];
            }

            // The column to its left is the previous one of the same fill: one recorded under another parent context is
            // another outer column's (or an abandoned attempt's), and a word is not handed to it.
            var leftNeighbour = fragmentainers.Count > 0 && ReferenceEquals(fragmentainers[^1].ParentContext, parentContext)
                ? fragmentainers[^1]
                : (CapturedInstance?)null;

            fragmentainers.Add(new CapturedInstance(
                new FragmentRegion(band.Top, band.Bottom, inline.Left, inline.Right,
                    EarlierColumnRight: leftNeighbour is { Region: { Right: { } previousRight } previous }
                                        && previous.Top == band.Top
                        ? previousRight
                        : null,
                    EarlierGeometry: leftNeighbour?.Geometry,
                    BlockAxisIsHorizontal: blockAxisIsHorizontal),
                geometry,
                continuing,
                fragmentainers.Count > 0 ? fragmentainers[^1].Continuing : NoBoxes,
                self,
                parentContext,
                ContextRoot: contextRoot));

            // Which children this container yields, how many times, and against which geometry, are all
            // decided by the set of fragmentainers recorded for it - so an earlier "emitted nothing
            // here" observation about the container no longer describes the same walk. Its descendants
            // need no equivalent: they only ever gained content by being laid out, which discards
            // theirs already.
            contextRoot.DiscardEmittedNothing();
            _capturedInstanceOwners.Add(contextRoot);
            MarkCapturedInstanceOwnerAncestors(contextRoot);
        }

        /// <summary>
        /// Hands over one repeating table <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c> group's instance on one
        /// page - the detached source subtree, captured wholesale, standing in for that page's copy of it.
        /// </summary>
        /// <remarks>
        /// Reuses <see cref="CapturedInstance"/> rather than a parallel mechanism: a repeating group is,
        /// like a multi-column column, content the emitter reads through a captured snapshot instead of the
        /// box's own live position, keyed the same way by <c>(root, slot)</c>. What differs is cardinality
        /// and shape - exactly one instance per slot (not several within it), and the whole source subtree
        /// captured as one unit rather than the container's own children divided across it - which is what
        /// <see cref="CapturedInstance.DetachedSourceRoot"/> on the resulting record tells
        /// <see cref="ChildrenOf"/> to do: yield <paramref name="sourceRoot"/> directly instead of filtering
        /// <paramref name="tableBox"/>'s own <see cref="CssBox.Boxes"/>. <see cref="CapturedInstance.Continuing"/>/
        /// <see cref="CapturedInstance.ContinuedFrom"/> are always empty on the resulting record - a repeated
        /// header/footer is laid out complete on every page, never split across two - and there is no
        /// <c>inline</c> axis to restrict, since the group spans the table's full width.
        /// </remarks>
        /// <param name="tableBox">the table the repeating group belongs to - the key's own root</param>
        /// <param name="slot">the pagination slot this page's instance sits in</param>
        /// <param name="band">the instance's block-axis extent in document space</param>
        /// <param name="geometry">
        /// the source subtree's geometry as captured for this page - see <see cref="CssProxyBox.SourceGeometry"/>
        /// </param>
        /// <param name="sourceRoot">the detached source subtree this instance represents</param>
        /// <param name="self">
        /// the fragmentainer context this page is laid out under - see <see cref="CapturedInstance"/>'s own
        /// remarks
        /// </param>
        /// <param name="parentContext">
        /// the fragmentainer that was active immediately before <paramref name="self"/> was entered, or null
        /// at the page level — see <see cref="CapturedInstance"/>'s own remarks
        /// </param>
        internal void RecordRepeatingGroupInstance(
            CssBox tableBox,
            int slot,
            (double Top, double Bottom) band,
            BoxGeometrySnapshot geometry,
            CssBox sourceRoot,
            FragmentainerContext self,
            FragmentainerContext? parentContext)
        {
            if (!_capturedInstances.TryGetValue((tableBox, slot), out var instances))
            {
                _capturedInstances[(tableBox, slot)] = instances = [];
            }

            instances.Add(new CapturedInstance(
                new FragmentRegion(band.Top, band.Bottom, Left: null, Right: null),
                geometry,
                NoBoxes,
                NoBoxes,
                self,
                parentContext,
                DetachedSourceRoot: sourceRoot));

            tableBox.DiscardEmittedNothing();
            _capturedInstanceOwners.Add(tableBox);
            MarkCapturedInstanceOwnerAncestors(tableBox);
        }

        /// <summary>Whether <paramref name="contextRoot"/> has recorded nested fragmentainers (columns) in any slot.</summary>
        internal bool OwnsCapturedInstances(CssBox contextRoot) => _capturedInstanceOwners.Contains(contextRoot);

        /// <summary>Whether everything <paramref name="contextRoot"/> recorded sits in one slot.</summary>
        internal bool RecordedInOneSlotOnly(CssBox contextRoot)
        {
            int? slot = null;

            foreach (var key in _capturedInstances.Keys)
            {
                if (!ReferenceEquals(key.Root, contextRoot)) continue;
                if (slot is not null && slot != key.Slot) return false;
                slot = key.Slot;
            }

            return slot is not null;
        }

        /// <summary>
        /// Discards the nested fragmentainers <paramref name="contextRoot"/> recorded in
        /// <paramref name="slot"/>, or — with no slot — in every slot, for a fill that is being attempted
        /// afresh.
        /// </summary>
        /// <remarks>
        /// Both forms are needed and they are not the same question. A container re-fills its columns
        /// several times inside one pass (<c>column-fill: balance</c> re-balances, and an under-shooting
        /// estimate is grown and re-run), which invalidates that slot alone. A container laid out again from
        /// the start — a §4.3 mover relocating it — may land in a different slot altogether, and the
        /// fragmentainers it recorded in the slot it has left describe geometry that no longer exists
        /// anywhere.
        /// </remarks>
        internal void ClearCapturedInstances(CssBox contextRoot, int? slot = null)
        {
            if (slot is { } only)
            {
                // Removing a fragmentainer changes the walk exactly as recording one does - but only
                // when there was one to remove. A fresh slot that never recorded anything (the common
                // case: this runs once per page for a resumed container, before that page has filled a
                // single column) must not spend an observation it never invalidated.
                if (_capturedInstances.Remove((contextRoot, only))) contextRoot.DiscardEmittedNothing();
                return;
            }

            var removedAny = false;

            foreach (var key in new List<(CssBox Root, int Slot)>(_capturedInstances.Keys))
            {
                if (ReferenceEquals(key.Root, contextRoot) && _capturedInstances.Remove(key)) removedAny = true;
            }

            if (removedAny) contextRoot.DiscardEmittedNothing();
        }

        /// <summary>
        /// How many nested fragmentainers <paramref name="contextRoot"/> has recorded in <paramref name="slot"/>.
        /// </summary>
        /// <summary>
        /// States <paramref name="box"/>'s current geometry as its slice in the <paramref name="index"/>th fragmentainer
        /// <paramref name="contextRoot"/> recorded in <paramref name="slot"/> - the box laid out against the part of its
        /// containing block that is in that fragmentainer.
        /// </summary>
        /// <returns>false when there is no such fragmentainer</returns>
        internal bool StateSliceInCapturedInstance(CssBox contextRoot, int slot, int index, CssBox box)
        {
            if (!_capturedInstances.TryGetValue((contextRoot, slot), out var fragmentainers)
                || index < 0 || index >= fragmentainers.Count)
            {
                return false;
            }

            fragmentainers[index].Geometry.AddSlice(box);
            box.DiscardEmittedNothing();

            return true;
        }

        internal int CapturedInstanceCount(CssBox contextRoot, int slot) =>
            _capturedInstances.TryGetValue((contextRoot, slot), out var fragmentainers) ? fragmentainers.Count : 0;

        /// <summary>Drops the geometry of <paramref name="moved"/> (and their descendants) from the fragmentainers <paramref name="contextRoot"/> recorded in <paramref name="slot"/> from index <paramref name="fromIndex"/> onward, for content a later column moved on whole.</summary>
        internal void ForgetInCapturedInstancesFrom(CssBox contextRoot, int slot, int fromIndex, BoxesBeyondColumn moved)
        {
            if (!_capturedInstances.TryGetValue((contextRoot, slot), out var fragmentainers)) return;

            if (moved.IsEmpty) return;

            for (var i = fromIndex; i < fragmentainers.Count; i++)
            {
                fragmentainers[i].Geometry.ForgetMatching(moved);
            }

            contextRoot.DiscardEmittedNothing();
        }

        /// <summary>
        /// Discards only the nested fragmentainers <paramref name="contextRoot"/> recorded in
        /// <paramref name="slot"/> from index <paramref name="keepFirst"/> onward, leaving the ones
        /// before it untouched.
        /// </summary>
        /// <remarks>
        /// <see cref="ClearCapturedInstances"/>'s single-slot form wipes the whole list, which is right
        /// only while one run of columns ever occupies a slot. A <c>column-span: all</c> element splits a
        /// multi-column container's content into independent runs that share the same
        /// <paramref name="slot"/> — an earlier run's columns are already finished and recorded by the
        /// time a later run's own balance retry needs to discard <i>its</i> abandoned attempt, and that
        /// discard must not erase the earlier run's geometry along with it.
        /// </remarks>
        internal void ClearCapturedInstancesFrom(CssBox contextRoot, int slot, int keepFirst)
        {
            if (!_capturedInstances.TryGetValue((contextRoot, slot), out var fragmentainers)) return;
            if (fragmentainers.Count <= keepFirst) return;

            fragmentainers.RemoveRange(keepFirst, fragmentainers.Count - keepFirst);
            contextRoot.DiscardEmittedNothing();
        }

        /// <summary>
        /// States that <paramref name="box"/> occupies <paramref name="rect"/> in the fragmentainer that
        /// rectangle falls in, while holding none of its content there —
        /// <see href="https://www.w3.org/TR/css-tables-3/#fragmentation">css-tables-3 §6.1</see>'s cell that
        /// finished in an earlier fragmentainer, whose box continues with its row's.
        /// </summary>
        /// <remarks>
        /// The second place layout <i>states</i> geometry rather than leaving it to be read off the boxes,
        /// and for the sharper of the two reasons. <see cref="RecordCapturedInstance"/> exists because a
        /// box's live geometry describes only its last column; this exists because the box has no geometry
        /// here <i>at all</i> — a continuation deliberately leaves its one <see cref="CssBox.Location"/>
        /// naming the fragmentainer that placed it, and giving it a second retracts the earlier fragment.
        /// Nothing downstream could re-derive this: a cell that finished and a cell no pass ever entered are
        /// indistinguishable from geometry alone, which is the whole reason
        /// <see cref="TableBreakToken.FinishedCells"/> exists.
        /// </remarks>
        /// <param name="box">the box whose continuation this is</param>
        /// <param name="slot">
        /// the pagination slot layout believed it was filling — bookkeeping for
        /// <see cref="ClearContinuationShells"/> only; see <see cref="_continuationShells"/> for why
        /// membership is never decided from it.
        /// </param>
        /// <param name="rect">the box's border box in that fragmentainer, in document space</param>
        internal void RecordContinuationShell(CssBox box, int slot, Rect rect)
        {
            if (!_continuationShells.TryGetValue(box, out var shells))
            {
                _continuationShells[box] = shells = [];
            }

            shells[slot] = rect;

            // A shell is content this box has in a fragmentainer it holds nothing else in, and it is
            // stated by the pass that fills that fragmentainer - which runs AFTER the slot before it was
            // emitted. So an observation made earlier cannot have accounted for it. Ancestors go too:
            // the walk only reaches this box by descending through them.
            box.DiscardEmittedNothing();
        }

        /// <summary>
        /// Discards what <paramref name="box"/> stated from <paramref name="fromSlot"/> on — or, with no
        /// slot, in every slot — because the pass about to run decides it again.
        /// </summary>
        /// <remarks>
        /// Both forms are needed, and they are <see cref="ClearCapturedInstances"/>' two forms for the
        /// same two reasons. A run continuing an earlier pass re-decides only the slots from the one it
        /// resumes in onward; the earlier ones were settled by the passes that filled them and are still
        /// true, which is what lets a row spanning three fragmentainers keep a shell in each. A run laid out
        /// afresh — three of the four reasons a table is laid out again — re-decides all of them.
        /// </remarks>
        internal void ClearContinuationShells(CssBox box, int? fromSlot = null)
        {
            if (fromSlot is not { } from)
            {
                if (_continuationShells.Remove(box)) box.DiscardEmittedNothing();
                return;
            }

            if (!_continuationShells.TryGetValue(box, out var shells)) return;

            var removedAny = false;

            foreach (var slot in new List<int>(shells.Keys))
            {
                if (slot >= from && shells.Remove(slot)) removedAny = true;
            }

            if (shells.Count == 0) _continuationShells.Remove(box);

            if (removedAny) box.DiscardEmittedNothing();
        }

        /// <summary>
        /// States that <paramref name="box"/> and everything under it draws <paramref name="shift"/> lower
        /// in fragmentainer <paramref name="slot"/> than its own geometry says, confined to
        /// <paramref name="band"/> — the strip that band leaves once the groups its table repeats have
        /// taken theirs.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <see href="https://www.w3.org/TR/css-break-3/#possible-breaks">css-break-3 §4.3</see>'s "fragment
        /// the contents of monolithic elements by slicing the element's graphical representation", made
        /// answerable per band. Content taller than a band is drawn once, from one
        /// <see cref="CssBox.Location"/>, and each fragmentainer shows the strip of it that falls
        /// in that band — which is why a 620pt block already slices correctly across three pages with no
        /// machinery at all. What it cannot do unaided is <i>resume below</i> a repeated
        /// <c>&lt;thead&gt;</c>, because that means the strips are no longer contiguous in document space.
        /// A displacement is exactly that discontinuity: the box keeps its size, and each band draws it
        /// from a different origin so the strips still meet edge to edge.
        /// </para>
        /// <para>
        /// <b>It applies to the subtree, not to the box.</b> The run being sliced is a row's whole content —
        /// the cell's border and tint as much as the block inside it — and all of it has to move together
        /// or the strips disagree. <c>BuildDraft</c> therefore carries the displacement down its recursion
        /// rather than looking it up per box.
        /// </para>
        /// <para>
        /// <b>The band is not decoration.</b> A displaced box's rectangle still covers its whole height, so
        /// on any band but the first it reaches up into the room the repeated header is drawn in. Without
        /// the confinement the strip the earlier band already showed is drawn a second time, underneath the
        /// header — every word still claimed by exactly one fragmentainer, which is the class of defect the
        /// per-word census cannot see.
        /// </para>
        /// </remarks>
        /// <param name="box">the root of the run being sliced</param>
        /// <param name="slot">the fragmentainer this displacement applies to</param>
        /// <param name="shift">how far lower the box draws there</param>
        /// <param name="band">the content band the fragment is confined to, in document space</param>
        internal void RecordFragmentDisplacement(CssBox box, int slot, double shift, Rect band)
        {
            if (!_displacements.TryGetValue(box, out var bySlot))
            {
                _displacements[box] = bySlot = [];
            }

            bySlot[slot] = (box, shift, band);

            // A displacement moves where a whole subtree DRAWS without writing to any box in it, so it
            // is the one change no per-box write hook can catch - every descendant's observation has to
            // go with it.
            box.DiscardEmittedNothingIncludingDescendants();
        }

        /// <summary>
        /// Discards what <paramref name="box"/> stated from <paramref name="fromSlot"/> on — or, with no
        /// slot, in every slot — for the same two reasons as <see cref="ClearContinuationShells"/>.
        /// </summary>
        internal void ClearFragmentDisplacements(CssBox box, int? fromSlot = null)
        {
            if (fromSlot is not { } from)
            {
                if (_displacements.Remove(box)) box.DiscardEmittedNothingIncludingDescendants();
                return;
            }

            if (!_displacements.TryGetValue(box, out var bySlot)) return;

            var removedAny = false;

            foreach (var slot in new List<int>(bySlot.Keys))
            {
                if (slot >= from && bySlot.Remove(slot)) removedAny = true;
            }

            if (bySlot.Count == 0) _displacements.Remove(box);

            if (removedAny) box.DiscardEmittedNothingIncludingDescendants();
        }

        /// <summary>
        /// States that <paramref name="box"/>'s border box spans <paramref name="x"/> to
        /// <paramref name="x"/> + <paramref name="width"/> along the inline axis in fragmentainer
        /// <paramref name="slot"/>, whatever its live geometry says -
        /// <see href="https://www.w3.org/TR/css-break-3/#varying-size-boxes">css-break-3 §5.1</see>'s "each
        /// fragment recalculates sizes and positions using its own fragmentainer's size", for a box whose
        /// engine sized it once and whose single <see cref="CssBox.Location"/>/<see cref="CssBox.Size"/>
        /// therefore describe only the fragmentainer that placed it.
        /// </summary>
        /// <remarks>
        /// Layout <i>states</i> this rather than the emitter deriving it (contrast
        /// <c>ComputeInlineExtentDelta</c>, which reproduces <c>GetBoxWidth</c>'s formula for an ordinary
        /// block) because a flex container's or item's frame is the product of its engine's whole sizing
        /// algorithm, which nothing outside that engine can re-run. Only ever consulted for a box that is
        /// already frozen in the slot - it resizes a fragment, it never creates one.
        /// </remarks>
        internal void RecordInlineFrame(CssBox box, int slot, double x, double width)
        {
            if (!_inlineFrames.TryGetValue(box, out var bySlot))
            {
                _inlineFrames[box] = bySlot = [];
            }

            bySlot[slot] = (x, width);

            // The frame changes where the box draws in a fragmentainer whose observation may already have
            // been made against the old one.
            box.DiscardEmittedNothing();
        }

        /// <summary>
        /// Discards the frames <paramref name="box"/> stated from <paramref name="fromSlot"/> on - or, with
        /// no slot, in every slot - because the pass about to run decides them again. Same two forms, for
        /// the same two reasons, as <see cref="ClearContinuationShells"/>.
        /// </summary>
        internal void ClearInlineFrames(CssBox box, int? fromSlot = null)
        {
            if (fromSlot is not { } from)
            {
                if (_inlineFrames.Remove(box)) box.DiscardEmittedNothing();
                return;
            }

            if (!_inlineFrames.TryGetValue(box, out var bySlot)) return;

            var removedAny = false;

            foreach (var slot in new List<int>(bySlot.Keys))
            {
                if (slot >= from && bySlot.Remove(slot)) removedAny = true;
            }

            if (bySlot.Count == 0) _inlineFrames.Remove(box);

            if (removedAny) box.DiscardEmittedNothing();
        }

        /// <summary>Discards the frame stated for <paramref name="box"/> in exactly <paramref name="slot"/>.</summary>
        internal void ClearInlineFrame(CssBox box, int slot)
        {
            if (!_inlineFrames.TryGetValue(box, out var bySlot) || !bySlot.Remove(slot)) return;

            if (bySlot.Count == 0) _inlineFrames.Remove(box);

            box.DiscardEmittedNothing();
        }

        /// <summary>
        /// Discards every frame stated for <paramref name="box"/> or anything under it - what a container
        /// being laid out afresh decides again for its whole subtree.
        /// </summary>
        internal void ClearInlineFramesUnder(CssBox box)
        {
            if (_inlineFrames.Count == 0) return;

            ClearInlineFrames(box);

            foreach (var child in box.Boxes)
                ClearInlineFramesUnder(child);
        }

        /// <summary>What <paramref name="box"/>'s frame was stated to be in <paramref name="slot"/>, if anything.</summary>
        internal (double X, double Width)? InlineFrameIn(CssBox box, int slot) =>
            _inlineFrames.TryGetValue(box, out var bySlot) && bySlot.TryGetValue(slot, out var stated)
                ? stated
                : null;

        /// <summary>
        /// What <paramref name="box"/> is displaced by in <paramref name="slot"/>, or null where it states
        /// nothing there.
        /// </summary>
        private (CssBox Root, double Shift, Rect Band)? DisplacementIn(CssBox box, int slot) =>
            _displacements.TryGetValue(box, out var bySlot) && bySlot.TryGetValue(slot, out var stated)
                ? stated
                : null;

        /// <summary>
        /// Freezes every slot the pass that has just ended filled, inclusive of both bounds.
        /// </summary>
        /// <param name="fromSlot">the slot the pass started filling</param>
        /// <param name="throughSlot">
        /// the last slot it reached — one below where the next pass resumes, or, for the final pass, the
        /// highest band any of the document's geometry touches. Both are questions only the driver can
        /// answer: a box placed far down the document, or a monolithic subtree covering several bands, means
        /// the next pass's slot is not <c>fromSlot + 1</c>.
        /// </param>
        /// <param name="incoming">the resumption record this pass was entered with, or null</param>
        /// <param name="outgoing">the record it stopped at, or null when the document finished</param>
        internal void EmitPass(int fromSlot, int throughSlot, BreakToken? incoming, BreakToken? outgoing)
        {
            for (var slot = fromSlot; slot <= throughSlot && slot < MaxSlots; slot++)
            {
                // A box in the incoming chain continued from before every slot this pass produced, and one in
                // the outgoing chain continues past every one of them - the pass is the unit either record
                // speaks about, so the whole range is marked rather than just its ends.
                RecordChain(incoming, slot, _continuedFrom);
                RecordChain(outgoing, slot, _continuesInto);
            }

            // Whether this pass's own range reaches past everything emitted before it started - checked once,
            // up front: false for a redo of an already-frozen range (the driver's no-progress backstop
            // re-emitting a failed pass's slots, or InvalidateFrom reopening one), the same case the
            // original single-slot check excluded, so a redo still writes no new observations.
            var reachesPastEverythingSoFar = throughSlot >= _lastEmittedSlot;

            // See _currentPassIsFinal's own remarks. Reset in `finally` rather than left true past this
            // call's own return: CatchUpStaleSlotsBehind and Finish's replay both call BuildDraft too, and
            // neither may benefit from a flag this call alone earned.
            _currentPassIsFinal = outgoing is null;
            _currentPassFromSlot = fromSlot;

            try
            {
                // Ascending, same as ever: _frozen (and so ShellIn's rowspan-continuation gate, and every
                // other reader of it) has to see this range's own earlier slots freeze before its later ones do
                // - a spanning cell's second fragment is recognized as a continuation only once the cell already
                // holds a real one from an earlier slot, which processing this range top-down would get
                // backwards. Every slot's own finding is only a candidate (RecordEmptyObservations) until either
                // CommitGeometricallySettledObservations proves it geometrically (as soon as that becomes
                // possible, below) or CommitRemainingObservations decides, once the whole range is walked,
                // whether whatever is left may become a mark at all - see _emptySincePass's own remarks for why
                // even a frozen box's "empty here" cannot be trusted from state alone (a keep-with-next precheck
                // gap can show nothing for one slot and real content again for a later one in the very same
                // pass) the way a settled box's own geometry can be.
                for (var slot = fromSlot; slot <= throughSlot && slot < MaxSlots; slot++)
                {
                    EmitSlot(slot, mayWrite: true, mayVerify: true,
                        site: $"EmitPass(fromSlot={fromSlot}, throughSlot={throughSlot})");
                    CommitGeometricallySettledObservations(slot);
                }
            }
            finally
            {
                _currentPassIsFinal = false;
                _currentPassFromSlot = null;
            }

            CommitRemainingObservations(reachesPastEverythingSoFar, container.PageBottomOf(throughSlot));
        }

        /// <summary>
        /// Emits any slot a directional forced break reserved as deliberately blank that lies past every
        /// slot the passes reached — the trailing <c>break-after</c> case, which is settled only once the
        /// final document height is known and so cannot be stated by a pass.
        /// </summary>
        /// <remarks>
        /// Stays conservative (<c>mayWrite: false</c>): these slots are categorically past everywhere any
        /// real content was ever bounded to reach, which would make writing here safe by a different
        /// argument than <see cref="Finish"/>'s (ordering-based, and found not to pay off there anyway —
        /// see its own remarks) — but that boundary isn't backed by an invariant anywhere today, and this
        /// pass only ever covers 0-1 slots per document (a directional break's own reserved page), so the
        /// payoff doesn't justify the verification burden. Revisit only if that changes.
        /// </remarks>
        internal void EmitReservedBlankSlots()
        {
            if (container.MaxReservedBlankSlot is not { } reserved) return;

            for (var slot = _lastEmittedSlot + 1; slot <= reserved && slot < MaxSlots; slot++)
            {
                // Runs once every pass is over, so a subtree observed empty here could never be
                // un-observed by a later layout - nothing may be concluded from it.
                EmitSlot(slot, mayWrite: false, site: "EmitReservedBlankSlots");
            }

            CommitRemainingObservations(commit: false);
        }

        /// <summary>
        /// Whether any frozen fragmentainer holds a fragment for <paramref name="box"/> — asked before the
        /// slot a relocation would invalidate is worked out at all, since a box no frozen fragmentainer holds
        /// has nothing to un-freeze. That is the whole reason ordinary forward layout, where every box is
        /// placed for the first time, never re-emits anything.
        /// </summary>
        internal bool HoldsFragmentsFor(CssBox box) => _frozen.Contains(box);

        /// <summary>
        /// Drops every frozen slot from <paramref name="fromSlot"/> on (through <paramref name="throughSlot"/>
        /// when one is given), so it is emitted again once layout has settled.
        /// </summary>
        /// <remarks>
        /// The one thing per-pass emission cannot assume away: §4.3's retroactive movers are bounded within
        /// the pass that <i>discovers</i> them, but a box only reaches its epilogue on the pass that
        /// <i>completes</i> it - which for a box spanning several fragmentainers is a later pass than the one
        /// that placed it. So <c>break-inside: avoid</c> can relocate a box out of a fragmentainer already
        /// frozen, and the frozen copy would keep painting it there. Rather than forbid that, the driver
        /// un-freezes what moved (<see href="https://github.com/jhaygood86/PeachPDF/issues/355">#355</see>
        /// is the same property arrived at from the other direction). A pass never invalidates the slot it is
        /// itself filling or anything after it, since those are not frozen yet, so ordinary forward layout
        /// never re-emits anything.
        /// </remarks>
        /// <param name="fromSlot">the first slot to re-open</param>
        /// <param name="relocatedBox">the box whose geometry changed there</param>
        /// <param name="throughSlot">
        /// the last slot to re-open, when the change is confined to known slots rather than moving
        /// everything after it. <c>null</c> re-opens every emitted slot from <paramref name="fromSlot"/> on.
        /// </param>
        internal void InvalidateFrom(int fromSlot, CssBox relocatedBox, int? throughSlot = null)
        {
            // Deliberately after the early return, not before it: this method is reached on every
            // block-axis reposition of a box that holds fragments, which during a pass is constant, and
            // only the calls that actually re-open a frozen fragmentainer mean anything has been
            // superseded. Bumping on the rest retired every observation as fast as they were made.
            if (fromSlot > _lastEmittedSlot) return;

            // Every "emitted nothing here" observation naming a slot at or after fromSlot, IN THE SAME
            // SCOPE AS relocatedBox, is void from here on: re-opening a frozen fragmentainer means the
            // driver is about to lay content out again over ground at and after fromSlot, so only an
            // observation about that ground - not the whole document - could describe a layout that no
            // longer exists. Scoped to relocatedBox's own top-level section (see ScopeOwnerOf) rather
            // than recorded globally: a relocation only ever needs to retire marks on its own ancestor
            // chain (every box a mover actually touches fires its own reposition and discards its own
            // marks immediately, see CssBox.DiscardEmittedNothing), so retiring marks document-wide here
            // was always broader than correctness required. See InvalidationHistory for why a
            // suffix-minimum over one scope's own reopenings answers this without enumerating boxes.
            HistoryFor(ScopeOwnerOf(relocatedBox)).Record(fromSlot);

            var lastSlot = Math.Min(_lastEmittedSlot, throughSlot ?? _lastEmittedSlot);
            for (var slot = fromSlot; slot <= lastSlot; slot++)
            {
#if DEBUG
                // Release this slot's claims the moment it is un-frozen, not only when (and if) something
                // later rebuilds it: a stale slot that is never rebuilt before Finish() reads _emitted
                // must not go on "owning" words some other slot's own later freeze legitimately claims -
                // that gap is exactly issue #1047's own suspected shape (a relocation's un-freeze losing a
                // race with the freeze that supersedes it).
                if (container.VerifyWordClaims && _emitted.TryGetValue(slot, out var removed))
                {
                    ReleaseWordClaims(slot, removed.Root);
                }
#endif

                if (_emitted.Remove(slot)) _stale.Add(slot);
            }
        }

        /// <summary>What the emitter has frozen, to put back (see <see cref="RestoreFrozen"/>).</summary>
        private sealed class FrozenSlotsState
        {
            internal required SortedDictionary<int, (Slot Slot, Draft Root, bool HasPrintableContent)> Emitted { get; init; }

            internal required int LastEmittedSlot { get; init; }

            internal required HashSet<CssBox> Frozen { get; init; }
        }

        /// <summary>
        /// Moves the layout frontier back to <paramref name="slot"/>: the passes laid out from there on are the first to reach those slots again, so what they find empty is a finding
        /// about a layout that is done with them, as it was the first time (a redo of frozen ground draws no such conclusion).
        /// </summary>
        internal void RewindFrontierTo(int slot) => _lastEmittedSlot = Math.Min(_lastEmittedSlot, slot - 1);

        /// <summary>The slots that are frozen now.</summary>
        internal object SnapshotFrozen() => new FrozenSlotsState { Emitted = new(_emitted), LastEmittedSlot = _lastEmittedSlot, Frozen = new HashSet<CssBox>(_frozen, ReferenceEqualityComparer.Instance) };

        /// <summary>
        /// Gives the slots from <paramref name="fromSlot"/> on back as <paramref name="frozen"/> had them, and takes them out of what is to be emitted again: they were frozen from a layout
        /// that is the layout now, so there is nothing to replay for them.
        /// </summary>
        internal void RestoreFrozen(object frozen, int fromSlot)
        {
            var snapshot = (FrozenSlotsState)frozen;
            foreach (var (slot, entry) in snapshot.Emitted)
            {
                if (slot < fromSlot) continue;

                _emitted[slot] = entry;
                _stale.Remove(slot);
            }

            _lastEmittedSlot = Math.Max(_lastEmittedSlot, snapshot.LastEmittedSlot);
            _frozen.UnionWith(snapshot.Frozen);
        }

        /// <summary>
        /// Takes the boxes whose fragments are all in the slots from <paramref name="fromSlot"/> on out of what is frozen, before those slots are laid out again: they are about to be placed
        /// for the first time as far as the emitter is concerned, which is what a box that was never frozen is, and a box that still counts as frozen has every move it makes taken
        /// for a relocation of what is already emitted (and the slots before it opened again).
        /// </summary>
        internal void ForgetFrozenFrom(int fromSlot)
        {
            var keep = new HashSet<CssBox>(ReferenceEqualityComparer.Instance);
            foreach (var (slot, entry) in _emitted)
            {
                if (slot < fromSlot) Collect(entry.Root, keep);
            }

            _frozen.IntersectWith(keep);

            static void Collect(Draft draft, HashSet<CssBox> into)
            {
                into.Add(draft.Box);
                foreach (var child in draft.Children)
                    Collect(child, into);
            }
        }

        /// <summary>Forgets that the slots from <paramref name="fromSlot"/> on are to be emitted again: a layout that stops short does not describe them, and they are not read.</summary>
        internal void DropStaleFrom(int fromSlot) => _stale.RemoveWhere(slot => slot >= fromSlot);

        /// <summary>
        /// Re-freezes every stale slot behind <paramref name="slot"/> right now, instead of leaving it for
        /// <see cref="Finish"/>'s own replay to rediscover once the whole document is done.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <see cref="InvalidateFrom"/> is reached from several places that reopen exactly one already-frozen
        /// slot without ever moving the driver's own resumption point back to it — a pure block-axis
        /// translation (<c>CssBox</c>'s <c>Location</c> setter, via <c>OnBlockAxisRelocated</c>), a multi-
        /// column refill, a rectangle reset — none of them a pass re-entry, so none of them has a token to
        /// hand the driver for a slot it is not about to resume into. Left alone, such a slot sits in
        /// <see cref="_stale"/> until <see cref="Finish"/>, whose own replay is a full, unpruned walk from the
        /// document root for every one of them (~145,000 <c>BuildDraft</c> calls apiece on the css4.pub
        /// Icelandic Dictionary) precisely because writing a new pruning mark mid-replay cannot tell "this
        /// box's content is behind us for good" apart from "behind us only until the next stale slot in this
        /// same batch" — see <see cref="Finish"/>'s own remarks. Called here, one slot behind the pass the
        /// driver is *about* to run, that ambiguity does not exist: everything at or after <paramref name="slot"/>
        /// has not been touched by this layout yet, so nothing still to come can retroactively give a lower,
        /// already-stale slot more content. That is the same fact <see cref="EmitPass"/>'s own <c>frontier</c>
        /// argument rests on for an ordinary forward slot; a slot caught up here just reaches that state on a
        /// later call than the one that first opened it, rather than the one right after.
        /// </para>
        /// <para>
        /// Plain <see cref="EmitSlot"/>, not <see cref="EmitPass"/>: there is no meaningful incoming/outgoing
        /// resumption record to hand a slot nothing here re-enters as a pass, and none is needed —
        /// <see cref="Finish"/>'s own replay re-freezes every stale slot the identical way, without one, and
        /// no test has ever depended on continuation bookkeeping <see cref="Finish"/> itself never
        /// re-establishes for a slot it heals.
        /// </para>
        /// </remarks>
        internal void CatchUpStaleSlotsBehind(int slot)
        {
            if (_stale.Count == 0) return;

            foreach (var stale in new List<int>(_stale))
            {
                if (stale < slot)
                {
                    // Committed per stale slot, not once over the whole scattered set: unlike EmitPass's
                    // own contiguous range, _stale can (and here does) skip slots in between that this
                    // call never re-walks, so an earlier stale slot has no guarantee that everything above
                    // it - within this specific call - has already been confirmed.
                    container.RecordCatchUpSlotEmit();
                    EmitSlot(stale, mayWrite: true, site: $"CatchUpStaleSlotsBehind(slot={slot})");

                    // Always false, never stale >= _lastEmittedSlot: that comparison assumes nothing has
                    // been laid out past _lastEmittedSlot yet, which is exactly what a §4.3 mover
                    // relocating a box forward (break-inside:avoid's own self-relocation retry among
                    // them) violates - the box's live geometry can already sit at a slot this walk has
                    // not reached, while _lastEmittedSlot still names an earlier one. A box only frozen
                    // at the stale slot being rebuilt (its one prior fragment now superseded) reads as
                    // "already produced a fragment, found nothing here, so done for good" and gets marked
                    // empty from here on - permanently hiding the fragment its relocated position is
                    // about to produce at the higher slot. Finish()'s own replay over this identical kind
                    // of scattered batch reasons through the same hazard and also never writes; this path
                    // exists only to rebuild eagerly rather than leave it for that replay to rediscover
                    // (see this method's own remarks), not to draw conclusions Finish() itself declines to
                    // draw.
                    CommitRemainingObservations(commit: false);
                }
            }
        }

        /// <summary>
        /// Materializes the immutable tree. Returns an empty tree when there is nothing to paginate.
        /// </summary>
        internal FragmentTree Finish()
        {
            if (container.Root is null || container.ActualSize.Height <= 0)
                return new FragmentTree([]);

            // Slots a later pass's mover disturbed, emitted again now that layout has settled.
            //
            // Never writes, and the reason is the sharp one: a mark recorded while processing slot S
            // only ever suppresses a FUTURE query at a slot >= S (CssBox.EmittedNothingAtOrBefore), so
            // within a single sweep over this batch, only a mark written EARLY (at a low slot) could
            // help a query LATER in the same sweep (at a higher slot) - the natural direction is
            // ascending, not descending. But ascending order is exactly what makes writing unsafe here:
            // the lowest stale slot would run before the higher slots holding its own subtree's real
            // content have been walked at all, so a box could be wrongly marked "empty from here on" when
            // its actual content is still ahead, undiscovered, in the same batch. (Reordering to
            // descending order removes that specific risk but was tried and measured to help nothing in
            // return: marks written late in a descending sweep are only usable by slots lower than where
            // they were made, and there is nothing left to visit below them by construction - see
            // .claude/recent-fixes/ for the measurement.) Reading an existing, already-validated
            // observation remains safe and unrestricted here regardless - see
            // FragmentEmitter._forcingUnprunedReferenceWalk.
            foreach (var slot in new List<int>(_stale))
            {
                EmitSlot(slot, mayWrite: false, site: "Finish replay");
            }

            CommitRemainingObservations(commit: false);

            if (_emitted.Count == 0) return new FragmentTree([]);

            // A box's span is the slots it was emitted in, which is only complete now. Recomputed from the
            // drafts rather than accumulated as they were built, so re-emitting a slot cannot leave a span
            // describing a fragment that no longer exists.
            _spans.Clear();
            _rectangles.Clear();
            _boxFragments.Clear();
            _cacheEpoch++;
            foreach (var (_, root, _) in _emitted.Values)
            {
                RecordSpansAndRectangles(root);
            }

            var fragmentainers = new List<FragmentainerFragment>(_emitted.Count);
            FragmentainerFragment? firstCandidate = null;

            foreach (var (slot, root, hasPrintableContent) in _emitted.Values)
            {
                var fragmentainer = new FragmentainerFragment(
                    new Rect(
                        container.MarginLeft,
                        container.MarginTop,
                        container.PageSize.Width + container.MarginRight,
                        slot.Geometry.BandHeight),
                    slot.Index,
                    slot.Geometry,
                    slot.LocalOriginY,
                    Materialize(root),
                    MarginBoxes: []);

                firstCandidate ??= fragmentainer;

                // A slot a directional forced break deliberately stepped over is a real page that simply
                // has no content on it (css-break-3 §3.1's "one or two page breaks"), so it is
                // materialized even though CSS Paged Media Level 3 §3.2 would otherwise decline to build
                // a content-empty fragmentainer. It is an ordinary page in every other respect: it takes
                // its @page context's canvas background and margin boxes, and it counts toward
                // counter(page)/counter(pages).
                if (hasPrintableContent || container.IsReservedBlankSlot(slot.Index))
                    fragmentainers.Add(fragmentainer);
            }

            // Never emit a 0-page document for content that genuinely laid out to a non-zero height:
            // if nothing at all qualified as printable (e.g. every box is a whole-page canvas
            // background, or the printable-content rule is simply too conservative for some edge
            // case), fall back to the first candidate rather than producing nothing at all.
            if (fragmentainers.Count == 0 && firstCandidate is not null)
                fragmentainers.Add(firstCandidate);

            return new FragmentTree(fragmentainers);
        }

        /// <summary>
        /// Collects, across every emitted slot, the facts about a box that no single slot can see: the span of
        /// fragmentainers it appears in, and the whole set of decoration rectangles its §6.2 unbroken box is
        /// the sum of.
        /// </summary>
        /// <remarks>
        /// The rectangle set is the emitter's <i>own record</i> rather than a re-read of
        /// <c>CssBox.Rectangles</c>, and that is load-bearing twice over: a box laid out again at a new
        /// position has its rectangles reset, and the multi-column engine discards a virtual pass's
        /// rectangles wholesale — so a line box a frozen slot recorded need not still be in the live
        /// dictionary at all.
        /// </remarks>
        private void RecordSpansAndRectangles(Draft draft)
        {
            _spans[draft.Key] = _spans.TryGetValue(draft.Key, out var span)
                ? (Math.Min(span.First, draft.Slot.Index), Math.Max(span.Last, draft.Slot.Index))
                : (draft.Slot.Index, draft.Slot.Index);

            var boxKey = (draft.Key.Box, draft.Key.RepeatingGroupInstance);
            var position = (draft.Slot.Index, draft.Key.Instance);

            ref var record = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_boxFragments, boxKey, out var seen);
            if (!seen)
            {
                record.First = record.Last = position;
                record.Only = draft;
            }
            else
            {
                if (IsBefore(position, record.First)) record.First = position;
                if (IsBefore(record.Last, position)) record.Last = position;

                // Slot order is the walk's own (_emitted is sorted), and a slot's nested fragmentainers yield
                // their children in fill order, so appending here is already fill order.
                (record.All ??= [record.Only]).Add(draft);
            }

            foreach (var (line, rect) in draft.Lines)
            {
                if (!_rectangles.TryGetValue(draft.Key, out var rectangles))
                {
                    _rectangles[draft.Key] = rectangles = [];
                }

                rectangles[line] = rect;
            }

            foreach (var child in draft.Children)
            {
                RecordSpansAndRectangles(child);
            }
        }

        /// <summary>The words of floats drawn from live geometry during the walk of the slot in progress: each is drawn once.</summary>
        private readonly HashSet<(CssBox Box, int Word)> _liveFloatWordsThisWalk = [];

        /// <summary>The rowspan cells whose content was already built in this walk: the owning row and every spacing box
        /// that stands in for the cell reach it, but its content has one position, so it is drawn once.</summary>
        private readonly HashSet<FragmentKey> _rowSpanningCellsThisWalk = [];

        /// <summary>The rows each rowspan cell spans, in order, and the index of each among them. Kept for the emitter's lifetime: which rows a cell spans is the box tree's structure, which layout does
        /// not change.</summary>
        private readonly Dictionary<CssBox, SpannedRows> _rowSpanningCellRows = new(ReferenceEqualityComparer.Instance);

        /// <summary>Which of the rows each rowspan cell met in this walk spans are sliced across this slot's band (their
        /// indices, in order; empty where none is).</summary>
        private readonly Dictionary<CssBox, int[]> _rowSpanningCellSlicedThisWalk = new(ReferenceEqualityComparer.Instance);

        /// <summary>The rows a <c>rowspan</c> cell spans, and the index of each among them.</summary>
        private sealed class SpannedRows(CssBox[] rows, Dictionary<CssBox, int> indexOf)
        {
            public CssBox[] Rows { get; } = rows;

            public Dictionary<CssBox, int> IndexOf { get; } = indexOf;
        }

        /// <summary>The rowspan cell whose decoration alone is being built: its content is not walked.</summary>
        private CssBox? _decorationOnly;

        /// <summary>
        /// The parts built in this walk of rowspan cells built in parts whose own row is sliced here, by the row group whose
        /// rows they span: each cell's decoration strips join that group's children before the first row of its span, and
        /// its content after every row, so the content paints over every strip.
        /// </summary>
        private readonly Dictionary<CssBox, List<(SpannedRows Spanned, List<Draft> Decoration, Draft? Content)>> _rowSpanningCellPartsThisWalk =
            new(ReferenceEqualityComparer.Instance);

        /// <summary>Places the <paramref name="parts"/> <see cref="_rowSpanningCellPartsThisWalk"/> holds for a row group among its <paramref name="children"/>.</summary>
        private static void PlaceRowSpanningCellParts(List<(SpannedRows Spanned, List<Draft> Decoration, Draft? Content)> parts, List<Draft> children)
        {
            var rows = children.Count;

            foreach (var (spanned, decoration, _) in parts)
            {
                var at = children.FindIndex(0, rows, child => spanned.IndexOf.ContainsKey(child.Box));
                if (at < 0) at = rows;
                children.InsertRange(at, decoration);
                rows += decoration.Count;
            }

            foreach (var (_, _, content) in parts)
            {
                if (content is not null) children.Add(content);
            }
        }

        private void ClearRowSpanningCellsThisWalk()
        {
            // Parts are queued only while their row group is being walked, which always ends by taking them.
            System.Diagnostics.Debug.Assert(_rowSpanningCellPartsThisWalk.Count == 0, "rowspan cell parts left unplaced by a walk");
            _rowSpanningCellPartsThisWalk.Clear();
            _rowSpanningCellsThisWalk.Clear();
            _rowSpanningCellSlicedThisWalk.Clear();
        }

        /// <summary>
        /// Builds what <paramref name="cell"/>, a <c>rowspan</c> cell reached through <paramref name="via"/> (its own row,
        /// or a <see cref="CssSpacingBox"/> standing in for it in a later row), shows in this slot, and adds it to
        /// <paramref name="children"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The cell is reached through its own row and through every placeholder in the rows it spans, and every visit
        /// reads the same geometry. Where no row of its span is sliced across this slot's band, every visit would draw the
        /// cell at the same place, so the first is kept and the rest are not built (#1834).
        /// </para>
        /// <para>
        /// Under a repeated <c>&lt;thead&gt;</c> or <c>&lt;tfoot&gt;</c>, <c>CssLayoutEngineTable</c> slices a row taller
        /// than a page across the bands, shifting each strip below the repeated group and confining it to its band
        /// (<see cref="RecordFragmentDisplacement"/>); the rows after it are placed below the groups already. A single copy
        /// of the cell then has no one place: through a sliced row it is shifted and cut to that row's band, and through
        /// any other row it is drawn where its own geometry says, from the top of the page, across the repeated group and
        /// the bands of the sliced rows. So on such a slot the cell is split:
        /// </para>
        /// <list type="bullet">
        /// <item>its content (words and child boxes) is built once, in its own row's coordinates (that row's displacement
        /// on this slot, if any), without decoration: the cell's text belongs to its own row, and shifting it by a later
        /// row's displacement draws it a second time, under the repeated header;</item>
        /// <item>its decoration (background and borders) is built without content, once for each sliced row, confined to
        /// that row's band, and once for each run of rows between them, confined to their extent (from the cell's top for
        /// the row it starts in, to the cell's bottom for the row ending the span), so the strips meet without overlapping
        /// and never reach under a repeated group. The lowest reaches the foot of what the cell covers on this page.</item>
        /// </list>
        /// <para>
        /// The first visit builds every part, whichever row it comes through, and the parts never go into a placeholder's
        /// row, so a pruned walk, which may skip rows a full walk reaches first, builds the same tree. Each part is decided
        /// before it is built, so a cell spanning thousands of rows costs a strip per sliced row on the slot, not one per row.
        /// </para>
        /// </remarks>
        private void AddRowSpanningCell(
            CssBox cell, CssBox via, BoxGeometrySnapshot? snapshot, Slot slot, CapturedInstance? capture, int instance,
            ref bool hasPrintableContent, ref bool subtreePrunable,
            (CssBox Root, double Shift, Rect Band)? displacement, (double Dx, double Dy) fixedOffset,
            List<Draft> children)
        {
            var key = new FragmentKey(cell, instance, capture?.Self,
                capture is { DetachedSourceRoot: not null } ? capture.Value.Self : null);

            // Asked first: a cell spanning thousands of rows is visited once per row, and only the first visit builds.
            if (_rowSpanningCellsThisWalk.Contains(key)) return;

            var spanned = RowsSpannedBy(cell);
            var sliced = SlicedIn(cell, spanned, slot);

            // Building in parts moves the content out from under the cell's own row (see below), so a row whose effects
            // reach its cells - opacity, a transform, a filter, a blend, a relative offset - keeps the cell whole beneath it.
            if (sliced.Length == 0 || cell.ParentBox is not { } ownRowBox || KeepsItsCellsWhole(ownRowBox))
            {
                if (BuildDraft(cell, snapshot, slot, capture, instance, ref hasPrintableContent, ref subtreePrunable,
                        displacement, fixedOffset) is { } whole)
                {
                    _rowSpanningCellsThisWalk.Add(key);
                    children.Add(whole);
                }

                return;
            }

            // Every part is built by the first visit, whichever row it comes through, and none of them goes into a
            // placeholder's row: what the slot shows then never depends on which of the rows a pruned walk reached first.
            _rowSpanningCellsThisWalk.Add(key);

            List<Draft> decorations = [];
            var content = BuildContentOf(cell, via, snapshot, slot, capture, instance, ref hasPrintableContent,
                ref subtreePrunable, displacement, fixedOffset);

            var region = capture is null ? PageRegionOf(isFixed: false, slot) : capture.Value.Region;
            var rows = spanned.Rows;

            // Where the cell's box closed at the foot of an earlier page, layout states what it covers here as a
            // continuation shell, in this page's own coordinates: the strips are cut from that, unshifted, rather than
            // from the box, which ends above this page. On a page in the middle of the span it runs to the foot of the
            // band; on the page the span ends on, to the bottom of the row that ends it, in that row's own coordinates, so
            // where that row is itself sliced here, that bottom lies the row's shift above where the row is drawn. (Shifting
            // the foot of a middle page's band as well drew the cell under the repeated footer.)
            // With collapsed borders the table draws the cell's borders, from its own box, unshifted: so are its parts, or the fill
            // and the group's background beneath it run past the bottom border by the shift of the sliced row ending the span.
            var table = cell.ParentBox?.ParentBox?.ParentBox;
            var collapsed = table is { BorderCollapse.Value: BorderCollapseMode.Collapse };

            var shell = _frozen.Contains(cell) ? ShellIn(cell, region, shift: 0, band: null) : null;
            if (!collapsed && shell is { } stated && Math.Abs(stated.Bottom - rows[^1].ActualBottom) < 0.01
                && DisplacementIn(rows[^1], slot.Index) is { Shift: var endShift and not 0 })
            {
                shell = new Rect(stated.X, stated.Y, stated.Width, stated.Height + endShift);
            }

            // A sliced row has a strip in its own band; the rows between two sliced ones share one, so a cell spanning
            // thousands of rows costs a strip per sliced row here, not one per row.
            List<(CssBox Root, double Shift, Rect Band)> strips = [];
            var next = 0;
            foreach (var at in sliced)
            {
                if (at > next) AddStrip(next, at - 1, sliced: false);
                AddStrip(at, at, sliced: true);
                next = at + 1;
            }

            if (next < rows.Length) AddStrip(next, rows.Length - 1, sliced: false);

            // The lowest strip on a page the cell runs on past reaches the foot of the band the cell is stated to cover,
            // not only the foot of its rows: the row after them can start on the next page, and the rows end above the
            // foot, where the cell (and a row group's background beside it) still is. Measured as the group's background
            // showing below the cell's fill on the page before the last row of the span. Only to a foot on this page: on the
            // page the row ending the span starts on, the shell runs to that row's bottom pages later, through the repeated
            // footer, and the row's own band already reaches the foot.
            if (shell is { } covered && strips.Count > 0 && strips[^1].Band is var lowest
                && covered.Bottom > lowest.Bottom && covered.Bottom <= region.Bottom + 0.01)
                strips[^1] = strips[^1] with { Band = new Rect(lowest.X, lowest.Y, lowest.Width, covered.Bottom - lowest.Y) };

            // Nor below the repeated footer's top: the first slice of a row taller than what is left of a page is stated
            // down to the row's own bottom there, under the footer, where the strip was measured drawn over its label.
            // Nor below where the cell's bottom border is drawn on this page, which the band of a sliced row ending the span
            // can run on past: the shell's bottom, or with collapsed borders, which the table draws from the cell's own box,
            // the box's bottom. Measured as fill below the bottom border.
            var foot = RepeatedFooterTopIn(table, region);
            var border = shell?.Bottom
                ?? (collapsed ? cell.ActualBottom : null);
            if (border is { } bottom && bottom > region.Top && bottom <= region.Bottom + 0.01)
                foot = Math.Min(foot ?? double.MaxValue, bottom);

            if (foot is { } footerTop)
            {
                for (var i = strips.Count - 1; i >= 0; i--)
                {
                    var band = strips[i].Band;
                    if (band.Bottom <= footerTop) break;
                    if (band.Top >= footerTop) strips.RemoveAt(i);
                    else strips[i] = strips[i] with { Band = new Rect(band.X, band.Y, band.Width, footerTop - band.Y) };
                }
            }

            SnapSharedEdges(strips, slot);

            _decorationOnly = cell;
            Draft? ownRowsStrip = null;

            try
            {
                foreach (var strip in strips)
                {
                    if (BuildDraft(cell, snapshot, slot, capture, instance, ref hasPrintableContent, ref subtreePrunable,
                            strip, fixedOffset) is { } decoration)
                    {
                        decoration.DropContent();
                        if (shell is not null) decoration.ShellRect = shell;
                        decorations.Add(decoration);
                        if (ReferenceEquals(strip.Root, cell.ParentBox)) ownRowsStrip = decoration;
                    }
                }
            }
            finally
            {
                _decorationOnly = null;
            }

            if (content is null && decorations.Count == 0) return;

            // The row this visit came through holds none of what it built, so it must not be taken for a row with nothing
            // here: a later walk would skip it, and the cell would be built through another row or not at all. Measured by
            // the pruning check, which found the cell's own row skipped on the page after one where its content had gone
            // to the group.
            subtreePrunable = false;

            // The decoration is the cell's own background and borders, which paint beneath its content, so every strip goes
            // before the content: measured as the cell's own fill drawn over its text when a later row's strip followed it.
            // Reached through its own row, unsliced here, the parts stay where the whole cell would be, in that row.
            if ((ReferenceEquals(via, cell.ParentBox) && displacement is null) || cell.ParentBox?.ParentBox is not { } group)
            {
                children.AddRange(decorations);
                if (content is not null) children.Add(content);
                return;
            }

            // Otherwise that row is sliced to a band here, which would cut every other part away, or not reached at all.
            // The strips go before the first row of the span its group holds here, and the content after all of its rows.
            // They leave the cell's row for its group, which is the same paint wherever the row has no effect of its own
            // (KeepsItsCellsWhole); tagged, the painter re-enters the row's element for them. But reached through its own
            // row, the strip in that row's band stays in it, where the cell is among the row's cells: it is confined to that
            // band either way, and tagged, it is what opens the cell's element, so the row's cells keep their source order.
            // Measured as the cell's element after the cell beside it, where its content holds an element of its own.
            if (ReferenceEquals(via, cell.ParentBox) && ownRowsStrip is not null)
            {
                decorations.Remove(ownRowsStrip);
                children.Add(ownRowsStrip);
            }

            if (!_rowSpanningCellPartsThisWalk.TryGetValue(group, out var pending))
                _rowSpanningCellPartsThisWalk[group] = pending = [];
            pending.Add((spanned, decorations, content));

            void AddStrip(int first, int last, bool sliced)
            {
                (CssBox Root, double Shift, Rect Band)? strip = sliced && DisplacementIn(rows[first], slot.Index) is { } slice
                    ? shell is null && !collapsed ? slice : (rows[first], 0d, slice.Band)
                    : StripOf(cell, rows, first, last, region.Top) is { } extent ? (rows[first], 0d, extent) : null;

                if (strip is { Band: var band } && band.Bottom > region.Top && band.Top < region.Bottom)
                    strips.Add(strip.Value);
            }
        }

        /// <summary>
        /// The content of <paramref name="cell"/> (its words and child boxes) without its decoration, in its own row's
        /// coordinates: that row's displacement on this slot, or none.
        /// </summary>
        private Draft? BuildContentOf(
            CssBox cell, CssBox via, BoxGeometrySnapshot? snapshot, Slot slot, CapturedInstance? capture, int instance,
            ref bool hasPrintableContent, ref bool subtreePrunable,
            (CssBox Root, double Shift, Rect Band)? displacement, (double Dx, double Dy) fixedOffset)
        {
            var own = ReferenceEquals(via, cell.ParentBox) ? displacement : DisplacementIn(cell.ParentBox!, slot.Index);

            var content = BuildDraft(cell, snapshot, slot, capture, instance, ref hasPrintableContent, ref subtreePrunable,
                own, fixedOffset);
            content?.DropDecoration();
            return content;
        }

        /// <summary>
        /// Moves each edge two consecutive <paramref name="strips"/> of a cell share on this page to the nearest CSS pixel.
        /// </summary>
        /// <remarks>
        /// Two strips meet where a row starts, which can fall halfway across a pixel. Each then paints its half of that pixel,
        /// and a translucent fill composited twice there shows as a darker line (measured in collapsed tables, where a row's
        /// half of a collapsed border puts its top on a half pixel). Both strips take the same edge, so they meet on a CSS pixel
        /// boundary instead, counted from the page's top: a device pixel at 96 dpi with whole-pixel margins, and never a gap or
        /// an overlap at any resolution. An edge against anything else - the repeated group, the page - is left where it is.
        /// Decided over the strips themselves, not over the rows: a run of rows can reach a sliced row's top across the page
        /// break, and snapping its edge alone overlapped the sliced row's strip by half a pixel.
        /// </remarks>
        private static void SnapSharedEdges(List<(CssBox Root, double Shift, Rect Band)> strips, Slot slot)
        {
            for (var i = 1; i < strips.Count; i++)
            {
                var upper = strips[i - 1].Band;
                var lower = strips[i].Band;
                if (Math.Abs(upper.Bottom - lower.Top) >= 0.01) continue;

                var edge = slot.LocalOriginY + Math.Round((lower.Top - slot.LocalOriginY) / Length.PointsPerPx) * Length.PointsPerPx;
                strips[i - 1] = strips[i - 1] with { Band = new Rect(upper.X, upper.Y, upper.Width, edge - upper.Y) };
                strips[i] = strips[i] with { Band = new Rect(lower.X, edge, lower.Width, lower.Bottom - edge) };
            }
        }

        /// <summary>The top of the repeated footer <paramref name="table"/> draws in <paramref name="region"/>, if it draws one there.</summary>
        private static double? RepeatedFooterTopIn(CssBox? table, FragmentRegion region)
        {
            if (table is null) return null;

            // The repeats are the table's last children, one header and one footer per page.
            for (var i = table.Boxes.Count - 1; i >= 0 && table.Boxes[i] is CssProxyBox proxy; i--)
            {
                if (proxy.DerivedStyle.ActualDisplay == Keywords.TableFooterGroup
                    && proxy.Location.Y >= region.Top - 0.01 && proxy.Location.Y < region.Bottom)
                {
                    return proxy.Location.Y;
                }
            }

            return null;
        }

        /// <summary>
        /// Whether <paramref name="row"/> paints its cells as part of an effect of its own: a stacking context (opacity, a
        /// transform, a filter, a blend...) or a relative offset. Its rowspan cell's content then stays beneath it.
        /// </summary>
        private static bool KeepsItsCellsWhole(CssBox row) =>
            DomUtils.IsStackingContextBox(row) || row.Position.Value != PositionMode.Static;

        /// <summary>The rows <paramref name="cell"/> spans, found once.</summary>
        private SpannedRows RowsSpannedBy(CssBox cell)
        {
            if (_rowSpanningCellRows.TryGetValue(cell, out var known)) return known;

            List<CssBox> rows = [];
            var indexOf = new Dictionary<CssBox, int>(ReferenceEqualityComparer.Instance);

            if (cell.ParentBox is { ParentBox: { } group } own)
            {
                var span = CssLayoutEngineTable.GetRowSpan(cell);

                for (var i = group.Boxes.IndexOf(own); i >= 0 && i < group.Boxes.Count && rows.Count < span; i++)
                {
                    var row = group.Boxes[i];
                    if (row.Display.Value != DisplayMode.TableRow) continue;

                    indexOf[row] = rows.Count;
                    rows.Add(row);
                }
            }

            return _rowSpanningCellRows[cell] = new SpannedRows([.. rows], indexOf);
        }

        /// <summary>
        /// The indices, in order, of the rows <paramref name="cell"/> spans that are sliced across this slot's band. Asked of
        /// the rows that are sliced anywhere, which are few, rather than of the rows the cell spans, which can be thousands.
        /// </summary>
        private int[] SlicedIn(CssBox cell, SpannedRows spanned, Slot slot)
        {
            if (_rowSpanningCellSlicedThisWalk.TryGetValue(cell, out var known)) return known;

            List<int>? sliced = null;

            foreach (var (box, bySlot) in _displacements)
            {
                if (bySlot.ContainsKey(slot.Index) && spanned.IndexOf.TryGetValue(box, out var index)) (sliced ??= []).Add(index);
            }

            sliced?.Sort();
            return _rowSpanningCellSlicedThisWalk[cell] = sliced is null ? [] : [.. sliced];
        }

        /// <summary>
        /// The part of <paramref name="cell"/> beside the rows <paramref name="first"/> to <paramref name="last"/> of
        /// <paramref name="rows"/>, none of them sliced, on the page whose region starts at <paramref name="pageTop"/>: from
        /// the top of the first of them reaching that page (the cell's own, for the row it starts in) to the top of the row
        /// after the last (the lower of the last row's and the cell's bottom, for the row ending the span: a cell that closes
        /// at a page foot carries on as a stated continuation shell, beside the rows below it), opened wide on the inline
        /// axis since only the block axis is being confined. None where none of them reaches it.
        /// </summary>
        /// <remarks>
        /// Not from the first row's top wherever it is: under a repeated group, the rows on a page start below the group, and
        /// a strip from a row on an earlier page reaches them only across the page break, through the repeated group, where it
        /// was measured drawn over the group's label.
        /// </remarks>
        private static Rect? StripOf(CssBox cell, CssBox[] rows, int first, int last, double pageTop)
        {
            // The rows are in order, so the first reaching the page is found by halving: a run can be thousands of rows.
            var lo = first;
            var hi = last + 1;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (rows[mid].ActualBottom > pageTop + 0.01) hi = mid;
                else lo = mid + 1;
            }

            if (lo > last) return null;

            var top = lo == 0 ? cell.Location.Y : rows[lo].Location.Y;
            var bottom = last + 1 < rows.Length ? rows[last + 1].Location.Y : Math.Max(rows[last].ActualBottom, cell.ActualBottom);
            if (bottom <= top) return null;

            const double Wide = 100_000;
            return new Rect(cell.Location.X - Wide, top, cell.ActualRight - cell.Location.X + 2 * Wide, bottom - top);
        }

        /// <summary>Whether <paramref name="box"/> is a float or lies inside one.</summary>
        private static bool IsInAFloat(CssBox box)
        {
            for (var up = box; up is not null; up = up.ParentBox)
            {
                if (up.IsFloated) return true;
            }

            return false;
        }

        /// <summary>Fill order: pagination slot first, then which nested fragmentainer of it.</summary>
        private static bool IsBefore((int Slot, int Instance) a, (int Slot, int Instance) b) =>
            a.Slot != b.Slot ? a.Slot < b.Slot : a.Instance < b.Instance;

        /// <param name="index">the pagination slot to freeze</param>
        /// <param name="mayWrite">
        /// whether <see cref="BuildDraft"/> may collect new "emitted nothing"/"produced something"
        /// observations for this slot at all. False only for <see cref="EmitReservedBlankSlots"/>, which
        /// deliberately stays as conservative as before — see its own remarks.
        /// </param>
        /// <param name="mayVerify">
        /// whether the differential-verification oracle (<see cref="VerifyPruningAgainstFullWalk"/>) may
        /// run for this slot. Kept independent of <paramref name="mayWrite"/>: only <see cref="EmitPass"/>
        /// passes true here — <see cref="VerifyAgainstTheFullWalk"/>'s before/after frozen-state
        /// comparison assumes an ordinary, in-order pass.
        /// </param>
        /// <param name="site">
        /// Diagnostic-only (see the DEBUG-only word-claim ledger this type keeps, compiled out of Release
        /// builds): names the call path making this freeze, so a double-claim exception can name both
        /// sides.
        /// </param>
        /// <remarks>
        /// Leaves any observation this slot's walk found pending in <see cref="_emptySincePass"/> - the
        /// caller commits or discards it via <see cref="CommitRemainingObservations"/> once it knows
        /// whether this slot (or the range it belongs to) actually reached the layout frontier.
        /// </remarks>
        private void EmitSlot(int index, bool mayWrite, bool mayVerify = false, string site = "EmitSlot")
        {
            var bandTop = container.PageTopOf(index);

            var slot = new Slot(
                index,
                bandTop,
                container.PageBottomOf(index),
                container.PageGeometry.GetPage(index),
                bandTop - container.MarginTop);

            var root = container.Root!;

            var wasSuspended = _pruningSuspended;
            var verifying = VerifiesPruning && mayVerify && !wasSuspended;

            if (verifying)
            {
                _frozenBeforeSlot.Clear();
                _frozenBeforeSlot.UnionWith(_frozen);
            }

            _pruningSuspended = wasSuspended || !mayWrite;

            _liveFloatWordsThisWalk.Clear();
            ClearRowSpanningCellsThisWalk();

            var hasPrintableContent = false;
            var prunable = true;
            Draft? built;

            try
            {
                built = BuildDraft(root, snapshot: null, slot,
                    capture: null, instance: 0, ref hasPrintableContent, ref prunable);
            }
            finally
            {
                _pruningSuspended = wasSuspended;
            }

            RecordEmptyObservations(index);

            if (verifying)
            {
                VerifyAgainstTheFullWalk(root, slot, built, hasPrintableContent);
            }

            var draft = built ?? EmptyRootDraft(root, slot);

#if DEBUG
            if (container.VerifyWordClaims)
            {
                // Release this slot's OLD claims before asking for its new ones - a rebuild of the same
                // slot (see the comment below) must not read as a conflict with itself.
                if (_emitted.TryGetValue(index, out var previouslyFrozen))
                {
                    ReleaseWordClaims(index, previouslyFrozen.Root);
                }

                ClaimWordsFor(index, draft, $"{site} -> EmitSlot(slot={index})");
            }
#endif

            // A slot can legitimately be emitted twice: the driver's no-progress backstop lays the
            // remainder out again monolithically, over the same slot the failed pass had already frozen,
            // and InvalidateFrom re-opens a slot whose content a later pass moved. The later emission is
            // the one that describes the layout being kept.
            _emitted[index] = (slot, draft, hasPrintableContent);
            _stale.Remove(index);
            if (index > _lastEmittedSlot) _lastEmittedSlot = index;
        }

        /// <summary>
        /// Builds <paramref name="slot"/> again with pruning forced off and throws unless the result is
        /// indistinguishable from <paramref name="pruned"/> — see
        /// <see cref="VerifyPruningAgainstFullWalk"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The <see cref="_frozen"/> delta is checked as carefully as the tree itself</b>, and that is
        /// the point rather than a detail. Which boxes hold fragments is the <i>only</i> gate on whether
        /// an already-frozen slot is emitted a second time (<c>HoldsFragmentsFor</c> guards
        /// <c>HtmlContainerInt.InvalidateEmittedFragmentsFor</c>), so a pruning bug can leave every draft
        /// identical and still change the whole document's emission order. That exact failure once got
        /// past the entire suite and was caught only by a showcase pixel diff — see
        /// <c>.claude/invariants/fragmentation-which-drafts-exist-decides-whether-a-frozen-slot-is-emitted-again.md</c>.
        /// </para>
        /// <para>
        /// Rolling <see cref="_frozen"/> back between the two builds is safe: the only box that reads it
        /// during a walk is one that produced nothing (the shell gate in <see cref="BuildDraft"/>), which
        /// is by construction a box this walk never added.
        /// </para>
        /// </remarks>
        // The self-check below never runs in production - it is gated on an environment variable and a
        // test-only per-container override - and every branch of it that a coverage run could still miss
        // is a divergence report, i.e. a path reachable only when the pruning it guards is already wrong.
        // Excluded from the metric for the same reason the platform-gated lookups in MimeTypeResolver are:
        // unreachable-by-construction code should not drag the diff-coverage gate down. That it works is
        // evidenced by it having caught 22 real divergences while the pruning was being written.
        [ExcludeFromCodeCoverage]
        private void VerifyAgainstTheFullWalk(CssBox root, Slot slot, Draft? pruned, bool prunedHadPrintableContent)
        {
            var frozenAfterPruned = new HashSet<CssBox>(_frozen, ReferenceEqualityComparer.Instance);

            _frozen.Clear();
            _frozen.UnionWith(_frozenBeforeSlot);

            var fullHadPrintableContent = false;
            var fullPrunable = true;
            Draft? full;

            // Suspends reading observations AND making them, so the reference build neither benefits
            // from the pruned build's conclusions nor leaves conclusions of its own behind.
            var wasSuspended = _pruningSuspended;
            _pruningSuspended = true;
            _forcingUnprunedReferenceWalk = true;

            try
            {
                _liveFloatWordsThisWalk.Clear();
                ClearRowSpanningCellsThisWalk();
                full = BuildDraft(root, snapshot: null, slot,
                    capture: null, instance: 0, ref fullHadPrintableContent, ref fullPrunable);
            }
            finally
            {
                _pruningSuspended = wasSuspended;
                _forcingUnprunedReferenceWalk = false;
            }

            // Asked of BuildDraft's own answer, before EmitSlot's `?? EmptyRootDraft(...)` fallback -
            // that fallback would make "the root itself was pruned away" and "the document is empty"
            // indistinguishable.
            if ((pruned is null) != (full is null))
                throw PruningDiverged(slot, "the root draft", pruned is null ? "null" : "a draft", full is null ? "null" : "a draft");

            // The tree is compared first even though hasPrintableContent is the cheaper check: a
            // difference in the flag is always a consequence of some box's fragment going missing, and
            // the tree comparison names that box while the flag only says a page changed.
            if (pruned is not null && full is not null)
                AssertSameDraft(pruned, full, slot);

            if (prunedHadPrintableContent != fullHadPrintableContent)
                throw PruningDiverged(slot, "hasPrintableContent",
                    prunedHadPrintableContent.ToString(), fullHadPrintableContent.ToString());

            if (!frozenAfterPruned.SetEquals(_frozen))
                throw PruningDiverged(slot, "the set of boxes holding fragments",
                    $"{frozenAfterPruned.Count} boxes", $"{_frozen.Count} boxes");
        }

        /// <summary>
        /// Every member of <paramref name="pruned"/> that materialization or paint can read, against the
        /// same member of <paramref name="full"/>.
        /// </summary>
        /// <remarks>
        /// Deliberately exhaustive rather than "the rectangles look right": <see cref="Draft.UsesOwnBounds"/>,
        /// <see cref="Draft.BoundsEndAtItsContent"/>,
        /// <see cref="Draft.BoundsStatedByACapturedContinuation"/>, <see cref="Draft.ShellRect"/>, <see cref="Draft.Shift"/>,
        /// <see cref="Draft.ConfinedTo"/> and <see cref="Draft.DisplacementRoot"/> are read only at
        /// materialization, so a comparison of fragment rectangles alone would pass while the decoration,
        /// the clip or the band a fragment is confined to had silently changed.
        /// </remarks>
        // The self-check below never runs in production - it is gated on an environment variable and a
        // test-only per-container override - and every branch of it that a coverage run could still miss
        // is a divergence report, i.e. a path reachable only when the pruning it guards is already wrong.
        // Excluded from the metric for the same reason the platform-gated lookups in MimeTypeResolver are:
        // unreachable-by-construction code should not drag the diff-coverage gate down. That it works is
        // evidenced by it having caught 22 real divergences while the pruning was being written.
        [ExcludeFromCodeCoverage]
        private static void AssertSameDraft(Draft pruned, Draft full, Slot slot)
        {
            if (!ReferenceEquals(pruned.Box, full.Box))
                throw PruningDiverged(slot, "the box a draft is for", pruned.Box.ToString(), full.Box.ToString());

            var box = pruned.Box;

            Same(pruned.Key, full.Key, "Key");
            Same(pruned.Region, full.Region, "Region");
            Same(pruned.OriginY, full.OriginY, "OriginY");
            Same(pruned.IsFixed, full.IsFixed, "IsFixed");
            Same(pruned.IsMonolithic, full.IsMonolithic, "IsMonolithic");
            Same(pruned.BoundsEndAtItsContent, full.BoundsEndAtItsContent, "BoundsEndAtItsContent");
            Same(pruned.BoundsStatedByACapturedContinuation, full.BoundsStatedByACapturedContinuation, "BoundsStatedByACapturedContinuation");
            Same(pruned.ContinuesIntoTheNext, full.ContinuesIntoTheNext, "ContinuesIntoTheNext");
            Same(pruned.ContinuedFromThePrevious, full.ContinuedFromThePrevious, "ContinuedFromThePrevious");
            Same(pruned.UsesOwnBounds, full.UsesOwnBounds, "UsesOwnBounds");
            Same(pruned.ShellRect, full.ShellRect, "ShellRect");
            Same(pruned.ConfinedTo, full.ConfinedTo, "ConfinedTo");
            Same(pruned.Shift, full.Shift, "Shift");

            if (!ReferenceEquals(pruned.Snapshot, full.Snapshot))
                throw PruningDiverged(slot, $"the captured geometry of {box}", "one snapshot", "another");

            if (!ReferenceEquals(pruned.DisplacementRoot, full.DisplacementRoot))
                throw PruningDiverged(slot, $"the displacement root of {box}",
                    pruned.DisplacementRoot?.ToString() ?? "none", full.DisplacementRoot?.ToString() ?? "none");

            Same(pruned.Lines.Length, full.Lines.Length, "the number of decoration rectangles");

            for (var i = 0; i < pruned.Lines.Length; i++)
            {
                if (!ReferenceEquals(pruned.Lines[i].Line, full.Lines[i].Line) || pruned.Lines[i].Rect != full.Lines[i].Rect)
                    throw PruningDiverged(slot, $"decoration rectangle {i} of {box}",
                        pruned.Lines[i].Rect.ToString(), full.Lines[i].Rect.ToString());
            }

            Same(pruned.Words.Length, full.Words.Length, "the number of words");

            for (var i = 0; i < pruned.Words.Length; i++)
            {
                if (pruned.Words[i] != full.Words[i])
                    throw PruningDiverged(slot, $"word {i} of {box}",
                        pruned.Words[i].ToString(), full.Words[i].ToString());
            }

            Same(pruned.Children.Length, full.Children.Length, "the number of child fragments");

            for (var i = 0; i < pruned.Children.Length; i++)
            {
                AssertSameDraft(pruned.Children[i], full.Children[i], slot);
            }

            void Same<T>(T a, T b, string what)
            {
                if (!EqualityComparer<T>.Default.Equals(a, b))
                    throw PruningDiverged(slot, $"{what} of {box}", a?.ToString() ?? "null", b?.ToString() ?? "null");
            }
        }

        // The self-check below never runs in production - it is gated on an environment variable and a
        // test-only per-container override - and every branch of it that a coverage run could still miss
        // is a divergence report, i.e. a path reachable only when the pruning it guards is already wrong.
        // Excluded from the metric for the same reason the platform-gated lookups in MimeTypeResolver are:
        // unreachable-by-construction code should not drag the diff-coverage gate down. That it works is
        // evidenced by it having caught 22 real divergences while the pruning was being written.
        [ExcludeFromCodeCoverage]
        private static InvalidOperationException PruningDiverged(Slot slot, string what, string pruned, string full) =>
            new($"Fragment pruning changed the output of slot {slot.Index}: {what} is '{pruned}' with pruning " +
                $"and '{full}' without it. Pruning must only ever decline to walk a subtree that would " +
                $"have produced nothing.");

        /// <summary>
        /// Walks a break-token chain, marking every box it names as continuing in <paramref name="slot"/>.
        /// A <see cref="BlockBreakToken"/> chain is linear (box → its one continuing child → ...), but a
        /// fan-out token (<see cref="TableBreakToken"/> and its <see cref="BreakToken.FanOutContinuations"/>
        /// siblings) names several §2.1 parallel flows at once — each is walked in turn, recursively, since
        /// a cell/item's own continuation can itself be a linear chain or a further fan-out (a table nested
        /// in a table cell, say).
        /// </summary>
        private static void RecordChain(BreakToken? token, int slot, HashSet<(FragmentKey, int)> into)
        {
            for (var link = token; link is not null;)
            {
                into.Add((new FragmentKey(link.Box, 0), slot));

                if (link is BlockBreakToken { ChildToken: { } child })
                {
                    link = child;
                    continue;
                }

                foreach (var continuation in link.FanOutContinuations)
                {
                    RecordChain(continuation, slot, into);
                }

                link = null;
            }
        }

        private BoxFragment Materialize(Draft draft)
        {
            var children = draft.Children.Length == 0 ? [] : new BoxFragment[draft.Children.Length];

            for (var i = 0; i < children.Length; i++)
            {
                children[i] = Materialize(draft.Children[i]);
            }

            var span = _spans[draft.Key];
            var bounds = ExtentOf(draft);
            var lines = LinesOf(draft, bounds);
            var (overflowClip, overflowClipCurve, overflowClipBasis) = ClipOf(draft);

            var made = new BoxFragment(
                RectOf(draft),
                draft.Box,
                draft.Slot.Index,
                draft.OriginY,
                Localize(bounds, draft.OriginY),
                draft.IsFixed,
                draft.Slot.Index == span.First
                    && !_continuedFrom.Contains((draft.Key, draft.Slot.Index)),
                draft.Slot.Index == span.Last
                    && !_continuesInto.Contains((draft.Key, draft.Slot.Index)),
                draft.IsMonolithic,
                lines,
                draft.Words,
                children,
                overflowClip,
                overflowClipCurve,
                overflowClipBasis);

            // The elements of a formula are fragments of the formula's, nested as the elements are.
            if (draft.Box is CssBoxMath math && draft.Words.Length > 0 && FormulaFragments.Build(math, made, draft.Words[0].Rect) is { Count: > 0 } elements)
                made = made with { Children = elements };

            return made;
        }

        /// <summary>
        /// What this fragment is clipped to in its own local space: the nearest <c>overflow: hidden</c>
        /// ancestor's padding edge (plus its rounded-corner curve, if any), the band a displaced fragment
        /// is confined to, or the tighter of the rectangular two where a displaced run also sits inside a
        /// clipping ancestor.
        /// </summary>
        private (Rect? Clip, OverflowClipCurve? Curve, OverflowClipBasis? Basis) ClipOf(Draft draft)
        {
            // Which origin the ancestor's clip is localized against depends on whether that ancestor moves
            // with this fragment. One inside the displaced run does, so it is already in the box's own
            // displaced space; one outside it - the ordinary case, since the run being sliced is a table
            // row and the chain leaves it almost at once - does not, and localizing its clip against the
            // displaced origin pushes it down by the shift. Measured as content drawn a repeated footer's
            // worth past the bottom edge of an `overflow: hidden` div wrapping the table.
            // Default to the draft's own origin, and substitute the slot's *only* for a fragment that is
            // actually displaced. The two are equal for an undisplaced ordinary box, but not for a fixed
            // one - its origin is 0, so reaching for the slot's unconditionally moved every
            // `overflow: hidden` clip on fixed content by a page origin. Invisible in the suite and in
            // both rasterizers; caught by acid2's content stream, whose fixed bars are clipped.
            var displacedPastItsClip = draft.Shift != 0 && !ClipIsInsideTheDisplacedRun(draft);

            var overflow = OverflowClipOf(
                draft.Box, draft.Snapshot, draft.Region, displacedPastItsClip ? draft.Slot.LocalOriginY : draft.OriginY,
                displacedPastItsClip ? 0 : draft.Shift, displacedPastItsClip ? null : draft.ConfinedTo);

            Rect? overflowRect = null;
            OverflowClipCurve? curve = null;
            OverflowClipBasis? basis = null;
            if (overflow is { } o)
            {
                overflowRect = o.Rect;
                if (o.Radii is { } radii) curve = new OverflowClipCurve(o.Rect, radii);
                // An opened-out axis has no padding edge to re-snap, so such a clip carries no basis and is
                // left as laid out.
                if (!o.AxisOpen) basis = new OverflowClipBasis(o.BorderBox, o.Rect, Band: null);
            }

            if (draft.ConfinedTo is not { } band) return (overflowRect, curve, basis);

            // The band is stated in document space and, unlike everything else on a displaced draft, is a
            // fact about the *fragmentainer* rather than about the box - so it is localized against the
            // slot's own origin, not the displaced one the box draws from. It never touches the curve:
            // the curve belongs to the clipping ancestor's own corners, and stays a subset of its
            // (unconfined) Rect regardless of how this rectangular band narrows the fragment's clip.
            var confinement = Localize(band, draft.Slot.LocalOriginY);

            var clip = overflowRect is { } r ? Rect.Intersect(r, confinement) : confinement;
            return (clip, curve, basis is null ? null : basis with { Band = confinement });
        }

        /// <summary>
        /// Whether the nearest <c>overflow: hidden</c> box on this fragment's containing-block chain lies
        /// inside the run being sliced, and so is displaced along with it.
        /// </summary>
        private static bool ClipIsInsideTheDisplacedRun(Draft draft)
        {
            if (draft.DisplacementRoot is not { } root) return false;

            var containingBlock = DomUtils.ClippingContainingBlockOf(draft.Box);

            while (containingBlock is not null)
            {
                if (DomUtils.ClipsItsOverflow(containingBlock))
                    return IsSelfOrAncestor(root, containingBlock);

                var next = DomUtils.ClippingContainingBlockOf(containingBlock);
                if (ReferenceEquals(next, containingBlock)) return false;
                containingBlock = next;
            }

            return false;
        }

        /// <summary>Whether <paramref name="box"/> is <paramref name="root"/> or sits beneath it.</summary>
        private static bool IsSelfOrAncestor(CssBox root, CssBox box)
        {
            for (var walk = box; walk is not null; walk = walk.ParentBox)
            {
                if (ReferenceEquals(walk, root)) return true;
            }

            return false;
        }

        /// <summary>
        /// This fragment's decoration rectangles, each with the §6.2 <see cref="SliceGeometry"/> of the
        /// unbroken box it is a slice of.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Deferred to materialization, and that is the whole reason drafts hold raw rectangles rather than
        /// finished <see cref="LineFragment"/>s: the unbroken box of an inline broken across lines is the box
        /// on one infinitely long line, so its width is the sum of <i>every</i> rectangle the box produces —
        /// including the ones a later fragmentainer pass has yet to add. Computed per pass, an inline crossing
        /// a page break described a strip a page short.
        /// </para>
        /// <para>
        /// A block-level box is deferred for a second, sharper reason: its decoration area is its own border
        /// box, and a box that continues into a later fragmentainer has not had its height applied yet on the
        /// pass that freezes this slot — its bounds are still zero-height there. Read at pass time, every
        /// intermediate fragment of a multi-page block lost its background and borders entirely.
        /// </para>
        /// </remarks>
        private LineFragment[] LinesOf(Draft draft, Rect bounds)
        {
            if (draft.UsesOwnBounds)
            {
                if (draft.Region.Contains(Displaced(bounds, draft.Shift)))
                {
                    var local = Localize(bounds, draft.OriginY);

                    if (draft.Region.BlockAxisIsHorizontal)
                    {
                        // A strip of a vertical multi-column container: the box is cut across its width, so
                        // the edges the cut leaves open are its left and right ones, which of the two begins
                        // and which ends the box depending on the direction the block axis runs.
                        var resumes = ResumesAnEarlierFragment(draft);
                        var continues = ContinuesIntoALaterFragment(draft);
                        var blockStartIsRight =
                            LogicalPropertyResolver.BlockStart(draft.Box.WritingMode.Value) == PhysicalSide.Right;

                        return
                        [
                            new LineFragment(local, null,
                                new SliceGeometry(
                                    Localize(UnbrokenBlockStripOf(draft, bounds), draft.OriginY),
                                    Localize(BandCut(bounds, draft.Box, draft.Region, draft.Shift), draft.OriginY),
                                    HasLeftEdge: blockStartIsRight ? !continues : !resumes,
                                    HasRightEdge: blockStartIsRight ? !resumes : !continues))
                        ];
                    }

                    // One rectangle: nothing slices it in the inline axis, so the strip is as wide as the
                    // rectangle. Its block axis is the fragmented one, which is what the concatenated strip,
                    // the band-cut FragmentRect and the two block-axis edge flags carry between them.
                    return
                    [
                        new LineFragment(local, null,
                            new SliceGeometry(
                                Localize(UnbrokenBlockStripOf(draft, bounds), draft.OriginY),
                                Localize(BandCut(bounds, draft.Box, draft.Region, draft.Shift), draft.OriginY),
                                HasLeftEdge: true, HasRightEdge: true,
                                HasTopEdge: !ResumesAnEarlierFragment(draft),
                                HasBottomEdge: !ContinuesIntoALaterFragment(draft)))
                    ];
                }

                return [];
            }

            if (draft.Lines.Length == 0) return [];

            var rectangles = _rectangles[draft.Key];
            var lines = new LineFragment[draft.Lines.Length];

            // Each line's slice depends on its own rectangle alone here, so it is read straight off the
            // key's rectangle record rather than through a per-draft dictionary of slices.
            if (SlicesAreIndependent(draft.Box, rectangles))
            {
                for (var i = 0; i < lines.Length; i++)
                {
                    var (line, rect) = draft.Lines[i];
                    lines[i] = new LineFragment(
                        Localize(rect, draft.OriginY),
                        line,
                        IndependentSliceOf(rectangles[line], draft.Box, draft.Region, draft.OriginY, draft.Shift));
                }

                return SplitAcrossPieces(lines, draft.Box);
            }

            var slices = SliceGeometriesOf(
                draft.Box, rectangles, draft.Region, draft.OriginY, draft.Shift);

            for (var i = 0; i < lines.Length; i++)
            {
                var (line, rect) = draft.Lines[i];
                lines[i] = new LineFragment(Localize(rect, draft.OriginY), line, slices[line]);
            }

            return SplitAcrossPieces(lines, draft.Box);
        }

        /// <summary>
        /// Replaces a line's single rectangle of <paramref name="box"/> by one per visual piece when bidi reordering put another box's words between
        /// two of its own (<see cref="CssLineBox.SplitPieces"/>): each piece is a decoration area of its own, and carries the box's left or right
        /// edge only where the box itself starts or ends, so a border is not drawn around text that is not the box's.
        /// </summary>
        private static LineFragment[] SplitAcrossPieces(LineFragment[] lines, CssBox box)
        {
            var any = false;
            foreach (var fragment in lines)
            {
                if (fragment.Line?.SplitPieces?.ContainsKey(box) == true) { any = true; break; }
            }

            if (!any) return lines;

            var result = new List<LineFragment>(lines.Length + 2);
            foreach (var fragment in lines)
            {
                if (fragment.Line?.SplitPieces is not { } split || !split.TryGetValue(box, out var pieces))
                {
                    result.Add(fragment);
                    continue;
                }

                foreach (var piece in pieces)
                {
                    var rect = new Rect(fragment.Rect.X + piece.Start, fragment.Rect.Y, piece.End - piece.Start, fragment.Rect.Height);
                    var band = fragment.Slice.FragmentRect;
                    var slice = fragment.Slice with
                    {
                        FragmentRect = new Rect(band.X + piece.Start, band.Y, piece.End - piece.Start, band.Height),
                        HasLeftEdge = fragment.Slice.HasLeftEdge && piece.HasLeftEdge,
                        HasRightEdge = fragment.Slice.HasRightEdge && piece.HasRightEdge,
                        SnapsEveryEdge = true,
                    };

                    result.Add(new LineFragment(rect, fragment.Line, slice));
                }
            }

            return [.. result];
        }

        /// <summary>
        /// Whether this fragment's top edge is a fragmentation break rather than the box's own —
        /// §6.2's question, answered by the break record <b>and</b> by whether anything is actually on the
        /// other side of it.
        /// </summary>
        /// <remarks>
        /// Both halves are load-bearing. The record alone cannot answer it, because a §4.3 mover can
        /// relocate a box <i>after</i> the pass that recorded it as continuing — a <c>break-inside: avoid</c>
        /// card whose first lines had already been placed is laid out again whole at the top of the next
        /// page, and the earlier fragment it is still recorded as resuming has been un-emitted
        /// (<see cref="InvalidateFrom"/>). Reading the record on its own opened such a box at its own top.
        /// And geometry alone cannot answer it either, which is the whole reason the record is consulted:
        /// two column fragments of one box occupy the same block-axis range.
        /// </remarks>
        private bool ResumesAnEarlierFragment(Draft draft) =>
            (draft.ContinuedFromThePrevious || draft.ShellRect is not null)
            && HasFragmentBeside(draft, before: true);

        /// <inheritdoc cref="ResumesAnEarlierFragment"/>
        private bool ContinuesIntoALaterFragment(Draft draft) =>
            (draft.ContinuesIntoTheNext || HasShellBeyond(draft))
            && HasFragmentBeside(draft, before: false);

        /// <summary>
        /// The rectangle stated for <paramref name="box"/> in <paramref name="region"/>, or null when
        /// nothing was stated there.
        /// </summary>
        /// <remarks>
        /// Asked of the rectangle rather than of the slot the caller recorded against, so a stale band
        /// counter cannot make a stated fragment land nowhere. See <see cref="_continuationShells"/>.<br/>
        /// More than one can be: a row's last line may end a fraction of a point past the fragmentainer it is in, and the rectangle stated there
        /// then reaches into this one. The one that takes up most of the region is the one stated for it.
        /// </remarks>
        /// <param name="box">the box the rectangle was stated for</param>
        /// <param name="region">the region to look in</param>
        /// <param name="shift">how far the strip of a sliced row being drawn is displaced; the rectangle returned is not</param>
        /// <param name="band">the part of the region that strip is drawn in, below a repeated header and above a repeated footer; null for all of it</param>
        private Rect? ShellIn(CssBox box, FragmentRegion region, double shift, Rect? band)
        {
            if (!_continuationShells.TryGetValue(box, out var shells)) return null;

            var top = Math.Max(region.Top, band?.Top ?? region.Top);
            var bottom = Math.Min(region.Bottom, band?.Bottom ?? region.Bottom);
            Rect? found = null;
            var most = BandOverlapEpsilon;
            foreach (var rect in shells.Values)
            {
                var drawn = Displaced(rect, shift);
                var extent = Math.Min(drawn.Bottom, bottom) - Math.Max(drawn.Top, top);
                if (extent > most && region.Contains(drawn)) (found, most) = (rect, extent);
            }

            return found;
        }

        /// <summary>
        /// Whether <paramref name="box"/> has a fragment that one stated in <paramref name="region"/> can continue.
        /// </summary>
        /// <remarks>
        /// One it is about to have counts. A spanning cell with nothing in it has no height until the row that ends it, so the page it begins on was
        /// emitted without it. That page is re-opened when the cell gets its height, but it is emitted again only after the page being filled.
        /// </remarks>
        private bool HasAnEarlierFragment(CssBox box, FragmentRegion region) =>
            _frozen.Contains(box) || (_stale.Count > 0 && box.ActualBottom > box.Location.Y && box.Location.Y < region.Top);

        /// <summary>
        /// Whether a fragment was stated for this draft's box in a <i>later</i> fragmentainer, which is
        /// §6.2's block-end break for a box whose continuation layout states rather than places.
        /// </summary>
        /// <remarks>
        /// Asked here rather than recorded on the draft, because it cannot be known when the draft is
        /// built: the slot a box continues into is filled by a <i>later</i> pass than the one that freezes
        /// this slot, so the statement does not exist yet. That is the general rule that everything defined
        /// over the whole box is resolved at materialization. Expressed as a coordinate comparison because
        /// bands are contiguous, so "a later fragmentainer" and "at or past this region's bottom" are the
        /// same statement — and the coordinate form owes nothing to the row loop's band counter.<br/>
        /// A sliced row is the exception: its strips follow one another in one piece, so the next page's begins before this page's bottom does where
        /// a footer repeats. Only there does the page it was stated for decide.
        /// </remarks>
        private bool HasShellBeyond(Draft draft)
        {
            if (!_continuationShells.TryGetValue(draft.Key.Box, out var shells)) return false;

            foreach (var (slot, rect) in shells)
            {
                if (rect.Top >= draft.Region.Bottom - BandOverlapEpsilon || (draft.ConfinedTo is not null && slot > draft.Slot.Index)) return true;
            }

            return false;
        }

        private bool HasFragmentBeside(Draft draft, bool before)
        {
            if (!_boxFragments.TryGetValue((draft.Key.Box, draft.Key.RepeatingGroupInstance), out var range)) return false;

            var position = (draft.Slot.Index, draft.Key.Instance);

            return before ? IsBefore(range.First, position) : IsBefore(position, range.Last);
        }

        /// <summary>
        /// The root fragment of a fragmentainer whose content produced nothing at all — the structural
        /// counterpart of the never-emit-a-0-page-document fallback, so every materialized
        /// fragmentainer still has a root to paint into.
        /// </summary>
        private Draft EmptyRootDraft(CssBox root, Slot slot)
        {
            var draft = new Draft(
                new FragmentKey(root, 0), root, slot, PageRegionOf(isFixed: false, slot),
                snapshot: null, slot.LocalOriginY);

            draft.IsMonolithic = MonolithicContent.IsMonolithicForFragmentation(root);

            return draft;
        }

        /// <summary>
        /// Whether a column recorded after <paramref name="capture"/>, in the same row of the same container, also
        /// holds <paramref name="box"/> in its snapshot.
        /// </summary>
        private bool HeldByALaterColumn(CssBox box, CssBox columnsRoot, int slotIndex, CapturedInstance capture)
        {
            if (!_capturedInstances.TryGetValue((columnsRoot, slotIndex), out var instances)) return false;

            var index = instances.FindIndex(i => ReferenceEquals(i.Self, capture.Self));
            if (index < 0) return false;

            // The same row of columns shares a top; the bottoms differ, a column's band being stretched to its content.
            for (var later = index + 1; later < instances.Count; later++)
            {
                var other = instances[later];
                if (other.Region.Top == capture.Region.Top && other.Geometry.Holds(box))
                {
                    return true;
                }
            }

            return false;
        }

        /// <remarks>
        /// <c>subtreePrunable</c> is set to false by the walk when anything at or below the box means an
        /// "emitted nothing here" observation about it could not be relied on later — see
        /// <see cref="MayBeObservedEmpty"/>. It is accumulated on the way back up, so a single
        /// out-of-flow descendant makes every ancestor unprunable too.
        /// </remarks>
        private Draft? BuildDraft(
            CssBox box,
            BoxGeometrySnapshot? snapshot,
            Slot slot,
            CapturedInstance? capture,
            int instance,
            ref bool hasPrintableContent,
            ref bool subtreePrunable,
            (CssBox Root, double Shift, Rect Band)? displacement = null,
            (double Dx, double Dy) fixedOffset = default)
        {
            container.RecordBuildDraftCall();

            // A display:none subtree paints nothing at all, so it produces no fragments either.
            if (box.DerivedStyle.ActualDisplay == Keywords.None) return null;

            // An absolutely positioned box in a column's snapshot is where its offsets put it, not where the column
            // is: it is laid out once the flow of its containing block ends, in whichever column that is, while its
            // containing block's first fragment (and so the box) may lie in an earlier one. The column's own extent
            // then does not claim it, and it was drawn in no fragmentainer. It appears in one snapshot, so the page's
            // band claims it exactly once. Every column that holds (part of) the containing block snapshots the box,
            // so only the last of them, where it was finally laid out, emits it.
            if (capture is { Region.Left: not null, ContextRoot: { } columnsRoot } inAColumn
                && box.Position.Value is PositionMode.Absolute)
            {
                // A box laid out once for each column its containing block (a positioned inline) is in has a slice stated in
                // each of them, and every column emits its own.
                var statedHere = inAColumn.Geometry.TryGetGeometry(box, out var slice) && slice.IsStatedPerFragmentainer;

                if (!statedHere && HeldByALaterColumn(box, columnsRoot, slot.Index, inAColumn)) return null;

                capture = inAColumn with { Region = PageRegionOf(isFixed: false, slot) };
            }

            // A line-clamp that rejects an atomic inline-block before placement suppresses the whole
            // subtree for this layout generation. Width/intrinsic measurement can still touch the box
            // tree, and an unplaced decorated box has non-zero default border/padding bounds at (0, 0),
            // so ordinary geometric membership alone would manufacture a decoration-only fragment.
            if (box.FragmentEmissionSuppressedForCurrentLayout) return null;

            // Fixed-position content ignores the page origin and repeats identically on every page, so
            // its fragments carry raw document coordinates (CSS Position 3: a fixed box's containing
            // block is the page box itself).
            var isFixed = box.IsFixed;
            // A run being sliced across bands displaces its whole subtree, so an inherited displacement
            // stands until a box states one of its own - which only the root of such a run does.
            //
            // A fixed box is not part of that run even when it descends from one: its containing block is
            // the page box, so it does not move with the content being sliced and is not confined to that
            // content's strip. Dropping the displacement here rather than only from originY is what keeps
            // the two halves agreeing - the membership test below asks about the *displaced* rectangle,
            // so a fixed box that kept the shift would be claimed by a band a strip away from the one it
            // is drawn in, and would then be clipped to that strip as well.
            displacement = isFixed ? null : DisplacementIn(box, slot.Index) ?? displacement;

            // Whether an "emitted nothing here" observation about this box could be relied on later at
            // all. Asked before the observation is read as well as before one is made, so a box that
            // could never be marked is never skipped on the strength of a stale mark either.
            //
            // Two separate facts, and only the second travels: whether THIS visit could observe the box
            // (per-visit - which repeating-group page, which column), and whether the box's content is
            // contiguous at all (a property of the box, and therefore of every ancestor that contains it).
            var ownPrunable = MayBeObservedEmpty(box, capture, isFixed, displacement);

            // Skip the whole subtree: the emitter has already walked it once this layout, found it
            // empty at a slot at or before this one, and nothing has written to it since (every write
            // that could give it content discards the observation - see CssBox.DiscardEmittedNothing) -
            // and no reopening since has started at or before the slot the observation names (see
            // InvalidationHistory).
            //
            // Sound only because the observation is made under the far stricter conditions in
            // RecordEmptyObservations: the box had ALREADY produced a fragment, so it sits behind the
            // layout frontier and its remaining fragments are behind it too. A box layout has not
            // reached yet is equally empty and must NOT be concluded about from the same evidence -
            // within one EmitPass range the emitter walks slots the pass has already flowed content
            // into, so "nothing here yet" and "nothing here ever" are indistinguishable at that point.
            //
            // Gated on _forcingUnprunedReferenceWalk rather than _pruningSuspended: an out-of-order
            // replay (reserved blank slots, Finish's stale-slot replay) may not draw new conclusions, but
            // an existing, still-valid one describes ground behind every slot such a replay could still
            // be filling, so reading it is exactly as sound out of order as in it.
            if (ownPrunable && !_forcingUnprunedReferenceWalk)
            {
                var scopeOwner = ScopeOwnerOf(box);

                if (box.EmittedNothingAtOrBefore(slot.Index, scopeOwner, HistoryFor(scopeOwner)))
                    return null;
            }

            return BuildDraftCore(
                box, snapshot, slot, capture, instance, ref hasPrintableContent, ref subtreePrunable,
                displacement, fixedOffset, isFixed, ownPrunable);
        }

        /// <summary>
        /// The rest of <see cref="BuildDraft"/> once the box is known to need a walk: everything that is not an early
        /// exit. Split from it so the closures below - local functions and lambdas capturing the parameters, which C#
        /// allocates when the method is entered, not where they are first used - are only paid for by a box that gets
        /// this far, rather than by every visit, most of which return at an "emitted nothing here" mark.
        /// </summary>
        private Draft? BuildDraftCore(
            CssBox box,
            BoxGeometrySnapshot? snapshot,
            Slot slot,
            CapturedInstance? capture,
            int instance,
            ref bool hasPrintableContent,
            ref bool subtreePrunable,
            (CssBox Root, double Shift, Rect Band)? displacement,
            (double Dx, double Dy) fixedOffset,
            bool isFixed,
            bool ownPrunable)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            // Established exactly where a box IS the fixed root (not merely descends from one - only the
            // root's own left/top ever resolve against the page), and inherited unchanged by descendants
            // the same way `displacement` is: the whole subtree moves as one rigid unit, since only the
            // fixed root's own position is ever page-relative.
            if (box.Position.Value is PositionMode.Fixed)
                fixedOffset = ComputeFixedPageOffset(box, slot);

            // Unlike fixedOffset, deliberately NOT threaded to descendants: a percentage width/height
            // resize is this box's own outer extent only (ExtentOf), never its content's - see
            // Draft.FixedSizeDeltaWidth's own remarks on why the subtree's own layout is not re-flowed.
            var fixedSizeDelta = box.Position.Value is PositionMode.Fixed
                ? ComputeFixedSizeOverride(box, slot)
                : default;

            // Also not threaded to descendants - unlike the fixed case above, this is deliberate for a
            // different reason: each descendant box asks this same question independently, of its OWN
            // containing block (exactly as CssLayoutEngine.GetBoxWidth/LineContentRightOf already do), so
            // a nested box that isn't itself eligible (its containing block isn't root/html/body) simply
            // gets 0 here on its own, without needing to inherit anything from an ancestor that IS
            // eligible - see ComputeInlineExtentDelta's own remarks.
            var inlineExtentDeltaWidth = ComputeInlineExtentDelta(box, slot);

            var shift = displacement?.Shift ?? 0;


            // Subtracting the displacement here is what draws the box lower in this fragmentainer than its
            // own geometry says, and it reaches every coordinate Localize touches - words, lines, bounds -
            // in one place. Membership is the other half and cannot ride on it: the region test below is
            // asked of where the geometry *lands*, so it takes the displaced rectangle explicitly.
            var originY = isFixed ? 0 : slot.LocalOriginY - shift;

            // A fixed box belongs to the page rather than to any captured instance inside it: it is
            // emitted in every fragmentainer at identical coordinates, so a column's own extent says
            // nothing about where it lands.
            var region = isFixed || capture is null ? PageRegionOf(isFixed, slot) : capture.Value.Region;

            var contiguous = ContentStaysInOneRun(box, isFixed);

            var lines = RentLines();
            var words = RentWords();
            var usesOwnBounds = false;
            Rect? shellRect = null;

            // A percentage left/top on a fixed box resolves against THIS page's own area (see
            // ComputeFixedPageOffset), so the delta is applied to the raw rect before anything else reads
            // it - both the region-membership tests below and the value ultimately stored. A no-op
            // (returns rect unchanged) whenever fixedOffset is (0, 0), which covers every box that isn't
            // fixed at all and every fixed box whose offset happens to resolve the same on every page.
            Rect Shifted(Rect r) =>
                fixedOffset is (0, 0) ? r : new Rect(r.X + fixedOffset.Dx, r.Y + fixedOffset.Dy, r.Width, r.Height);

            {
                var rectangles = RectanglesOf(box, snapshot);

                if (rectangles.Count > 0)
                {
                    foreach (var (line, rect) in rectangles)
                    {
                        var shiftedRect = Shifted(rect);
                        if (region.Contains(Displaced(shiftedRect, shift))) lines.Add((line, shiftedRect));
                    }
                }
                else
                {
                    // Whether it lands in this band is a question about the box's *final* bounds, so it is
                    // asked at materialization rather than here.
                    usesOwnBounds = true;
                }

                // A line box is a monolithic break unit (css-break-3 §4.1), so every word this box has on
                // one line must be claimed by the same fragmentainer - one verdict per line, not one per
                // word. Cached per line because a box commonly has several words on the same line (an
                // ordinary run of text), and the verdict does not depend on which of them is being asked.
                Dictionary<CssLineBox, bool>? lineClaims = null;

                for (var i = 0; i < box.Words.Count; i++)
                {
                    var word = box.Words[i];

                    // A word on a line this pass discarded belongs to the next fragmentainer, whatever
                    // position it is still carrying from the attempt that was abandoned.
                    if (word.AwaitsTheNextFragmentainer) continue;

                    if (!TryGetWordRect(box, i, snapshot, out var rect)) continue;
                    var shiftedRect = Shifted(rect);

                    bool claims;

                    if (word.Line is { } line && rectangles.TryGetValue(line, out var lineRect))
                    {
                        if (lineClaims is null || !lineClaims.TryGetValue(line, out claims))
                        {
                            var ownRect = Displaced(Shifted(lineRect), shift);
                            var aggregateRect = Displaced(Shifted(AggregateLineRect(line, snapshot, lineRect)), shift);
                            var lineTop = ownRect.Top + InkRiseAboveLineTop(box, line, lineRect, snapshot);
                            claims = ClaimsLine(ownRect, aggregateRect, slot.Index, region, isFixed, lineTop,
                                    snapshot is null && capture is null ? box : null)
                                && ReachesIntoItsStrip(ownRect, displacement);
                            (lineClaims ??= [])[line] = claims;
                        }
                    }
                    else
                    {
                        // Two cases reach here, neither of them a line's worth of real content losing the
                        // per-line grouping this PR establishes: an outside ::marker's own phantom word
                        // (CssBoxMarker.PerformLayoutImp positions it directly rather than flowing it onto
                        // any of its owner's line boxes - see CssRect.Line's remarks), and a trailing
                        // forced break's own line, which DropATrailingForcedBreaksOwnLine removes from
                        // blockBox.LineBoxes before this box ever gets a Rectangles[line] entry for it -
                        // the break word itself is left in box.Words with a Line that no longer names a
                        // line the block still has, and it carries no ink (CssRect.IsLineBreak) for the
                        // fragmentainer choice to matter to. Either way, fall back to the word's own
                        // rectangle exactly as before this box gained line-based membership.
                        claims = ClaimsWord(Displaced(shiftedRect, shift), slot.Index, region, isFixed);
                    }

                    // A formula holding only elements out of its flow has no size, and a rectangle of none overlaps no band: the point it sits at decides, so that the
                    // elements drawn where their offsets put them have a fragment to hang from.
                    if (!claims && !isFixed && capture is null && box is CssBoxMath { HasOutOfFlowElements: true }
                        && shiftedRect.Height <= BandOverlapEpsilon && shiftedRect.Top + shift >= region.Top - BandOverlapEpsilon && shiftedRect.Top + shift < region.Bottom)
                        claims = true;

                    // Asked only of a word nothing has claimed: it is a pure query, and `|=` ran it for every word of every captured
                    // box - its row scan copies a list of these (large) records per holder, which was a fifth of a multi-column
                    // document's allocation.
                    if (!claims && !isFixed && capture is { } holder && IsOverflowNoColumnClaims(box, i, holder, slot.Index))
                    {
                        claims = true;
                    }

                    if (claims && !region.YieldsToEarlierColumn(box, Displaced(shiftedRect, shift))
                        && !(capture is { } own && StartsInAnotherInstance(box, i, own, slot.Index))
                        // A float no column holds is read live, and a container with a fragment in each of several outer columns is walked
                        // once per fragment: the box has one position, so a word of it is drawn by the first fragment that claims it.
                        && !(capture is null && IsInAFloat(box) && !_liveFloatWordsThisWalk.Add((box, i))))
                        words.Add(new TextFragment(Localize(shiftedRect, originY), word));
                }
            }

            var children = RentChildren();

            // Almost every box is ordinary content: not a rowspan placeholder and holding no captured instance at this slot,
            // so what ChildrenOf would yield is just the shared ordinary walk. Done here as a plain loop, since the iterator
            // costs a state machine and its closure per call, for every box visited, to say that.
            if (ReferenceEquals(box, _decorationOnly))
            {
                // A rowspan cell's decoration strip: its content is built once, elsewhere (AddRowSpanningCell).
                words.Clear();
            }
            else if (box is not CssSpacingBox
                && !(_capturedInstances.TryGetValue((box, slot.Index), out var heldHere) && heldHere.Count > 0))
            {
                for (var i = OrdinaryChildrenStart(box, slot); i < box.Boxes.Count; i++)
                {
                    var childBox = box.Boxes[i];

                    if (!OrdinaryChildIsVisited(box, childBox, snapshot, slot, capture)) continue;

                    // A child that cannot be relied on makes this box unreliable too: the observation is
                    // about the whole subtree, so it is only as good as its weakest member.
                    var childPrunable = true;

                    if (childBox.IsRowSpanningCell)
                    {
                        AddRowSpanningCell(childBox, box, snapshot, slot, capture, instance,
                            ref hasPrintableContent, ref childPrunable, displacement, fixedOffset, children);
                        contiguous &= childPrunable;
                        continue;
                    }

                    var childDraft = BuildDraft(
                        childBox, snapshot, slot, capture, instance,
                        ref hasPrintableContent, ref childPrunable, displacement, fixedOffset);

                    contiguous &= childPrunable;

                    if (childDraft is not null)
                        children.Add(childDraft);
                }
            }
            else
            {
                foreach (var (childBox, childSnapshot, childCapture, childInstance)
                         in ChildrenOf(box, snapshot, slot, capture, instance))
                {
                    var childPrunable = true;

                    if (childBox.IsRowSpanningCell)
                    {
                        AddRowSpanningCell(childBox, box, childSnapshot, slot, childCapture, childInstance,
                            ref hasPrintableContent, ref childPrunable, displacement, fixedOffset, children);
                        contiguous &= childPrunable;
                        continue;
                    }

                    var childDraft = BuildDraft(
                        childBox, childSnapshot, slot, childCapture, childInstance,
                        ref hasPrintableContent, ref childPrunable, displacement, fixedOffset);

                    contiguous &= childPrunable;

                    if (childDraft is not null)
                        children.Add(childDraft);
                }
            }

            // The rowspan cells among this group's rows built in parts out of their own row (AddRowSpanningCell).
            if (_rowSpanningCellPartsThisWalk.Count > 0 && _rowSpanningCellPartsThisWalk.Remove(box, out var spanningParts))
                PlaceRowSpanningCellParts(spanningParts, children);

            // A box with no per-line rectangles still needs its bounds tested somewhere, and the draft has to
            // exist for that test to be run at all. Only its *current* bounds are available here, which is
            // exact for every box whose height is settled by the pass that freezes this slot - and a box whose
            // height is not settled is one that continues into a later fragmentainer, which by construction has
            // content of its own in this one.
            //
            // A box whose own bounds are not reliable membership evidence (CssBox.NeedsAClaimedWordToEstablishMembership -
            // an outside ::marker of a genuine list item, whose position and its one word's claimed-here
            // status can disagree after an abandoned column-fill attempt, issue #483) can only be "here"
            // through that word, not through UsesOwnBounds alone - which stays true regardless, since
            // RectOf still needs it to size the fragment once that word has genuinely been claimed here.
            var ownBoundsCoverRegion = usesOwnBounds && !CssBox.NeedsAClaimedWordToEstablishMembership(box)
                && region.Contains(Displaced(Shifted(BoundsOf(box, snapshot)), shift))
                // In a sliced row, a cell whose rest is stated apart reaches into the next strip's page only behind the repeated header, where the
                // strip is not drawn. What is drawn there is the part stated for it.
                && !(displacement is { } strip && _continuationShells.ContainsKey(box) && ShellIn(box, region, shift, strip.Band) is not null);

            if (lines.Count == 0 && words.Count == 0 && children.Count == 0 && !ownBoundsCoverRegion)
            {
                // A shell continues a fragment; it never invents one. Requiring the box to already hold a
                // frozen fragment somewhere is what keeps this from changing _frozen membership, and so
                // from changing which frozen slots are emitted a second time - see the invariant
                // "which drafts exist decides whether a frozen slot is emitted again". The set is
                // monotone and the fragmentainer a box began in is always frozen before the one it
                // continues into is emitted, so this never rejects a shell that should stand.
                if (!HasAnEarlierFragment(box, region) || ShellIn(box, region, shift, displacement?.Band) is not { } stated)
                {
                    // Nothing here. Two quite different things can make that a fact about the box
                    // rather than about where the walk happens to be, and one of them has to hold:
                    //
                    //  - it is already frozen, so it is BEHIND the layout frontier: it has had its
                    //    fragments, they were contiguous, and this slot is past them; or
                    //  - layout has never written to it at all, so it is AHEAD of the frontier and holds
                    //    no positioned content anywhere yet.
                    //
                    // What is excluded is the box in between - reached, laid out, and simply not here -
                    // whose content may be in a slot this same EmitPass range is about to freeze.
                    //
                    // The offer is provisional: RecordEmptyObservations makes the final call once the
                    // slot is fully walked, because one box can be visited several times in one slot.
                    if (ownPrunable && contiguous && !_pruningSuspended
                        && (_frozen.Contains(box) || box.NeverTouchedThisLayout))
                    {
                        _emptyHereThisSlot.Add(box);
                    }

                    subtreePrunable &= contiguous;
                    ReleaseScratch(lines, words, children);
                    return null;
                }

                shellRect = stated;

                // One whole-box rectangle by construction: a shell holds no content, so there are no
                // per-line rectangles for it to be a set of.
                usesOwnBounds = true;
            }
            // An absolutely positioned box placed against the bottom of a cell that finished on an earlier page lands on the page the cell's row
            // ends on. It is not the cell's content (CSS 2.1 §10.6.3), so the cell's fragment there is still the one layout stated, not the
            // positioned box's own extent.
            else if (lines.Count == 0 && words.Count == 0 && !ownBoundsCoverRegion && HasAnEarlierFragment(box, region)
                     && ShellIn(box, region, shift, displacement?.Band) is { } statedAroundPositionedBoxes)
            {
                shellRect = statedAroundPositionedBoxes;
                usesOwnBounds = true;
            }

            // A box that genuinely holds content here - real children, not the pure-shell case just above -
            // whose own declared bounds may not reach far enough to cover it: not a captured instance
            // (that case is handled below via BoundsEndAtItsContent's other arm), but a page-grid box whose
            // Width/Height an item-content commit pass pinned before the content that overflows past them was
            // known (ItemContentCommit.CommitLayout pins a flex/grid item's content-box size once, on its
            // first, fresh commit, and never revisits it on a later, resumed one - see its own remarks). Its
            // content still fragments and lands in later slots regardless, so this fragment's decoration is
            // extended from what it actually holds here, the same way a captured instance's continuing box
            // already is. This applies only to a box known to have gone through that pin; an ordinary
            // author-declared definite height remains the used height when content overflows it (CSS 2.1
            // §10.6.3). Within the pinned case the extension is unconditional whenever there is real content,
            // not only when the box's own bounds miss this region entirely - a pinned box's declared bounds
            // can still land a sliver inside the right region while the bulk of what it actually holds here
            // runs well past that sliver (ExtentOf only ever grows the bottom, so this is a no-op wherever the
            // box's own bounds already reach far enough on their own). Closes issue #569.
            var boundsEndAtContentOnThePageGrid = shellRect is null && usesOwnBounds
                && capture is null && box.ItemContentSizeEverPinned
                // Only a box whose height came from its content: a definite author height is the used height whatever the content does (CSS 2.1 section
                // 10.6.3), so content that overflows it is overflow, not part of the box, and its background and border stay at the box's own size. Nor does
                // content past a flex-shrunk item (section 9.7) or past a clip (`overflow: hidden`, which makes the pinned size the item's real one) grow it.
                && !(box.HeightBeforeItemPin is { } authoredHeight && CssValueParser.IsValidLength(authoredHeight))
                && !box.ShrunkByFlexBelowContent
                // A definite max-height caps the used height the same way (CSS 2.1 section 10.7; Flexbox 1 section 9.7 clamps the item to it before
                // laying it out), so content past it is overflow. The item was measured with the cap already applied, so the shrink test above never
                // sees the content that exceeds it.
                && !CssValueParser.IsValidLength(box.MaxHeight)
                && box.OverflowY.Value == Css.Overflow.Visible
                && (children.Count > 0 || words.Count > 0);

            // A shell is backgrounds and borders and nothing else, which CSS Paged Media Level 3 §3.2
            // excludes from printable content by name - so it can never on its own make a slot into a page.
            if (shellRect is null && !hasPrintableContent && IsPrintableContentIn(box, snapshot, isFixed, slot))
                hasPrintableContent = true;

            _frozen.Add(box);

            // This box does hold something here. Recorded because one box can be reached more than once
            // in a single slot - once per multi-column column, once per repeating-header proxy, and a
            // rowspan cell once per row it spans - so an earlier visit finding nothing says nothing
            // about the slot as a whole. RecordEmptyObservations subtracts this set from the empty one.
            if (!_pruningSuspended) _producedSomethingThisSlot.Add(box);

            subtreePrunable &= contiguous;

            var draft = new Draft(
                new FragmentKey(box, instance, capture?.Self,
                    capture is { DetachedSourceRoot: not null } ? capture.Value.Self : null),
                box, slot, region, snapshot, originY);

            draft.Adopt(lines, words, children);
            draft.IsFixed = isFixed;
            draft.IsMonolithic = MonolithicContent.IsMonolithicForFragmentation(box);
            draft.UsesOwnBounds = usesOwnBounds;
            draft.ShellRect = shellRect;
            draft.ConfinedTo = displacement?.Band;
            draft.Shift = shift;
            draft.DisplacementRoot = displacement?.Root;
            draft.FixedOffsetX = fixedOffset.Dx;
            draft.FixedOffsetY = fixedOffset.Dy;
            draft.FixedSizeDeltaWidth = fixedSizeDelta.DeltaWidth;
            draft.FixedSizeDeltaHeight = fixedSizeDelta.DeltaHeight;
            draft.InlineExtentDeltaWidth = inlineExtentDeltaWidth;
            var continuingCapture = capture is { } instanceCaptured && instanceCaptured.Continuing.Contains(box);
            draft.BoundsEndAtItsContent = boundsEndAtContentOnThePageGrid || continuingCapture;
            draft.BoundsStatedByACapturedContinuation = continuingCapture;

            // Which of the box's block-axis edges are its own, from the two records that state it: the pass's
            // own resumption chain for the page grid, and the captured instance's carry sets for a column.
            // Both are consulted for a captured fragment, because a box can resume a *page* into a column -
            // the first column of a slot has no previous column to have carried it.
            var passKey = new FragmentKey(box, 0);

            draft.ContinuedFromThePrevious = _continuedFrom.Contains((passKey, slot.Index))
                || (capture?.ContinuedFrom.Contains(box) ?? false);
            draft.ContinuesIntoTheNext = _continuesInto.Contains((passKey, slot.Index))
                || (capture?.Continuing.Contains(box) ?? false);

            ReleaseScratch(lines, words, children);
            return draft;
        }

        // The lists BuildDraftCore gathers a box's rectangles, words and child drafts in. It is recursive - a box's children are built
        // while its own lists are still being filled - so they are taken from stacks, not one field each; a draft keeps arrays copied
        // from them (Draft.Adopt), which is what lets the lists be handed to the next box instead of grown from nothing again.
        // A path that forgets to give them back costs only the allocation it saved.
        private readonly Stack<List<(CssLineBox Line, Rect Rect)>> _lineScratch = new();
        private readonly Stack<List<TextFragment>> _wordScratch = new();
        private readonly Stack<List<Draft>> _childScratch = new();

        private List<(CssLineBox Line, Rect Rect)> RentLines() => _lineScratch.Count > 0 ? _lineScratch.Pop() : [];

        private List<TextFragment> RentWords() => _wordScratch.Count > 0 ? _wordScratch.Pop() : [];

        private List<Draft> RentChildren() => _childScratch.Count > 0 ? _childScratch.Pop() : [];

        private void ReleaseScratch(List<(CssLineBox Line, Rect Rect)> lines, List<TextFragment> words, List<Draft> children)
        {
            lines.Clear();
            words.Clear();
            children.Clear();

            _lineScratch.Push(lines);
            _wordScratch.Push(words);
            _childScratch.Push(children);
        }

        /// <summary>
        /// Whether the fragmentainer of pagination slot <paramref name="slotIndex"/> claims a line's worth
        /// of content at <paramref name="rect"/> - <paramref name="rect"/> being <c>box.Rectangles[line]</c>,
        /// the calling box's own portion of one physical line, per css-break-3 §4.1's line box being an
        /// indivisible break unit. <paramref name="aggregateRect"/> is the union of <i>every</i> box's own
        /// portion of that same physical line (see <see cref="AggregateLineRect"/>) - equal to
        /// <paramref name="rect"/> whenever the calling box is the only one with content on the line, and
        /// otherwise the wider rectangle the whole line actually occupies. <see cref="ClaimsWord"/> is the
        /// same test asked of a single word's own rectangle instead, for the one case a word has no owning
        /// line to ask this through (see <see cref="CssRect.Line"/>'s remarks) - it has no sibling content
        /// to aggregate either, so it passes its own rectangle for both parameters.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Issue <see href="https://github.com/jhaygood86/PeachPDF/issues/1184">#1184</see>: the
        /// monolithic tie-break below is asked of the whole line, not of this one box.</b> Two ordinary
        /// sibling inline boxes - or an ordinary run of text beside a replaced element - can share one
        /// physical line while having very different heights of their own (a huge <c>font-size</c> on one
        /// span, an ordinary one on the next). Judged only on <paramref name="rect"/>, the oversized box
        /// would be clipped to the band its own top starts in (the paragraph below), while an ordinary
        /// sibling - never itself oversized - would be judged, and placed, purely on its own position,
        /// which for baseline-aligned content can fall in a completely different band. That split one
        /// physical line across two fragmentainers, contradicting §4.1's own rule that a line box breaks as
        /// one unit. Asking <c>FitsNoFragmentainer</c> of <paramref name="aggregateRect"/> first - the
        /// line's own extent, not this box's share of it - means every box sharing an oversized line agrees
        /// on the one fragmentainer that claims all of it, the same way a single oversized box already did
        /// when it was alone on its line (<see href="https://github.com/jhaygood86/PeachPDF/issues/484">#484</see>).
        /// </para>
        /// <para>
        /// Deliberately not folded into <see cref="HtmlContainerInt.SlotStartingAt"/>'s ordinary test below:
        /// <paramref name="aggregateRect"/>'s <c>FitsNoFragmentainer</c> question is asked and answered
        /// <i>before</i> anything reads <paramref name="rect"/> at all, because a box whose own portion
        /// overlaps this fragmentainer not at all (an ordinary sibling positioned entirely past the boundary
        /// the oversized box straddles) would otherwise fail <c>region.Contains(rect)</c> before ever
        /// reaching a test keyed on its own dimensions - exactly the failure mode #1184 reports. Once the
        /// line is oversized, membership is decided on <paramref name="aggregateRect"/> alone;
        /// <paramref name="rect"/> is not consulted at all for that box on that line.
        /// </para>
        /// <para>
        /// <b>The <c>FallsPast</c> tie-break below is a rescue for a line whose nominal slot is
        /// unreachable, never a bonus claim on top of one already rightfully made
        /// (<see href="https://github.com/jhaygood86/PeachPDF/issues/1047">#1047</see>).</b> It exists for
        /// issue #1054: a negative <c>line-height</c> can let a line's ink escape above
        /// <see cref="HtmlContainerInt.SlotStartingAt"/>'s own idea of where the line starts, so far that
        /// <paramref name="rect"/>'s nominal slot is one an earlier, already-frozen
        /// <see cref="EmitPass"/> closed out before this line was even laid out - unreachable, not merely
        /// disagreeing, so the ordinary test at <paramref name="slotIndex"/> == that nominal slot can never
        /// fire and the line would otherwise be claimed by no one at all. Granting the *actually correct*
        /// slot (the one this whole call is being asked about) a claim via <see cref="HtmlContainerInt.FallsPast"/>
        /// is the fix for that - but nothing about <c>FallsPast</c> on its own can tell that rescue apart
        /// from the shape <see href="https://github.com/jhaygood86/PeachPDF/issues/1200">issue #1200</see>'s
        /// per-slot word-claim ledger found: a live line that <i>already</i> received its rightful claim from
        /// the ordinary test at an earlier slot in the very same multi-slot <see cref="EmitPass"/> sweep, and
        /// then falls past its own band for an unrelated reason (<c>CssBox.TryRestartAt</c>'s keep-with-next
        /// restart leaving an enclosing <c>break-inside:avoid</c> box's <c>CanBeLaidOutAgain</c> measuring a
        /// phantom gap and falling back to <c>TranslateForEarlyBreak</c>'s blind shift, among three further
        /// independently-diagnosed shapes - a table rowspan continuation, a multi-column no-progress
        /// backstop, a flex/grid wrapping column). <see cref="_currentPassFromSlot"/> is what tells the two
        /// apart: the nominal slot is genuinely unreachable only when it lies strictly before the current
        /// sweep's own <c>fromSlot</c> - anything this sweep's own ordinary test could still (or already)
        /// answer for lies at or after <c>fromSlot</c> by construction, so a nominal slot in that range means
        /// some slot in *this* sweep either already claimed the line correctly or will when its own turn
        /// comes, and a claim here would be the bonus #1047's shape grants rather than a rescue. #1054's own
        /// nominal slot is always strictly behind the single-slot sweep that rescues it (closed out by a
        /// wholly separate, earlier pass), so this comparison allows it while excluding #1047's shape - a
        /// later slot in a sweep whose own <c>fromSlot</c> already, correctly, claimed the line. Every one of
        /// those four defects is worth fixing at the place that leaves a line further from its band than it
        /// should be; none of them makes "this line already fell past its own band" reason enough for a
        /// second fragmentainer to draw it too.
        /// </para>
        /// <para>
        /// <see cref="FragmentRegion.Contains"/> and <see cref="HtmlContainerInt.SlotStartingAt"/> are
        /// intersected rather than either standing alone, and that remains deliberate: the region is also
        /// the inline-axis test that tells one multi-column column from another, which no page-grid slot
        /// index can speak to, and <see cref="PageGeometryTable.PageIndexOf"/> clamps everything above the
        /// first band's top into slot 0 — so asked alone it would hand slot 0 every word a pass has not
        /// positioned yet, which is <see href="https://github.com/jhaygood86/PeachPDF/issues/433">#433</see>
        /// arriving by another route (measured: 404 boxes frozen into the first slot's first emission where
        /// 100 belong there). Intersecting the two can only ever <i>remove</i> a claim, never invent one -
        /// the tie-break is the one narrow, explicitly-gated exception to that.
        /// </para>
        /// <para>
        /// Fixed content is exempt from every test below. It repeats at unshifted document coordinates in
        /// every slot, so the one slot its own Y falls in would name a single page instead of all of them.
        /// </para>
        /// </remarks>
        private bool ClaimsLine(
            Rect rect, Rect aggregateRect, int slotIndex, FragmentRegion region, bool isFixed, double lineTop,
            CssBox? slicedContentOwner = null)
        {
            // Fixed content repeats at unshifted document coordinates in every slot, so the one slot its
            // own Y falls in would name a single page instead of all of them - exempt from every test below,
            // exactly as before #1184 (isFixed content never reached the aggregate question, since it is
            // not subject to fragmentainer relocation at all).
            if (isFixed) return region.Contains(rect);

            if (MonolithicContent.FitsNoFragmentainer(aggregateRect.Height, 0, 0, container))
            {
                return region.Contains(aggregateRect)
                    && container.SlotStartingAt(aggregateRect.Top) == slotIndex;
            }

            if (!region.Contains(rect)) return false;

            // The line box's own top rather than the ink's (see InkRiseAboveLineTop), unless most of the ink lies
            // above the page that top names. A heading whose 13pt glyphs rise 1.5pt above its 12pt line box
            // belongs to the page its line box is on. A padded `vertical-align: top` inline-block's words are
            // drawn over its padding, a whole padding above the line top the flow recorded, so near a page foot
            // their ink is on one page and the line top on the next: claimed by the next page, the line was drawn
            // there almost wholly above its band and clipped away (at one page height, all but 0.25pt of it).
            // Asking which page holds more of the ink, not whether any of it reaches the line top's page, keeps
            // a sliver of overshoot from deciding.
            var claimTop = lineTop;
            if (lineTop > rect.Top)
            {
                var lineTopPageTop = container.PageTopOf(container.SlotStartingAt(lineTop));
                if (rect.Top < lineTopPageTop && lineTopPageTop - rect.Top > rect.Bottom - lineTopPageTop)
                    claimTop = rect.Top;
            }

            var nominalSlot = container.SlotStartingAt(claimTop);

            if (nominalSlot == slotIndex) return true;

            // A line of content layout could not move (§4.4: "the UA may also fragment the contents of monolithic
            // elements by slicing the element's graphical representation") is drawn by every page it overlaps,
            // each showing its own part, so the part past the foot of one page is not lost. Layout moves every
            // other straddling line to the next page, so only a line that still straddles is sliced.
            if (slotIndex > nominalSlot && slicedContentOwner is not null && StraddlesIntoNominalBand(rect, claimTop)
                && IsInSlicedContent(slicedContentOwner, container.BandStartingAt(claimTop)))
            {
                return true;
            }

            // The #1054 rescue only, never a #1047-shaped bonus claim - see this method's own remarks.
            // The nominal slot is genuinely unreachable (rather than merely a slot this same sweep already
            // claimed it at, or will) only when it lies strictly before the sweep's own fromSlot. Outside of
            // a multi-slot EmitPass sweep, _currentPassFromSlot is null and the comparison is skipped,
            // preserving the tie-break for a lone CatchUpStaleSlotsBehind/Finish-replay/
            // EmitReservedBlankSlots re-emission exactly as before.
            return (_currentPassFromSlot is not { } fromSlot || nominalSlot < fromSlot)
                && HtmlContainerInt.FallsPast(rect.Bottom, container.BandStartingAt(claimTop))
                && !MonolithicContent.FitsNoFragmentainer(rect.Height, 0, 0, container);
        }

        /// <summary>
        /// Whether <paramref name="rect"/> overlaps the band the page of <paramref name="claimTop"/> holds
        /// by more than the band-overlap tolerance, so that it genuinely runs on from it into a later band
        /// rather than merely sitting beside the boundary.
        /// </summary>
        private bool StraddlesIntoNominalBand(Rect rect, double claimTop)
        {
            var band = container.BandStartingAt(claimTop);

            return Math.Min(rect.Bottom, band.Bottom) - Math.Max(rect.Top, band.Top) > HtmlContainerInt.PageBoundaryEpsilon
                   && rect.Bottom > band.Bottom;
        }

        /// <summary>
        /// Whether <paramref name="box"/> sits in content layout lays out whole and slices where it crosses a
        /// page boundary: a scroll container or replaced box kept monolithic (<see cref="MonolithicContent.IsMonolithic"/>)
        /// or an inline-block or inline-table (css-break-3 §4.1), at or above <paramref name="box"/>, whose own
        /// bottom lies below <paramref name="band"/>'s foot.
        /// </summary>
        private static bool IsInSlicedContent(CssBox box, PageBand band)
        {
            for (var ancestor = box; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if ((MonolithicContent.IsMonolithic(ancestor)
                        || ancestor.DerivedStyle.ActualDisplay is Keywords.InlineBlock or Keywords.InlineTable)
                    // Only a box that itself runs past the foot is sliced. Ink that overflows a box lying wholly
                    // above the foot (an inline-block with `line-height: 0` and large type) is not part of any
                    // box that crosses it, and a second page drew its last points of ink: the word counted twice.
                    && ancestor.ActualBottom > band.Bottom + HtmlContainerInt.PageBoundaryEpsilon)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// How far <paramref name="lineRect"/> — one box's own rectangle on <paramref name="line"/> — starts
        /// above the line box itself, or zero when it does not.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A glyph taller than its <c>line-height</c> has a negative half-leading, so its ink rises above
        /// the line box the flow placed (CSS 2.1 §10.8.1). A line moved to a page's top by a break then has
        /// ink a point or two above the boundary, and asked by that ink the line's nominal slot is the page
        /// it left — which never reaches the box, since the block holding the line starts on the next one.
        /// The line was drawn on no page: a heading in 13pt type on a 12pt line, at a card's first line.
        /// </para>
        /// <para>
        /// Measured against the box's own live rectangle rather than read as a coordinate, so the shift
        /// and displacement already applied to that rectangle carry over unchanged. Zero for a snapshot:
        /// the live line box describes the last layout, not the captured copy.
        /// </para>
        /// </remarks>
        private static double InkRiseAboveLineTop(CssBox box, CssLineBox line, Rect lineRect, BoxGeometrySnapshot? snapshot)
        {
            if (line.FlowTop is not { } flowTop) return 0;

            if (snapshot is null) return Math.Max(0, flowTop - lineRect.Top);

            // A captured copy reads the rise off the live pair instead: how far the ink rises above the line is a
            // property of the line (its glyphs against its line-height), the same wherever the line sits, so the
            // difference of the live line box's two tops carries over to the copy even though neither top does.
            // Left at zero, the slot that walks the live line takes its flow top (the line begins just below a
            // page's top edge) while the slot that walks the captured column takes the ink's (just above it), the
            // two name different pages, and neither claims the line: a heading in a column that began less than a
            // point above the foot was drawn on no page.
            return box.Rectangles.TryGetValue(line, out var live) ? Math.Max(0, flowTop - live.Top) : 0;
        }

        /// <summary>
        /// Whether the fragmentainer of pagination slot <paramref name="slotIndex"/> claims the word at
        /// <paramref name="rect"/> - the same test as <see cref="ClaimsLine"/>, asked of a single word's
        /// own rectangle rather than its line's. Reached only for a word with no owning
        /// <see cref="CssRect.Line"/> to ask the line-based question through - in practice, an outside
        /// <c>::marker</c>'s own phantom word (see <see cref="CssRect.Line"/>'s remarks) - so this is
        /// exactly this engine's pre-line-based-membership behavior, preserved for that one case. There is
        /// no sibling content to aggregate for a word with no line of its own, so <paramref name="rect"/>
        /// stands in for both of <see cref="ClaimsLine"/>'s rectangle parameters.
        /// </summary>
        private bool ClaimsWord(Rect rect, int slotIndex, FragmentRegion region, bool isFixed) =>
            ClaimsLine(rect, rect, slotIndex, region, isFixed, rect.Top);

        /// <summary>
        /// The union of every box's own portion of physical line <paramref name="line"/> -
        /// <c>RectanglesOf(box, snapshot)[line]</c> for every distinct box <see cref="CssLineBox.Words"/>
        /// names an owner of - in the same (unshifted, undisplaced) coordinate space as
        /// <paramref name="seed"/>, which is the calling box's own entry for this line and is included
        /// whether or not the walk below happens to revisit it.
        /// </summary>
        /// <remarks>
        /// Built from <see cref="CssLineBox.Words"/> rather than the line's own live
        /// <see cref="CssLineBox.Rectangles"/> dictionary so it reads every box's portion through the same
        /// snapshot-aware accessor (<see cref="RectanglesOf"/>) every other membership question in this
        /// file uses - correct for a repeated table header/footer's own captured geometry, not only for the
        /// live tree. A box that shares this physical line but has no entry of its own in a given snapshot
        /// (not itself held by it) is simply skipped, the same "can only remove a claim, never invent one"
        /// posture the rest of this file takes.
        /// </remarks>
        private static Rect AggregateLineRect(CssLineBox line, BoxGeometrySnapshot? snapshot, Rect seed)
        {
            double left = seed.Left, top = seed.Top, right = seed.Right, bottom = seed.Bottom;

            HashSet<CssBox>? visited = null;

            foreach (var word in line.Words)
            {
                var owner = word.OwnerBox;

                visited ??= [];
                if (!visited.Add(owner)) continue;

                if (!RectanglesOf(owner, snapshot).TryGetValue(line, out var ownRect)) continue;

                left = Math.Min(left, ownRect.Left);
                top = Math.Min(top, ownRect.Top);
                right = Math.Max(right, ownRect.Right);
                bottom = Math.Max(bottom, ownRect.Bottom);
            }

            return Rect.FromLTRB(left, top, right, bottom);
        }

        /// <summary>
        /// Whether <paramref name="landed"/>, a line in a run sliced across bands, belongs to the strip of the run this
        /// fragmentainer shows: it starts in the strip, or reaches into it from above by more than the band-overlap
        /// tolerance. Always true outside such a run.
        /// </summary>
        /// <remarks>
        /// A cell lets a line end up to <see cref="HtmlContainerInt.PageBoundaryEpsilon"/> past the band's foot without
        /// stopping (<see cref="HtmlContainerInt.FallsPast"/>), so the cell's padding and border alone can make its row
        /// one no band holds, which is sliced. Displaced under the next band's repeated header, that line lands a sliver
        /// inside the next strip, and was drawn by both bands: clipped to the sliver on the second, but extracted twice.
        /// A line starting inside the strip is the strip's however short it is, and one running past its foot is the later
        /// strip's question; but one starting at or past the foot is not this strip's at all. The strip is the band less the
        /// repeated footer's room, so a line below it can still lie inside the band the membership test asks about, and
        /// claiming it here as well drew the text after a 732pt svg on two pages (#1325).
        /// </remarks>
        /// <param name="landed">the line's rectangle, displaced to where it draws here</param>
        /// <param name="displacement">the displacement in force here, or null outside a sliced run</param>
        private static bool ReachesIntoItsStrip(Rect landed, (CssBox Root, double Shift, Rect Band)? displacement) =>
            displacement is not { Band: var strip }
            || (landed.Top >= strip.Top
                || Math.Min(landed.Bottom, strip.Bottom) - strip.Top > HtmlContainerInt.PageBoundaryEpsilon)
            && landed.Top < strip.Bottom - HtmlContainerInt.PageBoundaryEpsilon;

        /// <summary>
        /// <paramref name="rect"/> where a displacement puts it — the rectangle every membership question
        /// is asked of, since a displaced box lands somewhere its own geometry does not say.
        /// </summary>
        /// <param name="rect">the box's own rectangle, in document space</param>
        /// <param name="shift">how far lower it draws in the fragmentainer being built</param>
        private static Rect Displaced(Rect rect, double shift) =>
            shift == 0 ? rect : new Rect(rect.X, rect.Y + shift, rect.Width, rect.Height);

        /// <summary>
        /// The clip an <c>overflow: hidden</c> ancestor imposes on <paramref name="box"/>, in this
        /// fragment's local space, or null when nothing on its containing-block chain clips.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The chain is walked here rather than at paint time for one reason: a box can be shown at more
        /// than one place in a document. A repeated table header is one source subtree standing in for
        /// every page's <see cref="CssProxyBox"/>, so its live boxes carry only whichever page positioned
        /// them last, and a clip read off them lands a page away and culls the whole repeated row. This
        /// walk holds that page's own <see cref="BoxGeometrySnapshot"/>, so it can resolve the clip
        /// against the position this fragment was actually built at.
        /// </para>
        /// <para>
        /// A box outside the snapshot is read live, which is correct: the only boxes whose live geometry
        /// is stale are the ones inside a proxied subtree, and those are exactly the ones the snapshot
        /// holds. For in-flow content that is also all the walk can reach —
        /// <c>CssLayoutEngineTable.RemoveHeaderFooterFromTree</c> detaches the source row-group, so the
        /// chain ends there. An out-of-flow positioned box inside it can leave the subtree
        /// (<see cref="DomUtils.ClippingContainingBlockOf"/> climbs through the detachment), but only to
        /// its own containing block outside the table, which is not proxied and so is read live correctly.
        /// </para>
        /// </remarks>
        private (Rect Rect, BorderRadii? Radii, Rect BorderBox, bool AxisOpen)? OverflowClipOf(
            CssBox box, BoxGeometrySnapshot? snapshot, FragmentRegion region, double originY, double shift, Rect? band)
        {
            var containingBlock = DomUtils.ClippingContainingBlockOf(box);

            while (containingBlock is not null)
            {
                if (DomUtils.ClipsItsOverflow(containingBlock))
                {
                    var borderBoxRect = WithStatedContinuation(ClipSourceBoundsOf(containingBlock, snapshot), containingBlock, region, shift, band);
                    var (clipRect, radii, axisOpen) = RenderUtils.OverflowClipGeometryOf(containingBlock, borderBoxRect);
                    return (Localize(clipRect, originY), radii, Localize(borderBoxRect, originY), axisOpen);
                }

                var next = DomUtils.ClippingContainingBlockOf(containingBlock);
                if (ReferenceEquals(next, containingBlock)) return null;
                containingBlock = next;
            }

            return null;
        }

        /// <summary>
        /// <paramref name="bounds"/>, reaching to the end of the continuation layout stated for <paramref name="box"/> where one is in
        /// <paramref name="region"/>: a table cell that finished on an earlier page, whose own bounds end there (<see cref="_continuationShells"/>).
        /// </summary>
        /// <remarks>
        /// The whole cell rather than the part stated here, so that its borders and corners are taken off at its real ends and not at a page edge.
        /// Clipped to its own bounds alone, a box placed against the bottom of an <c>overflow: hidden</c> cell was drawn on no page. A part beside the
        /// box rather than below it is in another column, where none of the box's content is: a positioned box in it is still where the box is.
        /// </remarks>
        private Rect WithStatedContinuation(Rect bounds, CssBox box, FragmentRegion region, double shift, Rect? band)
        {
            if (ShellIn(box, region, shift, band) is not { } stated || Math.Abs(stated.X - bounds.X) > 0.001) return bounds;

            return new Rect(bounds.X, bounds.Y, bounds.Width, Math.Max(bounds.Height, stated.Bottom - bounds.Y));
        }

        /// <summary>
        /// The instance at <paramref name="index"/>, with its region open on the right when no column of the same row
        /// lies beyond it.
        /// </summary>
        /// <remarks>
        /// A box wider than its column (a table, a long unbreakable word) overflows into whatever lies to its right. Where
        /// that is another column, the column it starts in holds it; where it is past the last column that was filled,
        /// nothing does, and a region bounded at the column's own edge left the overflow in no fragment at all: laid out,
        /// and drawn nowhere. The last column of a row is the one such content belongs to.
        /// </remarks>
        private static CapturedInstance OpenAtTheRightIfLastInItsRow(List<CapturedInstance> instances, int index)
        {
            var instance = instances[index];

            if (instance.Region is not { Left: { } left, Right: { } } region) return instance;

            for (var next = index + 1; next < instances.Count; next++)
            {
                if (instances[next].Region is { Left: { } nextLeft } nextRegion
                    && nextRegion.Top == region.Top && nextLeft > left)
                {
                    return instance;
                }
            }

            return instance with { Region = region with { Right = double.PositiveInfinity } };
        }

        /// <summary>Whether <paramref name="cell"/>'s row is in a <c>thead</c> or <c>tfoot</c> group.</summary>
        private static bool IsInHeaderOrFooterGroup(CssBox cell) =>
            cell.ParentBox?.ParentBox?.DerivedStyle.ActualDisplay is Keywords.TableHeaderGroup or Keywords.TableFooterGroup;

        /// <summary>
        /// A box's children for fragment-building purposes. This is <see cref="CssBox.Boxes"/> for an
        /// ordinary box, filtered to skip any <see cref="CssBox.IsFragmentWalkPlaceholder"/> entry - a
        /// layout-internal marker (e.g. the <see cref="CssProxyBox"/> a repeating table header/footer
        /// leaves behind in its table's own child list) that contributes nothing the fragment walk should
        /// visit directly, because its content is represented by an explicitly recorded
        /// <see cref="CapturedInstance"/> instead - see <see cref="RecordRepeatingGroupInstance"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>A box that owns captured instances yields its children once per instance</b>, each with
        /// that one's captured geometry and its own <see cref="FragmentRegion"/>. For a multi-column
        /// container this is what lets a box split across two columns produce two fragments: the two
        /// differ in the inline axis, which the box's own single <c>Location</c> cannot express and the
        /// captures can. For a repeating group's instance (<see cref="CapturedInstance.DetachedSourceRoot"/>
        /// non-null) there is nothing to filter <see cref="CssBox.Boxes"/> for at all - the whole detached
        /// source subtree is yielded directly, since the entire captured geometry belongs to it.
        /// </para>
        /// <para>
        /// A box already inside a captured instance can still own its own nested captures — a
        /// multi-column container nested inside another one — and <see cref="CapturedInstance.ParentContext"/>
        /// is what tells them apart: a box's inner columns are re-filled once per <i>outer</i> column, so all
        /// of them land under the same <c>(CssBox, Slot)</c> key in <see cref="_capturedInstances"/>, and only the
        /// enclosing capture's own <see cref="CapturedInstance.Self"/> — compared against each candidate's
        /// <see cref="CapturedInstance.ParentContext"/> — says which outer column's fill a given inner
        /// capture belongs to. At the page level (<paramref name="capture"/> null) there is only one outer
        /// instance to begin with, so every capture recorded for the box is its own, unfiltered.
        /// </para>
        /// </remarks>
        private IEnumerable<(CssBox Box, BoxGeometrySnapshot? Snapshot,
            CapturedInstance? Capture, int Instance)> ChildrenOf(
            CssBox box, BoxGeometrySnapshot? snapshot, Slot slot,
            CapturedInstance? capture, int instance)
        {
            // A rowspan placeholder shows the cell that spans into it, which lives in an earlier row.
            // That cell therefore appears in the tree once per row it spans - the fragments are
            // distinct objects, so each is painted in its own place. A header or footer cell whose
            // rowspan reaches into the body is the exception: its fragment under its own row, in the
            // group laid out apart from the body, already holds the whole cell, so showing it again
            // here drew its content twice in the same place.
            if (box is CssSpacingBox spacing && !IsInHeaderOrFooterGroup(spacing.ExtendedBox))
                yield return (spacing.ExtendedBox, snapshot, capture, instance);

            if (_capturedInstances.TryGetValue((box, slot.Index), out var allCaptures) && allCaptures.Count > 0)
            {
                // At the page level every capture recorded for this box is its own. Nested one level
                // deeper, only the captures recorded while the enclosing capture's own column was the one
                // being filled belong to it - see this method's own remarks.
                var fragmentainers = capture is null
                    ? allCaptures
                    : allCaptures.FindAll(f => ReferenceEquals(f.ParentContext, capture.Value.Self));

                if (fragmentainers.Count > 0)
                {
                    for (var i = 0; i < fragmentainers.Count; i++)
                    {
                        var fragmentainer = OpenAtTheRightIfLastInItsRow(fragmentainers, i);
                        if (fragmentainer.DetachedSourceRoot is not null) continue;

                        foreach (var childBox in box.Boxes)
                        {
                            if (childBox.IsFragmentWalkPlaceholder) continue;

                            if (fragmentainer.Geometry.Holds(childBox))
                                yield return (childBox, fragmentainer.Geometry, fragmentainer, i + 1);
                        }
                    }

                    // A detached-source-root capture (a repeating <thead>/<tfoot>'s page instance) stands in
                    // for one specific box.Boxes position - the one RemoveHeaderFooterFromTree took the
                    // group out of - so it has to be interleaved there rather than always emitted ahead of
                    // everything else. A captioned table's own grid decoration box
                    // (CssBox.TableGridDecorationBox) sits earlier in box.Boxes than the header/footer group
                    // did, and must still paint before it or its background covers the header's own text
                    // (issue #1049).
                    //
                    // The anchor is CssProxyBox.SourceIndex, not a proxy's own *current* box.Boxes position:
                    // CreateHeaderProxy/CreateFooterProxy's CssProxyBox constructor always appends the new
                    // proxy to the end of _tableBox.Boxes, so on a table with ordinary rows a proxy's live
                    // position is always after them regardless of the header/footer's real place in the
                    // markup - anchoring to that would (and, in an earlier version of this fix, did) paint a
                    // repeating header after the table's own body rows. SourceIndex is recorded once, before
                    // any proxy exists, from RemoveHeaderFooterFromTree's own IndexOf calls - the header's
                    // against the list with the decoration box already in place (EnsureGridDecorationBoxStructure
                    // runs first) and nothing else removed yet, the footer's against that same list with the
                    // header already taken out - exactly the reverse of the order RestoreStructureFromAnyPreviousRun
                    // already re-inserts them in (ascending SourceIndex, lowest first) to undo this same
                    // detachment on the tree itself; merging here mirrors that.
                    var detachedSourceIndex = FindDetachedSourceIndices(box, fragmentainers);

                    var pendingDetached = new List<(int SourceIndex, int FragmentainerIndex)>();
                    for (var i = 0; i < fragmentainers.Count; i++)
                    {
                        if (fragmentainers[i].DetachedSourceRoot is not null && detachedSourceIndex[i] >= 0)
                            pendingDetached.Add((detachedSourceIndex[i], i));
                    }
                    pendingDetached.Sort((a, b) => a.SourceIndex.CompareTo(b.SourceIndex));

                    var pendingCursor = 0;
                    var originalIndex = 0;
                    var detachedYielded = new bool[fragmentainers.Count];

                    for (var boxIndex = 0; boxIndex < box.Boxes.Count; boxIndex++)
                    {
                        while (pendingCursor < pendingDetached.Count &&
                               pendingDetached[pendingCursor].SourceIndex <= originalIndex)
                        {
                            var fi = pendingDetached[pendingCursor].FragmentainerIndex;
                            yield return (fragmentainers[fi].DetachedSourceRoot!, fragmentainers[fi].Geometry, fragmentainers[fi], fi + 1);
                            detachedYielded[fi] = true;
                            pendingCursor++;
                        }
                        originalIndex++;

                        var childBox = box.Boxes[boxIndex];
                        if (childBox.IsFragmentWalkPlaceholder) continue;

                        // A child no fragmentainer holds was not placed into one — an out-of-flow child, which
                        // css-multicol resolves against the container rather than a column, and which the columns
                        // engine lays out once at the end. It is read live and belongs to the page, exactly as it
                        // did before captured instances existed.
                        if (!HeldByAny(fragmentainers, childBox))
                        {
                            // Inside an outer column the same container is walked once per outer column, and an in-flow
                            // child its inner columns here do not hold is in another outer column's: read live, it was
                            // drawn again at its final position over the page's whole region.
                            if (capture is not null && !childBox.IsExcludedFromFlow) continue;

                            // Held by none of this slot's columns, so read live - which a long container pays for on
                            // every page, once per child, and recursing into each. A child that begins past the top of
                            // the next page cannot show anything here, so it is not visited.
                            //
                            // Strictly past, not at: a box that continues from one column into the next has its
                            // Location moved to where the remainder resumes (CssBox.ResumeInTheNextFragmentainer), so a
                            // paragraph split across this page and the next reports the next page's content top while
                            // its first lines are on this one. Equality is the continuation's signature and has to be
                            // visited. Only a multi-column container's: a table's captured instances (a repeating
                            // header) place its rows by other rules, and skipping its children dropped fragments the
                            // pruning oracle caught. The same guards as the ordinary ahead-of-slot skip apply, minus its
                            // _currentPassIsFinal: this walk is of children no capture claims, whose live geometry is
                            // what places them, and a box that later moves into this page reopens it
                            // (InvalidateFrom) rather than relying on having been visited now.
                            if (capture is null && snapshot is null
                                && box.EstablishesMultiColumnContext
                                && !_forcingUnprunedReferenceWalk
                                && !container.HasOutOfFlowBoxes
                                && !childBox.NeverTouchedThisLayout
                                && !_capturedInstanceOwnerAncestors.Contains(childBox)
                                && !_capturedInstanceOwners.Contains(childBox)
                                && childBox.OwnGeometryTop() > container.PageTopOf(slot.Index + 1) + 1
                                && !SharesAnOversizedLine(childBox))
                            {
                                container.RecordUnheldChildSkipped();
                                continue;
                            }

                            yield return (childBox, snapshot, null, instance);
                        }
                    }

                    // A detached-source-root capture the walk above never reached - no matching proxy left
                    // in box.Boxes at all (SourceIndex unrecorded), or, in principle, a SourceIndex at or
                    // past the end of the table's own current child list (defensive - should not happen,
                    // since the very proxy that recorded a valid SourceIndex is itself always one of
                    // box.Boxes' own entries, so the walk above always reaches far enough to find it) -
                    // still gets painted, appended at the end, rather than silently dropped.
                    for (var i = 0; i < fragmentainers.Count; i++)
                    {
                        if (fragmentainers[i].DetachedSourceRoot is { } sourceRoot && !detachedYielded[i])
                            yield return (sourceRoot, fragmentainers[i].Geometry, fragmentainers[i], i + 1);
                    }

                    yield break;
                }
            }

            // Ordinary content: see OrdinaryChildrenStart / OrdinaryChildIsVisited, which the allocation-free walk in
            // BuildDraftCore shares.
            var startIndex = OrdinaryChildrenStart(box, slot);

            for (var i = startIndex; i < box.Boxes.Count; i++)
            {
                var childBox = box.Boxes[i];

                if (!OrdinaryChildIsVisited(box, childBox, snapshot, slot, capture)) continue;

                yield return (childBox, snapshot, capture, instance);
            }
        }

        /// <summary>
        /// Where <see cref="ChildrenOf"/>'s ordinary-content walk of <paramref name="box"/> begins at <paramref name="slot"/>:
        /// past any leading run of children already confirmed to hold nothing at or before it. Shared by the iterator and
        /// by <c>BuildDraftCore</c>'s own loop, which walks an ordinary box without allocating one.
        /// </summary>
        private int OrdinaryChildrenStart(CssBox box, Slot slot)
        {
            // Ordinary content: start past any leading run of children already individually confirmed to
            // hold nothing at or before this slot, rather than re-checking (and re-yielding a BuildDraft
            // call for) each of them again on every later slot - see CssBox.LiveChildStartFor's own remarks.
            // Safe for the same reason trusting a single box's own mark is: a skipped child was reached and
            // observed empty by an earlier slot's walk, and nothing has written to it since - a write would
            // have discarded both the child's own mark and this box's cursor together
            // (CssBox.DiscardEmittedNothing).
            //
            // Never consulted or advanced while _forcingUnprunedReferenceWalk is live: that walk exists to
            // see every child regardless of any mark (BuildDraft's own pruning check is gated on the exact
            // same flag), and this cursor is derived from the same marks - trusting or updating it here
            // would make the "unpruned" reference walk quietly pruned too, so the parity oracle could never
            // catch this cursor being wrong. Found exactly that way: a first version skipped this guard and
            // dropped real content (MulticolLayoutIntegrationTests' two-flex-items and inside-another-engine
            // cases) with no PruningDiverged exception at all, since both walks were equally wrong.
            var startIndex = 0;

            if (!_forcingUnprunedReferenceWalk)
            {
                startIndex = box.LiveChildStartFor(slot.Index);

                while (startIndex < box.Boxes.Count)
                {
                    var candidate = box.Boxes[startIndex];

                    // A placeholder never earns a mark of its own (it is never visited by BuildDraft at all -
                    // see CssBox.IsFragmentWalkPlaceholder), so advancing past it unconditionally, rather than
                    // stopping the run there, is what lets a repeating header's proxy sit between two "done"
                    // stretches of ordinary rows without pinning the cursor behind it forever. Harmless either
                    // way since a placeholder is filtered out of what is yielded below regardless.
                    if (candidate.IsFragmentWalkPlaceholder) { startIndex++; continue; }

                    // A box that owns captured instances can have genuine gaps in which slots carry one -
                    // a multi-column container nested inside another engine's own fragmenting content (a
                    // table cell that pauses and resumes across pages) can show no instance at one slot and
                    // a real one again at a later slot within the very same box's own span, unlike ordinary
                    // content's guaranteed-contiguous run. An "emitted nothing" mark earned while such a box
                    // fell through to its plain Boxes for lack of an instance at one particular slot is still
                    // safe for BuildDraft's own per-visit check (it re-derives eligibility fresh every call,
                    // so a slot where captures resume again simply never trusts the stale mark) - but not
                    // safe for this cursor's blind skip, which never gives BuildDraft the chance to notice
                    // captures have resumed at all. See _capturedInstanceOwners's own remarks.
                    if (_capturedInstanceOwners.Contains(candidate)) break;

                    // Each child is judged against its OWN scope and history, the ones its mark was written under (a
                    // scope can be narrower than its parent's: see ScopeOwnerOf).
                    var candidateScope = ScopeOwnerOf(candidate);
                    if (!candidate.EmittedNothingAtOrBefore(slot.Index, candidateScope, HistoryFor(candidateScope))) break;

                    startIndex++;
                }

                box.RecordLiveChildStart(startIndex, slot.Index);
            }


            return startIndex;
        }

        /// <summary>
        /// Whether <see cref="ChildrenOf"/>'s ordinary-content walk of <paramref name="box"/> yields
        /// <paramref name="childBox"/>: false for a placeholder, for a child that cannot show anything in this fragmentainer,
        /// and for a float the column's fill did not place.
        /// </summary>
        private bool OrdinaryChildIsVisited(CssBox box, CssBox childBox, BoxGeometrySnapshot? snapshot, Slot slot,
            CapturedInstance? capture)
        {
            if (childBox.IsFragmentWalkPlaceholder) return false;

            // A per-visit skip, never a persisted mark: unlike the cursor above (and
            // CommitGeometricallySettledObservations' own "behind" proof), this makes no claim
            // beyond "not here, this slot" - re-derived fresh on every call, so a child correctly
            // skipped for an earlier slot is simply re-examined, not assumed empty, once its own
            // slot arrives. That is the fix for the one mark-based version of this got wrong
            // (RecordEmittedNothingAt states "empty from this slot on, forever" -
            // EmittedNothingAtOrBefore's own >= check - which is right for content already finished
            // but not for content that has not started: it would have permanently hidden a row's own,
            // later, real appearance). Gated on _currentPassIsFinal for the same reason
            // CommitGeometricallySettledObservations' "behind" proof needs Root.PerformLayout to have
            // completed the whole range already - only once nothing will ever call it again is a
            // child's own settled top trustworthy for "not yet started" rather than a still-open
            // pass's provisional placement (PageBreakTableKeepWithNextIntegrationTests.GapOneThenGapTwo_BothPrechecksFireForSameTable_ComposeWithoutDoubleCounting
            // is the same class of fixture that makes an intermediate pass's reading unsafe). Gated on
            // !container.HasOutOfFlowBoxes for a second reason with no cheap per-box test: an
            // in-flow child can still contain a fixed or absolutely-positioned descendant whose own
            // visual position does not follow from this child's - skipping the visit would also skip
            // ever reaching that descendant, the same risk FragmentPainter's own Bounds-based
            // page-visibility pruning already excludes out-of-flow documents from for. Gated on
            // !_capturedInstanceOwnerAncestors.Contains(childBox) for the same class of reason: a
            // captured-instance owner nested anywhere inside this child (a relocated card wrapping a
            // repeating-header table, say) can still hold a captured instance at a slot this child's
            // own settled position no longer overlaps - a leftover of an abandoned layout attempt that
            // BuildDraft's own per-visit recursion would otherwise discover and this filter must not
            // hide by skipping the visit outright (see _capturedInstanceOwnerAncestors' own remarks).
            // Gated on !HoldsARowspanContinuation(childBox) for a third: a table row that closes a
            // rowspan can legitimately start on a later page while the spanning cell's own content -
            // reachable only through this row's direct CssSpacingBox child, which yields the cell
            // itself (see this method's own top) - still belongs to an earlier one. Skipping the row
            // because its own geometry looks "ahead" would skip ever reaching that child too; unlike
            // the reverted early-break's version of this exclusion, this one does not need to stop an
            // entire ordered walk over it, only decline to skip this one row.
            // Gated on snapshot is null for a fourth, structural reason: a non-null snapshot means this
            // child is being read through a captured instance's own geometry (a repeating header's
            // source subtree, re-snapshotted and repositioned once per page it repeats on, or a
            // multi-column column's own fill) rather than the box's live position at all -
            // OwnGeometryTop reads Rectangles/Words/Location directly off the box, which is one
            // specific page's translated position, not the geometry this particular slot's draft is
            // actually being built from (RectanglesOf/BoundsOf read the snapshot, not the live box,
            // for exactly this reason). Checking the wrong geometry here found exactly this failure:
            // a repeating header's own row, reached through the header's captured snapshot, still
            // read its live Location - wherever the live box last happened to sit - rather than this
            // page's own snapshotted position.
            // Gated on !SharesAnOversizedLine(childBox) for a fifth (issue #1184): OwnGeometryTop is
            // this child's OWN top, but a physical line is the monolithic break unit (css-break-3
            // §4.1, ClaimsLine's own remarks), and once a line sharing this child's content cannot fit
            // any single fragmentainer, membership is decided by the LINE's own top, not this child's -
            // which can be a much later slot than the one the line as a whole is actually clipped to
            // (an ordinary sibling's baseline-driven position beside an oversized replaced element or
            // an oversized sibling span, say). Skipping this child here on the strength of its own,
            // now-irrelevant top would drop it from every slot outright: it is never visited at the
            // earlier slot the line is actually claimed by (this guard is exactly what would have
            // skipped it), and by the time its own later slot comes around, ClaimsLine itself now
            // correctly declines the claim there too. Cheap to ask: unlike ClaimsLine's own aggregate
            // (which must be snapshot-aware to read a repeating header's own captured geometry
            // correctly), this call site already requires snapshot is null, so the physical line's own
            // live CssLineBox.Rectangles - already keyed by every box sharing it - can be read
            // directly, with no walk of CssLineBox.Words needed (see SharesAnOversizedLine's own
            // remarks on why that reads Rectangles directly rather than LineTop/LineBottom).
            if (_currentPassIsFinal && !container.HasOutOfFlowBoxes && !_forcingUnprunedReferenceWalk
                && snapshot is null
                && childBox is not CssSpacingBox
                && !childBox.NeverTouchedThisLayout
                && !_capturedInstanceOwnerAncestors.Contains(childBox)
                && !_capturedInstanceOwners.Contains(childBox)
                && childBox.OwnGeometryTop() >= container.PageTopOf(slot.Index + 1)
                && !HoldsARowspanContinuation(childBox)
                && !SharesAnOversizedLine(childBox))
            {
                return false;
            }

            // A float the column's fill did not place - it stopped before reaching it, so it is in the next column's flow - is
            // not in the column's snapshot, and what the box holds now is where a later column put it.
            if (capture is not null && snapshot is not null && childBox.IsFloated && !snapshot.Holds(childBox)) return false;


            return true;
        }


        /// <summary>
        /// Whether <paramref name="box"/> directly holds a <see cref="CssSpacingBox"/> child - a rowspan
        /// continuation marker, which <see cref="ChildrenOf"/>'s own top yields as the spanning cell
        /// itself. Such a cell's content can still belong to an earlier slot than the row that closes the
        /// span, so a row holding one must never be skipped on the strength of the row's own geometry
        /// alone - see the call site's own remarks.
        /// </summary>
        private static bool HoldsARowspanContinuation(CssBox box) => box.HoldsSpacingBox;

        /// <summary>
        /// Whether any physical line <paramref name="box"/> has its own words on is, in aggregate across
        /// every box sharing it, too tall to fit any single fragmentainer - see this method's own call
        /// site for why the <see cref="ChildrenOf"/> skip-ahead optimization must not apply here.
        /// </summary>
        /// <remarks>
        /// Reads <see cref="CssLineBox.Rectangles"/> directly - the line's own live per-box rectangles,
        /// the exact same values <see cref="AggregateLineRect"/> would read through
        /// <c>RectanglesOf(owner, snapshot)</c> for every box <see cref="CssLineBox.Words"/> names an
        /// owner of, since <c>CssLineBox.AssignRectanglesToBoxes</c> copies each entry here into that
        /// owner's own <see cref="CssBox.Rectangles"/> unchanged - rather than walking
        /// <see cref="CssLineBox.Words"/> itself, which this call site (always <c>snapshot is null</c>,
        /// see the caller) has no need to. <b>Deliberately not <see cref="CssLineBox.LineTop"/>/
        /// <see cref="CssLineBox.LineBottom"/></b>, despite those properties computing what looks like the
        /// same aggregate: <c>LineTop</c> prefers <see cref="CssLineBox.FlowTop"/> - the flow-placed top,
        /// which sits <i>above</i> the ink for an ordinary positive leading but can sit <i>below</i> a
        /// negative-leading box's own escaped ink (CSS 2.1 §10.8.1, issue #1054's own fixture family) -
        /// where <see cref="AggregateLineRect"/> always uses the boxes' real rectangle tops. Using
        /// <c>LineTop</c> here could then read a genuinely oversized line as short enough to skip, through
        /// this one optimization's own path, reproducing the very stranding this method exists to prevent.
        /// </remarks>
        private bool SharesAnOversizedLine(CssBox box)
        {
            if (box.RectangleCount == 0) return false;

            foreach (var line in box.RectangleKeys)
            {
                double top = double.MaxValue, bottom = double.MinValue;

                foreach (var rect in line.Rectangles.Values)
                {
                    top = Math.Min(top, rect.Top);
                    bottom = Math.Max(bottom, rect.Bottom);
                }

                if (bottom > top && MonolithicContent.FitsNoFragmentainer(bottom - top, 0, 0, container))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Whether this box contributes "real" printable content to <paramref name="slot"/>, per
        /// <see href="https://www.w3.org/TR/css-page-3/#renderer-defaults">CSS Paged Media Level 3
        /// §3.2</see>'s definition of a content-empty page ("a page box whose page area contains no
        /// printable content other than backgrounds and/or borders"). Fixed content is excluded: it
        /// repeats identically on every page, so counting it would make every slot — including the
        /// large decorative gaps this test exists to detect — look non-empty.
        /// </summary>
        private bool IsPrintableContentIn(CssBox box, BoxGeometrySnapshot? snapshot, bool isFixed, Slot slot)
        {
            if (isFixed) return false;
            if (box is CssBoxMath { HasOutOfFlowElements: true }) return true;
            if (!DomUtils.HasOwnPrintableContent(box)) return false;

            // A box's own Location/ActualBottom only reflect true page-relative geometry for
            // block-level boxes - an inline box's real per-line position lives entirely in its
            // Rectangles, while its Location/ActualBottom stay at whatever line-local value layout
            // left them at.
            var rectangles = RectanglesOf(box, snapshot);

            // Ink a clipped capped scroll container's cap cuts away is not printed, so it cannot make a page
            // worth building: its lines past the cap run on into later bands, and a band holding nothing but
            // those would otherwise come out as a blank page. Read off the lines (CappedScrollContainer)
            // rather than off the container's live bounds, which a box still continuing has not settled.
            var cappedClip = CappedScrollContainer.ContainerOf(box) is { } capped && DomUtils.ClipsItsOverflow(capped);

            // Ink an ancestor's overflow clip cuts away is not printed either: content past the bottom of an `overflow: hidden` sheet used to
            // add a blank page after it (issue #2567). A captured instance's geometry is its own, so only a live box is clipped here.
            var (clipTop, clipBottom) = snapshot is null ? OverflowClipBandOf(box) : (double.NegativeInfinity, double.PositiveInfinity);

            bool InSlot(double top, double bottom)
            {
                var visibleTop = Math.Max(top, clipTop);
                var visibleBottom = Math.Min(bottom, clipBottom);
                if (visibleBottom < visibleTop) return false;

                // A clipped rectangle has to reach into the band: one cut off exactly at the band's top (a sheet that ends where its page
                // does) has nothing on the next page.
                var reaches = visibleBottom < bottom ? visibleBottom > slot.BandTop : visibleBottom >= slot.BandTop;
                return reaches && visibleTop < slot.BandBottom && !(cappedClip && CappedScrollContainer.IsPastCap(box, top));
            }

            if (rectangles.Count > 0)
            {
                foreach (var rect in rectangles.Values)
                {
                    if (InSlot(rect.Top, rect.Bottom)) return true;
                }

                return false;
            }

            var bounds = BoundsOf(box, snapshot);
            return InSlot(bounds.Top, bounds.Bottom);
        }

        /// <summary>
        /// The document-space band the overflow clips of <paramref name="box"/>'s ancestors leave its content in the block axis. The ancestors
        /// are those of its clipping containing-block chain (<see cref="DomUtils.ClippingContainingBlockOf"/>, the chain paint clips by: an
        /// absolutely positioned box escapes the clips below its containing block, CSS 2.1 §11.1.1, and a fixed one every clip but a transformed
        /// ancestor's), and each clip is the one paint draws (<see cref="RenderUtils.OverflowClipGeometryOf"/>: its <c>overflow-clip-margin</c>,
        /// and no edge in an axis it does not clip). An ancestor with an automatic height is left out: its bottom can still be provisional while it
        /// continues onto later pages, and content does not overflow it in the block direction anyway.<br/>
        /// An ancestor that continues onto a later page has no height applied yet while its earlier pages are frozen: its live bounds run from
        /// its top to its top, which cut away every page it is on. Its height is taken as the larger of the live one and its resolved definite
        /// height (fragmentation can only add to the live one), and an ancestor whose height resolves to nothing yet is left out, which keeps
        /// its content rather than cutting it.
        /// </summary>
        private (double Top, double Bottom) OverflowClipBandOf(CssBox box)
        {
            double top = double.NegativeInfinity, bottom = double.PositiveInfinity;

            for (var containingBlock = DomUtils.ClippingContainingBlockOf(box); containingBlock is not null;)
            {
                if (DomUtils.ClipsItsOverflow(containingBlock) && containingBlock.ClipsOverflowVertically && CssLayoutEngine.IsHeightDefinite(containingBlock))
                {
                    var bounds = ClipSourceBoundsOf(containingBlock, snapshot: null);
                    // A cell that finished on an earlier page ends where the last part stated for it does.
                    if (_continuationShells.TryGetValue(containingBlock, out var shells))
                    {
                        foreach (var stated in shells.Values)
                            bounds = bounds with { Height = Math.Max(bounds.Height, stated.Bottom - bounds.Y) };
                    }

                    // A table cell's height is only a minimum (CSS 2.1 §17.5.3): its row decides the used one, so its declared height says
                    // nothing about where the clip ends.
                    var declared = containingBlock.IsTableCell ? null : CssLayoutEngine.ResolveDefiniteHeightValue(containingBlock);
                    var height = Math.Max(bounds.Height, declared ?? 0);
                    if (height > 0)
                    {
                        var (clip, _, _) = RenderUtils.OverflowClipGeometryOf(containingBlock, bounds with { Height = height });
                        top = Math.Max(top, clip.Top);
                        bottom = Math.Min(bottom, clip.Bottom);
                    }
                }

                var next = DomUtils.ClippingContainingBlockOf(containingBlock);
                if (ReferenceEquals(next, containingBlock)) break;
                containingBlock = next;
            }

            return (top, bottom);
        }


        /// <summary>
        /// <paramref name="slot"/>'s content band in document space. A fixed rectangle is measured against
        /// a zero-based window the size of its OWN page's sheet, not this slot's document-space band -
        /// a fixed box is laid out exactly once (its raw rect is never re-anchored per slot: <c>Localize</c>
        /// passes <c>originY: 0</c> for fixed content, and <see cref="ComputeFixedPageOffset"/> resolves its
        /// offset against this slot's OWN basis, not the slot's cumulative document position), so every
        /// slot's fixed content lives in the same zero-anchored frame regardless of which page it repeats
        /// onto. Measuring membership against the slot's actual cumulative <c>BandTop</c> - as an earlier
        /// version of this method did - matched only the slot whose cumulative top happens to be zero
        /// (slot 0), silently dropping the fragment on every later page.
        /// </summary>
        private FragmentRegion PageRegionOf(bool isFixed, Slot slot)
        {
            if (isFixed)
            {
                // A fixed box's containing block is the page box itself, margins included (CSS2.1 §10.1) -
                // so its membership test has to span the FULL physical sheet, not just this slot's content
                // band. Using container.MarginTop as the top bound (as an earlier version of this method
                // did) silently excluded any fixed content actually positioned inside the page's margins -
                // exactly where a realistic page-corner badge or watermark legitimately sits - discarding
                // the fragment for it entirely (not merely clipping it at paint time - see
                // FragmentPainter.Paint's own remarks on the parallel paint-clip half of this same defect).
                // Derived from this slot's own geometry (not a document-global constant), so a mixed
                // page-size document's differently-sized pages each get their own correct bounds too.
                var ppp = container.RenderContext?.LayoutUnitsPerPoint ?? 1.0;
                var sheetHeight = slot.Geometry.SheetHeightPt * ppp;

                return new FragmentRegion(0, sheetHeight, null, null);
            }

            // Left/Right null: the page grid's fragmentainers differ in the block axis only, so the inline
            // axis is not a membership question there (§2 shares one inline size across a box's fragments).
            return new FragmentRegion(slot.BandTop, slot.BandTop + slot.Geometry.BandHeight, null, null);
        }

        /// <summary>
        /// A document-space rectangle cut to <paramref name="region"/>'s content band — the box fragment
        /// <c>box-decoration-break: clone</c> wraps with its own border and padding
        /// (<see href="https://www.w3.org/TR/css-break-3/#break-decoration">§6.2</see>). Rectangles that
        /// fit inside the band come back unchanged, which is every rectangle of an unfragmented box.
        /// </summary>
        /// <remarks>
        /// A cloning <b>ancestor</b> re-opens with its own border and padding at the band edge, and each
        /// fragment is wrapped independently — so a nested box's fragment starts inside its ancestors' and the
        /// band it may occupy is inset by them. Without that inset every level of a nested cloning stack would
        /// close on the same line, drawing each border over the last, while layout (which reserves the whole
        /// nested sum) left a gap where the inner borders should have been.
        /// </remarks>
        /// <param name="rect">the box's own rectangle, in document space</param>
        /// <param name="box">the box the rectangle belongs to</param>
        /// <param name="region">the fragmentainer area to cut against</param>
        /// <param name="shift">
        /// how far lower the box draws here (<see cref="RecordFragmentDisplacement"/>). The cut is a
        /// membership question, so it is asked of where the rectangle <b>lands</b> — displaced before the
        /// band is applied and un-displaced after, so the caller's <see cref="Localize"/> against the
        /// already-displaced origin still lands in the right place.
        /// </param>
        private Rect BandCut(Rect rect, CssBox box, FragmentRegion region, double shift)
        {
            var landed = Displaced(rect, shift);

            var cut = container.HasCloneDecorations
                ? region.BlockCut(landed, DomUtils.ClonedBlockStart(box.ParentBox, stopAt: null), DomUtils.ClonedBlockEnd(box.ParentBox))
                : region.BlockCut(landed, 0, 0);

            return Displaced(cut, -shift);
        }

        /// <summary>
        /// The <see cref="SliceGeometry"/> of each of a box's decoration rectangles — the whole unbroken
        /// box each one is a slice of, and which of its inline-axis edges are real box edges.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The unbroken box of an inline broken across lines is the box on one infinitely long line, so its
        /// width is the sum of the rectangles' widths — which is exactly right because
        /// <see cref="CssLineBox.UpdateRectangle"/> adds the leading spacing only on the box's first
        /// hosting line and the trailing spacing only on its last, counting each border and padding once.
        /// Each rectangle then carries that strip positioned so its own slice of it lines up (see
        /// <see cref="SliceGeometry"/>).
        /// </para>
        /// <para>
        /// Rectangles are ordered by position rather than by line-box index: a box contributes at most one
        /// rectangle per line box, so no two can tie, and this needs no lookup into the owning block's line
        /// list. A right-to-left block reverses the inline progression, so the strip extends rightwards
        /// from each rectangle instead of leftwards.
        /// </para>
        /// <para>
        /// <b>Only a box broken by <i>someone else's</i> line breaks gets a strip.</b> A box that owns the line
        /// boxes its rectangles are keyed by holds its own text — a <c>display: block</c> or
        /// <c>inline-block</c> <c>::before</c>, say — so those rectangles are stacked down the block axis
        /// rather than being slices along the inline one, and concatenating their widths would describe a box
        /// that does not exist. Each is its own decoration area instead.
        /// </para>
        /// <para>
        /// Every rectangle here keeps both <b>block-axis</b> edges. A box broken across lines is not sliced in
        /// that axis at all — its top and bottom borders belong to each line it appears on, which is what a
        /// wrapping inline looks like in every UA — so the block pair only ever answers for the single
        /// whole-box rectangle a block-level box produces.
        /// </para>
        /// </remarks>
        private Dictionary<CssLineBox, SliceGeometry> SliceGeometriesOf(
            CssBox box,
            IReadOnlyDictionary<CssLineBox, Rect> rectangles,
            FragmentRegion region,
            double originY,
            double shift)
        {
            var slices = new Dictionary<CssLineBox, SliceGeometry>(rectangles.Count);

            Rect FragmentRectOf(Rect rect) => Localize(BandCut(rect, box, region, shift), originY);

            if (SlicesAreIndependent(box, rectangles))
            {
                foreach (var (line, rect) in rectangles)
                {
                    slices[line] = IndependentSliceOf(rect, box, region, originY, shift);
                }

                return slices;
            }

            var ordered = new List<KeyValuePair<CssLineBox, Rect>>(rectangles);

            // A vertical box's lines are columns: the box's one long strip runs down the column (the inline axis is physical Y), so the pieces
            // are stacked by height rather than laid end to end by width, and it is the top and bottom edges that are real or a break. The
            // left and right edges lie across the columns and are the box's own on every one of them.
            var verticalOwner = ordered[0].Key.OwnerBox;
            if (verticalOwner.WritingMode.Value.IsVertical())
            {
                var blockStartIsRight = LogicalPropertyResolver.BlockStart(verticalOwner.WritingMode.Value) == PhysicalSide.Right;
                var inlineStartIsBottom = LogicalPropertyResolver.InlineStart(verticalOwner.WritingMode.Value, verticalOwner.Direction.Value)
                                          == PhysicalSide.Bottom;

                ordered.Sort((a, b) =>
                {
                    var byColumn = blockStartIsRight ? b.Value.X.CompareTo(a.Value.X) : a.Value.X.CompareTo(b.Value.X);
                    return byColumn != 0 ? byColumn : a.Value.Y.CompareTo(b.Value.Y);
                });

                var totalHeight = 0d;
                foreach (var (_, rect) in ordered) totalHeight += rect.Height;

                var precedingHeight = 0d;

                foreach (var (line, rect) in ordered)
                {
                    var following = totalHeight - precedingHeight - rect.Height;
                    var strip = new Rect(rect.X, rect.Y - (inlineStartIsBottom ? following : precedingHeight), rect.Width, totalHeight);

                    slices[line] = new SliceGeometry(
                        Localize(strip, originY),
                        FragmentRectOf(rect),
                        HasLeftEdge: true,
                        HasRightEdge: true,
                        HasTopEdge: Math.Abs(rect.Top - strip.Top) <= EdgeEpsilon,
                        HasBottomEdge: Math.Abs(rect.Bottom - strip.Bottom) <= EdgeEpsilon);

                    precedingHeight += rect.Height;
                }

                return slices;
            }

            ordered.Sort(static (a, b) =>
            {
                var byTop = a.Value.Y.CompareTo(b.Value.Y);
                return byTop != 0 ? byTop : a.Value.X.CompareTo(b.Value.X);
            });

            var total = 0d;
            foreach (var (_, rect) in ordered) total += rect.Width;

            var rtl = ordered[0].Key.OwnerBox.Direction.Value == DirectionMode.Rtl;

            var preceding = 0d;

            foreach (var (line, rect) in ordered)
            {
                var following = total - preceding - rect.Width;
                var strip = new Rect(rect.X - (rtl ? following : preceding), rect.Y, total, rect.Height);

                slices[line] = new SliceGeometry(
                    Localize(strip, originY),
                    FragmentRectOf(rect),
                    HasLeftEdge: Math.Abs(rect.Left - strip.Left) <= EdgeEpsilon,
                    HasRightEdge: Math.Abs(rect.Right - strip.Right) <= EdgeEpsilon,
                    // The end of a line is a cut that nothing abuts (the next piece is on another line), so it is put on a pixel as any edge of a painted rectangle is;
                    // left where layout put it, it is anti-aliased, and the pieces' overlap shows as bands of different strength along it.
                    SnapsEveryEdge: true);

                preceding += rect.Width;
            }

            return slices;
        }

        private static bool HeldByAny(List<CapturedInstance> fragmentainers, CssBox box)
        {
            foreach (var fragmentainer in fragmentainers)
            {
                if (fragmentainer.Geometry.Holds(box)) return true;
            }

            return false;
        }

        /// <summary>
        /// For each of <paramref name="fragmentainers"/>, the <see cref="CssProxyBox.SourceIndex"/> of a
        /// <see cref="CssProxyBox"/> in <paramref name="box"/>.Boxes whose own <see cref="CssProxyBox.SourceBox"/>
        /// is that capture's <see cref="CapturedInstance.DetachedSourceRoot"/> - the position, among
        /// <paramref name="box"/>'s children, the repeating group sat at before
        /// <c>CssLayoutEngineTable.RemoveHeaderFooterFromTree</c> took it out - or -1 for an entry that
        /// either is not a detached-source-root capture or has no matching proxy left in the tree.
        /// </summary>
        /// <remarks>
        /// <see cref="CssProxyBox.SourceIndex"/> is the same value on every proxy that shares one
        /// <see cref="CssProxyBox.SourceBox"/> - a multi-page repeating header leaves one proxy per page it
        /// repeats on, but the header sat at exactly one place in the markup, recorded once by
        /// <c>RemoveHeaderFooterFromTree</c> before any of those proxies existed - so unlike matching a
        /// specific page's own capture, any surviving proxy for the same source answers this for every
        /// capture of it.
        /// </remarks>
        private static int[] FindDetachedSourceIndices(CssBox box, List<CapturedInstance> fragmentainers)
        {
            var indices = new int[fragmentainers.Count];
            Array.Fill(indices, -1);

            if (!fragmentainers.Exists(f => f.DetachedSourceRoot is not null)) return indices;

            foreach (var childBox in box.Boxes)
            {
                if (childBox is not CssProxyBox proxy) continue;

                for (var i = 0; i < fragmentainers.Count; i++)
                {
                    if (indices[i] >= 0) continue;

                    if (fragmentainers[i].DetachedSourceRoot is { } sourceRoot &&
                        ReferenceEquals(sourceRoot, proxy.SourceBox))
                    {
                        indices[i] = proxy.SourceIndex;
                    }
                }
            }

            return indices;
        }

        /// <summary>
        /// The whole unbroken box this fragment is a block-axis slice of — §6.2's <c>slice</c> rendering
        /// "with no breaks present", measured in the axis the break actually falls in.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The page grid and a nested fragmentainer need different inputs, and one rule cannot serve
        /// both.</b> On the page grid every fragment of a box already reports the box's <i>whole</i> bounds —
        /// nothing cuts them until paint, where the page clip does it — so the strip is the bounds and summing
        /// the fragments would describe a box N pages tall. In a nested fragmentainer each fragment reports
        /// <i>its own</i> extent, because two columns of one page share a band and the extent is the only
        /// thing that tells them apart, so there the strip is exactly the concatenation.
        /// </para>
        /// <para>
        /// Positioned per fragment, the transpose of the inline rule (<see cref="SliceGeometriesOf"/>): with
        /// <c>strip.Y = rect.Y - (height of the fragments before this one)</c>, the strip's top edge coincides
        /// with the first fragment's top and its bottom edge with the last fragment's bottom, so a
        /// <c>border-radius</c>, a background layer or a <c>box-shadow</c> resolved against the strip and
        /// clipped to the fragment rounds, positions and casts at the box's true ends only.
        /// </para>
        /// </remarks>
        private Rect UnbrokenBlockStripOf(Draft draft, Rect bounds)
        {
            if (draft.Region.Left is null) return bounds;

            if (!_boxFragments.TryGetValue((draft.Key.Box, draft.Key.RepeatingGroupInstance), out var record)
                || record.All is not { Count: >= 2 } fragments)
            {
                return bounds;
            }

            var total = 0d;
            var preceding = 0d;
            var reached = false;

            if (draft.Region.BlockAxisIsHorizontal)
            {
                // The transpose: the fragments of a box cut between the strips of a vertical multi-column
                // container are laid end to end along the block axis, which is physical X, towards the left
                // for a block axis that starts at the right edge.
                foreach (var fragment in fragments)
                {
                    var width = ExtentOf(fragment).Width;

                    if (ReferenceEquals(fragment, draft)) reached = true;
                    else if (!reached) preceding += width;

                    total += width;
                }

                return LogicalPropertyResolver.BlockStart(draft.Box.WritingMode.Value) == PhysicalSide.Right
                    ? new Rect(bounds.Right + preceding - total, bounds.Y, total, bounds.Height)
                    : new Rect(bounds.X - preceding, bounds.Y, total, bounds.Height);
            }

            foreach (var fragment in fragments)
            {
                // A box with fragments on both the page grid and inside a nested fragmentainer would be
                // mixing the two rules above; layout places a box into one or the other, so this is a
                // guard rather than a case.
                if (fragment.Region.Left is null) return bounds;

                var height = ExtentOf(fragment).Height;

                if (ReferenceEquals(fragment, draft)) reached = true;
                else if (!reached) preceding += height;

                total += height;
            }

            return new Rect(bounds.X, bounds.Y - preceding, bounds.Width, total);
        }

        /// <summary>
        /// This fragment's own border box, in document space.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A box that continues past this fragmentainer has not had its height applied — the epilogue that
        /// resolves it runs only on the pass that <i>completes</i> the box — so what it reports here is a
        /// zero-height box at its own top. On the page grid that is harmless: the bounds are cut to the band,
        /// and the box's later fragments are separated by the band anyway. In a nested fragmentainer, whose
        /// neighbours share one band, the block extent is all there is, so it has to come from the content
        /// this fragment actually holds. The page grid needs the same content-derived extent for one further
        /// case despite normally not needing it at all: an item-content commit pass pins a flex/grid item's
        /// own content-box size once, on its first commit, and never revisits it on a later, resumed one - so
        /// a box whose content genuinely outgrows that pinned size has later fragments whose declared bounds
        /// do not reach the band their content landed in, which is exactly the shape
        /// <see cref="Draft.BoundsEndAtItsContent"/>'s page-grid arm exists for (issue
        /// <see href="https://github.com/jhaygood86/PeachPDF/issues/569">#569</see>).
        /// </para>
        /// <para>
        /// Measured over the <i>draft</i> tree rather than over materialized fragments, and memoized. Both
        /// follow from <see cref="UnbrokenBlockStripOf"/>: it needs every fragment's extent before the first
        /// of them is built, which a measurement taken during materialization cannot offer.
        /// </para>
        /// </remarks>
        private Rect ExtentOf(Draft draft)
        {
            if (draft.ExtentEpoch == _cacheEpoch) return draft.Extent;

            // A stated fragment's extent is what was stated: the box's own bounds describe the
            // fragmentainer that placed it, which is a different one.
            // An inline-flowed box (an `inline-block` that fits on its line, a replaced inline) has no Location of its
            // own, so its whole border box - the `transform` pivot, the `clip-path` reference box - is its line
            // rectangle, the same stand-in the `overflow` clip uses (see ClipSourceBoundsOf).
            var bounds = draft.ShellRect ?? ClipSourceBoundsOf(draft.Box, draft.Snapshot);

            // The box's own live bounds (the ShellRect-absent branch just above) were read fresh here,
            // bypassing whatever BuildDraft already shifted its stored Lines/Words by for the same
            // reason - re-apply the same per-slot fixed-position delta so a box with no per-line
            // rectangles (UsesOwnBounds) agrees with one that has them.
            if (draft.ShellRect is null && (draft.FixedOffsetX != 0 || draft.FixedOffsetY != 0))
            {
                bounds = new Rect(
                    bounds.X + draft.FixedOffsetX, bounds.Y + draft.FixedOffsetY, bounds.Width, bounds.Height);
            }

            // A percentage width/height on a fixed box resolves against THIS slot's own page area (see
            // ComputeFixedSizeOverride) - applied only here, at the box's own outer extent, never to its
            // content: the box's lines/words were laid out once and are not re-flowed to the new size (see
            // Draft.FixedSizeDeltaWidth's own remarks). Same ShellRect-absent guard as the offset above -
            // a stated (sliced) fragment's declared bounds are not this box's own live extent to begin with.
            if (draft.ShellRect is null && (draft.FixedSizeDeltaWidth != 0 || draft.FixedSizeDeltaHeight != 0))
            {
                bounds = new Rect(
                    bounds.X, bounds.Y,
                    Math.Max(0, bounds.Width + draft.FixedSizeDeltaWidth),
                    Math.Max(0, bounds.Height + draft.FixedSizeDeltaHeight));
            }

            // An ordinary in-flow box's own outer frame catching up to content that already re-wraps per
            // fragment (issue #876) - same ShellRect-absent guard as above, and mutually exclusive with
            // FixedSizeDeltaWidth (ComputeInlineExtentDelta explicitly excludes out-of-flow boxes, which
            // includes every fixed one). Left edge (bounds.X) is unaffected - only the box's own
            // content-right edge moves per page, never its content-left one.
            // Asked here rather than recorded on the draft when it is built, because layout states a frame
            // in a fragmentainer from the pass that resumes into a LATER one - after this fragmentainer's
            // draft was frozen. Everything defined over the whole box is resolved at materialization.
            if (draft.ShellRect is null && InlineFrameIn(draft.Box, draft.Slot.Index) is { } stated)
            {
                bounds = new Rect(stated.X, bounds.Y, Math.Max(0, stated.Width), bounds.Height);
            }
            else if (draft.ShellRect is null && draft.InlineExtentDeltaWidth != 0)
            {
                bounds = new Rect(bounds.X, bounds.Y, Math.Max(0, bounds.Width + draft.InlineExtentDeltaWidth), bounds.Height);
            }

            // A nonzero FixedSizeDeltaHeight means this box's height came from an explicit per-page
            // percentage override (ComputeFixedSizeOverride never touches an auto height), not from its
            // content - so BoundsEndAtItsContent's usual "grow to whatever the content actually reached"
            // extension must not run here: the box's own content was laid out once, globally, and is not
            // re-flowed to the resized frame (Draft.FixedSizeDeltaWidth's own remarks), so content that
            // overflows a page whose measure shrank the box must overflow visibly rather than silently
            // re-growing the very frame this layer exists to resize.
            if (draft.BoundsEndAtItsContent && draft.FixedSizeDeltaHeight == 0)
            {
                var bottom = bounds.Bottom;

                // Not gated the way the inline-level *child* below is, deliberately: a box carrying its own
                // words never also carries child boxes (see the
                // `dom-a-box-must-never-hold-both-its-own-words-and-child-boxes` invariant), and a block's
                // text always reaches it through an interposed anonymous inline child - so a draft whose
                // own Words are a block's line content does not occur. What does carry its own words is an
                // inline box, whose decoration area genuinely is this word extent.
                foreach (var word in draft.Words)
                {
                    bottom = Math.Max(bottom, word.Rect.Bottom + draft.OriginY);
                }

                foreach (var child in draft.Children)
                {
                    // An out-of-flow child is not this box's content: CSS 2.1 §10.6.3 sizes a box from its
                    // in-flow content alone, and an absolutely-positioned box is explicitly excluded from
                    // that (§9.3.1 - it is taken out of the flow entirely, and "has no impact on later
                    // siblings" or on its parent's own box). Counting one here dragged the box's painted
                    // border box down to wherever the positioned child happened to land, which is a place
                    // the child is often put on purpose: Charts.css's axis labels are `position: absolute`
                    // with `margin-block-start: auto` and a negative block-end margin precisely so they sit
                    // *below* their row, and that pulled the row's own `border-block-end` - the chart's
                    // primary axis - 16.5pt down with them, under the labels instead of above them. The
                    // same inflated rect is the background positioning area, so the repeating grid-line
                    // background was sized from it too and its last line no longer met the axis.
                    if (child.Box.Position.Value is PositionMode.Absolute or PositionMode.Fixed) continue;

                    // Nor is an inline-level child's own box: CSS 2.1 §10.6.3 sizes a block from the
                    // *line boxes* its inline content produces, and an inline box's own decoration area
                    // is the font's content area (§10.8's "content area", which is what its background
                    // and border are drawn from), not the line box it sits on. The two differ whenever
                    // `line-height` is shorter than the font's own height - the glyphs then overflow the
                    // line, by design - and this box's own bounds already record the line boxes, which
                    // are what its height is made of. Counting the overflow here grew the block's painted
                    // border box back to the glyph ink, undoing the very thing a short line-height asks
                    // for. This extension exists for a box whose declared bounds were *pinned* before its
                    // content was known (issue #569's flex/grid item), whose content is block-level
                    // children - those still count, below. A captured instance continuing through a nested
                    // fragmentainer is excluded from the skip: its own bounds have not had a height applied
                    // yet, so they record no line boxes to fall back on and its inline content is all this
                    // fragment has to be measured from.
                    if (child.Box.IsInline && !draft.BoundsStatedByACapturedContinuation) continue;

                    bottom = Math.Max(bottom, RectOf(child).Bottom + child.OriginY);
                }

                // Under `clone` this fragment closes with its own bottom border and padding (§6.2), and
                // layout has already stopped its content short of the fragmentainer edge by that much
                // (CssRect.WouldStraddleFragmentainer). Measured from the content alone the fragment would
                // end at the last line, and the closing border would be drawn over it rather than in the
                // room reserved for it. Only this box's own share: each level of a nested cloning stack
                // closes inside its ancestors', whose own fragments are measured from this one.
                if (container.HasCloneDecorations) bottom += DomUtils.OwnClonedBlockEnd(draft.Box);

                if (bottom > bounds.Bottom)
                    bounds = Rect.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bottom);
            }

            draft.Extent = bounds;
            draft.ExtentEpoch = _cacheEpoch;
            return bounds;
        }

        /// <summary>
        /// The union of this fragment's own painted geometry — its decoration rectangles, else its
        /// children's — in fragmentainer-local space. The value <see cref="Fragment.Rect"/> carries,
        /// computed from the drafts so <see cref="ExtentOf"/> can ask it before anything is materialized.
        /// </summary>
        private Rect RectOf(Draft draft)
        {
            if (draft.LocalRectEpoch == _cacheEpoch) return draft.LocalRect;

            Rect? union = null;

            if (draft.UsesOwnBounds)
            {
                var bounds = ExtentOf(draft);

                if (draft.Region.Contains(Displaced(bounds, draft.Shift)))
                    union = Localize(bounds, draft.OriginY);
            }
            else
            {
                foreach (var (_, rect) in draft.Lines)
                {
                    var local = Localize(rect, draft.OriginY);
                    union = union is null ? local : Rect.Union(union.Value, local);
                }
            }

            if (union is null)
            {
                foreach (var child in draft.Children)
                {
                    var childRect = RectOf(child);
                    union = union is null ? childRect : Rect.Union(union.Value, childRect);
                }
            }

            var fragmentRect = union ?? Rect.Empty;
            draft.LocalRect = fragmentRect;
            draft.LocalRectEpoch = _cacheEpoch;

            return fragmentRect;
        }

        /// <summary>
        /// How far <paramref name="box"/>'s (a <c>position: fixed</c> box) own <c>left</c>/<c>top</c>
        /// would need to move on <paramref name="slot"/>'s own page, relative to the single value
        /// <c>CssBox.CommitBlockChildOffset</c> already resolved once, globally, against the document's
        /// base page area. Re-runs the exact same <c>CssBox.ResolveOffsetOrZero</c> calls against this
        /// slot's own resolved sheet size (<see cref="PageBandGeometry.SheetWidthPt"/>/
        /// <see cref="PageBandGeometry.SheetHeightPt"/>, minus this slot's own margins - the same
        /// content-area basis <c>CommitBlockChildOffset</c> uses, reconstructed per slot instead of read
        /// once from the document-global <c>HtmlContainerInt.PageSize</c>), so an absolute-length offset
        /// (whose resolution doesn't depend on the basis at all) always yields a zero delta - the
        /// existing per-page paint-time margin translate already positions those correctly, and this is
        /// purely the correction a percentage offset needs on top of it. Zero whenever the document has
        /// no <c>@page size</c> override AND no vertical/horizontal margin override at all (issue #146 -
        /// a margin-only override, e.g. plain <c>@page :first { margin: 0 }</c>, changes this exact same
        /// content-area basis just as a <c>size</c> override does, so it must not be excluded from this
        /// gate), so this never even runs for the overwhelming majority of documents.
        /// </summary>
        private (double Dx, double Dy) ComputeFixedPageOffset(CssBox box, Slot slot)
        {
            var geometry = container.PageGeometry;
            if (!geometry.HasSizeOverrides && !geometry.HasVerticalMarginOverrides && !geometry.HasHorizontalMarginOverrides &&
                !geometry.HasVerticalBorderPaddingOverrides && !geometry.HasHorizontalBorderPaddingOverrides)
                return (0, 0);

            var ppp = container.RenderContext?.LayoutUnitsPerPoint ?? 1.0;
            var geom = slot.Geometry;
            // The page area (CSS 2.1 §10.1's initial containing block, css-page-3 §3's content area) -
            // geom.BandWidth/BandHeight already have margin AND the page box's own border/padding
            // (issue #1147) subtracted, so no separate re-derivation is needed here.
            var basisWidthPx = geom.BandWidth;
            var basisHeightPx = geom.BandHeight;

            // Same page-area origin CssBox's own canonical resolution uses (CSS 2.1 §10.1), taken from
            // THIS slot's own resolved margins (and, since #1147, border/padding) rather than the
            // document's base ones - which is the whole reason this per-page correction exists.
            var left = geom.ContentLeftPt * ppp + box.ActualMarginLeft
                       + CssBox.ResolveOffsetOrZero(box.Left, basisWidthPx, box);
            var top = geom.ContentTopPt * ppp + box.ActualMarginTop
                      + CssBox.ResolveOffsetOrZero(box.Top, basisHeightPx, box);

            return (left - box.Location.X, top - box.Location.Y);
        }

        /// <summary>
        /// How much wider/taller <paramref name="box"/>'s (a <c>position: fixed</c> box) own outer extent
        /// would need to be on <paramref name="slot"/>'s own page, relative to the single value
        /// <c>CssLayoutEngine.GetBoxWidth</c>/<c>GetBoxHeight</c> already resolved once, globally, against
        /// the document's base page area (<see cref="CssBox.ActualWidth"/>/<see cref="CssBox.ActualHeight"/>).
        /// Only a percentage <c>width</c>/<c>height</c> depends on that basis at all - an absolute length,
        /// or <c>auto</c>, always yields a zero delta for that dimension, since the box's own content isn't
        /// re-measured per slot (see <see cref="Draft.FixedSizeDeltaWidth"/>'s own remarks on why: doing so
        /// would require re-flowing the box's content, which css-position-3 explicitly does not require of
        /// a fixed box). Zero whenever the document has no <c>@page size</c> override AND no vertical/
        /// horizontal margin override at all (issue #146 - same reasoning as <see cref="ComputeFixedPageOffset"/>'s
        /// own gate: a margin-only override changes this same content-area basis a percentage width/height
        /// resolves against), so this never even runs for the overwhelming majority of documents.
        /// </summary>
        private (double DeltaWidth, double DeltaHeight) ComputeFixedSizeOverride(CssBox box, Slot slot)
        {
            var geometry = container.PageGeometry;
            if (!geometry.HasSizeOverrides && !geometry.HasVerticalMarginOverrides && !geometry.HasHorizontalMarginOverrides &&
                !geometry.HasVerticalBorderPaddingOverrides && !geometry.HasHorizontalBorderPaddingOverrides)
                return (0, 0);

            // Mirrors CssLayoutEngine.GetBoxWidth's own percentage-width gate exactly (a fixed box always
            // computes to display:block per CSS2.1 §9.7, so GetBoxWidth's inline-with-no-words exclusion
            // never applies here) - not narrowed to values textually ending in '%', so a calc() expression
            // with a percentage leaf (e.g. `calc(50% + 10pt)`) is recomputed too. An absolute length
            // naturally yields a zero delta on its own, since ParseLength doesn't depend on the basis for
            // one - no separate "is this a percentage" branch is needed to get that for free.
            var widthIsDefinite = box.Width != Keywords.Auto && !string.IsNullOrEmpty(box.Width);
            var heightIsDefinite = box.Height != Keywords.Auto && !string.IsNullOrEmpty(box.Height)
                && CssValueParser.IsValidLength(box.Height);
            if (!widthIsDefinite && !heightIsDefinite) return (0, 0);

            var geom = slot.Geometry;
            // Same page-area basis as ComputeFixedPageOffset - already margin- and (since #1147)
            // border/padding-shrunk.
            var basisWidthPx = geom.BandWidth;
            var basisHeightPx = geom.BandHeight;

            var deltaWidth = 0.0;
            var deltaHeight = 0.0;

            if (widthIsDefinite)
            {
                var width = CssValueParser.ParseLength(box.Width, basisWidthPx, box) + box.ActualBoxSizeIncludedWidth;

                // Same min/max-width clamps GetBoxWidth itself applies, against the same basis
                // (box.ContainingBlock.Size.Width - the DOM containing block, not the fixed page area;
                // min/max-width isn't given the fixed-page special case width/height themselves get) -
                // reproduced here rather than shared, since GetBoxWidth computes the box's one global width
                // inline rather than through a reusable helper.
                if (CssValueParser.IsValidLength(box.MaxWidth))
                {
                    var maxW = CssValueParser.ParseLength(box.MaxWidth, box.ContainingBlock.Size.Width, box);
                    width = Math.Min(width, maxW);
                }

                if (box.MinWidth != "0" && CssValueParser.IsValidLength(box.MinWidth))
                {
                    var minW = CssValueParser.ParseLength(box.MinWidth, box.ContainingBlock.Size.Width, box);
                    width = Math.Max(width, minW);
                }

                deltaWidth = width - box.ActualWidth;
            }

            if (heightIsDefinite)
            {
                var height = CssValueParser.ParseLength(box.Height, basisHeightPx, box) + box.ActualBoxSizeIncludedHeight;

                // Same min/max-height clamps GetBoxHeight/ApplyHeight apply, against the same basis
                // (box.ContainingBlock.Size.Height, mirroring the width side above).
                if (CssValueParser.IsValidLength(box.MaxHeight))
                {
                    var maxH = CssValueParser.ParseLength(box.MaxHeight, box.ContainingBlock.Size.Height, box) + box.ActualBoxSizeIncludedHeight;
                    height = Math.Min(height, maxH);
                }

                if (CssValueParser.IsValidLength(box.MinHeight))
                {
                    var minH = CssValueParser.ParseLength(box.MinHeight, box.ContainingBlock.Size.Height, box) + box.ActualBoxSizeIncludedHeight;
                    height = Math.Max(height, minH);
                }

                deltaHeight = height - box.ActualHeight;
            }

            return (deltaWidth, deltaHeight);
        }

        /// <summary>
        /// How much wider <paramref name="box"/>'s own outer frame would need to be on <paramref name="slot"/>'s
        /// own page than the single value <c>CssLayoutEngine.GetBoxWidth</c> already resolved once,
        /// globally, against the document's base content-right edge (issue #876). Zero for any box
        /// <c>GetBoxWidth</c>'s own auto-width, containing-block-relative branch doesn't apply to in the
        /// first place: an explicit-length or percentage <c>width</c> (already page-independent), an
        /// out-of-flow box (a float/absolutely-positioned box is sized against its own placement, and a
        /// fixed box already has its own separate mechanism, <see cref="ComputeFixedSizeOverride"/>), a
        /// box with its own words (a non-replaced inline box measures from its content, not its
        /// containing block), a table/table-cell/flex/grid box (its own width comes from
        /// <c>CssLayoutEngineTable</c>/<c>CssLayoutEngineFlex</c>/<c>CssLayoutEngineGrid</c> instead of
        /// <c>GetBoxWidth</c>'s auto-width branch at all - see <c>CssBox.ResolveOwnInlineSize</c>'s own
        /// exact display-type exclusion, mirrored here; this box's OWN display, not merely whether its
        /// containing block is a main column, since a table/flex/grid box sitting directly under
        /// <c>&lt;body&gt;</c> otherwise satisfies every other guard below), or a box whose containing
        /// block isn't an unconstrained main column at all (<c>CssLayoutEngine.IsUnconstrainedMainColumn</c>
        /// - the exact same gate <c>CssLayoutEngine.ContentRightOf</c>/<c>LineContentRightOf</c> already
        /// use to decide whether THIS box's own text re-wraps per page, so its frame and its
        /// already-reflowing content agree on eligibility). Reproduces <c>GetBoxWidth</c>'s own auto-width
        /// formula and min/max-width clamps against THIS slot's own content-right edge
        /// (<see cref="HtmlContainerInt.PageContentRightOf"/>) rather than the document-wide one -
        /// reproduced here rather than shared, for the same reason <see cref="ComputeFixedSizeOverride"/>'s
        /// own remarks give (GetBoxWidth computes its result inline rather than through a reusable helper).
        /// </summary>
        private double ComputeInlineExtentDelta(CssBox box, Slot slot)
        {
            // Cheapest possible check first: UseVariableInlineMeasure is a precomputed bool, so this
            // avoids ever walking the containing-block chain (IsUnconstrainedMainColumn, below) for the
            // overwhelming majority of documents, which don't mix page sizes/margins at all - this runs
            // once per box per slot, so a per-call ancestor walk needs to stay off the common path.
            if (!container.UseVariableInlineMeasure) return 0;
            if (box.Width != Keywords.Auto && !string.IsNullOrEmpty(box.Width)) return 0;
            if (box.IsOutOfFlow) return 0;
            if (box.Words.Count > 0) return 0;

            if (box.DerivedStyle.ActualDisplay is Keywords.Table or Keywords.TableCell
                or Keywords.Flex or Keywords.InlineFlex or Keywords.Grid or Keywords.InlineGrid)
            {
                return 0;
            }

            var containingBlock = box.ContainingBlock;
            if (!CssLayoutEngine.IsUnconstrainedMainColumn(containingBlock)) return 0;

            var availableRight = container.PageContentRightOf(slot.BandTop)
                - CssLayoutEngine.MainColumnRightInset(containingBlock);
            var width = availableRight - containingBlock.ClientLeft - box.ActualMarginLeft - box.ActualMarginRight
                - box.ActualBoxSizeIncludedWidth;

            if (CssValueParser.IsValidLength(box.MaxWidth))
            {
                var maxW = CssValueParser.ParseLength(box.MaxWidth, containingBlock.Size.Width, box);
                width = Math.Min(width, maxW);
            }

            if (box.MinWidth != "0" && CssValueParser.IsValidLength(box.MinWidth))
            {
                var minW = CssValueParser.ParseLength(box.MinWidth, containingBlock.Size.Width, box);
                width = Math.Max(width, minW);
            }

            return width - box.Size.Width;
        }

        /// <summary>
        /// The border box an <c>overflow</c> clip is built from — <see cref="BoundsOf"/>, except for a box
        /// that has none of its own.
        /// </summary>
        /// <remarks>
        /// An <c>inline-block</c> whose content fits on one line is flowed into the surrounding inline
        /// formatting context rather than laid out as a box (see
        /// <c>CssLayoutEngine.LaysOutAsAnAtomicBox</c> for the shapes that are), and such a box never has
        /// <see cref="CssBox.Location"/>/<see cref="CssBox.Size"/> assigned at all: its geometry is the
        /// per-line rectangle the flow gave it, which is what the painter already draws its border and
        /// background from. Reading <see cref="CssBox.Bounds"/> for one yields the unassigned
        /// <c>(0,0,0,0)</c>, so the clip came out with zero area and the box painted its border around
        /// nothing — every word inside it clipped away (a single <c>0 792 m W* n</c> in the content
        /// stream, and no <c>Tj</c> for the text). Falling back to the rectangles only when there is no
        /// border box to read leaves every box that has one measured exactly as before.
        /// </remarks>
        private static Rect ClipSourceBoundsOf(CssBox box, BoxGeometrySnapshot? snapshot) =>
            box.IsInline
                ? RenderUtils.ClipSourceBoundsOf(BoundsOf(box, snapshot), isInline: true, RectanglesOf(box, snapshot))
                : BoundsOf(box, snapshot);

        private static Rect BoundsOf(CssBox box, BoxGeometrySnapshot? snapshot) =>
            snapshot is not null && snapshot.TryGetGeometry(box, out var geometry) ? geometry.Bounds : box.Bounds;

        /// <summary>Whether each rectangle's slice is a fact about that rectangle alone (see <see cref="SliceGeometriesOf"/>).</summary>
        private static bool SlicesAreIndependent(CssBox box, IReadOnlyDictionary<CssLineBox, Rect> rectangles)
        {
            var ownsItsLines = false;
            foreach (var line in rectangles.Keys)
            {
                ownsItsLines = ReferenceEquals(line.OwnerBox, box);
                break;
            }

            return rectangles.Count == 1 || ownsItsLines;
        }

        private SliceGeometry IndependentSliceOf(Rect rect, CssBox box, FragmentRegion region, double originY, double shift) =>
            new(Localize(rect, originY),
                Localize(BandCut(rect, box, region, shift), originY),
                HasLeftEdge: true, HasRightEdge: true);

        private static Dictionary<CssLineBox, Rect> RectanglesOf(CssBox box, BoxGeometrySnapshot? snapshot) =>
            snapshot is not null && snapshot.TryGetGeometry(box, out var geometry) ? geometry.Rectangles : box.RectanglesView;

        private readonly List<CapturedInstance> _overflowRowScratch = [];

        /// <summary>
        /// Whether a word that lies in no column's extent that holds its box is this column's: <paramref name="own"/> is
        /// the first column of its row to hold the box.
        /// </summary>
        /// <remarks>
        /// A box wider than the column it is in (a table, a row of cells) puts its content past that column's edge, where it
        /// can lie inside the extent of a column that does not hold the box at all, or past the last column. Each column
        /// claims what its region contains, so nothing claimed it and it was drawn nowhere. The columns that hold the box
        /// are the only ones that can draw it, so when none of them has the word in its region the first of them does.
        /// </remarks>
        private bool IsOverflowNoColumnClaims(CssBox box, int wordIndex, CapturedInstance own, int slotIndex)
        {
            if (own.ContextRoot is not { } root || own.Region is not { Left: not null, Right: not null } region) return false;
            if (!_capturedInstances.TryGetValue((root, slotIndex), out var all)) return false;

            // Every fill of the container this slot holds, the first first: a container nested in an outer column is filled once
            // under each outer column it reaches, and a box the later fills hold as well has the earlier fill's geometry in
            // them, the same word seen again. Only the first holder is asked, so the word is drawn once.
            CapturedInstance? first = null;

            foreach (var instance in all)
            {
                if (instance.DetachedSourceRoot is not null || instance.Region.Left is null || !HoldsOrDescendsFromAHeld(instance.Geometry, box)
                    || !TryGetWordRect(box, wordIndex, instance.Geometry, out var rect)
                    || rect.Bottom > instance.Region.Bottom + BandOverlapEpsilon
                    || (rect.Top < instance.Region.Top - BandOverlapEpsilon && !IsAboveTheFirstBand(rect, instance.Region, slotIndex)))
                {
                    // Not wholly in this column's band: it is another's, or another fragmentainer's. A line across the band's edge is
                    // placed by the straddle rule the ordinary claim applies, which may give it to the next band; it is no overflow.
                    continue;
                }

                first ??= instance;

                // The instance's row: those under the same parent context that start at the same height. The list is only read until
                // the call below returns, so one is kept for every walk.
                var row = _overflowRowScratch;
                row.Clear();
                var selfIndex = -1;

                foreach (var candidate in all)
                {
                    if (!ReferenceEquals(candidate.ParentContext, instance.ParentContext)
                        || candidate.DetachedSourceRoot is not null || candidate.Region.Top != instance.Region.Top)
                    {
                        continue;
                    }

                    if (selfIndex < 0 && ReferenceEquals(candidate.Self, instance.Self)) selfIndex = row.Count;
                    row.Add(candidate);
                }

                var effective = OpenAtTheRightIfLastInItsRow(row, selfIndex);

                // The verdicts the walk applies after the claim, so a holder whose claim they would withdraw is not counted.
                if (ClaimsWordIn(box, wordIndex, instance, effective.Region, slotIndex)
                    && !effective.Region.YieldsToEarlierColumn(box, rect)
                    && !StartsInAnotherInstance(box, wordIndex, effective, slotIndex))
                {
                    return false;
                }
            }

            return first is { } holder && ReferenceEquals(holder.Self, own.Self);
        }

        /// <summary>
        /// Whether <paramref name="rect"/> lies wholly above the columns' band on the first page: a block with a negative
        /// <c>margin-top</c> pulls the text after it above the container, where no column's region reaches.
        /// </summary>
        /// <remarks>
        /// Only the first page: on a later one the words above the band lie in an earlier page's band, which claims them itself,
        /// and claiming them here as well would draw them twice. Nothing lies before the first page, so nothing else could.
        /// </remarks>
        private static bool IsAboveTheFirstBand(Rect rect, FragmentRegion region, int slotIndex) =>
            slotIndex == 0 && rect.Bottom <= region.Top + BandOverlapEpsilon;

        /// <summary>
        /// Whether <paramref name="geometry"/> holds <paramref name="box"/> or a box it lies in: the walk reaches a box through a
        /// held ancestor and reads its live geometry when the snapshot does not hold it, so such an instance asks the question too (a float\n        /// it does not hold is the exception: the walk skips it).
        /// </summary>
        private static bool HoldsOrDescendsFromAHeld(BoxGeometrySnapshot geometry, CssBox box)
        {
            for (var up = box; up is not null; up = up.ParentBox)
            {
                if (geometry.Holds(up)) return true;

                // The walk skips a float the snapshot does not hold, and so everything inside it.
                if (up.IsFloated) return false;
            }

            return false;
        }

        /// <summary>
        /// Whether <paramref name="instance"/> claims the word by the test the emitter applies to it: its line's, as one
        /// verdict per line box, or its own rectangle for a word that has no line.
        /// </summary>
        private bool ClaimsWordIn(CssBox box, int wordIndex, CapturedInstance instance, FragmentRegion region, int slotIndex)
        {
            var word = box.Words[wordIndex];

            if (word.AwaitsTheNextFragmentainer || !TryGetWordRect(box, wordIndex, instance.Geometry, out var rect)) return false;

            if (word.Line is { } line && RectanglesOf(box, instance.Geometry).TryGetValue(line, out var lineRect))
            {
                var lineTop = lineRect.Top + InkRiseAboveLineTop(box, line, lineRect, instance.Geometry);

                return ClaimsLine(lineRect, AggregateLineRect(line, instance.Geometry, lineRect), slotIndex, region, false, lineTop);
            }

            return ClaimsWord(rect, slotIndex, region, false);
        }

        /// <summary>
        /// Whether a word that spills out of <paramref name="own"/>'s column starts in another column of the same
        /// container in the same row, which holds it and is the one that draws it.
        /// </summary>
        /// <remarks>
        /// A word wider than its column overflows into whatever lies beside it, and a container nested in a column has a
        /// narrow column next to the next outer column's: the word's rectangle then overlaps a region it does not start
        /// in, and both draw it. Only a word that does not start inside <paramref name="own"/>'s own region yields, and
        /// only to a column that has it at a position inside its own region.
        /// </remarks>
        private bool StartsInAnotherInstance(CssBox box, int wordIndex, CapturedInstance own, int slotIndex)
        {
            if (own.ContextRoot is not { } root || own.Region is not { Left: { } left, Right: { } right } region) return false;
            if (!TryGetWordRect(box, wordIndex, own.Geometry, out var ownRect)) return false;

            // A column the gaps left no width: a word starting in it belongs to it (the text overflows, as in a browser), and the same container's
            // fill under another outer column has a column at the same place that holds the word as well. The first of them draws it.
            if (right - left <= BandOverlapEpsilon)
            {
                if (!_capturedInstances.TryGetValue((root, slotIndex), out var sameWidthInstances)) return false;

                foreach (var other in sameWidthInstances)
                {
                    if (ReferenceEquals(other.Self, own.Self)) return false;

                    if (other.Region is { Left: { } otherLeft, Right: { } otherRight } otherRegion
                        && otherRight - otherLeft <= BandOverlapEpsilon
                        && TryGetWordRect(box, wordIndex, other.Geometry, out var otherRect)
                        && Math.Min(otherRect.Bottom, otherRegion.Bottom) - Math.Max(otherRect.Top, otherRegion.Top) > BandOverlapEpsilon
                        && otherRect.Left >= otherLeft - EdgeEpsilon && otherRect.Left <= otherRight + EdgeEpsilon
                        && other.Geometry.Holds(box))
                    {
                        return true;
                    }
                }

                return false;
            }

            if (ownRect.Left >= left - EdgeEpsilon && ownRect.Left < right) return false;
            if (!_capturedInstances.TryGetValue((root, slotIndex), out var instances)) return false;

            foreach (var other in instances)
            {
                if (other.Region is not { Left: { } otherLeft, Right: { } otherRight } otherRegion
                    || ReferenceEquals(other.Self, own.Self))
                {
                    continue;
                }

                // Another column of the same row, or the same container's fill under another outer column, whose
                // band the word lies in: a different band is a different place the word could be drawn.
                if (TryGetWordRect(box, wordIndex, other.Geometry, out var otherRect)
                    && Math.Min(otherRect.Bottom, otherRegion.Bottom) - Math.Max(otherRect.Top, otherRegion.Top) > BandOverlapEpsilon
                    && otherRect.Left >= otherLeft - EdgeEpsilon
                    // A column with no width holds the words that start at its position.
                    && (otherRight - otherLeft <= BandOverlapEpsilon ? otherRect.Left <= otherRight + EdgeEpsilon : otherRect.Left < otherRight)
                    && other.Geometry.Holds(box))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Where a word sits in this fragmentainer, or false when it belongs to a later one.
        /// </summary>
        private static bool TryGetWordRect(CssBox box, int index, BoxGeometrySnapshot? snapshot, out Rect rect)
        {
            var word = box.Words[index];

            // A snapshot records only where a word sits, not how big it is - a repeated header's words
            // are the very same CssRect objects, measured once.
            if (snapshot is not null && snapshot.TryGetGeometry(box, out var geometry) && index < geometry.WordOrigins.Count)
            {
                if (geometry.WordOrigins[index] is not { } origin)
                {
                    rect = Rect.Empty;
                    return false;
                }

                rect = new Rect(origin.X, origin.Y, word.Width, word.Height);
                return true;
            }

            rect = word.Rectangle;
            return true;
        }

        private static Rect Localize(Rect rect, double originY) =>
            new(rect.X, rect.Y - originY, rect.Width, rect.Height);
    }
}
