using PeachDrawing.Core;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Fragments;
using PeachBrackets.Html.Handlers;
using PeachBrackets.Html.Utils;
using System;

namespace PeachBrackets.Html.Paint.Content
{
    /// <summary>
    /// The shared shape of painting a replaced element: clip to any ancestor <c>overflow</c>, paint the
    /// box's own background and borders over its principal rectangle, then draw the replacement content
    /// into the content box of the phantom word that carries it. Subclasses supply only where the
    /// content comes from and how it is drawn.
    /// </summary>
    /// <remarks>
    /// The content itself was resolved during measurement — a replaced element has to be decoded before
    /// it can be sized — so painting one never fetches anything.
    /// </remarks>
    internal abstract class ReplacedFragmentPainter : IFragmentContentPainter
    {
        public void Paint(FragmentPainter painter, Canvas g, BoxFragment fragment)
        {
            var box = fragment.Box;

            if (!IsReplaced(box))
            {
                // An <object> whose data did not resolve to a supported image is not a replaced element
                // at all: it stays an ordinary container and paints its fallback DOM children.
                painter.PaintBoxContent(g, fragment);
                return;
            }

            var rect = fragment.PrimaryRect;

            var (overflowClip, overflowClipCurve) = painter.OverflowClipOf(g, fragment);

            // The clip around a loaded picture holds a background, a border, the picture and an outline: no text, which a canvas can use to leave out what a clip around text costs it.
            var clipsPushed = RenderUtils.ClipGraphicsByOverflow(g, overflowClip, overflowClipCurve, overflowClipCurve is null || painter.FragmentMayDrawText(fragment));
            var overflowClipRecorded = painter.PushOverflowClip(overflowClip, overflowClipCurve);

            // A replaced element is monolithic (css-break-3 §2 - see MonolithicContent.IsReplaced, which
            // layout decides this from): it is never split, so it always paints its whole box with both of
            // its edges.
            // With the pixel snapping on, the edges of the background and border land on whole pixels, as the edges of any other box do, so a box laid over another
            // (a formula with a background on a block with one) does not show its neighbor through the anti-aliased edge.
            var decorationRect = box.HtmlContainer is { SnapBoxDecorationsToCssPixels: true } ? DecorationPixelSnapping.Snap(g, rect) : rect;
            FragmentPainter.PaintBackground(g, box, BoxDecorationGeometry.Unbroken(decorationRect));
            BordersDrawHandler.DrawBoxBorders(g, box, decorationRect, hasLeftEdge: true, hasRightEdge: true);

            // A backdrop repaint stops here: what is behind this element's content includes its background and borders, not the content.
            if (!painter.StopsBeforeContent(fragment))
                DrawContent(painter, g, fragment, box, ContentRect(g, box, fragment, rect));

            // An outline applies to a replaced element like any other (css-ui-4 §3.1) and is painted
            // after its content; a deferred one replays this element's ancestor overflow clip.
            painter.PaintReplacedOutline(g, box, rect);

            painter.PopOverflowClip(overflowClipRecorded);

            for (var i = 0; i < clipsPushed; i++)
                g.PopClip();
        }

        /// <summary>
        /// The rectangle the replacement content is drawn into: the phantom word's own fragment
        /// rectangle (the box's principal rectangle if the word did not land on this page), deflated by
        /// the box's border and padding, and snapped to the pixel grid when box decorations are.
        /// </summary>
        private Rect ContentRect(Canvas g, CssBox box, BoxFragment fragment, Rect fallback)
        {
            var word = ContentWord(box);

            if (word is null || !fragment.TryGetWordRect(word, out var r))
                r = fallback;

            r.Height -= box.ActualBorderTopWidth + box.ActualBorderBottomWidth + box.ActualPaddingTop + box.ActualPaddingBottom;
            r.Y += box.ActualBorderTopWidth + box.ActualPaddingTop;
            if (box.HtmlContainer is { SnapBoxDecorationsToCssPixels: true } && DecorationPixelSnapping.OnThePixelGrid(g))
            {
                // Rounded to the pixel like the box's own edges, so a picture sits where a block of its size would.
                r.X = DecorationPixelSnapping.SnapCoordinate(g, r.X);
                r.Y = DecorationPixelSnapping.SnapCoordinate(g, r.Y);
            }
            else if (FloorsContentOrigin)
            {
                r.X = Math.Floor(r.X);
                r.Y = Math.Floor(r.Y);
            }

            return r;
        }

        /// <summary>
        /// Whether the content's origin is rounded down to a whole point when it is not snapped to the pixel grid. Replaced content is drawn at
        /// the exact position of its box, like the box's own border and background; rounding it moved an image up to 1pt up and left, over
        /// the border it sits in (issue #2562). A formula keeps it: its glyphs are placed against the same rounded origin as its inline
        /// fragments (<see cref="Fragmentation.FormulaFragments"/>).
        /// </summary>
        protected virtual bool FloorsContentOrigin => false;

        /// <summary>
        /// Whether this box really is a replaced element. Only <c>&lt;object&gt;</c> can answer no —
        /// see the HTML replacement algorithm in <see cref="CssBoxObject"/>.
        /// </summary>
        protected virtual bool IsReplaced(CssBox box) => true;

        /// <summary>The phantom word whose rectangle positions the replacement content.</summary>
        protected abstract CssRect? ContentWord(CssBox box);

        /// <summary>Draws the replacement content into its resolved content box.</summary>
        protected abstract void DrawContent(Canvas g, CssBox box, Rect rect);

        /// <summary>
        /// <see cref="DrawContent(Canvas, CssBox, Rect)"/> with the painter and fragment it is drawn for, for content that needs the page
        /// around it (an inline SVG's <c>BackgroundImage</c>); the default draws without it.
        /// </summary>
        protected virtual void DrawContent(FragmentPainter painter, Canvas g, BoxFragment fragment, CssBox box, Rect rect) =>
            DrawContent(g, box, rect);
    }
}
