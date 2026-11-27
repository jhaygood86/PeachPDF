using System;
using System.Collections.Generic;
using System.Linq;
using PeachBrackets.Css;
using PeachBrackets.Html.Dom;
using PeachDrawing.Core;

namespace PeachBrackets.MathML
{
    /// <summary>
    /// Wraps a live <see cref="CssBox"/> (built for free by <see cref="Html.Parse.HtmlParser"/> out
    /// of an inline <c>&lt;math&gt;</c>'s markup) as an <see cref="IMathSourceNode"/>. The wrapped boxes
    /// are read purely as a data source here - they are never laid out or painted through the generic
    /// box pipeline (see <c>CssBoxMath</c>).
    /// </summary>
    internal sealed class CssBoxMathSourceNode : IMathSourceNode
    {
        private readonly CssBox _box;

        public CssBoxMathSourceNode(CssBox box)
        {
            _box = box;
        }

        public string Name => _box.HtmlTag?.Name ?? "";

        public string? GetAttribute(string name) => _box.GetAttribute(name, null);

        public IEnumerable<KeyValuePair<string, string>> Attributes =>
            _box.HtmlTag?.Attributes ?? Enumerable.Empty<KeyValuePair<string, string>>();

        // Only the children in the flow: an element that is not displayed, floated or positioned has no part in the formula's layout (MathML Core 3.1.3), so it
        // is not a child of it - not for spacing, nor for deciding which operator is the embellished one. The annotations of a semantics are its children whatever their
        // display (the user agent's is none): they are what a reading of it is taken from, and are drawn only when they are given a display.
        public IEnumerable<IMathSourceNode> Children =>
            _box.Boxes.Where(b => b.HtmlTag is not null && (b.DerivedStyle.ActualDisplay is not (Keywords.None or Keywords.Contents) || b.HtmlTag.Name is "annotation" or "annotation-xml") && !b.IsOutOfFlow)
                .Select(b => (IMathSourceNode)new CssBoxMathSourceNode(b));

        // A box that is out of the flow has its text wrapped in an anonymous box when it is made a block, and a token may hold inline elements, so the text is gathered through them.
        public string GetTextContent() => _box.ForeignText ?? TextOf(_box);

        private static string TextOf(CssBox box) =>
            string.Concat(box.Boxes.Where(b => b.HtmlTag is null || (!b.IsBrElement && b.DerivedStyle.ActualDisplay != Keywords.None && !b.IsOutOfFlow))
                .Select(b => b.Boxes.Count > 0 ? TextOf(b) : b.Text ?? string.Empty));

        public PaintColor PaintColor => _box.ActualColor;

        public double FontSizePt => _box.ActualFont.Size;

        public bool? CssDisplayStyle
        {
            get
            {
                var style = _box.MathStyle;
                if (style.IsGlobalValue || style.IsUnresolved) return null;

                // The root's computed value is what it is: the UA sheet and the author between them have said it (the display and displaystyle attributes are in the sheet).
                if (Name == "math")
                    return style.Value == MathStyleMode.Normal;

                // Anything else is compared with its parent's value.
                var baseline = Name == "math"
                    ? (string.Equals(_box.GetAttribute("display", null)?.Trim(), "block", StringComparison.OrdinalIgnoreCase) ? MathStyleMode.Normal : MathStyleMode.Compact)
                    : _box.ParentBox?.MathStyle is { IsGlobalValue: false, IsUnresolved: false } parentStyle ? parentStyle.Value : MathStyleMode.Compact;
                return style.Value == baseline ? null : style.Value == MathStyleMode.Normal;
            }
        }

        public string? CssMathDepth
        {
            get
            {
                var depth = _box.MathDepth;
                if (string.IsNullOrWhiteSpace(depth)) return null;

                // A declaration of the author's, even for the depth the element would have had anyway.
                if (_box.MathDepthDeclared) return depth;

                var parent = Name == "math" ? "0" : _box.ParentBox?.MathDepth ?? "0";
                return string.Equals(depth.Trim(), parent.Trim(), StringComparison.OrdinalIgnoreCase) ? null : depth;
            }
        }

        public Font GetFontAtSize(double sizePt) => _box.GetActualFontAtSize(sizePt);

        public Font? GetFontForCodepoint(double sizePt, System.Text.Rune codepoint) => MathFontFallback.For(_box, sizePt, codepoint);

        public bool FontSizeDeclared => _box.FontSizeDeclared;

        public (double Width, double Height)? ViewportSize => _box.GetViewportUnitBasis() is ({ } width, { } height, _, _) ? (width, height) : null;

        public double? DeclaredLineHeight => _box.DerivedStyle.HasDeclaredLineHeight ? _box.ActualLineHeight : null;

        public CssBox? Box => _box;

        public (double Width, double Height, double Baseline)? HtmlContentSize => _box.MathHtml is { } html ? (html.Width, html.Height, html.Baseline) : null;

        public bool HtmlContentIsInline => _box.MathHtml is { InlineOnly: true };

        public bool HtmlContentIsUniformText => _box.MathHtml is { UniformText: true };
    }
}
