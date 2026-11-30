using PeachDrawing.Core;
using PeachBrackets.Html.Dom;

namespace PeachBrackets.Html.Paint.Content
{
    /// <summary>
    /// Paints an <c>&lt;object&gt;</c> (or a <c>&lt;video&gt;</c>'s poster) that resolved to a supported
    /// image. One that did not is not a replaced element at all and paints its fallback DOM children
    /// instead — see <see cref="ReplacedFragmentPainter.IsReplaced"/>.
    /// </summary>
    internal sealed class ObjectFragmentPainter : ReplacedFragmentPainter
    {
        protected override bool IsReplaced(CssBox box) => ((CssBoxObject)box).IsReplaced || ((CssBoxObject)box).PictureImage is not null;

        protected override CssRect? ContentWord(CssBox box) => ((CssBoxObject)box).ReplacedWord;

        protected override void DrawContent(Canvas g, CssBox box, Rect rect)
        {
            var obj = (CssBoxObject)box;
            if (CrossOriginPaint.Hiding && obj.IsCrossOrigin)
                return;

            // object-fit / object-position honored via the shared replaced-content renderer.
            ReplacedContentRenderer.Paint(g, rect, obj.PictureImage ?? obj.ReplacedWord?.Image, obj.SvgDocument?.Current, box);
        }
    }
}
