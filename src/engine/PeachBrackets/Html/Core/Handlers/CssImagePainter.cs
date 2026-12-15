using PeachDrawing.Core.Barcodes;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using PeachBrackets.Svg;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Html.Handlers
{
    internal static class CssImagePainter
    {
        /// <summary>
        /// Paints one CSS image layer. Gradient types get a brush that is passed to <paramref name="drawBrush"/>
        /// (or, when a real <c>background-size</c> makes the layer smaller/larger than the box, get rendered
        /// once into a <see cref="Canvas.CreateTile"/> tile and then positioned/repeated exactly like a
        /// url() image); URL images are drawn directly via <see cref="BackgroundImageDrawHandler"/>.
        /// <para>
        /// A layer is painted over whatever positioning area it is handed, with no notion of which of a
        /// broken box's rectangles this is. That is what makes it correct under both
        /// <c>box-decoration-break</c> values: the caller hands it the unbroken box under <c>slice</c>, so a
        /// <c>no-repeat</c> image lands wherever in the box it belongs (on the last line for
        /// <c>background-position: right</c>) and is cut by the clip to the rectangle that contains it, and
        /// hands it each fragment's own box under <c>clone</c>, so the image appears once per fragment. A box
        /// with an image layer is kept off <see cref="Paint.BoxDecorationGeometry"/>'s short path precisely
        /// so this holds.
        /// </para>
        /// <para>
        /// <paramref name="attachmentList"/> is the (possibly comma-list, per-layer) resolved
        /// background-attachment value; for a layer resolving to <c>fixed</c>, <paramref name="viewportRect"/>
        /// (the page/viewport rect, in the same paint-time coordinate space as <paramref name="originRect"/>)
        /// is used as the background positioning area instead of <paramref name="originRect"/> (CSS
        /// Backgrounds 3 §3.9) - this is the only difference <c>fixed</c> makes; <paramref name="clipRect"/>
        /// is unaffected, so the image is still only ever visible within the element's own box.
        /// </para>
        /// <para>
        /// <paramref name="gradientEmSizePt"/> overrides <paramref name="box"/>'s own
        /// <see cref="StyleCarrier.GetEmHeight"/> as the <c>em</c>/<c>ex</c>/<c>ch</c> basis for a gradient's
        /// stop-position/explicit-radius resolution (issues #823/#824), as an already-resolved
        /// true-CSS-point font size - for callers with no real, laid-out <paramref name="box"/> of their
        /// own whose declared font-size differs from <paramref name="box"/>'s (e.g.
        /// <see cref="Dom.MarginBoxRenderer"/> passing the document root as a geometry stand-in - issue
        /// #827). <c>null</c> (the default) keeps using <paramref name="box"/>'s own em-height, correct
        /// for every real in-flow/background caller. <c>rem</c> is unaffected either way - it always
        /// resolves against the document root's font-size regardless of context.
        /// </para>
        /// </summary>
        public static void Paint(
            Canvas g,
            CssImage image,
            int layerIndex,
            Rect originRect,
            Rect clipRect,
            GraphicsPath? roundedClipPath,
            string positionList,
            string sizeList,
            string repeatList,
            string attachmentList,
            Rect viewportRect,
            CssBox box,
            Action<Brush> drawBrush,
            double? gradientEmSizePt = null,
            PaintColor? currentColor = null)
        {
            var attachmentValue = BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(attachmentList), layerIndex);
            var positioningRect = attachmentValue == Keywords.Fixed ? viewportRect : originRect;

            switch (image)
            {
                case CssImage.Url urlImage when urlImage.Image != null:
                {
                    var sizeValue = BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(sizeList), layerIndex);
                    var positionValue = BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(positionList), layerIndex);
                    var repeatValue = BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(repeatList), layerIndex);
                    BackgroundImageDrawHandler.DrawBackgroundImage(
                        g, urlImage.Image, sizeValue, positionValue, repeatValue, positioningRect, clipRect, roundedClipPath, box,
                        intrinsicSizeInCssPixels: true, imageDensity: urlImage.Density);
                    break;
                }
                case CssImage.Url urlImage when urlImage.SvgDocument != null:
                    PaintSvgLayer(g, urlImage.SvgDocument.Current, layerIndex, positioningRect, clipRect, roundedClipPath,
                        positionList, sizeList, repeatList, box);
                    break;
                case CssImage.BarcodeImage barcodeImage:
                    PaintBarcodeLayer(g, barcodeImage, currentColor ?? box.ActualColor, layerIndex, positioningRect, clipRect, roundedClipPath,
                        positionList, sizeList, repeatList, box);
                    break;
                case CssImage.LinearGradient lg:
                    PaintGradientLayer(g, positioningRect, clipRect, roundedClipPath, layerIndex, sizeList, positionList, repeatList, box,
                        (brushGraphics, rect) => GetLinearGradientBrush(brushGraphics, lg.Gradient, rect, box, gradientEmSizePt, currentColor), drawBrush);
                    break;
                case CssImage.RadialGradient rg:
                    PaintGradientLayer(g, positioningRect, clipRect, roundedClipPath, layerIndex, sizeList, positionList, repeatList, box,
                        (brushGraphics, rect) => GetRadialGradientBrush(brushGraphics, rg.Gradient, rect, box, gradientEmSizePt, currentColor), drawBrush);
                    break;
                case CssImage.ConicGradient cg:
                    PaintGradientLayer(g, positioningRect, clipRect, roundedClipPath, layerIndex, sizeList, positionList, repeatList, box,
                        (brushGraphics, rect) => GetConicGradientBrush(brushGraphics, cg.Gradient, rect, box, currentColor), drawBrush);
                    break;
            }
        }

        /// <summary>
        /// Resolves this gradient layer's background-size against <paramref name="originRect"/>. When it
        /// equals the full box (the common case - no explicit background-size, or cover/contain/auto,
        /// which are all equivalent to 100%/100% for a "generated image" with no intrinsic ratio), keeps
        /// the existing untiled full-box brush fill unchanged. Otherwise renders the gradient once into a
        /// tile sized to the resolved layer size and hands it to <see cref="BackgroundImageDrawHandler"/>
        /// so it gets positioned and repeated exactly like a url() image.
        /// </summary>
        private static void PaintGradientLayer(
            Canvas g,
            Rect originRect, Rect clipRect, GraphicsPath? roundedClipPath,
            int layerIndex, string sizeList, string positionList, string repeatList,
            CssBox box,
            Func<Canvas, Rect, Brush> createBrush,
            Action<Brush> drawBrush)
        {
            var sizeValue = BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(sizeList), layerIndex);
            var (tileWidth, tileHeight) = BackgroundLayerResolver.ResolveSize(
                sizeValue, originRect.Width, originRect.Height, null, null, null, box);

            if (tileWidth <= 0 || tileHeight <= 0)
                return;

            const double epsilon = 0.01;
            var isFullBox = Math.Abs(tileWidth - originRect.Width) < epsilon && Math.Abs(tileHeight - originRect.Height) < epsilon;
            // One tile as large as the positioning area is that area's one brush only while the painting area is inside it: where it reaches past (the canvas, past the
            // root element's box) the image repeats into the rest, unless it does not repeat.
            var paintsPastOrigin = clipRect.X < originRect.X - epsilon || clipRect.Y < originRect.Y - epsilon
                || clipRect.Right > originRect.Right + epsilon || clipRect.Bottom > originRect.Bottom + epsilon;
            if (isFullBox && paintsPastOrigin
                && BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(repeatList), layerIndex) is Keywords.NoRepeat)
                paintsPastOrigin = false;
            if (isFullBox && !paintsPastOrigin)
            {
                drawBrush(createBrush(g, originRect));
                return;
            }

            var tile = g.CreateTile(tileWidth, tileHeight);
            if (tile is not { } t)
            {
                // No real page/document context to own a Form XObject in (e.g. a measure-only pass) -
                // degrade gracefully to the untiled full-box brush rather than losing the layer entirely.
                drawBrush(createBrush(g, originRect));
                return;
            }

            var tileRect = new Rect(0, 0, tileWidth, tileHeight);
            using (var tileBrush = createBrush(t.Graphics, tileRect))
            {
                t.Graphics.DrawRectangle(tileBrush, 0, 0, tileWidth, tileHeight);
            }
            t.Graphics.Dispose();

            // "auto" here resolves to the tile's own intrinsic (natural) size via
            // BackgroundLayerResolver.ResolveSize's both-auto branch below - the tile was already
            // rendered at exactly the resolved layer size above, so it must be placed/repeated at
            // that same natural size, not re-stretched to the container (which "100% 100%" would do).
            var positionValue = BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(positionList), layerIndex);
            var repeatValue = BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(repeatList), layerIndex);
            BackgroundImageDrawHandler.DrawBackgroundImage(
                g, t.Image, Keywords.Auto, positionValue, repeatValue, originRect, clipRect, roundedClipPath, box,
                intrinsicSizeInCssPixels: false);
        }

        /// <summary>
        /// Renders a <c>url()</c> SVG source once into a <see cref="Canvas.CreateTile"/> tile sized to the
        /// resolved <c>background-size</c>/<c>list-style-image</c> layer size (using the SVG's own intrinsic
        /// width/height/ratio, via <see cref="SvgIntrinsicSize"/>, exactly as <see cref="Dom.CssBoxImage"/> does
        /// for <c>&lt;img src="x.svg"&gt;</c>), then hands the tile to <see cref="BackgroundImageDrawHandler"/>
        /// so it gets positioned/repeated exactly like a raster url() image - mirrors <see cref="PaintGradientLayer"/>.
        /// </summary>
        private static void PaintSvgLayer(
            Canvas g,
            SvgDocument svgDocument,
            int layerIndex, Rect originRect, Rect clipRect, GraphicsPath? roundedClipPath,
            string positionList, string sizeList, string repeatList,
            CssBox box)
        {
            // An svg with a viewBox and no width or height has an aspect ratio and no size (CSS Images 3 section 5.1): it is not as large as its viewBox, it is
            // fitted to the area it is painted in (BackgroundLayerResolver.ResolveSize). slashdot.org's logo, a 374 x 53 viewBox in a 138 x 20 box, was drawn at 374
            // pixels and clipped to its corner.
            // A background's default object size is its positioning area: an axis the document does not state stays null here rather than taking a replaced
            // box's 300x150 (an svg with no width, height or viewBox fills the area, and one with a width and no height is as tall as it).
            var (intrinsicWidth, intrinsicHeight, intrinsicRatio) = SvgIntrinsicSize.ResolveForBackground(svgDocument);
            // SVG user units are CSS pixels (1px = 1/96in); convert to layout points so the tile
            // is sized in the same units as originRect - matching MeasureIntrinsicSize's handling
            // of the same document for <img src="x.svg">.
            intrinsicWidth *= Length.PointsPerPx;
            intrinsicHeight *= Length.PointsPerPx;

            var sizeValue = BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(sizeList), layerIndex);
            var (tileWidth, tileHeight) = BackgroundLayerResolver.ResolveSize(
                sizeValue, originRect.Width, originRect.Height, intrinsicWidth, intrinsicHeight, intrinsicRatio, box);

            if (tileWidth <= 0 || tileHeight <= 0)
                return;

            var image = SvgRenderer.GetOrCreateForm(g, svgDocument.ForViewport(tileWidth / Length.PointsPerPx, tileHeight / Length.PointsPerPx), tileWidth, tileHeight);
            if (image is null)
            {
                // No real page/document context to own a Form XObject in (e.g. a measure-only pass) -
                // there is no untiled brush fallback for a vector image, so just skip this layer.
                return;
            }

            var positionValue = BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(positionList), layerIndex);
            var repeatValue = BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(repeatList), layerIndex);
            BackgroundImageDrawHandler.DrawBackgroundImage(
                g, image, Keywords.Auto, positionValue, repeatValue, originRect, clipRect, roundedClipPath, box,
                intrinsicSizeInCssPixels: false);
        }

        /// <summary>
        /// Paints a <c>-peachpdf-barcode()</c> layer: draws the barcode once, as vector rectangles through <c>Canvas.DrawBarcode</c>, into a
        /// <see cref="Canvas.CreateTile"/> tile of the resolved layer size (its natural size is the symbol with its light margin at its module size),
        /// then hands the tile to <see cref="BackgroundImageDrawHandler"/> so it is positioned and repeated like any other image. The symbol is scaled
        /// evenly to fit the tile and centered in it, never stretched.
        /// </summary>
        private static void PaintBarcodeLayer(
            Canvas g, CssImage.BarcodeImage image, PaintColor elementColor,
            int layerIndex, Rect originRect, Rect clipRect, GraphicsPath? roundedClipPath,
            string positionList, string sizeList, string repeatList,
            CssBox box)
        {
            var layout = image.Symbol.CreateLayout();
            if (!(layout.Width > 0) || !(layout.Height > 0)) return;

            var intrinsicWidth = layout.Width * image.ModuleSizeInCssPixels * Length.PointsPerPx;
            var intrinsicHeight = layout.Height * image.ModuleSizeInCssPixels * Length.PointsPerPx;

            var sizeValue = BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(sizeList), layerIndex);
            var (tileWidth, tileHeight) = BackgroundLayerResolver.ResolveSize(
                sizeValue, originRect.Width, originRect.Height, intrinsicWidth, intrinsicHeight, layout.Width / layout.Height, box);

            if (tileWidth <= 0 || tileHeight <= 0)
                return;

            // No real page/document context to own a tile in (e.g. a measure-only pass): nothing to draw into.
            if (g.CreateTile(tileWidth, tileHeight) is not { } tile)
                return;

            var scale = Math.Min(tileWidth / layout.Width, tileHeight / layout.Height);
            var origin = new PaintPoint((tileWidth - layout.Width * scale) / 2, (tileHeight - layout.Height * scale) / 2);
            var renderContext = box.HtmlContainer?.RenderContext;
            tile.Graphics.DrawBarcode(image.Symbol, origin, scale, image.Bars.Resolve(elementColor),
                image.Background?.Resolve(elementColor),
                renderContext is null ? null : size => renderContext.GetFont("monospace", size, PaintFontStyle.Regular)!);
            tile.Graphics.Dispose();

            var positionValue = BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(positionList), layerIndex);
            var repeatValue = BackgroundLayerResolver.LayerAt(BackgroundLayerResolver.SplitLayers(repeatList), layerIndex);
            BackgroundImageDrawHandler.DrawBackgroundImage(
                g, tile.Image, Keywords.Auto, positionValue, repeatValue, originRect, clipRect, roundedClipPath, box,
                intrinsicSizeInCssPixels: false);
        }

        /// <summary>
        /// Builds a linear-gradient brush for <paramref name="originRect"/> - exposed (not <c>private</c>)
        /// so <see cref="BorderImageDrawHandler"/> can render a <c>border-image-source: linear-gradient(...)</c>
        /// into its own tile the same way a <c>background-image</c> gradient layer's tile is built above,
        /// without a second, independently-derived copy of this gradient-line/stop-normalization math.
        /// </summary>
        internal static Brush GetLinearGradientBrush(Canvas g, ParsedLinearGradient gradient, Rect originRect, CssBox box, double? emSizePt, PaintColor? currentColor = null)
        {
            var (p1, p2) = ComputeGradientLine(originRect, gradient.AngleRad);
            double gdx = p2.X - p1.X, gdy = p2.Y - p1.Y;
            double gradientLength = Math.Sqrt(gdx * gdx + gdy * gdy);
            var stops = NormalizeGradientStops(ResolveCurrentColorStops(gradient.Stops, gradient.CurrentColorStops, gradient.NestedCurrentColorStops, box, currentColor), gradientLength, box, g.PixelsPerPoint, emSizePt, gradient.ColorSpace, gradient.HueMethod);
            if (gradient.IsRepeating) stops = ExpandRepeatingStops(stops);
            return g.GetLinearGradientBrush(p1, p2, stops, gradient.IsRepeating);
        }

        /// <summary>See <see cref="GetLinearGradientBrush"/>'s own doc comment - same reason, radial gradients.</summary>
        internal static Brush GetRadialGradientBrush(Canvas g, ParsedRadialGradient radialGradient, Rect originRect, CssBox box, double? emSizePt, PaintColor? currentColor = null)
        {
            var pixelsPerPoint = g.PixelsPerPoint;
            var center = new PaintPoint(
                originRect.X + radialGradient.CenterX * originRect.Width,
                originRect.Y + radialGradient.CenterY * originRect.Height);

            double cx = radialGradient.CenterX * originRect.Width;
            double cy = radialGradient.CenterY * originRect.Height;
            double dxNear = Math.Min(cx, originRect.Width - cx);
            double dxFar  = Math.Max(cx, originRect.Width - cx);
            double dyNear = Math.Min(cy, originRect.Height - cy);
            double dyFar  = Math.Max(cy, originRect.Height - cy);

            double radiusX, radiusY;
            if (radialGradient.ExplicitRadiusX.HasValue)
            {
                var rx = radialGradient.ExplicitRadiusX.Value;
                radiusX = rx.Type == Length.Unit.Percent
                    ? rx.Value / 100.0 * originRect.Width
                    : ResolveGradientLength(rx, box, pixelsPerPoint, emSizePt);
                if (radialGradient.ExplicitRadiusY.HasValue)
                {
                    var ry = radialGradient.ExplicitRadiusY.Value;
                    radiusY = ry.Type == Length.Unit.Percent
                        ? ry.Value / 100.0 * originRect.Height
                        : ResolveGradientLength(ry, box, pixelsPerPoint, emSizePt);
                }
                else
                {
                    radiusY = radiusX;
                }
            }
            else
            {
                switch (radialGradient.Size)
                {
                    case RadialGradientSize.ClosestSide:
                        if (radialGradient.IsCircle)
                        {
                            double r = Math.Min(dxNear, dyNear);
                            radiusX = r; radiusY = r;
                        }
                        else { radiusX = dxNear; radiusY = dyNear; }
                        break;

                    case RadialGradientSize.FarthestSide:
                        if (radialGradient.IsCircle)
                        {
                            double r = Math.Max(dxFar, dyFar);
                            radiusX = r; radiusY = r;
                        }
                        else { radiusX = dxFar; radiusY = dyFar; }
                        break;

                    case RadialGradientSize.ClosestCorner:
                        if (radialGradient.IsCircle)
                        {
                            double r = Math.Sqrt(dxNear * dxNear + dyNear * dyNear);
                            radiusX = r; radiusY = r;
                        }
                        else { radiusX = Math.Sqrt(2.0) * dxNear; radiusY = Math.Sqrt(2.0) * dyNear; }
                        break;

                    default: // FarthestCorner
                        if (radialGradient.IsCircle)
                        {
                            double r = Math.Sqrt(dxFar * dxFar + dyFar * dyFar);
                            radiusX = r; radiusY = r;
                        }
                        else { radiusX = Math.Sqrt(2.0) * dxFar; radiusY = Math.Sqrt(2.0) * dyFar; }
                        break;
                }
            }

            var radialStops = NormalizeGradientStops(ResolveCurrentColorStops(radialGradient.Stops, radialGradient.CurrentColorStops, radialGradient.NestedCurrentColorStops, box, currentColor), radiusX, box, pixelsPerPoint, emSizePt, radialGradient.ColorSpace, radialGradient.HueMethod);
            if (radialGradient.IsRepeating) radialStops = ExpandRepeatingStops(radialStops);
            return g.GetRadialGradientBrush(center, radiusX, radiusY, radialStops, radialGradient.IsRepeating);
        }

        /// <summary>See <see cref="GetLinearGradientBrush"/>'s own doc comment - same reason, conic gradients.</summary>
        internal static Brush GetConicGradientBrush(Canvas g, ParsedConicGradient conicGradient, Rect originRect, CssBox? box = null, PaintColor? currentColor = null)
        {
            if (conicGradient.CurrentColorStops is not null)
                conicGradient = conicGradient.WithStops(ResolveCurrentColorStops(conicGradient.Stops, conicGradient.CurrentColorStops, conicGradient.NestedCurrentColorStops, box, currentColor));

            double cx = originRect.X + conicGradient.CenterX * originRect.Width;
            double cy = originRect.Y + conicGradient.CenterY * originRect.Height;
            var conicCenter = new PaintPoint(cx, cy);

            double dxFar = Math.Max(conicGradient.CenterX * originRect.Width,
                                    (1.0 - conicGradient.CenterX) * originRect.Width);
            double dyFar = Math.Max(conicGradient.CenterY * originRect.Height,
                                    (1.0 - conicGradient.CenterY) * originRect.Height);
            double outerRadius = Math.Sqrt(dxFar * dxFar + dyFar * dyFar);

            var (conicColors, conicAngles) = NormalizeConicStops(conicGradient);
            return g.GetConicGradientBrush(conicCenter, outerRadius, conicColors, conicAngles);
        }

        /// <summary>
        /// The stops with the ones written <c>currentcolor</c> given <paramref name="currentColor"/> when the caller has one (a page or
        /// page-margin box, whose <c>color</c> is its own declaration and not the root box's), else the painting <paramref name="box"/>'s own
        /// color, else black. The color is only final at paint time, which is why the parser records those stops instead of resolving them.
        /// </summary>
        private static (PaintColor? PaintColor, TPosition Position, bool IsHint)[] ResolveCurrentColorStops<TPosition>(
            (PaintColor? PaintColor, TPosition Position, bool IsHint)[] stops, IReadOnlyList<int>? currentColorStops,
            IReadOnlyDictionary<int, Func<PaintColor, PaintColor>>? nestedCurrentColorStops, CssBox? box, PaintColor? currentColor)
        {
            if (currentColorStops is null) return stops;

            var color = currentColor ?? box?.ActualColor ?? PaintColor.Black;
            var resolved = stops.ToArray();

            foreach (var index in currentColorStops)
            {
                var stopColor = nestedCurrentColorStops is not null && nestedCurrentColorStops.TryGetValue(index, out var resolve) ? resolve(color) : color;
                resolved[index] = (stopColor, resolved[index].Position, resolved[index].IsHint);
            }

            return resolved;
        }

        private static (PaintPoint p1, PaintPoint p2) ComputeGradientLine(Rect rect, double angleRad)
        {
            double dx = Math.Sin(angleRad);
            double dy = -Math.Cos(angleRad);
            double cx = rect.X + rect.Width / 2;
            double cy = rect.Y + rect.Height / 2;
            double halfLen = Math.Abs(dx) * rect.Width / 2 + Math.Abs(dy) * rect.Height / 2;
            var p1 = new PaintPoint(cx - dx * halfLen, cy - dy * halfLen);
            var p2 = new PaintPoint(cx + dx * halfLen, cy + dy * halfLen);
            return (p1, p2);
        }

        private static double? ConvertLength(Length? length, double gradientLength, CssBox box, double pixelsPerPoint, double? emSizePt)
        {
            if (!length.HasValue) return null;
            var len = length.Value;
            if (len.Type == Length.Unit.Percent)
                return len.Value / 100.0;
            return gradientLength > 0 ? ResolveGradientLength(len, box, pixelsPerPoint, emSizePt) / gradientLength : 0.0;
        }

        /// <summary>
        /// Resolves a non-percentage gradient <see cref="Length"/> - an explicit radial-gradient radius, or
        /// a linear/radial gradient stop/hint position - to the same <c>PixelsPerPoint</c>-inflated internal
        /// coordinate space <c>gradientLength</c>/<c>originRect</c> already live in (issue #814/#821's
        /// convention: an absolute length needs one catch-up multiply by <c>pixelsPerPoint</c> to match a
        /// box's internal, DPI-scaled geometry).
        /// <para>
        /// Viewport/container-query-relative units resolve correctly via
        /// <see cref="CssValueParser.ParseLength(Length,double,StyleCarrier)"/> as-is: their basis
        /// (<see cref="StyleCarrier.GetViewportUnitBasis"/>/<see cref="CssBox.GetContainerRelativeUnitBasis"/>)
        /// already reports real box geometry (<c>ClientRight</c>/<c>PageSize</c>, etc.) in that same
        /// inflated space, confirmed by rendering an explicit <c>10vw</c> radius at two different
        /// <c>PixelsPerInch</c> values and observing an identical resolved radius either way.
        /// </para>
        /// <para>
        /// Font-relative units (<c>em</c>/<c>rem</c>/<c>ex</c>/<c>ch</c>) cannot route through that same
        /// <see cref="CssValueParser.ParseLength(Length,double,StyleCarrier)"/> overload, though: unlike viewport/
        /// container units, <see cref="StyleCarrier.GetEmHeight"/>/<see cref="StyleCarrier.GetRemHeight"/> live in the
        /// adapter's device-scaled *font-measurement* space - <c>trueFontSizePt / pixelsPerPoint</c>, the
        /// OPPOSITE direction from the inflated space this method targets (see <c>CssBox.NoEms</c>'s own
        /// doc comment, and <c>PixelsPerPointEmResolutionIntegrationTests</c>, issue #631). Confirmed
        /// empirically: a plain <c>ParseLength(Length,...)</c> resolution of a <c>2rem</c> explicit radius
        /// differs by a full <c>pixelsPerPoint²</c> factor between 72 and 96 <c>PixelsPerInch</c>, instead
        /// of matching - so the device-scaling is undone here (an extra <c>* pixelsPerPoint</c>, mirroring
        /// <c>NoEms</c>) before the usual catch-up multiply, landing on <c>* pixelsPerPoint²</c> overall
        /// rather than <c>ParseLength</c>'s implicit <c>* 1</c>. (The wider bug this exposed - every other
        /// <c>ParseLength(Length,double,CssBox)</c>/<c>ParseLength(string,double,CssBox)</c> caller
        /// resolving em/rem/ex/ch box geometry, e.g. <c>padding</c>/<c>width</c>/<c>border-radius</c>, was
        /// equally wrong under a non-default <c>PixelsPerInch</c> - has since been fixed at the source,
        /// issue #826, so this call site's own independent workaround is now merely redundant with
        /// (rather than compensating for a gap in) the shared helper, and is kept as-is here to avoid an
        /// unrelated refactor.)
        /// </para>
        /// </summary>
        /// <param name="len">The gradient stop/hint position or explicit radius to resolve.</param>
        /// <param name="box">The painting box - supplies <see cref="StyleCarrier.GetEmHeight"/>/
        /// <see cref="StyleCarrier.GetRemHeight"/> when <paramref name="emSizePt"/> is not supplied, and is the
        /// context for viewport/container-relative units and any other length family.</param>
        /// <param name="pixelsPerPoint">The ambient catch-up multiplier described above.</param>
        /// <param name="emSizePt">Overrides <paramref name="box"/>'s own <see cref="StyleCarrier.GetEmHeight"/>
        /// as the <c>em</c>/<c>ex</c>/<c>ch</c> basis, as an already-resolved true-CSS-point font size -
        /// see <see cref="Paint"/>'s <c>gradientEmSizePt</c> parameter (issue #827). <c>null</c> keeps
        /// using <paramref name="box"/>'s own em-height (device-scaled, so still needs the same
        /// <c>* pixelsPerPoint</c> undo below); a supplied value is already in true points and skips it.
        /// <c>rem</c> is unaffected either way.</param>
        private static double ResolveGradientLength(Length len, CssBox box, double pixelsPerPoint, double? emSizePt = null)
        {
            switch (len.Type)
            {
                case Length.Unit.Em:
                case Length.Unit.Ex:
                case Length.Unit.Ch:
                case Length.Unit.Cap:
                case Length.Unit.Ic:
                case Length.Unit.Lh:
                    // Defers the actual em/ex/ch/cap/ic/lh formula to Length.ToPixels (the single source of
                    // truth every other length consumer uses) rather than re-deriving it here - only the
                    // device-scaling correction below is specific to this call site. The measured units read
                    // the painting box's own font even when emSizePt overrides the em basis (a margin box):
                    // the ratio is a property of the font, the override only rescales it.
                    var emBasisPt = emSizePt ?? box.GetEmHeight();
                    return len.ToPixels(emBasisPt, 0, 0.0, fonts: box.DerivedStyle) * pixelsPerPoint;
                case Length.Unit.Rem:
                case Length.Unit.Rex:
                case Length.Unit.Rch:
                case Length.Unit.Rcap:
                case Length.Unit.Ric:
                case Length.Unit.Rlh:
                    return len.ToPixels(0, box.GetRemHeight(), 0.0, fonts: box.DerivedStyle) * pixelsPerPoint;
                default:
                    return len.IsAbsolute
                        ? len.ToPixel() * pixelsPerPoint
                        : CssValueParser.ParseLength(len, 0.0, box);
            }
        }

        private static PaintColor LerpColor(PaintColor a, PaintColor b, double t) =>
            ColorSpaceConverter.LerpPremultiplied(a, b, t);

        private static (PaintColor PaintColor, double Position)[] ApplyColorSpaceInterpolation(
            (PaintColor PaintColor, double Position)[] stops,
            GradientColorSpace colorSpace,
            HueInterpolationMethod hueMethod)
        {
            if (stops.Length < 2)
                return stops;

            const int kSamples = 15;
            var result = new List<(PaintColor, double)>(stops.Length * (kSamples + 1))
            {
                stops[0]
            };
            for (int i = 1; i < stops.Length; i++)
            {
                var (c1, p1) = stops[i - 1];
                var (c2, p2) = stops[i];
                // sRGB is the backend's own straight lerp, which is only right while the alpha is constant: a segment
                // whose alpha changes (and which is not a hard stop) is sampled so each sample is premultiplied (CSS Color 4 §12.3).
                if (colorSpace == GradientColorSpace.Srgb && (c1.A == c2.A || p2 <= p1))
                {
                    result.Add(stops[i]);
                    continue;
                }

                for (int k = 1; k <= kSamples; k++)
                {
                    double t = (double)k / (kSamples + 1);
                    result.Add((ColorSpaceConverter.Interpolate(c1, c2, t, colorSpace, hueMethod),
                                p1 + t * (p2 - p1)));
                }
                result.Add(stops[i]);
            }
            return [.. result];
        }

        private static (PaintColor[] Colors, double[] AnglesRad) ApplyConicColorSpaceInterpolation(
            List<PaintColor> colors,
            List<double> angles,
            GradientColorSpace colorSpace,
            HueInterpolationMethod hueMethod)
        {
            if (colors.Count < 2)
                return (colors.ToArray(), angles.ToArray());

            const int kSamples = 15;
            var outC = new List<PaintColor>(colors.Count * (kSamples + 1));
            var outA = new List<double>(angles.Count * (kSamples + 1));
            outC.Add(colors[0]); outA.Add(angles[0]);
            for (int i = 1; i < colors.Count; i++)
            {
                if (colorSpace == GradientColorSpace.Srgb && (colors[i - 1].A == colors[i].A || angles[i] <= angles[i - 1]))
                {
                    outC.Add(colors[i]); outA.Add(angles[i]);
                    continue;
                }

                for (int k = 1; k <= kSamples; k++)
                {
                    double t = (double)k / (kSamples + 1);
                    outC.Add(ColorSpaceConverter.Interpolate(colors[i - 1], colors[i], t, colorSpace, hueMethod));
                    outA.Add(angles[i - 1] + t * (angles[i] - angles[i - 1]));
                }
                outC.Add(colors[i]); outA.Add(angles[i]);
            }
            return (outC.ToArray(), outA.ToArray());
        }

        /// <summary>
        /// CSS Images 3 §3.4.3 step 2: a color stop positioned before an earlier stop takes that earlier stop's
        /// position, so positions never decrease. Without it a hard-stop pair written as <c>#ddd 0% 25%, #fff 0% 50%</c>
        /// (the standard checkerboard idiom - the second stop's 0% is below the first's 25%) hands the shading
        /// function decreasing <c>/Bounds</c>, which strict readers reject and lenient ones smear. Only stops with a
        /// position are clamped; an unpositioned interior stop is spaced afterwards, between its already-ordered
        /// neighbours. An unpositioned last stop defaults to <paramref name="lastDefault"/> but is raised the same way.
        /// </summary>
        internal static void ClampStopPositionsToRunningMaximum(double?[] positions, double lastDefault)
        {
            int n = positions.Length;
            if (n < 2) return;

            double max = positions[0] ?? 0.0;
            for (int i = 1; i < n; i++)
            {
                if (positions[i] is not { } position) continue;

                max = Math.Max(position, max);
                positions[i] = max;
            }

            if (positions[n - 1] is null && max > lastDefault)
                positions[n - 1] = max;
        }

        internal static (PaintColor[] Colors, double[] AnglesRad) NormalizeConicStops(ParsedConicGradient g)
        {
            const double TwoPi = 2.0 * Math.PI;
            var rawStops = g.Stops.Where(s => !s.IsHint).ToArray();
            int n = rawStops.Length;

            var rawPos = rawStops.Select(s => s.PositionRad).ToArray();
            ClampStopPositionsToRunningMaximum(rawPos, TwoPi);

            var pos = new double[n];
            pos[0]     = rawPos[0] ?? 0.0;
            pos[n - 1] = rawPos[n - 1] ?? TwoPi;

            int runStart = -1;
            for (int i = 1; i < n - 1; i++)
            {
                if (rawPos[i].HasValue)
                {
                    pos[i] = rawPos[i]!.Value;
                    if (runStart >= 0)
                    {
                        double pA = pos[runStart - 1], pB = pos[i];
                        int count = i - runStart + 1;
                        for (int j = runStart; j < i; j++)
                            pos[j] = pA + (pB - pA) * (j - runStart + 1) / count;
                        runStart = -1;
                    }
                }
                else
                {
                    if (runStart < 0) runStart = i;
                }
            }
            if (runStart >= 0)
            {
                double pA = pos[runStart - 1], pB = pos[n - 1];
                int count = n - 1 - runStart + 1;
                for (int j = runStart; j < n - 1; j++)
                    pos[j] = pA + (pB - pA) * (j - runStart + 1) / count;
            }

            var colors  = new List<PaintColor>();
            var angles  = new List<double>();
            int colorIdx = 0;

            for (int i = 0; i < g.Stops.Length; i++)
            {
                if (!g.Stops[i].IsHint)
                {
                    colors.Add(rawStops[colorIdx].PaintColor!.Value);
                    angles.Add(g.FromAngleRad + pos[colorIdx]);
                    colorIdx++;
                }
                else
                {
                    if (colorIdx == 0 || colorIdx >= n) continue;
                    var s1Color = rawStops[colorIdx - 1].PaintColor!.Value;
                    var s2Color = rawStops[colorIdx].PaintColor!.Value;
                    double p1 = pos[colorIdx - 1], p2 = pos[colorIdx];
                    double range = p2 - p1;
                    double hintPos = g.Stops[i].PositionRad ?? (p1 + range * 0.5);
                    double h = range > 1e-9
                        ? Math.Clamp((hintPos - p1) / range, 1e-9, 1.0 - 1e-9)
                        : 0.5;
                    double logHalf = Math.Log(0.5), logH = Math.Log(h);
                    const int kSteps = 7;
                    for (int k = 1; k <= kSteps; k++)
                    {
                        double t = (double)k / (kSteps + 1);
                        double curved = Math.Pow(t, logHalf / logH);
                        colors.Add(LerpColor(s1Color, s2Color, curved));
                        angles.Add(g.FromAngleRad + p1 + t * range);
                    }
                }
            }

            if (g.ColorSpace != GradientColorSpace.Srgb)
            {
                var (csColors, csAngles) = ApplyConicColorSpaceInterpolation(colors, angles, g.ColorSpace, g.HueMethod);
                colors = [with(csColors)];
                angles = [with(csAngles)];
            }

            if (g.IsRepeating && n >= 2)
            {
                double tileStart = g.FromAngleRad + pos[0];
                double tileEnd   = g.FromAngleRad + pos[n - 1];
                double tileLen   = tileEnd - tileStart;
                if (tileLen > 1e-6 && tileLen < TwoPi - 1e-6)
                {
                    var allC = new List<PaintColor>();
                    var allA = new List<double>();
                    int kMin = (int)Math.Floor((g.FromAngleRad - tileEnd) / tileLen);
                    int kMax = (int)Math.Ceiling((g.FromAngleRad + TwoPi - tileStart) / tileLen);
                    const double eps = 0.0001;
                    for (int k = kMin; k <= kMax; k++)
                    {
                        double kOffset = k * tileLen;
                        for (int i = 0; i < colors.Count; i++)
                        {
                            double raw = angles[i] + kOffset;
                            bool isLast = i == colors.Count - 1;
                            double adj = isLast && k < kMax ? raw - eps : raw;
                            double lo = g.FromAngleRad, hi = g.FromAngleRad + TwoPi;
                            if (adj >= lo - eps && adj <= hi + eps)
                            {
                                allC.Add(colors[i]);
                                allA.Add(Math.Clamp(adj, lo, hi));
                            }
                        }
                    }
                    if (allC.Count >= 2)
                    {
                        colors = allC;
                        angles = allA;
                    }
                }
            }

            return (colors.ToArray(), angles.ToArray());
        }

        internal static (PaintColor PaintColor, double Position)[] ExpandRepeatingStops((PaintColor PaintColor, double Position)[] stops)
        {
            if (stops.Length < 2) return stops;
            double tileStart = stops[0].Position;
            double tileEnd   = stops[^1].Position;
            double tileLen   = tileEnd - tileStart;
            if (tileLen < 1e-6 || (tileStart <= 0.0 && tileEnd >= 1.0)) return stops;
            const double eps = 0.0001;
            var result = new List<(PaintColor PaintColor, double Position)>();
            int kMin = (int)Math.Floor(-tileEnd / tileLen);
            int kMax = (int)Math.Ceiling((1.0 - tileStart) / tileLen);
            for (int k = kMin; k <= kMax; k++)
            {
                double kOffset = k * tileLen;
                for (int i = 0; i < stops.Length; i++)
                {
                    double rawPos = stops[i].Position + kOffset;
                    bool isLastStop = i == stops.Length - 1;
                    double adjPos = isLastStop && k < kMax ? rawPos - eps : rawPos;
                    if (adjPos >= -eps && adjPos <= 1.0 + eps)
                        result.Add((stops[i].PaintColor, Math.Clamp(adjPos, 0.0, 1.0)));
                }
            }
            // A stable sort: two stops at one position are a hard stop, and CSS Images 3 §3.4.2 draws it
            // from the one specified first to the one specified last. List.Sort is unstable once the list
            // is longer than 16, and swapped a pair in some tiles, which drew them as ramps (issue #2568).
            result = [.. result.OrderBy(s => s.Position)];
            if (result.Count == 0) return stops;
            if (result[0].Position > eps)
                result.Insert(0, (SampleRepeatingColor(stops, tileStart, tileLen, 0.0), 0.0));
            if (result[^1].Position < 1.0 - eps)
                result.Add((SampleRepeatingColor(stops, tileStart, tileLen, 1.0), 1.0));
            return [.. result];
        }

        private static PaintColor SampleRepeatingColor((PaintColor PaintColor, double Position)[] stops, double tileStart, double tileLen, double pos)
        {
            double relPos = (pos - tileStart) % tileLen;
            if (relPos < 0) relPos += tileLen;
            double absWithinTile = tileStart + relPos;
            for (int i = 0; i < stops.Length - 1; i++)
            {
                if (absWithinTile >= stops[i].Position && absWithinTile <= stops[i + 1].Position)
                {
                    double range = stops[i + 1].Position - stops[i].Position;
                    double t = range > 1e-12 ? (absWithinTile - stops[i].Position) / range : 0.0;
                    return LerpColor(stops[i].PaintColor, stops[i + 1].PaintColor, t);
                }
            }
            return absWithinTile <= stops[0].Position ? stops[0].PaintColor : stops[^1].PaintColor;
        }

        private static (PaintColor PaintColor, double Position)[] NormalizeGradientStops(
            (PaintColor? PaintColor, Length? Position, bool IsHint)[] stops,
            double gradientLength,
            CssBox box,
            double pixelsPerPoint,
            double? emSizePt = null,
            GradientColorSpace colorSpace = GradientColorSpace.Srgb,
            HueInterpolationMethod hueMethod = HueInterpolationMethod.Shorter)
        {
            var colorStops = stops.Where(s => !s.IsHint).ToArray();
            int n = colorStops.Length;
            if (n == 0) return [];

            var rawPos = new double?[n];
            for (int i = 0; i < n; i++)
                rawPos[i] = ConvertLength(colorStops[i].Position, gradientLength, box, pixelsPerPoint, emSizePt);

            ClampStopPositionsToRunningMaximum(rawPos, 1.0);

            var resolved = new (PaintColor PaintColor, double Position)[n];
            double first = rawPos[0] ?? 0.0;
            double last  = rawPos[n - 1] ?? 1.0;
            resolved[0]     = (colorStops[0].PaintColor!.Value, first);
            resolved[n - 1] = (colorStops[n - 1].PaintColor!.Value, last);

            int runStart = -1;
            for (int i = 1; i < n - 1; i++)
            {
                if (rawPos[i].HasValue)
                {
                    resolved[i] = (colorStops[i].PaintColor!.Value, rawPos[i]!.Value);
                    if (runStart >= 0)
                    {
                        double posA = resolved[runStart - 1].Position;
                        double posB = resolved[i].Position;
                        int count = i - runStart + 1;
                        for (int j = runStart; j < i; j++)
                        {
                            double t = (double)(j - runStart + 1) / count;
                            resolved[j] = (colorStops[j].PaintColor!.Value, posA + t * (posB - posA));
                        }
                        runStart = -1;
                    }
                }
                else
                {
                    if (runStart < 0) runStart = i;
                    resolved[i] = (colorStops[i].PaintColor!.Value, 0);
                }
            }
            if (runStart >= 0)
            {
                double posA = resolved[runStart - 1].Position;
                double posB = resolved[n - 1].Position;
                int count = n - 1 - runStart + 1;
                for (int j = runStart; j < n - 1; j++)
                {
                    double t = (double)(j - runStart + 1) / count;
                    resolved[j] = (colorStops[j].PaintColor!.Value, posA + t * (posB - posA));
                }
            }

            if (!stops.Any(s => s.IsHint))
                return ApplyColorSpaceInterpolation(resolved, colorSpace, hueMethod);

            var result = new List<(PaintColor PaintColor, double Position)>();
            int colorIdx = 0;
            for (int i = 0; i < stops.Length; i++)
            {
                if (!stops[i].IsHint)
                {
                    result.Add(resolved[colorIdx++]);
                }
                else
                {
                    if (colorIdx == 0 || colorIdx >= n) continue;
                    var s1 = resolved[colorIdx - 1];
                    var s2 = resolved[colorIdx];
                    double range = s2.Position - s1.Position;
                    double hintPos = ConvertLength(stops[i].Position, gradientLength, box, pixelsPerPoint, emSizePt) ?? (s1.Position + range * 0.5);
                    double h = range > 1e-9
                        ? Math.Clamp((hintPos - s1.Position) / range, 1e-9, 1.0 - 1e-9)
                        : 0.5;
                    const int kSteps = 7;
                    double logHalf = Math.Log(0.5);
                    double logH    = Math.Log(h);
                    for (int k = 1; k <= kSteps; k++)
                    {
                        double t       = (double)k / (kSteps + 1);
                        double curved  = Math.Pow(t, logHalf / logH);
                        result.Add((LerpColor(s1.PaintColor, s2.PaintColor, curved), s1.Position + t * range));
                    }
                }
            }
            return ApplyColorSpaceInterpolation([.. result], colorSpace, hueMethod);
        }
    }
}
