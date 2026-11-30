namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// What holds the properties the cascade writes: the style an element computes to (<see cref="Dom.ComputedStyle"/>), through the same accessors for every property.
    /// The accessors are generated from <c>css-properties.json</c> into this class (<c>StylePropertiesEmitter</c>); <see cref="CssBox"/> is a carrier whose style is the one its box
    /// is laid out by, and a builder that holds the style of an element alone is another, which is what lets the cascade be run for an element without a box.
    /// </summary>
    internal abstract partial class StyleCarrier
    {
        /// <summary>The state only an unusual carrier has (see <see cref="BoxRareState"/>), null for the rest: the logical longhands among it.</summary>
        protected BoxRareState? _rare;

        /// <summary>The CSS properties held. Immutable areas, shared with every carrier that has the same value (see <see cref="Dom.ComputedStyle"/>).</summary>
        protected ComputedStyle _computedStyle = ComputedStyle.Default;

        /// <summary>The CSS properties cascaded onto this carrier. See <see cref="Dom.ComputedStyle"/>.</summary>
        internal ComputedStyle ComputedStyle => _computedStyle;

        /// <summary>
        /// Puts every property back to its initial value by re-pointing at the shared <see cref="Dom.ComputedStyle.Default"/>, which <i>is</i> the all-initial state.
        /// </summary>
        /// <remarks>
        /// The cascade's defaulting step (CSS Cascade 4 §2.1) otherwise re-parses the whole initial-value table one property at a time for any carrier that has already been
        /// touched. Every area is copy-on-write, so sharing the singleton is safe and the first later write forks it - the same thing a never-touched carrier already does.
        /// </remarks>
        internal void ResetComputedStyleToInitial() => _computedStyle = ComputedStyle.Default;

        /// <summary>Takes <paramref name="style"/> as this carrier's whole computed style: it is immutable, so carriers can hold the same instance.</summary>
        internal void AdoptComputedStyle(ComputedStyle style) => _computedStyle = style;

        /// <summary>
        /// Gives a length in <c>em</c> as points, against the font this carrier's element has: what the cascade writes for a property whose value is eagerly resolved, so that what
        /// descendants inherit is not re-resolved against their own font. The one thing the generated accessors need of the resolution of values, and the seam where the resolution context goes.
        /// </summary>
        internal abstract string NoEms(string length);

        /// <summary>Like <see cref="NoEms"/>, for <c>text-indent</c>'s compound value.</summary>
        internal abstract string NoEmsTextIndent(string value);

        /// <summary>The container the document is in (its resource loading, its color scheme), or null when the carrier is in none.</summary>
        public abstract HtmlContainerInt? HtmlContainer { get; set; }

        /// <summary>Whether the carrier is styled for a dark color scheme now (what <c>light-dark()</c> and the images of a property answer to).</summary>
        internal abstract bool UsesDarkColorSchemeNow { get; }

        /// <summary>Resolves the relative forms of a <c>font-size</c> value to points against the parent's font (see <see cref="NoEms"/>).</summary>
        internal abstract string ResolveFontSizeValueComputation(string value);

        /// <summary>Resolves a <c>line-height</c> value against the font (see <see cref="NoEms"/>).</summary>
        internal abstract string ResolveLineHeightValueComputation(string value);

        /// <summary>Whether <c>math-depth</c> was declared on the element rather than inherited.</summary>
        internal abstract bool MathDepthDeclared { get; set; }

        /// <summary>The container's cache that equal areas are interned in, or null when the carrier is in none.</summary>
        internal virtual StyleTransitionCache? Transitions => null;

        /// <summary>The values derived from the style that a write to a property makes stale, or null when the carrier derives none.</summary>
        internal virtual DerivedStyle? Derived => null;
    }
}
