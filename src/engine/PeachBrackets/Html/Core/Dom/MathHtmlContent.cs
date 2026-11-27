using PeachBrackets.Html.Fragmentation;
using PeachBrackets.Html.Fragments;
using PeachBrackets.Css;
using PeachDrawing.Core;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// What the HTML held by a MathML token (an <c>mtext</c> with a <c>span</c> in it, MathML Core 3.1.1.1) is once the ordinary box layout has set it: the size the formula gives the
    /// token, where the first line's baseline is, and the fragments the content was frozen into so it can be painted synchronously.
    /// </summary>
    /// <param name="Width">the token's border box width, in layout units</param>
    /// <param name="Height">the token's border box height, in layout units</param>
    /// <param name="Baseline">the first line's baseline, from the top of the token's border box (the bottom when the content has no line)</param>
    /// <param name="Fragment">the token's laid-out box and what is inside it, with the border box at the origin</param>
    internal sealed record MathHtmlContent(double Width, double Height, double Baseline, BoxFragment Fragment);

    /// <summary>Lays out the HTML that the tokens of a formula hold, before the formula is: the formula's own layout is synchronous, and the box layout of the HTML is not.</summary>
    internal static class MathHtmlTokens
    {
        // Wide enough that nothing wraps, in layout units.
        private const double UnconstrainedWidth = 1_000_000;

        private static bool IsToken(CssBox box) => box.IsWithinForeignContent && box.HtmlTag?.Name is "mi" or "mo" or "mn" or "mtext" or "ms";

        /// <summary>Whether <paramref name="token"/> holds an element of HTML (text alone is the formula's own business).</summary>
        internal static bool HasHtmlContent(CssBox token)
        {
            if (!IsToken(token)) return false;

            foreach (var child in token.Boxes)
            {
                if (child.HtmlTag is not null && !child.IsWithinForeignContent && child.DerivedStyle.ActualDisplay != Keywords.None)
                    return true;
            }

            return false;
        }

        /// <summary>Lays out every token under <paramref name="math"/> that holds HTML, and leaves the result on it (<see cref="CssBox.MathHtml"/>).</summary>
        internal static async ValueTask LayOutAsync(Canvas g, CssBoxMath math, HtmlContainerInt container)
        {
            var tokens = new List<CssBox>();
            Collect(math, tokens);

            foreach (var token in tokens)
                await LayOutAsync(g, token, container);
        }

        private static void Collect(CssBox box, List<CssBox> tokens)
        {
            foreach (var child in box.Boxes)
            {
                if (HasHtmlContent(child))
                    tokens.Add(child);
                else if (child.HtmlTag is not null)
                    Collect(child, tokens);
            }
        }

        private static async ValueTask LayOutAsync(Canvas g, CssBox token, HtmlContainerInt container)
        {
            // What is inside the token is laid out as a block of its own, as wide as its content wants to be (what an inline-block of it would be); the token's own margin,
            // border and padding are the formula's to put around it, as they are around any element of it.
            var holder = CssBox.CreateBlock(token);
            var children = token.Boxes.Where(b => !ReferenceEquals(b, holder)).ToArray();
            foreach (var child in children)
                child.ParentBox = holder;

            try
            {
                // The width the content wants is how far it reaches when nothing makes it wrap: laid out with room to spare, and then again as wide as that.
                await RunningElementLayout.LayoutRunningElementFor(g, holder, new Rect(0, 0, UnconstrainedWidth, 0), container);
                var wanted = System.Math.Max(0, CssBox.GetMaximumRight(holder, 0) - holder.Location.X);
                await RunningElementLayout.LayoutRunningElementFor(g, holder, new Rect(0, 0, wanted, 0), container);

                // Read before the children go back to the token: the holder is what holds the content.
                var top = holder.Location.Y;
                var height = System.Math.Max(0, holder.ActualBottom - top);
                var baseline = CssLayoutEngine.FirstOwnLineBaselineOf(holder) is { } line ? System.Math.Clamp(line - top, 0, height) : height;

                token.MathHtml = new MathHtmlContent(holder.Size.Width, height, baseline, MarginBoxContentFragmentBuilder.Build(holder));
            }
            finally
            {
                foreach (var child in children)
                    child.ParentBox = token;

                holder.ParentBox = null;
            }
        }
    }
}
