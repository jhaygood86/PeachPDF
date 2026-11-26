using System;
using PeachDrawing.Core;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Handlers;
using PeachBrackets.MathML;

namespace PeachBrackets.Html.Paint.Content
{
    /// <summary>
    /// Paints an inline <c>&lt;math&gt;</c> - its presentation tree, laid out once during measurement,
    /// rendered as real vector PDF content (never rasterized).
    /// </summary>
    internal sealed class MathFragmentPainter : ReplacedFragmentPainter
    {
        protected override CssRect ContentWord(CssBox box) => ((CssBoxMath)box).MathWord;

        protected override void DrawContent(Canvas g, CssBox box, Rect rect)
        {
            var math = (CssBoxMath)box;

            // Each element the formula laid out has the box of its own: its background and border are painted at the place it was given, under the text.
            foreach (var (element, relative) in math.ElementRectsInPaintOrder())
            {
                if (element.Visibility.Value != PeachBrackets.Css.Visibility.Visible)
                    continue;

                // Like any box a browser paints, an element's background and border sit on whole CSS pixels, so neighbors meet without a seam.
                var pixel = 0.75 * (box.HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0);
                double Snap(double value) => Math.Round(value / pixel, MidpointRounding.AwayFromZero) * pixel;
                var left = Snap(rect.X + relative.X);
                var top = Snap(rect.Y + relative.Y);
                var elementRect = new Rect(left, top, Snap(rect.X + relative.X + relative.Width) - left, Snap(rect.Y + relative.Y + relative.Height) - top);
                FragmentPainter.PaintBackground(g, element, BoxDecorationGeometry.Unbroken(elementRect));
                BordersDrawHandler.DrawBoxBorders(g, element, elementRect, hasLeftEdge: true, hasRightEdge: true);
            }

            if (math.Layout is { } mathBox)
                MathRenderer.RenderInto(g, mathBox, rect);
        }
    }
}
