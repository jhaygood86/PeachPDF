using PeachDrawing.Core;
using System;
using PeachBrackets.Css;

namespace PeachBrackets.Html.Paint
{
    /// <summary>
    /// Snaps a box's decoration rectangle to the CSS pixel grid, the way a browser does before it paints a
    /// background or border: each edge is rounded to the nearest whole CSS pixel on its own, so a 1px
    /// border always covers exactly one device pixel of a viewer rendering at 100% zoom instead of
    /// straddling two (which reads as a wider, paler line), and the background meets it exactly instead
    /// of showing past it.
    /// </summary>
    /// <remarks>
    /// Layout stays fractional; only what is painted moves, by at most half a CSS pixel (0.375pt). The
    /// grid is anchored at the sheet's origin, which is where fragmentainer-local coordinates start.
    /// Nothing is snapped under a transform: there the rectangle's position on the device grid is not its
    /// position in layout space, so rounding it would only add error. An offscreen canvas that paints in
    /// the page's own coordinates (an <c>opacity</c>, blend-mode or filter layer, a raster region) snaps
    /// like the page does, so a box inside one agrees with its neighbours; one a translation positions has
    /// a non-identity transform and is skipped like any other.
    /// </remarks>
    internal static class DecorationPixelSnapping
    {
        /// <summary>
        /// Returns <paramref name="rect"/> with every edge rounded to a whole CSS pixel, or
        /// <paramref name="rect"/> itself when snapping does not apply or would collapse an axis. An edge
        /// whose flag is false is left where it is: it is not a real edge of the box but a cut across a
        /// page, column or line break, which belongs to the fragmentainer or line rather than to the box.
        /// </summary>
        internal static Rect Snap(Canvas g, Rect rect,
            bool left = true, bool top = true, bool right = true, bool bottom = true)
        {
            if (!OnThePixelGrid(g)) return rect;

            var pixel = Length.PointsPerPx * g.PixelsPerPoint;
            if (pixel <= 0) return rect;

            var snappedLeft = left ? SnapEdge(rect.Left, pixel) : rect.Left;
            var snappedTop = top ? SnapEdge(rect.Top, pixel) : rect.Top;
            var snappedRight = right ? SnapEdge(rect.Right, pixel) : rect.Right;
            var snappedBottom = bottom ? SnapEdge(rect.Bottom, pixel) : rect.Bottom;

            return CollapseGuarded(rect, snappedLeft, snappedTop, snappedRight, snappedBottom);
        }

        /// <summary>
        /// Snaps <paramref name="borderBox"/> and derives the padding box a clip uses from it: the snapped
        /// border box inset by the border's own widths, which is where the border's inner edge is drawn (the
        /// border is drawn at its true width inside the snapped outer edge), not a snapping of the padding
        /// box on its own, which sits up to half a pixel off that edge whenever the border is not a whole
        /// number of pixels wide.
        /// </summary>
        /// <param name="g">the canvas the box is painted on, which decides whether snapping applies at all</param>
        /// <param name="borderBox">the unsnapped border box</param>
        /// <param name="paddingBox">the unsnapped padding box of the same box; the difference is the border widths</param>
        /// <param name="left">whether the left edge is the box's own, and so snapped, rather than a cut</param>
        /// <param name="top">whether the top edge is the box's own, and so snapped, rather than a cut</param>
        /// <param name="right">whether the right edge is the box's own, and so snapped, rather than a cut</param>
        /// <param name="bottom">whether the bottom edge is the box's own, and so snapped, rather than a cut</param>
        /// <returns>
        /// the snapped border box and the padding box derived from it - or <paramref name="paddingBox"/> as
        /// it was when the snapped border box is narrower than its own borders, where the derived one would
        /// be inverted
        /// </returns>
        internal static (Rect Border, Rect Padding) SnapPaddingBox(Canvas g, Rect borderBox, Rect paddingBox,
            bool left = true, bool top = true, bool right = true, bool bottom = true)
        {
            var border = Snap(g, borderBox, left, top, right, bottom);
            var padding = Rect.FromLTRB(
                border.Left + (paddingBox.Left - borderBox.Left),
                border.Top + (paddingBox.Top - borderBox.Top),
                border.Right - (borderBox.Right - paddingBox.Right),
                border.Bottom - (borderBox.Bottom - paddingBox.Bottom));

            return padding.Right < padding.Left || padding.Bottom < padding.Top
                ? (border, paddingBox)
                : (border, padding);
        }

        /// <summary>
        /// <paramref name="rect"/> widened by half a CSS pixel on every side, for deciding whether a box is
        /// visible: snapping moves each of its edges by up to that much, so a box just outside a clip can
        /// have its snapped edge inside it.
        /// </summary>
        internal static Rect CullingBounds(Canvas g, Rect rect)
        {
            var half = Length.PointsPerPx * g.PixelsPerPoint / 2;
            rect.Inflate(half, half);
            return rect;
        }

        private static Rect CollapseGuarded(Rect rect, double left, double top, double right, double bottom)
        {
            // A box thinner than a pixel can round both edges onto the same line; keep it visible.
            if (right <= left) (left, right) = (rect.Left, rect.Right);
            if (bottom <= top) (top, bottom) = (rect.Top, rect.Bottom);

            return Rect.FromLTRB(left, top, right, bottom);
        }

        /// <summary>
        /// Returns <paramref name="geometry"/> with its decoration rectangle snapped, so the background,
        /// border, outline, shadows and everything else resolved against it share the same edges. Only the
        /// edges the box really owns are snapped: a cut across a page, column or line break stays where it
        /// is. A sliced box (<see cref="BoxDecorationGeometry.NeedsClip"/>) has two rectangles: the unbroken
        /// strip its decorations are resolved against, every edge of which is the box's own, and the slice
        /// that clips it, whose owned edges are the very same lines and so snap to the same place.
        /// </summary>
        internal static BoxDecorationGeometry Snap(Canvas g, BoxDecorationGeometry geometry)
        {
            if (geometry.NeedsClip)
            {
                return geometry with
                {
                    DecorationRect = Snap(g, geometry.DecorationRect),
                    ClipRect = geometry.SnapsEveryEdge
                        ? Snap(g, geometry.ClipRect)
                        : Snap(g, geometry.ClipRect, geometry.HasLeftEdge, geometry.HasTopEdge, geometry.HasRightEdge, geometry.HasBottomEdge),
                };
            }

            var rect = geometry.SnapsEveryEdge
                ? Snap(g, geometry.DecorationRect)
                : Snap(g, geometry.DecorationRect,
                    geometry.HasLeftEdge, geometry.HasTopEdge, geometry.HasRightEdge, geometry.HasBottomEdge);
            return geometry with { DecorationRect = rect, ClipRect = rect };
        }

        /// <summary><paramref name="value"/> rounded to the nearest whole CSS pixel, for a caller that has no canvas yet (<paramref name="pixel"/> is a CSS pixel in layout units).</summary>
        internal static double SnapToPixel(double value, double pixel) => pixel <= 0 ? value : SnapEdge(value, pixel);

        /// <summary><paramref name="value"/> rounded to the nearest whole CSS pixel, as an edge of a box is; unchanged under a transform.</summary>
        internal static double SnapCoordinate(Canvas g, double value)
        {
            if (!OnThePixelGrid(g)) return value;

            var pixel = Length.PointsPerPx * g.PixelsPerPoint;
            return pixel <= 0 ? value : SnapEdge(value, pixel);
        }

        /// <summary>
        /// Whether what is drawn lands on the device's pixels where it does in layout space: the canvas is not transformed, or only moved by whole pixels (a host that scrolls the page by
        /// drawing it under a translation). Snapping is then the same in either space; under any other transform it is not, and nothing is snapped.
        /// </summary>
        internal static bool OnThePixelGrid(Canvas g)
        {
            var m = g.CurrentTransform;
            if (m.IsIdentity) return true;
            if (m.M11 != 1 || m.M22 != 1 || m.M12 != 0 || m.M21 != 0) return false;

            var pixel = Length.PointsPerPx * g.PixelsPerPoint;
            return pixel > 0 && Math.Abs((m.M31 / pixel) - Math.Round(m.M31 / pixel)) < 1e-4 && Math.Abs((m.M32 / pixel) - Math.Round(m.M32 / pixel)) < 1e-4;
        }

        /// <summary>
        /// The top of a run of text moved so that its baseline (<paramref name="top"/> plus <paramref name="ascent"/>) lies on a whole CSS pixel, or
        /// <paramref name="top"/> itself under a transform, where the position on the device grid is not the position in layout space.
        /// </summary>
        internal static double SnapBaseline(Canvas g, double top, double ascent)
        {
            if (!OnThePixelGrid(g)) return top;

            var pixel = Length.PointsPerPx * g.PixelsPerPoint;
            return pixel <= 0 ? top : SnapEdge(top + ascent, pixel) - ascent;
        }

        /// <summary>
        /// <see cref="SnapBaseline"/> for content painted under a plain translation that only moves it to where it sits (the HTML a formula's token holds): the baseline is put on a
        /// whole pixel of the device, the translation counted. Any other transform leaves <paramref name="top"/> as it is.
        /// </summary>
        internal static double SnapBaselineUnderTranslation(Canvas g, double top, double ascent)
        {
            var m = g.CurrentTransform;
            if (m.IsIdentity) return SnapBaseline(g, top, ascent);
            if (m.M11 != 1 || m.M22 != 1 || m.M12 != 0 || m.M21 != 0) return top;

            var pixel = Length.PointsPerPx * g.PixelsPerPoint;
            return pixel <= 0 ? top : SnapEdge(top + ascent + m.M32, pixel) - m.M32 - ascent;
        }

        // Rounds half up, with a bias far above float noise (~1e-13) and far below anything layout can mean:
        // two edges that are the same line computed two ways (left + width, a running sum) sit on the same
        // side of a half-pixel boundary instead of splitting into a 1px gap or a doubled border.
        private const double HalfPixelBias = 1e-6;

        private static double SnapEdge(double edge, double pixel) =>
            System.Math.Floor(edge / pixel + 0.5 + HalfPixelBias) * pixel;
    }
}
