#region PeachPDF - A .NET library for rendering HTML to PDF
//
// Paints a laid-out MathBox tree into the PDF content stream via ordinary Canvas calls - the
// MathML equivalent of SvgRenderer. Never rasterizes: token text goes through the same DrawString
// path any other HTML/SVG text uses, fraction bars/radical rules are plain filled rectangles, and
// stretchy-operator glyphs (MATH-table variants/assemblies) go through the new Canvas.DrawGlyphs
// primitive - all real vector PDF content.
//
#endregion

using System.Collections.Generic;
using System.Linq;
using PeachDrawing.Core;

namespace PeachBrackets.MathML
{
    internal static class MathRenderer
    {
        /// <summary>Paints <paramref name="root"/> into <paramref name="destination"/> - the box's own
        /// baseline lands at <c>destination.Y + root.Ascent</c>, matching how
        /// <see cref="Html.Dom.CssBoxMath"/> sized the phantom word this rect comes from (its
        /// height is exactly <c>root.Ascent + root.Descent</c>).</summary>
        public static void RenderInto(Canvas g, MathBox root, Rect destination, bool snapRules = false)
        {
            RenderBox(g, root, destination.X, destination.Y + root.Ascent, snapRules: snapRules);
        }

        /// <summary>
        /// Paints what <paramref name="start"/> and what is under it draws, leaving out the parts that are another element's: an element of the formula that is
        /// painted as a fragment of its own draws its own content there, under its own transform, clip and opacity.
        /// </summary>
        /// <param name="g">the canvas to paint on</param>
        /// <param name="start">the layout box that stands for the element being painted (the root for the formula itself)</param>
        /// <param name="x">where the box's left edge is</param>
        /// <param name="y">where the box's baseline is</param>
        /// <param name="isOtherElement">whether a layout box belongs to an element painted on its own</param>
        /// <param name="checkStart">whether <paramref name="start"/> itself may belong to another element (the formula's root box can be the very box of its only child)</param>
        /// <param name="snapRules">whether the origin of each line of text and the edges of each rule are put on whole pixels, as the boxes' are</param>
        public static void RenderOwned(Canvas g, MathBox start, double x, double y, System.Func<MathBox, bool> isOtherElement, bool checkStart = false, bool snapRules = false) =>
            RenderBox(g, start, x, y, isOtherElement, isStart: !checkStart, snapRules: snapRules);

        static void RenderBox(Canvas g, MathBox box, double x, double y, System.Func<MathBox, bool>? isOtherElement = null, bool isStart = false, bool snapRules = false)
        {
            if (!isStart && isOtherElement?.Invoke(box) == true)
                return;

            if (box.Invisible)
                return;

            switch (box.Hidden ? MathPaintKind.None : box.PaintKind)
            {
                case MathPaintKind.Text when !string.IsNullOrEmpty(box.Text):
                    // A line of text starts on a whole device pixel, as a browser sets it, wherever the layout around it (a centered fraction's half pixel) left it.
                    var textX = snapRules ? PeachBrackets.Html.Paint.DecorationPixelSnapping.SnapCoordinate(g, x) : x;
                    var textTop = y - box.Font!.Ascent;
                    if (snapRules)
                        textTop = PeachBrackets.Html.Paint.DecorationPixelSnapping.SnapBaseline(g, textTop, box.Font.Ascent);

                    g.DrawString(box.Text!, box.Font!, box.PaintColor, new PaintPoint(textX, textTop),
                        new Size(box.InlineSize, box.Ascent + box.Descent));
                    break;

                case MathPaintKind.Rule when box.RuleWidth > 0 && box.RuleHeight > 0:
                    var ruleLeft = x + box.RuleX;
                    var ruleTop = y + box.RuleY;
                    var ruleWidth = box.RuleWidth;
                    var ruleHeight = box.RuleHeight;

                    // The edges of a rule on whole pixels, as the edges of a box are, so a bar does not start a pixel from the text beside it.
                    if (snapRules)
                    {
                        var right = PeachBrackets.Html.Paint.DecorationPixelSnapping.SnapCoordinate(g, ruleLeft + ruleWidth);
                        var bottom = PeachBrackets.Html.Paint.DecorationPixelSnapping.SnapCoordinate(g, ruleTop + ruleHeight);
                        ruleLeft = PeachBrackets.Html.Paint.DecorationPixelSnapping.SnapCoordinate(g, ruleLeft);
                        ruleTop = PeachBrackets.Html.Paint.DecorationPixelSnapping.SnapCoordinate(g, ruleTop);
                        ruleWidth = right - ruleLeft;
                        ruleHeight = bottom - ruleTop;
                    }

                    g.DrawRectangle(g.GetSolidBrush(box.PaintColor), ruleLeft, ruleTop, ruleWidth, ruleHeight);
                    break;

                case MathPaintKind.Glyphs when box.Glyphs is { Count: > 0 }:
                    var placements = box.Glyphs
                        .Select(gl => new GlyphPlacement(gl.GlyphIndex, x + gl.X, y + gl.Y))
                        .ToList();
                    g.DrawGlyphs(placements, box.Font!, box.PaintColor);
                    break;
            }

            foreach (var child in box.Children)
                RenderBox(g, child.Box, x + child.X, y + child.Y, isOtherElement, snapRules: snapRules);
        }
    }
}
