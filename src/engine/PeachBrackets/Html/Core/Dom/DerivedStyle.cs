using PeachDrawing.Text.Shaping;
using PeachPDF;
using PeachDrawing.Text.Unicode;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Fragmentation;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// Values calculated from a <see cref="CssBox"/>'s <see cref="ComputedStyle"/> - the <c>Actual*</c>
    /// family (<see cref="ActualColor"/>, <see cref="ActualFont"/>, <see cref="ActualBorderTopWidth"/>,
    /// etc.), lazily computed and cached the first time they're read, invalidated by the owning
    /// <see cref="CssBox"/> when the cascaded property they derive from is rewritten. One instance per
    /// <see cref="CssBox"/>, created once in its constructor and never cloned or shared - unlike
    /// <see cref="ComputedStyle"/>, there is no "default" shared instance here, since these values are
    /// inherently specific to the box that owns them (they read <see cref="Owner"/>'s <see cref="CssBox.ParentBox"/>
    /// chain and <see cref="CssBox.HtmlContainer"/>, not just its own <see cref="ComputedStyle"/>).
    /// <para>
    /// Layout-engine output (<c>Location</c>, <c>Size</c>, <c>Bounds</c>, etc.) is NOT here - those are
    /// assigned directly by the layout algorithm rather than calculated from <see cref="ComputedStyle"/>,
    /// so they remain plain members on <see cref="CssBox"/>.
    /// </para>
    /// </summary>
    internal sealed record DerivedStyle(StyleCarrier Owner) : IFontMetricSource
    {
        // The layout and paint helpers below are written over a box; the values derived for a carrier that has none are the ones that need no layout.
        private CssBox Box => (CssBox)Owner;

        private ComputedStyle Style => Owner.ComputedStyle;

        private PaintExtras? _paint;
        private BorderColorCache? _borderColors;
        private ShapingExtras? _shaping;

        /// <summary>Whether the paint-side caches (border colors, outline, radii, transform, ...) have been allocated.</summary>
        internal bool HasPaintExtras => _paint is not null;

        /// <summary>Whether the text-shaping caches have been allocated.</summary>
        internal bool HasShapingExtras => _shaping is not null;

        private PaintExtras Paint => _paint ??= new PaintExtras();
        private BorderColorCache BorderColors => _borderColors ??= new BorderColorCache();
        private ShapingExtras Shaping => _shaping ??= new ShapingExtras();

        /// <summary>
        /// The four border colors, for a box that paints a border. Held apart from <see cref="PaintExtras"/>: a table cell reads them
        /// and nothing else of that, and its other caches (outline, radii, transform, column rule) are several times their size.
        /// </summary>
        internal sealed class BorderColorCache
        {
            internal PaintColor _top = PaintColor.Empty;
            internal PaintColor _right = PaintColor.Empty;
            internal PaintColor _bottom = PaintColor.Empty;
            internal PaintColor _left = PaintColor.Empty;
        }

        /// <summary>The paint-side caches most boxes never touch (outline, radii, transform, column rule), held apart so a box without them does not carry the space.</summary>
        internal sealed class PaintExtras
        {
            internal double _actualColumnRuleWidth = double.NaN;
            internal PaintColor _actualColumnRuleColor = PaintColor.Empty;
            internal double _actualOutlineWidth = double.NaN;
            internal PaintColor _actualOutlineColor = PaintColor.Empty;
            internal double _actualOutlineOffset = double.NaN;
            internal double _actualBorderTopLeftRadiusX = double.NaN;
            internal double _actualBorderTopLeftRadiusY = double.NaN;
            internal double _actualBorderTopRightRadiusX = double.NaN;
            internal double _actualBorderTopRightRadiusY = double.NaN;
            internal double _actualBorderBottomRightRadiusX = double.NaN;
            internal double _actualBorderBottomRightRadiusY = double.NaN;
            internal double _actualBorderBottomLeftRadiusX = double.NaN;
            internal double _actualBorderBottomLeftRadiusY = double.NaN;
            internal bool _actualTransformComputed;
            internal Matrix3x2 _actualTransformMatrix;
            internal Matrix4x4? _actualTransform4;
            internal bool? _hasTransform;
            internal double _actualPerspective = double.NaN;
        }

        /// <summary>The text-shaping caches only a box that shapes text touches, held apart for the same reason.</summary>
        internal sealed class ShapingExtras
        {
            internal LigatureSet? _actualFontVariantLigatures;
            internal CapsMode? _actualFontVariantCaps;
            internal SubSuperMode? _actualFontVariantPosition;
            internal NumeralSet? _actualFontVariantNumeric;
            internal EastAsianSet? _actualFontVariantEastAsian;
            internal IReadOnlyList<(string Tag, int Value)>? _actualFontFeatureSettings;
            internal IReadOnlyList<(string Tag, int Value)>? _actualFontVariantAlternates;
            internal bool? _actualFontKerning;
            internal ShapeSettings? _actualTextShapingFeatures;
            internal Font? _smallCapsFont;
            internal bool _subSuperscriptSynthesisResolved;
            internal (double SizeScale, double BaselineShift)? _subSuperscriptSynthesis;
            internal Font? _subSuperscriptFont;
            internal Dictionary<(int Codepoint, double Scale, EmojiPresentation Presentation), Font>? _codepointFontCache;
            internal double?[]? _fontRatioCache;
            internal FontPalette? _actualFontPalette;
            internal bool _actualFontPaletteResolved;
        }


        #region Border widths

        private double _actualBorderTopWidth = double.NaN;
        private double _actualBorderRightWidth = double.NaN;
        private double _actualBorderBottomWidth = double.NaN;
        private double _actualBorderLeftWidth = double.NaN;

        public double ActualBorderTopWidth
        {
            get
            {
                if (!double.IsNaN(_actualBorderTopWidth)) return _actualBorderTopWidth;

                _actualBorderTopWidth = CssValueParser.GetActualBorderWidth(Style.Border.BorderTopWidth, Box);
                if (Style.Border.BorderTopStyle.Value is LineStyle.None or LineStyle.Hidden)
                    _actualBorderTopWidth = 0f;

                return _actualBorderTopWidth;
            }
        }

        public double ActualBorderRightWidth
        {
            get
            {
                if (!double.IsNaN(_actualBorderRightWidth)) return _actualBorderRightWidth;

                _actualBorderRightWidth = CssValueParser.GetActualBorderWidth(Style.Border.BorderRightWidth, Box);
                if (Style.Border.BorderRightStyle.Value is LineStyle.None or LineStyle.Hidden)
                    _actualBorderRightWidth = 0f;

                return _actualBorderRightWidth;
            }
        }

        public double ActualBorderBottomWidth
        {
            get
            {
                if (!double.IsNaN(_actualBorderBottomWidth)) return _actualBorderBottomWidth;

                _actualBorderBottomWidth = CssValueParser.GetActualBorderWidth(Style.Border.BorderBottomWidth, Box);
                if (Style.Border.BorderBottomStyle.Value is LineStyle.None or LineStyle.Hidden)
                    _actualBorderBottomWidth = 0f;

                return _actualBorderBottomWidth;
            }
        }

        public double ActualBorderLeftWidth
        {
            get
            {
                if (!double.IsNaN(_actualBorderLeftWidth)) return _actualBorderLeftWidth;

                _actualBorderLeftWidth = CssValueParser.GetActualBorderWidth(Style.Border.BorderLeftWidth, Box);
                if (Style.Border.BorderLeftStyle.Value is LineStyle.None or LineStyle.Hidden)
                    _actualBorderLeftWidth = 0f;

                return _actualBorderLeftWidth;
            }
        }

        /// <summary>Actual column-rule width (the line drawn between columns in a multi-column container).</summary>
        public double ActualColumnRuleWidth
        {
            get
            {
                if (!double.IsNaN(Paint._actualColumnRuleWidth)) return Paint._actualColumnRuleWidth;

                Paint._actualColumnRuleWidth = CssValueParser.GetActualBorderWidth(Style.MultiColumn.ColumnRuleWidth, Box);
                if (Style.MultiColumn.ColumnRuleStyle.Value is LineStyle.None or LineStyle.Hidden)
                    Paint._actualColumnRuleWidth = 0f;

                return Paint._actualColumnRuleWidth;
            }
        }

        /// <summary>
        /// The declared border width CSS 2.1 §17.6.2 resolution itself needs as an input - deliberately
        /// bypassing <see cref="_actualBorderTopWidth"/>'s cache, which <see cref="SetCollapsedUsedBorderWidths"/>
        /// overwrites with the box-model *used* half-width and does not restore while the table stays
        /// collapsed. Every §17.6.2 candidate reads this instead, including
        /// <see cref="CollapsedBorderModel.Resolve"/>'s own: a resolution is that override's *input*, so
        /// reading the cache feeds the previous resolution's output back in - harmless on a table's
        /// first layout pass, and a silent halving on every pass after it (<c>ShrinkToFit</c>, a §4.3
        /// relocation and a per-page-width reflow all re-enter the engine over the same boxes).
        /// </summary>
        internal double NaturalBorderTopWidth =>
            Style.Border.BorderTopStyle.Value is LineStyle.None or LineStyle.Hidden
                ? 0d : CssValueParser.GetActualBorderWidth(Style.Border.BorderTopWidth, Box);

        internal double NaturalBorderRightWidth =>
            Style.Border.BorderRightStyle.Value is LineStyle.None or LineStyle.Hidden
                ? 0d : CssValueParser.GetActualBorderWidth(Style.Border.BorderRightWidth, Box);

        internal double NaturalBorderBottomWidth =>
            Style.Border.BorderBottomStyle.Value is LineStyle.None or LineStyle.Hidden
                ? 0d : CssValueParser.GetActualBorderWidth(Style.Border.BorderBottomWidth, Box);

        internal double NaturalBorderLeftWidth =>
            Style.Border.BorderLeftStyle.Value is LineStyle.None or LineStyle.Hidden
                ? 0d : CssValueParser.GetActualBorderWidth(Style.Border.BorderLeftWidth, Box);

        internal void InvalidateBorderTopWidth() { if (!_hasCollapsedUsedBorderWidths) _actualBorderTopWidth = double.NaN; }
        internal void InvalidateBorderRightWidth() { if (!_hasCollapsedUsedBorderWidths) _actualBorderRightWidth = double.NaN; }
        internal void InvalidateBorderBottomWidth() { if (!_hasCollapsedUsedBorderWidths) _actualBorderBottomWidth = double.NaN; }
        internal void InvalidateBorderLeftWidth() { if (!_hasCollapsedUsedBorderWidths) _actualBorderLeftWidth = double.NaN; }

        private bool _hasCollapsedUsedBorderWidths;

        /// <summary>
        /// States this box's <i>used</i> border widths under CSS 2.1 §17.6.2's collapsing model - half the
        /// resolved grid-line width on each edge, rather than the box's own computed <c>border-*-width</c>
        /// (which <see cref="CollapsedBorderModel"/> still needs to read as a resolver *input*, so this
        /// overrides the derived <c>Actual*Width</c> family only, never the declared style itself). Every
        /// existing reader of <c>ActualBorderTopWidth</c>/etc - <c>ClientLeft</c>/<c>ClientTop</c>, content
        /// insets, <c>GetAvailableCellWidth</c>, <c>GetWidthSum</c> - then sees the used value with no
        /// call-site change. Set once per table per layout pass by <c>CssLayoutEngineTable</c>, before any
        /// cell is measured or laid out; <see cref="InvalidateBorderTopWidth"/> and its three siblings
        /// become no-ops while this is active, so an incidental style re-application mid-pass cannot wipe
        /// a stated value back to "recompute from the declared border".
        /// </summary>
        internal void SetCollapsedUsedBorderWidths(double top, double right, double bottom, double left)
        {
            _actualBorderTopWidth = top;
            _actualBorderRightWidth = right;
            _actualBorderBottomWidth = bottom;
            _actualBorderLeftWidth = left;
            _hasCollapsedUsedBorderWidths = true;
        }

        /// <summary>Undoes <see cref="SetCollapsedUsedBorderWidths"/> - called on every box that no longer participates in a collapsed table (or never did), so its border widths resolve normally again.</summary>
        internal void ClearCollapsedUsedBorderWidths()
        {
            _hasCollapsedUsedBorderWidths = false;
            _actualBorderTopWidth = double.NaN;
            _actualBorderRightWidth = double.NaN;
            _actualBorderBottomWidth = double.NaN;
            _actualBorderLeftWidth = double.NaN;
        }

        #endregion

        #region Border colors


        public PaintColor ActualBorderTopColor
        {
            get
            {
                if (BorderColors._top.IsEmpty)
                    BorderColors._top = ResolveBorderSideColor(Style.Border.BorderTopColor, Style.Border.BorderTopStyle.Value);
                return ForcedColorsAdjuster.Border(Box, BorderColors._top);
            }
        }

        public PaintColor ActualBorderRightColor
        {
            get
            {
                if (BorderColors._right.IsEmpty)
                    BorderColors._right = ResolveBorderSideColor(Style.Border.BorderRightColor, Style.Border.BorderRightStyle.Value);
                return ForcedColorsAdjuster.Border(Box, BorderColors._right);
            }
        }

        public PaintColor ActualBorderBottomColor
        {
            get
            {
                if (BorderColors._bottom.IsEmpty)
                    BorderColors._bottom = ResolveBorderSideColor(Style.Border.BorderBottomColor, Style.Border.BorderBottomStyle.Value);
                return ForcedColorsAdjuster.Border(Box, BorderColors._bottom);
            }
        }

        public PaintColor ActualBorderLeftColor
        {
            get
            {
                if (BorderColors._left.IsEmpty)
                    BorderColors._left = ResolveBorderSideColor(Style.Border.BorderLeftColor, Style.Border.BorderLeftStyle.Value);
                return ForcedColorsAdjuster.Border(Box, BorderColors._left);
            }
        }

        /// <summary>
        /// One border side's <em>used</em> color. <c>currentcolor</c> is deliberately still unresolved
        /// in <see cref="ComputedStyle"/> for the four border longhands - unlike every other color
        /// property, which <c>CssUtils.ApplyCurrentColor</c> substitutes in place during the cascade -
        /// so it is resolved here, per box, against that box's own <c>color</c>.
        /// </summary>
        /// <remarks>
        /// Two reasons it has to be this way round rather than resolved into the cascade like the rest.
        /// <para>
        /// A bevelled side does not resolve to <c>color</c> at all: it resolves to
        /// <see cref="BorderBevelColors.CurrentColorBase"/>, a fixed light grey, everywhere except on a
        /// table display type (issue #1226 - see that field for the measurements). That is a
        /// <em>used</em> value in Blink too, which is why <c>getComputedStyle</c> there still reports
        /// the unsubstituted color.
        /// </para>
        /// <para>
        /// And what a child inherits through <c>border-color: inherit</c> is the computed value, which
        /// is still <c>currentcolor</c> - so the child resolves it against <em>its own</em> color, not
        /// the parent's. Substituting during the cascade broke exactly that: the child inherited the
        /// parent's already-resolved color, so a solid child of a bevelled parent inherited the light
        /// grey and painted a near-invisible border, and before that it inherited the parent's text
        /// color where a browser uses the child's.
        /// </para>
        /// </remarks>
        private PaintColor ResolveBorderSideColor(string colorValue, LineStyle lineStyle)
        {
            if (CssValueParser.HasNestedCurrentColor(colorValue))
                return Owner.HtmlContainer!.CssParser.ParseColor(colorValue, ActualColor);

            if (!Keywords.CurrentColor.Equals(colorValue, StringComparison.OrdinalIgnoreCase))
                return Owner.GetActualColor(colorValue);

            return BorderBevelColors.IsBeveled(lineStyle) && !IsTableDisplay(ActualDisplay)
                ? BorderBevelColors.CurrentColorBase
                : ActualColor;
        }

        /// <summary>
        /// Whether <paramref name="display"/> is one of css-tables-3's table display types, which Blink
        /// exempts from <see cref="BorderBevelColors.CurrentColorBase"/>. Confirmed against Chrome 153
        /// for all ten: a <c>display: table</c> box with <c>border: 20px inset; color: red</c> paints a
        /// shaded red, while the same declaration on <c>block</c>/<c>inline-block</c>/<c>flex</c>/
        /// <c>grid</c>/<c>list-item</c> paints the two greys. Asked of <see cref="ActualDisplay"/>, not
        /// the cascaded <c>display</c>, because Blink consults a ComputedStyle that CSS Display 3 §2.7
        /// has already blockified - a floated table-cell is a block by then and loses the exemption.
        /// </summary>
        private static bool IsTableDisplay(string display) =>
            display is Keywords.Table or Keywords.InlineTable or Keywords.TableCaption
                or Keywords.TableCell or Keywords.TableColumn or Keywords.TableColumnGroup
                or Keywords.TableFooterGroup or Keywords.TableHeaderGroup or Keywords.TableRow
                or Keywords.TableRowGroup;

        /// <summary>Actual column-rule color (the line drawn between columns in a multi-column container).</summary>
        public PaintColor ActualColumnRuleColor
        {
            get
            {
                if (Paint._actualColumnRuleColor.IsEmpty) Paint._actualColumnRuleColor = Owner.GetActualColor(Style.MultiColumn.ColumnRuleColor);
                return ForcedColorsAdjuster.Line(Box, Paint._actualColumnRuleColor);
            }
        }

        internal void InvalidateBorderTopColor()
        {
            if (_borderColors is { } borderColors)
            {
                borderColors._top = PaintColor.Empty;
            }
        }
        internal void InvalidateBorderRightColor()
        {
            if (_borderColors is { } borderColors)
            {
                borderColors._right = PaintColor.Empty;
            }
        }
        internal void InvalidateBorderBottomColor()
        {
            if (_borderColors is { } borderColors)
            {
                borderColors._bottom = PaintColor.Empty;
            }
        }
        internal void InvalidateBorderLeftColor()
        {
            if (_borderColors is { } borderColors)
            {
                borderColors._left = PaintColor.Empty;
            }
        }

        #endregion

        #region Outline


        public double ActualOutlineWidth
        {
            get
            {
                if (!double.IsNaN(Paint._actualOutlineWidth)) return Paint._actualOutlineWidth;

                Paint._actualOutlineWidth = CssValueParser.GetActualBorderWidth(Style.Border.OutlineWidth, Box);
                if (Style.Border.OutlineStyle.Value == OutlineStyle.None)
                    Paint._actualOutlineWidth = 0f;

                return Paint._actualOutlineWidth;
            }
        }

        /// <summary>
        /// Unaware of the legacy <c>invert</c> keyword by design - <c>OutlineDrawHandler</c> checks the
        /// raw <see cref="StyleCarrier.OutlineColor"/> string for <c>"invert"</c> itself and bypasses this
        /// property entirely in that case, painting via a PDF blend mode instead of a resolved color.
        /// </summary>
        public PaintColor ActualOutlineColor
        {
            get
            {
                if (Paint._actualOutlineColor.IsEmpty) Paint._actualOutlineColor = Owner.GetActualColor(Style.Border.OutlineColor);
                return ForcedColorsAdjuster.Line(Box, Paint._actualOutlineColor);
            }
        }

        public double ActualOutlineOffset
        {
            get
            {
                if (!double.IsNaN(Paint._actualOutlineOffset)) return Paint._actualOutlineOffset;
                Paint._actualOutlineOffset = CssValueParser.ParseLength(Style.Border.OutlineOffset, 0, Owner);
                return Paint._actualOutlineOffset;
            }
        }

        internal void InvalidateOutlineWidth()
        {
            if (_paint is { } paintExtras)
            {
                paintExtras._actualOutlineWidth = double.NaN;
            }
        }
        internal void InvalidateOutlineColor()
        {
            if (_paint is { } paintExtras)
            {
                paintExtras._actualOutlineColor = PaintColor.Empty;
            }
        }
        internal void InvalidateOutlineOffset()
        {
            if (_paint is { } paintExtras)
            {
                paintExtras._actualOutlineOffset = double.NaN;
            }
        }

        #endregion

        #region Border radii


        public double ActualBorderTopLeftRadiusX
        {
            get
            {
                if (double.IsNaN(Paint._actualBorderTopLeftRadiusX))
                    Paint._actualBorderTopLeftRadiusX = CssValueParser.ParseLength(FirstCssValue(Style.Border.BorderTopLeftRadius), Box.ActualBoxSizingWidth, Box);
                return Paint._actualBorderTopLeftRadiusX;
            }
        }

        public double ActualBorderTopLeftRadiusY
        {
            get
            {
                if (double.IsNaN(Paint._actualBorderTopLeftRadiusY))
                    Paint._actualBorderTopLeftRadiusY = CssValueParser.ParseLength(SecondCssValue(Style.Border.BorderTopLeftRadius), Box.ActualBoxSizingHeight, Box);
                return Paint._actualBorderTopLeftRadiusY;
            }
        }

        public double ActualBorderTopRightRadiusX
        {
            get
            {
                if (double.IsNaN(Paint._actualBorderTopRightRadiusX))
                    Paint._actualBorderTopRightRadiusX = CssValueParser.ParseLength(FirstCssValue(Style.Border.BorderTopRightRadius), Box.ActualBoxSizingWidth, Box);
                return Paint._actualBorderTopRightRadiusX;
            }
        }

        public double ActualBorderTopRightRadiusY
        {
            get
            {
                if (double.IsNaN(Paint._actualBorderTopRightRadiusY))
                    Paint._actualBorderTopRightRadiusY = CssValueParser.ParseLength(SecondCssValue(Style.Border.BorderTopRightRadius), Box.ActualBoxSizingHeight, Box);
                return Paint._actualBorderTopRightRadiusY;
            }
        }

        public double ActualBorderBottomRightRadiusX
        {
            get
            {
                if (double.IsNaN(Paint._actualBorderBottomRightRadiusX))
                    Paint._actualBorderBottomRightRadiusX = CssValueParser.ParseLength(FirstCssValue(Style.Border.BorderBottomRightRadius), Box.ActualBoxSizingWidth, Box);
                return Paint._actualBorderBottomRightRadiusX;
            }
        }

        public double ActualBorderBottomRightRadiusY
        {
            get
            {
                if (double.IsNaN(Paint._actualBorderBottomRightRadiusY))
                    Paint._actualBorderBottomRightRadiusY = CssValueParser.ParseLength(SecondCssValue(Style.Border.BorderBottomRightRadius), Box.ActualBoxSizingHeight, Box);
                return Paint._actualBorderBottomRightRadiusY;
            }
        }

        public double ActualBorderBottomLeftRadiusX
        {
            get
            {
                if (double.IsNaN(Paint._actualBorderBottomLeftRadiusX))
                    Paint._actualBorderBottomLeftRadiusX = CssValueParser.ParseLength(FirstCssValue(Style.Border.BorderBottomLeftRadius), Box.ActualBoxSizingWidth, Box);
                return Paint._actualBorderBottomLeftRadiusX;
            }
        }

        public double ActualBorderBottomLeftRadiusY
        {
            get
            {
                if (double.IsNaN(Paint._actualBorderBottomLeftRadiusY))
                    Paint._actualBorderBottomLeftRadiusY = CssValueParser.ParseLength(SecondCssValue(Style.Border.BorderBottomLeftRadius), Box.ActualBoxSizingHeight, Box);
                return Paint._actualBorderBottomLeftRadiusY;
            }
        }

        internal void InvalidateBorderTopLeftRadius()
        {
            if (_paint is { } paintExtras)
            {
                paintExtras._actualBorderTopLeftRadiusX = double.NaN;
                paintExtras._actualBorderTopLeftRadiusY = double.NaN;
            }
        }

        internal void InvalidateBorderTopRightRadius()
        {
            if (_paint is { } paintExtras)
            {
                paintExtras._actualBorderTopRightRadiusX = double.NaN;
                paintExtras._actualBorderTopRightRadiusY = double.NaN;
            }
        }

        internal void InvalidateBorderBottomRightRadius()
        {
            if (_paint is { } paintExtras)
            {
                paintExtras._actualBorderBottomRightRadiusX = double.NaN;
                paintExtras._actualBorderBottomRightRadiusY = double.NaN;
            }
        }

        internal void InvalidateBorderBottomLeftRadius()
        {
            if (_paint is { } paintExtras)
            {
                paintExtras._actualBorderBottomLeftRadiusX = double.NaN;
                paintExtras._actualBorderBottomLeftRadiusY = double.NaN;
            }
        }

        private static bool ContainsWhitespace(string value)
        {
            foreach (var c in value)
            {
                if (char.IsWhiteSpace(c)) return true;
            }

            return false;
        }

        // Returns the first top-level-whitespace-delimited token in a CSS value string (paren-depth-aware,
        // so a calc()/min()/max()/clamp() value's internal spaces aren't mistaken for the delimiter).
        private static string FirstCssValue(string value)
        {
            // One value with no whitespace (`0`, `8px`: nearly every radius) is its own first token.
            if (!ContainsWhitespace(value)) return value;

            using var tokens = CssValueParser.SplitTopLevelWhitespace(value).GetEnumerator();
            return tokens.MoveNext() ? tokens.Current : value;
        }

        // Returns the second top-level-whitespace-delimited token, or the first if there is no second
        // (spec: omitted v-radius = h-radius).
        private static string SecondCssValue(string value)
        {
            if (!ContainsWhitespace(value)) return value;

            var tokens = new List<string>(CssValueParser.SplitTopLevelWhitespace(value));
            return tokens.Count > 1 ? tokens[1] : value;
        }

        /// <summary>
        /// Computes overlap-reduced radii for the given rendering rectangle, per the corner-overlap
        /// algorithm in <see href="https://www.w3.org/TR/css-backgrounds-3/#corner-overlap">CSS
        /// Backgrounds and Borders Module Level 3 §4</see>: a single factor f - the minimum, across all
        /// four edges, of that edge's length divided by the sum of the two corner radii on it - is
        /// applied uniformly to every corner's x AND y radius. A per-axis factor (reducing all x radii
        /// by one factor and all y radii by another, independently) is spec-incorrect: for a radius far
        /// more overconstrained on one axis than the other (e.g. `border-radius: 999px` on a short,
        /// wide box), it stretches what should be a circular corner into a near-degenerate ellipse.
        /// </summary>
        internal BorderRadii ComputeRadii(Rect rect)
        {
            double tlX = ActualBorderTopLeftRadiusX, tlY = ActualBorderTopLeftRadiusY;
            double trX = ActualBorderTopRightRadiusX, trY = ActualBorderTopRightRadiusY;
            double brX = ActualBorderBottomRightRadiusX, brY = ActualBorderBottomRightRadiusY;
            double blX = ActualBorderBottomLeftRadiusX, blY = ActualBorderBottomLeftRadiusY;

            return ApplyCornerOverlap(rect, tlX, tlY, trX, trY, brX, brY, blX, blY)
                .WithShapes(CornerShapeK(Style.Border.CornerTopLeftShape), CornerShapeK(Style.Border.CornerTopRightShape),
                    CornerShapeK(Style.Border.CornerBottomRightShape), CornerShapeK(Style.Border.CornerBottomLeftShape));
        }

        // css-borders-4 §3.7: the corner-shape longhand as its superellipse parameter; the initial value is round (K = 1).
        private static double CornerShapeK(string? value) => CornerShapeGrammar.ParseK(value ?? CornerShapeGrammar.Initial);

        /// <summary>
        /// Computes overlap-reduced radii for a box's padding edge or content edge, per
        /// <see href="https://www.w3.org/TR/css-backgrounds-3/#corner-clipping">CSS Backgrounds and
        /// Borders Module Level 3 §5.5 (Corner Clipping)</see>: "The padding edge (inner border) radius
        /// is the outer border radius minus the corresponding border thickness. In the case where this
        /// results in a negative value, the inner radius is zero." (For the content edge, the caller
        /// additionally folds the padding widths into <paramref name="insetLeft"/>/etc.)
        /// <para>
        /// This composes with, rather than replaces, the corner-overlap algorithm <see cref="ComputeRadii"/>
        /// already applies: first the box's own declared radii are overlap-reduced against
        /// <paramref name="borderBoxRect"/> to get the "outer" (used, border-box) radius per §4 - the same
        /// value a border-box caller of <see cref="ComputeRadii"/> would get - then each corner's X/Y
        /// component is reduced by the border (and, for the content edge, padding) thickness on its
        /// adjacent edge, clamped to zero. The result is overlap-reduced a second time against
        /// <paramref name="innerRect"/>'s own (smaller) dimensions, since subtracting a constant width can
        /// still leave two adjacent corner radii summing to more than a short inner edge.
        /// </para>
        /// </summary>
        /// <param name="borderBoxRect">the box's own border box, used to resolve the outer (used) radius</param>
        /// <param name="innerRect">the padding-edge or content-edge rectangle the reduced radii apply to</param>
        /// <param name="insetLeft">border-left width (plus padding-left for the content edge)</param>
        /// <param name="insetTop">border-top width (plus padding-top for the content edge)</param>
        /// <param name="insetRight">border-right width (plus padding-right for the content edge)</param>
        /// <param name="insetBottom">border-bottom width (plus padding-bottom for the content edge)</param>
        internal BorderRadii ComputeInnerRadii(Rect borderBoxRect, Rect innerRect,
            double insetLeft, double insetTop, double insetRight, double insetBottom)
        {
            var outer = ComputeRadii(borderBoxRect);

            double tlX = Math.Max(0, outer.TLX - insetLeft), tlY = Math.Max(0, outer.TLY - insetTop);
            double trX = Math.Max(0, outer.TRX - insetRight), trY = Math.Max(0, outer.TRY - insetTop);
            double brX = Math.Max(0, outer.BRX - insetRight), brY = Math.Max(0, outer.BRY - insetBottom);
            double blX = Math.Max(0, outer.BLX - insetLeft), blY = Math.Max(0, outer.BLY - insetBottom);

            return ApplyCornerOverlap(innerRect, tlX, tlY, trX, trY, brX, brY, blX, blY).WithShapes(outer.KTL, outer.KTR, outer.KBR, outer.KBL);
        }

        /// <summary>
        /// The corner-overlap algorithm itself (<see href="https://www.w3.org/TR/css-backgrounds-3/#corner-overlap">
        /// CSS Backgrounds and Borders Module Level 3 §4</see>): a single factor f - the minimum, across
        /// all four edges, of that edge's length divided by the sum of the two corner radii on it - is
        /// applied uniformly to every corner's x AND y radius. Shared by <see cref="ComputeRadii"/> (the
        /// box's own declared radii) and <see cref="ComputeInnerRadii"/> (an already inner-reduced set of
        /// radii, re-clamped against the smaller inner rectangle) so the two never derive their own,
        /// possibly-drifting copy of the same reduction. Also called directly by
        /// <see cref="Utils.CssClipPathResolver"/> for an <c>inset(... round &lt;border-radius&gt;)</c>
        /// clip shape's own corner radii, which need the identical reduction against the inset
        /// rectangle but aren't a box's declared <c>border-radius</c> at all.
        /// </summary>
        internal static BorderRadii ApplyCornerOverlap(Rect rect,
            double tlX, double tlY, double trX, double trY,
            double brX, double brY, double blX, double blY)
        {
            double fTop = tlX + trX > 0 && rect.Width > 0 ? rect.Width / (tlX + trX) : 1.0;
            double fBottom = blX + brX > 0 && rect.Width > 0 ? rect.Width / (blX + brX) : 1.0;
            double fLeft = tlY + blY > 0 && rect.Height > 0 ? rect.Height / (tlY + blY) : 1.0;
            double fRight = trY + brY > 0 && rect.Height > 0 ? rect.Height / (trY + brY) : 1.0;

            double f = Math.Min(1.0, Math.Min(Math.Min(fTop, fBottom), Math.Min(fLeft, fRight)));

            return new BorderRadii(tlX * f, tlY * f, trX * f, trY * f,
                brX * f, brY * f, blX * f, blY * f);
        }

        /// <summary>Whether at least one of the box's corners is rounded.</summary>
        public bool IsRounded =>
            ActualBorderTopLeftRadiusX > 0 || ActualBorderTopLeftRadiusY > 0 ||
            ActualBorderTopRightRadiusX > 0 || ActualBorderTopRightRadiusY > 0 ||
            ActualBorderBottomRightRadiusX > 0 || ActualBorderBottomRightRadiusY > 0 ||
            ActualBorderBottomLeftRadiusX > 0 || ActualBorderBottomLeftRadiusY > 0;

        #endregion

        #region Padding, border-spacing

        private double _actualPaddingTop = double.NaN;
        private double _actualPaddingRight = double.NaN;
        private double _actualPaddingBottom = double.NaN;
        private double _actualPaddingLeft = double.NaN;
        private double _actualBorderSpacingHorizontal = double.NaN;
        private double _actualBorderSpacingVertical = double.NaN;

        /// <summary>
        /// CSS Box 3 (padding): a percentage refers to the width of the containing block, on all four sides - the same
        /// basis the margins use, not this box's own (still unresolved) width. A value holding a percentage is not
        /// cached: the containing block may not have its width yet when it is first read.
        /// </summary>
        private double ResolvePadding(string value, ref double cache)
        {
            if (!Owner.PaddingApplies) return 0;

            // Only a percentage needs the containing block's width, and reading it for every padding would recurse:
            // that width is itself the containing block's size minus the containing block's padding.
            if (!value.Contains('%'))
                return cache = CssValueParser.ParseLength(value, 0, Owner);

            return CssValueParser.ParseLength(value, ContainingBlockInlineSize(Box.ContainingBlock), Box);
        }

        /// <summary>
        /// The inline size of <paramref name="block"/>'s content box, which a percentage padding refers to (CSS Box 3: the
        /// "logical width" of the containing block). In a vertical writing mode that is the block's height, which its own
        /// declared height supplies; an undeclared one is as tall as it is laid out so far.
        /// </summary>
        private static double ContainingBlockInlineSize(CssBox block)
        {
            if (!block.WritingMode.Value.IsVertical())
                return block.AvailableWidth;

            var height = CssLayoutEngine.ResolveDefiniteHeightValue(block) ?? block.ActualBoxSizingHeight;
            return Math.Max(0, height - block.ActualBorderTopWidth - block.ActualBorderBottomWidth
                               - block.ActualPaddingTop - block.ActualPaddingBottom);
        }

        public double ActualPaddingTop
        {
            get
            {
                if (double.IsNaN(_actualPaddingTop))
                    return ResolvePadding(Style.BoxModel.PaddingTop, ref _actualPaddingTop);
                return _actualPaddingTop;
            }
        }

        public double ActualPaddingRight
        {
            get
            {
                if (double.IsNaN(_actualPaddingRight))
                    return ResolvePadding(Style.BoxModel.PaddingRight, ref _actualPaddingRight);
                return _actualPaddingRight;
            }
        }

        public double ActualPaddingBottom
        {
            get
            {
                if (double.IsNaN(_actualPaddingBottom))
                    return ResolvePadding(Style.BoxModel.PaddingBottom, ref _actualPaddingBottom);
                return _actualPaddingBottom;
            }
        }

        public double ActualPaddingLeft
        {
            get
            {
                if (double.IsNaN(_actualPaddingLeft))
                    return ResolvePadding(Style.BoxModel.PaddingLeft, ref _actualPaddingLeft);
                return _actualPaddingLeft;
            }
        }

        /// <summary>Actual horizontal border spacing for tables.</summary>
        public double ActualBorderSpacingHorizontal
        {
            get
            {
                if (!double.IsNaN(_actualBorderSpacingHorizontal)) return _actualBorderSpacingHorizontal;

                // Paren-depth-aware split (not a naive regex length-search) so a calc()/min()/max()/clamp()
                // value's internal spaces aren't mistaken for the horizontal/vertical delimiter.
                var parts = new List<string>(CssValueParser.SplitTopLevelWhitespace(Style.Table.BorderSpacing));

                _actualBorderSpacingHorizontal = parts.Count > 0
                    ? CssValueParser.ParseLength(parts[0], 1, Owner)
                    : 0;

                return _actualBorderSpacingHorizontal;
            }
        }

        /// <summary>Actual vertical border spacing for tables.</summary>
        public double ActualBorderSpacingVertical
        {
            get
            {
                if (!double.IsNaN(_actualBorderSpacingVertical)) return _actualBorderSpacingVertical;

                var parts = new List<string>(CssValueParser.SplitTopLevelWhitespace(Style.Table.BorderSpacing));

                _actualBorderSpacingVertical = parts.Count switch
                {
                    0 => 0,
                    1 => CssValueParser.ParseLength(parts[0], 1, Owner),
                    _ => CssValueParser.ParseLength(parts[1], 1, Owner)
                };

                return _actualBorderSpacingVertical;
            }
        }

        internal void InvalidatePaddingTop() => _actualPaddingTop = double.NaN;
        internal void InvalidatePaddingRight() => _actualPaddingRight = double.NaN;
        internal void InvalidatePaddingBottom() => _actualPaddingBottom = double.NaN;
        internal void InvalidatePaddingLeft() => _actualPaddingLeft = double.NaN;

        #endregion

        #region Transform, opacity


        /// <summary>
        /// Lazily computes the combined 2D transform matrix for the <c>transform</c>/<c>transform-origin</c>
        /// properties, resolved against this box's own border-box size. Identity when Transform is "none"
        /// or unparsable. 3D transform functions are projected down to a 2D matrix - see CssValueParser.ParseTransform.
        /// </summary>
        public Matrix3x2 ActualTransformMatrix
        {
            get
            {
                // Nearly every box has no transform: answer without a cache (and so without the paint extras).
                if (_paint is not { _actualTransformComputed: true } && HasNoTransformValue) return Matrix3x2.Identity;

                if (!Paint._actualTransformComputed)
                {
                    var effects = Style.VisualEffects;
                    (Paint._actualTransformMatrix, Paint._actualTransform4) = IsTransformable
                        ? CssValueParser.ParseTransformFull(CssValueParser.EffectiveTransform(effects.Translate, effects.Rotate, effects.Scale, effects.Transform), effects.TransformOrigin, Box)
                        : (Matrix3x2.Identity, null);
                    Paint._actualTransformComputed = true;
                }
                return Paint._actualTransformMatrix;
            }
        }

        /// <summary>
        /// The 4x4 the 2D matrix above was projected from (transform origin baked in, box-local), or null when the box has no
        /// <c>transform</c>. Its z=0 restriction is a homography when it involves <c>perspective()</c> or a perspective the parent applies.
        /// </summary>
        public Matrix4x4? ActualTransform4
        {
            get
            {
                if (_paint is not { _actualTransformComputed: true } && HasNoTransformValue) return null;

                _ = ActualTransformMatrix;
                return Paint._actualTransform4;
            }
        }

        /// <summary>
        /// Whether <c>transform</c>, <c>perspective</c> and <c>transform-style</c> can apply to this box at all: CSS
        /// Transforms 1 §2 limits them to transformable elements - block-level and atomic inline-level boxes, and
        /// table rows, row groups, cells and captions - so a non-replaced <c>display: inline</c> box (a plain
        /// <c>&lt;span&gt;</c> or <c>&lt;a&gt;</c>) and a table column or column group ignore them, and neither paint
        /// transformed nor become a stacking context or a containing block because of them.
        /// <see cref="ActualDisplay"/> is already blockified for a float, which is what makes a floated span
        /// transformable. An inline box the parser rewrote to <c>block</c> only because it holds a block child
        /// (<see cref="CssBox.IsInlineBoxSplitByBlock"/>) is still an inline box, as in a browser. An
        /// <c>&lt;object&gt;</c> is replaced - so transformable - once its resource has resolved, which
        /// <c>CssBoxObject.EnsureResolved</c> settles when the box is measured, before its own layout. The answers
        /// derived from this are cached on first read; the only reader that runs during layout
        /// (<c>DomUtils.ClippingContainingBlockOf</c>) asks about ancestors that are already measured, and the rest run
        /// once layout has finished. A <c>&lt;video&gt;</c> is always replaced in a browser, though here it is a plain
        /// container until it has a <c>poster</c>, so it is counted regardless (its transform then applies to the inline
        /// container holding its fallback content).
        /// </summary>
        public bool IsTransformable =>
            Box is CssBoxVideo || MonolithicContent.IsReplaced(Box) || Box.FormulaOwner is not null
            || (ActualDisplay is not (Keywords.Inline or Keywords.TableColumn or Keywords.TableColumnGroup)
                && !Owner.IsInlineBoxSplitByBlock);

        /// <summary>True when this box has a non-identity CSS transform to apply at paint time.</summary>
        public bool IsTransformed => !ActualTransformMatrix.IsIdentity;

        /// <summary>
        /// True when the computed <c>transform</c> is anything other than <c>none</c>, identity matrices
        /// (<c>translateZ(0)</c>, <c>scale(1)</c>) included, on a box that <see cref="IsTransformable"/>. This, not
        /// <see cref="IsTransformed"/>, is what CSS Transforms 1 §2 keys the containing block for positioned
        /// descendants on.
        /// </summary>
        public bool HasTransform
        {
            get
            {
                // Cached: the stacking-context predicate asks this of every box from several places.
                if (_paint?._hasTransform is { } cached) return cached;
                if (HasNoTransformValue) return false;

                // Any of transform, translate, rotate and scale that is not none counts, whatever it works out to (CSS Transforms 2 §3).
                var has = IsTransformable;
                Paint._hasTransform = has;
                return has;
            }
        }

        // Whether transform, translate, rotate and scale are all none: nearly every box, which is answered without a cache.
        private bool HasNoTransformValue =>
            IsNoneValue(Style.VisualEffects.Transform) && IsNoneValue(Style.VisualEffects.Translate)
            && IsNoneValue(Style.VisualEffects.Rotate) && IsNoneValue(Style.VisualEffects.Scale);



        /// <summary>The <c>perspective</c> distance this box gives its children, in layout units; 0 for <c>none</c>.</summary>
        private static bool IsNoneValue(string? value) =>
            string.IsNullOrWhiteSpace(value) || value.Trim().Equals(Keywords.None, StringComparison.OrdinalIgnoreCase);

        /// <summary>A distance under one CSS pixel is treated as one pixel (CSS Transforms 2 section 8); zero or less is no perspective at all.</summary>
        private static double ClampPerspective(double distance) => distance > 0 ? Math.Max(distance, Css.Length.PointsPerPx) : 0;

        public double ActualPerspective
        {
            get
            {
                if (_paint is null && IsNoneValue(Style.VisualEffects.Perspective)) return 0;

                if (double.IsNaN(Paint._actualPerspective))
                {
                    var value = Style.VisualEffects.Perspective;
                    Paint._actualPerspective = !IsTransformable || string.IsNullOrWhiteSpace(value) || value.Trim().Equals(Keywords.None, StringComparison.OrdinalIgnoreCase)
                        ? 0
                        : ClampPerspective(CssValueParser.ParseLength(value, 0, Owner));
                }

                return Paint._actualPerspective;
            }
        }

        /// <summary>The <c>perspective-origin</c> (the vanishing point), relative to this box's border box, in layout units.</summary>
        public (double X, double Y) ActualPerspectiveOrigin
        {
            get
            {
                var (x, y, _) = CssValueParser.ParseTransformOriginPublic(Style.VisualEffects.PerspectiveOrigin, Box);
                return (x, y);
            }
        }

        /// <summary>True when <c>backface-visibility: hidden</c> on a <see cref="IsTransformable"/> box: it is not painted while it faces away from the viewer.</summary>
        public bool IsBackfaceHidden =>
            Style.VisualEffects.BackfaceVisibility.Value == BackfaceVisibilityMode.Hidden && IsTransformable;

        /// <summary>True when the computed <c>transform-style</c> is <c>preserve-3d</c>. The <em>used</em> value also depends on the grouping properties that force <c>flat</c>: see <c>DomUtils.EstablishesPreserve3d</c>.</summary>
        public bool IsPreserve3dRequested =>
            Style.VisualEffects.TransformStyle.Value == TransformStyleMode.Preserve3d && IsTransformable;

        internal void InvalidateTransform()
        {
            if (_paint is { } paintExtras)
            {
                paintExtras._actualTransformComputed = false;
                paintExtras._hasTransform = null;
            }
        }

        internal void InvalidatePerspective()
        {
            if (_paint is { } paintExtras)
            {
                paintExtras._actualPerspective = double.NaN;
            }
        }

        private bool _actualOpacityComputed;
        private double _actualOpacity;

        /// <summary>
        /// Lazily computes the used value of the <c>opacity</c> property, clamped to [0, 1].
        /// An empty/unparsable value (or the initial "1") resolves to fully opaque.
        /// </summary>
        public double ActualOpacity
        {
            get
            {
                if (!_actualOpacityComputed)
                {
                    _actualOpacity = CssValueParser.TryParseAlphaValue(Style.VisualEffects.Opacity, out var opacity)
                        ? Math.Clamp(opacity, 0.0, 1.0)
                        : 1.0;
                    _actualOpacityComputed = true;
                }
                return _actualOpacity;
            }
        }

        /// <summary>True when this box's <c>opacity</c> is fully opaque - false when a group-opacity transparency-group composite is needed at paint time.</summary>
        public bool IsOpaque => ActualOpacity >= 1.0;

        internal void InvalidateOpacity() => _actualOpacityComputed = false;

        private static bool IsNoneOrEmpty(string? value)
        {
            var trimmed = (value ?? string.Empty).AsSpan().Trim();
            return trimmed.IsEmpty || trimmed.Equals(Keywords.None, StringComparison.OrdinalIgnoreCase);
        }

        // Nearly every box has no filter: one shared empty list instead of two per box.
        private static readonly List<FilterGrammar.FilterFunction> NoFilterFunctions = [];

        private bool _filterFunctionsComputed;
        private List<FilterGrammar.FilterFunction>? _filterFunctions;

        /// <summary>
        /// Lazily parses the used value of the <c>filter</c> property (Filter Effects Level 1 §3) into its
        /// ordered function list - empty for <c>none</c> or an unparsable value. Kept as the raw
        /// <see cref="FilterGrammar.FilterFunction"/> list (never pre-resolved
        /// <see cref="PeachDrawing.Core.ColorMatrix"/>es) for the same reason <see cref="BoxShadowGrammar"/>'s
        /// own layers stay raw text: <c>drop-shadow()</c>'s lengths still need box-relative resolution via
        /// <c>CssValueParser.ParseLength</c> against THIS box, which only the paint-time caller
        /// (<c>FragmentPainter.PaintFilterDropShadows</c>) can do.
        /// </summary>
        public IReadOnlyList<FilterGrammar.FilterFunction> ActualFilterFunctions
        {
            get
            {
                if (!_filterFunctionsComputed)
                {
                    var filter = Style.VisualEffects.Filter;

                    // `none` (and nothing at all) is the answer for nearly every box and needs no tokenizing: the same empty result.
                    if (IsNoneOrEmpty(filter))
                    {
                        _filterFunctions = null;
                    }
                    else
                    {
                        using var pooledTokens = CssValueParser.GetCssTokensPooled(filter);
                        List<Token> tokens = pooledTokens;
                        _filterFunctions = FilterGrammar.TryParse(tokens);
                    }
                    _filterFunctionsComputed = true;
                }
                return _filterFunctions ?? NoFilterFunctions;
            }
        }

        internal void InvalidateFilter() => _filterFunctionsComputed = false;

        private bool _backdropFilterFunctionsComputed;
        private List<FilterGrammar.FilterFunction>? _backdropFilterFunctions;

        /// <summary>
        /// Lazily parses the used value of <c>backdrop-filter</c> (Filter Effects Level 2 §3.1) into its ordered function list -
        /// empty for <c>none</c> or an unparsable value. The grammar is <c>filter</c>'s own.
        /// </summary>
        public IReadOnlyList<FilterGrammar.FilterFunction> ActualBackdropFilterFunctions
        {
            get
            {
                if (!_backdropFilterFunctionsComputed)
                {
                    var backdropFilter = Style.VisualEffects.BackdropFilter;

                    if (IsNoneOrEmpty(backdropFilter))
                    {
                        _backdropFilterFunctions = null;
                    }
                    else
                    {
                        using var pooledTokens = CssValueParser.GetCssTokensPooled(backdropFilter);
                        List<Token> tokens = pooledTokens;
                        _backdropFilterFunctions = FilterGrammar.TryParse(tokens);
                    }

                    _backdropFilterFunctionsComputed = true;
                }

                return _backdropFilterFunctions ?? NoFilterFunctions;
            }
        }

        internal void InvalidateBackdropFilter() => _backdropFilterFunctionsComputed = false;

        private bool _actualMixBlendModeComputed;
        private BlendMode _actualMixBlendMode;

        /// <summary>
        /// The used value of <c>mix-blend-mode</c>. <see cref="CssProperty{T}.Value"/> is
        /// <see cref="BlendMode"/>, not <c>BlendMode?</c> - <c>CssProperty&lt;T&gt;</c>'s own <c>T?</c> is
        /// erased to plain <c>T</c> for an unconstrained generic parameter (a real C# generics quirk: only
        /// a <c>where T : struct</c> constraint would make it genuinely <c>Nullable&lt;T&gt;</c>), so the
        /// CSS-wide-keyword/unresolved-<c>var()</c> case (where no real value was ever parsed) reads back
        /// as <c>default(BlendMode)</c> - which is <see cref="BlendMode.Normal"/>, since it's declared
        /// first - already the correct fail-open fallback with no explicit handling needed here.
        /// </summary>
        public BlendMode ActualMixBlendMode
        {
            get
            {
                if (!_actualMixBlendModeComputed)
                {
                    _actualMixBlendMode = Style.VisualEffects.MixBlendMode.Value;
                    _actualMixBlendModeComputed = true;
                }
                return _actualMixBlendMode;
            }
        }

        #endregion

        #region Word/letter spacing, text-indent

        /// <summary>The width of whitespace between words.</summary>
        private double _actualWordSpacing = double.NaN;

        /// <summary>The extra space added between each pair of adjacent characters.</summary>
        private double _actualLetterSpacing = double.NaN;

        private double _actualTextIndent = double.NaN;
        private bool _actualTextIndentHanging;
        private bool _actualTextIndentEachLine;

        public double ActualWordSpacing => _actualWordSpacing;
        public double ActualLetterSpacing => _actualLetterSpacing;

        /// <summary>
        /// The part of <see cref="ActualWordSpacing"/> the declared <c>word-spacing</c> adds, which also goes to every space and no-break space
        /// inside a word: preserved spaces and <c>&amp;nbsp;</c> (CSS Text 3 §7.1). Zero until <see cref="MeasureWordSpacing"/> runs.
        /// </summary>
        public double ActualAddedWordSpacing { get; private set; }

        /// <summary>Measures the width of whitespace between words (populates <see cref="ActualWordSpacing"/>).</summary>
        internal void MeasureWordSpacing(Canvas g)
        {
            if (!double.IsNaN(ActualWordSpacing)) return;

            // CssUtils.WhiteSpace already adds the declared word-spacing length itself (on top of the
            // whitespace glyph's own width) when WordSpacing isn't "normal" - a second addition here
            // used to double-count the declared value on top of that.
            _actualWordSpacing = CssUtils.WhiteSpace(g, Box);
            ActualAddedWordSpacing = CssUtils.AddedWordSpacing(Box);
        }

        /// <summary>
        /// Measures the extra space added between each pair of adjacent characters (populates
        /// <see cref="ActualLetterSpacing"/>). Unlike <see cref="MeasureWordSpacing"/>, there's no
        /// whitespace-glyph base width to add to - the base is always 0 for <c>normal</c>, so this
        /// needs no <see cref="Canvas"/>/font-metric input.
        /// </summary>
        internal void MeasureLetterSpacing()
        {
            if (!double.IsNaN(ActualLetterSpacing)) return;

            // A percentage is a fraction of the box's own font size (CSS Text 4 leaves the basis to the UA).
            // GetEmHeight() is in true points; the 100% basis is in layout units.
            var fontSizeBasis = FontSizeInLayoutUnits;

            _actualLetterSpacing = Style.Text.LetterSpacing.Value is { IsValue: true, Value: { } letterSpacing }
                ? CssValueParser.ParseLength(letterSpacing, fontSizeBasis, Owner)
                : 0;
        }

        /// <summary>
        /// Resolves <c>tab-size</c>'s (<see href="https://www.w3.org/TR/css-text-4/#tab-size-property">CSS
        /// Text 4 §3.6</see>) <c>&lt;number&gt; | &lt;length&gt;</c> grammar against <see cref="Owner"/>'s
        /// own raw cascaded string. Unlike <c>line-height</c>'s bare-number grammar (which multiplies the
        /// element's own font-size), a bare number here is a multiple of the *space glyph's* advance
        /// width - only known once the preserved tab's actual font is resolved - so this stops short of a
        /// final point value for that case: <c>IsNumber</c> true means <c>Value</c> is that raw
        /// multiplier, for <see cref="CssBox.MeasureWordsSize"/> (and its first-line-style siblings) to
        /// scale by the word's own measured space width; <c>IsNumber</c> false means <c>Value</c> is
        /// already a resolved absolute tab-stop width in points. <see cref="Owner"/>'s
        /// <see cref="StyleCarrier.TabSize"/> is only ever set through the cascade's own customValidator
        /// (css-properties.json's "tab-size" entry), which already re-checks this exact grammar, so
        /// <see cref="CssValueParser.TryParseLengthOrUnitless"/> parsing it here is not re-validated.
        /// </summary>
        internal (bool IsNumber, double Value) ResolvedTabSize
        {
            get
            {
                CssValueParser.TryParseLengthOrUnitless(Owner.TabSize, out var parsed);
                return parsed.IsUnitless
                    ? (true, parsed.Unitless!.Value)
                    : (false, CssValueParser.ParseLength(parsed.LengthOrCalc!.Value, 0, Owner));
            }
        }

        /// <summary>The length/percentage component of <c>text-indent</c>, resolved to layout units. Which
        /// line(s) it applies to depends on <see cref="ActualTextIndentHanging"/>/
        /// <see cref="ActualTextIndentEachLine"/> - see <c>CssLayoutEngine.GetLineTextIndent</c>.</summary>
        public double ActualTextIndent
        {
            get
            {
                EnsureTextIndentResolved();
                return _actualTextIndent;
            }
        }

        /// <summary>Whether <c>text-indent</c>'s <c>hanging</c> keyword was specified (CSS Text 3 §3).</summary>
        public bool ActualTextIndentHanging
        {
            get
            {
                EnsureTextIndentResolved();
                return _actualTextIndentHanging;
            }
        }

        /// <summary>Whether <c>text-indent</c>'s <c>each-line</c> keyword was specified (CSS Text 3 §3).</summary>
        public bool ActualTextIndentEachLine
        {
            get
            {
                EnsureTextIndentResolved();
                return _actualTextIndentEachLine;
            }
        }

        /// <summary>Resolves and caches <see cref="ActualTextIndent"/>/<see cref="ActualTextIndentHanging"/>/
        /// <see cref="ActualTextIndentEachLine"/> together, since they all come from one parse of the same
        /// <c>text-indent</c> value (<see cref="TextIndentGrammar"/>, shared with the CSS-OM layer that
        /// validated it at parse time).</summary>
        private void EnsureTextIndentResolved()
        {
            if (!double.IsNaN(_actualTextIndent)) return;

            // The initial `0` - nearly every box - is a zero indent with neither keyword, without tokenizing it.
            if (Style.Text.TextIndent.AsSpan().Trim().SequenceEqual("0"))
            {
                _actualTextIndent = 0;
                return;
            }

            using var pooledTokens = CssValueParser.GetCssTokensPooled(Style.Text.TextIndent);
            List<Token> tokens = pooledTokens;
            if (TextIndentGrammar.TryParse(tokens, out var length, out var hasHanging, out var hasEachLine))
            {
                _actualTextIndent = CssValueParser.ParseLength(length.Text, Box.Size.Width, Box);
                _actualTextIndentHanging = hasHanging;
                _actualTextIndentEachLine = hasEachLine;
            }
            else
            {
                _actualTextIndent = 0;
            }
        }

        #endregion

        #region PaintColor, background-color

        private PaintColor _actualColor = PaintColor.Empty;
        private PaintColor _actualBackgroundColor = PaintColor.Empty;

        public PaintColor ActualColor
        {
            get
            {
                if (_actualColor.IsEmpty) _actualColor = ResolveTextColor();
                return ForcedColorsAdjuster.Text(Box, _actualColor);
            }
        }

        /// <summary>
        /// The text colour before forced colours. Its initial value is <c>CanvasText</c> (CSS Color Adjust 1 section 2.2), black in a light colour scheme
        /// and white in a dark one; the cascade keeps the initial as the literal <c>black</c> (a written colour is normalised to <c>rgb()</c>), so a dark
        /// box whose colour is still that literal takes the dark <c>CanvasText</c>.
        /// </summary>
        private PaintColor ResolveTextColor()
        {
            var value = Style.Text.Color;
            if (UsesDarkColorScheme && string.Equals(value, "black", StringComparison.Ordinal))
            {
                var dark = PeachBrackets.Css.ColorSchemeScope.DarkCanvasText;
                return PaintColor.FromArgb(dark.A, dark.R, dark.G, dark.B);
            }

            return Owner.GetActualColor(value);
        }

        private sbyte _usesDarkColorScheme = -1;

        /// <summary>
        /// Whether this box's <em>used</em> <c>color-scheme</c> is dark (CSS Color Adjust 1 section 2.1): the computed list against the user's
        /// <c>prefers-color-scheme</c>. A document whose root declares none takes the one its <c>&lt;meta name="color-scheme"&gt;</c> names.
        /// </summary>
        public bool UsesDarkColorScheme
        {
            get
            {
                if (_usesDarkColorScheme < 0) _usesDarkColorScheme = (sbyte)(ComputeUsesDarkColorScheme() ? 1 : 0);

                return _usesDarkColorScheme == 1;
            }
        }

        /// <summary>Works out <see cref="UsesDarkColorScheme"/> from the style as it stands, without caching it.</summary>
        internal bool ComputeUsesDarkColorScheme()
        {
            var scheme = PeachBrackets.Css.ColorScheme.Parse(Style.Background.ColorScheme);
            if (scheme == PeachBrackets.Css.ColorScheme.Normal && Owner.HtmlContainer?.MetaColorScheme is { } meta)
                scheme = meta;

            var preferDark = Owner.HtmlContainer?.PreferredColorScheme == ColorSchemePreference.Dark;
            return scheme.UsesDark(preferDark);
        }

        internal void InvalidateColorScheme()
        {
            _usesDarkColorScheme = -1;
            _actualColor = PaintColor.Empty;
            _actualBackgroundColor = PaintColor.Empty;
        }

        public PaintColor ActualBackgroundColor
        {
            get
            {
                if (_actualBackgroundColor.IsEmpty) _actualBackgroundColor = Owner.GetActualColor(Style.Background.BackgroundColor);
                return ForcedColorsAdjuster.Background(Box, _actualBackgroundColor);
            }
        }

        internal void InvalidateColor() => _actualColor = PaintColor.Empty;

        internal void InvalidateBackgroundColor() => _actualBackgroundColor = PaintColor.Empty;

        internal void InvalidateMixBlendMode() => _actualMixBlendModeComputed = false;

        /// <summary>
        /// The width of the stroke <c>-webkit-text-stroke-width</c> draws around this box's text, in layout units; 0 for no stroke. Not cached: the initial
        /// value is the literal <c>0</c>, which answers without parsing, and a stroked box's words are few next to the cost of drawing their outlines.
        /// </summary>
        public double ActualTextStrokeWidth
        {
            get
            {
                var value = Style.Text.TextStrokeWidth;
                return string.IsNullOrEmpty(value) || value == "0" ? 0 : CssValueParser.GetActualBorderWidth(value, Box);
            }
        }

        /// <summary>The colour the box's text glyphs are filled with: <c>-webkit-text-fill-color</c>, where <c>currentcolor</c> (the initial value) is the box's own text colour.</summary>
        public PaintColor ActualTextFillColor
        {
            get
            {
                var value = Style.Text.TextFillColor;
                return string.IsNullOrEmpty(value) || value.Equals(Keywords.CurrentColor, StringComparison.OrdinalIgnoreCase)
                    ? ActualColor
                    : Owner.GetActualColor(value);
            }
        }

        /// <summary>The colour of the stroke <c>-webkit-text-stroke-color</c> draws around this box's text; <c>currentcolor</c> is the box's own text colour. Not cached, as <see cref="ActualTextStrokeWidth"/>.</summary>
        public PaintColor ActualTextStrokeColor
        {
            get
            {
                var value = Style.Text.TextStrokeColor;
                return string.IsNullOrEmpty(value) || value.Equals(Keywords.CurrentColor, StringComparison.OrdinalIgnoreCase)
                    ? ActualColor
                    : Owner.GetActualColor(value);
            }
        }

        /// <summary>The colour of the marks <c>text-emphasis-style</c> draws; <c>currentcolor</c> is the box's own text colour.</summary>
        public PaintColor ActualTextEmphasisColor
        {
            get
            {
                var value = Style.Text.TextEmphasisColor;
                return string.IsNullOrEmpty(value) || value.Equals(Keywords.CurrentColor, StringComparison.OrdinalIgnoreCase)
                    ? ActualColor
                    : Owner.GetActualColor(value);
            }
        }

        #endregion

        #region Text alignment

        private HorizontalAlignment? _actualTextAlignAll;

        /// <summary>
        /// This box's own <see cref="TextArea.TextAlignAll"/> (css-text-3 §6.2), with <c>match-parent</c>
        /// fully resolved: an inherited <c>start</c>/<c>end</c> that <c>match-parent</c> asks to be
        /// interpreted against the <i>parent's</i> own <c>direction</c> is resolved right here, against
        /// <see cref="CssBox.ParentBox"/>'s direction - not <see cref="Owner"/>'s own, and not deferred to
        /// whichever box's <c>CssLayoutEngine.ApplyHorizontalAlignment</c> eventually reads this value.
        /// <c>Left</c>/<c>Right</c>/<c>Center</c>/<c>Justify</c> pass through unchanged; a plain
        /// (non-<c>match-parent</c>) <c>Start</c>/<c>End</c> stays symbolic - <c>CssLayoutEngine</c> still
        /// resolves those against <see cref="Owner"/>'s own direction, unchanged. The root element's
        /// <c>match-parent</c> computes to <c>Start</c> (there being no parent to consult), per spec.
        /// Recursive like <see cref="ActualNumericWeight"/>'s own parent walk - cached with no
        /// invalidation-on-every-ancestor-mutation for the same reason that one needs none: both are only
        /// ever read after the cascade has finished assigning every box's own properties.
        /// </summary>
        public HorizontalAlignment ActualTextAlignAll => _actualTextAlignAll ??= ComputeTextAlignAll();

        private HorizontalAlignment ComputeTextAlignAll()
        {
            var value = Style.Text.TextAlignAll.Value;
            if (value != HorizontalAlignment.MatchParent) return value;

            var parent = Owner.ParentCarrier;
            if (parent is null) return HorizontalAlignment.Start;

            return parent.DerivedStyle.ActualTextAlignAll switch
            {
                HorizontalAlignment.Start => parent.Direction.Value == DirectionMode.Rtl ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                HorizontalAlignment.End => parent.Direction.Value == DirectionMode.Rtl ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                var other => other
            };
        }

        internal void InvalidateTextAlignAll() => _actualTextAlignAll = null;

        private TextAlignLast? _actualTextAlignLast;

        /// <summary>
        /// This box's own <see cref="TextArea.TextAlignLast"/> (css-text-3 §6.3), with <c>match-parent</c>
        /// fully resolved the same way as <see cref="ActualTextAlignAll"/> - see its own doc comment for
        /// the parent-direction reasoning. A parent whose own resolved value is <c>Auto</c> (it never
        /// declared its own <c>text-align-last</c>) passes <c>Auto</c> straight through the <c>other</c>
        /// arm below, so <c>match-parent</c> degrades to <c>auto</c>'s existing "defer to
        /// <c>text-align-all</c>" behavior with no special-casing needed.
        /// </summary>
        public TextAlignLast ActualTextAlignLast => _actualTextAlignLast ??= ComputeTextAlignLast();

        private TextAlignLast ComputeTextAlignLast()
        {
            var value = Style.Text.TextAlignLast.Value;
            if (value != TextAlignLast.MatchParent) return value;

            var parent = Owner.ParentCarrier;
            if (parent is null) return TextAlignLast.Start;

            return parent.DerivedStyle.ActualTextAlignLast switch
            {
                TextAlignLast.Start => parent.Direction.Value == DirectionMode.Rtl ? TextAlignLast.Right : TextAlignLast.Left,
                TextAlignLast.End => parent.Direction.Value == DirectionMode.Rtl ? TextAlignLast.Left : TextAlignLast.Right,
                var other => other
            };
        }

        internal void InvalidateTextAlignLast() => _actualTextAlignLast = null;

        #endregion

        #region Font palette


        /// <summary>
        /// The resolved <c>font-palette</c> selection for this box's used font (CSS Fonts 4), or null for
        /// the default palette. Only meaningful for a COLR/CPAL color font.
        /// </summary>
        public FontPalette? ActualFontPalette
        {
            get
            {
                if (!Shaping._actualFontPaletteResolved)
                {
                    Shaping._actualFontPalette = FontPaletteResolver.Resolve(Style.Font.FontPalette, ActualFont, Style.Font.FontFamily, Owner.FontPaletteValuesRegistry);
                    Shaping._actualFontPaletteResolved = true;
                }

                return Shaping._actualFontPalette;
            }
        }

        /// <summary>
        /// Forgets the resolved font, which is otherwise cached for good on the strength of "only read after the cascade has finished". For the one
        /// caller that sets <c>font-size</c> after reading the font (<c>initial-letter</c> sizing the <c>::first-letter</c> box from its own metrics).
        /// </summary>
        internal void InvalidateFont()
        {
            _actualFont = null;
            _emScale = 1.0;
            _primaryAdjustRatio = 1.0;
        }

        internal void InvalidateFontPalette()
        {
            if (_shaping is { } shapingExtras)
            {
                shapingExtras._actualFontPaletteResolved = false;
                shapingExtras._actualFontPalette = null;
            }
        }


        /// <summary>
        /// The resolved GSUB ligature features (see <see cref="LigatureSet"/>) for this box's
        /// text, from the CSS <c>font-variant-ligatures</c> value - the common-ligatures,
        /// discretionary, historical, and contextual (<c>calt</c>, via GSUB Lookup Types 5/6) axes
        /// all independently change shaping. Per the CSS Fonts spec, required ligatures (<c>rlig</c>)
        /// are never affected by this property - not even by <c>none</c> - so the
        /// common-ligatures-off case still resolves to <see cref="LigatureSet.Required"/> rather
        /// than <see cref="LigatureSet.None"/>; likewise <c>no-common-ligatures</c> alone (without
        /// a separate <c>no-contextual</c>) leaves contextual alternates on, and vice versa - each
        /// axis is resolved independently rather than as one all-or-nothing default.
        /// </summary>
        public LigatureSet ActualFontVariantLigatures =>
            Shaping._actualFontVariantLigatures ??= TextShapingFeatureResolver.ResolveLigatures(
                TextShapingFeatureResolver.ApplyTextRendering(Style.Font.FontVariantLigatures, Style.Font.TextRendering.Value));


        /// <summary>
        /// The caps feature that should actually be requested from the shaping layer for this box's
        /// text: <see cref="CapsMode.None"/> for <c>normal</c>, for a keyword the
        /// resolved font lacks full GSUB support for (see <see cref="Font.SupportsFontVariantCaps"/>),
        /// or - for small-caps/all-small-caps specifically - whenever <c>CssBox.AddWord</c> is instead
        /// synthesizing the effect (real substitution must never also be requested in that case).
        /// </summary>
        public CapsMode ActualFontVariantCaps
        {
            get
            {
                if (Shaping._actualFontVariantCaps is { } cached) return cached;

                var requested = TextShapingFeatureResolver.ResolveCapsRequested(Style.Font.FontVariantCaps.Value);

                var resolved = requested != CapsMode.None && ActualFont.SupportsFontVariantCaps(requested)
                    ? requested
                    : CapsMode.None;

                Shaping._actualFontVariantCaps = resolved;
                return resolved;
            }
        }


        /// <summary>
        /// The <c>font-variant-position</c> keyword this box's style asks for, before any capability
        /// gating - <see cref="SubSuperMode.None"/> only for <c>normal</c>. This is the
        /// question "should this text be a sub/superscript at all", which stays true whether the font
        /// has real <c>subs</c>/<c>sups</c> glyphs or the effect has to be synthesized.
        /// </summary>
        public SubSuperMode RequestedFontVariantPosition =>
            TextShapingFeatureResolver.ResolvePositionRequested(Style.Font.FontVariantPosition.Value);

        /// <summary>
        /// The position feature that should actually be requested from the shaping layer:
        /// <see cref="RequestedFontVariantPosition"/> when the resolved font really has the matching
        /// GSUB feature, and <see cref="SubSuperMode.None"/> otherwise - in which case
        /// <c>CssBox.AddWord</c> synthesizes the sub/superscript instead, and real substitution must
        /// never also be requested. CSS Fonts 4 makes this an all-or-nothing choice per run ("if one
        /// such glyph is not available for a character, all the characters in that run are rendered
        /// using synthesized glyphs"), which is exactly what a single per-box capability answer gives.
        /// </summary>
        public SubSuperMode ActualFontVariantPosition
        {
            get
            {
                var requested = RequestedFontVariantPosition;

                // Nothing requested (every box but a <sub>/<sup>): answer without creating the shaping caches.
                if (requested == SubSuperMode.None) return SubSuperMode.None;

                if (Shaping._actualFontVariantPosition is { } cached) return cached;

                var resolved = requested != SubSuperMode.None && ActualFont.SupportsFontVariantPosition(requested)
                    ? requested
                    : SubSuperMode.None;

                Shaping._actualFontVariantPosition = resolved;
                return resolved;
            }
        }


        /// <summary>The resolved GSUB numeric features (CSS <c>font-variant-numeric</c>) for this box's
        /// text - no capability gating (unlike caps): a tag the resolved font lacks simply activates no
        /// lookup and is silently inert.</summary>
        public NumeralSet ActualFontVariantNumeric =>
            Shaping._actualFontVariantNumeric ??= TextShapingFeatureResolver.ResolveNumeric(Style.Font.FontVariantNumeric);


        /// <summary>The resolved GSUB east-asian features (CSS <c>font-variant-east-asian</c>) for this
        /// box's text - no capability gating, same rationale as <see cref="ActualFontVariantNumeric"/>.</summary>
        public EastAsianSet ActualFontVariantEastAsian =>
            Shaping._actualFontVariantEastAsian ??= TextShapingFeatureResolver.ResolveEastAsian(Style.Font.FontVariantEastAsian);


        /// <summary>
        /// The resolved explicit OpenType feature tags (CSS <c>font-feature-settings</c>) for this
        /// box's text, parsed from the cascaded string (e.g. <c>"smcp" 1, "onum" 1</c>) into
        /// (tag, value) pairs - <c>on</c>/<c>off</c> resolve to 1/0, a bare tag with no value defaults
        /// to 1. <c>normal</c> resolves to an empty list.
        /// </summary>
        public IReadOnlyList<(string Tag, int Value)> ActualFontFeatureSettings =>
            Shaping._actualFontFeatureSettings ??= TextShapingFeatureResolver.ResolveFeatureSettings(Style.Font.FontFeatureSettings);

        private string? _actualFontVariationSettings;
        private bool _actualFontVariationSettingsResolved;

        /// <summary>
        /// The resolved <c>font-variation-settings</c> and <c>font-optical-sizing</c> of this box, encoded for the font-creation chain (see
        /// <see cref="FontVariationSettingsResolver"/>); <see langword="null"/> when both have their initial values.
        /// </summary>
        public string? ActualFontVariationSettings
        {
            get
            {
                if (!_actualFontVariationSettingsResolved)
                {
                    _actualFontVariationSettings = FontVariationSettingsResolver.Encode(Style.Font.FontOpticalSizing.Value, Style.Font.FontVariationSettings);
                    _actualFontVariationSettingsResolved = true;
                }

                return _actualFontVariationSettings;
            }
        }


        /// <summary>
        /// The resolved OpenType feature tags (CSS <c>font-variant-alternates</c>) for this box's text -
        /// each clause's ident argument(s) looked up against the document's <c>@font-feature-values</c>
        /// registry for this box's used font family and turned into <c>(tag, value)</c> pairs (see
        /// <see cref="FontVariantAlternatesResolver"/>). An unmatched name is inert.
        /// </summary>
        public IReadOnlyList<(string Tag, int Value)> ActualFontVariantAlternates =>
            Shaping._actualFontVariantAlternates ??= FontVariantAlternatesResolver.Resolve(
                Style.Font.FontVariantAlternates, Style.Font.FontFamily, Owner.FontFeatureValuesRegistry);


        /// <summary>
        /// The resolved CSS <c>font-kerning</c> value: <c>false</c> only for <c>none</c> - both
        /// <c>auto</c> (the initial value) and <c>normal</c> mean "apply GPOS kerning when the font
        /// and script support it," matching real browser behavior for <c>auto</c>'s UA-discretion
        /// wording. Gates GPOS Lookup Types 1/2 (<c>kern</c>) only - mark-to-base/mark-to-mark
        /// positioning (<c>mark</c>/<c>mkmk</c>) is requested unconditionally by
        /// <c>GposPositioner</c>, since combining-mark attachment isn't a
        /// stylistic opt-out the way kerning is.
        /// </summary>
        public bool ActualFontKerning =>
            Shaping._actualFontKerning ??= TextShapingFeatureResolver.ResolveKerning(
                TextShapingFeatureResolver.ApplyTextRendering(Style.Font.FontKerning.Value, Style.Font.TextRendering.Value));


        /// <summary>
        /// The single combined GSUB feature request for this box's text - ligatures, caps, numeric,
        /// east-asian, position, and explicit <c>font-feature-settings</c>/<c>font-variant-alternates</c>
        /// tags all folded into one <see cref="ShapeSettings"/> value, the one actually threaded
        /// into every measure/paint call site.
        /// </summary>
        public ShapeSettings ActualTextShapingFeatures
        {
            get
            {
                if (Shaping._actualTextShapingFeatures is { } cached) return cached;

                var resolved = new ShapeSettings(
                    ActualFontVariantLigatures,
                    ActualFontVariantCaps,
                    ActualFontVariantNumeric,
                    ActualFontVariantEastAsian,
                    TextShapingFeatureResolver.ToFeatureSettings(MergeExplicitFeatures(ActualFontFeatureSettings, ActualFontVariantAlternates)),
                    Kerning: ActualFontKerning,
                    Language: Owner.Language,
                    Position: ActualFontVariantPosition,
                    EmojiMode: ActualFontVariantEmoji.ToEmojiMode(),
                    LanguageSystemTag: FontLanguageOverrideGrammar.Resolve(Style.Font.FontLanguageOverride));

                Shaping._actualTextShapingFeatures = resolved;
                return resolved;
            }
        }

        // Combines font-feature-settings and font-variant-alternates into one tag-deduplicated list, an
        // alternates entry always replacing a feature-settings entry for the same tag (CSS Fonts 4 §6.8:
        // "a value in font-variant-alternates takes precedence over the value in font-feature-settings")
        // - done here, as a merge step, rather than by adding the open-ended ssNN/cvNN/salt/swsh/ornm/nalt/
        // hist tag set to GsubShaper's own fixed ReservedTags (which only covers the closed enum-backed
        // tag sets the other font-variant-* longhands produce). Deduplicating here also sidesteps a subtler
        // ordering hazard in GsubShaper.GetActiveLookupIndices: a bare concatenation would let a
        // feature-settings entry with value >= 2 (routed through its own customAltIndexByTag pass, which
        // always overwrites last) silently outlast a same-tag alternates entry with value 1 (routed through
        // defaultTags), regardless of which one was actually appended later.
        internal static IReadOnlyList<(string Tag, int Value)> MergeExplicitFeatures(
            IReadOnlyList<(string Tag, int Value)> featureSettings, IReadOnlyList<(string Tag, int Value)> alternates)
        {
            if (alternates.Count == 0) return featureSettings;
            if (featureSettings.Count == 0) return alternates;

            var merged = new Dictionary<string, int>(featureSettings.Count + alternates.Count);
            foreach (var (tag, value) in featureSettings) merged[tag] = value;
            foreach (var (tag, value) in alternates) merged[tag] = value;

            var result = new List<(string, int)>(merged.Count);
            foreach (var pair in merged) result.Add((pair.Key, pair.Value));
            return result;
        }

        #endregion

        #region Font

        private Font? _actualFont;

        // font-size-adjust bookkeeping, written by ActualFont. _emScale is unadjusted size / adjusted size (1 when
        // no adjustment applies); _primaryAdjustRatio is the primary face's ratio for the adjusted metric, which
        // `from-font` hands to fallback faces.
        private double _emScale = 1.0;
        private double _primaryAdjustRatio = 1.0;

        private (FontMetric Metric, double Value)? _sizeAdjust;
        private bool _sizeAdjustResolved;

        /// <summary>
        /// This box's <c>font-size-adjust</c> as the metric it matches and the factor (<see cref="double.NaN"/> for
        /// <c>from-font</c>), or null for <c>none</c>. <c>ic-height</c> is measured as <c>ic-width</c>: the font
        /// layer exposes no vertical advance for the ideograph.
        /// </summary>
        private (FontMetric Metric, double Value)? SizeAdjust
        {
            get
            {
                if (_sizeAdjustResolved) return _sizeAdjust;

                _sizeAdjustResolved = true;
                if (FontSizeAdjustGrammar.Resolve(Style.Font.FontSizeAdjust) is { } parsed)
                {
                    _sizeAdjust = (FontSizeAdjustGrammar.ToFontMetric(parsed.Metric), parsed.Value);
                }

                return _sizeAdjust;
            }
        }

        /// <summary>The font that should be actually used to paint the text of the box.</summary>
        public Font ActualFont
        {
            get
            {
                if (_actualFont != null) return _actualFont;

                if (string.IsNullOrEmpty(Style.Font.FontFamily))
                {
                    Owner.FontFamily = DefaultFontResolver.DefaultFont;
                }

                // Defensive: FontArea's own default already seeds FontSize to "medium" (a real Keyword),
                // so this is unreachable via any box built from ComputedStyle.Default in the normal way -
                // kept as a fail-safe for a box whose ComputedStyle was otherwise assembled without going
                // through that default, mirroring the FontFamily check just above.
                if (Style.Font.FontSize.Value is { IsKeyword: false, IsValue: false })
                {
                    Owner.FontSize = CssKeywordOrValueParser.FromCssText<FontSizeKeyword, LengthOrCalc>(
                        DefaultFontResolver.Medium(Owner.IsScreenMedia).ToString(CultureInfo.InvariantCulture) + "pt",
                        Map.FontSizeKeywords, CssValueParser.TryParseLengthOrCalc, FontSizeKeyword.Medium);
                }

                var st = GetActualFontStyleFlags();

                double parentSize = DefaultFontResolver.Medium(Owner.IsScreenMedia);
                double remSize;

                var parentBox = Owner.ParentCarrier;

                if (parentBox is not null)
                {
                    // ActualFont.Size is the font's size in true CSS points whatever the layout scale (GetCachedFont
                    // requests it in layout units), which is what FontSizeResolver.Resolve takes for parentSize/remSize.
                    parentSize = parentBox.DerivedStyle.GetEmHeight();
                    remSize = GetRemHeight();
                }
                else
                {
                    remSize = parentSize;
                }

                // For a box with text content this basis is unreachable in practice - word-splitting
                // (DomParser.CorrectTextBoxes, during cascade) reads ActualFont before any layout pass
                // exists, caching this size permanently against a container that hasn't been laid out yet.
                // Correct only for a box whose ActualFont happens to first be read post-layout - see
                // .claude/accepted-gaps/font-size-container-relative-units-resolve-to-zero-for-text-content.md.
                var (containerWidthPt, containerHeightPt, containerInlinePt, containerBlockPt) = Owner.GetContainerRelativeUnitBasis();
                var (viewportWidthPt, viewportHeightPt, viewportInlinePt, viewportBlockPt) = Owner.GetViewportUnitBasis();
                // A font-size's ex/ch/cap/ic/lh refer to the PARENT's font and its root-element variants to the
                // root's (CSS Values 4 §6.1.1). By this point only a calc() or a root-element variant can
                // still be font-relative (the rest were resolved eagerly - see ResolveFontSizeValueComputation),
                // so the scoping wrapper is only allocated for those.
                IFontMetricSource? sizeFonts = Style.Font.FontSize.Value.Value is { } sizeValue
                                               && (sizeValue.IsCalc || sizeValue.Length!.Value.IsFontRelative)
                    ? new ParentScopedFontMetrics(parentBox?.DerivedStyle, this)
                    : null;
                var fsize = FontSizeResolver.Resolve(Style.Font.FontSize.Value, parentSize, remSize,
                    containerInlinePt, containerBlockPt, viewportWidthPt, viewportHeightPt,
                    containerWidthPt, containerHeightPt, viewportInlinePt, viewportBlockPt, sizeFonts, Owner.IsScreenMedia);

                _actualFont = Owner.GetCachedFont(Style.Font.FontFamily!, fsize, st, ActualNumericWeight, ActualStretch, ActualObliqueSkewSinus, ActualFontVariationSettings)
                              ?? Owner.GetCachedFont(DefaultFontResolver.DefaultFont, fsize, st, ActualNumericWeight, ActualStretch, ActualObliqueSkewSinus, ActualFontVariationSettings);

                if (_actualFont is null)
                {
                    throw new HtmlRenderException($"Cannot find font: {Style.Font.FontFamily} and Default Font {DefaultFontResolver.DefaultFont} is not installed", HtmlRenderErrorType.General);
                }

                // font-size-adjust (CSS Fonts 5 §3.2): the glyph font is created at fsize * adjust / (the face's own
                // ratio for the chosen metric). Only the font is rescaled - font-size itself, and so em resolution
                // (GetEmHeight), keeps the unadjusted size, which is what _emScale records.
                if (SizeAdjust is { } adjust)
                {
                    var pixelsPerPoint = Owner.HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0;
                    _primaryAdjustRatio = FontMetricMeasurement.Ratio(_actualFont, adjust.Metric, pixelsPerPoint);

                    var target = double.IsNaN(adjust.Value) ? _primaryAdjustRatio : adjust.Value;
                    var adjustedSize = fsize * target / _primaryAdjustRatio;

                    if (adjustedSize > 0 && Math.Abs(adjustedSize - fsize) > 1e-9)
                    {
                        var adjustedFont = Owner.GetCachedFont(Style.Font.FontFamily!, adjustedSize, st, ActualNumericWeight, ActualStretch, ActualObliqueSkewSinus, ActualFontVariationSettings)
                                           ?? Owner.GetCachedFont(DefaultFontResolver.DefaultFont, adjustedSize, st, ActualNumericWeight, ActualStretch, ActualObliqueSkewSinus, ActualFontVariationSettings);
                        if (adjustedFont is not null)
                        {
                            _emScale = fsize / adjustedSize;
                            _actualFont = adjustedFont;
                        }
                    }
                }

                return _actualFont!;
            }
        }

        /// <summary>
        /// Resolves a font with this box's own family/style/weight/stretch/oblique (the same inputs
        /// <see cref="ActualFont"/> uses) but an explicit point size instead of the box's cascaded
        /// <c>font-size</c> - for a caller that already computed its own target size out-of-band (e.g.
        /// an interactive PDF form field's "auto font size" fit-to-height appearance stream) and needs
        /// the box's real font identity at that size, not a re-derivation of what size to use.
        /// </summary>
        internal Font GetActualFontAtSize(double fsize)
        {
            var st = GetActualFontStyleFlags();
            return Owner.GetCachedFont(Style.Font.FontFamily!, fsize, st, ActualNumericWeight, ActualStretch, ActualObliqueSkewSinus, ActualFontVariationSettings)
                   ?? Owner.GetCachedFont(DefaultFontResolver.DefaultFont, fsize, st, ActualNumericWeight, ActualStretch, ActualObliqueSkewSinus, ActualFontVariationSettings)
                   ?? throw new HtmlRenderException($"Cannot find font: {Style.Font.FontFamily} and Default Font {DefaultFontResolver.DefaultFont} is not installed", HtmlRenderErrorType.General);
        }

        /// <summary>
        /// This box's resolved <c>font-size</c>, in the same units as <see cref="ActualFont"/>'s own
        /// <c>Size</c> - a thin accessor kept alongside it for symmetry with the rest of this class's
        /// naming, not an independent computation. <see cref="StyleCarrier.FontSize"/> is safe to read as a plain
        /// cascaded value everywhere else (the CSS-OM, tests asserting the authored value) because every
        /// parent-relative form is eagerly resolved to an absolute point value in its setter - see that
        /// setter's own doc comment.
        /// </summary>
        public double ActualFontSize => GetEmHeight();

        private double? _actualNumericWeight;

        /// <summary>
        /// This box's own <see cref="FontArea.FontWeight"/>, resolved to a concrete CSS Fonts numeric
        /// weight (1-1000) via <see cref="FontWeightResolver"/> - <c>bolder</c>/<c>lighter</c> are stepped
        /// relative to the parent's own resolved weight, not treated as a fixed "always bold"/"always
        /// normal". Cached like <see cref="ActualFont"/> - both are only ever read after the cascade has
        /// finished assigning every box's own properties, so there's no need to invalidate this when
        /// <see cref="FontArea.FontWeight"/> is set.
        /// </summary>
        public double ActualNumericWeight
        {
            get
            {
                if (_actualNumericWeight is { } cached) return cached;

                var parentWeight = Owner.ParentCarrier is { } parent ? parent.DerivedStyle.ActualNumericWeight : 400;
                var resolved = FontWeightResolver.Resolve(Style.Font.FontWeight.Value, parentWeight);
                _actualNumericWeight = resolved;
                return resolved;
            }
        }

        private double? _actualStretch;

        /// <summary>
        /// This box's own <see cref="FontArea.FontStretch"/> keyword or percentage, resolved to the percentage of the
        /// normal width it stands for (a keyword's own percentage, 50 to 200) via <see cref="FontStretchResolver"/>.
        /// Unlike <see cref="ActualNumericWeight"/>, <c>font-stretch</c> has no parent-relative keywords, so
        /// this doesn't need to walk up the box tree.
        /// </summary>
        public double ActualStretch
        {
            get
            {
                if (_actualStretch is { } cached) return cached;

                var resolved = FontStretchResolver.Resolve(Style.Font.FontStretch.Value);
                _actualStretch = resolved;
                return resolved;
            }
        }

        /// <summary>
        /// This box's own <see cref="FontArea.FontStyle"/>, resolved to a faux-italic skew factor (the
        /// sine of the declared angle) when it's the CSS Fonts Level 4 <c>oblique &lt;angle&gt;</c> form -
        /// null for <c>italic</c>, bare <c>oblique</c>, or <c>normal</c>, in which case the renderer falls
        /// back to its own fixed default skew. See <see cref="FontObliqueAngleResolver"/>.
        /// </summary>
        public double? ActualObliqueSkewSinus => FontObliqueAngleResolver.ResolveSkewSinus(Style.Font.FontStyle);

        /// <summary>
        /// Computes the <see cref="PaintFontStyle"/> flags (italic/bold) for this box's own font-style/numeric
        /// weight - shared between <see cref="ActualFont"/> and any derived font (e.g. a synthesized
        /// small-caps run) that needs the same style bits at a different size, so the two never drift apart.
        /// </summary>
        private PaintFontStyle GetActualFontStyleFlags()
        {
            var st = PaintFontStyle.Regular;

            // PaintFontStyle may be the bare "oblique" keyword or CSS Fonts Level 4's "oblique <angle>" form
            // (e.g. "oblique 10deg") - both are italic-equivalent for PaintFontStyle purposes, so match by
            // prefix rather than exact equality.
            if (Style.Font.FontStyle is Keywords.Italic || Style.Font.FontStyle.StartsWith(Keywords.Oblique, StringComparison.Ordinal))
            {
                st |= PaintFontStyle.Italic;
            }

            if (ActualNumericWeight >= 700)
            {
                st |= PaintFontStyle.Bold;
            }

            // font-synthesis-weight/-style: none (CSS Fonts 4 §3.5) travel with the style bits, so they are part of
            // the font's cache identity and reach the face match in every creation path that uses these flags. Only
            // set when the matching style was asked for (a synthesis switch with nothing to synthesize is a no-op),
            // so an unstyled box shares its cached font with one that never declared font-synthesis.
            if (Style.Font.FontSynthesisWeight.Value == FontSynthesisMode.None && ActualNumericWeight >= 600)
            {
                st |= PaintFontStyle.NoSyntheticBold;
            }

            if (Style.Font.FontSynthesisStyle.Value == FontSynthesisMode.None && (st & PaintFontStyle.Italic) != 0)
            {
                st |= PaintFontStyle.NoSyntheticItalic;
            }

            return st;
        }


        /// <summary>
        /// A cached font derived from <see cref="ActualFont"/> at a reduced size (same family/style), used
        /// to synthesize <c>font-variant: small-caps</c> - PeachPDF has no OpenType shaping engine to do
        /// real <c>smcp</c>/<c>c2sc</c> glyph substitution, so originally-lowercase runs are upper-cased and
        /// drawn at this smaller size instead. See <c>CssBox.ParseToWords</c>.
        /// </summary>
        public Font ActualSmallCapsFont
        {
            get
            {
                if (Shaping._smallCapsFont != null) return Shaping._smallCapsFont;

                var font = ActualFont;
                Shaping._smallCapsFont = Owner.GetCachedFont(Style.Font.FontFamily!, font.Size * CssBox.SmallCapsFontScale, GetActualFontStyleFlags(), ActualNumericWeight, ActualStretch, ActualObliqueSkewSinus, ActualFontVariationSettings)
                                 ?? font;
                return Shaping._smallCapsFont;
            }
        }

        // Two fields, not one Nullable: "no synthesis needed" is itself a resolved answer worth
        // caching, and a nullable can't distinguish it from "not computed yet".

        /// <summary>
        /// The geometry for a *synthesized* sub/superscript on this box - the face scale, and the
        /// baseline shift in layout units, signed for the axis (negative = up, for a superscript).
        /// Null whenever no synthesis is needed: <c>font-variant-position: normal</c>, or a resolved font
        /// that really has the requested <c>subs</c>/<c>sups</c> GSUB feature, in which case
        /// <see cref="ActualFontVariantPosition"/> is non-None and real substitution does the work.
        /// </summary>
        /// <remarks>
        /// The numbers come from the font's own OS/2 table (<see cref="Font.GetSubSuperscriptMetrics"/>),
        /// whose <c>ySuperscript*</c>/<c>ySubscript*</c> fields exist precisely to tell a UA how to build
        /// these - so a synthesized variant follows the type designer's intent rather than one ratio
        /// imposed on every face. The fallbacks are only for a font that leaves those fields at zero.
        /// </remarks>
        public (double SizeScale, double BaselineShift)? SubSuperscriptSynthesis
        {
            get
            {
                var requested = RequestedFontVariantPosition;

                // Nothing requested (every box but a <sub>/<sup>): no synthesis, and no shaping caches created to say so.
                if (requested == SubSuperMode.None) return null;

                if (Shaping._subSuperscriptSynthesisResolved) return Shaping._subSuperscriptSynthesis;

                (double SizeScale, double BaselineShift)? resolved = null;

                // Never synthesize what real GSUB substitution is already doing - requesting both would
                // shrink and shift glyphs that are already drawn as proper sub/superscripts.
                // font-synthesis-position: none forbids the synthesis, leaving the run at its normal size and baseline.
                if (requested != SubSuperMode.None && ActualFontVariantPosition == SubSuperMode.None
                    && Style.Font.FontSynthesisPosition.Value == FontSynthesisMode.Auto)
                {
                    var isSuper = requested == SubSuperMode.Super;
                    var font = ActualFont;

                    // Representative fallbacks for a font that states nothing: the ratios browsers use
                    // when OS/2 is unhelpful.
                    var (sizeScale, shiftEm) = font.GetSubSuperscriptMetrics(isSuper)
                                               ?? (0.583, isSuper ? 0.34 : 0.2);

                    resolved = (sizeScale, (isSuper ? -1 : 1) * shiftEm * font.Size);
                }

                Shaping._subSuperscriptSynthesis = resolved;
                Shaping._subSuperscriptSynthesisResolved = true;
                return resolved;
            }
        }


        /// <summary>
        /// A cached font derived from <see cref="ActualFont"/> at <see cref="SubSuperscriptSynthesis"/>'s
        /// reduced size (same family/style), used to draw a synthesized sub/superscript. Falls back to
        /// <see cref="ActualFont"/> itself when no synthesis applies or the smaller face can't be
        /// resolved.
        /// </summary>
        public Font ActualSubSuperscriptFont
        {
            get
            {
                if (Shaping._subSuperscriptFont != null) return Shaping._subSuperscriptFont;

                var font = ActualFont;

                if (SubSuperscriptSynthesis is not { } synthesis)
                {
                    Shaping._subSuperscriptFont = font;
                    return font;
                }

                Shaping._subSuperscriptFont = Owner.GetCachedFont(Style.Font.FontFamily!, font.Size * synthesis.SizeScale, GetActualFontStyleFlags(), ActualNumericWeight, ActualStretch, ActualObliqueSkewSinus, ActualFontVariationSettings)
                                      ?? font;
                return Shaping._subSuperscriptFont;
            }
        }


        /// <summary>This box's <c>font-variant-emoji</c> keyword.</summary>
        public FontVariantEmojiMode ActualFontVariantEmoji => Style.Font.FontVariantEmoji.Value;

        /// <summary>
        /// The font this box uses for <paramref name="codepoint"/> specifically - the first family in the
        /// <c>font-family</c> stack whose face both covers the codepoint (its <c>unicode-range</c>/cmap
        /// coverage) and has a glyph for it. Falls back to <see cref="ActualFont"/> (or
        /// <see cref="ActualSmallCapsFont"/> when <paramref name="sizeScale"/> marks a small-caps run) when
        /// no declared family covers it. Cached per (codepoint, scale, presentation); mirrors
        /// <see cref="ActualSmallCapsFont"/>'s size/style derivation. <paramref name="presentation"/> is the
        /// emoji/text presentation the character is to be drawn in (<see cref="Emoji.ResolveAt"/>),
        /// which steers the choice between a colour and an outline font that both cover it.
        /// </summary>
        public Font ActualFontForCodepoint(Rune codepoint, double sizeScale = 1.0, EmojiPresentation presentation = EmojiPresentation.NoPreference)
        {
            var cacheKey = (codepoint.Value, sizeScale, presentation);
            if (Shaping._codepointFontCache is not null && Shaping._codepointFontCache.TryGetValue(cacheKey, out var cached))
                return cached;

            // Fallback faces start from the unadjusted size: font-size-adjust is applied per face below, not inherited
            // from the primary's already-adjusted size.
            var size = GetEmHeight() * sizeScale;
            // Resolve against the full authored font-family stack (not the cascade-collapsed single family)
            // so a codepoint the first family can't supply falls back to a later one.
            var family = Style.Font.FontFamilyList ?? Style.Font.FontFamily!;
            var font = Owner.GetCachedFontForCodepoint(family, size, GetActualFontStyleFlags(), codepoint, ActualNumericWeight, ActualStretch, ActualObliqueSkewSinus, presentation, ActualFontVariationSettings);

            if (font is not null && SizeAdjust is { } adjust)
            {
                var pixelsPerPoint = Owner.HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0;
                var ratio = FontMetricMeasurement.Ratio(font, adjust.Metric, pixelsPerPoint);
                var target = double.IsNaN(adjust.Value) ? _primaryAdjustRatio : adjust.Value;
                var adjustedSize = size * target / ratio;

                if (adjustedSize > 0 && Math.Abs(adjustedSize - size) > 1e-9)
                {
                    font = Owner.GetCachedFontForCodepoint(family, adjustedSize, GetActualFontStyleFlags(), codepoint, ActualNumericWeight, ActualStretch, ActualObliqueSkewSinus, presentation, ActualFontVariationSettings) ?? font;
                }
            }

            font ??= sizeScale == 1.0 ? ActualFont : ActualSmallCapsFont;

            (Shaping._codepointFontCache ??= [])[cacheKey] = font;
            return font;
        }

        /// <summary>Gets the size of 1em, per spec: an element's own computed font-size.</summary>
        public double GetEmHeight()
        {
            // A font that is not made yet asks its parent's, which asks its own: the chain is as long as the document is deep.
            PeachBrackets.Utilities.StackGuard.Ensure();

            var font = ActualFont;
            return font.Size * _emScale;
        }

        /// <summary>
        /// The font size of the ROOT ELEMENT (css-values-3 §5.1.2), which is the outermost box that
        /// corresponds to an element.
        ///
        /// Walking all the way to the topmost <see cref="CssBox"/> instead lands on the container's
        /// own root box, which sits above &lt;html&gt; and carries no element, so its font size is
        /// always <see cref="DefaultFontResolver.FontSize"/>. Every <c>rem</c> in the document then
        /// resolves against that default no matter what the root declares: with
        /// <c>html { font-size: 32px }</c>, <c>1em</c> and <c>1rem</c> disagree in the same document.
        /// </summary>
        public double GetRemHeight()
        {
            var box = Owner;
            StyleCarrier? rootElement = null;

            for (var parentBox = box.ParentCarrier; parentBox is not null; parentBox = parentBox.ParentCarrier)
            {
                box = parentBox;
                if (box.HasElement)
                {
                    rootElement = box;
                }
            }

            // `box` is now the topmost box, above <html> and carrying no element, so its font size is
            // the default. That is the right answer when there is no root ELEMENT above the caller: a
            // fragment with no element boxes, and — importantly — the root element resolving its OWN
            // font size, where a rem resolves against the initial value (css-values-3 §5.1.2) and
            // consulting the root again would recurse forever through ActualFont.
            return (rootElement ?? box).GetEmHeight();
        }

        #endregion

        #region Font-relative units (ex/ch/cap/ic/lh and their root-element counterparts)


        /// <summary>Set while this box's own <c>line-height</c> is being resolved - see <see cref="ActualLineHeight"/>.</summary>
        private bool _resolvingLineHeight;

        /// <summary>
        /// Supplies <see cref="Length.ToPixels"/> with the font measurements <c>ex</c>/<c>ch</c>/<c>cap</c>/
        /// <c>ic</c>/<c>lh</c> are defined by, each as a fraction of the em of the font it was measured
        /// from - so the caller keeps scaling it by the same em basis it already carries. The root-element
        /// variants read the root element's font, found the way <see cref="GetRemHeight"/> finds it: with no
        /// root element above this box (the root resolving its own font-size) they take the spec's fallback,
        /// which is also what keeps that resolution from recursing into itself.
        /// </summary>
        double IFontMetricSource.GetRatio(FontMetric metric, bool rootElement)
        {
            var style = rootElement ? FindRootElementStyle() : this;
            return style is null ? FontMetricRatios.Approximate(metric) : style.OwnFontRatio(metric);
        }

        /// <summary>
        /// The font basis of a <c>font-size</c> declaration: <c>ex</c>/<c>ch</c>/... resolve against the
        /// parent's font (this box's own is what is being computed), the root-element variants against the
        /// root's, found from this box.
        /// </summary>
        private sealed class ParentScopedFontMetrics(DerivedStyle? parent, DerivedStyle owner) : IFontMetricSource
        {
            public double GetRatio(FontMetric metric, bool rootElement) =>
                rootElement
                    ? ((IFontMetricSource)owner).GetRatio(metric, true)
                    : parent is null ? FontMetricRatios.Approximate(metric) : ((IFontMetricSource)parent).GetRatio(metric, false);
        }

        private DerivedStyle? FindRootElementStyle()
        {
            StyleCarrier? rootElement = null;

            for (var parentBox = Owner.ParentCarrier; parentBox is not null; parentBox = parentBox.ParentCarrier)
            {
                if (parentBox.HasElement)
                    rootElement = parentBox;
            }

            return rootElement?.DerivedStyle;
        }

        private double OwnFontRatio(FontMetric metric)
        {
            var pixelsPerPoint = Owner.HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0;

            if (metric == FontMetric.Lh)
                return LineHeightRatio(pixelsPerPoint);

            // Measured once per box, like ActualFont itself: the font it reads never changes after the first read.
            var cache = Shaping._fontRatioCache ??= new double?[4];
            if (cache[(int)metric] is { } cached) return cached;

            // ic is the advance of the ideograph in the font that actually renders it - the primary face
            // only when that one covers it - and 1em when no font does (Ratio's fallback for a missing glyph).
            var font = metric == FontMetric.Ic ? ActualFontForCodepoint(FontMetricMeasurement.WaterIdeograph) : ActualFont;

            // The ratio is a multiple of the measured font's own em, but the unit multiplies it by the unadjusted
            // em: under font-size-adjust the two differ, and the used font is the adjusted one.
            var em = GetEmHeight();
            var ratio = FontMetricMeasurement.Ratio(font, metric);
            return (cache[(int)metric] = em > 0 ? ratio * font.Size / em : ratio).Value;
        }

        /// <summary>
        /// This box's used line-height as a multiple of its em, defined so that <c>1lh</c> lands exactly on
        /// <see cref="ActualLineHeight"/> once <see cref="Length.ToPixels"/> multiplies by the true-point em and
        /// the caller's <c>PixelsPerPoint</c> catch-up reapplies the second factor.
        /// </summary>
        private double LineHeightRatio(double pixelsPerPoint)
        {
            var font = ActualFont;
            var em = GetEmHeight() * pixelsPerPoint;
            if (em <= 0) return FontMetricRatios.Approximate(FontMetric.Lh);

            // CSS Values 4 §6.1.1: in the line-height property itself, lh is the PARENT's line-height (a box's
            // own line-height is what is being computed). The top box has no parent and the initial value is normal.
            var lineHeight = _resolvingLineHeight
                ? Owner.ParentCarrier?.DerivedStyle.ActualLineHeight ?? font.NormalLineHeight
                : ActualLineHeight;

            return lineHeight > 0 ? lineHeight / em : FontMetricRatios.Approximate(FontMetric.Lh);
        }

        #endregion

        #region Line-height

        /// <summary>Whether <c>line-height</c> is anything but <c>normal</c> (which comes from the font's own metrics).</summary>
        internal bool HasDeclaredLineHeight => Style.Text.LineHeight.Value.Value is not null;

        /// <summary>
        /// What 100% of a <c>line-height</c> is: the box's own font size (CSS 2.1 §10.8.1, and CSS Inline Layout 3), in
        /// layout units. It used to be the box's own height, which is 0 while its lines are being laid out, so a
        /// percentage gave every line a height of zero.
        /// </summary>
        private double LineHeightPercentageBasis => FontSizeInLayoutUnits;

        /// <summary>This box's own font size in layout units (<see cref="GetEmHeight"/> is in true points): what 100% of a font-relative percentage is.</summary>
        private double FontSizeInLayoutUnits => GetEmHeight() * (Owner.HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0);

        /// <summary>
        /// Resolves a declared <c>line-height</c> once, at the element that declares it: <c>em</c>/<c>%</c> against its own
        /// font size, and <c>lh</c> (CSS Values 4 §6.1.1) as the PARENT's line-height.
        /// </summary>
        internal double ResolveLineHeightAtDeclaration(LengthOrUnitless value)
        {
            var wasResolving = _resolvingLineHeight;
            _resolvingLineHeight = true;
            try
            {
                return CssValueParser.ParseLength(value, LineHeightPercentageBasis, Owner);
            }
            finally
            {
                _resolvingLineHeight = wasResolving;
            }
        }

        /// <summary>
        /// <c>line-height-step</c> (CSS Rhythmic Sizing 1 §3.1) in layout units: the multiple every line box of this block is rounded up
        /// to, or 0 for <c>none</c>.
        /// </summary>
        public double ActualLineHeightStep =>
            Style.Text.LineHeightStep is { Length: > 0 } text && !text.Equals(Keywords.None, StringComparison.OrdinalIgnoreCase)
                ? Math.Max(0, CssValueParser.ParseLength(text, 0, Owner))
                : 0;

        /// <summary>Gets the line height. Recomputed fresh every call, not cached.</summary>
        public double ActualLineHeight
        {
            get
            {
                if (Style.Text.LineHeight.Value.Value is not { } lineHeight)
                    // `normal` (CSS 2.1 §10.8.1) resolves from the used font's own metrics, matching browsers -
                    // see Font.NormalLineHeight (issue #956). Already fully scaled, same convention as
                    // ActualFont.Ascent/Height elsewhere - no further PixelsPerPoint correction here.
                    return ActualFont.NormalLineHeight;

                // Only a line-height that can itself contain lh (a calc might) needs the guard: there lh means
                // the parent's, and reading this box's own would recurse. rlh reads the root's, which is never
                // this box's own unless it is the root - and then there is no root above to consult. The
                // unitless/absolute majority skips the guard entirely.
                if (lineHeight.LengthOrCalc is not { } lengthOrCalc
                    || (!lengthOrCalc.IsCalc && lengthOrCalc.Length!.Value.Type != Length.Unit.Lh))
                    return CssValueParser.ParseLength(lineHeight, LineHeightPercentageBasis, Owner);

                var wasResolving = _resolvingLineHeight;
                _resolvingLineHeight = true;
                try
                {
                    return CssValueParser.ParseLength(lineHeight, LineHeightPercentageBasis, Owner);
                }
                finally
                {
                    _resolvingLineHeight = wasResolving;
                }
            }
        }

        #endregion

        #region Display

        /// <summary>
        /// This box's <c>display</c>, blockified per CSS 2.1 §9.7 when <see cref="Owner"/> is floated
        /// (<c>Style.DisplayPositioning.Float</c> is not <see cref="Keywords.None"/>) - the value layout
        /// and paint should actually use. <c>Style.DisplayPositioning.Display</c> itself stays the raw
        /// cascaded keyword (what the cascade produced, e.g. for CSS-OM <c>getPropertyValue</c> readback),
        /// not blockified. Recomputed fresh every call, not cached - a single enum switch, same cost class
        /// as <see cref="ActualLineHeight"/>/<see cref="IsPositioned"/> below.
        /// </summary>
        public string ActualDisplay
        {
            get
            {
                var area = Style.DisplayPositioning;
                // Floating.Footnote is excluded from blockification too: css-gcpm-3's float:footnote
                // pulls a box out of flow entirely (see DomParser.DetachFootnoteBodies), rather than
                // floating it beside its siblings the way left/right do, and the common case is an
                // inline source (a <sup> reference) that must still read as inline everywhere upstream
                // of detachment - CorrectAnonymousTables and friends, which run before detachment, would
                // otherwise see it as an ordinary block-level float and correct the tree around that
                // false premise.
                if (area.Float.Value is Floating.None or Floating.Footnote)
                    return area.Display.Value switch
                    {
                        DisplayMode.FlowRoot => Keywords.Block,
                        DisplayMode.GridLanes => Keywords.Grid,
                        DisplayMode.InlineGridLanes => Keywords.InlineGrid,
                        _ => area.Display.ToString()
                    };

                return area.Display.Value switch
                {
                    DisplayMode.FlowRoot => Keywords.Block,
                    DisplayMode.Inline => Keywords.Block,
                    DisplayMode.InlineBlock => Keywords.Block,
                    DisplayMode.InlineTable => Keywords.Table,
                    DisplayMode.TableRow => Keywords.Block,
                    DisplayMode.TableRowGroup => Keywords.Block,
                    DisplayMode.TableColumn => Keywords.Block,
                    DisplayMode.TableColumnGroup => Keywords.Block,
                    DisplayMode.TableCell => Keywords.Block,
                    DisplayMode.TableCaption => Keywords.Block,
                    DisplayMode.TableHeaderGroup => Keywords.Block,
                    DisplayMode.TableFooterGroup => Keywords.Block,
                    DisplayMode.InlineFlex => Keywords.Flex,
                    DisplayMode.InlineGrid or DisplayMode.InlineGridLanes or DisplayMode.GridLanes => Keywords.Grid,
                    _ => area.Display.ToString()
                };
            }
        }

        /// <summary>Whether this box's <c>display</c> is <c>flow-root</c>: a block that establishes its own block formatting context.</summary>
        public bool IsFlowRoot => Style.DisplayPositioning.Display.Value is DisplayMode.FlowRoot;

        #endregion

        #region Position, multi-column

        /// <summary>True for a positioned element: <c>position</c> of relative, absolute, fixed, sticky,
        /// or (css-gcpm-3) running - a running box is laid out standalone against a page margin box
        /// (see <c>RunningElementLayout</c>), where it must be a positioning root for its own
        /// <c>position: absolute</c> descendants the same way any other positioned box is.</summary>
        public bool IsPositioned => Style.DisplayPositioning.Position.Value is PositionMode.Relative or PositionMode.Absolute or PositionMode.Fixed or PositionMode.Sticky or PositionMode.Running;

        /// <summary>
        /// Whether this box establishes a CSS multi-column formatting context, per spec: <c>column-width</c>
        /// is not <c>auto</c>, or <c>column-count</c> is not <c>auto</c>.
        /// </summary>
        public bool EstablishesMultiColumnContext =>
            Style.MultiColumn.ColumnCount.Value is { IsValue: true } ||
            Style.MultiColumn.ColumnWidth.Value is { IsValue: true };

        #endregion
    }

    /// <summary>
    /// Holds the eight computed (overlap-reduced) corner radii for a box rectangle.
    /// </summary>
    internal readonly struct BorderRadii : IEquatable<BorderRadii>
    {
        public readonly double TLX, TLY, TRX, TRY, BRX, BRY, BLX, BLY;

        // The superellipse parameter K of each corner's corner-shape, stored as K - 1 so that default(BorderRadii),
        // and every constructor that is not told a shape, means "round" (K = 1) without a fix-up. Infinity survives the shift.
        private readonly double _dkTL, _dkTR, _dkBR, _dkBL;

        /// <summary>The top-left corner's superellipse parameter (1 is <c>round</c>).</summary>
        public double KTL => _dkTL + 1;

        /// <summary>The top-right corner's superellipse parameter (1 is <c>round</c>).</summary>
        public double KTR => _dkTR + 1;

        /// <summary>The bottom-right corner's superellipse parameter (1 is <c>round</c>).</summary>
        public double KBR => _dkBR + 1;

        /// <summary>The bottom-left corner's superellipse parameter (1 is <c>round</c>).</summary>
        public double KBL => _dkBL + 1;

        public bool Equals(BorderRadii other) =>
            TLX == other.TLX && TLY == other.TLY && TRX == other.TRX && TRY == other.TRY && BRX == other.BRX && BRY == other.BRY && BLX == other.BLX && BLY == other.BLY
            && _dkTL == other._dkTL && _dkTR == other._dkTR && _dkBR == other._dkBR && _dkBL == other._dkBL;

        public override bool Equals(object? obj) => obj is BorderRadii other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(HashCode.Combine(TLX, TLY, TRX, TRY, BRX, BRY, BLX, BLY), _dkTL, _dkTR, _dkBR, _dkBL);

        public BorderRadii(double tlX, double tlY, double trX, double trY,
                           double brX, double brY, double blX, double blY)
        {
            TLX = tlX; TLY = tlY;
            TRX = trX; TRY = trY;
            BRX = brX; BRY = brY;
            BLX = blX; BLY = blY;
            _dkTL = _dkTR = _dkBR = _dkBL = 0;
        }

        private BorderRadii(BorderRadii radii, double kTL, double kTR, double kBR, double kBL)
        {
            TLX = radii.TLX; TLY = radii.TLY;
            TRX = radii.TRX; TRY = radii.TRY;
            BRX = radii.BRX; BRY = radii.BRY;
            BLX = radii.BLX; BLY = radii.BLY;
            _dkTL = kTL - 1; _dkTR = kTR - 1; _dkBR = kBR - 1; _dkBL = kBL - 1;
        }

        /// <summary>These radii with the given corner shapes (css-borders-4 <c>corner-shape</c>), as superellipse parameters.</summary>
        public BorderRadii WithShapes(double kTL, double kTR, double kBR, double kBL) => new(this, kTL, kTR, kBR, kBL);

        public bool IsRounded => TLX > 0 || TLY > 0 || TRX > 0 || TRY > 0 ||
                                 BRX > 0 || BRY > 0 || BLX > 0 || BLY > 0;

        /// <summary>Whether some corner that has a radius is drawn with a shape other than <c>round</c>.</summary>
        public bool HasShapes =>
            (_dkTL != 0 && (TLX > 0 && TLY > 0)) || (_dkTR != 0 && (TRX > 0 && TRY > 0)) ||
            (_dkBR != 0 && (BRX > 0 && BRY > 0)) || (_dkBL != 0 && (BLX > 0 && BLY > 0));
    }
}
