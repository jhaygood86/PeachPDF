using PeachDrawing.Text.Unicode;
using PeachBrackets.Css;
using PeachBrackets.Html.Dom;
using PeachBrackets.MathML;
using System;
using System.Collections.Frozen;

namespace PeachBrackets.Html.Utils
{
    /// <summary>
    /// The HTML Standard's first-strong-character algorithm (used to resolve "auto" directionality -
    /// <c>&lt;bdi&gt;</c>/<c>dir="auto"</c> on the HTML side via <see cref="Parse.DomParser"/>, and
    /// <c>Layout.PdfTextDirection.Auto</c> on the declarative-API side via
    /// <c>Layout.TextStyleApplier</c>) - extracted so both callers share one implementation rather
    /// than each re-deriving the scan/boundary rules independently.
    /// </summary>
    internal static class BidiDirectionalityResolver
    {
        private static readonly FrozenSet<string> OpaqueTags = new[]
        {
            HtmlConstants.Bdi, "script", HtmlConstants.Style, "textarea", "input", HtmlConstants.Iframe, HtmlConstants.NoScript
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Walks <paramref name="element"/>'s descendant text in tree order looking for the first
        /// character with a strong <see cref="BidiClass"/> (<c>L</c>, or <c>R</c>/<c>AL</c>), returning
        /// <see cref="Keywords.Ltr"/>/<see cref="Keywords.Rtl"/> respectively, or null if none is found
        /// (the element's directionality then defaults to ltr). Deliberately does not check
        /// <paramref name="element"/>'s own tag as a scan boundary (only <see cref="ScanForStrongDirection(CssBox)"/>
        /// does, for each of element's children) - the element passed here is the one actually being
        /// resolved (an HTML <c>dir="auto"</c> element still carries that very attribute at the moment
        /// this runs), so it must not short-circuit itself out of its own scan.
        /// </summary>
        internal static string? FindFirstStrongDirection(CssBox element)
        {
            foreach (var child in element.Boxes)
            {
                var found = ScanForStrongDirection(child);
                if (found is not null) return found;
            }

            return null;
        }

        /// <summary>The same scan over the elements and text of a DOM: the first strong character of <paramref name="element"/>'s descendant text, <c>ltr</c> or <c>rtl</c>, or null when there is none.</summary>
        internal static string? FindFirstStrongDirection(PeachBrackets.Dom.Element element)
        {
            foreach (var child in element.ChildNodes)
            {
                var found = ScanForStrongDirection(child);
                if (found is not null) return found;
            }

            return null;
        }

        private static string? ScanForStrongDirection(PeachBrackets.Dom.Node node)
        {
            switch (node)
            {
                case PeachBrackets.Dom.Element element:
                    // A nested element with a dir attribute of its own, or an opaque one (a bdi, a script...), is its own scope.
                    if (element.HasAttribute(HtmlConstants.Dir) || OpaqueTags.Contains(element.LocalName))
                        return null;

                    foreach (var child in element.ChildNodes)
                    {
                        var found = ScanForStrongDirection(child);
                        if (found is not null) return found;
                    }

                    return null;
                case PeachBrackets.Dom.Text text:
                    return StrongDirectionOf(text.Data);
                default:
                    return null;
            }
        }

        /// <summary>
        /// Checks <paramref name="box"/>'s own tag (a scan boundary: skip a nested element that carries
        /// its own <c>dir</c> attribute - it is its own directionality scope - or a nested
        /// <c>&lt;bdi&gt;</c>/other opaque element, always its own isolated scope), then its own text,
        /// then recurses into its children. This IS a valid entry point in its own right (not just
        /// <see cref="FindFirstStrongDirection(CssBox)"/>'s recursive helper): a declarative <c>Span(text)</c>
        /// (<c>Layout.TextSpanContainerBuilder</c>) sets its text directly on the span's own box
        /// with no children at all, unlike an HTML text node (always its own separate child box) - a
        /// caller resolving that span's own directionality calls this directly on it, since
        /// <see cref="FindFirstStrongDirection(CssBox)"/> (which only looks at children) would find nothing for
        /// it. The span's own synthetic tag never carries a <c>dir</c> attribute, so this boundary check
        /// is a harmless no-op for that call, not a self-exclusion.
        /// </summary>
        internal static string? ScanForStrongDirection(CssBox box)
        {
            if (box.HtmlTag is { } tag)
            {
                if (tag.HasAttribute(HtmlConstants.Dir) || OpaqueTags.Contains(tag.Name))
                    return null;
            }

            if (StrongDirectionOf(box.Text) is { } own) return own;

            // A MathML token's text is held on its element (CssBox.ForeignText), not in a child text box.
            if (StrongDirectionOf(box.ForeignText) is { } held) return held;

            // An inline <math> still holding its markup as source elements has their text where its child boxes' would be: after a
            // ::before box and ahead of everything else.
            var source = (box as CssBoxMath)?.Source;
            foreach (var child in box.Boxes)
            {
                if (source is not null && !child.IsBeforePseudoElement)
                {
                    if (StrongDirectionOfSource(source) is { } fromSource) return fromSource;
                    source = null;
                }

                var found = ScanForStrongDirection(child);
                if (found is not null) return found;
            }

            return source is not null ? StrongDirectionOfSource(source) : null;
        }

        private static string? StrongDirectionOfSource(MathSourceElement source)
        {
            var text = new System.Text.StringBuilder();
            source.AppendRuns(text, null);

            return StrongDirectionOf(text.ToString());
        }

        private static string? StrongDirectionOf(string? text)
        {
            if (text is not { Length: > 0 }) return null;

            foreach (var rune in text.EnumerateRunes())
            {
                var bidiClass = Bidi.ClassOf(rune);
                if (bidiClass == BidiClass.L) return Keywords.Ltr;
                if (bidiClass is BidiClass.R or BidiClass.AL) return Keywords.Rtl;
            }

            return null;
        }
    }
}
