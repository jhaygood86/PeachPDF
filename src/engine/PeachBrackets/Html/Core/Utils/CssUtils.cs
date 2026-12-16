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

using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Html.Utils
{
    /// <summary>
    /// Utility method for handling CSS stuff.
    /// </summary>
    internal static class CssUtils
    {
        /// <summary>
        /// Gets the white space width of the specified box
        /// </summary>
        /// <param name="g"></param>
        /// <param name="box"></param>
        /// <returns></returns>
        public static double WhiteSpace(Canvas g, CssBox box) => box.ActualSpaceFont.GetWhitespaceWidth(g) + AddedWordSpacing(box);

        /// <summary>
        /// The space <c>word-spacing</c> adds to each word-separator character (CSS Text 3 §7.1): its declared length, or zero for
        /// <c>normal</c>.
        /// </summary>
        /// <param name="box">the box whose <c>word-spacing</c> to resolve</param>
        /// <returns>the added space, in layout units</returns>
        public static double AddedWordSpacing(CssBox box) =>
            // word-spacing is a plain length in the same layout coordinate space as margin/padding/
            // width/etc.; ParseLength resolves every unit (including spec-correct CSS px) through
            // the shared Length.ToPixels conversion.
            box.WordSpacing.Value is { IsValue: true, Value: { } wordSpacing }
                ? CssValueParser.ParseLength(wordSpacing, 0, box)
                : 0;

        /// <summary>
        /// Get CSS box property value by the CSS name.<br/>
        /// Used as a mapping between CSS property and the class property.
        /// </summary>
        /// <param name="cssBox">the CSS box to get it's property value</param>
        /// <param name="propName">the name of the CSS property</param>
        /// <returns>the value of the property, null if no such property exists</returns>
        public static string? GetPropertyValue(StyleCarrier cssBox, string propName) =>
            CssPropertyRegistry.Get(cssBox, propName);

        /// <summary>
        /// Snapshots all known property values from a CssBox into a dictionary.
        /// Used to capture the revert target between cascade origin phases.
        /// </summary>
        public static Dictionary<string, string?> SnapshotProperties(StyleCarrier box)
        {
            var snapshot = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in CssPropertyRegistry.SnapshotPropertyNames)
                snapshot[name] = GetPropertyValue(box, name);
            return snapshot;
        }

        /// <summary>
        /// Snapshots this box's custom property values, for use as the revert/revert-layer target of a
        /// later cascade phase. Custom property names are case-sensitive, unlike <see cref="SnapshotProperties"/>'s
        /// known-property snapshot, so this uses a separate, ordinal-case-sensitive dictionary.
        /// </summary>
        public static Dictionary<string, string>? SnapshotCustomProperties(StyleCarrier box)
        {
            return box.CustomProperties is { Count: > 0 } ? [with(box.CustomProperties)] : null;
        }

        /// <summary>
        /// Set CSS box property value by the CSS name.<br/>
        /// Used as a mapping between CSS property and the class property.
        /// </summary>
        /// <param name="valueParser">the css value parser to use</param>
        /// <param name="cssBox">the CSS box to set it's property value</param>
        /// <param name="propName">the name of the CSS property</param>
        /// <param name="value">the value to set</param>
        public static void SetPropertyValue(CssValueParser valueParser, StyleCarrier cssBox, string propName, string value)
        {
            // Screen media has no pages, so the values that name a page area do not exist there. No browser implements them, and an unknown value
            // drops the declaration, leaving the box as it would have been without it.
            if (cssBox.HtmlContainer is { Continuous: true } && IsPagedMediaOnlyValue(propName, value))
                return;

            // Stamp after the set so a logical/physical conflict on one edge can later be settled by which
            // was declared last (CssBox.ResolveLogicalProperties). Cheap for the 99% of properties it ignores.
            if (CssPropertyRegistry.TrySet(valueParser, cssBox, propName, value))
                cssBox.NoteDeclarationOrder(propName);
        }

        // float: footnote / top / bottom / top-bottom / snap / inside / outside, and position: running() (css-gcpm-3, css-page-floats-3) only mean
        // something against a page or a page margin box.
        private static bool IsPagedMediaOnlyValue(string propName, string value)
        {
            if (propName.Equals("float", StringComparison.OrdinalIgnoreCase))
            {
                var keyword = value.Trim();
                return keyword.StartsWith("footnote", StringComparison.OrdinalIgnoreCase)
                    || keyword.Equals("top", StringComparison.OrdinalIgnoreCase)
                    || keyword.Equals("bottom", StringComparison.OrdinalIgnoreCase)
                    || keyword.StartsWith("top-bottom", StringComparison.OrdinalIgnoreCase)
                    || keyword.StartsWith("snap", StringComparison.OrdinalIgnoreCase)
                    || keyword.Equals("inside", StringComparison.OrdinalIgnoreCase)
                    || keyword.Equals("outside", StringComparison.OrdinalIgnoreCase);
            }

            return propName.Equals("position", StringComparison.OrdinalIgnoreCase)
                && value.TrimStart().StartsWith("running", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Whether <paramref name="propName"/> has a typed fast-path setter at all. The cheap question —
        /// a lookup in the same two-entry table <see cref="TrySetTypedPropertyValue"/> uses — so a caller
        /// can ask it before doing anything more expensive on a property that has no fast path.
        /// </summary>
        /// <param name="propName">the name of the CSS property</param>
        /// <returns>true when a typed setter is registered for <paramref name="propName"/></returns>
        public static bool HasTypedPropertySetter(string propName) => _typedPropertySetters.ContainsKey(propName);

        /// <summary>
        /// Assigns a property's already-parsed, strongly-typed value straight onto a <see cref="CssBox"/> from
        /// its Layer A <see cref="ITypedPropertyValue{T}"/> carrier, without re-parsing the authored string.
        /// Returns false when <paramref name="propName"/> has no typed setter, or when
        /// <paramref name="declaredValue"/> is not the matching typed carrier (e.g. a global-keyword value) — the
        /// caller then falls back to the string setter. The per-name handler knows the concrete <c>T</c>.
        /// </summary>
        /// <remarks>
        /// Not yet subsumed by <see cref="CssPropertyRegistry"/>: the generator doesn't emit a typed fast path
        /// yet (only grid-template-columns/-rows have one, and only here) — see CLAUDE.md's generator section.
        /// </remarks>
        public static bool TrySetTypedPropertyValue(StyleCarrier cssBox, string propName, IPropertyValue declaredValue)
        {
            return declaredValue is not null
                   && _typedPropertySetters.TryGetValue(propName, out var setter)
                   && setter(cssBox, declaredValue);
        }

        private static readonly FrozenDictionary<string, Func<StyleCarrier, IPropertyValue, bool>> _typedPropertySetters =
            new Dictionary<string, Func<StyleCarrier, IPropertyValue, bool>>
            {
                ["grid-template-columns"] = (b, dv) =>
                {
                    if (!dv.TryGetValue<GridTemplate>(out var t)) return false;
                    b.GridTemplateColumns = t;
                    return true;
                },
                ["grid-template-rows"] = (b, dv) =>
                {
                    if (!dv.TryGetValue<GridTemplate>(out var t)) return false;
                    b.GridTemplateRows = t;
                    return true;
                },
            }.ToFrozenDictionary(StringComparer.Ordinal);

        /// <summary>
        /// Substitutes this box's own <c>color</c> for every <c>currentColor</c> it carries, now that
        /// that color is final.
        /// </summary>
        /// <remarks>
        /// The four <c>border-*-color</c> longhands are deliberately NOT in this list, and are the only
        /// color properties that are not. They stay at the literal <c>currentcolor</c> and are resolved
        /// per box, at used-value time, by <c>DerivedStyle.ResolveBorderSideColor</c> - see there for
        /// the two reasons (a bevelled side resolves to a fixed base rather than to <c>color</c>, and
        /// <c>border-color: inherit</c> must hand a child the unresolved keyword so it resolves against
        /// its own color, as in a browser).
        /// <para>
        /// <c>outline-color</c> and <c>column-rule-color</c> do belong here: Blink's substitution lives
        /// on the four border longhands only (<c>OutlineColor</c>/<c>ColumnRuleColor::ColorIncludingFallback</c>
        /// resolve against <c>GetCurrentColor()</c>), and Chrome 153 agrees - <c>outline: 20px inset;
        /// color: red</c> paints a shaded red, not the base. An outline really is bevelled by
        /// <see cref="BorderBevelColors"/> here (<c>OutlineRegionPainter</c>), so that exemption is
        /// load-bearing; a column rule is not - <c>FragmentPainter.PaintColumnRules</c> maps only
        /// <c>dashed</c>/<c>dotted</c> to a dash style and strokes every other style as a plain line of
        /// <c>ActualColumnRuleColor</c> - so for that one the exemption is only what keeps it right if a
        /// bevelled <c>column-rule-style</c> ever starts being shaded. Neither is inheritable in a way
        /// that would notice the difference.
        /// </para>
        /// </remarks>
        public static void ApplyCurrentColor(StyleCarrier box, CssValueParser valueParser)
        {
            var colorValue = GetPropertyValue(box, "color") ?? Keywords.Initial;

            ResolveCurrentColor(box, valueParser, "background-color", colorValue);
            ResolveCurrentColor(box, valueParser, "column-rule-color", colorValue);
            ResolveCurrentColor(box, valueParser, "outline-color", colorValue);
        }

        private static void ResolveCurrentColor(StyleCarrier box, CssValueParser valueParser, string propertyName, string baseColor)
        {
            var value = GetPropertyValue(box, propertyName);

            if (value is not null && value.Equals(Keywords.CurrentColor, StringComparison.OrdinalIgnoreCase))
            {
                SetPropertyValue(valueParser, box, propertyName, baseColor);
            }
            else if (value is not null && CssValueParser.HasNestedCurrentColor(value))
            {
                // color-mix(in srgb, currentcolor, red): currentcolor is the element's color wherever a <color> is accepted, so the whole
                // function is read with it and stored as the color it comes to.
                var resolved = valueParser.GetActualColor(value, valueParser.GetActualColor(baseColor));
                SetPropertyValue(valueParser, box, propertyName, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"rgba({resolved.R}, {resolved.G}, {resolved.B}, {resolved.A / 255.0:0.####})"));
            }
        }
    }
}
