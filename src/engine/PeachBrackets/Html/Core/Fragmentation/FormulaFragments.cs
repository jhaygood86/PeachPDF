using PeachBrackets.Html.Dom;
using PeachDrawing.Core;
using System;
using System.Collections.Generic;

namespace PeachBrackets.Html.Fragments
{
    /// <summary>
    /// The elements of a formula as fragments. A formula is one monolithic box, but its elements each have a rectangle of their own (the formula's layout gave it) and
    /// style of their own, so each is given a <see cref="BoxFragment"/> nested as the element is: what the painter does with a box (its background, border and
    /// shadows, its transform, clip, filter and opacity, its children) is then done with them, and so is what walks the fragment tree to find what is under a point.
    /// </summary>
    internal static class FormulaFragments
    {
        /// <param name="math">the formula</param>
        /// <param name="fragment">the formula's own fragment, whose placement the elements inherit</param>
        /// <param name="word">the rectangle the formula's content took in the fragment (fragmentainer-local), which the elements' rectangles are measured from</param>
        public static IReadOnlyList<BoxFragment> Build(CssBoxMath math, BoxFragment fragment, Rect word)
        {
            // Where the formula's content is drawn, as the formula draws it: the word's corner on whole units, below the formula's own border and padding.
            var cssPixel = 0.75 * (math.HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0);
            double Origin(double value) => math.HtmlContainer is { SnapBoxDecorationsToCssPixels: true } ? Paint.DecorationPixelSnapping.SnapToPixel(value, cssPixel) : Math.Floor(value);
            // With the pixel snapping on, the text and rules of the formula are put on whole pixels where they are drawn (MathRenderer), from the unrounded corner, as text is in
            // a block; rounding the corner here as well moved a formula half a pixel from the text beside it.
            var snapsBoxes = math.HtmlContainer is { SnapBoxDecorationsToCssPixels: true };
            word = new Rect(snapsBoxes ? word.X : Math.Floor(word.X), Origin(word.Y + math.ContentTopBelowWord), word.Width, word.Height);

            var nested = new Dictionary<CssBox, List<BoxFragment>>(ReferenceEqualityComparer.Instance as IEqualityComparer<CssBox>);
            var order = new List<(CssBox Element, Rect Rect)>();
            foreach (var (element, relative) in math.ElementRectsInPaintOrder())
            {
                if (element.HtmlTag is null)
                    continue;

                // An element taken out of the flow is where its offsets put it, which the formula works out when asked; that is in the document's space, and a fragment's is local.
                var rect = element.IsOutOfFlow && math.TryGetElementRect(element, out var laidOut)
                    ? PlacedLocally(CssBoxMath.PlaceOutOfFlow(element, laidOut), fragment.OriginY)
                    : new Rect(word.X + relative.X, word.Y + relative.Y, relative.Width, relative.Height);
                order.Add((element, rect));
                nested[element] = [];
            }

            var roots = new List<BoxFragment>();

            // The last element first: a child is built before the parent that holds it, as the emitter builds fragments.
            for (var i = order.Count - 1; i >= 0; i--)
            {
                var (element, rect) = order[i];
                var children = nested[element];
                children.Reverse();

                var pixel = 0.75 * (math.HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0);
                double Snap(double value) => Math.Round(value / pixel, MidpointRounding.AwayFromZero) * pixel;
                var left = Snap(rect.X);
                var top = Snap(rect.Y);
                var snapped = new Rect(left, top, Snap(rect.Right) - left, Snap(rect.Bottom) - top);

                var built = new BoxFragment(
                    rect,
                    element,
                    fragment.FragmentainerIndex,
                    fragment.OriginY,
                    rect,
                    fragment.IsFixed,
                    IsFirstFragment: true,
                    IsLastFragment: true,
                    IsMonolithic: false,
                    [new LineFragment(snapped, null, new SliceGeometry(snapped, snapped, HasLeftEdge: true, HasRightEdge: true))],
                    [],
                    children,
                    fragment.OverflowClip,
                    fragment.OverflowClipCurve,
                    fragment.OverflowClipBasis);

                var parent = element.ParentBox;
                while (parent is not null && !nested.ContainsKey(parent))
                    parent = parent.ParentBox;

                (parent is null ? roots : nested[parent]).Add(built);
            }

            roots.Reverse();
            return roots;
        }

        private static Rect PlacedLocally(Rect inDocument, double originY) => new(inDocument.X, inDocument.Y - originY, inDocument.Width, inDocument.Height);
    }
}
