using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PeachBrackets.Accessibility;
using PeachBrackets.Annotations;
using PeachBrackets.Html.Dom;
using PeachBrackets.Updates;
using PeachDrawing.Core;

namespace PeachBrackets;

public sealed partial class HtmlDocument
{
    // How many documents deep an iframe is shown; a frame deeper than this stays an empty box.
    private const int MaxFrameDepth = 6;

    // What each iframe of this document shows: the document it loaded, and what it was loaded for, so a layout that leaves the frame as it was does not load it again.
    private readonly Dictionary<CssBoxFrame, FrameContent> _frames = [];

    private sealed class FrameContent(HtmlDocument? document, string key)
    {
        public HtmlDocument? Document { get; } = document;
        public string Key { get; } = key;

        /// <summary>How far the page is scrolled inside the frame, in points.</summary>
        public double ScrollY { get; set; }

        /// <summary>What the frame was loaded from, for <see cref="Frames"/>: "live" (the document a script holds for it), "srcdoc", "src", or "none".</summary>
        public string Source { get; init; } = "none";

        public string? Address { get; init; }
        public double WidthPoints { get; init; }
        public double HeightPoints { get; init; }
    }

    /// <summary>
    /// The session history of the document: the addresses it has been at and which one it is at now. A script's <c>history</c> and a fragment navigation work on this same object, and
    /// a host without a script host can drive it (<see cref="PeachBrackets.Navigation.SessionHistory.PushState"/>, <see cref="PeachBrackets.Navigation.SessionHistory.Go"/>) and listen to <see cref="PeachBrackets.Navigation.SessionHistory.Traversed"/>.
    /// </summary>
    public PeachBrackets.Navigation.SessionHistory History => _container.History;

    /// <summary>
    /// The top-level browsing context of the document, and below it a context for each iframe a script host made (<see cref="PeachBrackets.Navigation.BrowsingContext.Children"/>). It answers which context
    /// a <c>target</c> names (<see cref="PeachBrackets.Navigation.BrowsingContext.ChooseNavigable"/>) and whether a sandboxed frame may navigate another (<see cref="PeachBrackets.Navigation.BrowsingContext.Navigate"/>);
    /// a host sets <see cref="PeachBrackets.Navigation.BrowsingContext.Navigator"/> on the top-level one to load what a navigation of the page itself asks for.
    /// </summary>
    public PeachBrackets.Navigation.BrowsingContext BrowsingContext => _container.BrowsingContext;

    /// <summary>
    /// The iframes of this document, in document order, each with what it shows and the frames inside it: for a host or a test to see what the page's frames are and whether any of them loaded.
    /// </summary>
    public IReadOnlyList<DocumentFrame> Frames => [.. _frames.OrderBy(f => f.Key.Id).Select(f => new DocumentFrame(
        f.Value.Source, f.Value.Address, f.Value.WidthPoints, f.Value.HeightPoints, f.Value.Document is not null, f.Value.Document is { _options.RecordTextRuns: true } runs ? runs.TextRuns.Count : -1, f.Value.Document?.Frames ?? []))];

    /// <summary>How far the page in an iframe is scrolled, in layout units.</summary>
    internal double ScrollOfFrame(CssBoxFrame frame) => _frames.TryGetValue(frame, out var content) ? content.ScrollY * _unitsPerPoint : 0;

    /// <summary>The document an iframe's box shows, or null when it shows none (nothing to load, a load that failed, or a frame nested too deep).</summary>
    internal HtmlDocument? ContentOfFrame(CssBoxFrame frame) => _frames.TryGetValue(frame, out var content) ? content.Document : null;

    // Loads and lays out the document each iframe shows, at the size its content box now has. Paint is synchronous and never loads, so this is
    // where a frame's page is fetched: after the layout that gave the frame its size.
    private async ValueTask LoadFramesAsync(Canvas measuringCanvas)
    {
        if (_container.Root is not { } root || _options is null)
        {
            DisposeFrames();
            return;
        }

        var seen = new HashSet<CssBoxFrame>();
        await CollectFramesAsync(root, measuringCanvas, seen);

        foreach (var gone in _frames.Keys.Where(f => !seen.Contains(f)).ToList())
        {
            ReleaseFrame(_frames[gone]);
            _frames.Remove(gone);
        }
    }

    private async ValueTask CollectFramesAsync(CssBox box, Canvas measuringCanvas, HashSet<CssBoxFrame> seen)
    {
        if (box is CssBoxFrame frame)
        {
            seen.Add(frame);
            await LoadFrameAsync(frame, measuringCanvas);
        }

        foreach (var child in box.Boxes.ToList())
            await CollectFramesAsync(child, measuringCanvas, seen);
    }

    private async ValueTask LoadFrameAsync(CssBoxFrame frame, Canvas measuringCanvas)
    {
        var options = _options!;
        // The width the painter draws the page into is the phantom word's: an inline frame has no box width of its own (the line holds it as a word, so the box is only its borders).
        var widthPoints = frame.ImageWord.Width > 0
            ? frame.ImageWord.Width / _unitsPerPoint
            : (frame.Bounds.Width - frame.ActualBorderLeftWidth - frame.ActualBorderRightWidth - frame.ActualPaddingLeft - frame.ActualPaddingRight) / _unitsPerPoint;
        var heightPoints = (frame.Bounds.Height - frame.ActualBorderTopWidth - frame.ActualBorderBottomWidth - frame.ActualPaddingTop - frame.ActualPaddingBottom) / _unitsPerPoint;

        var source = ResolveFrameSource(frame);
        var key = source is null || !(widthPoints >= 0.75) || !(heightPoints >= 0.75) ? string.Empty : FormattableString.Invariant($"{source.Value.Key}|{source.Value.Html?.GetHashCode()}|{widthPoints:0.##}x{heightPoints:0.##}");

        if (_frames.TryGetValue(frame, out var existing))
        {
            if (existing.Key == key)
                return;

            ReleaseFrame(existing);
            _frames.Remove(frame);
        }

        if (key.Length == 0 || source is not { } found || options.FrameDepth >= MaxFrameDepth)
        {
            _frames[frame] = new FrameContent(null, key) { Source = source is null ? "none" : "skipped", Address = source?.Address?.AbsoluteUri, WidthPoints = widthPoints, HeightPoints = heightPoints };
            return;
        }

        // loading=lazy: a page that is far from what the host shows is not fetched until the viewport comes near it (see LoadDeferredFramesAsync).
        if (found.Live is null && found.Key != "about:srcdoc" && IsLazyFrame(frame) && !IsNearViewport(frame))
        {
            _frames[frame] = new FrameContent(null, "lazy|" + key) { Source = "deferred", Address = found.Address?.AbsoluteUri, WidthPoints = widthPoints, HeightPoints = heightPoints };
            return;
        }

        HtmlDocument? document = null;
        try
        {
            string? html = found.Live is null ? found.Html : string.Empty;
            Uri? loadedFrom = found.Address;
            IReadOnlyDictionary<string, string[]>? frameHeaders = null;

            // The embedding page's own policy says which addresses it may frame (frame-src, else child-src, else default-src); a document made in place (srcdoc, a script's) is not an address.
            if (found.Live is null && found.Key != "about:srcdoc" && found.Address is { IsAbsoluteUri: true } wanted && _container.DocumentBaseUri is { IsAbsoluteUri: true } embedder
                && !EmbedderPolicy(options).AllowsFrameSource(wanted, embedder))
            {
                _frames[frame] = new FrameContent(null, key) { Source = "blocked", Address = found.Address.AbsoluteUri, WidthPoints = widthPoints, HeightPoints = heightPoints };
                return;
            }

            if (html is null)
            {
                var read = await ReadFrameHtmlAsync(found.Address!);
                html = read?.Html;
                frameHeaders = read?.Headers;
                loadedFrom = read?.FinalAddress ?? found.Address;

                // The response says who may frame it: a frame it forbids to this page is not shown (the frame still has its box and its load).
                if (read is not null && (!PeachBrackets.Html.Frames.FrameEmbedding.Allows(loadedFrom!, read.Headers, FrameAncestorOrigins(options))
                    // A page of an isolated document (a Cross-Origin-Embedder-Policy) shows only frames that opt in (CORP, the frame's own embedder policy) unless the iframe is credentialless.
                    || (_container.DocumentBaseUri is { IsAbsoluteUri: true } coepEmbedder
                        && !PeachBrackets.Security.CrossOriginPolicy.FrameAllowed(PeachBrackets.Security.CrossOriginPolicy.EmbedderOf(_container.ResponseHeaders), coepEmbedder, loadedFrom!, read.Headers, frame.HtmlTag?.HasAttribute("credentialless") == true))))
                {
                    _frames[frame] = new FrameContent(null, key) { Source = "blocked", Address = found.Address?.AbsoluteUri, WidthPoints = widthPoints, HeightPoints = heightPoints };
                    return;
                }
            }

            if (html is not null)
            {
                var ancestors = _container.DocumentBaseUri is { IsAbsoluteUri: true } self ? [.. options.FrameAncestors, self.GetLeftPart(UriPartial.Query)] : options.FrameAncestors;
                var frameOptions = options.CloneForFrame(widthPoints, heightPoints, found.Address, ancestors, _container.CookieJar, frameHeaders);
                document = found.Live is { } liveTree
                    ? await LoadWithOverridesAsync(string.Empty, _renderContext, frameOptions, overridesFor: null, liveTree)
                    : await LoadAsync(html, _renderContext, frameOptions);
                await document.LayoutAsync(measuringCanvas);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not PeachBrackets.Html.Utils.SynchronousOnlyViolationException)
        {
            // A frame that cannot be read is a frame that is not drawn.
            document?.Dispose();
            document = null;
        }

        _frames[frame] = new FrameContent(document, key)
        {
            Source = found.Live is not null ? "live" : found.Key == "about:srcdoc" ? "srcdoc" : "src",
            Address = found.Address?.AbsoluteUri,
            WidthPoints = widthPoints,
            HeightPoints = heightPoints,
        };

        ScrollFrameToFragment(_frames[frame], found.Address);
    }

    /// <summary>
    /// A frame whose address names a fragment starts scrolled to that element (HTML, "scroll to the fragment"): the target is brought to the top of the frame's viewport,
    /// as far as the page can scroll.
    /// </summary>
    private static void ScrollFrameToFragment(FrameContent content, Uri? address)
    {
        if (content.Document is not { } child || address is not { IsAbsoluteUri: true, Fragment.Length: > 1 })
            return;

        var id = Uri.UnescapeDataString(address.Fragment[1..]);
        if (child.GetScrollOffset(id) is not { } offset)
            return;

        var target = Math.Clamp(offset, 0, Math.Max(0, child.GetContentHeight(0) - content.HeightPoints));
        if (target <= 0)
            return;

        content.ScrollY = target;
        child.SetViewport(new Rect(0, target, child.Viewport.Width, child.Viewport.Height));
    }

    // How far past the edge of the viewport a lazy frame is still loaded, in CSS pixels (a browser keeps a few screens' distance so the page is there when it is scrolled to).
    private const double LazyFrameDistancePixels = 1250;

    private bool IsLazyFrame(CssBoxFrame frame) =>
        _options is { MediaType: MediaType.Screen, ViewportHeightPoints: > 0 }
        && string.Equals(frame.HtmlTag?.TryGetAttribute("loading")?.Trim(), "lazy", StringComparison.OrdinalIgnoreCase);

    private bool IsNearViewport(CssBoxFrame frame)
    {
        if (PeachBrackets.Html.Updates.CursorQueries.ContentRectOf(_container, frame) is not { Page: 0 } where)
            return true;

        var viewport = Viewport;
        var margin = LazyFrameDistancePixels * 0.75;
        return where.Content.Bottom >= viewport.Y - margin && where.Content.Y <= viewport.Bottom + margin;
    }

    /// <summary>
    /// Loads the <c>loading=lazy</c> iframes of a screen document that the viewport (<see cref="SetViewport"/>) has come near since they were left unloaded, and lays them out. A lazy frame whose
    /// page is more than about 1250 CSS pixels from the viewport is not fetched when the document is laid out; a host that scrolls calls this after <see cref="SetViewport"/> to load the ones now in
    /// reach. A document with scripts loads every frame when the scripts run, so this has nothing to do for it.
    /// </summary>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text; nothing is drawn on it</param>
    /// <returns>the regions of the frames that were loaded, to paint again; empty when none was</returns>
    /// <exception cref="ArgumentNullException"><paramref name="measuringCanvas"/> is null</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public async ValueTask<IReadOnlyList<DirtyRegion>> LoadDeferredFramesAsync(Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(measuringCanvas);
        _ = Pages;
        var deferred = _frames.Where(f => f.Value.Source == "deferred").Select(f => f.Key).ToList();
        if (deferred.Count == 0)
            return [];

        await LoadFramesAsync(measuringCanvas);
        var fragmentainers = _container.FragmentTree?.Fragmentainers ?? [];
        var regions = new List<DirtyRegion>();
        foreach (var frame in deferred)
        {
            if (_frames.TryGetValue(frame, out var now) && now.Source != "deferred" && PeachBrackets.Html.Updates.StyleUpdater.BoxRegionOf(_container, frame, fragmentainers) is { } region)
                regions.Add(region);
        }

        return regions;
    }

    /// <summary>Whether a lazy iframe is still waiting for the viewport to come near (see <see cref="LoadDeferredFramesAsync"/>).</summary>
    public bool HasDeferredFrames => _frames.Values.Any(f => f.Source == "deferred");

    // What the frame shows: its srcdoc (a document with the address of its embedder's base), or the page its src names. Null when it shows nothing
    // (no attributes, about:blank, javascript:, an address that is an ancestor's).
    private (Uri? Address, string Key, string? Html, PeachBrackets.Dom.Document? Live)? ResolveFrameSource(CssBoxFrame frame)
    {
        if (frame.HtmlTag is not { } tag)
            return null;

        var baseAddress = _container.DocumentBaseUri;
        // The document a script holds for the frame is the frame as the page's scripts have it, so it wins over the source: it is laid out as it is, live.
        if (tag.Node is { } element && _container.FrameDocuments.TryGetValue(element, out var live))
            return (live.Address ?? baseAddress, FormattableString.Invariant($"live|{live.Document.Version}|{live.Document.LayoutVersion}"), null, live.Document);

        if (tag.TryGetAttribute("srcdoc") is { } srcdoc)
            return (baseAddress, "about:srcdoc", srcdoc, null);

        if (tag.TryGetAttribute("src") is not { Length: > 0 } src)
            return null;

        var trimmed = src.Trim();
        if (trimmed.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
            return null;

        if (PeachBrackets.Html.Utils.CommonUtils.ResolveAgainstDocumentBase(_container, trimmed) is not { IsAbsoluteUri: true } address)
            return null;

        var withoutFragment = address.GetLeftPart(UriPartial.Query);
        if (_options!.FrameAncestors.Any(a => string.Equals(a, withoutFragment, StringComparison.Ordinal))
            || (baseAddress is { IsAbsoluteUri: true } && string.Equals(baseAddress.GetLeftPart(UriPartial.Query), withoutFragment, StringComparison.Ordinal)))
        {
            return null;
        }

        if (address.Scheme.Equals("data", StringComparison.OrdinalIgnoreCase))
        {
            if (!DataUri.TryDecode(address.OriginalString, out var mime, out var bytes) || !(mime.Length == 0 || mime.Contains("html", StringComparison.OrdinalIgnoreCase) || mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase)))
                return null;

            return (address, address.AbsoluteUri, System.Text.Encoding.UTF8.GetString(bytes), null);
        }

        return (address, address.AbsoluteUri, null, null);
    }

    private sealed record FrameRead(string Html, Dictionary<string, string[]>? Headers, Uri? FinalAddress);

    private async ValueTask<FrameRead?> ReadFrameHtmlAsync(Uri address)
    {
        var response = await _renderContext.GetResourceStream(address);
        if (response?.ResourceStream is not { } stream)
            return null;

        using (stream)
        using (var reader = new StreamReader(stream))
            return new FrameRead(await reader.ReadToEndAsync(), response.ResponseHeaders, response.FinalAddress);
    }

    // The Content Security Policies of this document: those of its response and of its meta elements.
    private PeachBrackets.Security.ContentSecurityPolicyList EmbedderPolicy(HtmlDocumentOptions options) => _container.GetContentSecurityPolicy();

    /// <summary>The Content Security Policies that govern this document: its response's (<see cref="HtmlDocumentOptions.ResponseHeaders"/>) and its <c>meta</c> elements'.</summary>
    public PeachBrackets.Security.ContentSecurityPolicyList ContentSecurityPolicy => _options is null ? PeachBrackets.Security.ContentSecurityPolicyList.Empty : EmbedderPolicy(_options);

    // The origins of the documents a frame of this document is inside: this one, and those around it.
    private IReadOnlyList<string?> FrameAncestorOrigins(HtmlDocumentOptions options)
    {
        var addresses = options.FrameAncestors.ToList();
        if (_container.DocumentBaseUri is { IsAbsoluteUri: true } self)
            addresses.Add(self.GetLeftPart(UriPartial.Query));

        return PeachBrackets.Html.Frames.FrameEmbedding.OriginsOf(addresses);
    }

    // The pointer is over a frame: the document the frame shows, and where on this page (the frame's content box) its own page 0 begins.
    private (HtmlDocument Child, int Page, double X, double Y)? FrameHit(int pageIndex, double x, double y)
    {
        if (_frames.Count == 0)
            return null;

        var fragmentainers = _container.FragmentTree?.Fragmentainers ?? [];
        if ((uint)pageIndex >= (uint)fragmentainers.Count
            || PeachBrackets.Html.Updates.CursorQueries.FrameAt(_container, fragmentainers[pageIndex], x, y) is not { } frame
            || ContentOfFrame(frame) is not { } child
            || PeachBrackets.Html.Updates.CursorQueries.ContentRectOf(_container, frame) is not { } where
            || where.Page != pageIndex
            || !where.Content.Contains(x, y))
        {
            return null;
        }

        return (child, pageIndex, where.Content.X, where.Content.Y - _frames[frame].ScrollY);
    }

    // Where a frame's document is on this one: its page and the corner of the frame's content box.
    private (int Page, double X, double Y)? OriginOfFrameDocument(HtmlDocument child)
    {
        foreach (var (frame, content) in _frames)
        {
            if (ReferenceEquals(content.Document, child) && PeachBrackets.Html.Updates.CursorQueries.ContentRectOf(_container, frame) is { } where)
                return (where.Page, where.Content.X, where.Content.Y - content.ScrollY);
        }

        return null;
    }

    // The regions a frame's document says are dirty, on this document's page.
    private void AddFrameRegions(HtmlDocument child, PeachBrackets.Updates.UpdateResult result, List<PeachBrackets.Updates.DirtyRegion> into)
    {
        if (OriginOfFrameDocument(child) is not { } origin)
            return;

        foreach (var region in result.DirtyRegions)
            into.Add(new PeachBrackets.Updates.DirtyRegion(origin.Page, new Rect(region.Bounds.X + origin.X, region.Bounds.Y + origin.Y, region.Bounds.Width, region.Bounds.Height)));
    }

    private HtmlDocument? _pointerFrame;

    // The frame's document an element belongs to, when it is not this one's: what a call about the element is handed on to.
    private HtmlDocument? ChildFor(DocumentElement element)
    {
        if (element.Owner is not { } owner || ReferenceEquals(owner, this) || _frames.Count == 0)
            return null;

        foreach (var content in _frames.Values)
        {
            if (content.Document is { } child && (ReferenceEquals(child, owner) || child.ChildFor(element) is not null))
                return child;
        }

        return null;
    }

    // What a frame's document says changed, as this document's regions.
    private PeachBrackets.Updates.UpdateResult FromFrame(HtmlDocument child, PeachBrackets.Updates.UpdateResult result)
    {
        var regions = new List<PeachBrackets.Updates.DirtyRegion>();
        AddFrameRegions(child, result, regions);
        return result with { DirtyRegions = regions };
    }

    private IReadOnlyList<DirtyRegion> FromRegions(HtmlDocument child, IReadOnlyList<DirtyRegion> regions)
    {
        var moved = new List<DirtyRegion>();
        AddFrameRegions(child, new UpdateResult(true, null, regions), moved);
        return moved;
    }

    private async ValueTask<PeachBrackets.Updates.UpdateResult> FromFrameAsync(HtmlDocument child, ValueTask<PeachBrackets.Updates.UpdateResult> result) =>
        FromFrame(child, await result);

    private async ValueTask<PeachBrackets.Updates.UpdateResult> SetPointerStateInFramesAsync(int pageIndex, double x, double y, bool pressed, Canvas measuringCanvas)
    {
        var hit = FrameHit(pageIndex, x, y);
        var regions = new List<PeachBrackets.Updates.DirtyRegion>();
        var applied = false;

        // The pointer left the frame it was over (or moved to another): that page no longer has :hover or :active.
        if (_pointerFrame is { } previous && (hit is null || !ReferenceEquals(previous, hit.Value.Child)))
        {
            var cleared = await previous.ClearPointerStateAsync(measuringCanvas);
            applied |= cleared.Applied;
            AddFrameRegions(previous, cleared, regions);
            _pointerFrame = null;
        }

        if (hit is { } over)
        {
            var inside = await over.Child.SetPointerStateAsync(0, x - over.X, y - over.Y, pressed, measuringCanvas);
            applied |= inside.Applied;
            AddFrameRegions(over.Child, inside, regions);
            _pointerFrame = over.Child;
        }

        var own = await SetPointerStateCoreAsync(pageIndex, x, y, pressed, measuringCanvas);
        if (regions.Count == 0 && !applied)
            return own;

        return own with { Applied = own.Applied || applied, DirtyRegions = [.. own.DirtyRegions, .. regions] };
    }

    private async ValueTask<PeachBrackets.Updates.UpdateResult> ClearPointerStateInFramesAsync(Canvas measuringCanvas)
    {
        var regions = new List<PeachBrackets.Updates.DirtyRegion>();
        var applied = false;
        if (_pointerFrame is { } previous)
        {
            _pointerFrame = null;
            var cleared = await previous.ClearPointerStateAsync(measuringCanvas);
            applied = cleared.Applied;
            AddFrameRegions(previous, cleared, regions);
        }

        var own = await ClearPointerStateCoreAsync(measuringCanvas);
        return regions.Count == 0 && !applied ? own : own with { Applied = own.Applied || applied, DirtyRegions = [.. own.DirtyRegions, .. regions] };
    }

    // The links of the pages the frames show, on the page the frame is on: what a host follows on a click, and a PDF carries.
    private DocumentAnnotations WithFrameLinks(DocumentAnnotations own)
    {
        if (_frames.Count == 0)
            return own;

        List<PeachBrackets.Annotations.PageLink>? extra = null;
        foreach (var (frame, content) in _frames)
        {
            if (content.Document is not { } child || PeachBrackets.Html.Updates.CursorQueries.ContentRectOf(_container, frame) is not { } where)
                continue;

            foreach (var link in child.Annotations.Links)
            {
                // An address names something outside the page; a link to an anchor leads to a place in the frame's own page, which this one cannot scroll to.
                if (link.Uri is null)
                    continue;

                // Where the link is on this page: moved by the frame's scroll, and only the part the frame shows can be clicked.
                var (dx, dy) = (where.Content.X, where.Content.Y - content.ScrollY);
                var shown = Intersect(new Rect(link.Bounds.X + dx, link.Bounds.Y + dy, link.Bounds.Width, link.Bounds.Height), where.Content);
                if (shown is not { } visible)
                    continue;

                (extra ??= []).Add(new PeachBrackets.Annotations.PageLink
                {
                    PageIndex = where.Page,
                    Bounds = visible,
                    Quad = link.Quad?.Select(p => new PaintPoint(p.X + dx, p.Y + dy)).ToArray(),
                    Uri = link.Uri,
                    Source = link.Source,
                });
            }
        }

        return extra is null ? own : new DocumentAnnotations
        {
            Links = [.. own.Links, .. extra],
            Bookmarks = own.Bookmarks,
            FormFields = own.FormFields,
            Annotations = own.Annotations,
            PageLabels = own.PageLabels,
        };
    }

    private static Rect? Intersect(Rect a, Rect b)
    {
        var (left, top) = (Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        var (right, bottom) = (Math.Min(a.X + a.Width, b.X + b.Width), Math.Min(a.Y + a.Height, b.Y + b.Height));
        return right > left && bottom > top ? new Rect(left, top, right - left, bottom - top) : null;
    }

    // ---- scrolling the page a frame shows ----------------------------------------------------------------------------------------------------------------
    // A frame's page is a surface of its own that is as tall as its content and shown through the frame: the frame scrolls it, as the host scrolls a top-level page. The frame's
    // box is the scroll container a host is given for it, so the calls a host makes for any container (ScrollBy, GetScrollMetrics...) land here when the element is a frame.

    private (CssBoxFrame Frame, FrameContent Content, Rect Port, int Page)? FrameScrollerOf(DocumentElement element)
    {
        if (element.Box is not CssBoxFrame frame || !_frames.TryGetValue(frame, out var content) || content.Document is null
            || PeachBrackets.Html.Updates.CursorQueries.ContentRectOf(_container, frame) is not { } where)
        {
            return null;
        }

        return (frame, content, where.Content, where.Page);
    }

    private static double MaxFrameScroll(FrameContent content, Rect port) => Math.Max(0, content.Document!.GetContentHeight(0) - port.Height);

    private ScrollMetrics? FrameScrollMetrics(DocumentElement element)
    {
        if (FrameScrollerOf(element) is not { } scroller)
            return null;

        var max = MaxFrameScroll(scroller.Content, scroller.Port);
        return max > 0 ? new ScrollMetrics(0, scroller.Content.ScrollY, 0, max, scroller.Port, scroller.Port.Width, scroller.Port.Height + max) : null;
    }

    private IReadOnlyList<DirtyRegion> ScrollFrameTo(DocumentElement element, double y)
    {
        if (FrameScrollerOf(element) is not { } scroller || double.IsNaN(y))
            return [];

        var target = Math.Clamp(y, 0, MaxFrameScroll(scroller.Content, scroller.Port));
        if (target == scroller.Content.ScrollY)
            return [];

        scroller.Content.ScrollY = target;
        var child = scroller.Content.Document!;
        child.SetViewport(new Rect(0, target, child.Viewport.Width, child.Viewport.Height));

        // What was recorded for the old places (links) is stale.
        _textRuns = null;
        _annotations = null;
        return [new DirtyRegion(scroller.Page, scroller.Port)];
    }

    // A frame whose page can scroll the way asked: a wheel turn over it goes to the page in it before the page around.
    private DocumentElement? FrameScrollerFor(CssBoxFrame frame, double dx, double dy)
    {
        if (dx != 0 && dy == 0)
            return null;

        var element = Wrap(frame);
        if (FrameScrollMetrics(element) is not { } metrics)
            return null;

        return dy == 0 || (dy > 0 ? metrics.Y < metrics.MaxY : metrics.Y > 0) ? element : null;
    }

    private DocumentElement? GetScrollContainerInFrames(int pageIndex, double x, double y, double dx, double dy)
    {
        if (FrameHit(pageIndex, x, y) is not { } hit)
            return null;

        // What the page in the frame holds that scrolls comes first; then the page itself; the page around is asked by the caller.
        if (hit.Child.GetScrollContainerAt(0, x - hit.X, y - hit.Y, dx, dy) is { } inner)
            return inner;

        var fragmentainers = _container.FragmentTree?.Fragmentainers ?? [];
        return PeachBrackets.Html.Updates.CursorQueries.FrameAt(_container, fragmentainers[pageIndex], x, y) is { } frame ? FrameScrollerFor(frame, dx, dy) : null;
    }

    // ---- focus ---------------------------------------------------------------------------------------------------------------------------------------------
    // The focus is in one document at a time: this one, or the page of a frame. A frame is not a tab stop of its own; Tab goes into its page and, past the last stop there,
    // on to what follows the frame.

    private HtmlDocument? _focusFrame;

    private UpdateResult MergeFrameResult(UpdateResult own, bool applied, List<DirtyRegion> regions) =>
        regions.Count == 0 && !applied ? own : own with { Applied = own.Applied || applied, DirtyRegions = [.. own.DirtyRegions, .. regions] };

    private async ValueTask<UpdateResult> SetFocusInFramesAsync(DocumentElement? element, bool focusVisible, Canvas measuringCanvas)
    {
        var regions = new List<DirtyRegion>();
        var applied = false;
        var target = element is not null ? ChildFor(element) : null;

        // The focus leaves the frame it was in unless it stays there.
        if (_focusFrame is { } previous && !ReferenceEquals(previous, target))
        {
            _focusFrame = null;
            var cleared = await previous.SetFocusAsync(null, false, measuringCanvas);
            applied |= cleared.Applied;
            AddFrameRegions(previous, cleared, regions);
        }

        if (target is not null)
        {
            var inside = await target.SetFocusAsync(element, focusVisible, measuringCanvas);
            applied |= inside.Applied;
            AddFrameRegions(target, inside, regions);
            _focusFrame = target;
            regions.AddRange(RevealFocusInFrame(target));

            // What was focused in this document is not any longer.
            return MergeFrameResult(await SetFocusCoreAsync(null, false, measuringCanvas), applied, regions);
        }

        return MergeFrameResult(await SetFocusCoreAsync(element, focusVisible, measuringCanvas), applied, regions);
    }

    // The page of a frame scrolls so the element that has the focus in it is shown.
    private IReadOnlyList<DirtyRegion> RevealFocusInFrame(HtmlDocument child)
    {
        if (child.FocusedNode is not { } node || node.Bounds.Count == 0)
            return [];

        var frame = _frames.FirstOrDefault(f => ReferenceEquals(f.Value.Document, child)).Key;
        if (frame is null || !_frames.TryGetValue(frame, out var content) || PeachBrackets.Html.Updates.CursorQueries.ContentRectOf(_container, frame) is not { } where)
            return [];

        var bounds = node.Bounds[0].Bounds;
        var top = bounds.Y;
        var bottom = bounds.Y + bounds.Height;
        var target = content.ScrollY;
        if (bottom > content.ScrollY + where.Content.Height)
            target = bottom - where.Content.Height;
        if (top < target)
            target = top;

        return target == content.ScrollY ? [] : ScrollFrameTo(Wrap(frame), target);
    }

    // A tab stop of this document: a node of the accessibility tree, or a frame (which has no node: it is not what Tab ends on, but where the sequence goes into its page).
    private sealed record FocusStop(AccessibilityNode? Node, CssBoxFrame? Frame, PeachBrackets.Dom.Element Element, int TabIndex);

    // The tab stops with the frames among them, as the tree orders its own: a positive tabindex first, lowest first, then the rest in document order.
    private List<FocusStop> StopsWithFrames(AccessibilityTree tree)
    {
        var stops = new List<FocusStop>();
        foreach (var node in tree.Nodes)
        {
            if (node.IsFocusable && (node.TabIndex ?? 0) >= 0 && _container.ElementOfAccessibilityId(node.Id) is { } element)
                stops.Add(new FocusStop(node, null, element, node.TabIndex ?? 0));
        }

        foreach (var (frame, content) in _frames)
        {
            if (content.Document is null || frame.HtmlTag?.Node is not { } element)
                continue;

            var tab = int.TryParse(frame.HtmlTag.TryGetAttribute("tabindex"), out var given) ? given : 0;
            if (tab >= 0)
                stops.Add(new FocusStop(null, frame, element, tab));
        }

        static int InDocumentOrder(FocusStop a, FocusStop b) =>
            ReferenceEquals(a.Element, b.Element) ? 0 : (a.Element.CompareDocumentPosition(b.Element) & 4) != 0 ? -1 : 1;

        var positive = stops.Where(s => s.TabIndex > 0).ToList();
        positive.Sort((a, b) => a.TabIndex != b.TabIndex ? a.TabIndex.CompareTo(b.TabIndex) : InDocumentOrder(a, b));
        var rest = stops.Where(s => s.TabIndex == 0).ToList();
        rest.Sort(InDocumentOrder);
        return [.. positive, .. rest];
    }

    private async ValueTask<FocusMoveResult> MoveFocusInFramesAsync(bool forward, Canvas measuringCanvas)
    {
        var tree = GetAccessibilityTree();
        var order = StopsWithFrames(tree);
        var regions = new List<DirtyRegion>();
        var applied = false;

        // Where the sequence is: on the frame the focus has just come out of, or on the stop of this document that has it; none is the start.
        var at = -1;
        if (_focusFrame is { } held)
        {
            var moved = await held.MoveFocusAsync(forward, measuringCanvas);
            applied |= moved.Update.Applied;
            AddFrameRegions(held, moved.Update, regions);
            if (!moved.LeftDocument)
            {
                regions.AddRange(RevealFocusInFrame(held));
                return new FocusMoveResult(moved.Node, false, new UpdateResult(applied, null, regions));
            }

            _focusFrame = null;
            at = order.FindIndex(s => s.Frame is not null && ReferenceEquals(ContentOfFrame(s.Frame), held));
        }
        else if (FocusedNode is { } focused)
        {
            at = order.FindIndex(s => ReferenceEquals(s.Node, focused));
        }

        while (true)
        {
            var index = at < 0 ? (forward ? 0 : order.Count - 1) : at + (forward ? 1 : -1);
            if ((uint)index >= (uint)order.Count)
            {
                var left = MergeFrameResult(await SetFocusCoreAsync(null, false, measuringCanvas), applied, regions);
                return new FocusMoveResult(null, true, left);
            }

            var stop = order[index];
            if (stop.Frame is { } frame && ContentOfFrame(frame) is { } child)
            {
                // Tab enters the page in the frame; a page with nothing to focus is passed over.
                var entered = await child.MoveFocusAsync(forward, measuringCanvas);
                if (entered.LeftDocument)
                {
                    at = index;
                    continue;
                }

                applied |= entered.Update.Applied;
                AddFrameRegions(child, entered.Update, regions);
                _focusFrame = child;
                regions.AddRange(RevealFocusInFrame(child));

                // What was focused here gives it up.
                var own = await SetFocusCoreAsync(null, false, measuringCanvas);
                return new FocusMoveResult(entered.Node, false, MergeFrameResult(own, applied, regions));
            }

            var result = await FocusAsync(stop.Node!, focusVisible: true, measuringCanvas);
            return new FocusMoveResult(stop.Node, false, MergeFrameResult(result, applied, regions));
        }
    }

    private void ReleaseFrame(FrameContent content)
    {
        if (ReferenceEquals(content.Document, _pointerFrame))
            _pointerFrame = null;
        if (ReferenceEquals(content.Document, _focusFrame))
            _focusFrame = null;

        content.Document?.Dispose();
    }

    private void DisposeFrames()
    {
        foreach (var content in _frames.Values)
            ReleaseFrame(content);

        _frames.Clear();
    }
}
