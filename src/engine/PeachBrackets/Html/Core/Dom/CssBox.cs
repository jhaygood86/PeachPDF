// "Therefore those skilled at the unorthodox
// are infinite as heaven and earth,
// inexhaustible as the great rivers.
// When they come to an end,
// they begin again,
// like the days and months;
// they die and are reborn,
// like the four seasons."
// 
// - Sun Tsu,
// "The Art of War"

using PeachDrawing.Text.Shaping;
using PeachDrawing.Text.Unicode;
using PeachPDF;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Fragmentation;
using PeachBrackets.Html.Handlers;
using PeachBrackets.Html.Paint;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PeachBrackets.Html.Fragments;
// CssBox declares a property literally named ContainerType, which shadows the CSS-OM enum type of the
// same name within this file - alias it so the enum stays referenceable (same trick ComputedStyleAreas
// uses for WritingMode).
using ContainerTypeEnum = PeachBrackets.Css.ContainerType;
// Same shadowing as ContainerTypeEnum above, for the WritingMode property/enum pair.
using WritingModeEnum = PeachBrackets.Css.WritingMode;
// Same shadowing as ContainerTypeEnum above, for the TextOrientation property/enum pair.
using TextOrientationEnum = PeachBrackets.Css.TextOrientation;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// Represents a CSS Box of text or replaced elements.
    /// </summary>
    /// <remarks>
    /// The Box can contains other boxes, that's the way that the CSS Tree
    /// is composed.
    /// 
    /// To know more about boxes visit CSS spec:
    /// http://www.w3.org/TR/CSS21/box.html
    /// </remarks>
    internal partial class CssBox : StyleCarrier, IDisposable, ICssDomNode
    {
        #region Fields and Consts

        /// <summary>
        /// A page-boundary visibility clip-intersection whose width/height comes out merely
        /// microscopically positive (e.g. ~1e-13) rather than exactly zero is floating-point noise, not
        /// real visible area - accumulated rounding across the several arithmetic steps a relocated
        /// box's Y goes through (layout, ScrollOffset translation, clip intersection) routinely lands a
        /// hair off exact zero in either direction. <see cref="Rect.IsEmpty"/>'s strict <c>&lt;= 0</c>
        /// check only catches the exactly-zero-or-negative case; this epsilon (a millionth of a point -
        /// far below anything a page layout or PDF viewer could ever meaningfully distinguish, but many
        /// orders of magnitude above the observed rounding noise) is for the paint-time visibility culls
        /// that need to treat "merely touching the clip edge" the same as "no real overlap." See GitHub
        /// issue #113.
        /// </summary>
        private const double VisibilityClipEpsilon = 1e-6;

        // The id now names only a size container that is no element's (a pseudo-element, an anonymous box); an element's container is named by the element
        // (ContainerQuerySizes.KeyOf).
        // AsyncLocal, not a plain static: HtmlContainerInt.PerformLayout's container-query convergence
        // loop (see ContainerQuerySizes's own remarks) depends on CssBox.Id being STABLE across its own
        // two back-to-back SetHtml/DomParser.GenerateCssTree calls - the same document re-parsed twice
        // must assign the same Id sequence both times. A plain process-wide `static uint` (as this used
        // to be) broke that guarantee under ordinary concurrent use: xUnit runs test classes in parallel
        // by default, and each PdfGenerator/HtmlContainerInt instance is independently thread-safe to use
        // concurrently with another instance (see CLAUDE.md's "Thread safety" section) - but a totally
        // unrelated test's concurrent ClearCounter()/++_idCounter call could reset or perturb THIS test's
        // counter mid-parse, desynchronizing the two passes' Id sequences and silently breaking the
        // by-Id container-size lookup (a size-query condition would just never converge to true) -
        // exactly the intermittent ContainerQueryLayoutIntegrationTests failures this fixes. AsyncLocal
        // scopes the counter to each call's own logical async flow (each test method's own call chain),
        // so independent, concurrently-running parses on other threads never see or perturb this one's
        // value - while ClearCounter()/the counter itself still behaves like ordinary mutable state
        // within one flow's own sequential pass-after-pass calls.
        private static readonly AsyncLocal<StrongBox<uint>> _idCounter = new();

        private static StrongBox<uint> IdCounterBox => _idCounter.Value ??= new StrongBox<uint>(0);

        /// <summary>
        /// the parent css box of this css box in the hierarchy
        /// </summary>
        private CssBox? _parentBox;

        /// <summary>
        /// the root container for the hierarchy
        /// </summary>
        /// <summary>
        /// The state only an unusual box has (see <see cref="BoxRareState"/>), null for the rest. The members it holds are the
        /// properties below that read and write through it; the private ones keep their old field names so call sites did not move.
        /// </summary>


        /// <summary>Whether this box has allocated its <see cref="BoxRareState"/>.</summary>
        internal bool HasRareState => _rare is not null;

        protected HtmlContainerInt? _htmlContainer;

        /// <summary>
        /// the inner text of the box
        /// </summary>
        private string? _text;

        /// <summary>
        /// Do not use or alter this flag
        /// </summary>
        /// <remarks>
        /// Flag that indicates that CssTable algorithm already made fixes on it.
        /// </remarks>
        internal bool _tableFixed { get => _rare is null ? default(bool) : _rare._tableFixed; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare._tableFixed = value; } }

        protected bool _wordsSizeMeasured;
        public CssImage? ContentImage { get => _rare is null ? default(CssImage?) : _rare.ContentImage; internal set { if (_rare is null) { if (EqualityComparer<CssImage?>.Default.Equals(value, default(CssImage?))) return; _rare = new BoxRareState(); } _rare.ContentImage = value; } }

        /// <summary>
        /// Set by <c>CssContentEngine.AppendTargetCounter</c> when this box's <c>Content</c>
        /// resolved a <c>target-counter(_, page)</c> token against a page map that did not exist yet (so
        /// it emitted the same placeholder <c>counter(page)</c> already silently produces outside margin
        /// boxes today). Gates <see cref="DomUtils.AnyBoxHasTargetPageContent"/> and
        /// <see cref="HtmlContainerInt"/>'s target-page convergence loop, which revisits every box this
        /// is set on once a real page map exists.
        /// </summary>
        internal bool HasPendingTargetPageContent { get => _rare is null ? default(bool) : _rare.HasPendingTargetPageContent; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.HasPendingTargetPageContent = value; } }


        #endregion


        /// <summary>
        /// Init.
        /// </summary>
        /// <param name="parentBox">optional: the parent of this css box in html</param>
        /// <param name="tag">optional: the html tag associated with this css box</param>
        public CssBox(CssBox? parentBox, HtmlTag? tag)
        {
            _derivedStyle = new DerivedStyle(this);

            if (parentBox != null)
            {
                _parentBox = parentBox;
                _parentBox.MaterializeForeignText();
                _parentBox.Boxes.Add(this);
                _parentBox.NoteAttached(this);
            }

            // Computed once here rather than walked live from NameComparison/GetAttribute (both hot
            // paths - see their remarks): a box's foreign-content status is fixed by where it's parsed
            // into the tree (this constructor always runs before the cascade that reads either member -
            // see DomParser.CascadeApplyStyles), so this is a snapshot, not a re-derivable query. `this
            // is CssBoxSvg or CssBoxMath` is safe in a base constructor - the object's runtime type is
            // already fixed by the time a derived constructor reaches this base call.
            IsWithinForeignContent = parentBox is { IsWithinForeignContent: true } && parentBox.HtmlTag?.Name != "foreignObject" && !IsHtmlIntegrationPoint(parentBox) && !IsMathTextIntegrationPoint(parentBox, tag)
                || this is CssBoxSvg or CssBoxMath;

            Id = ++IdCounterBox.Value;
            HtmlTag = tag;
        }

        /// <summary>
        /// Whether this box is the root of, or a descendant within, an inline <c>&lt;svg&gt;</c>/<c>&lt;math&gt;</c>
        /// subtree - foreign (XML) content per the HTML Standard, matched case-sensitively regardless of
        /// the HTML-only case-insensitivity rules <see cref="ICssDomNode.NameComparison"/> and
        /// <see cref="ICssDomNode.GetAttribute"/> otherwise apply. See issue #1384.
        /// </summary>
        internal bool IsWithinForeignContent { get; private set; }

        /// <summary>
        /// Whether <paramref name="box"/> is a MathML <c>annotation-xml</c> whose <c>encoding</c> says its content is HTML (<c>text/html</c> or <c>application/xhtml+xml</c>, ASCII case-insensitively): an HTML
        /// integration point, whose children are HTML elements and are parsed by the rules for HTML, not those for foreign content.
        /// </summary>
        /// <summary>
        /// Whether <paramref name="box"/> is a MathML token (<c>mi</c>, <c>mo</c>, <c>mn</c>, <c>ms</c>, <c>mtext</c>), a MathML text integration point, for a child whose start tag is <paramref name="child"/>: what it holds is HTML,
        /// except <c>mglyph</c> and <c>malignmark</c>, which stay MathML.
        /// </summary>
        internal static bool IsMathTextIntegrationPoint(CssBox box, HtmlTag? child) =>
            box is { IsWithinForeignContent: true } && IsMathTokenName(box.HtmlTag?.Name) && child?.Name is not ("mglyph" or "malignmark");

        internal static bool IsHtmlIntegrationPoint(CssBox box) =>
            box is { IsWithinForeignContent: true, HtmlTag: { Name: "annotation-xml" } tag }
            && tag.TryGetAttribute("encoding")?.Trim() is { } encoding
            && (string.Equals(encoding, "text/html", StringComparison.OrdinalIgnoreCase) || string.Equals(encoding, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase));

        /// <summary>Makes this box foreign content as <paramref name="source"/> is: a copy of an element is the same kind of element, wherever it is put.</summary>
        internal void TakeForeignStatusOf(CssBox source) => IsWithinForeignContent = source.IsWithinForeignContent;

        public uint Id { get; }

        public static void ClearCounter()
        {
            _idCounter.Value = new StrongBox<uint>(0);
        }

        /// <summary>
        /// Gets the HtmlContainer of the Box.
        /// WARNING: May be null.
        /// </summary>
        public override HtmlContainerInt? HtmlContainer
        {
            get { return _htmlContainer ??= _parentBox?.HtmlContainer; }
            set => _htmlContainer = value;
        }




        /// <summary>
        /// Gets or sets the parent box of this box
        /// </summary>
        public CssBox? ParentBox
        {
            get => _parentBox;
            set
            {
                //Remove from last parent
                _parentBox?.Boxes.Remove(this);

                _parentBox = value;

                //Add to new parent
                _parentBox?.MaterializeForeignText();
                _parentBox?.Boxes.Add(this);
                _parentBox?.NoteAttached(this);
            }
        }

        /// <summary>
        /// The text of a MathML token element (<c>mi</c>, <c>mo</c>, <c>mn</c>, <c>mtext</c>, <c>ms</c>) held on the element's own
        /// box instead of in a child text box, or null. Inside a <c>&lt;math&gt;</c> the descendants are only a data source for
        /// <c>MathTreeBuilder</c> (see <see cref="CssBoxMath"/>), and a text box for every token's one text node was 38% of the
        /// boxes of an equation-heavy document. Set only while the element has no other children, so the text is the whole of
        /// its content; the first child added turns it back into a real text box (<see cref="MaterializeForeignText"/>).
        /// </summary>
        internal string? ForeignText { get; private set; }

        private static bool IsMathTokenName(string? name) => name is "mi" or "mo" or "mn" or "mtext" or "ms";

        /// <summary>Takes <paramref name="text"/> as this MathML token element's content when it can; false when it must be a text box.</summary>
        internal bool TryAbsorbForeignText(string text)
        {
            if (!IsWithinForeignContent || Boxes.Count != 0 || !IsMathTokenName(HtmlTag?.Name)) return false;

            ForeignText = ForeignText is null ? text : ForeignText + text;
            return true;
        }

        /// <summary>
        /// Gives <see cref="ForeignText"/> back as the text box it stands for, ahead of whatever child is being added: the order
        /// of the content is then what it would have been had the text always been a box.
        /// </summary>
        internal void MaterializeForeignText()
        {
            if (ForeignText is not { } text) return;

            ForeignText = null;
            var box = CreateBox(this);
            box.Text = text;
        }

        /// <summary>
        /// This box's true DOM/structural parent, consulted only when <see cref="ParentBox"/> is null.
        /// <see cref="CssLayoutEngineTable.RemoveHeaderFooterFromTree"/> nulls a repeating
        /// <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c>'s own <see cref="ParentBox"/> to detach it from the
        /// live layout tree before laying its rows out, replacing it in the table's child list with one
        /// <see cref="CssProxyBox"/> per page - so a containing-block walk that only knew to stop at "no
        /// ParentBox" mistook the detached group itself for the document root. This lets
        /// <see cref="DomUtils.GetNearestPositionedAncestor"/> continue past the detachment point to the
        /// group's real DOM parent (the table box) and on up from there. A box deliberately reparented
        /// elsewhere for layout - e.g. a <c>position: running()</c> box's synthetic containing block, see
        /// <see cref="RunningElementLayout.LayoutRunningElementFor"/> - is unaffected: its
        /// <see cref="ParentBox"/> is never null while that reparenting is in effect, so this is never
        /// consulted for it. See <see href="https://github.com/jhaygood86/PeachPDF/issues/787">#787</see>.
        /// </summary>
        internal CssBox? DomParentBox { get => _rare is null ? default(CssBox?) : _rare.DomParentBox; set { if (_rare is null) { if (EqualityComparer<CssBox?>.Default.Equals(value, default(CssBox?))) return; _rare = new BoxRareState(); } _rare.DomParentBox = value; } }

        /// <summary>
        /// <see cref="ParentBox"/> when this box has a live layout-tree parent, falling back to
        /// <see cref="DomParentBox"/> when it doesn't - the one expression every containing-block walk
        /// that needs to see past a detached <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c> should use, rather
        /// than each caller re-deriving the same <c>?? </c> fallback.
        /// </summary>
        internal CssBox? EffectiveParentBox => ParentBox ?? DomParentBox;

        /// <summary>
        /// Whether this box is the detached root of a repeating <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c>
        /// group (<see cref="CssLayoutEngineTable.RemoveHeaderFooterFromTree"/>), or a descendant of one.
        /// </summary>
        /// <remarks>
        /// Only the group's own root has its <see cref="ParentBox"/> nulled - a descendant's own link to
        /// its immediate parent, within the detached subtree, is untouched - so this walks up through
        /// <see cref="ParentBox"/> (never <see cref="EffectiveParentBox"/>, which would already answer
        /// true for the ordinary document root too) until it runs out, and asks only there whether
        /// <see cref="DomParentBox"/> names a real DOM parent - which only a detached group's own root has.
        /// Bounded by DOM nesting depth, not document size.
        /// </remarks>
        internal bool IsInDetachedRepeatingGroup
        {
            get
            {
                var current = this;

                while (current.ParentBox is { } parent) current = parent;

                return current.DomParentBox is not null;
            }
        }

        /// <summary>
        /// Whether this box exists purely as a layout-internal record of a detached, repeating source
        /// subtree's current position, and contributes nothing the fragment walk should visit directly -
        /// its content is represented by an explicitly recorded per-slot instance instead (see
        /// <see cref="FragmentEmitter.RecordRepeatingGroupInstance"/>).
        /// </summary>
        internal virtual bool IsFragmentWalkPlaceholder => false;

        /// <summary>
        /// Gets the children boxes of this box
        /// </summary>
        public List<CssBox> Boxes { get; } = [];

        // Where a child was last found in Boxes. Walks that ask for each child's neighbours in turn (the previous sibling of every row of
        // a long table) would otherwise search the list from the start for each, which is quadratic in the number of siblings.
        private int _childIndexHint;

        /// <summary>
        /// True when no box in this box's subtree (itself included) is floated, as of the last <see cref="MarkFloatFreeSubtrees"/> and every attach
        /// since (<see cref="NoteAttached"/>). The float scans, which look through every earlier sibling's whole subtree for each line, skip such a
        /// subtree: it can hold nothing they look for. False is "unknown", the state of any box made after the mark, so it is always safe to scan.
        /// </summary>
        internal bool FloatFree { get; private set; }

        /// <summary>
        /// Sets <see cref="FloatFree"/> through the tree below <paramref name="box"/>, and returns it for <paramref name="box"/>. Runs at the start of each
        /// layout pass when the document has a float at all.
        /// </summary>
        internal static bool MarkFloatFreeSubtrees(CssBox box)
        {
            var free = !box.IsFloated;

            foreach (var child in box.Boxes)
            {
                if (!MarkFloatFreeSubtrees(child)) free = false;
            }

            box.FloatFree = free;
            return free;
        }

        /// <summary>
        /// Takes away the <see cref="FloatFree"/> of every box above <paramref name="child"/>, which has just been put among its parent's children,
        /// when it is or may hold a float. A child with nothing below it that is not floated cannot, so a new line box's anonymous wrapper costs nothing.
        /// </summary>
        private void NoteAttached(CssBox child)
        {
            if (!child.IsFloated && (child.FloatFree || child.Boxes.Count == 0)) return;

            // A box that is its own parent (a malformed tree some tests build) ends the walk rather than spinning on it.
            for (var box = this; box is not null; box = ReferenceEquals(box._parentBox, box) ? null : box._parentBox)
                box.FloatFree = false;
        }

        /// <summary>Set when table layout put a <see cref="CssSpacingBox"/> (a rowspan continuation marker) among this box's children.</summary>
        internal bool HoldsSpacingBox { get; set; }

        /// <summary>
        /// <c>Boxes.IndexOf(child)</c>, trying the neighbourhood of where the last lookup found a child first.
        /// </summary>
        internal int IndexOfChild(CssBox child)
        {
            var boxes = Boxes;
            var hint = _childIndexHint;

            if ((uint)hint < (uint)boxes.Count && ReferenceEquals(boxes[hint], child))
                return hint;

            // The children asked about come in document order, with a few boxes (white space between rows) in between.
            for (var distance = 1; distance <= 8; distance++)
            {
                var ahead = hint + distance;
                if ((uint)ahead < (uint)boxes.Count && ReferenceEquals(boxes[ahead], child))
                    return _childIndexHint = ahead;

                var behind = hint - distance;
                if ((uint)behind < (uint)boxes.Count && ReferenceEquals(boxes[behind], child))
                    return _childIndexHint = behind;
            }

            var index = boxes.IndexOf(child);
            if (index >= 0)
                _childIndexHint = index;

            return index;
        }

        private Dictionary<string, CssCounter>? _counters;

        /// <summary>The counters this box scopes; allocated on first write - read through <see cref="TryGetCounter"/> or <see cref="GetCounterOrNull"/> to look without allocating.</summary>
        public Dictionary<string, CssCounter> Counters => _counters ??= [];

        internal bool TryGetCounter(string name, out CssCounter counter)
        {
            if (_counters is not null) return _counters.TryGetValue(name, out counter!);
            counter = default!;
            return false;
        }

        internal CssCounter? GetCounterOrNull(string name) => _counters?.GetValueOrDefault(name);

        /// <summary>
        /// Names of counters for which <see cref="CssCounterEngine"/> has already applied this box's
        /// own counter-reset/counter-increment/counter-set contribution (as opposed to
        /// <see cref="Counters"/> merely holding a value inherited/copied from a parent or preceding
        /// sibling in scope, not yet finalized with this box's own contribution). Needed because a
        /// box can be reached by more than one independent resolution chain - its own top-down
        /// ancestor walk, and also as the "last child in scope" of a later sibling resolving its
        /// inheritance - and without this guard the second visit would silently re-apply (e.g.
        /// double-increment) an already-finalized counter.
        /// </summary>
        private HashSet<string>? _finalizedCounterNames;

        internal HashSet<string> FinalizedCounterNames => _finalizedCounterNames ??= [];

        /// <summary>Forgets the counter values and quote depths resolved for this box, so the next lookup computes them against the tree as it stands.</summary>
        internal void ResetTreeShapeState()
        {
            _counters = null;
            _finalizedCounterNames = null;
            QuoteDepthAtStart = null;
            QuoteSubtreeRawDelta = null;
            QuoteSubtreeLocalMin = null;
        }

        /// <summary>
        /// CSS 2.1 §12.2 quote nesting depth (open-quote/no-open-quote minus close-quote/
        /// no-close-quote occurring earlier in document order) at the point this box's own content
        /// list starts resolving - memoized by <see cref="CssContentEngine.GetQuoteDepthAtStart"/> the
        /// first time it's requested (via the previous-sibling-or-parent chain, mirroring
        /// <see cref="CssCounterEngine"/>'s own amortized walk) so a document with many sequential/
        /// nested quote-bearing elements resolves in roughly one pass over the tree rather than
        /// re-walking every earlier sibling's whole subtree per box. Safe to cache permanently: it
        /// depends only on <see cref="StyleCarrier.Content"/>'s raw declared text and the tree shape, neither of
        /// which changes across <see cref="CssContentEngine.ApplyContent"/> being invoked more than
        /// once for the same box (the pagination convergence loop's target-counter(page) re-resolution).
        /// </summary>
        internal int? QuoteDepthAtStart { get; set; }

        /// <summary>
        /// This box's own content list plus its whole descendant subtree's net quote-depth change,
        /// computed <em>unclamped</em> (allowed to go negative) starting from a hypothetical local zero -
        /// i.e. ignoring CSS 2.1 §12.2's "a close-quote that would go negative is ignored" rule. Paired
        /// with <see cref="QuoteSubtreeLocalMin"/> so <see cref="CssContentEngine"/> can tell, from the
        /// real ambient depth alone, whether that clamp could ever actually have fired inside this
        /// subtree - if not, this raw delta already equals the true (clamped) one for any ambient depth,
        /// so both values are pure functions of this box's own content/tree shape and safe to cache
        /// permanently, for the same reason <see cref="QuoteDepthAtStart"/> is. See
        /// <see cref="CssContentEngine.GetRawQuoteAggregate"/>.
        /// </summary>
        internal int? QuoteSubtreeRawDelta { get; set; }

        /// <summary>
        /// The minimum value the unclamped running counter described by
        /// <see cref="QuoteSubtreeRawDelta"/> reaches anywhere within this box's own content list or
        /// descendant subtree, starting from a hypothetical local zero. See
        /// <see cref="CssContentEngine.GetRawQuoteAggregate"/>.
        /// </summary>
        internal int? QuoteSubtreeLocalMin { get; set; }

        private Dictionary<string, NamedString>? _namedStrings;

        /// <summary>The named strings (<c>string-set</c>) this box defines; allocated on first write.</summary>
        public Dictionary<string, NamedString> NamedStrings => _namedStrings ??= [];

        internal bool HasNamedStrings => _namedStrings is { Count: > 0 };

        internal IEnumerable<NamedString> NamedStringValues => _namedStrings is null ? [] : _namedStrings.Values;

        internal bool TryGetNamedString(string name, out NamedString namedString)
        {
            if (_namedStrings is not null) return _namedStrings.TryGetValue(name, out namedString!);
            namedString = default!;
            return false;
        }

        /// <summary>
        /// The <c>page:</c>-selector tracking entry this box registered with <see cref="HtmlContainerInt"/>
        /// (if any), retained so a later ancestor reposition (<see cref="OffsetTop(double)"/>) can keep it in sync -
        /// mirrors <see cref="NamedStrings"/>'s same purpose for string-set.
        /// </summary>
        internal NamedPageElement? RegisteredNamedPageElement { get => _rare is null ? default(NamedPageElement?) : _rare.RegisteredNamedPageElement; set { if (_rare is null) { if (EqualityComparer<NamedPageElement?>.Default.Equals(value, default(NamedPageElement?))) return; _rare = new BoxRareState(); } _rare.RegisteredNamedPageElement = value; } }

        /// <summary>
        /// The css-gcpm-3 <c>running()</c> tracking entry this box registered with
        /// <see cref="HtmlContainerInt"/> (if any) - mirrors <see cref="RegisteredNamedPageElement"/>'s
        /// same withdraw-before-register purpose, for the same reflow-corruption reason. See
        /// <see cref="RegisterAsRunningElement"/>.
        /// </summary>
        internal RunningElement? RegisteredRunningElement { get => _rare is null ? default(RunningElement?) : _rare.RegisteredRunningElement; set { if (_rare is null) { if (EqualityComparer<RunningElement?>.Default.Equals(value, default(RunningElement?))) return; _rare = new BoxRareState(); } _rare.RegisteredRunningElement = value; } }

        // The used auto block-start margin currently translated into this positioned box's geometry.
        // A content-sized containing block can revise the provisional answer after its own height settles.
        private double _appliedPositionedAutoMarginTop { get => _rare is null ? default(double) : _rare._appliedPositionedAutoMarginTop; set { if (_rare is null) { if (EqualityComparer<double>.Default.Equals(value, default(double))) return; _rare = new BoxRareState(); } _rare._appliedPositionedAutoMarginTop = value; } }
        private double _placedPercentageInsetTop { get => _rare is null ? default(double) : _rare._placedPercentageInsetTop; set { if (_rare is null) { if (EqualityComparer<double>.Default.Equals(value, default(double))) return; _rare = new BoxRareState(); } _rare._placedPercentageInsetTop = value; } }

        /// <summary>
        /// Is the box is of "br" element.
        /// </summary>
        public bool IsBrElement => HtmlTag != null && HtmlTag.Name.Equals("br", StringComparison.OrdinalIgnoreCase);

        public bool IsRoot { get => _rare is null ? default(bool) : _rare.IsRoot; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.IsRoot = value; } }

        public bool IsBeforePseudoElement { get; set; }

        public bool IsAfterPseudoElement { get; set; }

        /// <summary>
        /// Marks a detached, fully-cascaded <c>::placeholder</c> style box. Unlike generated-content
        /// pseudo-elements this box is never inserted into its parent's <see cref="Boxes"/>: its
        /// text belongs only in an interactive field's replaceable PDF appearance stream, not in
        /// normal HTML layout.
        /// </summary>
        internal bool IsPlaceholderPseudoElement { get => _rare is null ? default(bool) : _rare.IsPlaceholderPseudoElement; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.IsPlaceholderPseudoElement = value; } }

        /// <summary>
        /// Is this box a synthesized <c>::marker</c> pseudo-element (see <see cref="CssData"/>'s
        /// selector-matching synthesis, and <c>DomParser.EnsureListItemMarkers</c> for the computed-
        /// <c>Display: list-item</c> case selector matching can't cover). It is always a
        /// <see cref="CssBoxMarker"/>, which owns its own content resolution, sizing, positioning and
        /// painting - a real, cascaded box, the same as <see cref="IsBeforePseudoElement"/>/
        /// <see cref="IsAfterPseudoElement"/> boxes.
        /// </summary>
        public bool IsMarkerPseudoElement { get => _rare is null ? default(bool) : _rare.IsMarkerPseudoElement; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.IsMarkerPseudoElement = value; } }

        /// <summary>
        /// Is this box a synthesized <c>::footnote-call</c> pseudo-element - the numbered in-flow
        /// reference css-gcpm-3's <c>float: footnote</c> leaves behind at a footnote's original
        /// position (see <c>DomParser.DetachFootnoteBodies</c>). Always a
        /// <see cref="CssBoxFootnoteCall"/>. Unlike <see cref="IsMarkerPseudoElement"/> boxes it is
        /// never excluded from its owner's ordinary inline flow - it *is* the owner's in-flow content,
        /// standing in for the detached footnote body.
        /// </summary>
        public bool IsFootnoteCallPseudoElement { get => _rare is null ? default(bool) : _rare.IsFootnoteCallPseudoElement; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.IsFootnoteCallPseudoElement = value; } }

        /// <summary>
        /// Is this box a synthesized <c>::footnote-marker</c> pseudo-element - the leading number
        /// css-gcpm-3 prepends inside a footnote's own body content once it is rendered in the page's
        /// footnote area (see <c>DomParser.DetachFootnoteBodies</c>). Always a
        /// <see cref="CssBoxFootnoteMarker"/>, inserted as the detached footnote body's first child so
        /// it flows ahead of the body's own content like an <c>inside</c> list marker.
        /// </summary>
        public bool IsFootnoteMarkerPseudoElement { get => _rare is null ? default(bool) : _rare.IsFootnoteMarkerPseudoElement; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.IsFootnoteMarkerPseudoElement = value; } }

        /// <summary>
        /// For an <see cref="IsFootnoteCallPseudoElement"/> or <see cref="IsFootnoteMarkerPseudoElement"/>
        /// box, the real, detached <c>float: footnote</c> element <c>E</c> that
        /// <c>E::footnote-call</c>/<c>E::footnote-marker</c> matches - used only for selector re-matching
        /// (see <c>CssData.DoesSelectorMatch</c>'s <c>referenceBox</c> logic), the same role
        /// <see cref="FirstLetterOriginatingBox"/> plays for <c>::first-letter</c>. Needed because, unlike
        /// <see cref="IsBeforePseudoElement"/>/<see cref="IsAfterPseudoElement"/>/<see cref="IsMarkerPseudoElement"/>
        /// (inserted as a child of the matched element itself, so <see cref="ParentBox"/> already is the
        /// owner), a footnote call/marker's structural <see cref="ParentBox"/> is <c>E</c>'s own former
        /// container, not <c>E</c> - <c>E</c> itself is fully detached from the tree once
        /// <c>DomParser.DetachFootnoteBodies</c> runs.
        /// </summary>
        public CssBox? FootnoteSourceBox { get => _rare is null ? default(CssBox?) : _rare.FootnoteSourceBox; set { if (_rare is null) { if (EqualityComparer<CssBox?>.Default.Equals(value, default(CssBox?))) return; _rare = new BoxRareState(); } _rare.FootnoteSourceBox = value; } }

        /// <summary>
        /// Is this box a synthesized <c>::first-letter</c> pseudo-element - unlike
        /// <see cref="IsBeforePseudoElement"/>/<see cref="IsAfterPseudoElement"/>/
        /// <see cref="IsMarkerPseudoElement"/> (all inserted as a new child of the matched element
        /// itself, since their content is author-declared), this box replaces a real descendant text
        /// box possibly several inline levels below the matched element (see
        /// <see cref="FirstLetterOriginatingBox"/>) - see <c>CssData.DoesSelectorMatch</c>'s
        /// <c>PseudoElementNames.FirstLetter</c> case for the split logic.
        /// </summary>
        public bool IsFirstLetterPseudoElement { get => _rare is null ? default(bool) : _rare.IsFirstLetterPseudoElement; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.IsFirstLetterPseudoElement = value; } }

        /// <summary>
        /// For a synthesized <see cref="IsFirstLetterPseudoElement"/> box, the real element <c>E</c>
        /// that <c>E::first-letter</c> matched - used only for selector re-matching (see
        /// <c>CssData.DoesSelectorMatch</c>'s <c>referenceBox</c> logic), so a rule like
        /// <c>p::first-letter</c> re-matches against the real <c>&lt;p&gt;</c>, not this box's
        /// structural <see cref="ParentBox"/> (which may be a nested inline element,
        /// e.g. <c>&lt;b&gt;</c>, several levels below <c>E</c>). <see cref="ParentBox"/>
        /// itself deliberately stays the real structural parent so ordinary style inheritance (e.g.
        /// that nested <c>&lt;b&gt;</c>'s bold weight) still applies correctly to this box.
        /// </summary>
        public CssBox? FirstLetterOriginatingBox { get => _rare is null ? default(CssBox?) : _rare.FirstLetterOriginatingBox; set { if (_rare is null) { if (EqualityComparer<CssBox?>.Default.Equals(value, default(CssBox?))) return; _rare = new BoxRareState(); } _rare.FirstLetterOriginatingBox = value; } }

        /// <summary>
        /// Idempotency guard set on the real matched element <c>E</c> (not the split box, since the
        /// split point may be several levels below <c>E</c> and isn't necessarily among its direct
        /// children) once <c>::first-letter</c> synthesis has been attempted for it.
        /// </summary>
        public bool FirstLetterProcessed { get => _rare is null ? default(bool) : _rare.FirstLetterProcessed; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.FirstLetterProcessed = value; } }

        /// <summary>
        /// Set during <see cref="CssData.DoesSelectorMatch(Css.CompoundSelector, ICssDomNode?)"/> when some
        /// rule's <c>*::first-letter</c> selector matches this box. The actual DFS-and-split (see
        /// <c>DomParser.ApplyFirstLetterPseudoElements</c>) is deliberately deferred to a separate
        /// pass run after the whole document's cascade completes, rather than performed immediately
        /// here like <see cref="IsBeforePseudoElement"/>/<see cref="IsAfterPseudoElement"/>/
        /// <see cref="IsMarkerPseudoElement"/> are - finding the right descendant to split needs to
        /// know which descendants are block-level, and <c>Display</c> isn't reliably resolved for any
        /// of this box's descendants until their own cascade pass has run (this box's own cascade
        /// pass, where selector matching happens, completes *before* recursing into children).
        /// </summary>
        /// <summary>The style the cascade last made of this box, with what it does after the declarations (<c>DomParser.FinishStyle</c>, logical properties) and before anything the load or an update does to the box later: what a restyle compares a new cascade with. Null for a box the cascade has not reached.</summary>
        internal ComputedStyle? CascadeResult { get; set; }

        internal bool MatchesFirstLetterSelector { get => _rare is null ? default(bool) : _rare.MatchesFirstLetterSelector; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.MatchesFirstLetterSelector = value; } }

        /// <summary>
        /// When non-null, this box establishes an inline formatting context (e.g. a <c>&lt;p&gt;</c>)
        /// whose <c>::first-line</c> is styled by some rule - a fully-cascaded, detached shadow
        /// <see cref="CssBox"/> (never attached to the real tree) holding the resolved subset of
        /// properties CSS2.1 allows on <c>::first-line</c> (font, color, background,
        /// text-decoration, word/letter-spacing, vertical-align). Unlike <c>::before</c>/<c>::after</c>/
        /// <c>::marker</c>/<c>::first-letter</c>, no box is spliced into the real tree - "the first
        /// formatted line" is a layout-time-only concept (which words end up on it depends on line-
        /// wrapping, not known until <see cref="CssLayoutEngine.FlowBox"/> runs), so this is consulted
        /// there and at paint time per-word (see <see cref="CssRect.FirstLineStyle"/>) instead. Resolved
        /// once, in <c>DomParser.CascadeApplyStyles</c>, right after this box's own normal cascade
        /// completes (its own properties are needed as this shadow box's inherited baseline).
        /// </summary>
        internal CssBox? ResolvedFirstLineStyle { get => _rare is null ? default(CssBox?) : _rare.ResolvedFirstLineStyle; set { if (_rare is null) { if (EqualityComparer<CssBox?>.Default.Equals(value, default(CssBox?))) return; _rare = new BoxRareState(); } _rare.ResolvedFirstLineStyle = value; } }

        /// <summary>
        /// The style this inline box (an element, a pseudo-element or a run of text) has on the first formatted line of a block that has a
        /// <c>::first-line</c> rule: a detached <see cref="CssBox"/> that inherits from its parent's first-line style instead of from the parent,
        /// with the box's own declarations applied over it (<see href="https://www.w3.org/TR/css-pseudo-4/#first-line-inheritance">CSS Pseudo-Elements 4
        /// section 2.1.3</see>). So an inline that declares no font takes the <c>::first-line</c> one, and one that declares its own keeps it. Null when
        /// no first-line style reaches the box, which then uses the block's <see cref="ResolvedFirstLineStyle"/>.
        /// </summary>
        /// <summary>
        /// The advance of the opening punctuation <c>hanging-punctuation: first</c> hangs outside this block's
        /// start edge on its first line (CSS Text 3 §8.1), resolved by the layout engine just before the
        /// block's lines are built; 0 when nothing hangs.
        /// </summary>
        internal double HangingFirstWidth { get => _rare is null ? default(double) : _rare.HangingFirstWidth; set { if (_rare is null) { if (value == 0d) return; _rare = new BoxRareState(); } _rare.HangingFirstWidth = value; } }

        internal CssBox? FirstLineInlineStyle { get => _rare is null ? default(CssBox?) : _rare.FirstLineInlineStyle; set { if (_rare is null) { if (EqualityComparer<CssBox?>.Default.Equals(value, default(CssBox?))) return; _rare = new BoxRareState(); } _rare.FirstLineInlineStyle = value; } }

        /// <summary>
        /// The computed style of this form control's <c>::placeholder</c>, resolved through the normal
        /// cascade into a detached pseudo-element box. Null unless the control is showing a
        /// placeholder at PDF-generation time.
        /// </summary>
        internal CssBox? ResolvedPlaceholderStyle { get => _rare is null ? default(CssBox?) : _rare.ResolvedPlaceholderStyle; set { if (_rare is null) { if (EqualityComparer<CssBox?>.Default.Equals(value, default(CssBox?))) return; _rare = new BoxRareState(); } _rare.ResolvedPlaceholderStyle = value; } }

        /// <summary>
        /// The style this element's text takes while selected: its <c>::selection</c> rules cascaded into a detached box, inheriting from the
        /// parent's selection style. Resolved on demand (<c>DomParser.ResolveSelectionStyle</c>), so a document that never shows a selection pays
        /// nothing; null when no rule applies.
        /// </summary>
        internal CssBox? ResolvedSelectionStyle { get => _rare is null ? default(CssBox?) : _rare.ResolvedSelectionStyle; set { if (_rare is null) { if (EqualityComparer<CssBox?>.Default.Equals(value, default(CssBox?))) return; _rare = new BoxRareState(); } _rare.ResolvedSelectionStyle = value; } }

        /// <summary>
        /// The styles this element's text takes in the other highlights (<c>::highlight(name)</c>, <c>::spelling-error</c>, ...), by pseudo-element name,
        /// resolved on demand like <see cref="ResolvedSelectionStyle"/>; a name present with a null value has been resolved and no rule applies.
        /// </summary>
        internal Dictionary<string, CssBox?> HighlightStyles => (_rare ??= new BoxRareState()).HighlightStyles ??= [];

        /// <summary>Idempotency guard for <see cref="ResolvedSelectionStyle"/>.</summary>
        internal bool SelectionStyleProcessed { get => _rare is not null && _rare.SelectionStyleProcessed; set { if (_rare is null) { if (!value) return; _rare = new BoxRareState(); } _rare.SelectionStyleProcessed = value; } }

        /// <summary>Idempotency guard for <see cref="ResolvedPlaceholderStyle"/> resolution.</summary>
        internal bool PlaceholderStyleProcessed { get; set; }

        /// <summary>
        /// Idempotency guard for <see cref="ResolvedFirstLineStyle"/>'s resolution, since a box's own
        /// cascade phase (where it's set) can run more than once is never expected in practice, but
        /// this mirrors <see cref="FirstLetterProcessed"/>'s defensive convention.
        /// </summary>
        internal bool FirstLineProcessed { get; set; }

        /// <summary>
        /// Set (on the real <c>&lt;html&gt;</c> or <c>&lt;body&gt;</c> box, whichever was chosen) by
        /// <see cref="HtmlContainerInt.ResolveCanvasBackground"/> per CSS Backgrounds 3 §2.11.2: that box's
        /// background has been "promoted" to fill the whole page canvas on every page (see
        /// <see cref="FragmentPainter.PaintCanvasBackground"/>), so this box's own normal background
        /// pass must no-op instead of painting the same background a second time at its own (possibly
        /// much smaller than the page) laid-out rect.
        /// </summary>
        /// <summary>
        /// Set on a box whose computed <c>position</c> is <c>fixed</c> but whose containing block is an ancestor that layout or paint containment applies to
        /// (css-contain-2 §3.2, §3.4) rather than the page: it is placed like an absolute box (<c>DomParser.NormalizeFixedInContainment</c> gives it that
        /// <see cref="StyleCarrier.Position"/>), but it keeps what is specific to a fixed box that an absolute one does not have - its own stacking context.
        /// </summary>
        internal bool FixedInContainment { get => _rare is not null && _rare.FixedInContainment; set { if (_rare is null) { if (!value) return; _rare = new BoxRareState(); } _rare.FixedInContainment = value; } }

        /// <summary>
        /// Set on a <c>content-visibility: auto</c> box whose contents are skipped because it is not relevant to the user (<c>DomParser.SkipHiddenContents</c>): it
        /// has size containment while they are, like <c>content-visibility: hidden</c> always does.
        /// </summary>
        internal bool AutoSkipped { get => _rare is not null && _rare.AutoSkipped; set { if (_rare is null) { if (!value) return; _rare = new BoxRareState(); } _rare.AutoSkipped = value; } }

        internal bool SuppressOwnBackgroundPaint { get => _rare is null ? default(bool) : _rare.SuppressOwnBackgroundPaint; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.SuppressOwnBackgroundPaint = value; } }

        /// <summary>
        /// Set on a <c>&lt;table&gt;</c> box that has a caption, alongside <see cref="SuppressOwnBackgroundPaint"/>:
        /// CSS 2.1 §17.4's own border/background belong to the row grid alone, not to the table+caption
        /// assembly this box's <see cref="Location"/>/<c>ActualBottom</c> still
        /// span - see <see cref="TableGridDecorationBox"/>, which paints the border this box no longer
        /// does, at the grid's own rect. Issue #721.
        /// </summary>
        internal bool SuppressOwnBorderPaint { get => _rare is null ? default(bool) : _rare.SuppressOwnBorderPaint; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.SuppressOwnBorderPaint = value; } }

        /// <summary>
        /// On a <c>&lt;table&gt;</c> box with a caption, the anonymous leaf <see cref="CssLayoutEngineTable"/>
        /// gives the row grid to carry its own border/background - see <see cref="SuppressOwnBorderPaint"/>.
        /// Null for every other box, including a captionless table (the overwhelming majority, for which
        /// this box's own border/background already correctly wrap only the grid with no caption to
        /// exclude - see .claude/recent-fixes/2026-08-13-table-caption-grid-only-border-background.md /
        /// issue #721).
        /// </summary>
        internal CssBox? TableGridDecorationBox { get => _rare is null ? default(CssBox?) : _rare.TableGridDecorationBox; set { if (_rare is null) { if (EqualityComparer<CssBox?>.Default.Equals(value, default(CssBox?))) return; _rare = new BoxRareState(); } _rare.TableGridDecorationBox = value; } }

        /// <summary>
        /// True on the box <see cref="TableGridDecorationBox"/> points to (never set anywhere else) - a
        /// synthetic, paint-only <c>Boxes[0]</c> with no author content, counters, or margin of its own.
        /// Checked by every generic "first in-flow child"/"previous sibling" walk that a real content box
        /// occupying that slot would otherwise need to answer for - <see cref="BreakPropagation"/>'s
        /// break-before/after propagation, <see cref="Utils.DomUtils.GetPreviousSibling"/>,
        /// <see cref="CssCounterEngine"/>'s own sibling walk, and <see cref="FoldOwnAdjoiningBlockStartMargins"/>'s
        /// margin-collapse lookahead - each of which must see whatever the table's own first *real* child
        /// (its caption) sees, not this box. Issue #721.
        /// </summary>
        internal bool IsTableGridDecorationBox { get => _rare is null ? default(bool) : _rare.IsTableGridDecorationBox; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.IsTableGridDecorationBox = value; } }

        /// <summary>
        /// True on the anonymous block box <c>DomParser.CorrectInlineBoxesParent</c> generates around a
        /// run of inline siblings when their parent also holds a block-level child (CSS 2.1
        /// <see href="https://www.w3.org/TR/CSS21/visuren.html#anonymous-block-level">&#167;9.2.1.1</see>),
        /// and never set anywhere else - the marker that says "the content inside me is one run of the
        /// parent's own inline content", which nothing else about the box records.
        /// <para>
        /// Read by the intrinsic-width walk (<see cref="StartsNewLine"/>): a <c>float</c> is blockified
        /// (CSS 2.1 §9.7) and so forces one of these wrappers around the inline content it sits beside,
        /// but the float is out of flow and is *placed* on that content's line (§9.5) rather than on one
        /// of its own. Without this marker the walk cannot tell such a wrapper from a real in-flow block
        /// sibling, and measured the two as competing lines (issue #1033).
        /// </para>
        /// </summary>
        /// <summary>The anonymous block around everything in a <c>details</c> element but its first <c>summary</c>: the box the HTML Standard calls the details content slot (<c>::details-content</c>), whose contents are not rendered while the element is closed.</summary>
        internal bool IsDetailsContent { get => _rare is null ? default(bool) : _rare.IsDetailsContent; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.IsDetailsContent = value; } }
        internal bool IsInlineRunWrapper { get => _rare is null ? default(bool) : _rare.IsInlineRunWrapper; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.IsInlineRunWrapper = value; } }
        /// <summary>A table cell that a <see cref="CssSpacingBox"/> stands in for in each later row it spans, so the fragment walk reaches it more than once.</summary>
        internal bool IsRowSpanningCell { get => _rare is null ? default(bool) : _rare.IsRowSpanningCell; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.IsRowSpanningCell = value; } }

        /// <summary>
        /// True for the anonymous block <see cref="DomParser.CorrectReplacedElementBoxes"/> builds
        /// around a <c>display: block</c> <c>&lt;img&gt;</c>/inline <c>&lt;svg&gt;</c> so the element -
        /// which this engine can only size as a single atomic inline "word" - has somewhere to be one.
        /// That wrapper is never a real inline formatting context an author could see or style; it exists
        /// purely so the replaced element's own box (reparented under it, with its <c>Display</c> forced
        /// back to <c>inline</c>) has a containing line. <see cref="CssLayoutEngine.LineBoxContributionOf"/>
        /// reads this to skip the CSS 2.1 §10.8 strut it would otherwise reserve under the image - the
        /// exact gap <c>display: block</c> is meant to opt an image out of (issue #1127).
        /// </summary>
        internal bool IsReplacedBlockWrapper { get => _rare is null ? default(bool) : _rare.IsReplacedBlockWrapper; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.IsReplacedBlockWrapper = value; } }

        /// <summary>
        /// Whether this was a <c>display: inline</c> box that <c>DomParser.CorrectBlockInsideInline</c> rewrote to
        /// <c>block</c> because it holds a block-level child. The rewrite is how this engine lays the split out; to
        /// the author it is still an inline box, which is what <see cref="DerivedStyle.IsTransformable"/> asks.
        /// </summary>
        /// <summary>Set when loading removed this text box's leading collapsible white space because the run continued from the box before it, so a text edit can put it back.</summary>
        internal bool LeadingWhitespaceCollapsed;

        /// <summary>The DOM text this text box was made of, or null for a box that is not made of a text node (generated content, a box a parser of its own made, a declarative page's text).</summary>
        internal TextOrigin? TextOrigin { get; set; }

        internal override bool IsInlineBoxSplitByBlock { get => _rare is null ? default(bool) : _rare.IsInlineBoxSplitByBlock; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.IsInlineBoxSplitByBlock = value; } }

        /// <summary>
        /// Whether this box declares any background of its own (a visible <c>background-color</c> and/or
        /// at least one <c>background-image</c>/gradient layer) - used by
        /// <c>HtmlContainerInt.ResolveCanvasBackground</c> to decide, per CSS Backgrounds 3 §2.11.2,
        /// whether <c>&lt;html&gt;</c>'s own background fills the page canvas, falling back to
        /// <c>&lt;body&gt;</c>'s only when html has none.
        /// </summary>
        internal bool HasOwnBackground => RenderUtils.IsColorVisible(ActualBackgroundColor) || BackgroundImages is { Count: > 0 };

        public bool IsPseudoElement => IsBeforePseudoElement || IsAfterPseudoElement || IsMarkerPseudoElement || IsPlaceholderPseudoElement || IsFirstLetterPseudoElement
            || IsFootnoteCallPseudoElement || IsFootnoteMarkerPseudoElement;

        /// <summary>
        /// is the box "Display" is "Inline", is this is an inline box and not block.
        /// </summary>
        public bool IsInline => DerivedStyle.ActualDisplay is Keywords.Inline or Keywords.InlineBlock or Keywords.InlineTable or Keywords.InlineFlex or Keywords.InlineGrid;

        /// <summary>
        /// is the box "Display" is "Block", is this is a block box and not inline.
        /// </summary>
        public bool IsBlock => DerivedStyle.ActualDisplay == Keywords.Block;

        public bool IsFloated => Float.Value is Floating.Left or Floating.Right or Floating.Inside or Floating.Outside
            or Floating.InlineStart or Floating.InlineEnd;

        /// <summary>
        /// CSS Page Floats: <c>float: top/bottom/top-bottom/snap</c> - floats to the block-start/block-end
        /// edge of a page or column rather than wrapping inline content beside it like <see cref="IsFloated"/>'s
        /// values do. A separate predicate rather than folded into <see cref="IsFloated"/> because these four
        /// values never call <c>CssLayoutEngine.FloatBoxLeft</c>/<c>FloatBoxRight</c> or share a line with
        /// inline content - see <c>CssLayoutEngine.FloatBox</c>'s own dispatch.
        /// </summary>
        public bool IsPageFloated => Float.Value is Floating.Top or Floating.Bottom or Floating.TopBottom or Floating.Snap;

        /// <summary>
        /// This box's <see cref="Floating"/> value resolved to the physical <see cref="Floating.Left"/>/
        /// <see cref="Floating.Right"/> side every float-interaction algorithm (collision scanning,
        /// <c>clear</c>, inline wrap-around) actually needs - <see cref="Floating.Left"/>/<see cref="Floating.Right"/>
        /// pass through unchanged, <see cref="Floating.Inside"/>/<see cref="Floating.Outside"/> resolve via
        /// <see cref="PageRuleResolver.IsRightPage"/> against this box's own current <see cref="Location"/>
        /// (the same primitive <c>@page :left</c>/<c>:right</c> selection uses: odd 1-based page number =
        /// right/recto page - <c>inside</c> is the edge nearest the spine, so it resolves to left on a
        /// right page and right on a left page; <c>outside</c> is the mirror), and everything else
        /// (<see cref="Floating.None"/>, <see cref="Floating.Footnote"/>, a page-area value) answers
        /// <see cref="Floating.None"/> since none of them are a physical side at all.
        /// </summary>
        /// <remarks>
        /// A computed property rather than a value <c>CssLayoutEngine.FloatBox</c> caches once, because
        /// every consumer below needs the CURRENT resolution against this box's own (already-settled, for
        /// an already-placed float) <see cref="Location"/> - caching would have to be invalidated exactly
        /// when a re-layout pass moves the box to a different-parity page, which a plain field can't do
        /// safely without also tracking the layout generation it was cached against. Reading <see cref="StyleCarrier.Float"/>
        /// itself never gets rewritten to the resolved side for the same reason: a permanent rewrite would
        /// survive into a LATER layout attempt (this document is laid out more than once - convergence
        /// loops, per-page reflow) and could no longer be re-resolved if the box's landing page's parity
        /// changed between attempts.
        /// </remarks>
        internal Floating EffectiveFloatSide =>
            Float.Value switch
            {
                Floating.Left => Floating.Left,
                Floating.Right => Floating.Right,
                Floating.Inside or Floating.Outside => ResolveInsideOutsideSide(),
                Floating.InlineStart => ResolveInlineSide(inlineStart: true),
                Floating.InlineEnd => ResolveInlineSide(inlineStart: false),
                _ => Floating.None
            };

        /// <summary>
        /// This box's <see cref="StyleCarrier.Clear"/> value resolved to the physical <see cref="ClearMode.Left"/>/
        /// <see cref="ClearMode.Right"/> the clearance algorithms compare against
        /// <see cref="EffectiveFloatSide"/>: <c>inline-start</c>/<c>inline-end</c> resolve as
        /// <see cref="Floating.InlineStart"/>/<see cref="Floating.InlineEnd"/> do, and every other value
        /// passes through unchanged.
        /// </summary>
        internal ClearMode EffectiveClear =>
            Clear.Value switch
            {
                ClearMode.InlineStart => ResolveInlineSide(inlineStart: true) == Floating.Left ? ClearMode.Left : ClearMode.Right,
                ClearMode.InlineEnd => ResolveInlineSide(inlineStart: false) == Floating.Left ? ClearMode.Left : ClearMode.Right,
                var physical => physical
            };

        /// <summary>
        /// The physical side an <c>inline-start</c>/<c>inline-end</c> <c>float</c> or <c>clear</c> names.
        /// </summary>
        /// <remarks>
        /// <see href="https://www.w3.org/TR/css-logical-1/#float-clear">CSS Logical Properties §2.2</see>:
        /// the mapping "uses the writing mode of the element's containing block", and inline-start is the
        /// line-left side when that block's <c>direction</c> is <c>ltr</c> and the line-right side when it is
        /// <c>rtl</c> (<see href="https://www.w3.org/TR/css-writing-modes-4/#logical-to-physical">Writing Modes 4
        /// §6.4</see>). <c>left</c>/<c>right</c> are line-relative too, so the answer is the same in every
        /// writing mode: the returned <see cref="Floating.Left"/>/<see cref="Floating.Right"/> is the
        /// line-left/line-right side, which is what every float algorithm here already reads.
        /// Resolved when asked rather than cached, like <see cref="ResolveInsideOutsideSide"/>: the
        /// containing block's direction is a cascaded value that layout reads, and the computed value of the
        /// property stays the keyword.
        /// </remarks>
        private Floating ResolveInlineSide(bool inlineStart)
        {
            var rtl = ContainingBlock.Direction.Value == DirectionMode.Rtl;
            return inlineStart != rtl ? Floating.Left : Floating.Right;
        }

        private Floating ResolveInsideOutsideSide()
        {
            var onRightPage = HtmlContainer is { HasRealPageGrid: true } container &&
                               PageRuleResolver.IsRightPage(container.SlotStartingAt(Location.Y) + 1);
            var isRight = Float.Value == Floating.Inside ? !onRightPage : onRightPage;
            return isRight ? Floating.Right : Floating.Left;
        }

        public bool IsOutOfFlow => IsFloated || IsPageFloated || IsAbsolutelyPositioned;

        /// <summary>
        /// An absolutely positioned box: <c>position: absolute</c> or <c>fixed</c>
        /// (<see href="https://www.w3.org/TR/CSS21/visuren.html#absolute-positioning">CSS 2.1 §9.6</see>).
        /// </summary>
        internal bool IsAbsolutelyPositioned => Position.Value is PositionMode.Absolute or PositionMode.Fixed;

        /// <summary>
        /// <see cref="IsOutOfFlow"/> plus <see cref="IsRunningPositioned"/> - every reason a box
        /// contributes nothing to its parent's in-flow content (size, sibling adjacency, printable-content
        /// detection). Deliberately a separate predicate from <see cref="IsOutOfFlow"/> rather than folded
        /// into it: <see cref="IsOutOfFlow"/> also gates the absolute/fixed <i>placement</i> machinery
        /// (<c>CommitBlockChildOffset</c>), which a running box must never enter at all - it is excluded
        /// from flow far more completely than "out of flow but still positioned like <c>absolute</c>".
        ///
        /// See also <see cref="IsFixedOrInRunningElement"/>, which is narrower and answers a different
        /// question — whether a box is painted outside the flow <see cref="HtmlContainerInt.ActualSize"/>
        /// measures, rather than whether it contributes to its parent's in-flow content.
        /// </summary>
        internal bool IsExcludedFromFlow => IsOutOfFlow || IsRunningPositioned;

        /// <summary>
        /// Is the css box clickable (by default only an "a" element with an href is clickable) - per
        /// WHATWG, an element is a hyperlink purely by virtue of being an &lt;a&gt; with an href
        /// attribute; a coexisting id/name (e.g. `&lt;a id="toc-1" href="#ch1"&gt;`, both a link source
        /// and a fragment target - a common real-world pattern) has no bearing on that and must not
        /// exclude it, since this also drives real PDF link-annotation generation
        /// (<see cref="DomUtils.GetAllLinkBoxes"/>) and tagged-PDF /Link mapping, not just :link matching.
        /// </summary>
        public virtual bool IsClickable => HtmlTag is { Name: HtmlConstants.A } && HtmlTag.HasAttribute("href");

        /// <summary>
        /// Whether this box, or any ancestor, is <c>position: fixed</c> or
        /// <c>position: running()</c> - i.e. painted somewhere other than the flow.
        ///
        /// One ancestor walk answering both, rather than <see cref="IsFixed"/> followed by a
        /// second walk for the running case: this runs at the end of every box's layout, so a
        /// duplicate walk is a measurable cost on a deep document for an answer already in hand.
        ///
        /// A running element is placed in a page MARGIN box, so its width is bounded by the page
        /// margin band and not by the flow's content box. It is legitimate, and normal, for it to
        /// be wider than the content box: a header that spans the full page is exactly that.
        /// Letting it grow <see cref="HtmlContainerInt.ActualSize"/> therefore reports the document
        /// as overflowing its own page when nothing in the flow does, and <c>ShrinkToFit</c> then
        /// scales the whole document down to fit content that was never in the flow. Measured: a
        /// Letter invoice with a company header and footer shrank to 0.968 while the same document
        /// with both bands removed did not shrink at all.
        ///
        /// Walks ancestors rather than testing this box alone because the band's own wrapper divs
        /// are CHILDREN of the running box and each grows ActualSize in its own right.
        ///
        /// <b>Not <see cref="IsExcludedFromFlow"/>, deliberately.</b> That answers the adjacent-sounding
        /// question "does this box contribute to its PARENT's in-flow content", and is the wider set:
        /// it includes <see cref="IsOutOfFlow"/>, so absolute and floated boxes too. This one answers
        /// "is this box painted somewhere other than the flow whose extent
        /// <see cref="HtmlContainerInt.ActualSize"/> reports", and the gate here only ever excluded
        /// <c>fixed</c>. Widening it to the whole of <see cref="IsExcludedFromFlow"/> would silently
        /// stop absolutely-positioned and floated content growing <c>ActualSize</c> as well — a real
        /// behaviour change well beyond the running-element defect, and one <c>ShrinkToFit</c> would
        /// feel immediately. Two predicates because there are two questions.
        ///
        /// The <c>Position.Value == PositionMode.Fixed</c> test is written out rather than reading
        /// <see cref="IsFixed"/> per ancestor, because <see cref="IsFixed"/> is itself an ancestor walk
        /// and nesting the two is quadratic. <see cref="IsFixed"/> is <c>virtual</c> but has no override
        /// in the tree today; if one is ever added, this walk will not pick it up and both will need to
        /// change together.
        /// </summary>
        internal bool IsFixedOrInRunningElement
        {
            get
            {
                for (var box = this; box is not null; box = box.ParentBox)
                {
                    if (box.Position.Value == PositionMode.Fixed || box.IsRunningPositioned)
                        return true;

                    if (box.ParentBox == box)
                        break;
                }

                return false;
            }
        }

        /// <summary>
        /// Gets a value indicating whether this instance or one of its parents has Position = fixed.
        /// </summary>
        /// <value>
        ///   <c>true</c> if this instance is fixed; otherwise, <c>false</c>.
        /// </value>
        public virtual bool IsFixed
        {
            get
            {
                if (Position.Value == PositionMode.Fixed)
                    return true;

                if (this.ParentBox == null)
                    return false;

                CssBox parent = this;

                while (!(parent.ParentBox == null || parent == parent.ParentBox))
                {
                    parent = parent.ParentBox;

                    if (parent.Position.Value == PositionMode.Fixed)
                        return true;
                }

                return false;
            }
        }

        public virtual bool IsTableRowGroupBox => DerivedStyle.ActualDisplay is Keywords.TableRowGroup or Keywords.TableHeaderGroup or Keywords.TableFooterGroup;

        /// <summary>
        /// Maps page number → last row bottom Y on that page. Set by CssLayoutEngineTable when rows break across pages.
        /// Used during paint to clip the table box border to the actual content height on each page.
        /// </summary>
        /// <summary>
        /// The page grid in the continuous coordinates of the row this table is laying out cells of, set
        /// only while those cells are laid out and only where the table slices a row across bands - see
        /// <see cref="RunBandGrid"/>.
        /// </summary>
        internal IPageGrid? SlicedRowGrid { get => _rare?.SlicedRowGrid; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.SlicedRowGrid = value; } }

        /// <summary>
        /// Whether this table's row loop stopped inside a row - a cell ran out of fragmentainer before it ran
        /// out of content (css-tables-3 §6.1) - on this layout or on an earlier pass of it.
        /// </summary>
        /// <remarks>
        /// A break taken between two rows is recorded in <see cref="PageBreakBottoms"/>; one taken inside a
        /// row is not, because the slice bottom that dictionary holds clips the table's borders. This is the
        /// other half of "the table fragmented", which is what <see cref="PaginatedItsOwnContentWithoutBreaking"/>
        /// has to read, or a table that fragmented inside a row is moved whole as if it had not.
        /// </remarks>
        internal bool TableBrokeInsideARow { get => _rare is not null && _rare.TableBrokeInsideARow; set { if (_rare is null) { if (!value) return; _rare = new BoxRareState(); } _rare.TableBrokeInsideARow = value; } }

        internal Dictionary<int, double>? PageBreakBottoms { get => _rare is null ? default(Dictionary<int, double>?) : _rare.PageBreakBottoms; set { if (_rare is null) { if (EqualityComparer<Dictionary<int, double>?>.Default.Equals(value, default(Dictionary<int, double>?))) return; _rare = new BoxRareState(); } _rare.PageBreakBottoms = value; } }

        /// <summary>
        /// A <c>border-collapse: collapse</c> table's own logical row×column grid. Set on the table box by
        /// <see cref="CssLayoutEngineTable"/> every pass (deterministic from markup + computed style, so -
        /// unlike <see cref="TableSetup"/> - never needs carrying across a resumed pass); null for a
        /// <c>separate</c> table, which builds neither this nor <see cref="CollapsedBorders"/>.
        /// </summary>
        internal TableGrid? CollapsedBorderGrid { get => _rare is null ? default(TableGrid?) : _rare.CollapsedBorderGrid; set { if (_rare is null) { if (EqualityComparer<TableGrid?>.Default.Equals(value, default(TableGrid?))) return; _rare = new BoxRareState(); } _rare.CollapsedBorderGrid = value; } }

        /// <summary>
        /// The table's own logical row×column grid wherever paint needs to know which column a cell starts in: a
        /// <c>collapse</c> table (the same grid as <see cref="CollapsedBorderGrid"/>) and any table with column boxes, whose
        /// backgrounds each cell paints over its own area (CSS 2.1 §17.5.1). Null for a <c>separate</c> table without
        /// <c>&lt;col&gt;</c>/<c>&lt;colgroup&gt;</c>, which has no column background to paint.
        /// </summary>
        internal TableGrid? TableGrid { get => _rare is null ? default(TableGrid?) : _rare.TableGrid; set { if (_rare is null) { if (EqualityComparer<TableGrid?>.Default.Equals(value, default(TableGrid?))) return; _rare = new BoxRareState(); } _rare.TableGrid = value; } }

        /// <summary>CSS 2.1 §17.6.2's resolution of <see cref="CollapsedBorderGrid"/> - see its own remarks.</summary>
        internal CollapsedBorderModel? CollapsedBorders { get => _rare is null ? default(CollapsedBorderModel?) : _rare.CollapsedBorders; set { if (_rare is null) { if (EqualityComparer<CollapsedBorderModel?>.Default.Equals(value, default(CollapsedBorderModel?))) return; _rare = new BoxRareState(); } _rare.CollapsedBorders = value; } }

        /// <summary>The edges of this box's own border stroke that <c>FragmentPainter</c> must not paint - see <see cref="BorderEdges"/>.</summary>
        internal BorderEdges SuppressedBorderEdges { get; set; }

        /// <summary>
        /// Set on a <c>border-collapse: collapse</c> table's own box, mirroring
        /// <see cref="ColumnRuleSegments"/>'s pattern for cross-fragment paint data carried on the box
        /// rather than derivable from one box's own geometry - one entry per resolved grid-line run, see
        /// <see cref="CollapsedBorderSegment"/>.
        /// </summary>
        internal List<CollapsedBorderSegment>? CollapsedBorderSegments { get => _rare is null ? default(List<CollapsedBorderSegment>?) : _rare.CollapsedBorderSegments; set { if (_rare is null) { if (EqualityComparer<List<CollapsedBorderSegment>?>.Default.Equals(value, default(List<CollapsedBorderSegment>?))) return; _rare = new BoxRareState(); } _rare.CollapsedBorderSegments = value; } }

        /// <summary>
        /// Where this table's row loop stopped, or null when it reached the end of its body rows. Null on
        /// every box that is not a table.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The second thing a table pass hands the next, alongside <see cref="Fragmentation.TableSetup"/>,
        /// and it is already a <see cref="BreakToken"/>. The row loop is the only thing that ever sees a
        /// cell stop, because a box's record is readable only at the instant its layout returns; this is
        /// where the loop says so.
        /// </para>
        /// <para>
        /// The same record is also published as this box's <see cref="PendingBreakToken"/>, and that is
        /// the copy the rest of layout acts on: <see cref="PerformLayoutImp"/> returns early on it,
        /// <see cref="PublishBreakToTheContextRoot"/> hands it to the fragmentation context, and the
        /// parent's child loop stops and wraps it into a link naming this table, which is how the driver
        /// comes back for the rows after the stop.
        /// </para>
        /// <para>
        /// The two are not redundant, because they have different lifetimes. <see cref="BeginLayoutPass"/>
        /// clears <see cref="PendingBreakToken"/> at the top of every layout of this box, so it answers
        /// only at the instant that layout returns; this field is cleared by the engine's own constructor
        /// instead, so it still says what the last run concluded once the whole document is laid out —
        /// which is the only form of the answer anything after layout can ask for.
        /// </para>
        /// </remarks>
        internal TableBreakToken? TableContinuation { get => _rare is null ? default(TableBreakToken?) : _rare.TableContinuation; set { if (_rare is null) { if (EqualityComparer<TableBreakToken?>.Default.Equals(value, default(TableBreakToken?))) return; _rare = new BoxRareState(); } _rare.TableContinuation = value; } }

        /// <summary>
        /// What <c>CssLayoutEngineTable</c> settled once for this table, kept here because the engine is
        /// constructed afresh every time it runs. Null on every box that is not a table, and on a table
        /// until its first layout.
        /// </summary>
        /// <remarks>
        /// Replaced wholesale by every layout of this table that does not continue an earlier fragmentainer
        /// pass, which is what keeps a re-layout — the per-page-width reflow loop, <c>ShrinkToFit</c>, a
        /// §4.3 relocation — starting from the markup. A resumed pass over a table that has settled nothing
        /// replaces it too, since there is nothing to inherit and nothing an earlier pass could be
        /// destroyed by. See <see cref="Fragmentation.TableSetup"/> for what a resumed pass inherits from it
        /// and why each of those things is destructive when done twice.
        /// </remarks>
        internal TableSetup? TableSetup { get => _rare is null ? default(TableSetup?) : _rare.TableSetup; set { if (_rare is null) { if (EqualityComparer<TableSetup?>.Default.Equals(value, default(TableSetup?))) return; _rare = new BoxRareState(); } _rare.TableSetup = value; } }

        /// <summary>
        /// Per-row minimum row-axis extents a measurement pass computed for this table, because its own
        /// explicit CSS 2.1 §17.5.3 <c>height</c>/<c>min-height</c> exceeded the rows' natural total -
        /// see <see cref="CssLayoutEngineTable.PerformLayout"/>. Set only for the duration of the
        /// redo pass that applies them (cleared again once that pass returns), and read by
        /// <see cref="CssLayoutEngineTable"/>'s own row-height candidate as one more floor alongside a
        /// row's own explicit height. Null on every box that is not a table, and on a table whenever no
        /// redistribution is in progress - which is every table without an explicit height/min-height,
        /// and every pass of one that has.
        /// </summary>
        internal IReadOnlyDictionary<CssBox, double>? RowHeightRedistribution { get => _rare is null ? default(IReadOnlyDictionary<CssBox, double>?) : _rare.RowHeightRedistribution; set { if (_rare is null) { if (EqualityComparer<IReadOnlyDictionary<CssBox, double>?>.Default.Equals(value, default(IReadOnlyDictionary<CssBox, double>?))) return; _rare = new BoxRareState(); } _rare.RowHeightRedistribution = value; } }

        /// <summary>
        /// Accumulates, across a table whose row loop must continue into a separate, later top-level
        /// layout pass (its own <see cref="PendingBreakToken"/> still set when a pass of
        /// <see cref="CssLayoutEngineTable.PerformLayout"/> returns), how much of the row axis (CSS 2.1
        /// §17.5.3's row direction - physical height for horizontal-tb, physical width for
        /// vertical-rl/vertical-lr) each earlier pass's own rows actually consumed. The chain's own first
        /// pass measures its contribution from the table's true row-axis-start coordinate (folding in
        /// whatever leading row-axis border, top caption, and border-spacing that pass alone lays out);
        /// a later pass continuing it measures from wherever <i>that pass's own cursor</i> resumed instead
        /// (the resumed fragmentainer's own content top), deliberately excluding the page-boundary gap
        /// before it - that gap is not content, and folding it in would inflate the table's own measured
        /// natural extent by however much whitespace sits at the foot of whichever page a pass stopped on.
        /// See <see cref="CssLayoutEngineTable"/>'s own <c>ThisPassNaturalRowAxisContentLength</c> for the
        /// exact per-pass formula.
        /// </summary>
        /// <remarks>
        /// Null whenever no such continuation is in progress - every table without an explicit
        /// height/min-height, every table whose row loop completes within one top-level pass (the
        /// overwhelming common case, including an ordinary table spanning many pages entirely inside one
        /// call to <c>LayoutBodyRows</c>), and a table's every pass once it has genuinely finished. Reset
        /// to null only on a genuinely fresh top-level entry into <c>PerformLayout</c> (<c>resume is
        /// null</c>), never on the redistribution-redo call that same invocation may make internally - the
        /// redo needs to inherit whatever this invocation is in the middle of accumulating, not restart it.
        /// </remarks>
        internal double? NaturalRowAxisExtentCarry { get => _rare is null ? default(double?) : _rare.NaturalRowAxisExtentCarry; set { if (_rare is null) { if (EqualityComparer<double?>.Default.Equals(value, default(double?))) return; _rare = new BoxRareState(); } _rare.NaturalRowAxisExtentCarry = value; } }

        /// <summary>
        /// The vertical line segments (in absolute document coordinates) to draw between adjacent
        /// columns of a multi-column container — one segment per gap per page-row actually used.
        /// Set by <see cref="CssLayoutEngineColumns"/>, painted by <see cref="FragmentPainter"/>.
        /// </summary>
        internal List<(double X, double Top, double Bottom)>? ColumnRuleSegments { get => _rare is null ? default(List<(double X, double Top, double Bottom)>?) : _rare.ColumnRuleSegments; set { if (_rare is null) { if (EqualityComparer<List<(double X, double Top, double Bottom)>?>.Default.Equals(value, default(List<(double X, double Top, double Bottom)>?))) return; _rare = new BoxRareState(); } _rare.ColumnRuleSegments = value; } }

        public virtual bool IsTableCell => DerivedStyle.ActualDisplay is Keywords.TableCell;

        /// <summary>
        /// Gets the containing block-box of this box. (The nearest parent box with display=block)
        /// </summary>
        /// <remarks>
        /// Also stops at an atomic inline-level box (CSS Display 3 §2.3: <c>inline-table</c>/
        /// <c>inline-block</c>/<c>inline-grid</c>, alongside the <c>inline-flex</c> already here) - each
        /// has its own resolved content box and establishes the containing block for its own normal-flow
        /// descendants (CSS 2.1 §10.1) the same way <c>Flex</c>/<c>InlineFlex</c> already do here, rather
        /// than being skipped past as a plain pass-through inline box. Without this, a percentage width on
        /// a cell inside a table whose own `display` is `inline-table`/`inline-block` resolved against
        /// whatever real block ancestor was next in the chain (commonly a much wider containing `&lt;div&gt;`)
        /// instead of the table's own, narrower width - found via issue #18's real-world document.
        /// </remarks>
        public CssBox ContainingBlock
        {
            get
            {
                if (ParentBox == null)
                {
                    return this; //This is the initial containing block.
                }

                var box = ParentBox;
                while (!box.IsBlock &&
                       box.DerivedStyle.ActualDisplay != Keywords.ListItem &&
                       box.DerivedStyle.ActualDisplay != Keywords.Table &&
                       box.DerivedStyle.ActualDisplay != Keywords.TableCell &&
                       box.DerivedStyle.ActualDisplay != Keywords.Flex &&
                       box.DerivedStyle.ActualDisplay != Keywords.InlineFlex &&
                       box.DerivedStyle.ActualDisplay != Keywords.Grid &&
                       box.DerivedStyle.ActualDisplay != Keywords.InlineGrid &&
                       box.DerivedStyle.ActualDisplay != Keywords.InlineTable &&
                       box.DerivedStyle.ActualDisplay != Keywords.InlineBlock &&
                       box.ParentBox != null)
                {
                    box = box.ParentBox;
                }

                //Comment this following line to treat always superior box as block
                if (box == null)
                    throw new Exception("There's no containing block on the chain");

                return box;
            }
        }

        /// <summary>
        /// Which kind of <c>@container</c> eligibility <see cref="FindNearestQueryContainer"/> should
        /// check. CSS Containment 3 SS7.2: a <c>size</c>/<c>inline-size</c> query container is required for
        /// size-feature conditions (<c>width</c>/<c>height</c>/etc.), but a style-feature (<c>style()</c>)
        /// query is eligible against any element that declares <c>container-type</c> at all - including
        /// its initial <c>normal</c> value, which only opts an element out of *size* containment, not out
        /// of being a query container for style queries.
        /// </summary>
        internal enum QueryKind { Size, Style }

        /// <summary>
        /// Walks ancestors (starting at <see cref="ParentBox"/>, never this box itself) for the nearest
        /// one eligible as an <c>@container</c> query container, per CSS Containment 3 SS7.2. With
        /// <paramref name="name"/> given, the ancestor's own <see cref="StyleCarrier.ContainerName"/> list
        /// (whitespace-separated <c>&lt;custom-ident&gt;</c>s, case-sensitive) must contain it; with no
        /// name, the nearest eligible ancestor wins regardless of its own name. Returns <c>null</c> when no
        /// eligible ancestor exists - CSS Containment 3's "unknown" query-container state, which callers
        /// must treat as falsy for <c>@container</c> (a deliberate divergence from how <c>@media</c>
        /// features fall back to permissive-true on missing viewport geometry - a missing container here
        /// is invalid authoring, not a missing render context).
        /// </summary>
        internal CssBox? FindNearestQueryContainer(string? name, QueryKind kind = QueryKind.Size)
        {
            var candidate = ParentBox;
            while (candidate is not null)
            {
                // Style queries: every element is container-type-bearing (normal is the initial value),
                // so only size queries actually restrict eligibility to Size/InlineSize containers.
                var isEligible = kind != QueryKind.Size
                    || candidate.ContainerType.Value is ContainerTypeEnum.Size or ContainerTypeEnum.InlineSize;

                if (isEligible && (name is null || ContainerNameMatches(candidate.ContainerName, name)))
                    return candidate;

                candidate = candidate.ParentBox;
            }

            return null;
        }

        private static bool ContainerNameMatches(string containerName, string queriedName)
        {
            if (string.IsNullOrEmpty(containerName) || containerName == Keywords.None) return false;

            foreach (var part in containerName.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                // <custom-ident> is case-sensitive.
                if (string.Equals(part, queriedName, StringComparison.Ordinal)) return true;
            }

            return false;
        }

        /// <summary>
        /// The nearest unnamed ancestor <c>@container</c> size query container's current content-box
        /// size, resolved for <c>cqw</c>/<c>cqi</c>/<c>cqh</c>/<c>cqb</c>/<c>cqmin</c>/<c>cqmax</c> unit
        /// resolution (CSS Containment 3 SS6.2) - shared by every length-resolution call site (<see
        /// cref="Parse.CssValueParser.ParseLength(string, double, StyleCarrier)"/>, font-size) so there is one
        /// place that decides how a box's nearest container's size is measured, not one per caller.
        /// <c>WidthPt</c>/<c>HeightPt</c> are always the container's own physical width/height (for
        /// <c>cqw</c>/<c>cqh</c>); <c>InlineSizePt</c>/<c>BlockSizePt</c> are the container's own
        /// inline/block axis (for <c>cqi</c>/<c>cqb</c>/<c>cqmin</c>/<c>cqmax</c>), which rotates onto the
        /// orthogonal physical axis under a <c>vertical-rl</c>/<c>vertical-lr</c> container (CSS Writing
        /// Modes 4 SS7.1) - the two pairs only diverge for a vertical container. The axis that's
        /// unconditionally available (an <c>inline-size</c> container already tracks its own physical
        /// width/its own inline axis) vs. gated on <c>size</c> containment (the physical height/the block
        /// axis, which an <c>inline-size</c>-only container doesn't track) rotates along with
        /// <c>InlineSizePt</c>/<c>BlockSizePt</c> too.
        /// </summary>
        internal override (double? WidthPt, double? HeightPt, double? InlineSizePt, double? BlockSizePt) GetContainerRelativeUnitBasis()
        {
            var container = FindNearestQueryContainer(name: null);
            if (container is null) return (null, null, null, null);

            var isSizeContainer = container.ContainerType.Value == ContainerTypeEnum.Size;
            var rawWidthPt = container.ClientRight - container.ClientLeft;
            // A descendant's own width resolves top-down, before this container's own ClientBottom is
            // settled (CssLayoutEngine.ApplyHeight - which a definite height still goes through - runs
            // in this container's own layout epilogue, after its children, including the very descendant
            // asking for this basis, have already been sized). ResolveDefiniteHeightPt sidesteps that by
            // resolving a genuinely definite height directly, since it never depends on content in the
            // first place; an auto/indefinite-percentage height still needs the live (by-then-settled)
            // read (issue #805).
            var rawHeightPt = container.ResolveDefiniteHeightPt() ?? container.ClientBottom - container.ClientTop;

            // A container with no layout in this pass yet (it is being cascaded - word splitting reads a text box's font
            // before any layout exists) has no size to offer. The previous pass's is the best answer there is, and the
            // convergence loop re-runs the pass until the sizes agree.
            if (rawWidthPt <= 0 && HtmlContainer?.PreviousPassContainerSizes is { } previous
                && previous.TryGet(container, out var earlier))
            {
                return (earlier.WidthPt, earlier.HeightPt, earlier.InlineSizePt, earlier.BlockSizePt);
            }

            double? widthPt = rawWidthPt;
            double? heightPt = isSizeContainer ? rawHeightPt : null;

            var isVertical = container.WritingMode.Value.IsVertical();
            double? inlineSizePt = isVertical ? rawHeightPt : rawWidthPt;
            double? blockSizePt = isSizeContainer ? (isVertical ? rawWidthPt : rawHeightPt) : null;

            return (widthPt, heightPt, inlineSizePt, blockSizePt);
        }

        /// <summary>
        /// This box's own definite (non-auto) <c>height</c>, resolved directly from its own
        /// <see cref="StyleCarrier.Height"/> string rather than read live off <see cref="ClientBottom"/> - which, for a
        /// box with a definite height, is not actually settled until that box's own layout epilogue
        /// (<c>CssLayoutEngine.ApplyHeight</c>) runs, well after a descendant may already need it mid-layout
        /// (e.g. <see cref="GetContainerRelativeUnitBasis"/>, issue #805). A definite height never depends
        /// on its OWN content, so resolving it this way ahead of that settling is correct - not an
        /// approximation of a still-unknown value - reusing <see cref="CssLayoutEngine.GetBoxHeight"/> for
        /// the exact same computation (including its <c>min-height</c> clamp and percentage base) so this
        /// never re-derives that logic independently, then mirroring <c>ApplyHeight</c>'s own
        /// <c>max-height</c>/min-height-wins-on-conflict clamp (deliberately against
        /// <see cref="ContainingBlock"/>, not the percentage base <c>GetBoxHeight</c>'s own <c>min-height</c>
        /// clamp uses - an existing inconsistency in <c>ApplyHeight</c> itself this intentionally preserves
        /// rather than "fixes", since the goal here is predicting what <c>ApplyHeight</c> will actually
        /// settle on, not deriving a more spec-consistent number of its own).
        /// <para>
        /// Returns <see langword="null"/> for an <c>auto</c> height, or a <c>height</c>/<c>max-height</c>/
        /// <c>min-height</c> percentage whose own base isn't itself height-calculated yet - both genuinely
        /// still need this box's own content (or an ancestor's own not-yet-settled height) resolved first,
        /// so the caller falls back to the live, by-then-settled read for those.
        /// </para>
        /// </summary>
        internal double? ResolveDefiniteHeightPt()
        {
            if (!CssValueParser.IsValidLength(Height)) return null;

            var height = CssLayoutEngine.GetBoxHeight(this);
            if (height is null) return null;

            var isContainingBlockHeightDefinite = CssLayoutEngine.IsHeightDefinite(ContainingBlock);

            if (!IsTableCell && CssValueParser.IsValidLength(MaxHeight) && (isContainingBlockHeightDefinite || !CssValueParser.DependsOnPercentage(MaxHeight)))
            {
                var maxHeightBasis = CssLayoutEngine.ResolveDefiniteHeightValue(ContainingBlock) ?? ContainingBlock.Size.Height;
                var maxHeight = CssValueParser.ParseLength(MaxHeight, maxHeightBasis, this) + ActualBoxSizeIncludedHeight;

                if (height > maxHeight)
                {
                    height = maxHeight;

                    if (CssValueParser.IsValidLength(MinHeight) && (isContainingBlockHeightDefinite || !CssValueParser.DependsOnPercentage(MinHeight)))
                    {
                        var minHeightBasis = CssLayoutEngine.ResolveDefiniteHeightValue(ContainingBlock) ?? ContainingBlock.Size.Height;
                        var minHeight = CssValueParser.ParseLength(MinHeight, minHeightBasis, this) + ActualBoxSizeIncludedHeight;
                        if (height < minHeight) height = minHeight;
                    }
                }
            }

            return height;
        }


        /// <summary>
        /// The border-box height a flex or grid layout algorithm has already definitely resolved for this
        /// box this layout pass (CSS Flexbox Module Level 1
        /// <see href="https://www.w3.org/TR/css-flexbox-1/#algo-stretch">§9.4</see>/
        /// <see href="https://www.w3.org/TR/css-flexbox-1/#resolve-flexible-lengths">§9.7</see>, CSS Grid
        /// Layout Module Level 1 §11.4) — <see langword="null"/> when neither applies. Exists because
        /// <c>CssLayoutEngineFlex</c>/<c>CssLayoutEngineGrid</c> only ever reflect a resolved height in
        /// <see cref="StyleCarrier.Height"/>'s own CSS string transiently (set it, re-lay the item out, revert it), so
        /// nothing durable would otherwise survive for <c>CssLayoutEngine.IsHeightDefinite</c>/
        /// <c>ResolveDefiniteHeightValue</c> to read afterward — without this, a percentage-height
        /// descendant of a stretched flex/grid item could not resolve
        /// (<see href="https://github.com/jhaygood86/PeachPDF/issues/1167">#1167</see>).
        /// </summary>
        /// <remarks>
        /// <para>
        /// Reset every layout pass by <c>CssLayoutEngineFlex</c>/<c>CssLayoutEngineGrid</c>'s own per-item
        /// loops, before each decides whether this pass's alignment/main-size resolution actually applies
        /// — but only for a box those loops still visit this pass, i.e. one still a flex/grid item under
        /// its current <c>display</c>. A box that stops being a flex/grid item between two passes of the
        /// same layout (e.g. a container query flipping an ancestor's <c>display</c> from <c>flex</c> to
        /// <c>block</c> mid-convergence) is not visited by either loop in the later pass, so this field is
        /// not cleared for it there — a narrow, accepted residual; nothing in the current codebase exercises
        /// that combination, and general per-box invalidation on a <c>display</c> change would need its own
        /// design pass rather than a drive-by fix here.
        /// </para>
        /// <para>
        /// Set from whatever the algorithm's <i>final</i> resolved size is, even when that pass declines
        /// to re-lay the item's own content out because the size is already within tolerance of what an
        /// earlier (pre-resolution) measurement pass used — so a percentage-height descendant laid out
        /// during that earlier, indefinite-basis pass keeps whatever it resolved to then, rather than
        /// being re-laid out against this now-known value. Also a narrow, accepted residual: pre-existing
        /// even before this field existed (that descendant was never re-laid out in this case either way),
        /// not a regression this field introduces.
        /// </para>
        /// </remarks>
        public double? AlgorithmicDefiniteHeight { get => _rare is null ? default(double?) : _rare.AlgorithmicDefiniteHeight; set { if (_rare is null) { if (EqualityComparer<double?>.Default.Equals(value, default(double?))) return; _rare = new BoxRareState(); } _rare.AlgorithmicDefiniteHeight = value; } }

        /// <summary>
        /// Whether <see cref="AlgorithmicDefiniteHeight"/> is the height of a column flex item in a container whose height is auto (a
        /// <c>min-height</c> it grows into included), with no length <c>flex-basis</c> or <c>height</c> of its own. Such a height is not definite
        /// (css-flexbox-1 §9.8 needs a definite container), and when it came from the item's content a percentage of it inside that content is
        /// cyclic too. Only a replaced element seen through an anonymous block asks (<c>CssLayoutEngine.ReplacedPercentageHeightBasis</c>);
        /// every other percentage keeps resolving against the flexed height (issue #1167).
        /// </summary>
        public bool HeightFromContentInIndefiniteFlex { get => _rare is not null && _rare.HeightFromContentInIndefiniteFlex; set { if (_rare is null) { if (!value) return; _rare = new BoxRareState(); } _rare.HeightFromContentInIndefiniteFlex = value; } }

        /// <summary>
        /// Whether <c>margin</c> applies to this box: to every element except the internal table display types, which are all of the table-* ones
        /// other than <c>table</c>, <c>inline-table</c> and <c>table-caption</c> (CSS 2.1 section 8.3).
        /// </summary>
        internal bool MarginApplies => DerivedStyle.ActualDisplay is not (Keywords.TableRowGroup or Keywords.TableHeaderGroup or Keywords.TableFooterGroup
            or Keywords.TableRow or Keywords.TableColumnGroup or Keywords.TableColumn or Keywords.TableCell);

        /// <summary>
        /// Whether <c>padding</c> applies to this box: to every element except table row groups, header and footer groups, rows, column groups and
        /// columns (CSS 2.1 section 8.4); a cell does take padding.
        /// </summary>

        /// <summary>
        /// Gets the actual top's Margin
        /// </summary>
        public double ActualMarginTop =>
            !MarginApplies ? 0 : MarginTop.Value is { IsValue: true, Value: { } marginTop }
                ? CssValueParser.ParseLength(marginTop, ContainingBlock.AvailableWidth, this) + _blockStepMarginTop
                : _blockStepMarginTop;

        /// <summary>
        /// Gets the actual Margin on the left
        /// </summary>
        public double ActualMarginLeft => CssLayoutEngine.GetActualMarginLeft(this);

        /// <summary>The used left margin for this box landing at document Y <paramref name="blockTop"/>.</summary>
        internal double ActualMarginLeftAt(double blockTop) => CssLayoutEngine.GetActualMarginLeft(this, null, blockTop);

        /// <summary>The used right margin for this box landing at document Y <paramref name="blockTop"/>.</summary>
        internal double ActualMarginRightAt(double blockTop) => CssLayoutEngine.GetActualMarginRight(this, null, blockTop);

        /// <summary>
        /// Gets the actual Margin of the bottom
        /// </summary>
        public double ActualMarginBottom =>
            !MarginApplies ? 0 : MarginBottom.Value is { IsValue: true, Value: { } marginBottom }
                ? CssValueParser.ParseLength(marginBottom, ContainingBlock.AvailableWidth, this) + _blockStepMarginBottom
                : _blockStepMarginBottom;

        /// <summary>
        /// Gets the actual Margin on the right
        /// </summary>
        public double ActualMarginRight => CssLayoutEngine.GetActualMarginRight(this);

        /// <summary>
        /// Gets the HTMLTag that hosts this box
        /// </summary>
        public HtmlTag? HtmlTag { get; private set; }

        /// <summary>
        /// Lazily attaches a synthetic tag the first time the declarative document-building API needs to
        /// write an attribute onto an otherwise-tagless box (<c>Layout.ContainerBuilder</c>'s
        /// <c>Class</c>/<c>Id</c>/<c>Tag</c>). Every declaratively-built box already has one
        /// (<see cref="Utils.CssPropertyFactory.CreateAnonymousBox"/>) except a page's own content root
        /// (<c>Layout.PageDescriptorBuilder</c>'s bare <see cref="CreateBlock()"/> call). No-op once a
        /// tag already exists.
        /// </summary>
        internal void EnsureHtmlTag() => HtmlTag ??= new HtmlTag("div");



        /// <summary>
        /// This element's resolved language: its own `lang` attribute if non-empty, else the nearest
        /// ancestor's, else (at the root) <see cref="HtmlContainerInt.DocumentLanguage"/> - the
        /// HTML Living Standard's "language of a node" algorithm (a per-element, inherited concept),
        /// computed on demand rather than cached on the box so it always reflects
        /// <see cref="HtmlContainerInt.DocumentLanguage"/>'s current value (which is the document's
        /// own <c>lang</c>, else <see cref="HtmlContainerInt.DefaultLanguage"/>, set when the tree is
        /// parsed).
        /// Feeds hyphenation and the language-dependent line breaking (see <see cref="ParseToWords"/>)
        /// and GSUB per-language feature selection (see <see cref="DerivedStyle.ActualTextShapingFeatures"/>).
        /// </summary>
        internal override string? Language
        {
            get
            {
                var own = GetAttribute("lang");
                return !string.IsNullOrEmpty(own) ? own : ParentBox?.Language ?? HtmlContainer?.DocumentLanguage;
            }
        }

        /// <summary>
        /// Gets if this box represents an image
        /// </summary>
        public bool IsImage => Words is [{ IsImage: true }];

        /// <summary>
        /// Tells if the box is empty or contains just blank spaces, checked recursively through
        /// <see cref="Boxes"/> - a box's own <see cref="Words"/> collection only ever holds content it
        /// owns directly, so an anonymous wrapper box (e.g. the one <c>DomParser.CorrectInlineBoxesParent</c>
        /// generates around a run of inline content when its siblings force <c>ContainsVariantBoxes</c>,
        /// or any other box whose real content lives on a child rather than itself) would otherwise
        /// always read as "empty" here even when it wraps a real image or text run. A word's own
        /// <c>IsSpaces</c> is false for a replaced element's image word, so this recursion covers
        /// replaced content the same way it covers text.
        /// </summary>
        public bool IsSpaceOrEmpty
        {
            get
            {
                foreach (CssRect word in Words)
                {
                    if (!word.IsSpaces)
                    {
                        return false;
                    }
                }

                foreach (var childBox in Boxes)
                {
                    if (!childBox.IsSpaceOrEmpty)
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        /// <summary>
        /// Gets or sets the inner text of the box
        /// </summary>
        public string? Text
        {
            get => _text;
            set
            {
                _text = value is not null ? HtmlUtils.FixNewLines(value) : null;
                Words.Clear();
            }
        }

        /// <summary>
        /// One resolved UAX#9 embedding level per character of <see cref="Text"/> - null for a box outside
        /// any paragraph <see cref="CssBidiParagraphResolver.AssignBidiLevels"/> reached (only ever the
        /// case for text set after that pass already ran, e.g. <c>DomParser.CorrectLineBreaksBlocks</c>'s
        /// synthetic <c>"\n"</c> for a standalone <c>&lt;br&gt;</c>), in which case <see cref="ParseToWords"/>
        /// falls back to one level for the whole box, from its own resolved <see cref="StyleCarrier.Direction"/>. Set once,
        /// before <see cref="ParseToWords"/> runs on this box, so it can additionally split words at a level
        /// boundary the way it already splits at whitespace/hyphen/CJK boundaries.
        /// </summary>
        internal byte[]? BidiLevels { get; set; }

        /// <summary>
        /// One resolved Unicode <c>Script</c> value (already run-resolved against surrounding text - see
        /// <see cref="Scripts"/> - never <c>Common</c>/<c>Inherited</c>) per character of
        /// <see cref="Text"/>, set alongside <see cref="BidiLevels"/> by the same
        /// <see cref="CssBidiParagraphResolver.AssignBidiLevels"/> pass (and subject to the same "null
        /// outside any paragraph that pass reached" caveat). Feeds <see cref="ParseToWords"/>'s per-word
        /// <see cref="CssRectWord.ScriptTag"/> resolution (read from a word's own first character - there
        /// is deliberately no dedicated script-boundary word split the way there is for a bidi-level
        /// boundary, see <c>AppendWordsFromText</c>'s own remarks) and
        /// <see cref="DerivedStyle.ActualTextShapingFeatures"/>'s per-word GSUB script-tag selection
        /// (<see cref="OpenTypeTags"/>).
        /// </summary>
        internal string[]? CharScripts { get; set; }

        /// <summary>
        /// One resolved <see cref="ArabicJoiningForm"/> per character of <see cref="Text"/>, set
        /// alongside <see cref="BidiLevels"/>/<see cref="CharScripts"/> by the same pass (see
        /// <c>ArabicJoiningShaper</c>) - <see cref="ArabicJoiningForm.None"/> for every character
        /// of a paragraph with no Arabic-family joining script in it at all (the overwhelming common
        /// case), computed unconditionally alongside <see cref="CharScripts"/> anyway since a
        /// per-paragraph "does this text need it" pre-scan would cost close to the same
        /// <c>ArabicShapingTable</c> lookups it's trying to avoid.
        /// </summary>
        internal ArabicJoiningForm[]? JoiningForms { get; set; }

        /// <summary>
        /// One resolved <see cref="UseCategory"/> per character of <see cref="Text"/>, set alongside
        /// <see cref="BidiLevels"/>/<see cref="CharScripts"/>/<see cref="JoiningForms"/> by the same
        /// pass (see <c>UseCategoryClassifier</c>) - null (not an all-<see cref="UseCategory.O"/>
        /// array) for a paragraph with no text in one of the USE-shaped scripts (Devanagari/Bengali/
        /// Gujarati/Tamil - see <see cref="CssBidiParagraphResolver"/>'s own <c>UseShapedScripts</c>) at
        /// all, unlike <see cref="JoiningForms"/>'s own always-allocated convention:
        /// <see cref="UseCategory.O"/> is a real, actively-processed category (not an inert "skip this
        /// codepoint" sentinel the way <see cref="ArabicJoiningForm.None"/> is), so this array is only
        /// worth allocating when the *paragraph* actually contains text in one of those scripts.
        /// This allocation is paragraph-wide, not per-box: every box <see cref="CssBidiParagraphResolver.ResolveParagraph"/>
        /// slices this from - including one whose own text has none of that script's text in it at all,
        /// if some sibling/ancestor text in the same paragraph does - gets a non-null (but
        /// all-<see cref="UseCategory.O"/>) slice. <c>ToRuneIndexedUseCategories</c> is what narrows
        /// this back down to "does *this specific word* need USE shaping" before
        /// <see cref="ResolveWordShapingFeatures"/> ever sees it - never read this field directly to
        /// decide whether to request USE shaping.
        /// </summary>
        internal UseCategory[]? UseCategories { get => _rare is null ? default(UseCategory[]?) : _rare.UseCategories; set { if (_rare is null) { if (EqualityComparer<UseCategory[]?>.Default.Equals(value, default(UseCategory[]?))) return; _rare = new BoxRareState(); } _rare.UseCategories = value; } }

        /// <summary>
        /// One resolved <see cref="KhmerCategory"/> per character of <see cref="Text"/>, set alongside
        /// <see cref="BidiLevels"/>/<see cref="CharScripts"/>/<see cref="JoiningForms"/>/
        /// <see cref="UseCategories"/> by the same pass (see <c>KhmerCategoryClassifier</c>) - the exact
        /// mirror of <see cref="UseCategories"/>'s own remarks (paragraph-wide allocation, null rather
        /// than an all-<see cref="KhmerCategory.Other"/> array for a paragraph with no Khmer text at
        /// all - see <see cref="CssBidiParagraphResolver"/>'s own <c>KhmerShapedScripts</c>), for the
        /// same reason: <see cref="KhmerCategory.Other"/> is a real, actively-processed category, not an
        /// inert sentinel. <c>ToRuneIndexedKhmerCategories</c> is what narrows this back down to "does
        /// *this specific word* need Khmer shaping" - never read this field directly.
        /// </summary>
        internal KhmerCategory[]? KhmerCategories { get => _rare is null ? default(KhmerCategory[]?) : _rare.KhmerCategories; set { if (_rare is null) { if (EqualityComparer<KhmerCategory[]?>.Default.Equals(value, default(KhmerCategory[]?))) return; _rare = new BoxRareState(); } _rare.KhmerCategories = value; } }

        /// <summary>
        /// Gets the line-boxes of this box (if block box)
        /// </summary>
        internal List<CssLineBox> LineBoxes { get; } = [];

        /// <summary>
        /// Per-pass bookkeeping for a <c>line-clamp</c> cutoff this box triggered (see
        /// <see cref="CssLayoutEngine.TryApplyLineClamp"/>): every trailing word popped from its own
        /// owner's <see cref="Words"/> list to make room for the generated ellipsis, in removal order,
        /// together with the owner box and the exact index it occupied there. A layout pass mutates
        /// <see cref="Words"/> in place - unlike <see cref="LineBoxes"/>, it is never cleared and rebuilt
        /// from scratch - so a fresh (non-resumed) pass over the same box tree must undo this first, the
        /// same way <see cref="CssLayoutEngine.RestoreOverflowWrapSplits"/> undoes an emergency
        /// <c>overflow-wrap</c> split before that same pass. Restored (and cleared) by
        /// <see cref="CssLayoutEngine.RestoreLineClampMutations"/>, called wherever
        /// <see cref="CssLayoutEngine.RestoreOverflowWrapSplits"/> is.
        /// </summary>
        internal List<(CssBox Owner, int Index, CssRect Word)>? LineClampPoppedWords { get => _rare is null ? default(List<(CssBox Owner, int Index, CssRect Word)>?) : _rare.LineClampPoppedWords; set { if (_rare is null) { if (EqualityComparer<List<(CssBox Owner, int Index, CssRect Word)>?>.Default.Equals(value, default(List<(CssBox Owner, int Index, CssRect Word)>?))) return; _rare = new BoxRareState(); } _rare.LineClampPoppedWords = value; } }

        /// <summary>
        /// The generated ellipsis word <see cref="CssLayoutEngine.TryApplyLineClamp"/> appended to some
        /// owner box's <see cref="Words"/> (not necessarily this box's own - see that method's own
        /// remarks on why it must be a box that can legitimately hold words), if this box's own content
        /// was clamped this pass - restored (removed) and cleared by
        /// <see cref="CssLayoutEngine.RestoreLineClampMutations"/> for the same reason
        /// <see cref="LineClampPoppedWords"/> is.
        /// </summary>
        internal (CssBox Owner, CssRect Word)? LineClampEllipsisWord { get => _rare is null ? default((CssBox Owner, CssRect Word)?) : _rare.LineClampEllipsisWord; set { if (_rare is null) { if (EqualityComparer<(CssBox Owner, CssRect Word)?>.Default.Equals(value, default((CssBox Owner, CssRect Word)?))) return; _rare = new BoxRareState(); } _rare.LineClampEllipsisWord = value; } }

        /// <summary>
        /// True when this box's <c>direction</c> was set to <c>PeachPDF.Layout.PdfTextDirection.Auto</c>
        /// via the declarative API (<c>PeachPDF.Layout.TextStyleApplier.Direction</c>)
        /// and still needs its real <c>ltr</c>/<c>rtl</c> value resolved. Not a real CSS property/cascade
        /// value - the declarative tree never runs the HTML path's own <c>[dir]</c> attribute-selector
        /// cascade (see <see cref="Utils.CssPropertyFactory.CreateAnonymousBox"/>'s own doc comment), and
        /// resolution can't happen eagerly when <c>Direction(Auto)</c> is called either, since a decorator
        /// like <c>DefaultTextStyle</c> typically runs before the text it needs to scan even exists - so
        /// this just marks the box for a deferred pass (<c>PeachPDF.PdfGenerator</c>'s own
        /// declarative page-building code, once per page, after the whole page's content is built) that
        /// resolves every pending box in one walk
        /// and clears the flag, mirroring how <see cref="Parse.DomParser"/> resolves the HTML path's own
        /// <c>dir="auto"</c> once over a whole freshly-parsed document.
        /// </summary>
        internal bool PendingAutoDirection { get => _rare is null ? default(bool) : _rare.PendingAutoDirection; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.PendingAutoDirection = value; } }

        /// <summary>
        /// Non-null when this box is a declarative API <c>PageNumberWithinSection</c>/
        /// <c>TotalPagesWithinSection</c> span (<c>Layout.TextSpanContainerBuilder</c>), naming the
        /// section id it resolves against - paired with <see cref="SectionPageCounterIsTotal"/> to say
        /// which of the two it is. No <see cref="StyleCarrier.Content"/> is set here (unlike a plain
        /// <c>counter(page)</c>-backed page-number span): the answer needs arithmetic between two
        /// independently-resolved page numbers
        /// (this page minus the section's begin marker's page, or its end marker's page minus its begin
        /// marker's page), which a CSS <c>content</c> value has no way to express - see
        /// <see cref="RunningElementLayout.RefreshPageCounterContent"/>'s own resolution of this field.
        /// </summary>
        internal string? SectionPageCounterSectionId { get => _rare is null ? default(string?) : _rare.SectionPageCounterSectionId; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.SectionPageCounterSectionId = value; } }

        /// <summary>
        /// See <see cref="SectionPageCounterSectionId"/>. False resolves to the current page's own number
        /// within the section (<c>PageNumberWithinSection</c>); true resolves to the section's total page
        /// count (<c>TotalPagesWithinSection</c>).
        /// </summary>
        internal bool SectionPageCounterIsTotal { get => _rare is null ? default(bool) : _rare.SectionPageCounterIsTotal; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.SectionPageCounterIsTotal = value; } }

        /// <summary>
        /// Non-null when the declarative API's <c>IContainer.BeginPageNumberOfSection(sectionId)</c> was
        /// called on this box - tags this box itself (via <c>Layout.ContainerBuilder</c>, a plain
        /// decorator that sets this field and returns the same container, exactly like
        /// <see cref="StyleCarrier.BookmarkLevel"/>/<see cref="StyleCarrier.BookmarkLabel"/>) as the section's own first physical
        /// position, rather than inserting a separate zero-size marker box. A dedicated marker box was
        /// tried first and found to add an unwanted extra gap wherever it landed inside a
        /// <c>Row</c>/<c>Column</c> with <c>Spacing()</c> set (CSS row-gap applies between every pair of
        /// adjacent flex items regardless of size) - tagging real, already-placed content instead needs no
        /// extra box, so it adds nothing to gap-participate with. <see cref="RunningElementLayout.ResolveSectionPageCounterText"/>
        /// finds the box carrying this by walking the tree (mirroring how bookmark/link boxes are
        /// collected), not through the <c>id</c>-attribute-based <c>target-counter()</c> lookup this
        /// class's box uses elsewhere - two independent attributes (this and <see cref="SectionEndId"/>)
        /// need to be able to coexist on the very same box (a section ending exactly where the next one
        /// begins), which a single HTML <c>id</c> attribute can't express.
        /// </summary>
        internal string? SectionBeginId { get => _rare is null ? default(string?) : _rare.SectionBeginId; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.SectionBeginId = value; } }

        /// <summary>Non-null when <c>IContainer.EndPageNumberOfSection(sectionId)</c> was called on this box - see <see cref="SectionBeginId"/>.</summary>
        internal string? SectionEndId { get => _rare is null ? default(string?) : _rare.SectionEndId; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.SectionEndId = value; } }

        /// <summary>
        /// Gets the rectangles where this box should be painted
        /// </summary>
        internal Dictionary<CssLineBox, Rect> Rectangles => _rectangles ??= [];

        private Dictionary<CssLineBox, Rect>? _rectangles;

        // Most boxes (every block, every box with no inline content of its own) have no per-line rectangles. The readers every box
        // goes through use these, which look without creating the dictionary; Rectangles above creates it for a writer.
        private static readonly Dictionary<CssLineBox, Rect> NoRectangles = [];

        /// <summary>
        /// A read-only view of <see cref="Rectangles"/> that does not create the dictionary for a box that has none. Typed as the
        /// dictionary itself, not <see cref="IReadOnlyDictionary{TKey, TValue}"/>, so that enumerating it uses the struct
        /// enumerator instead of boxing one per call; it must still never be written through.
        /// </summary>
        internal Dictionary<CssLineBox, Rect> RectanglesView => _rectangles ?? NoRectangles;

        internal int RectangleCount => _rectangles?.Count ?? 0;

        internal IEnumerable<CssLineBox> RectangleKeys => _rectangles is null ? [] : _rectangles.Keys;

        internal IEnumerable<Rect> RectangleValues => _rectangles is null ? [] : _rectangles.Values;

        internal void RemoveRectangle(CssLineBox line) => _rectangles?.Remove(line);

        internal void ClearRectangles() => _rectangles?.Clear();

        /// <summary>Whether this box has allocated its per-line rectangles.</summary>
        internal bool HasRectanglesDictionary => _rectangles is not null;

        /// <summary>
        /// Gets the BoxWords of text in the box
        /// </summary>
        internal List<CssRect> Words { get; } = [];

        /// <summary>
        /// Gets the first word of the box
        /// </summary>
        internal CssRect FirstWord => Words[0];

        /// <summary>
        /// The padding rectangle this inline forms as a containing block when it has no line fragment of its
        /// own, set only while an absolutely positioned descendant is laid out
        /// (<c>CssLayoutEngine.EmptyInlineContainingBlockFor</c>, read by
        /// <see cref="DomUtils.InlineContainingBlockOf"/>).
        /// </summary>
        /// <summary>
        /// Where this absolutely positioned box would have sat had it been in flow, when it was written among inline
        /// content: the inline position of its place on the final line and the line's top (CSS 2.1 sections 10.3.7
        /// and 10.6.4; CSS Positioned Layout 3 section 3.5.2). Held only while <c>CssLayoutEngine.LayoutAbsolutelyPositioned</c>
        /// lays the box out, as the line it describes can still be moved afterwards.
        /// </summary>
        /// <summary>
        /// The margin-edge the right side of this absolutely positioned box sits at, for a box whose static position is measured
        /// from the right edge (a <c>direction: rtl</c> parent, CSS 2.1 section 10.3.7). Applied once the box's width is known.
        /// </summary>
        /// <summary>The y a box's bottom margin edge is to be put at once it is laid out, when its static position is anchored at its bottom edge (a bottom-to-top inline flow); the vertical counterpart of <see cref="StaticRightEdge"/>.</summary>
        internal double? StaticBottomEdge { get; set; }

        /// <summary>The words and the out-of-flow boxes (with the number of words before each) of a vertical flow whose lines are finalized in the epilogue, kept so static positions can be recorded then.</summary>
        internal (List<CssRect> Words, List<(CssBox Box, int WordIndex)> Boxes)? PendingVerticalStaticBoxes { get; set; }

        internal double? StaticRightEdge { get => _rare?.StaticRightEdge; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.StaticRightEdge = value; } }

        /// <summary>The grid area an absolutely positioned child of a grid container is placed against, in the same coordinates as <see cref="Location"/>: the area its <c>grid-column</c>/<c>grid-row</c> lines name, where a line that does not exist is the padding edge (css-grid-1 section 9). Null when the child has no such area.</summary>

        /// <summary>The grid area an absolutely positioned child of a grid container is placed against, in the same coordinates as <see cref="Location"/>: the area its <c>grid-column</c>/<c>grid-row</c> lines name, with the padding edge for a line that does not exist.</summary>
        internal Rect? GridContainingArea { get => _rare?.GridContainingArea; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.GridContainingArea = value; } }

        /// <summary>
        /// Whether an absolutely positioned box was block-level before CSS 2.1 section 9.7 blockified it (null until that has been decided). Its static position
        /// among inline content is then where a block would be: the start of the line after what precedes it, not the point on the line it was passed at.
        /// </summary>
        /// <summary>
        /// The <c>display</c> the cascade computed for the element (blockification, <c>display: contents</c> and the other computed-value rules included), which is
        /// what <c>getComputedStyle</c> reports. <see cref="StyleCarrier.Display"/> is what box generation made of it for this box: an inline element that holds a block is
        /// split and its pieces are blocks, an image that is a block stands inside a wrapper as an inline, a table column's children are not displayed.
        /// </summary>
        internal CssProperty<DisplayMode> ComputedDisplay => _rare?.CascadedDisplay ?? Display;

        /// <summary>The <c>position</c> the cascade computed; <see cref="StyleCarrier.Position"/> is what box generation made of it (see <see cref="ComputedDisplay"/>).</summary>
        internal CssProperty<PositionMode> ComputedPosition => _rare?.CascadedPosition ?? Position;

        /// <summary>The <c>float</c> the cascade computed; <see cref="StyleCarrier.Float"/> is what box generation made of it (see <see cref="ComputedDisplay"/>).</summary>
        internal CssProperty<Floating> ComputedFloat => _rare?.CascadedFloat ?? Float;

        /// <summary>Changes the position of this box for box generation, and keeps the cascaded one (see <see cref="ComputedPosition"/>) as it was.</summary>
        /// <param name="position">what the box generation needs this box to be</param>
        internal void SetGeneratedPosition(CssProperty<PositionMode> position)
        {
            _rare ??= new BoxRareState();
            _rare.CascadedPosition ??= Position;
            Position = position;
        }

        /// <summary>Changes the float of this box for box generation, and keeps the cascaded one (see <see cref="ComputedFloat"/>) as it was.</summary>
        /// <param name="floating">what the box generation needs this box to be</param>
        internal void SetGeneratedFloat(CssProperty<Floating> floating)
        {
            _rare ??= new BoxRareState();
            _rare.CascadedFloat ??= Float;
            Float = floating;
        }

        /// <summary>Changes the display of this box for box generation, and keeps the cascaded one (see <see cref="ComputedDisplay"/>) as it was.</summary>
        /// <param name="display">what the box generation needs this box to be</param>
        internal void SetGeneratedDisplay(CssProperty<DisplayMode> display)
        {
            _rare ??= new BoxRareState();
            _rare.CascadedDisplay ??= Display;
            Display = display;
        }

        internal bool? WasBlockLevelBeforeBlockification { get; set; }

        /// <summary>
        /// For a piece of an inline that a block split in two or more (the clone holding what follows the block): where the inline's first fragment is. Either the piece of the
        /// inline before the block, or, when nothing of the inline came before it, the block holding the line it began on, where it is an empty fragment at the line's end. The
        /// containing block of a positioned inline is formed from its first and last fragments (css-position-3 section 2.1), so the pieces after the block need it.
        /// </summary>
        internal CssBox? SplitInlineLeading { get; set; }

        /// <summary>Whether the place an inline-level absolute box was passed at on its line has an odd bidi level, so the box starts there at its right edge (<see cref="StaticPositionIn"/>).</summary>
        internal bool InlineStaticPlaceIsRtl { get; set; }

        /// <summary>
        /// The absolute boxes of this block's inline flow that were laid out by a pass that stopped at a page break, whose containing block is a positioned inline that
        /// goes on after the break: their <c>right</c>/<c>bottom</c> were measured from the last fragment the inline had by then. Placed again once the flow completes
        /// (<see cref="PlaceAgainstTheInlinesFinalFragments"/>).
        /// </summary>
        internal List<CssBox>? BoxesAwaitingTheInlinesLastFragment { get; set; }

        /// <summary>
        /// Moves an absolute box whose containing block is a positioned inline to where its <c>right</c> and <c>bottom</c> put it against the inline's final first and last
        /// fragments (CSS Positioned Layout 3 section 2.1). Both placements move by the difference from where the box is, so this can follow a placement made when the
        /// inline's later fragments did not exist yet (#1336).
        /// </summary>
        internal void PlaceAgainstTheInlinesFinalFragments()
        {
            if (Position.Value is not PositionMode.Absolute || ParentBox is null) return;

            var nearestPositionedAncestor = DomUtils.GetNearestPositionedAncestor(this);
            if (DomUtils.InlineContainingBlockOf(nearestPositionedAncestor) is not { } inlineContainingBlock) return;

            if (Left.Value.IsKeyword && Right.Value.IsValue)
            {
                var right = CssValueParser.ParseLength(Right.Value.Value!.Value, AbsoluteContainingBlockWidth(nearestPositionedAncestor), this);
                var delta = inlineContainingBlock.Right - right - ActualRight;
                if (Math.Abs(delta) > 0.01) OffsetLeft(delta);
            }

            if (Top.Value.IsKeyword && Bottom.Value.IsValue)
            {
                var before = ActualBottom;
                PlaceAbsoluteBottomEdge(null);
                if (Math.Abs(ActualBottom - before) < 0.01) return;
            }

            // Placed again after the pages it used to sit on were emitted: they have to be drawn again with it.
            HtmlContainer?.InvalidateEmittedFragmentainersReceiving(this);
        }

        internal (double X, double Y)? InlineStaticPosition { get => _rare is null ? default((double X, double Y)?) : _rare.InlineStaticPosition; set { if (_rare is null) { if (EqualityComparer<(double X, double Y)?>.Default.Equals(value, default((double X, double Y)?))) return; _rare = new BoxRareState(); } _rare.InlineStaticPosition = value; } }

        /// <summary>
        /// The floats this box's child loop left for the next column because their margin box did not fit below the content
        /// already in the column being filled (CSS 2.1 §9.5.1 rules 1 and 3 applied to the column box). They take no part in the
        /// column they were laid out in: the loop went on placing the in-flow content after them there, and the column's
        /// fragment excludes them (<c>CssLayoutEngineColumns.AddBoxesBeyond</c>). The next column's fill lays them out first.
        /// </summary>
        internal List<CssBox>? DeferredFloats { get => _rare?.DeferredFloats; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.DeferredFloats = value; } }

        /// <summary>Whether the break record naming the deferred floats exists only for them: every child was placed.</summary>
        private bool DeferredFloatsOnly { get => _rare?.DeferredFloatsOnly ?? false; set { if (_rare is null) { if (!value) return; _rare = new BoxRareState(); } _rare.DeferredFloatsOnly = value; } }

        /// <summary>What a multi-column container's next fill starts with: the floats the column before it could not hold.</summary>
        internal (List<CssBox>? Floats, bool OnlyTheFloats) SnapshotDeferredFloats() => (DeferredFloats, DeferredFloatsOnly);

        /// <summary>Puts back what <see cref="SnapshotDeferredFloats"/> returned, so a fill that is made again starts as the first one did.</summary>
        internal void RestoreDeferredFloats((List<CssBox>? Floats, bool OnlyTheFloats) snapshot)
        {
            DeferredFloats = snapshot.Floats;
            DeferredFloatsOnly = snapshot.OnlyTheFloats;
        }

        /// <summary>
        /// The containing block this positioned inline forms for an absolutely positioned descendant within <i>one</i> fragmentainer
        /// of a fragmented flow (the slice of the inline in one column), set only while the descendant is laid out for that
        /// fragmentainer (<c>CssLayoutEngineColumns.RestateFragmentedAbsolutes</c>). Takes the place of the one rectangle
        /// <see cref="DomUtils.InlineContainingBlockOf"/> forms from the first and last fragments across every column.
        /// </summary>
        /// <summary>
        /// The <see cref="InlineStaticPosition"/> the box was last laid out with, kept after the layout so the box can be laid
        /// out again for each fragmentainer of its containing block.
        /// </summary>
        internal (double X, double Y)? KeptInlineStaticPosition { get => _rare is null ? default((double X, double Y)?) : _rare.KeptInlineStaticPosition; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.KeptInlineStaticPosition = value; } }

        internal Rect? FragmentContainingBlock { get => _rare is null ? default(Rect?) : _rare.FragmentContainingBlock; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.FragmentContainingBlock = value; } }

        internal Rect? EmptyInlineContainingBlock { get => _rare is null ? default(Rect?) : _rare.EmptyInlineContainingBlock; set { if (_rare is null) { if (EqualityComparer<Rect?>.Default.Equals(value, default(Rect?))) return; _rare = new BoxRareState(); } _rare.EmptyInlineContainingBlock = value; } }

        /// <summary>
        /// Gets or sets the first linebox where content of this box appear
        /// </summary>
        internal CssLineBox? FirstHostingLineBox { get; set; }

        /// <summary>
        /// Gets or sets the last linebox where content of this box appear
        /// </summary>
        internal CssLineBox? LastHostingLineBox { get; set; }

        /// <summary>Whether the document being parsed lays out the children of a canvas that makes them drawable (see <see cref="HtmlDocumentOptions.LayoutCanvasSubtrees"/>). Set by the parse around its synchronous box-making.</summary>
        [System.ThreadStatic]
        internal static bool CanvasSubtreesWanted;

        /// <summary>
        /// Create new css box for the given parent with the given html tag.<br/>
        /// </summary>
        /// <param name="tag">the html tag to define the box</param>
        /// <param name="parent">the box to add the new box to it as child</param>
        /// <returns>the new box</returns>
        public static CssBox CreateBox(HtmlTag tag, CssBox? parent = null)
        {
            ArgumentNullException.ThrowIfNull(tag);

            return tag.Name.ToLowerInvariant() switch
            {
                HtmlConstants.Img => new CssBoxImage(parent, tag),
                HtmlConstants.Iframe => new CssBoxFrame(parent, tag),
                "canvas" when CanvasSubtreesWanted && string.Equals(tag.TryGetAttribute("content"), "drawable", System.StringComparison.OrdinalIgnoreCase) => new CssBoxDrawableCanvas(parent, tag),
                "canvas" => new CssBoxCanvas(parent, tag),
                HtmlConstants.Svg => new CssBoxSvg(parent, tag),
                HtmlConstants.Math => new CssBoxMath(parent, tag),
                HtmlConstants.Object => new CssBoxObject(parent, tag),
                HtmlConstants.Video => new CssBoxVideo(parent, tag),
                HtmlConstants.Embed => new CssBoxEmbed(parent, tag),
                HtmlConstants.Input => new CssBoxFormField(parent, tag),
                HtmlConstants.Select => new CssBoxFormField(parent, tag),
                "textarea" => new CssBoxFormField(parent, tag),
                _ => new CssBox(parent, tag)
            };
        }

        /// <summary>
        /// Create new css box for the given parent with the given optional html tag and insert it either
        /// at the end or before the given optional box.<br/>
        /// If no html tag is given the box will be anonymous.<br/>
        /// If no before box is given the new box will be added at the end of parent boxes collection.<br/>
        /// If before box doesn't exists in parent box exception is thrown.<br/>
        /// </summary>
        /// <remarks>
        /// To learn more about anonymous inline boxes visit: http://www.w3.org/TR/CSS21/visuren.html#anonymous
        /// </remarks>
        /// <param name="parent">the box to add the new box to it as child</param>
        /// <param name="tag">optional: the html tag to define the box</param>
        /// <param name="before">optional: to insert as specific location in parent box</param>
        /// <returns>the new box</returns>
        public static CssBox CreateBox(CssBox parent, HtmlTag? tag = null, CssBox? before = null)
        {
            ArgumentNullException.ThrowIfNull(parent);

            var newBox = new CssBox(parent, tag);
            newBox.InheritStyle();

            if (before != null)
            {
                newBox.SetBeforeBox(before);
            }
            return newBox;
        }

        /// <summary>
        /// Create new css block box.
        /// </summary>
        /// <returns>the new block box</returns>
        public static CssBox CreateBlock()
        {
            return new CssBox(null, null)
            {
                Display = CssProperty<DisplayMode>.FromValue(Keywords.Block, DisplayMode.Block)
            };
        }

        /// <summary>
        /// Create new css block box for the given parent with the given optional html tag and insert it either
        /// at the end or before the given optional box.<br/>
        /// If no html tag is given the box will be anonymous.<br/>
        /// If no before box is given the new box will be added at the end of parent boxes collection.<br/>
        /// If before box doesn't exists in parent box exception is thrown.<br/>
        /// </summary>
        /// <remarks>
        /// To learn more about anonymous block boxes visit CSS spec:
        /// http://www.w3.org/TR/CSS21/visuren.html#anonymous-block-level
        /// </remarks>
        /// <param name="parent">the box to add the new block box to it as child</param>
        /// <param name="tag">optional: the html tag to define the box</param>
        /// <param name="before">optional: to insert as specific location in parent box</param>
        /// <returns>the new block box</returns>
        public static CssBox CreateBlock(CssBox parent, HtmlTag? tag = null, CssBox? before = null)
        {
            ArgumentNullException.ThrowIfNull(parent);

            var newBox = CreateBox(parent, tag, before);
            newBox.Display = CssProperty<DisplayMode>.FromValue(Keywords.Block, DisplayMode.Block);
            return newBox;
        }

        /// <summary>
        /// Measures the bounds of box and children, recursively.<br/>
        /// Performs layout of the DOM structure creating lines by set bounds restrictions.
        /// </summary>
        /// <param name="g">Device context to use</param>
        /// <remarks>
        /// The adapter for a caller that is <i>not</i> one of this box's frame's child loops — a layout
        /// engine measuring an item, the out-of-flow walk, the document root. It names the frame on the
        /// box's behalf, because where a block-level box goes is the frame's question and not the box's
        /// (<see cref="LayoutBlockChild"/>); a child its frame's own loop reaches is entered there instead.
        /// The root has no frame above it, so it stands in for its own.
        /// </remarks>
        public ValueTask PerformLayout(Canvas g) => (ParentBox ?? this).LayoutBlockChild(g, this);

        /// <summary>
        /// Set this box in 
        /// </summary>
        /// <param name="before"></param>
        public void SetBeforeBox(CssBox before)
        {
            int index = _parentBox!.Boxes.IndexOf(before);
            if (index < 0)
                throw new Exception("before box doesn't exist on parent");

            _parentBox.Boxes.Remove(this);
            _parentBox.Boxes.Insert(index, this);
        }

        /// <summary>
        /// Move all child boxes from <paramref name="fromBox"/> to this box.
        /// </summary>
        /// <param name="fromBox">the box to move all its child boxes from</param>
        public void SetAllBoxes(CssBox fromBox)
        {
            foreach (var childBox in fromBox.Boxes)
            {
                childBox._parentBox = this;
                NoteAttached(childBox);
            }

            Boxes.AddRange(fromBox.Boxes);
            fromBox.Boxes.Clear();
        }

        /// <summary>
        /// Splits the text into words and saves the result
        /// </summary>
        public void ParseToWords()
        {
            Words.Clear();
            // A rebuilt Words list invalidates any earlier MeasureWordsSize pass - its own words-measured
            // guard would otherwise silently skip these brand-new CssRect instances forever, leaving them
            // at their default zero Width/Height (see the identical reset in ParseToWordsWithLeaders).
            // Matters whenever this runs after the very first (DOM-construction-time) call - e.g.
            // HtmlContainerInt.ReapplyPseudoElementContent's post-layout string() re-resolution, or the
            // target-page convergence loop's per-round re-resolution.
            _wordsSizeMeasured = false;
            AppendWordsFromText(_text!);
        }

        /// <summary>
        /// Splits <paramref name="sourceText"/> into words and appends them to <see cref="Words"/> - the
        /// body of <see cref="ParseToWords"/>, extracted so <see cref="ParseToWordsWithLeaders"/> can call
        /// it once per text segment around each <c>leader()</c> content-list item without re-deriving the
        /// word-splitting logic. Behavior-preserving for <see cref="ParseToWords"/>'s own (leader-free)
        /// call, which always passes this box's own <c>_text</c>.
        /// </summary>
        /// <remarks>
        /// <see cref="BidiLevels"/> is indexed against this box's own assigned <c>Text</c>, so a segment
        /// that isn't it (every call <see cref="ParseToWordsWithLeaders"/> makes) reads it as null and
        /// falls back to direction-only bidi levels the same way plain no-bidi-info text already does -
        /// an acceptable v1 simplification for leader-bearing generated content, consistent with the
        /// existing bidi gap already accepted for ::before/::after text (see
        /// .claude/accepted-gaps/generated-content-excluded-from-bidi-resolution.md).
        /// </remarks>
        private void AppendWordsFromText(string sourceText)
        {
            // The transform can change the text's length (the sharp s uppercases to two letters), and everything resolved per character of
            // this box's own text (bidi levels, scripts, joining forms, the original text) is indexed by where the character stood
            // before it: SourceIndexAt reads it through the map the transform returns.
            var transformed = TextTransformer.ApplyFull(sourceText, TextTransform.Value, Language, !PreservesSpaces, !PreservesBreaks,
                TextTransform.Value == PeachBrackets.Css.TextTransform.Capitalize ? PrecedingWordText(this) : string.Empty, out var sourceMap);
            var text = TextSecurityMasker.Apply(transformed, TextSecurity.Value);
            if (sourceMap is not null && text.Length != transformed.Length) sourceMap = null;
            _transformSourceMap = sourceMap;
            int SourceIndexAt(int index) => sourceMap is null ? index : sourceMap[Math.Min(index, sourceMap.Length - 1)];
            var startIdx = 0;
            var preserveSpaces = PreservesSpaces;
            var respectNewLines = PreservesBreaks || IsBrElement;

            // Only ever null for text set after CssBidiParagraphResolver.AssignBidiLevels already ran
            // (e.g. DomParser.CorrectLineBreaksBlocks' synthetic "\n" for a standalone <br>) - one level
            // for the whole box, from its own resolved Direction, is the correct behavior for that text
            // anyway (a lone line-break/space has nothing to bidi-split).
            var fallbackLevel = Direction.Value == DirectionMode.Rtl ? (byte)1 : (byte)0;

            // Where a line may end inside this text, from the Unicode line breaking algorithm (UAX #14) with word-break applied. The
            // regional indicators before this box decide whether its first one completes a flag.
            var breakOpportunities = UnicodeLineBreaks.Find(text, WordBreak.Value, CountPrecedingRegionalIndicators(this), LineBreak.Value, Language);

            // text-combine-upright (CSS Writing Modes 4 section 9.1) composes characters of vertical text into a one-em upright cell.
            var wordsAtStart = Words.Count;
            var combineAll = false;
            var combineDigits = 0;
            if (TextCombineUpright is { Length: > 0 } combine && !combine.Equals(Keywords.None, StringComparison.OrdinalIgnoreCase)
                && WritingMode.Value.IsVertical())
            {
                if (combine.Equals(Keywords.All, StringComparison.OrdinalIgnoreCase)) combineAll = true;
                else combineDigits = combine.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [_, var count] && int.TryParse(count, out var n) ? n : 2;
            }

            while (startIdx < text.Length)
            {
                while (startIdx < text.Length && text[startIdx] == '\r')
                    startIdx++;

                if (startIdx < text.Length)
                {
                    var endIdx = startIdx;
                    while (endIdx < text.Length && HtmlUtils.IsCollapsibleWhitespace(text[endIdx]) && text[endIdx] != '\n')
                        endIdx++;

                    if (endIdx > startIdx)
                    {
                        if (preserveSpaces && WhiteSpaceCollapse.Value == PeachBrackets.Css.WhiteSpaceCollapse.BreakSpaces)
                        {
                            // break-spaces (css-text-3 section 3): every preserved space is a place a line may end after, and none of them hangs, so each is a
                            // word of its own with a break before it after another space (the algorithm forbids a break before any space; break-spaces allows one after each) and the algorithm's own before the first.
                            for (var spaceAt = startIdx; spaceAt < endIdx; spaceAt++)
                            {
                                Words.Add(new CssRectWord(this, text.Substring(spaceAt, 1), false, false)
                                {
                                    BidiLevel = BidiLevels is { } spaceLevels ? spaceLevels[SourceIndexAt(spaceAt)] : fallbackLevel,
                                    SourceStart = ReferenceEquals(sourceText, _text) && sourceMap is null ? spaceAt : -1,
                                    SourceLength = 1,
                                    UnicodeBreakBefore = spaceAt > startIdx || breakOpportunities[spaceAt] != LineBreakOpportunity.Prohibited,
                                });
                            }
                        }
                        else if (preserveSpaces)
                        {
                            Words.Add(new CssRectWord(this, text.Substring(startIdx, endIdx - startIdx), false, false)
                            {
                                BidiLevel = BidiLevels is { } wsLevels ? wsLevels[SourceIndexAt(startIdx)] : fallbackLevel,
                                SourceStart = ReferenceEquals(sourceText, _text) && sourceMap is null ? startIdx : -1,
                                SourceLength = endIdx - startIdx,
                            });
                        }
                    }
                    else
                    {
                        // A soft hyphen (U+00AD) is an extra break opportunity honored for hyphens:
                        // manual/auto (the default is manual - see TextArea.Hyphens). Unlike a
                        // literal '-' it's never part of the rendered word text; unlike the old
                        // behavior, it no longer eagerly splits the word here either - at this
                        // pre-layout stage there's no way to know whether a line break will actually
                        // land at this exact position, so eagerly splitting could only ever show the
                        // hyphen glyph always or never, both wrong. Its position (and, for hyphens:auto
                        // with a known document language, Hyphenator's own suggested positions)
                        // is instead recorded as a candidate on the whole word and consulted only when
                        // CssLayoutEngine.FlowBox actually needs to break the line - see AddWord.
                        var honorSoftHyphen = Hyphens.Value != PeachBrackets.Css.Hyphens.None;

                        // Scan by whole codepoint (Rune), not UTF-16 code unit, so an astral character (an
                        // emoji, a CJK Extension-B ideograph, etc.) is never split across its surrogate pair -
                        // its two halves would otherwise each be treated as a separate per-character Asian
                        // word break and emitted as two invalid lone-surrogate words.
                        // A word runs up to the next place a line may end, or to the next white space.
                        endIdx = startIdx;
                        while (endIdx < text.Length)
                        {
                            if (HtmlUtils.IsCollapsibleWhitespace(text[endIdx]))
                                break;

                            Rune.DecodeFromUtf16(text.AsSpan(endIdx), out _, out var runeLength);
                            endIdx += runeLength;

                            if (endIdx < text.Length && breakOpportunities[endIdx] != LineBreakOpportunity.Prohibited)
                                break;
                        }

                        // An extra break opportunity at a UAX#9 embedding-level boundary - on top of the
                        // whitespace/hyphen/CJK ones above - so e.g. a digit run embedded directly in RTL
                        // text with no adjacent whitespace (a level change with nothing else marking a
                        // boundary) still ends up as its own word, which CssLayoutEngine's per-line bidi
                        // reorder step needs (it treats each word as one homogeneous-level UAX#9 unit).
                        // Only ever shrinks endIdx (never extends past what the rules above decided).
                        // text-combine-upright: digits N composes each run of ASCII digits into one cell, so a run is a word of its own.
                        if (combineDigits > 0 && endIdx > startIdx)
                        {
                            if (text[startIdx] is >= '0' and <= '9')
                            {
                                var runEnd = startIdx;
                                while (runEnd < endIdx && text[runEnd] is >= '0' and <= '9') runEnd++;
                                endIdx = runEnd;
                            }
                            else
                            {
                                for (var digitAt = startIdx + 1; digitAt < endIdx; digitAt++)
                                {
                                    if (text[digitAt] is >= '0' and <= '9') { endIdx = digitAt; break; }
                                }
                            }
                        }

                        if (BidiLevels is { } levels && endIdx > startIdx)
                        {
                            var boundaryLevel = levels[SourceIndexAt(startIdx)];
                            var boundary = startIdx + 1;
                            while (boundary < endIdx && levels[SourceIndexAt(boundary)] == boundaryLevel)
                                boundary++;
                            endIdx = boundary;
                        }

                        if (endIdx > startIdx)
                        {
                            var wordBidiLevel = BidiLevels is { } wordLevels ? wordLevels[SourceIndexAt(startIdx)] : fallbackLevel;
                            // No dedicated script-boundary word split (unlike the bidi-level one above) -
                            // a script change with no adjacent whitespace/hyphen/CJK/bidi-level boundary
                            // (e.g. Katakana directly followed by Latin) is rare in practice and, unlike a
                            // bidi-level change, is not itself a meaningful UAX#9 break opportunity; adding
                            // one here would introduce a wrap point that was never there before and isn't
                            // glued back together the way AddWord/EmitPerCodepointFragments's own font/
                            // orientation splits are (see TextOrientationIntegrationTests's own regression
                            // coverage for exactly this "stays glued in horizontal mode" expectation). This
                            // word's ScriptTag is instead resolved once from its own first character - a
                            // reasonable approximation for the rare mixed-script-with-no-boundary case,
                            // and still strictly better than GsubShaper's prior always-"latn"/"DFLT"
                            // behavior for every other (script-homogeneous) word.
                            var wordScriptTag = CharScripts is { } wordScripts ? OpenTypeTags.ForScript(wordScripts[SourceIndexAt(startIdx)]) : null;
                            var hasSpaceBefore = !preserveSpaces && (startIdx > 0 && Words.Count == 0 && HtmlUtils.IsCollapsibleWhitespace(text[startIdx - 1]));
                            var hasSpaceAfter = !preserveSpaces && (endIdx < text.Length && HtmlUtils.IsCollapsibleWhitespace(text[endIdx]));
                            var rawWord = text.Substring(startIdx, endIdx - startIdx);
                            // TextTransform is applied character-by-character and is always
                            // length-preserving (see ApplyTextTransform), so the same start/end indices
                            // slice out the pre-transform equivalent of rawWord from the original text -
                            // kept alongside so a ::first-line rule's own text-transform (if different
                            // from this box's) can be re-derived later without the information a transform
                            // like uppercase would otherwise destroy. See CssRect.OriginalText.
                            var rawOriginalWord = ReferenceEquals(text, sourceText) ? rawWord
                                : sourceMap is null ? sourceText.Substring(startIdx, endIdx - startIdx)
                                : sourceText.Substring(SourceIndexAt(startIdx), SourceIndexAt(endIdx) - SourceIndexAt(startIdx));

                            List<int>? hyphenationCandidates = null;
                            string cleanWord;
                            string cleanOriginalWord;

                            if (honorSoftHyphen && rawWord.IndexOf('­') >= 0)
                            {
                                (cleanWord, hyphenationCandidates) = StripSoftHyphens(rawWord);
                                (cleanOriginalWord, _) = StripSoftHyphens(rawOriginalWord);
                            }
                            else
                            {
                                cleanWord = rawWord;
                                cleanOriginalWord = rawOriginalWord;

                                if (Hyphens.Value == PeachBrackets.Css.Hyphens.Auto)
                                {
                                    var language = Language;
                                    if (!string.IsNullOrEmpty(language))
                                    {
                                        var autoPoints = Hyphenator.FindBreakPoints(cleanWord, language);
                                        if (autoPoints.Count > 0)
                                            hyphenationCandidates = [with(autoPoints)];
                                    }
                                }
                            }

                            // AddWord may itself split cleanWord further (small-caps case-runs,
                            // per-codepoint font fragments) - every fragment it produces from this one
                            // call stays within this already level-homogeneous span, so they all share
                            // the same bidi level.
                            var wordsBefore = Words.Count;
                            AddWord(cleanWord, hasSpaceBefore, hasSpaceAfter, hyphenationCandidates, cleanOriginalWord, startIdx);
                            if (Words.Count > wordsBefore)
                                Words[wordsBefore].UnicodeBreakBefore = breakOpportunities[startIdx] != LineBreakOpportunity.Prohibited;
                            if (combineDigits > 0 && Words.Count == wordsBefore + 1 && cleanWord.Length >= 2 && cleanWord.Length <= combineDigits
                                && cleanWord.All(static c => c is >= '0' and <= '9'))
                            {
                                Words[wordsBefore].CombineUpright = true;
                            }
                            // Where each fragment starts in this box's own text, for mapping an edit back to it. Only when the
                            // fragments add up to the source span (an uppercased small-caps run can lengthen, a soft hyphen
                            // shortens what the fragments hold): otherwise they are left unmappable rather than wrong.
                            var mappable = ReferenceEquals(sourceText, _text) && sourceMap is null;
                            var fragmentTotal = 0;
                            for (var wi = wordsBefore; wi < Words.Count; wi++)
                                fragmentTotal += Words[wi].Text?.Length ?? 0;

                            var splitFragments = Words.Count - wordsBefore > 1;
                            mappable &= !splitFragments || fragmentTotal == endIdx - startIdx;
                            var fragmentStart = startIdx;
                            for (var wi = wordsBefore; wi < Words.Count; wi++)
                            {
                                Words[wi].BidiLevel = wordBidiLevel;
                                if (Words[wi] is CssRectWord rectWord)
                                    rectWord.ScriptTag = wordScriptTag;

                                var fragmentLength = splitFragments ? Words[wi].Text?.Length ?? 0 : endIdx - startIdx;
                                Words[wi].SourceStart = mappable ? fragmentStart : -1;
                                Words[wi].SourceLength = fragmentLength;
                                fragmentStart += fragmentLength;
                            }
                        }
                    }

                    // create new-line word so it will effect the layout
                    if (endIdx < text.Length && text[endIdx] == '\n')
                    {
                        var newlineBidiLevel = BidiLevels is { } newlineLevels && SourceIndexAt(endIdx) < newlineLevels.Length
                            ? newlineLevels[SourceIndexAt(endIdx)]
                            : fallbackLevel;
                        endIdx++;
                        if (respectNewLines)
                            Words.Add(new CssRectWord(this, "\n", false, false)
                            {
                                BidiLevel = newlineBidiLevel,
                                SourceStart = ReferenceEquals(sourceText, _text) && sourceMap is null ? endIdx - 1 : -1,
                                SourceLength = 1,
                            });
                        else if (preserveSpaces)
                            // css-text-4 4.1: a segment break is converted to a space where it is not kept
                            // (preserve-spaces), and that space is preserved like the rest.
                            Words.Add(new CssRectWord(this, " ", false, false)
                            {
                                BidiLevel = newlineBidiLevel,
                                SourceStart = ReferenceEquals(sourceText, _text) && sourceMap is null ? endIdx - 1 : -1,
                                SourceLength = 1,
                            });
                    }

                    startIdx = endIdx;
                }
            }

            // A forced break inside the run (white-space: pre) is not part of a cell: such text is left as it is.
            if (combineAll && Words.Count - wordsAtStart > 0 && !Words.Skip(wordsAtStart).Any(static w => w.IsLineBreak))
                MergeIntoCombinedWord(wordsAtStart);
        }

        /// <summary>
        /// <c>text-combine-upright: all</c>: the words this text produced become one word whose text is the whole run (spaces between
        /// them kept), set as a single one-em upright cell.
        /// </summary>
        private void MergeIntoCombinedWord(int firstWord)
        {
            var parts = new System.Text.StringBuilder();
            for (var i = firstWord; i < Words.Count; i++)
            {
                parts.Append(Words[i].Text);
                if (Words[i].HasSpaceAfter && i < Words.Count - 1) parts.Append(' ');
            }

            var first = Words[firstWord];
            var merged = new CssRectWord(this, parts.ToString(), first.HasSpaceBefore, Words[^1].HasSpaceAfter)
            {
                BidiLevel = first.BidiLevel,
                SourceStart = -1,
                SourceLength = 0,
                CombineUpright = true,
            };
            Words.RemoveRange(firstWord, Words.Count - firstWord);
            Words.Add(merged);
        }

        /// <summary>
        /// The end of the in-flow text before <paramref name="box"/>'s that has no white space in it: the part of a word an earlier inline box
        /// began, which this box's text continues. css-text-3 section 2.1.1: out-of-flow boxes and inline box boundaries do not introduce a
        /// word boundary and are ignored when finding them.
        /// </summary>
        private static string PrecedingWordText(CssBox box)
        {
            const int Limit = 128;
            var pieces = new List<string>();
            var length = 0;

            for (var previous = DomUtils.PrecedingBoxAcrossFirstChildChain(box); previous is not null;
                 previous = DomUtils.PrecedingBoxAcrossFirstChildChain(previous))
            {
                if (previous.IsOutOfFlow || previous.DerivedStyle.ActualDisplay == Keywords.None) continue;
                if (previous.DerivedStyle.ActualDisplay != Keywords.Inline) break;
                if (!PrependWordTailOf(previous, pieces, ref length) || length >= Limit) break;
            }

            pieces.Reverse();
            return string.Concat(pieces);
        }

        private static bool PrependWordTailOf(CssBox box, List<string> pieces, ref int length)
        {
            for (var i = box.Boxes.Count - 1; i >= 0; i--)
            {
                var child = box.Boxes[i];
                if (child.IsOutOfFlow || child.DerivedStyle.ActualDisplay == Keywords.None) continue;
                if (!PrependWordTailOf(child, pieces, ref length)) return false;
            }

            if (box.Boxes.Count > 0 || box.Text is not { Length: > 0 } text)
                return true;

            var lastSpace = -1;
            for (var i = text.Length - 1; i >= 0; i--)
            {
                if (char.IsWhiteSpace(text[i])) { lastSpace = i; break; }
            }

            var tail = text.Substring(lastSpace + 1);
            pieces.Add(tail);
            length += tail.Length;
            return lastSpace < 0;
        }

        private static int CountPrecedingRegionalIndicators(CssBox box)
        {
            var count = 0;
            for (var previous = DomUtils.PrecedingBoxAcrossFirstChildChain(box); previous is not null;
                 previous = DomUtils.PrecedingBoxAcrossFirstChildChain(previous))
            {
                if (previous.DerivedStyle.ActualDisplay != Keywords.Inline)
                    break;

                if (!CountTrailingRegionalIndicatorsIn(previous, ref count))
                    break;
            }

            return count;
        }

        private static bool CountTrailingRegionalIndicatorsIn(CssBox box, ref int count)
        {
            for (var i = box.Boxes.Count - 1; i >= 0; i--)
            {
                if (!CountTrailingRegionalIndicatorsIn(box.Boxes[i], ref count))
                    return false;
            }

            if (box.Boxes.Count > 0)
                return true;

            if (box.Text is not { Length: > 0 } text)
                return box.Words.Count == 0;

            var trailing = CssLayoutEngine.UpdateTrailingRegionalIndicatorCount(0, text.AsSpan());
            count += trailing;
            return trailing * 2 == text.Length;
        }

        /// <summary>
        /// Like <see cref="ParseToWords"/>, but for a <c>content</c> value containing one or more
        /// <c>leader()</c> items (<see cref="CssContentEngine"/>'s segment-producing path, used instead
        /// of its single flat-string path whenever the tokenized content list contains a
        /// <c>leader()</c> token). Each text segment is split into words via
        /// <see cref="AppendWordsFromText"/> exactly as <see cref="ParseToWords"/> does; each leader
        /// segment becomes one <see cref="CssRectLeader"/> whose real width is decided later, post-flow
        /// and potentially against sibling boxes on the same line, by <c>CssLayoutEngine.ApplyLeaderFill</c>.
        /// Does not set <c>Text</c> - a leader-bearing box's content list has no single flat-string
        /// representation, and nothing needs it (<see cref="CssContentEngine.GetTextContent"/>'s
        /// <c>Text</c>-null fallback already walks <see cref="Boxes"/> instead, which a leader-bearing
        /// pseudo-element is never a sensible target of anyway).
        /// </summary>
        internal void ParseToWordsWithLeaders(IReadOnlyList<CssContentEngine.ContentSegment> segments)
        {
            Words.Clear();
            // See ParseToWords' identical reset - a rebuilt Words list must be re-measured.
            _wordsSizeMeasured = false;

            foreach (var segment in segments)
            {
                if (segment.Leader is { } kind)
                {
                    Words.Add(new CssRectLeader(this, kind, segment.CustomPattern));
                }
                else if (!string.IsNullOrEmpty(segment.Text))
                {
                    AppendWordsFromText(segment.Text);
                }
            }
        }

        /// <summary>For the word being cut, where each character of the transformed text stood in this box's own text (see <see cref="TextTransformer.ApplyFull"/>), or null when the transform kept every character where it was.</summary>
        private int[]? _transformSourceMap;

        private int SourceIndexOfTransformed(int index) =>
            _transformSourceMap is { } map ? map[Math.Min(index, map.Length - 1)] : index;

        /// <summary>
        /// Adds one word to <see cref="Words"/> — or, when <see cref="FontVariantCaps"/> is
        /// <c>small-caps</c>/<c>all-small-caps</c> and the resolved font lacks real GSUB support for it
        /// (see <see cref="DerivedStyle.ActualFontVariantCaps"/>), splits it into consecutive
        /// lowercase/non-lowercase case-run fragments instead. Each lowercase run is upper-cased and
        /// marked (<see cref="CssRect.FontSizeScale"/>) to be measured/painted smaller than the rest of
        /// the word (see <see cref="DerivedStyle.ActualSmallCapsFont"/>) - under all-small-caps, an
        /// already-uppercase run is shrunk too, without a case-flip. When the resolved font *does* have
        /// real <c>smcp</c>/<c>c2sc</c>/etc. GSUB data, none of this synthesis happens at all - the word
        /// is kept whole and the caps feature is instead threaded into shaping (see
        /// <see cref="ActualTextShapingFeatures"/>). Every fragment after the first is marked
        /// <see cref="CssRect.SuppressWrapBefore"/> so a synthetic split never introduces a new
        /// line-break opportunity in the middle of what was one word. <paramref name="hyphenationCandidates"/>
        /// (see <see cref="CssRect.HyphenationCandidates"/>) is only attached when the word is kept
        /// whole — small-caps splitting and hyphenation are a separate, non-composing pair of features.
        /// </summary>
        private void AddWord(string text, bool hasSpaceBefore, bool hasSpaceAfter, List<int>? hyphenationCandidates = null, string? originalText = null, int wordStart = 0)
        {
            // The small-caps split path below re-slices by run position, which only lines up against
            // originalText when the two strings are the same length (true for the vast majority of real
            // content - see the ParseToWords call site comment - but not guaranteed if HTML-entity
            // decoding happened to produce a different length for the two). Fall back to treating text
            // itself as its own original in that rare case rather than slicing out of bounds.
            // A word of a different length than its source (a full case mapping lengthened it) still keeps that source as its original,
            // which a ::first-line text-transform re-derives from; only the paths that slice it by position fall back to the text.
            var wholeOriginalText = originalText ?? text;
            if (originalText is null || originalText.Length != text.Length)
                originalText = text;

            // Whether this word needs per-codepoint font selection (an @font-face unicode-range applies, or
            // the box's own font can't render some character and a later family in the stack can). The vast
            // majority of words don't - they take the single-word fast path unchanged.
            var needsPerCodepoint = NeedsPerCodepointFont(text);

            // Synthesis (uppercase lowercase runs + shrink) only ever applies to small-caps/
            // all-small-caps, and only when real GSUB substitution isn't already handling it -
            // DerivedStyle.ActualFontVariantCaps resolves to None whenever the resolved font actually
            // supports the requested feature, in which case the word is left untouched here and real
            // substitution happens transparently at measure/paint time. The other 4 caps keywords
            // never synthesize at all (real substitution or a silent no-op, never an approximation).
            var isSmallCapsFamily = FontVariantCaps.Value is FontVariantCapsMode.SmallCaps or FontVariantCapsMode.AllSmallCaps;
            var isAllSmallCaps = FontVariantCaps.Value == FontVariantCapsMode.AllSmallCaps;
            // font-synthesis-small-caps: none (CSS Fonts 4 §3.5) forbids this synthesis: the text is then drawn as written.
            var needsSynthesis = isSmallCapsFamily && ActualFontVariantCaps == CapsMode.None
                                 && FontSynthesisSmallCaps.Value == FontSynthesisMode.Auto;
            var synthesisApplies = needsSynthesis && (ContainsLowerLetter(text) || (isAllSmallCaps && ContainsUpperLetter(text)));

            // A synthesized font-variant-position: sub/super applies uniformly to the whole word - CSS
            // Fonts 4 makes it an all-or-nothing per-run choice, and there is no case-flip to split on -
            // so unlike small-caps it needs no run splitting at all, just the scale. Null whenever real
            // subs/sups substitution is handling it (or the property is normal), in which case the word
            // is left alone here exactly as it is for real caps substitution.
            // Small-caps synthesis wins when both would apply: ResolveWordFont can only name one face,
            // and combining them would need a face at the product of the two scales.
            var subSuperscriptScale = !synthesisApplies ? SubSuperscriptSynthesis?.SizeScale : null;

            if (!synthesisApplies)
            {
                var needsOrientationSplit = NeedsOrientationSplit(text);

                if (!needsPerCodepoint && !needsOrientationSplit)
                {
                    Words.Add(new CssRectWord(this, text, hasSpaceBefore, hasSpaceAfter, wholeOriginalText, ToRuneIndexedJoiningForms(wordStart, text), ToRuneIndexedUseCategories(wordStart, text), ToRuneIndexedKhmerCategories(wordStart, text))
                    {
                        HyphenationCandidates = hyphenationCandidates,
                        IsUprightOrientation = WholeTextOrientationIsUpright(text),
                        FontSizeScale = subSuperscriptScale ?? 1.0,
                        ScaledFontKind = subSuperscriptScale is not null ? ScaledFontKind.SubSuperscript : ScaledFontKind.None
                    });
                    return;
                }

                EmitPerCodepointFragments(text, originalText, hasSpaceBefore, hasSpaceAfter, fontSizeScale: subSuperscriptScale ?? 1.0, alwaysSuppressWrap: false, textStart: wordStart);
                return;
            }

            var runs = new List<(int Start, int Length, bool IsLower)>();
            var runStart = 0;

            while (runStart < text.Length)
            {
                var isLower = char.IsLower(text[runStart]);
                var runEnd = runStart + 1;
                while (runEnd < text.Length && char.IsLower(text[runEnd]) == isLower)
                    runEnd++;

                runs.Add((runStart, runEnd - runStart, isLower));
                runStart = runEnd;
            }

            for (var i = 0; i < runs.Count; i++)
            {
                var (start, length, isLower) = runs[i];
                var runText = text.Substring(start, length);
                var runOriginalText = ReferenceEquals(text, originalText) ? runText : originalText.Substring(start, length);
                var displayText = isLower ? runText.ToUpperInvariant() : runText;
                // Under all-small-caps, a run that was already uppercase is shrunk too (approximating
                // c2sc - no case-flip needed, since it's already upper) but only when it actually
                // contains an uppercase letter, not a pure digit/punctuation run (c2sc never touches
                // those either).
                var scale = isLower || (isAllSmallCaps && ContainsUpperLetter(runText)) ? SmallCapsFontScale : 1.0;
                var runSpaceBefore = i == 0 && hasSpaceBefore;
                var runSpaceAfter = i == runs.Count - 1 && hasSpaceAfter;

                if (!needsPerCodepoint && !NeedsOrientationSplit(displayText))
                {
                    // Sliced by this run's own position within the ORIGINAL (pre-case-flip) text - joining
                    // forms depend on codepoint identity, not case (moot for Arabic-family text anyway,
                    // which has no case and so never reaches this synthesis path in practice).
                    Words.Add(new CssRectWord(this, displayText, runSpaceBefore, runSpaceAfter, runOriginalText, ToRuneIndexedJoiningForms(wordStart + start, runText), ToRuneIndexedUseCategories(wordStart + start, runText), ToRuneIndexedKhmerCategories(wordStart + start, runText))
                    {
                        FontSizeScale = scale,
                        ScaledFontKind = scale == 1.0 ? ScaledFontKind.None : ScaledFontKind.SmallCaps,
                        SuppressWrapBefore = i > 0,
                        IsUprightOrientation = WholeTextOrientationIsUpright(displayText)
                    });
                }
                else
                {
                    // Per-codepoint/per-orientation splitting composes inside each small-caps case-run.
                    // Every fragment after the very first of the whole word suppresses wrap: run i>0 is
                    // never first, and within run 0 only its own first fragment is.
                    EmitPerCodepointFragments(displayText, runOriginalText, runSpaceBefore, runSpaceAfter, scale, alwaysSuppressWrap: i > 0, textStart: wordStart + start);
                }
            }
        }

        /// <summary>
        /// Slices <see cref="JoiningForms"/> (this box's own UTF-16-char-indexed, paragraph-resolved
        /// joining forms) down to <paramref name="fragmentText"/>'s own span - <paramref name="textStart"/>
        /// codepoints into this box's own <see cref="Text"/> - and re-indexes it per <see cref="Rune"/>
        /// to match how <c>GsubShaper.ApplyArabicJoiningFeatures</c>/<c>MapToGlyphs</c> index a shaped
        /// glyph run (one glyph per Rune, not per UTF-16 char). Returns null when
        /// <see cref="JoiningForms"/> itself is null (no paragraph-level bidi/joining resolution ever
        /// ran over this box's text - see <see cref="BidiLevels"/>'s own such-boxes-are-rare caveat) or
        /// when every character in this specific span resolved to <see cref="ArabicJoiningForm.None"/>
        /// (the overwhelming common case for non-Arabic-family text) - so a plain Latin/CJK/etc. word
        /// costs one linear scan here and nothing more, never a wasted per-word array allocation.
        /// </summary>
        private ArabicJoiningForm[]? ToRuneIndexedJoiningForms(int textStart, string fragmentText)
        {
            if (JoiningForms is not { } charIndexed || fragmentText.Length == 0)
                return null;

            var any = false;
            for (var c = textStart; c < textStart + fragmentText.Length; c++)
            {
                if (charIndexed[SourceIndexOfTransformed(c)] != ArabicJoiningForm.None)
                {
                    any = true;
                    break;
                }
            }

            if (!any)
                return null;

            var runeCount = 0;
            for (var i = 0; i < fragmentText.Length;)
            {
                Rune.DecodeFromUtf16(fragmentText.AsSpan(i), out _, out var consumed);
                i += consumed;
                runeCount++;
            }

            var result = new ArabicJoiningForm[runeCount];
            var r = 0;
            for (var i = 0; i < fragmentText.Length;)
            {
                Rune.DecodeFromUtf16(fragmentText.AsSpan(i), out _, out var consumed);
                result[r++] = charIndexed[SourceIndexOfTransformed(textStart + i)];
                i += consumed;
            }

            return result;
        }

        /// <summary>
        /// Slices <see cref="UseCategories"/> (this box's own UTF-16-char-indexed, paragraph-resolved
        /// USE categories) down to <paramref name="fragmentText"/>'s own span and re-indexes it per
        /// <see cref="Rune"/> - the exact mirror of <see cref="ToRuneIndexedJoiningForms"/>, including
        /// its "every character in this span resolved to an inert placeholder" check (unlike a first
        /// version of this method, which reasoned - incorrectly - that skipping that check was safe
        /// here because <see cref="UseCategories"/> is only ever allocated when the *paragraph* contains
        /// text in a USE-shaped script (Devanagari/Bengali/Gujarati/Tamil); that allocation is
        /// paragraph-wide, but <see cref="CssBidiParagraphResolver.ResolveParagraph"/> then slices and
        /// assigns it to *every* contributing box in that paragraph, including one whose own text is
        /// pure Latin/Arabic/etc. - so without this check, an ordinary word in none of those scripts
        /// sharing a paragraph with one that is would get a spurious non-null, all-<see cref="UseCategory.O"/>
        /// array, and <c>ResolveWordShapingFeatures</c> would request USE shaping for it purely because of
        /// unrelated content elsewhere in the same paragraph - found by an adversarial post-change review
        /// pass, not by any test that shipped with this feature's first version). Returns null when
        /// <see cref="UseCategories"/> itself is null (no paragraph in this box contains text in a
        /// USE-shaped script at all - the overwhelming common case) or when every character in this
        /// specific span resolved to <see cref="UseCategory.O"/>.
        /// </summary>
        private UseCategory[]? ToRuneIndexedUseCategories(int textStart, string fragmentText) =>
            ToRuneIndexedCategories(UseCategories, UseCategory.O, textStart, fragmentText, _transformSourceMap);

        /// <summary>
        /// Slices <see cref="KhmerCategories"/> (this box's own UTF-16-char-indexed, paragraph-resolved
        /// Khmer categories) down to <paramref name="fragmentText"/>'s own span and re-indexes it per
        /// <see cref="Rune"/> - the exact mirror of <see cref="ToRuneIndexedUseCategories"/>, including
        /// its "every character in this span resolved to an inert placeholder" check, for the same
        /// reason (<see cref="KhmerCategories"/> is allocated paragraph-wide, not per-box - see that
        /// property's own remarks). Returns null when <see cref="KhmerCategories"/> itself is null (no
        /// paragraph in this box contains Khmer text at all - the overwhelming common case) or when
        /// every character in this specific span resolved to <see cref="KhmerCategory.Other"/>.
        /// </summary>
        private KhmerCategory[]? ToRuneIndexedKhmerCategories(int textStart, string fragmentText) =>
            ToRuneIndexedCategories(KhmerCategories, KhmerCategory.Other, textStart, fragmentText, _transformSourceMap);

        /// <summary>
        /// The shared implementation behind <see cref="ToRuneIndexedUseCategories"/> and
        /// <see cref="ToRuneIndexedKhmerCategories"/> - slices <paramref name="charIndexed"/> (a box's
        /// own UTF-16-char-indexed, paragraph-resolved category array, or null when no paragraph this
        /// box belongs to needed one at all) down to <paramref name="fragmentText"/>'s own span and
        /// re-indexes it per <see cref="Rune"/>, the same way <see cref="ToRuneIndexedJoiningForms"/>
        /// does. Returns null when <paramref name="charIndexed"/> itself is null, or when every
        /// character in this specific span resolved to <paramref name="inertValue"/> - the "does this
        /// word's own span actually contain a non-inert category" guard both callers need for the
        /// identical reason: the source array is allocated *paragraph-wide* the moment any codepoint
        /// anywhere in the paragraph needs it, then sliced onto *every* contributing box in that
        /// paragraph, including one whose own text has none of that category's script in it at all -
        /// without this check, such a box would get a spurious non-null, all-<paramref name="inertValue"/>
        /// slice, and <c>ResolveWordShapingFeatures</c> would request that script's own shaping for it
        /// purely because of unrelated content elsewhere in the same paragraph (found by an adversarial
        /// post-change review pass against the first, USE-only version of this method, not by any test
        /// that shipped with it).
        /// </summary>
        private static T[]? ToRuneIndexedCategories<T>(T[]? charIndexed, T inertValue, int textStart, string fragmentText, int[]? sourceMap) where T : struct, Enum
        {
            if (charIndexed is null || fragmentText.Length == 0)
                return null;

            var comparer = EqualityComparer<T>.Default;
            var any = false;
            for (var c = textStart; c < textStart + fragmentText.Length; c++)
            {
                if (!comparer.Equals(charIndexed[sourceMap is null ? c : sourceMap[Math.Min(c, sourceMap.Length - 1)]], inertValue))
                {
                    any = true;
                    break;
                }
            }

            if (!any)
                return null;

            var runeCount = 0;
            for (var i = 0; i < fragmentText.Length;)
            {
                Rune.DecodeFromUtf16(fragmentText.AsSpan(i), out _, out var consumed);
                i += consumed;
                runeCount++;
            }

            var result = new T[runeCount];
            var r = 0;
            for (var i = 0; i < fragmentText.Length;)
            {
                Rune.DecodeFromUtf16(fragmentText.AsSpan(i), out _, out var consumed);
                var at = textStart + i;
                result[r++] = charIndexed[sourceMap is null ? at : sourceMap[Math.Min(at, sourceMap.Length - 1)]];
                i += consumed;
            }

            return result;
        }

        /// <summary>
        /// Splits <paramref name="text"/> into maximal runs of consecutive codepoints that resolve to the
        /// same face (via <see cref="DerivedStyle.ActualFontForCodepoint"/>) <i>and</i> - only under a
        /// vertical writing mode whose <c>text-orientation</c> resolves to <c>mixed</c> - the same
        /// effective Unicode <c>Vertical_Orientation</c> (<see cref="IsEffectivelyUpright"/>), and adds
        /// one <see cref="CssRectWord"/> per run, each marked <see cref="CssRect.UsesPerCodepointFont"/>
        /// (every fragment this method emits shares one face by construction, whichever boundary split
        /// it) and carrying its own <see cref="CssRect.IsUprightOrientation"/>. The split is glued back
        /// together for line-breaking (<see cref="CssRect.SuppressWrapBefore"/> on every fragment after
        /// the first) and only the boundary fragments carry the surrounding whitespace flags, exactly
        /// like the small-caps split it composes with.
        /// </summary>
        private void EmitPerCodepointFragments(string text, string originalText, bool hasSpaceBefore, bool hasSpaceAfter, double fontSizeScale, bool alwaysSuppressWrap, int textStart)
        {
            if (originalText.Length != text.Length)
                originalText = text;

            var checkOrientation = IsVerticalMixedOrientation();
            var emojiMode = ActualFontVariantEmoji.ToEmojiMode();

            var index = 0;
            var first = true;

            while (index < text.Length)
            {
                Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out var consumed);
                var faceKey = ActualFontForCodepoint(rune, fontSizeScale, Emoji.ResolveAt(emojiMode, text, index)).FaceKey;
                var upright = checkOrientation && IsEffectivelyUpright(rune);
                var start = index;
                index += consumed;

                while (index < text.Length)
                {
                    Rune.DecodeFromUtf16(text.AsSpan(index), out var next, out var nextConsumed);
                    // A Default_Ignorable_Code_Point never splits a run: it draws nothing, so which face
                    // "owns" it is meaningless, and letting it start a fragment of its own would cut a
                    // word in two around an invisible character (and separate a ZWJ from the sequence it
                    // joins). It stays with the run it is inside - see NeedsPerCodepointFont.
                    if (!DefaultIgnorables.Contains(next.Value))
                    {
                        if (ActualFontForCodepoint(next, fontSizeScale, Emoji.ResolveAt(emojiMode, text, index)).FaceKey != faceKey)
                            break;
                        if (checkOrientation && IsEffectivelyUpright(next) != upright)
                            break;
                    }

                    index += nextConsumed;
                }

                var fragText = text.Substring(start, index - start);
                Words.Add(new CssRectWord(this, fragText, first && hasSpaceBefore, index >= text.Length && hasSpaceAfter, ReferenceEquals(text, originalText) ? fragText : originalText.Substring(start, index - start), ToRuneIndexedJoiningForms(textStart + start, fragText), ToRuneIndexedUseCategories(textStart + start, fragText), ToRuneIndexedKhmerCategories(textStart + start, fragText))
                {
                    FontSizeScale = fontSizeScale,
                    SuppressWrapBefore = !first || alwaysSuppressWrap,
                    UsesPerCodepointFont = true,
                    IsUprightOrientation = upright
                });

                first = false;
            }
        }

        /// <summary>
        /// Whether this box's <c>writing-mode</c> is vertical and its <c>text-orientation</c> resolves to
        /// <c>mixed</c> - the one combination under which per-character Unicode <c>Vertical_Orientation</c>
        /// classification is meaningful at all. <c>upright</c>/<c>sideways</c> apply one box-wide decision
        /// instead (read directly off <see cref="TextOrientation"/> at paint time, not per fragment), and a
        /// <c>horizontal-tb</c> box has no vertical orientation to classify in the first place.
        /// </summary>
        /// <summary>
        /// The <c>text-orientation</c> glyphs are actually laid out and painted with: the declared value, except under
        /// <c>sideways-rl</c>/<c>sideways-lr</c>, whose glyphs are always sideways (CSS Writing Modes 4 section 5.1) whatever
        /// <c>text-orientation</c> says.
        /// </summary>
        internal TextOrientationEnum EffectiveTextOrientation =>
            WritingMode.Value is WritingModeEnum.SidewaysRl or WritingModeEnum.SidewaysLr ? TextOrientationEnum.Sideways : TextOrientation.Value;

        private bool IsVerticalMixedOrientation() =>
            WritingMode.Value.IsVertical()
            && EffectiveTextOrientation == TextOrientationEnum.Mixed;

        /// <summary>
        /// Whether <paramref name="text"/> contains codepoints of more than one effective orientation
        /// (<see cref="IsEffectivelyUpright"/>) - i.e. whether it actually needs splitting into per-run
        /// <see cref="CssRectWord"/> fragments rather than staying one whole word. False whenever
        /// <see cref="IsVerticalMixedOrientation"/> is false, which keeps the overwhelmingly common
        /// horizontal-tb (or non-<c>mixed</c>) case on the single-word fast path with no per-character
        /// table lookups at all.
        /// </summary>
        private bool NeedsOrientationSplit(string text)
        {
            if (!IsVerticalMixedOrientation()) return false;

            var first = true;
            var uniform = false;
            foreach (var rune in text.EnumerateRunes())
            {
                var upright = IsEffectivelyUpright(rune);
                if (first) { uniform = upright; first = false; }
                else if (upright != uniform) return true;
            }
            return false;
        }

        /// <summary>
        /// <paramref name="text"/>'s single shared effective orientation, for a caller that has already
        /// established (<see cref="NeedsOrientationSplit"/> returning false) that every codepoint in it
        /// agrees - read from the first codepoint alone. False (this repo's prior "everything rotates"
        /// default) whenever <see cref="IsVerticalMixedOrientation"/> is false or <paramref name="text"/>
        /// is empty, matching <see cref="CssRect.IsUprightOrientation"/>'s own "meaningless when not
        /// applicable" default.
        /// </summary>
        private bool WholeTextOrientationIsUpright(string text)
        {
            if (!IsVerticalMixedOrientation() || text.Length == 0) return false;

            Rune.DecodeFromUtf16(text.AsSpan(), out var rune, out _);
            return IsEffectivelyUpright(rune);
        }

        /// <summary>
        /// Whether <paramref name="rune"/>'s Unicode <c>Vertical_Orientation</c> is effectively upright -
        /// delegates to <see cref="VerticalOrientation.IsEffectivelyUpright"/>, the single shared
        /// decision the SVG text pipeline (<c>SvgRenderer</c>) also classifies by.
        /// </summary>
        private static bool IsEffectivelyUpright(Rune rune) => VerticalOrientation.IsEffectivelyUpright(rune);

        /// <summary>
        /// Whether <paramref name="text"/> must be resolved per-codepoint: an <c>@font-face</c>
        /// <c>unicode-range</c> applies to one of this box's candidate families (so a covered character must
        /// come from that face even if the default face has the glyph), or the box's own font lacks a glyph
        /// for some character (so a later family in the <c>font-family</c> stack should supply it). Ordinary
        /// fully-covered text with no ranged faces returns false - the single-word fast path.
        /// </summary>
        private bool NeedsPerCodepointFont(string text)
        {
            if (HtmlContainer is null)
                return false;

            var renderContext = HtmlContainer.RenderContext;

            // Asked for every word, of a list that is the same string for nearly every box: the names are split and trimmed once.
            foreach (var name in HtmlContainer.FamilyNamesOf(FontFamilyList ?? FontFamily ?? string.Empty))
            {
                if (renderContext.FamilyHasExplicitUnicodeRanges(name))
                    return true;
            }

            var font = ActualFont;
            var emojiMode = ActualFontVariantEmoji.ToEmojiMode();
            for (var index = 0; index < text.Length;)
            {
                Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out var consumed);

                // A Default_Ignorable_Code_Point (variation selector, ZWJ, a bidi control) is *expected*
                // to have no glyph, so an uncovered one is not a reason to go looking for another face -
                // no font in the stack would cover it either, and splitting the run here would strand it
                // in a fragment of its own under whatever fallback face it landed on. Shaping hides it
                // instead (OpenTypeDescriptor.DropHiddenIgnorables).
                if (!DefaultIgnorables.Contains(rune.Value))
                {
                    if (!font.HasGlyph(rune))
                        return true;

                    // A character asked to be drawn in a presentation (font-variant-emoji, or a U+FE0E/U+FE0F
                    // right after it) that the box's own font does not match must be resolved per codepoint,
                    // so a later family - or a system fallback - can supply the matching one.
                    var presentation = Emoji.ResolveAt(emojiMode, text, index);
                    if (presentation != EmojiPresentation.NoPreference && !font.MatchesEmojiPresentation(rune, presentation))
                        return true;
                }

                index += consumed;
            }

            return false;
        }

        /// <summary>
        /// The font a word/fragment is measured and painted with: its per-codepoint face (resolved from its
        /// first <see cref="Rune"/>) when <see cref="CssRect.UsesPerCodepointFont"/>, otherwise the box's
        /// own <see cref="DerivedStyle.ActualFont"/>, or one of its scaled faces when
        /// <see cref="CssRect.ScaledFontKind"/> names one (a synthesized small-caps run, or a synthesized
        /// sub/superscript). <paramref name="styleSource"/> is the box whose font applies -
        /// the owner box, or a <c>::first-line</c> shadow box for a word on the first formatted line.
        /// Shared by measurement and by <see cref="FragmentPainter"/>, so the two can never disagree
        /// about which face a word is drawn in.
        /// </summary>
        /// <remarks>
        /// Reads the representative codepoint from <see cref="CssRectWord.PreMirrorText"/> (the text as transformed, in logical order),
        /// not from <see cref="CssRect.OriginalText"/> (the source, which a <see cref="TextTransform"/> can change into a character the
        /// face does not have) and not from <see cref="CssRect.Text"/>: an RTL run's words are reordered/mirrored in place after
        /// measurement (<c>CssLayoutEngine.PlaceBidiRunWord</c> calls <see cref="CssRectWord.ReplaceText"/>,
        /// which only ever changes <c>Text</c>), and <see cref="DerivedStyle.ActualFontForCodepoint"/>'s
        /// cache is keyed by the literal codepoint value, not the resolved face - reading a *different*
        /// character's codepoint post-mirror than was read at measurement time returns a different cache
        /// entry, whose <see cref="Font.Ascent"/>/<see cref="Font.Height"/> were never populated (still
        /// their uninitialized sentinel), corrupting the baseline alignment <c>FragmentPainter.Text.cs</c>
        /// derives from them - even though every codepoint in one per-codepoint fragment resolves to the
        /// same face by construction (<see cref="EmitPerCodepointFragments"/>), so which one is read does
        /// not change *which font* is selected. <c>PreMirrorText</c> is never touched by mirroring, so it names the same
        /// representative character at measurement and at paint alike.
        /// </remarks>
        internal static Font ResolveWordFont(CssRect word, CssBox styleSource)
        {
            if (word.UsesPerCodepointFont && ((word as CssRectWord)?.PreMirrorText ?? word.OriginalText ?? word.Text) is { Length: > 0 } text)
            {
                Rune.DecodeFromUtf16(text, out var rune, out _);
                // The presentation is re-derived from the word's own first character and the selector
                // after it, exactly as EmitPerCodepointFragments derived it when it chose the split.
                return styleSource.ActualFontForCodepoint(rune, word.FontSizeScale, Emoji.ResolveAt(styleSource.ActualFontVariantEmoji.ToEmojiMode(), text, 0));
            }

            return word.ScaledFontKind switch
            {
                ScaledFontKind.SmallCaps => styleSource.ActualSmallCapsFont,
                ScaledFontKind.SubSuperscript => styleSource.ActualSubSuperscriptFont,
                _ => styleSource.ActualFont,
            };
        }

        private static bool ContainsLowerLetter(string text)
        {
            foreach (var c in text)
            {
                if (char.IsLower(c)) return true;
            }
            return false;
        }

        private static bool ContainsUpperLetter(string text)
        {
            foreach (var c in text)
            {
                if (char.IsUpper(c)) return true;
            }
            return false;
        }

        /// <summary>
        /// Removes every soft hyphen (U+00AD) from <paramref name="rawWord"/> — decoding HTML entities
        /// segment-by-segment around each removed character so candidate indices stay correct against
        /// the final, decoded, hyphen-free text — and returns the candidate break index for each one
        /// removed (the position, in the resulting clean text, where a "-" may be inserted if
        /// <see cref="CssLayoutEngine.FlowBox"/> later decides to break the word there).
        /// </summary>
        private static (string CleanText, List<int> Candidates) StripSoftHyphens(string rawWord)
        {
            var segments = rawWord.Split('­');
            var sb = new StringBuilder();
            var candidates = new List<int>(segments.Length - 1);

            for (var i = 0; i < segments.Length; i++)
            {
                if (i > 0) candidates.Add(sb.Length);
                sb.Append(segments[i]);
            }

            return (sb.ToString(), candidates);
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public virtual void Dispose()
        {
            if (BackgroundImages != null)
                foreach (var image in BackgroundImages)
                    image?.Dispose();

            if (MaskImages != null)
                foreach (var image in MaskImages)
                    image?.Dispose();

            ListStyleImage?.Dispose();
            ContentImage?.Dispose();
            ShapeOutsideImage?.Dispose();

            foreach (var childBox in Boxes)
            {
                childBox.Dispose();
            }

            DisposeShadowTreeState();
        }


        /// <summary>
        /// The index into <see cref="HtmlContainerInt.CurrentPassIndex"/>'s own pass list that placed this
        /// box, stamped by <see cref="CommitBlockChildOffset"/> immediately after <see cref="Location"/> is
        /// set — or -1 before this box has ever been placed in block flow. Meaningless on its own; read
        /// only through <see cref="PlacedByPassIfStillValid"/>, which is what checks whether a retraction
        /// since then has made the index describe a different pass now (issue #384).
        /// </summary>
        private int _placedByPass = -1;

        /// <summary>
        /// <see cref="HtmlContainerInt.LayoutGeneration"/> as it stood when <see cref="_placedByPass"/> was
        /// stamped, mirroring <see cref="_emittedNothingGeneration"/>'s own reason for existing: a fresh
        /// <see cref="HtmlContainerInt.LayoutDocument"/> invocation (<c>ShrinkToFit</c>, the per-page reflow
        /// loop) rebuilds <c>_passEntries</c> from nothing, so an index recorded against a previous
        /// invocation's list must never be read as if it named a slot in this one's - the two lists share
        /// no relationship beyond both starting at 0.
        /// </summary>
        private int _placedByPassGeneration = -1;

        /// <summary>
        /// <see cref="HtmlContainerInt.PassInvalidationCount"/> as it stood when <see cref="_placedByPass"/>
        /// was stamped — what <see cref="PlacedByPassIfStillValid"/> checks the container's
        /// <see cref="Fragmentation.InvalidationHistory"/> against, scoped by this box's own recorded pass
        /// index rather than a bare bump, so a truncation that never reached this index does not retire it.
        /// </summary>
        private int _placedByPassRecordedAt = -1;

        /// <summary>
        /// <see cref="_placedByPass"/>, or -1 when this box has never been placed in block flow this layout
        /// invocation, or a pass rewind since it was stamped has retracted the entry it named.
        /// </summary>
        /// <remarks>
        /// <c>HtmlContainerInt.TruncatePassEntries</c> can both shorten the pass list <i>and</i> have it
        /// grow again afterward, so a stale index is not always out of range - it can land back inside the
        /// (shorter, then regrown) list and silently name a pass that is not the one that actually placed
        /// this box. A plain bounds check cannot tell the two apart; <paramref name="container"/>'s
        /// <see cref="Fragmentation.InvalidationHistory"/> can, the same way it already does for
        /// <see cref="RecordEmittedNothingAt"/> - scoped to "was a truncation recorded at or before my own
        /// index since I was stamped", not "was anything at all truncated anywhere in the document". The
        /// generation check guards the layer above that: an index is only ever meaningful against the
        /// <c>_passEntries</c> list <i>this</i> layout invocation built, never a previous one's.
        /// </remarks>
        internal int PlacedByPassIfStillValid(HtmlContainerInt container) =>
            _placedByPass >= 0
            && _placedByPassGeneration == container.LayoutGeneration
            && container.PassEntryStillValid(_placedByPassRecordedAt, _placedByPass)
                ? _placedByPass
                : -1;

        /// <summary>
        /// Whether a forced break falls before this box, resolved by <see cref="PerformLayoutPrologue"/>
        /// and read by the placement code. A field rather than a local because the two now run in
        /// separate methods — and, once a box can be laid out across several fragmentainer passes, in
        /// separate passes: the prologue runs only on the pass that first enters the box.
        /// </summary>
        private bool _isForcedBreak { get => _rare is null ? default(bool) : _rare._isForcedBreak; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare._isForcedBreak = value; } }

        /// <summary>
        /// Set externally by <see cref="HtmlContainerInt.ResolveFootnotesForThisAttempt"/> when
        /// css-gcpm-3's <c>footnote-policy: block</c> requires a page break before this box (the
        /// containing block of a footnote call whose note area no longer fits its landing page) - folded
        /// into <see cref="PerformLayoutPrologue"/>'s own forced-break computation exactly like an author
        /// <c>break-before</c> value, so the rest of the forced-break machinery (propagation, margin
        /// truncation, blank-page reservation) treats it identically without any code of its own. Persists
        /// across layout generations the same way <see cref="StyleCarrier.BreakBefore"/> itself does (it is decided
        /// once per footnote-convergence pass, not once per layout generation) - <c>ResolveFootnotesForThisAttempt</c>
        /// owns clearing it before re-deciding each pass, the same way it owns every other piece of
        /// footnote-policy state.
        /// </summary>
        internal bool FootnotePolicyForcedBreakBefore { get => _rare is null ? default(bool) : _rare.FootnotePolicyForcedBreakBefore; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.FootnotePolicyForcedBreakBefore = value; } }

        /// <summary>
        /// Whether the break point before this box carries a forced break value at all, whether or not
        /// <i>this</i> box is the one that takes it. Wider than <see cref="_isForcedBreak"/> by exactly the
        /// §3.1 propagation case: a first in-flow child's own <c>break-before</c> is taken by the container
        /// it begins, so the child does not take one — but the author did declare a break at that point in
        /// the flow, so
        /// <see href="https://www.w3.org/TR/css-break-3/#break-margins">§5.2</see>'s truncation of margins
        /// adjoining an <i>unforced</i> break still must not reach this box's margin.
        /// </summary>
        private bool _adjoinsForcedBreakPoint { get => _rare is null ? default(bool) : _rare._adjoinsForcedBreakPoint; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare._adjoinsForcedBreakPoint = value; } }

        /// <summary>
        /// Whether this box registers a named-page entry, resolved by
        /// <see cref="PerformLayoutPrologue"/> and read by both registration sites.
        /// </summary>
        /// <remarks>
        /// This must be carried rather than re-derived: the early registration mutates
        /// <see cref="HtmlContainerInt.ActivePageName"/>, so a fresh
        /// <c>UsedPageName != ActivePageName</c> comparison would read false for an already-registered
        /// box and silently skip its Y-drift re-sync.
        /// </remarks>
        private bool _shouldRegisterPage { get => _rare is null ? default(bool) : _rare._shouldRegisterPage; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare._shouldRegisterPage = value; } }

        /// <summary>
        /// The side css-break-3 §3.1 requires the page after this box's forced break to fall on, or
        /// <see cref="PageSide.Any"/>. Resolved by <see cref="PerformLayoutPrologue"/> and acted on when
        /// the box is placed, once its preserved top margin is known.
        /// </summary>
        /// <remarks>
        /// Style, not geometry: the side is settled by the two break values at this box's own break point
        /// and by nothing that can move underneath it, which is why it stays latched in the prologue while
        /// the break's <i>target</i> does not (<see cref="ForcedBreakTopFor"/>).
        /// </remarks>
        private PageSide _forcedBreakSide { get => _rare is null ? default(PageSide) : _rare._forcedBreakSide; set { if (_rare is null) { if (EqualityComparer<PageSide>.Default.Equals(value, default(PageSide))) return; _rare = new BoxRareState(); } _rare._forcedBreakSide = value; } }

        /// <summary>
        /// Whether this box's position was set by a forced break (css-break-3 §3.1) — and so, equally,
        /// whether the break before it has already been taken in this layout.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A forced break is a hard positional constraint, not a margin, so such a box anchors what
        /// follows it even when it is otherwise self-collapsing: <see cref="FoldMarginsPrecedingChild"/>'s
        /// walk-back must stop here rather than resolving the next box against an earlier sibling and
        /// undoing the break. The canonical case is an empty <c>&lt;div class="page-break"&gt;</c>
        /// marker, which has nothing in it to collapse but everything to say about where the next
        /// section starts.
        /// </para>
        /// <para>
        /// <b>It is also the latch that stops the break being taken twice.</b> The target is re-derived at
        /// every placement rather than latched once (<see cref="ForcedBreakTopFor"/>), so this is what
        /// tells a second placement of the same box that its break is already spent — and, because
        /// <see cref="PerformLayoutPrologue"/> retracts it, what tells a re-decided break that it is not.
        /// Those two facts are the same fact, which is why there is one field for them rather than two.
        /// </para>
        /// </remarks>
        internal bool PlacedByForcedBreak { get => _rare is null ? default(bool) : _rare.PlacedByForcedBreak; private set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.PlacedByForcedBreak = value; } }

        /// <summary>
        /// For a multi-column container laid out beside a float, the left edge and width its columns were narrowed to
        /// so as to clear it (CSS 2.1 §9.5); null when it was not narrowed. Kept on the box because the pages it
        /// continues onto must use the same extent as the first, and the float is not beside it there.
        /// </summary>
        internal (double Left, double Width)? ColumnsBesideFloats { get => _rare is null ? default((double Left, double Width)?) : _rare.ColumnsBesideFloats; set { if (_rare is null) { if (EqualityComparer<(double Left, double Width)?>.Default.Equals(value, default((double Left, double Width)?))) return; _rare = new BoxRareState(); } _rare.ColumnsBesideFloats = value; } }

        /// <summary>
        /// For a block in the chain a multi-column container resumes its current column in (the container itself and the blocks nested in it
        /// that continue from the column before), the child that column starts at; null otherwise. A float of an earlier column has a
        /// <c>Y</c> measured from that column's own top, so what a later column's <c>clear</c> looks at begins here.
        /// </summary>
        internal CssBox? CurrentColumnFirstChild { get => _rare?.CurrentColumnFirstChild; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.CurrentColumnFirstChild = value; } }

        /// <summary>
        /// The floats an earlier column could not hold that were laid out at the top of the column being filled. They come before the child the
        /// column starts at (<see cref="CurrentColumnFirstChild"/>) but are in this column, so what a <c>clear</c> in it looks at includes them.
        /// </summary>
        internal List<CssBox>? CarriedFloatsInThisColumn { get => _rare?.CarriedFloatsInThisColumn; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.CarriedFloatsInThisColumn = value; } }

        /// <summary>
        /// The floats placed while building the line this box's inline flow discarded at its last break. The resumed
        /// pass places them again, so the fragmentainer the flow stopped in must not claim them.
        /// </summary>
        internal List<CssBox>? FloatsOfTheDiscardedLine { get => _rare is null ? default(List<CssBox>?) : _rare.FloatsOfTheDiscardedLine; set { if (_rare is null) { if (EqualityComparer<List<CssBox>?>.Default.Equals(value, default(List<CssBox>?))) return; _rare = new BoxRareState(); } _rare.FloatsOfTheDiscardedLine = value; } }

        /// <summary>
        /// The floats the flow's last kept line holds when it stopped, kept for the pass that resumes it: a float after that line's
        /// last word has the ordinal of the next word, and would be placed again by a resumed flow that took it for the next line's.
        /// </summary>
        internal List<CssBox>? FloatsKeptAtTheStop { get => _rare is null ? default(List<CssBox>?) : _rare.FloatsKeptAtTheStop; set { if (_rare is null) { if (EqualityComparer<List<CssBox>?>.Default.Equals(value, default(List<CssBox>?))) return; _rare = new BoxRareState(); } _rare.FloatsKeptAtTheStop = value; } }

        /// <summary>
        /// Whether <c>clear</c> moved this box below a float it would otherwise have sat beside (CSS 2.1 §9.5.2
        /// "clearance"), set each time the box is placed. A box with clearance does not collapse through: its
        /// position is a constraint rather than a margin, so what follows it is measured from it. Without this an
        /// empty clearing <c>div</c> (the clearfix) was treated as if it were not there, and the next sibling was
        /// placed against the box before it, beside the float the div had just cleared.
        /// </summary>
        internal bool HasClearance { get => _rare is null ? default(bool) : _rare.HasClearance; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.HasClearance = value; } }

        /// <summary>
        /// Where this box stopped, when it could not finish inside the fragmentainer the current pass is
        /// filling. Read by the parent's child loop, which wraps it in a link of its own and returns in
        /// turn, so the record unwinds to the fragmentation-context root.
        /// </summary>
        internal BreakToken? PendingBreakToken { get; private set; }

        /// <summary>
        /// Takes this box's resumption record, clearing it — how an engine driving fragmentainers of its
        /// own reads back where a column stopped before opening the next one.
        /// </summary>
        /// <remarks>
        /// The ordinary path never needs this: a parent's child loop reads a <i>child's</i> record and
        /// wraps it in a link of its own. A columns engine is reading its own, because it is standing in
        /// for the driver rather than for a parent.
        /// </remarks>
        internal BreakToken? TakePendingBreakToken()
        {
            var token = PendingBreakToken;
            PendingBreakToken = null;
            return token;
        }

        /// <summary>
        /// Records that this box could not finish the fragmentainer it is filling, for an engine that
        /// drives its own and has to hand the remainder back to the page driver.
        /// </summary>
        internal void SetPendingBreakToken(BreakToken? token) => PendingBreakToken = token;

        /// <summary>
        /// Lets this box's prologue run again, for a caller that is about to lay it out from scratch
        /// rather than continue it.
        /// </summary>
        /// <remarks>
        /// The prologue is once-per-box-per-layout and owns <c>RectanglesReset</c> plus word measurement,
        /// so a second real layout of the same box needs it back. Deliberately narrow: it does <b>not</b>
        /// touch the resumption record or the §4.3 latch, which belong to the pass rather than to the box
        /// being re-laid-out. Same reopening the keep-with-next retry performs on itself.
        /// </remarks>
        /// <summary>
        /// Forgets that this box and everything under it has been brought back to the state a pass starts from, so that <see cref="ResetForRefill"/> does it again. A layout that
        /// is resumed part-way (rolls the boxes after the pass it resumes at back to that state) cannot take it that they are still in it: the words of a box that was
        /// left in it, and then given back the positions it had, are no longer awaiting a fragmentainer.
        /// </summary>
        internal void ForgetRefillState()
        {
            _awaitingRefill = false;
            foreach (var child in Boxes)
                child.ForgetRefillState();
        }

        /// <summary>
        /// Puts this box and everything under it back as a box no pass has placed: where it was and how large it was are what a layout that is run again over it reads from the layout
        /// before, and the emitter reads them for the fragmentainers laid out before the pass that reaches it (a box still where it was is in them).
        /// </summary>
        internal void ForgetPlacement()
        {
            _location = default;
            _size = default;
            _touchedGeneration = -1;
            _placedByPass = -1;
            if (LineBoxes.Count > 0) DiscardLineBoxesFrom(0);

            foreach (var child in Boxes)
                child.ForgetPlacement();
        }

        internal void ResetForRefill()
        {
            // A caller that resets a whole remaining child range on every page/retry (PassRewind.RollBackTo)
            // re-asks this for children the page in hand will never reach, over and over, across every later
            // page too - and a box already sitting in exactly the state this method produces, untouched since,
            // has nothing left to redo. Skipping needs no extra bookkeeping to stay correct: _awaitingRefill
            // clears the moment this box's own pass genuinely starts again (BeginBlockPass), which is the
            // only event that could make a repeat of this method do something different (see #573).
            if (_awaitingRefill) return;
            _awaitingRefill = true;

            // The columns engine calls this before the real fill lays the same boxes out again from scratch,
            // which on a resumed pass includes boxes a frozen fragmentainer already holds.
            if (!NeverTouchedThisLayout) NotifyGeometryChanged(OwnGeometryTop(), 0);

            _prologueDone = false;

            AwaitPlacement();

            // This box's whole subtree is about to be laid out from scratch, so every descendant's own
            // layout runs again regardless of its _prologueDone - but a descendant whose own prologue does
            // not re-run (because ResetForRefill was called at this box's level, not its) skips the one
            // line of that prologue that lets a forced break fire twice: PlacedByForcedBreak = false. A
            // break-before below a box a pass re-entry replays is then read as already taken and silently
            // never retaken. A full recursive _prologueDone reset would fix it too, but at the cost of
            // re-measuring every word and re-running every string-set/named-page registration in the whole
            // subtree - clearing only the one-shot latch that guards retaking a forced break is the
            // narrower fix, and safe on its own: _isForcedBreak/_forcedBreakSide/_adjoinsForcedBreakPoint
            // are settled from style alone and do not go stale between passes.
            foreach (var child in Boxes)
            {
                child.AllowDescendantForcedBreaksToBeRetaken();
            }
        }

        /// <summary>
        /// Clears <see cref="PlacedByForcedBreak"/> on this box and every box in its subtree, without
        /// touching anything else the prologue owns.
        /// </summary>
        /// <remarks>
        /// The recursive half of <see cref="ResetForRefill"/> - see its remarks for why this is narrower
        /// than a full prologue reset and why that is safe. <c>internal</c> rather than <c>private</c> so
        /// <see cref="Fragmentation.ItemContentCommit.CommitLayout"/> can call it directly on a flex/grid
        /// item transitioning from measurement to its real, final layout (#395): unlike the columns
        /// engine's own refill (which calls this once per direct child, from the container), an item's
        /// measurement pass can spend the flag on the item box itself, which is the one case
        /// <see cref="ResetForRefill"/> - called on a container, only ever recursing into its own
        /// children - cannot reach.
        /// </remarks>
        internal void AllowDescendantForcedBreaksToBeRetaken()
        {
            PlacedByForcedBreak = false;

            foreach (var child in Boxes)
            {
                child.AllowDescendantForcedBreaksToBeRetaken();
            }
        }

        /// <summary>
        /// Marks every word in this subtree as belonging to the next fragmentainer, so that only the ones
        /// the layout about to run actually places can be claimed by it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A discarded attempt leaves its words where it put them, and the attempt that replaces it need not
        /// reach all of them again — a shorter column stops sooner. Cleared per word by being positioned
        /// (<see cref="CssRect.Top"/>'s setter), so what survives is exactly what this layout did not place:
        /// the same rule §4.1's own discarded line already follows, applied to a discarded fill.
        /// </para>
        /// <para>
        /// The other caller is the flow itself: a word a stopped flow never reached carries no position of
        /// its own either, and the one it carries instead — document Y 0 — lies inside the first slot's own
        /// band. So the block's inline flow says the same thing about itself before it starts, on the pass
        /// that opens it (<c>CssLayoutEngine.CreateLineBoxes</c>).
        /// </para>
        /// </remarks>
        internal void AwaitPlacement()
        {
            foreach (var word in Words)
            {
                word.AwaitsTheNextFragmentainer = true;
            }

            foreach (var childBox in Boxes)
            {
                childBox.AwaitPlacement();
            }
        }

        /// <summary>
        /// Drops the line boxes this box's inline flow produced from <paramref name="firstLine"/> on, for a
        /// fill attempt that is being abandoned and run again.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The narrower half of <see cref="ResetForRefill"/>, and the only thing a <i>resumed</i> box can be
        /// given. Its prologue must not run — <see cref="RectanglesReset"/> would blank the fragment an
        /// earlier fragmentainer already holds — but the lines the abandoned attempt added must still go, or
        /// the retry hands them to <see cref="CssLineBox.AssignRectanglesToBoxes"/> a second time and the
        /// per-line rectangle they already carry throws. <c>CssLayoutEngine.CreateLineBoxes</c> finalizes
        /// from <c>InlineBreakToken.CompletedLineCount</c>, so that is the index to undo from and no new
        /// accounting is needed.
        /// </para>
        /// <para>
        /// The boxes a line assigned rectangles to are exactly its own <see cref="CssLineBox.Rectangles"/>
        /// keys, so the removal reaches every descendant the line reached — including the inline boxes whose
        /// rectangles a resumed flow deliberately does not reset.
        /// </para>
        /// <para>
        /// A word on a discarded line is left where the abandoned attempt put it, so it is marked as
        /// belonging to the next fragmentainer for the same reason §4.1's discarded line's words are: the
        /// position it carries describes nothing. Being positioned again by the retry clears it.
        /// </para>
        /// </remarks>
        internal void DiscardLineBoxesFrom(int firstLine)
        {
            var first = Math.Max(0, firstLine);

            for (var i = LineBoxes.Count - 1; i >= first; i--)
            {
                var line = LineBoxes[i];

                foreach (var hosted in line.Rectangles.Keys)
                {
                    hosted.RemoveRectangle(line);
                }

                foreach (var word in line.Words)
                {
                    word.AwaitsTheNextFragmentainer = true;
                }

                LineBoxes.RemoveAt(i);
            }
        }

        /// <summary>
        /// One <c>widows</c> rewind per box per layout — not per pass. The rewound pass reaches this
        /// epilogue again, and asking a second time either finds the constraint satisfied or finds it
        /// unsatisfiable at a different line count; either way, re-deciding is how a box walks backwards
        /// through the document.
        /// </summary>
        private bool _widowsRewindTaken;

        /// <summary>
        /// Tries to satisfy <see href="https://www.w3.org/TR/css-break-3/#widows-orphans">§5.4</see>'s
        /// <c>widows</c> by keeping fewer lines in the fragment <i>before</i> the break, so the fragment
        /// after it reaches its minimum — the per-line correction the spec asks for, rather than moving the
        /// whole box.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is the one break decision that has to reach <i>backwards</i>. The count of lines after a
        /// break is settled only once the box completes, which is a later pass than the one that placed its
        /// first fragment — so the fragment that has to give lines up has already been laid out and emitted.
        /// The driver re-runs that pass (<c>HtmlContainerInt.RequestWidowsRewind</c>); what this method owns
        /// is deciding whether a budget exists that satisfies both constraints at once.
        /// </para>
        /// <para>
        /// <b>Two fragments only.</b> The budget is a line count for the fragment before the break, so it is
        /// only meaningful when the lines before the break all sit in <i>one</i> fragment — otherwise a
        /// budget below the count an earlier fragment already completed would be asking a fragmentainer that
        /// is not being re-run to give lines up. A box spanning three fragmentainers therefore keeps the
        /// whole-box push, which is what it had before.
        /// </para>
        /// <para>
        /// <b>The budget must satisfy <c>orphans</c> too.</b> Giving up lines to feed <c>widows</c> can only
        /// go as far as leaving <c>orphans</c> lines behind; below that the two constraints cannot both hold
        /// and §4.3's ladder gives one of them up rather than trading one violation for another.
        /// </para>
        /// </remarks>
        private bool TryKeepFewerLinesForWidows(int linesBefore, int widows, int orphans)
        {
            if (_widowsRewindTaken || !OrphansAndWidowsMayMoveABreak
                || HtmlContainer is not { IsFragmenting: true })
            {
                return false;
            }

            // What the fragment before the break may keep so the one after it reaches `widows`.
            var budget = LineBoxes.Count - widows;

            if (budget < 1 || budget < orphans || budget >= linesBefore) return false;

            var firstSlot = HtmlContainer.PageIndexOf(LineBoxes[0].LineTop);

            if (HtmlContainer.PageIndexOf(LineBoxes[linesBefore - 1].LineTop) != firstSlot) return false;

            // The lines given up move into the box's later fragment, so the two pages have to share one
            // measure or they arrive wrapped for the page they left.
            if (!HtmlContainer.MeasureIsSharedBetween(
                    firstSlot, HtmlContainer.PageIndexOf(LineBoxes[^1].LineTop)))
            {
                return false;
            }

            if (!HtmlContainer.RequestWidowsRewind(this, budget)) return false;

            _widowsRewindTaken = true;
            return true;
        }

        /// <summary>
        /// The document Y this box asked to be placed at in a later fragmentainer, when the placement
        /// code decided the break falls <i>before</i> it. Distinct from
        /// <see cref="PendingBreakToken"/> because the box cannot name itself in a token — only its
        /// parent knows its index — so the parent converts this into a break-before link.
        /// </summary>
        internal double? RequestedBreakBeforeTop { get; private set; }

        /// <summary>The pagination slot <see cref="RequestedBreakBeforeTop"/> falls in.</summary>
        internal int RequestedBreakBeforeSlot { get; private set; }

        /// <summary>
        /// Whether the requested break is a forced <i>page</i> break raised while a nested fragmentainer
        /// was being filled, and so is not that fragmentainer's to satisfy
        /// (<see cref="BlockBreakToken.EscapesNestedFragmentainer"/>).
        /// </summary>
        internal bool RequestedBreakEscapesNestedFragmentainer { get => _rare is null ? default(bool) : _rare.RequestedBreakEscapesNestedFragmentainer; private set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.RequestedBreakEscapesNestedFragmentainer = value; } }

        /// <summary>
        /// What an escaping forced break settled on the pass that raised it, waiting for the pass that
        /// actually places this box.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The forced-break arm of <c>ResolveBlockChildOffset</c> runs on the pass that <i>declines</i> to place
        /// the box; the pass that places it takes the resumed-target branch instead, which is not the
        /// branch that asserts either of these. And between the two, a nested engine re-opens this box's
        /// prologue (<see cref="PassRewind.RollBackTo"/>, called from <c>CssLayoutEngineColumns</c>'s own
        /// fill retry), which retracts both so a re-decided break can re-assert them — right for a break
        /// being decided again, wrong for one already decided and travelling in a record.
        /// </para>
        /// <para>
        /// Deliberately <b>not</b> cleared by the prologue, for that reason; cleared per layout in
        /// <see cref="BeginLayoutPass"/> like the other one-shot latches, and consumed on arrival.
        /// </para>
        /// <para>
        /// <b>Not replaceable by re-deriving the escape the way <see cref="ForcedBreakTopFor"/> re-derives
        /// its target</b>, and the per-<i>layout</i> clearing above is why. The record that carries the
        /// escaping break outlives the layout generation it was raised in — the driver re-feeds it to the
        /// box on the reflow layout that follows — but these do not, so a resume in the <i>second</i>
        /// generation deliberately asserts nothing at all. Anything derived afresh from the record or the
        /// box would assert on both, which reserves a page the first generation's own prologue had already
        /// retracted: measured turning
        /// <c>DirectionalBreakInsideMulticol_DegradesToAColumnBreak_KnownBoundary</c> from two pages into
        /// three with the middle one blank. Whether that asymmetry is right is
        /// <see href="https://github.com/jhaygood86/PeachPDF/issues/545">#545</see>'s question, not this
        /// field's.
        /// </para>
        /// </remarks>
        private bool _escapedForcedBreakPending { get => _rare is null ? default(bool) : _rare._escapedForcedBreakPending; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare._escapedForcedBreakPending = value; } }

        /// <summary>
        /// The slot a directional escaping break reserved to land on the side it names, or null when the
        /// break named no side or already landed on one.
        /// </summary>
        private int? _escapedForcedBreakBlankSlot { get => _rare is null ? default(int?) : _rare._escapedForcedBreakBlankSlot; set { if (_rare is null) { if (EqualityComparer<int?>.Default.Equals(value, default(int?))) return; _rare = new BoxRareState(); } _rare._escapedForcedBreakBlankSlot = value; } }

        /// <summary>
        /// How this box resumes on the current pass, or null when it is being laid out from the start.
        /// </summary>
        private BreakToken? _incomingToken;

        /// <summary>
        /// The placement this box was granted when its parent broke before it — the already-computed
        /// target the margin-truncation and keep-with-next paths worked out, which must be used as-is
        /// rather than re-derived (re-deriving it would reach the same "does not fit" conclusion and
        /// break again, forever).
        /// </summary>
        private double? _resumeTopOverride;

        /// <summary>The layout generation a parent stated <see cref="_resumeTopOverride"/> in for a box not yet reached in it, so that the reset on the box's first pass of the generation keeps it.</summary>
        private int _resumeTopOverrideStatedIn = -1;

        /// <summary>
        /// Whether <see cref="PerformLayoutPrologue"/> has already run for this box in the current
        /// layout. It runs once per box per layout, not once per fragmentainer pass.
        /// </summary>
        private bool _prologueDone;

        /// <summary>
        /// The per-page content-right edge (<see cref="HtmlContainerInt.PageContentRightOf"/>) actually in
        /// effect when <see cref="ResolveOwnInlineSize"/> last resolved this box's own width - not a value
        /// re-derived later, because a later re-derivation can no longer see what was true at resolve time.
        /// <see cref="InlineSizeCameFromAnotherPagesMeasure"/> compares a fresh lookup against this stored
        /// value rather than against a second fresh lookup, because this box's own placement
        /// (<see cref="CommitBlockChildOffset"/>) registers its named page - and therefore invalidates the
        /// page-geometry slot its own width was just resolved against - immediately AFTER
        /// <see cref="ResolveOwnInlineSize"/> runs, not before: a box opening a named page is measured
        /// against the *previous* page's geometry, and two fresh lookups taken any time after that
        /// registration agree with each other and hide the staleness completely. <see cref="double.NaN"/>
        /// (via <see cref="double.IsNaN"/>) marks "not yet resolved this layout" / "not resolved via
        /// <see cref="CssLayoutEngine.GetBoxWidth(Canvas, CssBox, double?)"/> at all" (a table/flex/grid box sizes itself through its
        /// own engine instead), for which the guard this field feeds is simply inapplicable.
        /// </summary>
        private double _measureResolvedAgainst { get => _rare is null ? double.NaN : _rare._measureResolvedAgainst; set { if (_rare is null) { if (EqualityComparer<double>.Default.Equals(value, double.NaN)) return; _rare = new BoxRareState(); } _rare._measureResolvedAgainst = value; } }

        /// <summary>
        /// Whether <see cref="ResetForRefill"/> has already brought this box into the state a pass
        /// re-entry needs, with nothing having touched it since - so a second call before the box is
        /// genuinely laid out again would repeat exactly the same work for no new effect.
        /// </summary>
        /// <remarks>
        /// Set by <see cref="ResetForRefill"/> itself and cleared the moment this box's own pass
        /// genuinely starts again (<see cref="BeginBlockPass"/>, guarded the same way
        /// <see cref="_prologueDone"/> is - both flip together because a box's prologue re-running and a
        /// box being "used since its last reset" are the same event). A caller that resets a box already
        /// in this state (e.g. <see cref="Fragmentation.PassRewind.RollBackTo"/> re-resetting a
        /// container's whole remaining child list on every page/retry, most of which the page in hand
        /// never reaches) can skip the whole subtree walk rather than repeat it - see
        /// <see href="https://github.com/jhaygood86/PeachPDF/issues/573">#573</see>.
        /// </remarks>
        private protected bool _awaitingRefill;

        /// <summary>
        /// Where <see cref="PerformLayoutImp"/> is to re-place this box, set when an
        /// <see cref="EarlyBreak"/> is taken by re-laying the box out rather than by moving it.
        /// </summary>
        private double? _earlyBreakRetryTop { get => _rare is null ? default(double?) : _rare._earlyBreakRetryTop; set { if (_rare is null) { if (EqualityComparer<double?>.Default.Equals(value, default(double?))) return; _rare = new BoxRareState(); } _rare._earlyBreakRetryTop = value; } }

        /// <summary>
        /// Where this box's own first in-flow child actually landed, when <see cref="TryRestartAt"/>
        /// relocated it (a same-pass keep-with-next restart) without moving this box's own
        /// <see cref="Location"/> to match — the "phantom gap" <see cref="FitsInFragmentainer"/> reads
        /// through <see cref="EffectiveContentTop"/> instead of <see cref="Location"/>.
        /// </summary>
        /// <remarks>
        /// Null whenever nothing has re-placed this box's first in-flow child this pass, which is the
        /// overwhelmingly common case — <see cref="EffectiveContentTop"/> then falls back to
        /// <see cref="Location"/>'s own <c>Y</c>, exactly as before this field existed. Set only at the
        /// one place a restart can create the gap (<see cref="TryRestartAt"/>) and only when the box it
        /// relocates is <i>this</i> box's own first in-flow child specifically — a later sibling
        /// restarting leaves a real predecessor still sitting where this box's own top says content
        /// begins, so no correction is needed there, and none is applied.
        /// </remarks>
        private double? _firstChildRestartedTop { get => _rare is null ? default(double?) : _rare._firstChildRestartedTop; set { if (_rare is null) { if (EqualityComparer<double?>.Default.Equals(value, default(double?))) return; _rare = new BoxRareState(); } _rare._firstChildRestartedTop = value; } }

        /// <summary>
        /// The restarted float <see cref="TryRestartAt"/> stepped the pass's fragmentainer cursor for, and the
        /// slot the cursor was on before it did, so the cursor can go back once that float is laid out.
        /// </summary>
        /// <remarks>
        /// A float is out of flow: moving it to a later fragmentainer moves nothing that follows it, so the
        /// in-flow siblings after it are still laid out from where they were and must be asked about the
        /// fragmentainer they are in. Left on the float's slot, the cursor answers every line-straddle
        /// question for them against the band of the page the float went to, and a line crossing the foot of
        /// the page they really sit on is never broken.
        /// </remarks>
        private (CssBox Float, int Slot)? _cursorToRestoreAfterFloat { get => _rare is null ? default((CssBox Float, int Slot)?) : _rare._cursorToRestoreAfterFloat; set { if (_rare is null) { if (EqualityComparer<(CssBox Float, int Slot)?>.Default.Equals(value, default((CssBox Float, int Slot)?))) return; _rare = new BoxRareState(); } _rare._cursorToRestoreAfterFloat = value; } }

        /// <summary>
        /// A <c>direction: rtl</c> vertical box's own block-level children, set by
        /// <see cref="LayoutVerticalBlockChildren"/> and consumed - then cleared - by
        /// <see cref="PerformLayoutEpilogue"/>, once this box's own height is truly final.
        /// </summary>
        /// <remarks>
        /// Deferred rather than reflected immediately in <see cref="LayoutVerticalBlockChildren"/>
        /// itself: this box's own <see cref="ClientBottom"/> is not yet final at that point -
        /// <c>min-height</c>/<c>max-height</c> clamping (<see cref="CssLayoutEngine.ApplyHeight"/>) only
        /// runs later, in the epilogue - so reflecting against it early would anchor every child to a
        /// pre-clamp edge, reintroducing issue #778's own symptom whenever a <c>min-height</c>/
        /// <c>max-height</c> box's real final bottom differs from its own content-driven or explicit-
        /// <c>height</c> extent.
        /// </remarks>
        private List<CssBox>? _pendingCrossAxisRtlReflection { get => _rare is null ? default(List<CssBox>?) : _rare._pendingCrossAxisRtlReflection; set { if (_rare is null) { if (EqualityComparer<List<CssBox>?>.Default.Equals(value, default(List<CssBox>?))) return; _rare = new BoxRareState(); } _rare._pendingCrossAxisRtlReflection = value; } }

        /// <summary>
        /// The floats <see cref="LayoutVerticalBlockChildren"/> pinned to this box's physical bottom edge (the
        /// line-right side), each with how far from that edge it sits. The bottom edge is only final once
        /// <see cref="CssLayoutEngine.ApplyHeight"/> has run in the epilogue, so they are moved there.
        /// </summary>
        private List<(CssBox Box, double InlineFromBottom)>? _pendingBottomFloats { get => _rare is null ? default(List<(CssBox Box, double InlineFromBottom)>?) : _rare._pendingBottomFloats; set { if (_rare is null) { if (EqualityComparer<List<(CssBox Box, double InlineFromBottom)>?>.Default.Equals(value, default(List<(CssBox Box, double InlineFromBottom)>?))) return; _rare = new BoxRareState(); } _rare._pendingBottomFloats = value; } }

        /// <summary>Hands <see cref="PerformLayoutEpilogue"/> the floats a vertical inline flow pinned to the bottom edge.</summary>
        internal void SetPendingBottomFloats(List<(CssBox Box, double InlineFromBottom)>? floats) =>
            _pendingBottomFloats = floats is { Count: > 0 } ? floats : null;

        /// <summary>Forgets where an earlier layout placed this box as a vertical-mode float.</summary>
        internal void ResetVerticalFloatOccupancy() => VerticalFloatOccupancy = null;

        /// <summary>
        /// Set on a float that a vertical writing-mode block placed (<see cref="LayoutVerticalBlockChildren"/>):
        /// how far along the inline axis it reaches, and from which edge of the box that placed it.
        /// </summary>
        internal VerticalFloatReach? VerticalFloatOccupancy { get => _rare is null ? default(VerticalFloatReach?) : _rare.VerticalFloatOccupancy; private set { if (_rare is null) { if (EqualityComparer<VerticalFloatReach?>.Default.Equals(value, default(VerticalFloatReach?))) return; _rare = new BoxRareState(); } _rare.VerticalFloatOccupancy = value; } }

        /// <summary>
        /// What a vertical-mode float takes of the inline axis, in terms of the box that placed it: whether it is
        /// pinned to the physical bottom (line-right) rather than the top (line-left), the range it covers measured
        /// from that edge (<c>From</c> to <c>To</c>, the floats ahead of it on the same side included), and where
        /// the placing box's own top and - when its height is definite - bottom edges were.
        /// </summary>
        /// <remarks>
        /// The placer's edges travel with it because a box that reads this is not always the placer: a paragraph
        /// beside a float has its own, different edges, and an offset measured from the wrapper's bottom edge is
        /// not one from the paragraph's. The placer's bottom edge is unknown while its height is auto - it is
        /// only final once <see cref="CssLayoutEngine.ApplyHeight"/> has run - and a reader then takes the two
        /// edges to coincide.
        /// </remarks>
        internal readonly record struct VerticalFloatReach(
            bool AtBottom, double From, double To, double ContainerTop, double? ContainerBottom)
        {
            /// <summary>
            /// Folds this float's reach into the room a box whose inline extent runs from <paramref name="readerTop"/>
            /// to <paramref name="readerBottom"/> has to give up at each end.
            /// </summary>
            internal void GrowInsets(double readerTop, double readerBottom, ref double top, ref double bottom)
            {
                if (AtBottom)
                {
                    bottom = Math.Max(bottom, ContainerBottom is { } containerBottom
                        ? readerBottom - (containerBottom - To)
                        : To);
                }
                else
                {
                    top = Math.Max(top, ContainerTop + To - readerTop);
                }
            }
        }

        /// <summary>
        /// Set by <see cref="CssLayoutEngine.CreateVerticalLineBoxes"/> when this box is a <c>direction: rtl</c>
        /// vertical-writing-mode box with inline-only content, whose own text-align/bidi finalize pass had to
        /// be deferred to <see cref="PerformLayoutEpilogue"/> rather than run immediately - see that method's
        /// own remarks for why. Set regardless of whether this box's own <c>height</c> is auto or an explicit
        /// length: <c>min-height</c>/<c>max-height</c> clamping applies to both.
        /// </summary>
        /// <remarks>
        /// Unlike <see cref="_pendingCrossAxisRtlReflection"/> (issue #778's own precedent for this box's
        /// block-level children), a plain flag is enough here: <see cref="PerformLayoutEpilogue"/> runs on
        /// this very box, so its own now-final Client edges/LineBoxes/WritingMode/Direction are all already
        /// live instance state at consumption time - nothing needs to be captured ahead of time the way
        /// "which children to reflect" does for the block-children case.
        /// </remarks>
        internal bool _pendingVerticalInlineFinalize { get => _rare is null ? default(bool) : _rare._pendingVerticalInlineFinalize; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare._pendingVerticalInlineFinalize = value; } }

        /// <summary>
        /// Whether this box has already taken an <see cref="EarlyBreak"/> on this fragmentainer pass.
        /// </summary>
        /// <remarks>
        /// Not a re-entrancy guard — a latch. The relocated box's own epilogue runs again and asks the
        /// same question again, and an unsatisfiable <c>avoid</c> is <i>relaxed</i> rather than skipped
        /// (§5.3), so the arm answers "still does not fit, move it" every time. One correction per box
        /// per pass is also what [§4.3](https://www.w3.org/TR/css-break-3/#possible-breaks) sanctions:
        /// a bounded reconsideration, not an open-ended search.
        /// </remarks>
        private bool _earlyBreakTaken;

        /// <summary>
        /// Set when this box's <c>break-inside: avoid</c> was found unsatisfiable (it fits no fragmentainer) and relaxed by laying
        /// the box out again at the top of the next one. Unlike <see cref="_earlyBreakTaken"/> it lasts for the layout generation,
        /// because the box completes on a later pass than the one that relaxed it, and that pass's epilogue would otherwise ask
        /// the same question of the same geometry and move it again.
        /// </summary>
        private bool _avoidRelaxed { get => _rare is null ? default(bool) : _rare._avoidRelaxed; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare._avoidRelaxed = value; } }

        /// <summary>
        /// Whether the break before this box has already been moved once for <c>orphans</c> in this layout.
        /// </summary>
        /// <remarks>
        /// Per <i>layout</i>, not per fragmentainer pass, and that is the point: the decision is taken by the
        /// parent's child loop, which runs again on every pass, and moving the box forward can perfectly well
        /// leave it in the same position relative to the next boundary — most easily when the keep-with-next
        /// run travels with it, since the box then lands the same distance below the fragmentainer top it did
        /// before. Repeated, that walks the box down the document one pass per page, and the driver's own cap
        /// is 100,000 passes (#332 measured exactly this shape). One correction, then the box takes whatever
        /// geometry gives it — which is <see cref="Fragmentation.BreakRelaxation"/>'s fourth tier.
        /// </remarks>
        private bool _orphansBreakTaken;

        /// <summary>
        /// A break decision a child discovered that falls before one of <i>this</i> box's earlier
        /// children — the keep-with-next run pull, which is the one correction a box cannot carry out
        /// for itself.
        /// </summary>
        /// <remarks>
        /// Read by <see cref="LayoutBlockChildren"/>, which is the only thing that can act on it, and
        /// deliberately separate from <see cref="PendingBreakToken"/>/<see cref="RequestedBreakBeforeTop"/>:
        /// those unwind to the driver and end the fragmentainer, while this is resolved inside the pass
        /// that raised it and never leaves the parent.
        /// </remarks>
        private EarlyBreak? _requestedChildRestart;

        /// <summary>
        /// Whether this box is currently inside <see cref="LayoutBlockChildren"/>, and so can act on a
        /// <see cref="_requestedChildRestart"/> raised by the child it is laying out.
        /// </summary>
        /// <remarks>
        /// Asked rather than assumed, because plenty of callers run a box's layout without being in a
        /// position to re-run its siblings — <see cref="LayoutOutOfFlowChildren"/>, the <c>::marker</c>
        /// call in the epilogue, and every layout engine. A request none of them would collect has to
        /// degrade to the translation instead of being silently dropped.
        /// </remarks>
        private bool _canRestartChildLoop;

        /// <summary>
        /// The <see cref="HtmlContainerInt.LayoutGeneration"/> this box last laid out in. Resumption
        /// state left behind by an earlier layout — the unrestricted-width double layout, the
        /// per-page-width reflow loop, <c>ShrinkToFit</c>'s re-layout — is recognised as stale by this
        /// and discarded, rather than being resumed into.
        /// </summary>
        private int _layoutGeneration;

        /// <summary>
        /// The pagination slot <see cref="Fragmentation.FragmentEmitter"/> last observed this box's whole
        /// subtree produce <i>nothing</i> in, or -1. Meaningless unless
        /// <see cref="_emittedNothingGeneration"/> is the current layout generation.
        /// </summary>
        private int _emittedNothingAtSlot = -1;

        /// <inheritdoc cref="_emittedNothingAtSlot"/>
        private int _emittedNothingGeneration = -1;

        /// <summary>
        /// How many reopening events (<c>FragmentEmitter.InvalidateFrom</c>) had been recorded, against
        /// <see cref="_emittedNothingScopeOwner"/>'s own <see cref="Fragmentation.InvalidationHistory"/>,
        /// when this observation was made — checked at read time so only a reopening that could actually
        /// have affected this box's own recorded slot retires the observation, rather than every
        /// reopening anywhere in the document retiring every box's.
        /// </summary>
        private int _emittedNothingRecordedAt = -1;

        /// <summary>
        /// The box whose <see cref="Fragmentation.InvalidationHistory"/> was current when this
        /// observation was made — <c>FragmentEmitter</c> keeps one history per top-level section rather
        /// than one for the whole document, since a reopening anywhere only ever needs to retire marks on
        /// its own ancestor chain (every box a relocation actually affects fires its own reposition, which
        /// discards its own and its ancestors' marks immediately — see <see cref="DiscardEmittedNothing"/>).
        /// Re-checked against the box's <i>current</i> scope at read time rather than trusted blindly: a
        /// box reparented since this was recorded (e.g. a <c>position: running()</c> box) is treated as
        /// unsafe rather than validated against the wrong scope's history.
        /// </summary>
        private CssBox? _emittedNothingScopeOwner;

        /// <summary>
        /// Records that this box's subtree contributed nothing to pagination slot
        /// <paramref name="slotIndex"/> — so the emitter may skip descending into it while filling later
        /// slots, until something clears the record again.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is an <i>observation</i>, never a prediction: it is written only after the emitter has
        /// walked the whole subtree and found no rectangle, no word, no child fragment and no
        /// continuation shell, and only for a box that has already produced a fragment somewhere (so it
        /// is behind the layout frontier, not merely unreached). Both halves matter — see
        /// <c>FragmentEmitter.BuildDraft</c> for why the unreached case cannot be concluded from the
        /// same evidence.
        /// </para>
        /// <para>
        /// Deliberately not derived from <see cref="Location"/>/<see cref="ActualBottom"/>: several
        /// layout engines rewrite a box's extent well after its own layout pass has finished, and the
        /// multi-column engine keeps each column's geometry in a separate snapshot, so a box's live
        /// fields do not describe every fragment it has.
        /// </para>
        /// </remarks>
        internal void RecordEmittedNothingAt(int slotIndex, CssBox scopeOwner, int invalidationCountNow)
        {
            _emittedNothingAtSlot = slotIndex;
            _emittedNothingGeneration = HtmlContainer?.LayoutGeneration ?? 0;
            _emittedNothingScopeOwner = scopeOwner;
            _emittedNothingRecordedAt = invalidationCountNow;
        }

        /// <summary>
        /// Whether this box was observed to emit nothing at a slot at or before
        /// <paramref name="slotIndex"/>, and nothing has invalidated that observation since.
        /// </summary>
        internal bool EmittedNothingAtOrBefore(int slotIndex, CssBox scopeOwner, Fragmentation.InvalidationHistory history) =>
            _emittedNothingGeneration == (HtmlContainer?.LayoutGeneration ?? 0)
            && _emittedNothingAtSlot >= 0
            && slotIndex >= _emittedNothingAtSlot
            && ReferenceEquals(_emittedNothingScopeOwner, scopeOwner)
            && history.StillSafe(_emittedNothingRecordedAt, _emittedNothingAtSlot);

        /// <summary>
        /// Discards this box's <see cref="RecordEmittedNothingAt"/> observation and every ancestor's,
        /// because something has just given it, or may have given it, content it did not have when the
        /// observation was made.
        /// </summary>
        /// <remarks>
        /// Walks up <see cref="ParentBox"/> and stops at the first ancestor that holds no observation:
        /// an ancestor is only ever marked when its whole subtree was empty, so once one is clear
        /// everything above it is clear too. That makes this O(1) amortized on the hot paths that call
        /// it — during a layout pass almost every box is already clear.
        /// </remarks>
        internal void DiscardEmittedNothing()
        {
            var generation = HtmlContainer?.LayoutGeneration ?? 0;

            for (var box = this; box is not null; box = box.ParentBox)
            {
                var wasClear = box._emittedNothingGeneration == -1 && box._touchedGeneration == generation;

                box._emittedNothingGeneration = -1;
                box._emittedNothingAtSlot = -1;
                box._emittedNothingScopeOwner = null;

                // A box only ever advances past a child via LiveChildStartFor once that child itself earned
                // an "emitted nothing" mark (see the accessor's own remarks), so a write that reaches this
                // box on the way up from a rewritten descendant means whatever prefix of ITS OWN children
                // this box's own cursor advanced past may itself be stale - discarded here for the same
                // reason and on the same walk as the mark above, rather than left for a stale index to be
                // read back later.
                box._liveChildStartIndex = 0;
                box._liveChildStartGeneration = -1;
                box._liveChildStartSlot = -1;

                // Every caller of this is a write that gives a box content or moves it, so it is also
                // the signal layout has REACHED this box at all - which is what separates a subtree
                // that is finished from one that has not started. Recorded on the same walk because the
                // two questions have exactly the same answer set.
                box._touchedGeneration = generation;

                // Nothing above an already-clear, already-touched box can need either update: both are
                // only ever set walking up from below, so one clear ancestor means all of them are.
                if (wasClear) break;
            }
        }

        /// <summary>
        /// How many of this box's leading <see cref="Boxes"/>, in order, <see cref="_liveChildStartGeneration"/>
        /// last found were each already marked <see cref="EmittedNothingAtOrBefore"/> - a cache
        /// <see cref="Fragmentation.FragmentEmitter.ChildrenOf"/> uses so a container's ordinary (uncaptured)
        /// child walk can start past a prefix already known to hold nothing further, rather than
        /// re-checking every one of them again on every later slot.
        /// </summary>
        /// <remarks>
        /// <see cref="Fragmentation.FragmentEmitter.ChildrenOf"/> must neither read nor advance this while
        /// its own <c>_forcingUnprunedReferenceWalk</c> is live: that walk exists specifically to see every
        /// child regardless of any mark - <c>BuildDraft</c>'s own pruning check is gated on that exact same
        /// flag - and this cursor is derived from the same marks, so trusting or updating it there would
        /// make the "unpruned" reference walk quietly pruned too. That defeats the one thing the flag
        /// exists for: with both the real and "reference" walks sharing this cursor, the
        /// <c>PEACHPDF_VERIFY_FRAGMENT_PRUNING</c> parity oracle can never disagree with itself over a bug
        /// in this cursor, however wrong it is. Found exactly that way: a first version skipped this guard
        /// and silently dropped real content in two multi-column integration tests, with no
        /// <c>PruningDiverged</c> exception at all, because both walks were equally wrong.
        /// </remarks>
        private int _liveChildStartIndex;

        /// <inheritdoc cref="_liveChildStartIndex"/>
        private int _liveChildStartGeneration = -1;

        /// <summary>
        /// The slot <see cref="_liveChildStartIndex"/> was derived at. The prefix it names was confirmed
        /// <see cref="EmittedNothingAtOrBefore"/> <i>that slot</i>, which is a claim about that slot and
        /// every later one — never about an earlier one, where the same children may hold real content.
        /// </summary>
        private int _liveChildStartSlot = -1;

        /// <summary>
        /// <see cref="_liveChildStartIndex"/> where it can be trusted for <paramref name="slot"/>, else
        /// <c>0</c>.
        /// </summary>
        /// <remarks>
        /// Two things make it untrustworthy. A stale index from an earlier generation names nothing
        /// meaningful in <see cref="Boxes"/> as it stands now. And an index derived at a <i>later</i> slot
        /// answers a different question than the one being asked: the prefix it names was confirmed
        /// "nothing at or after that slot", which says nothing about a slot before it — where those same
        /// children may hold the content this walk is looking for. Emitting an earlier slot again is not
        /// hypothetical; <see cref="Fragmentation.FragmentEmitter.CatchUpStaleSlotsBehind"/> exists to do
        /// exactly that.
        /// </remarks>
        /// <param name="slot">the slot the walk asking for this is building</param>
        internal int LiveChildStartFor(int slot) =>
            _liveChildStartGeneration == (HtmlContainer?.LayoutGeneration ?? 0) && slot >= _liveChildStartSlot
                ? _liveChildStartIndex
                : 0;

        /// <summary>
        /// Records that <see cref="Boxes"/><c>[0, </c><paramref name="index"/><c>)</c> were each individually
        /// confirmed <see cref="EmittedNothingAtOrBefore"/> <paramref name="slot"/>, as of the current
        /// layout generation.
        /// </summary>
        /// <remarks>
        /// Safe to trust on a later call precisely because <see cref="DiscardEmittedNothing"/> resets this
        /// alongside the mark it is derived from: a child in the confirmed prefix can only stop being
        /// "nothing further" by being written to again, and every such write walks up through that child
        /// into this box (the child cannot lose a mark <see cref="DiscardEmittedNothing"/> never reaches),
        /// clearing this the same way. A structural change to <see cref="Boxes"/> itself - inserting a
        /// child back at a specific index rather than appending - only ever happens as part of laying this
        /// box out again, which is itself a write to this box and so passes through the same reset before
        /// any later reader could see a stale index.
        /// </remarks>
        internal void RecordLiveChildStart(int index, int slot)
        {
            _liveChildStartIndex = index;
            _liveChildStartGeneration = HtmlContainer?.LayoutGeneration ?? 0;
            _liveChildStartSlot = slot;
        }

        /// <summary>
        /// The layout generation in which anything wrote to this box's geometry — see
        /// <see cref="DiscardEmittedNothing"/>, which is every such write's common path.
        /// </summary>
        private int _touchedGeneration = -1;

        /// <summary>
        /// The layout generation in which this box's whole subtree was explicitly rejected before
        /// placement and therefore must not be considered by fragment emission. Currently written by
        /// atomic inline-block wrapping when <c>line-clamp</c> stops before the box: intrinsic measurement
        /// has already touched the subtree, and border/padding alone give the unplaced box non-zero bounds
        /// at the origin, so neither touched-state nor geometry can distinguish it from placed content.
        /// </summary>
        private int _fragmentEmissionSuppressedGeneration = -1;

        internal bool FragmentEmissionSuppressedForCurrentLayout =>
            _fragmentEmissionSuppressedGeneration == (HtmlContainer?.LayoutGeneration ?? 0);

        internal void SuppressFragmentEmissionForCurrentLayout() =>
            _fragmentEmissionSuppressedGeneration = HtmlContainer?.LayoutGeneration ?? 0;

        internal void AllowFragmentEmissionForCurrentLayout() =>
            _fragmentEmissionSuppressedGeneration = -1;

        /// <summary>
        /// Whether layout has not yet reached this box at all in the current generation, so it holds no
        /// positioned content and cannot appear in <i>any</i> fragmentainer yet.
        /// </summary>
        /// <remarks>
        /// This is what lets the emitter skip the whole second half of a long document — the chapters
        /// layout has not started — rather than only the finished half behind it. It is sound in the one
        /// place the "observed empty" record is not: a box may be empty at a slot either because its
        /// content is behind us or because it is still ahead, and within one <c>EmitPass</c> range the
        /// emitter freezes slots the pass has <i>already</i> flowed content into, so emptiness alone
        /// cannot tell those apart. Never having been written to can: the first write that positions
        /// anything here discards the record, and that write necessarily happens before the pass which
        /// places it ends, hence before the slot that needs it is frozen.
        /// </remarks>
        internal bool NeverTouchedThisLayout => _touchedGeneration != (HtmlContainer?.LayoutGeneration ?? 0);

        /// <summary>
        /// <see cref="DiscardEmittedNothing"/> for this box, every ancestor, and every descendant — for a
        /// change that moves where a whole subtree <i>draws</i> without writing to any box in it (a
        /// fragment displacement, or a captured-geometry translation).
        /// </summary>
        internal void DiscardEmittedNothingIncludingDescendants()
        {
            DiscardEmittedNothing();

            foreach (var child in Boxes)
            {
                child.DiscardEmittedNothingIncludingDescendants();
            }
        }

        #region Private Methods

        /// <summary>
        /// Measures the bounds of box and children, recursively.<br/>
        /// Performs layout of the DOM structure creating lines by set bounds restrictions.<br/>
        /// </summary>
        /// <param name="g">Device context to use</param>
        /// <summary>
        /// Lays out this box's out-of-flow (absolutely/fixed-positioned) direct children. The flex and table
        /// layout engines only place in-flow items and deliberately skip out-of-flow children (CSS Flexbox 1
        /// §4 / CSS2.1 §9.7: an absolutely-positioned child of a flex/table container does not participate in
        /// flex/table layout), so — unlike the generic block-children loop, which lays out every child — those
        /// children would otherwise never get a <see cref="PerformLayout"/> call. Running it here, after the
        /// engine has sized this container, lets each such child resolve its own <c>width</c>/<c>height</c>
        /// (e.g. <c>width: 100%</c>) and <c>left</c>/<c>top</c> against this now-sized containing block, exactly
        /// as the block path already does. Recurses naturally: each child's own <see cref="PerformLayoutImp"/>
        /// runs this again for its out-of-flow descendants.
        /// </summary>
        private async ValueTask LayoutOutOfFlowChildren(Canvas g)
        {
            foreach (var childBox in Boxes)
            {
                if (childBox.IsOutOfFlow && childBox.DerivedStyle.ActualDisplay != Keywords.None)
                {
                    await LayoutBlockChild(g, childBox);
                }
            }
        }

        /// <summary>
        /// One layout pass of this box, as <paramref name="frame"/> drives it — the seam a box kind that
        /// replaces the generic block pass overrides.
        /// </summary>
        /// <param name="g">the device context</param>
        /// <param name="frame">
        /// the frame driving this pass, which is this box's parent (or the box itself, for the root, which
        /// has no frame above it to stand in for it). Handed <i>down</i> rather than looked up, because the
        /// caller is what decides whether this box is a block-flow child at all — see
        /// <see cref="LayoutBlockChild"/>.
        /// </param>
        /// <param name="framePlacesChild">whether <paramref name="frame"/> assigns this box a position</param>
        /// <remarks>
        /// The base implementation is the generic block pass, driven in phases by the frame
        /// (<see cref="DriveBlockChildPass"/>). Two box kinds override it with a pass of their own — an outside
        /// <c>::marker</c> (positioned beside its item rather than in any flow) and a repeated row group's
        /// proxy (its content was laid out elsewhere and is only translated here) — neither of which has a
        /// prologue, a placement and a content phase that could be separated. Everything else, a horizontal
        /// rule included, goes through the generic pass.
        /// </remarks>
        protected virtual ValueTask PerformLayoutImp(Canvas g, CssBox frame, bool framePlacesChild) =>
            frame.DriveBlockChildPass(g, this, framePlacesChild);

        /// <summary>
        /// Lays out one of this frame's block-level children: this frame decides where the child goes, has
        /// the child resolve its inline size against that, commits the offset, and only then hands the
        /// child its own content to lay out.
        /// </summary>
        /// <param name="g">the device context</param>
        /// <param name="child">the child to place and lay out</param>
        /// <param name="framePlacesChild">
        /// whether this frame assigns the child's position at all. False for a child a layout engine has
        /// already placed (<c>ItemContentCommit</c>'s commit pass): every earlier item layout in such an
        /// engine is a <i>measurement</i>, moved into place by translation afterwards, so it is harmless
        /// for this frame's block-flow arithmetic to run during those — but the commit pass is the item's
        /// real, final content layout, with nothing after it to correct a wrong position back. Nor is the
        /// child's own inline size safe to resolve again there: its <c>Words.Count &gt; 0</c> branch
        /// measures the leftover words of the layout this call is about to replace rather than the pinned
        /// <c>Width</c> the engine set, and for an inline-content box the two can disagree, corrupting the
        /// very re-wrap that pass exists to get right.
        /// </param>
        /// <remarks>
        /// <b>This is where a block-level box's layout is entered</b>: at the frame, not at the box. The
        /// frame's own child loop calls this for each child it owns, and every other caller reaches it
        /// through <see cref="PerformLayout"/>, which names the frame on the box's behalf. Error handling
        /// is <see cref="PerformLayout"/>'s, so a loop that drives its children through here reports a
        /// layout failure exactly as one calling <see cref="PerformLayout"/> on each of them did.
        /// </remarks>
        internal async ValueTask LayoutBlockChild(Canvas g, CssBox child, bool framePlacesChild = true)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            // Left for the inline flow that owns its positioned-inline containing block when that flow is
            // still mid-walk (issue #1304); it is laid out again from there, once the flow's lines are final.
            if (framePlacesChild && child.IsAbsolutelyPositioned && CssLayoutEngine.TryDeferToEnclosingInlineFlow(child))
            {
                return;
            }

            if (child.IsPageFloated && child.HtmlContainer is { CurrentFragmentainer: { HasOwnBand: true } } columnContainer)
            {
                await LayoutPageFloatInColumn(g, child, columnContainer, framePlacesChild);
                return;
            }

            try
            {
                // A float and an absolutely positioned box take no part in placing the in-flow boxes around them
                // (CSS 2.1 �9.3.1), so a break inside one must not end its parent's pass: the boxes after it would
                // be placed back on a page that pass had already left. Each runs as its own fragmentainer pass and
                // is resumed page by page, the way a browser fragments an out-of-flow box. A float starts in the
                // slot being filled; an absolutely positioned box in the slot its offsets place it in, usually an
                // earlier one, which the emitter re-opens to draw it (InvalidateEmittedFragmentainersReceiving).
                // An absolutely positioned box's containing block is the multi-column container, never one of its columns
                // (css-multicol-1 §2), so it breaks against the page grid wherever it is laid out from. A float stays in its column.
                if (child.HtmlContainer is { CurrentFragmentainer: { IsFragmenting: true } currentContext } floatContainer
                    && (child.Position.Value is PositionMode.Absolute || (child.IsFloated && !currentContext.HasOwnBand)))
                {
                    var previous = floatContainer.CurrentFragmentainer;
                    var slot = child.IsFloated
                        ? previous.SlotIndex
                        : Math.Max(floatContainer.SlotStartingAt(Math.Max(AbsoluteTopBeforePlacement(child), 0)), 0);
                    HashSet<BreakToken> entered = [];
                    BreakToken? lastToken = null;
                    var stalledPasses = 0;
                    child.FragmentedAcrossFloatPasses = false;
                    try
                    {
                        while (true)
                        {
                            floatContainer.EnterNestedFragmentainer(floatContainer.CreateIndependentPageFragmentainer(child, slot, previous));
                            await child.PerformLayoutImp(g, this, framePlacesChild);
                            if (child.PendingBreakToken is not { } next) break;
                            child.ResumeAt(next, null);
                            child.FragmentedAcrossFloatPasses = child.IsFloated;
                            // Passes that resume at the same point in a different fragmentainer make no progress (the
                            // slot is part of the token, so exact equality never sees them): the driver's own guard.
                            stalledPasses = lastToken is not null && HtmlContainerInt.IsSameProgress(lastToken, next) ? stalledPasses + 1 : 0;
                            lastToken = next;
                            if (!entered.Add(next) || entered.Count >= 1000 || stalledPasses >= HtmlContainerInt.MaxStalledPasses)
                            {
                                floatContainer.DetachFragmentainer();
                                await child.PerformLayoutImp(g, this, framePlacesChild);
                                break;
                            }
                            slot = next.ResumeSlotIndex;
                        }
                    }
                    finally
                    {
                        floatContainer.RestoreFragmentainer(previous);
                    }
                }
                else if (framePlacesChild && !child.IsOutOfFlow && child.HtmlContainer is { CurrentFragmentainer: { IsFragmenting: true } } cappedContainer
                    // Asked first: predicting the top looks for the child among its siblings, which a table of tens of thousands of rows would pay for every row.
                    && Fragmentation.CappedScrollContainer.IsInside(this)
                    && Fragmentation.CappedScrollContainer.IsPastCap(this, PredictedTopOf(child)))
                {
                    // Past a capped scroll container's cap: clipped away or overflowing, so laid out as one
                    // continuous run, the way monolithic content is.
                    var detached = cappedContainer.DetachFragmentainer();
                    var previousSuppress = cappedContainer.SuppressWordPageBreaks;
                    cappedContainer.SuppressWordPageBreaks = true;

                    try
                    {
                        await child.PerformLayoutImp(g, this, framePlacesChild);
                    }
                    finally
                    {
                        cappedContainer.RestoreFragmentainer(detached);
                        cappedContainer.SuppressWordPageBreaks = previousSuppress;
                    }
                }
                else
                {
                    await child.PerformLayoutImp(g, this, framePlacesChild);
                }
            }
            catch (Exception ex) when (HtmlContainerInt.IsWrappableFailure(ex))
            {
                if (child.HtmlContainer is { } container)
                    throw container.RenderError(HtmlRenderErrorType.Layout, "Exception in box layout", ex);
            }
        }

        /// <summary>
        /// Where an in-flow <paramref name="child"/> will start, before the frame places it: the bottom of the
        /// sibling above it, or this box's content top.
        /// </summary>
        private double PredictedTopOf(CssBox child)
        {
            var index = Boxes.IndexOf(child);

            for (var i = index - 1; i >= 0; i--)
            {
                if (!Boxes[i].IsOutOfFlow && Boxes[i].DerivedStyle.ActualDisplay != Keywords.None) return Boxes[i].StaticBottom;
            }

            return ClientTop;
        }

        /// <summary>
        /// Where an absolutely positioned <paramref name="child"/>'s top edge will be placed, before the frame
        /// places it: its containing block's edge plus its margin and <c>top</c> offset, as
        /// <c>ResolveBlockChildOffset</c> computes it. The fragmentainer slot that contains it is the one the box's
        /// own layout passes start in.
        /// </summary>
        private static double AbsoluteTopBeforePlacement(CssBox child)
        {
            var ancestor = DomUtils.GetNearestPositionedAncestor(child);
            var inlineContainingBlock = DomUtils.InlineContainingBlockOf(ancestor);
            var containingBlockTop = inlineContainingBlock?.Top ?? ancestor.Location.Y + ancestor.ActualBorderTopWidth;

            return containingBlockTop + child.ActualMarginTop
                   + ResolveOffsetOrZero(child.Top, inlineContainingBlock?.Height ?? ancestor.ActualHeight, child);
        }

        /// <summary>
        /// Lays a page float inside a column out unbroken. It sits in the strip its own reservation holds back
        /// from the column's flow, so measured against the column's band its words would all straddle it and
        /// break into the next column, taking the flow with them. Which column it is in is recorded first: a
        /// detached fragmentainer no longer says.
        /// </summary>
        private async ValueTask LayoutPageFloatInColumn(Canvas g, CssBox child, HtmlContainerInt container, bool framePlacesChild)
        {
            container.NotePageFloatColumn(child);

            var detached = container.DetachFragmentainer();
            var previousSuppress = container.SuppressWordPageBreaks;
            container.SuppressWordPageBreaks = true;

            try
            {
                await child.PerformLayoutImp(g, this, framePlacesChild);
            }
            catch (Exception ex) when (HtmlContainerInt.IsWrappableFailure(ex))
            {
                throw container.RenderError(HtmlRenderErrorType.Layout, "Exception in box layout", ex);
            }
            finally
            {
                container.RestoreFragmentainer(detached);
                container.SuppressWordPageBreaks = previousSuppress;
            }
        }

        /// <summary>
        /// Drives one layout pass of <paramref name="child"/> from this frame, in the three phases the
        /// pass is made of: the child opens it, this frame places the child, and the child then lays its
        /// own content out inside the position it was given.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The phases are in this order because each needs the one before it. Placement reads what the
        /// child's prologue settles — whether a forced break falls before it, which side that break names,
        /// the used page name the commit registers — and the child's inline size is resolved from the page
        /// the offset lands on, so the words the prologue measures have to exist by then
        /// (<see cref="PlaceAndSizeBlockChild"/>). Content comes last because everything laid out inside
        /// the child reads the width and origin the first two phases settled.
        /// </para>
        /// <para>
        /// A frame that declines to place the child at all — §5.2 concluding the break falls before it —
        /// skips the content phase entirely, which is what makes a break before a box produce no fragment
        /// in the fragmentainer it is leaving.
        /// </para>
        /// </remarks>
        private async ValueTask DriveBlockChildPass(Canvas g, CssBox child, bool framePlacesChild)
        {
#if DEBUG
            if (EngineTrace.Enabled) Console.WriteLine($"layout start: {child}");
#endif

            var resume = await child.BeginBlockPass(g);

            // Bounded by _earlyBreakTaken: the epilogue may conclude, once, that this box has to start
            // somewhere else, and the only honest way to act on that is to lay it out again there.
            while (true)
            {
                var placed = true;

                if (child.PlacesItselfAsBlockBox && framePlacesChild)
                {
                    if (resume is null)
                    {
                        placed = await PlaceAndSizeBlockChild(g, child);
                    }
                    else
                    {
                        child.ResumeInTheNextFragmentainer();
                    }
                }

                if (await child.LayoutPassContents(g, resume, placed) is not { } retryTop) return;

                // The same one-shot channel a break-before uses, for the same reason: the target has
                // already been worked out and must not be re-derived here.
                child._resumeTopOverride = retryTop;

                // The retry below lays child's own children out again from the start, exactly as a
                // fresh pass would - so they need the same rollback every other from-the-start pass
                // re-entry performs first (PassRewind's own remarks). Without it a child already laid
                // out once this generation (its _prologueDone already true) never gets RectanglesReset
                // back, and can be left flagged AwaitsTheNextFragmentainer with nothing left to clear it.
                // child itself is not in this list: its own prologue deliberately does not run again,
                // for the reason below.
                PassRewind.RollBackTo(null, child.Boxes);

                // A retry re-places this box; it does not continue where a previous fragmentainer left
                // off. The prologue deliberately does not run again — everything it settles is either
                // already consumed or overridden by the target above, and re-running it would register
                // this box's named strings and named page a second time.
                resume = null;
            }
        }

        /// <summary>
        /// Lays this box's own content out at the position a layout engine has already assigned it, without
        /// the frame above deciding a position of its own.
        /// </summary>
        /// <remarks>
        /// The commit pass of the flex and grid engines is the caller (<c>ItemContentCommit</c>). Which
        /// children a frame positions is the frame's own question, asked once where the pass is driven from,
        /// so an engine-positioned item is simply an item nothing calls
        /// <see cref="ResolveBlockChildOffset"/>/<see cref="CommitBlockChildOffset"/> for — rather than one
        /// that is placed and then has to notice, from inside its own layout, that it should not have been.
        /// </remarks>
        internal ValueTask LayoutContentAtItsAssignedPosition(Canvas g) =>
            (ParentBox ?? this).LayoutBlockChild(g, this, framePlacesChild: false);

        /// <summary>
        /// Opens this box's layout pass: picks up the resumption record left for it, and runs its
        /// once-per-layout prologue if no earlier pass has.
        /// </summary>
        private async ValueTask<BreakToken?> BeginBlockPass(Canvas g)
        {
            var resume = BeginLayoutPass();

            // Once per box per layout, never once per fragmentainer pass - see the method's own remarks
            // for what re-running it would destroy.
            if (!_prologueDone)
            {
                _prologueDone = true;

                // This box's pass is genuinely starting again - the one event that can make a later
                // ResetForRefill() need to do real work rather than skip as already-reset (see its remarks).
                _awaitingRefill = false;

                await PerformLayoutPrologue(g);
            }

            return resume;
        }

        /// <summary>
        /// Lays this box's own content out inside the position its frame has just given it, and closes the
        /// pass.
        /// </summary>
        /// <param name="g">the device context</param>
        /// <param name="resume">this pass's resumption record, or null when the box is laid out afresh</param>
        /// <param name="placed">
        /// whether the frame placed this box at all. False when it declined — §5.2's margin truncation
        /// concluding the break falls before the box — in which case the box contributes nothing to the
        /// fragmentainer being filled and its content waits for the next pass.
        /// </param>
        /// <returns>
        /// where this box has to be laid out again, when its epilogue concluded it must start somewhere
        /// else; null when the pass is done with it.
        /// </returns>
        private async ValueTask<double?> LayoutPassContents(Canvas g, BreakToken? resume, bool placed)
        {
            if (placed)
            {
                await LayoutContents(g, resume);
            }

            // Positioned here rather than from the epilogue, so that a box which does not finish in
            // this fragmentainer still has its marker - see the method's own remarks for why that is
            // the pass which places the item, and only that one.
            if (MarkerBelongsToTheFragmentainerBeingFilled(resume))
            {
                await LayoutOutsideMarker(g);
            }

            if (PendingBreakToken is not null || RequestedBreakBeforeTop is not null)
            {
                TakeBackTheMarkerOfAnItemThisPassKeptNothingOf();

                // This box did not finish in this fragmentainer. Its epilogue judges a *complete*
                // box, so it waits for the pass that completes it; the record unwinds from here.
                PublishBreakToTheContextRoot();
                return null;
            }

            await PerformLayoutEpilogue(g);

            if (_earlyBreakRetryTop is not { } retryTop) return null;

            _earlyBreakRetryTop = null;
            return retryTop;
        }

        /// <summary>
        /// Whether the pass now running is the one whose fragmentainer this list item's <c>outside</c>
        /// <c>::marker</c> belongs to — the pass that must position it.
        /// </summary>
        /// <param name="resume">
        /// this pass's resumption record, or null when it is the pass that <i>places</i> the item.
        /// </param>
        /// <remarks>
        /// <para>
        /// <b>The marker belongs to the fragmentainer its item begins in</b> (CSS 2.1 §12.5.1 / CSS Lists
        /// Level 3 §3.1: beside the item's <i>first</i> line box), and that is settled the moment the item is
        /// placed — it is positioned against the item's own border box rather than against its content, so
        /// neither the item's height nor how much of it fits here is an input. So the pass that places the
        /// item is the pass that positions the marker, and a pass that <i>resumes</i> it must not: whatever it
        /// does to the item's own <see cref="CssBox.Location"/>, the marker's place in the document
        /// was decided a fragmentainer ago.
        /// </para>
        /// <para>
        /// <b>Both halves cost a measured defect.</b> Positioned from <see cref="PerformLayoutEpilogue"/>,
        /// which runs only on the pass that <i>completes</i> the item, a straddling item's marker got its
        /// coordinates after the slot they fall in had been frozen, and was claimed by no fragment at all and
        /// painted on no page (<see href="https://github.com/jhaygood86/PeachPDF/issues/444">#444</see>).
        /// Positioned again on a resumed pass, it moved with the item: inside a column that means
        /// <see cref="ResumeInTheNextFragmentainer"/>'s new inline position, so the bullet appeared beside the
        /// continuation in the later column instead of beside the item's own first line, and the earlier
        /// column's <see cref="Fragments.BoxGeometrySnapshot"/> and the live box then held two origins for one
        /// word (<see href="https://github.com/jhaygood86/PeachPDF/issues/468">#468</see>). Leaving it where
        /// the placing pass put it needs nothing else: a column's snapshot already records word origins of
        /// its own, and <c>FragmentEmitter</c>'s region test rejects a marker sitting in a neighbouring
        /// column's inline span.
        /// </para>
        /// <para>
        /// A pass that requested a break <i>before</i> this box declined to place it at all, so there is no
        /// position for the marker to sit against; the pass that does place it lays it out afresh, with no
        /// resumption record, and answers true here.
        /// </para>
        /// </remarks>
        private bool MarkerBelongsToTheFragmentainerBeingFilled(BreakToken? resume) =>
            RequestedBreakBeforeTop is null
            && (resume is null || OutsideMarkerAwaitsPlacement());

        /// <summary>
        /// Whether this list item's <c>outside</c> <c>::marker</c> is still waiting to be positioned by this
        /// layout — the state <see cref="AwaitPlacement"/> puts every word into and being positioned takes it
        /// out of (<c>CssRect.Top</c>'s setter).
        /// </summary>
        /// <remarks>
        /// It is the marker's own record of "no pass has placed me yet", so it is what lets a resumed pass
        /// answer <see cref="MarkerBelongsToTheFragmentainerBeingFilled"/> true without any second bookkeeping
        /// channel: the pass that placed the item took its own positioning back
        /// (<see cref="TakeBackTheMarkerOfAnItemThisPassKeptNothingOf"/>), or an abandoned multi-column fill
        /// attempt did (<see cref="ResetForRefill"/>), and the marker is still owed a fragmentainer.
        /// </remarks>
        private bool OutsideMarkerAwaitsPlacement() =>
            OutsideMarkerChild is { Words.Count: > 0 } marker && marker.Words[0].AwaitsTheNextFragmentainer;

        /// <summary>
        /// Un-positions this list item's <c>outside</c> <c>::marker</c> when the pass that placed the item
        /// went on to keep none of its content, so that the pass which does keep some positions it instead.
        /// </summary>
        /// <remarks>
        /// A pass places a box before it discovers how much of it fits, and the answer can be "none": the
        /// break then falls <i>before</i> the item (css-break-3 §3.1 propagation, §5.4's orphans floor, or a
        /// column's own overflow arm), and the fill drops the item from that fragmentainer's geometry
        /// altogether. The marker positioned against that placement would be the only thing left of the item
        /// there — beside nothing, in a fragmentainer whose captured geometry no longer holds its item, so
        /// claimed by nothing and painted on no page, which is
        /// <see href="https://github.com/jhaygood86/PeachPDF/issues/444">#444</see>'s symptom reached from the
        /// other direction. Measured on a 660-document multi-column sweep: 9 markers, every one of them
        /// <c>column-fill: balance</c>.
        /// <para>
        /// "Kept nothing" is asked of the item's own content rather than of the break record, because the
        /// decision that drops it is the <i>parent's</i> and is not made until this box's layout has
        /// returned. Content placed by an earlier pass counts as kept: the item does have a fragment
        /// somewhere, and taking the marker back again would be how it goes missing.
        /// </para>
        /// </remarks>
        private void TakeBackTheMarkerOfAnItemThisPassKeptNothingOf()
        {
            if (DerivedStyle.ActualDisplay != Keywords.ListItem) return;

            if (OutsideMarkerChild is not { } marker) return;

            if (!HasPlacedContent(this, marker)) marker.AwaitPlacement();
        }

        /// <summary>
        /// This box's <c>outside</c> <c>::marker</c> child, or null when it has none — the single scan every
        /// caller shares, so the three that need it cannot drift apart.
        /// </summary>
        private CssBox? OutsideMarkerChild
        {
            get
            {
                foreach (var childBox in Boxes)
                {
                    if (IsOutsideMarker(childBox)) return childBox;
                }

                return null;
            }
        }

        /// <summary>
        /// Whether any content of <paramref name="box"/>'s subtree has been placed by some pass of this
        /// layout, skipping the subtree rooted at <paramref name="excluded"/>.
        /// </summary>
        /// <remarks>
        /// <b>Two kinds of content, because a word alone does not answer it.</b> A positioned word says so
        /// directly (<see cref="AwaitPlacement"/> marks them all as owed a fragmentainer and
        /// <c>CssRect.Top</c>'s setter clears each as it is placed). But an item can keep content carrying no
        /// words at all — a run of empty block children with heights of their own — and reading only words
        /// there reports "kept nothing" for an item that plainly did keep something, handing its marker to a
        /// later fragmentainer than the one its first line is in. So a placed in-flow block child counts too:
        /// one that has been given a height is one this pass found room for. A box with a pending record has
        /// <c>ActualBottom == Location.Y</c>, so a child that stopped without placing anything does not
        /// answer true through this arm.
        /// <para>
        /// <c>display: none</c> and out-of-flow subtrees are skipped: neither contributes to the fragment the
        /// question is about, and a hidden text node would otherwise make any item look like it kept
        /// something.
        /// </para>
        /// </remarks>
        private static bool HasPlacedContent(CssBox box, CssBox excluded)
        {
            foreach (var word in box.Words)
            {
                if (!word.AwaitsTheNextFragmentainer) return true;
            }

            foreach (var childBox in box.Boxes)
            {
                if (ReferenceEquals(childBox, excluded)) continue;
                if (childBox.DerivedStyle.ActualDisplay == Keywords.None || childBox.IsOutOfFlow) continue;

                if (childBox.PlacesItselfAsBlockBox && childBox.ActualBottom > childBox.Location.Y) return true;

                if (HasPlacedContent(childBox, excluded)) return true;
            }

            return false;
        }

        /// <summary>
        /// Lays out this list item's <c>outside</c> <c>::marker</c> (the CSS default), which is deliberately
        /// excluded from the item's own inline flow (<c>CssLayoutEngine.FlowBox</c>) and from the generic
        /// block-children loop (<see cref="LayoutBlockChildren"/>) alike, so this is the one call that
        /// positions it. An <c>inside</c> marker is an ordinary flowed child that has already positioned
        /// itself, and no-ops here (<see cref="CssBoxMarker.PerformLayoutImp"/>'s own
        /// <c>ListStylePosition</c> check) — which is why this scans for any marker rather than through
        /// <see cref="OutsideMarkerChild"/>: that no-op still measures the marker's words on its way to
        /// returning, and narrowing the scan would take the measurement with it.
        /// </summary>
        /// <remarks>
        /// Called after <see cref="LayoutContents"/> rather than immediately after placement, and that
        /// ordering is load-bearing: an item whose content is inline opens its flow by saying it has placed
        /// none of its subtree's words yet (<see cref="AwaitPlacement"/>, reaching the marker even though the
        /// flow never visits it), so positioning the marker first would have that statement take it straight
        /// back. Being positioned is what clears the flag (<c>CssRect.Top</c>'s setter), so the marker has to
        /// be positioned last.
        /// </remarks>
        private async ValueTask LayoutOutsideMarker(Canvas g)
        {
            if (DerivedStyle.ActualDisplay != Keywords.ListItem) return;

            foreach (var childBox in Boxes)
            {
                if (childBox.IsMarkerPseudoElement)
                {
                    await childBox.PerformLayout(g);
                    return;
                }
            }
        }

        /// <summary>
        /// Whether <paramref name="box"/> is an <c>outside</c> <c>::marker</c> — the CSS default, and the one
        /// box that belongs to neither of a list item's flows.
        /// </summary>
        /// <remarks>
        /// It is positioned beside the item's principal block box rather than inside it (CSS 2.1 §12.5.1 /
        /// CSS Lists Level 3 §3.1), by <see cref="LayoutOutsideMarker"/> alone. Three places have to agree on
        /// which box that is — the inline flow (<c>CssLayoutEngine.FlowBox</c>), the block-children loop
        /// (<see cref="LayoutBlockChildren"/>), and the parser pass that gathers inline runs into anonymous
        /// blocks (<c>DomParser.JoinsTheInlineRun</c>) — so they ask here rather than each restating it. An
        /// <c>inside</c> marker is an ordinary flowed inline and answers false.
        /// </remarks>
        internal static bool IsOutsideMarker(CssBox box) =>
            box is { IsMarkerPseudoElement: true, ListStylePosition.Value: not ListStylePositionMode.Inside };

        /// <summary>
        /// Whether <paramref name="box"/>'s own captured <see cref="Location"/>/<see cref="ActualBottom"/>
        /// bounds are unreliable evidence of which fragmentainer it belongs to, so a caller deciding
        /// membership (<c>Fragmentation.FragmentEmitter.BuildDraft</c>'s <c>ownBoundsCoverRegion</c>) must
        /// fall back to whether one of its words was actually claimed there instead.
        /// </summary>
        /// <remarks>
        /// True only for an <see cref="IsOutsideMarker"/> that carries a real word and belongs to a
        /// genuine <c>display: list-item</c> box — narrower than "any word-bearing box with no per-line
        /// <see cref="Rectangles"/>" (an ordinary inline box in that shape, e.g. bare text
        /// <c>CssLineBox.UpdateRectangle</c>'s <c>clonesDecorations</c>/<c>IsImage</c> gate skips, still
        /// needs its own bounds to answer membership when none of its words are claimed here but its
        /// subtree otherwise belongs to this slot), and narrower than "any outside marker" (one with no
        /// word at all - an invisible <c>list-style: none</c> marker, like a border-only empty-content
        /// <c>::before</c>/<c>::after</c> - still needs its bounds too, per
        /// <c>DomUtils.HasOwnPrintableContent</c>'s own carve-out). Both wider versions were measured to
        /// regress <c>Acid2RegressionTests.FullFixture_MatchesPrinceXmlPageCount</c>: Acid2's own fixture
        /// retargets some <c>&lt;li&gt;</c>s to <c>display: table-cell</c>/<c>table</c> with no
        /// <c>list-style: none</c> override, and PeachPDF still produces a marker box with a real word for
        /// them even though CSS 2.1 §12.5.1 generates a marker only for <c>display: list-item</c> - a
        /// pre-existing, out-of-scope quirk this predicate must not reach.
        /// <para>
        /// For a marker this returns true for, its bounds are captured unconditionally
        /// (<c>Fragments.BoxGeometrySnapshot.CaptureBox</c>) regardless of whether its word is
        /// <see cref="CssRect.AwaitsTheNextFragmentainer"/> in that snapshot - stale evidence when a
        /// column-fill retry positioned the marker there before discovering the item kept nothing in that
        /// column and resumed it in the next one (<see cref="ResumeInTheNextFragmentainer"/>,
        /// <see cref="TakeBackTheMarkerOfAnItemThisPassKeptNothingOf"/>). Issue #483.
        /// </para>
        /// </remarks>
        internal static bool NeedsAClaimedWordToEstablishMembership(CssBox box) =>
            IsOutsideMarker(box) && box.Words.Count > 0
            && box.ParentBox?.DerivedStyle.ActualDisplay == Keywords.ListItem;

        /// <summary>
        /// Makes this box and every box below it decide its breaks afresh, as a new layout generation would for each of them: the
        /// once-per-layout corrections (the orphans break conversion, the widows rewind, the relaxed avoid) become available again. Used when
        /// a layout is resumed part-way (<see cref="HtmlContainerInt.TryResumeLayoutAt"/>), which keeps the generation - and so the boxes the
        /// resumed passes do not reach - but must not inherit the previous layout's spent corrections for the ones they do.
        /// </summary>
        internal void RearmBreakDecisions()
        {
            _orphansBreakTaken = false;
            _avoidRelaxed = false;
            _widowsRewindTaken = false;

            foreach (var child in Boxes)
                child.RearmBreakDecisions();
        }

        /// <summary>
        /// Picks up this box's resumption state for the pass that is starting, discarding anything left
        /// over from an earlier layout.
        /// </summary>
        private protected BreakToken? BeginLayoutPass()
        {
            var generation = HtmlContainer?.LayoutGeneration ?? 0;

            if (_layoutGeneration != generation)
            {
                // A target the parent stated for this box in this generation, before the box was first reached in it, is not left over from an earlier one.
                var statedBeforeTheFirstPass = _resumeTopOverrideStatedIn == generation ? _resumeTopOverride : null;

                _layoutGeneration = generation;
                _prologueDone = false;
                _incomingToken = null;
                _resumeTopOverride = statedBeforeTheFirstPass;
                _escapedForcedBreakPending = false;
                _escapedForcedBreakBlankSlot = null;
                _orphansBreakTaken = false;
                _avoidRelaxed = false;
                _widowsRewindTaken = false;

                // A box can end one layout generation sitting in "reset, not yet re-entered" state (e.g.
                // the last child a container's own RollBackTo touched, never revisited before the
                // generation ended) - carrying that flag into a brand new generation would let the first
                // ResetForRefill() call of the new one skip as a no-op, when nothing about this generation
                // has touched this box yet.
                _awaitingRefill = false;
            }

            var resume = _incomingToken;
            _incomingToken = null;

            // block-step-insert: margin-box space is recomputed by every layout of this box, so a parent that re-lays it out reads none of the last pass's.
            ResetBlockStepMargins();
            _layoutWasResumed = resume is not null;

            // Laid out from its start again (a balancing retry, a fresh generation): the first fragment is this one.
            if (resume is null) FirstColumnFragmentOrigin = null;

            PendingBreakToken = null;
            RequestedBreakBeforeTop = null;
            RequestedBreakEscapesNestedFragmentainer = false;

            // One §4.3 correction per box per fragmentainer pass. A resumed pass is a fresh chance to
            // make one, at coordinates the previous pass had not settled.
            _earlyBreakTaken = false;
            _earlyBreakRetryTop = null;
            _firstChildRestartedTop = null;

            return resume;
        }

        /// <summary>
        /// Hands the resumption record to the fragmentation context once it has unwound all the way to
        /// the context root, which is where the driver reads it.
        /// </summary>
        private void PublishBreakToTheContextRoot()
        {
            if (HtmlContainer?.CurrentFragmentainer is not { } context || !ReferenceEquals(this, context.ContextRoot))
                return;

            // The root itself has no parent to wrap a break-before request, so it stands in as one -
            // carrying every part of the request, the escape mark included, since nothing above it will
            // get another chance to.
            context.RecordBreak(PendingBreakToken
                                ?? new BlockBreakToken(this, RequestedBreakBeforeSlot, 0, null,
                                    IsBreakBefore: true, RequestedBreakBeforeTop,
                                    RequestedBreakEscapesNestedFragmentainer));
        }

        /// <summary>
        /// Records that the break falls before this box: it produces no fragment in the fragmentainer it
        /// is leaving, and resumes at <paramref name="top"/> in the next one
        /// (<see href="https://www.w3.org/TR/css-break-3/#break-between">css-break-3 §4.4</see>).
        /// </summary>
        private void RequestBreakBefore(double top, bool escapesNestedFragmentainer = false)
        {
            RequestedBreakBeforeTop = top;
            RequestedBreakBeforeSlot = HtmlContainer!.SlotStartingAt(top);
            RequestedBreakEscapesNestedFragmentainer = escapesNestedFragmentainer;
        }

        /// <summary>
        /// Whether this float ran as more than one nested fragmentainer pass, so its content already fills
        /// fragmentainers before the one its container resumes in. A break before the container's first in-flow
        /// child then cannot be the container's own break point (css-break-3 �3.1): the container has content in
        /// the fragmentainer it is leaving, and moving it whole would re-lay the float from the later one.
        /// </summary>
        internal bool FragmentedAcrossFloatPasses { get => _rare is null ? default(bool) : _rare.FragmentedAcrossFloatPasses; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.FragmentedAcrossFloatPasses = value; } }

        /// <summary>
        /// Whether this box, or anything in its subtree, is a float that ran as several fragmentainer passes.
        /// Such a float's content in each fragmentainer is recorded by its own break tokens, not by where it sits,
        /// so relocating the box that holds it (a <c>break-inside: avoid</c> move) would re-lay it from a later
        /// fragmentainer and lose what the earlier passes placed. The avoid is relaxed instead (css-break-3 �4.3).
        /// </summary>
        private bool HoldsAFloatThatRanAcrossFragmentainers()
        {
            foreach (var child in Boxes)
            {
                if (child.FragmentedAcrossFloatPasses || child.HoldsAFloatThatRanAcrossFragmentainers()) return true;
            }

            return false;
        }

        /// <summary>
        /// Seeds this box's resumption state for the pass about to run. Called by the parent's child
        /// loop immediately before it re-enters the child it stopped at.
        /// </summary>
        internal void ResumeAt(BreakToken? incomingToken, double? resumeTopOverride)
        {
            // Resumed into a later column: Location is still where the fragment just left was placed, which is where
            // an absolutely positioned descendant is anchored (see FirstColumnFragmentOrigin).
            //
            // Only within one page, though: a box on a page already emitted cannot be drawn into, so an origin recorded on
            // an earlier page is dropped, and a Location left on an earlier page is not taken for one.
            if (incomingToken is not null && HtmlContainer is { CurrentFragmentainer: { HasOwnBand: true } fragmentainer } container)
            {
                var pageTop = container.PageTopOf(fragmentainer.SlotIndex);

                if (FirstColumnFragmentOrigin is { } kept && kept.Y < pageTop - 0.01) FirstColumnFragmentOrigin = null;
                if (Location.Y >= pageTop - 0.01) FirstColumnFragmentOrigin ??= Location;
            }

            _incomingToken = incomingToken;
            _resumeTopOverride = resumeTopOverride;
        }

        /// <summary>
        /// Where the first fragment of this box was placed, when it continued from one column into the next, or null.
        /// A box has one <see cref="Location"/>, which each column re-places, so by the time the last column has been
        /// filled it holds only the last fragment's. An absolutely positioned box is positioned against the containing
        /// block's first fragment (CSS Positioned Layout 3 §2.1: the containing block is formed from the fragments, and
        /// the offsets are measured from its start), so it reads this instead; read from <see cref="Location"/> it was
        /// anchored at the last column, which can be off the page.
        /// </summary>
        internal PaintPoint? FirstColumnFragmentOrigin { get => _rare is null ? default(PaintPoint?) : _rare.FirstColumnFragmentOrigin; set { if (_rare is null) { if (EqualityComparer<PaintPoint?>.Default.Equals(value, default(PaintPoint?))) return; _rare = new BoxRareState(); } _rare.FirstColumnFragmentOrigin = value; } }

        /// <summary>
        /// Whether an engine has already decided this box's final <see cref="CssBox.Location"/>
        /// for the pass about to run, so the corrections that would move it afterwards must not.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Set by <c>ItemContentCommit</c> immediately before re-laying a flex or grid item's content out
        /// at the position <see cref="CssLayoutEngineFlex.AssignLocations"/>/line relocation already
        /// assigned it — every earlier item layout in those engines is a *measurement*, moved into place by
        /// translation afterward; this one is the item's real, final content layout, with nothing after it
        /// to correct a wrong position back. <c>CssLayoutEngineTable</c> sets it too, around every
        /// <c>await cell.PerformLayout(g)</c>: a cell's own <c>Location</c> is this engine's decision in
        /// exactly the same #166 sense, and its default UA <c>overflow: hidden</c> (<c>CssDefaults</c>)
        /// already makes <see cref="Fragmentation.MonolithicContent.IsMonolithic"/> true for it, so without
        /// this every cell whose content reached a page boundary took the movers below - silently spending
        /// a forced break's one-shot retake latch on a retry that
        /// <see cref="ResolveBlockChildOffset"/> cannot honour for a <c>TableCell</c>-display box
        /// (<see href="https://github.com/jhaygood86/PeachPDF/issues/512">issue #512</see>).
        /// </para>
        /// <para>
        /// <b>It no longer decides whether the box is placed.</b> That is now the frame's own question,
        /// asked once where the pass is driven from (<see cref="LayoutBlockChild"/>'s
        /// <c>framePlacesChild</c>): a child an engine positions is simply a child the frame's loop does not
        /// call <see cref="ResolveBlockChildOffset"/>/<see cref="CommitBlockChildOffset"/> for. What is left
        /// here is the other half — the <see cref="PerformLayoutEpilogue"/> movers (the keep-with-next
        /// first-line retry, §4.3's <c>avoid</c>/monolithic relocation, §5.4's widows push), which run after
        /// the box is complete and would re-derive a position the engine owns.
        /// </para>
        /// </remarks>
        internal bool PositionAssignedByEngine { get; set; }

        /// <summary>
        /// Whether a <b>fresh</b> <c>ItemContentCommit.CommitLayout</c> has ever pinned this flex/grid
        /// item's <see cref="StyleCarrier.Width"/>/<see cref="StyleCarrier.Height"/> to its already-resolved outer size before laying
        /// its content out. Set once, on that first commit, and never cleared - a resumed commit reuses the
        /// same pinned size rather than re-pinning it, so this stays true for the item's remaining
        /// fragmentainers too.
        /// </summary>
        /// <remarks>
        /// Exists so <see cref="Fragmentation.FragmentEmitter"/>'s geometric pruning proof
        /// (<c>CommitGeometricallySettledObservations</c>) can tell a box whose <see cref="ActualBottom"/>
        /// is trustworthy from one that is not: a pinned item's declared bounds can understate its true
        /// content span for as long as content that overflows past the pin keeps fragmenting into later
        /// slots (issue <see href="https://github.com/jhaygood86/PeachPDF/issues/569">#569</see>) - the
        /// same gap <see cref="Fragmentation.FragmentEmitter"/>'s own <c>BoundsEndAtItsContent</c> exists to
        /// paper over for a materialized fragment's decoration. A pruning proof reading <c>ActualBottom</c>
        /// directly has no such fallback, so it must decline to trust the value at all rather than risk
        /// concluding a box is behind the frontier while content it will keep growing has not finished
        /// fragmenting.
        /// </remarks>
        internal bool ItemContentSizeEverPinned { get => _rare is null ? default(bool) : _rare.ItemContentSizeEverPinned; set { if (_rare is null) { if (EqualityComparer<bool>.Default.Equals(value, default(bool))) return; _rare = new BoxRareState(); } _rare.ItemContentSizeEverPinned = value; } }

        /// <summary>
        /// Whether a column flex container's <c>flex-shrink</c> gave this item less height than its content needs (CSS Flexbox 1 section 9.7), on the pass that
        /// last resolved it. The item is exactly that tall, and its content overflows it (visibly, or clipped when it is a scroll container); the height is not
        /// a measurement that page breaks may later outgrow.
        /// </summary>
        internal bool ShrunkByFlexBelowContent { get => _rare is not null && _rare.ShrunkByFlexBelowContent; set { if (_rare is null) { if (!value) return; _rare = new BoxRareState(); } _rare.ShrunkByFlexBelowContent = value; } }

        /// <summary>
        /// What <see cref="StyleCarrier.Width"/>/<see cref="StyleCarrier.Height"/> held before
        /// <see cref="Fragmentation.ItemContentCommit.CommitLayout"/> first pinned them, saved so a later
        /// layout generation can measure this item against what the author wrote rather than against the
        /// previous generation's result - see <see cref="Fragmentation.ItemContentCommit.UnpinIfPinned"/>.
        /// </summary>
        internal string? WidthBeforeItemPin { get => _rare is null ? default(string?) : _rare.WidthBeforeItemPin; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.WidthBeforeItemPin = value; } }

        /// <inheritdoc cref="WidthBeforeItemPin"/>
        internal string? HeightBeforeItemPin { get => _rare is null ? default(string?) : _rare.HeightBeforeItemPin; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.HeightBeforeItemPin = value; } }

        /// <summary>
        /// Everything that must happen exactly once for this box, before any of its content is placed:
        /// measuring its words, applying <c>string-set</c>, resolving its used page name, and taking any
        /// forced break that falls before it.
        /// </summary>
        /// <remarks>
        /// Split out because it is precisely the part a <i>resumed</i> layout pass must not repeat —
        /// <see cref="RectanglesReset"/> would discard geometry already emitted into an earlier
        /// fragmentainer, <see cref="MeasureWordsSize"/> is expensive and resolves images, applying
        /// <c>string-set</c> is not idempotent, and a forced break must not fire a second time.
        /// </remarks>
        private async ValueTask PerformLayoutPrologue(Canvas g)
        {
            ResolveStretchSizes();

            if (DerivedStyle.ActualDisplay != Keywords.None)
            {
                RectanglesReset();
                await MeasureWordsSize(g);
            }

            // Both registrations below append, and this prologue can run more than once inside a
            // single LayoutDocument invocation (a break decision taken against a finished box
            // re-lays it out at its new position - see PerformLayoutEpilogue). So withdraw what an
            // earlier run of *this* prologue registered before registering again; otherwise the box
            // accumulates one entry per re-entry, each recording a position it no longer occupies.
            // Across invocations PerformLayout's own ClearNamedStrings/ClearNamedPageElements still
            // does the wholesale job, which is why this went unnoticed.
            if (NamedStrings.Count > 0)
            {
                HtmlContainer?.UnregisterNamedStrings(NamedStrings.Values);
                NamedStrings.Clear();
            }

            // Apply named strings if string-set property is present
            if (!string.IsNullOrEmpty(StringSet) && StringSet != Keywords.None)
            {
                CssNamedStringEngine.ApplyStringSet(this);
            }

            if (RegisteredNamedPageElement is { } staleRegistration)
            {
                HtmlContainer?.UnregisterNamedPageElement(staleRegistration);
            }

            // Whether or not the registry still held it, this pass's registration logic (early for
            // block containers below, tail sync/fallback at the end of PerformLayoutEpilogue) starts
            // clean rather than silently "syncing" an element it no longer owns.
            RegisteredNamedPageElement = null;

            // Spec (css-break §3.1): a forced break occurs at a class A break point if
            // the earlier sibling's break-after OR the later sibling's break-before has a
            // forced break value — at least one is sufficient.
            // Forced values include: page, always.
            //
            // Separately, CSS Paged Media Level 3 §3 (and CSS2.1 §13.2): a page break is also forced
            // whenever a box's *used* `page` value differs from the named page currently "in effect"
            // (the most recently registered name so far - see HtmlContainerInt.ActivePageName),
            // regardless of break-before/break-after. The used value is tree-based, not flow-based:
            // it is this box's own explicit `page` unless empty/"auto", in which case it is the parent
            // box's used value (root's "auto" -> empty). So a chapter body's ordinary paragraphs (and
            // any other descendants of the named element) inherit the same used name and don't each
            // force a break; but a *following sibling* of the named element - whose used value comes
            // from a common, un-named ancestor - correctly reverts, registering that reversion and
            // forcing a break back onto the reverted page.
            var previousSiblingForBreak = DomUtils.GetPreviousSibling(this, false);
            var hasExplicitPageName = !string.IsNullOrEmpty(PageName) && PageName != Keywords.Auto;
            UsedPageName = hasExplicitPageName ? PageName : ParentBox?.UsedPageName ?? string.Empty;
            // A page break is forced only on a used-name *transition* (this includes a reversion, whose
            // used name comes from an un-named ancestor and differs from the active name). Registration
            // (below) is broader - it also re-registers a box carrying its own explicit name that
            // merely equals the active one, so a same-named element relocated by a layout engine still
            // has a registration entry the tail can re-sync; that registration is redundant for name
            // resolution but harmless (it resolves to the same name).
            var pageNameChanged = HtmlContainer is { Continuous: false } && UsedPageName != HtmlContainer.ActivePageName;
            _shouldRegisterPage = HtmlContainer is not null && (hasExplicitPageName || pageNameChanged);

            // css-break-3 §3.1 combination and propagation. A break-before on a container's first in-flow
            // child, and a break-after on its last, are values at the break point before or after the
            // *container*, so both sides of this break point are read through the chains of boxes they
            // begin and end - and a box whose own value travels outward that way does not take the break
            // itself, because the container it began does, and carries it along.
            // Asked in the page context, because this is the page vehicle: everything below realizes the
            // break by *placement*, putting the box at the next page's content top and leaving the
            // emitter's slot walk to cover what was stepped over. §3.1's `column` value cannot be carried
            // that way at all - every column of a container shares one block-axis band, so no coordinate
            // means "the next column" - and it is raised as a break decision by the parent's child loop
            // instead (CssBox.ForcedColumnBreakFallsBefore). A page break needs nothing there: it forces a
            // column break too, and reaching the next page ends every column on this one.
            var propagatesOutward = BreakPropagation.PropagatesBreakBeforeOutward(this);
            var ownForcedBefore = BreakPropagation.ForcedBreakBeforeAt(this, FragmentationContext.Page);
            var forcedBefore = propagatesOutward ? null : ownForcedBefore;
            var forcedAfter = previousSiblingForBreak is null
                ? null
                : BreakPropagation.ForcedBreakAfterAt(previousSiblingForBreak, FragmentationContext.Page);

            _isForcedBreak = forcedBefore is not null || forcedAfter is not null || pageNameChanged
                || FootnotePolicyForcedBreakBefore;

            // The value still governs this break point even where the container is what acts on it, so §5.2
            // leaves this box's margin alone either way. Without this, hoisting the break changed a stated
            // choice as a side effect: a box carrying a break that cannot be taken at all - because nothing
            // precedes the container in the flow - kept its margin before propagation and lost it after.
            _adjoinsForcedBreakPoint = _isForcedBreak || (propagatesOutward && ownForcedBefore is not null);

            // Every run of this prologue re-decides from scratch: the keep-with-next retry at the end of
            // PerformLayoutEpilogue clears _prologueDone and re-enters layout for this box at a new
            // position, where the break can legitimately land somewhere else. So this box's forced-break
            // state is retracted here and only re-asserted below (the side) or by the frame that places it
            // (that the break was taken, and the blank slot a directional value stepped over).
            _forcedBreakSide = PageSide.Any;
            PlacedByForcedBreak = false;
            HtmlContainer?.SetBlankSlotReservation(this, null);

            if (_isForcedBreak)
            {
                // Which side the content after the break has to begin on (css-break-3 §3.1's
                // left/right/recto/verso, which force one *or two* page breaks). Resolved here because it
                // is settled by the two break values at this break point and by nothing else, and acted on
                // in ResolveBlockChildOffset: only that knows this box's preserved top margin, which can itself
                // carry the box past the slot the break landed in, and only boxes that reach it take the
                // break at all - a display:none or out-of-flow box runs this prologue but is never placed,
                // so reserving a blank page here would manufacture one for a break that is never taken.
                // The side comes from the two values resolved at *this* break point above - this box's
                // own break-before read through the chain it begins, and its immediate predecessor's
                // break-after read through the chain that one ends. Never the break anchor's: a
                // break-after states something about the break point after that box, and for a first
                // child the anchor's break point is several levels out. RequiredSide already accepts a
                // null second value, and resolves a conflict the way §3.1 does - to the value on the
                // latest element in flow.
                _forcedBreakSide = BreakValues.RequiredSide(forcedBefore, forcedAfter);
            }
        }

        /// <summary>
        /// Whether the frame above this box assigns it a block-level position at all
        /// (<see cref="PlaceAndSizeBlockChild"/>).
        /// </summary>
        /// <remarks>
        /// Everything else falls into <see cref="LayoutContents"/>'s else branch, which copies the
        /// <i>previous sibling's</i>
        /// <see cref="CssBox.Location"/> and <see cref="CssBox.ActualBottom"/> — a
        /// <c>display: none</c> box, a <c>table-row</c>, a bare inline. So any later code that measures this
        /// box's own height, or moves it, has to ask this first: for those boxes the coordinates belong to
        /// something else and both the measurement and the move are meaningless.
        /// <c>table-caption</c> is included alongside <c>table-cell</c> for the same reason: like a cell,
        /// a caption's position is assigned entirely by <see cref="CssLayoutEngineTable"/>
        /// (<see cref="CssBox.LayoutContentAtItsAssignedPosition"/>) rather than by the generic
        /// block-flow frame, so it needs <see cref="LayoutContents"/>'s real dispatch rather than the
        /// sibling-copying fallback that leaves it at a degenerate zero-height Bounds.
        /// </remarks>
        internal bool PlacesItselfAsBlockBox =>
            IsBlock
            || DerivedStyle.ActualDisplay is Keywords.ListItem or Keywords.Table or Keywords.InlineTable
                       or Keywords.TableCell or Keywords.TableCaption or Keywords.Flex or Keywords.InlineFlex
                       or Keywords.Grid or Keywords.InlineGrid or Keywords.InlineBlock;

        /// <summary>
        /// Lays out this box's content, inside the position its frame has already given it — the part of
        /// layout a resumed pass re-enters, picking up where the previous fragmentainer stopped rather
        /// than starting over.
        /// </summary>
        private async ValueTask LayoutContents(Canvas g, BreakToken? resume)
        {
            if (PlacesItselfAsBlockBox)
            {
                // The engines MonolithicContent.RunsAnEngineOfItsOwn names, in the same order; this branch
                // needs to know *which* one, which is why it cannot ask the combined predicate.
                if (DerivedStyle.ActualDisplay is Keywords.Flex or Keywords.InlineFlex)
                {
                    // The record travels into the engine so a resumed pass can re-enter exactly the items
                    // that did not finish their own content last time (CssLayoutEngineFlex's commit pass),
                    // rather than re-measuring and re-positioning the whole container from scratch.
                    await LayoutEngineContent(g, CssLayoutEngineFlex.PerformLayout, resume);

                    if (PendingBreakToken is not null) return;
                }
                else if (DerivedStyle.ActualDisplay is Keywords.Grid or Keywords.InlineGrid)
                {
                    // The record travels into the engine so a resumed pass can re-enter exactly the row
                    // (and that row's items) that did not finish their own content last time
                    // (CssLayoutEngineGrid's commit pass), rather than re-measuring and re-placing the
                    // whole container from scratch.
                    await LayoutEngineContent(g, CssLayoutEngineGrid.PerformLayout, resume);

                    if (PendingBreakToken is not null) return;
                }
                else if (DerivedStyle.ActualDisplay is Keywords.Table or Keywords.InlineTable)
                {
                    // The record travels into the engine so it can tell a resumed pass from a fresh layout
                    // of the same box - the once-per-table half of its work is destructive when repeated
                    // on top of rows another pass has already emitted (see TableSetup).
                    //
                    // Not behind a detached fragmentainer any more (issue #464). While it was, nothing
                    // inside a cell had a fragmentainer to run out of, so a cell could not stop, the row
                    // loop could not record where it stopped, and the whole of a table's pagination had to
                    // happen inside one pass by relocating words one at a time. The engine now fills one
                    // fragmentainer per pass like every other content, and publishes where it stopped as
                    // this box's own PendingBreakToken.
                    await LayoutEngineContent(g, CssLayoutEngineTable.PerformLayout, resume);

                    // The row loop stopped, so the rows after it belong to the next fragmentainer and this
                    // box's epilogue - which judges a complete table - waits for the pass that completes it.
                    if (PendingBreakToken is not null) return;
                }
                else if (WritingMode.Value.IsVertical() && EstablishesMultiColumnContext && PlacesItselfAsBlockBox
                         && Boxes.Count > 0 && await TryLayoutVerticalColumnsAsync(g))
                {
                    // A vertical-writing-mode multi-column container with two or more columns: the columns are
                    // strips stacked along the inline axis and their content flows along the block axis -
                    // see TryLayoutVerticalColumnsAsync. Fewer than two columns is an ordinary vertical box.
                }
                else if (WritingMode.Value.IsVertical() && DomUtils.ContainsInlinesOnly(this))
                {
                    // A vertical-writing-mode box holding only inline content gets real vertical line
                    // flow instead of ordinary horizontal FlowBox - see
                    // MonolithicContent.IsUnresumableOrthogonalFlow for why this box is treated as
                    // indivisible by its parent's own fragmentation rather than threading a resume record
                    // through here the way CreateLineBoxes below does.
                    await CssLayoutEngine.CreateVerticalLineBoxes(g, this);
                }
                else
                {
                    // css-break-3 §4.1: monolithic content (here, a scroll container that IsMonolithic keeps
                    // whole - a replaced element has no children to reach this dispatch at all) is not broken. Detaching the
                    // fragmentainer for the duration of its own children's layout means nothing inside can
                    // record a page break at all, so its content lays out as one continuous run whose
                    // natural height may exceed a single fragmentainer - exactly like any other tall
                    // content already does (a 620pt block, a tall <img>), each fragmentainer's own paint
                    // clip showing its own slice, with no new mechanism needed (#350). Also sets
                    // SuppressWordPageBreaks (otherwise a flex/grid-measurement-only flag): CurrentFragmentainer
                    // being null means two different things - "inside a suppressed subtree" and "no pass is
                    // running at all, layout has simply finished" - and ForcedBreakTopFor (below) needs to
                    // tell them apart, since a forced break inside this subtree must not take effect either
                    // (honoring one would itself be a form of splitting monolithic content). Applied
                    // unconditionally rather than only when the content won't fit anywhere: it changes
                    // nothing when the content does fit (nothing would have taken a break either way), and
                    // the epilogue's own relocate-whole-box mover still moves an unbroken,
                    // too-tall-for-here-but-fits-on-the-next-page box exactly as before.
                    //
                    // Excludes a box that will actually dispatch to the multi-column engine below (not
                    // every EstablishesMultiColumnContext box - a multi-column box holding only inline content is
                    // wrapped by the parser, DomParser.CorrectInlineBoxesParent, so it dispatches here too): a
                    // column is a real fragmentainer in its own right and drives its own (nested) fragmentation
                    // regardless of this box's own monolithic status.
                    //
                    // Excludes table-cell/table-caption, and by display rather than by overflow value:
                    // a cell that declares overflow: hidden itself would otherwise read as "monolithic"
                    // by IsScrollContainer's own overflow test - but a cell's own fragmentation across
                    // pages is CssLayoutEngineTable's long-standing, well-tested feature, and
                    // both display types are always positioned by that engine (PositionAssignedByEngine)
                    // rather than by this generic dispatch's own frame.
                    //
                    // The float disjunct exists because DomUtils.ContainsInlinesOnly now also reports true
                    // for a box holding floats (issue #1038: a float joins the same inline formatting context
                    // as surrounding inline content) - including a multi-column box whose direct children are
                    // floats with no other content. Without it, such a box would newly take the
                    // ContainsInlinesOnly/CreateLineBoxes branch below instead of the columns engine, which
                    // is what lays those floats out (issue #1203). Only when nothing else is in flow: the
                    // columns engine takes its children as block-level column content, so text sitting
                    // directly beside a float is left to the inline flow it always took, instead of being dropped.
                    // The parser wraps such text in an anonymous block (DomParser.CorrectInlineBoxesParent) except
                    // under a vertical writing mode, which keeps that flow.
                    var dispatchesToColumnsEngine = EstablishesMultiColumnContext && Boxes.Count > 0
                        && (!DomUtils.ContainsInlinesOnly(this)
                            || (Boxes.Any(b => b.IsFloated)
                                && Boxes.All(b => b.IsExcludedFromFlow || b.DerivedStyle.ActualDisplay == Keywords.None
                                                  || b is { HtmlTag: null, IsSpaceOrEmpty: true })));
                    var suppressMonolithicBreaking = MonolithicContent.IsMonolithic(this)
                        && !dispatchesToColumnsEngine
                        && DerivedStyle.ActualDisplay is not (Keywords.TableCell or Keywords.TableCaption);
                    var suppressingContainer = suppressMonolithicBreaking ? HtmlContainer : null;
                    var suppressedFragmentainer = suppressingContainer?.DetachFragmentainer();
                    var previousSuppressWordPageBreaks = suppressingContainer?.SuppressWordPageBreaks ?? false;
                    if (suppressingContainer is not null) suppressingContainer.SuppressWordPageBreaks = true;

                    try
                    {
                        //If there's just inline boxes, create LineBoxes
                        if (DomUtils.ContainsInlinesOnly(this) && !dispatchesToColumnsEngine)
                        {
                            if (resume is null) ActualBottom = Location.Y;

                            //This will automatically set the bottom of this block
                            var stopped = await CssLayoutEngine.CreateLineBoxes(g, this, resume as InlineBreakToken);

                            if (stopped is not null)
                            {
                                // This block's remaining lines belong to the next fragmentainer.
                                PendingBreakToken = stopped;
                                return;
                            }

#if DEBUG
                            if (EngineTrace.Enabled) foreach (var lineBox in LineBoxes)
                            {
                                Console.WriteLine($"layout linebox: {lineBox} [h: {lineBox.LineBottom}]");
                            }
#endif

                        }
                        else if (EstablishesMultiColumnContext && Boxes.Count > 0 && !WritingMode.Value.IsVertical())
                        {
                            // Not monolithic any more: a column is a fragmentainer, and this engine drives its
                            // own. It is handed the resumption record so a container continuing on a later page
                            // picks up where its last column stopped instead of starting over.
                            await CssLayoutEngineColumns.PerformLayout(g, this, resume);

                            if (PendingBreakToken is not null) return;
                        }
                        else if (WritingMode.Value.IsVertical() && Boxes.Count > 0)
                        {
                            // A vertical-writing-mode box with block-level children (issue #760) - the box-level
                            // counterpart of CreateVerticalLineBoxes's own word-level column stacking above. Each
                            // child runs its own, independent LayoutContents dispatch driven by its own
                            // WritingMode.Value - unaffected by this box's own stacking axis, which is what lets
                            // an orthogonal-flow child (a different writing-mode than this box) "just work" with
                            // no special case here - and is then stacked, as one atomic already-laid-out unit,
                            // along this box's own block axis. See MonolithicContent.IsUnresumableOrthogonalFlow
                            // for why this box, like the inlines-only case above, is treated as indivisible by
                            // its parent's own fragmentation.
                            await LayoutVerticalBlockChildren(g);
                        }
                        else if (Boxes.Count > 0)
                        {
                            if (await LayoutBlockChildren(g, resume)) return;

                            ActualRight = CalculateActualRight();

                            if (Boxes.Any(b => !b.IsExcludedFromFlow))
                            {
                                ActualBottom = MarginBottomCollapse();
                            }
                        }
                    }
                    finally
                    {
                        if (suppressingContainer is not null)
                        {
                            suppressingContainer.RestoreFragmentainer(suppressedFragmentainer);
                            suppressingContainer.SuppressWordPageBreaks = previousSuppressWordPageBreaks;
                        }
                    }
                }
            }
            else
            {
                var prevSibling = DomUtils.GetPreviousSibling(this, false);
                if (prevSibling != null)
                {
                    if (Location == PaintPoint.Empty)
                        Location = prevSibling.Location;
                    ActualBottom = prevSibling.ActualBottom;
                }
            }
        }

        /// <summary>
        /// Whether this box is monolithic content (a replaced element, <see href="https://www.w3.org/TR/css-break-3/#monolithic">§2</see>,
        /// or a scroll container kept whole, <see href="https://www.w3.org/TR/css-break-3/#possible-breaks">§4.1</see>)
        /// that the epilogue's page-context mover may move at all. Whether there is
        /// somewhere to move it <i>to</i> is a separate question, asked at the call site against the
        /// destination band.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Two exclusions, each for its own reason. An out-of-flow box is not in the flow this mover shifts
        /// — a fixed box is emitted in every fragmentainer at identical coordinates, so "the next page"
        /// names nothing for it. And a box that does not place itself
        /// (<see cref="PlacesItselfAsBlockBox"/>) holds its <i>previous sibling's</i> coordinates rather
        /// than its own, so both the measurement and the move would be about the wrong box: a
        /// <c>display: none</c> panel with <c>overflow: hidden</c> — an ordinary hidden modal or accordion
        /// body — was relocated on its neighbour's geometry, inflating the document by a page.
        /// </para>
        /// <para>
        /// And the whole question is gated on <see cref="HtmlContainerInt.IsFragmenting"/>, which is what
        /// keeps this out of subtrees whose placement an engine owns
        /// (<see cref="MonolithicContent.PaginatesItsOwnContent"/>) and out of measurement passes at
        /// provisional positions. A scroll container inside a table cell is placed by the table engine
        /// against its own row grid; shifting it against the <i>page</i> grid from here moves it out from
        /// under its row — which is exactly what the showcase diff caught. Inside those engines a
        /// monolithic box degrades to being split, the same boundary the directional-break parity step and
        /// the rest of the break machinery already have (#166/#308).
        /// </para>
        /// <para>
        /// The <c>break-inside: avoid</c> arm beside this one is deliberately <b>not</b> gated the same
        /// way: it predates the fragmentation context and its behaviour inside those engines is
        /// long-standing. This arm opts into the gate from the start rather than inheriting the problem.
        /// </para>
        /// </remarks>
        private bool IsMonolithicBoxThisMoverMayMove() =>
            !IsOutOfFlow
            && PlacesItselfAsBlockBox
            && HtmlContainer is { IsFragmenting: true }
            && MonolithicContent.IsMonolithicForFragmentation(this);

        /// <summary>
        /// Whether this box paginates its own content but recorded no break inside itself on this pass,
        /// so it did not fragment and the §4.3 mover beside this one applies to it as it does to content
        /// that <see cref="MonolithicContent.IsMonolithic">is kept unbroken</see>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Only a table asserts this, and it asserts it as a fact rather than as a property.</b> A
        /// table's own break points are between its rows, and whether one was taken is settled by the
        /// engine and recorded in <see cref="PageBreakBottoms"/> — so unlike the monolithic set, which is decided
        /// from style, this is a question that can only be answered once the box has finished laying out.
        /// That is exactly the epilogue's own position, and it is why the correction belongs here rather
        /// than at the end of <c>CssLayoutEngineTable.LayoutCells</c>, where it used to sit: the engine
        /// runs with the fragmentainer detached, so a decision taken there can only ever be a
        /// translation, and the whole point of stating a decision is to be able to lay the box out again
        /// at its destination.
        /// </para>
        /// <para>
        /// The engine's row-height estimate is what makes this necessary. Its own pre-checks decide from
        /// <c>EstimateRowHeight</c>, a one-line-of-text heuristic that can grossly undershoot a row whose
        /// cells hold tall block content, and when it misses the table straddles a boundary it was
        /// predicted to clear. A table that <i>did</i> break internally is not a candidate: it fragmented,
        /// so the boundary it crosses is one it chose.
        /// </para>
        /// </remarks>
        private bool PaginatedItsOwnContentWithoutBreaking() =>
            !IsOutOfFlow
            && DerivedStyle.ActualDisplay is Keywords.Table or Keywords.InlineTable
            && HtmlContainer is { IsFragmenting: true }
            && PageBreakBottoms is not { Count: > 0 }
            && !TableBrokeInsideARow;

        /// <summary>
        /// Whether this box, with the decorations §6.2 makes each fragment re-open and close with, fits
        /// inside <paramref name="destination"/>'s band.
        /// </summary>
        private bool FitsInFragmentainer(BlockConstraint destination)
        {
            var (clonedStart, clonedEnd) = MonolithicContent.ClonedBlockInsets(this, HtmlContainer!);

            // RemainingBlockSize, not the raw NextBandHeight: destination is always a fresh band-top
            // constraint (BlockOffset 0) from a caller's own AtNextSlot(), so this already accounts for
            // whatever destination's own BandEndInset reserves (a repeating table <tfoot>, a page's
            // footnote area) - the room actually available there, not the band's nominal height.
            return MonolithicContent.FitsInBand(
                ActualBottom - EffectiveContentTop, clonedStart, clonedEnd, destination.RemainingBlockSize);
        }

        /// <summary>
        /// The top <see cref="FitsInFragmentainer"/> measures this box's own extent from — ordinarily
        /// <see cref="Location"/>'s own <c>Y</c>, the box's real top. Reads <see cref="_firstChildRestartedTop"/>
        /// instead when a same-pass <see cref="TryRestartAt"/> restart has already moved this box's own
        /// first in-flow child forward without moving this box's own <see cref="Location"/> to match: left
        /// alone, the raw span from this box's stale top to its now-relocated content's bottom overstates
        /// how much room a fresh re-layout at the destination would actually need — a "phantom gap" that
        /// can make a <c>break-inside:avoid</c> box's own <see cref="CanBeLaidOutAgain"/> check wrongly
        /// answer "does not fit" for a destination band the content genuinely fits, forcing the degraded,
        /// gap-carrying <see cref="TranslateForEarlyBreak"/> path instead of a clean re-layout.
        /// </summary>
        private double EffectiveContentTop => _firstChildRestartedTop ?? Location.Y;

        /// <summary>
        /// Runs a layout engine that positions its own children, leaving breaking live for it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Flex, grid and — since issue #464 — table. Their items are still <i>measured</i> with breaking
        /// suppressed — every measurement lays an item out at the container's content origin, and a break
        /// decided there names a position the item is about to be translated away from — but the engine
        /// itself needs to know whether breaking is live at all, so that the pass it runs once its items
        /// are finally placed can tell "this container is being paginated" from "this container is inside
        /// something that is measuring it".
        /// </para>
        /// <para>
        /// <see cref="LayoutOutOfFlowChildrenDetached"/> runs <see cref="LayoutOutOfFlowChildren"/> in a
        /// suppressed scope of its own, and that is not incidental: it <b>discards</b> any resumption
        /// record a child leaves behind, and it is the only way an absolutely-positioned child of one of
        /// these containers is laid out at all. Dropping a token there drops the content it names. It used
        /// to be safe because its caller suppressed; making that explicit is what keeps it safe now that
        /// the caller does not. An inline-level flex container (<c>CssLayoutEngine.FlowInlineFlexChild</c>)
        /// reaches the flex engine without passing through here and calls the same helper, so a change to
        /// the detach or to how resumption records are discarded has two call sites to keep in step.
        /// </para>
        /// </remarks>
        /// <param name="g">the graphics context layout is running against</param>
        /// <param name="engine">the engine to run over this box</param>
        /// <param name="resume">
        /// how this engine resumes on the current fragmentainer pass, or null when it is laying the box out
        /// from the start. The record is what lets it tell a <i>continuation</i> — earlier fragments already
        /// emitted — from a fresh layout of the same box, which is a distinction only the engine can act on.
        /// The table engine always reads one; grid reads one for the row its own commit pass stopped in;
        /// flex reads one for the line (row/row-reverse, any count) or the lines (column/column-reverse)
        /// its own commit pass stopped in. All three otherwise still pass null for a container/pass their
        /// own commit pass declined to run for (see each engine's remarks).
        /// </param>
        private async ValueTask LayoutEngineContent(
            Canvas g, Func<Canvas, CssBox, BreakToken?, ValueTask> engine, BreakToken? resume)
        {
            await engine(g, this, resume);
            await LayoutOutOfFlowChildrenDetached(g);
        }

        /// <summary>
        /// Lays this box's absolutely/fixed-positioned children out under a detached fragmentainer — the
        /// step a flex/grid/table container ends with, because its engine never positions out-of-flow
        /// children itself (css-flexbox-1 §4.1). Also called by an inline-level flex container, which
        /// reaches the flex engine without going through <see cref="LayoutEngineContent"/>.
        /// </summary>
        /// <remarks>
        /// The detach is what keeps breaking from reaching the children: see
        /// <see cref="LayoutEngineContent"/>'s remarks for why <see cref="LayoutOutOfFlowChildren"/> must
        /// run suppressed.
        /// </remarks>
        /// <param name="g">the graphics context layout is running against</param>
        internal async ValueTask LayoutOutOfFlowChildrenDetached(Canvas g)
        {
            var previous = HtmlContainer?.DetachFragmentainer();

            try
            {
                await LayoutOutOfFlowChildren(g);
            }
            finally
            {
                HtmlContainer?.RestoreFragmentainer(previous);
            }
        }

        /// <summary>
        /// Lays this box's block-level children into the fragmentainer the current pass is filling,
        /// resuming at the child the previous pass stopped at.
        /// </summary>
        /// <returns>
        /// true when a child could not finish, in which case this box has recorded where to pick up and
        /// stops. The children after that point are not laid out at all on this pass — which is what
        /// makes a break before a box produce no fragment for it in the fragmentainer it is leaving
        /// (<see href="https://www.w3.org/TR/css-break-3/#break-between">css-break-3 §4.4</see>).
        /// </returns>
        /// <summary>
        /// Whether <paramref name="token"/> says the fragment being left holds fewer line boxes than
        /// <paramref name="box"/>'s <c>orphans</c> minimum — in which case the break belongs <i>before</i>
        /// the box rather than inside it, so those lines travel with the rest
        /// (<see href="https://www.w3.org/TR/css-break-3/#widows-orphans">§5.4</see>,
        /// <see href="https://www.w3.org/TR/css-break-3/#break-between">§4.4</see>).
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>This is <c>orphans</c> decided at the break point, which is the only place it can be decided
        /// forward.</b> How many lines fall <i>before</i> a break is known the moment the break is taken;
        /// how many fall after it is not, since the rest of the content has yet to be flowed. So the
        /// epilogue's retroactive whole-box push stays for <c>widows</c>, and the orphans half becomes a
        /// break decision like any other — which also brings the case that push deliberately skips into
        /// scope: a block taller than a band cannot be helped by moving it whole, but the break before it
        /// can perfectly well fall earlier.
        /// </para>
        /// <para>
        /// Keeping <i>no</i> line is the degenerate case (any <c>orphans</c> value is at least 1), and it
        /// is §4.4's own rule rather than §5.4's: a box with no fragment here should not be left as an
        /// empty stub. It is a column that makes that visible rather than a column that makes it true — on
        /// the page grid an empty box at the foot of a page is easy to miss, while a column is sized to its
        /// content, so the same box is a hole at the foot of one column with its text at the head of the
        /// next.
        /// </para>
        /// </remarks>
        private static bool KeepsFewerLinesThanOrphans(BreakToken token, CssBox box) =>
            token is InlineBreakToken inline && inline.LinesKeptHere < OrphansOf(box);

        /// <summary>
        /// <paramref name="box"/>'s <c>orphans</c> minimum, never below 1 — a block that keeps no line at
        /// all has no fragment here whatever the property says.
        /// </summary>
        private static int OrphansOf(CssBox box) =>
            int.TryParse(box.Orphans, out var orphans) && orphans > 1 ? orphans : 1;

        /// <summary>
        /// Whether anything precedes <paramref name="box"/> inside the fragmentainer being filled — the
        /// question "would starting it in the next one give it any more room than it has here?".
        /// </summary>
        private bool HasRoomAboveInThisFragmentainer(CssBox box) =>
            HtmlContainer?.CurrentFragmentainer is { } context
            && box.Location.Y > context.BandTop + HtmlContainerInt.PageBoundaryEpsilon;

        /// <summary>
        /// Whether a break may be moved for <c>orphans</c> or <c>widows</c> yet — false while per-page
        /// horizontal reflow is still settling which page each box is on.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A document with per-page left/right <c>@page</c> margins is laid out several times over
        /// (<c>HtmlContainerInt.PerformLayout</c>'s bounded reflow loop): a box's width is resolved before its
        /// position is known, so each pass re-wraps every box against the page it turned out to land on, and
        /// the loop runs until the box→page assignment stops changing. A box's page is therefore
        /// <b>provisional</b> during that loop, and a break moved from a provisional assignment feeds back
        /// into the very thing the loop is trying to settle — observed as a document that no longer converges
        /// within the loop's cap, leaving a paragraph wrapped to a neighbouring page's measure, which is far
        /// more visible than the orphan it was avoiding.
        /// </para>
        /// <para>
        /// So the decisions are taken in <b>one final layout</b>, entered once the loop has settled
        /// (<see cref="HtmlContainerInt.PageWidthsSettled"/>). There is no feedback there: every width in
        /// that layout comes from the settled assignment, and nothing runs afterwards to be disturbed by what
        /// the corrections move. A document without per-page horizontal margins has no such loop and nothing
        /// provisional, so both minimums apply from its first pass, as they always have.
        /// </para>
        /// <para>
        /// The same reasoning as the <see cref="HtmlContainerInt.IsFragmenting"/> gates: a decision taken
        /// against coordinates the box does not end up at is not a decision. <c>widows</c>' <b>per-line</b>
        /// correction is gated for exactly the same reason — it re-runs a pass, so it moves content across a
        /// boundary the loop has yet to settle. The whole-box push is unaffected: it runs after the box is
        /// complete and does not change any box's width.
        /// </para>
        /// </remarks>
        private bool OrphansAndWidowsMayMoveABreak => HtmlContainer is { PageWidthsSettled: true };

        /// <summary>
        /// Lays this box's absolutely positioned and page-floated children out again, for an engine that narrowed
        /// its own inline extent while filling fragmentainers and so resolved them against the wrong
        /// containing block.
        /// </summary>
        /// <remarks>
        /// Left/right floats are left where the fill placed them: a float belongs to the column box it appears
        /// in (<see href="https://www.w3.org/TR/css-multicol-1/#mci">css-multicol-1 §2</see>), so it was resolved
        /// against exactly the extent this pass would take away. Laying it out again at the container's own
        /// width put a <c>float: right</c> at the container's right edge, in the last column, whichever
        /// column it was in. A page float (<c>float: top</c>/<c>bottom</c>) is resolved against the container's
        /// own width - unless it is <c>float-reference: column</c>, which was laid out in its column and is
        /// left there.
        /// </remarks>
        internal async ValueTask LayoutOutOfFlowChildrenAgain(Canvas g)
        {
            foreach (var childBox in Boxes)
            {
                if ((childBox.IsAbsolutelyPositioned || childBox.IsPageFloated) && childBox.DerivedStyle.ActualDisplay != Keywords.None)
                {
                    // A page float resolved against the column it sits in was already laid out there, at
                    // that column's width and inline position; laying it out again at this container's own
                    // would move it out of its column.
                    if (childBox.IsPageFloated && HtmlContainer!.IsColumnScopedPageFloat(childBox, this)) continue;

                    await LayoutBlockChild(g, childBox);
                }
            }
        }

        /// <summary>
        /// Runs the block-children loop for a layout engine that drives fragmentainers of its own, so it
        /// fills each one through the same path ordinary block flow does rather than a parallel copy.
        /// </summary>
        /// <remarks>
        /// The multi-column engine is the caller: a column is a fragmentainer
        /// (<see href="https://www.w3.org/TR/css-break-3/#fragmentainer">§2</see>), and filling one is
        /// exactly "lay out children until one does not fit, then record where to pick up". Everything
        /// that makes that work — the resumption record, the keep-with-next restart, a child's own break
        /// before it — is this loop's, and duplicating it is how the two would drift apart.
        /// </remarks>
        internal ValueTask<bool> FillFragmentainerWithBlockChildren(Canvas g, BreakToken? resume) =>
            LayoutBlockChildren(g, resume);

        /// <summary>
        /// Whether <paramref name="child"/> is a box the in-flow content of a fragmentainer does not count: out of flow, or
        /// not rendered at all (<c>display: none</c>, or the whitespace between two boxes). The multi-column engine filters its
        /// children the same way.
        /// </summary>
        private static bool TakesNoPartInTheFlow(CssBox child) =>
            child.IsExcludedFromFlow
            || child.DerivedStyle.ActualDisplay == Keywords.None
            || (child.HtmlTag is null && child.IsSpaceOrEmpty);

        /// <summary>
        /// Whether every box from this one up to <paramref name="root"/> is laid out in a block's own flow, so that a child of this box
        /// starts at the top of the column when the column's content does. A table cell, grid or flex container, or an inline-level box
        /// in the chain places its content by rules of its own (a cell's content sits below the row's top, a grid item below its track's),
        /// and the column top is then not where a child of it begins (#2320).
        /// </summary>
        private bool IsPlainBlockFlowUpTo(CssBox? root)
        {
            var box = this;

            while (box is not null && !ReferenceEquals(box, root))
            {
                if (box.DerivedStyle.ActualDisplay is not (Keywords.Block or Keywords.ListItem or Keywords.FlowRoot)) return false;
                box = box.ParentBox;
            }

            return box is not null;
        }

        private async ValueTask<bool> LayoutBlockChildren(Canvas g, BreakToken? resume)
        {
            var resumeAt = resume as BlockBreakToken;
            var start = resumeAt?.ResumeChildIndex ?? 0;

            // Floats a column before this one could not hold are laid out first, at the top of the column now being filled.
            if (resumeAt is null)
            {
                DeferredFloats = null;
                DeferredFloatsOnly = false;
            }
            else if (DeferredFloats is { Count: > 0 } carried
                     && HtmlContainer is { IsFragmenting: true, CurrentFragmentainer: { HasOwnBand: true } carriedColumn })
            {
                var onlyTheFloats = DeferredFloatsOnly;
                DeferredFloats = null;
                DeferredFloatsOnly = false;

                PassRewind.RollBackTo(null, carried);

                var carriedHere = new List<CssBox>();
                CarriedFloatsInThisColumn = carriedHere;

                foreach (var floated in carried)
                {
                    floated._resumeTopOverride = ContentTopOfTheContainingBlockIn(carriedColumn, floated.ContainingBlock);
                    await LayoutBlockChild(g, floated);
                    carriedHere.Add(floated);

                    // One that still breaks continues in the column after this one, from the record it left.
                    if (floated.PendingBreakToken is { } floatToken)
                    {
                        PendingBreakToken = new BlockBreakToken(
                            this, floatToken.ResumeSlotIndex, Boxes.IndexOf(floated), floatToken, IsBreakBefore: false, null);
                        return true;
                    }
                }

                if (onlyTheFloats) return false;
            }

            List<CssBox>? deferredFloats = null;

            // An outside ::marker is not one of this box's block children: it is positioned beside the item's
            // principal block box rather than in its flow (CSS 2.1 §12.5.1), by the one call
            // CssBox.LayoutOutsideMarker makes. It reaches this loop only for a list item whose content is
            // block-level, where nothing wraps it into an anonymous block (DomParser.JoinsTheInlineRun); the
            // inline flow, which is where it sits for every other item, skips it for the same reason
            // (CssLayoutEngine.FlowBox). Stepping `start` over it as well as the loop keeps the resumption
            // record with the first child this loop actually lays out - the marker is Boxes[0], so a record
            // naming index 0 would otherwise be consumed by a child that is passed over and lost.
            while (start < Boxes.Count && IsOutsideMarker(Boxes[start])) start++;

            // One restart per run head per loop, so a run whose members keep reaching the same
            // conclusion cannot cycle.
            HashSet<int>? restartedHeads = null;

            // The pass's own resumption record is consumed the first time the child it names is laid out.
            // A restart at that same index re-*places* that child, and applying the record again would tell
            // it to continue a flow it is about to lay out afresh: it would keep the line boxes an earlier
            // fragmentainer produced and re-finalize them from the resumed index, which is the duplicate-key
            // failure CssLineBox.AssignRectanglesToBoxes reports. Reachable whenever the restart head is the
            // resumed child itself - which §3.1 propagation makes ordinary, since the container that travels
            // is the very box the pass resumed into.
            var resumeConsumed = false;
            var inFlowChildPlacedByThisFill = false;

            _canRestartChildLoop = true;

            try
            {
                for (var i = start; i < Boxes.Count; i++)
                {
                    var childBox = Boxes[i];

                    if (IsOutsideMarker(childBox)) continue;

                    // A position: running() child (css-gcpm-3) is removed from normal flow entirely - it
                    // is never placed here (no Location/ActualBottom/content layout this generation), only
                    // registered as the current occupant of its name so a page margin box's own, later,
                    // content: element() layout pass (RunningElementLayout) can find and re-lay it out for
                    // real. Every reader that walks Boxes for flow purposes (sibling lookups, printable-
                    // content detection, break propagation, the flex/grid/columns item-collection filters)
                    // must exclude CssBox.IsRunningPositioned the same way it already excludes display:none.
                    if (childBox.IsRunningPositioned)
                    {
                        childBox.RegisterAsRunningElement(this);
                        continue;
                    }

                    // Only the child the previous pass stopped at resumes; everything after it is laid out
                    // from the start, having never been reached.
                    if (i == start && resumeAt is not null && !resumeConsumed)
                    {
                        resumeConsumed = true;
                        childBox.ResumeAt(
                            resumeAt.ChildToken,
                            resumeAt.ResumeTopOverride ?? ColumnTopForTheChildThisFillBeginsAt(resumeAt, childBox));
                    }

                    // A column fill that resumed onto a float: everything in flow before the float was laid out in an
                    // earlier column, so the first in-flow child after it has no previous sibling in this one. Derived from
                    // the sibling it did have (ResolveBlockChildOffset), it was placed where that sibling ended - in the column
                    // the fill had left - and the text of the child was drawn nowhere.
                    // A float after the resumed one has no better reference either: placed from its previous in-flow sibling, it
                    // landed where that paragraph ended in the column left behind (#2319). It gets the column top as well, and
                    // only an in-flow child ends the stretch of boxes that need it.
                    if (resumeConsumed
                        && i > start
                        && !inFlowChildPlacedByThisFill
                        && (childBox.IsFloated || !TakesNoPartInTheFlow(childBox))
                        && childBox._resumeTopOverride is null
                        && Boxes[start].IsExcludedFromFlow
                        && HtmlContainer is { IsFragmenting: true, CurrentFragmentainer: { HasOwnBand: true } resumedColumn }
                        && IsPlainBlockFlowUpTo(resumedColumn.ContextRoot))
                    {
                        childBox._resumeTopOverride = ContentTopOfTheContainingBlockIn(resumedColumn, childBox.ContainingBlock);
                        childBox._resumeTopOverrideStatedIn = HtmlContainer.LayoutGeneration;
                    }

                    if (!TakesNoPartInTheFlow(childBox)) inFlowChildPlacedByThisFill = true;

                    // This frame places the child and then hands it its own content — the offset is
                    // appended by the loop rather than assigned by the child (see LayoutBlockChild).
                    await LayoutBlockChild(g, childBox);

                    if (_cursorToRestoreAfterFloat is { } restoring && ReferenceEquals(restoring.Float, childBox))
                    {
                        _cursorToRestoreAfterFloat = null;
                        HtmlContainer?.CurrentFragmentainer?.StepBackTo(restoring.Slot);
                    }

                    // A float whose margin box does not fit below what the column already holds moves to the top of the next
                    // column; the in-flow content after it keeps filling this one. A float with nothing above it, or one taller
                    // than any column, has nowhere better to be and stays.
                    if (i > start
                        && childBox.IsFloated
                        && childBox.DerivedStyle.ActualDisplay != Keywords.None
                        && childBox.PendingBreakToken is null
                        && HtmlContainer is { IsFragmenting: true, CurrentFragmentainer: { HasOwnBand: true } floatColumn }
                        && childBox.ActualBottom + childBox.ActualMarginBottom > floatColumn.BandBottom
                        && childBox.ActualBottom - childBox.Location.Y + childBox.ActualMarginTop + childBox.ActualMarginBottom
                            <= floatColumn.BandBottom - floatColumn.BandTop)
                    {
                        deferredFloats ??= [];
                        deferredFloats.Add(childBox);
                        DeferredFloats = deferredFloats;
                        continue;
                    }

                    if (_requestedChildRestart is { } restart)
                    {
                        _requestedChildRestart = null;

                        if (TryRestartAt(restart, start, i, ref restartedHeads, out var resumeFrom))
                        {
                            i = resumeFrom - 1;
                            continue;
                        }

                        // Nothing could be re-run, so the decision has to be carried out the other way.
                        TranslateForEarlyBreak(restart);
                    }

                    // A forced page break raised inside a nested fragmentainer escapes it (§3.1). Asked
                    // before every column question below, because it is the one break the container being
                    // filled may not answer: its own columns are all on the page the break is leaving, so
                    // converting it into a column break - which is what each of those arms would do - is
                    // honouring half of a stated choice. Every link the record passes through while still
                    // inside a nested fragmentainer carries the mark, so a container reads it whatever
                    // depth below itself the break was raised at, and a nested container hands it to the
                    // one enclosing it.
                    //
                    // Asked only while such a fragmentainer is being filled. Once the record is out of the
                    // last of them the mark names nothing - no page-grid site reads it - and intercepting
                    // here would skip the two arms below that a page-context loop does have answers for.
                    //
                    // Gated on IsFragmenting as well as HasOwnBand: a column context nested inside a scope
                    // that cannot record a break at all - the no-progress recovery's suppressed pass being
                    // the case that found it (#423) - would otherwise still intercept this and hand back a
                    // token nothing above it ever reads, silently dropping whatever content it named.
                    if (HtmlContainer is { IsFragmenting: true }
                        && HtmlContainer.CurrentFragmentainer is { HasOwnBand: true }
                        && EscapingBreakBefore(childBox, i) is { } escaping)
                    {
                        PendingBreakToken = escaping;
                        return true;
                    }

                    // §3.1's `column` forced break, and §3.2's `avoid-column`. Both are questions about the
                    // fragmentainer being filled, so both are asked here, where a column is what that is -
                    // and both are answered the same way, by breaking *before* the child, because a column
                    // has no coordinate of its own to place a box at.
                    //
                    // The `i > start` guard is what keeps both decisions terminating, and it is exactly
                    // the guard the column-overflow arm below already uses: a child moved to the next
                    // column becomes the child that column's fill *starts* at, so the question is not put
                    // to it a second time. A box that asks not to be broken and does not fit a whole
                    // column is therefore split rather than walked from column to column - §4.3's fourth
                    // tier, where the constraint is given up rather than acted on pointlessly.
                    // css-multicol-1 §3's column-span: all - a direct child of the multi-column container
                    // that establishes the very column context being filled, so a break falls before it
                    // exactly as a forced column break would, but for CssLayoutEngineColumns to read
                    // differently: not "open the next column of this run", but "this run ends here; lay the
                    // spanning box out at the container's own width, then start a fresh run after it". A
                    // deeper descendant marked column-span:all is deliberately not recognized here - only
                    // the box whose own loop is directly inside the fill (this == ContextRoot) asks the
                    // question, matching this engine's existing atomic-per-top-level-child model. Gated on
                    // EstablishesMultiColumnContext too: column-span has no effect outside a multi-column
                    // container (css-multicol-1 §3), and HasOwnBand alone does not say which kind of
                    // fragmentainer this is - a table row context could otherwise misread it.
                    //
                    // Checked before the ordinary forced-column-break/avoid-column arm below, not after:
                    // a column-span:all child that also happens to carry break-before:column or
                    // break-inside:avoid-column must still end this run rather than being pushed into
                    // "the next column of this run", which is the answer that arm would otherwise give it.
                    if (i > start
                        && EstablishesMultiColumnContext
                        && HtmlContainer is { IsFragmenting: true }
                        && HtmlContainer.CurrentFragmentainer is { HasOwnBand: true } spanContext
                        && ReferenceEquals(this, spanContext.ContextRoot)
                        && childBox.ColumnSpan.Value == ColumnSpanMode.All)
                    {
                        PendingBreakToken = new BlockBreakToken(
                            this, spanContext.SlotIndex, i, null, IsBreakBefore: true, null,
                            IsColumnSpanHandoff: true);
                        return true;
                    }

                    if (i > start
                        && HtmlContainer is { IsFragmenting: true }
                        && HtmlContainer.CurrentFragmentainer is { HasOwnBand: true } columnContext
                        && (ForcedColumnBreakFallsBefore(childBox) || AvoidsBreakingAcrossThisColumn(childBox)))
                    {
                        // No target: every column of a container begins at the same block-axis coordinate,
                        // and the columns engine restates the record in the next column's terms
                        // (CssLayoutEngineColumns.ResumeInTheNextColumn).
                        PendingBreakToken = new BlockBreakToken(
                            this, columnContext.SlotIndex, ColumnBreakFallsBefore(i, start, childBox, columnContext),
                            null, IsBreakBefore: true, null);
                        return true;
                    }

                    // The mirror case: childBox itself is the column-span:all box, laid out here because
                    // it is what this fill actually began at (i == start) - a leading span, or one this
                    // container is resuming straight into. The check above never fires for it (i == start,
                    // not i > start), so nothing else stops this loop from walking straight past it into
                    // whatever ordinary content follows, laid out at its full width rather than the
                    // multi-column run's own. Ends the flow immediately after it instead, so the caller
                    // opens a fresh run - at the resolved column geometry - for what comes next.
                    //
                    // Gated on childBox.PendingBreakToken being null: a span whose own content does not
                    // fit this fragmentainer already has a pending record of its own, naming where *it*
                    // continues - overwriting that here instead of falling through to the ordinary
                    // propagation arm below would silently drop everything from that point on, since
                    // nothing else carries the discarded record forward.
                    if (i == start
                        && i + 1 < Boxes.Count
                        && EstablishesMultiColumnContext
                        && childBox.ColumnSpan.Value == ColumnSpanMode.All
                        && childBox.PendingBreakToken is null
                        && HtmlContainer is { IsFragmenting: true }
                        && HtmlContainer.CurrentFragmentainer is { HasOwnBand: true } afterSpanContext
                        && ReferenceEquals(this, afterSpanContext.ContextRoot))
                    {
                        PendingBreakToken = new BlockBreakToken(
                            this, afterSpanContext.SlotIndex, i + 1, null, IsBreakBefore: true, null,
                            IsColumnSpanHandoff: true);
                        return true;
                    }

                    if (childBox.PendingBreakToken is { } childToken)
                    {
                        // css-break-3 §3.1 propagation: a break before a container's own first in-flow
                        // child is the break point before the container, so the container travels with it
                        // instead of being left spanning the boundary with an empty stub of its chrome on
                        // the page its content just left.
                        //
                        // This is also the only place the keep-with-next run for such a break can be
                        // collected: the run's members are siblings of the container, so they are in *this*
                        // box's Boxes and nowhere reachable from the box that actually broke.
                        if (i > start && EarlyBreak.NamesAPropagatingBreakBefore(childToken, childBox))
                        {
                            var propagatedTop = ((BlockBreakToken)childToken).ResumeTopOverride;

                            if (propagatedTop is { } runTarget
                                && HtmlContainer?.CurrentFragmentainer is not { HasOwnBand: true }
                                && EarlyBreak.Discover(childBox, runTarget, EarlyBreakReason.KeepWithNext)
                                    is { KeepWithNextRun.Count: > 0 } pull
                                && TryRestartAt(pull, start, i, ref restartedHeads, out var pulledFrom))
                            {
                                i = pulledFrom - 1;
                                continue;
                            }

                            PendingBreakToken = new BlockBreakToken(
                                this, childToken.ResumeSlotIndex, i, null, IsBreakBefore: true, propagatedTop);
                            return true;
                        }

                        // A child that kept too few lines here to satisfy its own orphans minimum - none
                        // at all being the degenerate case - has the break fall *before* it rather than
                        // inside it (§5.4, §4.4), so those lines travel with the rest of its content
                        // instead of being stranded at the foot of the fragmentainer being left.
                        // Nothing above it in this fragmentainer means moving it cannot help: it would keep
                        // the same too-few lines at the top of the next one, and ask again. That is the
                        // ladder's fourth tier (see BreakRelaxation) - the constraint is given up rather than
                        // acted on pointlessly - and it is what keeps a band too small for `orphans` lines
                        // from walking the box down the document.
                        if (KeepsFewerLinesThanOrphans(childToken, childBox) && i > start
                            && OrphansAndWidowsMayMoveABreak
                            && HtmlContainer!.MeasureIsSharedBetween(
                                HtmlContainer.SlotStartingAt(childBox.Location.Y),
                                childToken.ResumeSlotIndex)
                            && !childBox._orphansBreakTaken
                            && HasRoomAboveInThisFragmentainer(childBox))
                        {
                            childBox._orphansBreakTaken = true;

                            // The target has to travel with the break. A break-before whose top is left to
                            // be re-derived places the child at its natural position again - which for a box
                            // that kept a line or two is still inside the fragmentainer being left, so the
                            // resumed pass reaches the same conclusion and the driver's no-progress backstop
                            // is what ends it. Flush at the destination's content top, per §5.2: the margin
                            // adjoining an unforced break is truncated - which is what the band the record
                            // names begins at.
                            var orphanTarget = BlockConstraint
                                .AtSlot(HtmlContainer!, this, childToken.ResumeSlotIndex)
                                .AbsoluteBandTop;

                            // And a run chained to it by `avoid` travels too, exactly as it does when the
                            // epilogue's own orphans/widows mover relocates the box: the reason the break
                            // moved is different, but "do not strand the heading above it" is the same
                            // requirement (§3.1), and this is the only level the run's members are siblings
                            // at.
                            if (HtmlContainer.CurrentFragmentainer is not { HasOwnBand: true }
                                && EarlyBreak.Discover(childBox, orphanTarget, EarlyBreakReason.OrphansWidows)
                                    is { KeepWithNextRun.Count: > 0 } orphanPull
                                && TryRestartAt(orphanPull, start, i, ref restartedHeads, out var orphanFrom))
                            {
                                i = orphanFrom - 1;
                                continue;
                            }

                            // A column has no lower coordinate to pull the run to, so the break is stated before
                            // the run's head instead, and whoever resumes lays the run out with the content: the
                            // next column, or the next page when this was the last column. The child kept too few
                            // lines to measure, so there is no fit test; the destination begins empty.
                            if (HtmlContainer.CurrentFragmentainer is { HasOwnBand: true } orphanColumn
                                && RunHeadAfter(childBox, start) is { } orphanHead)
                            {
                                PendingBreakToken = new BlockBreakToken(
                                    this, orphanColumn.SlotIndex, orphanHead, null, IsBreakBefore: true, null);
                                return true;
                            }

                            PendingBreakToken = new BlockBreakToken(
                                this, childToken.ResumeSlotIndex, i, null, IsBreakBefore: true, orphanTarget);
                            return true;
                        }

                        PendingBreakToken = new BlockBreakToken(
                            this, childToken.ResumeSlotIndex, i, childToken, IsBreakBefore: false, null);
                        return true;
                    }

                    // Filling a fragmentainer of its own - a column - means a child that does not fit
                    // starts the next one. On the page grid nothing asks this: a block whose content is
                    // inline stops at the line that does not fit and records its own token, and one that
                    // does not (an explicit height, a replaced element) simply overflows the page. A
                    // column cannot afford that second answer; not flowing on is the whole point of it.
                    //
                    // Only a child with something above it in this column may move: one that overflows a
                    // column it already starts has nowhere better to be, and breaking before it would ask
                    // the same question of every column in turn.
                    if (i > start
                        && childBox.PlacesItselfAsBlockBox
                        && !childBox.IsOutOfFlow
                        && childBox.DerivedStyle.ActualDisplay != Keywords.None
                        && HtmlContainer is { IsFragmenting: true }
                        && HtmlContainer.CurrentFragmentainer is { HasOwnBand: true } columnBand
                        && childBox.ActualBottom > columnBand.BandBottom)
                    {
                        PendingBreakToken = new BlockBreakToken(
                            this, columnBand.SlotIndex, ColumnBreakFallsBefore(i, start, childBox, columnBand),
                            null, IsBreakBefore: true, null);
                        return true;
                    }

                    if (childBox.RequestedBreakBeforeTop is { } childTop)
                    {
                        // The child cannot name itself in a token - only this box knows its index - so it
                        // asked, and this is where the ask becomes a link in the chain. The slot travels up
                        // unchanged: every link in a chain resumes in the same fragmentainer.
                        PendingBreakToken = new BlockBreakToken(
                            this, childBox.RequestedBreakBeforeSlot, i, null, IsBreakBefore: true, childTop);
                        return true;
                    }

                    // On the page grid, unlike a column (above), a child that has genuinely finished -
                    // no break requested at any level above - but whose own bottom still lands past the
                    // fragmentainer the pass opened with (css-break-3 §2 monolithic content with nowhere
                    // better to be; an explicit height; or simply enough accumulated content, table rows,
                    // or line boxes that it was never asked a single crossing question anywhere on the
                    // way) is left exactly where it is. But the siblings the loop places after it now flow
                    // into whatever band follows, with no break ever recording that crossing - #435's
                    // shape one level up from a word's own unbreakable overflow.
                    //
                    // Safe once (not before) the straddle predicate itself asks the fragmentainer being
                    // filled rather than the page grid (#435 stage 2): before that landed, stepping here
                    // for every child - rather than only genuinely monolithic ones - corrupted which slot
                    // the emitter attributed the whole pass to for a child whose position was merely
                    // *inherited* from an already-exempt ancestor (the document root's own margin, which
                    // collapses through html/body/div with no crossing ever decided for any of them) -
                    // regressing a margin-truncation fixture from one fragmentainer to six. Once the
                    // predicate agrees with the cursor, that inherited position is exactly as real as any
                    // other, and the narrower monolithic-only gate instead left an ordinary tall filler
                    // (no break of its own to take, but a bottom past the page it started on) leaving the
                    // cursor stale for whatever follows it.
                    if (!childBox.IsOutOfFlow
                        && childBox.DerivedStyle.ActualDisplay != Keywords.None
                        && HtmlContainer?.CurrentFragmentainer is { HasOwnBand: false }
                        // Content past a capped scroll container's cap flows on without ending the pass.
                        && !Fragmentation.CappedScrollContainer.IsPastCap(this, childBox.Location.Y))
                    {
                        HtmlContainer.CurrentFragmentainer.StepOverTo(HtmlContainer.SlotEndingAt(childBox.ActualBottom));
                    }
                }

                // Every child was placed, but a float is still owed a column: the record names it alone.
                if (deferredFloats is not null && HtmlContainer?.CurrentFragmentainer is { HasOwnBand: true } lastColumn)
                {
                    DeferredFloatsOnly = true;
                    PendingBreakToken = new BlockBreakToken(
                        this, lastColumn.SlotIndex, Boxes.IndexOf(deferredFloats[^1]), null, IsBreakBefore: true, null, OwesOnlyDeferredFloats: true);
                    return true;
                }
            }
            finally
            {
                _canRestartChildLoop = false;
                _requestedChildRestart = null;
                _cursorToRestoreAfterFloat = null;
            }

            return false;
        }

        /// <summary>
        /// The box-level counterpart of <see cref="CssLayoutEngine.CreateVerticalLineBoxes"/>: stacks each
        /// in-flow block-level child along this vertical-writing-mode box's own block axis (physical X -
        /// right to left for <c>vertical-rl</c>, left to right for <c>vertical-lr</c>), using
        /// <see cref="WritingModeFrame"/> the same way that sibling method stacks words along it. A child's
        /// own content layout is left completely untouched - it runs its own, independent
        /// <see cref="LayoutContents"/> dispatch, driven by its own <see cref="WritingMode"/>, so an
        /// orthogonal-flow child (one whose own writing-mode differs from this box's) needs no special case
        /// for its own content layout at all - this loop only ever reads back its resulting physical width
        /// and treats it as one atomic
        /// unit, exactly the way an already-laid-out word is treated as atomic above. Its <b>outer width</b>
        /// is a different matter for such a child when it is auto: <see cref="ResolveOwnInlineSize"/> gives
        /// every child ordinary stretch-to-containing-block sizing, which is wrong specifically for an
        /// orthogonal, auto-width, non-replaced block child (per
        /// <see href="https://www.w3.org/TR/css-writing-modes-4/#orthogonal-flows">CSS Writing Modes 4
        /// §4.3</see>, such a child is sized by shrink-to-fit instead) - the child loop below corrects that
        /// one child before laying out its content.
        /// </summary>
        /// <remarks>
        /// Mirrors <see cref="CssLayoutEngine.CreateVerticalLineBoxes"/>'s own scope in one respect (see
        /// the no-vertical-writing-mode-layout accepted gap): every child sits at the same cross-axis
        /// (inline-axis) start - so there is no cross-axis wrapping. Adjoining margins between stacked
        /// siblings - and between this box's own block-start/block-end edge and its first/last stacked
        /// child - DO really collapse per CSS2.1 §8.3.1 (issue #776), via
        /// <see cref="FoldOwnAdjoiningBlockStartMargins"/>/<see cref="IsBlockAxisMarginCollapseThrough"/>/
        /// <see cref="FoldOwnTrailingBlockMargin"/> - the same primitives <see cref="CollapsedMarginBefore"/>
        /// and <see cref="MarginBottomCollapse"/> use for ordinary <c>horizontal-tb</c> block flow,
        /// generalized to read each box's own block-start/block-end physical side via
        /// <see cref="LogicalPropertyResolver"/> instead of assuming physical top/bottom. The child loop
        /// below always places each child flush against <see cref="CssBox.ClientTop"/>, growing down,
        /// exactly as <c>direction: ltr</c> wants - the only placement possible before a child's own
        /// cross-axis extent (height) is known, since unlike its block-axis extent (width, resolved up
        /// front by <see cref="ResolveOwnInlineSize"/>) a normal or orthogonal child's height generally
        /// isn't knowable until its own content lays out. Where
        /// <see cref="WritingModeFrame.InlineStartIsBottom"/> (<c>direction: rtl</c>) actually wants the
        /// physical bottom instead, every stacked child collected below is handed to
        /// <see cref="_pendingCrossAxisRtlReflection"/> for <see cref="PerformLayoutEpilogue"/> to reflect
        /// afterward, once this box's own height is truly final (see that field's own remarks for why it
        /// can't happen here) - the same "lay out everything forward, then reflect once the far edge is
        /// known" shape <see cref="CssLayoutEngineTable.ReflectRowAxisForVerticalRl"/> already uses for a
        /// <c>vertical-rl</c> table's own row axis, one axis over. A float is placed by
        /// <see cref="PlaceVerticalFloat"/> (line-relative: the physical top or bottom, issue #796) and a
        /// <c>clear</c> on a stacked child is answered along the block axis; absolutely/fixed-positioned
        /// children are routed through the ordinary <see cref="LayoutBlockChild"/> path unchanged. None of
        /// them takes part in the reflection or in margin collapse - per CSS2.1 §8.3.1 an out-of-flow box's
        /// margin never adjoins anything.
        /// </remarks>
        private async ValueTask LayoutVerticalBlockChildren(Canvas g)
        {
            var clientTop = ClientTop;
            var frame = WritingModeFrame.For(this);

            var widthIsAuto = !CssValueParser.IsValidLength(Width);

            // Inside a multi-column strip the inline extent is the strip's, definite whatever the height says.
            var stripExtent = StripInlineExtent;
            var heightIsAuto = stripExtent is null && !CssValueParser.IsValidLength(Height);

            double logicalBlockOffset = 0;
            var maxCrossExtent = clientTop;
            List<CssBox>? stackedChildren = frame.InlineStartIsBottom ? [] : null;

            // Issue #776: the running adjoining-margin set still open from a run of trailing
            // self-collapsing siblings (or, before the first real child is placed, empty) - carried
            // forward one iteration at a time rather than walked backward per child the way
            // FoldMarginsPrecedingChild does, since this loop (unlike ordinary, resumable/fragmentable
            // block flow) is a single monolithic forward pass with no per-child pagination to re-derive
            // positions against.
            var pendingGroup = new AdjoiningMarginSet();
            var hasPrecedingSibling = false;
            List<VerticalFloatPlacement>? placedFloats = null;
            List<(CssBox Box, double InlineFromBottom)>? bottomFloats = null;

            foreach (var earlier in Boxes)
            {
                earlier.VerticalFloatOccupancy = null;
            }

            foreach (var childBox in Boxes)
            {
                if (IsOutsideMarker(childBox)) continue;

                if (childBox.IsRunningPositioned)
                {
                    childBox.RegisterAsRunningElement(this);
                    continue;
                }

                if (childBox.DerivedStyle.ActualDisplay == Keywords.None) continue;

                if (childBox.IsFloated)
                {
                    // A float sits at the current block-axis position and slides along the inline axis to the
                    // line-left (top) or line-right (bottom) side - see PlaceVerticalFloat.
                    await PlaceVerticalFloat(g, childBox, frame, clientTop,
                        logicalBlockOffset + (hasPrecedingSibling ? pendingGroup.CollapsedValue : 0),
                        placedFloats ??= [], bottomFloats ??= [], heightIsAuto ? null : CssLayoutEngine.DefiniteContentHeight(this));
                    continue;
                }

                if (childBox.IsOutOfFlow)
                {
                    // Absolute/fixed positioning inside a vertical box's block content is not made
                    // block-axis-aware - routed through the same ordinary, physical-Y-oriented machinery every
                    // other block child already uses, rather than left entirely unlaid-out.
                    await LayoutBlockChild(g, childBox);
                    continue;
                }

                // §8.3.1's adjoining-margin set for this child's leading edge: either an ancestor's own
                // lookahead already resolved it (this child is a non-anchor member of a shared
                // first-in-flow-child chain - see FoldOwnAdjoiningBlockStartMargins's own remarks, same
                // override CollapsedMarginBefore consumes for ordinary horizontal-tb flow), or this
                // child's own block-start margin (and, transitively, its own first-in-flow-child chain)
                // folds into whatever is still open from a preceding run of self-collapsing siblings.
                // Kept open (not just its .CollapsedValue) past this point: if this child turns out to be
                // self-collapsing itself (checked once its width is known, below), its own trailing margin
                // joins this SAME set rather than starting a fresh one - CSS2.1 §8.3.1 folds a
                // self-collapsing box's leading and trailing margins into one shared adjoining set with
                // whatever precedes and follows it, not two separately-resolved pairs.
                var startSide = frame.BlockStartIsRight ? PhysicalSide.Right : PhysicalSide.Left;
                var endSide = frame.BlockStartIsRight ? PhysicalSide.Left : PhysicalSide.Right;

                var group = hasPrecedingSibling ? pendingGroup : new AdjoiningMarginSet();
                var ownEndMargin = frame.BlockStartIsRight ? childBox.ActualMarginLeft : childBox.ActualMarginRight;

                // Always folded (even when an override below supersedes it for THIS child's own
                // position) - `group`'s true collapsed value is still what a self-collapsing child needs
                // to hand off to whatever comes after it in THIS frame, a genuinely different question
                // from "where does this child itself sit relative to its own parent" (see the override
                // branch's own remarks).
                childBox.FoldOwnAdjoiningBlockStartMargins(ref group, startSide);

                double startMargin;
                if (!hasPrecedingSibling && childBox.TryTakeGroupBlockStartMarginOverride(out var overrideValue))
                {
                    // An ancestor's own lookahead already resolved this child's TRUE position relative to
                    // ITS OWN parent (0 - flush - since the full collapsed value was already spent
                    // positioning that ancestor one or more levels up, per FoldOwnAdjoiningBlockStartMargins's
                    // own remarks). group's freshly-recomputed value above is only this child's OWN
                    // isolated view (it can't see the ancestor's larger chain) and would be wrong to use
                    // for the child's own position here - but it's still the right value to keep folding
                    // forward into for a following sibling, so `group` itself is left as computed.
                    startMargin = overrideValue;
                }
                else
                {
                    startMargin = group.CollapsedValue;
                }

                // CSS 2.1 section 9.5.2 along the block axis: `clear` puts this box's block-start border edge
                // at the block-end outer edge of the floats it clears (line-left/line-right, per Writing Modes 4
                // section 7.5). Clearance inhibits margin collapsing, so the open group is spent by it.
                if (placedFloats is not null && childBox.EffectiveClear != ClearMode.None
                    && ClearanceEdge(placedFloats, childBox.EffectiveClear) is { } clearanceEdge
                    && clearanceEdge > logicalBlockOffset + startMargin)
                {
                    startMargin = clearanceEdge - logicalBlockOffset;
                    group = new AdjoiningMarginSet();
                    childBox.FoldOwnAdjoiningBlockStartMargins(ref group, startSide);
                }

                var marginBoxBlockStart = frame.ToPhysical(0, logicalBlockOffset);

                var childWidth = await ResolveVerticalChildBlockSize(g, childBox, frame, logicalBlockOffset, clientTop);

                var trueX = frame.BlockStartIsRight
                    ? marginBoxBlockStart.X - startMargin - childWidth
                    : marginBoxBlockStart.X + startMargin;

                childBox.Location = new PaintPoint(trueX, clientTop);
                childBox.ActualBottom = clientTop;

                // A vertical block child of a column's content stretches across the same strip.
                // A column-span: all child stretches across every column's inline extent instead.
                childBox.StripInlineExtent = stripExtent is { } stripInline && childBox.WritingMode.Value.IsVertical()
                    ? Math.Max(1, (ColumnsFullInlineExtent is { } fullInline && childBox.ColumnSpan.Value == ColumnSpanMode.All
                            ? fullInline
                            : stripInline) - childBox.ActualPaddingTop - childBox.ActualPaddingBottom
                        - childBox.ActualBorderTopWidth - childBox.ActualBorderBottomWidth)
                    : null;

                await childBox.LayoutContentAtItsAssignedPosition(g);

                // A same-writing-mode, non-orthogonal child (excluded from the fit-content branch above)
                // reaches its own auto-width shrink - if it has one - only now, inside its own content
                // layout: e.g. an inline-only child dispatches to CreateVerticalLineBoxes, which calls
                // ShrinkAutoWidthTo on itself. `childWidth` above was captured from ResolveOwnInlineSize's
                // pre-content-layout (stretch-to-available) estimate, so it's stale once that shrink has
                // run - re-read the child's now-true width so the accumulator below reflects what the
                // child actually occupies. No Location.X correction is needed here even for vertical-rl:
                // the child's own recursive ShrinkAutoWidthTo already captured ITS OWN pre-shrink
                // ActualRight (this child's block-start edge, placed above) as ITS anchor and moved its
                // own Location.X against it - re-deriving Location.X again here from the placeholder
                // childWidth would double-apply that same shift on top of an already-correct position.
                childWidth = childBox.ActualRight - childBox.Location.X;

                // IsBlockAxisMarginCollapseThrough mirrors IsMarginCollapseThrough's own recursive
                // "self-collapsing empty box" definition, gated on this child's already-resolved
                // block-axis extent rather than a Width style token (see that method's own remarks for
                // why: width:auto stretches rather than shrinks in this engine, unlike height:auto).
                if (childBox.IsBlockAxisMarginCollapseThrough(childWidth))
                {
                    // A self-collapsing child contributes no real thickness, and startMargin (this
                    // child's own placeholder position, using whatever partial group value was known so
                    // far) is deliberately NOT added to logicalBlockOffset here - both of its own margins
                    // (leading already folded into `group` above, trailing folded here) stay part of the
                    // SAME open group for whatever follows, so the group's true, fully-collapsed value is
                    // "spent" exactly once, by the next real child (or this box's own trailing edge,
                    // below), rather than once per self-collapsing child in a run (mirrors
                    // FoldMarginsPrecedingChild's own self-collapsing walk-back, which measures a
                    // following box from the last REAL anchor, not from each self-collapsing box in
                    // between).
                    //
                    // FoldSelfCollapsingBlockMargins, not just ownEndMargin: a self-collapsing child's own
                    // FoldOwnAdjoiningBlockStartMargins call above only walked its first-in-flow-child
                    // chain, missing a second (or later) self-collapsing SIBLING descendant - the whole
                    // self-collapsing subtree's margins (every descendant, not just the first-child chain)
                    // must join this same set per CSS2.1 §8.3.1, mirroring FoldSelfCollapsingMargins's own
                    // full-subtree walk for ordinary horizontal-tb flow. Re-folding childBox's own start
                    // margin here is harmless (folding the same value twice never changes a running
                    // max/min).
                    logicalBlockOffset += childWidth;
                    childBox.FoldSelfCollapsingBlockMargins(ref group, startSide, endSide);
                    pendingGroup = group;
                }
                else
                {
                    logicalBlockOffset += startMargin + childWidth;
                    pendingGroup = new AdjoiningMarginSet();
                    pendingGroup.Fold(ownEndMargin);
                }

                hasPrecedingSibling = true;
                maxCrossExtent = Math.Max(maxCrossExtent, childBox.ActualBottom);
                stackedChildren?.Add(childBox);
            }

            // Handed to PerformLayoutEpilogue rather than reflected here - see _pendingCrossAxisRtlReflection's
            // own remarks. Always (re-)assigned, even when null, so a later pass on this same box can never
            // read back a stale list a fresh LayoutVerticalBlockChildren run since superseded.
            _pendingCrossAxisRtlReflection = stackedChildren is { Count: > 0 } ? stackedChildren : null;
            _pendingBottomFloats = bottomFloats is { Count: > 0 } ? bottomFloats : null;

            // Issue #776: fold in whatever is still open from the last stacked child (or a trailing run
            // of self-collapsing siblings) - and, when this box's own block-end edge qualifies (mirrors
            // MarginBottomCollapse's own gate), this box's own block-end margin too.
            if (hasPrecedingSibling)
            {
                if (widthIsAuto)
                {
                    FoldOwnTrailingBlockMargin(ref pendingGroup);
                }

                logicalBlockOffset += pendingGroup.CollapsedValue;
            }

            if (widthIsAuto)
            {
                CssLayoutEngine.ShrinkAutoWidthTo(this, frame, logicalBlockOffset);
            }

            if (stripExtent is { } stripInlineExtent)
            {
                ActualBottom = clientTop + stripInlineExtent + ActualPaddingBottom + ActualBorderBottomWidth;
            }
            else if (heightIsAuto)
            {
                ActualBottom = maxCrossExtent + ActualPaddingBottom + ActualBorderBottomWidth;
            }
        }

        /// <summary>
        /// Resolves the block-axis size (physical width) of a child of a vertical writing-mode block before its
        /// content is laid out, and returns it: the ordinary stretch <see cref="ResolveOwnInlineSize"/> gives,
        /// corrected to shrink-to-fit for an auto-width orthogonal flow root
        /// (<see href="https://www.w3.org/TR/css-writing-modes-4/#orthogonal-auto">CSS Writing Modes 4 section
        /// 4.3</see>). Shared by the in-flow children and the floats <see cref="LayoutVerticalBlockChildren"/> places.
        /// </summary>
        private static async ValueTask<double> ResolveVerticalChildBlockSize(Canvas g, CssBox child, WritingModeFrame frame,
            double logicalBlockOffset, double clientTop)
        {
            // A placeholder position so ResolveOwnInlineSize has something to fix Size.Width against;
            // the true position is written below, once that width is known - moving Location afterward
            // leaves Size.Width untouched, the same mechanic CssLayoutEngine.ShrinkAutoWidthTo already
            // relies on for this box's own auto-width shrink further down.
            child.Location = new PaintPoint(frame.ToPhysical(0, logicalBlockOffset).X, clientTop);
            await child.ResolveOwnInlineSize(g, clientTop);
            var childWidth = child.ActualRight - child.Location.X;

            // CSS Writing Modes 4 §4.3: an auto-sized orthogonal flow root (this child's own resolved
            // writing-mode is horizontal while this always-vertical box is its containing block) is
            // sized via shrink-to-fit against a constraint derived from the parent's own definite
            // dimension, not via the ordinary stretch-to-containing-block auto-width ResolveOwnInlineSize
            // just gave it above. childWidth (that stretch value) IS exactly that constraint - reused
            // directly rather than re-derived, since GetFitContentWidth already clamps its result to
            // it, leaving a child whose content fills or overflows the constraint unaffected either way.
            // Scoped to a plain auto-width block box: excludes a replaced element (Words.Count > 0,
            // whose intrinsic width was never stretched in the first place) and table/flex/grid
            // (the same exclusion ResolveOwnInlineSize itself uses - those resolve their own inline
            // size internally regardless of writing-mode).
            if (child.Words.Count == 0
                && !CssValueParser.IsValidLength(child.Width)
                && !child.WritingMode.Value.IsVertical()
                && child.DerivedStyle.ActualDisplay is not (Keywords.Table or Keywords.TableCell
                    or Keywords.Flex or Keywords.InlineFlex or Keywords.Grid or Keywords.InlineGrid))
            {
                var fitContentWidth = await CssLayoutEngine.GetFitContentWidth(g, child, childWidth);

                // GetFitContentWidth alone only ever narrows toward the constraint - it has no floor
                // of its own, so a constraint narrower than the child's own min-content (its longest
                // unbreakable run) would otherwise squeeze it below that per §4.3's own formula
                // (min(max-content, max(min-content, constraint))). GetMinContentWidth is the same
                // measurement GetFitContentWidth's own max-content pass already primed via MeasureWords,
                // so this is a second read of already-computed state, not a second layout pass.
                fitContentWidth = Math.Max(fitContentWidth, await CssLayoutEngine.GetMinContentWidth(g, child));

                // Separately, GetFitContentWidth has no notion of this child's own CSS min-width either -
                // float the result back up against it too, mirroring
                // CssLayoutEngineFlex.ShrinkColumnItemToContentWidth's own clamp after the same call
                // (max-width needs no re-check here: childWidth was already max-width-clamped by
                // ResolveOwnInlineSize above, and GetFitContentWidth's result can only be <= the
                // constraint it was passed).
                if (child.MinWidth != "0" && CssValueParser.IsValidLength(child.MinWidth))
                {
                    var minWidth = CssValueParser.ParseLength(child.MinWidth, child.ContainingBlock.Size.Width, child)
                        + child.ActualBoxSizeIncludedWidth;
                    fitContentWidth = Math.Max(fitContentWidth, minWidth);
                }

                childWidth = fitContentWidth;
                child.ActualRight = child.Location.X + childWidth;
            }

            return childWidth;
        }

        internal readonly record struct VerticalFloatPlacement(
            CssBox Box, bool AtBottom, double BlockStart, double BlockEnd, double InlineFrom, double InlineTo);

        /// <summary>
        /// The block-end outer edge, in this box's logical block offset, of the floats <paramref name="clear"/>
        /// names, or null when there are none.
        /// </summary>
        private static double? ClearanceEdge(List<VerticalFloatPlacement> placed, ClearMode clear)
        {
            double? edge = null;

            foreach (var p in placed)
            {
                var clears = clear switch
                {
                    ClearMode.Both => true,
                    ClearMode.Left => !p.AtBottom,
                    ClearMode.Right => p.AtBottom,
                    _ => false
                };

                if (clears) edge = Math.Max(edge ?? double.NegativeInfinity, p.BlockEnd);
            }

            return edge;
        }

        /// <summary>
        /// Places a float child of a vertical writing-mode block (issue #796): at the current block-axis
        /// position, sliding along the inline axis to the line-left side (the physical top) or the line-right
        /// side (the physical bottom), past the floats already there.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <c>float</c> and <c>clear</c> <c>left</c>/<c>right</c> are line-relative: they resolve against the
        /// containing block's writing mode, and in <c>vertical-rl</c> and <c>vertical-lr</c> line-left is the
        /// physical top and line-right the physical bottom, whatever the <c>direction</c> (CSS Writing Modes 4
        /// <see href="https://www.w3.org/TR/css-writing-modes-4/#line-mappings">section 6.4</see> and
        /// <see href="https://www.w3.org/TR/css-writing-modes-4/#text-align">section 7.5</see>). CSS 2.1 section
        /// 9.5.1's rules apply with the axes swapped: the float goes as far toward block-start as it can, beside
        /// the floats already on its side while the inline axis has room, and drops toward block-end when it does
        /// not. A float takes no block-axis space in the flow it sits in, so the offset the caller stacks
        /// in-flow children along does not advance.
        /// </para>
        /// <para>
        /// Laid out first at a provisional block position and translated into place afterwards: a float's own
        /// auto width shrinks to its content only inside its content layout, and where it lands depends on that
        /// width. A line-right float is left at the top here and moved to the bottom edge by
        /// <see cref="PerformLayoutEpilogue"/>, once that edge is final; what later lines need to avoid it is
        /// <see cref="VerticalFloatOccupancy"/>, which does not depend on it.
        /// </para>
        /// </remarks>
        internal static async ValueTask PlaceVerticalFloat(Canvas g, CssBox floated, WritingModeFrame frame, double clientTop,
            double marginBoxBlockStart, List<VerticalFloatPlacement> placed,
            List<(CssBox Box, double InlineFromBottom)> bottomFloats, double? inlineExtent)
        {
            const double epsilon = 0.01;

            var atBottom = floated.EffectiveFloatSide == Floating.Right;
            var blockStartMargin = frame.BlockStartIsRight ? floated.ActualMarginRight : floated.ActualMarginLeft;
            var blockEndMargin = frame.BlockStartIsRight ? floated.ActualMarginLeft : floated.ActualMarginRight;

            if (ClearanceEdge(placed, floated.EffectiveClear) is { } clearance)
            {
                marginBoxBlockStart = Math.Max(marginBoxBlockStart, clearance);
            }

            // CSS 2.1 section 9.5.1 rule 5 with the axes swapped: a float's outer block-start edge may not be
            // before that of any float placed earlier.
            foreach (var earlier in placed)
            {
                marginBoxBlockStart = Math.Max(marginBoxBlockStart, earlier.BlockStart);
            }

            var childWidth = await ResolveVerticalChildBlockSize(g, floated, frame, marginBoxBlockStart, clientTop);
            var origin = frame.ToPhysical(0, marginBoxBlockStart);
            floated.Location = new PaintPoint(
                frame.BlockStartIsRight ? origin.X - blockStartMargin - childWidth : origin.X + blockStartMargin, clientTop);
            floated.ActualBottom = clientTop;

            await floated.LayoutContentAtItsAssignedPosition(g);

            childWidth = floated.ActualRight - floated.Location.X;
            var outerBlock = childWidth + blockStartMargin + blockEndMargin;
            var outerInline = floated.ActualBottom - floated.Location.Y + floated.ActualMarginTop + floated.ActualMarginBottom;

            // CSS 2.1 section 9.5.1 rules 2, 3 and 6 with the axes swapped: beside the floats already on this
            // side that share this block-axis range while the inline axis has room - the room the floats on the
            // opposite side take included, since a left and a right float may not overlap - otherwise dropped to
            // the block-end edge of the first of them to end.
            const int maxDrops = 1000;
            double inlineFrom;

            for (var drops = 0; ; drops++)
            {
                inlineFrom = 0;
                double oppositeReach = 0;
                double? dropTo = null;

                foreach (var other in placed)
                {
                    if (other.BlockEnd <= marginBoxBlockStart + epsilon || other.BlockStart >= marginBoxBlockStart + outerBlock - epsilon) continue;

                    if (other.AtBottom == atBottom) inlineFrom = Math.Max(inlineFrom, other.InlineTo);
                    else oppositeReach = Math.Max(oppositeReach, other.InlineTo);

                    dropTo = dropTo is null ? other.BlockEnd : Math.Min(dropTo.Value, other.BlockEnd);
                }

                if (drops < maxDrops && inlineExtent is { } extent && dropTo is { } drop
                    && inlineFrom + outerInline + oppositeReach > extent + epsilon)
                {
                    marginBoxBlockStart = drop;
                    continue;
                }

                break;
            }

            var settled = frame.ToPhysical(0, marginBoxBlockStart);
            var settledX = frame.BlockStartIsRight ? settled.X - blockStartMargin - childWidth : settled.X + blockStartMargin;
            if (settledX != floated.Location.X) floated.OffsetLeft(settledX - floated.Location.X);

            if (atBottom)
            {
                bottomFloats.Add((floated, inlineFrom));
            }
            else
            {
                var targetY = clientTop + inlineFrom + floated.ActualMarginTop;
                if (targetY != floated.Location.Y) floated.OffsetTop(targetY - floated.Location.Y);
            }

            floated.VerticalFloatOccupancy = new VerticalFloatReach(
                atBottom, inlineFrom, inlineFrom + outerInline, clientTop, inlineExtent is { } known ? clientTop + known : null);
            placed.Add(new VerticalFloatPlacement(floated, atBottom, marginBoxBlockStart, marginBoxBlockStart + outerBlock,
                inlineFrom, inlineFrom + outerInline));
        }

        /// <summary>
        /// Vertical-block-axis counterpart of <see cref="IsMarginCollapseThrough"/>, asked of an
        /// already-laid-out stacked child of <see cref="LayoutVerticalBlockChildren"/> to decide whether
        /// its own margins pass through to whatever follows it (CSS2.1 §8.3.1) rather than reserving real
        /// block-axis space.
        /// </summary>
        /// <remarks>
        /// Deliberately gated on <paramref name="resolvedBlockExtent"/> (the child's own already-resolved
        /// border-box width) rather than a <c>Width</c> style token the way <see cref="IsMarginCollapseThrough"/>
        /// gates on <c>Height == auto</c>: unlike a horizontal box's auto HEIGHT (always content-driven/
        /// shrink-to-fit in this engine), a vertical child's auto WIDTH (<see cref="CssLayoutEngine.GetBoxWidth(Canvas, CssBox, double?)"/>)
        /// STRETCHES to fill the available block-axis space instead of shrinking - so "Width == auto" is
        /// not itself evidence of zero block-axis extent here. Border/padding/min-width are all
        /// non-negative and already folded into <paramref name="resolvedBlockExtent"/> by GetBoxWidth, so
        /// they need no separate check. Safe to ask only about an already-laid-out child (same
        /// precondition <see cref="IsMarginCollapseThrough"/>'s own call sites already have) - reads
        /// <see cref="ActualRight"/>/<see cref="CssBox.Location"/> off this child and, recursively, its
        /// own in-flow children, all of which have already had <see cref="LayoutContentAtItsAssignedPosition"/>
        /// run by the time a sibling further down <see cref="LayoutVerticalBlockChildren"/>'s loop asks.
        /// </remarks>
        private bool IsBlockAxisMarginCollapseThrough(double resolvedBlockExtent, int depth = 0)
        {
            if (depth > 500) return false;
            if (!WritingMode.Value.IsVertical()) return false;
            if (HasDifferentWritingModeFromParent) return false;
            if (!OverflowKeepsFlow) return false;
            if (Words.Count > 0) return false;
            if (resolvedBlockExtent >= 0.1) return false;

            var inFlowChildren = Boxes.Where(b => !b.IsExcludedFromFlow && b.DerivedStyle.ActualDisplay != Keywords.None).ToList();
            if (inFlowChildren.Count == 0) return true;

            return inFlowChildren.All(c => c.IsBlockAxisMarginCollapseThrough(c.ActualRight - c.Location.X, depth + 1));
        }

        /// <summary>
        /// Mirrors <see cref="MarginBottomCollapse"/> for the vertical block axis: folds this box's own
        /// block-end margin into <paramref name="trailingGroup"/> (already carrying the contribution of
        /// its own last stacked child, including through any trailing run of self-collapsing children)
        /// when this box's own block-end edge qualifies to collapse through - so it ends up baked into
        /// <c>logicalBlockOffset</c> (and, via <see cref="CssLayoutEngine.ShrinkAutoWidthTo"/>, this box's
        /// own resolved size) exactly the way <see cref="MarginBottomCollapse"/> bakes the equivalent
        /// value into <see cref="ActualBottom"/> for ordinary <c>horizontal-tb</c> flow.
        /// </summary>
        /// <remarks>
        /// Gated identically to <see cref="MarginBottomCollapse"/>'s own "is this box its own parent's
        /// last child" condition (see that method's own extensive comment on why the gate is load-bearing
        /// against double-counting): this box's own margin only ever gets to fold in here when nothing
        /// else will separately collapse against it afterward - i.e. when this box has no following
        /// sibling within its own parent, whichever parent that is (an ordinary horizontal-tb block flow,
        /// or - the case this generalizes to - another <see cref="LayoutVerticalBlockChildren"/> stacking
        /// loop one level up, which folds every child's own raw margin into ITS OWN running group
        /// regardless of position, exactly mirroring how an ordinary sibling's own trailing margin is
        /// read by <see cref="FoldMarginsPrecedingChild"/> for the next box in line).
        /// </remarks>
        private void FoldOwnTrailingBlockMargin(ref AdjoiningMarginSet trailingGroup)
        {
            if (ParentBox is null || ParentBox.IndexOfChild(this) != ParentBox.Boxes.Count - 1 ||
                !(ParentBox.BlockEndMargin < 0.1) ||
                !(BlockEndPadding < 0.1) || !(BlockEndBorderWidth < 0.1) ||
                !OverflowKeepsFlow ||
                HasDifferentWritingModeFromParent)
            {
                return;
            }

            trailingGroup.Fold(BlockEndMargin);
        }

        /// <summary>
        /// Registers this box as the current occupant of its <c>position: running(name)</c> name
        /// (css-gcpm-3), in place of the placement/content layout it would otherwise be given - called
        /// from <see cref="LayoutBlockChildren"/>'s own child loop for a plain block-flow child, and
        /// equivalently from <c>CssLayoutEngineFlex</c>/<c>CssLayoutEngineGrid</c>/
        /// <c>CssLayoutEngineColumns</c>'s own item-collection filtering for a flex/grid/multicol child
        /// (see <see cref="IsRunningPositioned"/>).
        /// </summary>
        /// <param name="parent">The frame that would have placed this child, consulted only for its
        /// content-top as the fallback when there is no preceding in-flow sibling.</param>
        /// <remarks>
        /// Because this box never reaches <c>PlaceAndSizeBlockChild</c>, it never gets a real
        /// <see cref="Location"/> - so unlike <see cref="NamedPageRegistrationY"/>, which reads the box's
        /// own (by-then-final) <c>Location.Y</c>, the document position <c>element()</c>'s selection needs
        /// is approximated from the surrounding flow: the nearest preceding in-flow sibling's
        /// <see cref="ActualBottom"/>, or <paramref name="parent"/>'s own <c>ClientTop</c> when this is the
        /// first (in-flow-sibling-wise) child. Withdraws this box's own previous registration first
        /// (<see cref="RegisteredRunningElement"/>) - the same discipline <see cref="RegisteredNamedPageElement"/>
        /// already follows and for the same reason: this loop iteration can be re-entered more than once
        /// inside one layout (a restart rewinding to before this child), and registering without
        /// withdrawing first would accumulate stale duplicates pointing at superseded document positions.
        /// </remarks>
        internal void RegisterAsRunningElement(CssBox parent)
        {
            if (RunningElementName is not { Length: > 0 } name) return;

            var container = HtmlContainer;
            if (container is null) return;

            if (RegisteredRunningElement is { } stale)
            {
                container.UnregisterRunningElement(stale);
            }

            var previousInFlowSibling = DomUtils.GetPreviousSibling(this, false);
            var y = previousInFlowSibling?.ActualBottom ?? parent.ClientTop;

            RegisteredRunningElement = container.RegisterRunningElement(name, this, y);
        }

        /// <summary>
        /// Where <paramref name="childBox"/> goes when it is the child a <i>column's</i> fill begins at and
        /// the record that named it carries no target of its own — the content top of the column being
        /// filled, per <see href="https://www.w3.org/TR/css-break-3/#fragmentainer">§2</see>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The arms that raise a column break deliberately record no target: every column of a container
        /// begins at the same block-axis coordinate, so the columns engine states that coordinate on the
        /// record it hands to the next column
        /// (<c>CssLayoutEngineColumns.ResumeInTheNextColumn</c>). It can only state it on the record's
        /// <b>outermost</b> link, though, because that is the only one it holds — so a break raised inside a
        /// block nested below the container's own child arrives at that block's loop with nothing, and
        /// <see cref="ResolveBlockChildOffset"/> falls back to deriving the child's top from its previous sibling.
        /// That sibling is still in the column just left, so the continuation was laid out at the foot of a
        /// column it is not in, straddling the boundary it was moved to avoid.
        /// </para>
        /// <para>
        /// Only for a child laid out here <i>afresh</i>. One that carries a record of its own is
        /// <i>continuing</i>, and moves itself in both axes
        /// (<see cref="ResumeInTheNextFragmentainer"/>) — writing a target for it would place it twice.
        /// </para>
        /// <para>
        /// The destination is <see cref="ContentTopOfTheContainingBlockIn"/>'s, which is also what
        /// <see cref="ResumeInTheNextFragmentainer"/> moves a <i>continuing</i> box to — the same question
        /// asked of the same containing block, so the two arms of one column's first placement cannot
        /// disagree.
        /// </para>
        /// </remarks>
        private double? ColumnTopForTheChildThisFillBeginsAt(BlockBreakToken resumeAt, CssBox childBox)
        {
            if (resumeAt.ChildToken is not null) return null;

            if (HtmlContainer?.CurrentFragmentainer is not { HasOwnBand: true } column) return null;

            return ContentTopOfTheContainingBlockIn(column, childBox.ContainingBlock);
        }

        /// <summary>
        /// Where <paramref name="containingBlock"/>'s content begins in <paramref name="column"/> — §2's
        /// fragmentainer content edge, plus only what
        /// <see href="https://www.w3.org/TR/css-break-3/#break-decoration">§6.2</see> says is re-inserted
        /// there.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The fragmentainer's own content edge is the whole of the base answer.</b> Nothing is added to
        /// it for the multi-column container itself, which is not fragmented by its own columns — its border
        /// and padding wrap every column at once, and
        /// <see cref="Fragmentation.FragmentainerContext.ResumeContentTop"/> is already inside them.
        /// </para>
        /// <para>
        /// <b>The maximum against <see cref="CssBox.ClientTop"/> this replaced is gone for two
        /// different reasons, depending on which box is asking</b>, and neither is "it was equivalent". For
        /// the container itself that coordinate is its position on the page it <i>began</i>, at or above the
        /// edge of the fragmentainer now being filled, so the maximum never chose it. For any box below the
        /// container it is the one thing that must <i>not</i> be chosen: it folds in exactly the block-start
        /// border and padding §6.2 declines to re-insert under <c>slice</c>, which is the defect. So this is
        /// a correction on the deep path and a simplification on the shallow one; removing it changes no
        /// result across the suite.
        /// </para>
        /// <para>
        /// <b>Every box below it that the fill reaches here is a continuation</b> — the record that brought
        /// this pass in descends through it — so the column boundary falls inside it and §6.2 decides
        /// whether its block-start border and padding are re-inserted at that edge. Under <c>slice</c> they
        /// are not, and reading its content edge unconditionally opened every continuation column with that
        /// much blank space and no border drawn in it, because paint has always got this right
        /// (<c>FragmentEmitter.ResumesAnEarlierFragment</c> clears the fragment's top edge). Under
        /// <c>clone</c> they are, for the box and for every cloning ancestor the break falls inside at once,
        /// which is exactly <see cref="DomUtils.ClonedBlockStart(CssBox?, CssBox?)"/>. This is the same
        /// arithmetic <c>CssLayoutEngine.CreateLineBoxes</c> writes for a resumed flow's first line; the
        /// block axis consulted the property nowhere at all, so <c>slice</c> and <c>clone</c> were
        /// indistinguishable here. Note the inline path is the <i>shape</i> to copy and not a working
        /// precedent at a column boundary — a cloning box's own decorations are measurably not re-opened
        /// there either; see the accepted-gap note on clone decorations at a multicol boundary.
        /// </para>
        /// <para>
        /// <b>What separates a re-opened box from one that is not is the fragmentation context, and it is
        /// stated once — as the walk's bound</b>
        /// (<see cref="DomUtils.ClonedBlockStart(CssBox?, CssBox?)"/>'s <c>stopAt</c>). Stopping at
        /// <see cref="Fragmentation.FragmentainerContext.ContextRoot"/> says exactly "sum the boxes this
        /// boundary falls inside", which is what §6.2 turns on, and it is what makes the container
        /// contribute nothing without a branch of its own. Left unbounded the walk runs past the container
        /// to the document root, so a container that itself sets <c>clone</c> added its own block-start
        /// border and padding to content inside it — spacing the fragmentainer's content edge already
        /// accounts for. Measured at 14pt of spurious indent with <c>padding-top: 9pt; border-top: 5pt</c>
        /// on the container.
        /// </para>
        /// <para>
        /// The near-miss is to ask instead whether the containing block is the box whose child loop is
        /// running. Because a child's <see cref="ParentBox"/> always <i>is</i> that box, such a test is false
        /// only when the loop's box is not a block container by <see cref="ContainingBlock"/>'s walk — and
        /// the containing block is then an ancestor sitting <i>higher in the same continuing chain</i>, so
        /// "it did not resume here" does not follow from it and that arm would re-insert the ancestor's
        /// decorations.
        /// </para>
        /// <para>
        /// Both sites that begin a column's content ask this — the child laid out afresh
        /// (<see cref="ColumnTopForTheChildThisFillBeginsAt"/>) and the box that continues into it
        /// (<see cref="ResumeInTheNextFragmentainer"/>). Fixing only the first left a continuation two or
        /// more levels deep with its own fragment rectangle 16pt <i>below</i> the content it holds, which is
        /// a worse failure than the blank strip: its background and border paint outside their own content.
        /// </para>
        /// </remarks>
        private static double ContentTopOfTheContainingBlockIn(FragmentainerContext column, CssBox containingBlock) =>
            column.ResumeContentTop + (containingBlock.HtmlContainer is { HasCloneDecorations: true }
                ? DomUtils.ClonedBlockStart(containingBlock, stopAt: column.ContextRoot)
                : 0);

        /// <summary>
        /// Whether <see href="https://www.w3.org/TR/css-break-3/#break-between">§3.1</see>'s <c>column</c>
        /// forced break falls at the break point immediately before <paramref name="childBox"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Both sides of the break point are read through the chains they begin and end, by the same
        /// <see cref="BreakPropagation"/> the page vehicle uses — only the context differs, which is the
        /// whole of what makes <c>column</c> visible here and invisible in
        /// <see cref="PerformLayoutPrologue"/>. A value travelling outward is not acted on here either:
        /// the break point before a container's first in-flow child is the container's, so the container
        /// is the box the break falls before.
        /// </para>
        /// <para>
        /// A value that forces a <i>page</i> break is left alone. It is the page vehicle's, which has
        /// already placed the box at the next page's content top; converting it into a column break here
        /// would honour half of a stated choice.
        /// </para>
        /// </remarks>
        internal static bool ForcedColumnBreakFallsBefore(CssBox childBox)
        {
            if (BreakPropagation.PropagatesBreakBeforeOutward(childBox)) return false;

            var before = BreakPropagation.ForcedBreakBeforeAt(childBox, FragmentationContext.Column);

            if (before is not null && !BreakValues.IsForcedPageBreak(before)) return true;

            var previous = DomUtils.GetPreviousSibling(childBox, false);
            var after = previous is null
                ? null
                : BreakPropagation.ForcedBreakAfterAt(previous, FragmentationContext.Column);

            return after is not null && !BreakValues.IsForcedPageBreak(after);
        }

        /// <summary>
        /// Whether <paramref name="childBox"/> has begun splitting across the column boundary being filled
        /// while asking not to be broken by one
        /// (<see href="https://www.w3.org/TR/css-break-3/#break-within">§3.2</see>).
        /// </summary>
        /// <remarks>
        /// <para>
        /// A pending record <i>is</i> the statement that the child did not finish in this fragmentainer, so
        /// it is what the question is asked of: the box is about to be broken, and the answer is to break
        /// before it instead so it is laid out whole in the next column.
        /// </para>
        /// <para>
        /// Nothing was needed for a child that does not fragment internally — one that simply overflows
        /// the column is already moved whole by the arm below, which asks no break value at all — so this
        /// is only reachable at all because a child can genuinely split across a column, and it is why
        /// <c>avoid-column</c> was a no-op to implement before that was true.
        /// </para>
        /// </remarks>
        private static bool AvoidsBreakingAcrossThisColumn(CssBox childBox) =>
            childBox.PendingBreakToken is not null
            && BreakValues.AvoidsBreak(childBox.BreakInside.Value, FragmentationContext.Column);

        /// <summary>
        /// The link of the chain to record when <paramref name="childBox"/> raised — or is passing on — a
        /// forced page break that escapes the nested fragmentainer being filled
        /// (<see cref="BlockBreakToken.EscapesNestedFragmentainer"/>), or null when it did neither.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Two shapes, because the break can be raised at any depth: the child asked for it itself, or the
        /// child is a container whose own record already carries the mark. In both the target and the slot
        /// travel unchanged — they name the page grid, which is exactly what nothing between here and the
        /// driver may restate.
        /// </para>
        /// <para>
        /// Asked before §3.1 propagation, and safe to be: a forced break on a container's first in-flow
        /// child propagates outward at the prologue, so the box that requests the escape is already the
        /// outermost container the break begins. A record that names a first child which propagates
        /// outward therefore never carries this mark.
        /// </para>
        /// <para>
        /// The carried shape is what a nested multi-column container needs: its own engine hands the record
        /// up marked, and the column of the container enclosing it may not answer the break either. It is
        /// not reachable through an ordinary wrapper, because a forced break below a container's own child
        /// is lost before it is ever raised — the measurement pass that sizes the fill spends the one-shot
        /// target, since only the container's own children have their prologue re-opened
        /// (<see href="https://github.com/jhaygood86/PeachPDF/issues/395">#395</see>, characterized by
        /// <c>AForcedPageBreak_BelowTheContainersOwnChild_IsLostEntirely_KnownBoundary</c>).
        /// </para>
        /// </remarks>
        private BlockBreakToken? EscapingBreakBefore(CssBox childBox, int childIndex)
        {
            if (childBox.RequestedBreakEscapesNestedFragmentainer && childBox.RequestedBreakBeforeTop is { } top)
            {
                return new BlockBreakToken(
                    this, childBox.RequestedBreakBeforeSlot, childIndex, null, IsBreakBefore: true, top,
                    EscapesNestedFragmentainer: true);
            }

            if (childBox.PendingBreakToken is BlockBreakToken { EscapesNestedFragmentainer: true } carried)
            {
                return new BlockBreakToken(
                    this, carried.ResumeSlotIndex, childIndex, carried, IsBreakBefore: false, null,
                    EscapesNestedFragmentainer: true);
            }

            return null;
        }

        /// <summary>
        /// The index of the earliest member of the keep-with-next run chained to <paramref name="childBox"/> that
        /// lies after <paramref name="start"/>, or null when none does.
        /// </summary>
        private int? RunHeadAfter(CssBox childBox, int start)
        {
            int? head = null;

            foreach (var member in DomUtils.GetPrecedingKeepWithNextRun(childBox, FragmentationContext.Column))
            {
                var index = Boxes.IndexOf(member);
                if (index > start && (head is null || index < head)) head = index;
            }

            return head;
        }

        /// <summary>
        /// The child a break at this column boundary really falls before: <paramref name="childIndex"/>,
        /// unless a run of preceding siblings is chained to that child by break avoidance
        /// (<see href="https://www.w3.org/TR/css-break-3/#break-between">§3.1</see>), in which case the
        /// head of that run — an <c>h2 { break-after: avoid }</c> heading must not be left at the foot of
        /// the column whose content has just moved into the next one.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Keep-with-next is a question about a run of <i>preceding siblings</i>, and every page-context
        /// site answers it by <b>moving</b> them to a lower coordinate. A column has none to move them to
        /// — its columns all begin at the same block-axis coordinate — so the answer here is the one
        /// <c>avoid-column</c> already takes: state the break before the head instead, and let the next
        /// column's fill lay the whole run out there. Nothing is translated, and no group offset is
        /// computed.
        /// </para>
        /// <para>
        /// <b>Which column a run member is in is an index question here, not a geometric one.</b> Every
        /// column of a container shares one block-axis band, so a member of an earlier column has a
        /// document Y indistinguishable from this one's — the "does the run start in the fragmentainer
        /// being left" guard the page sites answer with coordinates says nothing at all here, and the
        /// index this column's fill began at is the only thing that does.
        /// </para>
        /// <para>
        /// §4.3's ladder otherwise applies as it does on the page grid: a run that cannot fit a whole
        /// column with the content it is chained to is trimmed from its <i>front</i> — the members nearest
        /// the breaking box are what the chain is about — and where no member can travel, the content
        /// moves alone. So does a box whose height is not yet known, which is every box raising the
        /// <c>avoid-column</c> arm: see the guard below.
        /// </para>
        /// </remarks>
        private int ColumnBreakFallsBefore(int childIndex, int start, CssBox childBox, FragmentainerContext column)
        {
            var run = DomUtils.GetPrecedingKeepWithNextRun(childBox, FragmentationContext.Column);

            if (run.Count == 0) return childIndex;

            // A child that asked for a break before it was never placed, so its Location and ActualBottom are
            // whatever an earlier attempt left, and the fit test below would read them as fact. The next column
            // begins empty at the same band top, so what the run has to fit is that column, not a measured gap.
            if (childBox.RequestedBreakBeforeTop is not null && RunHeadAfter(childBox, start) is { } askedHead)
            {
                return askedHead;
            }

            // A box that has not finished cannot be measured, so the fit test below cannot be asked about
            // it: a pending record *is* the statement that its epilogue has not run, and its ActualBottom
            // is still its own top. Answering anyway reads as "the run always fits", which is how a run
            // gets moved into a column of its own while the box it is chained to breaks again in the next
            // one - the very outcome the test exists to prevent. §4.3's ladder gives a constraint up
            // rather than acting on it speculatively, so the content moves alone.
            if (childBox.PendingBreakToken is not null) return childIndex;

            // Only a box that positions itself owns its ActualBottom; anything else holds its previous
            // sibling's, so measuring it would ask the fit question about the wrong box.
            var extent = childBox.PlacesItselfAsBlockBox
                ? childBox.ActualBottom - childBox.Location.Y
                : 0;

            for (var head = 0; head < run.Count; head++)
            {
                var headIndex = Boxes.IndexOf(run[head]);

                // Soundness rather than the deciding test. A head below the index this column's fill began
                // at names a child of a column already filled, and breaking before it would state a record
                // whose resume index is behind this column's own start - the next column would lay that
                // content out a second time. One *at* it is the child this column began with, so breaking
                // before it moves nothing and puts the identical question to the next column forever.
                // In practice the fit test below reaches those conclusions first, because it is exact for
                // a whole box: a head it accepts really does fit the destination, so the destination does
                // not overflow and is not asked again. This does not depend on that remaining true.
                if (headIndex <= start) continue;

                var extraAbove = childBox.Location.Y - run[head].Location.Y;

                if (extraAbove <= 0) continue;
                if (extraAbove + extent > column.BandHeight) continue;

                return headIndex;
            }

            return childIndex;
        }

        /// <summary>
        /// Re-runs this box's children from the head of a keep-with-next run, so the run and everything
        /// after it is laid out at its final position rather than moved there.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The guard that makes this safe is structural rather than geometric: the head's index must be
        /// at or after <paramref name="start"/>, the index this pass began at. Every child from there on
        /// was laid out by <i>this</i> pass, and every child below it belongs to a fragmentainer that is
        /// already filled and whose geometry nothing here may touch. It replaces the "does the run start
        /// on the same page" test the translation used, which asked the same question of coordinates.
        /// </para>
        /// <para>
        /// Only the head is told where to go — via <see cref="ResumeAt"/>'s target, the same channel an
        /// ordinary fragmentainer resumption hands a continuing child. Every member from the head on is
        /// simply <b>re-appended</b>: the rewound loop calls <see cref="PerformLayout"/> on each of them
        /// again, in order, exactly as it would for a child it had never reached yet, and each one
        /// re-derives its position from the sibling above it — which, for the head, is
        /// <see cref="ResolveBlockChildOffset"/> reading the resumed target rather than deriving one, and for
        /// every member after it, the ordinary derivation now reads a sibling already re-placed. Nothing
        /// here has to clear a break latch of its own first: <see cref="BeginLayoutPass"/> resets
        /// <c>_earlyBreakTaken</c> for every box on every entry to <see cref="PerformLayoutImp"/>, which a
        /// re-appended child gets from the same call the ordinary walk already makes.
        /// </para>
        /// <para>
        /// <b>The pass's own fragmentainer cursor has to move too, before the head is re-entered
        /// (<see href="https://github.com/jhaygood86/PeachPDF/issues/1047">#1047</see>).</b> The head is
        /// re-measured against <see cref="HtmlContainerInt.CurrentFragmentainer"/>'s band — the same cursor
        /// <c>FragmentainerContext.StepOverTo</c> is how every other mechanism that places content past the
        /// fragmentainer being filled (a forced break, a §5.2 flush, a table row-loop band jump, a flex/grid
        /// line relocation) keeps truthful, per that method's own remarks. Left unstepped here, the head
        /// re-measures against the OLD, already-exhausted band it just left rather than the one
        /// <see cref="EarlyBreak.Top"/> actually targets, so it can keep the same too-few lines a second
        /// time. That phantom shortfall inflates this box's own reported height by the gap between its top
        /// and where its content actually starts, which can go on to make this box's own, later
        /// <c>break-inside:avoid</c> self-relocation (<see cref="CanBeLaidOutAgain"/>) wrongly conclude it
        /// does not fit the destination either, forcing the degraded <see cref="TranslateForEarlyBreak"/>
        /// path — whose blind coordinate shift can land a line straddling the very next fragmentainer
        /// boundary, which <c>FragmentEmitter.ClaimsLine</c>'s own straddle tie-break then grants a second,
        /// conflicting claim for. <see cref="EarlyBreak.Slot"/> is exactly the destination
        /// <see cref="EarlyBreak.Top"/> was computed against, so stepping to it here needs no fresh lookup.
        /// </para>
        /// </remarks>
        private bool TryRestartAt(EarlyBreak restart, int start, int raisedAt, ref HashSet<int>? restartedHeads, out int resumeFrom)
        {
            resumeFrom = Boxes.IndexOf(restart.BeforeBox);
            if (resumeFrom < 0 || resumeFrom > raisedAt) return false;

            // Below the index this pass began at, the head belongs to a fragmentainer the driver has
            // already filled — nothing this loop can re-run, but something the driver can, by re-entering
            // the pass that filled it. Asked here rather than at the call site so that "this head cannot
            // be re-run from here" keeps one home, with every guard above it applying to both answers.
            // A granted request makes everything this pass produces moot, so the loop simply carries on:
            // resuming one past the box that raised the decision is what "carry on" is spelt as here.
            if (resumeFrom < start)
            {
                resumeFrom = raisedAt + 1;
                return HtmlContainer!.RequestPassRewind(restart.BeforeBox, restart.Top);
            }

            restartedHeads ??= [];

            if (!restartedHeads.Add(resumeFrom)) return false;

            // See "The pass's own fragmentainer cursor has to move too" above (#1047): without this, the
            // head re-enters ResumeAt still measuring against the band this pass is leaving.
            var fragmentainer = HtmlContainer?.CurrentFragmentainer;

            if (fragmentainer is not null && Boxes[resumeFrom].IsFloated && fragmentainer.SlotIndex < restart.Slot)
            {
                _cursorToRestoreAfterFloat = (Boxes[resumeFrom], fragmentainer.SlotIndex);
            }

            fragmentainer?.StepOverTo(restart.Slot);

            // The restarted head is about to land at restart.Top, on this box's own account, without this
            // box's own Location moving to match — a phantom gap between the two if the head is this
            // box's own first in-flow child (nothing precedes it, so this box's top is the only thing that
            // still claims content starts there). FitsInFragmentainer's EffectiveContentTop reads this back
            // instead of Location so a later break-inside:avoid self-relocation of this box does not
            // mistake that gap for real content height (see that field's own remarks).
            if (ReferenceEquals(Boxes[resumeFrom], BreakPropagation.FirstInFlowChild(this)))
            {
                _firstChildRestartedTop = restart.Top;
            }

            Boxes[resumeFrom].ResumeAt(null, restart.Top);
            return true;
        }

        /// <summary>
        /// Carries out <paramref name="decision"/> by moving its subject and its run, for the callers that
        /// cannot re-run anything — see <see cref="CanBeLaidOutAgain"/> for when that applies.
        /// </summary>
        /// <remarks>
        /// Static, and reading the boxes to move off the decision rather than off a receiver, because the box
        /// that travels is not always the one that discovered the decision: §3.1 propagation can put it on a
        /// container the discovering box begins, and <see cref="OffsetTop(double)"/> is deep, so moving the container
        /// moves the box inside it exactly once.
        /// </remarks>
        internal static void TranslateForEarlyBreak(EarlyBreak decision)
        {
            // The run's head lands on the decision's target and everything below it keeps its distance,
            // so the spacing inside the group survives the move.
            var offset = decision.Top - decision.BeforeBox.Location.Y;

            foreach (var member in decision.KeepWithNextRun)
            {
                member.OffsetTop(offset);
            }

            decision.Subject.OffsetTop(offset);
        }

        /// <summary>
        /// Moves this box to the origin of the fragmentainer a resumed pass is filling, where that
        /// fragmentainer is one of its own rather than a page — a multi-column column.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Every fragmentainer of the page grid shares one inline position, which is why
        /// <see cref="PlaceAndSizeBlockChild"/> deliberately does not run again on a resumed pass: CSS
        /// Fragmentation Level 3 §2 gives a box one inline size across all of its fragments, and re-deriving its top from
        /// the previous sibling would read the end of the whole flow. A column differs from its neighbours in
        /// exactly the axis that rule holds constant, so a box continuing into one has to be moved there —
        /// otherwise its continuation is laid out over the fragment it just left.
        /// </para>
        /// <para>
        /// The block axis moves too, to where its containing block's content begins in this fragmentainer
        /// (<see cref="ContentTopOfTheContainingBlockIn"/>) — the same coordinate
        /// <see cref="ColumnTopForTheChildThisFillBeginsAt"/> hands the box that begins the column having
        /// been laid out afresh, since both are the first thing inside that containing block here. This box
        /// begins the fragmentainer, so it has no predecessor to resolve against, and §5.2 truncates the
        /// margin adjoining the unforced break that put it here.
        /// </para>
        /// <para>
        /// Only this box moves, not its subtree. Its already-placed descendants belong to the fragmentainer
        /// being left and keep the geometry that one's own fragment was built from
        /// (<c>FragmentEmitter.RecordNestedFragmentainer</c>); the content this pass places derives from the
        /// new <see cref="CssBox.ClientLeft"/> as it flows. The inline <i>size</i> is preserved —
        /// every column is the same width, so the box is translated rather than re-measured, which keeps §2's
        /// one-inline-size rule intact.
        /// </para>
        /// </remarks>
        private void ResumeInTheNextFragmentainer()
        {
            if (HtmlContainer?.CurrentFragmentainer is not { HasOwnBand: true } fragmentainer) return;
            if (DerivedStyle.ActualDisplay is Keywords.TableCell || Position.Value is not (PositionMode.Static or PositionMode.Relative or PositionMode.Sticky))
                return;

            // Moving Location is the whole translation: ActualRight and ActualBottom are derived from it
            // (Location plus the box-sizing extent), so the inline size this box was measured at on the pass
            // that placed it survives untouched - which is precisely §2's one-inline-size rule.
            var top = ContentTopOfTheContainingBlockIn(fragmentainer, ContainingBlock);

            _resumingIntoTheNextFragmentainer = true;
            try
            {
                Location = new PaintPoint(ResolveBlockInlineStart(ContainingBlock.ClientLeft, top), top);
                ActualBottom = Location.Y;
            }
            finally
            {
                _resumingIntoTheNextFragmentainer = false;
            }
        }

        private bool _resumingIntoTheNextFragmentainer;

        /// <summary>
        /// The left edge of this in-flow block's border box within its containing block, resolved against
        /// the inline size it has already been given.
        /// </summary>
        /// <param name="contentLeft">the containing block's content left edge</param>
        /// <param name="blockTop">the border-box top this box lands at, which names the page whose measure applies</param>
        /// <remarks>
        /// <para>
        /// In an <c>ltr</c> containing block the edge is the content left edge plus the left margin, and any
        /// slack is absorbed on the right - <see href="https://www.w3.org/TR/CSS21/visudet.html#blockwidth">CSS 2.1
        /// §10.3.3</see> ignores <c>margin-right</c> when the box is over-constrained. In an <c>rtl</c> one the
        /// rule is mirrored: <c>margin-left</c> is the ignored margin, so the box is anchored to the content
        /// <i>right</i> edge, less its right margin and its own width. That is what end-aligns a narrower box
        /// and sends an over-wide one overflowing toward the start edge.
        /// </para>
        /// <para>
        /// The two agree exactly for a box that fills its containing block - the right edge less the margins
        /// and the width is the left edge plus the left margin - so an <c>rtl</c> document of full-width blocks
        /// is unchanged. Only boxes ordinary block layout leaves narrower than their container move, which is
        /// the point. Horizontal writing modes only: a vertical containing block's inline axis is the other one.
        /// </para>
        /// </remarks>
        private double ResolveBlockInlineStart(double contentLeft, double blockTop)
        {
            if (ParentBox is not null
                && ContainingBlock is { Direction.Value: DirectionMode.Rtl }
                && ContainingBlock.WritingMode.Value is Css.WritingMode.HorizontalTb
                && CssLayoutEngine.IsInFlowBlockLevel(this))
            {
                return CssLayoutEngine.ContentRightOf(ContainingBlock, blockTop) - ActualMarginRightAt(blockTop) - ActualBoxSizingWidth;
            }

            return contentLeft + ActualMarginLeftAt(blockTop);
        }

        /// <summary>
        /// Decides where <paramref name="child"/> goes in this frame, has it resolve its own inline size
        /// against the page that offset lands on, and commits the offset.
        /// </summary>
        /// <returns>
        /// false when this frame declined to place the child here at all, so it contributes no fragment to
        /// the fragmentainer being filled.
        /// </returns>
        /// <remarks>
        /// <para>
        /// <b>This is the seam a block-level box's position is written at, and it is the parent's.</b> The
        /// two halves are different questions: how wide the child is, is the child's own to answer from its
        /// style and its containing block; <i>where</i> it goes is a question about the break point between
        /// it and whatever this frame placed before it — which only this frame knows, because the answer is
        /// margin collapsing against a previous sibling, the fragmentainer that sibling ended in, and the
        /// run chained to it by break avoidance. So the frame's own child loop calls this, before the child
        /// lays out any content of its own; the child never reaches back out for it.
        /// </para>
        /// <para>
        /// <b>The offset is decided first, because the size depends on it and not the other way round.</b>
        /// <see href="https://www.w3.org/TR/css-page-3/#page-model">css-page-3 §5.1</see> makes each page's
        /// own page area the containing block for the layout that occurs between page breaks, so a box's
        /// measure comes from the page it <i>lands on</i>. Resolving the size first meant
        /// <c>CssLayoutEngine.GetBoxWidth</c> had nothing to read but <see cref="CssBox.Location"/>, which at
        /// that moment still held the position some earlier layout generation gave the box — page 0's
        /// measure on the first one — and only <see cref="HtmlContainerInt.PerformLayout"/>'s reflow loop
        /// could iterate that back to the truth. Nothing in this frame's block-flow arithmetic reads the
        /// child's inline size, so the dependency only runs one way and the order can simply be the right
        /// one. (The reflow loop stays: it also settles the width→height→page-assignment feedback of the
        /// boxes <i>after</i> this one, and the constrained-block nesting of issues #199-#201.)
        /// </para>
        /// <para>
        /// The root has no frame above it, so it stands in for its own. Nothing is lost by that:
        /// <see cref="PreviousInFlowSibling"/> reports null for a box the frame does not own, which is what
        /// <c>DomUtils.GetPreviousSibling</c> already answered for a box with no parent.
        /// </para>
        /// <para>
        /// Runs on the pass that first places the child and never again: a resumed pass continues the
        /// child's <i>content</i>, and re-deriving its top from the previous sibling would now read the
        /// end of the whole flow. Skipping it is also what keeps a box that spans a fragmentainer
        /// boundary on one inline size across its fragments, per CSS Fragmentation Level 3 §2.
        /// </para>
        /// </remarks>
        private async ValueTask<bool> PlaceAndSizeBlockChild(Canvas g, CssBox child)
        {
            // The frame declined to place this box here at all (§5.2 concluded the break falls before it),
            // so there is no landing page to measure against and nothing to commit.
            if (ResolveBlockChildOffset(child) is not { } offset) return false;

            var measuredAt = offset.Top;

            await child.ResolveOwnInlineSize(g, measuredAt);
            CommitBlockChildOffset(child, offset);

            // Committing the offset can still move the box in the block axis: CssLayoutEngine.FloatBox
            // displaces a float past the ones it intersects, and `clear` pushes it below them. A box carried
            // into a band of a different measure that way has been measured for a page it is not on, so it
            // is measured again where it landed and re-committed from the same resolved offset — the float
            // scan restarts from the offset rather than from wherever the previous round left the box, so
            // each round is a fresh attempt rather than a cumulative slide. Bounded rather than a plain
            // `if`, and for the same reason StepPastSlotsOnTheWrongSide is: one round settles every case a
            // single displacement can produce, and the small cap keeps two measures that displace the box
            // into each other from spinning. Never entered by a document with one measure, which is every
            // document without per-page left/right margins.
            //
            // Measured, and worth knowing before deleting the float/clear half of it: it does fire (a
            // `clear: both` block displaced past a float onto a narrower page enters it once, on every
            // layout generation), but no fixture found makes it change the *final* geometry there - a
            // displacement big enough to change the measure has by definition crossed a page boundary, and
            // in a fragmenting layout that is also a break decision, so the box is placed again at the
            // resumed target and measured correctly there anyway. What that half buys is that the first
            // placement is self-consistent on its own terms rather than by way of a later mechanism.
            //
            // The other case InlineSizeCameFromAnotherPagesMeasure catches - _measureResolvedAgainst
            // disagreeing with a fresh lookup at the SAME Y (StaticTop == measuredAt, no displacement at
            // all) - is not cosmetic: it is what a box opening its own named page hits, since
            // CommitBlockChildOffset's tail registers that name (and so invalidates the page-geometry slot
            // just read) immediately after ResolveOwnInlineSize already used the stale, pre-registration
            // slot above. This IS the mechanism behind the width→height→page-name convergence-loop feedback
            // named-page reflow already lives with (see PerformLayout's own remarks) - catching it here,
            // the very pass that creates it, is strictly narrower than waiting for the outer reflow loop's
            // signature comparison to notice, which it structurally cannot: that comparison only sees each
            // box's page *index*, not the measure it used to get there.
            for (var guard = 0; guard < 4 && offset.PositionedInBlockFlow
                                          && child.InlineSizeCameFromAnotherPagesMeasure(); guard++)
            {
                measuredAt = child.StaticTop;

                await child.ResolveOwnInlineSize(g, measuredAt);
                CommitBlockChildOffset(child, offset);
            }

            // Clearance can carry a box past a float that ran as its own fragmentainer passes, into a later
            // fragmentainer than the one this pass is filling. Laying it out here would break its first line
            // with an inline token, and resuming that puts the line at the top of the band instead of at the
            // clearance, so the break falls before the box instead, at the clearance (css-break-3 �4.4).
            if (child.Clear.Value is not ClearMode.None
                && HtmlContainer is { IsFragmenting: true, CurrentFragmentainer: { HasOwnBand: false } context } container
                && container.SlotStartingAt(child.Location.Y) > context.SlotIndex
                && Fragmentation.EarlyBreak.HoldsAFragmentedFloatBefore(this, Boxes.IndexOf(child)))
            {
                child.RequestBreakBefore(child.Location.Y);
                return false;
            }

            HtmlContainer?.InvalidateEmittedFragmentsForPlacement(child);
            return true;
        }

        /// <summary>
        /// Whether this box's border-box top now sits on a page whose measure differs from the one its
        /// inline size was actually resolved against (<see cref="_measureResolvedAgainst"/>).
        /// </summary>
        /// <remarks>
        /// Compares a fresh lookup against the <i>stored</i> resolve-time value rather than against a
        /// second fresh lookup at the original Y - see <see cref="_measureResolvedAgainst"/>'s own remarks
        /// for why two fresh lookups can't see this box's own named-page registration invalidating the
        /// very slot its width was just resolved against. Always false for a box whose width didn't come
        /// from <see cref="ResolveOwnInlineSize"/>'s <see cref="CssLayoutEngine.GetBoxWidth(Canvas, CssBox, double?)"/> branch at
        /// all (a table/flex/grid box, or one this method has not yet run for this layout).
        /// </remarks>
        private bool InlineSizeCameFromAnotherPagesMeasure() =>
            HtmlContainer is { UseVariableInlineMeasure: true } container
            && !double.IsNaN(_measureResolvedAgainst)
            && Math.Abs(container.PageContentRightOf(StaticTop) - _measureResolvedAgainst) >= 0.01;

        /// <summary>
        /// Resolves this box's own inline size — the half of placing a block-level box that is the box's
        /// own to answer — against the page <paramref name="blockTop"/> falls on.
        /// </summary>
        /// <param name="g">the device context</param>
        /// <param name="blockTop">
        /// the border-box top the frame above has decided this box will occupy. Passed rather than read off
        /// <see cref="CssBox.Location"/>, which has not been written yet on the pass that places the box —
        /// see <see cref="PlaceAndSizeBlockChild"/> for why that read was the whole defect.
        /// </param>
        /// <remarks>
        /// Written as an extent rather than a width: <see cref="CssBox.ActualRight"/>'s setter
        /// stores it as a size against the current <see cref="CssBox.Location"/>, so the frame
        /// above is free to move the box afterwards and take the size with it.
        /// </remarks>
        private async ValueTask ResolveOwnInlineSize(Canvas g, double blockTop)
        {
            // Because their width and height are set by CssTable, CssLayoutEngineFlex or CssLayoutEngineGrid -
            // except a table cell under a vertical writing mode, where physical width is the table's row
            // axis (the cell's own content-driven extent, the same role physical height already plays for
            // an ordinary horizontal-tb cell - see CssLayoutEngine.ApplyHeight's own remarks on that) rather
            // than the table-engine-controlled column axis, so it has to resolve normally here exactly the
            // way height already does for every table cell regardless of writing-mode. The table box itself
            // (and flex/grid) always skip this in every writing mode - each of those already resolves its
            // own inline size entirely internally, unlike a cell whose own natural width/height genuinely
            // depends on writing-mode.
            var isVerticalTableCell = DerivedStyle.ActualDisplay == Keywords.TableCell
                && WritingMode.Value.IsVertical();

            if (isVerticalTableCell || (DerivedStyle.ActualDisplay != Keywords.TableCell && DerivedStyle.ActualDisplay != Keywords.Table && DerivedStyle.ActualDisplay != Keywords.Flex && DerivedStyle.ActualDisplay != Keywords.InlineFlex && DerivedStyle.ActualDisplay != Keywords.Grid && DerivedStyle.ActualDisplay != Keywords.InlineGrid))
            {
                // Captured before GetBoxWidth resolves the width below - see _measureResolvedAgainst's own
                // remarks for why this specific moment (not a later one) is the one that matters.
                _measureResolvedAgainst = HtmlContainer is { UseVariableInlineMeasure: true } container
                    ? container.PageContentRightOf(blockTop)
                    : double.NaN;

                var width = await CssLayoutEngine.GetBoxWidth(g, this, blockTop);
                ActualRight = Location.X + width + ActualBoxSizeIncludedWidth;
            }

        }

        /// <summary>
        /// Resolves this in-flow block's own inline frame again against its containing block as that block
        /// now stands - the frame <see cref="PlaceAndSizeBlockChild"/> gave it, asked again for a box that
        /// continues on a page whose measure is not the one it was placed against.
        /// </summary>
        /// <remarks>
        /// The same two questions placement asks, so an explicit, percentage or <c>min</c>/<c>max</c>-clamped
        /// width, and an <c>rtl</c> containing block, come out exactly as they would have had the box been
        /// placed there. Only its inline frame changes: <see cref="Location"/>'s block-axis coordinate is
        /// where the box already is. A box whose width its own engine decides (a table, a grid) is left alone
        /// by the caller.
        /// </remarks>
        internal async ValueTask RefitInlineFrame(Canvas g)
        {
            var top = Location.Y;
            var width = await CssLayoutEngine.GetBoxWidth(g, this, top);

            ActualRight = Location.X + width + ActualBoxSizeIncludedWidth;
            Location = new PaintPoint(ResolveBlockInlineStart(ContainingBlock.ClientLeft, top), top);
            ActualRight = Location.X + width + ActualBoxSizeIncludedWidth;
        }

        /// <summary>
        /// Where a forced break (css-break-3 §3.1) before <paramref name="child"/> puts it: the content top
        /// of the slot the break lands in. Null when no forced break falls before it, or when nothing
        /// precedes it in the flow for a break to fall after.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Re-derived at every placement, not latched once.</b> This is the frame's question, not the
        /// child's: it is resolved against the predecessor <i>this frame</i> placed, whose bottom edge is
        /// exactly the thing that moves between one placement and the next. Settling it in
        /// <see cref="PerformLayoutPrologue"/> instead — which runs once per box per layout — meant the
        /// answer had to survive every mechanism that retracts a pass's work, and it did not: the pass that
        /// <i>declines</i> to place an escaping break is not the pass that places it, and a prologue an
        /// enclosing engine re-opened in between retracted what the first had settled. Asking again costs
        /// one sibling walk and cannot go stale.
        /// </para>
        /// <para>
        /// The break is expressed by placing this box at the target rather than by inflating the
        /// <i>predecessor's</i> <c>ActualBottom</c> to reach it: that setter alters <c>Size.Height</c>, so a
        /// predecessor with a background or border would paint down to the page bottom — and, for a
        /// directional break, straight across the blank page, which would also make that slot look printable
        /// and so defeat its reservation. The predecessor's geometry is not the break's to change.
        /// </para>
        /// <para>
        /// Reaching the root without finding a predecessor means the child begins the flow, where a forced
        /// break has nothing to break from. Returning null there is what stops a <c>break-before</c> on the
        /// first element of a document — or on a heading whose <c>page</c> name merely starts the first
        /// named page — from manufacturing a blank page in front of it, which
        /// <see href="https://www.w3.org/TR/css-break-3/#break-between">§4.4</see> asks user agents not to
        /// do. Only the <i>target</i> is resolved by climbing: the break is still taken by the child, so the
        /// containers it begins keep their own position and span the boundary; moving them too is §3.1
        /// propagation proper, which is a separate question.
        /// </para>
        /// <para>
        /// Whether the break has already been taken is <see cref="PlacedByForcedBreak"/>'s to say, not this
        /// method's — it answers where the break lands, every time it is asked.
        /// </para>
        /// </remarks>
        internal double? ForcedBreakTopFor(CssBox child)
        {
            if (!child._isForcedBreak || child.HtmlContainer is not { } container) return null;

            // A measurement pass at a provisional position (flex/grid item sizing), or a monolithic
            // subtree whose own breaking is suppressed as monolithic content (css-break-3 §2, §4.1; #350: CssBox.LayoutContents suppresses
            // both this and CurrentFragmentainer for such a subtree) - either way, nothing here should act
            // on a break. Reading the flag those callers already set (rather than IsFragmenting, which is
            // equally false once layout has simply finished and no pass is running at all - a shape
            // ForcedBreakTargetIsTheFramesTests deliberately exercises by asking post-layout, exactly to
            // pin that the target is re-derived rather than latched) is what tells the two apart. Declining
            // here, rather than computing a target nothing will act on, is also what keeps a measurement
            // pass from spending this child's one-shot PlacedByForcedBreak latch before the real fill ever
            // sees it.
            if (container.SuppressWordPageBreaks) return null;

            // The break falls between this box and whatever precedes it in the flow. For a container's
            // *first* in-flow child that is not a sibling of its own: §3.1's break point before it is the
            // same break point as the one before its container, so the predecessor to resolve the target
            // against is found by climbing the chain of containers this box begins. A climb that reaches
            // the root means nothing precedes this box in the flow at all — there is nothing to break from,
            // and taking a break anyway would manufacture a blank page in front of the first content in the
            // document.
            if (DomUtils.PrecedingBoxAcrossFirstChildChain(child) is not { } breakAnchor) return null;

            // HtmlContainer.PageSize.Height is already margin-free (PdfGenerator.SetContent subtracts both
            // page margins up front) - a page's real content band is the "shifted grid"
            // [k·PageSize.Height + MarginTop, (k+1)·PageSize.Height + MarginTop), not raw multiples of
            // PageSize.Height from document Y=0. PageIndexOf/PageTopOf are the single, unambiguous
            // definition of that grid (matching what the painter's own per-page clip and the fragment
            // builder's slot walk already use) - computing this via raw modulo arithmetic against
            // PageSize.Height alone (as this used to) silently lands a marginTop-wide band, right at the end
            // of every raw page, one whole page short.
            //
            // The epsilon implements css-break-3 §4.4's "no empty fragmentainer for a single forced break at
            // a boundary": a sibling whose content ENDS flush on a slot boundary (e.g. a full-bleed cover
            // sized exactly to its page's band) already satisfies the break - the target is that boundary
            // itself, not the slot after it (which manufactured a blank page). A zero-height sibling sitting
            // AT the boundary (the consecutive-forced-breaks case - it was itself relocated there by its own
            // preceding break) occupies the LATER slot, so the break between it and this box still pushes
            // past it, preserving the intentional blank page.
            // StaticBottom, and the previous sibling's static top, throughout: a relative offset moves a box
            // visually without affecting the layout of anything around it (CSS 2.1 §9.4.3), so it must not
            // decide which slot the break lands in either.
            var prevBottom = breakAnchor.StaticBottom;
            var prevTop = breakAnchor.Location.Y - breakAnchor.RelativeOffsetY;
            var slot = container.SlotEndingAt(prevBottom) + 1;

            if (prevTop >= container.PageTopOf(slot) - HtmlContainerInt.PageBoundaryEpsilon)
            {
                slot = container.SlotStartingAt(prevTop) + 1;
            }

            return container.PageTopOf(slot);
        }

        /// <summary>
        /// Steps <paramref name="child"/> past any slot on the wrong side for its directional forced break
        /// (css-break-3 §3.1's <c>left</c>/<c>right</c>/<c>recto</c>/<c>verso</c>, which force one <i>or
        /// two</i> page breaks), reserving each slot stepped over as a deliberately-blank page.
        /// </summary>
        /// <param name="child">the box taking the break</param>
        /// <param name="top">where the break has put it so far, its preserved top margin included</param>
        /// <param name="margin">
        /// that same preserved top margin, re-applied at every slot the box is stepped over to
        /// </param>
        /// <returns>where it lands, and the last slot reserved on the way — null if none was</returns>
        /// <remarks>
        /// <para>
        /// The content after the break has to <i>begin</i> on a page of the requested side, so the side is
        /// checked against where the box actually lands — which the preserved margin can carry past the slot
        /// the break itself reached. <paramref name="margin"/> travels with the box across every step, so it
        /// is preserved on whichever page the box ends up opening. Bounded rather than a plain <c>if</c>
        /// because a margin taller than a band can carry the box past the slot the step just chose; two
        /// rounds settle every case a single alternation can produce, and the small cap keeps a degenerate
        /// band from spinning.
        /// </para>
        /// <para>
        /// Gated on <see cref="HtmlContainerInt.IsFragmenting"/> because inside monolithic content
        /// (multicol's virtual single-column first pass, and the flex/grid/table engines) and during a
        /// measurement pass at a provisional position, the child's coordinates are not where it ends up — a
        /// reservation made from them would materialize a blank page nowhere near the real content. A
        /// directional break degrades to a plain page break there, the same engine-independence boundary the
        /// other break machinery already has. Asked while filling a column too, now that the break genuinely
        /// reaches the page it names: the coordinates it steps through are the page grid's either way, so a
        /// directional break inside a multi-column container reserves its blank page exactly as it does
        /// outside one. It used to be excluded, because reserving a page while the box merely moved to the
        /// next column honoured half of a decision.
        /// </para>
        /// </remarks>
        private static (double Top, int? ReservedBlankSlot) StepPastSlotsOnTheWrongSide(
            CssBox child, double top, double margin)
        {
            int? reservedBlankSlot = null;

            for (var guard = 0;
                 child._forcedBreakSide is not PageSide.Any
                 && child.HtmlContainer!.IsFragmenting
                 && guard < 4;
                 guard++)
            {
                var landing = child.HtmlContainer.SlotStartingAt(top);

                if (BreakValues.SlotIsOn(landing, child._forcedBreakSide))
                    break;

                child.HtmlContainer.SetBlankSlotReservation(child, landing);
                reservedBlankSlot = landing;
                top = child.HtmlContainer.PageTopOf(landing + 1) + margin;
            }

            return (top, reservedBlankSlot);
        }

        /// <summary>
        /// Where a frame has decided to put a block-level child, decided <i>before</i> that child's inline
        /// size is resolved so the size can be resolved against the page the offset lands on.
        /// </summary>
        /// <param name="Left">
        /// the containing block's content left edge. The child's own left margin is added to it at commit
        /// rather than here, because <c>margin: auto</c> resolves against the very inline size this offset
        /// is settled ahead of (CSS 2.1 §10.3.3).
        /// </param>
        /// <param name="Top">
        /// the child's border-box top — the coordinate whose page decides the child's measure, per
        /// <see href="https://www.w3.org/TR/css-page-3/#page-model">css-page-3 §5.1</see>.
        /// </param>
        /// <param name="PositionedInBlockFlow">
        /// whether this frame's block-flow arithmetic produced <see cref="Top"/> at all. False for a table
        /// cell (its engine positions it) and for an absolutely or fixed positioned box (positioned from
        /// its containing block by <see cref="CommitBlockChildOffset"/>, and out of flow, so no page break
        /// falls before it): for those, <see cref="Top"/> only reports where the box already sits.
        /// </param>
        private readonly record struct BlockChildOffset(double Left, double Top, bool PositionedInBlockFlow);

        /// <summary>
        /// Decides where <paramref name="child"/> goes in this frame, without writing it.
        /// </summary>
        /// <returns>
        /// the offset to commit, or null when the child declines to be placed here at all: <c>§5.2</c>'s
        /// margin truncation can conclude that the break falls <i>before</i> it, in which case this records
        /// the request and returns without writing a position or a registration, and the child contributes
        /// no fragment to the fragmentainer being filled.
        /// </returns>
        /// <remarks>
        /// <para>
        /// Everything here is resolved against boxes only this frame can see — the previous in-flow sibling
        /// this frame placed, the keep-with-next run chained to it, and the fragmentainer that run started
        /// in. That is why it is the parent's and not the child's, even though every field it writes belongs
        /// to the child: a break point is between two children, so no child can answer it alone.
        /// </para>
        /// <para>
        /// Synchronous, deliberately. Deciding an offset consults nothing that has to be fetched or
        /// measured — and, in particular, nothing about the child's own inline size, which is what lets the
        /// size be resolved against the answer instead of the other way round.
        /// </para>
        /// </remarks>
        private BlockChildOffset? ResolveBlockChildOffset(CssBox child)
        {
            if (child.DerivedStyle.ActualDisplay != Keywords.TableCell)
            {
                if (child.Position.Value is PositionMode.Static or PositionMode.Relative or PositionMode.Sticky)
                {
                    // A flex or grid item does not follow its previous sibling in block flow: its engine positions it, and an item in the
                    // container's first row is measured at its content top. Stacked below the item beside it, a table in a second item was
                    // measured against a page foot it never reaches, split there, and the container came out up to a page band too tall
                    // (issue #2556). An item in a later row does start lower (ItemAbove): measured at the top, a table in it split at the
                    // wrong place and what followed it was drawn over its rows.
                    var prevSibling = IsFlexOrGridItem(child) ? ItemAbove(child) : PreviousInFlowSibling(child);

                    var left = child.ContainingBlock.ClientLeft;
                    // prevSibling.ActualBottom is already the outer border-box edge (CssBox.
                    // ActualBottom = Location.Y + content height + padding + border, per its own
                    // getter/ApplyHeight/MarginBottomCollapse - all three fold border-bottom in
                    // exactly once) - adding prevSibling.ActualBorderBottomWidth again here double-
                    // counted it, pushing every box that follows a bordered sibling an extra
                    // border-bottom-width too far down. CollapsedMarginBefore's own internal bookkeeping
                    // (anchor.ActualBottom + anchor.ActualBorderBottomWidth, then subtracting
                    // prevSibling's own equivalent) is unaffected by this fix: those two terms already
                    // cancel out exactly when anchor == prevSibling (the common case), and a
                    // self-collapsing prevSibling always has zero border by definition
                    // (IsMarginCollapseThrough requires it), so the residual term vanishes there too.
                    // StaticBottom (not ActualBottom) so a relatively-positioned previous sibling's
                    // visual offset doesn't shift the child - CSS 2.1 §9.4.3, relative offsets never
                    // affect the layout of following content.
                    var baseTop = (prevSibling == null ? child.ContainingBlock.ClientTop : child.ParentBox == null ? child.Location.Y : 0) + (prevSibling?.StaticBottom ?? 0);
                    var top = baseTop + CollapsedMarginBefore(child, prevSibling);

                    // CSS Fragmentation Level 3 §5.2: "When an unforced break occurs before or
                    // after a block-level box, any margins adjoining the break are truncated to
                    // zero." A margin big enough to push the child across one or more page
                    // boundaries by itself (as opposed to actual content straddling a boundary,
                    // which BreakInside/orphans-widows handles separately, later in this frame) is
                    // exactly that case - real UAs (and Prince, which this mirrors) discard the
                    // whole margin and start the box flush at the very next page boundary rather
                    // than paginating through a wall of blank pages. Acid2's own
                    // "#top { margin-top: 100em }" is the canonical example: that margin alone
                    // spans several page heights with no real content in it at all. A negative
                    // collapsed margin can never trigger this (it only pulls top backward, never
                    // forward across a new boundary), and an ordinary margin that stays within the
                    // same page as prevSibling's bottom is completely unaffected. Per the same spec
                    // section, a margin AFTER a *forced* break is explicitly preserved, not
                    // truncated (only the margin BEFORE a forced break is - already handled above by
                    // bumping previousSiblingForBreak.ActualBottom to the next page's top) - so this
                    // only applies when the child's own placement isn't already forced-break-governed.
                    if (child._resumeTopOverride is { } resumedTop)
                    {
                        // The break before the child was taken on an earlier pass, which already worked
                        // out where it lands and already pulled any keep-with-next run along. This pass
                        // places it there. Re-deriving the decision instead would reach the same
                        // "does not fit" conclusion and break again, forever.
                        child._resumeTopOverride = null;
                        top = resumedTop;

                        // An escaping forced break is placed *here*, one pass after the arm below decided
                        // it, and that arm is not re-entered - so the two things it settles beyond the
                        // target are settled here instead, by asking the same questions again: that this
                        // box is placed by a forced break, which its *next* sibling reads through §5.2 and
                        // the margin walk-back, and the blank slot a directional break steps over to land
                        // on the side it names. Both were retracted in between by a prologue the engine
                        // re-opened (PassRewind.RollBackTo, from CssLayoutEngineColumns's own fill retry);
                        // losing the first put the following sibling ahead of the break, and losing the
                        // second landed the content on a page of the wrong side, which is precisely what
                        // the value asked about.
                        //
                        // Re-asserted rather than re-derived, unlike the target itself: see
                        // _escapedForcedBreakPending for the measurement that says the two are not the same
                        // thing here. `top` stays the record's either way - the break decision already
                        // worked that out and it must be used as-is (re-deriving it would reach the same
                        // "does not fit" conclusion and break again, forever).
                        if (child._escapedForcedBreakPending)
                        {
                            child._escapedForcedBreakPending = false;
                            child.PlacedByForcedBreak = true;

                            if (child._escapedForcedBreakBlankSlot is { } blankSlot)
                            {
                                child.HtmlContainer!.SetBlankSlotReservation(child, blankSlot);
                            }
                        }
                    }
                    else if (!child.PlacedByForcedBreak && ForcedBreakTopFor(child) is { } forcedTop)
                    {
                        // Which slot the forced break lands in, asked of this frame now rather than read
                        // off what the child's prologue latched a pass or more ago. Applied here, to the
                        // child, rather than by inflating the previous sibling's height to reach it: that
                        // predecessor's own geometry is not the break's to change.
                        //
                        // §5.2 truncates margins adjoining an *unforced* break only, so the margin on
                        // the new page's side of a forced break survives and opens that page. That is
                        // the child's own margin collapsed with its adjoining first-child chain - which
                        // is what CollapsedMarginBefore computes for a box with no previous sibling, and
                        // the break makes the child exactly that. The group computed against the real
                        // previous sibling is the wrong quantity: it also holds that sibling's
                        // margin-bottom, which belongs to the page being left.
                        child.PlacedByForcedBreak = true;

                        var forcedBreakMargin = CollapsedMarginBefore(child, null);
                        int? reservedBlankSlot;

                        (top, reservedBlankSlot) =
                            StepPastSlotsOnTheWrongSide(child, forcedTop + forcedBreakMargin, forcedBreakMargin);

                        // css-break-3 §4.4's blank-page idiom: a forced break can land a box that carries
                        // no printable content of its own alone on a slot (an empty break marker between
                        // two "break-after: always" siblings is the canonical case). Without an explicit
                        // reservation, CSS Paged Media 3 §3.2's content-empty-page skip
                        // (FragmentEmitter.Finish) would drop that slot from the output entirely, silently
                        // discarding the deliberate blank page - the layout-position half of this (which
                        // slot the box lands on) was already correct without it. Skipped when a directional
                        // step already reserved a slot for this box: the dictionary holds one slot per
                        // owner, and the stepped-over slot must keep it - the box's own landing slot is what
                        // a directional break exists to carry real content to.
                        if (reservedBlankSlot is null)
                        {
                            child.HtmlContainer!.SetBlankSlotReservation(
                                child, child.HtmlContainer.SlotStartingAt(top));
                        }

                        // §3.1: a forced *page* break is not a nested fragmentainer's to satisfy. The page
                        // vehicle is realized by placement, and placing the child at `top` inside a column
                        // puts it past that column's band - which the container's own overflow arm then
                        // reads as "start the next column", one column over instead of one page over. So
                        // the break is stated as a record instead, marked as escaping: the columns engine
                        // stops opening columns for it and hands it up to the page driver, which already
                        // knows how to open the page this target names.
                        //
                        // What this arm settled travels with the request, because the pass that places the
                        // box takes the resumed-target branch above and never re-enters this one - and the
                        // prologue the engine re-opens in between retracts both of them.
                        if (child.HtmlContainer!.IsFragmenting
                            && child.HtmlContainer.CurrentFragmentainer is { HasOwnBand: true })
                        {
                            child._escapedForcedBreakPending = true;
                            child._escapedForcedBreakBlankSlot = reservedBlankSlot;
                            child.RequestBreakBefore(top, escapesNestedFragmentainer: true);
                            return null;
                        }

                        // The pass has just stepped over one or more slots without ending, so the
                        // fragmentainer it is filling from here on is the one this child lands in, not
                        // the one the pass opened with. The emitter has always known this
                        // (FragmentEmitter.EmitPass takes a `throughSlot`); the cursor has to know it
                        // too, or every later question about "the fragmentainer being filled" answers
                        // about a band the pass has left behind. Measured: a box placed by this break
                        // whose first fragment cannot meet its own `orphans` minimum was read as having
                        // room above it in this fragmentainer - it sits at the very top of one - so the
                        // §5.4 mover pushed it one page further and left the page the break named blank.
                        child.HtmlContainer.CurrentFragmentainer?.StepOverTo(
                            child.HtmlContainer.SlotStartingAt(top));
                    }
                    // A previous sibling that a forced break placed and that contributes no height of
                    // its own - the empty "<div class='page-break'>" marker - puts the break
                    // immediately before the child, so the child's margin adjoins a *forced* break and
                    // §5.2 preserves it rather than truncating it. Without this the flush-boundary
                    // convention below reads the marker's position (exactly a slot top, so one epsilon
                    // earlier is the previous slot) as a boundary the child's margin crossed, and
                    // discards the margin.
                    //
                    // A *first* in-flow child has no previous sibling to resolve against, but the break
                    // point before it is a real one all the same: baseTop is already defined for it
                    // (the containing block's own content top, above) and the boundary test below reads
                    // nothing else from the sibling, so the arithmetic needs no predecessor. Only the
                    // root is excluded - it has nothing before it for a break to fall between, and a
                    // break-before published from the context root would have no parent link to travel
                    // up (see PublishBreakToTheContextRoot).
                    else if (!child._adjoinsForcedBreakPoint && child.ParentBox is not null
                             && !(prevSibling is { PlacedByForcedBreak: true } marker && marker.IsMarginCollapseThrough()))
                    {
                        // Same shifted grid the fragment builder/the forced-break logic above use (see
                        // HtmlContainer.PageIndexOf's own doc comment) - matching
                        // BreakInside_Avoid_PositionsAtTopOfNextPage's already-established convention, and
                        // mirroring the forced-break flush-fit rule above. The constraint is over the band
                        // baseTop *ends* in - baseTop is the predecessor's bottom edge - and the question
                        // asked of it is FallsPast, which carries the same bottom-edge convention. That is
                        // deliberate rather than a slip: a child landing flush ON the band's bottom has not
                        // crossed it, because it is the first thing in the next band and there is nothing
                        // for the margin to be truncated against. The top-edge convention (BlockConstraint.
                        // For, Straddles) would call that a crossing and truncate a margin that never
                        // spanned anything - which is why the two are separate members rather than one.
                        // An unpaginated pass has no band at all and so nothing to cross out of, which
                        // EndingAt answers by naming no fragmentainer.
                        var boundary = BlockConstraint.EndingAt(child.HtmlContainer!, child, baseTop);

                        // A first child whose parent's leading padding or border has already crossed out of
                        // the fragmentainer being filled: the break falls before the child, and the parent,
                        // left with nothing on this page but that leading edge, moves whole. Asked of the live
                        // fragmentainer, not of the band baseTop ends in - that band is already the next one,
                        // so the child used to be placed at the parent's content top there (plus its own top
                        // margin, which then "crossed" nothing) while this pass still filled the previous page.
                        // Its first line then resumed at the next band's top, above the child's own box. The
                        // child's own margin is beside the point: it only made the mismatch larger.
                        if (prevSibling is null
                            && child.HtmlContainer is { IsFragmenting: true, CurrentFragmentainer: { } filling }
                            && HtmlContainerInt.FallsPast(baseTop, filling.Band))
                        {
                            child.RequestBreakBefore(filling.BandBottom);
                            return null;
                        }

                        if (boundary.FallsPast(top))
                        {
                            // The band's own bottom, which is the next one's top: bands are contiguous,
                            // so "start at the next slot" and "start where this band ends" are the same
                            // coordinate, and the second is the one the question above was asked in.
                            var newTop = boundary.AbsoluteBandBottom;

                            // css-break §3.1 keep-with-next: the child is about to relocate to the next
                            // page's content top, which would otherwise strand a preceding
                            // break-after/break-before: avoid run (e.g. the UA default
                            // `h1-h6 { break-after: avoid }`) alone at the bottom of the page it's
                            // leaving - see CssLayoutEngineTable's identical whole-table pre-check
                            // (LayoutCells) and OffsetTopWithKeepWithNextRun, which this mirrors. Pull
                            // the run along when it starts on this same page and its own height still
                            // fits the destination page's band; an unsatisfiable avoid is relaxed per
                            // spec and the child moves alone, exactly as before. Unlike those two
                            // siblings' guards, this one doesn't also require the child's own
                            // (not-yet-laid-out) content to fit alongside the run: a
                            // break-inside:avoid/orphans-widows box must land whole or the move is
                            // pointless, but the child is free to fragment across further pages on its
                            // own afterward (a table re-applies its per-row break logic, an ordinary
                            // block just keeps flowing) - only the run needs a page to itself.
                            var keepWithNextRun = DomUtils.GetPrecedingKeepWithNextRun(child, FragmentationContext.Page);
                            // Not in a column: every column of a container shares one band, so there is no lower
                            // coordinate to translate the run to. The break the column loop raises for this child
                            // moves the run by stating itself before its head instead (ColumnBreakFallsBefore) - and a
                            // run translated here as well stays in the column it was laid out in, while its recorded
                            // geometry says it is on the page after.
                            if (keepWithNextRun.Count > 0
                                && child.HtmlContainer!.CurrentFragmentainer is not { HasOwnBand: true })
                            {
                                var runTop = keepWithNextRun[0].Location.Y;
                                var extraAbove = top - runTop;
                                // Asked the same way as the boundary above, so the two are comparable -
                                // a run head flush on the boundary belongs to the band the constraint
                                // names, not the one after it.
                                var runStartsOnSamePage =
                                    child.HtmlContainer!.SlotEndingAt(runTop) == boundary.Fragmentainer!.SlotIndex;

                                // The run is translated in place (OffsetTop below) rather than re-measured,
                                // so it only lands correctly when the page it is leaving and the page it is
                                // pulled onto share one measure - otherwise it arrives still wrapped for the
                                // page it left, which is exactly the defect the per-page reflow loop exists
                                // to remove, and worse than the stranded-run this pull was trying to avoid
                                // (mirrors CssBox.TryKeepFewerLinesForWidows's identical §5.4 decline).
                                if (extraAbove > 0 && runStartsOnSamePage
                                    && extraAbove <= boundary.AtNextSlot().NextBandHeight
                                    && child.HtmlContainer.MeasureIsSharedBetween(
                                        boundary.Fragmentainer.SlotIndex, boundary.Fragmentainer.SlotIndex + 1))
                                {
                                    var groupOffset = newTop - runTop;

                                    foreach (var member in keepWithNextRun)
                                    {
                                        member.OffsetTop(groupOffset);
                                    }

                                    newTop += extraAbove;
                                }
                            }

                            // The margin pushed the child out of the fragmentainer being filled, so the
                            // break falls *before* it: it produces no fragment here at all, and resumes
                            // at newTop in the next one (css-break-3 §4.4). Where breaking is not live -
                            // a measurement pass, or monolithic content - the box is simply placed at
                            // that target, exactly as it was before this became a break decision.
                            if (child.HtmlContainer!.IsFragmenting)
                            {
                                child.RequestBreakBefore(newTop);
                                return null;
                            }

                            // Breaking is not live here (a measurement pass, or monolithic content), so
                            // the child is simply placed at the target a break would have named - flush
                            // at the next band's top, without a pass boundary to carry the cursor there
                            // on its own. Any further content this same (possibly suppressed-but-real,
                            // see LayoutTheRemainderMonolithically) pass places has to see a truthful
                            // "band being filled" - see #435.
                            child.HtmlContainer.CurrentFragmentainer?.StepOverTo(
                                child.HtmlContainer.SlotStartingAt(newTop));
                            top = newTop;
                        }
                    }

                    // css-page-floats' float: top/top-bottom/snap reserves room at the head of whichever
                    // page it lands on (HtmlContainerInt.TopFloatAreaHeightsBySlot, seeded into
                    // ReserveBandStart by LayoutDocument once ResolvePageFloatsForThisAttempt has decided
                    // it). Applied as an unconditional floor rather than only when this child is detected
                    // to be "the first thing on a fresh page": for a box comfortably mid-page,
                    // PageTopOf(slot) + inset is always far below its own top already, so the Math.Max is
                    // a no-op everywhere except exactly where top would otherwise land inside the reserved
                    // strip at a page's own start - which this reaches without needing to detect that case
                    // directly. Pages tile with no gap (PageBottomOf(k) == PageTopOf(k+1)), so this same
                    // floor also covers a resumed pass's or a forced/margin-truncated break's target: every
                    // one of those computed `top` above as some page's own content-band top, and this only
                    // ever pushes it further down, never back up, so it cannot undo any of those decisions.
                    if (child.HtmlContainer is { HasRealPageGrid: true, TopFloatAreaHeightsBySlot.Count: > 0 } topFloatContainer)
                    {
                        // SlotStartingAt, not PageIndexOf: `top` is a top edge, and PageIndexOf applies no
                        // boundary convention of its own - a top edge landing exactly on (or within
                        // floating-point noise above) a boundary belongs to the slot it opens, not the one
                        // it closes (HtmlContainerInt.SlotStartingAt's own remarks).
                        var landingSlot = topFloatContainer.SlotStartingAt(top);
                        if (topFloatContainer.TopFloatAreaHeightsBySlot.TryGetValue(landingSlot, out var topInset) && topInset > 0)
                        {
                            top = Math.Max(top, topFloatContainer.PageTopOf(landingSlot) + topInset);
                        }
                    }

                    // The same floor for a page float that resolved against a column (float-reference:
                    // column): its room is reserved at the head of that column's own band, which the column's
                    // fragmentainer carries (CssLayoutEngineColumns.FillColumns seeds it), not at the head
                    // of the page.
                    if (child.HtmlContainer is { HasRealPageGrid: true, CurrentFragmentainer: { HasOwnBand: true } columnContext } columnContainer
                        && columnContext.SlotIndex == columnContainer.SlotStartingAt(top)
                        && columnContext.BandStartInsetOf(columnContext.SlotIndex) is > 0 and var columnTopInset)
                    {
                        top = Math.Max(top, columnContext.BandTop + columnTopInset);
                    }

                    return new BlockChildOffset(left, top, PositionedInBlockFlow: true);
                }
            }

            // Nothing in this frame's block flow to decide: a table cell is positioned by the table engine,
            // and an out-of-flow box by its containing block at commit. Reporting where the box already
            // sits keeps its measure resolved against the same coordinate it always was.
            return new BlockChildOffset(0, child.Location.Y, PositionedInBlockFlow: false);
        }

        /// <summary>
        /// CSS 2.1 §9.4.3's near/far offset resolution for one axis: the near offset (<c>left</c>/<c>top</c>)
        /// wins when set; if it's <c>auto</c> and the far offset (<c>right</c>/<c>bottom</c>) isn't, the far
        /// offset applies with its sign flipped; if both are <c>auto</c>, the offset is 0.
        /// </summary>
        private static double ResolveNearFarOffset(
            CssProperty<CssKeywordOrValue<AutoKeyword, LengthOrCalc>> near,
            CssProperty<CssKeywordOrValue<AutoKeyword, LengthOrCalc>> far,
            double? basis, CssBox box)
        {
            // A percentage against an indefinite basis computes to `auto` (the engines agree, css-position-3
            // section 3.3 then takes over: auto near with a set far offset moves the box the other way).
            var nearValue = near.Value;
            var farValue = far.Value;
            var nearSet = nearValue.IsValue && (basis is not null || !DependsOnPercentage(nearValue.Value!.Value));
            var farSet = farValue.IsValue && (basis is not null || !DependsOnPercentage(farValue.Value!.Value));

            if (nearSet || !farSet)
            {
                return nearSet ? CssValueParser.ParseLength(nearValue.Value!.Value, basis ?? 0, box) : 0;
            }

            return -CssValueParser.ParseLength(farValue.Value!.Value, basis ?? 0, box);
        }

        /// <summary>
        /// Places an absolutely positioned box with <c>top: auto</c> and a set <c>bottom</c> against its containing
        /// block's bottom edge. Idempotent (it moves by the difference from where the box is), so the containing block can
        /// run it again with its final height: <paramref name="finalizedBorderBoxHeight"/> is that height, or null to read the
        /// ancestor's provisional one.
        /// </summary>
        private void PlaceAbsoluteBottomEdge(double? finalizedBorderBoxHeight)
        {
            var nearestPositionedAncestor = DomUtils.GetNearestPositionedAncestor(this);
            var inlineContainingBlock = DomUtils.InlineContainingBlockOf(nearestPositionedAncestor);

            // A child of a grid container whose containing block is that grid is placed against the grid area its lines name (css-grid-1 section 9).
            var area = ReferenceEquals(nearestPositionedAncestor, ParentBox) ? GridContainingArea : null;
            var bottom = CssValueParser.ParseLength(Bottom.Value.Value!.Value, area?.Height ?? AbsoluteContainingBlockHeight(nearestPositionedAncestor, finalizedBorderBoxHeight), this);

            // Unlike ActualRight/ActualWidth (resolved for every box, including this ancestor,
            // before its children are laid out - see the GetBoxWidth call earlier in this
            // method), a block-container ancestor's ActualBottom is only finalized by
            // ApplyHeight/MarginBottomCollapse AFTER all of its children (including this box)
            // have already run their own PerformLayoutImp - so ClientBottom here would still be
            // reading a provisional, usually-wrong value. Resolve the ancestor's border-box
            // height directly from its own declared CSS Height (independent of child layout
            // order) when it has one; only fall back to its (possibly still-provisional)
            // ActualBottom for an auto-height ancestor, where there is no better source yet.
            var ancestorPaddingBoxBottom = inlineContainingBlock?.Bottom
                ?? nearestPositionedAncestor.Location.Y
                   + (finalizedBorderBoxHeight ?? CssLayoutEngine.GetBoxHeight(nearestPositionedAncestor)
                      ?? nearestPositionedAncestor.ActualBottom - nearestPositionedAncestor.Location.Y)
                   - nearestPositionedAncestor.ActualBorderBottomWidth;

            var actualBottom = (area?.Bottom ?? ancestorPaddingBoxBottom) - bottom;

            var delta = actualBottom - ActualBottom;

            OffsetTop(delta);
        }

        /// <summary>
        /// Re-places an absolutely positioned box whose <c>top</c> or <c>bottom</c> is a percentage, now that the
        /// auto-height containing block that forms its basis has its final height
        /// (<paramref name="finalizedBorderBoxHeight"/>); the first placement could only see a provisional one.
        /// </summary>
        private void RevisePercentageInsets(double finalizedBorderBoxHeight)
        {
            if (Position.Value is not PositionMode.Absolute) return;

            if (Top.Value.IsValue)
            {
                if (!DependsOnPercentage(Top.Value.Value!.Value)) return;

                var ancestor = DomUtils.GetNearestPositionedAncestor(this);
                var offset = CssValueParser.ParseLength(Top.Value.Value!.Value,
                    AbsoluteContainingBlockHeight(ancestor, finalizedBorderBoxHeight), this);
                var shift = offset - _placedPercentageInsetTop;

                if (Math.Abs(shift) > 0.01) OffsetTop(shift);
                _placedPercentageInsetTop = offset;
            }
            else if (Bottom.Value.IsValue && DependsOnPercentage(Bottom.Value.Value!.Value))
            {
                PlaceAbsoluteBottomEdge(finalizedBorderBoxHeight);
            }
        }

        /// <summary>
        /// Moves an absolutely positioned box whose <c>top</c> or <c>bottom</c> refers to its containing block's height to where that height, now final
        /// (<paramref name="finalizedBorderBoxHeight"/>, the containing block's border box), puts it: a set <c>bottom</c> with <c>top: auto</c>, or a
        /// percentage <c>top</c> or <c>bottom</c>. A length <c>top</c> does not depend on the height and leaves the box where it is. Only the block axis
        /// moves, so the box keeps its horizontal position, static or not, and nothing is laid out again.
        /// </summary>
        internal void PlaceAgainstFinalContainingBlockHeight(double finalizedBorderBoxHeight)
        {
            if (Position.Value is not PositionMode.Absolute) return;

            if (Top.Value.IsValue)
                RevisePercentageInsets(finalizedBorderBoxHeight);
            else if (Bottom.Value.IsValue)
                PlaceAbsoluteBottomEdge(finalizedBorderBoxHeight);
        }

        private static bool DependsOnPercentage(LengthOrCalc value) =>
            value.IsCalc ? value.CalcText!.Contains('%') : value.Length!.Value.Type == Length.Unit.Percent;

        /// <summary>
        /// The height a <c>top</c>/<c>bottom</c> percentage on a relatively positioned box refers to: its containing
        /// block's content height, or null when that block's height is not definite.
        /// </summary>
        private static double? RelativeContainingBlockHeight(CssBox box)
        {
            // A table's rows, row groups and cells refer to the height their parent part declares, not the height it ends up with: the table distributes
            // extra height over its rows, so no used height is definite until the table is done.
            if (box.DerivedStyle.ActualDisplay is Keywords.TableRow or Keywords.TableRowGroup or Keywords.TableHeaderGroup or Keywords.TableFooterGroup or Keywords.TableCell
                && box.ParentBox is { } part)
            {
                return CssLayoutEngine.HasDefiniteHeight(part) && !CssValueParser.DependsOnPercentage(part.Height)
                    ? CssValueParser.ParseLength(part.Height, 0, part)
                    : null;
            }

            var block = box.ContainingBlock;
            if (CssLayoutEngine.ResolveDefiniteHeightValue(block) is not { } height) return null;

            return Math.Max(0, height - block.ActualBorderTopWidth - block.ActualBorderBottomWidth
                               - block.ActualPaddingTop - block.ActualPaddingBottom);
        }

        /// <summary>
        /// The width of an absolutely positioned box's containing block, which <paramref name="ancestor"/> (the nearest
        /// positioned ancestor) forms: an inline's own rectangle, or a block's padding box (CSS 2.1 sections 10.1 and
        /// 10.2). The one measure both the <c>left</c>/<c>right</c> placement and the auto-width fill resolve a
        /// percentage against, so the two cannot disagree.
        /// </summary>
        internal static double AbsoluteContainingBlockWidth(CssBox ancestor)
        {
            if (DomUtils.InlineContainingBlockOf(ancestor) is { } inlineContainingBlock)
                return inlineContainingBlock.Width;

            return Math.Max(0, ancestor.ActualWidth - ancestor.ActualBorderLeftWidth - ancestor.ActualBorderRightWidth);
        }

        /// <summary>
        /// The height of an absolutely positioned box's containing block, which <paramref name="ancestor"/> (the nearest
        /// positioned ancestor) forms: an inline's own rectangle, or a block's padding box (CSS 2.1 section 10.1). The
        /// ancestor's declared height is read directly, since its content-driven <c>ActualHeight</c> is still provisional
        /// while its children are being placed.
        /// </summary>
        internal static double AbsoluteContainingBlockHeight(CssBox ancestor, double? finalizedBorderBoxHeight = null)
        {
            if (DomUtils.InlineContainingBlockOf(ancestor) is { } inlineContainingBlock)
                return inlineContainingBlock.Height;

            var borderBoxHeight = finalizedBorderBoxHeight
                ?? CssLayoutEngine.GetBoxHeight(ancestor)
                ?? ancestor.ActualHeight;

            return Math.Max(0, borderBoxHeight - ancestor.ActualBorderTopWidth - ancestor.ActualBorderBottomWidth);
        }

        /// <summary>
        /// Resolves a <c>left</c>/<c>top</c>/<c>right</c>/<c>bottom</c> offset for the absolute/fixed
        /// positioning branches below, where the counterpart edge is never consulted (unlike the
        /// relative-positioning near/far resolution in <see cref="ResolveNearFarOffset"/>) - an <c>auto</c>
        /// offset simply contributes 0. Internal (not private) so <see cref="Fragmentation.FragmentEmitter"/>
        /// can re-run the same resolution against a per-slot basis for a fixed box on a mixed-page-size
        /// document, mirroring exactly what this method already computes here for the base page.
        /// </summary>
        internal static double ResolveOffsetOrZero(
            CssProperty<CssKeywordOrValue<AutoKeyword, LengthOrCalc>> offset, double basis, CssBox box) =>
            offset.Value.Value is { } value ? CssValueParser.ParseLength(value, basis, box) : 0;

        /// <summary>
        /// CSS 2.1 §9.5.1 rule 6 -- a float's outer top may not be lower than the top of the
        /// line box it appears in. A float is laid out here as an ordinary block child, so inline
        /// content before it has already closed a line and the float landed on the NEXT one. The case
        /// that found this: a bordered badge that belongs beside a heading in the same table cell was
        /// drawn a line below it.
        ///
        /// Scoped to the one shape that means the float shares a line with what precedes it: the
        /// immediately preceding sibling is the ANONYMOUS block the parser wrapped that inline run in
        /// (no HtmlTag of its own) and it ended with a line box. A float after a real block-level
        /// sibling starts below it, which is what a browser does too, and a float with `clear` is left
        /// to <c>ClearBox</c>. Returns null when the rule does not apply.
        /// </summary>
        /// <remarks>
        /// <paramref name="child"/> is unwrapped first (see <see cref="UnwrapSoleFloatChild"/>): the DOM
        /// correction pass that separates a float from a run of inline content sometimes leaves it as the
        /// only child of its own anonymous block, one level below the direct sibling this method's index
        /// lookup expects, rather than as that direct sibling itself - <c>child.IsFloated</c> and
        /// <c>child.Clear</c> would both read false/none off that wrapper (neither property is anything a
        /// plain block box carries), and <c>Boxes.IndexOf(child)</c> would find the wrapper's own correct
        /// position among its siblings regardless, so unwrapping only for the floated-ness/clear checks
        /// - not for the index lookup, which must stay keyed on the actual sibling in <c>Boxes</c> - is
        /// what makes the rule reach a float sitting beside an atomic inline-level box's own anonymous
        /// wrapper (e.g. an `inline-table`) the same way it already reaches one beside plain inline text.
        /// </remarks>
        private double? FloatLineTop(CssBox child, double top)
        {
            var floated = UnwrapSoleFloatChild(child);
            if (!floated.IsFloated || floated.Clear.Value is not ClearMode.None) return null;

            var index = Boxes.IndexOf(child);
            if (index <= 0) return null;

            var prev = Boxes[index - 1];
            if (prev.HtmlTag is not null || prev.IsExcludedFromFlow || prev.LineBoxes.Count == 0) return null;

            var lineTop = prev.LineBoxes[^1].LineTop;
            return lineTop < top ? lineTop : null;
        }

        /// <summary>
        /// <paramref name="box"/> itself, unless it is a tag-less wrapper holding nothing but a single
        /// floated child - in which case that child, since it is what actually carries
        /// <see cref="IsFloated"/>/<see cref="StyleCarrier.Clear"/> for <see cref="FloatLineTop"/>'s purposes. Such a
        /// wrapper contributes no height of its own (a float is excluded from its parent's in-flow
        /// content), so it is otherwise indistinguishable from the float it holds.
        /// </summary>
        private static CssBox UnwrapSoleFloatChild(CssBox box) =>
            box.HtmlTag is null && box.Boxes.Count == 1 && box.Boxes[0].IsFloated ? box.Boxes[0] : box;

        // Where the box is in flow, before its own relative offset: what the content that goes around a float lays out against (CSS 2.1 section 9.4.3, relative
        // positioning is visual only), where Location/ActualRight/ActualBottom are where it is drawn. Equal to them for a box that is not relatively positioned.
        internal double FlowLeftEdge => Location.X - RelativeOffsetX;
        internal double FlowTopEdge => Location.Y - RelativeOffsetY;
        internal double FlowRightEdge => ActualRight - RelativeOffsetX;
        internal double FlowBottomEdge => ActualBottom - RelativeOffsetY;

        private void NoteRelativeOffset()
        {
            if (HtmlContainer is { } container) container.HasRelativeOffsets = true;
        }

        /// <summary>
        /// How far this box and every box it lies in have been moved by relative positioning, which is how far a box drawn here is from where it is in flow.
        /// </summary>
        private (double X, double Y) RelativeChainOffset(bool includeSelf)
        {
            double x = 0, y = 0;

            for (var current = includeSelf ? this : ParentBox; current is not null; current = current.ParentBox)
            {
                x += current.RelativeOffsetX;
                y += current.RelativeOffsetY;
            }

            return (x, y);
        }

        /// <summary>
        /// What to add to this float's <see cref="FlowLeftEdge"/>/<see cref="FlowTopEdge"/> (which take off its own offset) so that it is in the frame the lines of
        /// <paramref name="reader"/> are laid out in: the float is drawn with the offsets of every box it lies in, the reader's lines with those of every box
        /// the reader lies in, and the ones the two share cancel (CSS 2.1 §9.4.3: relative positioning is visual only, so text goes by where the float is in flow).
        /// Zero while no box in the document is relatively positioned.
        /// </summary>
        internal (double X, double Y) FrameDeltaFor(CssBox reader)
        {
            if (reader.HtmlContainer is not { HasRelativeOffsets: true }) return (0, 0);

            var above = RelativeChainOffset(includeSelf: false);
            var readers = reader.RelativeChainOffset(includeSelf: true);
            return (readers.X - above.X, readers.Y - above.Y);
        }

        internal double FlowLeftEdgeIn(CssBox reader) => FlowLeftEdge + FrameDeltaFor(reader).X;
        internal double FlowRightEdgeIn(CssBox reader) => FlowRightEdge + FrameDeltaFor(reader).X;
        internal double FlowTopEdgeIn(CssBox reader) => FlowTopEdge + FrameDeltaFor(reader).Y;
        internal double FlowBottomEdgeIn(CssBox reader) => FlowBottomEdge + FrameDeltaFor(reader).Y;


        /// <summary>
        /// Moves a <c>position: relative</c> box by its <c>left</c>/<c>top</c>/<c>right</c>/<c>bottom</c> offsets from where it was placed in flow, and records
        /// them (see the notes at the call in <see cref="CommitBlockChildOffset"/>). Every placement of such a box ends with this: a block-level child's, and a float
        /// flowed with inline content (CSS 2.1 section 9.4.3: a float is offset like any other box; only <c>absolute</c> and <c>fixed</c> leave the flow).
        /// </summary>
        /// <summary>The distance a <c>position: relative</c> box is moved by its offsets (CSS 2.1 section 9.4.3), horizontally and vertically.</summary>
        internal static (double X, double Y) ComputeRelativeOffset(CssBox child) =>
            (ResolveNearFarOffset(child.Left, child.Right, child.ContainingBlock.AvailableWidth, child),
             ResolveNearFarOffset(child.Top, child.Bottom, RelativeContainingBlockHeight(child), child));

        internal static void ApplyRelativeOffset(CssBox child)
        {
            var (offsetX, offsetY) = ComputeRelativeOffset(child);

            child.RelativeOffsetX = offsetX;
            child.RelativeOffsetY = offsetY;
            child.Location = new PaintPoint(child.Location.X + offsetX, child.Location.Y + offsetY);
            child.ActualBottom = child.Location.Y;
        }

        /// <summary>
        /// Writes the offset <see cref="ResolveBlockChildOffset"/> decided on, positions
        /// <paramref name="child"/> under whichever positioning scheme it uses, and registers the used page
        /// name it lands on.
        /// </summary>
        /// <remarks>
        /// Split from the decision so the child's inline size can be resolved in between: every line here
        /// that reads a size — the left margin (which <c>margin: auto</c> centres against the used width),
        /// a percentage relative offset, and <c>CssLayoutEngine.FloatBox</c>'s displacement scan — needs the
        /// size the box actually has, and the decision above needs none of it.
        /// </remarks>
        private void CommitBlockChildOffset(CssBox child, BlockChildOffset offset)
        {
            if (child.DerivedStyle.ActualDisplay != Keywords.TableCell)
            {
                if (offset.PositionedInBlockFlow)
                {
                    var top = FloatLineTop(child, offset.Top) ?? offset.Top;

                    // Placed afresh: an offset left from an earlier pass is not this placement's (it is applied again below).
                    child.RelativeOffsetX = 0;
                    child.RelativeOffsetY = 0;
                    child.Location = new PaintPoint(child.ResolveBlockInlineStart(offset.Left, top), top);
                    child.ActualBottom = top;

                    // Stamped on every block-flow placement, not only a run head's - a box's own record
                    // of "which pass currently holds my placement" has to reflect its latest one, whichever
                    // pass that turns out to be, since a box can be placed more than once across a layout
                    // (a rewind's own re-entry, PerformLayout's per-page reflow loop). See #384.
                    if (child.HtmlContainer is { } container)
                    {
                        child._placedByPass = container.CurrentPassIndex;
                        child._placedByPassGeneration = container.LayoutGeneration;
                        child._placedByPassRecordedAt = container.PassInvalidationCount;
                    }

                    // The root places itself (PerformLayout's (ParentBox ?? this) receiver), and §5.2's
                    // whole crossing question above is never asked of it - "only the root is excluded - it
                    // has nothing before it for a break to fall between." A descendant's margin can still
                    // collapse all the way up to the root (margin-collapse-through), landing it far down
                    // the document with no crossing ever decided anywhere - the one placement every other
                    // site's StepOverTo call is scoped to skip, and so the one that needs its own - #435.
                    if (child.ParentBox is null)
                    {
                        child.HtmlContainer?.CurrentFragmentainer?.StepOverTo(
                            child.HtmlContainer!.SlotStartingAt(top));
                    }

                    CssLayoutEngine.FloatBox(child);
                }

                if (child.Position.Value is PositionMode.Relative)
                {
                    // CSS 2.1 §9.4.3: for each axis, the "near" offset (left/top) wins when set; if
                    // it's auto and the "far" offset (right/bottom) isn't, the far offset applies
                    // with its sign flipped (moving the box the opposite direction from that edge);
                    // if both are auto, the offset is 0. Previously only left/top were ever read, so
                    // e.g. "bottom: -1em" with left/top both auto/unset was a silent no-op.
                    //
                    // The offsets are recorded (not just applied) because, per the same section,
                    // relative positioning is purely visual: following siblings and the parent's own
                    // content-driven height must lay out against the box's STATIC position, which
                    // StaticBottom recovers by backing RelativeOffsetY out again. Acid2's
                    // ".smile div { position: relative; bottom: -1em }" is exactly this: the mouth
                    // bar paints 1em lower, but ".chin"'s position must not move with it.
                    //
                    // A percentage refers to the containing block's width (left/right) or height (top/bottom),
                    // not the box's own size (CSS Positioned Layout 3 section 3.1). A containing block whose
                    // height is not definite leaves a top/bottom percentage as `auto`, as every engine does.
                    ApplyRelativeOffset(child);
                }

                if (child.Position.Value is PositionMode.Absolute)
                {
                    child._appliedPositionedAutoMarginTop = 0;
                    var nearestPositionedAncestor = DomUtils.GetNearestPositionedAncestor(child);

                    // CSS 2.1 §10.1: an absolutely positioned box's containing block is formed by
                    // the PADDING edge of its nearest positioned ancestor, so `left`/`top` are
                    // measured from there rather than from that ancestor's border-box edge
                    // (Location.X/Y) - and, like every other
                    // positioning scheme, the box's own margin still applies on top of that offset
                    // (previously dropped entirely here, unlike the static/relative branch above
                    // which already adds ActualMarginLeft). Acid2's own
                    // "[class~=one].first.one { position:absolute; margin: 36px 0 0 60px; }" inside
                    // ".picture" (which has a 1em border) exercises both of these: the missing
                    // margin alone lands the box ~36px/60px off, on top of the next sibling.
                    // NOT ClientLeft/ClientTop, which this used to read: those are the CONTENT
                    // edge (Location + border + padding), one padding inside the containing block,
                    // so a positioned ancestor with padding pushed every `left`/`top`-anchored
                    // descendant that far down and across. `right`/`bottom` were already measured
                    // from the padding edge, so the same box disagreed with itself depending on
                    // which pair of offsets it used. Measured against Chrome 141 on a
                    // `position: relative` box with `padding: 30pt 40pt; border: 10pt`, an absolute
                    // child at `top: 0; left: 0` (page margin subtracted, points):
                    //
                    //   Chrome              30.0, 30.0
                    //   before             70.0, 60.0   <- +40pt / +30pt, exactly the padding
                    //   after               30.0, 30.0
                    //
                    // and the same child at `bottom: 0; right: 0` agreed with Chrome before and
                    // after, as does every offset once the ancestor's padding is zero.
                    var inlineContainingBlock = DomUtils.InlineContainingBlockOf(nearestPositionedAncestor);
                    // With no positioned ancestor the containing block is the initial containing block (CSS 2.1 section 10.1): the page area, whose
                    // corner is where the container's margins end - not the root box, whose top also carries whatever margin its first descendant
                    // collapsed through it (the body's 8px by default), which made `top: 220px` land at 228.
                    var containingBlockOrigin = nearestPositionedAncestor.EffectiveParentBox is null
                                                && !DomUtils.FormsAbsoluteContainingBlock(nearestPositionedAncestor)
                                                && child.HtmlContainer is { } initialContainer
                        ? new PaintPoint(initialContainer.MarginLeft, initialContainer.MarginTop)
                        : nearestPositionedAncestor.FirstColumnFragmentOrigin ?? nearestPositionedAncestor.Location;
                    var containingBlockLeft = inlineContainingBlock?.Left
                                              ?? containingBlockOrigin.X + nearestPositionedAncestor.ActualBorderLeftWidth;
                    var containingBlockTop = inlineContainingBlock?.Top
                                             ?? containingBlockOrigin.Y + nearestPositionedAncestor.ActualBorderTopWidth;

                    // A child of a grid container that is its containing block is placed against the grid area its grid-column/grid-row lines name
                    // (css-grid-1 section 9), which the grid layout stated; its offsets and percentages resolve against that area, not the padding box.
                    var gridArea = ReferenceEquals(nearestPositionedAncestor, child.ParentBox) ? child.GridContainingArea : null;
                    if (gridArea is { } area)
                    {
                        containingBlockLeft = area.X;
                        containingBlockTop = area.Y;
                    }

                    var left = containingBlockLeft + child.ActualMarginLeft +
                               ResolveOffsetOrZero(child.Left, gridArea?.Width ?? AbsoluteContainingBlockWidth(nearestPositionedAncestor), child);

                    child._placedPercentageInsetTop = ResolveOffsetOrZero(child.Top, gridArea?.Height ?? AbsoluteContainingBlockHeight(nearestPositionedAncestor), child);
                    var top = containingBlockTop + child.ActualMarginTop + child._placedPercentageInsetTop;

                    // With both offsets on an axis `auto` the box sits at its static position, where it would be in flow (CSS 2.1 sections 10.3.7
                    // and 10.6.4): the parent's content edge across, and below the previous in-flow sibling down.
                    child.StaticRightEdge = null;
                    child.StaticBottomEdge = null;
                    if (StaticPositionIn(child) is { } staticPosition)
                    {
                        if (staticPosition.Left is { } staticLeft) left = staticLeft + child.ActualMarginLeft;
                        if (staticPosition.Top is { } staticTop) top = staticTop + child.ActualMarginTop;
                        child.StaticRightEdge = staticPosition.RightEdge;
                        child.StaticBottomEdge = staticPosition.BottomEdge;
                    }

                    // In a grid the static position rectangle is the grid area (css-grid-1 section 9: as if the box were the only item in it).
                    if (gridArea is { } staticArea)
                    {
                        if (!child.Left.Value.IsValue) left = staticArea.X + child.ActualMarginLeft;
                        if (!child.Top.Value.IsValue) top = staticArea.Y + child.ActualMarginTop;
                        child.StaticRightEdge = null;
                    }

                    child.Location = new PaintPoint(left, top);
                }

                if (child.Position.Value is PositionMode.Fixed)
                {
                    child._appliedPositionedAutoMarginTop = 0;
                    // Like every other positioning scheme (see the Absolute branch above, fixed for
                    // the same omission), the box's own margin still applies on top of the left/top
                    // offset - previously dropped entirely here. Acid2's own
                    // ".picture p + table + p { margin-top: 3em; }" (which legitimately matches the
                    // fixture's second, HTML4-DTD-auto-closed <p> - see Acid2RegressionTests) relies
                    // on this to shift that fixed-position paragraph down from underneath the first
                    // one's own fixed black bar. Percentages resolve against the page/viewport size
                    // (CSS2.1 §10.1: the initial containing block), not ScrollOffset (a scroll
                    // position, not a size) - not exercised by this fixture (uses em, not %) but
                    // wrong regardless. Pinned to page 1's own resolved band (PageGeometry.GetPage(0)),
                    // not the document's base configured PageSize - the same "always page 1" ICB
                    // convention GetBoxHeight's own ICB branch already follows, since a `@page :first`
                    // margin/size override changes what this canonical resolution should be relative to
                    // (issue #146); FragmentEmitter.ComputeFixedPageOffset corrects the delta for every
                    // LATER page relative to whatever this establishes here.
                    var pageZero = child.HtmlContainer!.PageGeometry.GetPage(0);
                    // The origin is the page AREA's own corner, not the sheet's: CSS 2.1 §10.1 makes the
                    // page area the containing block of a fixed box in paged media, so `left: 0` is the
                    // content edge, exactly where a browser printing the same document puts it. Anchoring
                    // at the sheet corner instead (what this did until the offsets below were paired with
                    // a page-area size basis) left the two halves disagreeing: a `left: 0; right: 0` box
                    // was given the content width - BandWidth, below - but drawn from the sheet edge, so
                    // it stopped a margin short of the right content edge instead of spanning the measure.
                    var left = child.HtmlContainer.MarginLeft + child.ActualMarginLeft
                               + ResolveOffsetOrZero(child.Left, pageZero.BandWidth, child);
                    var top = child.HtmlContainer.MarginTop + child.ActualMarginTop
                              + ResolveOffsetOrZero(child.Top, pageZero.BandHeight, child);
                    child.Location = new PaintPoint(left, top);
                }
            }

            // Register the used page name BEFORE any child lays out: descendants' page-break
            // decisions consult the per-page geometry table, whose slot bands from the child's
            // page onward depend on this name being visible (PageRuleResolver.
            // ActiveNameAtSlotStart) - registering only after child layout (the epilogue's tail,
            // formerly the sole registration point) let a multi-page named element's own content
            // paginate against the PREVIOUS name's bands. We register the *used* name whenever this
            // box either carries its own explicit name or is a used-name transition (see
            // shouldRegisterPage) - crucially including a reversion whose UsedPageName is empty or
            // an outer named page, which is what stops a named page's margins/margin-boxes from
            // leaking onto later default pages. Movers that can still run after this point
            // (BreakInside: avoid, orphans/widows, the absolute bottom-edge fallback) all route
            // through OffsetTop, which keeps the registration in sync via MoveNamedPageElement;
            // engines that relocate this box directly (e.g. CssLayoutEngineTable's whole-table
            // pre-check) are re-synced by the tail check.
            if (child._shouldRegisterPage)
            {
                // Registration appends, and this box can be placed more than once inside one layout: a
                // break before it is taken on a later pass, or a column driver re-places it in the next
                // column. Withdraw what the previous placement registered rather than accumulating one
                // entry per position it has occupied - the same leak the prologue's own withdrawal
                // closes for the paths that do re-run it.
                if (child.RegisteredNamedPageElement is { } stale)
                {
                    child.HtmlContainer!.UnregisterNamedPageElement(stale);
                }

                child.RegisteredNamedPageElement = child.HtmlContainer!.RegisterNamedPageElement(child.UsedPageName, child.NamedPageRegistrationY());
            }
        }

        /// <summary>
        /// The in-flow sibling this frame placed immediately before <paramref name="child"/>, or null when
        /// nothing in this frame precedes it.
        /// </summary>
        /// <remarks>
        /// Null for a box this frame does not own, which is how the root — standing in for its own frame —
        /// gets the answer it has always had: a box with no parent has no previous sibling.
        /// </remarks>
        /// <summary>
        /// The margin-edge position <paramref name="child"/>, an absolutely positioned box, would have had were it <c>position: static</c>, on each axis
        /// where both of its offsets are <c>auto</c> (null for an axis it has one set on). Only for a box in block flow: the parent's content edge
        /// across (left-to-right flow) and the previous in-flow sibling's margin edge down, or the parent's content top for the first. A box among inline
        /// content has its position on a line, which <see cref="InlineStaticPosition"/> carries.
        /// </summary>
        private (double? Left, double? Top, double? RightEdge, double? BottomEdge)? StaticPositionIn(CssBox child)
        {
            if (!ReferenceEquals(child.ParentBox, this)) return null;

            // Among inline content the flow has already recorded where the box's place is on its line.
            if (child.InlineStaticPosition is { } onLine)
            {
                var acrossIsStatic = child.Left.Value.Value is null && child.Right.Value.Value is null;
                // A block-level box sits at the line's start edge, which is its right edge in an rtl flow. One that was inline-level takes the slot the line
                // reserved for it by bidi reordering and starts there in the direction of the place's own bidi level (measured in Chrome in a 300px rtl line:
                // `[box]bbb` has the box's right edge at 300, `bbb[box]` at 252, and `aaa[box]bbb` its left edge at 252, where the Latin run is left to right).
                var lineOwner = this;
                while (lineOwner.IsInline && !DomUtils.IsAtomicInline(lineOwner) && lineOwner.ParentBox is { } outer) lineOwner = outer;
                // In a vertical flow the across axis is the block axis, and its start edge is on the right in vertical-rl.
                var rightEdgeAtThePlace = lineOwner.WritingMode.Value.IsVertical()
                    ? WritingModeFrame.For(lineOwner).BlockStartIsRight
                    : child.WasBlockLevelBeforeBlockification == true ? lineOwner.Direction.Value == DirectionMode.Rtl : child.InlineStaticPlaceIsRtl;
                double? inlineLeft = acrossIsStatic && !rightEdgeAtThePlace ? onLine.X : null;
                double? inlineRight = acrossIsStatic && rightEdgeAtThePlace ? onLine.X : null;
                var downStatic = child.Top.Value.Value is null && child.Bottom.Value.Value is null;

                // In a vertical flow the along axis is vertical: the box starts at the place in the direction its level runs, so a bottom-to-top one has its bottom edge there.
                var bottomEdgeAtThePlace = lineOwner.WritingMode.Value.IsVertical() && child.InlineStaticPlaceIsRtl;
                double? inlineTop = downStatic && !bottomEdgeAtThePlace ? onLine.Y : null;
                double? inlineBottom = downStatic && bottomEdgeAtThePlace ? onLine.Y : null;

                return inlineLeft is null && inlineRight is null && inlineTop is null && inlineBottom is null ? null : (inlineLeft, inlineTop, inlineRight, inlineBottom);
            }

            var rtl = Direction.Value == DirectionMode.Rtl;

            foreach (var sibling in Boxes)
            {
                if (!ReferenceEquals(sibling, child) && !sibling.IsOutOfFlow && !sibling.IsExcludedFromFlow && sibling.IsInline) return null;
            }

            var acrossStatic = child.Left.Value.Value is null && child.Right.Value.Value is null;
            double? left = acrossStatic && !rtl ? ClientLeft : null;
            double? rightEdge = acrossStatic && rtl ? ClientRight : null;
            double? top = null;
            if (child.Top.Value.Value is null && child.Bottom.Value.Value is null)
            {
                var previous = PreviousInFlowSibling(child);
                top = previous is null ? ClientTop : previous.StaticBottom + previous.ActualMarginBottom;
            }

            // An inline-level box among block-level siblings has a line of its own at that place, as narrow as the floats there leave it and aligned by text-align.
            if (acrossStatic && top is { } lineTop && child.WasBlockLevelBeforeBlockification == false && !WritingMode.Value.IsVertical())
            {
                var (lineX, isRight) = CssLayoutEngine.StaticPositionOfALineAt(this, child, lineTop);
                left = isRight ? null : lineX;
                rightEdge = isRight ? lineX : null;
            }

            return left is null && top is null && rightEdge is null ? null : (left, top, rightEdge, null);
        }

        /// <summary>
        /// An absolutely positioned child of a grid container sits at its static position, which is as if it were the only item in the grid area (css-grid-1
        /// section 9) and is aligned in it by its <c>align-self</c> and <c>justify-self</c> (the container's <c>*-items</c> where those are <c>auto</c>) on each
        /// axis where both insets are <c>auto</c>. The area is the one its grid lines name when the grid is its containing block, else the grid's content box.
        /// Horizontal, left-to-right grids only.
        /// </summary>
        private void AlignStaticPositionInGrid()
        {
            if (ParentBox is not { } grid || grid.DerivedStyle.ActualDisplay is not (Keywords.Grid or Keywords.InlineGrid))
            {
                return;
            }

            // In a vertical grid the block axis (align-self) runs across the page and the inline axis (justify-self) down it; the block-start edge is the
            // right one under vertical-rl and the inline-start edge the bottom one under direction: rtl.
            var vertical = grid.WritingMode.Value.IsVertical();
            var frame = WritingModeFrame.For(grid);

            var rtl = grid.Direction.Value == DirectionMode.Rtl;
            var contentBox = new Rect(grid.ClientLeft, grid.ClientTop, grid.ClientRight - grid.ClientLeft, grid.ClientBottom - grid.ClientTop);

            // The rectangle the box is aligned in is the grid area its lines name when the grid is its containing block (a line that does not exist is
            // the padding edge); otherwise it is as if it were the only item of a grid area at the container's content edges (css-grid-1 section 9.2).
            var area = ReferenceEquals(DomUtils.GetNearestPositionedAncestor(this), grid)
                ? GridContainingArea ?? contentBox
                : contentBox;

            // Where along the free space the box goes, as a fraction from the start edge (logical keywords) or the left/top one (physical ones).
            static (double Fraction, bool Physical) Factor(string alignment, double free)
            {
                var words = alignment.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Contains("safe") && free < 0) return (0, false);
                var keyword = words.Length == 0 ? Keywords.Normal : words[^1];
                return keyword switch
                {
                    "center" => (0.5, false),
                    "left" => (0, true),
                    "right" => (1, true),
                    "end" or "flex-end" or "self-end" => (1, false),
                    "baseline" when words.Contains("last") => (1, false),
                    _ => (words.Contains("last") ? 1 : 0, false)
                };
            }

            if (Left.Value.IsKeyword && Right.Value.IsKeyword)
            {
                var free = area.Width - (ActualBoxSizingWidth + ActualMarginLeft + ActualMarginRight);
                var (fraction, physical) = vertical
                    ? Factor(StaticSelfAlignment(AlignSelf.ToString(), grid.AlignItems.ToString()), free)
                    : Factor(StaticSelfAlignment(JustifySelf.ToString(), grid.JustifyItems.ToString()), free);
                if (vertical ? frame.BlockStartIsRight : rtl && !physical) fraction = 1 - fraction;
                var target = area.X + free * fraction + ActualMarginLeft;
                if (Math.Abs(target - Location.X) > 0.01) OffsetLeft(target - Location.X);
            }

            if (Top.Value.IsKeyword && Bottom.Value.IsKeyword)
            {
                var free = area.Height - (ActualBoxSizingHeight + ActualMarginTop + ActualMarginBottom);
                var (fraction, _) = vertical
                    ? Factor(StaticSelfAlignment(JustifySelf.ToString(), grid.JustifyItems.ToString()), free)
                    : Factor(StaticSelfAlignment(AlignSelf.ToString(), grid.AlignItems.ToString()), free);
                if (vertical && frame.InlineStartIsBottom) fraction = 1 - fraction;
                var target = area.Y + free * fraction + ActualMarginTop;
                if (Math.Abs(target - Location.Y) > 0.01) OffsetTop(target - Location.Y);
            }
        }

        /// <summary>
        /// An absolutely positioned child of a flex container sits at its static position, which is as if it were the only item of the container (css-flexbox-1
        /// section 4.1): aligned in the container's content box by <c>justify-content</c> along the main axis and by its <c>align-self</c> (the container's
        /// <c>align-items</c> where that is <c>auto</c>) across it, on each axis where both insets are <c>auto</c>. Horizontal writing modes only.
        /// </summary>
        private void AlignStaticPositionInFlex()
        {
            if (ParentBox is not { } flex || flex.DerivedStyle.ActualDisplay is not (Keywords.Flex or Keywords.InlineFlex) || flex.WritingMode.Value.IsVertical())
            {
                return;
            }

            var rtl = flex.Direction.Value == DirectionMode.Rtl;
            var row = flex.FlexDirection.Value is Css.FlexDirection.Row or Css.FlexDirection.RowReverse;
            var reverse = flex.FlexDirection.Value is Css.FlexDirection.RowReverse or Css.FlexDirection.ColumnReverse;
            var wrapReverse = flex.FlexWrap.Value == Css.FlexWrap.WrapReverse;
            var contentBox = new Rect(flex.ClientLeft, flex.ClientTop, flex.ClientRight - flex.ClientLeft, flex.ClientBottom - flex.ClientTop);

            // Where the flex-start edge of each axis is: the far (right or bottom) side or the near one.
            var mainStartFar = row ? rtl != reverse : reverse;
            var crossStartFar = row ? wrapReverse : rtl != wrapReverse;

            double MainFraction(double free)
            {
                var start = mainStartFar ? 1.0 : 0.0;
                return flex.JustifyContent.Value switch
                {
                    Css.JustifyContent.Center or Css.JustifyContent.SpaceAround or Css.JustifyContent.SpaceEvenly => free < 0 ? start : 0.5,
                    Css.JustifyContent.FlexEnd => 1 - start,
                    Css.JustifyContent.End => row && rtl ? 0 : 1,
                    Css.JustifyContent.Right => row ? 1 : start,
                    Css.JustifyContent.Left => row ? 0 : start,
                    _ => start
                };
            }

            double CrossFraction(double free)
            {
                var start = crossStartFar ? 1.0 : 0.0;
                var words = StaticSelfAlignment(AlignSelf.ToString(), flex.AlignItems.ToString()).ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Contains("safe") && free < 0) return start;
                return (words.Length == 0 ? Keywords.Normal : words[^1]) switch
                {
                    "center" => 0.5,
                    "flex-end" => 1 - start,
                    "end" or "self-end" => !row && rtl ? 0 : 1,
                    "start" or "self-start" => !row && rtl ? 1 : 0,
                    _ => start
                };
            }

            if (Left.Value.IsKeyword && Right.Value.IsKeyword)
            {
                var free = contentBox.Width - (ActualBoxSizingWidth + ActualMarginLeft + ActualMarginRight);
                var target = contentBox.X + free * (row ? MainFraction(free) : CrossFraction(free)) + ActualMarginLeft;
                if (Math.Abs(target - Location.X) > 0.01) OffsetLeft(target - Location.X);
            }

            if (Top.Value.IsKeyword && Bottom.Value.IsKeyword)
            {
                var free = contentBox.Height - (ActualBoxSizingHeight + ActualMarginTop + ActualMarginBottom);
                var target = contentBox.Y + free * (row ? CrossFraction(free) : MainFraction(free)) + ActualMarginTop;
                if (Math.Abs(target - Location.Y) > 0.01) OffsetTop(target - Location.Y);
            }
        }

        /// <summary>
        /// The alignment an absolutely positioned child's static position takes: only <c>auto</c> defers to the container's <c>*-items</c>; <c>normal</c> and
        /// <c>stretch</c> are the box's own and, as the box has no stretched size here, behave as <c>start</c> (css-align-3 section 6.1).
        /// </summary>
        private static string StaticSelfAlignment(string self, string items) =>
            string.IsNullOrEmpty(self) || self.Isi(Keywords.Auto) ? items : self;

        /// <summary>
        /// The item a flex or grid item <paramref name="child"/> of this container is measured below, or null for one in the container's first
        /// row, which starts at its content top. A row flex container that does not wrap holds every item in one row; a column one stacks them,
        /// each below the one before it. A grid with N column tracks, auto-placed in rows, puts each item below the one N before it. Where the
        /// rows are only known after layout (a wrapping flex container, template areas, a repeated or column-flowing track list) the previous
        /// item stands for the one above, as it always did. In a vertical writing mode the physical top is not where a row starts, and every
        /// item is measured at the top (WPT css-flexbox/gap-004-lr and -rl pass only so).
        /// </summary>
        private CssBox? ItemAbove(CssBox child)
        {
            if (WritingModeFrame.For(this).IsVertical) return null;

            var previous = PreviousInFlowSibling(child);

            switch (DerivedStyle.ActualDisplay)
            {
                case Keywords.Flex or Keywords.InlineFlex:
                    return FlexDirection.Value is Css.FlexDirection.Row or Css.FlexDirection.RowReverse && FlexWrap.Value is Css.FlexWrap.NoWrap
                        ? null
                        : previous;

                case Keywords.Grid or Keywords.InlineGrid:
                    if (GridTemplateColumns.Value is not { IsSubgrid: false, AutoRepeat: Css.GridAutoRepeatKind.None, Tracks.Count: > 1 } template
                        || !(string.IsNullOrEmpty(GridTemplateAreas) || GridTemplateAreas.Isi(Keywords.None))
                        || (GridAutoFlow?.Contains(Keywords.Column, StringComparison.OrdinalIgnoreCase) ?? false))
                        return previous;

                    var above = child;
                    for (var step = 0; step < template.Tracks.Count && above is not null; step++)
                        above = PreviousInFlowSibling(above);
                    return above;

                default:
                    return previous;
            }
        }

        private CssBox? PreviousInFlowSibling(CssBox child) =>
            ReferenceEquals(child.ParentBox, this) ? DomUtils.GetPreviousSibling(child, false) : null;

        /// <summary>
        /// Everything that must happen exactly once, after this box's content is complete: resolving its
        /// height, and the corrections that can only be judged against a finished box — the
        /// keep-with-next first-line retry, <c>break-inside: avoid</c>, <c>orphans</c>/<c>widows</c>, the
        /// absolute right/bottom fallbacks, and the named-page/named-string bookkeeping.
        /// </summary>
        /// <remarks>
        /// A box that stopped part-way through a fragmentainer has none of this settled yet, so a
        /// resumed pass runs it only once the box actually completes.
        /// </remarks>
        private async ValueTask PerformLayoutEpilogue(Canvas g)
        {
            ApplyTextBoxTrim();
            CssLayoutEngine.ApplyHeight(this);
            ApplyBlockStep();

            if (_pendingCrossAxisRtlReflection is { Count: > 0 } stackedChildren)
            {
                // Only now - after ApplyHeight has settled min-height/max-height clamping - is
                // ClientBottom this box's own true final cross-axis far edge. Same reflection formula as
                // CssLayoutEngineTable.ReflectRowAxisForVerticalRl: delta = (min + max - farEdge) - nearEdge.
                var min = ClientTop;
                var max = ClientBottom;

                foreach (var childBox in stackedChildren)
                {
                    var delta = (min + max - childBox.ActualBottom) - childBox.Location.Y;
                    if (delta != 0) childBox.OffsetTop(delta);
                }
            }

            _pendingCrossAxisRtlReflection = null;

            if (_pendingBottomFloats is { Count: > 0 } bottomFloats)
            {
                // ClientBottom is this box's own true final inline-axis far edge only now. A line-right float
                // sits flush against it, less the room the floats ahead of it on that side take.
                foreach (var (floated, inlineFromBottom) in bottomFloats)
                {
                    var height = floated.ActualBottom - floated.Location.Y;
                    var target = ClientBottom - inlineFromBottom - floated.ActualMarginBottom - height;

                    // A float taller than what the box holds would hang above it, where a line-left one hangs
                    // below: keep it at the box's own start edge, so it overflows the end instead.
                    target = Math.Max(target, ClientTop + floated.ActualMarginTop);
                    if (target != floated.Location.Y) floated.OffsetTop(target - floated.Location.Y);
                }
            }

            _pendingBottomFloats = null;

            if (_pendingVerticalInlineFinalize)
            {
                // Only now - after ApplyHeight has settled min-height/max-height clamping - are ClientTop/
                // ClientBottom this box's own true final inline-axis edges. WritingModeFrame.For(this) reads
                // them (plus ClientLeft/ClientRight/WritingMode/Direction) directly off this box. This only
                // ever re-positions this box's own Words (ApplyVerticalTextAlignment/ApplyVerticalBidiReordering
                // write word.Top directly) - it must NOT move this box's own Location, unlike the
                // block-children reflection above, since this box's own position was assigned by its parent
                // and stays fixed.
                CssLayoutEngine.FinalizeVerticalLineBoxes(this, WritingModeFrame.For(this), ClientTop, ClientBottom);
                _pendingVerticalInlineFinalize = false;

                // The boxes among the lines were laid out before the lines were where they end up, so they are placed again at their static positions.
                if (PendingVerticalStaticBoxes is { } pendingStatic)
                {
                    PendingVerticalStaticBoxes = null;
                    await CssLayoutEngine.PlaceVerticalStaticBoxesAsync(g, this, pendingStatic.Words, pendingStatic.Boxes);
                }
            }

            // Settle descendants' percentage heights against this box before their auto block margins use
            // those heights. An absolute percentage is definite even when this containing block's own
            // height is content-driven, so its first pass can only be provisional.
            CssLayoutEngine.ApplyParentHeight(this);

            // An absolutely-positioned box resolves §10.6.4 from its own epilogue, at which point an
            // auto-height containing block has not yet applied its own height - its children, this box
            // included, are what determine it. So that first answer can be computed against a height of
            // zero, which sends a `margin: auto 0` box above the container instead of centring it in it.
            // Now that this box's used height and its descendants' percentage heights ARE final, revise
            // every such descendant against them. The second pass is authoritative; the first exists
            // because a box that never reaches here (its containing block is the page) still needs an answer.
            if (DomUtils.FormsAbsoluteContainingBlock(this) || IsRoot)
            {
                ResolveAbsolutelyPositionedDescendantAutoBlockMargins();
            }

            // avoid / avoid-page, but not avoid-column or avoid-region: this mover is a page-context
            // mover by construction (it measures against PageBandHeightOf and relocates to PageTopOf),
            // so a hint naming a different fragmentation context must not suppress a page break.
            //
            // Monolithic content (css-break-3 §2 for a replaced element, §4.1 for a scroll container kept
            // whole) reaches the same mover, because "is not broken" and "asks not to be broken" want the same relocation. So
            // does a table that did not break between any two of its own rows: it did not fragment, which
            // is what the other two say about themselves in advance rather than after the fact.
            var avoidsBreak = !_avoidRelaxed && BreakValues.AvoidsBreak(BreakInside.Value, FragmentationContext.Page);
            var monolithic = IsMonolithicBoxThisMoverMayMove() || PaginatedItsOwnContentWithoutBreaking();

            // One correction per box per pass (_earlyBreakTaken). Where the box was laid out again
            // rather than moved, this epilogue is the relocated box's own, and it asks the same
            // question of the same geometry - an unsatisfiable `avoid` is relaxed rather than skipped
            // (§5.3), so without the latch the answer is "still does not fit" and the box walks down
            // the document one page per pass.
            //
            // A flex item's own break-inside:avoid/monolithic relocation is CssLayoutEngineFlex's
            // RelocateLinesAcrossFragmentainers, which already ran and already decided this - by the
            // commit pass this box's Location is not "wherever the previous phase happened to leave it",
            // it is the engine's own final answer, and this page-context mover (built for an ordinary
            // block sibling with siblings and a page grid of its own to relocate against) would ask the
            // same question again with none of that context and can disagree.
            if ((avoidsBreak || monolithic) && !_earlyBreakTaken && !PositionAssignedByEngine && !HoldsAFloatThatRanAcrossFragmentainers())
            {
                // The space this box's own top already sits in - BlockConstraint.For reproduces the same
                // shifted-grid convention (see HtmlContainer.PageIndexOf) the pre-BlockConstraint version
                // of this mover spelt out inline: distance from the start of the box's own page's real
                // content band, not a raw modulo of PageSize.Height (which ignored MarginTop and, for the
                // last MarginTop-wide sliver of every page, mis-detected which page a box's top belonged to).
                var constraint = BlockConstraint.For(this);

                // The two arms part company on a box that fits in no fragmentainer. An unsatisfiable
                // `avoid` is relaxed and the box still moves, maximizing what lands on one page (§4.3); a
                // monolithic box is left exactly where it is instead, because there is nowhere to move it
                // to - §2 has it overflow in place (§4.1 likewise for a scroll container), which for its own children is what
                // LayoutContents' own fragmentainer-detach around this box's content already arranged
                // (#350) before this mover ever runs; this arm just declines to also try relocating the
                // box itself. The question is asked of the *destination* band, which per-page @page
                // margins can size differently from the current one and from PageSize.Height.
                if (constraint.Straddles(ActualBottom - Location.Y)
                    && (avoidsBreak || FitsInFragmentainer(constraint.AtNextSlot()))
                    && TakeEarlyBreak(EarlyBreak.Discover(
                        this,
                        constraint.AbsoluteBandBottom,
                        // The two reasons share a mover but not a rationale, and §4.3 relaxation will
                        // need to tell "may not be broken" from "asks not to be broken" apart.
                        monolithic ? EarlyBreakReason.Monolithic : EarlyBreakReason.AvoidBreakInside)))
                {
                    // Being laid out again, at a position nothing below this point has seen yet.
                    return;
                }
            }


            // widows (§5.4): a paragraph-like box (real line boxes, not multicol's atomic-child model -
            // which never splits a child, so this defect can't occur there in the first place) whose last
            // fragment keeps too few lines. `orphans` is settled at the break point and is decided there
            // (LayoutBlockChildren); `widows` is not, because how many lines fall *after* a break depends
            // on content that has not been flowed yet - so it is answered here, on the pass that completes
            // the box, in one of two ways: by moving the minimum number of lines the spec asks for, or,
            // where that cannot be arranged, by pushing the whole box to the next fragmentainer. A
            // paragraph taller than one page is not pushed: it would just recreate the violation there.
            //
            // Not for an absolutely positioned box: its position comes from its offsets, so the push and the
            // rewind, which lay it out again from another page's top, put it back where it was. Its last line was
            // then left across the page foot with no fragment on the next page, and was drawn on no page. Its
            // widows are relaxed instead, as they are when they cannot be satisfied (�4.3).
            if (DomUtils.ContainsInlinesOnly(this) && LineBoxes.Count > 1
                && !_earlyBreakTaken && !PositionAssignedByEngine && Position.Value is not PositionMode.Absolute
                && int.TryParse(Orphans, out var orphans) && int.TryParse(Widows, out var widows)
                && (orphans > 1 || widows > 1))
            {
                var owPageHeight = HtmlContainer!.PageSize.Height;

                if (owPageHeight > 0)
                {
                    // Same shifted-grid convention as the BreakInside:Avoid block above.
                    var constraint = BlockConstraint.For(this);

                    // Absolute Y of the first shifted-page boundary at or after this box's own top.
                    var boundaryY = constraint.AbsoluteBandBottom;

                    if (boundaryY > Location.Y && boundaryY < ActualBottom)
                    {
                        var linesBefore = LineBoxes.Count(l => l.LineBottom <= boundaryY);
                        var linesAfter = LineBoxes.Count - linesBefore;

                        // The per-line answer first: keep fewer lines in the fragment before the break so
                        // the one after it reaches its minimum. It needs no room in the destination, so it
                        // is not subject to the whole-box push's own fits-on-one-page test.
                        if (linesBefore > 0 && linesAfter > 0 && linesAfter < widows
                            && TryKeepFewerLinesForWidows(linesBefore, widows, orphans))
                        {
                            return;
                        }

                        // The whole-box push moves the box to the next page without re-wrapping it, so it
                        // is subject to the same measure question the per-line correction is: a box that
                        // arrives on a page of a different measure is wrapped for the page it left, which
                        // is worse than the line minimum it was serving. Asked against the destination's
                        // whole band, not the room remaining below this box's *current* offset - the push
                        // lands the box fresh at that band's own content top.
                        var ownPageIndex = constraint.Fragmentainer!.SlotIndex;
                        if (linesBefore > 0 && linesAfter > 0 && (linesBefore < orphans || linesAfter < widows)
                            && ActualBottom - Location.Y <= constraint.NextBandHeight
                            && HtmlContainer.MeasureIsSharedBetween(ownPageIndex, ownPageIndex + 1)
                            && TakeEarlyBreak(EarlyBreak.Discover(this, boundaryY, EarlyBreakReason.OrphansWidows)))
                        {
                            return;
                        }
                    }
                }
            }

            if (Position.Value is PositionMode.Absolute)
            {
                // Both offsets auto in a direction: rtl parent: the box's right margin edge is its static position.
                if (StaticRightEdge is { } staticRightEdge)
                {
                    OffsetLeft(staticRightEdge - ActualMarginRight - ActualRight);
                    StaticRightEdge = null;
                }

                if (StaticBottomEdge is { } staticBottomEdge)
                {
                    OffsetTop(staticBottomEdge - ActualMarginBottom - ActualBottom);
                    StaticBottomEdge = null;
                }

                if (Left.Value.IsKeyword && Right.Value.IsValue)
                {
                    var nearestPositionedAncestor = DomUtils.GetNearestPositionedAncestor(this);
                    var inlineContainingBlock = DomUtils.InlineContainingBlockOf(nearestPositionedAncestor);

                    var rightArea = ReferenceEquals(nearestPositionedAncestor, ParentBox) ? GridContainingArea : null;
                    var right = CssValueParser.ParseLength(Right.Value.Value!.Value, rightArea?.Width ?? AbsoluteContainingBlockWidth(nearestPositionedAncestor), this);
                    var actualRight = (rightArea?.Right
                                       ?? inlineContainingBlock?.Right
                                       ?? nearestPositionedAncestor.ClientRight + nearestPositionedAncestor.ActualPaddingRight) - right;

                    var delta = actualRight - ActualRight;

                    OffsetLeft(delta);
                }

                // Symmetric vertical-axis counterpart to the right-edge fallback just above: `top` was
                // already always honored when set (the primary Position-is-Absolute branch earlier in
                // this method), but `bottom` was never read anywhere, so a box relying on `bottom` with
                // `top: auto` silently stayed at the containing block's top edge instead of being placed
                // relative to its bottom edge.
                if (Top.Value.IsKeyword && Bottom.Value.IsValue)
                {
                    PlaceAbsoluteBottomEdge(null);
                }

                AlignStaticPositionInGrid();
                AlignStaticPositionInFlex();
            }

            // A fixed box's containing block is the viewport (the first page's content area in paged media), so `right`/`bottom` measure from that area's far
            // edges the way an absolute box's measure from its ancestor's padding box (CSS Positioned Layout 3 section 3.1.5). Placement only read
            // `left`/`top`, so a badge pinned to the bottom-right corner sat in the top-left one.
            if (Position.Value is PositionMode.Fixed && HtmlContainer is { } fixedContainer)
            {
                var area = fixedContainer.PageGeometry.GetPage(0);
                if (Left.Value.IsKeyword && Right.Value.IsValue)
                {
                    var right = CssValueParser.ParseLength(Right.Value.Value!.Value, area.BandWidth, this);
                    OffsetLeft((fixedContainer.MarginLeft + area.BandWidth - right - ActualMarginRight) - ActualRight);
                }

                // A viewport of unknown height (a continuous document the host did not size) has no bottom edge to measure from.
                if (Top.Value.IsKeyword && Bottom.Value.IsValue && fixedContainer.FirstPageBandHeight is { } areaHeight)
                {
                    var bottom = CssValueParser.ParseLength(Bottom.Value.Value!.Value, areaHeight, this);
                    OffsetTop((fixedContainer.MarginTop + areaHeight - bottom - ActualMarginBottom) - ActualBottom);
                }
            }

            // CSS 2.1 §10.6.4's auto block-axis margins. Deliberately outside the `Absolute` branch above:
            // a fixed box is laid out by the same absolute-positioning model (§9.6.1) and obeys the same
            // equation, it just resolves against the page area instead of an ancestor's padding box.
            // The answer can be provisional here - see ResolvePositionedAutoBlockMargins.
            ResolvePositionedAutoBlockMargins();

            // Its position and height are final now. Placed by its offsets, it can land on a fragmentainer
            // this pass has already emitted, which has to be re-opened to draw it (#1349).
            if (Position.Value is PositionMode.Absolute)
            {
                HtmlContainer?.InvalidateEmittedFragmentainersReceiving(this);
            }

            // Named-page registration tail: block containers already registered before child layout
            // (see the early registration above the layout-engine dispatch); everything else (e.g. a
            // box that never entered the block branch) registers here, after every branch above that
            // can still move this box's own Location. For an already-registered box this is a re-sync
            // safety net for any remaining mover that bypasses OffsetTop - CssLayoutEngineTable's
            // whole-table pre-check now routes through OffsetTop itself (issue #149), so this branch is
            // a no-op for that specific case (RegisteredNamedPageElement.Y already matches), but stays
            // in place for whatever else might still move a box's Location directly in the future. A
            // *later* reposition by an ancestor's layout engine after this box's own PerformLayoutImp
            // has returned (e.g. CssLayoutEngineColumns re-banding a column child via OffsetTop) is
            // handled by retaining the registered element on RegisteredNamedPageElement, which OffsetTop
            // keeps in sync.
            // Reuse the shouldRegisterPage boolean computed near the top of this method - it must NOT
            // be re-derived here: the early registration above mutates HtmlContainer.ActivePageName,
            // so a fresh UsedPageName != ActivePageName comparison would now read false for an
            // already-registered box and skip its Y-drift re-sync.
            if (_shouldRegisterPage)
            {
                var registrationY = NamedPageRegistrationY();
                if (RegisteredNamedPageElement is null)
                {
                    RegisteredNamedPageElement = HtmlContainer!.RegisterNamedPageElement(UsedPageName, registrationY);
                }
                else if (Math.Abs(RegisteredNamedPageElement.Y - registrationY) > HtmlContainerInt.PageBoundaryEpsilon)
                {
                    HtmlContainer!.MoveNamedPageElement(RegisteredNamedPageElement, registrationY);
                }
            }

            // Correct the Y captured too early by ApplyStringSet (called near the top of this method,
            // before Location was known) now that it's final. NamedStrings holds the exact same object
            // references already registered in HtmlContainer's document-level list (ApplyStringSet
            // stores one shared instance in both places), so mutating Y here updates both — no need to
            // touch the document-level list's API, and safe regardless of when other boxes read the
            // document-level list's *value*, since nothing but paint-time margin-box resolution ever
            // reads Y.
            if (NamedStrings.Count > 0)
            {
                foreach (var namedString in NamedStrings.Values)
                {
                    namedString.Y = Location.Y;
                }
            }

#if DEBUG
            if (EngineTrace.Enabled) Console.WriteLine($"layout finish: {ToString()} [x: {Location.X}, y: {Location.Y}, b: {ActualBottom}, r: {ActualRight}, h: {Size.Height}, w: {Size.Width}]");
#endif
            // A fixed box is painted per page rather than flowed, and a running box is painted
            // into a page margin box - neither is part of the flow whose width ActualSize reports.
            if (IsFixedOrInRunningElement) return;

            var actualWidth = Math.Max(GetMinimumWidth() + GetWidthMarginDeep(this), Size.Width < 90999 ? ActualRight - HtmlContainer!.Root!.Location.X : 0);
            HtmlContainer!.ActualSize = CommonUtils.Max(HtmlContainer.ActualSize, new Size(actualWidth, ActualBottom - HtmlContainer!.Root!.Location.Y));
        }

        /// <summary>
        /// Revises the auto block-axis margins of absolutely-positioned descendants whose containing block
        /// is this box, now that this box's content-driven height is final.
        /// </summary>
        private void ResolveAbsolutelyPositionedDescendantAutoBlockMargins()
        {
            VisitStaticDescendants(this);

            void VisitStaticDescendants(CssBox parent)
            {
                foreach (var child in parent.Boxes)
                {
                    if (child.Position.Value == PositionMode.Absolute)
                    {
                        child.RevisePercentageInsets(ActualHeight);
                        child.ResolvePositionedAutoBlockMargins(ActualHeight);
                        child.ResolveAbsolutelyPositionedDescendantAutoBlockMargins();

                        // This is the box's final position, and it can be on a fragmentainer already emitted
                        // that its provisional one, from its own epilogue, did not reach (#1349).
                        HtmlContainer?.InvalidateEmittedFragmentainersReceiving(child);
                    }

                    // A positioned descendant establishes the containing block for anything below it and
                    // resolves that subtree from its own epilogue. Only static ancestors are transparent to
                    // this containing-block walk.
                    if (!DomUtils.FormsAbsoluteContainingBlock(child))
                    {
                        VisitStaticDescendants(child);
                    }
                }
            }
        }

        /// <summary>The <c>top</c> inset as a length against <paramref name="hundredPercent"/>, or null when it is <c>auto</c>.</summary>
        internal double? TopInset(double hundredPercent) => Top.Value.IsValue ? CssValueParser.ParseLength(Top.Value.Value!.Value, hundredPercent, this) : null;

        /// <summary>The <c>right</c> inset as a length against <paramref name="hundredPercent"/>, or null when it is <c>auto</c>.</summary>
        internal double? RightInset(double hundredPercent) => Right.Value.IsValue ? CssValueParser.ParseLength(Right.Value.Value!.Value, hundredPercent, this) : null;

        /// <summary>The <c>bottom</c> inset as a length against <paramref name="hundredPercent"/>, or null when it is <c>auto</c>.</summary>
        internal double? BottomInset(double hundredPercent) => Bottom.Value.IsValue ? CssValueParser.ParseLength(Bottom.Value.Value!.Value, hundredPercent, this) : null;

        /// <summary>The <c>left</c> inset as a length against <paramref name="hundredPercent"/>, or null when it is <c>auto</c>.</summary>
        internal double? LeftInset(double hundredPercent) => Left.Value.IsValue ? CssValueParser.ParseLength(Left.Value.Value!.Value, hundredPercent, this) : null;

        /// <summary>
        /// Resolves the used block-start auto margin for an absolute or fixed box
        /// (<see href="https://www.w3.org/TR/CSS21/visudet.html#abs-non-replaced-height">CSS 2.1
        /// §10.6.4</see>): with <c>top</c>, <c>height</c> and <c>bottom</c> all non-auto, a single
        /// <c>auto</c> margin absorbs the whole remainder and two split it evenly.
        /// </summary>
        /// <remarks>
        /// Idempotent by construction. The translation it applied last is kept in
        /// <see cref="_appliedPositionedAutoMarginTop"/> and only the difference is offset, so the
        /// containing block's own epilogue can re-run this with a final height over a provisional answer
        /// without the two stacking. <c>CommitBlockChildOffset</c> clears the record whenever it re-places
        /// the box, since the stored translation describes a <see cref="Location"/> that no longer exists.
        /// </remarks>
        /// <param name="finalizedAncestorBorderBoxHeight">
        /// The already-finalized border-box height supplied by this absolute box's containing-block epilogue;
        /// null while the child is making its initial, possibly provisional calculation.
        /// </param>
        private void ResolvePositionedAutoBlockMargins(double? finalizedAncestorBorderBoxHeight = null)
        {
            // §10.6.4 solves for an `auto` margin only when `top`, `height` AND `bottom` are all non-auto.
            // With an auto height the spec says the opposite: the auto margins are treated as 0 and the
            // HEIGHT is what the equation is solved for, so the box fills the space between the two insets
            // (GetBoxHeight's own absolute branch already does that). Running the margin path there solved
            // the same equation a second time, against the box's content height before the fill had been
            // applied - a `top: 0; bottom: 0; margin-top: auto` box with no height was pushed its
            // containing block's whole height past the bottom of it instead of filling it exactly.
            if (Position.Value is not (PositionMode.Absolute or PositionMode.Fixed)
                || !Top.Value.IsValue || !Bottom.Value.IsValue
                || !(CssLayoutEngine.HasDefiniteHeight(this) || DerivedStyle.ActualDisplay is Keywords.Table)
                || (!MarginTop.Value.IsKeyword && !MarginBottom.Value.IsKeyword))
            {
                return;
            }

            double containingBlockHeight;
            if (Position.Value == PositionMode.Fixed)
            {
                containingBlockHeight = HtmlContainer!.PageGeometry.GetPage(0).BandHeight;
            }
            else
            {
                var ancestor = DomUtils.GetNearestPositionedAncestor(this);

                containingBlockHeight = AbsoluteContainingBlockHeight(ancestor, finalizedAncestorBorderBoxHeight);
            }

            var top = CssValueParser.ParseLength(Top.Value.Value!.Value, containingBlockHeight, this);
            var bottom = CssValueParser.ParseLength(Bottom.Value.Value!.Value, containingBlockHeight, this);
            var leftover = containingBlockHeight - top - bottom - ActualHeight
                           - ActualMarginTop - ActualMarginBottom;

            // A single auto start margin takes all remaining space; two auto margins divide it. An auto
            // end margin changes the solved equation but does not move the border box from its start inset.
            var resolvedMarginTop = MarginTop.Value.IsKeyword
                ? MarginBottom.Value.IsKeyword ? leftover / 2 : leftover
                : 0;
            var delta = resolvedMarginTop - _appliedPositionedAutoMarginTop;

            if (Math.Abs(delta) > 0.01)
            {
                OffsetTop(delta);
            }

            _appliedPositionedAutoMarginTop = resolvedMarginTop;
        }

        /// <summary>
        /// Loads this box's own `background-image`/`list-style-image` layers (NOT `ContentImage` -
        /// CSS generated-content images stay in the base <see cref="MeasureWordsSize"/> flow, since
        /// they also need the phantom-image-word logic right after). Extracted so a replaced element
        /// (<see cref="CssBoxImage"/>, <see cref="CssBoxObject"/> once resolved) can still load its OWN
        /// CSS background - those two override <see cref="MeasureWordsSize"/> and short-circuit before
        /// ever reaching the base implementation once they know they're replaced content, which
        /// silently skipped this box's own `background-image` entirely (its `Image` stayed null
        /// forever, so `CssImagePainter.Paint`'s `urlImage.Image != null` guard always failed at paint
        /// time). Acid2's own "#eyes-a object object object" - a resolved, replaced &lt;object&gt; with
        /// its own `background: url(...) fixed 1px 0` checkerboard tile - is exactly this: the tile
        /// silently never painted at all, leaving ".eyes"'s own red background fully exposed instead of
        /// interlocking into solid yellow with "#eyes-b"'s matching tile.
        /// </summary>
        internal async ValueTask EnsureAuxiliaryImagesLoadedAsync()
        {
            if (BackgroundImages is { Count: > 0 })
                foreach (var image in BackgroundImages)
                {
                    if (image != null)
                        await image.EnsureLoadedAsync(HtmlContainer!);
                }

            if (MaskImages is { Count: > 0 })
                foreach (var image in MaskImages)
                {
                    if (image != null)
                        await image.EnsureLoadedAsync(HtmlContainer!);
                }

            if (ListStyleImage != null)
                await ListStyleImage.EnsureLoadedAsync(HtmlContainer!);

            if (BorderImageSource != null)
                await BorderImageSource.EnsureLoadedAsync(HtmlContainer!);

            if (Float.Value != Floating.None && ShapeOutside is { Length: > 0 } shapeText
                && shapeText.Contains("url(", StringComparison.OrdinalIgnoreCase))
            {
                // The image a shape-outside names is read for its alpha at layout, so it is loaded here with the other auxiliary images.
                if (!string.Equals(_shapeOutsideImageText, shapeText, StringComparison.Ordinal))
                {
                    ShapeOutsideImage?.Dispose();
                    ShapeOutsideImage = CssValueParser.GetImagePropertyValue(shapeText) as CssImage.Url;
                    _shapeOutsideImageText = shapeText;
                }

                if (ShapeOutsideImage != null)
                    await ShapeOutsideImage.EnsureLoadedAsync(HtmlContainer!);
            }
        }

        private string? _shapeOutsideImageText;

        /// <summary>The image a floated box's <c>shape-outside: url(...)</c> names (loaded by <see cref="EnsureAuxiliaryImagesLoadedAsync"/>), or null.</summary>
        internal CssImage.Url? ShapeOutsideImage { get; private set; }

        /// <summary>
        /// Upper bound on how many literal space characters a single tab can expand to in
        /// <see cref="ExpandTabs"/> - see that method's doc comment for why this cap exists.
        /// </summary>
        private const int MaxTabExpansionSpaces = 1000;

        /// <summary>
        /// Expands the tab characters (U+0009) in a preserved-whitespace word into the literal space
        /// characters needed to reach <c>tab-size</c>'s next tab stop (CSS Text 4 §3.6), given
        /// <paramref name="lineX"/> - the horizontal offset, in points, already accumulated since the
        /// start of the rendered line <paramref name="text"/> actually falls on. <see cref="AppendWordsFromText"/>
        /// only ever produces a run of pure whitespace (spaces and/or tabs, never mixed with other
        /// characters) as a single word under <c>white-space: pre</c>/<c>pre-wrap</c>, and every call site
        /// only reaches this method once it's already confirmed <paramref name="text"/> contains at least
        /// one tab, so every character here is either a space to pass through or a tab to expand.
        /// <para>
        /// Called twice, at two different levels of accuracy, for the same word: <see cref="MeasureWordsSize"/>
        /// calls this first, during the one-time word-measurement pass, using an approximated
        /// <paramref name="lineX"/> (the offset since the most recent explicit <c>\n</c> in this box's own
        /// <see cref="Words"/> alone) - correct for <c>pre</c>'s common leading-tab-indent case, but wrong
        /// for a tab preceded by a *sibling* inline box's content on the same line, or one that lands after
        /// a <c>pre-wrap</c> soft wrap, since neither is knowable until real line-breaking happens. That
        /// provisional result only matters for a measurement that never reaches real line placement (e.g.
        /// intrinsic/shrink-to-fit width sums that never call <c>CssLayoutEngine.FlowBox</c>) - for a word
        /// that *does* reach placement, <c>FlowBox</c>'s own per-word loop calls this a second time, using
        /// the word's real, final <c>coordinates.CurrentX - coordinates.Line.ContentLeft</c> (a value shared
        /// across every sibling box on the line and correctly reset at every real wrap, explicit or soft),
        /// re-deriving the expansion fresh from <see cref="CssRect.OriginalText"/> (which a preserved tab's
        /// raw text always survives in, even after <see cref="CssRectWord.ReplaceText"/> has already
        /// overwritten <see cref="CssRect.Text"/> with the first pass's provisional result) and overwriting
        /// whichever of <see cref="CssRect.Text"/>/<see cref="CssRect.FirstLineText"/> is authoritative
        /// immediately before that word is placed - see that loop's own comment.
        /// </para>
        /// A tab takes the distance to its stop exactly (<c>Width</c> below). In the returned text it becomes N literal space characters
        /// (that distance over one space's own advance, rounded) rather than the raw tab character - <see cref="Paint.FragmentPainter"/>
        /// draws <see cref="CssRect.Text"/> through the font's ordinary glyph path, which has no defined glyph for U+0009. The word has
        /// no ink, so nothing shows where its spaces are drawn.
        /// <para>
        /// A number <c>tab-size</c> is a multiple of the space's advance with its <c>letter-spacing</c> and <c>word-spacing</c>, and a
        /// stop closer than half a <c>ch</c> is passed over for the next one (CSS Text 3 §4.2). The real spaces beside the tab are spaced
        /// like any others (§7.1); a tab is not a word separator and gets nothing on top of the distance to its stop.
        /// </para>
        /// <c>tab-size: 0</c> is spec-legal (the grammar is
        /// <c>&lt;number [0,∞]&gt;</c>) and, combined with a font whose space glyph has no measurable
        /// advance, a negative spacing that leaves the space none, or a non-finite tab size (an unresolvable relative-unit
        /// <c>calc()</c>), collapses every tab in <paramref name="text"/> to zero width rather than
        /// dividing by zero below. The number of spaces one tab can expand to is capped at
        /// <see cref="MaxTabExpansionSpaces"/> - PeachPDF renders arbitrary, often untrusted HTML, so an
        /// unbounded <c>tab-size</c> declaration (e.g. <c>tab-size: 1e9</c>) must not be able to turn a
        /// single tab character into a multi-gigabyte string allocation.
        /// </summary>
        /// <returns>the text to draw, and how far along the line it reaches</returns>
        internal static (string Text, double Width) ExpandTabs(string text, Canvas g, Font font, ShapeSettings shapingFeatures,
            CssBox styleSource, ref double lineX)
        {
            var tabSize = styleSource.ResolvedTabSize;
            var naturalSpace = font.GetWhitespaceWidth(g);
            var letterSpacing = styleSource.ActualLetterSpacing;
            var spaceAdvance = naturalSpace + letterSpacing + styleSource.ActualAddedWordSpacing;
            var tabStopWidth = tabSize.IsNumber ? tabSize.Value * spaceAdvance : tabSize.Value;
            var tabStopIsUsable = double.IsFinite(tabStopWidth) && tabStopWidth > 0 &&
                                  double.IsFinite(naturalSpace) && naturalSpace > 0;
            // What one filler space stands for: a length tab-size still has stops when a negative spacing leaves the space no advance of its own.
            var fillerAdvance = spaceAdvance > 0 ? spaceAdvance : naturalSpace;
            var halfCh = tabStopIsUsable ? g.MeasureString("0", font, shapingFeatures).Width / 2 : 0;

            var start = lineX;
            var sb = new StringBuilder(text.Length);
            var runStart = 0;

            // The spaces between two tabs, measured as one run.
            void AppendSpaces(ReadOnlySpan<char> run, ref double x)
            {
                if (run.IsEmpty) return;

                sb.Append(run);
                x += g.MeasureString(run.ToString(), font, shapingFeatures).Width
                     + run.Length * letterSpacing + WordSeparators.Count(run) * styleSource.ActualAddedWordSpacing;
            }

            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] != '\t') continue;

                AppendSpaces(text.AsSpan(runStart, i - runStart), ref lineX);
                runStart = i + 1;

                if (!tabStopIsUsable) continue;

                var distance = (Math.Floor(lineX / tabStopWidth) + 1) * tabStopWidth - lineX;
                // Stops closer together than half a ch leave no later one to take: the next is as close again.
                if (distance < halfCh) distance += tabStopWidth;
                distance = Math.Min(distance, MaxTabExpansionSpaces * fillerAdvance);

                sb.Append(' ', Math.Clamp((int)Math.Round(distance / fillerAdvance), 1, MaxTabExpansionSpaces));
                lineX += distance;
            }

            AppendSpaces(text.AsSpan(runStart), ref lineX);

            return (sb.ToString(), Math.Max(0, lineX - start));
        }

        /// <summary>
        /// The kerning between the end of the word at <paramref name="index"/> and the start of the one after it, when nothing but a place a line may end lies between them
        /// (<c>annotation-</c> and <c>xml</c>): the words are measured one by one, which leaves out what the font does to the pair, and a browser shapes the run whole. It is
        /// added to the first word's width, so the second starts where the whole run would put it. Zero for anything else - a space between them (which a font does not kern
        /// across), another font or shaping, letter spacing, or script whose characters break everywhere (CJK), where a measurement per pair would cost a lot and kern nothing.
        /// </summary>
        private double KerningWithNextWord(Canvas g, int index, CssRect word, Font font)
        {
            if (index + 1 >= Words.Count || word is not CssRectWord current || Words[index + 1] is not CssRectWord next
                || current.HasSpaceAfter || next.HasSpaceBefore || ActualLetterSpacing != 0
                || string.IsNullOrEmpty(current.Text) || string.IsNullOrEmpty(next.Text)
                || current.Text.IndexOfAny(['\n', '\t']) >= 0 || next.Text.IndexOfAny(['\n', '\t']) >= 0
                || current.Text[^1] >= '\u2E80' || next.Text[0] >= '\u2E80' || char.IsSurrogate(current.Text[^1]) || char.IsSurrogate(next.Text[0]))
                return 0;

            var features = ResolveWordShapingFeatures(current);
            if (!ReferenceEquals(ResolveWordFont(next, this), font) && ResolveWordFont(next, this).FaceKey != font.FaceKey) return 0;

            var together = g.MeasureString(current.Text + next.Text, font, features).Width;
            var apart = current.Width + g.MeasureString(next.Text, font, features).Width;
            return together - apart;
        }

        /// <summary>
        /// Assigns words its width and height
        /// </summary>
        /// <param name="g"></param>
        internal virtual async ValueTask MeasureWordsSize(Canvas g)
        {
            // A leader's width is inherently a per-pass, transient value - CssLayoutEngine.ApplyLeaderFill
            // recomputes it fresh every pass from that pass's own line content, unlike ordinary text whose
            // measured width never changes once set. It must be reset here unconditionally, ahead of the
            // "already measured" guard below: a box whose content never changes across a multi-pass layout
            // (UseVariableInlineMeasure's reflow loop, the @container convergence loop, or
            // HtmlContainerInt's target-page convergence loop - e.g. a leader()-only box with no
            // target-counter of its own, so nothing ever calls ParseToWords on it again) would otherwise
            // carry a previous pass's resolved (non-zero) width into this pass's initial flow, corrupting
            // the wrap decision for whatever follows it on the line.
            foreach (var leaderWord in Words.OfType<CssRectLeader>())
            {
                leaderWord.Width = 0;
                leaderWord.Height = ActualFont.Height;
            }

            if (_wordsSizeMeasured) return;

            await EnsureAuxiliaryImagesLoadedAsync();

            if (ContentImage != null)
            {
                await ContentImage.EnsureLoadedAsync(HtmlContainer!);
                // Add a phantom image word so this box claims space in inline layout
                if (Words.Count == 0)
                {
                    var w = CssValueParser.IsValidLength(Width)
                        ? CssValueParser.ParseLength(Width, ContainingBlock?.Size.Width ?? 0, this) : 20;
                    var h = CssValueParser.IsValidLength(Height)
                        ? CssValueParser.ParseLength(Height, ContainingBlock?.Size.Height ?? 0, this) : w;
                    Words.Add(new CssRectImage(this) { Width = w, Height = h });
                }
            }

            MeasureWordSpacing(g);
            MeasureLetterSpacing();

            if (Words.Count > 0)
            {
                var lineX = 0d;

                var wordIndex = -1;
                foreach (var boxWord in Words)
                {
                    wordIndex++;

                    // Already reset (Width/Height) by the unconditional pre-guard loop above, on every
                    // call including this one - nothing left to do here but skip the text-measurement
                    // path below.
                    if (boxWord is CssRectLeader) continue;
                    if (boxWord.IsImage) continue;
                    // A style/content invalidation that reaches this measurement pass can change the
                    // font, shaping, or letter spacing. Any previously memoized intrinsic grapheme
                    // width must be recomputed on the next min-content query.
                    boxWord.OverflowWrapMinWidth = null;
                    var font = ResolveWordFont(boxWord, this);

                    if (boxWord.Text == "\n")
                    {
                        boxWord.Width = 0;
                        lineX = 0;
                    }
                    // Provisional only - see ExpandTabs' own doc comment. CssLayoutEngine.FlowBox's
                    // per-word placement loop re-derives and overwrites this from CssRect.OriginalText
                    // once this word's real position on its real rendered line is known; this pass exists
                    // so a measurement that never reaches FlowBox (e.g. an intrinsic-width sum) still gets
                    // a reasonable width, and so nothing ever paints a literal, un-expanded tab character.
                    // From the raw text: a word measured before has its tabs expanded already. Its width has the letter and word spacing in it.
                    else if (boxWord is CssRectWord tabWord && HoldsTab(tabWord))
                    {
                        var (expanded, advance) = ExpandTabs(tabWord.OriginalText ?? tabWord.Text, g, font, ResolveWordShapingFeatures(boxWord), this, ref lineX);
                        tabWord.ReplaceText(expanded);
                        tabWord.TabAdvance = advance;
                        boxWord.Width = advance;
                        boxWord.Height = ActualFont.Height;
                        continue;
                    }
                    else
                    {
                        // A word a layout already put in visual order (reversed and mirrored: see CssLayoutEngine.MirrorWordTextIfNeeded) is measured from the text it was made
                        // with, as a word that was never laid out is, so measuring it again gives the width it had.
                        var measuredText = (boxWord as CssRectWord)?.PreMirrorText ?? boxWord.Text!;
                        boxWord.Width = g.MeasureString(measuredText, font, ResolveWordShapingFeatures(boxWord)).Width;
                        boxWord.Width += KerningWithNextWord(g, wordIndex, boxWord, font);
                    }

                    // Letter-spacing adds space after every glyph shown including the last (N gaps for
                    // an N-glyph word) - matching both the PDF Tc operator's actual per-glyph behavior
                    // (PaintWords/RealizeFont) and CSS Text 3 §7.2, which only exempts the start/end of a
                    // *line*, not the end of a word. Reserving only N-1 gaps here (an old CSS1/2.1-era
                    // assumption) undersized the word's own box, so its Tc-driven paint spilled one
                    // letter-spacing unit into the next word's gap - collapsing adjacent words together
                    // once letter-spacing reached the gap's width. The gap count is the *shaped glyph*
                    // count, not the character count - a GSUB ligature merges several characters into
                    // one glyph, so Tc (applied once per glyph shown) fires fewer times than Text.Length
                    // would suggest.
                    if (boxWord.Text != "\n" && ActualLetterSpacing != 0)
                        boxWord.Width += g.CountShapedGlyphs(boxWord.Text!, font, ResolveWordShapingFeatures(boxWord)) * ActualLetterSpacing;

                    // word-spacing also widens the spaces and no-break spaces the word holds (preserved ones, &nbsp;).
                    boxWord.Width = WithWordSeparatorSpacing(boxWord.Width, boxWord, boxWord.Text, this);
                    boxWord.Height = ActualFont.Height;
                    lineX += boxWord.Width;
                }
            }

            _wordsSizeMeasured = true;
        }

        /// <summary>
        /// Re-measures every word in this box using <paramref name="firstLineStyle"/>'s font/letter-
        /// spacing instead of this box's own, and marks each with <see cref="CssRect.FirstLineStyle"/>
        /// so paint time (and <see cref="RemeasureWordsTail"/>, if this box's content later turns out
        /// to straddle the line-1/2 boundary) can find their way back to it. Called from
        /// <see cref="CssLayoutEngine.FlowBox"/> right after the ordinary (one-time, cached)
        /// <see cref="MeasureWordsSize"/> pass, only while still on the target's first line - unlike
        /// that method, this always re-runs (no "already measured" guard), since which words actually
        /// end up using first-line style can change (see <see cref="RemeasureWordsTail"/>).
        /// </summary>
        internal void ApplyFirstLineStyleOverride(Canvas g, CssBox firstLineStyle)
        {
            firstLineStyle.MeasureWordSpacing(g);
            firstLineStyle.MeasureLetterSpacing();

            foreach (var boxWord in Words)
            {
                if (boxWord is CssRectLeader leaderWord)
                {
                    leaderWord.FirstLineStyle = firstLineStyle;
                    leaderWord.Height = firstLineStyle.ActualFont.Height;
                    continue;
                }
                if (boxWord.IsImage) continue;

                boxWord.FirstLineStyle = firstLineStyle;

                // A ::first-line rule's own text-transform (if it declares one different from this
                // box's own) must be re-derived from OriginalText rather than Text - Text may already be
                // case-transformed by this box's own TextTransform, which for a value like uppercase has
                // irreversibly destroyed the casing information capitalize/lowercase would need. The
                // result is then re-mirrored (a no-op for an even bidi level) so a bidi-reordered word's
                // FirstLineText stays in the same reordered/mirrored visual order as Text itself, rather
                // than reverting to unmirrored logical order (issue #553) - BidiLevel is assigned per-word
                // at ParseToWords time, independent of whether the per-line mirroring pass has run yet.
                boxWord.FirstLineText = firstLineStyle.TextTransform != TextTransform && boxWord.Text != "\n"
                    ? Bidi.Mirror(
                        TextSecurityMasker.Apply(
                            TextTransformer.ApplyFull(boxWord.OriginalText ?? boxWord.Text!, firstLineStyle.TextTransform.Value, Language, false, false, string.Empty, out _), TextSecurity.Value),
                        boxWord.BidiLevel)
                    : null;
                // When FirstLineText is null (this box's own TextTransform already matches the
                // first-line rule's, so Text needs no separate re-derivation), prefer PreMirrorText
                // over Text for the same reason RemeasureWordsTail does (issue #553's secondary
                // finding) - Text may already be mirrored/reversed from a prior layout pass, and
                // ligature formation is order-sensitive.
                var effectiveText = boxWord.FirstLineText ?? (boxWord as CssRectWord)?.PreMirrorText ?? boxWord.Text;

                var font = ResolveWordFont(boxWord, firstLineStyle);
                // A preserved tab (still identifiable via OriginalText even though this word's own Text
                // was already provisionally expanded by MeasureWordsSize - see ExpandTabs) is deliberately
                // NOT re-expanded here: CssLayoutEngine.FlowBox's own per-word placement loop re-derives
                // and overwrites it from OriginalText using the word's real, final position on its real
                // rendered line - the only place that position is actually known - immediately before
                // placing this same word, so anything computed here from a tab-containing effectiveText is
                // always superseded before it can be observed by painting or measurement.
                var firstLineWordFeatures = firstLineStyle.ResolveWordShapingFeatures(boxWord);
                boxWord.Width = effectiveText != "\n" ? g.MeasureString(effectiveText!, font, firstLineWordFeatures).Width : 0;

                // See MeasureWordsSize's identical fix/comment - N gaps for an N-glyph word, not N-1,
                // and the shaped glyph count rather than the character count.
                if (effectiveText != "\n" && firstLineStyle.ActualLetterSpacing != 0)
                    boxWord.Width += g.CountShapedGlyphs(effectiveText!, font, firstLineWordFeatures) * firstLineStyle.ActualLetterSpacing;
                boxWord.Width = WithWordSeparatorSpacing(boxWord.Width, boxWord, effectiveText, firstLineStyle);
                boxWord.Height = font.Height;
            }
        }

        /// <summary>
        /// Reverts words from <paramref name="fromWordIndex"/> onward back to this box's own (non-
        /// first-line) font/letter-spacing, clearing their <see cref="CssRect.FirstLineStyle"/>. Called
        /// by <see cref="CssLayoutEngine.FlowBox"/> at the exact moment a box's content is found to
        /// straddle the line-1/2 boundary: words up to <paramref name="fromWordIndex"/> already
        /// committed to line 1 (and genuinely render with first-line style - CSS2.1 first-line
        /// applies to whatever ends up on the first formatted line, which these words did), but
        /// <paramref name="fromWordIndex"/> onward are wrapping to a later line and are no longer
        /// first-line content, so their width (measured using the first-line font/spacing, which may
        /// differ from this box's own) needs correcting before line-2+ placement continues. This is
        /// the piece that makes width-affecting ::first-line properties (font-size, letter-spacing,
        /// word-spacing) fully correct even when a single inline element's content spans the boundary,
        /// rather than only approximately so.
        /// </summary>
        internal void RemeasureWordsTail(Canvas g, int fromWordIndex)
        {
            for (var i = fromWordIndex; i < Words.Count; i++)
            {
                var boxWord = Words[i];
                if (boxWord is CssRectLeader leaderWord)
                {
                    leaderWord.FirstLineStyle = null;
                    leaderWord.FirstLineText = null;
                    leaderWord.Height = ActualFont.Height;
                    continue;
                }
                if (boxWord.IsImage) continue;

                boxWord.FirstLineStyle = null;
                boxWord.FirstLineText = null;

                var font = ResolveWordFont(boxWord, this);
                // Measures from PreMirrorText (stable across passes) rather than Text when available -
                // on any layout pass after bidi mirroring has already run once, Text is the reversed
                // string, and since GSUB ligature formation is order-sensitive, re-measuring a reversed
                // run can form different ligatures than the first pass measured against (issue #553's
                // secondary finding), drifting this word's width from what the rest of layout was built on.
                var measureText = (boxWord as CssRectWord)?.PreMirrorText ?? boxWord.Text!;
                var tailWordFeatures = ResolveWordShapingFeatures(boxWord);
                boxWord.Width = boxWord.Text != "\n" ? g.MeasureString(measureText, font, tailWordFeatures).Width : 0;
                // See MeasureWordsSize's identical fix/comment - N gaps for an N-glyph word, not N-1,
                // and the shaped glyph count rather than the character count.
                if (boxWord.Text != "\n" && ActualLetterSpacing != 0)
                    boxWord.Width += g.CountShapedGlyphs(measureText, font, tailWordFeatures) * ActualLetterSpacing;
                boxWord.Width = WithWordSeparatorSpacing(boxWord.Width, boxWord, measureText, this);
                boxWord.Height = font.Height;
            }
        }

        /// <summary>
        /// Searches for the first word occurrence inside the box, on the specified linebox
        /// </summary>
        /// <param name="b"></param>
        /// <param name="line"> </param>
        /// <returns></returns>
        internal static CssRect? FirstWordOccurence(CssBox b, CssLineBox line)
        {
            switch (b.Words.Count)
            {
                case 0 when b.Boxes.Count == 0:
                    return null;
                case > 0:
                    {
                        foreach (CssRect word in b.Words)
                        {
                            if (line.Words.Contains(word))
                            {
                                return word;
                            }
                        }
                        return null;
                    }
                default:
                    {
                        foreach (CssBox bb in b.Boxes)
                        {
                            CssRect? w = FirstWordOccurence(bb, line);

                            if (w != null)
                            {
                                return w;
                            }
                        }

                        return null;
                    }
            }
        }

        /// <summary>
        /// Gets the specified Attribute, returns string.Empty if no attribute specified
        /// </summary>
        /// <param name="attribute">Attribute to retrieve</param>
        /// <returns>Attribute value or string.Empty if no attribute specified</returns>
        internal string GetAttribute(string attribute)
        {
            return GetAttribute(attribute, string.Empty);
        }

        /// <summary>
        /// Gets the value of the specified attribute of the source HTML tag.
        /// </summary>
        /// <param name="attribute">Attribute to retrieve</param>
        /// <param name="defaultValue">Value to return if attribute is not specified</param>
        /// <returns>Attribute value or defaultValue if no attribute specified</returns>
        [return: NotNullIfNotNull(nameof(defaultValue))]
        internal string? GetAttribute(string attribute, string? defaultValue)
        {
            return HtmlTag != null ? HtmlTag.TryGetAttribute(attribute, defaultValue) : defaultValue;
        }

        #region ICssDomNode

        // The HTML box tree is the primary ICssDomNode implementation the selector engine matches
        // against; these members are thin views over the box's existing state. HTML matches element/
        // attribute names ASCII case-insensitively (unlike SVG's XML case-sensitivity), so NameComparison
        // reports an ignore-case comparison. Implemented explicitly where the natural name collides with an existing
        // member (GetAttribute, the CustomProperties field).
        string? ICssDomNode.TagName => HtmlTag?.Name;

        // The hashes are read from the tag's cached identifiers, so a box answers without hashing a string.
        uint ICssDomNode.TagHash => HtmlTag?.Idents.TagHash ?? 0;

        uint ICssDomNode.IdHash => HtmlTag?.Idents.IdHash ?? 0;

        bool ICssDomNode.HasClassHash(uint hash) => HtmlTag?.Idents.HasClass(hash) ?? false;

        uint[] ICssDomNode.ClassHashes => HtmlTag?.Idents.ClassHashes ?? [];

        bool ICssDomNode.TryAddAttributeNameHashes(List<uint> hashes)
        {
            if (HtmlTag?.Attributes is { } attributes)
                foreach (var name in attributes.Keys)
                    hashes.Add(PeachBrackets.Html.Utils.IdentHash.Of(name));
            return true;
        }

        // Foreign content (SVG, MathML) is XML, not HTML: attribute *names* are case-sensitive there,
        // unlike HtmlTag.Attributes' backing dictionary, which is always built OrdinalIgnoreCase-keyed
        // (HtmlTag's constructor and SetAttribute) since it also serves ordinary HTML lookups. An inline
        // <svg>/<math> subtree still runs through this same CssBox-based cascade
        // (DomParser.CascadeApplyStyles), so a foreign-content box needs its own case-sensitive scan -
        // mirroring SvgCssBoxDomNode.GetAttribute in Svg/SvgCssDomNodes.cs, which does the same thing for
        // SVG's presentation-attribute pass.
        string? ICssDomNode.GetAttribute(string name)
        {
            if (!IsWithinForeignContent) return GetAttribute(name, null);

            var attributes = HtmlTag?.Attributes;
            if (attributes is null) return null;
            foreach (var attribute in attributes)
                if (string.Equals(attribute.Key, name, StringComparison.Ordinal))
                    return attribute.Value;
            return null;
        }

        // Ordinal, not InvariantCulture. The comment above already states the rule as ASCII
        // case-insensitivity, which is what ordinal expresses; InvariantCulture applies full Unicode
        // case folding, under which U+212A KELVIN SIGN equals ASCII "k" and a class of "K" matches
        // the selector `.k`. It is also the hot comparison in the selector matcher - one name against
        // every candidate rule for every box - and a culture-aware one routes each through ICU.
        //
        // The HTML Standard's case-sensitivity exceptions - both element/attribute *names* and, per issue
        // #1384, the fixed legacy attribute-*value* list in CssData - are scoped to "elements in the HTML
        // namespace" only, so this defers to the IsWithinForeignContent snapshot taken at construction
        // rather than assuming every CssBox is HTML.
        StringComparison ICssDomNode.NameComparison =>
            IsWithinForeignContent ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        /// <summary>
        /// The DOM parent: the nearest ancestor that is an element. Layout wraps inline content that sits beside blocks in anonymous boxes,
        /// which are not in the DOM, so a selector - the sibling combinators after layout, an inline SVG's rules - must not stop at one.
        /// </summary>
        ICssDomNode? ICssDomNode.Parent
        {
            get
            {
                var parent = DomParentOverride ?? ParentBox;
                while (parent is not null && parent.IsAnonymousWrapper) parent = parent.ParentBox;
                return parent;
            }
        }

        /// <summary>An anonymous box layout generated to hold content: no element, not a generated pseudo-element, not a text run, and holding boxes.</summary>
        internal bool IsAnonymousWrapper => IsAnonymousBox && Boxes.Count > 0 && OwnedShadowRoot is null;

        /// <summary>A box with no element of its own, that is not a generated pseudo-element or a text run: what layout wraps content in, whether or not it holds any yet.</summary>
        internal bool IsAnonymousBox => HtmlTag is null && !IsPseudoElement && Text is null;

        IReadOnlyList<ICssDomNode> ICssDomNode.Children => SelectorChildren;

        /// <summary>
        /// The children a selector sees. The boxes, except for an inline <c>&lt;math&gt;</c> still holding its markup as
        /// <see cref="MathML.MathSourceElement"/>s, which answers those.
        /// </summary>
        internal virtual IReadOnlyList<ICssDomNode> SelectorChildren => SelectorChildrenView.For(DomChildrenOrBoxes);

        bool ICssDomNode.IsRoot => IsRoot;

        bool ICssDomNode.IsEmpty => IsEmptyForSelectors;

        /// <summary><see cref="IsEmptyElement"/>, answered over the markup by an inline <c>&lt;math&gt;</c> that still holds it as source elements.</summary>
        internal virtual bool IsEmptyForSelectors => IsEmptyElement(this);

        /// <summary>
        /// Selectors 4 §9.5's <c>:empty</c> test over the box tree: an element child, or a text child
        /// carrying anything other than collapsible white space, makes the element non-empty. Comments
        /// never reach the box tree at all (<c>HtmlParser</c> drops the token), so they need no handling.
        /// Shared with the SVG subsystem's <c>ICssDomNode</c> view of the same boxes.
        /// </summary>
        /// <remarks>
        /// Two box kinds are not source children and so cannot decide the answer. A generated
        /// <c>::before</c>/<c>::after</c>/<c>::marker</c> box is skipped, because <c>:empty</c> is defined
        /// over the source tree and one may already have been synthesized as a match side effect of an
        /// earlier rule in the very same cascade pass - letting it count would make <c>div:empty</c> depend
        /// on whether a <c>div::before</c> rule happened to be matched first. An anonymous box (no source
        /// element of its own) is transparent instead: the test descends into it, since the restructuring
        /// passes wrap real element and text children in one. A <c>::first-letter</c> box is deliberately
        /// NOT skipped - unlike the other pseudo-elements it holds real source text, split out of a text
        /// box that keeps only the remainder.
        /// </remarks>
        internal static bool IsEmptyElement(CssBox box)
        {
            // A MathML token's text is held on its element, where it is the one text child it stands for.
            if (box.ForeignText is { } foreignText && !HtmlUtils.IsNullOrCollapsibleWhitespace(foreignText)) return false;

            foreach (var child in box.DomChildrenOrBoxes)
            {
                if (child.IsBeforePseudoElement || child.IsAfterPseudoElement || child.IsMarkerPseudoElement)
                    continue;

                if (child.HtmlTag is not null) return false;
                if (!HtmlUtils.IsNullOrCollapsibleWhitespace(child.Text)) return false;
                if (!IsEmptyElement(child)) return false;
            }

            return true;
        }

        /// <summary>
        /// The table cell width calculation quirk (Quirks Mode Standard 3.8): in quirks mode, finding the min-content width of the content of a table
        /// cell whose <c>width</c> is <c>auto</c>, an inline-level <c>img</c> has no soft wrap opportunity before or after it - so the least width of
        /// a cell of images set side by side is all of them, as it is in a browser.
        /// </summary>
        private static bool HasNoWrapOpportunityAroundQuirkyImage(CssRect? previous, CssRect word)
        {
            if (previous is null) return false;

            var image = word.IsImage ? word : previous.IsImage ? previous : null;
            if (image is null) return false;

            var owner = image.OwnerBox;
            return owner.HtmlContainer?.DocumentMode == DocumentMode.Quirks
                && owner.HtmlTag?.Name == "img"
                && owner.ContainingBlock is { IsTableCell: true } cell
                && !CssValueParser.IsValidLength(cell.Width);
        }

        Dictionary<string, string>? ICssDomNode.CustomProperties
        {
            get => CustomProperties;
            set => CustomProperties = value;
        }

        #endregion

        /// <summary>
        /// Gets the minimum width that the box can be.<br/>
        /// The box can be as thin as the longest word plus padding.<br/>
        /// The check is deep thru box tree.<br/>
        /// </summary>
        /// <returns>the min width of the box</returns>
        internal double GetMinimumWidth()
        {
            double maxWidth = 0;
            CssRect? maxWidthWord = null;
            GetMinimumWidth_LongestWord(this, ref maxWidth, ref maxWidthWord);

            double padding = 0f;
            if (maxWidthWord != null)
            {
                var box = maxWidthWord.OwnerBox;
                while (box != null)
                {
                    padding += box.ActualBorderRightWidth + box.ActualPaddingRight + box.ActualBorderLeftWidth + box.ActualPaddingLeft;
                    box = box != this ? box.ParentBox : null;
                }
            }

            return maxWidth + padding;
        }

        /// <summary>
        /// Gets the longest word (in width) inside the box, deeply.
        /// </summary>
        /// <param name="box"></param>
        /// <param name="maxWidth"> </param>
        /// <param name="maxWidthWord"> </param>
        /// <returns></returns>
        private static void GetMinimumWidth_LongestWord(CssBox box, ref double maxWidth, ref CssRect? maxWidthWord)
        {
            if (box.Words.Count > 0)
            {
                foreach (CssRect cssRect in box.Words)
                {
                    if (cssRect.Width > maxWidth)
                    {
                        maxWidth = cssRect.Width;
                        maxWidthWord = cssRect;
                    }
                }
            }
            else
            {
                foreach (CssBox childBox in box.Boxes)
                {
                    // Out of flow, like GetMinMaxSumWords' own skip: not part of this box's content width.
                    if (childBox.DerivedStyle.ActualDisplay == Keywords.None || childBox.IsAbsolutelyPositioned) continue;
                    GetMinimumWidth_LongestWord(childBox, ref maxWidth, ref maxWidthWord);
                }
            }
        }

        /// <summary>
        /// Get the total margin value (left and right) from the given box to the given end box.<br/>
        /// </summary>
        /// <param name="box">the box to start calculation from.</param>
        /// <returns>the total margin</returns>
        private static double GetWidthMarginDeep(CssBox? box)
        {
            double sum = 0f;

            if (box is not null && (box.Size.Width > 90999 || box.ParentBox is { Size.Width: > 90999 }))
            {
                while (box != null)
                {
                    sum += box.ActualMarginLeft + box.ActualMarginRight;
                    box = box.ParentBox;
                }
            }
            return sum;
        }

        /// <summary>
        /// Gets the maximum bottom of the boxes inside the startBox
        /// </summary>
        /// <param name="startBox"></param>
        /// <param name="currentMaxBottom"></param>
        /// <returns></returns>
        internal static double GetMaximumBottom(CssBox startBox, double currentMaxBottom)
        {
            if (startBox._rectangles is { } rectangles)
            {
                foreach (var (_, rect) in rectangles)
                    currentMaxBottom = Math.Max(currentMaxBottom, rect.Bottom);
            }

            foreach (var b in startBox.Boxes)
            {
                // Out of flow (CSS 2.1 §10.6.3): not part of the content a cell's height and vertical
                // alignment are measured from. One nested in an inline hangs off the line (#1299), and a
                // `top: 100%` badge counted here pushed a middle-aligned header's text above its cell,
                // off every repeated header's page.
                if (b.IsAbsolutelyPositioned || b.DerivedStyle.ActualDisplay == Keywords.None) continue;

                currentMaxBottom = Math.Max(currentMaxBottom, GetMaximumBottom(b, currentMaxBottom));
            }

            if (startBox.Height is not Keywords.Auto)
            {
                currentMaxBottom = Math.Max(currentMaxBottom, startBox.ActualBottom);
            }

            return currentMaxBottom;
        }

        /// <summary>
        /// Gets the maximum right of the boxes inside the startBox - the row-axis counterpart of
        /// <see cref="GetMaximumBottom"/>, used by a vertical table's own <c>vertical-align</c> content
        /// alignment (<see cref="CssLayoutEngine.ApplyCellVerticalAlignment"/>), where the row axis is
        /// physical X rather than physical Y.
        /// </summary>
        /// <param name="startBox"></param>
        /// <param name="currentMaxRight"></param>
        /// <returns></returns>
        internal static double GetMaximumRight(CssBox startBox, double currentMaxRight)
        {
            if (startBox._rectangles is { } rectangles)
            {
                foreach (var (_, rect) in rectangles)
                    currentMaxRight = Math.Max(currentMaxRight, rect.Right);
            }

            foreach (var b in startBox.Boxes)
            {
                // Out of flow, as in GetMaximumBottom.
                if (b.IsAbsolutelyPositioned) continue;

                currentMaxRight = Math.Max(currentMaxRight, GetMaximumRight(b, currentMaxRight));
            }

            if (startBox.Width is not Keywords.Auto)
            {
                currentMaxRight = Math.Max(currentMaxRight, startBox.ActualRight);
            }

            return currentMaxRight;
        }

        /// <summary>
        /// Get the <paramref name="minWidth"/> and <paramref name="maxWidth"/> width of the box content.<br/>
        /// </summary>
        /// <param name="g">Graphics context used for lazy intrinsic text measurement.</param>
        /// <param name="minWidth">The minimum width the content must be so it won't overflow (largest word + padding).</param>
        /// <param name="maxWidth">The total width the content can take without line wrapping (with padding).</param>
        internal void GetMinMaxWidth(Canvas g, out double minWidth, out double maxWidth) =>
            MeasureContentWidth(g, columnContent: false, out minWidth, out maxWidth);

        /// <summary>
        /// The shared body of <see cref="GetMinMaxWidth"/>; <paramref name="columnContent"/> is the one extra input.
        /// </summary>
        /// <param name="g">Graphics context used for lazy intrinsic text measurement.</param>
        /// <param name="columnContent">Measure this multi-column container's contents as the one column they are laid out in, instead of
        /// as the container (whose width is that column repeated - see <see cref="TryMeasureMulticolWidth"/>).</param>
        /// <param name="minWidth">The width the content must be so it won't overflow.</param>
        /// <param name="maxWidth">The width the content takes without line wrapping.</param>
        private void MeasureContentWidth(Canvas g, bool columnContent, out double minWidth, out double maxWidth)
        {
            double min = 0f;
            double minDecoration = 0f;
            double maxSum = 0f;
            double paddingSum = 0f;
            double marginSum = 0f;

            // Carries the complete outer width of the widest line closed by a <br> anywhere in the
            // subtree, which the still-open maxSum/paddingSum pair alone cannot represent.
            double widestLine = 0f;

            // The trailing space of the last word before a <br> -- see the break handling
            // in GetMinMaxSumWords.
            double trailingSpace = 0f;

            // Nothing precedes the first word measured, so its own leading space is at the
            // start of a line and is removed -- see the word loop in GetMinMaxSumWords.
            var atLineStart = true;
            CssRect? previousWord = null;
            double unbreakableRunWidth = 0;
            var trailingRegionalIndicatorCount = 0;
            var trailingGraphemeContext = string.Empty;

            GetMinMaxSumWords(g, this, ref min, ref minDecoration, ref maxSum, ref paddingSum,
                ref marginSum, ref widestLine, ref trailingSpace, ref atLineStart, ref previousWord,
                ref unbreakableRunWidth, ref trailingRegionalIndicatorCount, ref trailingGraphemeContext,
                inheritedDecoration: 0, includeExplicitWidth: false, columnContent: columnContent);
            UpdateMinWidth(ref min, ref minDecoration, unbreakableRunWidth, paddingSum);

            // The document runs out here, so the line in progress ends here too and its trailing
            // white space hangs (css-text-3 §4.1.2). A no-op whenever the walk already applied the
            // rule - the epilogue and the <br> branch both zero trailingSpace as they do - and it
            // covers the box kinds that never reach the epilogue at all because StartsNewLine is
            // false for them: a table cell (measured by the table engine one cell at a time), and an
            // inline-level box measured directly.
            maxSum -= trailingSpace;

            maxWidth = Math.Max(maxSum + paddingSum, widestLine);
            minWidth = min + minDecoration;

            // A box that cannot wrap has no smaller size to offer -- its min-content
            // IS its max-content (CSS 2.1 §17.5.2). Measured as the longest word it is far
            // smaller, and a table column is sized from this: a column then stays narrower than
            // the run it holds, and the run prints over the column beside it. The case that found
            // this declares `.field-label { white-space: nowrap; width: 100px }` and puts a
            // 23-character label in one -- Chrome widens that column from the declared
            // 75pt to the 82.4pt the run needs, this left it at 75pt and overprinted the value.
            // Patch 2 stopped the overflow being clipped away, so it became visible rather
            // than lost.
            if (!WhiteSpacePermitsWrapping)
            {
                minWidth = Math.Max(minWidth, maxWidth);
            }
        }

        /// <summary>
        /// Whether this box's computed <c>white-space</c> leaves any soft wrap opportunity in its text
        /// at all (CSS Text 3 §3/§4.1.1). <c>nowrap</c> and <c>pre</c> are the two values that suppress
        /// every one of them; <c>pre-wrap</c> and <c>pre-line</c> preserve whitespace but still wrap.
        /// <para>
        /// Named because line breaking and intrinsic sizing have to agree on it. They did not: the
        /// intrinsic walk let <c>overflow-wrap: anywhere</c> contribute one grapheme to a nested
        /// <c>nowrap</c> run's min-content width while <c>CssLayoutEngine.AllowsOverflowWrap</c>
        /// correctly refused to split it, sizing the parent to 9.5pt around a run that painted 301.6pt
        /// wide. Two independently-written copies of this test are what allowed that, so all three
        /// sites (here, the min-content word loop, and the line breaker) read it from this one place.
        /// </para>
        /// </summary>
        internal bool WhiteSpacePermitsWrapping => TextWrapMode.Value == PeachBrackets.Css.TextWrapMode.Wrap;

        /// <summary>white-space-collapse keeps runs of spaces (preserve, preserve-spaces, break-spaces).</summary>
        internal bool PreservesSpaces =>
            WhiteSpaceCollapse.Value is PeachBrackets.Css.WhiteSpaceCollapse.Preserve or PeachBrackets.Css.WhiteSpaceCollapse.PreserveSpaces or PeachBrackets.Css.WhiteSpaceCollapse.BreakSpaces;

        /// <summary>white-space-collapse keeps segment breaks as forced line breaks (preserve, preserve-breaks, break-spaces).</summary>
        internal bool PreservesBreaks =>
            WhiteSpaceCollapse.Value is PeachBrackets.Css.WhiteSpaceCollapse.Preserve or PeachBrackets.Css.WhiteSpaceCollapse.PreserveBreaks or PeachBrackets.Css.WhiteSpaceCollapse.BreakSpaces;

        /// <summary>
        /// A preserved space that would overflow the line hangs instead of wrapping (css-text-4 section 4.1.3);
        /// <c>break-spaces</c> is the one preserving mode where it does not.
        /// </summary>
        internal bool PreservedSpacesHang =>
            WhiteSpaceCollapse.Value is PeachBrackets.Css.WhiteSpaceCollapse.Preserve or PeachBrackets.Css.WhiteSpaceCollapse.PreserveSpaces;

        /// <summary>
        /// A <c>nowrap</c> run that is not <c>pre</c>-like: the nested unbreakable run which moves whole to a new line
        /// (a <c>pre</c> box never has).
        /// </summary>
        internal bool IsNoWrapRun =>
            TextWrapMode.Value == PeachBrackets.Css.TextWrapMode.NoWrap && WhiteSpaceCollapse.Value != PeachBrackets.Css.WhiteSpaceCollapse.Preserve;

        /// <summary>
        /// Whether this box begins a line of its own in the intrinsic walk, and so
        /// competes for "widest line wins" rather than adding to the line in progress. Named
        /// because three places need to agree on it.
        /// <para>
        /// The question is whether the box is block-level in flow (CSS 2.1
        /// <see href="https://www.w3.org/TR/CSS21/visuren.html#block-formatting">&#167;9.4.1</see>) -
        /// a block-level box always begins a line, an inline-level one never does. It is NOT a
        /// question about <c>white-space</c>, which says whether a box's content wraps <em>within</em>
        /// a line and nothing about whether the box opens one; reading it here added a
        /// <c>white-space: nowrap</c> block-level sibling's line to the previous sibling's instead of
        /// letting the two compete, one whole line too wide per sibling (issue #1017). That wrong
        /// answer partly masked a second one - every inline-level display
        /// (<c>inline-block</c>/<c>-flex</c>/<c>-table</c>/<c>-grid</c>) was also treated as opening a
        /// line, and an inherited <c>nowrap</c> was what accidentally put it back on the one it shares.
        /// Both are decided here, from the display alone.
        /// </para>
        /// <para>
        /// <c>table-cell</c> is excluded because the cells of a row sit side by side, so their widths
        /// add up on the row's line rather than competing - and a cell measured on its own account is
        /// measured by the table engine's own top-level
        /// <see cref="GetMinMaxWidth(Canvas, out double, out double)"/> call, which needs
        /// no reset. A box blockified by its <c>float</c> or by <c>position: absolute</c>/<c>fixed</c>
        /// reaches this with an already-blockified <see cref="DerivedStyle.ActualDisplay"/>, so it is
        /// correctly seen as block-level; so is a flex or grid ELEMENT item, which
        /// <c>DomParser.NormalizeFlexOrGridItem</c> blockifies in the cascade (it used to keep its
        /// inline-level display, and a flex COLUMN of <c>inline-block</c> items then measured as the
        /// SUM of its items: 72.5742pt against the 39.5859pt a column of plain blocks gives). An item the
        /// cascade never sees (an anonymous text run) still reads as inline-level, which is what
        /// <see cref="IsFlexOrGridItem"/> is for.
        /// </para>
        /// </summary>
        private static bool StartsNewLine(CssBox box) =>
            // The float exception first, because it is decided by a field read that is false for
            // every box that is not one of §9.2.1.1's anonymous wrappers.
            !SharesItsLineWithAFloat(box)
            // Own display first, parent second, so the parent's ActualDisplay (recomputed per call,
            // not cached) is consulted only where the box's own display reads as inline-level. The
            // parent check is what still answers for an item the cascade never blockified: an
            // anonymous text run, or a box created after it. `AB CD<span style=position:absolute>x</span>EF GH`
            // in a flex column is two such runs, and without it they were summed onto one line
            // (60.24pt against the 30.94pt a column of two blocks gives).
            && (box.DerivedStyle.ActualDisplay is not (Keywords.Inline or Keywords.InlineBlock
                    or Keywords.InlineTable or Keywords.InlineFlex or Keywords.InlineGrid
                    or Keywords.TableCell)
                || IsFlexOrGridItem(box));

        /// <summary>
        /// Whether <paramref name="box"/> is an <see cref="IsInlineRunWrapper">anonymous wrapper</see>
        /// that only exists because a <c>float</c> sibling is blockified (CSS 2.1
        /// <see href="https://www.w3.org/TR/CSS21/visuren.html#floats">&#167;9.5</see>/&#167;9.7), so the
        /// line it holds is the very line that float is placed on rather than one of its own.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Deliberately requires that the wrapper's parent hold <em>no</em> in-flow block-level child
        /// besides other wrappers: where a real block sibling is also there, the wrapper's line genuinely
        /// does end at the wrapper, and merging it into the next one would be the error issue #1017 was
        /// about. <see cref="FloatsShareTheLine"/> is the same question asked from the float's side.
        /// </para>
        /// <para>
        /// This answers "does the running line total carry on through this box", and <b>only</b> that -
        /// what keeps a second run of inline content after the float on the same line as the first. It
        /// deliberately does <em>not</em> answer "has the line ended for white space purposes", which
        /// is the other thing a line boundary decides: a float is out of flow, and
        /// <see href="https://www.w3.org/TR/css-text-3/#text-processing">css-text-3 §1.5</see> ignores
        /// out-of-flow elements for that adjacency, so the space before a float still hangs. The float
        /// branch of <see cref="GetMinMaxSumWords"/> hangs it explicitly for exactly this reason.
        /// </para>
        /// </remarks>
        private static bool SharesItsLineWithAFloat(CssBox box) =>
            box.IsInlineRunWrapper && box.ParentBox is { } parent && FloatsShareTheLine(parent);

        /// <summary>
        /// Whether the float <paramref name="floated"/> is next to another float among the in-flow children of <paramref name="parent"/> (no child that is in flow between
        /// them), so that the two sit side by side in one row. A float alone between block-level siblings is not in a row.
        /// </summary>
        private static bool IsInRowOfFloats(CssBox parent, CssBox floated)
        {
            var index = parent.Boxes.IndexOf(floated);

            for (var i = index - 1; i >= 0; i--)
            {
                var sibling = parent.Boxes[i];
                if (sibling.DerivedStyle.ActualDisplay == Keywords.None || sibling.IsAbsolutelyPositioned || IsOutsideMarker(sibling)) continue;
                if (sibling.IsFloated) return true;
                break;
            }

            for (var i = index + 1; i < parent.Boxes.Count; i++)
            {
                var sibling = parent.Boxes[i];
                if (sibling.DerivedStyle.ActualDisplay == Keywords.None || sibling.IsAbsolutelyPositioned || IsOutsideMarker(sibling)) continue;
                return sibling.IsFloated;
            }

            return false;
        }

        /// <summary>
        /// Whether a floated child of <paramref name="box"/> is placed beside <paramref name="box"/>'s
        /// own inline content, and so ADDS its width to that content's line for max-content sizing,
        /// rather than opening a competing line of its own.
        /// <para>
        /// True when every in-flow child is inline-level content - an inline box, or the anonymous block
        /// CSS 2.1 <see href="https://www.w3.org/TR/CSS21/visuren.html#anonymous-block-level">&#167;9.2.1.1</see>
        /// generates around a run of them (<see cref="IsInlineRunWrapper"/>) - because a float is taken
        /// out of the flow but is still placed beside the inline content of the block it is in (§9.5).
        /// Vacuously true for a box whose children are all floats, which do sit side by side.
        /// </para>
        /// <para>
        /// False as soon as one in-flow child is genuinely block-level: a float between two block-level
        /// siblings is not on either one's line, and the lines still compete for "widest line wins".
        /// An out-of-flow <c>position: absolute</c>/<c>fixed</c> child is neither - it contributes
        /// nothing to its containing block's intrinsic size (CSS 2.1 §10.3.7) - so it is skipped.
        /// </para>
        /// </summary>
        private static bool FloatsShareTheLine(CssBox box)
        {
            var hasFloat = false;

            foreach (var child in box.Boxes)
            {
                if (child.DerivedStyle.ActualDisplay == Keywords.None) continue;

                if (child.IsFloated)
                {
                    hasFloat = true;
                    continue;
                }

                if (child.IsOutOfFlow) continue;

                if (!child.IsInline && !child.IsInlineRunWrapper) return false;
            }

            return hasFloat;
        }

        /// <summary>
        /// Whether this box is a flex or grid ITEM: a child of a flex or grid container, asked of the
        /// PARENT's display. <c>DomParser.NormalizeFlexOrGridItem</c> blockifies every ELEMENT item
        /// (<see href="https://www.w3.org/TR/css-display-3/#blockify">css-display-3 &#167;2.7</see>), so
        /// <see cref="DerivedStyle.ActualDisplay"/> answers "is this block-level" for those; this still
        /// answers for a box the cascade never visited, such as an anonymous text run, and for
        /// <c>MonolithicContent</c>, which needs "is this an item" rather than "is this block-level".
        /// </summary>
        internal static bool IsFlexOrGridItem(CssBox box) =>
            box.ParentBox?.DerivedStyle.ActualDisplay is Keywords.Flex or Keywords.InlineFlex
                or Keywords.Grid or Keywords.InlineGrid;

        /// <summary>
        /// The intrinsic width of a wrapping flex column with a definite height (css-flexbox-1 §9.9.1): the items are broken into lines (columns)
        /// at that height, and the container is as wide as its lines side by side, plus the gaps between them. Only for items whose main size is
        /// definite (a length <c>flex-basis</c>, or a <c>height</c>); content-sized items would need a layout to know where the lines break, and
        /// the caller then measures the container as it always did.
        /// </summary>
        /// <returns>whether <paramref name="box"/> is such a container and every item's main size is known</returns>
        private static bool TryMeasureFlexColumnWrapWidth(Canvas g, CssBox box, out double min, out double max)
        {
            min = max = 0;

            if (box.DerivedStyle.ActualDisplay is not (Keywords.Flex or Keywords.InlineFlex)
                || box.FlexDirection.Value is not (Css.FlexDirection.Column or Css.FlexDirection.ColumnReverse)
                || box.FlexWrap.Value is Css.FlexWrap.NoWrap
                || box.WritingMode.Value.IsVertical()
                || !CssValueParser.IsValidLength(box.Height) || box.Height.EndsWith('%')
                || box.Boxes.Count == 0)
            {
                return false;
            }

            var contentHeight = CssValueParser.ParseLength(box.Height, 0, box) + box.ActualBoxSizeIncludedHeight
                - (box.ActualPaddingTop + box.ActualPaddingBottom + box.ActualBorderTopWidth + box.ActualBorderBottomWidth);
            var rowGap = box.FlexRowGap.Value is { IsValue: true, Value: { } rowGapLength } ? CssValueParser.ParseLength(rowGapLength, 0, box) : 0;
            var columnGap = box.FlexColumnGap.Value is { IsValue: true, Value: { } columnGapLength } ? CssValueParser.ParseLength(columnGapLength, 0, box) : 0;

            var lines = 0;
            double lineWidth = 0, lineUsed = 0, total = 0;
            var itemsOnLine = 0;

            foreach (var item in box.Boxes)
            {
                if (item.DerivedStyle.ActualDisplay == Keywords.None || item.IsExcludedFromFlow) continue;

                var basis = item.FlexBasis.Value;
                double mainSize;
                if (basis.IsValue && basis.Value is not { IsCalc: false, Length: { Type: Length.Unit.Percent } })
                    mainSize = CssValueParser.ParseLength(basis.Value!.Value, 0, item) + item.ActualBoxSizeIncludedHeight;
                else if (CssValueParser.IsValidLength(item.Height) && !item.Height.EndsWith('%'))
                    mainSize = CssValueParser.ParseLength(item.Height, 0, item) + item.ActualBoxSizeIncludedHeight;
                else
                    return false;

                mainSize += item.ActualMarginTop + item.ActualMarginBottom;

                item.GetMinMaxWidth(g, out var itemMin, out var itemMax);
                if (CssValueParser.IsValidLength(item.Width) && !item.Width.EndsWith('%'))
                {
                    var declared = CssValueParser.ParseLength(item.Width, 0, item) + item.ActualBoxSizeIncludedWidth;
                    itemMin = Math.Max(itemMin, declared);
                    itemMax = Math.Max(itemMax, declared);
                }

                var margins = item.ActualMarginLeft + item.ActualMarginRight;
                min = Math.Max(min, itemMin + margins);

                // The item starts the next line when it does not fit after what is on this one (a line always holds at least one).
                var needed = lineUsed + (itemsOnLine > 0 ? rowGap : 0) + mainSize;
                if (itemsOnLine > 0 && needed > contentHeight + 0.01)
                {
                    total += lineWidth;
                    lines++;
                    lineWidth = 0;
                    lineUsed = 0;
                    itemsOnLine = 0;
                    needed = mainSize;
                }

                lineUsed = needed;
                lineWidth = Math.Max(lineWidth, itemMax + margins);
                itemsOnLine++;
            }

            if (itemsOnLine == 0 && lines == 0) return false;

            total += lineWidth;
            lines += itemsOnLine > 0 ? 1 : 0;
            max = total + columnGap * Math.Max(0, lines - 1);
            return true;
        }


        /// <summary>
        /// Whether this box lays its children out along a horizontal flex line, so their
        /// intrinsic widths ADD UP instead of competing for "widest line wins".
        ///
        /// Row only. A flex column genuinely does stack its items, which is what the block rule this
        /// walk is built on already describes.
        /// </summary>
        private static bool IsFlexRow(CssBox box) =>
            box.DerivedStyle.ActualDisplay is Keywords.Flex or Keywords.InlineFlex
            && box.FlexDirection.Value is Css.FlexDirection.Row or Css.FlexDirection.RowReverse;

        /// <summary>
        /// Whether <paramref name="box"/> is an atomic inline-level box (css-display-3
        /// <see href="https://www.w3.org/TR/css-display-3/#atomic-inline">&#167;2.3</see>) that must be
        /// measured in isolation, via its own top-level <see cref="GetMinMaxWidth"/> call, rather than by
        /// continuing the flat <see cref="GetMinMaxSumWords"/> walk into its children.
        /// <para>
        /// <c>inline-block</c>, <c>inline-table</c> and <c>inline-grid</c> always qualify - each
        /// establishes its own independent formatting context regardless of what is inside it. An
        /// <c>inline-flex</c> qualifies only when it is NOT a flex row (i.e. <c>flex-direction: column</c>
        /// or <c>column-reverse</c>) - a flex ROW is already isolated per-ITEM by <see cref="IsFlexRow"/>
        /// a few lines below in <see cref="GetMinMaxSumWords"/>, which sums each item's own isolated width
        /// rather than isolating the row as a single opaque unit, so the two conditions are deliberately
        /// mutually exclusive rather than one subsuming the other.
        /// </para>
        /// <para>
        /// Without this, a block-level descendant inside one of these boxes resets the flat walk's single
        /// running <c>maxSum</c>, and the epilogue restores it with <c>Math.Max</c> instead of adding it
        /// back onto the line the atomic box sits on - undercounting a shrink-to-fit box (a float, an auto
        /// table column) that holds one of these as a child (issue #1032).
        /// </para>
        /// <para>
        /// A flex or grid ITEM is never one of these: participating in a flex/grid formatting context
        /// blockifies it (css-display-3 §2.7), and <c>DomParser.NormalizeFlexOrGridItem</c> has already
        /// rewritten its computed display, so it competes for "widest line wins" via the ordinary
        /// <see cref="StartsNewLine"/> path instead of being isolated and SUMMED as if it sat beside its
        /// siblings (a single-line flex COLUMN of <c>inline-block</c> items measuring as their SUM,
        /// 72.5742pt, instead of their widest, 39.5859pt).
        /// </para>
        /// </summary>
        private static bool IsAtomicInlineRequiringIsolatedMeasurement(CssBox box) =>
            box.DerivedStyle.ActualDisplay switch
            {
                Keywords.InlineBlock or Keywords.InlineTable or Keywords.InlineGrid => true,
                Keywords.InlineFlex => !IsFlexRow(box),
                _ => false
            };

        /// <summary>
        /// The intrinsic content width of a multi-column container (its own border and padding left out), or <c>false</c> when it lays out as one
        /// ordinary column. Measured against headless Chrome, which css-multicol-1 does not specify (it leaves the used width to the sizing
        /// specs): with <c>M</c>/<c>m</c> the contents' max-/min-content width as one column, <c>N</c> the <c>column-count</c> (1 when auto),
        /// <c>W</c> the <c>column-width</c> (0 when auto) and <c>gap</c> the column gap,
        /// max-content is <c>N * max(W, M) + (N - 1) * gap</c>, and min-content is <c>min(m, W)</c> when a <c>column-width</c> is given (the
        /// columns can drop to one, and the result is at least 1px) and <c>N * m + (N - 1) * gap</c> otherwise. A percentage gap has nothing to
        /// resolve against here and is 0. A <c>column-span: all</c> child is left out of the column and instead sets a floor on the result: the
        /// container is at least as wide as the widest spanner. css-multicol-1 states none of this (it leaves the used width to the sizing specs;
        /// an unadopted css-multicol-2 proposal agrees with the formulas above), so Chrome's numbers are the reference.
        /// </summary>
        private static bool TryMeasureMulticolWidth(Canvas g, CssBox box, out double min, out double max)
        {
            min = max = 0;

            // Only a box layout hands to the columns engine: `columns` does nothing on an inline box, a replaced element, a flex or grid
            // container or a table, which measure as they always did.
            if (box.IsImage || box.WritingMode.Value.IsVertical()
                || box.DerivedStyle.ActualDisplay is Keywords.Inline or Keywords.Flex or Keywords.InlineFlex or Keywords.Grid
                    or Keywords.InlineGrid or Keywords.Table or Keywords.InlineTable or Keywords.None)
                return false;

            var columnCount = box.ColumnCount.Value;
            var columnWidth = box.ColumnWidth.Value;
            var count = columnCount.IsValue ? Math.Max(1, columnCount.Value.GetValueOrDefault()) : 1;
            var hasWidth = columnWidth.IsValue;
            if (count < 2 && !hasWidth) return false;

            var width = hasWidth ? CssValueParser.ParseLength(columnWidth.Value.GetValueOrDefault(), 0, box) : 0;
            var gap = CssLayoutEngineColumns.ColumnGap(box, 0);

            // Measured with the box's own border and padding in, as every top-level measure is; they belong to the container, not to each column.
            box.MeasureContentWidth(g, columnContent: true, out var contentMin, out var contentMax);
            var decoration = box.ActualBorderLeftWidth + box.ActualBorderRightWidth + box.ActualPaddingLeft + box.ActualPaddingRight;
            contentMin = Math.Max(0, contentMin - decoration);
            contentMax = Math.Max(0, contentMax - decoration);

            max = count * Math.Max(width, contentMax) + (count - 1) * gap;

            // With a column-width the container can drop to one column, but never below 1px (Chrome).
            min = hasWidth ? Math.Max(Length.PointsPerPx * g.PixelsPerPoint, Math.Min(contentMin, width)) : count * contentMin + (count - 1) * gap;

            // A spanner is as wide as the container, so the container is at least as wide as the widest of them, however narrow the columns.
            foreach (var child in box.Boxes)
            {
                if (child.ColumnSpan.Value != ColumnSpanMode.All || child.IsAbsolutelyPositioned
                    || child.DerivedStyle.ActualDisplay == Keywords.None)
                    continue;

                child.GetMinMaxWidth(g, out var spanMin, out var spanMax);
                if (CssValueParser.IsValidLength(child.Width) && !child.Width.EndsWith('%'))
                {
                    spanMin = spanMax = CssValueParser.ParseLength(child.Width, 0, child) + child.ActualBoxSizeIncludedWidth;
                }

                var spanMargins = child.ActualMarginLeft + child.ActualMarginRight;
                max = Math.Max(max, spanMax + spanMargins);
                min = Math.Max(min, spanMin + spanMargins);
            }

            return true;
        }

        /// <summary>
        /// Get the <paramref name="min"/> and <paramref name="maxSum"/> of the box words content and <paramref name="paddingSum"/>.<br/>
        /// </summary>
        /// <param name="g">Graphics context used for lazy intrinsic text measurement.</param>
        /// <param name="box">the box to calculate for</param>
        /// <param name="min">the width that allows for each word to fit (width of the longest word)</param>
        /// <param name="minDecoration">the decoration belonging to the line that supplied <paramref name="min"/></param>
        /// <param name="maxSum">the max width a single line of words can take without wrapping</param>
        /// <param name="paddingSum">the total amount of padding the content has </param>
        /// <param name="marginSum"></param>
        /// <param name="widestLine">the widest line closed by a &lt;br&gt; anywhere in the subtree.</param>
        /// <param name="trailingSpace">the hanging trailing space of the last word measured.</param>
        /// <param name="atLineStart">whether nothing has been measured onto the current line yet.</param>
        /// <param name="previousWord">the preceding word in the flat inline walk.</param>
        /// <param name="unbreakableRunWidth">the accumulated min-content width since the last soft-wrap opportunity.</param>
        /// <param name="trailingRegionalIndicatorCount">regional indicators ending the current unbroken line.</param>
        /// <param name="trailingGraphemeContext">the final grapheme context across inline owners.</param>
        /// <param name="inheritedDecoration">decoration from the current box's containing chain.</param>
        /// <param name="includeExplicitWidth">whether this recursive child contributes its declared width.</param>
        /// <param name="columnContent">measure a multi-column <paramref name="box"/> as the one column its contents lay out in rather than as the container; only ever set for the box a measure starts at, never for its descendants.</param>
        /// <returns></returns>
        private static void GetMinMaxSumWords(Canvas g, CssBox box, ref double min,
            ref double minDecoration, ref double maxSum, ref double paddingSum, ref double marginSum,
            ref double widestLine, ref double trailingSpace, ref bool atLineStart,
            ref CssRect? previousWord, ref double unbreakableRunWidth,
            ref int trailingRegionalIndicatorCount, ref string trailingGraphemeContext,
            double inheritedDecoration, bool includeExplicitWidth, bool columnContent)
        {
            var startsNewLine = StartsNewLine(box);
            var maxSumBeforeBox = maxSum;
            var paddingSumBeforeBox = paddingSum;
            var widestLineBeforeBox = widestLine;
            var minBeforeBox = min;
            var minDecorationBeforeBox = minDecoration;
            double? oldSum = null;
            double? oldPaddingSum = null;

            // not inline (block) boxes start a new line so we need to reset the max sum
            if (startsNewLine)
            {
                UpdateMinWidth(ref min, ref minDecoration, unbreakableRunWidth, paddingSum);
                unbreakableRunWidth = 0;
                previousWord = null;
                trailingRegionalIndicatorCount = 0;
                trailingGraphemeContext = string.Empty;
                oldSum = maxSum;
                maxSum = marginSum;
                oldPaddingSum = paddingSum;
                paddingSum = inheritedDecoration;
                atLineStart = true;
                // Reset with the rest of the per-line state. trailingSpace is the hanging space of
                // the last word measured, and the line it hung off has just ended -- carrying it into
                // a freshly-reset maxSum would subtract a previous line's space from this one. The
                // reachable shape is a block whose very first word is a forced break, where
                // `widestLine = Math.Max(widestLine, maxSum - trailingSpace)` runs before any word of
                // this box has been measured.
                trailingSpace = 0;
            }

            var boxDecoration = box.ActualBorderLeftWidth + box.ActualBorderRightWidth
                + box.ActualPaddingRight + box.ActualPaddingLeft;
            // The spacing between a table's cells and between them and its edge (css-tables-3 border-spacing) is part of its width the way its borders and
            // padding are, so it travels in the decoration its descendants carry: every row opens a line of its own and restarts the running decoration from
            // that (see startsNewLine above), so spacing added only to this box's running total was dropped as the first row opened, and a table in a cell was
            // measured one border-spacing short on each of its sides.
            var tableSpacing = box.DerivedStyle.ActualDisplay is Keywords.Table or Keywords.InlineTable
                ? CssLayoutEngineTable.GetTableSpacing(box)
                : 0;
            paddingSum += boxDecoration + tableSpacing;
            var descendantDecoration = inheritedDecoration + boxDecoration + tableSpacing;

            // A flex ROW's items sit side by side, so the row's intrinsic width is the SUM
            // of theirs, and each item's own content is measured in isolation. The flat walk below
            // cannot express either: it carries ONE running line total across the whole subtree, so a
            // <br> inside one item terminates the total the previous item contributed to. The case that
            // found this is a logo beside a five-line address, and the row measured as "logo + the address's
            // FIRST line" (140pt against the 164pt it needs) -- the outer row then handed it 140pt, and
            // the address wrapped to one word per line with the logo painted over it.
            // A box holding only collapsible white space (`<i class="icon"></i> <span>text</span>`: the markup's space between the two) has no word of
            // its own, but it is one space on the line, unless the line has nothing before it (css-text-3 §4.1.1, white-space phase II). FlowBox advances the
            // cursor by it under exactly this condition; a measure that left it out sized a shrink-to-fit box one space narrower than its own layout needs,
            // and the box's last word hung out past its right edge (or wrapped).
            if (!atLineStart && box.Text is { Length: > 0 } text && string.IsNullOrWhiteSpace(text) && !box.IsImage && box.IsInline
                && box.Boxes.Count == 0 && box.Words.Count == 0)
            {
                maxSum += box.ActualWordSpacing;
                trailingSpace = box.ActualWordSpacing;
            }

            // An orthogonal flow root with a definite width is one opaque box to the line it sits in (css-writing-modes-4 §4.3,
            // css-sizing-3 §5.1): its contribution is that declared width, and its words run along the other axis, so summing them
            // here as if they were horizontal text made a vertical box 15 characters tall ask for 15 characters of width.
            var isolatedOrthogonalFlow = includeExplicitWidth
                && box.HasDifferentWritingModeFromParent
                && CssValueParser.IsValidLength(box.Width)
                && !box.Width.EndsWith('%');

            if (isolatedOrthogonalFlow)
            {
                // Nothing of its content: the declared width is folded in below.
            }
            else if (box.AppliesSizeContainmentInAxis(widthAxis: true))
            {
                // Size containment (css-contain-2 §3.1), or inline-size containment where the inline axis is the width: the box is sized as if it had no contents - its contain-intrinsic-width, or nothing, as one unbreakable
                // run - whatever it holds, a replaced element's own word included. Its padding and border were added above and its declared width is folded in below.
                var contained = box.ContainIntrinsicLength(widthAxis: true) ?? 0;
                maxSum += contained;
                unbreakableRunWidth += contained;
            }
            else if (IsFlexRow(box) && box.Boxes.Count > 0)
            {
                double rowMax = 0, rowMin = 0;
                var wraps = box.FlexWrap.Value is not Css.FlexWrap.NoWrap;
                var items = 0;
                foreach (var item in box.Boxes)
                {
                    if (item.DerivedStyle.ActualDisplay == Keywords.None) continue;

                    item.GetMinMaxWidth(g, out var itemMin, out var itemMax);
                    // GetMinMaxWidth leaves the box's own declared width out (it measures a box's content), but a flex item's width IS its flex base size,
                    // so a row counts it: an empty item such as a CSS chevron (`width: 7px`) is 7px of the row, not 0. Left out, the row measured
                    // narrower than its items need and shrank the chevron to its border.
                    if (CssValueParser.IsValidLength(item.Width) && !item.Width.EndsWith('%'))
                    {
                        var declared = CssValueParser.ParseLength(item.Width, 0, item) + item.ActualBoxSizeIncludedWidth;
                        if (CssValueParser.IsValidLength(item.MaxWidth))
                            declared = Math.Min(declared, CssValueParser.ParseLength(item.MaxWidth, 0, item) + item.ActualBoxSizeIncludedWidth);
                        if (item.MinWidth != "0" && CssValueParser.IsValidLength(item.MinWidth))
                            declared = Math.Max(declared, CssValueParser.ParseLength(item.MinWidth, 0, item) + item.ActualBoxSizeIncludedWidth);
                        itemMin = Math.Max(itemMin, declared);
                        itemMax = Math.Max(itemMax, declared);
                    }

                    var itemMargins = item.ActualMarginLeft + item.ActualMarginRight;
                    rowMax += itemMax + itemMargins;
                    // A wrapping row can put every item on its own line, so its min-content is the
                    // widest single item rather than the sum.
                    rowMin = wraps
                        ? Math.Max(rowMin, itemMin + itemMargins)
                        : rowMin + itemMin + itemMargins;
                    items++;
                }

                // The gaps sit between the items on the line and are part of the width the row needs
                // (css-align-3 §8). Left out, the row measures narrower than it lays out and its own
                // items are shrunk to fit a size that was never big enough.
                if (items > 1)
                {
                    var gap = box.FlexColumnGap.Value is { IsValue: true, Value: { } gapLength }
                        ? CssValueParser.ParseLength(gapLength, 0, box)
                        : 0;
                    rowMax += gap * (items - 1);
                    if (!wraps) rowMin += gap * (items - 1);
                }

                maxSum += rowMax;
                UpdateMinWidth(ref min, ref minDecoration, rowMin, paddingSum);

                // The row lands on the line AFTER whatever was measured onto it, so a space that
                // was trailing is now an ordinary inter-word gap with content on both sides, and
                // nothing hangs off the end of maxSum any more: each item's own width came back
                // from its own top-level GetMinMaxWidth, which already hung its own final line's
                // space. Left stale, the epilogue below would take a real gap back off - reached
                // by an inline-level flex row on a line that is not reset before it, i.e. under
                // white-space: nowrap (which inherits, so the row need not declare it).
                trailingSpace = 0;
            }
            else if (box.DerivedStyle.ActualDisplay == Keywords.TableRow && RowHoldsBlockLevelCellContent(box))
            {
                // The cells of a row sit side by side, so the row's intrinsic width is the SUM of theirs. The flat walk below adds a cell's words to the
                // running line, which is the sum for text, but a block-level child of a cell opens a line of its own and so competes with the cells
                // before it for the widest line instead of adding to them: a 60px cell holding a 400px block beside a cell of text measured as the
                // widest of the two, and a table shrunk to fit was laid out narrower than its content needs. Each cell is measured in isolation, as
                // the flex row above measures an item, and a declared (non-percentage) width is the width the cell prefers, never a floor.
                double rowMax = 0, rowMin = 0;
                foreach (var cell in box.Boxes)
                {
                    if (cell.DerivedStyle.ActualDisplay == Keywords.None) continue;

                    cell.GetMinMaxWidth(g, out var cellMin, out var cellMax);
                    if (CssValueParser.IsValidLength(cell.Width) && !cell.Width.EndsWith('%'))
                        cellMax = Math.Max(cellMin, CssValueParser.ParseLength(cell.Width, 0, cell) + cell.ActualBoxSizeIncludedWidth);

                    rowMax += cellMax;
                    rowMin += cellMin;
                }

                maxSum += rowMax;
                UpdateMinWidth(ref min, ref minDecoration, rowMin, paddingSum);
                trailingSpace = 0;
            }
            else if (TryMeasureFlexColumnWrapWidth(g, box, out var columnWrapMin, out var columnWrapMax))
            {
                // A wrapping flex column of a definite height is its lines side by side, so its intrinsic width is the sum of their widths, not the
                // widest item the flat walk would stop at.
                maxSum += columnWrapMax;
                UpdateMinWidth(ref min, ref minDecoration, columnWrapMin, paddingSum);
                trailingSpace = 0;
            }
            else if (box.DerivedStyle.ActualDisplay is Keywords.Grid or Keywords.InlineGrid && box.Boxes.Count > 0
                     && CssLayoutEngineGrid.TryMeasureIntrinsicWidth(g, box, out var gridMin, out var gridMax))
            {
                // A grid container's items sit in tracks side by side, so its intrinsic width is the sum of
                // its tracks (css-grid-2 §5.2), not the one running line total the flat walk carries.
                maxSum += gridMax;
                UpdateMinWidth(ref min, ref minDecoration, gridMin, paddingSum);
                trailingSpace = 0;
            }
            else if (!columnContent && box.EstablishesMultiColumnContext
                     && TryMeasureMulticolWidth(g, box, out var multicolMin, out var multicolMax))
            {
                // A multi-column container is its column repeated side by side, so its intrinsic width is the column's times the
                // columns, plus the gaps between them - not the one running line the flat walk below would carry.
                maxSum += multicolMax;
                UpdateMinWidth(ref min, ref minDecoration, multicolMin, paddingSum);
                trailingSpace = 0;
            }
            else if (box.Words.Count > 0)
            {
                // calculate the min and max sum for all the words in the box
                foreach (var word in box.Words)
                {
                    // A <br> ends the line, so max-content is the WIDEST line either
                    // side of it, not their sum -- the same "widest line wins" rule the block
                    // boundary at the top of this function already applies, and the reason a
                    // block-level sibling resets to marginSum rather than accumulating.
                    // Without it a table cell reading "H-095<br>H-095-A1 HOSE" measured both
                    // lines end to end and claimed a column 17pt wider than the browser's,
                    // which the surplus distribution then took out of every other column.
                    if (word.IsLineBreak)
                    {
                        // The space that ended the line hangs and is not part of the line's width
                        // (css-text-3 §4.1.2). A <br> is the only point in this walk where the line is
                        // known to have ended, so it is the only place the rule can be applied - see
                        // the note where the old last-word subtraction used to sit, below. Without
                        // this every <br>-separated line measured one space too wide -- 2.6pt on that
                        // five-line address block, enough to over-subscribe its flex row and wrap the
                        // heading beside it.
                        widestLine = Math.Max(widestLine, maxSum - trailingSpace + paddingSum);
                        UpdateMinWidth(ref min, ref minDecoration, unbreakableRunWidth, paddingSum);
                        maxSum = marginSum;
                        paddingSum = descendantDecoration;
                        trailingSpace = 0;
                        atLineStart = true;
                        unbreakableRunWidth = 0;
                        previousWord = null;
                        trailingRegionalIndicatorCount = 0;
                        trailingGraphemeContext = string.Empty;
                        continue;
                    }

                    // The leading space of the first word on a line is removed the same way its
                    // trailing one is (css-text-3 §4.1.2) -- and the same way layout now removes it,
                    // so the two agree. They did not: measurement claimed 2.6pt per line more than
                    // that same address block draws, over-subscribed the flex row it shares with the
                    // document heading, and wrapped the heading to get the space back.
                    maxSum += word.FullWidth
                              + (word.HasSpaceBefore && !atLineStart ? word.OwnerBox.ActualWordSpacing : 0);
                    // CSS Text 3 §5.4: anywhere's emergency opportunities participate in min-content
                    // sizing, but only where white-space permits wrapping. Measure the widest indivisible
                    // grapheme lazily here, at the intrinsic-size query that needs it; doing this in every
                    // ordinary MeasureWordsSize pass made an inherited body-level `anywhere` reshape and
                    // allocate one temporary word per grapheme even when no intrinsic size was requested.
                    var anywhereAffectsMinContent =
                        word.OwnerBox.OverflowWrap.Value == PeachBrackets.Css.OverflowWrap.Anywhere
                        && word.OwnerBox.WhiteSpacePermitsWrapping;
                    var wordMinWidth = anywhereAffectsMinContent && word is CssRectWord anywhereWord
                        ? word.OverflowWrapMinWidth ??=
                            CssLayoutEngine.MeasureOverflowWrapMinWidth(g, anywhereWord)
                        : word.Width;
                    var previousAnywhereAffectsMinContent = previousWord is not null
                        && previousWord.OwnerBox.OverflowWrap.Value == PeachBrackets.Css.OverflowWrap.Anywhere
                        && previousWord.OwnerBox.WhiteSpacePermitsWrapping;
                    var isGraphemeBoundary = CssLayoutEngine.IsGraphemeBoundaryBefore(
                        previousWord, word, trailingRegionalIndicatorCount, trailingGraphemeContext);
                    if ((anywhereAffectsMinContent || previousAnywhereAffectsMinContent)
                            && isGraphemeBoundary
                        || (CssLayoutEngine.HasOrdinaryWrapOpportunityBefore(
                            previousWord, word,
                            precedingRegionalIndicatorCount: trailingRegionalIndicatorCount,
                            precedingGraphemeContext: trailingGraphemeContext)
                            && !HasNoWrapOpportunityAroundQuirkyImage(previousWord, word)))
                    {
                        // The run ends here, so the space separator that ends it hangs (css-text-3 section 4.1.3) and is not counted.
                        UpdateMinWidth(ref min, ref minDecoration,
                            unbreakableRunWidth - (previousWord is null ? 0d : CssLayoutEngine.MeasureLineEndOverhang(g, previousWord)), paddingSum);
                        unbreakableRunWidth = 0;
                    }

                    unbreakableRunWidth += wordMinWidth;
                    UpdateMinWidth(ref min, ref minDecoration, unbreakableRunWidth - CssLayoutEngine.MeasureLineEndOverhang(g, word), paddingSum);
                    previousWord = word;
                    if (word is CssRectWord textWord && !string.IsNullOrEmpty(textWord.Text))
                    {
                        trailingRegionalIndicatorCount = CssLayoutEngine.UpdateTrailingRegionalIndicatorCount(
                            trailingRegionalIndicatorCount, textWord.Text.AsSpan());
                        trailingGraphemeContext = CssLayoutEngine.UpdateTrailingGraphemeContext(
                            trailingGraphemeContext, textWord.Text);
                    }
                    else
                    {
                        trailingRegionalIndicatorCount = 0;
                        trailingGraphemeContext = string.Empty;
                    }
                    // An ideographic space that ends the word hangs with the white space after it; a word of nothing else adds the run before it.
                    var ideographicHang = CssLayoutEngine.MeasureTrailingHangingSpace(g, word);
                    var runBefore = ideographicHang >= word.Width - 0.01d && ideographicHang > 0d ? trailingSpace : 0d;
                    trailingSpace = word.ActualWordSpacing + CssLayoutEngine.MeasureLineEndOverhang(g, word) + runBefore;
                    atLineStart = false;
                }

                // No trailing-space subtraction here, deliberately. This walk carries ONE running
                // maxSum across a whole subtree, so `box`'s last word is not the LINE's last word
                // whenever a sibling's content follows it there: in `<span>AB </span><span>CD</span>`
                // that space is an ordinary inter-word gap, and hanging it here would undercount the
                // line by a space. css-text-3 §4.1.2 is applied at the two points where the line is
                // known to have ended instead - the <br> branch above, and the block-boundary
                // epilogue at the bottom of this method (issue #1014).
            }
            else
            {
                // Asked at most once per box, and only once a floated child is actually reached -
                // every other box pays nothing for it.
                bool? floatsShareTheLine = null;

                // Where the box has block-level children floats are not beside any one line of them, but consecutive floats still sit side by side, in one row
                // (as wide as all of them when nothing limits the width): the width of the row so far, ended by a child that is in flow or a float that clears.
                var floatRowWidth = 0d;

                // recursively on all the child boxes
                foreach (var childBox in box.Boxes)
                {
                    if (childBox.DerivedStyle.ActualDisplay == Keywords.None) continue;

                    // A column-span: all child is not part of the column (css-multicol-1 §3): it spans them. TryMeasureMulticolWidth measures it
                    // on its own and sets it beside the columns' width.
                    if (columnContent && childBox.ColumnSpan.Value == ColumnSpanMode.All) continue;

                    // An absolutely positioned box contributes nothing to its containing block's intrinsic
                    // size (CSS 2.1 §10.3.7 sizes it against that block, not the other way round). Walked
                    // into, it ended the line it sits on and measured its own content as a line of the
                    // container's, which has been reachable among inline content since it stopped
                    // splitting the inline around it (#1299).
                    if (childBox.IsAbsolutelyPositioned) continue;

                    // An outside marker is not part of the list item's own layout (CSS Lists 3 section 3.1; FlowBox skips it the same way), so it is not part of what
                    // sizes the item either: its margin (the gap to the text) made every floated `<li>` five pixels wider than its text, even with `list-style: none`.
                    if (IsOutsideMarker(childBox)) continue;

                    if (!childBox.IsFloated) floatRowWidth = 0;

                    // A float is out of flow but is still placed BESIDE the inline content of the block
                    // it is in (CSS 2.1 §9.5), so its width adds to that content's line. The flat walk
                    // cannot express that by descending into it: §9.7 blockifies a float, so
                    // StartsNewLine correctly reads it as block-level and would have it open a line of
                    // its own, competing with the text beside it instead of adding to it (issue #1033).
                    // Measured in isolation and added, exactly as the flex-row branch above measures an
                    // item.
                    if (childBox.IsFloated && ((floatsShareTheLine ??= FloatsShareTheLine(box)) || IsInRowOfFloats(box, childBox)))
                    {
                        childBox.GetMinMaxWidth(g, out var floatMin, out var floatMax);

                        // The float's own border/padding stays IN the widths measured here, and none of
                        // it is folded into paddingSum. paddingSum is a separate running total combined
                        // down a chain of boxes by Math.Max rather than by addition (see the
                        // oldPaddingSum save/restore above) because a descendant's decoration sits
                        // INSIDE its ancestor's and the two must not both be counted. A float is not on
                        // that chain: §9.5 places it BESIDE the content of the block it is in, so its
                        // decoration sits beside the container's too and genuinely adds to the line.
                        //
                        // Splitting it back out and Math.Max-ing it into paddingSum - which this did,
                        // to mimic what the recursive descent would have done - merges it with the
                        // container's own whenever the container's is the larger, losing it. Acid2's
                        // ".smile div div" is exactly that shape (a 1em border around one 1em-bordered
                        // float): 96px measured where Chrome gives 120px, the mouth's yellow flanks
                        // painting black. The merge was invisible while the caller compensated for it by
                        // treating this method's result as a CONTENT width and adding the box's own
                        // decoration back on top; correcting that caller (§10.3.7 shrink-to-fit, which
                        // must subtract instead) is what exposed it.

                        // This walk otherwise never consults a box's own explicit CSS `width` - the fold
                        // further down does it for a child on the recursive path, which this one leaves.
                        // A float declaring one is the ordinary case, not an exotic one, and unlike that
                        // fold's floor this REPLACES the measured width: a non-auto width IS the float's
                        // used width (CSS 2.1 §10.3.5), so content narrower than it does not shrink the
                        // float and content wider than it overflows instead of widening it.
                        //
                        // A declared width is a CONTENT width, while what goes on the line is the float's
                        // OUTER one, so its own border and padding are added back here - the measured
                        // widths being replaced already carried them. ActualBoxSizeIncludedWidth is
                        // correctly zero under `box-sizing: border-box`, where the declared width already
                        // is the outer one.
                        if (CssValueParser.IsValidLength(childBox.Width) && !childBox.Width.EndsWith('%'))
                        {
                            floatMax = floatMin = CssValueParser.ParseLength(childBox.Width, 0, childBox)
                                + childBox.ActualBoxSizeIncludedWidth;
                        }

                        var floatMargins = childBox.ActualMarginLeft + childBox.ActualMarginRight;

                        // The float is an unbreakable unit on the line and the run of words before it
                        // ends there, so min-content takes the WIDER of the two rather than continuing
                        // the run through it.
                        UpdateMinWidth(ref min, ref minDecoration, unbreakableRunWidth, paddingSum);
                        unbreakableRunWidth = 0;
                        previousWord = null;
                        trailingRegionalIndicatorCount = 0;
                        trailingGraphemeContext = string.Empty;
                        UpdateMinWidth(ref min, ref minDecoration, floatMin + floatMargins, paddingSum);

                        // A float is out of flow, and
                        // <see href="https://www.w3.org/TR/css-text-3/#text-processing">css-text-3
                        // §1.5</see> says "intervening inline box boundaries and out-of-flow elements
                        // must be ignored" for white-space adjacency - which is exactly why
                        // DomParser.CollapseWhitespaceRun already treats a float as transparent and
                        // collapses a run that continues across it into the ONE space living on
                        // whichever side opened the run - normally the words BEFORE the float, so
                        // `trailingSpace` (this word run's own hanging space, not yet added to maxSum)
                        // already IS that one surviving space and there is nothing further to do here:
                        // it is left exactly as the preceding word run set it, to be resolved the
                        // ordinary way by whatever follows.
                        //
                        // Deliberately NOT hung immediately (an earlier version of this branch did
                        // `maxSum -= trailingSpace; trailingSpace = 0`, on the reasoning that a float
                        // can never be followed by more content on the same line): issue #1038 made
                        // that false - a float is now a plain sibling of ordinary inline content within
                        // one box, so `XY <span style="float:left">ZZZZ</span> more` is a real, reachable
                        // shape, and hanging the space unconditionally here discarded it even though
                        // DomParser's own collapse pass had already made it the run's one surviving
                        // interior space, undercounting by one space no matter what followed. Leaving it
                        // pending instead lets the ordinary mechanisms take over: if the float is
                        // genuinely last, GetMinMaxWidth's own epilogue (`maxSum -= trailingSpace`) hangs
                        // it exactly as before; if more content follows, that content's own leading space
                        // was the one the DOM-time pass removed, so simply adding its word width on top
                        // of the still-pending trailingSpace’s worth already in maxSum reconstructs the
                        // single interior space, matching Chromium/Firefox either way.
                        if (floatsShareTheLine ??= FloatsShareTheLine(box))
                        {
                            maxSum += floatMax + floatMargins;
                        }
                        else
                        {
                            // A row of floats between block-level siblings (a menu of floated items and a clearing block): the row is a line of its own, as
                            // wide as its floats side by side; the lines compete for the widest.
                            if (childBox.Clear.Value is not ClearMode.None) floatRowWidth = 0;
                            floatRowWidth += floatMax + floatMargins;

                            // Whole lines compete (width and the decoration that goes with it): paddingSum belongs to whichever line set maxSum.
                            if (floatRowWidth + descendantDecoration > maxSum + paddingSum)
                            {
                                maxSum = floatRowWidth;
                                paddingSum = descendantDecoration;
                            }
                        }

                        atLineStart = false;
                        continue;
                    }

                    // An atomic inline-level box (inline-block/-table/-grid, and inline-flex that is not
                    // a flex row) is one opaque unit on the line it sits on (css-display-3 §2.3) and must
                    // be measured through its OWN top-level GetMinMaxWidth call, exactly as the flex-row
                    // branch above measures each of ITS items - never by continuing this flat walk into
                    // its children, which is what let a block-level descendant inside it reset and
                    // mismeasure the shared running total (issue #1032).
                    //
                    // Bypassing the recursive GetMinMaxSumWords call entirely (rather than special-casing
                    // it from inside that call, the way the flex-row branch handles its OWN box) is what
                    // keeps childBox's own border/padding from being counted twice: entering a recursive
                    // frame for childBox would fold its decoration into the ambient `paddingSum` this
                    // frame is already carrying (line ~7501 below), and then AGAIN into `itemMax` from its
                    // own isolated GetMinMaxWidth call. Skipping the recursive call avoids the first half
                    // of that double count - the same reason the float branch above never recurses into
                    // the float either.
                    if (IsAtomicInlineRequiringIsolatedMeasurement(childBox))
                    {
                        childBox.GetMinMaxWidth(g, out var itemMin, out var itemMax);

                        // GetMinMaxWidth deliberately excludes a box's OWN explicit width from its own
                        // top-level call (a non-replaced box's width has no effect on the measurement of
                        // its own content, CSS 2.1 §10.3.1) - normally the CALLER folds a child's explicit
                        // width in afterwards (the includeExplicitWidth fold further down this method), but
                        // that fold never runs for childBox since it never enters a recursive frame here.
                        // Apply it directly instead, replacing rather than flooring the content-based
                        // result: an atomic inline's non-auto `width` fixes its used width regardless of
                        // its content (CSS 2.1 §10.3.9), the same way a float's already does a few lines
                        // above. Without this an empty `<span style="display:inline-block;width:50pt">`
                        // measured as 0 instead of 50pt.
                        if (CssValueParser.IsValidLength(childBox.Width) && !childBox.Width.EndsWith('%'))
                        {
                            itemMin = itemMax = CssValueParser.ParseLength(childBox.Width, 0, childBox)
                                + childBox.ActualBoxSizeIncludedWidth;
                        }

                        var itemMargins = childBox.ActualMarginLeft + childBox.ActualMarginRight;

                        // The atomic box is itself an unbreakable unit on the line, so the run of words
                        // before it ends here rather than continuing through it - same treatment as the
                        // float branch above.
                        UpdateMinWidth(ref min, ref minDecoration, unbreakableRunWidth, paddingSum);
                        unbreakableRunWidth = 0;
                        previousWord = null;
                        trailingRegionalIndicatorCount = 0;
                        trailingGraphemeContext = string.Empty;
                        UpdateMinWidth(ref min, ref minDecoration, itemMin + itemMargins, paddingSum);

                        // Unlike a float, this box is in-flow: the space before it is an ordinary
                        // inter-word gap already folded into maxSum by the preceding word, not a hanging
                        // one, so there is no trailingSpace subtraction here. Its own trailing space (if
                        // any content follows it) was already hung internally by its own GetMinMaxWidth
                        // call (that method's own `maxSum -= trailingSpace`), so nothing hangs off the
                        // outer maxSum either, once it is added.
                        maxSum += itemMax + itemMargins;
                        trailingSpace = 0;
                        atLineStart = false;
                        continue;
                    }

                    marginSum += childBox.ActualMarginLeft + childBox.ActualMarginRight;

                    // An inline child's horizontal margins sit ON the line and are part
                    // of its width. A child that starts its own line does not need this -- the
                    // reset at the top of its own call seeds maxSum from marginSum, which already
                    // carries them, and adding them here as well would count them twice.
                    //
                    // A label/value column labels its detail fields with
                    // `<span class="label">Printed Date:</span>`, and `.label` has
                    // `margin-right: 5px`. Uncounted, the `space-between` row holding those fields
                    // measured 3.8pt narrower than it draws, so the row's right-hand column was
                    // handed less than its content and wrapped its last word.
                    if (!StartsNewLine(childBox))
                    {
                        maxSum += childBox.ActualMarginLeft + childBox.ActualMarginRight;
                    }

                    GetMinMaxSumWords(g, childBox, ref min, ref minDecoration, ref maxSum,
                        ref paddingSum, ref marginSum, ref widestLine, ref trailingSpace,
                        ref atLineStart, ref previousWord, ref unbreakableRunWidth,
                        ref trailingRegionalIndicatorCount, ref trailingGraphemeContext,
                        descendantDecoration, includeExplicitWidth: true, columnContent: false);

                    marginSum -= childBox.ActualMarginLeft + childBox.ActualMarginRight;
                }
            }

            // This walk otherwise only sees literal word/text content. A recursive child's explicit
            // non-percentage width is therefore a floor for the line it occupies. Apply it before this
            // box's line competes with an earlier sibling so its own decoration remains attached to it.
            // The top-level box's width is intentionally excluded: intrinsic sizing measures its content,
            // while a non-replaced inline child's width has no effect under CSS 2.1 §10.3.1.
            if (includeExplicitWidth
                && CssValueParser.IsValidLength(box.Width)
                && !box.Width.EndsWith('%')
                && !(box.DerivedStyle.ActualDisplay == Keywords.Inline && box.Words.Count == 0))
            {
                var explicitContentWidth = CssValueParser.ParseLength(box.Width, 0, box);

                // The box's own min-width and max-width bound the width it contributes (css-sizing-3 section 5.1: the
                // contribution is the size the box ends up with). A percentage one has nothing to resolve against here.
                if (HasDefiniteWidthContribution(box))
                {
                    if (CssValueParser.IsValidLength(box.MaxWidth) && !box.MaxWidth.EndsWith('%'))
                        explicitContentWidth = Math.Min(explicitContentWidth, CssValueParser.ParseLength(box.MaxWidth, 0, box));
                    if (box.MinWidth != "0" && CssValueParser.IsValidLength(box.MinWidth) && !box.MinWidth.EndsWith('%'))
                        explicitContentWidth = Math.Max(explicitContentWidth, CssValueParser.ParseLength(box.MinWidth, 0, box));
                }

                // A fixed-layout table (`table-layout: fixed` with a width) is as wide as it was told whatever its cells hold
                // (CSS 2.1 section 17.5.2.1), so what is inside it contributes no minimum of its own: the declared width, folded in below, is
                // all of it. Two 400px tables in the cells of a 500px fixed table gave a minimum of 800px, and a `flex: none` item (whose
                // automatic minimum size is its min-content) was laid out 232px too wide.
                if (box.DerivedStyle.ActualDisplay is Keywords.Table or Keywords.InlineTable
                    && box.TableLayout.Value == TableLayoutMode.Fixed)
                {
                    min = minBeforeBox;
                    minDecoration = minDecorationBeforeBox;
                }

                // A box that opens its own line carries its margins (and its ancestors') in marginSum, where the walk seeds
                // an auto-width one from it; an inline-level box had them added to maxSum before this call.
                var explicitSum = startsNewLine
                    ? marginSum + explicitContentWidth
                    : maxSumBeforeBox + explicitContentWidth;
                // A declared table width is the whole table, its spacing inside it, so the spacing is not added to it.
                var explicitDecoration = startsNewLine
                    ? descendantDecoration - tableSpacing
                    : paddingSumBeforeBox + boxDecoration;

                if (HasDefiniteWidthContribution(box))
                {
                    // A definite width IS the box's contribution (css-sizing-3 §5.1: the contribution is the outer size
                    // that results from the box's own width), whatever its text would measure: the text wraps inside
                    // it. Reading the width as only a floor made a 230px block holding a 305px line contribute 305px,
                    // so a `flex: none` item (which no longer shrinks) was laid out 75px too wide. A `<br>` inside the
                    // box closed a line into widestLine, which belongs to the content discarded here.
                    maxSum = explicitSum;
                    paddingSum = explicitDecoration;
                    widestLine = widestLineBeforeBox;
                    trailingSpace = 0;
                }
                else if (box.DerivedStyle.ActualDisplay is Keywords.Table or Keywords.InlineTable
                         && explicitSum + explicitDecoration < maxSum + paddingSum)
                {
                    // A table with a declared width that its content would overflow prefers that width, not its content's: the columns
                    // wrap inside it, down to the narrowest they can be. Reading the declared width as only a floor under the content
                    // measured it 64pt too wide in a `flex: none` item whose rows hold a 400px block (Chrome 376.5pt, 440pt here).
                    //
                    // A fixed-layout table (`table-layout: fixed` with a width) is exactly the width it was given whatever its cells hold
                    // (CSS 2.1 section 17.5.2.1: the columns come from the first row and the cells' content never widens them), so it has no
                    // content minimum to honour: a 500px fixed table holding two 400px tables measured 607pt, and the flex item around it
                    // pushed its sibling off the page.
                    var preferred = explicitContentWidth;
                    if (box.TableLayout.Value != TableLayoutMode.Fixed)
                    {
                        box.GetMinMaxWidth(g, out var tableMin, out _);
                        preferred = Math.Max(preferred, tableMin - box.ActualBoxSizeIncludedWidth);
                    }

                    maxSum = (startsNewLine ? marginSum : maxSumBeforeBox) + preferred;
                    paddingSum = explicitDecoration;
                    widestLine = widestLineBeforeBox;
                    trailingSpace = 0;
                }
                else if (explicitSum + explicitDecoration > maxSum + paddingSum)
                {
                    maxSum = explicitSum;
                    paddingSum = explicitDecoration;
                    trailingSpace = 0;
                }

                // A table cell's declared width is the width its column prefers, not one it cannot be narrower than: the column
                // still shrinks to the cell's content (a nested table with a width="80" cell has a minimum of that cell's text, not 80).
                if (box.DerivedStyle.ActualDisplay != Keywords.TableCell)
                    UpdateMinWidth(ref min, ref minDecoration, explicitContentWidth, explicitDecoration);
            }

            // max sum (and its matching padding contribution) is the max of all the lines in the box
            if (oldSum.HasValue)
            {
                UpdateMinWidth(ref min, ref minDecoration, unbreakableRunWidth, paddingSum);
                unbreakableRunWidth = 0;
                previousWord = null;
                trailingRegionalIndicatorCount = 0;
                trailingGraphemeContext = string.Empty;
                // This box opened a line of its own at the top of this call, so that line ENDS
                // here - the second point in the walk (with a <br>) where the line is known to
                // have ended, and so where css-text-3 §4.1.2's hanging trailing space can be
                // applied. What makes the subtraction safe is not that maxSum holds one line (it
                // need not - a table-cell child does not reset, so a row's cells are summed onto
                // one running total) but that trailingSpace is only ever non-zero while the
                // most recently MEASURED WORD is still the tail of maxSum: every path that puts
                // something else on the line after it zeroes trailingSpace, and the <br> branch
                // and the block reset zero it when the line ends. So the space taken off is always
                // one that is currently in maxSum. oldSum is a different, already-closed line and
                // keeps its own width.
                var currentSum = maxSum - trailingSpace;
                if (oldSum.Value + oldPaddingSum!.Value > currentSum + paddingSum)
                {
                    maxSum = oldSum.Value;
                    paddingSum = oldPaddingSum.Value;
                }
                else
                {
                    maxSum = currentSum;
                }
                trailingSpace = 0;
            }
        }

        /// <summary>
        /// Whether a box's definite <c>width</c> is its whole intrinsic contribution rather than a floor under it: a
        /// block-level or inline-level box that sizes itself from the property. A table (its columns cannot be narrower
        /// than their content), a table cell and a replaced box (whose width is its content) keep the floor reading.
        /// </summary>
        private static bool HasDefiniteWidthContribution(CssBox box) =>
            !box.IsImage
            && box.DerivedStyle.ActualDisplay is not (Keywords.Table or Keywords.InlineTable or Keywords.TableCell
                or Keywords.TableCaption or Keywords.Inline);

        /// <summary>
        /// Whether a cell of this table row holds an in-flow block-level child, which opens a line of its own in the intrinsic-width walk
        /// (see the table row branch of <see cref="GetMinMaxSumWords"/>) where the cells beside it should add to one another.
        /// </summary>
        private static bool RowHoldsBlockLevelCellContent(CssBox row)
        {
            foreach (var cell in row.Boxes)
            {
                if (cell.DerivedStyle.ActualDisplay != Keywords.TableCell) continue;
                foreach (var child in cell.Boxes)
                    if (child.DerivedStyle.ActualDisplay != Keywords.None && !child.IsAbsolutelyPositioned && !child.IsFloated && StartsNewLine(child))
                        return true;
            }

            return false;
        }

        private static void UpdateMinWidth(ref double min, ref double minDecoration,
            double candidate, double candidateDecoration)
        {
            if (candidate + candidateDecoration > min + minDecoration)
            {
                min = candidate;
                minDecoration = candidateDecoration;
            }
        }

        /// <summary>
        /// Gets the rectangles where inline box will be drawn. See Remarks for more info.
        /// </summary>
        /// <returns>Rectangles where content should be placed</returns>
        /// <remarks>
        /// Inline boxes can be split across different LineBoxes, that's why this method
        /// Delivers a rectangle for each LineBox related to this box, if inline.
        /// </remarks>
        /// <summary>
        /// Reads a physical margin/border-width/padding value by <see cref="PhysicalSide"/> rather than a
        /// hardcoded Top/Right/Bottom/Left accessor - the primitive <see cref="FoldOwnAdjoiningBlockStartMargins"/>
        /// uses to ask "which physical value does this box have on the axis the CALLER cares about" (see
        /// that method's own remarks for why the axis is caller-supplied rather than re-derived per box),
        /// and <see cref="BlockEndMargin"/>/<see cref="BlockEndBorderWidth"/>/<see cref="BlockEndPadding"/>
        /// use for a box's own, always-self-consistent block-end side. Issue #776: before this, the
        /// margin-collapse cluster only ever read physical Top/Bottom, which is correct for every
        /// <c>horizontal-tb</c> box but meaningless for a <c>vertical-rl</c>/<c>vertical-lr</c> box's own
        /// block axis (physical left/right) - these accessors let the SAME algorithm serve both, rather
        /// than a second, parallel implementation for the vertical axis.
        /// </summary>
        private double PhysicalMargin(PhysicalSide side) => side switch
        {
            PhysicalSide.Top => ActualMarginTop,
            PhysicalSide.Right => ActualMarginRight,
            PhysicalSide.Bottom => ActualMarginBottom,
            _ => ActualMarginLeft
        };

        private double PhysicalBorderWidth(PhysicalSide side) => side switch
        {
            PhysicalSide.Top => ActualBorderTopWidth,
            PhysicalSide.Right => ActualBorderRightWidth,
            PhysicalSide.Bottom => ActualBorderBottomWidth,
            _ => ActualBorderLeftWidth
        };

        private double PhysicalPadding(PhysicalSide side) => side switch
        {
            PhysicalSide.Top => ActualPaddingTop,
            PhysicalSide.Right => ActualPaddingRight,
            PhysicalSide.Bottom => ActualPaddingBottom,
            _ => ActualPaddingLeft
        };

        /// <summary>This box's own block-end physical side, per its own resolved <see cref="WritingMode"/>.</summary>
        /// <remarks>
        /// Unlike block-START (see <see cref="FoldOwnAdjoiningBlockStartMargins"/>'s own <c>side</c>
        /// parameter), a box's own block-END is always safe to resolve from ITS OWN writing mode directly
        /// - <see cref="FoldOwnTrailingBlockMargin"/>, the only caller, is always asking about a box's
        /// relationship to its own immediate parent (gated on their writing modes matching), never
        /// walking across a chain of different boxes the way the block-start fold does.
        /// </remarks>
        /// <summary>Whether this box's <c>overflow</c> leaves it an ordinary block for margin collapsing: <c>visible</c>, or the <c>body</c>'s that went to the viewport
        /// (css-overflow-3 3.3), which makes it no scroll container.</summary>
        internal bool OverflowKeepsFlow => Overflow.Value == PeachBrackets.Css.Overflow.Visible || DomUtils.OverflowPropagatesToViewport(this);

        private PhysicalSide BlockEnd => LogicalPropertyResolver.BlockEnd(WritingMode.Value);

        private double BlockEndMargin => PhysicalMargin(BlockEnd);
        private double BlockEndBorderWidth => PhysicalBorderWidth(BlockEnd);
        private double BlockEndPadding => PhysicalPadding(BlockEnd);

        /// <summary>
        /// True when this box's own resolved <see cref="WritingMode"/> differs from its parent's - CSS
        /// Writing Modes 4 §4.3's orthogonal-flow root, which always establishes a new formatting context.
        /// A margin-collapse chain must stop here unconditionally (the same way <c>overflow != visible</c>
        /// already stops it): a <c>vertical-rl</c> box nested in <c>vertical-lr</c> (or vice versa) is
        /// caught too, not just the horizontal-vs-vertical case - the two have MIRRORED block-start/end
        /// physical mappings (<see cref="LogicalPropertyResolver.BlockStart"/> is Right for
        /// <c>vertical-rl</c>, Left for <c>vertical-lr</c>), so continuing a fold across that boundary
        /// using one fixed physical side would silently mix up which margins are actually adjoining.
        /// </summary>
        private bool HasDifferentWritingModeFromParent =>
            ParentBox is not null && WritingMode.Value != ParentBox.WritingMode.Value;

        /// <summary>
        /// Set by an ancestor's lookahead in <see cref="FoldOwnAdjoiningBlockStartMargins"/> when this box
        /// is a non-anchor member of a shared chain of adjoining first-in-flow-child margins: always 0,
        /// because the anchor member (the outermost box in the chain, wherever the chain's resolution
        /// began) already received the group's FULL collapsed value as its own return value, and this
        /// box's position is computed relative to its immediate parent's already-correctly-positioned
        /// content-box block-start edge - adding the group value again here would double (or triple, ...)
        /// count it. See the lookahead loop below for why this box must not resolve its own block-start
        /// margin independently.
        /// </summary>
        private double? _groupBlockStartMarginOverride;

        /// <summary>
        /// The collapsed margin between whatever this frame placed before <paramref name="child"/> and
        /// the child itself — CSS 2.1 §8.3.1's adjoining-margin set, resolved for one break point.
        /// </summary>
        /// <param name="child">the box being placed in this frame</param>
        /// <param name="prevSibling">the box this frame placed immediately before it, or null</param>
        /// <returns>what the caller adds to <paramref name="prevSibling"/>'s placed bottom</returns>
        /// <remarks>
        /// <b>The set spans two frames, which is why the frame resolves it and the child does not.</b> Half
        /// of it is what precedes the child — a predecessor's bottom margin and, through a run of
        /// self-collapsing predecessors, everything those fold in — which only this frame can see
        /// (<see cref="FoldMarginsPrecedingChild"/>). The other half is the child's own top margin and the
        /// chain of first-in-flow-child margins adjoining it, which is a walk into the child's own subtree
        /// and stays there (<see cref="FoldOwnAdjoiningBlockStartMargins"/>). §8.3.1 collapses the <i>whole</i> set
        /// at once, so the two halves fold into one <see cref="AdjoiningMarginSet"/> rather than being
        /// resolved separately and combined afterwards.
        /// </remarks>
        private double CollapsedMarginBefore(CssBox child, CssBox? prevSibling)
        {
            // Per CSS2.1 8.3.1, floats (and absolutely/fixed-positioned boxes, which never reach this
            // call site - see the Position guard at the call site in CssLayoutEngine) never COLLAPSE
            // their own margin with anything (they're out-of-flow, so their margin never "adjoins"
            // another box's) - but the preceding sibling's own trailing margin still occupies real
            // physical space the float must be positioned after; only the MERGING (taking whichever
            // margin is larger/more-negative instead of summing both) is skipped, not the sibling's
            // margin itself. Acid2's own ".forehead" (margin-bottom: 4em) immediately followed by
            // ".nose" (float:left, margin: -2em ...) is exactly this: the correct gap between them is
            // forehead's 4em margin-bottom PLUS nose's own -2em margin-top (summed, net +2em), not
            // just nose's raw -2em with forehead's entire margin-bottom silently dropped - which
            // previously pulled ".nose" a full margin-bottom's worth too far up, overlapping ".eyes"
            // far more than the fixture intends and hiding the nose diamond behind it entirely.
            if (child.IsFloated)
            {
                var floatValue = child.ActualMarginTop + (prevSibling?.GetEffectiveBottomMargin() ?? 0);
                child.CollapsedBlockStartMargin = floatValue;
                return floatValue;
            }

            // An ancestor's own lookahead already folded the child into a shared chain of adjoining
            // first-in-flow-child margins and resolved the group's true, fully-collapsed value - use it
            // directly rather than resolving independently. The child's own isolated view (e.g. via the
            // escape formula below) could only ever "see" as far as its immediate parent, which is
            // exactly what caused a real bug: a 3+-level chain where the outermost box's position was
            // itself fixed by sibling-margin-collapse before a deeper descendant's larger margin was
            // known, silently adding on top instead of properly collapsing into one shared value.
            if (child.TryTakeGroupBlockStartMarginOverride(out var overrideValue))
            {
                child.CollapsedBlockStartMargin = overrideValue;
                return overrideValue;
            }

            // CSS2.1 §8.3.1: a set of adjoining margins collapses to the maximum of its positive
            // margins plus the most negative of its negative margins, computed over the WHOLE set at
            // once (see AdjoiningMarginSet). Acid2's ".forehead / .empty / .smile" run is exactly
            // such a mixed-sign set.
            var margins = new AdjoiningMarginSet();

            var anchor = FoldMarginsPrecedingChild(child, prevSibling, ref margins);

            child.FoldOwnAdjoiningBlockStartMargins(ref margins, PhysicalSide.Top);

            var groupValue = margins.CollapsedValue;

            child.CollapsedBlockStartMargin = groupValue;

            if (prevSibling == null)
            {
                return groupValue;
            }

            // Every preceding sibling back to the start of this frame's children is self-collapsing
            // (no real anchor found) - approximate the anchor as this frame's own content-top, same
            // as if the child were the frame's first child (a rare compound edge case).
            var anchorY = anchor != null
                ? anchor.StaticBottom + anchor.ActualBorderBottomWidth
                : child.ContainingBlock.ClientTop;

            // The call site unconditionally adds prevSibling.StaticBottom + its bottom border on top
            // of whatever this method returns - back that out so the final sum lands at the true,
            // fully-resolved anchorY + groupValue regardless of how partial prevSibling's own
            // (already-finalized, possibly stale) position turned out to be. StaticBottom on both
            // sides (anchor and back-out) so a relatively-positioned sibling's visual offset never
            // leaks into following flow (CSS 2.1 §9.4.3).
            return anchorY + groupValue - prevSibling.StaticBottom - prevSibling.ActualBorderBottomWidth;
        }

        /// <summary>
        /// Folds into <paramref name="margins"/> everything this frame placed before
        /// <paramref name="child"/> that adjoins it, and returns the box the child's position is
        /// ultimately measured from.
        /// </summary>
        /// <returns>
        /// The nearest non-self-collapsing predecessor — the real position anchor — or null when every
        /// preceding sibling collapses through.
        /// </returns>
        /// <remarks>
        /// This is the half of §8.3.1's set that is the frame's to see: it walks this frame's own child
        /// list backwards, which no box can do from inside itself.
        /// </remarks>
        private CssBox? FoldMarginsPrecedingChild(CssBox child, CssBox? prevSibling, ref AdjoiningMarginSet margins)
        {
            if (prevSibling is null) return null;

            // A self-collapsing previous sibling (and any run of self-collapsing siblings
            // immediately before it) contributes no height of its own, so every margin adjoining
            // through it (its own top+bottom plus, recursively, its in-flow descendants' - see
            // FoldSelfCollapsingMargins) joins the group, and the group keeps adjoining further
            // back rather than acting as a break in the chain (CSS2.1 8.3.1, self-collapsing
            // empty boxes). Walk back to find the nearest NON-self-collapsing predecessor - that one
            // (not prevSibling itself, when prevSibling is self-collapsing) is the real position
            // anchor, because a self-collapsing box's own Location only reflected a partial view of
            // the group's margin at the time IT was positioned (the child may be the one that finally
            // reveals the group's true, larger collapsed value). Bounded defensively (real documents
            // never have this many consecutive self-collapsing siblings) so any unexpected sibling-
            // chain quirk degrades to "stop walking back" instead of spinning forever.
            // A box whose own position was set by a forced break anchors what follows it even when
            // it is self-collapsing: the break is a positional constraint rather than a margin, so
            // walking back past it would resolve the child against an earlier sibling and undo the
            // break outright. An empty "<div class='page-break'>" marker is exactly that box.
            CssBox? anchor = null;

            if (prevSibling.IsMarginCollapseThrough() && !prevSibling.PlacedByForcedBreak)
            {
                prevSibling.FoldSelfCollapsingMargins(ref margins);
            }
            else
            {
                anchor = prevSibling;

                // Not just prevSibling's own bottom margin: §8.3.1 also puts its last in-flow child's in
                // this set whenever nothing of prevSibling's own separates the two, transitively down the
                // chain - see FoldOwnAdjoiningBlockEndMargins.
                prevSibling.FoldOwnAdjoiningBlockEndMargins(ref margins);
            }

            var walker = prevSibling;
            var walkBackSteps = 0;
            while (walker.IsMarginCollapseThrough() && !walker.PlacedByForcedBreak && walkBackSteps++ < 1000)
            {
                var earlierSibling = PreviousInFlowSibling(walker);
                if (earlierSibling == null || earlierSibling == walker) break;
                if (earlierSibling.IsMarginCollapseThrough() && !earlierSibling.PlacedByForcedBreak)
                {
                    earlierSibling.FoldSelfCollapsingMargins(ref margins);
                }
                else
                {
                    earlierSibling.FoldOwnAdjoiningBlockEndMargins(ref margins);
                }
                walker = earlierSibling;
                if (!walker.IsMarginCollapseThrough() || walker.PlacedByForcedBreak) anchor = walker;
            }

            return anchor;
        }

        /// <summary>
        /// Folds into <paramref name="margins"/> this box's own block-start margin (on
        /// <paramref name="side"/>) and every first-in-flow-child margin adjoining it — the half of
        /// §8.3.1's set that lives inside this box's own subtree.
        /// </summary>
        /// <param name="margins">The running adjoining-margin set to fold into.</param>
        /// <param name="side">
        /// The physical side to read as "block-start" for every box in the chain, fixed by the CALLER's
        /// own orchestration - not re-derived per box. <see cref="CollapsedMarginBefore"/> always passes
        /// <see cref="PhysicalSide.Top"/> (ordinary <c>horizontal-tb</c> block flow always collapses
        /// physical top/bottom margins between a box and its children, regardless of any individual
        /// child's own <see cref="WritingMode"/> - <c>margin-top</c> is a plain physical property, not a
        /// logical one). <see cref="LayoutVerticalBlockChildren"/> passes whichever physical side its own
        /// <see cref="WritingModeFrame.BlockStartIsRight"/> names, for the same reason: it is asking
        /// about ITS OWN stacking axis, not each stacked child's individually-resolved one.
        /// </param>
        /// <remarks>
        /// Generalized for issue #776 so the same method serves both orchestrations, rather than two
        /// parallel implementations. The chain stops descending (though the child's own margin on
        /// <paramref name="side"/> still folds in first) the instant a box's own children are stacked
        /// along a DIFFERENT axis than <paramref name="side"/> - checked by comparing adjacent boxes' own
        /// <see cref="WritingMode"/> values, since a box's children always share its own writing mode's
        /// block axis. A box whose writing mode differs from its parent's always establishes a new
        /// formatting context (CSS Writing Modes 4 §4.3's orthogonal flow root) and nothing may be
        /// folded past it, the same way <c>overflow != visible</c> already stops the chain. This closes a
        /// latent gap: before this, a descendant reached via this lookahead could have had its OWN
        /// first-in-flow child's margin folded in too using a physical side that made no sense for that
        /// descendant's own children (stacked along a different axis) - meaningless for an orthogonal
        /// (horizontal-vs-vertical) boundary, and for a mismatched <c>vertical-rl</c>-inside-<c>vertical-lr</c>
        /// (or vice versa) pairing, actively wrong (their block-start/end physical mappings are mirrored).
        /// </remarks>
        private void FoldOwnAdjoiningBlockStartMargins(ref AdjoiningMarginSet margins, PhysicalSide side)
        {
            // Only this box's own block-start margin joins its own position group - even when this box
            // is itself self-collapsing. Per CSS2.1 §8.3.1 a collapsed-through box's block-start border
            // edge sits where it would "if the element had a non-zero" opposite-edge border, i.e. its
            // own block-end margin positions only what FOLLOWS it (folded there via
            // FoldSelfCollapsingMargins in the following sibling's walk-back above), never the box
            // itself. (When there is no prevSibling at all, this is also the whole group: reaching that
            // case means the parent couldn't fold this box into its own lookahead - see the override in
            // CollapsedMarginBefore - so this box's block-start margin is genuinely isolated from
            // anything above it.)
            margins.Fold(PhysicalMargin(side));

            // Lookahead: does this box have a first-in-flow child whose own block-start margin is ALSO
            // adjoining (no border/padding/overflow of this box's own blocking it, no clearance on the
            // child) - and, transitively, that child's first-in-flow child, and so on? CSS2.1 8.3.1
            // requires the WHOLE such chain to resolve to one single collapsed value; resolving it
            // top-down without this lookahead would let each level "lock in" a value before a deeper
            // level's possibly larger margin is even known. Walk the chain now (all the CSS-value-derived
            // properties involved - margin/border/padding - are independent of position layout, so
            // reading them before these descendants are positioned is safe) and fold every member's own
            // block-start margin into the same running set - folding into the SET (rather than into the
            // final position-corrected return value, as an earlier version did) keeps a chain member's
            // small margin from displacing the group's already-larger collapsed value. THIS box (the
            // anchor, wherever the chain's resolution began) ends up with the group's full collapsed
            // value as the frame's return value. Every deeper chain member instead gets a 0 override:
            // since nothing separates them from their own immediate parent (that parent is either the
            // anchor itself or another 0 member), their position is already exactly right as soon as
            // it's computed relative to that parent's own (already-correct) content-box block-start edge
            // - giving them the full group value AGAIN would double/triple/... count it at each level.

            // This box's own margin (just folded above) is always legitimate on `side` regardless of its
            // own writing mode - that's an ordinary physical value the CALLER's axis cares about. But if
            // `side` isn't actually THIS box's own block-start (i.e. this box is itself already the far
            // side of a writing-mode boundary from the caller - e.g. CollapsedMarginBefore's always-Top
            // axis calling into a vertical-rl box), this box's own CHILDREN are stacked along a different
            // axis entirely and must not be examined at all - the per-iteration writing-mode check below
            // only catches a boundary crossed WHILE walking the chain, not one already crossed by `this`
            // being the chain's own starting point.
            if (LogicalPropertyResolver.BlockStart(WritingMode.Value) != side) return;

            var chainMembers = new List<CssBox>();
            var current = this;
            // Capped defensively (real documents never nest this deep) so a malformed/cyclic box tree
            // degrades to "stop extending the group" instead of hanging or overflowing the stack.
            //
            // A box that establishes an independent formatting context (a flex or grid container, a flex or grid item, an inline-block, a table cell...)
            // keeps its first child's margin inside it (CSS 2.1 §8.3.1 "margins of ... elements that establish new block formatting contexts do not collapse
            // with their in-flow children"; css-flexbox-1 §4): walking on into its children would fold that margin into the group that positions the box
            // itself, so the margin was applied twice - once moving the box, once inside it - while the box's height counted it once. (The document's root box is
            // not one: it is the bookkeeping box above <html>, and the margins of the page's first elements are meant to reach it.)
            while (chainMembers.Count < 1000 && current.OverflowKeepsFlow &&
                   !current.DerivedStyle.IsFlowRoot && (current.ParentBox is null || !DomUtils.EstablishesIndependentFormattingContext(current)) &&
                   current.PhysicalBorderWidth(side) < 0.1 && current.PhysicalPadding(side) < 0.1)
            {
                // A captioned table's grid decoration box (TableGridDecorationBox, issue #721) is a
                // synthetic Boxes[0] with a margin that is always 0 and no children of its own - without
                // this exclusion it would end the chain right there with a 0 fold, instead of reaching
                // the table's real first-in-flow child (its caption) and that caption's own block-start
                // margin.
                // An outside ::marker is Boxes[0] of its list item but is not in the item's flow (CSS 2.1 §12.5.1,
                // CSS Lists 3 §3.1: it sits beside the principal block box), so it must not stand in for the item's
                // first child: otherwise it ends the chain here and a paragraph's top margin never collapses
                // through the item (§8.3.1), leaving the marker a margin above its paragraph's first line.
                var firstInFlowChild = current.Boxes.FirstOrDefault(b => !b.IsExcludedFromFlow && b.DerivedStyle.ActualDisplay != Keywords.None && !b.IsTableGridDecorationBox && !IsOutsideMarker(b));
                if (firstInFlowChild == null || firstInFlowChild.Clear.Value != ClearMode.None || firstInFlowChild == current) break;

                // Only a block-level child's margin is adjoining (CSS 2.1 section 8.3.1): the first child of a box that holds inline content is an inline-level
                // box (text, an inline-block, a replaced element), whose margin sits inside its line and never collapses with the parent's. Folded in, an
                // inline-block's `margin-top: 19px` after a float moved the anonymous block that holds both 19px down, and the float with it.
                if (firstInFlowChild.IsInline) break;

                // The child's own margin on `side` always legitimately joins the group here - it's an
                // ordinary physical value on the CALLER's fixed axis, regardless of the child's own
                // writing mode. Only DESCENDING FURTHER (into the child's own subtree, where `side` would
                // stop corresponding to that subtree's own block axis) is conditional on the writing mode
                // matching, below - a box whose writing mode differs from current's establishes a new
                // formatting context (orthogonal flow root, or - within the vertical family - a mirrored
                // block-start/end mapping) and nothing may be folded past IT.
                margins.Fold(firstInFlowChild.PhysicalMargin(side));
                chainMembers.Add(firstInFlowChild);

                if (firstInFlowChild.HasDifferentWritingModeFromParent) break;

                current = firstInFlowChild;
            }

            foreach (var member in chainMembers)
            {
                member._groupBlockStartMarginOverride = 0;
            }
        }

        /// <summary>
        /// Takes the group value an ancestor's lookahead already resolved for this box, if it left one.
        /// </summary>
        /// <remarks>
        /// One-shot: the override is consumed, because it describes the chain resolved on the pass that
        /// set it and must not survive into a later one.
        /// </remarks>
        private bool TryTakeGroupBlockStartMarginOverride(out double value)
        {
            if (_groupBlockStartMarginOverride is not { } resolved)
            {
                value = 0;
                return false;
            }

            _groupBlockStartMarginOverride = null;
            value = resolved;
            return true;
        }

        /// <summary>
        /// A set of adjoining vertical margins being collapsed per CSS2.1 §8.3.1: the collapsed value
        /// of the whole set is the maximum of its positive margins plus the most negative of its
        /// negative margins, each defaulting to zero when absent. Kept as a running (max, min) pair
        /// rather than reduced pairwise because pairwise reduction
        /// loses information whenever signs mix across steps - e.g. collapsing {6.25em, -6em} first
        /// (0.25em) and then folding a 4em margin in gives 4em, but the true set value is still
        /// 0.25em because the 6.25em maximum keeps dominating the 4em.
        /// </summary>
        private struct AdjoiningMarginSet
        {
            private double _maxPositive;
            private double _minNegative;

            public void Fold(double margin)
            {
                _maxPositive = Math.Max(_maxPositive, margin);
                _minNegative = Math.Min(_minNegative, margin);
            }

            public readonly double CollapsedValue => _maxPositive + _minNegative;
        }

        /// <summary>
        /// This box's bottom-margin contribution when it precedes another box: its own bottom margin,
        /// unless it is a self-collapsing empty box (<see cref="IsMarginCollapseThrough"/>), in which
        /// case every margin adjoining through it first collapses into one pass-through value
        /// (CSS2.1 8.3.1) - see <see cref="FoldSelfCollapsingMargins"/>.
        /// </summary>
        internal double GetEffectiveBottomMargin()
        {
            var margins = new AdjoiningMarginSet();

            if (IsMarginCollapseThrough())
            {
                FoldSelfCollapsingMargins(ref margins);
            }
            else
            {
                FoldOwnAdjoiningBlockEndMargins(ref margins);
            }

            return margins.CollapsedValue;
        }

        /// <summary>
        /// Whether this box's own block-end margin collapses with its last in-flow child's, per CSS 2.1
        /// <see href="https://www.w3.org/TR/CSS21/box.html#collapsing-margins">§8.3.1</see>: "the bottom
        /// margin of an in-flow block box with a 'height' of 'auto' ... collapses with its last in-flow
        /// block-level child's bottom margin, if the box has no bottom padding or border".
        /// </summary>
        /// <remarks>
        /// The mirror of the conditions <see cref="FoldOwnAdjoiningBlockStartMargins"/>'s chain walks
        /// under, plus the one the two sides genuinely differ on: a non-<c>auto</c> <c>height</c> blocks
        /// collapsing at the block-<i>end</i> edge only (the box's own declared size is what separates its
        /// margin from its child's there), while the block-start edge is unaffected by it.
        /// <para>
        /// When this is false the child's block-end margin has nowhere to escape to, so it stays inside
        /// this box - which is what makes the same markup measure 23px with a <c>border-bottom</c> and
        /// 10px without one.
        /// </para>
        /// </remarks>
        /// <summary>
        /// Whether <paramref name="box"/> can be the last in-flow child a block-end margin collapses with:
        /// in flow, not <c>display: none</c>, and not a captioned table's synthetic grid decoration box
        /// (issue #721), which has no margin of its own and would end the chain in place of the table's
        /// real last child. The block-start walk selects its own chain members by the same three tests.
        /// </summary>
        private static bool IsBlockEndMarginChainMember(CssBox box) =>
            !box.IsExcludedFromFlow
            && !box.IsInline
            && box.DerivedStyle.ActualDisplay != Keywords.None
            && !box.IsTableGridDecorationBox;

        private bool CollapsesBlockEndMarginWithLastChild() =>
            HasAutoBlockEndHeight()
            && !DomUtils.EstablishesIndependentFormattingContext(this)
            && OverflowKeepsFlow
            && ActualPaddingBottom < 0.1
            && ActualBorderBottomWidth < 0.1
            && (MinHeight == Keywords.Auto
                || (CssValueParser.IsValidLength(MinHeight)
                    && CssValueParser.ParseLength(MinHeight, ContainingBlock.Size.Height, this) <= 0));

        /// <summary>
        /// Whether this box's <c>height</c> is <c>auto</c> for §8.3.1's block-end collapsing question.
        /// A percentage height against an indefinite (not-yet-height-calculated) containing block
        /// resolves to <c>auto</c> per CSS 2.1 §10.5, the same rule <c>ApplyHeight</c> and
        /// <see cref="IsMarginCollapseThrough"/> already apply - Acid2's
        /// <c>.empty { height: 10% }</c> is written to exercise exactly that.
        /// </summary>
        private bool HasAutoBlockEndHeight() =>
            Height == Keywords.Auto || (CssValueParser.DependsOnPercentage(Height) && !CssLayoutEngine.IsHeightDefinite(ContainingBlock));

        /// <summary>
        /// Folds into <paramref name="margins"/> this box's own block-end margin and every
        /// last-in-flow-child margin adjoining it - the block-end mirror of
        /// <see cref="FoldOwnAdjoiningBlockStartMargins"/>, and the reason a box's own bottom margin is
        /// not the whole of what it contributes to the gap before whatever follows it.
        /// </summary>
        /// <remarks>
        /// CSS 2.1 §8.3.1 puts a box's bottom margin and its last in-flow child's in one adjoining set
        /// whenever nothing of the box's own separates them (see
        /// <see cref="CollapsesBlockEndMarginWithLastChild"/>), transitively down the chain. Reading only
        /// <c>ActualMarginBottom</c> - as the sibling walk used to - loses every margin below the first
        /// level, so a wrapper whose own margin is zero contributed nothing at all and its child's margin
        /// was silently dropped: neither escaping into the gap after the wrapper, nor staying inside its
        /// height. That is what put Acid2's <c>&lt;ul&gt;</c> (its last face row) on top of
        /// <c>.parser</c> instead of below it.
        /// <para>
        /// Deliberately fold-only: unlike the block-start walk this leaves no per-member override behind,
        /// because a block-end margin positions only what FOLLOWS the chain, never any member of it - so
        /// there is no position for a member to double-count. The collapsed value belongs entirely to the
        /// caller's adjoining set.
        /// </para>
        /// </remarks>
        private void FoldOwnAdjoiningBlockEndMargins(ref AdjoiningMarginSet margins)
        {
            margins.Fold(ActualMarginBottom);

            // Same guard, and same reason, as the block-start walk's: this box's own margin is an ordinary
            // physical value on the caller's axis whatever its writing mode, but its CHILDREN are stacked
            // along its own block axis, so they may only be examined when that axis is the caller's.
            if (LogicalPropertyResolver.BlockEnd(WritingMode.Value) != PhysicalSide.Bottom) return;

            var current = this;

            // Capped defensively for the same reason the block-start walk is: a malformed or cyclic box
            // tree degrades to "stop extending the group" rather than hanging.
            for (var depth = 0; depth < 1000 && current.CollapsesBlockEndMarginWithLastChild(); depth++)
            {
                var lastInFlowChild = current.Boxes.LastOrDefault(IsBlockEndMarginChainMember);

                if (lastInFlowChild is null || lastInFlowChild == current) break;

                // A self-collapsing child puts its own top margin, and its whole subtree's, in this same
                // set (§8.3.1) - and FoldSelfCollapsingMargins has already descended, so the walk ends
                // here rather than continuing into a subtree it just covered.
                if (lastInFlowChild.IsMarginCollapseThrough())
                {
                    lastInFlowChild.FoldSelfCollapsingMargins(ref margins);
                    break;
                }

                margins.Fold(lastInFlowChild.ActualMarginBottom);

                if (lastInFlowChild.HasDifferentWritingModeFromParent) break;

                current = lastInFlowChild;
            }
        }

        /// <summary>
        /// Folds every margin adjoining through this self-collapsing box (<see
        /// cref="IsMarginCollapseThrough"/>) into the running collapse set: its own top and bottom
        /// margins plus, recursively, those of its in-flow children - which are all themselves
        /// self-collapsing by definition, so ALL of their margins are part of one adjoining set per
        /// CSS2.1 §8.3.1. A self-collapsing box's pass-through contribution is the collapse of this
        /// whole set, not just its own two margins - Acid2's ".empty" (margin: 6.25em) with a child
        /// whose margin-bottom is -6em passes 0.25em through, not 6.25em, and that difference is
        /// what puts the following ".smile"'s hypothetical position back above the ".nose" float so
        /// clear:both actually triggers.
        /// </summary>
        private void FoldSelfCollapsingMargins(ref AdjoiningMarginSet margins, int depth = 0)
        {
            // Capped defensively (real documents never nest this deep) so a malformed/cyclic box tree
            // degrades to "stop folding" instead of a stack overflow.
            if (depth > 500) return;

            margins.Fold(ActualMarginTop);
            margins.Fold(ActualMarginBottom);

            foreach (var childBox in Boxes)
            {
                if (childBox.IsOutOfFlow || childBox.DerivedStyle.ActualDisplay == Keywords.None) continue;
                childBox.FoldSelfCollapsingMargins(ref margins, depth + 1);
            }
        }

        /// <summary>
        /// Vertical-block-axis counterpart of <see cref="FoldSelfCollapsingMargins"/>: folds every
        /// margin adjoining through this self-collapsing box (<see cref="IsBlockAxisMarginCollapseThrough"/>)
        /// into the running set - its own margins on <paramref name="startSide"/>/<paramref name="endSide"/>
        /// plus, recursively, those of every in-flow descendant, all of which are themselves
        /// self-collapsing by definition, so every one of their margins is part of the same adjoining set
        /// per CSS2.1 §8.3.1 - not just the first-in-flow-child chain <see cref="FoldOwnAdjoiningBlockStartMargins"/>
        /// itself walks, which would miss a second (or later) self-collapsing sibling descendant.
        /// </summary>
        /// <param name="margins">The running adjoining-margin set to fold into.</param>
        /// <param name="startSide">
        /// The physical side to read as "block-start" for every box in the subtree - fixed by the
        /// CALLER's own stacking axis (<see cref="LayoutVerticalBlockChildren"/>'s <c>frame.BlockStartIsRight</c>),
        /// mirroring <see cref="FoldOwnAdjoiningBlockStartMargins"/>'s own <c>side</c> parameter design.
        /// </param>
        /// <param name="endSide">The physical side to read as "block-end", i.e. the opposite of <paramref name="startSide"/>.</param>
        /// <param name="depth">Recursion guard; do not pass explicitly.</param>
        /// <remarks>
        /// No writing-mode guard is needed here, unlike <see cref="FoldOwnAdjoiningBlockStartMargins"/>'s
        /// own chain walk: reaching this method at all already means the caller verified
        /// <see cref="IsBlockAxisMarginCollapseThrough"/>, which transitively requires every descendant in
        /// the subtree to share this box's own writing mode (an orthogonal descendant would have failed
        /// that check itself and stopped the whole subtree from being self-collapsing in the first place).
        /// </remarks>
        private void FoldSelfCollapsingBlockMargins(ref AdjoiningMarginSet margins, PhysicalSide startSide, PhysicalSide endSide, int depth = 0)
        {
            // Capped defensively (real documents never nest this deep) so a malformed/cyclic box tree
            // degrades to "stop folding" instead of a stack overflow.
            if (depth > 500) return;

            margins.Fold(PhysicalMargin(startSide));
            margins.Fold(PhysicalMargin(endSide));

            foreach (var childBox in Boxes)
            {
                if (childBox.IsOutOfFlow || childBox.DerivedStyle.ActualDisplay == Keywords.None) continue;
                childBox.FoldSelfCollapsingBlockMargins(ref margins, startSide, endSide, depth + 1);
            }
        }

        /// <summary>
        /// Whether this box's own top and bottom margins are adjoining to each other (CSS2.1 8.3.1): the
        /// box has no top/bottom border or padding, resolves to zero/auto height and min-height, doesn't
        /// establish a new block formatting context, is in-flow, and either has no in-flow children or
        /// all of its in-flow children are themselves margin-collapse-through. Such a box contributes no
        /// height of its own and its margins pass through to whatever adjoins it.
        /// </summary>
        private bool IsMarginCollapseThrough(int depth = 0)
        {
            // Capped defensively (real documents never nest this deep) so a malformed/cyclic box tree
            // degrades to "not self-collapsing" instead of a stack overflow.
            if (depth > 500) return false;
            if (DerivedStyle.ActualDisplay == Keywords.None) return false;
            if (IsOutOfFlow) return false;
            // A box whose writing mode differs from its own parent's is an orthogonal-flow root (CSS
            // Writing Modes 4 §4.3) and always establishes a new formatting context - it always has
            // "real" (non-collapsing) margins, the same reasoning as the Overflow != Visible check
            // below. Issue #776: without this, a vertical-rl/vertical-lr descendant reached via this
            // method's own recursive "all in-flow children collapse-through" check would have been
            // judged using physical top/bottom border/padding/height on a box whose own children are
            // actually stacked along its physical left/right block axis - meaningless.
            if (HasDifferentWritingModeFromParent) return false;
            if (HasClearance) return false;
            // A percentage height against an indefinite (not-yet-height-calculated) containing block
            // resolves to auto (CSS2.1 §10.5, the same rule ApplyHeight already applies) - Acid2's own
            // ".empty { margin: 6.25em; height: 10%; }" is written to exercise exactly this: its own
            // comment notes "computes to auto which makes it empty per 8.3.1:7 (own margins)".
            var heightIsAuto = Height == Keywords.Auto ||
                (CssValueParser.DependsOnPercentage(Height) && !CssLayoutEngine.IsHeightDefinite(ContainingBlock));
            if (!heightIsAuto) return false;
            if (!OverflowKeepsFlow) return false;
            // A multi-column container is a formatting context root too (css-multicol-1 §2), and its height covers its
            // floats (CSS 2.1 §10.6.7), so a container holding only a float is not empty: what follows it goes below.
            if (EstablishesMultiColumnContext || DerivedStyle.IsFlowRoot) return false;

            // Layout and paint containment make a box a formatting context root (css-contain-2 §3.2, §3.4), whose margins do not collapse through it; and a box
            // that size containment gives a height of its own (contain-intrinsic-height) is not empty.
            if (DomUtils.AppliesLayoutOrPaintContainment(this)
                || (AppliesSizeContainmentInAxis(widthAxis: false) && (ContainIntrinsicLength(widthAxis: false) ?? 0) > 0))
            {
                return false;
            }

            if (!(ActualPaddingTop < 0.1) || !(ActualPaddingBottom < 0.1)) return false;
            if (!(ActualBorderTopWidth < 0.1) || !(ActualBorderBottomWidth < 0.1)) return false;
            // A box with real text content (e.g. an anonymous text-node box) is not empty even when it
            // has zero nested CssBox children - it still has real line-box height from its own words.
            if (Words.Count > 0) return false;

            var minHeightZero = MinHeight == Keywords.Auto ||
                (CssValueParser.IsValidLength(MinHeight) &&
                 CssValueParser.ParseLength(MinHeight, ContainingBlock.Size.Height, this) <= 0);
            if (!minHeightZero) return false;

            // Any other root of a formatting context of its own (a table, a table cell, an inline-block, a flex or grid item) contains its
            // floats too, as the boxes above do, and a table that holds only a float is as tall as it. Last of the checks, since it walks the
            // box, and only when the document has floats at all.
            if (HtmlContainer is { HasFloatedBoxes: true } && ParentBox is not null && DomUtils.EstablishesIndependentFormattingContext(this)
                && !double.IsNegativeInfinity(DomUtils.LowestFloatBottomInOwnFormattingContext(this)))
            {
                return false;
            }

            // Every in-flow child must itself collapse through (an empty set trivially does); a loop, not a filtered list,
            // since this is asked of every box on every margin fold.
            foreach (var child in Boxes)
            {
                if (child.IsExcludedFromFlow || child.DerivedStyle.ActualDisplay == Keywords.None || child == this) continue;

                if (!child.IsMarginCollapseThrough(depth + 1)) return false;
            }

            return true;
        }

        /// <summary>
        /// Calculate the actual right of the box by the actual right of the child boxes if this box actual right is not set.
        /// </summary>
        /// <returns>the calculated actual right value</returns>
        internal double CalculateActualRight()
        {
            if (!(ActualRight > 90999)) return ActualRight;

            var maxRight = 0d;

            double additionalMarginRight;

            foreach (var box in Boxes)
            {
                additionalMarginRight = box.BoxSizing.Value switch
                {
                    BoxSizingMode.ContentBox => 0,
                    BoxSizingMode.BorderBox => box.ActualMarginRight,
                    _ => throw new HtmlRenderException("Unknown BoxSizing", HtmlRenderErrorType.Layout)
                };

                // RelativeOffsetX backed out for the same reason MarginBottomCollapse uses
                // StaticBottom: a relatively-positioned child's visual offset must not widen the
                // parent (CSS 2.1 §9.4.3).
                maxRight = Math.Max(maxRight, box.ActualRight - box.RelativeOffsetX + additionalMarginRight);
            }

            additionalMarginRight = BoxSizing.Value switch
            {
                BoxSizingMode.ContentBox => 0,
                BoxSizingMode.BorderBox => ActualMarginRight,
                _ => throw new HtmlRenderException("Unknown BoxSizing", HtmlRenderErrorType.Layout)
            };

            return maxRight + ActualPaddingRight + additionalMarginRight + ActualBorderRightWidth;

        }

        /// <summary>
        /// Gets the result of collapsing the vertical margins of the two boxes
        /// </summary>
        /// <returns>Resulting bottom margin</returns>
        internal double MarginBottomCollapse()
        {
            // A box holding nothing but a single out-of-flow float (see UnwrapSoleFloatChild/
            // FloatLineTop) contributes no visual content of its own - the float inside it is excluded
            // from flow, and the wrapper is otherwise empty - so it must not be picked as "the last
            // in-flow child" just because the wrapper box itself isn't directly IsExcludedFromFlow. Left
            // unguarded, a trailing float sibling of an atomic inline-level box's own anonymous wrapper
            // (an inline-table/inline-block) made THIS box's own auto-height collapse to the wrapper's
            // own near-zero height instead of the real content before it, so whatever followed THIS box
            // in the document started too early and visibly overlapped it.
            // Selected by the same test the chain walk uses (IsBlockEndMarginChainMember), so the box whose
            // margin is folded here and the box the walk would reach cannot disagree. A `display: none`
            // child used to qualify here but not there: with the blocked arm now folding this box's own
            // bottom margin into the parent's height, that disagreement made a hidden element's margin
            // real - a 40pt margin on a `display: none` last child grew a bordered parent from 23pt to
            // 51pt. If no rendered in-flow child exists, there is no child margin or bottom to include.
            var lastNonFloatingBox = Boxes.LastOrDefault(b => IsBlockEndMarginChainMember(b)
                && !(b.HtmlTag is null && b.Boxes.Count == 1 && b.Boxes[0].IsExcludedFromFlow))
                ?? Boxes.LastOrDefault(IsBlockEndMarginChainMember);

            if (lastNonFloatingBox is null)
                return ActualBottom;

            // Two separate questions, which the single condition that used to stand here conflated - and
            // conflating them is how a last in-flow child's block-end margin came to be dropped on the
            // floor entirely, neither escaping into the gap after this box nor staying inside its height:
            //
            //   (a) DOES this box's own block-end margin collapse with its last in-flow child's? That is
            //       CSS 2.1 §8.3.1's question alone - auto height, no bottom padding or border, no new
            //       block formatting context (see CollapsesBlockEndMarginWithLastChild) - and has nothing
            //       to do with where this box sits among its own siblings. When the answer is NO the
            //       child's margin has nowhere to escape to and stays INSIDE this box, which is what
            //       makes the same markup 23px tall with a `border-bottom` and 10px without one.
            //   (b) When it DOES collapse, where does the collapsed value go? Not into this box's own
            //       ActualBottom. The value belongs to the gap AFTER this box, and everything that needs
            //       it reads it by walking this same chain from the outside
            //       (FoldOwnAdjoiningBlockEndMargins, via the sibling walk in FoldMarginsPrecedingChild
            //       or via an ancestor's own chain). Baking it into ActualBottom instead - which this
            //       method used to do for a box that happened to be its own parent's last child - both
            //       inflates this box's painted height and, for any box with a following sibling, gets
            //       counted a second time by that sibling's own fold. The old "is this box its parent's
            //       last child" gate existed precisely to suppress that double-count; with the value no
            //       longer baked in anywhere, the gate has nothing left to guard and is gone.
            //
            // lastNonFloatingBox.StaticBottom (not ActualBottom) throughout: a relatively-positioned last
            // child's visual offset must not grow this box's own content-driven height (CSS 2.1 §9.4.3) -
            // Acid2's ".smile div { position: relative; bottom: -1em }" otherwise inflates ".smile" by
            // 1em and pushes ".chin" that much too far down.
            var containedChildMargin = 0d;

            if (!CollapsesBlockEndMarginWithLastChild())
            {
                // A non-auto height is the one blocking reason that does not hand the child's margin to
                // this box's height: the declared height IS the height, and content - the margin
                // included - overflows it rather than growing it. Not for a table cell, whose height is
                // only a minimum (CSS 2.1 §17.5.3): it grows to hold its content, margins included.
                containedChildMargin = HasAutoBlockEndHeight() || DerivedStyle.ActualDisplay == Keywords.TableCell
                    ? lastNonFloatingBox.GetEffectiveBottomMargin()
                    : 0;
            }

            return Math.Max(ActualBottom,
                lastNonFloatingBox.StaticBottom + containedChildMargin + ActualPaddingBottom + ActualBorderBottomWidth);
        }

        /// <summary>
        /// The document Y to attribute this box's named-page registration to: the top of the
        /// pagination slot its page starts on. After a named-page forced break the box itself sits
        /// its preserved margin-top below the slot top (css-break-3 §5.2 - margins after a forced
        /// break are kept), and the document's first box sits below the content origin by its own
        /// margins - but per css-page-3 the PAGE the box starts on carries its name, so the geometry
        /// table's slot-start attribution (<c>PageRuleResolver.ActiveNameAtSlotStart</c>) must see
        /// the registration at the slot top itself. Outside real pagination (no page band, or the
        /// <c>double.MaxValue</c> measurement sentinel) the raw location is used unchanged.
        /// </summary>
        private double NamedPageRegistrationY()
        {
            var container = HtmlContainer!;
            return container.HasRealPageGrid
                ? container.PageTopOf(container.SlotStartingAt(Location.Y))
                : Location.Y;
        }

        /// <summary>
        /// Deeply offsets the top of the box and its contents
        /// </summary>
        /// <param name="amount"></param>
        internal void OffsetTop(double amount) => OffsetTop(amount, translationRoot: this);

        /// <remarks>
        /// <paramref name="translationRoot"/> is the box the caller originally asked to move — fixed for
        /// the whole recursive walk, not re-derived per frame — so that a descendant's containing block
        /// (<see cref="DomUtils.GetNearestPositionedAncestor"/>) can be asked "is this inside the subtree
        /// being moved at all", not merely "is this inside the box recursing into it right now". See
        /// <see href="https://github.com/jhaygood86/PeachPDF/issues/437">#437</see>: an out-of-flow
        /// descendant whose containing block sits outside <paramref name="translationRoot"/> was
        /// positioned against something that is not moving, so translating it here would double-move it
        /// relative to where CSS 2.1 §10.1 actually places it. A <c>position:relative</c> mover's own
        /// genuinely-contained absolutely-positioned descendants are unaffected — their containing block is
        /// inside the subtree being moved, so the walk still reaches them.
        /// </remarks>
        private void OffsetTop(double amount, CssBox translationRoot)
        {
            // A relocation that reaches back into a fragmentainer an earlier pass already froze has to
            // un-freeze it, or the frozen copy keeps painting this box where it no longer is. Asked of this
            // box's own geometry rather than of Location alone, because an inline box's rectangles and words
            // move while its Location stays at a line-local value.
            NotifyGeometryChanged(OwnGeometryTop(), amount);

            List<CssLineBox> lines = [];
            foreach (var line in RectangleKeys)
                lines.Add(line);

            foreach (var line in lines)
            {
                var r = Rectangles[line];
                Rectangles[line] = new Rect(r.X, r.Y + amount, r.Width, r.Height);
            }

            foreach (var word in Words)
            {
                word.Top += amount;
            }

            OffsetOwnLineBoxesTop(amount);

            // Keep this box's own registered string-set/named-page tracking in sync with a reposition
            // that happens after this box's own PerformLayoutImp already returned (e.g. a later ancestor's
            // layout engine re-banding this box, like CssLayoutEngineColumns's Phase 2) - the one-time
            // absolute correction in PerformLayoutImp can't see this, since it already ran and returned.
            foreach (var namedString in NamedStrings.Values)
            {
                namedString.Y += amount;
            }

            if (RegisteredNamedPageElement is not null)
            {
                // Routed through the container so the per-page geometry table can invalidate every
                // slot either the old or new position could have influenced.
                HtmlContainer!.MoveNamedPageElement(RegisteredNamedPageElement, RegisteredNamedPageElement.Y + amount);
            }

            foreach (var b in Boxes)
            {
                if (b.EscapesTranslationOf(translationRoot)) continue;

                b.OffsetTop(amount, translationRoot);
            }

            Location = Location with { Y = Location.Y + amount };
            OnTranslated(0, amount);
        }

        /// <summary>
        /// Moves the recorded position of the line boxes this box owns by <paramref name="amount"/>, for a
        /// mover that has moved their words.
        /// </summary>
        /// <remarks>
        /// <see cref="CssLineBox.FlowTop"/> and <see cref="CssLineBox.BaselineY"/> are numbers a closed line
        /// records about where it ended up, not views onto its words, so they have to move with them. The
        /// fragment emitter asks <c>FlowTop</c> which fragmentainer a line whose ink rises above it is in,
        /// and <c>CssBoxMarker</c> sits an outside marker on <c>BaselineY</c>. <see cref="OffsetTop(double)"/>
        /// calls this for every box it moves; a mover that moves a box's children but not the box itself (a
        /// table cell's vertical alignment) calls it for the box.
        /// </remarks>
        /// <param name="amount">the distance, positive downwards</param>
        internal void OffsetOwnLineBoxesTop(double amount)
        {
            foreach (var line in LineBoxes)
            {
                if (line.FlowTop is { } flowTop) line.FlowTop = flowTop + amount;
                if (line.BaselineY is { } baselineY) line.BaselineY = baselineY + amount;

                // An atomic inline's item is held only by the column, not by the box's Words, so a translation has to reach it here
                // (its box is a child, which the walk moves).
                foreach (var word in line.Words)
                {
                    if (word is CssRectAtomicInline) word.Top += amount;
                }
            }
        }

        /// <summary>
        /// Whether this box's containing block lies outside <paramref name="translationRoot"/>, so a
        /// subtree translation rooted there must not move it. See the remarks on the private
        /// <see cref="OffsetTop(double, CssBox)"/> overload for why.
        /// </summary>
        internal bool EscapesTranslationOf(CssBox translationRoot) =>
            Position.Value is PositionMode.Absolute or PositionMode.Fixed
            && !DomUtils.IsSelfOrDescendantOf(DomUtils.GetNearestPositionedAncestor(this), translationRoot);

        /// <summary>
        /// Called once a subtree translation (<see cref="OffsetTop(double)"/>/<see cref="OffsetLeft(double)"/>)
        /// has finished moving this box by <paramref name="dx"/>/<paramref name="dy"/>, after
        /// <see cref="CssBox.Location"/> has already been updated. A no-op here; overridden by a
        /// box that holds geometry the ordinary <see cref="Boxes"/>/<see cref="Rectangles"/>/<see cref="Words"/>
        /// walk cannot reach, such as <see cref="CssProxyBox"/>'s frozen source-subtree snapshot.
        /// </summary>
        protected virtual void OnTranslated(double dx, double dy) { }

        /// <summary>
        /// Acts on a break decision discovered against this box, and reports whether it was taken by
        /// re-laying the box out — in which case the caller must stop, because everything it has
        /// measured so far describes a position the box is about to leave.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The single place the §4.3 corrections — <c>break-inside: avoid</c>,
        /// monolithic content (<see href="https://www.w3.org/TR/css-break-3/#monolithic">§2</see>, <see href="https://www.w3.org/TR/css-break-3/#possible-breaks">§4.1</see>),
        /// <c>orphans</c>/<c>widows</c>, and the keep-with-next pull they share — turn a stated
        /// decision into geometry, so that how a break is <i>taken</i> is decided once rather than per
        /// mover.
        /// </para>
        /// <para>
        /// Re-laying the box out is what makes the decision honest: a box that had already begun
        /// flowing text across the boundary cannot simply be shifted, because its later lines were laid
        /// out against the next band's top and the shift carries that gap into the box as interior
        /// blank space. Where the box cannot be laid out again — see <see cref="CanBeLaidOutAgain"/> —
        /// the move degrades to the translation this used to always do.
        /// </para>
        /// </remarks>
        private bool TakeEarlyBreak(EarlyBreak decision)
        {
            // A box only reaches its epilogue on the pass that *completes* it, which for a box spanning
            // several fragmentainers is later than the pass that placed it - so this decision can relocate
            // content out of a fragmentainer already frozen. Un-freeze it here rather than at the (three
            // different) places the move is finally carried out.
            HtmlContainer?.InvalidateEmittedFragmentsFor(
                decision.Subject,
                Math.Min(decision.Top, Math.Min(decision.BeforeBox.Location.Y, decision.Subject.Location.Y)));

            if (decision.BeforeBox == this && CanBeLaidOutAgain(decision))
            {
                _earlyBreakRetryTop = decision.Top;
                _earlyBreakTaken = true;
                return true;
            }

            // An avoid that fits no fragmentainer is still relaxed by moving the box, but by laying it out again there rather than
            // translating what was laid out here: a translated box keeps its unbroken extent, so the lines it carries past the foot of
            // its new page are clipped instead of continuing on the next one (css-break-3 §4.4). Laid out again, it fragments from its
            // new top like any box, and its own avoid is spent (_avoidRelaxed) so the pass that completes it does not move it again.
            if (decision.BeforeBox == this && decision.Reason is EarlyBreakReason.AvoidBreakInside && decision.KeepWithNextRun.Count == 0
                && PlacesItselfAsBlockBox && HtmlContainer is { IsFragmenting: true })
            {
                _avoidRelaxed = true;
                _earlyBreakRetryTop = decision.Top;
                _earlyBreakTaken = true;
                return true;
            }

            // The break falls before an earlier sibling, so this box cannot carry it out: only the
            // parent's child loop can re-run something placed before the box it is currently laying
            // out. Hand it over, and stop - what follows would measure a position about to change.
            // Whether the boxes a restart would re-run can survive it is the parent's question, not
            // this one's: only the child loop knows which indices it is about to replay.
            //
            // The loop to hand it to is the one that owns the box the break falls before, which is this
            // box's own parent for a plain sibling run and an ancestor's parent where §3.1 propagation
            // moved the decision onto a container this box begins. Handing it to the immediate parent
            // regardless would name a box that parent's Boxes does not contain, and the restart would be
            // refused and degrade to translating the wrong box.
            if (decision.BeforeBox != this
                && decision.BeforeBox.ParentBox is { _canRestartChildLoop: true } owner
                && HtmlContainer is { IsFragmenting: true })
            {
                owner._requestedChildRestart = decision;
                _earlyBreakTaken = true;
                return true;
            }

            TranslateForEarlyBreak(decision);
            _earlyBreakTaken = true;
            return false;
        }

        /// <summary>
        /// Whether this box can take <paramref name="decision"/> by being laid out again at its new
        /// position, rather than by being translated to it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Three things have to hold. The box must <see cref="PlacesItselfAsBlockBox">place itself</see>,
        /// since the target is delivered through <c>PlaceAndSizeBlockChild</c> and any other box would simply
        /// ignore it and never move at all. It must not already have taken a break on this pass
        /// (<see cref="_earlyBreakTaken"/>). And breaking must be live: inside the flex, grid, table and
        /// multi-column engines a box's coordinates are provisional — a flex item is laid out at the
        /// container's content origin purely to be measured, and is translated into place afterwards —
        /// so re-flowing it there would change the very measurement the engine is in the middle of
        /// taking. That is the #166 boundary the rest of the break machinery already has, and inside it
        /// the translation remains exactly what it was.
        /// </para>
        /// <para>
        /// The box must also actually <i>fit</i> where it is going. An <c>avoid</c> that cannot be
        /// satisfied is relaxed by moving the box anyway, so that as much of it as possible lands on
        /// one page (§5.3) — which is a sound thing to do to a box being <i>translated</i> and a
        /// runaway when the box is laid out again: it still does not fit, so it fragments from its new
        /// top, that fragmentation opens another fragmentainer pass, and the pass re-asks the same
        /// question. Verified to walk a box down 100,000 pages before the driver's own cap stopped it.
        /// Relaxation therefore keeps the translation, which is exactly what it did before.
        /// </para>
        /// </remarks>
        private bool CanBeLaidOutAgain(EarlyBreak decision) =>
            PlacesItselfAsBlockBox
            && HtmlContainer is { IsFragmenting: true } container
            && FitsInFragmentainer(BlockConstraint.AtSlot(container, this, decision.Slot));

        /// <summary>
        /// Deeply offsets the left of the box and its contents
        /// </summary>
        /// <param name="amount"></param>
        internal void OffsetLeft(double amount) => OffsetLeft(amount, translationRoot: this);

        /// <remarks>
        /// See the remarks on the private <see cref="OffsetTop(double, CssBox)"/> overload — the same
        /// containing-block-aware skip applies to the horizontal axis for the same reason (#437).
        /// </remarks>
        private void OffsetLeft(double amount, CssBox translationRoot)
        {
            ShiftOwnLineGeometryLeft(amount);

            foreach (var b in Boxes)
            {
                if (b.EscapesTranslationOf(translationRoot)) continue;

                b.OffsetLeft(amount, translationRoot);
            }

            Location = Location with { X = Location.X + amount };
            OnTranslated(amount, 0);
        }

        /// <summary>
        /// Like <see cref="OffsetLeft(double)"/>, but leaves this box's own <see cref="Location"/> in
        /// place - only its content (line rectangles, words, and descendants) shifts.
        /// </summary>
        /// <remarks>
        /// For an out-of-flow box under <c>vertical-rl</c>, <see cref="CssLayoutEngine.ShrinkAutoWidthTo"/>
        /// (issue #798) needs this: such a box's content is laid out against a placeholder block-start
        /// anchor before its true content extent is known, but its <c>Location.X</c> is separately pinned
        /// to a CSS <c>left</c> offset that must never move. Once the real content extent settles, the
        /// content - not <c>Location</c> - is what has to move to reconcile the two.
        /// </remarks>
        internal void OffsetContentLeft(double amount)
        {
            ShiftOwnLineGeometryLeft(amount);

            foreach (var b in Boxes)
            {
                if (b.EscapesTranslationOf(this)) continue;

                b.OffsetLeft(amount, this);
            }

            OnTranslated(amount, 0);
        }

        /// <summary>
        /// The <see cref="Rectangles"/>/<see cref="Words"/> half of <see cref="OffsetLeft(double)"/> and
        /// <see cref="OffsetContentLeft"/> - the part both share, since they differ only in whether
        /// <see cref="Location"/> itself moves.
        /// </summary>
        private void ShiftOwnLineGeometryLeft(double amount)
        {
            List<CssLineBox> lines = [];
            foreach (var line in RectangleKeys)
                lines.Add(line);

            foreach (var line in lines)
            {
                var r = Rectangles[line];
                Rectangles[line] = new Rect(r.X + amount, r.Y, r.Width, r.Height);
            }

            foreach (var word in Words)
            {
                word.Left += amount;
            }

            // An atomic inline's item lives on the column alone (see OffsetOwnLineBoxesTop).
            foreach (var line in LineBoxes)
            {
                foreach (var word in line.Words)
                {
                    if (word is CssRectAtomicInline) word.Left += amount;
                }
            }
        }

        /// <summary>
        /// Resets the <see cref="Rectangles"/> array
        /// </summary>
        internal void RectanglesReset()
        {
            // Discarding the rectangles is how a re-layout of this box begins, so anything already emitted
            // from them describes geometry that is about to be replaced.
            if (_rectangles is null) return;

            if (_rectangles.Count > 0) NotifyGeometryChanged(OwnGeometryTop(), 0);

            _rectangles.Clear();
        }

        /// <summary>
        /// Un-freezes any fragmentainer already emitted for this box, because its geometry from
        /// <paramref name="fromY"/> down is about to change by <paramref name="amount"/>.
        /// </summary>
        /// <remarks>
        /// The emitter ignores this for a box it has not frozen anywhere, which is what keeps ordinary
        /// forward layout - where every box is placed for the first time - from re-emitting anything.
        /// </remarks>
        private void NotifyGeometryChanged(double fromY, double amount)
        {
            // Unconditional, unlike the emitted-fragment call below: that one may skip a box no frozen
            // fragmentainer holds, but an "emitted nothing here" observation exists precisely for boxes
            // that hold no fragment in the slot being filled.
            DiscardEmittedNothing();

            NotifyEmittedFragmentsChanged(fromY, amount);
        }

        private void NotifyEmittedFragmentsChanged(double fromY, double amount) =>
            HtmlContainer?.InvalidateEmittedFragmentsFor(this, Math.Min(fromY, fromY + amount));

        /// <summary>
        /// The topmost document Y this box's own geometry occupies. Its per-line rectangles and words where
        /// it has them, since an inline box's own <see cref="CssBox.Location"/> stays at a
        /// line-local value layout never updates.
        /// </summary>
        internal double OwnGeometryTop()
        {
            if (RectangleCount == 0 && Words.Count == 0) return Location.Y;

            var top = double.MaxValue;

            foreach (var rect in RectangleValues) top = Math.Min(top, rect.Top);

            // A word awaiting the next fragmentainer is deliberately not parked at a coordinate (see
            // CssRect.AwaitsTheNextFragmentainer), so its Top is whatever it held before - 0 for a word that
            // was never placed. Counting it dragged this box's top to the document's, and the emitter then
            // re-opened every fragmentainer from the first one on, for each such box: cost cubic in pages.
            var placedWord = false;
            foreach (var word in Words)
            {
                if (word.AwaitsTheNextFragmentainer) continue;
                placedWord = true;
                top = Math.Min(top, word.Top);
            }

            // Nothing placed at all (every word still awaits): no better answer than the one every word gave.
            if (!placedWord && RectangleCount == 0)
            {
                foreach (var word in Words) top = Math.Min(top, word.Top);
            }

            return top;
        }

        /// <summary>
        /// The inline-axis mirror of <see cref="OwnGeometryTop"/>: this box's own leftmost rendered edge.
        /// Returns <see cref="double.NaN"/> when the box has produced no geometry at all, which the caller
        /// must treat as "cannot say" rather than as a position - an inline box's own
        /// <see cref="Location"/> stays at a bogus line-local value layout never updates, so there is no
        /// sensible fallback the way there is for the block axis.
        /// </summary>
        internal double OwnGeometryLeft()
        {
            if (RectangleCount == 0 && Words.Count == 0) return double.NaN;

            var left = double.MaxValue;

            foreach (var rect in RectangleValues) left = Math.Min(left, rect.Left);
            foreach (var word in Words) left = Math.Min(left, word.Left);

            return left;
        }

        private void OnBlockAxisRelocated(double fromY, double toY)
        {
            // A multi-column container moved onto another page (a §4.3 mover relocating it whole) leaves behind
            // the columns it recorded where it used to be: they would be emitted there, and the box drawn again
            // on the page it moved to. Only when the columns sit in one slot: a container spanning several keeps what it
            // recorded, since the boxes' live geometry holds only the last fill.
            if (HtmlContainer is { HasRealPageGrid: true } container
                && container.HoldsCapturedInstances(this)
                && container.RecordedInOneSlotOnly(this)
                && container.PageIndexOf(fromY) != container.PageIndexOf(toY))
            {
                container.ClearCapturedInstances(this);
            }

            // Resuming into the next fragmentainer moves where the rest of this box starts; what it already
            // placed in the earlier one stays exactly where it was, so that fragmentainer is not superseded.
            if (_resumingIntoTheNextFragmentainer)
            {
                DiscardEmittedNothing();
                return;
            }

            NotifyGeometryChanged(Math.Min(fromY, toY), 0);
        }







        /// <summary>
        /// ToString override.
        /// </summary>
        /// <returns></returns>
        public override string ToString()
        {
            var tag = HtmlTag != null ? $"<{HtmlTag.Name}#{Id}>" : $"anon#{Id}";

            if (HtmlTag?.Attributes?.ContainsKey("class") ?? false)
            {
                tag = $"{tag}, Class: {HtmlTag.Attributes["class"]}";
            }

            if (HtmlTag?.Attributes?.ContainsKey("id") ?? false)
            {
                tag = $"{tag}, Id: {HtmlTag.Attributes["id"]}";
            }

            if (HtmlTag?.Attributes?.ContainsKey("src") ?? false)
            {
                tag = $"{tag}, Src: {HtmlTag.Attributes["src"]}";
            }

            if (Text is not null)
            {
                tag = $"{tag} Text: {Text}";
            }

            if (IsBlock)
            {
                return $"{(ParentBox == null ? "Root: " : string.Empty)}{tag} Block {FontSize}, Children:{Boxes.Count}";
            }
            else if (DerivedStyle.ActualDisplay == Keywords.None)
            {
                return $"{(ParentBox == null ? "Root: " : string.Empty)}{tag} None";
            }
            else
            {
                return $"{(ParentBox == null ? "Root: " : string.Empty)}{tag} {DerivedStyle.ActualDisplay}: {Text}";
            }
        }

        #endregion
    }
}
