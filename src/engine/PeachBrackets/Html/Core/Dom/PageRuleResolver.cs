using PeachDrawing.Core;
using PeachBrackets.Css;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Parse;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// The single implementation of the <c>@page</c> rule cascade (which rules apply to a given page,
    /// in what precedence order) shared by paint-time consumers (<c>PdfGenerator</c>'s margin-box and
    /// page-style selection) and layout-time geometry (<c>PageGeometryTable</c>'s per-page margin
    /// resolution). The cascade itself is a pure function of the page number and the active named
    /// page; the two <c>ActiveNameAt*</c> helpers are the two documented attribution policies for
    /// deriving that name from the registered <see cref="NamedPageElement"/>s.
    /// </summary>
    internal static class PageRuleResolver
    {
        /// <summary>
        /// The named page in effect for a page judged by its END: the CSS <c>page</c> property
        /// propagates forward through the normal flow until a later element sets a different one — so
        /// the name in effect is whichever assignment most recently took effect at or before this
        /// page's end (the highest Y still &lt; <paramref name="pageY"/> + <paramref name="pageHeight"/>),
        /// not just an assignment whose own Y falls inside this page's range. Used by the paint-time
        /// margin-box/page-style selection, preserving the established mid-page-switch semantics. The
        /// epsilon guards against an element's Y and the page boundary being computed via independent
        /// accumulation paths that differ by floating-point noise.
        /// </summary>
        internal static string? ActiveNameAtPageEnd(
            IReadOnlyList<NamedPageElement> namedPageElements, double pageY, double pageHeight)
        {
            return namedPageElements
                .Where(e => e.Y < pageY + pageHeight - HtmlContainerInt.PageBoundaryEpsilon)
                .OrderByDescending(e => e.Y)
                .Select(e => e.Name)
                .FirstOrDefault();
        }

        /// <summary>
        /// The named page in effect at a slot's START: the most recent assignment strictly before
        /// <paramref name="slotTop"/> (with the boundary epsilon, so an element registered exactly at
        /// the slot top counts as this slot's name). Used by the per-page geometry computation, where
        /// a slot's band height must not depend on registrations *inside* the slot — legal because a
        /// box whose explicit <c>page</c> differs from the active name always forces a break onto a
        /// fresh page (see <c>CssBox.PerformLayoutImp</c>'s named-page forced break), and its
        /// registration Y is snapped to that page's slot top (<c>CssBox.NamedPageRegistrationY</c> —
        /// the box itself sits its preserved post-break margin below the top); a name can therefore
        /// never genuinely change mid-slot.
        /// </summary>
        internal static string? ActiveNameAtSlotStart(
            IReadOnlyList<NamedPageElement> namedPageElements, double slotTop)
        {
            return namedPageElements
                .Where(e => e.Y < slotTop + HtmlContainerInt.PageBoundaryEpsilon)
                .OrderByDescending(e => e.Y)
                .Select(e => e.Name)
                .FirstOrDefault();
        }

        /// <summary>
        /// Selects the most specific @page rule for the given page.
        /// Priority (last wins): base → named page → :right/:left → :first.
        /// </summary>
        internal static PageRule? SelectPageRule(
            IReadOnlyList<PageRule> rules, int pageNumber, string? activeNamedPage, bool isBlank = false)
        {
            var ordered = GetOrderedApplicableRules(rules, pageNumber, activeNamedPage, isBlank);
            return ordered.Count > 0 ? ordered[^1] : null;
        }

        /// <summary>
        /// Resolves the effective set of margin-box declarations (<c>@top-left</c>, <c>@bottom-right</c>,
        /// etc.) for the given page — the CSS cascade for <c>@page</c> rules is per-declaration, not
        /// per-rule, so a page can (and, in css4.pub's real dictionary CSS, does) simultaneously match a
        /// low-specificity base named-page rule that defines <c>@top-left/@top-center/@top-right</c> AND
        /// a higher-specificity compound <c>name:left</c>/<c>name:right</c> rule that only defines
        /// <c>@bottom-left</c>/<c>@bottom-right</c>/<c>@right-top</c> — both sets of margin boxes must
        /// render together (merged by box name, with a more specific rule's own definition of a given
        /// box name winning over a less specific rule's), not just whichever single rule
        /// <see cref="SelectPageRule"/> would pick as "the" applicable one for page-level properties like
        /// <c>margin</c>/<c>size</c>.
        /// </summary>
        internal static IReadOnlyList<MarginStyleRule> SelectApplicableMarginRules(
            IReadOnlyList<PageRule> rules, int pageNumber, string? activeNamedPage, bool isBlank = false)
        {
            var ordered = GetOrderedApplicableRules(rules, pageNumber, activeNamedPage, isBlank);
            var merged = new Dictionary<string, MarginStyleRule>(StringComparer.OrdinalIgnoreCase);

            foreach (var rule in ordered)
            {
                foreach (var margin in rule.Margins)
                {
                    var name = margin.Selector?.Text?.Trim().ToLowerInvariant();
                    if (string.IsNullOrEmpty(name)) continue;

                    if (!merged.TryGetValue(name, out var mergedRule))
                    {
                        mergedRule = new MarginStyleRule(margin.Parser) { Selector = margin.Selector };
                        merged[name] = mergedRule;
                    }

                    // Per-declaration merge, not whole-rule replacement: a later (higher-precedence)
                    // rule's own properties win, but properties it doesn't redeclare survive from an
                    // earlier, less-specific rule for the same box name - matching real CSS cascade
                    // (and Prince), which resolves @page per-declaration like any other stylesheet rule.
                    MergeDeclarationsInto(mergedRule.Style, margin.Style);
                }
            }

            return [.. merged.Values];
        }

        /// <summary>
        /// Resolves the effective, per-declaration-merged page-context style (the properties declared
        /// directly on matching <c>@page</c> rules themselves, not inside any margin-box block) for the
        /// given page. Per CSS Paged Media, margin boxes inherit these when they don't declare a property
        /// themselves - see <c>MarginBoxRenderer.Render</c>'s <c>pageStyle</c> parameter. Uses the
        /// same ascending-precedence merge as <see cref="SelectApplicableMarginRules"/>, independently of
        /// <see cref="SelectPageRule"/>'s single-winner selection (still used, unchanged, for page-level
        /// <c>margin</c>/<c>size</c> via <see cref="ResolvePageMargins"/>).
        /// </summary>
        internal static StyleDeclaration? SelectApplicablePageStyle(
            IReadOnlyList<PageRule> rules, int pageNumber, string? activeNamedPage, bool isBlank = false)
        {
            var ordered = GetOrderedApplicableRules(rules, pageNumber, activeNamedPage, isBlank);
            StyleDeclaration? merged = null;

            foreach (var rule in ordered)
            {
                if (rule.Style is null) continue;

                merged ??= new StyleDeclaration(rule.Parser);
                MergeDeclarationsInto(merged, rule.Style);
            }

            return merged;
        }

        /// <summary>
        /// Resolves the four page margins for the winning rule, in true PDF points, falling back
        /// per-side to the base margins for sides the rule doesn't declare (or declares with a value
        /// the page-geometry layer can't resolve: viewport-relative/ch units, or any relative unit
        /// when no <paramref name="context"/> was captured).
        /// </summary>
        internal static (double L, double T, double R, double B) ResolvePageMargins(
            PageRule? rule, double baseL, double baseT, double baseR, double baseB,
            PageLengthContext? context = null, double scale = 1)
        {
            if (rule == null) return (baseL, baseT, baseR, baseB);
            var s = rule.Style;

            // Re-base the em/ex length basis on the winning page rule's own font-size when it sets one
            // (css-page-3 §7.1 / issue #162); otherwise keep the captured context, whose EmPt already carries
            // the base @page font (or the root font). rem and 100% are unaffected.
            var ctx = context;
            if (context is { } c0 && s is { } fs && fs.FontSize.Length > 0)
                ctx = c0 with { EmPt = MarginBoxRenderer.ResolveFontSizePt(fs.FontSize) };

            return (
                Resolve(s.MarginLeft)   ?? baseL,
                Resolve(s.MarginTop, vertical: true) ?? baseT,
                Resolve(s.MarginRight)  ?? baseR,
                Resolve(s.MarginBottom, vertical: true) ?? baseB
            );

            // css-page-3 §6: top/bottom percentages resolve against the page height (issue #1931). What the rule declares is scaled with the page
            // (the base margins arrive scaled already).
            double? Resolve(string value, bool vertical = false) => (ctx is { } c
                ? DomParser.ParseLengthToPdfPoints(value, vertical ? c.ForVertical() : c)
                : DomParser.ParseLengthToPdfPoints(value)) * scale;
        }

        /// <summary>
        /// Resolves the physical sheet size for the winning rule, in true PDF points, falling back to
        /// <paramref name="baseSizePt"/> when the rule declares no <c>size</c>, or declares one that
        /// can't be resolved here (percentages/viewport units have no sheet-relative basis, css-page-3
        /// §7.1) - <see cref="DomParser.ParsePageSizeToPdfPoints"/> already returns null for exactly
        /// those cases. A bare orientation keyword rotates <paramref name="baseSizePt"/> itself (see
        /// that method), so a named/pseudo rule's <c>size: landscape</c> rotates whichever size this
        /// rule would otherwise fall back to - the same base-vs-per-page relationship
        /// <see cref="ResolvePageMargins"/> already has with its own base-margin parameters, just for
        /// one property instead of four.
        /// </summary>
        internal static Size ResolvePageSize(PageRule? rule, Size baseSizePt, PageLengthContext? context = null, double scale = 1)
        {
            if (rule?.Style.Size is not { Length: > 0 } sizeValue) return baseSizePt;

            // Re-base the em/ex length basis on the winning rule's own font-size, mirroring
            // ResolvePageMargins's identical treatment (css-page-3 §7.1 / issue #162).
            var ctx = context;
            if (context is { } c0 && rule.Style.FontSize.Length > 0)
                ctx = c0 with { EmPt = MarginBoxRenderer.ResolveFontSizePt(rule.Style.FontSize) };

            // A page scale multiplies what the rule declares; the base size arrives scaled, so an orientation keyword rotates it as it is.
            if (ctx is not { } c) return baseSizePt;
            if (scale == 1) return DomParser.ParsePageSizeToPdfPoints(sizeValue, c, baseSizePt) ?? baseSizePt;
            var unscaledBase = new Size(baseSizePt.Width / scale, baseSizePt.Height / scale);
            return DomParser.ParsePageSizeToPdfPoints(sizeValue, c, unscaledBase) is { } parsed ? new Size(parsed.Width * scale, parsed.Height * scale) : baseSizePt;
        }

        /// <summary>
        /// Resolves the page box's own border widths and padding, in true PDF points (css-page-3 §3:
        /// "the page box has an area for content ... and surrounding margins, and optionally a border
        /// and padding area between them, exactly as for a normal box" - closing issue #1147, the
        /// border/padding counterpart of <see cref="ResolvePageMargins"/>/<see cref="ResolvePageSize"/>).
        /// <paramref name="style"/> is the per-declaration-merged page-context style
        /// (<see cref="SelectApplicablePageStyle"/>) - the same merge already used for the page box's
        /// own <c>background</c> and font-property inheritance - rather than <see cref="SelectPageRule"/>'s
        /// single-winner selection those two legacy page-level properties still use, since border/padding
        /// are new properties with no back-compat reason to prefer the older, less spec-accurate
        /// selection. Reuses <see cref="MarginBoxRenderer.BorderExtent(StyleDeclaration,StyleDeclaration,double,bool)"/>/
        /// <see cref="MarginBoxRenderer.PaddingExtent(StyleDeclaration,StyleDeclaration,double,double,bool)"/>
        /// directly (border-width never accepts a percentage; padding does) rather than re-deriving the
        /// same box-model parsing a second time.
        /// <para>
        /// Percentage basis: css-page-3 has no page-box-specific wording for its own padding, but its
        /// §6 (written for page-<em>margin</em>-box properties) resolves "the width of the containing
        /// block" for left/right and "the height" for top/bottom - the most direct reading available
        /// resolves a page box's own horizontal padding against <paramref name="sheetWidthPt"/> and a
        /// vertical one against <paramref name="sheetHeightPt"/>, i.e. the page box's own overall
        /// dimensions (there is no other candidate containing block for the page box itself).
        /// </para>
        /// </summary>
        internal static PageBorderPaddingPt ResolvePageBorderAndPadding(
            StyleDeclaration? style, double sheetWidthPt, double sheetHeightPt, double remPt, double scale = 1)
        {
            if (style is null) return default;

            // The sheet arrives scaled (and so does the page box); what the rule declares is measured as for the unscaled page and scaled after.
            if (scale != 1)
            {
                var unscaled = ResolvePageBorderAndPadding(style, sheetWidthPt / scale, sheetHeightPt / scale, remPt);
                return new PageBorderPaddingPt(
                    unscaled.BorderLeftPt * scale, unscaled.BorderTopPt * scale, unscaled.BorderRightPt * scale, unscaled.BorderBottomPt * scale,
                    unscaled.PaddingLeftPt * scale, unscaled.PaddingTopPt * scale, unscaled.PaddingRightPt * scale, unscaled.PaddingBottomPt * scale);
            }

            var (borderLeft, borderRight) = MarginBoxRenderer.BorderExtent(style, null, remPt, horizontal: true);
            var (borderTop, borderBottom) = MarginBoxRenderer.BorderExtent(style, null, remPt, horizontal: false);
            var (paddingLeft, paddingRight) = MarginBoxRenderer.PaddingExtent(style, null, remPt, sheetWidthPt, horizontal: true);
            var (paddingTop, paddingBottom) = MarginBoxRenderer.PaddingExtent(style, null, remPt, sheetHeightPt, horizontal: false);

            return new PageBorderPaddingPt(
                borderLeft, borderTop, borderRight, borderBottom,
                paddingLeft, paddingTop, paddingRight, paddingBottom);
        }

        /// <summary>
        /// Copies every declared property from <paramref name="source"/> into <paramref name="target"/>,
        /// overwriting same-named properties already present - the shared per-declaration merge step for
        /// <see cref="SelectApplicableMarginRules"/> and <see cref="SelectApplicablePageStyle"/>, also reused
        /// by <see cref="Parse.DomParser.BuildDeclarativePageRules"/> to merge a declarative page's own
        /// synthesized base <c>@page</c> rule with a document-level stylesheet's own base rule.
        /// </summary>
        internal static void MergeDeclarationsInto(StyleDeclaration target, StyleDeclaration source)
        {
            foreach (var property in source.Declarations)
            {
                target.SetProperty(property);
            }
        }

        /// <summary>
        /// Every <c>@page</c> rule that applies to this page, in ascending cascade precedence (base rule
        /// first if present, then named/pseudo matches from lowest to highest specificity score —
        /// preserving declaration order among equal scores, so a later-declared rule still wins ties —
        /// then <c>:first</c> last, since it always outranks everything else per spec). Shared by
        /// <see cref="SelectPageRule"/> (single-winner page-level properties) and
        /// <see cref="SelectApplicableMarginRules"/> (per-margin-box-name cascade merge).
        /// </summary>
        private static List<PageRule> GetOrderedApplicableRules(
            IReadOnlyList<PageRule> rules, int pageNumber, string? activeNamedPage, bool isBlank)
        {
            var result = new List<PageRule>();
            if (rules.Count == 0)
                return result;

            var baseRules = new List<PageRule>();
            var pageSpecific = new List<PageRule>();
            var matches = new List<(PageRule Rule, int Score)>();

            foreach (var rule in rules)
            {
                var entries = (rule.Selector as PageSelector)?.Entries;

                if (entries is not { Count: > 0 })
                {
                    baseRules.Add(rule);
                    continue;
                }

                foreach (var entry in entries)
                {
                    // Page names are case-sensitive CSS custom-idents; pseudo-class keywords
                    // (first/left/right) are matched case-insensitively.
                    var nameMatches = entry.Name is null || entry.Name == activeNamedPage;
                    var pseudo = entry.Pseudo?.ToLowerInvariant();
                    var isFirst = pseudo == "first";
                    var isBlankPseudo = pseudo == "blank";

                    // ":first" (optionally combined with a matching name) always outranks every other
                    // selector shape, regardless of declaration order — per the CSS Paged Media spec,
                    // this is a special case, not part of the additive name/pseudo specificity score
                    // below (a compound "chapter1:first" still requires the name to match; a bare
                    // ":first" applies unconditionally on page 1).
                    if (isFirst)
                    {
                        if (nameMatches && pageNumber == 1)
                            pageSpecific.Add(rule);
                        continue;
                    }

                    // ":blank" (css-page-3 §5.1) ranks with ":first" at the page-specific tier, above
                    // :left/:right; among the two, declaration order decides. It matches only a page a
                    // directional break inserted (isBlank), never one that merely has nothing on it.
                    if (isBlankPseudo)
                    {
                        if (nameMatches && isBlank)
                            pageSpecific.Add(rule);
                        continue;
                    }

                    var pseudoMatches = pseudo switch
                    {
                        null => true,
                        "left" => !IsRightPage(pageNumber),
                        "right" => IsRightPage(pageNumber),
                        _ => false
                    };

                    if (!nameMatches || !pseudoMatches) continue;

                    // Specificity: name+pseudo(left/right) > name-alone > pseudo(left/right)-alone.
                    var score = (entry.Name != null ? 2 : 0) + (entry.Pseudo != null ? 1 : 0);
                    matches.Add((rule, score));
                }
            }

            // Every selector-less rule, in document order, not only the last: @page declarations and
            // margin boxes cascade per declaration (css-page-3 §4.4), so a later `@page { size: A4 }`
            // must not discard the @bottom-center an earlier one declared (issue #2553). SelectPageRule
            // still takes the last entry, the same rule it took before.
            result.AddRange(baseRules);
            // OrderBy is a stable sort — equal-score matches keep their original (declaration) order, so
            // the later-declared one still ends up last (highest precedence), matching the prior single-
            // winner behavior's ">=" tie-break.
            result.AddRange(matches.OrderBy(m => m.Score).Select(m => m.Rule));
            result.AddRange(pageSpecific);

            return result;
        }

        /// <summary>
        /// Whether 1-based <paramref name="pageNumber"/> is a right-hand page. In a left-to-right page
        /// progression the first page is a right page, so odd page numbers are right pages.
        /// </summary>
        /// <remarks>
        /// The single home for the page-parity rule: <c>@page :left</c>/<c>:right</c> selection above and
        /// css-break-3 §3.1's directional forced breaks
        /// (<see cref="Fragmentation.BreakValues.SlotIsOn"/>) both resolve through it, so the pages a
        /// <c>break-before: right</c> targets are by construction the pages <c>@page :right</c> styles.
        /// </remarks>
        internal static bool IsRightPage(int pageNumber) => pageNumber % 2 != 0;
    }

    /// <summary>
    /// The page box's own resolved border widths and padding, in true PDF points - the return type of
    /// <see cref="PageRuleResolver.ResolvePageBorderAndPadding"/>, consumed by
    /// <see cref="PageGeometryTable"/> to shrink a slot's content band and by <c>PdfGenerator</c> to
    /// paint the page border and resolve <c>background-origin</c>/<c>-clip</c> (issue #1147). The
    /// default value (all-zero) is exactly the pre-#1147 behavior - a page box with no border or padding
    /// of its own.
    /// </summary>
    internal readonly record struct PageBorderPaddingPt(
        double BorderLeftPt, double BorderTopPt, double BorderRightPt, double BorderBottomPt,
        double PaddingLeftPt, double PaddingTopPt, double PaddingRightPt, double PaddingBottomPt);
}
