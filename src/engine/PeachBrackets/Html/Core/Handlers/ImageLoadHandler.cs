// "Therefore those skilled at the unorthodox
// are infinite as heaven and earth,
// inexhaustible as the great rivers.
// When they come to an end,
// they begin again,
// like the days and months;
// they die and are reborn,
// like the four seasons."
// 
// - Sun Tsu,
// "The Art of War"

using MimeKit;
using PeachPDF;
using PeachDrawing.Core;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using PeachBrackets.Svg;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace PeachBrackets.Html.Handlers
{
    /// <summary>
    /// Handler for all loading image logic.<br/>
    /// <p>
    /// Loading by file path.<br/>
    /// Loading by URI.<br/>
    /// </p>
    /// </summary>
    /// <remarks>
    /// <para>
    /// Supports sync and async image loading.
    /// </para>
    /// <para>
    /// A successfully resolved image or SVG document is cached on the owning <see cref="HtmlContainerInt"/>
    /// keyed by resolved source URI (see <see cref="SetImageFromUrl"/>), so it outlives this handler and is
    /// shared with any other handler loading the same source this render. Disposing this handler only
    /// releases its own fetch stream, never the resolved resource itself.
    /// </para>
    /// </remarks>
    internal sealed class ImageLoadHandler : IDisposable
    {
        #region Fields and Consts

        /// <summary>
        /// the container of the html to handle load image for
        /// </summary>
        private readonly HtmlContainerInt _htmlContainer;

        /// <summary>
        /// The resource stream the image was decoded from; disposed when the handler is released.
        /// </summary>
        private Stream? _imageStream;

        /// <summary>
        /// is the handler has been disposed
        /// </summary>
        private bool _disposed;

        /// <summary>
        /// True if the src's file extension suggests an SVG image - computed once up front from the
        /// original source string, before any URI resolution, and reused across the file/network paths.
        /// </summary>
        private bool _srcHintsSvg;

        #endregion


        /// <summary>
        /// Init.
        /// </summary>
        /// <param name="htmlContainer">the container of the html to handle load image for</param>
        public ImageLoadHandler(HtmlContainerInt htmlContainer)
        {
            ArgumentNullException.ThrowIfNull(htmlContainer);

            _htmlContainer = htmlContainer;
        }

        /// <summary>
        /// the image instance of the loaded image
        /// </summary>
        /// <summary>The address the image was finally read from when its request was redirected, as the resource loader reported it.</summary>
        public Uri? FinalAddress { get; private set; }

        /// <summary>The image; a blank of its size in its place while an image of another origin is left out of what is painted (see <see cref="PeachBrackets.Html.Paint.CrossOriginPaint"/>).</summary>
        public Image? Image
        {
            get => Hidden ? BlankImage() : _image;
            private set => _image = value;
        }

        private Image? _image;
        private SvgDocument? _svgDocument;
        private Image? _blank;

        /// <summary>Whether the image was read from another origin than the document's.</summary>
        public bool CrossOrigin { get; private set; }

        private bool Hidden => CrossOrigin && (_htmlContainer.HideCrossOriginImages || PeachBrackets.Html.Paint.CrossOriginPaint.Hiding) && (_image is not null || _svgDocument is not null);

        private Image? BlankImage()
        {
            if (_blank is not null)
                return _blank;

            var (width, height) = _image is not null
                ? ((int)_image.Width, (int)_image.Height)
                : ((int)(_svgDocument?.Width ?? _svgDocument?.ViewBox?.Width ?? 150), (int)(_svgDocument?.Height ?? _svgDocument?.ViewBox?.Height ?? 150));
            return _blank = _htmlContainer.RenderContext.ImageFromStream(new MemoryStream(BlankPng.Create(width, height)));
        }

        /// <summary>
        /// the parsed SVG scene graph, set instead of <see cref="Image"/> when the source was detected
        /// to be an SVG image (by file extension or <c>Content-Type: image/svg+xml</c>).
        /// </summary>
        public SvgDocument? SvgDocument
        {
            get => Hidden ? null : _svgDocument;
            private set => _svgDocument = value;
        }

        /// <summary>
        /// Set image of this image box by analyzing the src attribute.<br/>
        /// Load the image from inline base64 encoded string.<br/>
        /// Or from calling property/method on the bridge object that returns image or URL to image.<br/>
        /// Or from file path<br/>
        /// Or from URI.
        /// </summary>
        /// <remarks>
        /// File path and URI image loading is executed async and after finishing calling <see cref="ImageLoadComplete"/>
        /// on the main thread and not thread-pool.
        /// </remarks>
        /// <param name="src">the source of the image to load</param>
        /// <returns>the image object (null if failed)</returns>
        public async ValueTask LoadImage(string src)
        {
            try
            {
                if (!string.IsNullOrEmpty(src))
                {
                    _srcHintsSvg = src.Split('?', '#')[0].EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
                        || src.StartsWith("data:image/svg+xml", StringComparison.OrdinalIgnoreCase);
                    await SetImageFromPath(src);
                }
                else
                {
                    ImageLoadComplete();
                }
            }
            catch (Exception ex) when (ex is not SynchronousOnlyViolationException)
            {
                // Runs before the throw, and so does run - the render is about to abort, but this
                // handler's own completion state is left consistent for anything already awaiting it.
                ImageLoadComplete();

                throw _htmlContainer.RenderError(HtmlRenderErrorType.Image, "Exception in handling image source", ex);
            }
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            _disposed = true;
            ReleaseObjects();
        }


        #region Private methods

        /// <summary>
        /// Load image from path of image file or URL. The source is resolved to an absolute URI against
        /// the document base (a <c>&lt;base href&gt;</c> element or the adapter's base URI, which defaults
        /// to the current working directory as a <c>file:</c> URI) and then fetched through the network
        /// loader — local files are served by <c>Network.FileUriNetworkLoader</c> exactly like a
        /// remote resource, so there is no separate file-system code path.
        /// </summary>
        /// <param name="path">the file path or uri to load image from</param>
        private async ValueTask SetImageFromPath(string path)
        {
            var uri = CommonUtils.ResolveAgainstDocumentBase(_htmlContainer, path);

            if (uri is not { IsAbsoluteUri: true })
            {
                // An unresolvable source (e.g. a malformed URL) is skipped gracefully - a broken image
                // shows nothing rather than aborting the whole render - matching how a missing resource is
                // already handled downstream.
                ImageLoadComplete();
                return;
            }

            await SetImageFromUrl(uri);
        }

        private async ValueTask LoadImageFromStream(Stream stream, bool isSvg, Uri source)
        {
            if (isSvg)
            {
                await LoadSvgFromStream(stream, source);
                return;
            }

            try
            {
                if (stream is MemoryStream { Position: 0 } whole && whole.TryGetBuffer(out var buffer) && buffer.Offset == 0 && buffer.Count == buffer.Array!.Length)
                {
                    Image = ImageColorSources.Decode(_htmlContainer.RenderContext, buffer.Array);
                }
                else
                {
                    using var copy = new MemoryStream();
                    await stream.CopyToAsync(copy);
                    Image = ImageColorSources.Decode(_htmlContainer.RenderContext, copy.ToArray());
                }
            }
            catch (InvalidOperationException)
            {
                Image = null;
            }
        }

        /// <summary>
        /// Parses an SVG image eagerly (unlike raster images, which <see cref="RenderContext.ImageFromStream"/>
        /// reads lazily) into <see cref="SvgDocument"/>, via a standalone XML parse
        /// (<see cref="XElementSvgSourceNode"/>) rather than the HTML tokenizer, since a fetched SVG
        /// resource is expected to be a standalone, well-formed XML document.
        /// </summary>
        private async ValueTask LoadSvgFromStream(Stream stream, Uri source)
        {
            try
            {
                var xdoc = XDocument.Load(stream);

                if (xdoc.Root is not null)
                {
                    // A standalone SVG's styling is its own: build an SVG-local CssData from its <style>
                    // elements (host-document CSS does not apply here) and cascade custom properties for
                    // var(), then match through the full CSS engine like inline SVG does.
                    var root = xdoc.Root;
                    var cssData = SvgCssStyling.BuildStyleData(SvgCssStyling.CollectStyleText(root), _htmlContainer.RenderContext);

                    // Honor the SVG's own @property registrations (initial-value/inherits/syntax) when
                    // resolving var() in its styling — the standalone analogue of the HTML cascade's registry.
                    IReadOnlyDictionary<string, RegisteredProperty>? registered = null;
                    CssVarResolver.VarContext? varContext = null;
                    if (cssData is not null)
                    {
                        var valueParser = new CssValueParser(_htmlContainer.RenderContext);
                        registered = RegisteredProperty.BuildRegistry(cssData, valueParser);
                        if (registered.Count > 0)
                            varContext = new CssVarResolver.VarContext(registered, valueParser);
                        SvgCssStyling.CascadeCustomProperties(root, cssData, "print", registered);
                    }

                    var sourceNode = new XElementSvgSourceNode(root, root, cssData, "print", varContext);

                    // Fetch any network/file <image> hrefs, resolving relative ones against the SVG's own
                    // URL (source), so <image href="foo.png"> inside a fetched x.svg loads from the SVG's
                    // location — the same rule fetched stylesheets use for their own relative references.
                    var prefetchedImages = await SvgTreeBuilder.PrefetchImageResourcesAsync(sourceNode, _htmlContainer, source);

                    var paletteValues = cssData is null ? null : RegisteredFontPalette.BuildRegistry(cssData, new CssValueParser(_htmlContainer.RenderContext));
                    var featureValues = cssData is null ? null : RegisteredFontFeatureValues.BuildRegistry(cssData);

                    SvgDocument = SvgTreeBuilder.Build(sourceNode, _htmlContainer.RenderContext, prefetchedImages: prefetchedImages,
                        fontPaletteValues: paletteValues, fontFeatureValues: featureValues);

                    // Without a viewBox and a width and height, the viewport a percentage resolves against is the area the image is drawn into, which
                    // replaces whatever size the document does state (a document with no viewBox has nothing to scale its content by).
                    if (SvgDocument.ViewBox is null && (SvgDocument.Width is null || SvgDocument.Height is null))
                    {
                        var renderContext = _htmlContainer.RenderContext;
                        SvgDocument.ViewportRebuilder = (widthPx, heightPx) =>
                        {
                            var sizedRoot = new XElement(root);
                            sizedRoot.SetAttributeValue("width", FormattableString.Invariant($"{widthPx}px"));
                            sizedRoot.SetAttributeValue("height", FormattableString.Invariant($"{heightPx}px"));
                            return SvgTreeBuilder.Build(new XElementSvgSourceNode(sizedRoot, sizedRoot, cssData, "print", varContext), renderContext,
                                prefetchedImages: prefetchedImages, fontPaletteValues: paletteValues, fontFeatureValues: featureValues);
                        };
                    }

                    // A document a clock plays shows its animations: the image is built again for each moment, as the frames of a GIF are.
                    if (_htmlContainer.AnimationsEnabled)
                    {
                        SvgDocument.Player = StandaloneSvgPlayer.TryCreate(root, cssData, varContext, _htmlContainer.RenderContext, prefetchedImages, paletteValues, featureValues, SvgDocument);
                    }
                }
            }
            catch (XmlException ex)
            {
                // Same: runs before the throw, so a malformed document does not leave a half-built one
                // behind on a handler the render abort might not tear down.
                SvgDocument = null;

                throw _htmlContainer.RenderError(HtmlRenderErrorType.Image, "Failed to parse SVG image", ex);
            }
        }

        /// <summary>
        /// Fetch the image from the given absolute URI through the network loader (which serves
        /// <c>file:</c>, <c>data:</c>, HTTP and archive resources uniformly) and decode it. SVG is
        /// detected from the source extension or a <c>Content-Type: image/svg+xml</c> response header.
        /// </summary>
        /// <remarks>
        /// Resolved resources are cached on <see cref="_htmlContainer"/> keyed by <paramref name="source"/>'s
        /// resolved absolute URI, so a source referenced by more than one element (repeated <c>&lt;img&gt;</c>
        /// tags, an <c>&lt;object&gt;</c>, a <c>background-image</c>) is fetched and decoded only once per
        /// render - see <see cref="HtmlContainerInt.CacheResolvedImageResource"/>. A cached resource is
        /// owned by the container, not this handler, so it is never disposed by <see cref="ReleaseObjects"/>.
        /// </remarks>
        private async ValueTask SetImageFromUrl(Uri source)
        {
            var cacheKey = source.AbsoluteUri;
            using var imageActivity = EngineTelemetry.Source.StartActivity("image.load");
            imageActivity?.SetTag("url", cacheKey);
            if (_htmlContainer.TryGetResolvedImageResource(cacheKey, out var cached))
            {
                Image = cached.Image;
                SvgDocument = cached.SvgDocument;
                FinalAddress = _htmlContainer.GetResolvedImageFinalAddress(cacheKey);
                CrossOrigin = (cached.Image is not null || cached.SvgDocument is not null) && IsCrossOrigin(FinalAddress ?? source);
                ImageLoadComplete();
                return;
            }

            // The document's policy (img-src) may refuse the address; a refused picture is a picture that did not load.
            if (!_htmlContainer.MayLoad("img-src", source))
            {
                ImageLoadComplete();
                return;
            }

            var networkResponse = await AsyncGuard.Require(_htmlContainer.RenderContext.GetResourceStream(source), _htmlContainer.SynchronousOnly, "load the image", source.AbsoluteUri);

            // A response of another origin that opts out of being used here (Cross-Origin-Resource-Policy), or does not opt in under the document's
            // embedder policy, is not shown. (An image fetched with CORS is exempt in the standard; the handler does not tell the two apart.)
            if (networkResponse?.ResourceStream is not null && _htmlContainer.DocumentBaseUri is { IsAbsoluteUri: true } requestor
                && !PeachBrackets.Security.CrossOriginPolicy.ResourceAllows(requestor, networkResponse.FinalAddress ?? source, networkResponse.ResponseHeaders, PeachBrackets.Security.CrossOriginPolicy.EmbedderOf(_htmlContainer.ResponseHeaders)))
            {
                networkResponse.ResourceStream.Dispose();
                ImageLoadComplete();
                return;
            }

            if (networkResponse?.ResourceStream is not null)
            {
                // A previous attempt (a fallback after a failed load) that left nothing usable has nothing to keep its stream open for.
                if (Image is null && SvgDocument is null) ReleaseObjects();

                _imageStream = networkResponse.ResourceStream;
                FinalAddress = networkResponse.FinalAddress;

                var contentTypeHintsSvg = networkResponse.ResponseHeaders?.TryGetValue("Content-Type", out var contentTypeValues) == true
                    && contentTypeValues.Select(ContentType.Parse).Any(ct => ct.IsMimeType("image", "svg+xml"));

                if (_disposed is false)
                {
                    await LoadImageFromStream(_imageStream, _srcHintsSvg || contentTypeHintsSvg, source);

                    // A picture drawn for a script may not show what the script could not read: an image of another origin keeps its size and shows nothing then (see
                    // CrossOriginPaint), and is the document's own the rest of the time.
                    CrossOrigin = (Image is not null || SvgDocument is not null) && IsCrossOrigin(FinalAddress ?? source);

                    if (Image is not null || SvgDocument is not null)
                    {
                        _htmlContainer.CacheResolvedImageResource(cacheKey, Image, SvgDocument, FinalAddress);
                    }
                }
            }

            ImageLoadComplete();
        }

        // Whether an address is of another origin than the document's (scheme, host and port). data:, blob: and file: addresses are not.
        private bool IsCrossOrigin(Uri source) => _htmlContainer.IsCrossOriginAddress(source);

        /// <summary>
        /// Flag image load complete and request refresh for re-layout and invalidate.
        /// </summary>
        private void ImageLoadComplete()
        {
            // can happen if some operation return after the handler was disposed
            if (_disposed)
                ReleaseObjects();
        }

        /// <summary>
        /// Release resources owned by this handler. The decoded <see cref="Image"/>/<see cref="SvgDocument"/>
        /// are never disposed here - once resolved they are owned by <see cref="_htmlContainer"/>'s
        /// resolved-resource cache (see <see cref="SetImageFromUrl"/>), which may be sharing them with
        /// other handlers for the same source.
        /// </summary>
        private void ReleaseObjects()
        {
            if (_imageStream == null) return;

            _imageStream.Dispose();
            _imageStream = null;
        }

        #endregion
    }
}