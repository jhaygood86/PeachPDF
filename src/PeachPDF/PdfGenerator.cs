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

using PeachBrackets;
using PeachBrackets.Building;
using PeachBrackets.Annotations;
using PeachPDF.Rendering;
using PeachDrawing.Text;
using PeachDrawing.PDF;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html;
using PeachBrackets.Html.Annotations;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Fragments;
using PeachBrackets.Html.Handlers;
using PeachPDF.PdfFeatures;
using PeachBrackets.Html.Paint;
using PeachBrackets.Html.Pages;
using PeachBrackets.Html.Parse;
using System;
using System.Linq;
using PeachBrackets.Html.Utils;
using PeachPDF.Layout;
using PeachPDF.Network;
using PeachBrackets.Utilities;
using PeachDrawing.PDF.Engine;
using PeachDrawing.PDF.Engine.Drawing;
using PeachDrawing.PDF.Engine.Advanced;
using PeachDrawing.PDF.Engine.Annotations;
using System.Collections.Generic;
using System.Numerics;
using System.IO;
using System.Threading.Tasks;

namespace PeachPDF
{
    /// <summary>
    /// Renders HTML (and optionally CSS) into a PDF document entirely in-process, with no external
    /// browser or process dependency. This is the main entry point for PeachPDF: use one of the
    /// <c>GeneratePdf</c> overloads to create a new <see cref="PeachPdfDocument"/>, or one of the
    /// <c>AddPdfPages</c> overloads to append rendered pages to an existing one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A <see cref="PdfGenerator"/> instance is <b>not thread-safe</b>. Its brush/pen caches, font
    /// resolver, and network loader are owned exclusively by that instance, so calling its methods
    /// concurrently from multiple threads on the <i>same</i> instance (or reusing one instance across
    /// overlapping renders) is not supported and can corrupt its internal state. This includes every
    /// custom font registered on it — via <c>@font-face</c> or <see cref="AddFontFromStream(Stream)"/> — whose
    /// resolved glyph/metrics data lives in caches private to that instance, so two instances that
    /// register <i>different</i> bytes under the <i>same</i> font family name never collide.
    /// </para>
    /// <para>
    /// Using a <b>separate <see cref="PdfGenerator"/> instance per thread</b> — e.g. one per
    /// incoming web request, or one per work item in a parallel batch — is safe and is the intended
    /// way to generate PDFs concurrently. Pure system-font data (fonts already installed on the
    /// machine, discovered once at process startup) is deliberately the one exception: it's
    /// immutable and safely shared read-only across every instance, so resolving e.g. "Arial Bold"
    /// isn't repeated per instance.
    /// </para>
    /// </remarks>
    public class PdfGenerator
    {
        private readonly HtmlRenderContext _renderContext = new();

        /// <summary>
        /// Adds a font mapping from <paramref name="fromFamily"/> to <paramref name="toFamily"/> iff the <paramref name="fromFamily"/> is not found.<br/>
        /// When the <paramref name="fromFamily"/> font is used in rendered html and is not found in existing 
        /// fonts (installed or added) it will be replaced by <paramref name="toFamily"/>.<br/>
        /// </summary>
        /// <remarks>
        /// This fonts mapping can be used as a fallback in case the requested font is not installed in the client system.
        /// </remarks>
        /// <param name="fromFamily">the font family to replace</param>
        /// <param name="toFamily">the font family to replace with</param>
        public void AddFontFamilyMapping(string fromFamily, string toFamily)
        {
            ArgumentException.ThrowIfNullOrEmpty(fromFamily);
            ArgumentException.ThrowIfNullOrEmpty(toFamily);

            _renderContext.AddFontFamilyMapping(fromFamily, toFamily);
        }

        /// <summary>
        /// Add a font to be rendered
        /// </summary>
        /// <param name="stream">Font stream</param>
        public async Task AddFontFromStream(Stream stream)
        {
            await _renderContext.AddFont(stream, null);
        }

        /// <summary>
        /// Add a font to be rendered, restricting it to the given codepoint ranges - the programmatic
        /// equivalent of an <c>@font-face</c> <c>unicode-range</c> descriptor. Characters outside these
        /// ranges resolve to another registered font (per-codepoint font matching). Pass an empty list to
        /// register a font that is never selected by codepoint coverage.
        /// </summary>
        /// <param name="stream">Font stream</param>
        /// <param name="unicodeRanges">The codepoint ranges this font should be used for</param>
        public async Task AddFontFromStream(Stream stream, IReadOnlyList<RuneRange> unicodeRanges)
        {
            // A caller from code that is not nullable-aware may still pass null, which has always meant "no restriction".
            List<RuneInterval>? ranges = null;
            if (unicodeRanges is not null)
            {
                ranges = [with(unicodeRanges.Count)];
                foreach (var range in unicodeRanges)
                    ranges.Add(new RuneInterval(range.Start, range.End));
            }

            await _renderContext.AddFont(stream, null, default, ranges);
        }

        /// <summary>
        /// Parses the given stylesheet into a reusable <see cref="PeachPdfCssContent"/> object.<br/>
        /// If <paramref name="combineWithDefault"/> is true the parsed css blocks are added to the
        /// default css data (as defined by the <see href="http://www.w3.org/TR/CSS21/sample.html">CSS 2.1 default stylesheet for HTML</see>), merged if class name already exists. If false only the data in the given stylesheet is returned.
        /// </summary>
        /// <param name="stylesheet">the stylesheet source to parse</param>
        /// <param name="combineWithDefault">true - combine the parsed css data with default css data, false - return only the parsed css data</param>
        /// <returns>the parsed css data</returns>
        public async Task<PeachPdfCssContent> ParseStyleSheet(string stylesheet, bool combineWithDefault = true)
        {
            return new PeachPdfCssContent(await StyleSheet.ParseAsync(_renderContext, stylesheet, combineWithDefault));
        }

        /// <summary>
        /// Genuinely zero-copy counterpart of <see cref="ParseStyleSheet(string, bool)"/> - see
        /// the parser's own remarks
        /// for why <see cref="ReadOnlyMemory{T}"/>, not <see cref="ReadOnlySpan{T}"/>, is what makes this
        /// possible.
        /// </summary>
        /// <param name="stylesheet">the stylesheet source to parse</param>
        /// <param name="combineWithDefault">true - combine the parsed css data with default css data, false - return only the parsed css data</param>
        /// <returns>the parsed css data</returns>
        public async Task<PeachPdfCssContent> ParseStyleSheet(ReadOnlyMemory<char> stylesheet, bool combineWithDefault = true)
        {
            return new PeachPdfCssContent(await StyleSheet.ParseAsync(_renderContext, stylesheet, combineWithDefault));
        }

        /// <summary>
        /// Create PDF document from given HTML.<br/>
        /// </summary>
        /// <param name="html">HTML source to create PDF from</param>
        /// <param name="pageSize">the page size to use for each page in the generated pdf </param>
        /// <param name="margin">the margin to use between the HTML and the edges of each page</param>
        /// <param name="cssData">optional: the style to use for html rendering (default - use W3 default style)</param>
        /// <returns>the generated image of the html</returns>
        public async Task<PeachPdfDocument> GeneratePdf(string html, PageSize pageSize, int margin = 20, PeachPdfCssContent? cssData = null)
        {
            var config = new PdfGenerateConfig
            {
                PageSize = pageSize
            };

            config.SetMargins(margin);

            return await GeneratePdf(html, config, cssData);
        }

        /// <summary>
        /// Create PDF document from given HTML.<br/>
        /// </summary>
        /// <param name="html">HTML source to create PDF from</param>
        /// <param name="config">the configuration to use for the PDF generation (page size/page orientation/margins/etc.)</param>
        /// <param name="cssData">optional: the style to use for html rendering (default - use W3 default style)</param>
        /// <returns>the generated image of the html</returns>
        public async Task<PeachPdfDocument> GeneratePdf(string? html, PdfGenerateConfig config, PeachPdfCssContent? cssData = null)
        {
            // create PDF document to render the HTML into
            var document = new PeachPdfDocument(new PdfComposer(_renderContext));

            // add rendered PDF pages to document
            await AddPdfPages(document, html, config, cssData);

            return document;
        }

        /// <summary>
        /// Create PDF pages from given HTML and appends them to the provided PDF document.<br/>
        /// </summary>
        /// <param name="document">PDF document to append pages to</param>
        /// <param name="html">HTML source to create PDF from</param>
        /// <param name="pageSize">the page size to use for each page in the generated pdf </param>
        /// <param name="margin">the margin to use between the HTML and the edges of each page</param>
        /// <param name="cssData">optional: the style to use for html rendering (default - use W3 default style)</param>
        /// <returns>the generated image of the html</returns>
        public async Task AddPdfPages(PeachPdfDocument document, string html, PageSize pageSize, int margin = 20, PeachPdfCssContent? cssData = null)
        {
            var config = new PdfGenerateConfig
            {
                PageSize = pageSize
            };

            config.SetMargins(margin);

            await AddPdfPages(document, html, config, cssData);
        }

        /// <summary>
        /// Validates the raster backend's settings and hands them to the adapter every <see cref="Canvas"/> reads
        /// them from. Called wherever <see cref="PdfGenerateConfig.PixelsPerInch"/> is applied, so the two always agree.
        /// </summary>
        private void ApplyRasterizationSettings(PdfGenerateConfig config)
        {
            if (!(config.RasterizationDpi >= 72 && config.RasterizationDpi <= 1200))
            {
                throw new ArgumentOutOfRangeException(nameof(config), config.RasterizationDpi,
                    "PdfGenerateConfig.RasterizationDpi must be between 72 and 1200 pixels per inch.");
            }

            if (config.MaxRasterPixels < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(config), config.MaxRasterPixels,
                    "PdfGenerateConfig.MaxRasterPixels must be at least 1.");
            }

            if (!Enum.IsDefined(config.TextHinting))
            {
                throw new ArgumentOutOfRangeException(nameof(config), config.TextHinting,
                    "PdfGenerateConfig.TextHinting is not a defined TextHinting value.");
            }

            _renderContext.RasterizationDpi = config.RasterizationDpi;
            _renderContext.MaxRasterPixels = config.MaxRasterPixels;
            _renderContext.TextHinting = config.TextHinting;
            _renderContext.TextStemDarkening = config.TextStemDarkening;
            _renderContext.RasterAntiAliasing = config.RasterAntiAliasing;
        }

        /// <summary>
        /// Create PDF pages from given HTML and appends them to the provided PDF document.<br/>
        /// </summary>
        /// <param name="document">PDF document to append pages to</param>
        /// <param name="html">HTML source to create PDF from</param>
        /// <param name="config">the configuration to use for the PDF generation (page size/page orientation/margins/etc.)</param>
        /// <param name="cssData">optional: the style to use for html rendering (default - use W3 default style)</param>
        /// <returns>the generated image of the html</returns>
        public async Task AddPdfPages(PeachPdfDocument document, string? html, PdfGenerateConfig config, PeachPdfCssContent? cssData = null)
        {
            // First, so a bad value changes nothing: not the document's options, not the network, and not an
            // empty-html call that would otherwise return before reaching it.
            ValidateAnimationProgress(config);

            // get the size of each page to layout the HTML in
            var orgPageSize = ResolveConfiguredPageSize(config);

            if (config.PageOrientation == PageOrientation.Landscape)
            {
                // invert pagesize for landscape
                orgPageSize = new Size(orgPageSize.Height, orgPageSize.Width);
            }

            if (string.IsNullOrEmpty(html) && config.NetworkLoader is null) return;

            _renderContext.NetworkLoader = config.NetworkLoader ?? new DataUriNetworkLoader();
            _renderContext.AllowLocalFileAccess = config.AllowLocalFileAccess;
            // A layout unit is a point; PixelsPerInch is a scale of the content (see PageScaleFor), not a finer unit.
            _renderContext.PixelsPerPoint = 1d;
            ApplyRasterizationSettings(config);

            // A document the loader supplies says what it is; a string the caller hands over has no type, so it is HTML unless the config says so.
            var fromLoader = html is null;
            html ??= await _renderContext.NetworkLoader.GetPrimaryContents();

            var options = ToDocumentOptions(config, orgPageSize);
            foreach (var api in config.ScriptApis)
                options.ScriptApis.Add(api);

            // What the document's scripts say about the PDF (the PDF object, Prince.failStatus), when there is a host to run them.
            PdfScriptSettings? scriptSettings = null;
            if (config.ScriptHost is not null)
            {
                scriptSettings = new PdfScriptSettings();
                options.ScriptApis.Add(scriptSettings.PdfApi);
                options.ScriptApis.Add(scriptSettings.PrinceApi);
            }

            if (config.DocumentSyntax == PdfDocumentSyntax.Auto && fromLoader && IsXhtmlContentType(_renderContext.NetworkLoader.PrimaryContentType))
                options.Syntax = DocumentSyntax.Xml;
            options.StyleSheet = cssData?.StyleSheet;
            if (config.ScriptHost is not null)
                options.MeasuringCanvasFactory = () => PdfCanvas.CreateMeasuring(_renderContext, orgPageSize);

            var (htmlDocument, measure, pageScale, _) = await LoadAtScaleAsync(_renderContext, html, config, options);

            try
            {
                await RenderPagesCore(document, htmlDocument, config, scriptSettings: scriptSettings, pageScale: pageScale);
            }
            finally
            {
                measure.Dispose();
                htmlDocument.Dispose();
            }
        }

        /// <summary>
        /// Loads <paramref name="html"/> and lays it out at the scale <paramref name="config"/> asks for: <see cref="PdfGenerateConfig.PixelsPerInch"/>,
        /// then - for <see cref="PdfGenerateConfig.ShrinkToFit"/>, <see cref="PdfGenerateConfig.ScaleToPageSize"/> and
        /// <see cref="PdfGenerateConfig.MinContentWidth"/> - whatever scale makes the content fit across. A scale of 2 lays the document out on a sheet
        /// twice as wide and as tall; each page is then drawn at half size. The document is laid out and the measuring canvas it was laid out with is
        /// handed back; the caller owns both.
        /// </summary>
        /// <returns>the laid-out document, its measuring canvas, the scale it was laid out at, and whether it was loaded a second time to get there</returns>
        internal static async Task<(HtmlDocument Document, PdfCanvas Measure, double PageScale, bool Rescaled)> LoadAtScaleAsync(
            HtmlRenderContext renderContext, string html, PdfGenerateConfig config, HtmlDocumentOptions options)
        {
            var pageScale = options.PageScale;
            var rescaled = false;
            var htmlDocument = await HtmlDocument.LoadAsync(html, renderContext, options);
            PdfCanvas? measure = null;

            try
            {
                // An @page { size } rule in the document corrects the page size while the document is loaded, so the content area is read back
                // from the document rather than derived from the configured size.
                var contentArea = htmlDocument.ContentArea;
                measure = PdfCanvas.CreateMeasuring(renderContext, contentArea.Width, contentArea.Height);

                // The content area at a scale of 1: what the scales below are measured against, whatever scale the document was just loaded at.
                var baseContentWidth = contentArea.Width / pageScale;

                // Whether the document has already been laid out at its final scale. A plain render lays out once, below. For
                // ShrinkToFit/ScaleToPageSize the measurement pass is itself a layout, and is kept when no rescale turns out to be needed.
                var laidOut = false;

                // The scale content is shrunk by: a scale of 2 lays the document out on a sheet twice as wide and as tall, then draws each page at half
                // size. MinContentWidth is a floor under the width the content is laid out in.
                var minScale = config.MinContentWidth > 0 ? config.MinContentWidth / baseContentWidth : pageScale;
                var targetScale = pageScale;

                if (config.ScaleToPageSize || config.ShrinkToFit)
                {
                    // The measurement pass runs at the floor, so a content width the caller asked for is what overflow is measured against.
                    if (NeedsRescale(pageScale, minScale))
                    {
                        pageScale = minScale;
                    rescaled = true;
                        options.PageScale = pageScale;
                        htmlDocument.Dispose();
                        htmlDocument = await HtmlDocument.LoadAsync(html, renderContext, options);

                        measure.Dispose();
                        contentArea = htmlDocument.ContentArea;
                        measure = PdfCanvas.CreateMeasuring(renderContext, contentArea.Width, contentArea.Height);
                    }

                    await htmlDocument.LayoutAsync(measure);
                    laidOut = true;

                    var actualWidth = htmlDocument.ContentExtent.Width;

                    // The scale at which what was measured just fits, with a hair of room so content that fills the width exactly does not wrap. Content
                    // that fits as it is (an ordinary block stretches to the width it is given) keeps the scale it was measured at.
                    var neededScale = actualWidth / baseContentWidth;
                    var candidateScale = neededScale > minScale * (1 + 1e-9) ? neededScale * (1 + 1e-6) : Math.Max(neededScale, minScale);

                    targetScale = (config.ShrinkToFit && candidateScale > minScale) || config.ScaleToPageSize ? candidateScale : pageScale;
                }
                else if (config.MinContentWidth > 0)
                {
                    targetScale = Math.Max(pageScale, minScale);
                }

                if (NeedsRescale(pageScale, targetScale))
                {
                    pageScale = targetScale;
                rescaled = true;
                    options.PageScale = pageScale;
                    htmlDocument.Dispose();
                    htmlDocument = await HtmlDocument.LoadAsync(html, renderContext, options);

                    measure.Dispose();
                    contentArea = htmlDocument.ContentArea;
                    measure = PdfCanvas.CreateMeasuring(renderContext, contentArea.Width, contentArea.Height);
                    laidOut = false;
                }

                if (!laidOut)
                {
                    await htmlDocument.LayoutAsync(measure);
                }

                return (htmlDocument, measure!, pageScale, rescaled);
            }
            catch
            {
                measure?.Dispose();
                htmlDocument.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Creates a PDF document by building PeachPDF's own internal box tree directly in C#, via
        /// <paramref name="handler"/>, instead of parsing HTML/CSS - a QuestPDF-style declarative
        /// alternative to <see cref="GeneratePdf(string?,PdfGenerateConfig,PeachPdfCssContent?)"/> for a
        /// caller that wants a code-first API. <paramref name="handler"/> never receives, generates, or
        /// parses any HTML/CSS text; every style is set directly as a typed value
        /// (<see cref="PdfLength"/>/<see cref="PdfColor"/>/etc.).
        /// </summary>
        /// <param name="handler">Builds the document's pages via the given <see cref="IDocumentBuilder"/>.</param>
        /// <param name="config">
        /// The configuration to use for generation (page size/orientation/margins/etc. - see
        /// <see cref="PdfGenerateConfig"/>). A page built by <see cref="IPageDescriptor"/> that never
        /// calls <c>.Size(...)</c>/<c>.Margin*(...)</c> falls back to this config's own page geometry,
        /// exactly like an HTML document's own <c>@page</c> rule falls back to it. Defaults to A4 with
        /// 20pt margins when omitted - unlike <see cref="PdfGenerateConfig"/>'s own bare field defaults
        /// (<see cref="PageSize.Undefined"/>, which falls back to US Letter, and no margins), which exist so the HTML path's
        /// <c>@page</c> rule can tell "unset" from "explicitly zero"; a declarative document has no
        /// <c>@page</c> rule to defer to, so <c>CreateDocument(handler)</c> with no config at all needs a
        /// usable page size on its own to be a genuinely code-first, zero-config entry point.
        /// </param>
        public async Task<PeachPdfDocument> CreateDocument(Action<IDocumentBuilder> handler, PdfGenerateConfig? config = null)
        {
            var document = new PeachPdfDocument(new PdfComposer(_renderContext));
            await AddPages(document, handler, config);
            return document;
        }

        /// <summary>
        /// Builds a declarative document's pages via <paramref name="handler"/> (see
        /// <see cref="CreateDocument"/>) and appends them to <paramref name="document"/> - the
        /// declarative counterpart of <see cref="AddPdfPages(PeachPdfDocument, string?, PdfGenerateConfig, PeachPdfCssContent?)"/>,
        /// callable more than once to add further declaratively-built pages to the same document.
        /// </summary>
        public Task AddPages(PeachPdfDocument document, Action<IDocumentBuilder> handler, PdfGenerateConfig? config = null) =>
            AddPagesCore(document, handler, config, null);

        /// <summary>
        /// Creates a PDF document from several declarative documents, one after another. See <see cref="DocumentMerge"/> for how the
        /// page numbers of the parts run.
        /// </summary>
        /// <param name="merge">the documents to merge and how to number their pages</param>
        /// <param name="config">the configuration for every part; the same defaults as <see cref="CreateDocument"/> when omitted</param>
        public async Task<PeachPdfDocument> CreateMergedDocument(DocumentMerge merge, PdfGenerateConfig? config = null)
        {
            var document = new PeachPdfDocument(new PdfComposer(_renderContext));
            await AddMergedPages(document, merge, config);
            return document;
        }

        /// <summary>Builds the documents of a <see cref="DocumentMerge"/> and appends their pages to <paramref name="document"/>.</summary>
        /// <param name="document">the document to add to</param>
        /// <param name="merge">the documents to merge and how to number their pages</param>
        /// <param name="config">the configuration for every part</param>
        public async Task AddMergedPages(PeachPdfDocument document, DocumentMerge merge, PdfGenerateConfig? config = null)
        {
            ArgumentNullException.ThrowIfNull(document);
            ArgumentNullException.ThrowIfNull(merge);
            config ??= DefaultDeclarativeConfig();
            ValidateAnimationProgress(config);

            // The pages each part's page sections lay out to, counted before anything is drawn so that a footer can say "of 5" on its
            // first page. A part with a single page section numbers itself from 1 on its own, so counting is only needed when the
            // parts run on from one another or a part has several sections.
            var counts = new List<int[]?>();
            foreach (var part in merge.Parts)
            {
                var probe = new DocumentBuilder();
                part(probe);
                counts.Add(merge.Numbering == MergePageNumbering.Continuous || probe.Sections.Count > 1
                    ? await CountPages(probe, config, countPdfs: merge.Numbering == MergePageNumbering.Continuous || probe.ContinuousPageNumbers)
                    : null);
            }

            var grandTotal = counts.Sum(c => c?.Sum() ?? 0);
            var before = 0;
            for (var i = 0; i < merge.Parts.Count; i++)
            {
                var sections = counts[i];
                var partBefore = before;
                var partTotal = sections?.Sum() ?? 0;
                before += partTotal;

                Func<int, (int Offset, int? Total)>? numbering = sections is null
                    ? null
                    : section =>
                    {
                        var within = sections.Take(section).Sum();
                        return merge.Numbering == MergePageNumbering.Continuous
                            ? (partBefore + within, grandTotal)
                            : (within, partTotal);
                    };

                await AddPagesCore(document, merge.Parts[i], config, numbering);
            }
        }

        /// <summary>
        /// The pages each section of a builder comes to, in order. A section that holds an added PDF comes to its page count when
        /// <paramref name="countPdfs"/> (the pages are numbered as one run with the generated ones) and to nothing otherwise.
        /// </summary>
        private async Task<int[]> CountPages(DocumentBuilder builder, PdfGenerateConfig config, bool countPdfs)
        {
            var buildContext = new DocumentBuildContext(_renderContext);
            var counts = new List<int>();
            foreach (var section in builder.Sections)
            {
                if (section.Pdf is { } pdf)
                {
                    counts.Add(countPdfs ? pdf.PageCount : 0);
                    continue;
                }

                var (htmlDocument, measure) = await PrepareDeclarativePage(section.Page!, config, buildContext, builder.DocumentStylesheet);
                using (htmlDocument)
                using (measure)
                {
                    counts.Add(htmlDocument.Pages.Count);
                }
            }

            return [.. counts];
        }

        private static PdfGenerateConfig DefaultDeclarativeConfig() => new()
        {
            PageSize = PageSize.A4,
            MarginTop = 20,
            MarginBottom = 20,
            MarginLeft = 20,
            MarginRight = 20
        };

        /// <summary>The page label each declarative section asked for (<see cref="IPageDescriptor.PageLabel"/>), keyed by its laid-out document, as a range starting at 0.</summary>
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<HtmlDocument, PdfPageLabelRange> _sectionPageLabels = [];

        private async Task AddPagesCore(PeachPdfDocument document, Action<IDocumentBuilder> handler, PdfGenerateConfig? config, Func<int, (int Offset, int? Total)>? numbering)
        {
            ArgumentNullException.ThrowIfNull(handler);
            config ??= DefaultDeclarativeConfig();

            ValidateAnimationProgress(config);

            // Collected synchronously first (the builder callback itself is synchronous, matching
            // QuestPDF's own declarative-composition-then-execution shape), then each page's own tree is
            // built/laid out/rendered in turn below, since that part is genuinely asynchronous (image
            // loading, layout).
            var documentBuilder = new DocumentBuilder();
            handler(documentBuilder);

            var buildContext = new DocumentBuildContext(_renderContext);
            var sections = documentBuilder.Sections;
            var firstDocumentPage = document.Composer.Pages.Count;

            // Page labels set by position count from this builder's first page; they are added once every section has put its pages in.
            void ApplyPageLabels()
            {
                if (documentBuilder.PageLabelRanges.Count > 0)
                    document.Composer.AddPageLabels(documentBuilder.PageLabelRanges.Select(r => new PdfPageLabelRange(firstDocumentPage + r.StartPageIndex, r.Style, r.Prefix, r.StartNumber)));
            }

            // Pages that run on from the PDFs added around them need those PDFs' page counts before any footer is drawn. A section is numbered by its
            // place among all the sections, so the PDFs' counts and the generated pages' counts add up the same way for a merge's parts.
            if (numbering is null && documentBuilder.ContinuousPageNumbers && sections.Count > 1 && sections.Any(s => s.Pdf is not null))
            {
                var counts = await CountPages(documentBuilder, config, countPdfs: true);
                var total = counts.Sum();
                numbering = section => (counts.Take(section).Sum(), total);
            }

            if (documentBuilder.FileLayers.Count == 0)
            {
                // The first generated section is laid out ahead of time when a PDF comes before it: the document's format (PDF/A, encryption, its
                // title and language) comes from that section and has to be fixed before the first page, PDF or generated, is added.
                var ahead = new Dictionary<int, (HtmlDocument Document, PdfCanvas Measure)>();
                try
                {
                    var configured = false;
                    for (var i = 0; i < sections.Count; i++)
                    {
                        if (sections[i].Pdf is { } pdf)
                        {
                            if (!configured)
                            {
                                var firstPage = sections.FindIndex(i, s => s.Page is not null);
                                HtmlDocument? first = null;
                                if (firstPage >= 0)
                                {
                                    ahead[firstPage] = await PrepareDeclarativePage(sections[firstPage].Page!, config, buildContext, documentBuilder.DocumentStylesheet, numbering?.Invoke(firstPage));
                                    first = ahead[firstPage].Document;
                                }

                                ConfigureDocument(document, first, config, null);
                                configured = true;
                            }

                            pdf.AppendTo(document.Composer, _renderContext, sections[i].Mode);
                            continue;
                        }

                        var (htmlDocument, measure) = ahead.Remove(i, out var laidOut)
                            ? laidOut
                            : await PrepareDeclarativePage(sections[i].Page!, config, buildContext, documentBuilder.DocumentStylesheet, numbering?.Invoke(i));
                        using (htmlDocument)
                        using (measure)
                        {
                            await RenderPagesCore(document, htmlDocument, config);
                        }

                        configured = true;
                    }

                    ApplyPageLabels();
                }
                finally
                {
                    foreach (var (htmlDocument, measure) in ahead.Values)
                    {
                        htmlDocument.Dispose();
                        measure.Dispose();
                    }
                }

                return;
            }

            // A file layer's target pages can be written relative to the last page ("2-z"), so every page of the document has to be laid out
            // before the first is drawn. The layer files are read first: a bad file or range fails before any page work.
            var layers = documentBuilder.FileLayers.ConvertAll(l => l.Build());
            var prepared = new List<(HtmlDocument Document, PdfCanvas Measure)>();
            try
            {
                var laidOut = new Dictionary<int, HtmlDocument>();
                for (var i = 0; i < sections.Count; i++)
                {
                    if (sections[i].Page is not { } pageHandler)
                        continue;

                    var section = await PrepareDeclarativePage(pageHandler, config, buildContext, documentBuilder.DocumentStylesheet, numbering?.Invoke(i));
                    prepared.Add(section);
                    laidOut[i] = section.Document;
                }

                var totalPages = document.Composer.Pages.Count + prepared.Sum(p => p.Document.Pages.Count) + sections.Sum(s => s.Pdf?.PageCount ?? 0);
                var plan = new FileLayerPlan(layers, totalPages);
                if (sections.Count > 0 && sections[0].Pdf is not null)
                    ConfigureDocument(document, prepared.Count > 0 ? prepared[0].Document : null, config, plan);

                for (var i = 0; i < sections.Count; i++)
                {
                    if (sections[i].Pdf is { } pdf)
                        pdf.AppendTo(document.Composer, _renderContext, sections[i].Mode);
                    else
                        await RenderPagesCore(document, laidOut[i], config, plan);
                }

                // The links, destinations and outline of the files drawn on the pages, now that every page they can lead to exists.
                plan.Finish(document.Composer, _renderContext);
                ApplyPageLabels();
            }
            finally
            {
                foreach (var (htmlDocument, measure) in prepared)
                {
                    htmlDocument.Dispose();
                    measure.Dispose();
                }
            }
        }

        /// <summary>
        /// Told of the document of every declarative page twice, as it is made and once it is laid out (the flag), for the tests that pin what the builders make;
        /// null in production.
        /// </summary>
        internal static readonly System.Threading.AsyncLocal<Action<HtmlDocument, bool>?> DeclarativePageObserver = new();

        /// <summary>
        /// Builds one declarative page's tree, lays it out and renders it. The tree is built in code (see <c>PeachBrackets.Building</c>), so there
        /// is no HTML to parse: the style sheet, the page's own margin boxes and the geometry its builder fixed explicitly go to the document as given.
        /// </summary>
        private async Task<(HtmlDocument Document, PdfCanvas Measure)> PrepareDeclarativePage(Action<IPageDescriptor> pageHandler, PdfGenerateConfig config, DocumentBuildContext context, PeachPdfCssContent? stylesheet, (int Offset, int? Total)? numbering = null)
        {
            var pageDescriptor = DocumentBuilder.BuildPage(pageHandler, context);
            var page = pageDescriptor.Page;

            var orgPageSize = pageDescriptor.PageSizeOverride
                ?? ResolveConfiguredPageSize(config);

            if ((pageDescriptor.OrientationOverride ?? config.PageOrientation) == PageOrientation.Landscape)
            {
                orgPageSize = new Size(orgPageSize.Height, orgPageSize.Width);
            }

            _renderContext.NetworkLoader = config.NetworkLoader ?? new DataUriNetworkLoader();
            _renderContext.AllowLocalFileAccess = config.AllowLocalFileAccess;
            // A layout unit is a point; PixelsPerInch is a scale of the content (see PageScaleFor), not a finer unit.
            _renderContext.PixelsPerPoint = 1d;
            ApplyRasterizationSettings(config);

            var pageScale = PageScaleFor(config);
            var options = new HtmlDocumentOptions
            {
                PageWidthPoints = orgPageSize.Width,
                PageHeightPoints = orgPageSize.Height,
                PageScale = pageScale,
                MarginTopPoints = pageDescriptor.MarginTopOverride ?? config.MarginTop,
                MarginBottomPoints = pageDescriptor.MarginBottomOverride ?? config.MarginBottom,
                MarginLeftPoints = pageDescriptor.MarginLeftOverride ?? config.MarginLeft,
                MarginRightPoints = pageDescriptor.MarginRightOverride ?? config.MarginRight,
                SnapBoxDecorationsToCssPixels = config.SnapBoxDecorationsToCssPixels,
                SnapBorderWidthsToCssPixels = config.SnapBorderWidthsToCssPixels,
                DefaultLanguage = config.DefaultLanguage,
                CollectFormFields = config.EnableInteractivePdfForms,
                // A PDF is read at print quality at any size, not at one display's density.
                ImageSelection = new ImageSelectionOptions { Policy = ImageSelectionPolicy.HighestDensity },
                PageNumberOffset = numbering?.Offset ?? 0,
                TotalPagesOverride = numbering?.Total,
            };

            var htmlDocument = await HtmlDocument.CreateAsync(page, options, stylesheet?.StyleSheet);
            DeclarativePageObserver.Value?.Invoke(htmlDocument, false);
            if (pageDescriptor.PageLabelRequest is { } pageLabel)
                _sectionPageLabels.Add(htmlDocument, pageLabel);
            PdfCanvas? measure = null;
            try
            {
                var contentArea = htmlDocument.ContentArea;
                measure = PdfCanvas.CreateMeasuring(_renderContext, contentArea.Width, contentArea.Height);
                await htmlDocument.LayoutAsync(measure);
                DeclarativePageObserver.Value?.Invoke(htmlDocument, true);
                return (htmlDocument, measure);
            }
            catch
            {
                measure?.Dispose();
                htmlDocument.Dispose();
                throw;
            }
        }

        /// <summary>Whether a <c>Content-Type</c> names XHTML: <c>application/xhtml+xml</c>, ignoring case and any parameters.</summary>
        internal static bool IsXhtmlContentType(string? contentType)
        {
            if (string.IsNullOrWhiteSpace(contentType)) return false;

            var end = contentType.IndexOf(';');
            var mediaType = (end < 0 ? contentType : contentType[..end]).Trim();
            return string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
        }

        internal static HtmlDocumentOptions ToDocumentOptions(PdfGenerateConfig config, Size sheet)
        {
            ValidateAnimationProgress(config);

            return new HtmlDocumentOptions
            {
                PageWidthPoints = sheet.Width,
                PageHeightPoints = sheet.Height,
                PageScale = PageScaleFor(config),
                MarginTopPoints = config.MarginTop,
                MarginRightPoints = config.MarginRight,
                MarginBottomPoints = config.MarginBottom,
                MarginLeftPoints = config.MarginLeft,
                ColorScheme = config.PreferredColorScheme == PdfColorScheme.Dark ? ColorSchemePreference.Dark : ColorSchemePreference.Light,
                IgnoreAuthorStyleSheets = config.IgnoreAuthorStyleSheets,
                EnableTexMath = config.EnableTexMath,
                DocumentMode = config.DocumentMode switch
                {
                    PdfDocumentMode.NoQuirks => DocumentMode.NoQuirks,
                    PdfDocumentMode.LimitedQuirks => DocumentMode.LimitedQuirks,
                    PdfDocumentMode.Quirks => DocumentMode.Quirks,
                    _ => null
                },
                Syntax = config.DocumentSyntax == PdfDocumentSyntax.Xml ? DocumentSyntax.Xml : DocumentSyntax.Html,
                ScriptHost = config.ScriptHost,
                MediaProvider = config.MediaProvider,
                MaxLayoutPasses = config.MaxLayoutPasses,
                SnapBoxDecorationsToCssPixels = config.SnapBoxDecorationsToCssPixels,
                SnapBorderWidthsToCssPixels = config.SnapBorderWidthsToCssPixels,
                AnimationProgress = config.AnimationProgress,
                DefaultLanguage = string.IsNullOrEmpty(config.DefaultLanguage) ? null : config.DefaultLanguage,
                CollectFormFields = config.EnableInteractivePdfForms,
                // A PDF is read at print quality at any size, not at one display's density.
                ImageSelection = new ImageSelectionOptions { Policy = ImageSelectionPolicy.HighestDensity },
            };
        }

        /// <summary>
        /// The content-source-agnostic half of page generation: metadata/XMP/output-intent/tagging/form
        /// setup, one PDF page per fragmentainer (paint, footnote area, margin boxes), and the
        /// whole-document link/form-field/bookmark passes at the end. Reads only already-resolved
        /// <paramref name="htmlDocument"/> state (its fragment tree, page rules, document metadata/language) -
        /// nothing here is specific to how that container's content tree was built, so this is shared
        /// verbatim between the HTML path (<see cref="AddPdfPages(PeachPdfDocument, string?, PdfGenerateConfig, PeachPdfCssContent?)"/>,
        /// after its own <c>SetContent</c>/<c>ShrinkToFit</c> setup above) and the declarative
        /// document-building path that builds a <c>Html.Dom.CssBox</c> tree directly instead
        /// of parsing HTML. The caller owns its own measure context and disposes it after this returns.
        /// </summary>
        private async Task RenderPagesCore(PeachPdfDocument document, HtmlDocument htmlDocument, PdfGenerateConfig config, FileLayerPlan? fileLayers = null, PdfScriptSettings? scriptSettings = null, double? pageScale = null)
        {
            // The scripts have all run and the layout is final: a script that asked for the conversion to fail ends it before anything is written,
            // and the files a script asked to attach are read now, while this call can still wait for them.
            scriptSettings?.ThrowIfFailed();
            var scriptFiles = scriptSettings is null ? null : await scriptSettings.LoadAttachmentsAsync(LoadAttachmentAsync);

            // Whole-document format, document information, and what the claimed conformance level requires of the file (the output
            // intent, the XMP packet, embedded files, the language) - established once, and checked against any earlier call on this
            // document. Everything that depends on this render's content (title, language, creation date) is known by now.
            ConfigureDocument(document, htmlDocument, config, fileLayers, scriptSettings, scriptFiles);

            // PDF/A-1a/2a/3a build on tagged-PDF output (StructureTagBuilder below) and additionally require a real document language,
            // which Configure has already checked.
            var isAccessibleConformance = config.PdfAConformance is
                PdfAConformance.PdfA1A or PdfAConformance.PdfA2A or PdfAConformance.PdfA3A
                || config.PdfUAConformance != PdfUAConformance.None;

            // Only constructed when tagging is enabled - CssBox.PaintImp's tagging wrapper checks
            // HtmlContainerInt.StructureTagBuilder for null and skips all classification/bookkeeping
            // when it's not set, so this is the single point that gates the whole feature off by
            // default. An accessible PdfAConformance level forces this on even if EnableTaggedPdf was
            // left false - config itself is never mutated.
            var structureTagBuilder = (config.EnableTaggedPdf || isAccessibleConformance)
                ? new StructureTagBuilder(document.Composer.CreateTagRecorder(requireAlternateText: isAccessibleConformance))
                : null;
            htmlDocument.StructureTagSink = structureTagBuilder;

            // Same shape as structureTagBuilder above: only constructed when interactive PDF forms are
            // enabled - FragmentContentPainters.For and HandleFormFields (below) both check
            // HtmlContainerInt.FormFieldBuilder for null and skip all classification/bookkeeping when
            // it's not set, so this is the single point that gates the whole feature off by default.
            var formFieldBuilder = config.EnableInteractivePdfForms ? new FormFieldBuilder(document.Composer.CreateFormBuilder(_renderContext, "PeachPDFField")) : null;

            // One PDF page per page of the laid-out document, painted onto the canvas the PDF page hands out. The sheet size is each page's own
            // resolved physical size, in true PDF points - it already falls back to the document's base size whenever no @page rule overrides it.
            // The outline entries and form fields below name pages of this section, which are not the document's first pages when an earlier
            // section or an added PDF came before it.
            var pageBase = document.Composer.Pages.Count;
            var scale = pageScale ?? PageScaleFor(config);
            foreach (var htmlPage in htmlDocument.Pages)
            {
                var pageNumber = document.Composer.Pages.Count + 1;
                // A page laid out on a sheet `scale` times the size of the one it is drawn on is drawn at 1 / scale of its size.
                var page = document.Composer.AddPage(htmlPage.WidthPoints / scale, htmlPage.HeightPoints / scale);
                page.SetContentScale(1 / scale);
                if (htmlPage.HasPrintBoxes)
                    page.SetPrintBoxes(htmlPage.BleedPoints, htmlPage.MarksPoints);

                structureTagBuilder?.BeginPage(page);

                fileLayers?.Paint(page, pageNumber, underlay: true, structureTagBuilder?.Recorder);

                await htmlDocument.PaintPageAsync(htmlPage.Index, page.Canvas);

                fileLayers?.Paint(page, pageNumber, underlay: false, structureTagBuilder?.Recorder);

                page.Finish();
            }

            // Hand the painter's clip findings to the caller. Drained here, after the page loop, and
            // before `container` (a `using`) is disposed at the end of this method - it is the only
            // point where the whole render's collection exists and is still reachable.
            // Appended, not assigned. AddPdfPages is a repeatable public API - a caller adds more
            // pages to an existing document across several calls, each building its own container
            // and its own report - so replacing the property wholesale would silently discard the
            // findings of every earlier call. PeachPdfDocument.PageCount accumulates across the same
            // calls via the underlying PdfDocument; a report whose whole purpose is not to lose
            // information quietly should not be the one member that does.
            document.ClipReport.Append(htmlDocument.ClippedText.Select(w =>
                new ClippedWord(w.Text, w.DrawnWidth, w.VisibleWidth, w.DrawnHeight, w.VisibleHeight)));

            // Finalizes /ParentTree page-keyed entries before the links (which, when tagging is
            // enabled, append further annotation-keyed entries to the same tree: the document hands each
            // link it puts on a page's canvas to the structure builder - see StructureTagBuilder.LinkAdded).
            structureTagBuilder?.Finish();
            if (structureTagBuilder is not null && config.PdfUAConformance != PdfUAConformance.None)
                document.AccessibilityWarnings = [.. document.AccessibilityWarnings, .. structureTagBuilder.Recorder.CheckStructure()];

            // The hyperlinks, the form controls and the outline, worked out from the laid-out pages in terms of pages and points. The
            // links go on the canvas of their page like any other drawing call (the PDF canvas writes them as link annotations); the
            // form fields and outline entries are made from them below.
            var annotations = htmlDocument.Annotations;
            foreach (var htmlPage in htmlDocument.Pages)
            {
                // Every page of this call is painted by now, which is when the links' places are known. The pages go in the composer in
                // order, after whatever an earlier call added.
                var composerIndex = document.Composer.Pages.Count - htmlDocument.Pages.Count + htmlPage.Index;
                htmlDocument.PaintLinks(htmlPage.Index, document.Composer.Pages[composerIndex].Canvas);
            }

            if (formFieldBuilder != null)
            {
                HandleFormFields(document.Composer, annotations, formFieldBuilder, pageBase);
            }

            // A closed <details> a reader can open: its content is drawn into a hidden widget the summary's click shows. Hide actions are not
            // allowed in the archival and accessibility profiles, so those documents keep the closed page only.
            if (config.EnableInteractivePdfDetails && config.PdfAConformance == PdfAConformance.None && config.PdfXConformance == PdfXConformance.None
                && config.PdfUAConformance == PdfUAConformance.None)
            {
                await HandleDisclosuresAsync(document.Composer, htmlDocument, pageBase);
            }

            // The -peachpdf-pdf-annotation-* annotations (notes, text marks, shapes, attached-file icons). Unconditional, like the outline: a
            // document that asks for none collects none and adds nothing.
            if (annotations.Annotations.Count > 0)
            {
                HandleAnnotations(document.Composer, annotations, pageBase);
            }

            // PDF outline (bookmarks) - CSS-default-driven (h1-h6 default to bookmark-level 1-6 via the
            // UA stylesheet, everything else defaults to none), so this is unconditional: a document
            // with no headings simply collects zero bookmarks above and adds no outline.
            document.Composer.AddBookmarks(annotations.Bookmarks.Select(b => ToBookmark(b, pageBase)));

            // Labels the document's own @page rules asked for (-peachpdf-pdf-page-label), moved to where this document's pages sit in the file.
            if (annotations.PageLabels.Count > 0)
                document.Composer.AddPageLabels(annotations.PageLabels.Select(l => new PdfPageLabelRange(pageBase + l.PageIndex, ToLabelStyle(l.Style), l.Prefix.Length == 0 ? null : l.Prefix, l.Start)));

            // A declarative section's own page label starts at the first page it drew.
            if (_sectionPageLabels.TryGetValue(htmlDocument, out var sectionLabel) && htmlDocument.Pages.Count > 0)
                document.Composer.AddPageLabels([new PdfPageLabelRange(pageBase, sectionLabel.Style, sectionLabel.Prefix, sectionLabel.StartNumber)]);
        }

        #region Private/Protected methods

        private static PdfPageLabelStyle ToLabelStyle(PeachBrackets.Annotations.PageLabelStyle style) => style switch
        {
            PeachBrackets.Annotations.PageLabelStyle.Decimal => PdfPageLabelStyle.Decimal,
            PeachBrackets.Annotations.PageLabelStyle.RomanUpper => PdfPageLabelStyle.RomanUpper,
            PeachBrackets.Annotations.PageLabelStyle.RomanLower => PdfPageLabelStyle.RomanLower,
            PeachBrackets.Annotations.PageLabelStyle.LettersUpper => PdfPageLabelStyle.LettersUpper,
            PeachBrackets.Annotations.PageLabelStyle.LettersLower => PdfPageLabelStyle.LettersLower,
            _ => PdfPageLabelStyle.None,
        };

        /// <summary>
        /// Fixes the document's format and information from <paramref name="config"/> and the first generated section (see the comments in
        /// <see cref="RenderPagesCore"/>). A document made only of added PDFs has no section to take a title or language from, so it gets the
        /// configured ones.
        /// </summary>
        private static void ConfigureDocument(PeachPdfDocument document, HtmlDocument? htmlDocument, PdfGenerateConfig config, FileLayerPlan? fileLayers,
            PdfScriptSettings? scriptSettings = null, IReadOnlyList<PdfAttachment>? scriptFiles = null)
        {
            var embeddings = PdfEmbeddingPlan.Create(config);
            var composerOptions = BuildComposerOptions(config, htmlDocument, embeddings, scriptSettings);
            foreach (var file in scriptFiles ?? [])
                composerOptions.EmbeddedFiles.Add(file.ToEngine());

            fileLayers?.ApplyDocumentInformation(composerOptions, canAttachFiles: config.PdfAConformance is PdfAConformance.None or PdfAConformance.PdfA3A or PdfAConformance.PdfA3B or PdfAConformance.PdfA3U or PdfAConformance.PdfA4E or PdfAConformance.PdfA4F);
            document.Composer.Configure(composerOptions);
        }

        /// <summary>An outline entry the HTML core collected, as the PDF writer's own.</summary>
        private static PdfBookmark ToBookmark(Bookmark bookmark, int pageBase) => new(bookmark.Level, bookmark.Title, bookmark.IsOpen)
        {
            Uri = bookmark.Uri,
            PageIndex = bookmark.Destination?.PageIndex + pageBase,
            TopPoints = bookmark.Destination?.Top ?? 0,
            StructureTarget = bookmark.Destination?.Target is { } target ? target : null,
        };

        /// <summary>
        /// The options the document is configured with for one render call: the whole-document format settings from
        /// <paramref name="config"/>, and the document information - a non-empty field of <see cref="PdfGenerateConfig.Metadata"/> wins over
        /// the value extracted from the HTML, and a missing one falls back to it.
        /// </summary>
        private static PeachDrawing.PDF.PdfComposerOptions BuildComposerOptions(PdfGenerateConfig config, HtmlDocument? htmlDocument, PdfEmbeddingPlan embeddings,
            PdfScriptSettings? script = null)
        {
            var metadata = htmlDocument?.Metadata;
            var overrides = config.Metadata;

            // What a script sets stands in for the document's own information, and gives way to what the configuration set explicitly.
            static string? Pick(string? configured, string? scripted, string? fromDocument) =>
                !string.IsNullOrEmpty(configured) ? configured : !string.IsNullOrEmpty(scripted) ? scripted : fromDocument;

            var options = new PeachDrawing.PDF.PdfComposerOptions
            {
                Title = Pick(overrides?.Title, script?.Title, metadata?.Title),
                Author = Pick(overrides?.Author, script?.Author, metadata?.Author),
                Subject = Pick(overrides?.Subject, script?.Subject, metadata?.Subject),
                Keywords = Pick(overrides?.Keywords, script?.Keywords, metadata?.Keywords),
                Creator = overrides?.Creator ?? script?.Creator ?? metadata?.Generator ?? PeachPdfProductInfo.Generator,
                Producer = PeachPdfProductInfo.Generator,
                // An HTML-extracted date (<meta name="date" content="2024-03-15">) carries no timezone of its own, so it is read as local
                // time, which is also how the PDF date it is written as is interpreted.
                CreationDate = overrides?.CreationDate
                    ?? (metadata?.Date is { } htmlDate ? new DateTimeOffset(DateTime.SpecifyKind(htmlDate, DateTimeKind.Local)) : null),
                // Resolved by SetContent: the document's own <html lang> takes priority, else PdfGenerateConfig.DefaultLanguage.
                Language = !string.IsNullOrEmpty(script?.Language) ? script.Language : htmlDocument?.Language ?? (string.IsNullOrEmpty(config.DefaultLanguage) ? null : config.DefaultLanguage),
                Version = config.PdfVersionExplicit ? config.PdfVersion.ToEngine() : null,
                Conformance = config.PdfAConformance.ToEngine(),
                XConformance = config.PdfXConformance.ToEngine(),
                UAConformance = config.PdfUAConformance.ToEngine(),
                ColorOptions = config.ColorOptions.ToEngine(),
                WriteXmpMetadata = script?.XmpMetadata ?? config.EnableXmpMetadata,
                FacturX = embeddings.FacturX,
                // A script can ask for encryption on a document that has none configured, never change or drop what the configuration set.
                Encryption = (config.Encryption ?? script?.BuildEncryption()).ToEngine(),
                Signing = config.Signing.ToEngine(),
                CompressContentStreams = script?.Compress ?? config.CompressContentStreams,
                Linearize = config.Linearize,
                BrotliCompression = config.BrotliCompression,
                JxlPassthrough = config.JxlPassthrough,
                ImageCompression = config.ImageCompression.ToEngine(),
                DownscaleImages = config.DownscaleImages,
                DownscaleQuality = config.DownscaleQuality,
                MaximumDownscaleMultiplier = config.MaximumDownscaleMultiplier,
                FlattenTransparency = config.TransparencyPolicy == TransparencyPolicy.Flatten,
                PortableColorFilters = config.PortableColorFilters,
                PageMode = (config.PageMode ?? script?.PageMode)?.ToEngine(),
                PageLayout = (config.PageLayout ?? script?.PageLayout)?.ToEngine(),
                OpenAction = (config.OpenAction ?? script?.OpenAction)?.ToEngine(),
                Viewer = MergeViewerOptions(config.ViewerOptions, script).ToEngine(),
            };

            foreach (var property in overrides?.CustomXmpProperties ?? [])
                options.CustomXmpProperties.Add(property);

            foreach (var file in embeddings.Files)
                options.EmbeddedFiles.Add(file);

            return options;
        }

        // The viewer preferences of the configuration with what a script adds: a flag either one sets stays set, a choice the configuration made wins.
        private static PdfViewerOptions? MergeViewerOptions(PdfViewerOptions? configured, PdfScriptSettings? script)
        {
            if (script is null || (script.DisplayDocTitle is not true && script.PrintScaling is null && script.Duplex is null))
                return configured;

            return new PdfViewerOptions
            {
                DisplayDocTitle = configured?.DisplayDocTitle == true || script.DisplayDocTitle == true,
                HideToolbar = configured?.HideToolbar ?? false,
                HideMenubar = configured?.HideMenubar ?? false,
                HideWindowUI = configured?.HideWindowUI ?? false,
                FitWindow = configured?.FitWindow ?? false,
                CenterWindow = configured?.CenterWindow ?? false,
                PrintScaling = configured?.PrintScaling ?? script.PrintScaling,
                Duplex = configured?.Duplex ?? script.Duplex,
            };
        }

        // The bytes of a file a script attached: resolved against the document's address and read through the same loader as its images.
        private async Task<byte[]?> LoadAttachmentAsync(string url)
        {
            var uri = new Uri(url, UriKind.RelativeOrAbsolute);
            if (!uri.IsAbsoluteUri && _renderContext.NetworkLoader.BaseUri is { } baseUri)
                uri = new Uri(baseUri, uri);

            var response = await _renderContext.NetworkLoader.GetResourceStream(uri);
            if (response?.ResourceStream is not { } stream)
                return null;

            await using (stream)
            {
                using var buffer = new System.IO.MemoryStream();
                await stream.CopyToAsync(buffer);
                return buffer.ToArray();
            }
        }

        /// <summary>
        /// The page size a <see cref="PdfGenerateConfig"/> asks for: its <see cref="PdfGenerateConfig.PageSize"/>, else the
        /// <see cref="PdfGenerateConfig.ManualPageWidth"/> by <see cref="PdfGenerateConfig.ManualPageHeight"/> it was given, else US Letter. A bare
        /// <c>new PdfGenerateConfig()</c> sets none of them, and a 0pt page would have no content area. CSS Paged Media 3 leaves an
        /// <c>auto</c> page size to the user agent, and this is the one this library picks.
        /// </summary>
        private static Size ResolveConfiguredPageSize(PdfGenerateConfig config) =>
            config.PageSize != PageSize.Undefined ? PageSizeConverter.ToSize(config.PageSize)
            : config.ManualPageWidth > 0 && config.ManualPageHeight > 0 ? new Size(config.ManualPageWidth, config.ManualPageHeight)
            : PageSizeConverter.ToSize(PageSize.Letter);

        /// <summary>
        /// How much content is shrunk by, as <see cref="PdfGenerateConfig.PixelsPerInch"/> asks for it: a CSS pixel is 1/96 inch, so 96 (the
        /// default) leaves content at its CSS size (0.75pt to the pixel), 144 draws it two thirds the size (a pixel is 0.5pt) and 72 at four thirds
        /// (a pixel is 1pt). <see cref="PdfGenerateConfig.ShrinkToFit"/>, <see cref="PdfGenerateConfig.ScaleToPageSize"/> and
        /// <see cref="PdfGenerateConfig.MinContentWidth"/> go on from there.
        /// </summary>
        internal static double PageScaleFor(PdfGenerateConfig config)
        {
            if (!(config.PixelsPerInch > 0) || double.IsInfinity(config.PixelsPerInch))
            {
                throw new ArgumentOutOfRangeException(nameof(config), config.PixelsPerInch,
                    "PdfGenerateConfig.PixelsPerInch must be a positive, finite number.");
            }

            return config.PixelsPerInch / PdfGenerateConfig.CssPixelsPerInch;
        }

        /// <summary>
        /// Whether a <c>ScaleToPageSize</c>/<c>ShrinkToFit</c> render needs its font-cache clear,
        /// full HTML/CSS re-parse, and second layout pass, or whether the measurement pass already
        /// used the correct <c>HtmlRenderContext.PixelsPerPoint</c> (the common case: ordinary
        /// non-overflowing content already fits the page, so no rescale is needed). The comparison
        /// is exact rather than epsilon-based - <paramref name="effectivePixelsPerPoint"/> is either
        /// <paramref name="currentPixelsPerPoint"/> read back unchanged (no rescale needed) or a
        /// freshly computed, genuinely different value, never a value that merely rounds close to it.
        /// </summary>
        internal static bool NeedsRescale(double currentPixelsPerPoint, double effectivePixelsPerPoint) =>
            effectivePixelsPerPoint != currentPixelsPerPoint;

        /// <summary>
        /// Rejects an <see cref="PdfGenerateConfig.AnimationProgress"/> that is not a number from 0 to 1 (NaN, the
        /// infinities, negative and above 1), so every entry point - HTML and declarative alike - treats it alike.
        /// </summary>
        internal static void ValidateAnimationProgress(PdfGenerateConfig config)
        {
            if (config.AnimationProgress is { } animationProgress && !(animationProgress >= 0 && animationProgress <= 1))
            {
                throw new ArgumentOutOfRangeException(nameof(config), animationProgress,
                    "PdfGenerateConfig.AnimationProgress must be a number from 0 to 1.");
            }
        }

        /// <summary>
        /// Creates AcroForm fields/widgets for the collected form controls, one per page.
        /// </summary>
        private static void HandleFormFields(PdfComposer composer, DocumentAnnotations annotations, FormFieldBuilder formFieldBuilder, int pageBase)
        {
            foreach (var field in annotations.FormFields)
            {
                if (field.PageIndex + pageBase >= composer.Pages.Count)
                    continue;

                formFieldBuilder.AddField(composer.Pages[field.PageIndex + pageBase], field);
            }
        }

        /// <summary>
        /// Gives each <c>&lt;details&gt;</c> of the pages that a reader can open or close the widgets that do it: for a closed one a hidden widget holding its opened content and a button over its summary that shows it, for an open one the collapsed page and a button over its summary that shows that.
        /// </summary>
        private async Task HandleDisclosuresAsync(PdfComposer composer, HtmlDocument htmlDocument, int pageBase)
        {
            if (htmlDocument.Pages.Count == 0)
                return;

            var first = htmlDocument.Pages[0];
            IReadOnlyList<PageDisclosure> disclosures;
            using (var measuring = PdfCanvas.CreateMeasuring(_renderContext, new Size(first.WidthPoints, first.HeightPoints)))
                disclosures = await htmlDocument.GetDisclosuresAsync(measuring);

            if (disclosures.Count == 0)
                return;

            var builder = composer.CreateFormBuilder(_renderContext, "PeachPDFDetails");
            foreach (var disclosure in disclosures)
            {
                if (disclosure.PageIndex + pageBase >= composer.Pages.Count)
                    continue;

                var captured = disclosure;
                await builder.AddDisclosureAsync(composer.Pages[disclosure.PageIndex + pageBase], new PdfDisclosureDefinition
                {
                    ToggleBounds = disclosure.ToggleBounds,
                    ContentBounds = disclosure.ContentBounds,
                    PixelsPerPoint = _renderContext.LayoutUnitsPerPoint,
                    AccessibleName = disclosure.AccessibleName,
                    PaintContent = canvas => htmlDocument.PaintDisclosureAsync(captured, canvas),
                    InitiallyOpen = disclosure.InitiallyOpen,
                    PaintHeading = disclosure.InitiallyOpen ? canvas => htmlDocument.PaintDisclosureHeadingAsync(captured, canvas) : null,
                });
            }
        }

        /// <summary>
        /// Writes the collected <c>-peachpdf-pdf-annotation-*</c> annotations onto their pages. An attached-file annotation points at a file
        /// the document already embeds (<see cref="PdfGenerateConfig.Attachments"/>), so the file is stored once.
        /// </summary>
        private void HandleAnnotations(PdfComposer composer, DocumentAnnotations annotations, int pageBase)
        {
            var builder = new AnnotationBuilder(composer.CreateAnnotationBuilder(_renderContext), _renderContext, composer.EmbeddedFileNames);
            foreach (var annotation in annotations.Annotations)
            {
                if (annotation.PageIndex + pageBase >= composer.Pages.Count)
                    continue;

                builder.Add(composer.Pages[annotation.PageIndex + pageBase], annotation);
            }
        }

        #endregion
    }
}