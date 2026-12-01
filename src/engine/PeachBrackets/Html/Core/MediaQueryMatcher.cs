#nullable enable

using System;
using System.Linq;
using System.Runtime.CompilerServices;
using PeachBrackets.Css;

namespace PeachBrackets.Html
{
    /// <summary>
    /// Evaluates a rule's enclosing <c>@media</c> chain against a <see cref="MediaQueryContext"/>, so
    /// feature conditions (<c>min-width</c>, range syntax like <c>width &gt;= 48rem</c>,
    /// <c>orientation</c>, <c>resolution</c>, <c>prefers-color-scheme</c>, …) actually gate which rules
    /// apply — the fix for issue #235's <c>@media</c> half. Media Queries 4.
    /// </summary>
    /// <remarks>
    /// Any feature this matcher cannot actually evaluate causes its <c>@media</c> block to be ignored — a
    /// feature name the CSS-OM does not register fails to parse and its query becomes <c>not all</c>
    /// (matches nothing) upstream, and a registered feature this matcher does not model hits the
    /// <c>default</c> arm and returns <c>false</c>. Both are Media Queries 4's "unknown feature is false":
    /// rather than apply rules guarded by a condition we can't test, the block is dropped. A feature that
    /// IS modeled but whose runtime context is missing (e.g. a <c>width</c> query with no page geometry,
    /// as in standalone SVG) stays permissive — that is an unknown *context*, not an unsupported feature.
    /// </remarks>
    internal static class MediaQueryMatcher
    {
        /// <summary>
        /// True if every level of the enclosing <c>@media</c> chain matches (nesting is conjunctive), or
        /// the rule isn't nested in any <c>@media</c> at all. Within one level's comma-separated media
        /// query list, at least one query must match.
        /// </summary>
        internal static bool Matches(MediaList[]? enclosingMedia, MediaQueryContext context)
        {
            if (enclosingMedia is null) return true;

            // The cascade asks this once per candidate rule per box, and the answer only changes with the context (the page size, the
            // colour scheme, the input devices...), so it is remembered for the chain it was asked of and is worked out again only when the
            // context is not the one it was worked out for. Keyed weakly by the chain (the rule index owns it), so it goes with its stylesheet.
            if (Memo.TryGetValue(enclosingMedia, out var cached) && cached.Context.Equals(context))
                return cached.Result;

            var result = Evaluate(enclosingMedia, context);
            Memo.AddOrUpdate(enclosingMedia, new CachedMatch(context, result));
            return result;
        }

        /// <summary>
        /// Whether the rules under <paramref name="enclosingMedia"/> apply to a document in quirks mode and to no other: some level of the chain is a
        /// list whose every query is the boolean <c>(-peachpdf-quirks-mode)</c>.
        /// </summary>
        internal static bool RequiresQuirksMode(MediaList[]? enclosingMedia)
        {
            if (enclosingMedia is null) return false;

            foreach (var mediaList in enclosingMedia)
            {
                var all = true;
                var any = false;
                foreach (var medium in mediaList)
                {
                    any = true;
                    if (medium.IsInverse || !medium.Features.Any(f => f.Name == FeatureNames.QuirksMode && !f.HasValue))
                    {
                        all = false;
                        break;
                    }
                }

                if (all && any) return true;
            }

            return false;
        }

        private sealed class CachedMatch(MediaQueryContext context, bool result)
        {
            internal readonly MediaQueryContext Context = context;
            internal readonly bool Result = result;
        }

        private static readonly ConditionalWeakTable<MediaList[], CachedMatch> Memo = [];

        private static bool Evaluate(MediaList[] enclosingMedia, MediaQueryContext context)
        {

            foreach (var mediaList in enclosingMedia)
            {
                var anyMatches = false;
                foreach (var medium in mediaList)
                {
                    if (MediumMatches(medium, context))
                    {
                        anyMatches = true;
                        break;
                    }
                }

                if (!anyMatches) return false;
            }

            return true;
        }

        private static bool MediumMatches(Medium medium, MediaQueryContext context)
        {
            // A feature-only query (e.g. `@media (min-width: 768px)`) has no type - treat as `all`.
            var typeMatches = string.IsNullOrEmpty(medium.Type)
                || string.Equals(medium.Type, context.MediaType, StringComparison.OrdinalIgnoreCase)
                || string.Equals(medium.Type, "all", StringComparison.OrdinalIgnoreCase);

            var result = typeMatches && medium.Features.All(feature => FeatureMatches(feature, context));

            // `not` negates the whole query (type + features), per Media Queries 4 §3.1.
            return medium.IsInverse ? !result : result;
        }

        private static bool FeatureMatches(MediaFeature feature, MediaQueryContext context)
        {
            var name = feature.Name.ToLowerInvariant();
            if (name.StartsWith("min-", StringComparison.Ordinal)) name = name[4..];
            else if (name.StartsWith("max-", StringComparison.Ordinal)) name = name[4..];

            switch (name)
            {
                case "width":
                case "device-width":
                case "inline-size":
                    return CompareLength(feature, context.ViewportWidthPt, context.PixelsPerPoint);
                case "height":
                case "device-height":
                case "block-size":
                    return CompareLength(feature, context.ViewportHeightPt, context.PixelsPerPoint);

                case "orientation":
                    if (context.ViewportWidthPt is not { } ow || context.ViewportHeightPt is not { } oh)
                        return true;
                    // MQ4 §4.1: portrait is height ≥ width, so a square viewport is portrait.
                    var orientation = ow > oh ? "landscape" : "portrait";
                    return !feature.HasValue
                        || string.Equals(feature.Value, orientation, StringComparison.OrdinalIgnoreCase);

                case "aspect-ratio":
                case "device-aspect-ratio":
                    if (context.ViewportWidthPt is not { } aw || context.ViewportHeightPt is not { } ah || ah <= 0)
                        return true;
                    if (feature.AsRatio() is not { } ratio) return true;
                    return CompareNumeric(aw / ah, ratio, feature.Comparison);

                case "resolution":
                    if (feature.AsResolution() is not { } res) return true;
                    return CompareNumeric(context.ResolutionDpi, res.To(Resolution.Unit.Dpi), feature.Comparison);

                case "device-pixel-ratio":
                    // Non-standard feature; the value is a plain number of device pixels per CSS px,
                    // i.e. the same as `resolution` in dppx.
                    if (feature.AsRatio() is not { } dpr) return true;
                    return CompareNumeric(context.ResolutionDpi / 96d, dpr, feature.Comparison);

                // PaintColor output: 8 bits/channel, not a color-index or monochrome device, not a grid/tty.
                case "color":
                    return CompareCountOrBoolean(feature, 8);
                case "color-index":
                case "monochrome":
                    return CompareCountOrBoolean(feature, 0);
                case "grid":
                    return CompareCountOrBoolean(feature, 0);

                // A display is scanned progressively and shown in a browser-like window (Media Queries 4 §5.2, Media Queries 5 display-mode); a
                // paged medium reports neither, so those queries stay false for it.
                case "scan":
                    return string.Equals(context.MediaType, "screen", StringComparison.OrdinalIgnoreCase)
                        && MatchesKeyword(feature, "progressive", booleanContextResult: true);
                case "display-mode":
                    return string.Equals(context.MediaType, "screen", StringComparison.OrdinalIgnoreCase)
                        && MatchesKeyword(feature, "browser", booleanContextResult: true);

                case "prefers-color-scheme":
                    var scheme = context.PreferredColorScheme == ColorSchemePreference.Dark ? "dark" : "light";
                    return !feature.HasValue
                        || string.Equals(feature.Value, scheme, StringComparison.OrdinalIgnoreCase);

                // A static PDF cannot animate, hover, or be pointed at, and once painted cannot update.
                // The renderer's stance is `reduce`, which is NOT the `no-preference` resting value, so the
                // boolean form `(prefers-reduced-motion)` is true (MQ5 §5.3).
                case "prefers-reduced-motion":
                    var reduceMotion = (context.Preferences ?? UserPreferences.Default).ReducedMotion;
                    return MatchesKeyword(feature, reduceMotion ? "reduce" : "no-preference", booleanContextResult: reduceMotion);
                // The pointing devices the host reports (none for a PDF, which cannot be pointed at). The value form picks one
                // of the feature's keywords; the boolean form is true unless the device is at its "none" resting state.
                case "hover":
                    return MatchesKeyword(feature, (context.Input ?? InputCapabilities.None).PrimaryCanHover ? "hover" : "none", booleanContextResult: (context.Input ?? InputCapabilities.None).PrimaryCanHover);
                case "any-hover":
                    return MatchesKeyword(feature, (context.Input ?? InputCapabilities.None).AnyCanHover ? "hover" : "none", booleanContextResult: (context.Input ?? InputCapabilities.None).AnyCanHover);
                case "pointer":
                    var primary = (context.Input ?? InputCapabilities.None).PrimaryPointer;
                    return MatchesKeyword(feature, primary == PointerTypes.Fine ? "fine" : primary == PointerTypes.Coarse ? "coarse" : "none", booleanContextResult: primary != PointerTypes.None);
                case "any-pointer":
                    var any = (context.Input ?? InputCapabilities.None).AnyPointers;
                    if (!feature.HasValue) return any != PointerTypes.None;
                    return feature.Value?.ToLowerInvariant() switch
                    {
                        "none" => any == PointerTypes.None,
                        "coarse" => any.HasFlag(PointerTypes.Coarse),
                        "fine" => any.HasFlag(PointerTypes.Fine),
                        _ => false,
                    };
                case "-peachpdf-quirks-mode":
                    // Boolean only: `(-peachpdf-quirks-mode)` is the document being in quirks mode, and `(-peachpdf-quirks-mode: 0)` is it not.
                    return !feature.HasValue || feature.Value == "1" ? context.QuirksMode : !context.QuirksMode;
                case "scripting":
                    return MatchesKeyword(feature, context.Scripting ? "enabled" : "none", booleanContextResult: context.Scripting);
                case "update":
                // A PDF is not drawn under a user agent's forced palette (Media Queries 5, forced-colors), and has no other
                // settings of its reader to report, unless the host passes some in.
                case "forced-colors":
                    var forced = (context.Preferences ?? UserPreferences.Default).ForcedColors;
                    return MatchesKeyword(feature, forced ? "active" : "none", booleanContextResult: forced);
                case "inverted-colors":
                    var inverted = (context.Preferences ?? UserPreferences.Default).InvertedColors;
                    return MatchesKeyword(feature, inverted ? "inverted" : "none", booleanContextResult: inverted);
                case "prefers-contrast":
                    var contrast = (context.Preferences ?? UserPreferences.Default).Contrast;
                    return MatchesKeyword(feature, contrast switch
                    {
                        ContrastPreference.More => "more",
                        ContrastPreference.Less => "less",
                        ContrastPreference.Custom => "custom",
                        _ => "no-preference",
                    }, booleanContextResult: contrast != ContrastPreference.NoPreference);
                case "prefers-reduced-transparency":
                    var reduceTransparency = (context.Preferences ?? UserPreferences.Default).ReducedTransparency;
                    return MatchesKeyword(feature, reduceTransparency ? "reduce" : "no-preference", booleanContextResult: reduceTransparency);
                case "prefers-reduced-data":
                    var reduceData = (context.Preferences ?? UserPreferences.Default).ReducedData;
                    return MatchesKeyword(feature, reduceData ? "reduce" : "no-preference", booleanContextResult: reduceData);

                default:
                    // A registered feature this matcher does not evaluate (e.g. `scan`): treat as not
                    // matching so the whole @media block is ignored, rather than applying rules guarded by
                    // a condition we can't test (see the class remarks).
                    return false;
            }
        }

        /// <summary>
        /// Compares a length-valued feature (e.g. <c>min-width</c>) against a known size in points.
        /// Shared with <see cref="ContainerQueryMatcher"/> (container size queries use the exact same
        /// feature/comparison model @media does, just against a container's size instead of the page's) -
        /// see CLAUDE.md's "don't write two parsers for the same grammar" rule; this is the numeric-
        /// comparison half of that, not grammar, but still one algorithm that shouldn't fork.
        /// </summary>
        /// <param name="feature">The length-valued feature (<c>min-width</c>, <c>height &gt;= ...</c>, etc.)
        /// to compare.</param>
        /// <param name="actualPt">The known size to compare against, or <c>null</c> for no page/container
        /// geometry (matches permissively).</param>
        /// <param name="pixelsPerPoint">The ambient catch-up multiplier (issue #814's convention) -
        /// despite the <c>Pt</c> naming, <paramref name="actualPt"/> is PeachPDF's internal,
        /// <c>PixelsPerPoint</c>-inflated layout coordinate space, not true PDF points, whenever
        /// <c>PixelsPerInch</c> is non-default (issue #820). <c>valuePt</c> below is always resolved in
        /// true CSS points for the unit families this call actually feeds a basis for - absolute units and
        /// <c>em</c>/<c>rem</c>/<c>ex</c>/<c>ch</c> (<c>initialFontPt</c> is a fixed true-point constant) -
        /// so those need this multiply to land in the same space as <paramref name="actualPt"/>, mirroring
        /// <see cref="Parse.CssValueParser.ParseLength(Length,double,Dom.StyleCarrier)"/>'s identical gate. A bare
        /// percentage needs no multiply (its <c>hundredPercent</c> basis, <paramref name="actualPt"/>
        /// itself, is already in the inflated space); container/viewport-relative units currently resolve
        /// to <c>0</c> here regardless (this call passes no container/viewport basis to
        /// <see cref="Length.ToPixels"/>) and are deliberately excluded from the gate too, rather than
        /// multiplying a value that isn't actually in true-point space - if a future change threads a real
        /// basis in for those units, it would already be in the inflated space (see
        /// <see cref="Parse.CssValueParser.ParseLength(Length,double,Dom.StyleCarrier)"/>'s viewport/container branches),
        /// so it must not gain this multiply either.</param>
        internal static bool CompareLength(MediaFeature feature, double? actualPt, double pixelsPerPoint)
        {
            if (actualPt is not { } actual) return true;   // no page geometry → permissive
            if (feature.AsLength() is not { } length) return true;

            // In a media query, `em`/`rem` resolve against the initial font size (16px), NOT the
            // document root's font size (Media Queries 4 §1.3 / §6). 16px = 12pt.
            const double initialFontPt = 16d * PeachBrackets.Css.Length.PointsPerPx;
            var valuePt = length.ToPixels(initialFontPt, initialFontPt, actual);

            var needsCatchUpMultiply = length.NeedsPixelsPerPointCatchUp;
            if (needsCatchUpMultiply) valuePt *= pixelsPerPoint;

            return CompareNumeric(actual, valuePt, feature.Comparison);
        }

        private static bool CompareCountOrBoolean(MediaFeature feature, int actual)
        {
            if (!feature.HasValue) return actual > 0;                       // boolean context, e.g. `(color)`
            if (!int.TryParse(feature.Value, out var value)) return true;   // unparseable → permissive
            return CompareNumeric(actual, value, feature.Comparison);
        }

        private static bool MatchesKeyword(MediaFeature feature, string deviceValue, bool booleanContextResult)
        {
            // The value form `(feature: value)` matches iff the queried value equals the device's value.
            // The boolean form `(feature)` is true iff the device value is not the feature's "none"/
            // "no-preference" resting state — false for hover/pointer/update/scripting/prefers-contrast/
            // prefers-reduced-transparency (all at their resting default), true for prefers-reduced-motion
            // (its `reduce` stance is not the resting `no-preference`).
            if (!feature.HasValue) return booleanContextResult;
            return string.Equals(feature.Value, deviceValue, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Shared with <see cref="ContainerQueryMatcher"/> - see <see cref="CompareLength"/>'s remarks.</summary>
        internal static bool CompareNumeric(double actual, double value, MediaFeatureComparison comparison)
        {
            const double epsilon = 1e-6;
            return comparison switch
            {
                MediaFeatureComparison.Minimum => actual >= value - epsilon,
                MediaFeatureComparison.Maximum => actual <= value + epsilon,
                MediaFeatureComparison.GreaterThan => actual > value + epsilon,
                MediaFeatureComparison.LessThan => actual < value - epsilon,
                _ => Math.Abs(actual - value) <= epsilon
            };
        }
    }
}
