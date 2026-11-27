using PeachBrackets.Html.Dom;
using PeachDrawing.Core;
using System;

namespace PeachBrackets.Html.Updates
{
    /// <summary>
    /// The elements of a formula are not boxes of the tree, but the formula knows the rectangle each has: the innermost one under a point (the last of those that contain
    /// it, since parents come before their children) is what the point hits.
    /// </summary>
    internal static class FormulaHitTest
    {
        /// <param name="math">the formula</param>
        /// <param name="word">the rectangle the formula took in its fragment, which its elements' rectangles are measured from</param>
        /// <param name="contains">whether a rectangle (in the fragment's own space) holds the point</param>
        public static CssBox? Find(CssBoxMath math, Rect word, Func<Rect, bool> contains)
        {
            CssBox? found = null;
            foreach (var (element, relative) in math.ElementRectsInPaintOrder())
            {
                if (element.HtmlTag is null || ReferenceEquals(element, math) || element.PointerEvents.Value == Css.PointerEvents.None || element.IsInert)
                    continue;

                if (contains(new Rect(word.X + relative.X, word.Y + relative.Y, relative.Width, relative.Height)))
                    found = element;
            }

            return found;
        }

        /// <summary>Whether the element is one that holds text of its own, which is where a text cursor belongs.</summary>
        public static bool IsToken(CssBox element) => element.HtmlTag?.Name is "mi" or "mo" or "mn" or "mtext" or "ms";
    }
}
