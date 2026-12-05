using System.Linq;
using PeachBrackets.Text;
using System;
using System.Collections.Generic;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Fragments;
using PeachBrackets.Updates;
using PeachDrawing.Core;

namespace PeachBrackets;

public sealed partial class HtmlDocument
{
    /// <summary>
    /// Raised when a scroll container of a document shown on a screen is scrolled by <see cref="SetScrollPosition"/>, <see cref="ScrollBy"/> or
    /// <see cref="ScrollIntoView"/>: the element, and where its content is now (CSSOM View's <c>scrollLeft</c> and <c>scrollTop</c>).
    /// </summary>
    public event EventHandler<ScrollPositionChangedEventArgs>? ScrollPositionChanged;

    /// <summary>
    /// Whether <paramref name="element"/> is a scroll container: on a document shown on a screen, a box whose <c>overflow</c> is <c>auto</c>, <c>scroll</c> or <c>hidden</c>
    /// (CSS Overflow 3 §2). Its content is clipped to its padding box and moves as it is scrolled. A paged document has no scroll containers, and the root
    /// and the body, whose overflow belongs to the viewport, are not one either (the host scrolls the surface itself).
    /// </summary>
    /// <param name="element">the element to ask about</param>
    public bool IsScrollContainer(DocumentElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        ThrowIfDisposed();
        if (ChildFor(element) is { } frameDocument)
            return frameDocument.IsScrollContainer(element);
        if (FrameScrollMetrics(element) is not null)
            return true;
        return _container.View.IsScrollContainer(_container, element.Box);
    }

    /// <summary>Where a scroll container is scrolled to and how far it can go, or null when <paramref name="element"/> is not a scroll container (see <see cref="IsScrollContainer"/>).</summary>
    /// <param name="element">the scroll container</param>
    public ScrollMetrics? GetScrollMetrics(DocumentElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        ThrowIfDisposed();

        if (ChildFor(element) is { } frameDocument)
            return frameDocument.GetScrollMetrics(element);
        if (FrameScrollMetrics(element) is { } frameMetrics)
            return frameMetrics;

        if (_container.View.ScrollStateOf(_container, element.Box) is not { } state)
            return null;

        var ppp = _unitsPerPoint;
        return new ScrollMetrics(state.X / ppp, state.Y / ppp, state.MaxX / ppp, state.MaxY / ppp,
            new Rect(state.Port.X / ppp, state.Port.Y / ppp, state.Port.Width / ppp, state.Port.Height / ppp), state.ContentWidth / ppp, state.ContentHeight / ppp, state.MinX / ppp, state.MinY / ppp);
    }

    /// <summary>
    /// Scrolls a scroll container to (<paramref name="x"/>, <paramref name="y"/>) points from the start of its content, kept within what it can scroll (CSSOM View
    /// <c>scrollTo</c>). Nothing is relaid out: the regions returned are the scrollport to paint again.
    /// </summary>
    /// <param name="element">the scroll container</param>
    /// <param name="x">how far to scroll to the left; <see cref="double.NaN"/> leaves that axis where it is</param>
    /// <param name="y">how far to scroll up; <see cref="double.NaN"/> leaves that axis where it is</param>
    /// <returns>the regions that look different, which is none when the element is not a scroll container or was already there</returns>
    /// <param name="behavior">how it gets there: by default as the container's <c>scroll-behavior</c> says (<c>smooth</c> glides, and the result is empty until the glide is stepped by
    /// <see cref="AdvanceAnimations(TimeSpan)"/>), and settled on a snap position when the container has <c>scroll-snap-type</c></param>
    public IReadOnlyList<DirtyRegion> SetScrollPosition(DocumentElement element, double x, double y, ScrollBehavior behavior = ScrollBehavior.Auto)
    {
        ArgumentNullException.ThrowIfNull(element);
        ThrowIfDisposed();

        if (ChildFor(element) is { } frameDocument)
            return FromRegions(frameDocument, frameDocument.SetScrollPosition(element, x, y, behavior));
        if (FrameScrollerOf(element) is not null)
            return ScrollFrameTo(element, y);

        var ppp = _unitsPerPoint;
        if (_container.View.Navigate(_container, element.Box, double.IsNaN(x) ? double.NaN : x * ppp, double.IsNaN(y) ? double.NaN : y * ppp, snap: true, (int)behavior) is not { } port)
            return [];

        return AfterScroll(element, port);
    }

    /// <summary>
    /// Settles a scroll container that has stopped moving on the nearest snap position (CSS Scroll Snap 1 §6): what a host calls when a dragged thumb is let go or a finger is lifted,
    /// which move the content without snapping while they are held. Nothing moves when the container does not snap.
    /// </summary>
    /// <param name="element">the scroll container</param>
    /// <param name="behavior">how it gets there; by default as the container's <c>scroll-behavior</c> says</param>
    public IReadOnlyList<DirtyRegion> SettleScroll(DocumentElement element, ScrollBehavior behavior = ScrollBehavior.Auto)
    {
        ArgumentNullException.ThrowIfNull(element);
        ThrowIfDisposed();
        if (ChildFor(element) is { } frameDocument)
            return FromRegions(frameDocument, frameDocument.SettleScroll(element, behavior));
        return _container.View.Settle(_container, element.Box, (int)behavior) is { } port ? AfterScroll(element, port) : [];
    }

    /// <summary>
    /// Scrolls a container by a distance in points as a finger or a dragged thumb moves it: at once and without snapping, which wait for <see cref="SettleScroll"/> when it is let go.
    /// </summary>
    public IReadOnlyList<DirtyRegion> DragScrollBy(DocumentElement element, double dx, double dy)
    {
        ArgumentNullException.ThrowIfNull(element);
        ThrowIfDisposed();
        if (ChildFor(element) is { } frameDocument)
            return FromRegions(frameDocument, frameDocument.DragScrollBy(element, dx, dy));
        if (FrameScrollMetrics(element) is { } frameMetrics)
            return ScrollFrameTo(element, frameMetrics.Y + dy);
        var offset = _container.View.ScrollOffsetOf(element.Box);
        var ppp = _unitsPerPoint;
        return ScrollExactly(element, (offset.X / ppp) + dx, (offset.Y / ppp) + dy);
    }

    /// <summary>The place and size of an element, in CSS pixels, or null.</summary>
    internal (double X, double Y, double Width, double Height)? ProbeBounds(PeachBrackets.Dom.Element element)
    {
        _ = Pages;
        if (BoxOfElement(element) is not { } box)
            return null;

        box = PeachBrackets.Html.Utils.DomUtils.ResolveGeometryBox(box);

        // What an mspace holds makes no box: it is the space it names, and nothing in it is laid out.
        for (var holder = box.ParentBox; holder is not null; holder = holder.ParentBox)
        {
            if (holder.IsWithinForeignContent && holder.HtmlTag is { Name: "mspace" })
                return (0, 0, 0, 0);
        }

        var rect = PeachBrackets.Html.Dom.CssBoxMath.TryGetElementRectInFormula(box, out var inFormula)
            ? inFormula
            : PeachBrackets.Html.Utils.CommonUtils.GetFirstValueOrDefault(box.Rectangles, box.Bounds);
        if (box.IsAbsolutelyPositioned && PeachBrackets.Html.Dom.CssBoxMath.IsInFormula(box))
            rect = PeachBrackets.Html.Dom.CssBoxMath.PlaceOutOfFlow(box, rect);
        else if (PeachBrackets.Html.Dom.CssBoxMath.TryGetHtmlContentOffset(box, out var htmlX, out var htmlY))
            rect = new Rect(rect.X + htmlX, rect.Y + htmlY, rect.Width, rect.Height);
        var points = PeachBrackets.Utilities.Utils.ToPoints(rect, _unitsPerPoint);
        const double pointsPerPixel = 0.75;
        // A browser keeps layout in 1/64 of a pixel, so two measurements of the same distance come out equal; floating point arithmetic along different routes does not.
        static double Snap(double value) => Math.Round(value * 64) / 64;
        // The edges are snapped, not the sizes: a box's far edge is then the same number whether it is read as x + width or as the edge another box shares with it.
        var left = Snap(points.X / pointsPerPixel);
        var top = Snap(points.Y / pointsPerPixel);
        return (left, top, Snap((points.X + points.Width) / pointsPerPixel) - left, Snap((points.Y + points.Height) / pointsPerPixel) - top);
    }

    /// <summary>
    /// The box of an element as a whole (the union of what it takes on each line, when it breaks) in CSS pixels from the top left of the page, and the same with the element's
    /// own CSS transform applied (its bounding box).
    /// </summary>
    internal ((double X, double Y, double Width, double Height) Box, (double X, double Y, double Width, double Height) Transformed)? ProbeBoxes(PeachBrackets.Dom.Element element)
    {
        _ = Pages;
        if (BoxOfElement(element) is not { } found)
            return null;

        var box = PeachBrackets.Html.Utils.DomUtils.ResolveGeometryBox(found);
        Rect rect = box.Bounds;
        if (box.Rectangles.Count > 0)
        {
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            foreach (var part in box.Rectangles.Values)
            {
                left = Math.Min(left, part.Left);
                top = Math.Min(top, part.Top);
                right = Math.Max(right, part.Right);
                bottom = Math.Max(bottom, part.Bottom);
            }

            rect = new Rect(left, top, right - left, bottom - top);
        }

        if (PeachBrackets.Html.Dom.CssBoxMath.TryGetHtmlContentOffset(box, out var htmlX, out var htmlY))
            rect = new Rect(rect.X + htmlX, rect.Y + htmlY, rect.Width, rect.Height);

        var moved = rect;
        if (box.HasTransform)
        {
            var matrix = PeachDrawing.Core.Matrix3x2Extensions.RebaseOrigin(box.ActualTransformMatrix, rect.X, rect.Y);
            var corners = new[] { (rect.Left, rect.Top), (rect.Right, rect.Top), (rect.Right, rect.Bottom), (rect.Left, rect.Bottom) }
                .Select(c => System.Numerics.Vector2.Transform(new System.Numerics.Vector2((float)c.Item1, (float)c.Item2), matrix)).ToArray();
            var minX = corners.Min(c => c.X);
            var minY = corners.Min(c => c.Y);
            moved = new Rect(minX, minY, corners.Max(c => c.X) - minX, corners.Max(c => c.Y) - minY);
        }

        const double pointsPerPixel = 0.75;
        (double X, double Y, double Width, double Height) InPixels(Rect r)
        {
            var points = PeachBrackets.Utilities.Utils.ToPoints(r, _unitsPerPoint);
            return (points.X / pointsPerPixel, points.Y / pointsPerPixel, points.Width / pointsPerPixel, points.Height / pointsPerPixel);
        }

        return (InPixels(rect), InPixels(moved));
    }

    /// <summary>
    /// Draws an element, as it is laid out here, onto a new surface of its own size (one device pixel to a CSS pixel) and gives
    /// the picture. What overlaps the element on the page is drawn with it. Null when there is no such element or it has no area to draw.
    /// </summary>
    internal async System.Threading.Tasks.ValueTask<(PeachDrawing.Core.Image Image, double Width, double Height)?> ProbeRenderAsync(PeachBrackets.Dom.Element element, Func<int, int, PeachDrawing.Core.OffscreenSurface?> makeSurface, IReadOnlyDictionary<PeachBrackets.Dom.Element, PeachBrackets.ScriptHosting.ScriptCanvasPainting>? canvasPaintings = null, Func<PeachBrackets.Dom.Element, TimeSpan?>? mediaPositionOf = null)
    {
        // What the picture shows that is not the document's own (a video's frame) is held until the picture is made, which a canvas that draws late needs.
        var shown = new List<IDisposable>();
        try
        {
            return await ProbeRenderCoreAsync(element, makeSurface, canvasPaintings, mediaPositionOf, shown);
        }
        finally
        {
        }
    }

    private async System.Threading.Tasks.ValueTask<(PeachDrawing.Core.Image Image, double Width, double Height)?> ProbeRenderCoreAsync(PeachBrackets.Dom.Element element, Func<int, int, PeachDrawing.Core.OffscreenSurface?> makeSurface, IReadOnlyDictionary<PeachBrackets.Dom.Element, PeachBrackets.ScriptHosting.ScriptCanvasPainting>? canvasPaintings, Func<PeachBrackets.Dom.Element, TimeSpan?>? mediaPositionOf, List<IDisposable> shown)
    {
        _ = Pages;
        if (BoxOfElement(element) is not { } found)
            return null;

        var box = PeachBrackets.Html.Utils.DomUtils.ResolveGeometryBox(found);

        // A frame of the document's own origin is shown as its page; what that sets on the frame is the picture's, and the frame has its own again afterwards.
        var framePictures = new List<(CssBoxFrame Frame, PeachDrawing.Core.Image? Image)>();
        if (_container.Root is { } documentRoot)
            await RenderSameOriginFramesAsync(documentRoot, found, makeSurface, framePictures);

        var rect = PeachBrackets.Html.Utils.CommonUtils.GetFirstValueOrDefault(box.Rectangles, box.Bounds);
        var layoutPerPixel = _unitsPerPoint * 0.75;
        var (width, height) = (rect.Width / layoutPerPixel, rect.Height / layoutPerPixel);
        if (!(width > 0) || !(height > 0) || width > 16384 || height > 16384)
            return null;

        var (pixelsWide, pixelsHigh) = ((int)Math.Ceiling(width - 1e-6), (int)Math.Ceiling(height - 1e-6));

        // A raster region nested in a surface is cut to that surface's own grid and takes no account of a transform pushed on it, so an element that is not at the page's corner is painted
        // where it is, on a surface that reaches from the corner to it, and its part is cut out afterwards.
        var (cornerX, cornerY) = (rect.X / layoutPerPixel, rect.Y / layoutPerPixel);
        var wholeWidth = (int)Math.Ceiling(cornerX + width + 1);
        var wholeHeight = (int)Math.Ceiling(cornerY + height + 1);
        var cut = (cornerX >= 1 || cornerY >= 1) && wholeWidth <= 8192 && wholeHeight <= 8192;
        using var surface = makeSurface(Math.Max(1, cut ? wholeWidth : pixelsWide), Math.Max(1, cut ? wholeHeight : pixelsHigh));
        if (surface is null)
            return null;

        // The videos in it show where the live elements are, from sessions that last as long as the picture.
        if (mediaPositionOf is not null && _container.MediaProvider is not null)
            await ShowVideoPicturesAsync(found, mediaPositionOf, shown);

        _container.ProbeRenderRoot = found;
        var previousCulling = PeachBrackets.Html.Paint.FragmentPainter.UnboundedCulling.Value;
        PeachBrackets.Html.Paint.FragmentPainter.UnboundedCulling.Value = true;

        // What is above the element is not in its picture: it keeps no background, border or shadow of its own while the picture is drawn.
        var suppressed = new List<(CssBox Box, bool Background, bool Border)>();
        for (var above = found.ParentBox; above is not null; above = above.ParentBox)
        {
            suppressed.Add((above, above.SuppressOwnBackgroundPaint, above.SuppressOwnBorderPaint));
            above.SuppressOwnBackgroundPaint = true;
            above.SuppressOwnBorderPaint = true;
        }
        var keptPaintings = new Dictionary<PeachBrackets.Dom.Element, PeachBrackets.ScriptHosting.ScriptCanvasPainting>(_container.CanvasPaintings);
        _container.CanvasPaintings.Clear();
        if (canvasPaintings is not null)
        {
            foreach (var (key, painting) in canvasPaintings)
                _container.CanvasPaintings[key] = painting;
        }

        // What the script could not read is not in a picture drawn for it: an image of another origin is left out while it is painted.
        var previousHide = PeachBrackets.Html.Paint.CrossOriginPaint.Hide.Value;
        PeachBrackets.Html.Paint.CrossOriginPaint.Hide.Value = true;

        // The page's layout units become pixels, and (when it is not cut out afterwards) the element's corner the picture's.
        var canvas = surface.Canvas;
        var toPixels = System.Numerics.Matrix3x2.CreateScale((float)(1 / layoutPerPixel));
        canvas.PushTransform(cut ? toPixels : System.Numerics.Matrix3x2.CreateTranslation((float)-rect.X, (float)-rect.Y) * toPixels);
        try
        {
            var region = new Rect(rect.X / _unitsPerPoint, rect.Y / _unitsPerPoint, rect.Width / _unitsPerPoint, rect.Height / _unitsPerPoint);
            await PaintPageRegionAsync(0, canvas, region);
        }
        finally
        {
            canvas.PopTransform();
            PeachBrackets.Html.Paint.FragmentPainter.UnboundedCulling.Value = previousCulling;
            PeachBrackets.Html.Paint.CrossOriginPaint.Hide.Value = previousHide;
            _container.ProbeRenderRoot = null;
            _container.CanvasPaintings.Clear();
            foreach (var (key, painting) in keptPaintings)
                _container.CanvasPaintings[key] = painting;

            foreach (var (frame, image) in framePictures)
                frame.ImageWord.Image = image;

            foreach (var hold in shown)
                hold.Dispose();

            foreach (var (above, background, border) in suppressed)
            {
                above.SuppressOwnBackgroundPaint = background;
                above.SuppressOwnBorderPaint = border;
            }
        }

        if (!cut)
            return (surface.CreateSnapshot(), width, height);

        using var whole = surface.CreateSnapshot();
        using var piece = makeSurface(Math.Max(1, pixelsWide), Math.Max(1, pixelsHigh));
        if (piece is null)
            return null;

        piece.Canvas.DrawImage(whole, new Rect(0, 0, pixelsWide, pixelsHigh), new Rect(cornerX, cornerY, pixelsWide, pixelsHigh), PeachDrawing.Core.ImageSampling.Nearest);
        return (piece.CreateSnapshot(), width, height);
    }

    // A browsing context is not embedded in a page, but a picture of an element shows an iframe that is of the document's own origin (and is not sandboxed away from it) as the frame's
    // page drawn at the frame's size: what is inside is then as readable to the script as the element it is in.
    private async System.Threading.Tasks.ValueTask RenderSameOriginFramesAsync(CssBox box, CssBox within, Func<int, int, PeachDrawing.Core.OffscreenSurface?> makeSurface, List<(CssBoxFrame Frame, PeachDrawing.Core.Image? Image)> replaced)
    {
        if (box is CssBoxFrame { HtmlTag: { } tag } frame && IsInside(frame, within)
            && tag.TryGetAttribute("src") is { Length: > 0 } src && !tag.HasAttribute("sandbox")
            && PeachBrackets.Html.Utils.CommonUtils.ResolveAgainstDocumentBase(_container, src) is { IsAbsoluteUri: true } address
            && _container.RenderContext.BaseUri is { IsAbsoluteUri: true } documentAddress
            && address.Scheme is "http" or "https" && string.Equals(address.Scheme, documentAddress.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(address.Host, documentAddress.Host, StringComparison.OrdinalIgnoreCase) && address.Port == documentAddress.Port)
        {
            try
            {
                var response = await _container.RenderContext.GetResourceStream(address);
                var sandboxed = response?.ResponseHeaders is { } headers && headers.Any(h => h.Key.Equals("Content-Security-Policy", StringComparison.OrdinalIgnoreCase) && h.Value.Any(v => v.Contains("sandbox", StringComparison.OrdinalIgnoreCase)));
                if (response?.ResourceStream is { } stream && !sandboxed)
                {
                    string html;
                    using (var reader = new System.IO.StreamReader(stream))
                        html = await reader.ReadToEndAsync();

                    var rect = frame.Bounds;
                    var (width, height) = (rect.Width / _unitsPerPoint / 0.75, rect.Height / _unitsPerPoint / 0.75);
                    if (width >= 1 && height >= 1 && _options is { } options)
                    {
                        var frameOptions = options.CloneWithoutScripts();
                        frameOptions.PageWidthPoints = width * 0.75;
                        frameOptions.ViewportHeightPoints = height * 0.75;
                        frameOptions.HideCrossOriginImages = true;
                        using var inner = await LoadAsync("<base href=\"" + System.Net.WebUtility.HtmlEncode(address.AbsoluteUri) + "\"><style>html { min-height: 100vh }</style>" + html, _container.RenderContext, frameOptions);
                        using var measuring = makeSurface(1, 1);
                        if (measuring is not null)
                        {
                            await inner.LayoutAsync(measuring.Canvas);
                            using var surface = makeSurface(Math.Max(1, (int)Math.Ceiling(width)), Math.Max(1, (int)Math.Ceiling(height)));
                            if (surface is not null)
                            {
                                surface.Canvas.PushTransform(System.Numerics.Matrix3x2.CreateScale(1f / 0.75f));
                                // The page's own background (what the body's propagates to) is part of what the frame shows, so the page is painted whole, clipped to the frame.
                                surface.Canvas.PushClip(new Rect(0, 0, width * 0.75, height * 0.75));
                                await inner.PaintPageAsync(0, surface.Canvas);
                                surface.Canvas.PopClip();
                                surface.Canvas.PopTransform();
                                replaced.Add((frame, frame.ImageWord.Image));
                                frame.ImageWord.Image = surface.CreateSnapshot();
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not PeachBrackets.Html.Utils.SynchronousOnlyViolationException)
            {
                // A frame that cannot be read is a frame that is not drawn.
            }
        }

        foreach (var child in box.Boxes)
            await RenderSameOriginFramesAsync(child, within, makeSurface, replaced);
    }

    private static async System.Threading.Tasks.ValueTask ShowVideoPicturesAsync(CssBox box, Func<PeachBrackets.Dom.Element, TimeSpan?> mediaPositionOf, List<IDisposable> shown)
    {
        if (box is CssBoxVideo { HtmlTag.Node: { } videoElement } video && mediaPositionOf(videoElement) is { } position && await video.ShowPictureAsync(position) is { } hold)
            shown.Add(hold);

        foreach (var child in box.Boxes)
            await ShowVideoPicturesAsync(child, mediaPositionOf, shown);
    }

    private static bool IsInside(CssBox box, CssBox ancestor)
    {
        for (var current = box; current is not null; current = current.ParentBox)
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }

        return false;
    }

    // The text runs that lie in an element, in the order they are in the document.
    private List<TextRun> RunsIn(PeachBrackets.Dom.Element source)
    {
        var result = new List<TextRun>();
        if (BoxOfElement(source) is not { } element)
            return result;

        foreach (var run in TextRuns)
        {
            for (var owner = run.Owner; owner is not null; owner = owner.ParentBox)
            {
                if (ReferenceEquals(owner, element))
                {
                    result.Add(run);
                    break;
                }
            }
        }

        return result;
    }

    // Where a character index of a run is along it: the offset of the boundary at or after it.
    private static double XAt(TextRun run, int index)
    {
        var boundaries = run.CharacterBoundaries;
        // The offsets are by UTF-16 index, the boundaries a list of the indices that are positions (fewer, where a surrogate pair or a cluster is).
        for (var k = 0; k < boundaries.Count; k++)
        {
            if (boundaries[k] >= index && boundaries[k] < run.CharacterOffsets.Count)
                return run.CharacterOffsets[boundaries[k]];
        }

        return run.CharacterOffsets[^1];
    }

    /// <summary>The rectangles the characters from <paramref name="from"/> to <paramref name="to"/> of the text of an element take, one for each stretch of a line, in CSS pixels.</summary>
    internal IReadOnlyList<(double X, double Y, double Width, double Height)> ProbeTextRects(PeachBrackets.Dom.Element element, int from, int to)
    {
        _ = Pages;
        var rects = new List<(double X, double Y, double Right, double Bottom)>();
        foreach (var run in RunsIn(element))
        {
            if (run.CharacterOffsets.Count == 0)
                continue;

            // Each word of the run knows where its characters are in the text they came from.
            foreach (var slice in run.Slices)
            {
                var source = slice.Word.SourceStart;
                if (source < 0)
                    continue;

                var (start, end) = (Math.Max(from, source), Math.Min(to, source + slice.Length));
                if (end <= start)
                    continue;

                // The word's left edge is the run's first offset of the word less where that edge is from the word's left.
                var first = XAt(run, slice.TextStart);
                var wordLeft = first - slice.Edges[0];
                var (a, b) = (wordLeft + slice.Edges[start - source], wordLeft + slice.Edges[end - source]);
                var (left, right) = (Math.Min(a, b), Math.Max(a, b));
                var (top, bottom) = (run.Bounds.Y, run.Bounds.Y + run.Bounds.Height);

                rects.Add((left, top, right, bottom));

                // The space before the word is covered when the range includes it.
                if (slice.HasGap && from <= source - 1 && source - 1 < to)
                    rects.Add((Math.Min(wordLeft + slice.GapStart, wordLeft + slice.GapEnd), top, Math.Max(wordLeft + slice.GapStart, wordLeft + slice.GapEnd), bottom));
            }
        }

        // An empty range is a box with no width where the place is.
        if (rects.Count == 0 && from >= to)
        {
            foreach (var run in RunsIn(element))
            {
                foreach (var slice in run.Slices)
                {
                    var source = slice.Word.SourceStart;
                    if (source < 0 || to < source || to > source + slice.Length)
                        continue;

                    var x = XAt(run, slice.TextStart) - slice.Edges[0] + slice.Edges[to - source];
                    rects.Add((x, run.Bounds.Y, x, run.Bounds.Y + run.Bounds.Height));
                    break;
                }

                if (rects.Count > 0)
                    break;
            }
        }

        // The stretches that touch on one line are one rectangle, left to right.
        rects.Sort((p, q) => Math.Abs(p.Y - q.Y) < 0.5 ? p.X.CompareTo(q.X) : p.Y.CompareTo(q.Y));
        var merged = new List<(double X, double Y, double Right, double Bottom)>();
        foreach (var rect in rects)
        {
            if (merged.Count > 0 && Math.Abs(merged[^1].Y - rect.Y) < 0.5 && rect.X <= merged[^1].Right + 0.5)
                merged[^1] = (merged[^1].X, merged[^1].Y, Math.Max(merged[^1].Right, rect.Right), Math.Max(merged[^1].Bottom, rect.Bottom));
            else
                merged.Add(rect);
        }

        rects = merged;

        const double pointsPerPixel = 0.75;
        return [.. rects.Select(r => (r.X / pointsPerPixel, r.Y / pointsPerPixel, (r.Right - r.X) / pointsPerPixel, (r.Bottom - r.Y) / pointsPerPixel))];
    }

    /// <summary>The place between two characters nearest a point (in CSS pixels): the element that holds the text, and how many characters of that text come before the place.</summary>
    internal (PeachBrackets.Dom.Element Element, int Offset)? ProbeCaretAt(double x, double y)
    {
        _ = Pages;
        if (Pages.Count == 0 || GetCaretPosition(0, x * 0.75, y * 0.75) is not { } position || position.RunIndex < 0 || position.RunIndex >= TextRuns.Count)
            return null;

        var run = TextRuns[position.RunIndex];
        for (var owner = run.Owner; owner is not null; owner = owner.ParentBox)
        {
            if (owner.HtmlTag is not { Node: { } node })
                continue;

            // The word the place is in names where it is in the source text.
            var slice = run.Slices.FirstOrDefault(s => s.Word.SourceStart >= 0 && position.CharIndex >= s.TextStart && position.CharIndex <= s.TextStart + s.Length);
            return slice is null ? null : (node, slice.Word.SourceStart + position.CharIndex - slice.TextStart);
        }

        return null;
    }

    /// <summary>The computed value of a property of an element, or null.</summary>
    internal string? ProbeComputedValue(PeachBrackets.Dom.Element element, string property)
    {
        _ = Pages;
        if (BoxOfElement(element) is not { } box)
            return null;

        var value = property.ToLowerInvariant() switch
        {
            "display" when !box.ComputedDisplay.IsGlobalValue => box.ComputedDisplay.ToString(),
            "position" when !box.ComputedPosition.IsGlobalValue => box.ComputedPosition.ToString(),
            "float" when !box.ComputedFloat.IsGlobalValue => box.ComputedFloat.ToString(),
            _ => PeachBrackets.Html.Utils.CssUtils.GetPropertyValue(box, property),
        };
        return ComputedForm(box, property, value ?? string.Empty) is var form && (value is not null || form.Length > 0) ? form : null;
    }

    private static readonly HashSet<string> ColorProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "color", "background-color", "border-top-color", "border-right-color", "border-bottom-color", "border-left-color", "outline-color",
        "text-decoration-color", "column-rule-color", "text-emphasis-color", "caret-color",
    };

    // CSSOM's resolved value of a colour is rgb() or rgba() (a keyword and a named colour are the colour it stands for), and a font size is its length in pixels:
    // the engine keeps what the cascade stored, which can be the keyword or the spelling the author used.
    private string ComputedForm(PeachBrackets.Html.Dom.CssBox box, string property, string value)
    {
        if (ColorProperties.Contains(property)
            && !value.Equals("currentcolor", StringComparison.OrdinalIgnoreCase)
            && !value.Equals("auto", StringComparison.OrdinalIgnoreCase)
            && new PeachBrackets.Html.Parse.CssValueParser(_renderContext).TryGetColor(value, 0, value.Length, out var color))
        {
            return color.A == 255
                ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"rgb({color.R}, {color.G}, {color.B})")
                : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"rgba({color.R}, {color.G}, {color.B}, {color.A / 255.0:0.####})");
        }

        // MathML Core 3.1.3: the annotations, and all but the first child of semantics and maction, are not displayed.
        if (property.Equals("display", StringComparison.OrdinalIgnoreCase) && box.HtmlTag is { } tag && InsideMath(box)
            && (tag.Name.Equals("annotation", StringComparison.OrdinalIgnoreCase) || tag.Name.Equals("annotation-xml", StringComparison.OrdinalIgnoreCase)
                || (box.ParentBox is { HtmlTag: { } parentTag } parent
                    && (parentTag.Name.Equals("semantics", StringComparison.OrdinalIgnoreCase) || parentTag.Name.Equals("maction", StringComparison.OrdinalIgnoreCase))
                    && !ReferenceEquals(System.Linq.Enumerable.FirstOrDefault(parent.Boxes, b => b.HtmlTag is not null), box))))
            return "none";

        // MathML Core 3.1: what the user-agent sheet gives these elements when the author has not said otherwise.
        if (property.Equals("display", StringComparison.OrdinalIgnoreCase) && value.Equals("inline", StringComparison.OrdinalIgnoreCase)
            && box.HtmlTag is { } named && InsideMath(box))
        {
            switch (named.Name.ToLowerInvariant())
            {
                case "mtable": return "inline-table";
                case "mtr" or "mlabeledtr": return "table-row";
                case "mtd": return "table-cell";
            }

            if (box.ParentBox is { HtmlTag: { } wrapper } && wrapper.Name.ToLowerInvariant() is "semantics" or "maction")
                return "block math";
        }

        if (property.Equals("text-align", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(value) && box.HtmlTag?.Name.Equals("mtd", StringComparison.OrdinalIgnoreCase) == true)
            return "center";

        if (property.Equals("math-depth", StringComparison.OrdinalIgnoreCase) && InsideMath(box))
            return MathDepthOf(box).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (property.Equals("math-style", StringComparison.OrdinalIgnoreCase) && InsideMath(box))
            return MathStyleIsNormal(box) ? "normal" : "compact";

        // The resolved value of a padding, margin or border width is its length in pixels.
        var resolved = property.ToLowerInvariant() switch
        {
            "padding-left" => (double?)box.ActualPaddingLeft,
            "padding-right" => box.ActualPaddingRight,
            "padding-top" => box.ActualPaddingTop,
            "padding-bottom" => box.ActualPaddingBottom,
            "margin-left" => box.ActualMarginLeft,
            "margin-right" => box.ActualMarginRight,
            "margin-top" => box.ActualMarginTop,
            "margin-bottom" => box.ActualMarginBottom,
            "border-left-width" => box.ActualBorderLeftWidth,
            "border-right-width" => box.ActualBorderRightWidth,
            "border-top-width" => box.ActualBorderTopWidth,
            "border-bottom-width" => box.ActualBorderBottomWidth,
            _ => null,
        };

        // overflow resolves to its two axes: one keyword when they agree.
        if (property.Equals("overflow", StringComparison.OrdinalIgnoreCase))
        {
            var x = PeachBrackets.Html.Utils.CssUtils.GetPropertyValue(box, "overflow-x");
            var y = PeachBrackets.Html.Utils.CssUtils.GetPropertyValue(box, "overflow-y");
            if (!string.IsNullOrEmpty(x) && !string.IsNullOrEmpty(y))
                return string.Equals(x, y, StringComparison.OrdinalIgnoreCase) ? x : $"{x} {y}";
        }

        // A shorthand of the four sides resolves to the four values, in the shortest form that says them.
        if (property.ToLowerInvariant() is "border-width" or "border-color" or "border-style")
        {
            var kind = property.Substring(7).ToLowerInvariant();
            string Side(string side) => ComputedForm(box, $"border-{side}-{kind}", PeachBrackets.Html.Utils.CssUtils.GetPropertyValue(box, $"border-{side}-{kind}") ?? string.Empty);
            var (t, r, bt, l) = (Side("top"), Side("right"), Side("bottom"), Side("left"));
            return t == r && r == bt && bt == l ? t : l == r ? (t == bt ? $"{t} {r}" : $"{t} {r} {bt}") : $"{t} {r} {bt} {l}";
        }

        if (resolved is { } units && !value.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var px = PeachBrackets.Utilities.Utils.ToPoints(new PeachDrawing.Core.Rect(0, 0, units, 0), _unitsPerPoint).Width / 0.75;
            return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Math.Round(px, 4):0.####}px");
        }

        // The font-family list as it was declared (or inherited), not the face the engine ended up drawing with.
        if (property.Equals("font-family", StringComparison.OrdinalIgnoreCase) && (box.FontFamilyList ?? box.FontFamily) is { Length: > 0 } declaredFamily)
            return declaredFamily;

        if (property.Equals("font-size", StringComparison.OrdinalIgnoreCase))
        {
            return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{ComputedFontSizePx(box):0.####}px");
        }

        // CSSOM's resolved value of a length is in pixels, and "normal" spacing is zero; the engine keeps points, or what the author wrote.
        if (property.ToLowerInvariant() is "text-indent" or "letter-spacing" or "word-spacing" or "line-height")
        {
            var trimmed = value.Trim();
            if (trimmed.Equals("normal", StringComparison.OrdinalIgnoreCase))
                return property.Equals("word-spacing", StringComparison.OrdinalIgnoreCase) ? "0px" : "normal";

            if (System.Text.RegularExpressions.Regex.Match(trimmed, @"^(-?(?:\d+\.?\d*|\.\d+))(pt|px)?$") is { Success: true } length
                && double.TryParse(length.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number))
            {
                if (length.Groups[2].Value == "pt")
                    number /= 0.75;
                return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Math.Round(number, 4):0.####}px");
            }
        }

        if (property.Equals("font-weight", StringComparison.OrdinalIgnoreCase))
        {
            return value.Trim().ToLowerInvariant() switch
            {
                "normal" => "400",
                "bold" => "700",
                _ => value,
            };
        }

        return value;
    }

    // The computed font-size in pixels. Inside a formula an element that does not declare its own size is its parent's, scaled by the script factor once for each level
    // its math-depth is deeper than its parent's (MathML Core 3.3, the font-size: math rule of the user-agent sheet).
    private static double ComputedFontSizePx(PeachBrackets.Html.Dom.CssBox box)
    {
        const double pointsPerPixel = 0.75;
        if (!InsideMath(box) || box is PeachBrackets.Html.Dom.CssBoxMath || box.FontSizeDeclared || box.ParentBox is not { } parent || !InsideMath(parent))
            return box.ActualFont.Size / pointsPerPixel;

        var scale = box.ActualFont.MathTable is { } table && table.Constants.ScriptPercentScaleDown is > 0 and var percent ? percent / 100.0 : 0.71;
        var steps = MathDepthOf(box) - MathDepthOf(parent);
        return ComputedFontSizePx(parent) * Math.Pow(scale, steps);
    }

    private static bool InsideMath(PeachBrackets.Html.Dom.CssBox box)
    {
        for (var b = box; b is not null; b = b.ParentBox)
        {
            if (b is PeachBrackets.Html.Dom.CssBoxMath) return true;
        }

        return false;
    }

    private static string? MathAttribute(PeachBrackets.Html.Dom.CssBox box, string name) => box.HtmlTag?.TryGetAttribute(name);

    private static int ChildIndex(PeachBrackets.Html.Dom.CssBox parent, PeachBrackets.Html.Dom.CssBox child)
    {
        var index = 0;
        foreach (var candidate in parent is PeachBrackets.Html.Dom.CssBoxMath math ? math.ElementBoxes : parent.Boxes)
        {
            if (candidate.HtmlTag is null) continue;
            if (ReferenceEquals(candidate, child)) return index;
            index++;
        }

        return -1;
    }

    // MathML Core's user-agent sheet, as it decides math-style: mtable and the children of a fraction, the non-first children of a root and of the script and limit
    // elements are compact; everything else is what its parent is, a display="block" math starting normal; the displaystyle attribute is a hint over all of it.
    private static bool MathStyleIsNormal(PeachBrackets.Html.Dom.CssBox box)
    {
        // A math-style an author declared (a value other than what the element would have had) is the style.
        var declared = box.MathStyle;
        if (!declared.IsGlobalValue && !declared.IsUnresolved)
        {
            var isRoot = box is PeachBrackets.Html.Dom.CssBoxMath || box.HtmlTag?.Name == "math";
            var baseline = isRoot
                ? (string.Equals(MathAttribute(box, "display")?.Trim(), "block", StringComparison.OrdinalIgnoreCase) ? PeachBrackets.Css.MathStyleMode.Normal : PeachBrackets.Css.MathStyleMode.Compact)
                : box.ParentBox?.MathStyle is { IsGlobalValue: false, IsUnresolved: false } parentStyle ? parentStyle.Value : PeachBrackets.Css.MathStyleMode.Compact;
            if (declared.Value != baseline)
                return declared.Value == PeachBrackets.Css.MathStyleMode.Normal;
        }

        switch (MathAttribute(box, "displaystyle")?.Trim().ToLowerInvariant())
        {
            case "true": return true;
            case "false": return false;
        }

        var name = box.HtmlTag?.Name;
        if (box is PeachBrackets.Html.Dom.CssBoxMath || name == "math")
            return string.Equals(MathAttribute(box, "display")?.Trim(), "block", StringComparison.OrdinalIgnoreCase);
        if (name == "mtable" || box.ParentBox is not { } parent)
            return false;

        var parentName = parent.HtmlTag?.Name;
        var index = ChildIndex(parent, box);
        if (parentName == "mfrac"
            || (index > 0 && parentName is "mroot" or "msub" or "msup" or "msubsup" or "mmultiscripts" or "munder" or "mover" or "munderover"))
            return false;

        return MathStyleIsNormal(parent);
    }

    // And math-depth: a fraction's children add one while the fraction is not in display style, a root's index two, a script or limit one; the scriptlevel attribute
    // is <U> (absolute), +<U> or -<U> (a change).
    private static int MathDepthOf(PeachBrackets.Html.Dom.CssBox box)
    {
        var inherited = 0;
        var parentDepthOf = 0;
        var name = box.HtmlTag?.Name;
        if (!(box is PeachBrackets.Html.Dom.CssBoxMath || name == "math") && box.ParentBox is { } parent)
        {
            inherited = MathDepthOf(parent);
            parentDepthOf = inherited;
            var parentName = parent.HtmlTag?.Name;
            var index = ChildIndex(parent, box);
            if (parentName == "mfrac" && !MathStyleIsNormal(parent))
                inherited++;
            else if (index > 0 && parentName == "mroot")
                inherited += 2;
            else if (index > 0 && parentName is "msub" or "msup" or "msubsup" or "mmultiscripts" or "munder" or "mover" or "munderover")
            {
                // An accent over or under script takes the size of its base (MathML Core 3.4.4).
                bool Accent(string attribute) => string.Equals(MathAttribute(parent, attribute)?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
                var isAccent = parentName switch
                {
                    "munder" => index == 1 && Accent("accentunder"),
                    "mover" => index == 1 && Accent("accent"),
                    "munderover" => (index == 1 && Accent("accentunder")) || (index == 2 && Accent("accent")),
                    _ => false,
                };
                // The placeholders of mmultiscripts (none, mprescripts) are children of it like the scripts, and take their level (the user-agent sheet has no exception for them).
                if (!isAccent)
                    inherited++;
            }
        }

        // A math-depth an author declared (a value other than the one inherited): an integer is the depth, add(n) a change to it.
        if (box.MathDepth is { } cssDepth && !string.IsNullOrWhiteSpace(cssDepth))
        {
            var parentDepth = box.ParentBox is { } parentBox && !(box is PeachBrackets.Html.Dom.CssBoxMath || name == "math") ? parentBox.MathDepth : "0";
            var text = cssDepth.Trim();
            if (!string.Equals(text, parentDepth?.Trim() ?? "0", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var absolute))
                    return absolute;
                if (text.StartsWith("add(", StringComparison.OrdinalIgnoreCase) && text.EndsWith(')')
                    && int.TryParse(text[4..^1].Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var change))
                    return inherited + change;
            }
        }

        var level = MathAttribute(box, "scriptlevel")?.Trim();
        if (level is { Length: > 0 })
        {
            var digits = level[0] is '+' or '-' ? level[1..] : level;
            if (digits.Length > 0 && System.Linq.Enumerable.All(digits, char.IsAsciiDigit) && int.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value))
                // A change is from the parent's level: the scriptlevel attribute stands in for the increase the element would have had.
                return level[0] == '+' ? parentDepthOf + value : level[0] == '-' ? parentDepthOf - value : value;
        }

        return inherited;
    }

    // Moves the content where a drag put it, with no snapping and no glide.
    private IReadOnlyList<DirtyRegion> ScrollExactly(DocumentElement element, double x, double y)
    {
        var ppp = _unitsPerPoint;
        return _container.View.SetScroll(_container, element.Box, double.IsNaN(x) ? double.NaN : x * ppp, double.IsNaN(y) ? double.NaN : y * ppp) is { } port
            ? AfterScroll(element, port)
            : [];
    }

    // The glides of containers with scroll-behavior: smooth, moved on to the time of a frame; the regions to paint and whether any still goes.
    private (IReadOnlyList<DirtyRegion> Regions, bool Running) StepScrollTweens(TimeSpan now)
    {
        if (!_container.View.HasTweens)
            return ([], false);

        var (moved, running) = _container.View.StepTweens(_container, now.TotalSeconds);
        var regions = new List<DirtyRegion>();
        foreach (var (scroller, port) in moved)
            regions.AddRange(AfterScroll(Wrap(scroller), port));

        return (regions, running);
    }

    // A frame of the clock with the glides of the scroll containers added to it.
    private AnimationFrame WithScrollTweens(AnimationFrame frame, TimeSpan now)
    {
        var (regions, running) = StepScrollTweens(now);
        if (regions.Count == 0 && !running)
            return frame;

        var combined = new List<DirtyRegion>(frame.DirtyRegions);
        combined.AddRange(regions);
        return frame with { IsRunning = frame.IsRunning || running, DirtyRegions = combined };
    }

    /// <summary>Scrolls a scroll container by (<paramref name="dx"/>, <paramref name="dy"/>) points (CSSOM View <c>scrollBy</c>); see <see cref="SetScrollPosition"/>.</summary>
    /// <param name="element">the scroll container</param>
    /// <param name="dx">how far to scroll to the left, in points</param>
    /// <param name="dy">how far to scroll up, in points</param>
    /// <param name="behavior">how it gets there; see <see cref="SetScrollPosition"/></param>
    public IReadOnlyList<DirtyRegion> ScrollBy(DocumentElement element, double dx, double dy, ScrollBehavior behavior = ScrollBehavior.Auto)
    {
        ArgumentNullException.ThrowIfNull(element);
        ThrowIfDisposed();

        if (ChildFor(element) is { } frameDocument)
            return FromRegions(frameDocument, frameDocument.ScrollBy(element, dx, dy, behavior));
        if (FrameScrollMetrics(element) is { } frameMetrics)
            return ScrollFrameTo(element, frameMetrics.Y + dy);

        var offset = _container.View.ScrollOffsetOf(element.Box);
        var ppp = _unitsPerPoint;
        return SetScrollPosition(element, (offset.X / ppp) + dx, (offset.Y / ppp) + dy, behavior);
    }

    /// <summary>
    /// The innermost scroll container at a point of a page, for a host that sends a wheel turn or a touch drag to what is under the pointer. When a direction is
    /// given (<paramref name="dx"/>, <paramref name="dy"/>: the way the content would move, positive scrolling toward the end), a container that cannot scroll that way is
    /// passed over for the next one out, as scroll chaining does; null when none can, and the host scrolls the surface itself.
    /// </summary>
    /// <param name="pageIndex">the page</param>
    /// <param name="x">the point's distance from the left of the content area, in points</param>
    /// <param name="y">the point's distance from the top of the content area, in points</param>
    /// <param name="dx">the horizontal direction the content is to scroll in, or 0 for either</param>
    /// <param name="dy">the vertical direction, or 0 for either</param>
    public DocumentElement? GetScrollContainerAt(int pageIndex, double x, double y, double dx = 0, double dy = 0)
    {
        ThrowIfDisposed();
        if (_frames.Count > 0 && GetScrollContainerInFrames(pageIndex, x, y, dx, dy) is { } inFrame)
            return inFrame;

        if (pageIndex != 0 || !_container.View.HasScrollContainers(_container))
            return null;

        var ppp = _unitsPerPoint;
        var found = _container.View.ScrollContainerAt(_container, x * ppp, y * ppp, dx, dy);
        return found is null ? null : Wrap(found);
    }

    /// <summary>
    /// Scrolls every scroll container that holds <paramref name="element"/> as little as it takes to bring it into view (CSSOM View <c>scrollIntoView</c> with
    /// <c>nearest</c> alignment), outermost first. The element's <c>scroll-margin</c> is kept clear at the edges. Nothing is relaid out.
    /// </summary>
    /// <param name="element">the element to show</param>
    /// <returns>the regions that look different</returns>
    /// <param name="behavior">how each container gets there; see <see cref="SetScrollPosition"/></param>
    /// <param name="block">where the element comes to along the block axis (vertical in horizontal text): <see cref="ScrollAlignment.Nearest"/> moves as little as it takes</param>
    /// <param name="inline">where the element comes to along the inline axis</param>
    public IReadOnlyList<DirtyRegion> ScrollIntoView(DocumentElement element, ScrollBehavior behavior = ScrollBehavior.Auto,
        ScrollAlignment block = ScrollAlignment.Nearest, ScrollAlignment inline = ScrollAlignment.Nearest)
    {
        ArgumentNullException.ThrowIfNull(element);
        ThrowIfDisposed();

        var regions = new List<DirtyRegion>();
        foreach (var (scroller, port) in _container.View.ScrollIntoView(_container, element.Box, (int)behavior, (int)block, (int)inline))
            regions.AddRange(AfterScroll(Wrap(scroller), port));

        return regions;
    }

    /// <summary>
    /// Scrolls every scroll container that holds a piece of text so the first line of <paramref name="range"/> shows: what a find bar or a selection made by script calls to
    /// bring a match into view. Nothing moves when the text is in no scroll container, or is in view already (with <see cref="ScrollAlignment.Nearest"/>).
    /// </summary>
    /// <param name="range">a range of <see cref="TextRuns"/>, as <see cref="FindText"/> returns it</param>
    /// <param name="behavior">how each container gets there; see <see cref="SetScrollPosition"/></param>
    /// <param name="block">where the text comes to along the block axis</param>
    /// <param name="inline">where the text comes to along the inline axis</param>
    /// <returns>the regions that look different</returns>
    public IReadOnlyList<DirtyRegion> ScrollTextIntoView(TextRange range, ScrollBehavior behavior = ScrollBehavior.Auto,
        ScrollAlignment block = ScrollAlignment.Nearest, ScrollAlignment inline = ScrollAlignment.Nearest)
    {
        ThrowIfDisposed();
        var runs = TextRuns;
        if (range.Start.RunIndex < 0 || range.Start.RunIndex >= runs.Count || runs[range.Start.RunIndex].Owner is not { } owner)
            return [];

        var rects = GetSelectionRects(range.Start, range.End);
        if (rects.Count == 0 || _container.FragmentTree is not { Fragmentainers.Count: > 0 } tree)
            return [];

        // The text is on the one surface of a screen document. Its rectangle is where it is drawn, in points of the page; the container works in layout units before anything
        // scrolls or sticks, so it goes back through the page's geometry and the displacement of the box that holds it.
        var geometry = tree.Fragmentainers[Math.Clamp(runs[range.Start.RunIndex].PageIndex, 0, tree.Fragmentainers.Count - 1)].Geometry;
        var ppp = _unitsPerPoint;
        var (dx, dy) = _container.View.DisplacementOf(owner);
        var drawn = rects[0];
        var layout = new Rect(((drawn.X - geometry.ContentLeftPt) * ppp) + _container.MarginLeft - dx, ((drawn.Y - geometry.ContentTopPt) * ppp) + _container.MarginTop - dy,
            drawn.Width * ppp, drawn.Height * ppp);

        var regions = new List<DirtyRegion>();
        foreach (var (scroller, port) in _container.View.ScrollIntoView(_container, owner, (int)behavior, (int)block, (int)inline, layout))
            regions.AddRange(AfterScroll(Wrap(scroller), port));

        return regions;
    }

    /// <summary>
    /// The scrollbar under a point of a page, if one is: the container it belongs to, the axis, which part of it the point is on, and the track and thumb along the axis
    /// in points, so a host can start a drag on the thumb (<see cref="ScrollThumbTo"/>) or page the container by a press on the track (<see cref="ScrollByPage"/>).
    /// </summary>
    /// <param name="pageIndex">the page</param>
    /// <param name="x">the point's distance from the left of the content area, in points</param>
    /// <param name="y">the point's distance from the top of the content area, in points</param>
    public ScrollbarHit? GetScrollbarAt(int pageIndex, double x, double y)
    {
        ThrowIfDisposed();
        if (FrameHit(pageIndex, x, y) is { } inFrame && inFrame.Child.GetScrollbarAt(0, x - inFrame.X, y - inFrame.Y) is { } frameBar)
        {
            var along = frameBar.Axis == ScrollbarAxis.Vertical ? inFrame.Y : inFrame.X;
            return frameBar with { TrackStart = frameBar.TrackStart + along, ThumbStart = frameBar.ThumbStart + along };
        }

        if (pageIndex != 0 || !_container.View.HasScrollContainers(_container))
            return null;

        var ppp = _unitsPerPoint;
        if (_container.View.ScrollbarAt(_container, x * ppp, y * ppp) is not { } target)
            return null;

        var vertical = target.Vertical;
        var part = target.Part switch { < 0 => ScrollbarPart.TrackBefore, > 0 => ScrollbarPart.TrackAfter, _ => ScrollbarPart.Thumb };
        return new ScrollbarHit(Wrap(target.Box), vertical ? ScrollbarAxis.Vertical : ScrollbarAxis.Horizontal, part,
            (vertical ? target.Track.Y : target.Track.X) / ppp, (vertical ? target.Track.Height : target.Track.Width) / ppp,
            (vertical ? target.Thumb.Y : target.Thumb.X) / ppp, (vertical ? target.Thumb.Height : target.Thumb.Width) / ppp);
    }

    /// <summary>
    /// Scrolls a container so that its scrollbar thumb starts <paramref name="thumbStart"/> points from the top (or left) of the page: what dragging the thumb does. The
    /// thumb is kept on its track.
    /// </summary>
    /// <param name="element">the scroll container</param>
    /// <param name="axis">the scrollbar to drag</param>
    /// <param name="thumbStart">where the thumb's leading edge is to be, in points from the top or left of the content area</param>
    /// <returns>the regions to paint again</returns>
    public IReadOnlyList<DirtyRegion> ScrollThumbTo(DocumentElement element, ScrollbarAxis axis, double thumbStart)
    {
        ArgumentNullException.ThrowIfNull(element);
        ThrowIfDisposed();

        if (ChildFor(element) is { } frameDocument && OriginOfFrameDocument(frameDocument) is { } origin)
            return FromRegions(frameDocument, frameDocument.ScrollThumbTo(element, axis, thumbStart - (axis == ScrollbarAxis.Vertical ? origin.Y : origin.X)));

        if (_container.View.ScrollStateOf(_container, element.Box) is not { } state)
            return [];

        var ppp = _unitsPerPoint;
        var (vertical, horizontal) = Html.ScrollbarGeometry.Of(element.Box, state, ppp);
        if ((axis == ScrollbarAxis.Vertical ? vertical : horizontal) is not { } bar)
            return [];

        // Where the container is drawn: it may itself be carried by a container around it.
        var (shiftX, shiftY) = _container.View.DisplacementOf(element.Box);
        var isVertical = axis == ScrollbarAxis.Vertical;
        var trackStart = (isVertical ? bar.Track.Y + shiftY : bar.Track.X + shiftX) / ppp;
        var travel = ((isVertical ? bar.Track.Height - bar.Thumb.Height : bar.Track.Width - bar.Thumb.Width) / ppp);
        if (!(travel > 0))
            return [];

        var fraction = Math.Clamp((thumbStart - trackStart) / travel, 0, 1);
        var max = (isVertical ? state.MaxY : state.MaxX) / ppp;
        var min = (isVertical ? state.MinY : state.MinX) / ppp;
        var position = min + (fraction * (max - min));
        return isVertical ? ScrollExactly(element, double.NaN, position) : ScrollExactly(element, position, double.NaN);
    }

    /// <summary>Scrolls a container by a page along one axis (seven eighths of its scrollport, as a press on the track of a scrollbar does).</summary>
    /// <param name="element">the scroll container</param>
    /// <param name="axis">the axis</param>
    /// <param name="direction">positive toward the end of the content, negative toward the start</param>
    /// <returns>the regions to paint again</returns>
    public IReadOnlyList<DirtyRegion> ScrollByPage(DocumentElement element, ScrollbarAxis axis, int direction)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (GetScrollMetrics(element) is not { } metrics)
            return [];

        var page = (axis == ScrollbarAxis.Vertical ? metrics.Viewport.Height : metrics.Viewport.Width) * 0.875 * Math.Sign(direction);
        return axis == ScrollbarAxis.Vertical ? ScrollBy(element, 0, page) : ScrollBy(element, page, 0);
    }

    /// <summary>
    /// The scroll container that holds <paramref name="element"/> (the element itself when it is one) and can scroll the way asked, nearest first: where a key goes when
    /// the focus is in <paramref name="element"/>. Null when none can, and the host scrolls the surface.
    /// </summary>
    /// <param name="element">the element that has the focus</param>
    /// <param name="dx">the horizontal direction the content is to scroll in, or 0</param>
    /// <param name="dy">the vertical direction, or 0</param>
    public DocumentElement? GetScrollContainerFor(DocumentElement element, double dx = 0, double dy = 0)
    {
        ArgumentNullException.ThrowIfNull(element);
        ThrowIfDisposed();
        if (ChildFor(element) is { } frameDocument)
        {
            // What holds the element in the frame's page, then the frame's page, then what holds the frame.
            if (frameDocument.GetScrollContainerFor(element, dx, dy) is { } inner)
                return inner;

            if (_frames.FirstOrDefault(f => ReferenceEquals(f.Value.Document, frameDocument)).Key is { } owner)
                return FrameScrollerFor(owner, dx, dy) ?? GetScrollContainerFor(Wrap(owner), dx, dy);
        }

        return _container.View.ScrollContainerFor(_container, element.Box, dx, dy) is { } found ? Wrap(found) : null;
    }

    /// <summary>The element of a node of the accessibility tree, or null when the node is not an element.</summary>
    /// <param name="node">the node</param>
    public DocumentElement? GetElementOf(PeachBrackets.Accessibility.AccessibilityNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        ThrowIfDisposed();
        return _container.ElementOfAccessibilityId(node.Id) is { } element && BoxOfElement(element) is { } box
            ? Wrap(box)
            : null;
    }

    // Scrolling moved what a scroll container holds, so what was recorded for the old places (text runs, link rectangles) is stale.
    private IReadOnlyList<DirtyRegion> AfterScroll(DocumentElement element, Rect port)
    {
        _textRuns = null;
        _annotations = null;
        _container.AnimationClock?.NotifyViewportChanged();

        var ppp = _unitsPerPoint;
        const double bleed = 2;
        var region = new DirtyRegion(0, new Rect((port.X / ppp) - bleed, (port.Y / ppp) - bleed, (port.Width / ppp) + (2 * bleed), (port.Height / ppp) + (2 * bleed)));

        if (ScrollPositionChanged is { } handler && GetScrollMetrics(element) is { } metrics)
            handler(this, new ScrollPositionChangedEventArgs(element, metrics.X, metrics.Y));

        return [region];
    }
}

/// <summary>Where a scroll container is scrolled to and how far it can go, in points (CSS Overflow 3 §2).</summary>
/// <param name="X">how far the content is scrolled to the left (<c>scrollLeft</c>)</param>
/// <param name="Y">how far the content is scrolled up (<c>scrollTop</c>)</param>
/// <param name="MaxX">the most it can be scrolled to the left; zero when its content fits across</param>
/// <param name="MaxY">the most it can be scrolled up; zero when its content fits down</param>
/// <param name="MinX">the most it can be scrolled the other way: zero, or negative where the content starts at the right and runs on to the left (right-to-left text, vertical-rl)</param>
/// <param name="MinY">the same along y</param>
/// <param name="Viewport">the scrollport (the container's padding box), from the top-left of the content area</param>
/// <param name="ContentWidth">the width of the scrollable overflow area (<c>scrollWidth</c>)</param>
/// <param name="ContentHeight">the height of the scrollable overflow area (<c>scrollHeight</c>)</param>
public readonly record struct ScrollMetrics(double X, double Y, double MaxX, double MaxY, Rect Viewport, double ContentWidth, double ContentHeight, double MinX = 0, double MinY = 0);

/// <summary>Where an element is brought to in a scroll container's scrollport by <see cref="HtmlDocument.ScrollIntoView"/> (CSSOM View's <c>ScrollLogicalPosition</c>).</summary>
public enum ScrollAlignment
{
    /// <summary>As little as it takes to show it; nothing when it is in view already.</summary>
    Nearest,

    /// <summary>Its start edge at the start edge of the scrollport.</summary>
    Start,

    /// <summary>Its middle at the middle of the scrollport.</summary>
    Center,

    /// <summary>Its end edge at the end edge of the scrollport.</summary>
    End,
}

/// <summary>How a programmatic scroll of a scroll container gets to its position (CSSOM View's <c>ScrollBehavior</c>).</summary>
public enum ScrollBehavior
{
    /// <summary>As the container's <c>scroll-behavior</c> property says: <c>smooth</c> glides, <c>auto</c> jumps.</summary>
    Auto,

    /// <summary>At once, whatever the property says.</summary>
    Instant,

    /// <summary>Gliding, whatever the property says (unless the user asks for reduced motion).</summary>
    Smooth,
}

/// <summary>Which scrollbar of a scroll container.</summary>
public enum ScrollbarAxis
{
    /// <summary>The bar along the right edge, which scrolls the content up and down.</summary>
    Vertical,

    /// <summary>The bar along the bottom edge, which scrolls the content from side to side.</summary>
    Horizontal,
}

/// <summary>The part of a scrollbar a point is on.</summary>
public enum ScrollbarPart
{
    /// <summary>The thumb, which a drag moves.</summary>
    Thumb,

    /// <summary>The track before the thumb: a press scrolls a page toward the start.</summary>
    TrackBefore,

    /// <summary>The track after the thumb: a press scrolls a page toward the end.</summary>
    TrackAfter,
}

/// <summary>A scrollbar under a point (<see cref="HtmlDocument.GetScrollbarAt"/>); positions are along the bar's axis, in points from the top or left of the content area.</summary>
/// <param name="Element">the scroll container the bar belongs to</param>
/// <param name="Axis">which of its bars</param>
/// <param name="Part">the part the point is on</param>
/// <param name="TrackStart">where the track starts</param>
/// <param name="TrackLength">how long the track is</param>
/// <param name="ThumbStart">where the thumb starts</param>
/// <param name="ThumbLength">how long the thumb is</param>
public sealed record ScrollbarHit(DocumentElement Element, ScrollbarAxis Axis, ScrollbarPart Part, double TrackStart, double TrackLength, double ThumbStart, double ThumbLength);

/// <summary>What <see cref="HtmlDocument.ScrollPositionChanged"/> reports.</summary>
public sealed class ScrollPositionChangedEventArgs : EventArgs
{
    internal ScrollPositionChangedEventArgs(DocumentElement element, double x, double y)
    {
        Element = element;
        X = x;
        Y = y;
    }

    /// <summary>The scroll container that was scrolled.</summary>
    public DocumentElement Element { get; }

    /// <summary>How far its content is scrolled to the left now, in points.</summary>
    public double X { get; }

    /// <summary>How far its content is scrolled up now, in points.</summary>
    public double Y { get; }
}
