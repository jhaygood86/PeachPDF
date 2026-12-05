using System;
using System.Numerics;
using PeachDrawing.Core;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Fragments;

namespace PeachBrackets.Html.Paint.Content
{
    /// <summary>
    /// Paints an <c>&lt;iframe&gt;</c>: its box, then the page it shows, drawn onto the same canvas as vector content, clipped to the frame's content box.
    /// The page was loaded and laid out when the document was (the frame's size is known only then), so painting one never fetches anything.
    /// </summary>
    internal sealed class FrameFragmentPainter : ReplacedFragmentPainter
    {
        protected override CssRect ContentWord(CssBox box) => ((CssBoxFrame)box).ImageWord;

        protected override void DrawContent(Canvas g, CssBox box, Rect rect)
        {
            var image = ((CssBoxFrame)box).ImageWord.Image;
            if (image == null) return;

            if (rect is { Width: > 0, Height: > 0 })
            {
                g.DrawImage(image, rect);
            }
        }

        protected override void DrawContent(FragmentPainter painter, Canvas g, BoxFragment fragment, CssBox box, Rect rect)
        {
            var frame = (CssBoxFrame)box;
            if (frame.HtmlContainer?.FrameContentOf?.Invoke(frame) is not { } content || !(rect is { Width: > 0, Height: > 0 }))
            {
                DrawContent(g, box, rect);
                return;
            }

            // The page is in the same layout units as this one (the same render context made both), so it only has to be moved to the content box, up by how far it is scrolled.
            g.PushClip(rect);
            g.PushTransform(Matrix3x2.CreateTranslation((float)rect.X, (float)(rect.Y - (frame.HtmlContainer?.FrameScrollOf?.Invoke(frame) ?? 0))));
            try
            {
                var painting = content.PaintPageAsync(0, g);
                if (!painting.IsCompleted)
                    throw new InvalidOperationException("The page of an iframe did something asynchronous while it was painted.");

                painting.GetAwaiter().GetResult();
            }
            finally
            {
                g.PopTransform();
                g.PopClip();
            }
        }
    }
}
