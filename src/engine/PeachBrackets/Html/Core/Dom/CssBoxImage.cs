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

using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Handlers;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using PeachBrackets.Svg;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// CSS box for image element.
    /// </summary>
    internal sealed class CssBoxImage : CssBox
    {
        /// <summary>
        /// the image word of this image box
        /// </summary>
        private readonly CssRectImage _imageWord;

        /// <summary>
        /// handler used for image loading by source
        /// </summary>
        private ImageLoadHandler? _imageLoadHandler;

        /// <summary>Whether the image was read from another origin than the document's, so a picture drawn for a script leaves it out.</summary>
        internal bool IsCrossOrigin => _imageLoadHandler?.CrossOrigin == true;

        /// <summary>
        /// the parsed SVG scene graph, set instead of <see cref="Image"/> when the src was detected to
        /// be an SVG image (by file extension or <c>Content-Type: image/svg+xml</c>).
        /// </summary>
        private SvgDocument? _svgDocument;

        /// <summary>
        /// True once this box's content was injected directly (<see cref="SetDecodedContent"/>), either
        /// as static bytes/markup already decoded at declarative-build time or as the resolved output of
        /// a dynamic content callback (<see cref="SetDynamicRasterContent"/>/<see cref="SetDynamicSvgContent"/>).
        /// <see cref="MeasureWordsSize"/> checks this before ever creating an <see cref="ImageLoadHandler"/> -
        /// a directly-injected box has no <c>src</c> to load from at all.
        /// </summary>
        private bool _contentInjectedDirectly;

        /// <summary>
        /// A pending declarative <c>Image(Func&lt;PdfSize,byte[]&gt;)</c> callback - resolved into a real
        /// <see cref="Image"/> the first time <see cref="MeasureWordsSize"/> runs, once this box's own
        /// definite size is known (see <see cref="TryResolveDefiniteSize"/>), then cleared so the callback
        /// never runs a second time. See <c>ContainerBuilder.Image(Func&lt;PdfSize,byte[]&gt;)</c>.
        /// </summary>
        private Func<Size, byte[]>? _dynamicRasterResolver;

        /// <summary>Same as <see cref="_dynamicRasterResolver"/>, for a declarative <c>Svg(Func&lt;PdfSize,string&gt;)</c> callback.</summary>
        private Func<Size, string>? _dynamicSvgResolver;

        /// <summary>
        /// Init.
        /// </summary>
        /// <param name="parent">the parent box of this box</param>
        /// <param name="tag">the html tag data of this box</param>
        public CssBoxImage(CssBox? parent, HtmlTag tag)
            : base(parent, tag)
        {
            _imageWord = new CssRectImage(this);
            Words.Add(_imageWord);
        }

        /// <summary>
        /// Get the image of this image box.
        /// </summary>
        public Image? Image => _imageWord.Image;

        public string ImageSource => SelectSource().Url;

        /// <summary>The address layout will load this image from, or null when it loads none (injected content, an <c>http</c>-free <c>content</c> image).</summary>
        internal string? PrefetchAddress =>
            _contentInjectedDirectly || Content != Keywords.Normal || _imageLoadHandler != null || string.IsNullOrWhiteSpace(SelectSource().Url) ? null : SelectSource().Url;

        private double _srcsetDensity = 1;
        private ResponsiveImageSelector.Selection? _selection;

        /// <summary>
        /// The src/srcset/&lt;picture&gt; selection, made once per box (see <see cref="ResponsiveImageSelector"/>).
        /// </summary>
        private (string Url, double Density) SelectSource()
        {
            _selection ??= ResponsiveImageSelector.Select(this);
            return (_selection.Chosen.Url, _selection.Chosen.Density);
        }

        /// <summary>
        /// Chooses the image again for the width the box was laid out at, and swaps the bitmap in when that is a sharper candidate than the
        /// one loaded. It never goes to a less dense candidate, and never changes the box: the density the natural size is divided by stays
        /// that of the <c>sizes</c> slot, so the bitmap changes and the size it is drawn at does not.
        /// </summary>
        /// <returns>whether the bitmap changed</returns>
        internal async ValueTask<bool> ReselectAsync()
        {
            if (_imageLoadHandler is null || _selection is null || _contentInjectedDirectly || _svgDocument is not null || Content != Keywords.Normal)
                return false;

            var unitsPerCssPx = Length.PointsPerPx * (HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0);
            var usedWidth = _imageWord.Width / unitsPerCssPx;
            if (usedWidth is not > 0) return false;

            var next = ResponsiveImageSelector.Select(this, usedWidth);
            var current = _selection.Chosen;
            if (next.Chosen.Url == current.Url) return false;

            // Compare against what the loaded candidate is worth at this width, which is not what it was worth when it was chosen.
            double? currentNow = null;
            foreach (var alternate in next.Alternates)
            {
                if (alternate.Url == current.Url) currentNow = alternate.EffectiveDensity;
            }

            if (currentNow is { } worth && next.Chosen.EffectiveDensity <= worth) return false;

            var handler = new ImageLoadHandler(HtmlContainer!);
            await handler.LoadImage(next.Chosen.Url);

            if (handler.Image is null || handler.SvgDocument is not null)
            {
                handler.Dispose();
                return false;
            }

            // Nothing else shows the image it replaces: let it go. Otherwise the retired handler owns the stream a cached image another box got by
            // a cache hit still reads from, so it lives until this box does.
            var retired = _imageLoadHandler;
            var previous = AbsoluteSource(current.Url);
            if (previous is not null && HtmlContainer!.TryEvictImage(previous, this))
                retired.Dispose();
            else
                (_retiredHandlers ??= []).Add(retired);

            _imageLoadHandler = handler;
            _imageWord.Image = handler.Image;
            _srcsetDensity = next.Chosen.Density;
            _selection = next;
            return true;
        }

        private List<ImageLoadHandler>? _retiredHandlers;

        private string? AbsoluteSource(string url) =>
            HtmlContainer is { } container && !string.IsNullOrEmpty(url) ? CommonUtils.ResolveAgainstDocumentBase(container, url)?.AbsoluteUri : null;

        /// <summary>Whether this box currently shows the image resolved to <paramref name="absoluteUri"/>.</summary>
        internal bool ShowsSource(string absoluteUri) =>
            _selection is { } selection && _imageWord.Image is not null && AbsoluteSource(selection.Chosen.Url) == absoluteUri;

        /// <summary>The most next-best srcset candidates tried after the chosen one cannot be loaded, before the <c>src</c>.</summary>
        private const int MaxFallbackCandidates = 3;

        /// <summary>
        /// Loads the selected source; when it cannot be loaded (a missing file, a refused request, bytes no decoder reads) tries the next-best
        /// candidates, up to <see cref="MaxFallbackCandidates"/>, then the <c>src</c>, and records each failure on the container.
        /// </summary>
        private async ValueTask LoadSelectedSourceAsync(ImageLoadHandler handler)
        {
            SelectSource();
            var selection = _selection!;
            var srcAttribute = GetAttribute("src")?.Trim();
            ResponsiveImageSelector.Choice? src = string.IsNullOrEmpty(srcAttribute) ? null : new ResponsiveImageSelector.Choice(srcAttribute, 1, 1);
            var tries = new List<ResponsiveImageSelector.Choice> { selection.Chosen };
            tries.AddRange(selection.Alternates.Where(c => c.Url != selection.Chosen.Url).Take(MaxFallbackCandidates));
            if (src is { } srcChoice && tries.TrueForAll(c => c.Url != srcChoice.Url)) tries.Add(srcChoice);

            for (var i = 0; i < tries.Count; i++)
            {
                var choice = tries[i];
                _srcsetDensity = choice.Density;
                await handler.LoadImage(choice.Url);

                if (handler.Image is not null || handler.SvgDocument is not null || string.IsNullOrEmpty(choice.Url))
                {
                    _selection = new ResponsiveImageSelector.Selection(choice, selection.Alternates);
                    return;
                }

                HtmlContainer!.ImageLoadFailures.Add(new ImageLoadFailure(choice.Url, i + 1 < tries.Count ? tries[i + 1].Url : null));
            }
        }

        /// <summary>
        /// The <c>alt</c> text of an image whose source could not be loaded (a missing file, a refused request, bytes no decoder reads), which is then
        /// rendered in its place; null for an image that loaded, one with no (or an empty) <c>alt</c>, and one whose content is not its <c>src</c>.
        /// </summary>
        internal string? BrokenImageAlt =>
            _imageLoadHandler is not null && !_contentInjectedDirectly && Content == Keywords.Normal
            && _imageWord.Image is null && _svgDocument is null
            && GetAttribute("alt")?.Trim() is { Length: > 0 } alt
                ? alt
                : null;

        /// <summary>
        /// The phantom word carrying this box's replaced content, whose own rectangle positions the
        /// image within the box. Read by <c>ImageFragmentPainter</c>.
        /// </summary>
        internal CssRectImage ReplacedWord => _imageWord;

        /// <summary>
        /// The parsed SVG scene graph when the source was detected to be an SVG image, else null.
        /// </summary>
        internal SvgDocument? SvgDocument => _svgDocument;

        /// <summary>The density of the chosen <c>srcset</c> candidate, which divides the picture's natural size.</summary>
        internal double SrcsetDensity => _srcsetDensity;

        /// <summary>
        /// Assigns words its width and height
        /// </summary>
        /// <param name="g">the device to use</param>
        internal override async ValueTask MeasureWordsSize(Canvas g)
        {
            if (!_wordsSizeMeasured)
            {
                // This replaced element (the <img> itself) takes a shortcut instead of the base
                // implementation below, but can still have its OWN CSS background (painted around/
                // behind the replaced image content) - see EnsureAuxiliaryImagesLoadedAsync's doc
                // comment for the bug this fixes (a sibling of this one, for CssBoxObject).
                await EnsureAuxiliaryImagesLoadedAsync();

                // A dynamic Image(Func<PdfSize,byte[]>)/Svg(Func<PdfSize,string>) callback resolves here,
                // once (not on every layout pass - the resolvers are cleared as soon as they run), now
                // that this box's own definite size is known - see ResolveDynamicContent's own remarks on
                // why here is the earliest that's true.
                if (_dynamicRasterResolver is not null || _dynamicSvgResolver is not null)
                {
                    ResolveDynamicContent();
                }

                // Static in-memory content (Image(byte[])/Svg(string), a shared PdfImage, or a dynamic
                // callback's own resolved output above) was already injected directly onto this box - no
                // src to load, so ImageLoadHandler never gets created at all for this box.
                if (!_contentInjectedDirectly && _imageLoadHandler == null)
                {
                    _imageLoadHandler = new ImageLoadHandler(HtmlContainer!);

                    if (Content != Keywords.Normal)
                    {
                        var imageContent = CssValueParser.GetImagePropertyValue(Content);

                        if (imageContent is CssImage.Url urlImage)
                        {
                            await _imageLoadHandler.LoadImage(urlImage.Href);
                        }

                    }
                    else
                    {
                        await LoadSelectedSourceAsync(_imageLoadHandler);
                    }

                    OnLoadImageComplete();
                }

                MeasureWordSpacing(g);
                _wordsSizeMeasured = true;
            }

            if (_svgDocument is not null)
            {
                var (intrinsicWidth, intrinsicHeight, hasRatio) = SvgIntrinsicSize.ResolveForBox(_svgDocument);
                CssLayoutEngine.MeasureIntrinsicSize(_imageWord, intrinsicWidth, intrinsicHeight, hasRatio, SvgIntrinsicSize.RatioOnly(_svgDocument));
            }
            else
            {
                // A srcset candidate's density divides the natural size (HTML "density-corrected natural size").
                // The upright picture's size (image-orientation), then the srcset density correction.
                double? orientedWidth = null, orientedHeight = null;
                if (_imageWord.Image is { } raster)
                {
                    var (w, h) = ImageResolutionResolver.NaturalSize(this, raster);
                    orientedWidth = w / _srcsetDensity;
                    orientedHeight = h / _srcsetDensity;
                }
                else if (BrokenImageAlt is { } alt)
                {
                    // An image that cannot be loaded and has alternative text is its text (HTML "rendering", "images": a broken image with a non-empty alt is
                    // rendered as an inline box holding the text). The text's size stands in for the natural size, in CSS pixels as MeasureIntrinsicSize
                    // expects; it has no ratio, so a width or height of the author's own sizes just that axis.
                    var unit = Length.PointsPerPx * (HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0);
                    var text = g.MeasureString(alt, ActualFont);
                    orientedWidth = text.Width / unit;
                    orientedHeight = Math.Max(text.Height, ActualLineHeight) / unit;
                    CssLayoutEngine.MeasureIntrinsicSize(_imageWord, orientedWidth, orientedHeight, hasIntrinsicRatio: false);
                    return;
                }

                CssLayoutEngine.MeasureIntrinsicSize(_imageWord, orientedWidth, orientedHeight);
            }
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public override void Dispose()
        {
            _imageLoadHandler?.Dispose();
            if (_retiredHandlers is not null)
            {
                foreach (var retired in _retiredHandlers) retired.Dispose();
            }

            base.Dispose();
        }

        /// <summary>
        /// On image load process is complete with image (or SVG document, or neither on failure)
        /// update the image box.
        /// </summary>
        private void OnLoadImageComplete()
        {
            _imageWord.Image = _imageLoadHandler!.Image;
            _svgDocument = _imageLoadHandler.SvgDocument;
            _wordsSizeMeasured = false;
        }

        /// <summary>
        /// Injects already-decoded content directly, bypassing <see cref="ImageLoadHandler"/>/a
        /// <c>src</c>/data-URI round trip entirely - the declarative API's <c>Image(byte[])</c>/
        /// <c>Svg(string)</c> (decoded eagerly at build time), a resolved dynamic-content callback (see
        /// <see cref="ResolveDynamicContent"/>), and a shared, resolve-once <c>PdfImage</c> all funnel
        /// through here. Exactly one of <paramref name="image"/>/<paramref name="svgDocument"/> should be
        /// non-null (mirrors <see cref="OnLoadImageComplete"/>'s own shape - a src ever resolves to one
        /// or the other, never both).
        /// </summary>
        internal void SetDecodedContent(Image? image, SvgDocument? svgDocument)
        {
            _imageWord.Image = image;
            _svgDocument = svgDocument;
            _contentInjectedDirectly = true;
            _wordsSizeMeasured = false;
        }

        /// <summary>
        /// Stores a pending declarative <c>Image(Func&lt;PdfSize,byte[]&gt;)</c> callback, resolved by
        /// <see cref="ResolveDynamicContent"/> the first time <see cref="MeasureWordsSize"/> runs. Marks
        /// this box as directly-injected immediately (not only once the callback actually runs), so
        /// <see cref="MeasureWordsSize"/> never creates an <see cref="ImageLoadHandler"/> for it even
        /// before the callback has had a chance to resolve.
        /// </summary>
        internal void SetDynamicRasterContent(Func<Size, byte[]> resolver)
        {
            _dynamicRasterResolver = resolver;
            _contentInjectedDirectly = true;
            _wordsSizeMeasured = false;
        }

        /// <summary>Same as <see cref="SetDynamicRasterContent"/>, for a declarative <c>Svg(Func&lt;PdfSize,string&gt;)</c> callback.</summary>
        internal void SetDynamicSvgContent(Func<Size, string> resolver)
        {
            _dynamicSvgResolver = resolver;
            _contentInjectedDirectly = true;
            _wordsSizeMeasured = false;
        }

        /// <summary>
        /// Resolves a pending dynamic-content callback into real decoded content, once this box's own
        /// definite size is known. <see cref="MeasureWordsSize"/> is the earliest point that's true: for a
        /// replaced element (one word, always), <see cref="CssLayoutEngine.GetBoxWidth(Canvas, CssBox, double?)"/> derives this
        /// box's own <c>ActualWidth</c> from that one word's already-measured size whenever the box has
        /// words - so by the time layout would otherwise resolve this box's width/height, it's already too
        /// late (circular). The declarative layer defaults a dynamic content box to <c>width:100%;
        /// height:100%</c> (fill-by-default - "available space" is whatever this box's own parent already
        /// resolves to, matching QuestPDF's own dynamic-image framing), and <see cref="TryResolveDefiniteSize"/>
        /// resolves that percentage against <see cref="CssBox.ContainingBlock"/>'s own size (the parent,
        /// already resolved by ordinary parent-first block-flow ordering) - non-circular for the same
        /// reason this box's own percentage isn't.
        /// </summary>
        /// <remarks>
        /// Once the resolved size is known, this box's own <c>width</c>/<c>height</c> are overwritten from
        /// <c>100%</c> to the resolved absolute point values, rather
        /// than left as a percentage for <see cref="CssLayoutEngine.MeasureIntrinsicSize"/>'s own later
        /// percentage-width/height resolution to re-derive. That re-derivation is a real, separate,
        /// currently-broken code path for a replaced element specifically (confirmed independently of this
        /// feature: a plain HTML <c>&lt;img style="width:100%;height:100%"&gt;</c> inside a definite-size
        /// container resolves to a zero/wrong size too - filed as a tracked follow-up, not something this
        /// PR's own scope should fix) - writing the already-known absolute value here sidesteps it
        /// entirely, onto the same absolute-length branch already proven correct elsewhere in this file.
        /// </remarks>
        /// <exception cref="InvalidOperationException">
        /// Neither this box's own width/height nor a percentage of its <see cref="CssBox.ContainingBlock"/>
        /// resolves to a definite size - the caller needs to give the container an explicit absolute
        /// <c>Width</c>/<c>Height</c>, or place it inside an ancestor that already has one.
        /// </exception>
        private void ResolveDynamicContent()
        {
            if (!TryResolveDefiniteSize(out var size))
            {
                throw new InvalidOperationException(
                    "Dynamic image/SVG content needs a definite size to render at. Set an explicit " +
                    "Width()/Height() on the container this content fills, or place it inside an " +
                    "ancestor whose own size is already definite - the content's own default " +
                    "width:100%/height:100% resolves against that ancestor.");
            }

            Width = string.Create(CultureInfo.InvariantCulture, $"{size.Width}pt");
            Height = string.Create(CultureInfo.InvariantCulture, $"{size.Height}pt");

            var renderContext = HtmlContainer!.RenderContext;

            if (_dynamicRasterResolver is { } rasterResolver)
            {
                var bytes = rasterResolver(size);
                SetDecodedContent(renderContext.ImageFromStream(new MemoryStream(bytes)), null);
                _dynamicRasterResolver = null;
            }
            else if (_dynamicSvgResolver is { } svgResolver)
            {
                var markup = svgResolver(size);
                var document = SvgTreeBuilder.Build(new XElementSvgSourceNode(XElement.Parse(markup)), renderContext);
                SetDecodedContent(null, document);
                _dynamicSvgResolver = null;
            }
        }

        /// <summary>
        /// This box's own width/height, resolved to a definite point size. <see cref="SetDynamicRasterContent"/>/
        /// <see cref="SetDynamicSvgContent"/>'s only caller (<c>ContainerBuilder</c>'s fill-by-default
        /// design) always leaves this box's own <c>width</c>/<c>height</c> at the declarative layer's
        /// <c>100%</c> default, so the only case that can actually occur here is a percentage against
        /// <see cref="CssBox.ContainingBlock"/>'s own size - "available space" is whatever the parent
        /// already resolves to (see <see cref="ResolveDynamicContent"/>'s own remarks on why that's
        /// non-circular here, unlike this box's own <c>Words</c>-derived <c>ActualWidth</c>). False when
        /// that size isn't itself definite yet - e.g. a bare <c>Grow()</c> flex item with no explicit
        /// size of its own, still under negotiation.
        /// </summary>
        /// <remarks>
        /// Width and height are resolved differently here, and deliberately so: CSS block/flex layout
        /// resolves inline size (width) top-down - a containing block's own <c>ContainingBlock.Size.Width</c>
        /// is already committed before its children are visited, so reading it directly is safe - but
        /// resolves block size (height) bottom-up by default, so <c>ContainingBlock.Size.Height</c> can
        /// still be provisional (not yet finalized) at this point even when that ancestor has a perfectly
        /// definite, explicit <c>height</c> declared. <see cref="CssLayoutEngine.GetBoxHeight"/> is the
        /// existing, already-used-elsewhere fix for exactly this asymmetry (see its own callers'
        /// "resolve the ancestor's own declared CSS Height directly... only fall back to a provisional
        /// value for an auto-height ancestor" pattern) - it reads the containing block's own declared
        /// <c>Height</c> CSS text straight via <c>CssValueParser.ParseLength</c> when that ancestor has
        /// one, entirely independent of whether <c>Size.Height</c> has been committed by layout yet.
        /// </remarks>
        private bool TryResolveDefiniteSize(out Size size)
        {
            var width = new CssLength(Width);
            var height = new CssLength(Height);

            if (width is not { Number: > 0, IsPercentage: true } ||
                height is not { Number: > 0, IsPercentage: true } ||
                CssLayoutEngine.GetBoxHeight(ContainingBlock) is not { } containingBlockHeight)
            {
                size = default;
                return false;
            }

            size = new Size(width.Number * ContainingBlock.Size.Width, height.Number * containingBlockHeight);
            return true;
        }

        /// <summary>
        /// The parsed <see cref="Svg.SvgDocument"/> (for a <c>&lt;img src="x.svg"&gt;</c>) and its
        /// rendered rectangle in full document space, for <c>&lt;a&gt;</c> link-annotation discovery -
        /// see <see cref="CssBoxSvg.GetLinkSource"/> for why this doesn't reuse the painter's own
        /// (fragmentainer-local) rect computation. Null for an ordinary raster image.
        /// </summary>
        internal (SvgDocument Document, Rect Rect)? GetLinkSource()
        {
            if (_svgDocument is null)
                return null;

            var r = _imageWord.Rectangle;
            r.Height -= ActualBorderTopWidth + ActualBorderBottomWidth + ActualPaddingTop + ActualPaddingBottom;
            r.Y += ActualBorderTopWidth + ActualPaddingTop;
            r.X = Math.Floor(r.X);
            r.Y = Math.Floor(r.Y);

            return r is { Width: > 0, Height: > 0 } ? (_svgDocument, r) : null;
        }
    }
}