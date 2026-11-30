using PeachDrawing.Text.Shaping;
using PeachDrawing.Text.Unicode;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Numerics;
using PeachPDF;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// The cascaded (<see cref="ComputedStyle"/>) and calculated-from-cascade (<see cref="DerivedStyle"/>)
    /// halves of what used to be <c>CssBoxProperties</c>. Every property below keeps the exact name/type
    /// it always had, so the ~40 other files that read <c>box.PaintColor</c>/<c>box.ActualFont</c>/etc. need no
    /// changes - only the storage moved. See <see cref="ComputedStyle"/> and <see cref="DerivedStyle"/> for
    /// what's cascaded vs. calculated, and why <see cref="SmallCapsFontScale"/>/<c>UsedPageName</c>/
    /// <c>SubgridContext</c> below are neither (a plain constant and two non-cascaded, layout-only fields
    /// respectively).
    /// <para>
    /// Every setter below follows the same two-level copy-on-write pattern: clone the small "area" record
    /// (<c>ComputedStyleAreas.cs</c>) the property lives in only if the property's own value actually
    /// changed, then swap that area onto <see cref="ComputedStyle"/> only if the area instance actually
    /// changed. A true no-op write (setting the value it already has) allocates nothing at either level.
    /// </para>
    /// </summary>
    internal partial class CssBox
    {
        private ComputedStyle _computedStyle = ComputedStyle.Default;

        /// <summary>The CSS properties cascaded onto this box. See <see cref="Dom.ComputedStyle"/>.</summary>
        internal ComputedStyle ComputedStyle => _computedStyle;

        /// <summary>
        /// Puts every property back to its initial value by re-pointing at the shared
        /// <see cref="Dom.ComputedStyle.Default"/>, which <i>is</i> the all-initial state.
        /// </summary>
        /// <remarks>
        /// The cascade's defaulting step (CSS Cascade 4 §2.1) otherwise re-parses the whole
        /// initial-value table one property at a time for any box that has already been touched. Every
        /// area is copy-on-write, so sharing the singleton is safe and the first later write forks it —
        /// the same thing a never-touched box already does.
        /// </remarks>
        internal void ResetComputedStyleToInitial() => _computedStyle = ComputedStyle.Default;

        /// <summary>Takes <paramref name="style"/> as this box's whole computed style: it is immutable, so boxes can hold the same instance.</summary>
        internal void AdoptComputedStyle(ComputedStyle style) => _computedStyle = style;

        // The dictionary this box made for itself and may change in place; any other (inherited, adopted with a style, assigned) is another box's to read only.
        private Dictionary<string, string>? _ownedCustomProperties;

        /// <summary>
        /// The custom properties of this box as a dictionary it may change: its own when it made one, else a copy of what it holds (inherited custom properties are the
        /// parent's dictionary, shared by every box under it that declares none). Call it only to write.
        /// </summary>
        /// <summary>
        /// Takes the set of custom properties this box has as one that is shared with every box that has the same (see <c>HtmlContainerInt.InternCustomProperties</c>): from here on it
        /// is no box's to change, and a write copies it.
        /// </summary>
        internal void ShareCustomProperties()
        {
            if (_computedStyle.CustomProperties is not { Count: > 0 } own || HtmlContainer is not { } container)
                return;

            _ownedCustomProperties = null;
            var shared = container.InternCustomProperties(own);
            if (!ReferenceEquals(shared, own))
                CustomProperties = shared;
        }

        internal Dictionary<string, string> CustomPropertiesForWrite()
        {
            var current = _computedStyle.CustomProperties;
            if (current is not null && ReferenceEquals(current, _ownedCustomProperties))
                return current;

            var copy = current is null ? [] : new Dictionary<string, string>(current);
            CustomProperties = copy;
            _ownedCustomProperties = copy;
            return copy;
        }

        /// <summary>
        /// Adopts <paramref name="source"/>'s entire Border and Background style areas by reference -
        /// safe because each area is copy-on-write (see <see cref="InheritStyle"/>'s own remarks). Used
        /// to give a table's grid-only decoration box (<see cref="CssLayoutEngineTable"/>,
        /// <see cref="TableGridDecorationBox"/>) the same border/background CSS 2.1 §17.4 says paints
        /// around the row grid rather than the table+caption assembly - issue #721. A whole-area copy
        /// rather than a property-by-property one so it also carries <c>box-shadow</c>/
        /// <c>background-size</c>, which <see cref="InheritStyle"/>'s own enumerated copy (used for an
        /// unrelated purpose - see its remarks) deliberately does not.
        /// </summary>
        internal void AdoptBorderAndBackgroundFrom(CssBox source)
        {
            _computedStyle = _computedStyle.AdoptArea(_computedStyle.Border, source._computedStyle.Border, static (s, a) => s with { Border = a });
            _computedStyle = _computedStyle.AdoptArea(_computedStyle.Background, source._computedStyle.Background, static (s, a) => s with { Background = a });
        }

        private DerivedStyle _derivedStyle;

        /// <summary>Values calculated from <see cref="ComputedStyle"/> for this box. See <see cref="Dom.DerivedStyle"/>.</summary>
        internal DerivedStyle DerivedStyle => _derivedStyle;

        /// <summary>
        /// Forgets everything calculated from the style (fonts, resolved lengths, paint colours) and the text measured with it, so the next layout
        /// works it all out again. For a box whose style was changed in place by something other than the cascade that built it (a running animation).
        /// </summary>
        internal void ResetDerivedStyle()
        {
            _derivedStyle = new DerivedStyle(this);
            _wordsSizeMeasured = false;
        }

        /// <summary>
        /// Size ratio applied to an originally-lowercase run when synthesizing
        /// <c>font-variant: small-caps</c> (see <see cref="DerivedStyle.ActualSmallCapsFont"/>,
        /// <see cref="CssRect.FontSizeScale"/>). Not derived from any real OpenType metric (PeachPDF has no
        /// shaping engine to measure a font's actual <c>smcp</c> cap-height) - a representative
        /// approximation, tuned by eye.
        /// </summary>
        public const double SmallCapsFontScale = 0.72;

        #region Custom properties

        /// <summary>
        /// Specified (not var()-resolved) values of this box's CSS custom properties (--foo), keyed by
        /// their case-sensitive name. Null when no custom property has been declared or inherited.
        /// </summary>
        public Dictionary<string, string>? CustomProperties
        {
            get => _computedStyle.CustomProperties;
            set => _computedStyle = _computedStyle.SetPropertyValue(_computedStyle.CustomProperties, value, static (s, v) => s with { CustomProperties = v });
        }

        #endregion

        #region Border widths, styles, colors, radii

        #endregion

        #region Transform, opacity, clip-path, aspect-ratio, box-shadow

        #endregion

        #region Counters, page, pdf-tag-type

        /// <summary>
        /// The <em>used</em> value of the CSS <c>page</c> property for this box (CSS Paged Media
        /// Level 3 §3): this box's own <see cref="PageName"/> unless it is empty/<c>auto</c>, in which
        /// case the parent box's used value (the root's <c>auto</c> resolves to <see cref="string.Empty"/>).
        /// Unlike <see cref="PageName"/> this propagates down the box tree, so a later sibling of a
        /// named-page element correctly reverts to its ancestors' used page rather than inheriting the
        /// named page in document flow order. Computed top-down in <c>CssBox.PerformLayoutImp</c>
        /// and recomputed every layout pass - not a cascaded property, so it is intentionally absent
        /// from <see cref="InheritStyle"/>.
        /// </summary>
        internal string UsedPageName { get; set; } = string.Empty;

        #endregion

        #region Margin, padding

        #endregion

        #region Break, box-decoration-break, orphans/widows

        // css-break-3 §6.2, honored at both the page breaks of a block box and the line-box breaks of an
        // inline one. Read by Html/Core/Paint/BoxDecorationGeometry, which owns the whole decision and
        // resolves it against the per-rectangle geometry the fragment tree carries
        // (Html/Core/Fragments/SliceGeometry) - deliberately not against BoxFragment's
        // IsFirstFragment/IsLastFragment, whose span includes descendants. Layout also reserves room for
        // cloned decorations, so a cloned border at a break pushes content rather than overlapping it.

        // Enforced in CssBox.PerformLayoutImp, for plain (non-multi-column) block flow only: a box whose
        // lines would straddle a page boundary with too few before/after it is pushed whole to the next
        // page. That is coarser than the spec, which pulls only the minimum lines across the break, and
        // it is skipped for a box taller than one page (pushing it whole would just recreate the same
        // violation). Inert inside multicol, whose whole-child fragmentation never splits a child in the
        // first place, so it cannot strand a line.

        #endregion

        #region Box position and size

        #endregion

        #region Background

        #endregion

        #region PaintColor, content, display, direction, float, clear, position

        /// <summary>True for a positioned element: <c>position</c> of relative, absolute, fixed, or sticky.</summary>
        public bool IsPositioned => DerivedStyle.IsPositioned;

        /// <summary>True when <c>position: running(&lt;custom-ident&gt;)</c> (css-gcpm-3) - the box is
        /// removed from normal flow entirely and never placed at its original position. Kept separate
        /// from <see cref="IsOutOfFlow"/>, which drives the absolute/fixed placement machinery a running
        /// box must never enter.</summary>
        public bool IsRunningPositioned => Position.Value == PositionMode.Running;

        /// <summary>
        /// The <c>&lt;custom-ident&gt;</c> argument of <c>position: running(&lt;custom-ident&gt;)</c>
        /// (css-gcpm-3), or null when <see cref="IsRunningPositioned"/> is false. A PeachPDF-internal
        /// companion to <see cref="Position"/> with no <c>css-properties.json</c> propertyPath of its
        /// own - see <c>DisplayPositioningArea</c> in <c>ComputedStyleAreas.cs</c>.
        /// </summary>
        public string? RunningElementName
        {
            get => _computedStyle.DisplayPositioning.RunningElementName;
            set
            {
                var area = _computedStyle.DisplayPositioning;
                var newArea = area.SetPropertyValueShared(HtmlContainer?.StyleTransitions, area.RunningElementName, value, static (a, v) => a with { RunningElementName = v });
                _computedStyle = _computedStyle.AdoptAreaShared(HtmlContainer?.StyleTransitions, area, newArea, static (s, a) => s with { DisplayPositioning = a });
            }
        }

        #endregion

        #region Line-height, vertical-align, text-*

        /// <summary>
        /// The <c>left</c>/<c>right</c> half of css-text-decor-4 §2.5's compound
        /// <c>text-underline-position</c> grammar (issue #1146) - a PeachPDF-internal companion to
        /// <see cref="TextUnderlinePosition"/> with no <c>css-properties.json</c> propertyPath of its
        /// own, set together with it by that same property's <c>customSetter</c>
        /// (<see cref="TextUnderlinePositionGrammar"/>). Meaningful only under a true vertical writing
        /// mode - see <c>FragmentPainter.Decorations.cs</c>'s <c>ResolveUnderlineCross</c>; inert under
        /// <c>horizontal-tb</c>.
        /// </summary>
        public CssProperty<TextUnderlineSide> TextUnderlineSide
        {
            get => _computedStyle.Text.TextUnderlineSide;
            set
            {
                var area = _computedStyle.Text;
                var newArea = area.SetPropertyValueShared(HtmlContainer?.StyleTransitions, area.TextUnderlineSide, value, static (a, v) => a with { TextUnderlineSide = v });
                _computedStyle = _computedStyle.AdoptAreaShared(HtmlContainer?.StyleTransitions, area, newArea, static (s, a) => s with { Text = a });
            }
        }

        /// <summary>Gets the line height. Recomputed fresh every call, not cached.</summary>
        public double ActualLineHeight => DerivedStyle.ActualLineHeight;

        /// <summary>Gets the text indentation of an indented line (see <see cref="ActualTextIndentHanging"/>/
        /// <see cref="ActualTextIndentEachLine"/> for which lines that is).</summary>
        public double ActualTextIndent => DerivedStyle.ActualTextIndent;

        /// <summary>Whether <c>text-indent</c>'s <c>hanging</c> keyword was specified - inverts which
        /// lines <see cref="ActualTextIndent"/> applies to (CSS Text 3 §3).</summary>
        public bool ActualTextIndentHanging => DerivedStyle.ActualTextIndentHanging;

        /// <summary>Whether <c>text-indent</c>'s <c>each-line</c> keyword was specified - also applies
        /// <see cref="ActualTextIndent"/> to the line after every forced break, not just the block's own
        /// first line (CSS Text 3 §3).</summary>
        public bool ActualTextIndentEachLine => DerivedStyle.ActualTextIndentEachLine;

        /// <summary>Gets the actual width of whitespace between words.</summary>
        public double ActualWordSpacing => DerivedStyle.ActualWordSpacing;

        /// <summary>Gets the actual extra space added between each pair of adjacent characters.</summary>
        public double ActualLetterSpacing => DerivedStyle.ActualLetterSpacing;

        /// <summary>Measures the width of whitespace between words (set <see cref="ActualWordSpacing"/>).</summary>
        protected void MeasureWordSpacing(Canvas g) => DerivedStyle.MeasureWordSpacing(g);

        /// <summary>Measures the extra space added between each pair of adjacent characters (set <see cref="ActualLetterSpacing"/>).</summary>
        protected void MeasureLetterSpacing() => DerivedStyle.MeasureLetterSpacing();

        /// <summary>Resolves <c>tab-size</c> - see <see cref="Dom.DerivedStyle.ResolvedTabSize"/>.</summary>
        internal (bool IsNumber, double Value) ResolvedTabSize => DerivedStyle.ResolvedTabSize;

        #endregion

        #region Font

        /// <summary>
        /// The full, unresolved <c>font-family</c> list as authored (e.g. <c>"Latin", "Symbols", serif</c>),
        /// as opposed to <see cref="FontFamily"/> which the cascade already collapses to the first family
        /// that exists. Retained so per-codepoint font matching can walk the whole stack. Inherited alongside <see cref="FontFamily"/>.
        /// </summary>
        public string? FontFamilyList
        {
            get => _computedStyle.Font.FontFamilyList;
            set
            {
                var area = _computedStyle.Font;
                var newArea = area.SetPropertyValueShared(HtmlContainer?.StyleTransitions, area.FontFamilyList, value, static (a, v) => a with { FontFamilyList = v });
                _computedStyle = _computedStyle.AdoptAreaShared(HtmlContainer?.StyleTransitions, area, newArea, static (s, a) => s with { Font = a });
            }
        }

        #endregion

        #region Overflow, list-style

        /// <summary>
        /// The used <c>overflow</c> of the box, read off both axes (css-overflow-3 §3.2): <c>visible</c>
        /// beside a scroll container computes to <c>auto</c> and <c>clip</c> to <c>hidden</c>, so any
        /// axis that is hidden, scroll or auto makes the whole box that. A box whose axes are only
        /// <c>visible</c> or <c>clip</c> is <see cref="Overflow.Visible"/> here: <c>clip</c> establishes
        /// no scroll container, no formatting context and no monolith, which is what every reader of
        /// this value asks. Whether the box still clips is <see cref="ClipsWithoutScrolling"/>.
        /// </summary>
        internal CssProperty<Css.Overflow> Overflow
        {
            get
            {
                var x = OverflowX.Value;
                var y = OverflowY.Value;

                if (x is Css.Overflow.Visible or Css.Overflow.Clip && y is Css.Overflow.Visible or Css.Overflow.Clip)
                {
                    return UsedOverflowVisible;
                }

                if (x is Css.Overflow.Hidden or Css.Overflow.Clip || y is Css.Overflow.Hidden or Css.Overflow.Clip)
                {
                    return UsedOverflowHidden;
                }

                return x is Css.Overflow.Scroll || y is Css.Overflow.Scroll ? UsedOverflowScroll : UsedOverflowAuto;
            }
        }

        // The four answers, built once: this is asked of every box by most of the layout and paint predicates, and a new immutable
        // record per read was the largest allocation under the fragment emitter's clip computation.
        private static readonly CssProperty<Css.Overflow> UsedOverflowVisible = CssProperty<Css.Overflow>.FromValue(Keywords.Visible, Css.Overflow.Visible);
        private static readonly CssProperty<Css.Overflow> UsedOverflowHidden = CssProperty<Css.Overflow>.FromValue(Keywords.Hidden, Css.Overflow.Hidden);
        private static readonly CssProperty<Css.Overflow> UsedOverflowScroll = CssProperty<Css.Overflow>.FromValue(Keywords.Scroll, Css.Overflow.Scroll);
        private static readonly CssProperty<Css.Overflow> UsedOverflowAuto = CssProperty<Css.Overflow>.FromValue(Keywords.Auto, Css.Overflow.Auto);

        /// <summary>
        /// Whether either axis is <c>clip</c> while <see cref="Overflow"/> stays <c>visible</c>: the box
        /// clips its content to the overflow clip edge without becoming a scroll container. Paint containment does too: css-contain-2 §3.4 has it change a
        /// <c>visible</c> axis to <c>clip</c> at used-value time and leave every other value alone.
        /// </summary>
        internal bool ClipsWithoutScrolling =>
            Overflow.Value == Css.Overflow.Visible
            && (OverflowX.Value == Css.Overflow.Clip || OverflowY.Value == Css.Overflow.Clip || DomUtils.AppliesPaintContainment(this));

        /// <summary>
        /// Whether the box clips its horizontal axis. Only a box that clips without scrolling can leave an
        /// axis open: a <c>visible</c> axis beside a <c>hidden</c>, <c>scroll</c> or <c>auto</c> one is
        /// <c>auto</c> (css-overflow-3 §3.2), so a scroll container clips both.
        /// </summary>
        internal bool ClipsOverflowHorizontally => !ClipsWithoutScrolling || OverflowX.Value == Css.Overflow.Clip || DomUtils.AppliesPaintContainment(this);

        /// <summary>Whether the box clips its vertical axis; see <see cref="ClipsOverflowHorizontally"/>.</summary>
        internal bool ClipsOverflowVertically => !ClipsWithoutScrolling || OverflowY.Value == Css.Overflow.Clip || DomUtils.AppliesPaintContainment(this);

        #endregion

        #region Z-index

        #endregion

        #region Flex container/item

        #endregion

        #region Grid container/item

        /// <summary>Transient parent→child conduit set by <see cref="CssLayoutEngineGrid"/> immediately before
        /// it lays out a <c>subgrid</c> grid item, so the child adopts the parent's spanned tracks (CSS Grid
        /// Level 2 §9). Layout-only - not a cascaded property, cleared by the parent after the child lays out.</summary>
        internal GridSubgridContext? SubgridContext { get => _rare is null ? default(GridSubgridContext?) : _rare.SubgridContext; set { if (_rare is null) { if (EqualityComparer<GridSubgridContext?>.Default.Equals(value, default(GridSubgridContext?))) return; _rare = new BoxRareState(); } _rare.SubgridContext = value; } }

        #endregion

        #region Multi-column

        /// <summary>
        /// Whether this box establishes a CSS multi-column formatting context, per spec: <c>column-width</c>
        /// is not <c>auto</c>, or <c>column-count</c> is not <c>auto</c>.
        /// </summary>
        public bool EstablishesMultiColumnContext => DerivedStyle.EstablishesMultiColumnContext;

        #endregion

        #region Actual* forwarding (calculated from ComputedStyle - see DerivedStyle)

        public double ActualBorderTopWidth => DerivedStyle.ActualBorderTopWidth;
        public double ActualBorderRightWidth => DerivedStyle.ActualBorderRightWidth;
        public double ActualBorderBottomWidth => DerivedStyle.ActualBorderBottomWidth;
        public double ActualBorderLeftWidth => DerivedStyle.ActualBorderLeftWidth;

        internal double NaturalBorderTopWidth => DerivedStyle.NaturalBorderTopWidth;
        internal double NaturalBorderRightWidth => DerivedStyle.NaturalBorderRightWidth;
        internal double NaturalBorderBottomWidth => DerivedStyle.NaturalBorderBottomWidth;
        internal double NaturalBorderLeftWidth => DerivedStyle.NaturalBorderLeftWidth;

        /// <summary>Gets the actual column-rule width (the line drawn between columns in a multi-column container).</summary>
        public double ActualColumnRuleWidth => DerivedStyle.ActualColumnRuleWidth;

        public PaintColor ActualBorderTopColor => DerivedStyle.ActualBorderTopColor;
        public PaintColor ActualBorderRightColor => DerivedStyle.ActualBorderRightColor;
        public PaintColor ActualBorderBottomColor => DerivedStyle.ActualBorderBottomColor;
        public PaintColor ActualBorderLeftColor => DerivedStyle.ActualBorderLeftColor;

        /// <summary>Gets the actual column-rule color (the line drawn between columns in a multi-column container).</summary>
        public PaintColor ActualColumnRuleColor => DerivedStyle.ActualColumnRuleColor;

        public double ActualOutlineWidth => DerivedStyle.ActualOutlineWidth;
        public PaintColor ActualOutlineColor => DerivedStyle.ActualOutlineColor;
        public double ActualOutlineOffset => DerivedStyle.ActualOutlineOffset;

        public double ActualBorderTopLeftRadiusX => DerivedStyle.ActualBorderTopLeftRadiusX;
        public double ActualBorderTopLeftRadiusY => DerivedStyle.ActualBorderTopLeftRadiusY;
        public double ActualBorderTopRightRadiusX => DerivedStyle.ActualBorderTopRightRadiusX;
        public double ActualBorderTopRightRadiusY => DerivedStyle.ActualBorderTopRightRadiusY;
        public double ActualBorderBottomRightRadiusX => DerivedStyle.ActualBorderBottomRightRadiusX;
        public double ActualBorderBottomRightRadiusY => DerivedStyle.ActualBorderBottomRightRadiusY;
        public double ActualBorderBottomLeftRadiusX => DerivedStyle.ActualBorderBottomLeftRadiusX;
        public double ActualBorderBottomLeftRadiusY => DerivedStyle.ActualBorderBottomLeftRadiusY;

        /// <summary>
        /// Computes overlap-reduced radii for the given rendering rectangle, per
        /// <see href="https://www.w3.org/TR/css-backgrounds-3/#corner-overlap">CSS Backgrounds and
        /// Borders Module Level 3 §4</see>. Use this for a border-box rectangle (the border itself,
        /// <c>background-clip: border-box</c>); for a padding-edge or content-edge rectangle, use
        /// <see cref="ComputeInnerRadii"/> instead so the radius is also reduced per §5.5.
        /// </summary>
        internal BorderRadii ComputeRadii(Rect rect) => DerivedStyle.ComputeRadii(rect);

        /// <summary>
        /// Computes overlap-reduced radii for a padding-edge or content-edge rectangle, first reducing
        /// the box's own (border-box) radius by <paramref name="insetLeft"/>/<paramref name="insetTop"/>/
        /// <paramref name="insetRight"/>/<paramref name="insetBottom"/> per
        /// <see href="https://www.w3.org/TR/css-backgrounds-3/#corner-clipping">CSS Backgrounds and
        /// Borders Module Level 3 §5.5</see> - border widths alone for the padding edge, border widths
        /// plus padding for the content edge.
        /// </summary>
        internal BorderRadii ComputeInnerRadii(Rect borderBoxRect, Rect innerRect,
            double insetLeft, double insetTop, double insetRight, double insetBottom) =>
            DerivedStyle.ComputeInnerRadii(borderBoxRect, innerRect, insetLeft, insetTop, insetRight, insetBottom);

        /// <summary>Gets a value indicating if at least one of the corners of the box is rounded.</summary>
        public bool IsRounded => DerivedStyle.IsRounded;

        public double ActualPaddingTop => DerivedStyle.ActualPaddingTop;
        public double ActualPaddingRight => DerivedStyle.ActualPaddingRight;
        public double ActualPaddingBottom => DerivedStyle.ActualPaddingBottom;
        public double ActualPaddingLeft => DerivedStyle.ActualPaddingLeft;

        /// <summary>Gets the actual horizontal border spacing for tables.</summary>
        public double ActualBorderSpacingHorizontal => DerivedStyle.ActualBorderSpacingHorizontal;

        /// <summary>Gets the actual vertical border spacing for tables.</summary>
        public double ActualBorderSpacingVertical => DerivedStyle.ActualBorderSpacingVertical;

        /// <summary>
        /// Lazily computes the combined 2D transform matrix for the <c>transform</c>/<c>transform-origin</c>
        /// properties, resolved against this box's own border-box size.
        /// </summary>
        public Matrix3x2 ActualTransformMatrix => DerivedStyle.ActualTransformMatrix;

        /// <summary>True when this box has a non-identity CSS transform to apply at paint time.</summary>
        public bool IsTransformed => DerivedStyle.IsTransformed;

        /// <summary>True when the computed <c>transform</c> is not <c>none</c> on a transformable box (see <see cref="DerivedStyle.IsTransformable"/>), even if its matrix is the identity.</summary>
        public bool HasTransform => DerivedStyle.HasTransform;

        /// <summary>The box-local 4x4 the transform was projected from, or null without a <c>transform</c> or on a box that is not transformable.</summary>
        public System.Numerics.Matrix4x4? ActualTransform4 => DerivedStyle.ActualTransform4;

        /// <summary>The <c>perspective</c> distance this box gives its children (layout units); 0 for <c>none</c> or on a box that is not transformable.</summary>
        public double ActualPerspective => DerivedStyle.ActualPerspective;

        /// <summary>The <c>perspective-origin</c> relative to this box's border box (layout units).</summary>
        public (double X, double Y) ActualPerspectiveOrigin => DerivedStyle.ActualPerspectiveOrigin;

        /// <summary>True for <c>backface-visibility: hidden</c> on a transformable box.</summary>
        public bool IsBackfaceHidden => DerivedStyle.IsBackfaceHidden;

        /// <summary>True when the computed <c>transform-style</c> is <c>preserve-3d</c> on a transformable box (see <c>DomUtils.EstablishesPreserve3d</c> for the used value).</summary>
        public bool IsPreserve3dRequested => DerivedStyle.IsPreserve3dRequested;

        /// <summary>Lazily computes the used value of the <c>opacity</c> property, clamped to [0, 1].</summary>
        public double ActualOpacity => DerivedStyle.ActualOpacity;

        /// <summary>True when this box's <c>opacity</c> is fully opaque.</summary>
        public bool IsOpaque => DerivedStyle.IsOpaque;

        /// <summary>Lazily parses the used value of the <c>filter</c> property into its ordered function list.</summary>
        public IReadOnlyList<FilterGrammar.FilterFunction> ActualFilterFunctions => DerivedStyle.ActualFilterFunctions;

        /// <summary>Lazily parses the used value of the <c>backdrop-filter</c> property into its ordered function list.</summary>
        public IReadOnlyList<FilterGrammar.FilterFunction> ActualBackdropFilterFunctions => DerivedStyle.ActualBackdropFilterFunctions;

        /// <summary>The used value of <c>mix-blend-mode</c>.</summary>
        public BlendMode ActualMixBlendMode => DerivedStyle.ActualMixBlendMode;

        /// <summary>Whether the used <c>color-scheme</c> is dark: the scheme of <c>light-dark()</c> and the system colours read for this box.</summary>
        internal bool UsesDarkColorScheme => DerivedStyle.UsesDarkColorScheme;

        /// <summary>As <see cref="UsesDarkColorScheme"/>, read from the style as it is now, for a cascade still in progress.</summary>
        internal bool UsesDarkColorSchemeNow => DerivedStyle.ComputeUsesDarkColorScheme();

        /// <summary>Gets the actual color for the text.</summary>
        public PaintColor ActualColor => DerivedStyle.ActualColor;

        /// <summary>Gets the width of the stroke around the text (<c>-webkit-text-stroke-width</c>), 0 for none.</summary>
        public double ActualTextStrokeWidth => DerivedStyle.ActualTextStrokeWidth;

        /// <summary>Gets the colour of the stroke around the text (<c>-webkit-text-stroke-color</c>).</summary>
        public PaintColor ActualTextFillColor => DerivedStyle.ActualTextFillColor;
        public PaintColor ActualTextStrokeColor => DerivedStyle.ActualTextStrokeColor;

        /// <summary>Gets the colour of the emphasis marks (<c>text-emphasis-color</c>).</summary>
        public PaintColor ActualTextEmphasisColor => DerivedStyle.ActualTextEmphasisColor;

        /// <summary>Gets the actual background color of the box.</summary>
        public PaintColor ActualBackgroundColor => DerivedStyle.ActualBackgroundColor;

        /// <summary>
        /// Gets the resolved <c>font-palette</c> selection for this box's used font (CSS Fonts 4), or null
        /// for the default palette.
        /// </summary>
        public FontPalette? ActualFontPalette => DerivedStyle.ActualFontPalette;

        /// <summary>Gets the font that should be actually used to paint the text of the box.</summary>
        public Font ActualFont => DerivedStyle.ActualFont;

        /// <summary>
        /// Resolves a font with this box's own family/style/weight/stretch/oblique - the same identity
        /// <see cref="ActualFont"/> uses - at an explicit point size instead of the box's own cascaded
        /// <c>font-size</c>. For a caller that computes its own target size out-of-band.
        /// </summary>
        internal Font GetActualFontAtSize(double fontSize) => DerivedStyle.GetActualFontAtSize(fontSize);

        /// <summary>Gets the resolved GSUB ligature features (CSS <c>font-variant-ligatures</c>) for this box's text.</summary>
        public LigatureSet ActualFontVariantLigatures => DerivedStyle.ActualFontVariantLigatures;

        /// <summary>Gets the resolved CSS <c>font-kerning</c> value - false only for <c>none</c>.</summary>
        public bool ActualFontKerning => DerivedStyle.ActualFontKerning;

        /// <summary>
        /// Gets the resolved CSS <c>font-variant-caps</c> feature - <see cref="CapsMode.None"/>
        /// when the value is <c>normal</c>, when it's a keyword the resolved font lacks full GSUB
        /// support for, or when <see cref="AddWord"/> is instead synthesizing the effect.
        /// </summary>
        public CapsMode ActualFontVariantCaps => DerivedStyle.ActualFontVariantCaps;

        /// <summary>The <c>font-variant-position</c> keyword this box asks for, before capability
        /// gating - see <see cref="DerivedStyle.RequestedFontVariantPosition"/>.</summary>
        public SubSuperMode RequestedFontVariantPosition => DerivedStyle.RequestedFontVariantPosition;

        /// <summary>The position feature real GSUB substitution will handle, or
        /// <see cref="SubSuperMode.None"/> when it has to be synthesized instead - see
        /// <see cref="DerivedStyle.ActualFontVariantPosition"/>.</summary>
        public SubSuperMode ActualFontVariantPosition => DerivedStyle.ActualFontVariantPosition;

        /// <summary>Gets the resolved explicit OpenType feature tags (CSS <c>font-feature-settings</c>) for this box's text.</summary>
        public IReadOnlyList<(string Tag, int Value)> ActualFontFeatureSettings => DerivedStyle.ActualFontFeatureSettings;

        /// <summary>Gets the resolved OpenType feature tags (CSS <c>font-variant-alternates</c>, resolved
        /// against the document's <c>@font-feature-values</c> registry) for this box's text.</summary>
        public IReadOnlyList<(string Tag, int Value)> ActualFontVariantAlternates => DerivedStyle.ActualFontVariantAlternates;

        /// <summary>
        /// Gets the single combined GSUB feature request (ligatures + caps + numeric + east-asian +
        /// explicit <c>font-feature-settings</c> tags) for this box's text - the one value actually
        /// threaded into every measure/paint call.
        /// </summary>
        public ShapeSettings ActualTextShapingFeatures => DerivedStyle.ActualTextShapingFeatures;

        /// <summary>
        /// <see cref="ActualTextShapingFeatures"/>, overridden with <paramref name="word"/>'s own
        /// <see cref="CssRectWord.ScriptTag"/>/<see cref="CssRectWord.EffectiveJoiningForms"/>/
        /// <see cref="CssRectWord.EffectiveUseCategories"/>/<see cref="CssRectWord.EffectiveKhmerCategories"/>
        /// when it carries any of them -
        /// <see cref="ActualTextShapingFeatures"/> is a box-level (not per-word) cached value, but
        /// script tag/joining forms/USE/Khmer categories are resolved per word (see <see cref="CssBox.CharScripts"/>/
        /// <see cref="CssBox.JoiningForms"/>/<see cref="CssBox.UseCategories"/>/<see cref="CssBox.KhmerCategories"/>),
        /// so every measure/paint
        /// call site that shapes one specific word's own text needs this instead of the plain box-level
        /// property. A no-op (returns the unmodified box-level value) for the overwhelming common case
        /// of a word with none of the four - only evaluates <see cref="ActualTextShapingFeatures"/>
        /// once either way, so this costs nothing beyond the existing cached-property read. When the
        /// word also carries joining forms, this also copies
        /// its own <see cref="CssRectWord.DisplayOrderReversed"/> into <see cref="ShapeSettings.ReverseForDisplay"/>
        /// - see that property's remarks for why an Arabic-family joining word needs shaping told to
        /// reverse its own output instead of being handed already-reversed text the way every other RTL
        /// word is. Always false at measurement time (bidi placement, which is what sets
        /// <see cref="CssRectWord.DisplayOrderReversed"/>, hasn't run yet), which is correct - a shaped
        /// run's total advance is order-independent, so measurement never needs the reversal.
        /// </summary>
        internal ShapeSettings ResolveWordShapingFeatures(CssRect word)
        {
            var features = ActualTextShapingFeatures;
            if (word is not CssRectWord
                {
                    ScriptTag: var scriptTag,
                    EffectiveJoiningForms: var joiningForms,
                    EffectiveUseCategories: var useCategories,
                    EffectiveKhmerCategories: var khmerCategories,
                } rectWord
                || (scriptTag is null && joiningForms is null && useCategories is null && khmerCategories is null))
            {
                return features;
            }

            // At most one of JoiningForms/UseCategories/KhmerCategories is ever forwarded, in that
            // precedence order - mirroring Paragraph.ShapePiece's own if/else-if discipline exactly.
            // CssBox.AppendWordsFromText has no dedicated script-boundary word split (see its own
            // remarks - e.g. Katakana directly followed by Latin stays one CssRectWord), so a word that
            // glues a USE-shaped script directly against Khmer with no separating boundary can resolve
            // BOTH EffectiveUseCategories and EffectiveKhmerCategories non-null on the very same word.
            // Forwarding both into one ShapeSettings would run ApplyUseShaping then ApplyKhmerShaping
            // back-to-back over the same glyph list - and ApplyUseShaping's own conjunct-formation stage
            // can shrink glyphs.Count before ApplyKhmerShaping ever runs, silently misaligning its own
            // (position-keyed, not ClusterStart-keyed) category snapshot against the wrong glyphs.
            return features with
            {
                ScriptTag = scriptTag,
                JoiningForms = joiningForms,
                UseCategories = joiningForms is null ? useCategories : null,
                KhmerCategories = joiningForms is null && useCategories is null ? khmerCategories : null,
                ReverseForDisplay = joiningForms is not null && rectWord.DisplayOrderReversed,
            };
        }

        /// <summary>
        /// This box's own <see cref="FontWeight"/>, resolved to a concrete CSS Fonts numeric weight (1-1000).
        /// </summary>
        internal double ActualNumericWeight => DerivedStyle.ActualNumericWeight;

        /// <summary>
        /// This box's own <see cref="TextAlignAll"/>, with <c>match-parent</c> fully resolved (css-text-3
        /// §6.2). See <see cref="DerivedStyle.ActualTextAlignAll"/>.
        /// </summary>
        internal HorizontalAlignment ActualTextAlignAll => DerivedStyle.ActualTextAlignAll;

        /// <summary>
        /// This box's own <see cref="TextAlignLast"/>, with <c>match-parent</c> fully resolved (css-text-3
        /// §6.3). See <see cref="DerivedStyle.ActualTextAlignLast"/>.
        /// </summary>
        internal TextAlignLast ActualTextAlignLast => DerivedStyle.ActualTextAlignLast;

        /// <summary>
        /// This box's own <see cref="FontStretch"/> keyword or percentage, resolved to the percentage of the
        /// normal width it stands for (50 to 200 for the keywords).
        /// </summary>
        internal double ActualStretch => DerivedStyle.ActualStretch;

        /// <summary>
        /// This box's own <see cref="PaintFontStyle"/>, resolved to a faux-italic skew factor when it's the CSS
        /// Fonts Level 4 <c>oblique &lt;angle&gt;</c> form - null otherwise.
        /// </summary>
        internal double? ActualObliqueSkewSinus => DerivedStyle.ActualObliqueSkewSinus;

        /// <summary>
        /// A cached font derived from <see cref="ActualFont"/> at a reduced size, used to synthesize
        /// <c>font-variant: small-caps</c>.
        /// </summary>
        public Font ActualSmallCapsFont => DerivedStyle.ActualSmallCapsFont;

        /// <summary>The scaled face a synthesized <c>font-variant-position</c> sub/superscript is drawn
        /// with - see <see cref="DerivedStyle.ActualSubSuperscriptFont"/>.</summary>
        public Font ActualSubSuperscriptFont => DerivedStyle.ActualSubSuperscriptFont;

        /// <summary>The face scale and signed baseline shift for a synthesized <c>font-variant-position</c>
        /// sub/superscript, or null when none is needed - see
        /// <see cref="DerivedStyle.SubSuperscriptSynthesis"/>.</summary>
        public (double SizeScale, double BaselineShift)? SubSuperscriptSynthesis => DerivedStyle.SubSuperscriptSynthesis;

        /// <summary>
        /// The font this box uses for <paramref name="codepoint"/> specifically. See
        /// <see cref="DerivedStyle.ActualFontForCodepoint"/>.
        /// </summary>
        public Font ActualFontForCodepoint(System.Text.Rune codepoint, double sizeScale = 1.0, EmojiPresentation presentation = EmojiPresentation.NoPreference) =>
            DerivedStyle.ActualFontForCodepoint(codepoint, sizeScale, presentation);

        /// <summary>
        /// The font the collapsible space between words is measured and drawn in: <see cref="ActualFont"/>,
        /// unless a family in the stack carries an explicit <c>unicode-range</c> - then U+0020 is resolved like
        /// any other character, so a face whose range excludes it does not supply the gap.
        /// </summary>
        public Font ActualSpaceFont
        {
            get
            {
                if (HtmlContainer is { } container)
                {
                    foreach (var name in container.FamilyNamesOf(FontFamilyList ?? FontFamily ?? string.Empty))
                    {
                        if (container.RenderContext.FamilyHasExplicitUnicodeRanges(name))
                            return ActualFontForCodepoint(new System.Text.Rune(' '));
                    }
                }

                return ActualFont;
            }
        }

        /// <summary>This box's <c>font-variant-emoji</c> keyword - see <see cref="DerivedStyle.ActualFontVariantEmoji"/>.</summary>
        public FontVariantEmojiMode ActualFontVariantEmoji => DerivedStyle.ActualFontVariantEmoji;

        /// <summary>
        /// Gets the size of 1em in the specified units, per spec: an element's own computed font-size, not
        /// the font's line-spacing metric.
        /// </summary>
        public double GetEmHeight() => DerivedStyle.GetEmHeight();

        /// <summary>Gets the height of the root font in the specified units.</summary>
        public double GetRemHeight() => DerivedStyle.GetRemHeight();

        #endregion

        #region Non-cascaded helpers

        /// <summary>Ensures that the specified length is converted to pixels if necessary.</summary>
        /// <remarks>
        /// Internal, not protected: for a <c>keyword-or-value</c>-shaped property (<c>word-spacing</c>/
        /// <c>letter-spacing</c>), <c>RegistryEmitter.BuildHtmlAssignment</c> calls this on the raw
        /// authored text *before* <c>CssKeywordOrValueParser.FromCssText</c> parses it, from the
        /// generated <c>CssPropertyRegistry</c> class (a same-assembly, but unrelated, type) - see the
        /// source generator's <c>StylePropertiesEmitter</c> doc comment for why the resolution has to
        /// happen there rather than in this box's own generated property setter once the setter's
        /// parameter is a typed union instead of a string.
        /// </remarks>
        internal string NoEms(string length)
        {
            var len = new CssLength(length);
            if (len.Unit == CssUnit.Ems)
            {
                // GetEmHeight() is in true CSS points. The result is later re-parsed through ParseLength - so
                // serialize as "pt" (identity), not "px" (which now resolves at the spec-correct 0.75pt and would
                // shrink the value on re-parse).
                length = len.ConvertEmToPoints(GetEmHeight()).ToString();
            }
            return length;
        }

        /// <summary>Like <see cref="NoEms"/>, but for <c>text-indent</c>'s compound
        /// <c>&lt;length-percentage&gt; &amp;&amp; hanging? &amp;&amp; each-line?</c> grammar - <see cref="CssLength"/>
        /// only understands a bare length, so it must be isolated from any trailing keyword before eager
        /// em-to-pt conversion can run, then the keywords reattached.</summary>
        private string NoEmsTextIndent(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;

            using var pooledTokens = CssValueParser.GetCssTokensPooled(value);
            List<Token> tokens = pooledTokens;
            if (!TextIndentGrammar.TryParse(tokens, out var length, out var hasHanging, out var hasEachLine))
                return value; // a global keyword (initial/inherit/...) or an already-invalid value - left untouched, as NoEms does

            List<string> parts = [NoEms(length.Text)];
            if (hasHanging) parts.Add(Keywords.Hanging);
            if (hasEachLine) parts.Add(Keywords.EachLine);

            return string.Join(' ', parts);
        }

        /// <summary>
        /// <c>font-size</c>'s eager em/ex/ch/percent/smaller/larger-to-absolute-points resolution, run by
        /// <c>RegistryEmitter.BuildHtmlAssignment</c> (the generated <c>CssPropertyRegistry</c>, a
        /// same-assembly but unrelated class - see <see cref="NoEms"/>'s own doc comment for why) against
        /// the raw authored text before <c>CssKeywordOrValueParser.FromCssText</c> parses it into
        /// <see cref="FontSize"/>'s typed union. <c>calc()</c>, <c>rem</c>, and viewport units
        /// (<c>vw</c>/etc.) stay lazy, resolved later by <see cref="DerivedStyle.ActualFont"/> via
        /// <see cref="FontSizeResolver"/>: <c>calc()</c> needs real layout-time container-query information
        /// not available at cascade time (the same reason every other <c>calc()</c>-accepting
        /// keyword-or-value property defers through <see cref="PeachBrackets.Css.LengthOrCalc"/>), <c>rem</c>
        /// resolves against a single, non-chained reference so it can't compound across generations
        /// regardless of when it resolves, and a viewport unit isn't parent-relative at all (it resolves
        /// against the page box, not the parent's font), so it has no compounding-across-generations risk
        /// to eagerly guard against either. Every other parent-relative form needs eager conversion here
        /// because <c>InheritStyle</c> adopts the whole <c>Font</c> area from parent to child *by
        /// reference* - a value left as raw relative text would be re-resolved by every non-overriding
        /// descendant against its own immediate parent, compounding the multiplier once per generation
        /// (the bug fixed by making this eager - see PR #632's own notes for the original investigation).
        /// <c>ch</c>/<c>cap</c>/<c>ic</c>/<c>lh</c> are measured from the PARENT's font just like <c>ex</c> (see
        /// <see cref="Length.ToPixels"/>) and so need the exact same eager treatment for the exact same reason;
        /// the root-element variants (<c>rex</c>/<c>rch</c>/...) are single-reference like <c>rem</c> and stay lazy.
        /// </summary>
        internal string ResolveFontSizeValueComputation(string value)
        {
            FontSizeDeclared = true;
            var screen = IsScreenMedia;
            var trimmed = value.Trim();
            if (CssValueParser.IsCalcFunction(value))
            {
                // Computed value is an absolute length that descendants inherit (CSS Fonts 4 §2.5); left as
                // text, every inheriting descendant would apply the calc() again against its own parent.
                var calcParent = ParentBox;
                var parentSizePt = calcParent is null
                    ? DefaultFontResolver.Medium(screen)
                    : calcParent.GetEmHeight();

                if (IsParentRelativeOnlyCalc(value))
                {
                    var points = FontSizeResolver.Resolve(trimmed, parentSizePt, parentSizePt, fonts: calcParent?.DerivedStyle, screen: screen);
                    return $"{points.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)}pt";
                }

                // rem, a root-element unit, a viewport unit or a container unit still needs a layout-time basis, so the
                // calc() stays lazy - but its parent-relative terms are known now and are made absolute, so a descendant
                // that inherits the text has nothing left to measure against its own parent.
                return ParentRelativeTerm().Replace(trimmed, match =>
                {
                    var points = FontSizeResolver.Resolve(match.Value, parentSizePt, parentSizePt, fonts: calcParent?.DerivedStyle, screen: screen);
                    return $"{points.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)}pt";
                });
            }

            if (!CssValueParser.IsCalcFunction(value) && ParentBox is { } parent)
            {
                bool matches;
                using (var pooledTokens = CssValueParser.GetCssTokensPooled(value))
                {
                    List<Token> tokens = pooledTokens;
                    matches = (tokens is [{ Type: TokenType.Dimension or TokenType.Percentage } unitToken] &&
                        Length.GetUnit(unitToken.Unit) is Length.Unit.Em or Length.Unit.Ex or Length.Unit.Ch or Length.Unit.Cap or Length.Unit.Ic or Length.Unit.Lh or Length.Unit.Percent
                     || trimmed.Equals(Keywords.Smaller, StringComparison.OrdinalIgnoreCase)
                     || trimmed.Equals(Keywords.Larger, StringComparison.OrdinalIgnoreCase));
                }

                if (matches)
                {
                    var parentSizePt = parent.GetEmHeight();

                    var points = FontSizeResolver.Resolve(trimmed, parentSizePt, parentSizePt, fonts: parent.DerivedStyle, screen: screen);
                    return $"{points.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)}pt";
                }
            }

            return value;
        }

        /// <summary>A number with a parent-relative unit (or a percentage) inside a <c>font-size</c> <c>calc()</c>.</summary>
        [System.Text.RegularExpressions.GeneratedRegex(@"(?<![\w.])[-+]?(?:\d+\.?\d*|\.\d+)(?:em|ex|ch|cap|ic|lh|%)(?![\w%])", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
        private static partial System.Text.RegularExpressions.Regex ParentRelativeTerm();

        /// <summary>
        /// Whether a <c>font-size</c> <c>calc()</c> uses only absolute units and the parent-relative ones
        /// (<c>em</c>/<c>ex</c>/<c>ch</c>/<c>cap</c>/<c>ic</c>/<c>lh</c>/<c>%</c>), so it can be computed at cascade
        /// time. One using <c>rem</c>, a root-element unit, a viewport unit or a container unit needs
        /// layout-time information and stays lazy.
        /// </summary>
        private static bool IsParentRelativeOnlyCalc(string value)
        {
            using var pooledTokens = CssValueParser.GetCssTokensPooled(value);
            List<Token> tokens = pooledTokens;
            return OnlyParentRelativeUnits(tokens);
        }

        private static bool OnlyParentRelativeUnits(IReadOnlyList<Token> tokens)
        {
            foreach (var token in tokens)
            {
                if (token.Type == TokenType.Function)
                {
                    // calc()/min()/max()/clamp() nest their operands inside the function token.
                    if (!OnlyParentRelativeUnits(token.ArgumentTokens)) return false;
                    continue;
                }

                if (token.Type != TokenType.Dimension) continue;

                var allowed = Length.GetUnit(token.Unit) is Length.Unit.None or Length.Unit.Px or Length.Unit.Cm
                    or Length.Unit.Mm or Length.Unit.In or Length.Unit.Pt or Length.Unit.Pc or Length.Unit.Q
                    or Length.Unit.Em or Length.Unit.Ex or Length.Unit.Ch or Length.Unit.Cap or Length.Unit.Ic
                    or Length.Unit.Lh;
                if (!allowed) return false;
            }

            return true;
        }

        /// <summary>
        /// Set when a <c>line-height</c> declaration was applied to this box during the cascade, so
        /// <see cref="ResolveDeclaredLineHeight"/> knows the stored value was declared HERE (and must be made
        /// absolute) rather than inherited (already absolute, or a bare number).
        /// </summary>
        internal bool LineHeightDeclared { get; set; }

        /// <summary>Whether a <c>font-size</c> declaration (a rule, a <c>style</c> attribute or a presentational hint) was applied to this very box, as opposed to the size being inherited.</summary>
        internal bool FontSizeDeclared { get; set; }

        /// <summary>Whether a declaration set <c>math-depth</c> on this box (not inherited): an author's value outranks the <c>scriptlevel</c> attribute, even when it is the depth the box would have had.</summary>
        internal bool MathDepthDeclared { get; set; }

        /// <summary>For a MathML token that holds HTML: the content laid out by the box layout, which the formula sets as a box of that size (see <see cref="MathHtmlTokens"/>).</summary>
        internal MathHtmlContent? MathHtml { get; set; }

        /// <summary>The formula this box is an element of, when it is one the formula laid out and gave a rectangle (so it is painted as a fragment of its own); null for every other box.</summary>
        internal CssBoxMath? FormulaOwner { get; set; }

        /// <summary>
        /// <c>line-height</c>'s hook, run by <c>RegistryEmitter.BuildHtmlAssignment</c> against the raw authored text
        /// (the <c>html.valueComputation</c> "line-height" case). It only notes the declaration: the value cannot be made
        /// absolute yet, because declarations apply in source order and this box's own <c>font-size</c> (what <c>em</c>/
        /// <c>%</c> are measured against) may be declared after it. <see cref="ResolveDeclaredLineHeight"/> does it
        /// once the cascade has settled.
        /// </summary>
        internal string ResolveLineHeightValueComputation(string value)
        {
            LineHeightDeclared = true;
            return value;
        }

        /// <summary>
        /// CSS 2.1 §10.8.1 / CSS Values 4 §6.1.1: a <c>line-height</c> that is a length, percentage or <c>calc()</c> computes
        /// to an absolute length AT THE DECLARING ELEMENT, and descendants inherit that length; only a unitless number is
        /// inherited as a number. Left as authored text, every inheriting descendant would re-resolve <c>1.5em</c> against its
        /// own font size, and a <c>calc(1lh + 8px)</c> would add its 8px once per generation. <c>lh</c> in the property means
        /// the parent's line-height (<see cref="DerivedStyle.ResolveLineHeightAtDeclaration"/>).
        /// </summary>
        internal void ResolveDeclaredLineHeight()
        {
            if (!LineHeightDeclared) return;
            LineHeightDeclared = false;

            if (LineHeight.Value.Value is not { } specified) return;
            if (specified.LengthOrCalc is not { } lengthOrCalc) return;
            if (!lengthOrCalc.IsCalc && lengthOrCalc.Length!.Value.IsAbsolute) return;

            // The result is in the container's inflated layout space; the "pt" it is re-parsed as gets the PixelsPerPoint
            // catch-up multiply back, so divide it out here (see NoEms).
            var pixelsPerPoint = HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0;
            var points = Math.Max(0, DerivedStyle.ResolveLineHeightAtDeclaration(specified)) / pixelsPerPoint;
            LineHeight = global::PeachBrackets.Css.CssKeywordOrValueParser.FromCssText<NormalKeyword, LengthOrUnitless>(
                $"{points.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)}pt",
                Map.NormalKeywords, CssValueParser.TryParseLengthOrUnitless, NormalKeyword.Normal);
        }

        /// <summary>
        /// Set the style/width/color for all 4 borders on the box.<br/>
        /// if null is given for a value it will not be set.
        /// </summary>
        /// <param name="style">optional: the style to set</param>
        /// <param name="width">optional: the width to set</param>
        /// <param name="color">optional: the color to set</param>
        protected void SetAllBorders(string? style = null, string? width = null, string? color = null)
        {
            if (style != null)
                BorderLeftStyle = BorderTopStyle = BorderRightStyle = BorderBottomStyle =
                    CssProperty<LineStyle>.FromCssText(style, Map.LineStyles, LineStyle.None);
            if (width != null)
                BorderLeftWidth = BorderTopWidth = BorderRightWidth = BorderBottomWidth = width;
            if (color != null)
                BorderLeftColor = BorderTopColor = BorderRightColor = BorderBottomColor = color;
        }

        #endregion

        #region Layout-engine output (not cascaded, not derived - assigned directly by layout)

        private PaintPoint _location;

        /// <inheritdoc cref="Size"/>
        private Size _size;

        /// <summary>Gets or sets the location of the box.</summary>
        public PaintPoint Location
        {
            get => _location;
            set
            {
                if (value.Y != _location.Y) OnBlockAxisRelocated(_location.Y, value.Y);

                // Unlike the block-axis notification above, this is not conditional on Y: a box moved
                // only in the inline axis still lands somewhere else, and a multi-column fragmentainer
                // decides membership on the inline axis too.
                if (value != _location) DiscardEmittedNothing();

                _location = value;
            }
        }

        /// <summary>Gets or sets the size of the box.</summary>
        /// <remarks>
        /// A written property rather than an auto-property because <see cref="ActualRight"/> and
        /// <see cref="ActualBottom"/> both write through it, and between them they are how nearly every
        /// layout engine states a box's extent — including the corrections engines apply <i>after</i> a
        /// box's own layout pass has finished (a flex/grid line relocation growing its container, the
        /// height epilogue, a table's row/row-group/cell aggregates). None of those routes through
        /// <see cref="Location"/> or <c>OffsetTop</c>, so without this a box could grow into a band the
        /// emitter had already observed it to be absent from, and nothing would say so.
        /// </remarks>
        public Size Size
        {
            get => _size;
            set
            {
                // ActualBottom/ActualRight rewrite Size on every assignment, including the many that do
                // not change it, so the cheap comparison comes first - this sits on layout's hot path.
                if (value != _size) DiscardEmittedNothing();

                _size = value;
            }
        }

        /// <summary>Gets the bounds of the box.</summary>
        public Rect Bounds
        {
            get
            {
                var boundingBoxSize = new Size(ActualBoxSizingWidth, ActualBoxSizingHeight);
                return new Rect(Location, boundingBoxSize);
            }
        }

        /// <summary>Gets the width available on the box, counting padding and margin.</summary>
        public double AvailableWidth => ActualBoxSizingWidth - ActualBorderLeftWidth - ActualPaddingLeft - ActualPaddingRight - ActualBorderRightWidth;

        public double ActualBoxSizeIncludedWidth
        {
            get
            {
                return BoxSizing.Value switch
                {
                    BoxSizingMode.ContentBox => ActualPaddingLeft + ActualPaddingRight + ActualBorderLeftWidth + ActualBorderRightWidth,
                    BoxSizingMode.BorderBox => 0,
                    _ => throw new HtmlRenderException("Unknown box sizing", HtmlRenderErrorType.Layout)
                };
            }
        }

        public double ActualBoxSizingWidth => Size.Width + ActualBoxSizeIncludedWidth;

        public double ActualBoxSizeIncludedHeight
        {
            get
            {
                return BoxSizing.Value switch
                {
                    // The Quirks Mode Standard 3.13: a table cell's height, min-height and max-height are those of its border box in quirks mode,
                    // whatever box-sizing says. The widths are not (ActualBoxSizeIncludedWidth).
                    BoxSizingMode.ContentBox => IsQuirksTableCell ? 0 : ActualPaddingTop + ActualPaddingBottom + ActualBorderTopWidth + ActualBorderBottomWidth,
                    BoxSizingMode.BorderBox => 0,
                    _ => throw new HtmlRenderException("Unknown box sizing", HtmlRenderErrorType.Layout)
                };
            }
        }

        /// <summary>Whether this is a table cell in a document in quirks mode, whose heights are border-box heights (Quirks Mode Standard 3.13).</summary>
        private bool IsQuirksTableCell => IsTableCell && HtmlContainer?.DocumentMode == DocumentMode.Quirks;

        public double ActualBoxSizingHeight => Size.Height + ActualBoxSizeIncludedHeight;

        /// <summary>Gets the right of the box. When setting, it will affect only the width of the box.</summary>
        public double ActualRight
        {
            get => Location.X + ActualBoxSizingWidth;
            set => Size = new Size(value - ActualBoxSizeIncludedWidth - Location.X, Size.Height);
        }

        /// <summary>
        /// Gets or sets the bottom of the box.
        /// (When setting, alters only the Size.Height of the box)
        /// </summary>
        public double ActualBottom
        {
            get => Location.Y + ActualBoxSizingHeight;
            set => Size = new Size(Size.Width, value - ActualBoxSizeIncludedHeight - Location.Y);
        }

        /// <summary>
        /// The box's own relative-positioning offsets (CSS 2.1 §9.4.3), recorded when Position is
        /// relative. A relative offset moves the box (and its descendants) visually without affecting
        /// the layout of anything around it, so in-flow consumers - a following sibling's static
        /// position, the parent's content-driven height/width - must back these out.
        /// </summary>
        internal double RelativeOffsetX { get => _rare is null ? default(double) : _rare.RelativeOffsetX; set { if (_rare is null) { if (EqualityComparer<double>.Default.Equals(value, default(double))) return; _rare = new BoxRareState(); } _rare.RelativeOffsetX = value; if (value != 0) NoteRelativeOffset(); } }

        /// <inheritdoc cref="RelativeOffsetX"/>
        internal double RelativeOffsetY { get => _rare is null ? default(double) : _rare.RelativeOffsetY; set { if (_rare is null) { if (EqualityComparer<double>.Default.Equals(value, default(double))) return; _rare = new BoxRareState(); } _rare.RelativeOffsetY = value; if (value != 0) NoteRelativeOffset(); } }

        /// <summary>
        /// The bottom edge of the box at its static (un-offset) position - what in-flow layout of
        /// following siblings and ancestors must measure against per CSS 2.1 §9.4.3;
        /// <see cref="ActualBottom"/> itself tracks the visually offset box.
        /// </summary>
        internal double StaticBottom => ActualBottom - RelativeOffsetY;

        /// <summary>
        /// The border-box top edge of the box at its static (un-offset) position — the mirror of
        /// <see cref="StaticBottom"/>, and the coordinate that decides which page's measure the box takes
        /// (<c>CssLayoutEngine.GetBoxWidth</c>), since a relative offset is visual only and must not move a
        /// box to another page's containing block any more than it moves its neighbours.
        /// </summary>
        internal double StaticTop => Location.Y - RelativeOffsetY;

        /// <summary>Gets the left of the client rectangle (Where content starts rendering).</summary>
        public double ClientLeft => Location.X + ActualBorderLeftWidth + ActualPaddingLeft;

        /// <summary>Gets the top of the client rectangle (Where content starts rendering).</summary>
        public double ClientTop => Location.Y + ActualBorderTopWidth + ActualPaddingTop;

        /// <summary>Gets the right of the client rectangle.</summary>
        public double ClientRight => ActualRight - ActualPaddingRight - ActualBorderRightWidth;

        /// <summary>Gets the bottom of the client rectangle.</summary>
        public double ClientBottom => ActualBottom - ActualPaddingBottom - ActualBorderBottomWidth;

        /// <summary>Gets the client rectangle.</summary>
        public Rect ClientRectangle => Rect.FromLTRB(ClientLeft, ClientTop, ClientRight, ClientBottom);

        /// <summary>Gets the actual height.</summary>
        public double ActualHeight => ActualBoxSizingHeight;

        /// <summary>Gets the actual width.</summary>
        public double ActualWidth => ActualBoxSizingWidth;

        private double _collapsedBlockStartMargin = double.NaN;

        /// <summary>The block-start margin value if affected by margin collapse (physical top for
        /// <c>horizontal-tb</c>; right/left for <c>vertical-rl</c>/<c>vertical-lr</c> - see
        /// <see cref="LogicalPropertyResolver.BlockStart"/>).</summary>
        public double CollapsedBlockStartMargin
        {
            get => double.IsNaN(_collapsedBlockStartMargin) ? 0 : _collapsedBlockStartMargin;
            set => _collapsedBlockStartMargin = value;
        }

        #endregion

        /// <summary>
        /// Inherits inheritable values from parent (or, when <paramref name="everything"/> is true, every
        /// value this method knows about - used only for a structural duplicate of the SAME source box,
        /// e.g. <see cref="CssProxyBox"/>'s repeated header/footer clone or an inline/block split, never
        /// real ancestor→descendant inheritance).
        /// </summary>
        /// <param name="box">Box to inherit the properties from; defaults to <see cref="ParentBox"/>.</param>
        /// <param name="everything">Set to true to inherit all CSS properties instead of only the inheritables.</param>
        internal void InheritStyle(CssBox? box = null, bool everything = false)
        {
            var p = box ?? ParentBox;
            if (p == null) return;

            var parentStyle = p.ComputedStyle;
            var cache = HtmlContainer?.StyleTransitions;

            // Custom properties are inherited by default. Shared by reference, and copied by the first write a box makes (CustomPropertiesForWrite), so a child's local
            // override never mutates the parent's or a sibling's dictionary. A property registered via @property with
            // `inherits: false` is the exception (CSS Properties & Values API §2.1): it does NOT inherit - the
            // child instead resolves it to its registered initial-value (via the var resolver), so it is
            // dropped from the inherited copy here.
            Dictionary<string, string>? customProperties;
            if (parentStyle.CustomProperties is { Count: > 0 } parentCustom)
            {
                var registered = p.HtmlContainer?.RegisteredProperties;
                if (registered is { Count: > 0 })
                {
                    Dictionary<string, string>? copy = null;
                    foreach (var (customName, customValue) in parentCustom)
                    {
                        if (registered.TryGetValue(customName, out var reg) && !reg.Inherits) continue;
                        (copy ??= [with(parentCustom.Count)])[customName] = customValue;
                    }
                    customProperties = copy;
                }
                else
                {
                    // Handed down by reference: the dictionary is never changed in place once a child can hold it (CustomPropertiesForWrite makes a copy first), so a subtree
                    // that declares nothing holds the one instance, and the style of two such elements can be told equal by that.
                    customProperties = parentCustom;
                }
            }
            else
            {
                customProperties = null;
            }

            // Every area below (Font/Text/Table/List/Pagination) is 100% inheritable - every property it
            // holds is one CssBox.InheritStyle used to copy individually here. Adopting the parent's area
            // instance directly by reference (instead of cloning this box's own area one property at a
            // time) is safe precisely because every area is copy-on-write: the parent's instance is never
            // mutated after being handed down, so sharing it costs nothing and a whole subtree that never
            // overrides anything in an area ends up with every box's copy of it ReferenceEquals the same
            // object. When this box's own area already equals the parent's (the common case), this is a
            // total no-op at both levels - no clone, no new reference even assigned.
            _computedStyle = _computedStyle.SetPropertyValue(_computedStyle.CustomProperties, customProperties, static (s, v) => s with { CustomProperties = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Font, parentStyle.Font, static (s, a) => s with { Font = a });
            var unicodeBidiBeforeInherit = _computedStyle.Text.UnicodeBidi;
            var verticalAlignBeforeInherit = _computedStyle.Text.VerticalAlign;
            var textOverflowBeforeInherit = _computedStyle.Text.TextOverflow;
            var lineClampBeforeInherit = _computedStyle.Text.LineClamp;
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Text, parentStyle.Text, static (s, a) => s with { Text = a });
            if (!everything)
            {
                // unicode-bidi, vertical-align, text-overflow and line-clamp are the properties in this
                // otherwise-100%-inherited area that are CSS-spec Inherited: no (CSS Overflow 4 marks both
                // of line-clamp's longhands, max-lines and continue, Inherited: no) - the whole-area
                // adoption just above unconditionally copied all four from the parent anyway (that's the
                // whole point of adopting the area by reference), so put this box's own pre-inherit values
                // (already defaulted to initial, or set by an earlier cascade phase) back. The
                // `everything: true` path deliberately skips this and keeps the adopted values, since that
                // path is a structural duplicate of the same source element (CssProxyBox's repeated
                // header/footer, DomParser's inline/block split) which needs the source's own resolved
                // value even though it isn't a real ancestor-descendant inheritance case - unlike
                // box-sizing's analogous everything-branch exception below, no separate explicit copy is
                // needed here for `everything: true`, since skipping this restore already leaves all four
                // properties equal to the whole-adopted parentStyle.Text for the rest of the method.
                // Routed through SetPropertyValue (not a bare `with`, which always allocates) so the common
                // case - this box's own value already matches what the parent just handed down - stays a
                // total no-op, preserving the "whole unchanged subtree shares one Text instance" guarantee.
                var textArea = _computedStyle.Text;
                var restoredTextArea = textArea
                    .SetPropertyValueShared(cache, textArea.UnicodeBidi, unicodeBidiBeforeInherit, static (a, v) => a with { UnicodeBidi = v })
                    .SetPropertyValueShared(cache, textArea.VerticalAlign, verticalAlignBeforeInherit, static (a, v) => a with { VerticalAlign = v })
                    .SetPropertyValueShared(cache, textArea.TextOverflow, textOverflowBeforeInherit, static (a, v) => a with { TextOverflow = v })
                    .SetPropertyValueShared(cache, textArea.LineClamp, lineClampBeforeInherit, static (a, v) => a with { LineClamp = v });
                _computedStyle = _computedStyle.AdoptAreaShared(cache, textArea, restoredTextArea, static (s, a) => s with { Text = a });
            }
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Table, parentStyle.Table, static (s, a) => s with { Table = a });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.List, parentStyle.List, static (s, a) => s with { List = a });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Pagination, parentStyle.Pagination, static (s, a) => s with { Pagination = a });

            // `quotes` (CSS 2.1 §12.3.1) is the one Inherited: true property in GeneratedContentArea -
            // every sibling there (content, counter-reset/-increment/-set, string-set, bookmark-*, the
            // PDF-output extensions) is Inherited: false, so this area can't be whole-adopted the way
            // Font/Text/Table/List/Pagination are above; copy just this one property instead, matching
            // the individual-property style the `everything`-only areas below use. Without this, a
            // `q::before`/`::after` pseudo-element (InheritStyle's other caller, via CssData's
            // pseudo-element synthesis) - the only place open-quote/close-quote's `quotes` value is ever
            // actually consulted - would never see an ancestor's non-default `quotes` declaration.
            var inheritedGeneratedContent = _computedStyle.GeneratedContent;
            inheritedGeneratedContent = inheritedGeneratedContent.SetPropertyValueShared(cache, inheritedGeneratedContent.Quotes, parentStyle.GeneratedContent.Quotes, static (a, v) => a with { Quotes = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.GeneratedContent, inheritedGeneratedContent, static (s, a) => s with { GeneratedContent = a });

            // `image-rendering` and `image-orientation` are the Inherited: true properties in BackgroundArea (the rest are box-local), so, like
            // `quotes` above, it is copied on its own rather than by adopting the whole area.
            var inheritedBackground = _computedStyle.Background;
            inheritedBackground = inheritedBackground.SetPropertyValueShared(cache, inheritedBackground.ImageRendering, parentStyle.Background.ImageRendering, static (a, v) => a with { ImageRendering = v });
            inheritedBackground = inheritedBackground.SetPropertyValueShared(cache, inheritedBackground.ImageOrientation, parentStyle.Background.ImageOrientation, static (a, v) => a with { ImageOrientation = v });
            inheritedBackground = inheritedBackground.SetPropertyValueShared(cache, inheritedBackground.ImageResolution, parentStyle.Background.ImageResolution, static (a, v) => a with { ImageResolution = v });
            inheritedBackground = inheritedBackground.SetPropertyValueShared(cache, inheritedBackground.ColorScheme, parentStyle.Background.ColorScheme, static (a, v) => a with { ColorScheme = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Background, inheritedBackground, static (s, a) => s with { Background = a });

            // The invalidations these bypass (border/padding/opacity/transform/color/font-palette caches)
            // are intentionally skipped here - every value copied above either has no such cache, or (for
            // PaintColor, FontPalette) is safe to leave stale since a fresh box's DerivedStyle cache starts
            // empty and this method only ever runs before anything else has read from it.
            if (!everything) return;

            // Unlike the "always" section above, none of these areas are adopted whole-by-reference: each
            // is a mix of properties this list covers and properties it doesn't (e.g. Background is
            // missing BackgroundSize, Border is missing BoxShadow - pre-existing, deliberately preserved
            // gaps in this exact list, confirmed by the previous refactor's review), so adopting a whole
            // area here would silently copy properties "everything" has never covered. Each property is
            // still routed through its owning area's own two-level copy-on-write, just individually.
            var background = _computedStyle.Background;
            background = background
                .SetPropertyValueShared(cache, background.BackgroundColor, parentStyle.Background.BackgroundColor, static (a, v) => a with { BackgroundColor = v })
                .SetPropertyValueShared(cache, background.BackgroundImages, parentStyle.Background.BackgroundImages, static (a, v) => a with { BackgroundImages = v })
                .SetPropertyValueShared(cache, background.BackgroundPosition, parentStyle.Background.BackgroundPosition, static (a, v) => a with { BackgroundPosition = v })
                .SetPropertyValueShared(cache, background.BackgroundRepeat, parentStyle.Background.BackgroundRepeat, static (a, v) => a with { BackgroundRepeat = v })
                .SetPropertyValueShared(cache, background.BackgroundOrigin, parentStyle.Background.BackgroundOrigin, static (a, v) => a with { BackgroundOrigin = v })
                .SetPropertyValueShared(cache, background.BackgroundClip, parentStyle.Background.BackgroundClip, static (a, v) => a with { BackgroundClip = v })
                .SetPropertyValueShared(cache, background.BackgroundBlendMode, parentStyle.Background.BackgroundBlendMode, static (a, v) => a with { BackgroundBlendMode = v })
                .SetPropertyValueShared(cache, background.BackgroundAttachment, parentStyle.Background.BackgroundAttachment, static (a, v) => a with { BackgroundAttachment = v })
                .SetPropertyValueShared(cache, background.ObjectFit, parentStyle.Background.ObjectFit, static (a, v) => a with { ObjectFit = v })
                .SetPropertyValueShared(cache, background.ObjectPosition, parentStyle.Background.ObjectPosition, static (a, v) => a with { ObjectPosition = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Background, background, static (s, a) => s with { Background = a });

            var border = _computedStyle.Border;
            border = border
                .SetPropertyValueShared(cache, border.BorderTopWidth, parentStyle.Border.BorderTopWidth, static (a, v) => a with { BorderTopWidth = v })
                .SetPropertyValueShared(cache, border.BorderRightWidth, parentStyle.Border.BorderRightWidth, static (a, v) => a with { BorderRightWidth = v })
                .SetPropertyValueShared(cache, border.BorderBottomWidth, parentStyle.Border.BorderBottomWidth, static (a, v) => a with { BorderBottomWidth = v })
                .SetPropertyValueShared(cache, border.BorderLeftWidth, parentStyle.Border.BorderLeftWidth, static (a, v) => a with { BorderLeftWidth = v })
                .SetPropertyValueShared(cache, border.BorderTopColor, parentStyle.Border.BorderTopColor, static (a, v) => a with { BorderTopColor = v })
                .SetPropertyValueShared(cache, border.BorderRightColor, parentStyle.Border.BorderRightColor, static (a, v) => a with { BorderRightColor = v })
                .SetPropertyValueShared(cache, border.BorderBottomColor, parentStyle.Border.BorderBottomColor, static (a, v) => a with { BorderBottomColor = v })
                .SetPropertyValueShared(cache, border.BorderLeftColor, parentStyle.Border.BorderLeftColor, static (a, v) => a with { BorderLeftColor = v })
                .SetPropertyValueShared(cache, border.BorderTopStyle, parentStyle.Border.BorderTopStyle, static (a, v) => a with { BorderTopStyle = v })
                .SetPropertyValueShared(cache, border.BorderRightStyle, parentStyle.Border.BorderRightStyle, static (a, v) => a with { BorderRightStyle = v })
                .SetPropertyValueShared(cache, border.BorderBottomStyle, parentStyle.Border.BorderBottomStyle, static (a, v) => a with { BorderBottomStyle = v })
                .SetPropertyValueShared(cache, border.BorderLeftStyle, parentStyle.Border.BorderLeftStyle, static (a, v) => a with { BorderLeftStyle = v })
                .SetPropertyValueShared(cache, border.BorderTopLeftRadius, parentStyle.Border.BorderTopLeftRadius, static (a, v) => a with { BorderTopLeftRadius = v })
                .SetPropertyValueShared(cache, border.BorderTopRightRadius, parentStyle.Border.BorderTopRightRadius, static (a, v) => a with { BorderTopRightRadius = v })
                .SetPropertyValueShared(cache, border.BorderBottomRightRadius, parentStyle.Border.BorderBottomRightRadius, static (a, v) => a with { BorderBottomRightRadius = v })
                .SetPropertyValueShared(cache, border.BorderBottomLeftRadius, parentStyle.Border.BorderBottomLeftRadius, static (a, v) => a with { BorderBottomLeftRadius = v })
                .SetPropertyValueShared(cache, border.CornerTopLeftShape, parentStyle.Border.CornerTopLeftShape, static (a, v) => a with { CornerTopLeftShape = v })
                .SetPropertyValueShared(cache, border.CornerTopRightShape, parentStyle.Border.CornerTopRightShape, static (a, v) => a with { CornerTopRightShape = v })
                .SetPropertyValueShared(cache, border.CornerBottomRightShape, parentStyle.Border.CornerBottomRightShape, static (a, v) => a with { CornerBottomRightShape = v })
                .SetPropertyValueShared(cache, border.CornerBottomLeftShape, parentStyle.Border.CornerBottomLeftShape, static (a, v) => a with { CornerBottomLeftShape = v })
                // The outline is the element's too (CSS UI 4 §3 draws it around every fragment of the
                // element), so a split piece or a repeated header clone has to carry it. Without these a
                // <span> split around a block child drew no outline on either half.
                .SetPropertyValueShared(cache, border.OutlineColor, parentStyle.Border.OutlineColor, static (a, v) => a with { OutlineColor = v })
                .SetPropertyValueShared(cache, border.OutlineStyle, parentStyle.Border.OutlineStyle, static (a, v) => a with { OutlineStyle = v })
                .SetPropertyValueShared(cache, border.OutlineWidth, parentStyle.Border.OutlineWidth, static (a, v) => a with { OutlineWidth = v })
                .SetPropertyValueShared(cache, border.OutlineOffset, parentStyle.Border.OutlineOffset, static (a, v) => a with { OutlineOffset = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Border, border, static (s, a) => s with { Border = a });

            var visualEffects = _computedStyle.VisualEffects;
            visualEffects = visualEffects
                .SetPropertyValueShared(cache, visualEffects.Transform, parentStyle.VisualEffects.Transform, static (a, v) => a with { Transform = v })
                .SetPropertyValueShared(cache, visualEffects.Translate, parentStyle.VisualEffects.Translate, static (a, v) => a with { Translate = v })
                .SetPropertyValueShared(cache, visualEffects.Rotate, parentStyle.VisualEffects.Rotate, static (a, v) => a with { Rotate = v })
                .SetPropertyValueShared(cache, visualEffects.Scale, parentStyle.VisualEffects.Scale, static (a, v) => a with { Scale = v })
                .SetPropertyValueShared(cache, visualEffects.TransformOrigin, parentStyle.VisualEffects.TransformOrigin, static (a, v) => a with { TransformOrigin = v })
                .SetPropertyValueShared(cache, visualEffects.Opacity, parentStyle.VisualEffects.Opacity, static (a, v) => a with { Opacity = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.VisualEffects, visualEffects, static (s, a) => s with { VisualEffects = a });

            var displayPositioning = _computedStyle.DisplayPositioning;
            displayPositioning = displayPositioning
                .SetPropertyValueShared(cache, displayPositioning.Display, parentStyle.DisplayPositioning.Display, static (a, v) => a with { Display = v })
                .SetPropertyValueShared(cache, displayPositioning.Float, parentStyle.DisplayPositioning.Float, static (a, v) => a with { Float = v })
                .SetPropertyValueShared(cache, displayPositioning.OverflowX, parentStyle.DisplayPositioning.OverflowX, static (a, v) => a with { OverflowX = v })
                .SetPropertyValueShared(cache, displayPositioning.OverflowY, parentStyle.DisplayPositioning.OverflowY, static (a, v) => a with { OverflowY = v })
                .SetPropertyValueShared(cache, displayPositioning.Position, parentStyle.DisplayPositioning.Position, static (a, v) => a with { Position = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.DisplayPositioning, displayPositioning, static (s, a) => s with { DisplayPositioning = a });

            var boxModel = _computedStyle.BoxModel;
            boxModel = boxModel
                .SetPropertyValueShared(cache, boxModel.Height, parentStyle.BoxModel.Height, static (a, v) => a with { Height = v })
                .SetPropertyValueShared(cache, boxModel.MaxHeight, parentStyle.BoxModel.MaxHeight, static (a, v) => a with { MaxHeight = v })
                .SetPropertyValueShared(cache, boxModel.MarginBottom, parentStyle.BoxModel.MarginBottom, static (a, v) => a with { MarginBottom = v })
                .SetPropertyValueShared(cache, boxModel.MarginLeft, parentStyle.BoxModel.MarginLeft, static (a, v) => a with { MarginLeft = v })
                .SetPropertyValueShared(cache, boxModel.MarginRight, parentStyle.BoxModel.MarginRight, static (a, v) => a with { MarginRight = v })
                .SetPropertyValueShared(cache, boxModel.MarginTop, parentStyle.BoxModel.MarginTop, static (a, v) => a with { MarginTop = v })
                .SetPropertyValueShared(cache, boxModel.Left, parentStyle.BoxModel.Left, static (a, v) => a with { Left = v })
                .SetPropertyValueShared(cache, boxModel.PaddingLeft, parentStyle.BoxModel.PaddingLeft, static (a, v) => a with { PaddingLeft = v })
                .SetPropertyValueShared(cache, boxModel.PaddingBottom, parentStyle.BoxModel.PaddingBottom, static (a, v) => a with { PaddingBottom = v })
                .SetPropertyValueShared(cache, boxModel.PaddingRight, parentStyle.BoxModel.PaddingRight, static (a, v) => a with { PaddingRight = v })
                .SetPropertyValueShared(cache, boxModel.PaddingTop, parentStyle.BoxModel.PaddingTop, static (a, v) => a with { PaddingTop = v })
                .SetPropertyValueShared(cache, boxModel.Top, parentStyle.BoxModel.Top, static (a, v) => a with { Top = v })
                .SetPropertyValueShared(cache, boxModel.Width, parentStyle.BoxModel.Width, static (a, v) => a with { Width = v })
                .SetPropertyValueShared(cache, boxModel.MaxWidth, parentStyle.BoxModel.MaxWidth, static (a, v) => a with { MaxWidth = v })
                .SetPropertyValueShared(cache, boxModel.MinWidth, parentStyle.BoxModel.MinWidth, static (a, v) => a with { MinWidth = v })
                // box-sizing moved out of the "always" section (it no longer inherits, per the
                // spec-compliance fix above) - but same reasoning as BoxDecorationBreak/the break
                // properties/PdfTagType below: a structural duplicate is a fragment of the SAME
                // element, so its own resolved box-sizing must still carry over, or CssProxyBox's
                // repeated header/footer and DomParser's inline/block split would silently revert to
                // content-box regardless of what the source element actually declared.
                .SetPropertyValueShared(cache, boxModel.BoxSizing, parentStyle.BoxModel.BoxSizing, static (a, v) => a with { BoxSizing = v });
            // Bottom/Right: the pre-split CssBoxProperties had a private _bottom/_right field pair that
            // this branch copied, but Bottom/Right's real getters/setters never read or wrote those fields
            // (they were independent auto-properties) - so a structural duplicate's Bottom/Right silently
            // never inherited the source box's value, always keeping the CSS initial "auto", even though
            // CSS 2.1 §9.4.3 says a relatively/absolutely positioned box's offsets should apply here too
            // (a structural duplicate is a fragment of the same source box, same as BoxDecorationBreak/
            // PdfTagType/the break properties below). Unifying storage onto ComputedStyle.BoxModel.Bottom/.Right
            // fixes this for real - see ComputedStyleTests.InheritStyle_Everything_CopiesBottomAndRight.
            boxModel = boxModel
                .SetPropertyValueShared(cache, boxModel.Bottom, parentStyle.BoxModel.Bottom, static (a, v) => a with { Bottom = v })
                .SetPropertyValueShared(cache, boxModel.Right, parentStyle.BoxModel.Right, static (a, v) => a with { Right = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.BoxModel, boxModel, static (s, a) => s with { BoxModel = a });

            var textDecoration = _computedStyle.TextDecoration;
            textDecoration = textDecoration
                .SetPropertyValueShared(cache, textDecoration.TextDecorationLine, parentStyle.TextDecoration.TextDecorationLine, static (a, v) => a with { TextDecorationLine = v })
                .SetPropertyValueShared(cache, textDecoration.TextDecorationStyle, parentStyle.TextDecoration.TextDecorationStyle, static (a, v) => a with { TextDecorationStyle = v })
                .SetPropertyValueShared(cache, textDecoration.TextDecorationColor, parentStyle.TextDecoration.TextDecorationColor, static (a, v) => a with { TextDecorationColor = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.TextDecoration, textDecoration, static (s, a) => s with { TextDecoration = a });

            // Same reasoning as PdfTagType below: not inherited, but a structural duplicate of the same
            // element's box has to carry the element's own resolved value.
            var breakArea = _computedStyle.Break;
            breakArea = breakArea
                .SetPropertyValueShared(cache, breakArea.BoxDecorationBreak, parentStyle.Break.BoxDecorationBreak, static (a, v) => a with { BoxDecorationBreak = v })
                // The break properties are not inherited either (css-break-3 §3.1/§3.2), so they are
                // rightly absent from the "always" section above - but a structural duplicate is a
                // fragment of the same element, and §3 attaches these values to the element, not to one of
                // its boxes. Without this a split block loses its own break-inside: avoid and a repeated
                // <thead> loses its break-after: avoid, silently, since the initial value is the
                // permissive "auto".
                .SetPropertyValueShared(cache, breakArea.BreakBefore, parentStyle.Break.BreakBefore, static (a, v) => a with { BreakBefore = v })
                .SetPropertyValueShared(cache, breakArea.BreakAfter, parentStyle.Break.BreakAfter, static (a, v) => a with { BreakAfter = v })
                .SetPropertyValueShared(cache, breakArea.BreakInside, parentStyle.Break.BreakInside, static (a, v) => a with { BreakInside = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Break, breakArea, static (s, a) => s with { Break = a });

            // Not a real inherited property (never copied in the "always" section above, so
            // ordinary parent->child cascade seeding never touches it) - but every "everything"
            // call site here (CssProxyBox's repeated-header/footer clone, DomParser's inline/block
            // box-splitting) represents a structural duplicate of the SAME source box's own
            // resolved content, not real ancestor->descendant inheritance, so its own resolved
            // tag type must carry over too.
            //
            // bookmark-level/-label/-state/-target deliberately do NOT get the same treatment: a
            // bookmark is per-SOURCE-ELEMENT (one outline entry per element), not per-box like a
            // structure-tree tag. DomParser's inline/block box-splitting produces multiple sibling
            // CssBoxes for the SAME element (e.g. bookmark-level on a <span> that wraps a block child) -
            // carrying bookmark metadata into "everything" would give every split fragment its own
            // bookmark, each with only its own fragment's content(text), instead of the one bookmark the
            // whole element should produce. CssProxyBox's repeated header/footer clone (the other
            // "everything" caller) never reaches DomUtils.GetAllLinkAndBookmarkBoxes's walk at all (its
            // subtree isn't reachable via CssBox.Boxes), so there is no case where carrying these over
            // would help - only ones where it would duplicate.
            // -peachpdf-pdf-form-field and its three sub-setting longhands get the same treatment as
            // PdfTagType above, for the same reason: a structural duplicate (a form field cloned into
            // a repeated table header/footer via CssProxyBox) is a fragment of the SAME source
            // element, so its own resolved classification must carry over rather than reverting to
            // "auto"/"none".
            var generatedContent = _computedStyle.GeneratedContent;
            var newGeneratedContent = generatedContent
                .SetPropertyValueShared(cache, generatedContent.PdfTagType, parentStyle.GeneratedContent.PdfTagType, static (a, v) => a with { PdfTagType = v })
                .SetPropertyValueShared(cache, generatedContent.PdfFormField, parentStyle.GeneratedContent.PdfFormField, static (a, v) => a with { PdfFormField = v })
                .SetPropertyValueShared(cache, generatedContent.PdfFormFieldAutoFontSize, parentStyle.GeneratedContent.PdfFormFieldAutoFontSize, static (a, v) => a with { PdfFormFieldAutoFontSize = v })
                .SetPropertyValueShared(cache, generatedContent.PdfFormFieldComb, parentStyle.GeneratedContent.PdfFormFieldComb, static (a, v) => a with { PdfFormFieldComb = v })
                .SetPropertyValueShared(cache, generatedContent.PdfFormFieldDoNotScroll, parentStyle.GeneratedContent.PdfFormFieldDoNotScroll, static (a, v) => a with { PdfFormFieldDoNotScroll = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationType, parentStyle.GeneratedContent.PdfAnnotationType, static (a, v) => a with { PdfAnnotationType = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationAttachment, parentStyle.GeneratedContent.PdfAnnotationAttachment, static (a, v) => a with { PdfAnnotationAttachment = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationTitle, parentStyle.GeneratedContent.PdfAnnotationTitle, static (a, v) => a with { PdfAnnotationTitle = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationContents, parentStyle.GeneratedContent.PdfAnnotationContents, static (a, v) => a with { PdfAnnotationContents = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationAuthor, parentStyle.GeneratedContent.PdfAnnotationAuthor, static (a, v) => a with { PdfAnnotationAuthor = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationIcon, parentStyle.GeneratedContent.PdfAnnotationIcon, static (a, v) => a with { PdfAnnotationIcon = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationColor, parentStyle.GeneratedContent.PdfAnnotationColor, static (a, v) => a with { PdfAnnotationColor = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationPosition, parentStyle.GeneratedContent.PdfAnnotationPosition, static (a, v) => a with { PdfAnnotationPosition = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationCreateDate, parentStyle.GeneratedContent.PdfAnnotationCreateDate, static (a, v) => a with { PdfAnnotationCreateDate = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationModifyDate, parentStyle.GeneratedContent.PdfAnnotationModifyDate, static (a, v) => a with { PdfAnnotationModifyDate = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationMerge, parentStyle.GeneratedContent.PdfAnnotationMerge, static (a, v) => a with { PdfAnnotationMerge = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationPath, parentStyle.GeneratedContent.PdfAnnotationPath, static (a, v) => a with { PdfAnnotationPath = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, generatedContent, newGeneratedContent, static (s, a) => s with { GeneratedContent = a });
        }
    }
}
