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

#nullable enable

using PeachDrawing.Core;
using PeachPDF.Network;
using System.Collections.Generic;

namespace PeachPDF
{
    /// <summary>
    /// The settings for generating PDF using <see cref="PdfGenerator"/>
    /// </summary>
    public sealed class PdfGenerateConfig
    {
        #region Fields/Consts

        /// <summary>
        /// the top margin between the page start and the text
        /// </summary>
        private int _marginTop = 10;

        /// <summary>
        /// the bottom margin between the page end and the text
        /// </summary>
        private int _marginBottom = 10;

        /// <summary>
        /// the left margin between the page start and the text
        /// </summary>
        private int _marginLeft = 10;

        /// <summary>
        /// the right margin between the page end and the text
        /// </summary>
        private int _marginRight = 10;

        #endregion

        /// <summary>The number of CSS pixels to an inch of paper in CSS itself: <see cref="PixelsPerInch"/>'s default, at which content is drawn at its CSS size.</summary>
        internal const double CssPixelsPerInch = 96d;

        /// <summary>
        /// How many CSS pixels fit in an inch of the printed page, which sets how large content is drawn: 96 (the default) is CSS's own size, a pixel
        /// 1/96 inch (0.75pt); 72 makes a pixel one point, so content is a third larger and less fits across the page; 144 makes a pixel half a point,
        /// so content is a third smaller and half again as much fits across and down - the way a web browser's print scale makes more fit on a
        /// page. The page size and margins do not change. Must be positive and finite.
        /// </summary>
        public double PixelsPerInch { get; set; } = CssPixelsPerInch;

        /// <summary>
        /// When set to true, this renders the page and scales the content (as <see cref="PixelsPerInch"/> does) so that it fits the page across,
        /// shrinking it as much as it takes. Unlike <see cref="ShrinkToFit"/> it also follows <see cref="MinContentWidth"/> below the page's own width,
        /// which draws narrower content larger to fill the page
        /// </summary>
        public bool ScaleToPageSize { get; set; }

        /// <summary>
        /// When set to true, scales the content down (as <see cref="PixelsPerInch"/> does) only if it is wider than the page, by as much as it takes to
        /// fit across, so nothing is cut off at the right edge
        /// </summary>
        public bool ShrinkToFit { get; set; }

        /// <summary>
        /// When set to a positive number, scales the content down (as <see cref="PixelsPerInch"/> does) so that the page lays out at least this many
        /// points wide, as a browser would for a page of that width
        /// </summary>
        public double MinContentWidth { get; set; }

        /// <summary>
        /// The color scheme reported to <c>@media (prefers-color-scheme: ...)</c> queries.
        /// Defaults to <see cref="PdfColorScheme.Light"/>; set to <see cref="PdfColorScheme.Dark"/>
        /// to render the document's dark-mode styles.
        /// </summary>
        public PdfColorScheme PreferredColorScheme { get; set; } = PdfColorScheme.Light;

        /// <summary>
        /// The mode the HTML is laid out in. <see cref="PdfDocumentMode.Auto"/> (the default) takes it from the DOCTYPE as a browser does, so
        /// HTML with no DOCTYPE, which is common when a fragment is handed to a PDF library, gets the quirks of a browser's quirks mode:
        /// class and ID selectors ignore case, <c>#</c> may be left off a color and <c>px</c> off a length, the first paragraph of a
        /// <c>body</c> or table cell has no top margin, a table does not inherit the body's font, and the other rules of the Quirks Mode
        /// Standard. Set <see cref="PdfDocumentMode.NoQuirks"/> to lay such HTML out by the standards, or add <c>&lt;!DOCTYPE html&gt;</c>.
        /// </summary>
        public PdfDocumentMode DocumentMode { get; set; } = PdfDocumentMode.Auto;

        /// <summary>
        /// How the HTML is parsed. <see cref="PdfDocumentSyntax.Auto"/> (the default) parses a document as XHTML, with an XML parser, when the loader
        /// that supplies it reports <c>application/xhtml+xml</c> (a <c>.xhtml</c> or <c>.xht</c> file, an HTTP response of that type), and as HTML
        /// otherwise; a string passed to <c>GeneratePdf</c> is HTML unless this says <see cref="PdfDocumentSyntax.Xml"/>. XHTML must be well-formed:
        /// anything else throws <see cref="HtmlRenderException"/>.
        /// </summary>
        public PdfDocumentSyntax DocumentSyntax { get; set; } = PdfDocumentSyntax.Auto;

        /// <summary>
        /// The host that runs the document's <c>&lt;script&gt;</c> elements, or null (the default) to leave scripting off, in which case scripts are
        /// ignored. Add the <c>PeachBrackets.Scripting</c> package and set a <c>JintScriptHost</c> to run JavaScript while the document loads; what the
        /// scripts leave in the document is what is rendered. PeachPDF itself does not depend on that package.
        /// </summary>
        public PeachBrackets.ScriptHosting.IScriptHost? ScriptHost { get; set; }

        /// <summary>
        /// What plays the document's <c>audio</c> and <c>video</c> elements, or <see langword="null"/> (the default): PeachPDF decodes no media itself, so
        /// a <c>video</c> then shows its <c>poster</c>. With a provider (see <c>PeachBrackets.Media.IMediaProvider</c>) a <c>video</c> is drawn as its first
        /// picture, or the one at a <c>#t=</c> media fragment of its address, and the PDF holds that picture as an image.
        /// </summary>
        public PeachBrackets.Media.IMediaProvider? MediaProvider { get; set; }

        /// <summary>
        /// How many times a script host may change the laid-out document and have it laid out again (a script that registers a function to run after
        /// layout and then changes the document). When the limit is reached the last change is not laid out. The default is 16; 0 means no limit, which
        /// lets a script that changes the document on every pass run forever. Only meaningful with a <see cref="ScriptHost"/>.
        /// </summary>
        public int MaxLayoutPasses { get; set; } = 16;

        /// <summary>
        /// Global objects to add to the document's scripts, in addition to what the script host provides: each is a <see cref="PeachBrackets.ScriptHosting.ScriptApi"/>
        /// with properties, methods and events, which the host installs by name. Only used when <see cref="ScriptHost"/> is set. An object serves one
        /// document, so a configuration that renders several documents should add fresh objects for each.
        /// </summary>
        public ICollection<PeachBrackets.ScriptHosting.ScriptApi> ScriptApis { get; } = [];

        /// <summary>
        /// What a PDF viewer shows beside the pages when it opens the file, or null (the default) to leave it to the writer: the bookmarks when the
        /// document has any, otherwise only the pages. A script can set it through the <c>PDF</c> object when this is null.
        /// </summary>
        public PdfPageMode? PageMode { get; set; }

        /// <summary>How a PDF viewer lays the pages out when it opens the file, or null (the default) to leave it to the viewer.</summary>
        public PdfPageLayout? PageLayout { get; set; }

        /// <summary>
        /// What a PDF viewer does as it opens the file besides showing the first page, or null (the default) for nothing. <see cref="PdfOpenAction.Print"/>
        /// is not allowed with <see cref="PdfAConformance"/> or <see cref="PdfXConformance"/>.
        /// </summary>
        public PdfOpenAction? OpenAction { get; set; }

        /// <summary>Preferences for how a PDF viewer shows the file and offers to print it, or null (the default) for none.</summary>
        public PdfViewerOptions? ViewerOptions { get; set; }

        /// <summary>
        /// When set to <c>true</c>, the document's own author style sheets (its <c>&lt;style&gt;</c>
        /// elements and <c>&lt;link rel="stylesheet"&gt;</c> references) are ignored — only the user-agent
        /// default styles and any caller-supplied stylesheet (the <c>cssData</c> argument) are applied.
        /// Inline <c>style</c> attributes are not affected. Defaults to <c>false</c>.
        /// </summary>
        public bool IgnoreAuthorStyleSheets { get; set; }

        /// <summary>
        /// When set to <c>true</c>, LaTeX math in the document is turned into MathML: the <c>span</c> and <c>div</c> elements with class <c>math</c> that Markdown
        /// processors write, and the <c>\(…\)</c>, <c>\[…\]</c>, <c>$$…$$</c> and <c>$…$</c> in running text. Defaults to <c>false</c>.
        /// </summary>
        public bool EnableTexMath { get; set; }

        /// <summary>
        /// Optional overrides for the generated PDF's document-information metadata (title, author,
        /// subject, keywords, creator). When non-null, each non-null field overrides the corresponding
        /// value extracted from the HTML source; when null (the default) all metadata comes from the HTML.
        /// </summary>
        public PdfDocumentMetadata? Metadata { get; set; } = null;

        /// <summary>
        /// the page size to use for each page in the generated pdf. When left <see cref="PageSize.Undefined"/> and no
        /// <see cref="ManualPageWidth"/>/<see cref="ManualPageHeight"/> are set, pages are US Letter; an <c>@page { size }</c> rule in the document still overrides it.
        /// </summary>
        public PageSize PageSize { get; set; }

        /// <summary>
        /// if the page size is undefined this allows you to set manually the page width in points (both dimensions must be positive, else the page is US Letter)
        /// </summary>
        public double ManualPageWidth { get; set; }

        /// <summary>
        /// if the page size is undefined this allows you to set manually the page height in points
        /// </summary>
        public double ManualPageHeight { get; set; }

        /// <summary>
        /// the orientation of each page of the generated pdf
        /// </summary>
        public PageOrientation PageOrientation { get; set; }

        /// <summary>
        /// The resources to load network content for the renderer.
        /// If null is provided, then an implementation that loads only the default document and any resources with data: URIs is provided
        /// We ship with MimeKit (MHTML) and HttpClient based implementations that can be used instead.
        /// </summary>
        public RNetworkLoader? NetworkLoader { get; set; } = null;

        /// <summary>
        /// Whether the document may reach the local file system. Defaults to <c>true</c>, preserving the
        /// historical behavior in which <c>file:</c> references are read from disk and relative references
        /// resolve against the current working directory.
        /// <para>
        /// Set to <c>false</c> when rendering untrusted input, or in a host with no meaningful file system
        /// (a browser/WebAssembly app). Two things then change: every <c>file:</c> resource request resolves
        /// to "not found", and a <see cref="NetworkLoader"/> with no <see cref="RNetworkLoader.BaseUri"/> of
        /// its own (<see cref="DataUriNetworkLoader"/> and <see cref="MimeKitNetworkLoader"/> are both in
        /// this category) no longer inherits the working directory as a base — so a relative reference goes
        /// unresolved rather than being turned into a <c>file:</c> URI and read from disk.
        /// </para>
        /// <para>
        /// This covers every resource the document asks for — <c>&lt;img&gt;</c>,
        /// <c>&lt;link rel="stylesheet"&gt;</c>, CSS <c>url()</c>, SVG <c>&lt;image href&gt;</c>, and
        /// <c>@font-face src: url()</c> — because they all resolve through one place. A deny wins even over
        /// an explicitly configured <see cref="FileUriNetworkLoader"/>.
        /// </para>
        /// <para>
        /// It does not restrict the root document, which is an input rather than a fetch: an HTML string
        /// passed to <c>GeneratePdf</c>, or a file a <see cref="FileUriNetworkLoader"/> was explicitly
        /// constructed with, is still read.
        /// </para>
        /// </summary>
        public bool AllowLocalFileAccess { get; set; } = true;

        /// <summary>
        /// A fallback language (e.g. <c>"en-US"</c>) used for language-dependent rendering — currently
        /// <c>hyphens: auto</c> automatic hyphenation and the Chinese and Japanese tailorings of
        /// <c>line-break</c> — only when the document itself declares none via
        /// <c>&lt;html lang="..."&gt;</c>. A document's own <c>lang</c> attribute always takes priority
        /// over this setting when present. Per the CSS Text spec, automatic hyphenation requires knowing
        /// the text's language; PeachPDF never guesses one on its own, so a document with no <c>lang</c>
        /// and no <see cref="DefaultLanguage"/> set will not be automatically hyphenated. Set this when
        /// you know your content's language out-of-band and want automatic hyphenation to apply anyway.
        /// </summary>
        public string? DefaultLanguage { get; set; } = null;

        /// <summary>
        /// the top margin between the page start and the text
        /// </summary>
        public int MarginTop
        {
            get => _marginTop;
            set
            {
                if (value > -1)
                    _marginTop = value;
            }
        }

        /// <summary>
        /// the bottom margin between the page end and the text
        /// </summary>
        public int MarginBottom
        {
            get => _marginBottom;
            set
            {
                if (value > -1)
                    _marginBottom = value;
            }
        }

        /// <summary>
        /// the left margin between the page start and the text
        /// </summary>
        public int MarginLeft
        {
            get => _marginLeft;
            set
            {
                if (value > -1)
                    _marginLeft = value;
            }
        }

        /// <summary>
        /// the right margin between the page end and the text
        /// </summary>
        public int MarginRight
        {
            get => _marginRight;
            set
            {
                if (value > -1)
                    _marginRight = value;
            }
        }

        /// <summary>
        /// Gets or sets whether PDF content streams are compressed with FlateDecode.
        /// Defaults to <c>true</c>. Set to <c>false</c> to produce human-readable PDF streams,
        /// which is useful for testing or debugging.
        /// </summary>
        public bool CompressContentStreams { get; set; } = true;

        /// <summary>
        /// Gets or sets whether the PDF is written in the linearized layout ("fast web view"): the first page's objects come first, then the
        /// other pages in order, with hint tables, so a viewer fetching the file over a network can show the first page before the rest has
        /// arrived. Defaults to <c>false</c>. A linearized file is slightly larger.
        /// </summary>
        public bool Linearize { get; set; }

        /// <summary>
        /// When set to <c>true</c>, PeachPDF emits a PDF/UA-style tagged structure tree
        /// (StructTreeRoot, MarkInfo, per-element structure elements and marked content)
        /// alongside the visual content, mapping the HTML element tree to standard PDF structure
        /// types (see the <c>-peachpdf-pdf-tag-type</c> CSS property for how the mapping is
        /// controlled). Defaults to <c>false</c> — tagging adds a real amount of extra
        /// object-model bookkeeping per page, so it is an explicit, informed opt-in.
        /// </summary>
        public bool EnableTaggedPdf { get; set; } = false;

        /// <summary>
        /// When set to <c>true</c>, the rectangle each box's decorations are painted on is snapped to
        /// whole CSS pixels (1px = 0.75pt), the way a browser does before it paints a box: every edge is
        /// rounded to the nearest pixel on its own, so a <c>1px</c> border covers exactly one device pixel
        /// of a viewer showing the page at 100% zoom instead of two half-covered ones (which reads as a
        /// wider, paler line), and the background, outline and shadows meet it on the same edges.
        /// <para>
        /// Layout is unaffected; only what is painted moves, by at most half a CSS pixel (0.375pt), so
        /// text can sit that far off its box. The <c>overflow</c> clip of a box and the collapsed borders
        /// of a table are snapped with it.
        /// </para>
        /// <para>
        /// Not snapped: replaced elements (<c>&lt;img&gt;</c>, inline <c>&lt;svg&gt;</c>, <c>&lt;iframe&gt;</c>,
        /// <c>&lt;math&gt;</c>), a <c>&lt;button&gt;</c> or <c>&lt;textarea&gt;</c> in its default appearance,
        /// multi-column rules, <c>@page</c> margin boxes and page borders, text decorations, list markers and
        /// anything under a transform. An edge where a box is cut across a page or line break stays where it is.
        /// </para>
        /// <para>
        /// In PDFium the page size decides the result, not this option: it rounds the page up to a whole number
        /// of pixels and fills plain rectangles without anti-aliasing, so on A4 it draws a 1px rule as two rows
        /// with the option on or off. A page whose size is a whole number of CSS pixels (such as
        /// <c>794px 1123px</c>) is crisp there either way. The option helps viewers that anti-alias fills.
        /// </para>
        /// <para>
        /// Defaults to <c>false</c>: the exact fractional geometry is what a PDF can express, and
        /// what other CSS print engines write.
        /// </para>
        /// </summary>
        public bool SnapBoxDecorationsToCssPixels { get; set; } = false;

        /// <summary>
        /// When set to <c>true</c>, a length-valued <c>border-width</c> (and <c>outline-width</c> and
        /// <c>column-rule-width</c>) is snapped to whole CSS pixels the way CSS Values 4's "snap a length as a
        /// border width" describes: a width above 0 and below 1px becomes 1px, and a width of 1px or more is
        /// rounded down to a whole number of pixels. This is what makes a <c>0.5px</c> border a visible 1px line
        /// in a browser. Unlike <see cref="SnapBoxDecorationsToCssPixels"/> it changes the used width and so the
        /// size of the box. A PDF has no device pixel, so the CSS pixel (0.75pt) is used. The keywords
        /// <c>thin</c>, <c>medium</c> and <c>thick</c> are left alone. Defaults to <c>false</c>.
        /// </summary>
        public bool SnapBorderWidthsToCssPixels { get; set; } = false;

        /// <summary>
        /// Renders CSS animations (<c>animation</c> and <c>@keyframes</c>) as the single frame a PDF can hold. A
        /// document has no clock, so instead of playing, every animation is sampled at this position in <em>its
        /// own</em> run, from <c>0</c> (the start) to <c>1</c> (the end). <c>null</c>, the default, leaves
        /// animations unapplied, so an element renders with its ordinary style, as it did before this option
        /// existed.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <c>0</c> renders each animation at its <c>0%</c> keyframe and <c>1</c> at the end of its run; a value
        /// between is that fraction of the run, eased and interpolated as a browser would at that moment. For an
        /// animation that runs a fixed number of times the run is all of its iterations, so <c>0.5</c> of
        /// <c>animation-iteration-count: 3</c> is half way through the second iteration. An
        /// <c>infinite</c> animation has no end, so its run is taken to be one iteration. <c>animation-direction</c>
        /// applies, so with <c>alternate</c> the first iteration still runs forward and <c>1</c> shows its
        /// <c>100%</c> keyframe.
        /// </para>
        /// <para>
        /// <c>animation-delay</c>, <c>animation-fill-mode</c> and <c>animation-play-state</c> do not change what is
        /// rendered: the frame is taken inside the run, whether or not a browser would have started it yet. Two
        /// animations with different durations are each sampled at the same fraction of their own run, not at the
        /// same time.
        /// </para>
        /// <para>
        /// CSS transitions never apply: a transition only runs after a style changes, and a document that has just
        /// loaded has no such change. The value must be a number from 0 to 1; anything else makes generation throw
        /// an <see cref="System.ArgumentOutOfRangeException"/>.
        /// </para>
        /// </remarks>
        public double? AnimationProgress { get; set; }

        /// <summary>
        /// When set to <c>true</c>, PeachPDF emits real, fillable AcroForm fields (text, checkbox,
        /// radio, select) for form elements whose resolved <c>-peachpdf-pdf-form-field</c> value
        /// requests one, instead of the default static box rendering. Defaults to <c>false</c> - an
        /// explicit, informed opt-in, exactly like <see cref="EnableTaggedPdf"/>.
        /// </summary>
        public bool EnableInteractivePdfForms { get; set; } = false;

        /// <summary>
        /// When <c>true</c> (the default), a closed <c>&lt;details&gt;</c> can be opened in a PDF reader: its content is drawn into a hidden
        /// form widget that a click on the summary shows over the page (and a click on it hides again), using PDF <c>Hide</c> actions
        /// and no script. The page itself still shows the closed state, so printing and readers that do not run actions are unaffected. Nothing
        /// reflows when it opens: the content covers what follows the summary. Skipped for a document that targets PDF/A, PDF/X or PDF/UA, which
        /// do not allow these actions; set to <c>false</c> to leave closed <c>details</c> as only their summaries.
        /// </summary>
        public bool EnableInteractivePdfDetails { get; set; } = true;

        /// <summary>
        /// The PDF/A (ISO 19005) conformance level to target. Defaults to <see cref="PeachPDF.PdfAConformance.None"/>
        /// - no PDF/A-specific work is done (see <see cref="PeachPDF.PdfAConformance.None"/> for exactly
        /// what that means). See <see cref="PeachPDF.PdfAConformance"/> for what each other level
        /// requires, including PDF/A-1's restriction on transparency and the accessible "A" levels'
        /// language requirement. Requesting any level other than <see cref="PeachPDF.PdfAConformance.None"/>
        /// implicitly enables an XMP metadata stream for that render regardless of
        /// <see cref="EnableXmpMetadata"/>.
        /// </summary>
        public PdfAConformance PdfAConformance { get; set; } = PdfAConformance.None;

        /// <summary>
        /// The PDF version to target. Defaults to <see cref="PeachPDF.PdfVersion.Pdf20"/> (ISO 32000-2), whose output
        /// compresses streams with Brotli unless <see cref="BrotliCompression"/> is turned off. Set it to
        /// <see cref="PeachPDF.PdfVersion.Pdf17"/> for a PDF 1.x file that every reader opens. Requesting a PDF/A or PDF/X
        /// level while leaving this property alone picks the version that standard needs: PDF 2.0 for the PDF/A-4 levels and
        /// <see cref="PeachPDF.PdfXConformance.X6"/>, and the PDF 1.4, 1.6 or 1.7 file of the earlier ones. Setting it
        /// explicitly to something the requested level cannot use - <see cref="PeachPDF.PdfVersion.Pdf17"/> with PDF/A-4 or
        /// PDF/X-6, <see cref="PeachPDF.PdfVersion.Pdf20"/> with any earlier level - throws.
        /// </summary>
        public PdfVersion PdfVersion
        {
            get => _pdfVersion;
            set
            {
                _pdfVersion = value;
                PdfVersionExplicit = true;
            }
        }

        private PdfVersion _pdfVersion = PdfVersion.Pdf20;

        /// <summary>Whether <see cref="PdfVersion"/> was assigned, as opposed to left at its default.</summary>
        internal bool PdfVersionExplicit { get; private set; }

        /// <summary>
        /// Off by default. When <c>true</c> and <see cref="PdfVersion"/> is <see cref="PeachPDF.PdfVersion.Pdf20"/>, PeachPDF
        /// compresses page content, fonts, embedded files and raster images' pixel data with the PDF 2.0
        /// <c>/BrotliDecode</c> filter instead of <c>/FlateDecode</c> - typically smaller output. The filter is not read by
        /// every PDF reader yet (PDFium, the engine behind Chrome's and Edge's viewers, and Acrobat show such a file as
        /// blank), so enable it only when you control the readers. Ignored (always off) for any other
        /// <see cref="PdfVersion"/>. Brotli comes from .NET's own encoder, or from the encoder a host registers with
        /// <c>PeachDrawing.Text.Compression.BrotliCompression.SetCompressor</c>; with neither, PeachPDF falls back to
        /// <c>/FlateDecode</c> silently.
        /// </summary>
        public bool BrotliCompression { get; set; }

        /// <summary>
        /// <b>Experimental, off by default.</b> When <c>true</c> and <see cref="PdfVersion"/> is
        /// <see cref="PeachPDF.PdfVersion.Pdf20"/>, an opaque, upright, non-animated gray or RGB JPEG XL image is embedded
        /// as its original bytes with the <c>/JXLDecode</c> filter instead of being decoded and recompressed. There is no
        /// published PDF filter for JPEG XL yet: the name and layout follow the only open-source design so far (an
        /// experimental PDFium decoder), so no shipping PDF reader opens such a file today. A JPEG XL with alpha, animation
        /// or CMYK always takes the normal raster path. Ignored for other <see cref="PdfVersion"/> values, and under
        /// <see cref="ImageCompression.Lossy"/> (which asks for JPEG re-encoding).
        /// </summary>
        public bool JxlPassthrough { get; set; }

        /// <summary>
        /// When set to <c>true</c>, PeachPDF emits an XMP metadata stream (the document catalog's
        /// <c>/Metadata</c> entry) alongside the classic Document Information dictionary - useful for
        /// digital-asset-management/archival pipelines that read XMP directly. This is independent of
        /// <see cref="PdfAConformance"/>: a caller can opt into an XMP stream without requesting PDF/A
        /// conformance at all. Defaults to <c>false</c>. <see cref="PdfAConformance"/> being anything
        /// other than <see cref="PeachPDF.PdfAConformance.None"/> forces an XMP stream to be written
        /// for that render regardless of this flag's value (PDF/A requires one), without mutating this
        /// config object.
        /// </summary>
        public bool EnableXmpMetadata { get; set; } = false;

        /// <summary>
        /// Files to embed in the generated PDF - for example the source data behind a report, or the
        /// supporting documents of an invoice. Each is listed in the PDF's attachments panel and indexed
        /// in the catalog's <c>/AF</c> array and <c>/Names /EmbeddedFiles</c> name tree. Empty by default,
        /// in which case nothing is embedded.
        /// </summary>
        /// <remarks>
        /// Embedding arbitrary files is what distinguishes PDF/A-3 from PDF/A-1 and PDF/A-2: generation
        /// throws when a file is attached together with <see cref="PdfAConformance"/> set to a PDF/A-1 or
        /// PDF/A-2 level (use one of the <c>PdfA3*</c> levels instead). With no PDF/A level requested,
        /// attachments are ordinary PDF attachments.
        /// Attachments are a whole-document property, like <see cref="PdfAConformance"/>: when several
        /// <c>AddPdfPages</c>/<c>AddPages</c> calls build one document, every call must specify the same
        /// set (the files are embedded once).
        /// </remarks>
        public ICollection<PdfAttachment> Attachments { get; } = [];

        /// <summary>
        /// When set, the generated PDF becomes a Factur-X / ZUGFeRD hybrid e-invoice: the supplied invoice XML is
        /// embedded and the document is marked as a Factur-X invoice in its XMP metadata. See
        /// <see cref="FacturXOptions"/> for what PeachPDF does and does not do, and its requirements (a PDF/A-3
        /// level in <see cref="PdfAConformance"/>). Defaults to <c>null</c> - not an e-invoice.
        /// </summary>
        /// <remarks>
        /// Like <see cref="Attachments"/> and <see cref="PdfAConformance"/> this is a whole-document
        /// property: every <c>AddPdfPages</c>/<c>AddPages</c> call on one document must specify the same
        /// invoice. It can be combined with <see cref="Attachments"/> for supporting documents; the invoice XML is
        /// always the first attachment.
        /// </remarks>
        public FacturXOptions? FacturX { get; set; }

        /// <summary>
        /// When set to <c>true</c> (the default), a raster image whose decoded pixel size is larger than
        /// its on-page display size is resized down before being embedded in the PDF, shrinking output
        /// file size with no visible quality loss. Set to <c>false</c> to always embed images at their
        /// full decoded resolution, as PeachPDF did before this option existed.
        /// </summary>
        public bool DownscaleImages { get; set; } = true;

        /// <summary>
        /// The JPEG quality (0-100) used when <see cref="DownscaleImages"/> actually resizes an image
        /// that has no real alpha channel (and so would be JPEG-encoded anyway). Has no effect on
        /// full-resolution JPEG embeds, and never applies to images with real transparency - those stay
        /// on the lossless embed path regardless of downscaling, just resized. Defaults to <c>70</c>.
        /// </summary>
        public int DownscaleQuality { get; set; } = 70;

        /// <summary>
        /// When <see cref="DownscaleImages"/> resizes an image, the resize target is the image's on-page
        /// display size multiplied by this value, clamped to never exceed the image's natural decoded
        /// size (downscaling never upscales). For example, an image displayed at 60x40 with a multiplier
        /// of <c>2.0</c> resizes to 120x80 - useful headroom for zooming or printing. Defaults to
        /// <c>1.0</c> (resize to exactly the display size).
        /// </summary>
        public double MaximumDownscaleMultiplier { get; set; } = 1.0;

        /// <summary>
        /// How an opaque PNG/BMP/GIF source is embedded - see <see cref="PeachPDF.ImageCompression"/> for
        /// what each level does. Defaults to <see cref="PeachPDF.ImageCompression.Auto"/>.
        /// </summary>
        public ImageCompression ImageCompression { get; set; } = ImageCompression.Auto;

        /// <summary>
        /// The resolution, in pixels per inch of <em>paper</em>, at which PeachPDF renders the effects a PDF cannot
        /// express as vector content (for example <c>filter: blur()</c>) into bitmaps before embedding them.
        /// Defaults to <c>300</c>, the print-quality convention: it stays sharp when a viewer is zoomed to several
        /// hundred percent or the file is printed. Valid values are 72 to 1200; anything else throws an
        /// <see cref="System.ArgumentOutOfRangeException"/> when generation starts.
        /// </summary>
        /// <remarks>
        /// The value is a physical resolution and is independent of <see cref="PixelsPerInch"/>: a bitmap is always
        /// placed at exactly the size of the content it replaces, so an inch of the page stays an inch, and only the
        /// number of pixels backing it changes. For example with <see cref="PixelsPerInch"/> of 96 and a value of
        /// 288, each CSS pixel is backed by 3 x 3 = 9 bitmap pixels. Higher values give sharper output and larger
        /// files; content that would exceed <see cref="MaxRasterPixels"/> is rendered at a lower resolution instead
        /// (its placed size never changes). Bitmaps are exempt from <see cref="DownscaleImages"/>.
        /// </remarks>
        public double RasterizationDpi { get; set; } = 300;

        /// <summary>
        /// The largest number of pixels a single rasterized region may have (see <see cref="RasterizationDpi"/>).
        /// A region that would exceed it is rendered at a lower resolution just large enough to fit. Defaults to
        /// 64 million pixels (about 256 MB of working memory for one region).
        /// </summary>
        public long MaxRasterPixels { get; set; } = 64_000_000;

        /// <summary>
        /// Whether a bitmap PeachPDF rasterizes itself (see <see cref="RasterizationDpi"/>) is anti-aliased.
        /// Defaults to <c>true</c>. This is a single, graphics-wide switch: it governs every pixel PeachPDF's
        /// own raster backend writes for a document — shape fills and strokes, images, and any glyph fill
        /// drawn while <see cref="TextHinting"/> routes text through the raster path — not text alone. Set to
        /// <c>false</c> to threshold every pixel to fully transparent or fully opaque instead of the usual
        /// smoothed, fractional-coverage edge.
        /// </summary>
        /// <remarks>
        /// It affects only bitmaps PeachPDF renders itself: a CSS <c>filter:</c>-triggered region, a region
        /// rendered opaque under <see cref="TransparencyPolicy.Flatten"/>, and glyph fills drawn while
        /// <see cref="TextHinting"/> is not <see cref="PeachDrawing.Core.TextHinting.None"/>. It has no effect on the
        /// PDF's own vector text and path content stream, which is not a bitmap at all - a PDF viewer (or a
        /// rasterizer such as PDFium or MuPDF) anti-aliases that content on its own when displaying it,
        /// independent of this setting. A document with no rasterized regions and no raster-hinted text is
        /// byte-for-byte the same regardless of this value.
        /// </remarks>
        public bool RasterAntiAliasing { get; set; } = true;

        /// <summary>
        /// Whether the text PeachPDF draws into a bitmap (see <see cref="RasterizationDpi"/>) is fitted to the pixel grid by the font's own
        /// hinting. Defaults to <see cref="PeachDrawing.Core.TextHinting.None"/>, so output does not change unless it is asked for.
        /// </summary>
        /// <remarks>
        /// It helps text set small at a low <see cref="RasterizationDpi"/>, where pixels are big enough to see. It never affects the PDF's own
        /// text, which is the embedded font. It is used for a piece of text only when that text is drawn without rotation, skew or
        /// perspective (hinting is meaningless under them), and only for fonts with TrueType instructions or CFF outlines, and at sizes where
        /// the font's own <c>gasp</c> table (if it has one) asks for grid-fitting; anything else is drawn unhinted.
        /// Layout is never affected: measurements and line breaks use the unhinted metrics, so turning hinting on cannot move a line break.
        /// </remarks>
        public TextHinting TextHinting { get; set; } = TextHinting.None;

        /// <summary>
        /// Whether hinted text that PeachPDF draws into a bitmap is also made a little heavier at its stems, when its font has CFF outlines.
        /// Defaults to <see langword="false"/>. It has an effect only where <see cref="TextHinting"/> is not <see cref="PeachDrawing.Core.TextHinting.None"/>.
        /// </summary>
        /// <remarks>
        /// Thin stems of small text tend to look lighter than the designer intended once they are anti-aliased; this is the compensation of
        /// Adobe's CFF engine for that, which FreeType calls stem darkening and also leaves off by default. It thickens the thinnest stems the most, and does
        /// nothing for stems more than about two and a third pixels wide. It applies to fonts with CFF outlines only (a TrueType font is
        /// unchanged), and never to the PDF's own vector text.
        /// </remarks>
        public bool TextStemDarkening { get; set; }

        /// <summary>
        /// Whether CSS <c>brightness()</c>, <c>contrast()</c> and <c>invert()</c> (and an SVG <c>feColorMatrix</c>/<c>feComponentTransfer</c>
        /// that acts on each channel alone) are written as blend-mode layers every PDF reader composites itself, instead of as a PDF transfer
        /// function. Defaults to <see langword="false"/>.
        /// </summary>
        /// <remarks>
        /// The default is a transfer function (an ExtGState <c>/TR</c>), which is exact for any content but which some readers ignore:
        /// MuPDF, and so the viewers and libraries built on it, draw the element unfiltered. With this on the element is filtered in
        /// every reader, but the result is exact only where the content is opaque. Where it is partly transparent (an <c>rgba()</c> colour,
        /// an antialiased edge) the colour is slightly off, because a blend mode over a partly transparent backdrop lets some of the
        /// layer's own colour through. The output is still vector, and needs a reader that supports PDF transparency (so it is rejected
        /// under PDF/A-1 and PDF/X-1a/X-3, like the default is).
        /// </remarks>
        public bool PortableColorFilters { get; set; }

        /// <summary>
        /// What happens when a document that targets PDF/A-1 or PDF/X-1a/X-3 (all of which forbid transparency) uses something that needs it.
        /// <see cref="TransparencyPolicy.Reject"/> (the default) fails generation with an error naming the construct;
        /// <see cref="TransparencyPolicy.Flatten"/> renders the affected region into an opaque bitmap at <see cref="RasterizationDpi"/> instead
        /// (embedded as DeviceCMYK under PDF/X-1a). Has no effect at any other conformance level, which permit transparency.
        /// </summary>
        public TransparencyPolicy TransparencyPolicy { get; set; } = TransparencyPolicy.Reject;

        /// <summary>
        /// The PDF/X (ISO 15930) print-production conformance level to target. Defaults to
        /// <see cref="PeachPDF.PdfXConformance.None"/> - no PDF/X-specific work is done. See
        /// <see cref="PeachPDF.PdfXConformance"/> for what each level requires, including the mandatory
        /// <see cref="ColorOptions.OutputIntentProfile"/> and X1a's CMYK-only content restriction.
        /// Mutually exclusive with <see cref="PdfAConformance"/> (archival and print-production are
        /// different documents) - generation throws if both are set to a non-<c>None</c> value on the
        /// same call.
        /// </summary>
        public PdfXConformance PdfXConformance { get; set; } = PdfXConformance.None;

        /// <summary>
        /// The PDF/UA (ISO 14289) accessibility conformance level to target. Defaults to <see cref="PeachPDF.PdfUAConformance.None"/>: no PDF/UA
        /// claim is made. Any other level turns on <see cref="EnableTaggedPdf"/>, gives every figure alternative text, identifies the file as PDF/UA in
        /// its XMP metadata, and needs a document title, a language and a creation date; generation throws when one is missing. It can be combined
        /// with <see cref="PdfAConformance"/> (UA-1 with PDF/A-1a, 2a or 3a, UA-2 with PDF/A-4) but not with <see cref="PdfXConformance"/>. See
        /// <see cref="PeachPDF.PdfUAConformance"/>.
        /// </summary>
        public PdfUAConformance PdfUAConformance { get; set; } = PdfUAConformance.None;

        /// <summary>
        /// Password protection and permissions for the generated PDF (AES-256, standard security handler revision 6).
        /// <see langword="null"/> (the default) leaves the document unencrypted. See <see cref="PdfEncryptionOptions"/>.
        /// A whole-document property: every <c>AddPdfPages</c>/<c>AddPages</c> call on one document must ask for the same
        /// protection. Cannot be combined with <see cref="PdfAConformance"/> or <see cref="PdfXConformance"/>, both of which
        /// forbid encryption - generation throws if it is.
        /// </summary>
        public PdfEncryptionOptions? Encryption { get; set; }

        /// <summary>
        /// Signs the generated PDF with a certificate, and optionally timestamps it. <see langword="null"/> (the default) leaves it
        /// unsigned. A whole-document property, like <see cref="Encryption"/>. A document with a
        /// <see cref="PdfSigningOptions.TimestampAuthority"/> must be written with <see cref="PeachPdfDocument.SaveAsync"/>. See
        /// <see cref="PdfSigningOptions"/>.
        /// </summary>
        public PdfSigningOptions? Signing { get; set; }

        /// <summary>
        /// Print color-management options - ICC output intent, black generation, and real ICC
        /// device-to-device color conversion (<see cref="ColorOptions.ConversionMode"/> - see
        /// <see cref="PeachPDF.ColorOptions"/>'s remarks). <see langword="null"/> (the default) behaves as
        /// <see cref="ColorOptions.OutputIntentProfile"/> being unset - fine unless
        /// <see cref="PdfXConformance"/> requires one, in which case generation throws.
        /// </summary>
        public ColorOptions? ColorOptions { get; set; }

        /// <summary>
        /// Set all 4 margins to the given value.
        /// </summary>
        /// <param name="value"></param>
        public void SetMargins(int value)
        {
            if (value > -1)
                _marginBottom = _marginLeft = _marginTop = _marginRight = value;
        }
    }
}