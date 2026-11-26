using PeachBrackets.Html.Dom;
using PeachDrawing.Core;

namespace PeachBrackets.MathML
{
    /// <summary>Finds the font that draws a character the formula's own font has no glyph for, the way text outside a formula does.</summary>
    internal static class MathFontFallback
    {
        /// <summary>The font for <paramref name="codepoint"/> at <paramref name="sizePt"/> on <paramref name="box"/>, or null when nothing has a glyph for it.</summary>
        public static Font? For(CssBox box, double sizePt, System.Text.Rune codepoint)
        {
            var primary = box.ActualFont;
            var scale = primary.Size > 0 ? sizePt / primary.Size : 1.0;
            var font = box.ActualFontForCodepoint(codepoint, scale);
            return font.HasGlyph(codepoint) ? font : null;
        }
    }
}
