using PeachDrawing.Text.OpenType;
using System;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Utils;

namespace PeachBrackets.MathML
{
    /// <summary>
    /// Scales a resolved math font's <see cref="MathConstantsTable"/> (design units) into the working
    /// unit space <c>Canvas</c> measures/draws in, via the same
    /// <c>sizePt / unitsPerEm * PixelsPerPoint</c> formula <c>PdfCanvasFont.ScaleDesignUnits</c> already
    /// uses for vertical metrics. When the resolved font has no MATH table, each named accessor falls
    /// back to a fixed ratio of the current size instead (MathML Core's own documented fallback
    /// strategy) - see each accessor's own fallback value, drawn from either the OpenType MATH spec's
    /// own "Suggested" column or common TeX-book defaults where the spec leaves the choice open.
    /// </summary>
    internal sealed class MathMetrics
    {
        readonly MathConstantsTable? _constants;

        public double UnitsPerEm { get; }
        public double PixelsPerPoint { get; }
        public Func<double, Font> ResolveFont { get; }
        public Canvas Graphics { get; }

        /// <summary>The root element's font, for <c>rex</c>/<c>rch</c>/<c>rcap</c>/<c>ric</c>/<c>rlh</c>; null takes each
        /// unit's spec fallback.</summary>
        public IFontMetricSource? RootFonts { get; }

        /// <summary>What 1rem is, in points.</summary>
        public double RootSizePt { get; }

        /// <summary>Whether the formula is set right to left where no element of it says otherwise.</summary>
        public bool RightToLeft { get; init; }

        /// <summary>Finds the font that draws a character the formula's font has no glyph for, at a point size; null when the formula cannot look one up.</summary>
        public Func<double, System.Text.Rune, Font?>? FallbackFont { get; init; }

        /// <summary>The viewport's width and height in layout units, what the viewport units are measured against; null when the document has none.</summary>
        public (double Width, double Height)? Viewport { get; init; }

        public MathMetrics(MathTable? mathTable, double unitsPerEm, double pixelsPerPoint,
            Func<double, Font> resolveFont, Canvas graphics,
            IFontMetricSource? rootFonts = null, double rootSizePt = 0)
        {
            RootFonts = rootFonts;
            RootSizePt = rootSizePt;
            _constants = mathTable?.Constants;
            UnitsPerEm = unitsPerEm;
            PixelsPerPoint = pixelsPerPoint;
            ResolveFont = resolveFont;
            Graphics = graphics;
        }

        /// <summary>The metrics of an element with a font of its own: its MATH constants and its way of resolving the font at a size, the rest as they were.</summary>
        public MathMetrics ForFont(Func<double, Font> resolveFont, double referenceSizePt, Func<double, System.Text.Rune, Font?>? fallbackFont = null)
        {
            var font = resolveFont(Math.Max(referenceSizePt, 1));
            return new MathMetrics(font.HasMathTable ? font.MathTable : null, font.FontUnitsPerEm > 0 ? font.FontUnitsPerEm : 1000, PixelsPerPoint, resolveFont, Graphics, RootFonts, RootSizePt) { RightToLeft = RightToLeft, FallbackFont = fallbackFont ?? FallbackFont, Viewport = Viewport };
        }

        double Scale(double designUnits, double sizePt) => designUnits * sizePt / UnitsPerEm * PixelsPerPoint;

        double Val(Func<MathConstantsTable, double> select, double fallbackEm, double sizePt) =>
            _constants is { } c ? Scale(select(c), sizePt) : fallbackEm * sizePt * PixelsPerPoint;

        public double ScriptPercentScaleDown => _constants is { } c ? c.ScriptPercentScaleDown / 100.0 : 0.8;
        public double ScriptScriptPercentScaleDown => _constants is { } c ? c.ScriptScriptPercentScaleDown / 100.0 : 0.6;

        // What a font with no MATH table gives the constants of a fraction (MathML Core 3.3.2): the axis is half the x-height, a rule is as thick as its underline, the
        // gaps are that thickness (three times it in display style) and a stack's is three (seven) times it, and the shifts are nothing. A font that says nothing of
        // those keeps the proportions the constants were given here before.
        double FontFallback(double sizePt, double thicknesses, double emFallback)
        {
            if (ResolveFont(sizePt) is { Typeface: { } typeface } font && typeface.Metrics.UnderlineThickness > 0 && font.FontUnitsPerEm > 0)
                return typeface.Metrics.UnderlineThickness * thicknesses * sizePt / font.FontUnitsPerEm * PixelsPerPoint;

            return emFallback * sizePt * PixelsPerPoint;
        }

        double ShiftFallback(double sizePt, double emFallback) =>
            ResolveFont(sizePt) is { Typeface: { } typeface } && typeface.Metrics.UnderlineThickness > 0 ? 0 : emFallback * sizePt * PixelsPerPoint;

        public double AxisHeight(double sizePt) =>
            _constants is null && ResolveFont(sizePt) is { Typeface: { } typeface } font && typeface.Metrics is { HasMeasuredXHeight: true, XHeight: > 0 } && font.FontUnitsPerEm > 0
                ? typeface.Metrics.XHeight / 2.0 * sizePt / font.FontUnitsPerEm * PixelsPerPoint
                : Val(c => c.AxisHeight, 0.25, sizePt);
        public double FractionRuleThickness(double sizePt) => _constants is null ? FontFallback(sizePt, 1, 0.04) : Val(c => c.FractionRuleThickness, 0.04, sizePt);
        public double FractionNumeratorShiftUp(double sizePt, bool displayStyle) => _constants is null ? ShiftFallback(sizePt, displayStyle ? 0.677 : 0.394) :
            displayStyle ? Val(c => c.FractionNumeratorDisplayStyleShiftUp, 0.677, sizePt) : Val(c => c.FractionNumeratorShiftUp, 0.394, sizePt);
        public double FractionDenominatorShiftDown(double sizePt, bool displayStyle) => _constants is null ? ShiftFallback(sizePt, displayStyle ? 0.686 : 0.345) :
            displayStyle ? Val(c => c.FractionDenominatorDisplayStyleShiftDown, 0.686, sizePt) : Val(c => c.FractionDenominatorShiftDown, 0.345, sizePt);
        public double FractionNumeratorGapMin(double sizePt, bool displayStyle) => _constants is null ? FontFallback(sizePt, displayStyle ? 3 : 1, displayStyle ? 0.12 : 0.04) :
            displayStyle ? Val(c => c.FractionNumDisplayStyleGapMin, 0.12, sizePt) : Val(c => c.FractionNumeratorGapMin, 0.04, sizePt);
        public double FractionDenominatorGapMin(double sizePt, bool displayStyle) => _constants is null ? FontFallback(sizePt, displayStyle ? 3 : 1, displayStyle ? 0.12 : 0.04) :
            displayStyle ? Val(c => c.FractionDenomDisplayStyleGapMin, 0.12, sizePt) : Val(c => c.FractionDenominatorGapMin, 0.04, sizePt);
        public double StackTopShiftUp(double sizePt, bool displayStyle) => _constants is null ? ShiftFallback(sizePt, displayStyle ? 0.677 : 0.394) :
            displayStyle ? Val(c => c.StackTopDisplayStyleShiftUp, 0.677, sizePt) : Val(c => c.StackTopShiftUp, 0.394, sizePt);
        public double StackBottomShiftDown(double sizePt, bool displayStyle) => _constants is null ? ShiftFallback(sizePt, displayStyle ? 0.686 : 0.345) :
            displayStyle ? Val(c => c.StackBottomDisplayStyleShiftDown, 0.686, sizePt) : Val(c => c.StackBottomShiftDown, 0.345, sizePt);
        public double StretchStackTopShiftUp(double sizePt) => Val(c => c.StretchStackTopShiftUp, 0.45, sizePt);
        public double StretchStackBottomShiftDown(double sizePt) => Val(c => c.StretchStackBottomShiftDown, 0.6, sizePt);
        public double StretchStackGapBelowMin(double sizePt) => Val(c => c.StretchStackGapBelowMin, 0.166, sizePt);
        public double OverbarVerticalGap(double sizePt) => Val(c => c.OverbarVerticalGap, 0.111, sizePt);
        public double OverbarExtraAscender(double sizePt) => Val(c => c.OverbarExtraAscender, 0.056, sizePt);
        public double UnderbarVerticalGap(double sizePt) => Val(c => c.UnderbarVerticalGap, 0.111, sizePt);
        public double UnderbarExtraDescender(double sizePt) => Val(c => c.UnderbarExtraDescender, 0.056, sizePt);
        public double AccentBaseHeight(double sizePt) => Val(c => c.AccentBaseHeight, 0.45, sizePt);
        public double StackGapMin(double sizePt, bool displayStyle) => _constants is null ? FontFallback(sizePt, displayStyle ? 7 : 3, displayStyle ? 0.28 : 0.12) :
            displayStyle ? Val(c => c.StackDisplayStyleGapMin, 0.28, sizePt) : Val(c => c.StackGapMin, 0.12, sizePt);
        public double FractionNumeratorGapMin(double sizePt) => Val(c => c.FractionNumeratorGapMin, 0.04, sizePt);
        public double FractionDenominatorGapMin(double sizePt) => Val(c => c.FractionDenominatorGapMin, 0.04, sizePt);
        public double RadicalRuleThickness(double sizePt) => Val(c => c.RadicalRuleThickness, 0.04, sizePt);
        public double RadicalVerticalGap(double sizePt) => Val(c => c.RadicalVerticalGap, 0.05, sizePt);
        public double RadicalVerticalGap(double sizePt, bool displayStyle) =>
            displayStyle ? Val(c => c.RadicalDisplayStyleVerticalGap, 0.075, sizePt) : Val(c => c.RadicalVerticalGap, 0.05, sizePt);
        public double RadicalExtraAscender(double sizePt) => Val(c => c.RadicalExtraAscender, 0.04, sizePt);
        public double RadicalKernBeforeDegree(double sizePt) => Val(c => c.RadicalKernBeforeDegree, 5.0 / 18, sizePt);
        public double RadicalKernAfterDegree(double sizePt) => Val(c => c.RadicalKernAfterDegree, -10.0 / 18, sizePt);
        public double RadicalDegreeBottomRaisePercent(double sizePt) => _constants?.RadicalDegreeBottomRaisePercent ?? 60;
        public double SubscriptShiftDown(double sizePt) => Val(c => c.SubscriptShiftDown, 0.15, sizePt);
        public double SubscriptTopMax(double sizePt) => Val(c => c.SubscriptTopMax, 0.4, sizePt);
        public double SuperscriptShiftUp(double sizePt) => Val(c => c.SuperscriptShiftUp, 0.36, sizePt);
        public double SuperscriptShiftUp(double sizePt, bool cramped) =>
            cramped ? Val(c => c.SuperscriptShiftUpCramped, 0.289, sizePt) : SuperscriptShiftUp(sizePt);
        public double SubscriptBaselineDropMin(double sizePt) => _constants is null ? ShiftFallback(sizePt, 0.05) : Val(c => c.SubscriptBaselineDropMin, 0.05, sizePt);
        public double SuperscriptBaselineDropMax(double sizePt) => _constants is null ? ShiftFallback(sizePt, 0.386) : Val(c => c.SuperscriptBaselineDropMax, 0.386, sizePt);
        public double SuperscriptBottomMin(double sizePt) => Val(c => c.SuperscriptBottomMin, 0.108, sizePt);
        public double SuperscriptBottomMaxWithSubscript(double sizePt) => Val(c => c.SuperscriptBottomMaxWithSubscript, 0.4, sizePt);
        public double SpaceAfterScript(double sizePt) => Val(c => c.SpaceAfterScript, 0.056, sizePt);
        public double SubSuperscriptGapMin(double sizePt) => Val(c => c.SubSuperscriptGapMin, 0.15, sizePt);
        public double StretchStackGapAboveMin(double sizePt) => Val(c => c.StretchStackGapAboveMin, 0.1, sizePt);
        public double StackGapMin(double sizePt) => Val(c => c.StackGapMin, 0.15, sizePt);
        public double UpperLimitGapMin(double sizePt) => Val(c => c.UpperLimitGapMin, 0.111, sizePt);
        public double UpperLimitBaselineRiseMin(double sizePt) => Val(c => c.UpperLimitBaselineRiseMin, 0.2, sizePt);
        public double LowerLimitGapMin(double sizePt) => Val(c => c.LowerLimitGapMin, 0.166, sizePt);
        public double LowerLimitBaselineDropMin(double sizePt) => Val(c => c.LowerLimitBaselineDropMin, 0.6, sizePt);

        /// <summary>MathML's <c>thickmathspace</c> named length (5 mu = 5/18 em) - this engine's
        /// simplified default inter-operator spacing (see MathLayoutEngine's file header).</summary>
        public double ThickMathSpace(double sizePt) => sizePt * 5.0 / 18 * PixelsPerPoint;

        double OwnRatio(FontMetric metric, double sizePt) =>
            FontMetricMeasurement.Ratio(ResolveFont(sizePt), metric, PixelsPerPoint);

        double RootRatio(FontMetric metric) => RootFonts?.GetRatio(metric, true) ?? FontMetricRatios.Approximate(metric);

        /// <summary>Converts a <see cref="MathLength"/> to the working unit space at
        /// <paramref name="sizePt"/> (the reference size <c>em</c>/<c>%</c>/<c>mu</c> resolve against).</summary>
        public double Length(MathLength length, double sizePt, double? lineHeight = null) => length.Unit switch
        {
            MathLengthUnit.Lh when lineHeight is { } declared => length.Value * declared,
            MathLengthUnit.Pt => length.Value * PixelsPerPoint,
            MathLengthUnit.Px => length.Value * 0.75 * PixelsPerPoint,
            MathLengthUnit.In => length.Value * 72 * PixelsPerPoint,
            MathLengthUnit.Cm => length.Value * 72 / 2.54 * PixelsPerPoint,
            MathLengthUnit.Mm => length.Value * 72 / 25.4 * PixelsPerPoint,
            MathLengthUnit.Q => length.Value * 72 / 101.6 * PixelsPerPoint,
            MathLengthUnit.Pc => length.Value * 12 * PixelsPerPoint,
            MathLengthUnit.Em => length.Value * sizePt * PixelsPerPoint,
            // ex/ch/cap/ic/lh are measured from the math font at this size (CSS Values and Units 4 §6.1.1); each
            // ratio is a fraction of that font's em, so it scales by the same size em/% do.
            MathLengthUnit.Ex => length.Value * OwnRatio(FontMetric.Ex, sizePt) * sizePt * PixelsPerPoint,
            MathLengthUnit.Ch => length.Value * OwnRatio(FontMetric.Ch, sizePt) * sizePt * PixelsPerPoint,
            MathLengthUnit.Cap => length.Value * OwnRatio(FontMetric.Cap, sizePt) * sizePt * PixelsPerPoint,
            MathLengthUnit.Ic => length.Value * OwnRatio(FontMetric.Ic, sizePt) * sizePt * PixelsPerPoint,
            MathLengthUnit.Lh => length.Value * OwnRatio(FontMetric.Lh, sizePt) * sizePt * PixelsPerPoint,
            MathLengthUnit.Rem => length.Value * RootSizePt * PixelsPerPoint,
            MathLengthUnit.Rex => length.Value * RootRatio(FontMetric.Ex) * RootSizePt * PixelsPerPoint,
            MathLengthUnit.Rch => length.Value * RootRatio(FontMetric.Ch) * RootSizePt * PixelsPerPoint,
            MathLengthUnit.Rcap => length.Value * RootRatio(FontMetric.Cap) * RootSizePt * PixelsPerPoint,
            MathLengthUnit.Ric => length.Value * RootRatio(FontMetric.Ic) * RootSizePt * PixelsPerPoint,
            MathLengthUnit.Rlh => length.Value * RootRatio(FontMetric.Lh) * RootSizePt * PixelsPerPoint,
            MathLengthUnit.Vw when Viewport is { } v => length.Value / 100.0 * v.Width,
            MathLengthUnit.Vh when Viewport is { } v => length.Value / 100.0 * v.Height,
            MathLengthUnit.Vmin when Viewport is { } v => length.Value / 100.0 * Math.Min(v.Width, v.Height),
            MathLengthUnit.Vmax when Viewport is { } v => length.Value / 100.0 * Math.Max(v.Width, v.Height),
            MathLengthUnit.Percent => length.Value / 100.0 * sizePt * PixelsPerPoint,
            MathLengthUnit.Mu => length.Value / 18.0 * sizePt * PixelsPerPoint,
            _ => 0,
        };
    }
}
