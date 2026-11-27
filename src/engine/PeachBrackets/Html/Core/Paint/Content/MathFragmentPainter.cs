using PeachDrawing.Core;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Fragments;
using PeachBrackets.MathML;

namespace PeachBrackets.Html.Paint.Content
{
    /// <summary>
    /// Paints an inline <c>&lt;math&gt;</c> - its presentation tree, laid out once during measurement,
    /// rendered as real vector PDF content (never rasterized). What the formula draws itself is painted here; each element of it is a fragment of its own
    /// (<see cref="FormulaFragments"/>) and is painted, with its own background, border, effects and content, by <see cref="MathElementFragmentPainter"/>.
    /// </summary>
    internal sealed class MathFragmentPainter : ReplacedFragmentPainter
    {
        protected override CssRect ContentWord(CssBox box) => ((CssBoxMath)box).MathWord;

        protected override void DrawContent(Canvas g, CssBox box, Rect rect)
        {
            // The formula without its elements' fragments (a box that was not emitted with them): everything is drawn here.
            if (((CssBoxMath)box).Layout is { } mathBox)
                MathRenderer.RenderInto(g, mathBox, rect);
        }

        protected override void DrawContent(FragmentPainter painter, Canvas g, BoxFragment fragment, CssBox box, Rect rect)
        {
            var math = (CssBoxMath)box;
            if (fragment.Children.Count == 0)
            {
                DrawContent(g, box, rect);
                return;
            }

            // The elements are painted in two sweeps, as inline content is: the decoration of every one of them (each under its own transform, clip and opacity), then
            // what each draws, so the content of an element is over the backgrounds of all of them, whatever order they are in.
            var before = painter.FormulaPhase;
            try
            {
                painter.FormulaPhase = FormulaPhase.Decoration;
                foreach (var child in fragment.Children)
                    painter.PaintFragment(g, child);

                // What the formula itself draws; each element draws the rest, in its own fragment.
                if (math.Layout is { } mathBox)
                    MathRenderer.RenderOwned(g, mathBox, rect.X, rect.Y + mathBox.Ascent, other => other.Node?.Origin is { } origin && math.HasElementRect(origin), checkStart: true);

                painter.FormulaPhase = FormulaPhase.Content;
                foreach (var child in fragment.Children)
                {
                    painter.ForgetPainted(child);
                    painter.PaintFragment(g, child);
                }
            }
            finally
            {
                painter.FormulaPhase = before;
            }
        }
    }

    /// <summary>
    /// Paints one element of a formula, which has a fragment of its own: its decoration (background, border, shadows), its children, then what the formula's
    /// layout draws for it (its text, a fraction bar, a stretchy glyph). The painter has already applied the element's transform, clip, filter and opacity.
    /// </summary>
    internal sealed class MathElementFragmentPainter : IFragmentContentPainter
    {
        public void Paint(FragmentPainter painter, Canvas g, BoxFragment fragment)
        {
            var element = fragment.Box;
            var math = element.FormulaOwner!;

            // The decoration sweep paints no content: that is left to the content sweep, in which the generic paint draws no decoration, so what the element draws
            // itself comes first and its children after it, as the formula's own layout paints a box before what is in it.
            var phase = painter.FormulaPhase;
            if (phase == FormulaPhase.Both)
                painter.PaintBoxContent(g, fragment);

            if (phase != FormulaPhase.Decoration && element.Visibility.Value == PeachBrackets.Css.Visibility.Visible && math.TryGetElementContent(element, out var content) && !content.Invisible)
            {
                var x = fragment.WholeBoxRect.X + content.AnchorX;
                var y = fragment.WholeBoxRect.Y + content.AnchorY;
                MathRenderer.RenderOwned(g, content.Box, x, y, other => other.Node?.Origin is { } origin && !ReferenceEquals(origin, element) && math.HasElementRect(origin));

                // The HTML a token holds was laid out by the box layout and frozen into fragments with the corner of its content at the origin; it is drawn where the formula put that corner.
                if (element.MathHtml is { } html && math.HtmlContainer is { } container)
                {
                    g.PushTransform(System.Numerics.Matrix3x2.CreateTranslation((float)x, (float)(y - content.Box.Ascent)));
                    // In the content's own space, so the clip the canvas holds, which words and boxes off the page are skipped by, agrees with the content.
                    g.PushClip(new Rect(0, 0, html.Width, html.Height));
                    new FragmentPainter(container) { SuppressTagging = true }.PaintFragment(g, html.Fragment);
                    g.PopClip();
                    g.PopTransform();
                }
            }

            if (phase != FormulaPhase.Both)
                painter.PaintBoxContent(g, fragment);
        }
    }
}
