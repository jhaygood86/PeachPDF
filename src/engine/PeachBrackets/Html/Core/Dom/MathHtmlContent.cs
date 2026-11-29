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
    /// <param name="ExtentHeight">how far down the content reaches, a float or an overflowing box included; the height of the box when nothing goes past it</param>
    /// <param name="UniformText">whether the content is text alone in the token's own style (inline elements that add nothing to it): the token is then its text, drawn as a run of it</param>
    /// <param name="OriginX">where the holder the content was laid out in sat, in the layout space of what it holds</param>
    /// <param name="OriginY">see <paramref name="OriginX"/></param>
    /// <param name="InlineOnly">whether the content is text and inline elements alone: nothing that makes a line taller than its text (an inline-block, an image, a block)</param>
    internal sealed record MathHtmlContent(double Width, double Height, double Baseline, BoxFragment Fragment, bool InlineOnly, bool UniformText, double ExtentHeight, double OriginX = 0, double OriginY = 0);

    /// <summary>Lays out the HTML that the tokens of a formula hold, before the formula is: the formula's own layout is synchronous, and the box layout of the HTML is not.</summary>
    internal static class MathHtmlTokens
    {
        // Wide enough that nothing wraps, in layout units.
        private const double UnconstrainedWidth = 1_000_000;

        private static bool IsToken(CssBox box) => box.IsWithinForeignContent && box.HtmlTag?.Name is "mi" or "mo" or "mn" or "mtext" or "ms";

        /// <summary>
        /// Whether <paramref name="box"/> is an element of the formula, other than a token, that is laid out as boxes of its own: an <c>annotation</c> that has been given a display
        /// (the user agent's is <c>none</c>) - what is in it is then ordinary content, not the formula's.
        /// </summary>
        private static bool IsIsland(CssBox box) =>
            box.IsWithinForeignContent && box.HtmlTag is { } tag && box is not CssBoxMath && !IsToken(box)
            && (tag.Name is "annotation" or "annotation-xml" ? box.DerivedStyle.ActualDisplay != Keywords.None
                : (box.Display.Value is DisplayMode.Block or DisplayMode.InlineBlock or DisplayMode.FlowRoot or DisplayMode.Flex or DisplayMode.InlineFlex or DisplayMode.Grid) && box.Position.Value == PeachBrackets.Css.PositionMode.Static);

        /// <summary>Whether <paramref name="token"/> holds an element of HTML (text alone is the formula's own business).</summary>
        internal static bool HasHtmlContent(CssBox token)
        {
            if (IsIsland(token)) return true;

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

        /// <summary>Whether everything under <paramref name="box"/> is text or an inline box - nothing that is its own box in a line, and so can make the line taller than its text.</summary>
        private static bool IsInlineOnly(CssBox box)
        {
            foreach (var child in box.Boxes)
            {
                if (child.HtmlTag is { Name: "br" or "img" or "svg" or "math" or "canvas" or "video" or "object" or "iframe" } || child.DerivedStyle.ActualDisplay != Keywords.Inline || !IsInlineOnly(child))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Whether everything under <paramref name="box"/> sets its text as <paramref name="token"/> would: the same font, color and spacing, no decoration, and no box of its own
        /// (background, border, padding, margin, offset) around any of it - so drawing the token's text as one run is the same as drawing what the boxes hold.
        /// </summary>
        private static bool IsUniformText(CssBox box, CssBox token)
        {
            foreach (var child in box.Boxes)
            {
                if (child.HtmlTag is not null
                    && (child.ActualBackgroundColor.A != 0
                        || child.ActualBorderTopWidth != 0 || child.ActualBorderRightWidth != 0 || child.ActualBorderBottomWidth != 0 || child.ActualBorderLeftWidth != 0
                        || child.ActualPaddingTop != 0 || child.ActualPaddingRight != 0 || child.ActualPaddingBottom != 0 || child.ActualPaddingLeft != 0
                        || child.ActualMarginTop != 0 || child.ActualMarginRight != 0 || child.ActualMarginBottom != 0 || child.ActualMarginLeft != 0
                        || child.Position.Value != PeachBrackets.Css.PositionMode.Static
                        || child.VerticalAlign.Value is not { IsValue: false, Keyword: PeachBrackets.Css.VerticalAlignment.Baseline }))
                    return false;

                if (child.ActualFont.FaceKey != token.ActualFont.FaceKey || child.ActualFont.Size != token.ActualFont.Size
                    || !child.ActualTextFillColor.Equals(token.ActualTextFillColor)
                    || child.ActualLetterSpacing != 0
                    || (!string.IsNullOrEmpty(child.TextDecorationLine) && child.TextDecorationLine != Keywords.None)
                    || !IsUniformText(child, token))
                    return false;
            }

            return true;
        }

        /// <summary>The lowest edge of any box under <paramref name="box"/>.</summary>
        private static double BottomOf(CssBox box)
        {
            var bottom = box.ActualBottom;
            foreach (var child in box.Boxes)
                bottom = System.Math.Max(bottom, BottomOf(child));

            return bottom;
        }

        /// <summary>The leftmost edge of what is under <paramref name="box"/>: the counterpart of <see cref="CssBox.GetMaximumRight"/>.</summary>
        private static double MinimumLeft(CssBox box, double current)
        {
            foreach (var rect in box.Rectangles.Values)
                current = System.Math.Min(current, rect.Left);

            foreach (var child in box.Boxes)
            {
                if (!child.IsAbsolutelyPositioned)
                    current = System.Math.Min(current, MinimumLeft(child, current));
            }

            if (box.Rectangles.Count == 0 && box.HtmlTag is not null)
                current = System.Math.Min(current, box.Location.X);

            return current;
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

                // Content that starts at the right edge (a right-to-left token) reaches from there back to its own left, not across the whole room it was given.
                if (token.Direction.Value == PeachBrackets.Css.DirectionMode.Rtl && holder.Boxes.Where(b => !b.IsAbsolutelyPositioned).Select(b => MinimumLeft(b, double.MaxValue)).DefaultIfEmpty(double.MaxValue).Min() is var left and < double.MaxValue)
                    wanted = System.Math.Max(0, UnconstrainedWidth - left);

                await RunningElementLayout.LayoutRunningElementFor(g, holder, new Rect(0, 0, wanted, 0), container);

                // Read before the children go back to the token: the holder is what holds the content.
                var top = holder.Location.Y;
                var height = System.Math.Max(0, holder.ActualBottom - top);
                var baseline = CssLayoutEngine.FirstOwnLineBaselineOf(holder) is { } line ? System.Math.Clamp(line - top, 0, height) : height;

                token.MathHtml = new MathHtmlContent(System.Math.Max(holder.Size.Width, wanted), height, baseline, MarginBoxContentFragmentBuilder.Build(holder), IsInlineOnly(holder), IsInlineOnly(holder) && IsUniformText(holder, token), System.Math.Max(height, BottomOf(holder) - top), holder.Location.X, holder.Location.Y);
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
