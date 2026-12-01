using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachDrawing.Text.Unicode;
using System;
using System.Collections.Generic;
using PeachBrackets.Html.Parse;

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
        /// Specified (not var()-resolved) values of this box's CSS custom properties (--foo), keyed by
        /// their case-sensitive name. Null when no custom property has been declared or inherited.
        /// </summary>
        public Dictionary<string, string>? CustomProperties
        {
            get => _computedStyle.CustomProperties;
            set => _computedStyle = _computedStyle.SetPropertyValue(_computedStyle.CustomProperties, value, static (s, v) => s with { CustomProperties = v });
        }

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

        /// <summary>
        /// Set when a <c>line-height</c> declaration was applied to this box during the cascade, so
        /// <see cref="ResolveDeclaredLineHeight"/> knows the stored value was declared HERE (and must be made
        /// absolute) rather than inherited (already absolute, or a bare number).
        /// </summary>
        internal bool LineHeightDeclared { get; set; }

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

        /// <summary>Whether <c>math-depth</c> was declared on the element rather than inherited.</summary>
        internal abstract bool MathDepthDeclared { get; set; }

        /// <summary>The values derived from this carrier's style (the actual font, the lengths resolved against it).</summary>
        internal abstract DerivedStyle DerivedStyle { get; }

        /// <summary>The carrier whose style this one inherits from, or null for the root.</summary>
        internal abstract StyleCarrier? ParentCarrier { get; }

        /// <summary>The element this style is of, as the selector and <c>var()</c> code see an element: its attributes, its place among its siblings, its custom properties.</summary>
        internal abstract ICssDomNode SelectorNode { get; }

        /// <summary>The source tag of the element this style is of, or null for a style that is no element's.</summary>
        internal abstract HtmlTag? ElementTag { get; }

        /// <summary>Whether the element is inside content of the SVG or MathML namespace (and not at an integration point back to HTML).</summary>
        internal abstract bool InForeignContent { get; }

        /// <summary>Whether this is a MathML formula's own box (the root a formula's layout is made for).</summary>
        internal virtual bool IsFormulaBox => false;

        /// <summary>
        /// Whether a declaration of this element used <c>sibling-index()</c> or <c>sibling-count()</c>. Its style
        /// then depends on its place among its siblings, so a sibling with the same tag and attributes must not
        /// adopt it (see <c>DomParser</c>'s sibling style sharing).
        /// </summary>
        internal bool UsesSiblingPosition { get; set; }

        /// <summary>Whether this carrier is the style of an element (a box with no element, an anonymous or text box, has none).</summary>
        internal abstract bool HasElement { get; }

        /// <summary>Whether the document is laid out for a screen, which gives it the browsers' default type size and keyword scale.</summary>
        internal abstract bool IsScreenMedia { get; }

        /// <summary>The document's <c>@font-palette-values</c> registry, or null when none.</summary>
        internal abstract IReadOnlyDictionary<(string Name, string Family), RegisteredFontPalette>? FontPaletteValuesRegistry { get; }

        /// <summary>The document's <c>@font-feature-values</c> registry, or null when none.</summary>
        internal abstract IReadOnlyDictionary<(string Family, FontFeatureValueBlockKind Kind, string Name), RegisteredFontFeatureValues>? FontFeatureValuesRegistry { get; }

        /// <summary>The language of the element, from its <c>lang</c> or what it inherits.</summary>
        internal abstract string? Language { get; }

        /// <summary>Whether this is a part of an inline box a block split in two.</summary>
        internal abstract bool IsInlineBoxSplitByBlock { get; set; }

        /// <summary>The sizes the container-relative units (<c>cqw</c> and the rest) are taken against, where there is a size container.</summary>
        internal abstract (double? WidthPt, double? HeightPt, double? InlineSizePt, double? BlockSizePt) GetContainerRelativeUnitBasis();

        /// <summary>The sizes the viewport units are taken against.</summary>
        internal abstract (double? ViewportWidthPt, double? ViewportHeightPt, double? ViewportInlineSizePt, double? ViewportBlockSizePt) GetViewportUnitBasis();

        /// <summary>The font of a family at a size, from the container's cache; null when the family cannot be had.</summary>
        internal abstract Font? GetCachedFont(string fontFamily, double fsize, PaintFontStyle st, double? weight = null, double? stretch = null, double? obliqueSkewSinus = null, string? variations = null);

        /// <summary>The font of a family that has a codepoint, from the container's cache.</summary>
        internal abstract Font? GetCachedFontForCodepoint(string fontFamily, double fsize, PaintFontStyle st, System.Text.Rune codepoint, double? weight = null, double? stretch = null, double? obliqueSkewSinus = null, EmojiPresentation presentation = EmojiPresentation.NoPreference, string? variations = null);

        /// <summary>A CSS color as a paint color, in the color scheme of this carrier.</summary>
        internal abstract PaintColor GetActualColor(string colorStr);

        /// <summary>Gets the size of 1em, per spec: the element's own computed font-size.</summary>
        public double GetEmHeight() => DerivedStyle.GetEmHeight();

        /// <summary>Gets the height of the root font.</summary>
        public double GetRemHeight() => DerivedStyle.GetRemHeight();

        /// <summary>Whether padding applies to the element: not to table row groups, rows and columns (CSS 2.1 section 8.4); a cell does take padding.</summary>
        internal bool PaddingApplies => DerivedStyle.ActualDisplay is not (Keywords.TableRowGroup or Keywords.TableHeaderGroup or Keywords.TableFooterGroup
            or Keywords.TableRow or Keywords.TableColumnGroup or Keywords.TableColumn);

        /// <summary>The container's cache that equal areas are interned in, or null when the carrier is in none.</summary>
        internal virtual StyleTransitionCache? Transitions => null;

        /// <summary>The values derived from the style that a write to a property makes stale, or null when the carrier derives none.</summary>
        internal virtual DerivedStyle? Derived => null;
    }
}
