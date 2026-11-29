using PeachDrawing.Core;

namespace PeachBrackets.MathML
{
    /// <summary>
    /// The root of a built MathML presentation tree (mirrors <c>SvgDocument</c>'s role for SVG) -
    /// returned by <see cref="MathTreeBuilder.Build"/> and consumed by <c>MathLayoutEngine</c>.
    /// </summary>
    internal sealed class MathDocument
    {
        /// <summary>The presentation-markup root (with <c>&lt;semantics&gt;</c> already unwrapped to its
        /// first, presentation-markup child - see <see cref="MathTreeBuilder"/>).</summary>
        public required MathNode Root { get; init; }

        /// <summary>Whether the formula is set right to left where no element of it says otherwise: the direction of the <c>math</c> element.</summary>
        public bool RightToLeft { get; set; }

        /// <summary>The <c>&lt;math&gt;</c> element's own <c>display</c> attribute: <c>"block"</c> or
        /// <c>"inline"</c> (the initial value, MathML Core §2.1). Read by <c>CssBoxMath</c> - a
        /// <c>display="block"</c> formula still participates in ordinary HTML inline-replaced-element
        /// flow the same way an inline <c>&lt;svg&gt;</c> does; this only affects the initial
        /// <c>displaystyle</c>/sizing MathML Core itself defines, not CSS box-level display.</summary>
        public required string Display { get; init; }

        /// <summary>
        /// Resolves the formula's one math typeface (the root <c>&lt;math&gt;</c> element's own
        /// cascaded font-family/style/weight - see <see cref="MathTreeBuilder"/>'s remarks) at an
        /// explicit point size. <see cref="MathLayoutEngine"/> uses this for every distinct
        /// scriptlevel-scaled size a formula needs, rather than resolving a separate font per node's own
        /// (possibly different) CSS font-family - the whole formula renders in one consistent typeface,
        /// which both matches how real math fonts are actually authored/used and keeps every structural
        /// measurement (fraction bars, radicals, stretchy variants) anchored to one MATH table.
        /// </summary>
        public required System.Func<double, Font> ResolveFont { get; init; }

        /// <summary>Finds the font that draws a character the formula's font has no glyph for, at a point size. Null when the formula has no way to look one up.</summary>
        public System.Func<double, System.Text.Rune, Font?>? ResolveFallbackFont { get; init; }

        /// <summary>The viewport's width and height in layout units, for the viewport units; null when there is none.</summary>
        public (double Width, double Height)? Viewport { get; init; }

        /// <summary>The root element's font, for the root-relative units (<c>rem</c>/<c>rex</c>/<c>rch</c>/...).
        /// Null when the formula was not built from a live HTML box, which takes each unit's spec fallback.</summary>
        public PeachBrackets.Css.IFontMetricSource? RootFonts { get; set; }

        /// <summary>The root element's font-size in points (what 1rem is), or null to use the formula's own size.</summary>
        public double? RootFontSizePt { get; set; }
    }
}
