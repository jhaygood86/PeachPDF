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

using PeachDrawing.Text.Shaping;
using PeachDrawing.Text.Unicode;
using MimeKit;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;

namespace PeachBrackets.Svg
{
    /// <summary>
    /// Builds an <see cref="SvgDocument"/> scene graph from any <see cref="ISvgSourceNode"/> tree, in
    /// two passes: pass 1 (<see cref="CollectDefinitions"/>) walks the whole tree once to register
    /// every id-bearing element and fully resolve gradients (self-contained via their own
    /// <c>&lt;stop&gt;</c> children), since SVG allows forward references (a <c>&lt;use&gt;</c> or
    /// <c>clip-path</c> can reference an id defined later in document order). Pass 2 builds the
    /// renderable tree, resolving <c>fill:url(#..)</c>/<c>clip-path:url(#..)</c>/<c>&lt;use&gt;</c>
    /// references against the now-complete registry.
    /// </summary>
    internal sealed class SvgTreeBuilder
    {
        /// <summary>Guards against a pathological/malicious &lt;use&gt; reference cycle.</summary>
        private const int MaxUseDepth = 8;

        private readonly RenderContext _renderContext;
        private readonly PaintColor _contextColor;
        private readonly IReadOnlyDictionary<string, SvgImageResource>? _prefetchedImages;
        private readonly Dictionary<string, ISvgSourceNode> _nodesById = [with(StringComparer.Ordinal)];
        private readonly List<FeImage> _feImageReferences = [];
        private readonly SvgDocument _document = new();

        /// <summary>The document's <c>&lt;color-profile&gt;</c> elements by lowercased name, what <c>icc-color()</c> resolves against (null until one is found).</summary>
        private Dictionary<string, SvgIccColor>? _iccProfiles;
        private int _useDepth;

        /// <summary>
        /// A gradient/marker/pattern/mask/clipPath found by <see cref="CollectDefinitions"/>, with the chain of
        /// elements between the root and it (root excluded). Its content inherits from that chain, not from
        /// whatever references it, but the chain's computed values can't be known until the root font, the
        /// viewport and the id registry exist - so the build is deferred to <see cref="BuildDeferredDefinitions"/>
        /// and the chain is replayed then (see <see cref="ResolveAncestorContext"/>).
        /// </summary>
        private readonly record struct DeferredDefinition(ISvgSourceNode Node, string Id, ISvgSourceNode[] Ancestors);

        private readonly List<DeferredDefinition> _deferredDefinitions = [];
        private readonly Dictionary<string, ISvgSourceNode[]> _clipPathAncestors = [with(StringComparer.Ordinal)];
        private readonly List<ISvgSourceNode> _ancestorStack = [];
        private readonly HashSet<string> _resolvingClipPaths = [with(StringComparer.Ordinal)];

        /// <summary>The root's own resolved inherited paint, the seed every definition's ancestor chain folds from.</summary>
        private InheritedPaint _rootPaint = InheritedPaint.Initial;
        private double? _rootViewportWidth;
        private double? _rootViewportHeight;

        /// <summary>
        /// True while <see cref="ApplyCommon"/> is run only to obtain the inherited values it returns (the root,
        /// a definition's ancestors, the definition element itself), discarding the throwaway element. It stops
        /// <c>clip-path</c> resolution there: that would build a clipPath - which itself replays an ancestor chain
        /// through here - before the context it needs exists, and could recurse.
        /// </summary>
        private bool _contextOnly;

        /// <summary>
        /// The <c>rem</c> basis of this document, captured once in <see cref="BuildDocument"/>: the embedding document's root size for an inline svg
        /// (<see cref="_htmlRootFontSize"/>), else the root <c>&lt;svg&gt;</c>'s used <c>font-size</c>. Defaults to the UA initial font size until then.
        /// </summary>
        private double _rootFontSize = Html.Utils.DefaultFontResolver.FontSize;

        /// <summary>The embedding document's root font size in user units, when the SVG is inline in one: what <c>rem</c> is wherever it is
        /// written. Null for a standalone SVG, whose own root is the basis.</summary>
        private double? _htmlRootFontSize;

        /// <summary>The root <c>&lt;svg&gt;</c> node of the document being built, which says what the embedding document's root font measures.</summary>
        private ISvgSourceNode? _rootNode;

        /// <summary>The root element's resolved font context, and the length basis built on it (what the
        /// root-element units <c>rem</c>/<c>rex</c>/<c>rch</c>/... resolve against). Null until
        /// <see cref="BuildDocument"/> has computed it, and while it is being computed - so the root's own
        /// font resolution takes each unit's fallback instead of recursing into itself.</summary>
        private FontContext? _rootFont;
        private LengthBasis? _rootBasis;

        /// <summary>The basis of the element currently being built: the font its geometry attributes'
        /// <c>em</c>/<c>ex</c>/<c>ch</c>/... resolve against. Set (and restored) by <see cref="BuildElement"/>,
        /// so every length parsed while building an element sees that element's own font.</summary>
        private LengthBasis? _lengthBasis;


        /// <summary>
        /// The document's own viewport dimensions (from <c>viewBox</c>, falling back to
        /// <c>width</c>/<c>height</c>), used as the reference length for resolving percentage-valued
        /// geometry attributes on its children (e.g. a <c>&lt;circle r="10%"&gt;</c>). Null when
        /// neither is present, in which case percentages on children are left unresolved - same as
        /// today's behavior for the root's own <c>width</c>/<c>height</c>, whose fallback to the
        /// actual rendered viewport already happens in <see cref="SvgRenderer"/>.
        /// </summary>
        private double? _viewportWidth;
        private double? _viewportHeight;

        /// <summary>Reference length for percentage lengths that aren't specifically x- or y-axis (e.g. <c>stroke-width</c>, a circle's <c>r</c>), per the SVG spec's diagonal formula.</summary>
        private double? ViewportDiagonal =>
            _viewportWidth is { } w && _viewportHeight is { } h ? Math.Sqrt((w * w + h * h) / 2.0) : null;

        private SvgTreeBuilder(RenderContext renderContext, PaintColor contextColor, IReadOnlyDictionary<string, SvgImageResource>? prefetchedImages)
        {
            _renderContext = renderContext;
            _contextColor = contextColor;
            _prefetchedImages = prefetchedImages;
        }

        /// <summary>The document's <c>@font-palette-values</c> registry, consulted for <c>font-palette</c> on SVG text (null: none declared).</summary>
        private IReadOnlyDictionary<(string Name, string Family), RegisteredFontPalette>? _fontPaletteValues;

        /// <summary>The document's <c>@font-feature-values</c> registry, consulted for <c>font-variant-alternates</c> on SVG text (null: none declared).</summary>
        private IReadOnlyDictionary<(string Family, FontFeatureValueBlockKind Kind, string Name), RegisteredFontFeatureValues>? _fontFeatureValues;

        /// <summary>Guards against a pathological/malicious nesting of <c>&lt;image&gt;</c>-referenced SVG documents.</summary>
        private const int MaxImageNestingDepth = 8;

        /// <summary>
        /// A network/file <c>&lt;image&gt;</c> resource fetched by <see cref="PrefetchImageResourcesAsync"/>
        /// before the synchronous build runs: the raw response bytes plus whether they should be
        /// interpreted as an SVG document (detected from the href's <c>.svg</c> extension or a
        /// <c>Content-Type: image/svg+xml</c> response header) rather than a raster image.
        /// <paramref name="NestedImages"/> carries the recursively-prefetched resources for an SVG
        /// payload's own <c>&lt;image&gt;</c> hrefs (keyed by that nested document's raw hrefs, resolved
        /// against its own base) - null for a raster resource or an SVG with no fetchable nested images
        /// (issue #251).
        /// </summary>
        internal readonly record struct SvgImageResource(byte[] Bytes, bool IsSvg, IReadOnlyDictionary<string, SvgImageResource>? NestedImages = null, bool CrossOrigin = false);

        /// <summary>
        /// The inheritable SVG presentation properties (fill/stroke/stroke-width/stroke-miterlimit/
        /// fill-rule/fill-opacity/stroke-opacity), threaded down through the recursive build so an
        /// element that doesn't specify one of these itself inherits its nearest ancestor's resolved
        /// value, per normal SVG/CSS inheritance - including through &lt;use&gt;, whose own
        /// attributes become the inherited context for building the (otherwise unstyled) referenced
        /// content. Note <c>opacity</c> itself is deliberately excluded - it is not an inherited
        /// property; it composites down the subtree instead (see <see cref="SvgRenderer"/>).
        /// </summary>
        private readonly record struct InheritedPaint(
            SvgPaint Fill,
            SvgPaint Stroke,
            double StrokeWidth,
            double StrokeMiterLimit,
            FillMode FillRule,
            double FillOpacity,
            double StrokeOpacity,
            LineCap StrokeLineCap,
            LineJoin StrokeLineJoin,
            double[] StrokeDashArray,
            double StrokeDashOffset,
            string? MarkerStartRef,
            string? MarkerMidRef,
            string? MarkerEndRef,
            string Direction,
            WritingMode WritingMode,
            TextOrientation TextOrientation,
            SvgPaint ContextFill,
            SvgPaint ContextStroke,
            bool Visible,
            PeachBrackets.Css.ShapeRenderingMode ShapeRendering,
            ImageRenderingMode ImageRendering = ImageRenderingMode.Auto)
        {
            public static readonly InheritedPaint Initial = new(
                Fill: SvgPaint.Solid(PaintColor.Black),
                Stroke: SvgPaint.None,
                StrokeWidth: 1,
                StrokeMiterLimit: 4,
                FillRule: FillMode.Nonzero,
                FillOpacity: 1,
                StrokeOpacity: 1,
                StrokeLineCap: LineCap.Butt,
                StrokeLineJoin: LineJoin.Miter,
                StrokeDashArray: [],
                StrokeDashOffset: 0,
                MarkerStartRef: null,
                MarkerMidRef: null,
                MarkerEndRef: null,
                Direction: "ltr",
                WritingMode: WritingMode.HorizontalTb,
                TextOrientation: TextOrientation.Mixed,
                ContextFill: SvgPaint.None,
                ContextStroke: SvgPaint.None,
                Visible: true,
                ShapeRendering: PeachBrackets.Css.ShapeRenderingMode.Auto);
        }

        /// <summary>
        /// The inherited font properties (font-family/font-size/font-weight/font-style), threaded down
        /// through the recursive build alongside <see cref="InheritedPaint"/> so a <c>&lt;text&gt;</c>
        /// inherits them from ANY ancestor (<c>&lt;g&gt;</c>/<c>&lt;svg&gt;</c>/<c>&lt;a&gt;</c>/<c>&lt;use&gt;</c>),
        /// per normal SVG/CSS inheritance - not just from its own <c>&lt;text&gt;</c>/<c>&lt;tspan&gt;</c>
        /// text-run ancestors. Deliberately kept separate from <see cref="InheritedPaint"/> and carried
        /// as cheap resolved values (no <see cref="Font"/>): only <c>&lt;text&gt;</c>/<c>&lt;tspan&gt;</c>/
        /// <c>&lt;tref&gt;</c> resolve an actual font from it, so non-text elements only propagate the
        /// context, never realize a font. Relative <c>font-size</c> (<c>em</c>/<c>ex</c>/<c>%</c>) resolves
        /// against <see cref="Size"/> (the parent's used size); <c>rem</c> against the root's (see
        /// <see cref="_rootFontSize"/>). <c>SizeDeclared</c> records whether any element on the way down
        /// actually declared a <c>font-size</c> (an inline svg's seed counts as declared: it is the size it inherits): text always has a size (the UA default), but a geometry
        /// <c>em</c> in a standalone SVG that never mentions one keeps meaning the CSS initial 16px.
        /// </summary>
        private readonly record struct FontContext(
            string Family, double Size, bool Bold, bool Italic, double Stretch,
            double LetterSpacing, double WordSpacing, TextTransform TextTransform,
            LigatureSet Ligatures, CapsMode CapsRequested,
            NumeralSet Numeric, EastAsianSet EastAsian,
            IReadOnlyList<(string Tag, int Value)> FeatureSettings, bool Kerning, string? Language = null,
            SubSuperMode PositionRequested = SubSuperMode.None,
            bool SizeDeclared = false,
            string? FontPalette = null,
            string? FontVariantAlternates = null,
            EmojiMode Emoji = EmojiMode.Normal,
            string VariationSettings = "normal",
            bool OpticalSizingNone = false,
            double Weight = 400,
            double? ObliqueSkewSinus = null,
            string? UnderlineOffset = null,
            string UnderlinePosition = "auto",
            string SkipInk = "auto",
            string? TextShadow = null,
            string? PaintOrder = null,
            int PreservedTabSpaces = 0,
            int TabSize = 8,
            string DominantBaseline = "auto",
            double BaselineShift = 0,
            string? SizeAdjust = null,
            bool NoSyntheticBold = false,
            bool NoSyntheticItalic = false,
            double TextStrokeWidth = 0,
            string? TextStrokeColor = null,
            bool OptimizeSpeed = false,
            bool KerningAuto = true,
            string? LanguageSystemTag = null,
            bool LigaturesNormal = true,
            string WhiteSpace = "normal",
            string Hyphens = "manual",
            double LineHeightNumber = double.NaN,
            double LineHeightLength = double.NaN,
            string? TextIndent = null,
            string? TextAlign = null,
            string TextAnchor = "start")
        {
            public static readonly FontContext Default = new(
                Html.Utils.DefaultFontResolver.DefaultFont, Html.Utils.DefaultFontResolver.FontSize, false, false,
                Html.Utils.FontStretchResolver.Normal, 0, 0, TextTransform.None,
                LigatureSet.Default, CapsMode.None, NumeralSet.None, EastAsianSet.None,
                [], true);
        }

        /// <param name="root">The root node to build from.</param>
        /// <param name="renderContext">The graphics adapter, used to resolve paint colors.</param>
        /// <param name="contextColor">
        /// The resolved <c>currentColor</c> value - the CSS <c>color</c> property of the inline
        /// <c>&lt;svg&gt;</c>'s HTML ancestor for inline SVG, or omitted (defaulting to black) for
        /// standalone/<c>&lt;img&gt;</c> SVG, which has no CSS context to inherit from.
        /// </param>
        /// <param name="prefetchedImages">
        /// Network/file <c>&lt;image&gt;</c> resources already fetched by
        /// <see cref="PrefetchImageResourcesAsync"/> (keyed by their raw <c>href</c>), since the build
        /// itself is synchronous and cannot await the async resource pipeline. Null when there are no
        /// non-<c>data:</c> image references (or the caller didn't prefetch), in which case only
        /// <c>data:</c> URI hrefs resolve - the historical behavior.
        /// </param>
        /// <param name="contextFill">
        /// What <c>context-fill</c> stands for outside a <c>use</c> or a marker: the fill of the thing the document is drawn for (the text, for a
        /// glyph document). Omitted, there is no context element and the keyword paints nothing (SVG 2, painting).
        /// </param>
        /// <param name="contextStroke">What <c>context-stroke</c> stands for there; see <paramref name="contextFill"/>.</param>
        /// <param name="fontPaletteValues">The document's <c>@font-palette-values</c> registry (<c>font-palette</c> on SVG text); null when it declares none.</param>
        /// <param name="fontFeatureValues">The document's <c>@font-feature-values</c> registry (<c>font-variant-alternates</c> on SVG text); null when it declares none.</param>
        public static SvgDocument Build(ISvgSourceNode root, RenderContext renderContext, PaintColor? contextColor = null, IReadOnlyDictionary<string, SvgImageResource>? prefetchedImages = null,
            SvgPaint? contextFill = null, SvgPaint? contextStroke = null,
            IReadOnlyDictionary<(string Name, string Family), RegisteredFontPalette>? fontPaletteValues = null,
            IReadOnlyDictionary<(string Family, FontFeatureValueBlockKind Kind, string Name), RegisteredFontFeatureValues>? fontFeatureValues = null)
        {
            var builder = new SvgTreeBuilder(renderContext, contextColor ?? PaintColor.Black, prefetchedImages)
            {
                _fontPaletteValues = fontPaletteValues,
                _fontFeatureValues = fontFeatureValues,
                _seed = InheritedPaint.Initial with { ContextFill = contextFill ?? SvgPaint.None, ContextStroke = contextStroke ?? SvgPaint.None },
            };
            return builder.BuildDocument(root);
        }

        /// <summary>The paint the root starts from: the initial values, and the context paint the caller gave the build.</summary>
        private InheritedPaint _seed = InheritedPaint.Initial;

        /// <summary>
        /// Fetches every non-<c>data:</c> <c>&lt;image&gt;</c> href in <paramref name="root"/>'s tree
        /// through the same async resource pipeline HTML <c>&lt;img&gt;</c> uses
        /// (<see cref="RenderContext.GetResourceStream"/> over network/<c>file:</c>/archive schemes), so the
        /// synchronous <see cref="Build"/> can resolve them from the returned map. Runs in the caller's
        /// already-async context (measure/load), before the sync build. <c>data:</c> hrefs are skipped
        /// here - they decode in-memory inside <see cref="BuildImage"/> with no I/O.
        /// </summary>
        /// <param name="root">The SVG source tree to scan for <c>&lt;image&gt;</c> references.</param>
        /// <param name="container">The container whose adapter/document base resolve and fetch each href.</param>
        /// <param name="baseUriOverride">
        /// A base URI that takes precedence over the document's own base when resolving relative hrefs -
        /// the fetched SVG's own URL for a standalone <c>&lt;img src="x.svg"&gt;</c> (so its
        /// <c>&lt;image&gt;</c>s resolve against the SVG's location), null for inline SVG (resolve
        /// against the host document base).
        /// </param>
        /// <returns>A map of raw href → fetched resource, or null when nothing was fetched.</returns>
        public static ValueTask<IReadOnlyDictionary<string, SvgImageResource>?> PrefetchImageResourcesAsync(
            ISvgSourceNode root, HtmlContainerInt container, Uri? baseUriOverride = null) =>
            PrefetchTreeAsync(root, container, baseUriOverride, depth: 0);

        /// <summary>
        /// Recursive worker for <see cref="PrefetchImageResourcesAsync"/>: fetches every non-<c>data:</c>
        /// <c>&lt;image&gt;</c> href in <paramref name="root"/>'s tree and, for a fetched (or <c>data:</c>)
        /// <c>image/svg+xml</c> payload, recurses into it so the nested document's own <c>&lt;image&gt;</c>
        /// hrefs are prefetched too (issue #251) - keyed into a per-payload child map so relative hrefs in
        /// different nested documents can't collide across their differing bases. Depth-guarded.
        /// </summary>
        private static async ValueTask<IReadOnlyDictionary<string, SvgImageResource>?> PrefetchTreeAsync(
            ISvgSourceNode root, HtmlContainerInt container, Uri? baseUriOverride, int depth)
        {
            if (depth > MaxImageNestingDepth)
                return null;

            var hrefs = new HashSet<string>(StringComparer.Ordinal);
            CollectImageHrefs(root, hrefs);

            Dictionary<string, SvgImageResource>? resources = null;

            foreach (var href in hrefs)
            {
                if (await PrefetchImageAsync(href, container, baseUriOverride, depth) is { } resource)
                    (resources ??= [with(StringComparer.Ordinal)])[href] = resource;
            }

            return resources;
        }

        /// <summary>
        /// Fetches (or decodes) one <c>&lt;image&gt;</c> href into an <see cref="SvgImageResource"/>, or
        /// returns null when nothing needs prefetching (a <c>data:</c> raster, an unresolvable/failed
        /// fetch, or a <c>data:</c> SVG with no fetchable nested images). For an SVG payload, its own
        /// nested <c>&lt;image&gt;</c> hrefs are recursively prefetched into the resource's child map.
        /// </summary>
        private static async ValueTask<SvgImageResource?> PrefetchImageAsync(
            string href, HtmlContainerInt container, Uri? baseUriOverride, int depth)
        {
            // A data: payload decodes in-memory in BuildImage - it needs a prefetch entry only when it is
            // an image/svg+xml document whose OWN nested <image>s must be fetched (issue #251).
            if (DataUriUtils.TryDecodeDataUri(href, out var mimeType, out var dataBytes))
            {
                if (!mimeType.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase))
                    return null;

                // data: has no location, so nested relative hrefs resolve against the current base.
                var nested = await PrefetchNestedSvgAsync(dataBytes, container, baseUriOverride, depth);
                return nested is null ? null : new SvgImageResource(dataBytes, IsSvg: true, nested);
            }

            var uri = CommonUtils.ResolveAgainstDocumentBase(container, href, baseUriOverride);
            if (uri is not { IsAbsoluteUri: true })
                return null;

            // A picture of an element may not show what the page may not read: an image of another origin is kept, and left out when such a picture is painted.
            var crossOrigin = container.IsCrossOriginAddress(uri);

            try
            {
                var response = await AsyncGuard.Require(container.RenderContext.GetResourceStream(uri), container.SynchronousOnly, "load the SVG image", uri.AbsoluteUri);
                if (!container.ResourceAllowed(uri, response) || response?.ResourceStream is not { } stream)
                    return null;

                if (response.FinalAddress is { } finalAddress && container.IsCrossOriginAddress(finalAddress))
                    crossOrigin = true;

                byte[] bytes;
                await using (stream)
                {
                    using var buffer = new MemoryStream();
                    await stream.CopyToAsync(buffer);
                    bytes = buffer.ToArray();
                }

                // Detect SVG the same way ImageLoadHandler does: the href's .svg extension or a
                // Content-Type: image/svg+xml response header.
                var srcHintsSvg = href.Split('?', '#')[0].EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
                var contentTypeHintsSvg = response.ResponseHeaders?.TryGetValue("Content-Type", out var contentTypeValues) == true
                    && contentTypeValues.Select(ContentType.Parse).Any(ct => ct.IsMimeType("image", "svg+xml"));
                var isSvg = srcHintsSvg || contentTypeHintsSvg;

                // A fetched SVG's own nested <image>s resolve relative to the SVG's own URL.
                var nested = isSvg ? await PrefetchNestedSvgAsync(bytes, container, uri, depth) : null;
                return new SvgImageResource(bytes, isSvg, nested, crossOrigin);
            }
            catch (Exception ex) when (ex is not SynchronousOnlyViolationException)
            {
                // A transport failure (DNS/connection/TLS/timeout thrown by a user-supplied network
                // loader) or a malformed Content-Type header must not abort the whole render: this
                // <image> is skipped and left blank (the same outcome as a missing resource), while
                // the rest of the SVG - and any other prefetched images - still render. This is a
                // deliberate swallow; HtmlContainerInt.RenderError builds the exception that aborts the
                // render, and PeachPDF has no non-fatal diagnostic channel to use instead.
                return null;
            }
        }

        /// <summary>
        /// If <paramref name="bytes"/> is an SVG document that itself contains an <c>&lt;image&gt;</c>,
        /// parses it and recursively prefetches its nested <c>&lt;image&gt;</c> hrefs against
        /// <paramref name="baseUriOverride"/>; returns the child map (or null when there is nothing to
        /// fetch or the payload is malformed). The cheap <c>&lt;image</c> text scan keeps the common
        /// image-less SVG payload from paying a parse.
        /// </summary>
        private static async ValueTask<IReadOnlyDictionary<string, SvgImageResource>?> PrefetchNestedSvgAsync(
            byte[] bytes, HtmlContainerInt container, Uri? baseUriOverride, int depth)
        {
            if (depth + 1 > MaxImageNestingDepth)
                return null;

            // Cheap gate: skip parsing a payload with no <image> element. Match both the unprefixed
            // "<image" and a namespace-prefixed "<svg:image" (whose local name is still "image", which
            // CollectImageHrefs matches on) - the ":image" substring covers the latter without a parse.
            var text = Encoding.UTF8.GetString(bytes);
            if (text.IndexOf("<image", StringComparison.OrdinalIgnoreCase) < 0
                && text.IndexOf(":image", StringComparison.OrdinalIgnoreCase) < 0
                && text.IndexOf("feImage", StringComparison.OrdinalIgnoreCase) < 0)
                return null;

            if (!TryParseSvgRoot(text, out var nestedRoot))
                return null;

            // Walking <image> hrefs only needs Name/GetAttribute, so a bare source node suffices.
            return await PrefetchTreeAsync(new XElementSvgSourceNode(nestedRoot), container, baseUriOverride, depth + 1);
        }

        /// <summary>Parses raw SVG XML text into its root element, or returns false for malformed XML.</summary>
        private static bool TryParseSvgRoot(string text, out System.Xml.Linq.XElement root)
        {
            root = null!;
            try
            {
                // A document reached from another (an <image> with a data: URI) is as untrusted as the first: no DTD, so no entity expansion.
                var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null };
                using var reader = System.Xml.XmlReader.Create(new System.IO.StringReader(text), settings);
                var xdoc = System.Xml.Linq.XDocument.Load(reader);
                if (xdoc.Root is null)
                    return false;
                root = xdoc.Root;
                return true;
            }
            catch (System.Xml.XmlException)
            {
                return false;
            }
        }

        private static void CollectImageHrefs(ISvgSourceNode node, HashSet<string> hrefs)
        {
            foreach (var child in node.Children)
            {
                // HTML, not SVG: its <img> elements are loaded by the HTML pipeline during the foreignObject's own layout.
                if (child.Name == "foreignObject")
                    continue;

                if (child.Name == "color-profile"
                    && (child.GetAttribute("href") ?? child.GetAttribute("xlink:href")) is { Length: > 0 } profileHref)
                    hrefs.Add(profileHref);

                if (child.Name is "image" or "feImage")
                {
                    var href = child.GetAttribute("href") ?? child.GetAttribute("xlink:href");

                    // An feImage's "#id" names an element of this document, not something to fetch.
                    if (!string.IsNullOrEmpty(href) && !(child.Name == "feImage" && href[0] == '#'))
                        hrefs.Add(href);
                }

                CollectImageHrefs(child, hrefs);
            }
        }

        private SvgDocument BuildDocument(ISvgSourceNode root)
        {
            _document.ViewBox = SvgValueParsers.ParseViewBox(root.GetAttribute("viewBox"));
            _document.Width = SvgValueParsers.ParseLength(root.GetAttribute("width"));
            _document.Height = SvgValueParsers.ParseLength(root.GetAttribute("height"));
            _document.PreserveAspectRatio = SvgValueParsers.ParsePreserveAspectRatio(root.GetAttribute("preserveAspectRatio"));
            _document.PointerEvents = ResolveStyledAttr(root, "pointer-events")?.Trim() is { Length: > 0 } rootPointerEvents
                && Map.PointerEventsModes.TryGetValue(rootPointerEvents, out var declaredRootPointerEvents)
                    ? declaredRootPointerEvents
                    : null;

            _viewportWidth = _document.ViewBox?.Width ?? _document.Width;
            _viewportHeight = _document.ViewBox?.Height ?? _document.Height;

            // Before the definitions: a filter is built eagerly while they are collected, and its flood-color may name a profile.
            CollectColorProfiles(root);
            CollectDefinitions(root);

            // The root <svg>'s own font-* seeds inheritance for the whole tree. Language inheritance seeds from
            // the embedding context's own fallback (an inline <svg>'s surrounding HTML document's resolved lang,
            // if any) - root's own lang/xml:lang, resolved right below, still wins over this when present.
            // An inline <svg> inherits the font size of its HTML parent (so a size it never declares is that one),
            // and its rem is the HTML root's. For a standalone SVG neither exists: the root's own font-size is
            // the basis for rem, and the UA default stands when it sets none.
            var seed = FontContext.Default with { Language = root.DocumentLanguageFallback };
            if (root.InheritedFontSizePx is { } inheritedSize)
                seed = seed with { Size = inheritedSize, SizeDeclared = true };
            _htmlRootFontSize = root.RootFontSizePx;
            _rootNode = root;
            // Before the root's font is computed, not only after: the root's own font-size may be written in rem (svg { font-size: 2rem }).
            _rootFontSize = _htmlRootFontSize ?? Html.Utils.DefaultFontResolver.FontSize;

            var rootFont = ComputeFontContext(root, seed);
            _rootFontSize = _htmlRootFontSize ?? rootFont.Size;
            _rootFont = rootFont;
            _rootBasis = new LengthBasis(this, rootFont);

            // The root's own width/height were parsed before its font was known (the definitions above need the
            // viewport); only a font-relative unit can differ now, so re-resolve just those against the root font.
            if (root.GetAttribute("width") is { } rootWidth && rootWidth.AsSpan().ContainsAny("emxchlcp"))
                _document.Width = SvgValueParsers.ParseLength(rootWidth, null, _rootBasis);
            if (root.GetAttribute("height") is { } rootHeight && rootHeight.AsSpan().ContainsAny("emxchlcp"))
                _document.Height = SvgValueParsers.ParseLength(rootHeight, null, _rootBasis);
            // An inline <svg> sized only by CSS has no attribute or viewBox to give the viewport a percentage resolves against; its CSS size is it.
            _viewportWidth = _document.ViewBox?.Width ?? _document.Width ?? root.CssWidthPx;
            _viewportHeight = _document.ViewBox?.Height ?? _document.Height ?? root.CssHeightPx;
            _rootViewportWidth = _viewportWidth;
            _rootViewportHeight = _viewportHeight;

            // The root <svg>'s own inherited presentation properties (e.g. <svg fill="#fff">, a common
            // icon idiom) seed inheritance for the whole tree, like its font-* above. The root has no
            // SvgElement of its own, so they are resolved onto a throwaway group purely for the returned
            // inherited values; its non-inherited properties (opacity/transform/clip-path/...) are unused.
            // Resolved before the definitions below: they inherit from the root through their ancestors.
            _lengthBasis = _rootBasis;
            _contextOnly = true;
            var rootElement = new SvgGroupElement();
            var rootPaint = _rootPaint = ApplyCommon(rootElement, root, _seed with { ImageRendering = root.InheritedImageRendering ?? _seed.ImageRendering });
            _contextOnly = false;
            _lengthBasis = null;

            // Gradients/markers/patterns/masks/clipPaths are built only now, not while CollectDefinitions walks
            // the tree: their content inherits from the definition's own ancestors, which needs the root font
            // (rem), the root viewport and the complete id registry (a clip-path: url(#id) or fill: url(#id)
            // inside the content) - none of which exist during that walk. Every clipPath id is resolved here
            // unconditionally (not only when something in this subtree references it), so a document-wide
            // `<svg style="display: none">` used purely as a defs resource for an unrelated HTML element's own
            // clip-path: url(#id) (see SvgClipPathRegistry) still lands in SvgDocument.ClipPaths.
            BuildDeferredDefinitions();

            ResolveFeImageReferences(rootPaint, rootFont);

            foreach (var child in root.Children)
            {
                var element = BuildElement(child, rootPaint, rootFont);
                if (element is not null)
                    _document.Children.Add(element);
            }

            // The root <svg> is a box of the page, which the HTML painter draws, but its content is not: what it holds is seen through the root's own perspective
            // and shares its 3D space (CSS Transforms 2 section 11 lists svg), which the page's boxes know nothing of.
            if (rootElement.Perspective is not null || rootElement.PreserveThreeD)
            {
                var projection = new SvgGroupElement { Perspective = rootElement.Perspective, PerspectiveOrigin = rootElement.PerspectiveOrigin, PreserveThreeD = rootElement.PreserveThreeD };
                projection.Children.AddRange(_document.Children);
                _document.RootProjection = projection;
            }

            return _document;
        }

        /// <summary>
        /// Registers every <c>&lt;color-profile name href rendering-intent&gt;</c> (SVG 1.1 §11.2) that yields a usable
        /// Gray/RGB/CMYK profile. The href is a <c>data:</c> URI or a resource <see cref="PrefetchImageResourcesAsync"/> fetched.
        /// </summary>
        private void CollectColorProfiles(ISvgSourceNode node)
        {
            foreach (var child in node.Children)
            {
                if (child.Name == "foreignObject")
                    continue;

                if (child.Name == "color-profile"
                    && child.GetAttribute("name") is { Length: > 0 } name
                    && (child.GetAttribute("href") ?? child.GetAttribute("xlink:href")) is { Length: > 0 } href)
                {
                    byte[]? bytes = null;
                    if (DataUriUtils.TryDecodeDataUri(href, out _, out var dataBytes))
                        bytes = dataBytes;
                    else if (_prefetchedImages is not null && _prefetchedImages.TryGetValue(href, out var resource))
                        bytes = resource.Bytes;

                    if (bytes is not null && PeachImage.IccColorProfile.TryCreate(bytes, out var profile) && profile is not null)
                        (_iccProfiles ??= [with(StringComparer.Ordinal)])[name.Trim().ToLowerInvariant()] =
                            new SvgIccColor(profile, SvgIccColor.ParseRenderingIntent(child.GetAttribute("rendering-intent")));
                }

                CollectColorProfiles(child);
            }
        }

        /// <summary>Resolves an <c>icc-color()</c> in a color value to sRGB (or its sRGB fallback); see <see cref="SvgIccColor.Rewrite"/>.</summary>
        private string? ResolveIcc(string? value) => SvgIccColor.Rewrite(value, _iccProfiles);

        private void CollectDefinitions(ISvgSourceNode node)
        {
            foreach (var child in node.Children)
            {
                var id = child.GetAttribute("id");

                if (!string.IsNullOrEmpty(id))
                    _nodesById[id] = child;

                // Its children are HTML: nothing in there defines SVG gradients, clips, filters or the like.
                if (child.Name == "foreignObject")
                    continue;

                switch (child.Name)
                {
                    // Recorded with their ancestor chain and built later (BuildDeferredDefinitions): their
                    // content inherits from that chain, whose values aren't computable during this walk.
                    case "linearGradient" or "radialGradient" or "marker" or "pattern" or "mask" or "clipPath"
                        when !string.IsNullOrEmpty(id):
                        var ancestors = _ancestorStack.ToArray();
                        _deferredDefinitions.Add(new DeferredDefinition(child, id, ancestors));
                        if (child.Name == "clipPath")
                            _clipPathAncestors[id] = ancestors;
                        break;
                    // Filters are self-contained (a primitive's `in`/`in2`/child `in` only reference
                    // earlier results within the SAME filter, never forward or cross-filter), and
                    // nothing in one inherits from its ancestors, so eager building fits here - no
                    // deferral needed. A filter whose graph isn't fully natively representable is
                    // simply never added (BuildFilter returns null - see SvgFilter's remarks), so a
                    // referencing element's FilterRef resolves to nothing and it paints unfiltered.
                    case "filter" when !string.IsNullOrEmpty(id):
                        if (BuildFilter(child) is { } filter)
                            _document.Filters[id] = filter;
                        break;
                    // <style> elements are no longer collected here: SVG styling is matched through the
                    // full CSS engine (ISvgSourceNode.GetMatchedCssDeclarations) against the relevant
                    // CssData - the host document's for inline <svg> (which already contains every nested
                    // and document-level <style>), or the SVG's own for standalone (built by the loader).
                }

                _ancestorStack.Add(child);
                CollectDefinitions(child);
                _ancestorStack.RemoveAt(_ancestorStack.Count - 1);
            }
        }

        /// <summary>Builds every definition <see cref="CollectDefinitions"/> deferred, in document order, each against its own inherited context.</summary>
        private void BuildDeferredDefinitions()
        {
            foreach (var (node, id, ancestors) in _deferredDefinitions)
            {
                _definitionAncestors = ancestors;
                switch (node.Name)
                {
                    case "linearGradient":
                        _document.Gradients[id] = InDefinitionContext(node, ancestors, (_, _) => BuildLinearGradient(node));
                        break;
                    case "radialGradient":
                        _document.Gradients[id] = InDefinitionContext(node, ancestors, (_, _) => BuildRadialGradient(node));
                        break;
                    case "marker":
                        _document.Markers[id] = InDefinitionContext(node, ancestors, (paint, font) => BuildMarker(node, paint, font));
                        break;
                    case "pattern":
                        _document.Patterns[id] = InDefinitionContext(node, ancestors, (paint, font) => BuildPattern(node, paint, font));
                        break;
                    case "mask":
                        _document.Masks[id] = InDefinitionContext(node, ancestors, (paint, font) => BuildMask(node, paint, font));
                        break;
                    case "clipPath":
                        ResolveClipPath(id);
                        break;
                }
            }

            _definitionAncestors = [];

            // Every gradient exists now, so a linearRGB mask can copy the ones its content references.
            var clonedGradients = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var mask in _linearMasks)
                LinearizeMaskContent(mask.Children, clonedGradients);
            _linearMasks.Clear();
        }

        /// <summary>The ancestor chain (root excluded) of the definition <see cref="BuildDeferredDefinitions"/> is building, for properties inherited into it.</summary>
        private ISvgSourceNode[] _definitionAncestors = [];

        /// <summary>
        /// Whether <paramref name="node"/>'s computed <c>color-interpolation</c> is <c>linearRGB</c> (SVG 1.1 §11.9.1; inherited,
        /// initial <c>sRGB</c>, <c>auto</c> is sRGB for gradients): its own value, else the nearest ancestor's that sets one.
        /// </summary>
        private bool IsLinearColorInterpolation(ISvgSourceNode node)
        {
            var value = ResolveStyledAttr(node, "color-interpolation")?.Trim();
            for (var i = _definitionAncestors.Length - 1; i >= 0 && (value is null || value.Equals("inherit", StringComparison.OrdinalIgnoreCase)); i--)
                value = ResolveStyledAttr(_definitionAncestors[i], "color-interpolation")?.Trim();

            return string.Equals(value, "linearRGB", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// A gradient interpolating in linear light: stops are blended as in sRGB by every shading function downstream, so extra stops
        /// sampled through <see cref="ColorSpaceConverter"/> keep each segment close enough to the linear-light blend (the same
        /// approach CSS <c>in srgb-linear</c> gradients take).
        /// </summary>
        private static List<SvgGradientStop> ExpandLinearLight(List<SvgGradientStop> stops)
        {
            const int samplesPerSegment = 15;
            var result = new List<SvgGradientStop>(stops.Count * (samplesPerSegment + 1));

            for (var i = 0; i < stops.Count; i++)
            {
                if (i > 0 && stops[i].Offset > stops[i - 1].Offset)
                {
                    for (var k = 1; k <= samplesPerSegment; k++)
                    {
                        var t = (double)k / (samplesPerSegment + 1);
                        result.Add(new SvgGradientStop
                        {
                            Offset = stops[i - 1].Offset + t * (stops[i].Offset - stops[i - 1].Offset),
                            PaintColor = ColorSpaceConverter.Interpolate(stops[i - 1].PaintColor, stops[i].PaintColor, t,
                                GradientColorSpace.SrgbLinear, HueInterpolationMethod.Shorter),
                        });
                    }
                }

                result.Add(stops[i]);
            }

            return result;
        }

        /// <summary>
        /// Runs <paramref name="build"/> with the builder positioned where <paramref name="node"/> sits in the
        /// document: the viewport its ancestors establish, and the length basis of its own font. The callback
        /// receives the paint/font it inherits from <paramref name="ancestors"/> (the element's own properties
        /// are applied by <see cref="EnterDefinition"/>). The builder's ambient state is restored afterwards -
        /// a clipPath can be resolved from inside another definition's build.
        /// </summary>
        private T InDefinitionContext<T>(ISvgSourceNode node, ISvgSourceNode[] ancestors, Func<InheritedPaint, FontContext, T> build)
        {
            var outerBasis = _lengthBasis;
            var outerWidth = _viewportWidth;
            var outerHeight = _viewportHeight;

            try
            {
                var (paint, font) = ResolveAncestorContext(ancestors);
                _lengthBasis = new LengthBasis(this, node, font);
                return build(paint, font);
            }
            finally
            {
                _lengthBasis = outerBasis;
                _viewportWidth = outerWidth;
                _viewportHeight = outerHeight;
            }
        }

        /// <summary>
        /// Replays <paramref name="ancestors"/> (root excluded) the way pass 2 walks down to an element: each
        /// one's presentation properties and font layer over its parent's, and a nested <c>&lt;svg&gt;</c>/
        /// <c>&lt;symbol&gt;</c> replaces the viewport percentage lengths resolve against. Leaves
        /// <see cref="_viewportWidth"/>/<see cref="_viewportHeight"/> set to the resulting viewport.
        /// </summary>
        private (InheritedPaint Paint, FontContext Font) ResolveAncestorContext(ISvgSourceNode[] ancestors)
        {
            // Sibling definitions share their ancestor nodes (the same instances, from CollectDefinitions' stack), and
            // computing one ancestor's context costs a full presentation-property cascade - so resume from the deepest
            // ancestor already computed rather than replaying from the root for every definition.
            var context = new AncestorContext(_rootPaint, _rootFont ?? FontContext.Default, _rootViewportWidth, _rootViewportHeight);
            var start = 0;

            for (var i = ancestors.Length; i > 0; i--)
            {
                if (_ancestorContexts.TryGetValue(ancestors[i - 1], out var cached))
                {
                    context = cached;
                    start = i;
                    break;
                }
            }

            var (paint, font) = (context.Paint, context.Font);
            _viewportWidth = context.ViewportWidth;
            _viewportHeight = context.ViewportHeight;

            for (var i = start; i < ancestors.Length; i++)
            {
                var ancestor = ancestors[i];

                // Same order BuildElement/BuildNestedSvg use: lengths resolve against the element's own font.
                _lengthBasis = new LengthBasis(this, ancestor, font);
                (paint, font) = EnterDefinition(ancestor, paint, font);
                EnterViewport(ancestor);

                _ancestorContexts[ancestor] = new AncestorContext(paint, font, _viewportWidth, _viewportHeight);
            }

            return (paint, font);
        }

        /// <summary>What an element's children inherit, and the viewport they sit in: one step of <see cref="ResolveAncestorContext"/>'s replay, kept so it isn't repeated.</summary>
        private readonly record struct AncestorContext(InheritedPaint Paint, FontContext Font, double? ViewportWidth, double? ViewportHeight);

        private readonly Dictionary<ISvgSourceNode, AncestorContext> _ancestorContexts = [with(ReferenceEqualityComparer.Instance)];

        /// <summary>The paint and font <paramref name="node"/>'s children inherit: its own properties layered over its parent's.</summary>
        private (InheritedPaint Paint, FontContext Font) EnterDefinition(ISvgSourceNode node, InheritedPaint parentPaint, FontContext parentFont)
        {
            var wasContextOnly = _contextOnly;
            _contextOnly = true;

            try
            {
                return (ApplyCommon(new SvgGroupElement(), node, parentPaint), ComputeFontContext(node, parentFont));
            }
            finally
            {
                _contextOnly = wasContextOnly;
            }
        }

        /// <summary>Applies the viewport change a nested <c>&lt;svg&gt;</c> (see <see cref="BuildNestedSvg"/>) or <c>&lt;symbol&gt;</c> (see <see cref="BuildSymbol"/>) makes for its content.</summary>
        private void EnterViewport(ISvgSourceNode node)
        {
            switch (node.Name)
            {
                case "svg":
                    var viewBox = SvgValueParsers.ParseViewBox(node.GetAttribute("viewBox"));
                    var width = SvgValueParsers.ParseLength(node.GetAttribute("width"), _viewportWidth, _lengthBasis) ?? _viewportWidth ?? 0;
                    var height = SvgValueParsers.ParseLength(node.GetAttribute("height"), _viewportHeight, _lengthBasis) ?? _viewportHeight ?? 0;
                    _viewportWidth = viewBox?.Width ?? width;
                    _viewportHeight = viewBox?.Height ?? height;
                    break;
                case "symbol":
                    var symbolViewBox = SvgValueParsers.ParseViewBox(node.GetAttribute("viewBox"));
                    _viewportWidth = symbolViewBox?.Width ?? _viewportWidth;
                    _viewportHeight = symbolViewBox?.Height ?? _viewportHeight;
                    break;
            }
        }

        /// <summary>
        /// Builds the renderable element for one node, or null if the node isn't directly paintable
        /// (definitions like &lt;defs&gt;/&lt;linearGradient&gt;/&lt;radialGradient&gt;/&lt;clipPath&gt;/
        /// &lt;stop&gt;, or any unrecognized element).
        /// </summary>
        private SvgElement? BuildElement(ISvgSourceNode node, InheritedPaint inherited, FontContext fontContext)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            // display: none removes the element and everything under it from rendering, wherever it is reached from -
            // the tree walk, a <use> instance, a pattern or marker's content.
            if (IsNotRendered(node))
                return null;

            // Conditional processing attributes (SVG 2 section 5.8): a false test removes the element, and for a
            // <switch> child it is what moves the choice on to the next candidate.
            if (!PassesConditionalProcessing(node, fontContext.Language))
                return null;

            // Every length parsed while this element is built (its geometry, its stroke-width, ...) resolves its
            // font-relative units against THIS element's font; restored so a parent's later attributes see theirs.
            var outer = _lengthBasis;
            _lengthBasis = new LengthBasis(this, node, fontContext);
            try
            {
                return BuildElementCore(node, inherited, fontContext);
            }
            finally
            {
                _lengthBasis = outer;
            }
        }

        private SvgElement? BuildElementCore(ISvgSourceNode node, InheritedPaint inherited, FontContext fontContext)
        {
            return node.Name switch
            {
                "g" => BuildGroup(node, inherited, fontContext),
                "path" => BuildPath(node, inherited),
                "circle" => BuildCircle(node, inherited),
                "polygon" => BuildPolygon(node, inherited),
                "polyline" => BuildPolyline(node, inherited),
                "rect" => BuildRect(node, inherited),
                "ellipse" => BuildEllipse(node, inherited),
                "line" => BuildLine(node, inherited),
                "use" => BuildUse(node, inherited, fontContext),
                "svg" => BuildNestedSvg(node, inherited, fontContext),
                "image" => BuildImage(node, inherited),
                "foreignObject" => BuildForeignObject(node, inherited),
                "text" => BuildTextRun(node, inherited, fontContext, new TextWhitespaceState()),
                "switch" => BuildSwitch(node, inherited, fontContext),
                "a" => BuildAnchor(node, inherited, fontContext),
                _ => null,
            };
        }

        private SvgGroupElement BuildGroup(ISvgSourceNode node, InheritedPaint inherited, FontContext fontContext)
        {
            var group = new SvgGroupElement();
            var resolved = ApplyCommon(group, node, inherited);
            var childFont = ComputeFontContext(node, fontContext);

            foreach (var child in node.Children)
            {
                var element = BuildElement(child, resolved, childFont);
                if (element is not null)
                    group.Children.Add(element);
            }

            return group;
        }

        /// <summary>
        /// A <c>&lt;switch&gt;</c> renders its first direct child whose conditional processing attributes
        /// (<c>systemLanguage</c>, <c>requiredExtensions</c>, <c>requiredFeatures</c>) all pass; the tests themselves
        /// are applied in <see cref="BuildElement"/>, so a failing child simply builds to nothing and the next one is tried.
        /// </summary>
        private SvgElement? BuildSwitch(ISvgSourceNode node, InheritedPaint inherited, FontContext fontContext)
        {
            var childFont = ComputeFontContext(node, fontContext);

            foreach (var child in node.Children)
            {
                var element = BuildElement(child, inherited, childFont);
                if (element is not null)
                    return element;

                // A child with display: none is still the one the switch picks: it renders nothing, and so do the candidates after it.
                if (IsPaintableName(child.Name) && IsNotRendered(child))
                    return null;
            }

            return null;
        }

        private static readonly string[] SupportedExtensions =
        [
            "http://www.w3.org/1999/xhtml",
            "http://www.w3.org/2000/svg",
            "http://www.w3.org/1998/Math/MathML",
];

        /// <summary>
        /// Evaluates <c>systemLanguage</c>, <c>requiredExtensions</c> and <c>requiredFeatures</c> on <paramref name="node"/>.
        /// The user's language is the element's resolved <c>lang</c> (the document language), else English.
        /// <c>requiredFeatures</c> was removed in SVG 2 and always passes; an extension passes only if it is a namespace
        /// this renderer handles, and an empty list never does.
        /// </summary>
        private static bool PassesConditionalProcessing(ISvgSourceNode node, string? userLanguage)
        {
            var systemLanguage = node.GetAttribute("systemLanguage");
            if (systemLanguage is not null)
            {
                var matched = false;
                foreach (var tag in systemLanguage.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    if (LanguageTagMatches(tag, "en") || (!string.IsNullOrEmpty(userLanguage) && LanguageTagMatches(tag, userLanguage)))
                    {
                        matched = true;
                        break;
                    }
                }

                if (!matched)
                    return false;
            }

            var requiredExtensions = node.GetAttribute("requiredExtensions");
            if (requiredExtensions is not null)
            {
                var extensions = requiredExtensions.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (extensions.Length == 0)
                    return false;

                foreach (var extension in extensions)
                {
                    if (Array.IndexOf(SupportedExtensions, extension) < 0)
                        return false;
                }
            }

            return true;
        }

        /// <summary>Whether two language tags are equal, or one is the other cut at a hyphen (<c>en</c> and <c>en-US</c>).</summary>
        private static bool LanguageTagMatches(string a, string b)
        {
            if (a.Equals(b, StringComparison.OrdinalIgnoreCase))
                return true;

            var (shorter, longer) = a.Length < b.Length ? (a, b) : (b, a);
            return longer.StartsWith(shorter, StringComparison.OrdinalIgnoreCase) && longer[shorter.Length] == '-';
        }

        private SvgAnchorElement BuildAnchor(ISvgSourceNode node, InheritedPaint inherited, FontContext fontContext)
        {
            var anchor = new SvgAnchorElement
            {
                Href = node.GetAttribute("href") ?? node.GetAttribute("xlink:href"),
            };
            var resolved = ApplyCommon(anchor, node, inherited);
            var childFont = ComputeFontContext(node, fontContext);

            foreach (var child in node.Children)
            {
                var element = BuildElement(child, resolved, childFont);
                if (element is not null)
                    anchor.Children.Add(element);
            }

            return anchor;
        }

        /// <summary>
        /// The path data of <paramref name="node"/>: its <c>d</c> as the CSS property (<c>d: path("M0 0 L10 10")</c>, or <c>none</c>) from an inline
        /// <c>style=""</c> or a rule, else the <c>d</c> attribute's own data string (SVG 2 section 9.1).
        /// </summary>
        private static string? ResolveStyledPathData(ISvgSourceNode node)
        {
            var value = ResolveStyledAttr(node, "d")?.Trim();
            if (value is null || value.Equals("none", StringComparison.OrdinalIgnoreCase))
                return null;

            // Not the CSS form: the attribute's own data string (which the styled lookup falls back to).
            if (!value.StartsWith("path(", StringComparison.OrdinalIgnoreCase))
                return value;

            // path( [<fill-rule>,]? <string> ): the data is the quoted string.
            var open = value.IndexOfAny(['"', '\'']);
            var close = open < 0 ? -1 : value.LastIndexOf(value[open]);
            return open >= 0 && close > open ? value[(open + 1)..close] : null;
        }

        private SvgPathElement BuildPath(ISvgSourceNode node, InheritedPaint inherited)
        {
            var path = new SvgPathElement { Segments = SvgPathDataParser.Parse(ResolveStyledPathData(node)) };
            ApplyCommon(path, node, inherited);
            return path;
        }

        private SvgCircleElement BuildCircle(ISvgSourceNode node, InheritedPaint inherited)
        {
            var circle = new SvgCircleElement
            {
                Cx = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "cx"), _viewportWidth, _lengthBasis) ?? 0,
                Cy = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "cy"), _viewportHeight, _lengthBasis) ?? 0,
                // A length that comes out below zero (a calc() or an em that does) is zero where it is used (CSS Values 4, range checking of calc()).
                R = Math.Max(0, SvgValueParsers.ParseLength(ResolveStyledAttr(node, "r"), ViewportDiagonal, _lengthBasis) ?? 0),
            };
            ApplyCommon(circle, node, inherited);
            return circle;
        }

        private SvgPolygonElement BuildPolygon(ISvgSourceNode node, InheritedPaint inherited)
        {
            var polygon = new SvgPolygonElement { Points = SvgPointsParser.Parse(node.GetAttribute("points")) };
            ApplyCommon(polygon, node, inherited);
            return polygon;
        }

        private SvgPolylineElement BuildPolyline(ISvgSourceNode node, InheritedPaint inherited)
        {
            var polyline = new SvgPolylineElement { Points = SvgPointsParser.Parse(node.GetAttribute("points")) };
            ApplyCommon(polyline, node, inherited);
            return polyline;
        }

        private SvgRectElement BuildRect(ISvgSourceNode node, InheritedPaint inherited)
        {
            var width = Math.Max(0, SvgValueParsers.ParseLength(ResolveStyledAttr(node, "width"), _viewportWidth, _lengthBasis) ?? 0);
            var height = Math.Max(0, SvgValueParsers.ParseLength(ResolveStyledAttr(node, "height"), _viewportHeight, _lengthBasis) ?? 0);

            // rx/ry each default to the other when only one is specified; both default to 0 (no
            // rounding) when neither is specified.
            double? rx = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "rx"), _viewportWidth, _lengthBasis);
            double? ry = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "ry"), _viewportHeight, _lengthBasis);
            rx ??= ry;
            ry ??= rx;

            var rect = new SvgRectElement
            {
                X = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "x"), _viewportWidth, _lengthBasis) ?? 0,
                Y = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "y"), _viewportHeight, _lengthBasis) ?? 0,
                Width = width,
                Height = height,
                Rx = Math.Clamp(rx ?? 0, 0, Math.Max(0, width / 2)),
                Ry = Math.Clamp(ry ?? 0, 0, Math.Max(0, height / 2)),
            };
            ApplyCommon(rect, node, inherited);
            return rect;
        }

        private SvgEllipseElement BuildEllipse(ISvgSourceNode node, InheritedPaint inherited)
        {
            var ellipse = new SvgEllipseElement
            {
                Cx = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "cx"), _viewportWidth, _lengthBasis) ?? 0,
                Cy = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "cy"), _viewportHeight, _lengthBasis) ?? 0,
                Rx = Math.Max(0, SvgValueParsers.ParseLength(ResolveStyledAttr(node, "rx"), _viewportWidth, _lengthBasis) ?? 0),
                Ry = Math.Max(0, SvgValueParsers.ParseLength(ResolveStyledAttr(node, "ry"), _viewportHeight, _lengthBasis) ?? 0),
            };
            ApplyCommon(ellipse, node, inherited);
            return ellipse;
        }

        private SvgLineElement BuildLine(ISvgSourceNode node, InheritedPaint inherited)
        {
            var line = new SvgLineElement
            {
                X1 = SvgValueParsers.ParseLength(node.GetAttribute("x1"), _viewportWidth, _lengthBasis) ?? 0,
                Y1 = SvgValueParsers.ParseLength(node.GetAttribute("y1"), _viewportHeight, _lengthBasis) ?? 0,
                X2 = SvgValueParsers.ParseLength(node.GetAttribute("x2"), _viewportWidth, _lengthBasis) ?? 0,
                Y2 = SvgValueParsers.ParseLength(node.GetAttribute("y2"), _viewportHeight, _lengthBasis) ?? 0,
            };
            ApplyCommon(line, node, inherited);
            return line;
        }

        private SvgUseElement? BuildUse(ISvgSourceNode node, InheritedPaint inherited, FontContext fontContext)
        {
            var href = node.GetAttribute("href") ?? node.GetAttribute("xlink:href");
            var id = href?.TrimStart('#');

            if (string.IsNullOrEmpty(id) || !_nodesById.TryGetValue(id, out var targetNode))
                return null;

            if (_useDepth >= MaxUseDepth)
                return null;

            // display: contents hoists the instance into the use's place, without the x/y offset or the viewport size its box would give it.
            var stripped = IsDisplayContents(node);
            var use = new SvgUseElement
            {
                X = stripped ? 0 : SvgValueParsers.ParseLength(ResolveStyledAttr(node, "x"), _viewportWidth, _lengthBasis) ?? 0,
                Y = stripped ? 0 : SvgValueParsers.ParseLength(ResolveStyledAttr(node, "y"), _viewportHeight, _lengthBasis) ?? 0,
                Width = stripped ? null : SvgValueParsers.ParseLength(ResolveStyledAttr(node, "width"), _viewportWidth, _lengthBasis),
                Height = stripped ? null : SvgValueParsers.ParseLength(ResolveStyledAttr(node, "height"), _viewportHeight, _lengthBasis),
            };
            // The <use> element's own resolved paint becomes the inherited context for the
            // (otherwise unstyled) referenced content - e.g. <use fill="none" stroke="red"
            // xlink:href="#circleWithNoFillOfItsOwn"/> paints the circle stroked red, not the
            // SVG-wide default black fill.
            var resolved = ApplyCommon(use, node, inherited);

            // The <use> is the context element of what it instantiates: context-fill / context-stroke there are its fill and stroke (a gradient
            // or pattern measured against the use, not against the shape that draws it).
            resolved = resolved with { ContextFill = use.Fill.OfContextElement(use), ContextStroke = use.Stroke.OfContextElement(use) };
            // The <use>'s own font-* likewise become the inherited font context for the referenced
            // content (so <use font-size="30" href="#text"/> renders the referenced text at 30).
            var childFont = ComputeFontContext(node, fontContext);

            _useDepth++;
            // The instance's parent is the <use>, not the element's own parent: an animation that leaves a property out of a keyframe starts from what
            // the element inherits, which below a <use> is the <use>'s value (SVG 2 section 5.5.3).
            targetNode = targetNode.AsInstanceUnder(node);
            // <symbol> is excluded from BuildElement's general dispatch (like <defs> content, it must
            // never be painted directly if encountered during ordinary traversal) - it only becomes
            // paintable through this explicit <use> reference, which is what actually establishes its
            // viewport (a <symbol> has no size of its own; see BuildSymbol/SvgSymbolElement).
            var target = targetNode.Name == "symbol"
                ? BuildSymbol(targetNode, resolved, childFont)
                : BuildElement(targetNode, resolved, childFont);
            _useDepth--;

            if (target is null)
                return null;

            use.Target = target;
            return use;
        }

        /// <summary>
        /// Builds a <c>&lt;symbol&gt;</c>'s content. A symbol's viewBox establishes the coordinate
        /// system its own children resolve percentage lengths against, but a symbol has no
        /// width/height of its own - see <see cref="SvgSymbolElement"/>.
        /// </summary>
        private SvgSymbolElement BuildSymbol(ISvgSourceNode node, InheritedPaint inherited, FontContext fontContext)
        {
            var symbol = new SvgSymbolElement
            {
                ViewBox = SvgValueParsers.ParseViewBox(node.GetAttribute("viewBox")),
                PreserveAspectRatio = SvgValueParsers.ParsePreserveAspectRatio(node.GetAttribute("preserveAspectRatio")),
            };
            var resolved = ApplyCommon(symbol, node, inherited);
            var childFont = ComputeFontContext(node, fontContext);

            var previousWidth = _viewportWidth;
            var previousHeight = _viewportHeight;
            _viewportWidth = symbol.ViewBox?.Width ?? _viewportWidth;
            _viewportHeight = symbol.ViewBox?.Height ?? _viewportHeight;

            foreach (var child in node.Children)
            {
                var element = BuildElement(child, resolved, childFont);
                if (element is not null)
                    symbol.Children.Add(element);
            }

            _viewportWidth = previousWidth;
            _viewportHeight = previousHeight;

            return symbol;
        }

        /// <summary>
        /// Builds a nested <c>&lt;svg&gt;</c>, establishing a new viewport. A missing <c>width</c>/
        /// <c>height</c> defaults to the enclosing viewport's own size (spec's 100% default) rather
        /// than 0, so an unsized nested <c>&lt;svg&gt;</c> still fills its available space.
        /// </summary>
        private SvgNestedSvgElement BuildNestedSvg(ISvgSourceNode node, InheritedPaint inherited, FontContext fontContext)
        {
            var viewBox = SvgValueParsers.ParseViewBox(node.GetAttribute("viewBox"));

            var nested = new SvgNestedSvgElement
            {
                X = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "x"), _viewportWidth, _lengthBasis) ?? 0,
                Y = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "y"), _viewportHeight, _lengthBasis) ?? 0,
                Width = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "width"), _viewportWidth, _lengthBasis) ?? _viewportWidth ?? 0,
                Height = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "height"), _viewportHeight, _lengthBasis) ?? _viewportHeight ?? 0,
                ViewBox = viewBox,
                PreserveAspectRatio = SvgValueParsers.ParsePreserveAspectRatio(node.GetAttribute("preserveAspectRatio")),
            };
            var resolved = ApplyCommon(nested, node, inherited);
            var childFont = ComputeFontContext(node, fontContext);

            var previousWidth = _viewportWidth;
            var previousHeight = _viewportHeight;
            _viewportWidth = viewBox?.Width ?? nested.Width;
            _viewportHeight = viewBox?.Height ?? nested.Height;

            foreach (var child in node.Children)
            {
                var element = BuildElement(child, resolved, childFont);
                if (element is not null)
                    nested.Children.Add(element);
            }

            _viewportWidth = previousWidth;
            _viewportHeight = previousHeight;

            return nested;
        }

        /// <summary>
        /// Builds an <c>&lt;image&gt;</c> element, resolving its <c>href</c> either from a <c>data:</c>
        /// URI (decoded in-memory here) or from a network/file resource already fetched into
        /// <see cref="_prefetchedImages"/> by <see cref="PrefetchImageResourcesAsync"/>. Either source
        /// yields a raster <see cref="SvgImageElement.Image"/> or a nested vector
        /// <see cref="SvgImageElement.NestedDocument"/> (for an <c>image/svg+xml</c> payload); an
        /// unresolvable href leaves both null and the element renders nothing.
        /// </summary>
        private SvgImageElement BuildImage(ISvgSourceNode node, InheritedPaint inherited)
        {
            var image = new SvgImageElement
            {
                X = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "x"), _viewportWidth, _lengthBasis) ?? 0,
                Y = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "y"), _viewportHeight, _lengthBasis) ?? 0,
                Width = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "width"), _viewportWidth, _lengthBasis) ?? 0,
                Height = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "height"), _viewportHeight, _lengthBasis) ?? 0,
                PreserveAspectRatio = SvgValueParsers.ParsePreserveAspectRatio(node.GetAttribute("preserveAspectRatio")),
            };
            image.Sampling = ImageRenderingResolver.Resolve(ApplyCommon(image, node, inherited).ImageRendering);

            ResolveImageHref(image, node.GetAttribute("href") ?? node.GetAttribute("xlink:href"));
            return image;
        }

        /// <summary>
        /// Builds a <c>&lt;foreignObject&gt;</c>. Its HTML was laid out ahead of the build (see
        /// <c>CssBoxSvg.MeasureWordsSize</c>) and is attached when the source node can supply it - only an
        /// inline <c>&lt;svg&gt;</c> in an HTML document can. Anywhere else it is unbuildable, so a surrounding
        /// <c>&lt;switch&gt;</c> falls through to its next child, as for any element the renderer cannot honor.
        /// </summary>
        private SvgForeignObjectElement? BuildForeignObject(ISvgSourceNode node, InheritedPaint inherited)
        {
            if ((node as CssBoxSvgSourceNode)?.ForeignContent is not { } content)
                return null;

            var foreign = new SvgForeignObjectElement
            {
                X = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "x"), _viewportWidth, _lengthBasis) ?? 0,
                Y = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "y"), _viewportHeight, _lengthBasis) ?? 0,
                Width = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "width"), _viewportWidth, _lengthBasis) ?? 0,
                Height = SvgValueParsers.ParseLength(ResolveStyledAttr(node, "height"), _viewportHeight, _lengthBasis) ?? 0,
                Content = content,
            };
            ApplyCommon(foreign, node, inherited);
            return foreign;
        }

        /// <summary>
        /// Resolves an <c>href</c> into <paramref name="image"/>'s raster or nested-document payload: a <c>data:</c> URI is decoded
        /// here, anything else is looked up in the images fetched ahead of the build. Shared by <c>&lt;image&gt;</c> and <c>feImage</c>.
        /// </summary>
        private void ResolveImageHref(SvgImageElement image, string? href)
        {
            if (DataUriUtils.TryDecodeDataUri(href, out var mimeType, out var bytes))
            {
                if (mimeType.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase))
                    // A data: SVG's own nested network <image>s were prefetched under this same href
                    // (issue #251); pass that child map down, or null when it decodes purely in-memory.
                    image.NestedDocument = BuildNestedSvgDocument(bytes, NestedImagesFor(href));
                else
                    image.Image = DecodeRasterImage(bytes);
            }
            else if (href is not null && _prefetchedImages is not null && _prefetchedImages.TryGetValue(href, out var resource))
            {
                image.CrossOrigin = resource.CrossOrigin;
                if (resource.IsSvg)
                    image.NestedDocument = BuildNestedSvgDocument(resource.Bytes, resource.NestedImages);
                else
                    image.Image = DecodeRasterImage(resource.Bytes);
            }
        }

        /// <summary>
        /// Builds an embedded <c>image/svg+xml</c> payload (from either a <c>data:</c> URI or a fetched
        /// resource) as a standalone SVG document: it matches against its own <c>&lt;style&gt;</c>
        /// (built here), exactly like an <c>&lt;img&gt;</c>-referenced SVG. Returns null for malformed
        /// XML, in which case the image renders nothing.
        /// </summary>
        private SvgDocument? BuildNestedSvgDocument(byte[] bytes, IReadOnlyDictionary<string, SvgImageResource>? nestedImages)
        {
            if (!TryParseSvgRoot(Encoding.UTF8.GetString(bytes), out var nestedRoot))
                return null;   // malformed embedded SVG - renders nothing

            var nestedCssData = SvgCssStyling.BuildStyleData(SvgCssStyling.CollectStyleText(nestedRoot), _renderContext);

            var valueParser = new CssValueParser(_renderContext);
            var registered = nestedCssData is null ? null : RegisteredProperty.BuildRegistry(nestedCssData, valueParser);
            var nestedVarContext = registered is { Count: > 0 }
                ? new CssVarResolver.VarContext(registered, valueParser)
                : null;

            if (nestedCssData is not null)
                SvgCssStyling.CascadeCustomProperties(nestedRoot, nestedCssData, "print", registered);

            var nestedSource = new XElementSvgSourceNode(nestedRoot, nestedRoot, nestedCssData, "print", nestedVarContext);
            // Thread the recursively-prefetched child map so the nested document's own <image>s resolve.
            return Build(nestedSource, _renderContext, _contextColor, nestedImages,
                fontPaletteValues: nestedCssData is null ? null : RegisteredFontPalette.BuildRegistry(nestedCssData, valueParser),
                fontFeatureValues: nestedCssData is null ? null : RegisteredFontFeatureValues.BuildRegistry(nestedCssData));
        }

        /// <summary>The recursively-prefetched nested-image map for <paramref name="href"/>, if any (issue #251).</summary>
        private IReadOnlyDictionary<string, SvgImageResource>? NestedImagesFor(string? href) =>
            href is not null && _prefetchedImages is not null && _prefetchedImages.TryGetValue(href, out var resource)
                ? resource.NestedImages
                : null;

        /// <summary>
        /// Decodes raster image bytes (from either a <c>data:</c> URI or a fetched resource) into an
        /// <see cref="Image"/>, returning null on a decode failure - the same non-fatal
        /// <see cref="InvalidOperationException"/> <c>ImageLoadHandler.LoadImageFromStream</c> already
        /// swallows.
        /// </summary>
        private Image? DecodeRasterImage(byte[] bytes)
        {
            try
            {
                return _renderContext.ImageFromStream(new MemoryStream(bytes));
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>
        /// Resolves (and memoizes into <see cref="SvgDocument.ClipPaths"/>) the &lt;clipPath&gt;
        /// referenced by <paramref name="id"/>. Safe to call once the full id registry from
        /// <see cref="CollectDefinitions"/> is in place and the root context is known, i.e. any time
        /// during <see cref="BuildDeferredDefinitions"/> or pass 2. The shapes are built against the
        /// clipPath's own inherited context (its ancestors' font, so <c>em</c>/<c>rem</c> geometry resolves
        /// correctly); only their geometry is ever used for clipping.
        /// </summary>
        private void ResolveClipPath(string id)
        {
            if (_document.ClipPaths.ContainsKey(id))
                return;

            if (!_nodesById.TryGetValue(id, out var node) || node.Name != "clipPath")
                return;

            // A shape inside the clipPath that itself references this clipPath would otherwise recurse.
            if (!_resolvingClipPaths.Add(id))
                return;

            try
            {
                var ancestors = _clipPathAncestors.GetValueOrDefault(id) ?? [];

                _document.ClipPaths[id] = InDefinitionContext(node, ancestors, (parentPaint, parentFont) =>
                {
                    var clipPath = new SvgClipPath
                    {
                        Id = id,
                        ClipRule = SvgValueParsers.ParseFillRule(ResolveStyledAttr(node, "clip-rule")),
                        // Default is userSpaceOnUse; objectBoundingBox maps 0..1 child geometry to the
                        // referencing element's bounding box (resolved at render time).
                        ClipPathUnitsUserSpaceOnUse =
                            !string.Equals(node.GetAttribute("clipPathUnits"), "objectBoundingBox", StringComparison.OrdinalIgnoreCase),
                    };

                    var (paint, font) = EnterDefinition(node, parentPaint, parentFont);
                    clipPath.Shapes.AddRange(BuildDefinitionChildren(node, paint, font));
                    return clipPath;
                });
            }
            finally
            {
                _resolvingClipPaths.Remove(id);
            }
        }

        /// <summary>
        /// Applies the shared presentation attributes to <paramref name="element"/>, falling back to
        /// <paramref name="inherited"/> for fill/stroke/stroke-width/stroke-miterlimit when the
        /// element doesn't specify its own (or explicitly says <c>inherit</c>). Returns the resolved
        /// paint so callers can pass it down to children.
        /// </summary>
        private InheritedPaint ApplyCommon(SvgElement element, ISvgSourceNode node, InheritedPaint inherited)
        {
            element.Id = node.GetAttribute("id");

            // Per CSS precedence (lowest to highest): presentation attribute < <style> element rule
            // (by specificity) < inline style="" attribute. Attr() below checks each tier in that
            // order, so every existing attribute read transparently gains style=/<style> support
            // without duplicating the inherit/fallback logic per property.
            string? Attr(string name) => ResolveStyledAttr(node, name);

            // The context every generated common-property setter needs beyond the raw value: color
            // resolution, the current viewport diagonal (for percentage lengths), and the url()-to-
            // pattern-vs-gradient reclassification ParsePaint can't do on its own (see ResolveUrlPaintKind).
            var ctx = new SvgPropertyContext(_renderContext, _contextColor, ViewportDiagonal, ResolveUrlPaintKind, _lengthBasis);

            // Each property below keeps ApplyCommon's own null/"inherit"/invalid-value fallback
            // decision (which genuinely differs per property — see css-properties.json's svg.invalidBehavior
            // comments) and delegates only the parse-and-validate step to the generated registry, whose
            // TrySet already returns false without writing the field on failure. fill/stroke/fill-opacity/
            // stroke-opacity/fill-rule/stroke-linecap/stroke-linejoin all check TrySet's return value and
            // fall back to the INHERITED value (not a hardcoded default) on invalid input, per SVG 1.1
            // §11.4 (see #599, #675) — the same shape stroke-width/-miterlimit/-dashoffset/-dasharray
            // already use. opacity is the one exception (see its own comment below): it is not inherited,
            // so an invalid value simply leaves the field at its hardcoded default.

            var fillAttr = ResolveIcc(DeclaredOrInitial(node, "fill"));
            if (fillAttr is null || fillAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                || !SvgPropertyRegistry.TrySet(element, "fill", fillAttr, in ctx))
                element.Fill = inherited.Fill;

            var strokeAttr = ResolveIcc(DeclaredOrInitial(node, "stroke"));
            if (strokeAttr is null || strokeAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                || !SvgPropertyRegistry.TrySet(element, "stroke", strokeAttr, in ctx))
                element.Stroke = inherited.Stroke;

            // context-fill / context-stroke written on this element (an inherited value was resolved where it was written).
            element.Fill = ResolveContextPaint(element.Fill, in inherited);
            element.Stroke = ResolveContextPaint(element.Stroke, in inherited);

            // stroke-width/-miterlimit/-dashoffset/-dasharray fall back to the INHERITED value (not a
            // hardcoded default) on an invalid value, unlike the properties above - TrySet's return is
            // checked explicitly here.
            var strokeWidthAttr = DeclaredOrInitial(node, "stroke-width");
            if (strokeWidthAttr is null || strokeWidthAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                || !SvgPropertyRegistry.TrySet(element, "stroke-width", strokeWidthAttr, in ctx))
                element.StrokeWidth = inherited.StrokeWidth;
            element.StrokeWidth = Math.Max(0, element.StrokeWidth);

            var strokeMiterLimitAttr = DeclaredOrInitial(node, "stroke-miterlimit");
            if (strokeMiterLimitAttr is null || strokeMiterLimitAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                || !SvgPropertyRegistry.TrySet(element, "stroke-miterlimit", strokeMiterLimitAttr, in ctx))
                element.StrokeMiterLimit = inherited.StrokeMiterLimit;

            // opacity is not inherited (composites down the subtree at paint time instead) and, unlike
            // every other property here, was never given "inherit" handling in the pre-cutover code
            // either - an explicit "inherit" value is simply invalid input, same as any other bogus value.
            var opacityAttr = Attr("opacity");
            if (opacityAttr is not null)
                SvgPropertyRegistry.TrySet(element, "opacity", opacityAttr, in ctx);

            var transformBox = SvgTransformOrigin.ParseBox(Attr("transform-box"));
            var viewBox = _document.ViewBox is { } documentBox
                ? new Rect(documentBox.X, documentBox.Y, _viewportWidth ?? documentBox.Width, _viewportHeight ?? documentBox.Height)
                : new Rect(0, 0, _viewportWidth ?? 0, _viewportHeight ?? 0);
            var transformContext = new SvgTransformContext(
                _lengthBasis?.EmPx ?? SvgValueParsers.DefaultEmPx, _lengthBasis?.RootEmPx ?? SvgValueParsers.DefaultEmPx,
                transformBox == SvgTransformBox.ViewBox ? viewBox.Width : double.NaN, transformBox == SvgTransformBox.ViewBox ? viewBox.Height : double.NaN, _lengthBasis);

            // An inline style="transform: ..." that is not valid CSS (rotate(10) with no unit) is dropped, as in a browser, and the rule or attribute answers.
            var transformText = ResolveStyledAttr(node, "transform", SvgTransformParser.IsValidCssTransform);

            // calc() is CSS syntax: the transform attribute's grammar is numbers only, so a calc() there stays invalid.
            var transformIsCss = transformText is not null && (SvgValueParsers.ParseStyleDeclarations(node.GetAttribute("style"), out _).ContainsKey("transform")
                || node.GetMatchedCssDeclarations()?.ContainsKey("transform") == true);
            var parsedTransform = SvgTransformParser.ParseFull(transformText, transformContext, allowCalc: transformIsCss);
            element.Transform = parsedTransform?.Affine;
            element.Transform3D = parsedTransform?.Full;

            // A percentage is of the reference box, which a fill-box or stroke-box only has once the element's geometry is known: read again then.
            element.DeferredTransform = transformBox != SvgTransformBox.ViewBox && transformText is not null && transformText.Contains('%')
                ? new SvgDeferredTransform(transformText, transformContext, transformBox, transformIsCss)
                : null;
            element.TransformOrigin = SvgTransformOrigin.Parse(Attr("transform-origin"), transformBox, viewBox, _lengthBasis);

            // The 3D rendering properties (CSS Transforms 2 sections 8-10 and 11): none is inherited, and an invalid value is the initial one.
            var perspectiveText = Attr("perspective")?.Trim();
            element.Perspective = perspectiveText is { Length: > 0 } && !perspectiveText.Equals("none", StringComparison.OrdinalIgnoreCase)
                && SvgValueParsers.ParseLength(perspectiveText, null, _lengthBasis) is { } distance and > 0
                    ? Math.Max(distance, 1) // a distance under one pixel is one pixel (section 8); 0 is none
                    : null;
            // A position of one or two components: the third value of transform-origin is not part of perspective-origin's grammar.
            var perspectiveOriginText = Attr("perspective-origin");
            if (perspectiveOriginText is not null && perspectiveOriginText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length > 2)
                perspectiveOriginText = null;

            element.PerspectiveOrigin = SvgTransformOrigin.Parse(perspectiveOriginText, transformBox, viewBox, _lengthBasis)
                ?? SvgTransformOrigin.Parse("50% 50%", transformBox, viewBox, _lengthBasis); // the initial value: the middle of the reference box
            element.PreserveThreeD = Attr("transform-style")?.Trim().Equals("preserve-3d", StringComparison.OrdinalIgnoreCase) == true;
            element.BackfaceHidden = Attr("backface-visibility")?.Trim().Equals("hidden", StringComparison.OrdinalIgnoreCase) == true;

            // pointer-events is inherited, but only the link collection reads it, so the element keeps what it declares and the walk inherits.
            element.PointerEvents = Attr("pointer-events")?.Trim() is { Length: > 0 } pointerEvents
                && Map.PointerEventsModes.TryGetValue(pointerEvents, out var declaredPointerEvents)
                    ? declaredPointerEvents
                    : null;

            // fill-rule/stroke-linecap/stroke-linejoin fall back to the INHERITED value (not a hardcoded
            // default) on an invalid value, per SVG 1.1 §11.4 - same shape as stroke-width/etc. above.
            var fillRuleAttr = DeclaredOrInitial(node, "fill-rule");
            if (fillRuleAttr is null || fillRuleAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                || !SvgPropertyRegistry.TrySet(element, "fill-rule", fillRuleAttr, in ctx))
                element.FillRule = inherited.FillRule;

            var fillOpacityAttr = DeclaredOrInitial(node, "fill-opacity");
            if (fillOpacityAttr is null || fillOpacityAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                || !SvgPropertyRegistry.TrySet(element, "fill-opacity", fillOpacityAttr, in ctx))
                element.FillOpacity = inherited.FillOpacity;

            var strokeOpacityAttr = DeclaredOrInitial(node, "stroke-opacity");
            if (strokeOpacityAttr is null || strokeOpacityAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                || !SvgPropertyRegistry.TrySet(element, "stroke-opacity", strokeOpacityAttr, in ctx))
                element.StrokeOpacity = inherited.StrokeOpacity;

            var lineCapAttr = DeclaredOrInitial(node, "stroke-linecap");
            if (lineCapAttr is null || lineCapAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                || !SvgPropertyRegistry.TrySet(element, "stroke-linecap", lineCapAttr, in ctx))
                element.StrokeLineCap = inherited.StrokeLineCap;

            var lineJoinAttr = DeclaredOrInitial(node, "stroke-linejoin");
            if (lineJoinAttr is null || lineJoinAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                || !SvgPropertyRegistry.TrySet(element, "stroke-linejoin", lineJoinAttr, in ctx))
                element.StrokeLineJoin = inherited.StrokeLineJoin;

            var shapeRenderingAttr = DeclaredOrInitial(node, "shape-rendering")?.Trim();
            element.ShapeRendering = shapeRenderingAttr is not null && Map.ShapeRenderingModes.TryGetValue(shapeRenderingAttr, out var declaredShapeRendering)
                ? declaredShapeRendering
                : inherited.ShapeRendering;

            // image-rendering inherits (CSS Images 3 5.3); only an <image> uses it, through the InheritedPaint this returns. It has no SVG registry
            // entry, so initial is mapped here rather than by DeclaredOrInitial; inherit, unset and an invalid value keep the inherited one.
            var imageRenderingAttr = ResolveStyledAttr(node, "image-rendering")?.Trim();
            var imageRendering = imageRenderingAttr is null ? inherited.ImageRendering
                : imageRenderingAttr.Equals("initial", StringComparison.OrdinalIgnoreCase) ? ImageRenderingMode.Auto
                : Map.ImageRenderingModes.TryGetValue(imageRenderingAttr, out var declaredImageRendering) ? declaredImageRendering
                : inherited.ImageRendering;

            // vector-effect does not inherit; only non-scaling-stroke changes how a shape is drawn (the other keywords are accepted and ignored).
            element.NonScalingStroke = DeclaredOrInitial(node, "vector-effect")?.Trim().Equals("non-scaling-stroke", StringComparison.OrdinalIgnoreCase) == true;

            var dashArrayAttr = DeclaredOrInitial(node, "stroke-dasharray");
            if (dashArrayAttr is null || dashArrayAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                || !SvgPropertyRegistry.TrySet(element, "stroke-dasharray", dashArrayAttr, in ctx))
                element.StrokeDashArray = inherited.StrokeDashArray;

            var dashOffsetAttr = DeclaredOrInitial(node, "stroke-dashoffset");
            if (dashOffsetAttr is null || dashOffsetAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                || !SvgPropertyRegistry.TrySet(element, "stroke-dashoffset", dashOffsetAttr, in ctx))
                element.StrokeDashOffset = inherited.StrokeDashOffset;

            var clipPathAttr = Attr("clip-path");
            if (!string.IsNullOrWhiteSpace(clipPathAttr))
            {
                if (SvgValueParsers.TryParseUrlFragment(clipPathAttr) is { } clipId)
                {
                    element.ClipPathRef = clipId;

                    if (!_contextOnly)
                        ResolveClipPath(clipId);
                }
            }

            // Same url(#id)/none grammar as a marker reference - reused directly rather than
            // duplicating the tiny parser.
            element.MaskRef = SvgValueParsers.ParseMarkerReference(Attr("mask"));

            // Hand-parsed here rather than through css-properties.json, same reasoning as mask/clip-path
            // above (CLAUDE.md's documented convention: URL extraction, not a pure grammar).
            element.FilterRef = SvgValueParsers.ParseMarkerReference(Attr("filter"));

            // The `marker` shorthand sets all three individual properties at once; an individually
            // specified marker-start/mid/end (if present) then overrides just that one.
            var markerShorthandAttr = Attr("marker");
            var markerShorthandRef = markerShorthandAttr is null || markerShorthandAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? null
                : SvgValueParsers.ParseMarkerReference(markerShorthandAttr);

            string? ResolveMarkerProperty(string propertyName, string? inheritedRef)
            {
                var attr = Attr(propertyName);
                if (attr is null)
                    return markerShorthandRef ?? inheritedRef;
                return attr.Equals("inherit", StringComparison.OrdinalIgnoreCase) ? inheritedRef : SvgValueParsers.ParseMarkerReference(attr);
            }

            element.MarkerStartRef = ResolveMarkerProperty("marker-start", inherited.MarkerStartRef);
            element.MarkerMidRef = ResolveMarkerProperty("marker-mid", inherited.MarkerMidRef);
            element.MarkerEndRef = ResolveMarkerProperty("marker-end", inherited.MarkerEndRef);

            // direction is a real inherited CSS property (unlike unicode-bidi, which BuildTextRun
            // resolves separately, per-node, with no inheritance) - threaded through InheritedPaint the
            // same way font-family/font-size are threaded through FontContext, so a <text>/<tspan>
            // inherits it from ANY ancestor, not just its own text-run ancestors.
            var directionAttr = DeclaredOrInitial(node, "direction");
            var direction = directionAttr is null || directionAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.Direction
                : directionAttr.Trim().Equals("rtl", StringComparison.OrdinalIgnoreCase) ? "rtl"
                : directionAttr.Trim().Equals("ltr", StringComparison.OrdinalIgnoreCase) ? "ltr"
                : inherited.Direction;

            // writing-mode/text-orientation are real inherited CSS properties too, carried the same way
            // direction is - resolved once here and stored only on the SvgTextElement that actually
            // consumes them (BuildTextRun), not on every SvgElement, since only text has a pen model to
            // orient. Parsed through the same Map.WritingModes/Map.TextOrientations keyword tables the
            // HTML CSS-OM pipeline's WritingModeProperty/TextOrientationProperty converters use, rather
            // than a second, independently-written keyword parser (this repo's own "don't write two
            // parsers for the same CSS grammar across layers" convention). An unrecognized value
            // (including SVG 1.1's legacy tb/tb-rl/lr/lr-tb/rl/rl-tb writing-mode keywords, which Map
            // doesn't define) falls back to the inherited value via GetValueOrDefault, matching every
            // other inherited property above. sideways-rl/sideways-lr are vertical modes with always-sideways glyphs
            // (see below); sideways-lr also runs the text bottom to top (SvgRenderer.LayoutGlyphs).
            var writingModeAttr = DeclaredOrInitial(node, "writing-mode");
            var writingMode = writingModeAttr is null || writingModeAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.WritingMode
                : Map.WritingModes.GetValueOrDefault(writingModeAttr.Trim(), inherited.WritingMode);

            var textOrientationAttr = DeclaredOrInitial(node, "text-orientation");
            var textOrientation = textOrientationAttr is null || textOrientationAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.TextOrientation
                : Map.TextOrientations.GetValueOrDefault(textOrientationAttr.Trim(), inherited.TextOrientation);

            // sideways-rl/sideways-lr set every glyph sideways, whatever text-orientation says (CSS Writing Modes 4 section 5.1).
            if (writingMode is WritingMode.SidewaysRl or WritingMode.SidewaysLr)
                textOrientation = TextOrientation.Sideways;

            // visibility is inherited; hidden and collapse (outside a table or flex item, where collapse means hidden) stop the element painting but
            // leave it in the rendering tree, so a descendant can set visible again and the element still sizes a clip path or a bounding box.
            var visibilityAttr = DeclaredOrInitial(node, "visibility")?.Trim();
            if (visibilityAttr is null || visibilityAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                || !SvgPropertyRegistry.TrySet(element, "visibility", visibilityAttr, in ctx))
                element.Visible = inherited.Visible;

            // A display: contents element has no box, so what a box does - its own opacity, transform, clip, mask and filter - is
            // gone; its inherited properties still reach its content through the paint returned below.
            if (!_contextOnly && IsDisplayContents(node))
            {
                element.Opacity = 1;
                element.Transform = null;
                element.Transform3D = null;
                element.Perspective = null;
                element.PreserveThreeD = false;
                element.BackfaceHidden = false;
                element.ClipPathRef = null;
                element.MaskRef = null;
                element.FilterRef = null;
            }

            return new InheritedPaint(
                element.Fill,
                element.Stroke,
                element.StrokeWidth,
                element.StrokeMiterLimit,
                element.FillRule,
                element.FillOpacity,
                element.StrokeOpacity,
                element.StrokeLineCap,
                element.StrokeLineJoin,
                element.StrokeDashArray,
                element.StrokeDashOffset,
                element.MarkerStartRef,
                element.MarkerMidRef,
                element.MarkerEndRef,
                direction,
                writingMode,
                textOrientation,
                inherited.ContextFill,
                inherited.ContextStroke,
                element.Visible,
                element.ShapeRendering,
                imageRendering);
        }

        /// <summary>
        /// Replaces the <c>context-fill</c>/<c>context-stroke</c> keywords a <c>fill</c> or <c>stroke</c> was given with the paint of the context
        /// element (SVG 2, painting: the <c>use</c> an element is instantiated by, or, for the content of a document drawn for a glyph, the
        /// text). With no context element the keywords are no paint. A keyword that is still there afterwards is inside a marker, whose
        /// context element is whatever shape it is drawn on: the renderer resolves it for each one.
        /// </summary>
        private static SvgPaint ResolveContextPaint(SvgPaint paint, in InheritedPaint context) => paint.Kind switch
        {
            SvgPaintKind.ContextFill => context.ContextFill,
            SvgPaintKind.ContextStroke => context.ContextStroke,
            _ => paint,
        };

        /// <summary>The element names that can render something, so can be the one a <c>&lt;switch&gt;</c> picks.</summary>
        private static bool IsPaintableName(string name) =>
            name is "g" or "path" or "circle" or "polygon" or "polyline" or "rect" or "ellipse" or "line" or "use" or "svg" or "image" or "text" or "switch" or "a";

        /// <summary>The element names whose <c>display: contents</c> strips the element and hoists its content (CSS Display 3 Appendix B, SVG elements).</summary>
        private static bool CanBeDisplayContents(string name) => name is "g" or "a" or "switch" or "use" or "tspan" or "textPath";

        private static string? DisplayOf(ISvgSourceNode node) => ResolveStyledAttr(node, "display")?.Trim().ToLowerInvariant();

        /// <summary>
        /// Whether <paramref name="node"/> generates nothing: <c>display: none</c>, or <c>display: contents</c> on an element that is not one
        /// of the containers and text content children CSS Display 3 Appendix B lets be stripped (every other SVG element computes to
        /// <c>none</c> for it).
        /// </summary>
        private static bool IsNotRendered(ISvgSourceNode node) => DisplayOf(node) switch
        {
            "none" => true,
            "contents" => !CanBeDisplayContents(node.Name),
            _ => false,
        };

        /// <summary>Whether <paramref name="node"/> is stripped from the formatting tree with its content kept, as <c>display: contents</c> does.</summary>
        private static bool IsDisplayContents(ISvgSourceNode node) => CanBeDisplayContents(node.Name) && DisplayOf(node) == "contents";

        /// <summary>
        /// Resolves one presentation-style property for <paramref name="node"/> with the same
        /// precedence <see cref="ApplyCommon"/>'s local <c>Attr</c> closure uses (a CSS animation's value when the
        /// element is animated and no <c>!important</c> declaration sets the property, else inline <c>style=</c>
        /// beats a matching <c>&lt;style&gt;</c> rule beats a bare presentation attribute) - extracted
        /// so <see cref="BuildTextRun"/> can resolve font/text-anchor properties the same way without
        /// duplicating the precedence logic. Re-parses <paramref name="node"/>'s own <c>style=</c>/
        /// <c>class</c> per call rather than caching, matching this builder's existing preference for
        /// simplicity over micro-optimization elsewhere (e.g. <see cref="BuildDefinitionChildren"/>).
        /// </summary>
        private static string? ResolveStyledAttr(ISvgSourceNode node, string name, Func<string, bool>? isValid = null)
        {
            var declared = ResolveDeclaredAttr(node, name, isValid);
            return node.IsAnimated ? ApplyAnimation(node, name, declared) : declared;
        }

        /// <summary>
        /// The animation origin sits above every normal declaration and below an !important one (CSS Cascade 4, section 6.1): the value a CSS
        /// animation gives the property, when one does and nothing important declares it. Kept out of <see cref="ResolveStyledAttr"/> so the closures
        /// it needs are only allocated for an element that is animated.
        /// </summary>
        private static string? ApplyAnimation(ISvgSourceNode node, string name, string? declared)
        {
            // What an element inherits is worked out up the tree and, for a font-size, by two walks (the value, and the size it is a share of), each of which reads the
            // animations of the ancestors in turn: on a deep tree of animated elements that doubles at every level. Within one lookup nothing changes, so what the walk
            // has found is kept until the outermost lookup is done.
            var outermost = _lookupCache is null;
            if (outermost) _lookupCache = [];

            try
            {
                return ApplyAnimationCore(node, name, declared);
            }
            finally
            {
                if (outermost) _lookupCache = null;
            }
        }

        [ThreadStatic]
        private static Dictionary<(object Node, string Name), string?>? _lookupCache;

        private static string? ApplyAnimationCore(ISvgSourceNode node, string name, string? declared)
        {
            // The parent's value is walked up for once however many of the keyframes' keywords and the underlying value ask for it: asking each
            // time doubles the work at every level of nesting.
            string? parentValue = null;
            var parentKnown = false;

            string? ParentValue()
            {
                if (!parentKnown)
                {
                    parentValue = node.Parent is { } parent ? ResolveEffectiveValue(parent, name) : null;
                    parentKnown = true;
                }

                return parentValue;
            }

            var inherited = IsInheritedProperty(name);

            var animated = node.GetAnimatedValue(
                name,
                () => UnderlyingValue(node, name, declared, inherited, ParentValue),
                ParentValue,
                () => InitialKeywordValue(name),
                inherited);

            return animated is not null && !IsImportantDeclaration(node, name) ? animated : declared;
        }

        /// <summary>
        /// A <c>letter-spacing</c>/<c>word-spacing</c> value that is <c>normal</c>, a CSS-wide keyword or a length-percentage; anything else computes to the inherited value.
        /// A percentage is valid (it is relative to the font size), which the reference length of 1 lets through: with none the parser reads it as absent.
        /// </summary>
        private static bool IsSpacingValue(string value) =>
            value.Trim().Equals("normal", StringComparison.OrdinalIgnoreCase) || CssGlobalKeywords.TryParse(value, out _)
            || SvgValueParsers.ParseLength(value, referenceLength: 1) is not null;

        /// <summary>
        /// Whether <paramref name="value"/> is a valid declaration for the length and number properties an animation can start from. A property
        /// with no check here is taken as valid, as it was before.
        /// </summary>
        private static bool IsValidDeclaredValue(string name, string value) => name switch
        {
            "letter-spacing" or "word-spacing" => IsSpacingValue(value),
            // <length-percentage>; the reference length lets a percentage through, which the parser otherwise reads as absent.
            "stroke-width" or "stroke-dashoffset" => SvgValueParsers.ParseLength(value, referenceLength: 1) is not null,
            "opacity" or "fill-opacity" or "stroke-opacity" => IsNumberOrPercentage(value),
            "stroke-miterlimit" => double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _),
            _ => true,
        };

        private static bool IsNumberOrPercentage(string value)
        {
            var trimmed = value.Trim();
            if (trimmed.EndsWith('%')) trimmed = trimmed[..^1];
            return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        }

        /// <summary>
        /// The value an animation's missing keyframe stands for: the declared value, else the inherited or initial one. A <c>transform</c> written as a
        /// presentation attribute is in the attribute grammar (<c>translate(10 20)</c>, <c>rotate(30)</c>), which the animation mixes as CSS text, so it
        /// goes in as the matrix it means.
        /// </summary>
        private static string? UnderlyingValue(ISvgSourceNode node, string name, string? declared, bool inherited, Func<string?> parentValue)
        {
            string? InheritedOrInitial() => inherited && node.Parent is not null ? parentValue() : AnimatedInitialValue(node, name);

            if (declared is null) return InheritedOrInitial();

            // A declaration that is a CSS-wide keyword stands for the value that keyword gives, which is what the animation mixes from.
            if (CssGlobalKeywords.TryParse(declared, out var keyword))
            {
                return keyword switch
                {
                    CssGlobalKeyword.Inherit => node.Parent is not null ? parentValue() : AnimatedInitialValue(node, name),
                    CssGlobalKeyword.Initial => InitialKeywordValue(name),
                    _ => InheritedOrInitial(),
                };
            }

            // A value that is not valid for the property is dropped, so the property computes to the inherited (or initial) value, and that is what the
            // animation mixes from rather than the declared text, which it cannot interpolate.
            if (!IsValidDeclaredValue(name, declared)) return InheritedOrInitial();

            if (name == "transform" && declared == node.GetAttribute("transform"))
            {
                return SvgTransformParser.Parse(declared) is { } m
                    ? string.Create(CultureInfo.InvariantCulture, $"matrix({m.M11:R}, {m.M12:R}, {m.M21:R}, {m.M22:R}, {m.M31:R}, {m.M32:R})")
                    : "none";
            }

            return declared;
        }

        /// <summary>Whether an <c>!important</c> declaration (a matching rule's, or the inline <c>style=""</c>'s) sets <paramref name="name"/>, which outranks an animation.</summary>
        private static bool IsImportantDeclaration(ISvgSourceNode node, string name)
        {
            if (node.IsMatchedCssDeclarationImportant(name)) return true;

            SvgValueParsers.ParseStyleDeclarations(node.GetAttribute("style"), out var importantInline);
            return importantInline?.Contains(name) == true;
        }

        /// <summary>
        /// The value of <paramref name="name"/> on <paramref name="node"/> as an element below it inherits it: its own declaration (animated or not),
        /// else its parent's for an inherited property, else the initial value. Null when nothing up the tree declares it and it has no initial value here.
        /// </summary>
        private static string? ResolveEffectiveValue(ISvgSourceNode node, string name)
        {
            if (_lookupCache is { } cache && node.IdentityKey is { } key)
            {
                if (cache.TryGetValue((key, name), out var known)) return known;

                var found = ResolveEffectiveValueCore(node, name);
                cache[(key, name)] = found;
                return found;
            }

            return ResolveEffectiveValueCore(node, name);
        }

        private static string? ResolveEffectiveValueCore(ISvgSourceNode node, string name)
        {
            var value = ResolveStyledAttr(node, name) is { } declared
                ? UnderlyingValue(node, name, declared, IsInheritedProperty(name), () => node.Parent is { } parent ? ResolveEffectiveValue(parent, name) : null)
                : InheritedOrInitialValue(node, name);

            if (value is null) return null;

            return name.Equals("font-size", StringComparison.OrdinalIgnoreCase) ? FontSizeToPixels(node, value)
                : FontRelativeLengthProperties.Contains(name) ? ToPixelsAtDeclaringElement(node, value)
                : value;
        }

        // The inherited length properties whose value can be written in a font-relative unit.
        private static readonly HashSet<string> FontRelativeLengthProperties = [with(StringComparer.OrdinalIgnoreCase),
            "letter-spacing", "word-spacing", "stroke-width", "stroke-dashoffset",
        ];

        /// <summary>
        /// An inherited length is a computed length, fixed where it was declared: <c>2em</c> on a 12px ancestor is 24px for every element below it, not 2em of
        /// each one's own font. Returns <paramref name="value"/> as pixels resolved against <paramref name="declaring"/>'s font-size, or unchanged when it is not a plain length.
        /// </summary>
        private static string ToPixelsAtDeclaringElement(ISvgSourceNode declaring, string value)
        {
            var trimmed = value.Trim();
            if (trimmed.Length == 0 || CssGlobalKeywords.TryParse(trimmed, out _) || trimmed.Equals("normal", StringComparison.OrdinalIgnoreCase)
                || trimmed.EndsWith('%'))
                return value;

            return SvgValueParsers.ParseLength(trimmed, null, new EmBasis(FontSizeAt(declaring), RemSize(declaring))) is { } px
                ? string.Create(CultureInfo.InvariantCulture, $"{px:R}px")
                : value;
        }

        /// <summary>
        /// A <c>font-size</c> is a computed length too, but its <c>em</c> and percentage are of the <em>parent's</em> size, not of the element's own (CSS Fonts 4, section 2.5):
        /// <c>2em</c> on a 10px parent is 20px for every element below. Returns <paramref name="value"/> as pixels on that basis, or unchanged when it is not a plain length
        /// (a keyword such as <c>larger</c>).
        /// </summary>
        private static string FontSizeToPixels(ISvgSourceNode declaring, string value)
        {
            var trimmed = value.Trim();
            if (trimmed.Length == 0 || CssGlobalKeywords.TryParse(trimmed, out _)) return value;

            var parentSize = declaring.Parent is { } parent ? FontSizeAt(parent) : declaring.InheritedFontSizePx ?? SvgValueParsers.DefaultEmPx;

            return SvgValueParsers.ParseLength(trimmed, parentSize, new EmBasis(parentSize, RemSize(declaring))) is { } px
                ? string.Create(CultureInfo.InvariantCulture, $"{px:R}px")
                : value;
        }

        /// <summary>What <c>rem</c> is for a length found while walking the tree: the embedding document's root size for an inline svg, else the size of the svg's own root.</summary>
        private static double RemSize(ISvgSourceNode node)
        {
            var root = RootOf(node);
            return root.RootFontSizePx ?? FontSizeAt(root);
        }

        private static ISvgSourceNode RootOf(ISvgSourceNode node)
        {
            while (node.Parent is { } parent) node = parent;
            return node;
        }

        /// <summary>The used <c>font-size</c> of <paramref name="node"/> in user units: its own declaration against its parent's size, else its parent's; the size an inline svg inherits from its HTML parent (16px for a standalone one) with none declared.</summary>
        private static double FontSizeAt(ISvgSourceNode node)
        {
            if (_lookupCache is { } cache && node.IdentityKey is { } key)
            {
                if (cache.TryGetValue((key, FontSizeCacheName), out var known)) return double.Parse(known!, CultureInfo.InvariantCulture);

                var size = FontSizeAtCore(node);
                cache[(key, FontSizeCacheName)] = size.ToString("R", CultureInfo.InvariantCulture);
                return size;
            }

            return FontSizeAtCore(node);
        }

        // The used font size is kept beside the effective values, under a name no property has.
        private const string FontSizeCacheName = "(used font-size)";

        private static double FontSizeAtCore(ISvgSourceNode node)
        {
            var parentSize = node.Parent is { } parent ? FontSizeAt(parent) : node.InheritedFontSizePx ?? SvgValueParsers.DefaultEmPx;
            return ResolveStyledAttr(node, "font-size") is { } text
                   && SvgValueParsers.ParseLength(text, parentSize, new EmBasis(parentSize, RootOf(node).RootFontSizePx ?? parentSize)) is { } size
                ? size
                : parentSize;
        }

        /// <summary>A length basis with only the em sizes known: the measured units take the spec's fallback ratios.</summary>
        private sealed class EmBasis(double emPx, double rootEmPx) : ISvgLengthBasis
        {
            public double EmPx => emPx;

            public double RootEmPx => rootEmPx;

            public double GetRatio(FontMetric metric, bool rootElement) => FontMetricRatios.Approximate(metric);
        }

        private static string? InheritedOrInitialValue(ISvgSourceNode node, string name) =>
            IsInheritedProperty(name) && node.Parent is { } parent ? ResolveEffectiveValue(parent, name) : AnimatedInitialValue(node, name);

        /// <summary>
        /// The value an element declares for <paramref name="name"/>, with <c>initial</c> replaced by the property's initial value rather than left to be read as an
        /// invalid value, which would leave the inherited one: <c>TrySet</c> and the keyword tables reject a CSS-wide keyword.
        /// </summary>
        private static string? DeclaredOrInitial(ISvgSourceNode node, string name)
        {
            var text = ResolveStyledAttr(node, name, name is "letter-spacing" or "word-spacing" ? IsSpacingValue : null);
            return text is not null && text.Trim().Equals("initial", StringComparison.OrdinalIgnoreCase) ? SvgPropertyRegistry.GetInitialValue(name) : text;
        }

        // What the initial keyword stands for: the property's initial value, which for font-size is the CSS medium (16px), not the size an element inherits.
        private static string? InitialKeywordValue(string name) =>
            name.Equals("font-size", StringComparison.OrdinalIgnoreCase) ? string.Create(CultureInfo.InvariantCulture, $"{SvgValueParsers.DefaultEmPx}px") : SvgPropertyRegistry.GetInitialValue(name);

        // What an animation starts from when nothing above the element gives the property a value: the registry's initial value, except font-size, which is the size the svg
        // inherits from its HTML parent (the resting text size for a standalone one) - font-size is inherited, and the initial keyword is InitialKeywordValue's.
        private static string? AnimatedInitialValue(ISvgSourceNode node, string name) =>
            name.Equals("font-size", StringComparison.OrdinalIgnoreCase) ? string.Create(CultureInfo.InvariantCulture, $"{RootOf(node).InheritedFontSizePx ?? FontContext.Default.Size}px")
            : SvgPropertyRegistry.GetInitialValue(name);

        // The SVG properties that are inherited (css-properties.json, "inherited": true, beside the HTML ones in CssDefaults.InheritedProperties).
        private static readonly HashSet<string> InheritedSvgProperties = [with(StringComparer.OrdinalIgnoreCase),
            "fill", "stroke", "stroke-width", "stroke-miterlimit", "stroke-dashoffset", "stroke-dasharray", "fill-rule", "fill-opacity",
            "stroke-opacity", "stroke-linecap", "stroke-linejoin", "color",
        ];

        private static bool IsInheritedProperty(string name) => InheritedSvgProperties.Contains(name) || CssDefaults.InheritedProperties.Contains(name);

        private static string? ResolveDeclaredAttr(ISvgSourceNode node, string name, Func<string, bool>? isValid)
        {
            // Precedence (highest to lowest): inline style="" attribute > matched author-stylesheet rules
            // (full CSS engine: combinators/attr/pseudo selectors, specificity, var()) > presentation
            // attribute. The matched-rule tier comes from the document/SVG-local CssData (see the source
            // node's GetMatchedCssDeclarations), replacing the former SVG-local mini stylesheet.
            //
            // The first tier that DECLARES the property is the cascade winner and is authoritative: if its
            // var() is guaranteed-invalid the declaration is invalid at computed-value time (CSS Custom
            // Properties 1 §3) — it still wins, so this returns null and the caller computes the property to
            // its inherited/initial value, rather than the cascade rolling back to a lower-priority tier.
            var styleDeclarations = SvgValueParsers.ParseStyleDeclarations(node.GetAttribute("style"), out var importantInline);
            var matched = node.GetMatchedCssDeclarations();

            // An !important rule beats an inline declaration that is not itself important (CSS Cascade 4, section 6.1).
            var ruleWins = styleDeclarations.ContainsKey(name) && matched is not null && matched.ContainsKey(name)
                && importantInline?.Contains(name) != true && node.IsMatchedCssDeclarationImportant(name);

            // A declaration that is not a valid value for the property is dropped at parse time, so the next tier answers instead
            // (CSS Cascade 4, section 4.2). A value that still holds var() can only be judged once substituted, as the null case below.
            if (!ruleWins && styleDeclarations.TryGetValue(name, out var styleValue))
            {
                var resolvedStyle = node.ResolveVar(styleValue);
                if (resolvedStyle is null || isValid is null || isValid(resolvedStyle))
                    return resolvedStyle; // null (guaranteed-invalid) → inherited/initial, no fall-through
            }

            if (matched is not null && matched.TryGetValue(name, out var matchedValue))
                return matchedValue; // present (incl. null = invalid at computed-value time) → authoritative

            // A vendor-prefixed property (-webkit-text-stroke) cannot be written as a presentation attribute - an XML name never starts with '-'.
            var attribute = name[0] == '-' ? null : node.GetAttribute(name);

            // A text shorthand (font / font-variant / text-decoration) in style="" or as a presentation attribute sets this longhand
            // too (the matched-rule tier above is already expanded by the CSS-OM). Shorthands only matter when nothing more specific
            // declared the longhand, and the longhand's own presentation attribute sits below a style="" shorthand.
            foreach (var shorthand in SvgTextShorthands.ShorthandsOf(name))
            {
                if (styleDeclarations.TryGetValue(shorthand, out var shorthandStyle))
                {
                    var resolved = node.ResolveVar(shorthandStyle);
                    return resolved is null ? null : SvgTextShorthands.Expand(shorthand, resolved, name) ?? attribute;
                }
            }

            if (attribute is not null)
                return attribute;

            foreach (var shorthand in SvgTextShorthands.ShorthandsOf(name))
            {
                var shorthandAttribute = shorthand[0] == '-' ? null : node.GetAttribute(shorthand);
                if (shorthandAttribute is not null && SvgTextShorthands.Expand(shorthand, shorthandAttribute, name) is { } expanded)
                    return expanded;
            }

            return null;
        }

        /// <summary>
        /// Resolves an element's own declared font properties (font-family/font-size/font-weight/
        /// font-style, via <see cref="ResolveStyledAttr"/>) layered over the <paramref name="inherited"/>
        /// context, honoring the literal <c>inherit</c> keyword. Cheap - it produces resolved values only
        /// (no <see cref="Font"/>); a text run realizes the actual font from the result. Used both to
        /// propagate the font context through container elements and to resolve a text run's own font.
        /// </summary>
        private FontContext ComputeFontContext(ISvgSourceNode node, FontContext inherited)
        {
            var familyAttr = ResolveStyledAttr(node, "font-family");
            var family = string.IsNullOrWhiteSpace(familyAttr) || familyAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.Family
                : NormalizeFamilyList(familyAttr);

            var declaredSize = ResolveFontSize(ResolveStyledAttr(node, "font-size"), inherited);
            var size = Math.Max(0, declaredSize ?? inherited.Size);

            var weightAttr = ResolveStyledAttr(node, "font-weight");
            var weight = ResolveNumericWeight(weightAttr, inherited.Weight);
            var bold = weightAttr switch
            {
                null => inherited.Bold,
                _ when weightAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase) => inherited.Bold,
                _ when weightAttr.Equals("bold", StringComparison.OrdinalIgnoreCase) || weightAttr.Equals("bolder", StringComparison.OrdinalIgnoreCase) => true,
                _ when int.TryParse(weightAttr, out var weightValue) => weightValue >= 700,
                _ => false,
            };

            var styleAttr = ResolveStyledAttr(node, "font-style");
            var italic = styleAttr is null || styleAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.Italic
                : styleAttr.Trim().StartsWith("italic", StringComparison.OrdinalIgnoreCase) || styleAttr.Trim().StartsWith("oblique", StringComparison.OrdinalIgnoreCase);
            var obliqueSkew = styleAttr is null || styleAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.ObliqueSkewSinus
                : FontObliqueAngleResolver.ResolveSkewSinus(styleAttr.Trim().ToLowerInvariant());

            var stretchAttr = ResolveStyledAttr(node, "font-stretch");
            var stretch = stretchAttr is null || stretchAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.Stretch
                : Html.Utils.FontStretchResolver.Resolve(stretchAttr.Trim());

            // letter-spacing/word-spacing's em/ex resolve against THIS element's own font-size (the
            // just-computed `size` above), unlike font-size's own em/ex (which resolve against the
            // PARENT's) - see ResolveSpacingLength's own remarks.
            var ownFont = inherited with { Family = family, Size = size, Bold = bold, Italic = italic, Stretch = stretch, SizeDeclared = inherited.SizeDeclared || declaredSize is not null };
            var letterSpacing = ResolveSpacingLength(DeclaredOrInitial(node, "letter-spacing"), ownFont, inherited.LetterSpacing);
            var wordSpacing = ResolveSpacingLength(DeclaredOrInitial(node, "word-spacing"), ownFont, inherited.WordSpacing);

            var textTransformAttr = ResolveStyledAttr(node, "text-transform");
            var textTransform = textTransformAttr is null || textTransformAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.TextTransform
                : Map.TextTransforms.GetValueOrDefault(textTransformAttr.Trim(), inherited.TextTransform);

            // font-variant-*/font-kerning are plain CSS keyword grammars (unlike font-feature-settings
            // just below, whose quoted OpenType tag literal is genuinely case-sensitive per spec and must
            // NOT be folded) - lowercase before resolving so a presentation attribute's raw, unnormalized
            // case (e.g. font-kerning="NONE") matches the resolvers' keyword constants the same way a
            // CSS-cascade-tokenized value would for HTML.
            var ligaturesAttr = ResolveStyledAttr(node, "font-variant-ligatures");
            var ligatures = ligaturesAttr is null || ligaturesAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.Ligatures
                : TextShapingFeatureResolver.ResolveLigatures(ligaturesAttr.Trim().ToLowerInvariant());

            var ligaturesNormal = ligaturesAttr is null || ligaturesAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.LigaturesNormal
                : ligaturesAttr.Trim().Equals("normal", StringComparison.OrdinalIgnoreCase);

            var capsAttr = ResolveStyledAttr(node, "font-variant-caps");
            var capsRequested = capsAttr is null || capsAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.CapsRequested
                : TextShapingFeatureResolver.ResolveCapsRequested(capsAttr.Trim().ToLowerInvariant());

            var positionAttr = ResolveStyledAttr(node, "font-variant-position");
            var positionRequested = positionAttr is null || positionAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.PositionRequested
                : TextShapingFeatureResolver.ResolvePositionRequested(positionAttr.Trim().ToLowerInvariant());

            var numericAttr = ResolveStyledAttr(node, "font-variant-numeric");
            var numeric = numericAttr is null || numericAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.Numeric
                : TextShapingFeatureResolver.ResolveNumeric(numericAttr.Trim().ToLowerInvariant());

            var eastAsianAttr = ResolveStyledAttr(node, "font-variant-east-asian");
            var eastAsian = eastAsianAttr is null || eastAsianAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.EastAsian
                : TextShapingFeatureResolver.ResolveEastAsian(eastAsianAttr.Trim().ToLowerInvariant());

            var featureSettingsAttr = ResolveStyledAttr(node, "font-feature-settings");
            var featureSettings = featureSettingsAttr is null || featureSettingsAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.FeatureSettings
                : TextShapingFeatureResolver.ResolveFeatureSettings(featureSettingsAttr.Trim());

            var kerningAttr = ResolveStyledAttr(node, "font-kerning");
            var kerning = kerningAttr is null || kerningAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.Kerning
                : TextShapingFeatureResolver.ResolveKerning(kerningAttr.Trim().ToLowerInvariant());
            var kerningAuto = kerningAttr is null || kerningAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.KerningAuto
                : kerningAttr.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase);

            // text-rendering: optimizeSpeed turns kerning and the optional ligatures off where the font-* properties were left at their initial values
            // (applied where the run's shaping settings are built); every other keyword changes nothing for PDF output.
            var textRenderingAttr = ResolveStyledAttr(node, "text-rendering")?.Trim().ToLowerInvariant();
            var optimizeSpeed = textRenderingAttr switch
            {
                null or "" or "inherit" => inherited.OptimizeSpeed,
                "optimizespeed" => true,
                "auto" or "optimizelegibility" or "geometricprecision" => false,
                _ => inherited.OptimizeSpeed,
            };

            // font-language-override: normal resets, a valid string selects that OpenType language system, an invalid value is ignored.
            var languageOverrideAttr = ResolveStyledAttr(node, "font-language-override")?.Trim();
            var languageSystemTag = inherited.LanguageSystemTag;
            if (!string.IsNullOrEmpty(languageOverrideAttr) && !languageOverrideAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            {
                if (languageOverrideAttr.Equals("normal", StringComparison.OrdinalIgnoreCase))
                    languageSystemTag = null;
                else if (FontLanguageOverrideGrammar.Resolve(languageOverrideAttr) is { } overrideTag)
                    languageSystemTag = overrideTag;
            }

            // -webkit-text-stroke (and its width/colour longhands): inherited; the colour travels as authored text and is parsed as a paint where the run is built.
            var strokeWidthAttr = ResolveStyledAttr(node, "-webkit-text-stroke-width");
            var textStrokeWidth = Math.Max(0, ResolveSpacingLength(strokeWidthAttr, ownFont, inherited.TextStrokeWidth));
            var strokeColorAttr = ResolveStyledAttr(node, "-webkit-text-stroke-color");
            var textStrokeColor = string.IsNullOrWhiteSpace(strokeColorAttr) || strokeColorAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.TextStrokeColor
                : strokeColorAttr.Trim();

            // The remaining font properties are all inherited keyword/string grammars that the HTML resolvers
            // (FontVariantAlternatesResolver, FontPaletteResolver, FontVariationSettingsResolver) interpret
            // later, once the run's used font is known - so only the raw cascaded text travels in the context.
            var paletteAttr = ResolveStyledAttr(node, "font-palette");
            var fontPalette = string.IsNullOrWhiteSpace(paletteAttr) || paletteAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.FontPalette
                : paletteAttr.Trim();

            var alternatesAttr = ResolveStyledAttr(node, "font-variant-alternates");
            var alternates = string.IsNullOrWhiteSpace(alternatesAttr) || alternatesAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.FontVariantAlternates
                : alternatesAttr.Trim();

            var emojiAttr = ResolveStyledAttr(node, "font-variant-emoji")?.Trim().ToLowerInvariant();
            var emoji = emojiAttr switch
            {
                null or "inherit" or "" => inherited.Emoji,
                "text" => EmojiMode.Text,
                "emoji" => EmojiMode.Emoji,
                "unicode" => EmojiMode.Unicode,
                _ => EmojiMode.Normal,
            };

            var variationAttr = ResolveStyledAttr(node, "font-variation-settings");
            var variationSettings = string.IsNullOrWhiteSpace(variationAttr) || variationAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.VariationSettings
                : variationAttr.Trim();

            var opticalAttr = ResolveStyledAttr(node, "font-optical-sizing")?.Trim().ToLowerInvariant();
            var opticalNone = opticalAttr switch
            {
                null or "inherit" or "" => inherited.OpticalSizingNone,
                "none" => true,
                _ => false,
            };

            var underlineOffsetAttr = ResolveStyledAttr(node, "text-underline-offset");
            var underlineOffset = string.IsNullOrWhiteSpace(underlineOffsetAttr) || underlineOffsetAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.UnderlineOffset
                : underlineOffsetAttr.Trim();

            var underlinePositionAttr = ResolveStyledAttr(node, "text-underline-position")?.Trim().ToLowerInvariant();
            var underlinePosition = string.IsNullOrEmpty(underlinePositionAttr) || underlinePositionAttr == "inherit"
                ? inherited.UnderlinePosition
                : underlinePositionAttr;

            var skipInkAttr = ResolveStyledAttr(node, "text-decoration-skip-ink")?.Trim().ToLowerInvariant();
            var skipInk = skipInkAttr is "auto" or "none" or "all" ? skipInkAttr : inherited.SkipInk;

            var textShadowAttr = ResolveStyledAttr(node, "text-shadow");
            var textShadow = string.IsNullOrWhiteSpace(textShadowAttr) || textShadowAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.TextShadow
                : textShadowAttr.Trim();

            var paintOrderAttr = ResolveStyledAttr(node, "paint-order");
            var paintOrder = string.IsNullOrWhiteSpace(paintOrderAttr) || paintOrderAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.PaintOrder
                : paintOrderAttr.Trim().ToLowerInvariant();

            // Whitespace handling. SVG 1.1's xml:space="preserve" and the CSS white-space values that preserve spaces (pre, pre-wrap, break-spaces)
            // keep every space; newlines and tabs become spaces, since SVG text does not wrap or break lines of its own accord (a tab becomes
            // tab-size spaces under white-space, one under xml:space). PreservedTabSpaces is 0 when whitespace collapses.
            var tabSizeAttr = ResolveStyledAttr(node, "tab-size")?.Trim();
            var tabSize = int.TryParse(tabSizeAttr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedTabSize) && parsedTabSize >= 0
                ? parsedTabSize
                : tabSizeAttr is null or "inherit" ? inherited.TabSize : 8;

            var whiteSpaceAttr = ResolveStyledAttr(node, "white-space")?.Trim().ToLowerInvariant();
            var preservedTabSpaces = whiteSpaceAttr switch
            {
                "pre" or "pre-wrap" or "break-spaces" => Math.Max(tabSize, 1),
                "normal" or "nowrap" or "pre-line" => 0,
                _ => node.GetAttribute("xml:space")?.Trim() switch
                {
                    "preserve" => 1,
                    "default" => 0,
                    _ => inherited.PreservedTabSpaces,
                },
            };

            // dominant-baseline inherits; alignment-baseline does not (read per run in BuildTextRunCore). baseline-shift does not inherit
            // either, but it is relative to the parent's baseline, so a text content element's shift adds to its parent's total.
            var dominantAttr = ResolveStyledAttr(node, "dominant-baseline")?.Trim().ToLowerInvariant();
            var dominantBaseline = string.IsNullOrEmpty(dominantAttr) || dominantAttr == "inherit" ? inherited.DominantBaseline : dominantAttr;

            // font-size-adjust is resolved where a glyph font is created (GetFontFor/CreateFontFallback), never into Size: em
            // resolution keeps the unadjusted size. font-synthesis (its shorthand is expanded by SvgTextShorthands) only
            // matters for weight and style here; SVG text has no small-caps or sub/superscript synthesis.
            var sizeAdjustAttr = ResolveStyledAttr(node, "font-size-adjust");
            var sizeAdjust = string.IsNullOrWhiteSpace(sizeAdjustAttr) || sizeAdjustAttr.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? inherited.SizeAdjust
                : sizeAdjustAttr.Trim();

            var noSyntheticBold = inherited.NoSyntheticBold;
            var noSyntheticItalic = inherited.NoSyntheticItalic;
            var synthesisWeightAttr = ResolveStyledAttr(node, "font-synthesis-weight")?.Trim().ToLowerInvariant();
            if (synthesisWeightAttr is "auto" or "none") noSyntheticBold = synthesisWeightAttr == "none";

            var synthesisStyleAttr = ResolveStyledAttr(node, "font-synthesis-style")?.Trim().ToLowerInvariant();
            if (synthesisStyleAttr is "auto" or "none") noSyntheticItalic = synthesisStyleAttr == "none";

            var baselineShift = inherited.BaselineShift;
            if (node.Name is "text" or "tspan" or "tref" or "textPath")
                baselineShift += ResolveBaselineShift(ResolveStyledAttr(node, "baseline-shift"), ownFont);

            // lang/xml:lang are plain XML/HTML attributes, not a CSS-styled property - read directly
            // (SVG2's own unprefixed lang first, falling back to the legacy xml:lang, same href/xlink:href
            // precedence tref/textPath already use), never through ResolveStyledAttr's style=""/matched-
            // rule tiers. Mirrors CssBox.Language's own "own value, else nearest ancestor's" resolution -
            // an empty lang="" falls through to the inherited value rather than resetting to "no language",
            // the same simplification CssBox.Language already makes.
            var langAttr = node.GetAttribute("lang") ?? node.GetAttribute("xml:lang");
            var language = string.IsNullOrEmpty(langAttr) ? inherited.Language : langAttr;

            // The wrapped-text properties (SVG 2 §11.7). They only have an effect on a <text> laid out with inline-size/shape-inside, but all inherit.
            var whiteSpace = whiteSpaceAttr is "normal" or "nowrap" or "pre" or "pre-wrap" or "pre-line" or "break-spaces" ? whiteSpaceAttr : inherited.WhiteSpace;

            var hyphensAttr = ResolveStyledAttr(node, "hyphens")?.Trim().ToLowerInvariant();
            var hyphens = hyphensAttr is "none" or "manual" or "auto" ? hyphensAttr : inherited.Hyphens;

            var lineHeightNumber = inherited.LineHeightNumber;
            var lineHeightLength = inherited.LineHeightLength;
            var lineHeightAttr = ResolveStyledAttr(node, "line-height")?.Trim().ToLowerInvariant();
            if (lineHeightAttr == "normal")
            {
                lineHeightNumber = lineHeightLength = double.NaN;
            }
            else if (!string.IsNullOrEmpty(lineHeightAttr) && lineHeightAttr != "inherit")
            {
                if (double.TryParse(lineHeightAttr, NumberStyles.Float, CultureInfo.InvariantCulture, out var factor) && factor >= 0 && double.IsFinite(factor))
                {
                    lineHeightNumber = factor;
                    lineHeightLength = double.NaN;
                }
                else if (ResolveFontRelativeLength(lineHeightAttr, ownFont) is >= 0 and var absolute)
                {
                    lineHeightNumber = double.NaN;
                    lineHeightLength = absolute;
                }
            }

            // text-indent: the first token is the length-percentage (the hanging/each-line keywords are not applied). A length is fixed here against
            // this element's own font, as an absolute px string; a percentage stays symbolic until the wrapped box's width is known.
            var textIndent = inherited.TextIndent;
            var textIndentToken = ResolveStyledAttr(node, "text-indent")?.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant();
            if (!string.IsNullOrEmpty(textIndentToken) && textIndentToken != "inherit")
            {
                if (textIndentToken.EndsWith('%') && double.TryParse(textIndentToken.AsSpan()[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                    textIndent = textIndentToken;
                else if (ResolveFontRelativeLength(textIndentToken, ownFont) is { } indentLength)
                    textIndent = indentLength.ToString("R", CultureInfo.InvariantCulture) + "px";
            }

            var textAlignAttr = ResolveStyledAttr(node, "text-align")?.Trim().ToLowerInvariant();
            var textAlign = textAlignAttr is "start" or "end" or "left" or "right" or "center" or "justify" or "match-parent" ? textAlignAttr : inherited.TextAlign;
            var textAnchor = ResolveTextAnchor(node, inherited.TextAnchor);

            return new FontContext(family, size, bold, italic, stretch, letterSpacing, wordSpacing, textTransform,
                ligatures, capsRequested, numeric, eastAsian, featureSettings, kerning, language,
                positionRequested, ownFont.SizeDeclared,
                fontPalette, alternates, emoji, variationSettings, opticalNone, weight, obliqueSkew,
                underlineOffset, underlinePosition, skipInk, textShadow, paintOrder, preservedTabSpaces, tabSize, dominantBaseline, baselineShift,
                sizeAdjust, noSyntheticBold, noSyntheticItalic, textStrokeWidth, textStrokeColor, optimizeSpeed, kerningAuto, languageSystemTag, ligaturesNormal,
                whiteSpace, hyphens, lineHeightNumber, lineHeightLength, textIndent, textAlign, textAnchor);
        }

        /// <summary>
        /// The <c>text-anchor</c> keyword of <paramref name="node"/>: its own value, else the one it inherits (SVG 2 §11.10.1 - the
        /// property is inherited, so a <c>&lt;tspan&gt;</c> aligns by its <c>&lt;text&gt;</c>'s anchor and a <c>&lt;text&gt;</c> by an
        /// ancestor's). <c>initial</c> is <c>start</c>; <c>inherit</c>, <c>unset</c> and an invalid value keep the inherited anchor.
        /// </summary>
        private static string ResolveTextAnchor(ISvgSourceNode node, string inheritedAnchor) =>
            ResolveStyledAttr(node, "text-anchor")?.Trim().ToLowerInvariant() switch
            {
                "start" => "start",
                "middle" => "middle",
                "end" => "end",
                "initial" => "start",
                _ => inheritedAnchor,
            };

        /// <summary>
        /// The CSS Fonts numeric weight (1-1000) a <c>font-weight</c> value resolves to: a number, or a keyword
        /// (<c>bolder</c>/<c>lighter</c> stepping from <paramref name="inheritedWeight"/>). Unset, <c>inherit</c> and anything
        /// unparseable keep the inherited weight.
        /// </summary>
        private static double ResolveNumericWeight(string? value, double inheritedWeight)
        {
            var t = value?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(t) || t == "inherit")
                return inheritedWeight;

            return CssValueParser.TryParseNumber(t, out _) || Map.FontWeightKeywords.ContainsKey(t)
                ? FontWeightResolver.Resolve(t, inheritedWeight)
                : inheritedWeight;
        }

        /// <summary>The encoded <c>font-variation-settings</c>/<c>font-optical-sizing</c> a font request carries (null for the initial values).</summary>
        private static string? EncodeVariations(FontContext font) =>
            FontVariationSettingsResolver.Encode(font.OpticalSizingNone ? FontOpticalSizingMode.None : FontOpticalSizingMode.Auto, font.VariationSettings);

        /// <summary>The font for <paramref name="font"/> at <paramref name="size"/>: every face-selecting property this builder tracks, in one request.</summary>
        private Font? GetFontFor(FontContext font, string family, double size)
        {
            var fontStyle = StyleFlagsFor(font);
            var variations = EncodeVariations(font);
            var resolved = FontFamilyResolver.Resolve(_renderContext, family, size, fontStyle, font.Weight, font.Stretch, font.ObliqueSkewSinus, variations);

            return ApplySizeAdjust(font, resolved, size, null,
                adjusted => FontFamilyResolver.Resolve(_renderContext, family, adjusted, fontStyle, font.Weight, font.Stretch, font.ObliqueSkewSinus, variations));
        }

        /// <summary>The style bits of a font request: bold/italic as requested, plus <c>font-synthesis-weight</c>/<c>-style: none</c>.</summary>
        private static PaintFontStyle StyleFlagsFor(FontContext font)
        {
            var fontStyle = PaintFontStyle.Regular;
            if (font.Bold) fontStyle |= PaintFontStyle.Bold;
            if (font.Italic) fontStyle |= PaintFontStyle.Italic;
            // Only when the matching style was asked for: a switch with nothing to synthesize must not split the font cache.
            if (font.NoSyntheticBold && font.Weight >= 600) fontStyle |= PaintFontStyle.NoSyntheticBold;
            if (font.NoSyntheticItalic && font.Italic) fontStyle |= PaintFontStyle.NoSyntheticItalic;
            return fontStyle;
        }

        /// <summary>
        /// <c>font-size-adjust</c> (CSS Fonts 5 §3.2): re-creates <paramref name="resolved"/> at <c>size * adjust / ratio</c>, where
        /// <c>ratio</c> is this face's own measurement of the chosen metric, so every face (primary and fallbacks alike) lands on
        /// the same aspect value. <c>from-font</c> uses <paramref name="fromFontRatio"/> (the primary face's ratio) for a fallback, and is
        /// the identity for the primary itself. Only the glyph font changes size; em resolution never sees the adjusted size.
        /// </summary>
        private Font? ApplySizeAdjust(FontContext font, Font? resolved, double size, double? fromFontRatio, Func<double, Font?> recreate)
        {
            if (resolved is null || FontSizeAdjustGrammar.Resolve(font.SizeAdjust) is not { } adjust) return resolved;

            var pixelsPerPoint = _renderContext.LayoutUnitsPerPoint;
            var ratio = FontMetricMeasurement.Ratio(resolved, FontSizeAdjustGrammar.ToFontMetric(adjust.Metric), pixelsPerPoint);
            var target = double.IsNaN(adjust.Value) ? fromFontRatio ?? ratio : adjust.Value;
            var adjustedSize = size * target / ratio;

            return adjustedSize > 0 && Math.Abs(adjustedSize - size) > 1e-9 ? recreate(adjustedSize) ?? resolved : resolved;
        }

        /// <summary>
        /// Resolves a <c>letter-spacing</c>/<c>word-spacing</c> value: <c>normal</c> is 0, relative
        /// units (<c>em</c>/<c>ex</c>/<c>rem</c>) resolve against <paramref name="ownFont"/>'s size (the
        /// current element's own resolved font-size - unlike <see cref="ResolveFontSize"/>'s em/ex,
        /// which resolve against the PARENT's, per each property's own CSS definition), absolute units
        /// defer to <see cref="SvgValueParsers.ParseLength"/>. The measured units (<c>ex</c>/<c>ch</c>/<c>cap</c>/
        /// <c>ic</c>/<c>lh</c> and the root-element variants) are read from <paramref name="ownFont"/>. Unset/
        /// <c>inherit</c>/unparseable all fall back to <paramref name="inheritedValue"/>.
        /// </summary>
        private double ResolveSpacingLength(string? value, FontContext ownFont, double inheritedValue)
        {
            var fontSize = ownFont.Size;
            if (string.IsNullOrWhiteSpace(value))
                return inheritedValue;

            var t = value.Trim();
            if (t.Equals("inherit", StringComparison.OrdinalIgnoreCase))
                return inheritedValue;
            if (t.Equals("normal", StringComparison.OrdinalIgnoreCase))
                return 0;

            static double? Number(string s) =>
                double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

            if (t.EndsWith("rem", StringComparison.OrdinalIgnoreCase))
                return Number(t[..^3]) is { } r ? r * _rootFontSize : inheritedValue;
            if (t.EndsWith("em", StringComparison.OrdinalIgnoreCase))
                return Number(t[..^2]) is { } e ? e * fontSize : inheritedValue;
            if (SvgValueParsers.TryParseMeasuredUnit(t, out var measured, out var measuredUnit))
                return SvgValueParsers.ResolveMeasuredUnit(measured, measuredUnit, new LengthBasis(this, ownFont));

            return SvgValueParsers.ParseLength(t, null, new LengthBasis(this, ownFont)) ?? inheritedValue;
        }

        /// <summary>
        /// The font a length is resolved against (<see cref="ISvgLengthBasis"/>): a <see cref="FontContext"/> - the
        /// element's own, computed on first use when built from a node - realized as an <see cref="Font"/> only when a
        /// measured unit actually asks for a measurement, then cached per metric. 1em is the context's size once any
        /// element on the way down declared a <c>font-size</c>, else the CSS initial 16px.
        /// </summary>
        private sealed class LengthBasis : ISvgLengthBasis
        {
            private readonly SvgTreeBuilder _builder;
            private readonly ISvgSourceNode? _node;
            private readonly FontContext _inherited;
            private FontContext? _font;
            private double?[]? _ratios;

            /// <summary>A basis for <paramref name="node"/>'s own font, layered over <paramref name="inherited"/>.</summary>
            public LengthBasis(SvgTreeBuilder builder, ISvgSourceNode node, FontContext inherited)
            {
                _builder = builder;
                _node = node;
                _inherited = inherited;
            }

            /// <summary>A basis for an already-resolved font.</summary>
            public LengthBasis(SvgTreeBuilder builder, FontContext font)
            {
                _builder = builder;
                _inherited = font;
                _font = font;
            }

            private FontContext Font => _font ??= _builder.ComputeFontContext(_node!, _inherited);

            public double EmPx => Font.SizeDeclared ? Font.Size : SvgValueParsers.DefaultEmPx;

            public double RootEmPx => _builder._htmlRootFontSize ?? (_builder._rootFont is { SizeDeclared: true } root ? root.Size : SvgValueParsers.DefaultEmPx);

            public double GetRatio(FontMetric metric, bool rootElement)
            {
                // Null while the root's own font is being computed, which is what keeps that from recursing.
                // An inline svg's rex/rch/rlh measure the font of the HTML root element, whose size is what RootEmPx is; a standalone SVG's root is its own <svg>.
                if (rootElement)
                    return _builder._rootNode?.GetRootFontRatio(metric) ?? _builder._rootBasis?.GetRatio(metric, false) ?? FontMetricRatios.Approximate(metric);

                _ratios ??= new double?[5];
                if (_ratios[(int)metric] is { } cached) return cached;

                var font = _builder.RealizeFont(Font);
                var pixelsPerPoint = _builder._renderContext.LayoutUnitsPerPoint;
                return (_ratios[(int)metric] = FontMetricMeasurement.Ratio(font, metric, pixelsPerPoint)).Value;
            }
        }

        /// <summary>
        /// A <c>text-decoration-thickness</c>/<c>text-underline-offset</c> length: a percentage is of the element's font size (CSS Text
        /// Decoration 4 §2.8/§3.3), anything else an ordinary SVG length. Null for <c>auto</c>, an absent value, or one that does not parse.
        /// </summary>
        private double? ResolveFontRelativeLength(string? value, FontContext font)
        {
            if (string.IsNullOrWhiteSpace(value) || value is "auto" or "from-font" or "inherit")
                return null;

            double? resolved;
            if (value.EndsWith('%'))
                resolved = double.TryParse(value.AsSpan()[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) ? percent / 100 * font.Size : null;
            else
                resolved = SvgValueParsers.ParseLength(value, null, new LengthBasis(this, font));

            // NaN and infinity are not lengths.
            return resolved is { } length && double.IsFinite(length) ? length : null;
        }

        /// <summary>
        /// Whether a <c>paint-order</c> value paints the stroke before the fill: the listed keywords come first, in order, then the
        /// ones left out in the default order fill, stroke, markers (SVG 2 §13.6). <c>normal</c>, nothing, or an invalid value is fill first.
        /// </summary>
        private static bool StrokesBeforeFill(string? paintOrder)
        {
            if (string.IsNullOrWhiteSpace(paintOrder))
                return false;

            var listed = paintOrder.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (listed.Length == 0 || listed.Any(k => k is not ("fill" or "stroke" or "markers")) || listed.Distinct().Count() != listed.Length)
                return false;

            var fill = Array.IndexOf(listed, "fill");
            var stroke = Array.IndexOf(listed, "stroke");
            if (stroke < 0)
                return false;

            // A keyword left out sorts after every listed one, with fill ahead of stroke.
            return fill < 0 || stroke < fill;
        }

        /// <summary>
        /// A <c>baseline-shift</c> in user units, positive raising the text: <c>sub</c> and <c>super</c> by a fraction of the font size, a length as given,
        /// a percentage of the font size. <c>baseline</c>, absent or invalid is no shift.
        /// </summary>
        private double ResolveBaselineShift(string? value, FontContext font)
        {
            var t = value?.Trim().ToLowerInvariant();
            return t switch
            {
                null or "" or "baseline" or "inherit" => 0,
                "super" => font.Size * 0.33,
                "sub" => -font.Size * 0.2,
                _ when t.EndsWith('%') && double.TryParse(t.AsSpan()[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) => percent / 100 * font.Size,
                _ => SvgValueParsers.ParseLength(t, null, new LengthBasis(this, font)) ?? 0,
            };
        }

        /// <summary>Parses a <c>text-shadow</c> value into its layers with lengths resolved against <paramref name="font"/>; an invalid value or <c>none</c> is no shadow.</summary>
        private IReadOnlyList<SvgTextShadow> ParseTextShadows(string? value, FontContext font)
        {
            if (string.IsNullOrWhiteSpace(value))
                return [];

            List<TextShadowGrammar.ShadowLayer>? layers;
            using (var pooledTokens = CssValueParser.GetCssTokensPooled(value))
            {
                List<Token> tokens = pooledTokens;
                layers = TextShadowGrammar.TryParse(tokens);
            }

            if (layers is not { Count: > 0 })
                return [];

            var basis = new LengthBasis(this, font);
            var parser = new CssValueParser(_renderContext);
            var result = new List<SvgTextShadow>(layers.Count);
            foreach (var layer in layers)
            {
                var color = string.IsNullOrEmpty(layer.Color) || layer.Color.Equals("currentColor", StringComparison.OrdinalIgnoreCase)
                    ? (PaintColor?)null
                    : parser.GetActualColor(layer.Color);
                result.Add(new SvgTextShadow(
                    SvgValueParsers.ParseLength(layer.OffsetX, null, basis) ?? 0,
                    SvgValueParsers.ParseLength(layer.OffsetY, null, basis) ?? 0,
                    Math.Max(0, SvgValueParsers.ParseLength(layer.Blur, null, basis) ?? 0),
                    color));
            }

            return result;
        }

        /// <summary>The authored <c>font-family</c> list with each family's whitespace and quotes removed, rejoined with <c>, </c>.</summary>
        private static string NormalizeFamilyList(string value)
        {
            var families = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = 0; i < families.Length; i++)
                families[i] = families[i].Trim('\'', '"').Trim();
            return string.Join(", ", families.Where(f => f.Length > 0));
        }

        /// <summary>The first family of a normalized <c>font-family</c> list - the one a <c>@font-palette-values</c>/<c>@font-feature-values</c> rule is matched against.</summary>
        private static string FirstFamily(string familyList)
        {
            var comma = familyList.IndexOf(',');
            return comma < 0 ? familyList : familyList[..comma];
        }

        /// <summary>
        /// The per-character font choice for a run: <paramref name="primary"/> when it has a glyph for the character, else the first
        /// family of the authored list that covers it, else a system fallback - the same "first available font that can render this
        /// character" rule HTML text uses (<see cref="FontFamilyResolver"/>). Whitespace and control characters never leave the primary
        /// font. Results are memoised per character.
        /// </summary>
        private Func<System.Text.Rune, Font> CreateFontFallback(FontContext font, Font primary)
        {
            var cache = new Dictionary<int, Font>();
            // The resolver may hand back a distinct Font instance for the same face per character; one instance per face keeps the
            // renderer's reference comparison ("same font as the previous glyph") meaningful, so a run in one fallback font stays one batch.
            var faces = new Dictionary<string, Font> { [primary.FaceKey] = primary };
            var fontStyle = StyleFlagsFor(font);
            var variations = EncodeVariations(font);
            var baseSize = Math.Max(font.Size, 1);
            var pixelsPerPoint = _renderContext.LayoutUnitsPerPoint;
            double? primaryRatio = FontSizeAdjustGrammar.Resolve(font.SizeAdjust) is { } primaryAdjust
                ? FontMetricMeasurement.Ratio(primary, FontSizeAdjustGrammar.ToFontMetric(primaryAdjust.Metric), pixelsPerPoint)
                : null;

            return rune =>
            {
                if (System.Text.Rune.IsWhiteSpace(rune) || System.Text.Rune.IsControl(rune) || primary.HasGlyph(rune))
                    return primary;

                if (cache.TryGetValue(rune.Value, out var cached))
                    return cached;

                // Each fallback face is adjusted on its own (the per-face ratio), starting from the unadjusted size.
                var fallback = FontFamilyResolver.Resolve(_renderContext, font.Family, baseSize, fontStyle, rune, font.Weight, font.Stretch,
                    font.ObliqueSkewSinus, PeachDrawing.Text.Unicode.EmojiPresentation.NoPreference, variations);
                fallback = ApplySizeAdjust(font, fallback, baseSize, primaryRatio,
                    adjusted => FontFamilyResolver.Resolve(_renderContext, font.Family, adjusted, fontStyle, rune, font.Weight, font.Stretch,
                        font.ObliqueSkewSinus, PeachDrawing.Text.Unicode.EmojiPresentation.NoPreference, variations)) ?? primary;
                if (!faces.TryGetValue(fallback.FaceKey, out var canonical))
                    faces[fallback.FaceKey] = canonical = fallback;
                return cache[rune.Value] = canonical;
            };
        }

        /// <summary>Realizes <paramref name="font"/> the way a text run does, so a measurement is taken from the very face the run would use.</summary>
        private Font? RealizeFont(FontContext font)
        {
            var size = Math.Max(font.Size, 1);
            return GetFontFor(font, font.Family, size)
                   ?? GetFontFor(font, Html.Utils.DefaultFontResolver.DefaultFont, size);
        }

        private const double RelativeFontSizeRatio = 1.2;

        private static readonly Dictionary<string, double> AbsoluteFontSizes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["xx-small"] = 9, ["x-small"] = 10, ["small"] = 13, ["medium"] = 16,
            ["large"] = 18, ["x-large"] = 24, ["xx-large"] = 32, ["xxx-large"] = 48,
        };

        /// <summary>
        /// Resolves a <c>font-size</c> value in the same unit domain the rest of the text pipeline uses.
        /// Relative units resolve against the real inherited size: <c>em</c>/<c>%</c> against
        /// <paramref name="parent"/>'s size (the parent's used font-size), the measured units (<c>ex</c>/<c>ch</c>/...) from its font,, <c>rem</c> against the root's
        /// (<see cref="_rootFontSize"/>). Absolute units (<c>pt</c>/<c>px</c>/<c>pc</c>/<c>in</c>/<c>cm</c>/
        /// <c>mm</c>), a unitless number, and <c>calc()</c> defer to <see cref="SvgValueParsers.ParseLength"/>.
        /// Returns null for a missing/unparseable value (caller falls back to the inherited size).
        /// </summary>
        private double? ResolveFontSize(string? value, FontContext parent)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            var parentSize = parent.Size;

            var t = value.Trim();

            // font-size is inherited, so unset is inherit; initial is the medium keyword, not the size inherited from the parent.
            if (t.Equals("inherit", StringComparison.OrdinalIgnoreCase) || t.Equals("unset", StringComparison.OrdinalIgnoreCase))
                return parentSize;
            if (t.Equals("initial", StringComparison.OrdinalIgnoreCase))
                return SvgValueParsers.DefaultEmPx;

            // The absolute-size keywords are a fixed table off the 16px medium (CSS Fonts 4 section 2.5); smaller/larger step the parent's size by 1.2.
            if (AbsoluteFontSizes.TryGetValue(t, out var keywordSize))
                return keywordSize;
            if (t.Equals("smaller", StringComparison.OrdinalIgnoreCase))
                return parentSize / RelativeFontSizeRatio;
            if (t.Equals("larger", StringComparison.OrdinalIgnoreCase))
                return parentSize * RelativeFontSizeRatio;

            static double? Number(string s) =>
                double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

            if (t.EndsWith("rem", StringComparison.OrdinalIgnoreCase))
                return Number(t[..^3]) is { } r ? r * _rootFontSize : null;
            if (t.EndsWith("em", StringComparison.OrdinalIgnoreCase))
                return Number(t[..^2]) is { } e ? e * parentSize : null;
            // ex/ch/cap/ic/lh (and the root-element variants): measured from the PARENT's font, since this element's
            // own is what is being computed (CSS Values 4 §6.1.1); em is the parent's size, rem the root's.
            if (SvgValueParsers.TryParseMeasuredUnit(t, out var measured, out var measuredUnit))
                return SvgValueParsers.ResolveMeasuredUnit(measured, measuredUnit,
                    new LengthBasis(this, parent with { SizeDeclared = true }));
            if (t.EndsWith('%'))
                return Number(t[..^1]) is { } p ? p / 100.0 * parentSize : null;

            // Absolute units / unitless / calc(). A '%' inside a calc resolves against the parent size.
            return SvgValueParsers.ParseLength(t, parentSize, new LengthBasis(this, parent with { SizeDeclared = true }));
        }

        /// <summary>
        /// Builds one text run - shared by <c>&lt;text&gt;</c> (the subtree root) and its
        /// <c>&lt;tspan&gt;</c>/<c>&lt;tref&gt;</c>/<c>&lt;textPath&gt;</c> children (see
        /// <see cref="SvgTextElement"/>). <paramref name="fontContext"/> is this run's inherited font
        /// context (from any ancestor - see <see cref="FontContext"/>). <paramref name="state"/> collapses
        /// whitespace across the whole <c>&lt;text&gt;</c> subtree as one unit (SVG 1.1 §10.15): it is
        /// created fresh per top-level <c>&lt;text&gt;</c> and shared with every descendant run.
        /// </summary>
        private SvgTextElement BuildTextRun(ISvgSourceNode node, InheritedPaint inherited, FontContext fontContext, TextWhitespaceState state)
        {
            // BuildElement scopes a top-level <text>; a nested run (<tspan>/<tref>/<textPath>) reaches here by
            // recursion instead, and its x/y/dx/dy and stroke lengths are relative to its own font-size.
            var outer = _lengthBasis;
            _lengthBasis = new LengthBasis(this, node, fontContext);
            try
            {
                return BuildTextRunCore(node, inherited, fontContext, state);
            }
            finally
            {
                _lengthBasis = outer;
            }
        }

        private SvgTextElement BuildTextRunCore(ISvgSourceNode node, InheritedPaint inherited, FontContext fontContext, TextWhitespaceState state)
        {
            // A display: contents tspan or textPath adds only its characters to the text it is in: the position and rotation
            // lists that would restart a chunk or move them are part of the box it no longer has.
            var stripped = IsDisplayContents(node);
            var xAttr = stripped ? null : node.GetAttribute("x");
            var yAttr = stripped ? null : node.GetAttribute("y");
            var xList = SvgValueParsers.ParseLengthList(xAttr, _viewportWidth, _lengthBasis);
            var yList = SvgValueParsers.ParseLengthList(yAttr, _viewportHeight, _lengthBasis);
            var dxList = SvgValueParsers.ParseLengthList(stripped ? null : node.GetAttribute("dx"), _viewportWidth, _lengthBasis);
            var dyList = SvgValueParsers.ParseLengthList(stripped ? null : node.GetAttribute("dy"), _viewportHeight, _lengthBasis);
            var rotateList = SvgValueParsers.ParseNumberList(stripped ? null : node.GetAttribute("rotate"));

            var run = new SvgTextElement
            {
                HasOwnX = !string.IsNullOrEmpty(xAttr),
                HasOwnY = !string.IsNullOrEmpty(yAttr),
                // The scalar X/Y/Dx/Dy/RotateDegrees are the leading list value (the whole-run/chunk origin);
                // the full per-character lists live in XList/YList/DxList/DyList/RotateList.
                X = xList is { Length: > 0 } ? xList[0] : 0,
                Y = yList is { Length: > 0 } ? yList[0] : 0,
                Dx = dxList is { Length: > 0 } ? dxList[0] : 0,
                Dy = dyList is { Length: > 0 } ? dyList[0] : 0,
                RotateDegrees = rotateList is { Length: > 0 } ? rotateList[0] : 0,
                XList = xList,
                YList = yList,
                DxList = dxList,
                DyList = dyList,
                RotateList = rotateList,
            };

            var resolved = ApplyCommon(run, node, inherited);

            run.TextAnchor = ResolveTextAnchor(node, fontContext.TextAnchor) switch
            {
                "middle" => SvgTextAnchor.Middle,
                "end" => SvgTextAnchor.End,
                _ => SvgTextAnchor.Start,
            };

            run.Direction = resolved.Direction;
            run.WritingMode = resolved.WritingMode;
            run.TextOrientation = resolved.TextOrientation;

            var unicodeBidiAttr = ResolveStyledAttr(node, "unicode-bidi")?.Trim().ToLowerInvariant();
            run.UnicodeBidi = unicodeBidiAttr switch
            {
                "embed" => "embed",
                "isolate" => "isolate",
                "bidi-override" => "bidi-override",
                "isolate-override" => "isolate-override",
                "plaintext" => "plaintext",
                _ => "normal",
            };

            var runFont = ComputeFontContext(node, fontContext);

            run.Font = GetFontFor(runFont, runFont.Family, runFont.Size)
                       ?? GetFontFor(runFont, Html.Utils.DefaultFontResolver.DefaultFont, runFont.Size);
            if (run.Font is { } primaryFont)
                run.FontFor = CreateFontFallback(runFont, primaryFont);

            // font-variant-caps is gated by the resolved font's own GSUB support (same rule
            // DerivedStyle.ActualFontVariantCaps applies for HTML) - real substitution only, no
            // small-caps synthesis fallback for SVG (a smaller, deliberately scoped gap; see
            // .claude/accepted-gaps/no-text-shaping.md).
            var resolvedCaps = runFont.CapsRequested != CapsMode.None && run.Font is { } font && font.SupportsFontVariantCaps(runFont.CapsRequested)
                ? runFont.CapsRequested
                : CapsMode.None;

            // font-variant-position is gated the same way, and for the same reason has no synthesis
            // fallback here: HTML synthesizes a sub/superscript by splitting the run onto a smaller font
            // with a shifted baseline (CssBox.AddWord), machinery SVG text runs don't share.
            var resolvedPosition = runFont.PositionRequested != SubSuperMode.None && run.Font is { } positionFont && positionFont.SupportsFontVariantPosition(runFont.PositionRequested)
                ? runFont.PositionRequested
                : SubSuperMode.None;

            run.LetterSpacing = runFont.LetterSpacing;
            run.WordSpacing = runFont.WordSpacing;
            run.ShapingFeatures = new ShapeSettings(
                runFont.OptimizeSpeed && runFont.LigaturesNormal ? LigatureSet.Required : runFont.Ligatures,
                resolvedCaps, runFont.Numeric, runFont.EastAsian,
                TextShapingFeatureResolver.ToFeatureSettings(DerivedStyle.MergeExplicitFeatures(runFont.FeatureSettings,
                    FontVariantAlternatesResolver.Resolve(runFont.FontVariantAlternates, FirstFamily(runFont.Family), _fontFeatureValues))),
                Kerning: runFont.Kerning && !(runFont.OptimizeSpeed && runFont.KerningAuto), Language: runFont.Language,
                Position: resolvedPosition, EmojiMode: runFont.Emoji, LanguageSystemTag: runFont.LanguageSystemTag);

            // -webkit-text-stroke takes the place of stroke/stroke-width for this text: a stroke centred on the glyph outlines, painted the same way.
            if (runFont.TextStrokeWidth > 0)
            {
                var strokeContext = new SvgPropertyContext(_renderContext, _contextColor, ViewportDiagonal, ResolveUrlPaintKind, _lengthBasis);
                var previousStroke = run.Stroke;
                if (SvgPropertyRegistry.TrySet(run, "stroke", string.IsNullOrWhiteSpace(runFont.TextStrokeColor) ? "currentColor" : runFont.TextStrokeColor, in strokeContext))
                    run.StrokeWidth = runFont.TextStrokeWidth;
                else
                    run.Stroke = previousStroke;
            }

            // font-palette selects among the font's CPAL palettes (a no-op for a font without any).
            run.Palette = run.Font is { } paletteFont
                ? FontPaletteResolver.Resolve(runFont.FontPalette, paletteFont, FirstFamily(runFont.Family), _fontPaletteValues)
                : null;

            // text-decoration is this run's own value only - CSS Text Decoration 3 §2 explicitly makes
            // it non-inherited (a descendant's decoration "flows across" via painting every glyph whose
            // ancestor chain requested one, not via the property inheriting).
            run.TextDecorationLine = ResolveStyledAttr(node, "text-decoration-line")?.Trim().ToLowerInvariant() ?? "none";
            run.TextDecorationStyle = ResolveStyledAttr(node, "text-decoration-style")?.Trim().ToLowerInvariant() is { } decorationStyle and not ("initial" or "inherit") ? decorationStyle : "solid";
            var decorationColorAttr = ResolveStyledAttr(node, "text-decoration-color")?.Trim();
            // A shorthand that omits the colour leaves it at its initial value: currentcolor, like an unset longhand.
            run.TextDecorationColor = !string.IsNullOrEmpty(decorationColorAttr) && !decorationColorAttr.Equals("currentColor", StringComparison.OrdinalIgnoreCase)
                && !decorationColorAttr.Equals("initial", StringComparison.OrdinalIgnoreCase) && !decorationColorAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                ? new CssValueParser(_renderContext).GetActualColor(decorationColorAttr)
                : null;

            // Decoration geometry: thickness is the decorating element's own value (not inherited); offset, position and skip-ink inherit.
            var thicknessAttr = ResolveStyledAttr(node, "text-decoration-thickness")?.Trim().ToLowerInvariant();
            run.TextDecorationThicknessFromFont = thicknessAttr == "from-font";
            // A negative thickness is invalid and falls back to auto.
            run.TextDecorationThickness = run.TextDecorationThicknessFromFont ? null : ResolveFontRelativeLength(thicknessAttr, runFont) is >= 0 and var thicknessValue ? thicknessValue : null;
            run.TextUnderlineOffset = ResolveFontRelativeLength(runFont.UnderlineOffset?.ToLowerInvariant(), runFont) ?? 0;
            run.TextUnderlinePosition = runFont.UnderlinePosition;
            run.TextDecorationSkipInk = runFont.SkipInk;

            run.TextShadows = ParseTextShadows(runFont.TextShadow, runFont);
            run.StrokeFirst = StrokesBeforeFill(runFont.PaintOrder);
            if (node.GetAttribute("textLength") is { } textLengthAttr
                && SvgValueParsers.ParseLength(textLengthAttr, _viewportWidth, new LengthBasis(this, runFont)) is { } textLength && textLength >= 0)
            {
                run.TextLength = textLength;
                run.LengthAdjust = node.GetAttribute("lengthAdjust")?.Trim() ?? "spacing";
            }

            run.WhiteSpace = runFont.WhiteSpace;
            run.Hyphens = runFont.Hyphens;
            run.TextAlign = runFont.TextAlign;
            run.LineHeight = !double.IsNaN(runFont.LineHeightLength) ? runFont.LineHeightLength
                : !double.IsNaN(runFont.LineHeightNumber) ? runFont.LineHeightNumber * runFont.Size
                : null;
            if (node.Name == "text")
            {
                ApplyAutoWrapProperties(run, node, runFont);
                state.Wrapped = run.IsAutoWrapped;
            }

            run.DominantBaseline = runFont.DominantBaseline;
            run.BaselineShift = runFont.BaselineShift;
            run.AlignmentBaseline = ResolveStyledAttr(node, "alignment-baseline")?.Trim().ToLowerInvariant() is { Length: > 0 } alignment && alignment != "inherit" ? alignment : "auto";

            var childFontContext = runFont;

            // Walk this run's loose text and child elements in document order, so text authored after a
            // child element keeps its place and whitespace collapses across the boundaries (SVG §10.15).
            foreach (var content in node.ContentNodes)
            {
                if (content.IsText)
                {
                    var transformed = ApplyTextTransform(content.Text ?? "", runFont.TextTransform, state, runFont.Language);
                    var text = state.Collapse(transformed, runFont.PreservedTabSpaces, KeepsLineBreaks(runFont.WhiteSpace));
                    if (text.Length > 0)
                        run.Content.Add(new SvgTextFragment { Text = text });
                    continue;
                }

                var child = content.Element!;

                // display: none takes the child's text out of the run - and out of the whitespace collapsing around it.
                if (IsNotRendered(child))
                    continue;

                switch (child.Name)
                {
                    case "tspan":
                    {
                        var tspanRun = BuildTextRun(child, resolved, childFontContext, state);
                        tspanRun.ParentRun = run;
                        run.Content.Add(new SvgTextSpan { Run = tspanRun });
                        break;
                    }

                    case "tref":
                    {
                        // A <tref> is required to be empty by the SVG content model, but nothing here
                        // rejects a document that violates that - so build defensively: snapshot/restore
                        // the shared whitespace-collapse/capitalize state around this call, since its
                        // return value (trefRun.Content) is unconditionally discarded below and any state
                        // the walk advanced along the way must not leak into the text that follows.
                        var stateSnapshot = state.Snapshot();
                        var trefRun = BuildTextRun(child, resolved, childFontContext, state);
                        state.Restore(stateSnapshot);
                        var href = child.GetAttribute("href") ?? child.GetAttribute("xlink:href");
                        var id = href?.TrimStart('#');
                        if (!string.IsNullOrEmpty(id) && _nodesById.TryGetValue(id, out var target))
                        {
                            // A tref's own text is the referenced element's text, collapsed as part of the
                            // same subtree stream (replacing whatever the tref element itself contained) -
                            // text-transform still applies using the <tref>'s own resolved font context.
                            trefRun.Content.Clear();
                            var trefFont = ComputeFontContext(child, childFontContext);
                            var transformed = ApplyTextTransform(target.GetTextContent(), trefFont.TextTransform, state, trefFont.Language);
                            var text = state.Collapse(transformed, trefFont.PreservedTabSpaces, KeepsLineBreaks(trefFont.WhiteSpace));
                            if (text.Length > 0)
                                trefRun.Content.Add(new SvgTextFragment { Text = text });
                        }
                        trefRun.ParentRun = run;
                        run.Content.Add(new SvgTextSpan { Run = trefRun });
                        break;
                    }

                    case "textPath":
                    {
                        var textPathRun = BuildTextRun(child, resolved, childFontContext, state);
                        var href = child.GetAttribute("href") ?? child.GetAttribute("xlink:href");
                        var id = href?.TrimStart('#');

                        // The target may be a <path> (its own d geometry) or a basic shape (converted to
                        // path geometry). A missing/invalid/empty reference leaves PathData null, so the run
                        // just renders on the ordinary straight baseline.
                        if (!IsDisplayContents(child) && !string.IsNullOrEmpty(id) && _nodesById.TryGetValue(id, out var target))
                        {
                            var pathData = target.Name == "path"
                                ? (string.IsNullOrEmpty(target.GetAttribute("d")) ? null : SvgPathDataParser.Parse(target.GetAttribute("d")))
                                : SvgShapeToPath.Convert(target);

                            if (pathData is { Count: > 0 })
                            {
                                textPathRun.PathData = pathData;
                                var (offset, isPercent) = ParseStartOffset(child.GetAttribute("startOffset"));
                                textPathRun.StartOffset = offset;
                                textPathRun.StartOffsetIsPercent = isPercent;
                                textPathRun.Side = string.Equals(child.GetAttribute("side")?.Trim(), "right", StringComparison.OrdinalIgnoreCase)
                                    ? SvgTextPathSide.Right
                                    : SvgTextPathSide.Left;
                                textPathRun.Method = string.Equals(child.GetAttribute("method")?.Trim(), "stretch", StringComparison.OrdinalIgnoreCase)
                                    ? SvgTextPathMethod.Stretch
                                    : SvgTextPathMethod.Align;
                            }
                        }

                        run.Content.Add(new SvgTextSpan { Run = textPathRun });
                        break;
                    }
                }
            }

            return run;
        }

        /// <summary>Whether a <c>white-space</c> value keeps segment (line feed) breaks as hard line breaks.</summary>
        private static bool KeepsLineBreaks(string whiteSpace) => whiteSpace is "pre" or "pre-wrap" or "pre-line" or "break-spaces";

        /// <summary>
        /// Reads the properties that turn a <c>&lt;text&gt;</c> into auto-wrapped text (SVG 2 §11.7): <c>inline-size</c> (the width of the line box),
        /// <c>shape-inside</c> and <c>shape-subtract</c> (basic shapes in user space; a shape that is set takes the place of <c>inline-size</c>), and the
        /// <c>text-indent</c> that applies to the first line.
        /// </summary>
        private void ApplyAutoWrapProperties(SvgTextElement run, ISvgSourceNode node, FontContext font)
        {
            var basis = new LengthBasis(this, font);

            var inlineSizeAttr = ResolveStyledAttr(node, "inline-size")?.Trim();
            if (!string.IsNullOrEmpty(inlineSizeAttr) && !inlineSizeAttr.Equals("auto", StringComparison.OrdinalIgnoreCase)
                && SvgValueParsers.ParseLength(inlineSizeAttr, _viewportWidth, basis) is { } inlineSize && inlineSize >= 0 && double.IsFinite(inlineSize))
            {
                run.InlineSize = inlineSize;
            }

            var width = _viewportWidth ?? 0;
            var height = _viewportHeight ?? 0;
            run.ShapeInside = SvgTextShapes.Parse(ResolveStyledAttr(node, "shape-inside"), width, height, basis) is { Count: 1 } inside ? inside[0] : null;
            run.ShapeSubtract = SvgTextShapes.Parse(ResolveStyledAttr(node, "shape-subtract"), width, height, basis) ?? [];

            if (font.TextIndent is { } indent)
            {
                if (indent.EndsWith('%'))
                {
                    var boxWidth = run.ShapeInside is { Length: > 0 } polygon ? polygon.Max(p => p.X) - polygon.Min(p => p.X) : run.InlineSize ?? 0;
                    run.TextIndent = double.TryParse(indent.AsSpan()[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) ? percent / 100 * boxWidth : 0;
                }
                else
                {
                    run.TextIndent = SvgValueParsers.ParseLength(indent, null, basis) ?? 0;
                }
            }
        }

        /// <summary>
        /// Applies <paramref name="transform"/> to <paramref name="raw"/> before whitespace collapsing
        /// (<see cref="TextWhitespaceState.Collapse"/> runs on the result) - <c>capitalize</c> threads
        /// its word-start tracking through <paramref name="state"/> so a word split across a
        /// <c>&lt;tspan&gt;</c>/<c>&lt;tref&gt;</c> boundary still capitalizes correctly, even when the
        /// two runs have different <c>text-transform</c> values (the shared state reflects real
        /// whitespace seen so far across the whole subtree, independent of which run is currently
        /// applying <c>capitalize</c>).
        /// </summary>
        private static string ApplyTextTransform(string raw, TextTransform transform, TextWhitespaceState state, string? language)
        {
            if (transform != TextTransform.Capitalize)
                return TextTransformer.ApplyFull(raw, transform, language, false, false, string.Empty, out _);

            // The word that ended the previous fragment continues into this one: a letter stands in for it, which is all the word
            // boundary rules need to know.
            var result = TextTransformer.ApplyFull(raw, transform, language, false, false, state.CapitalizeAtWordStart ? string.Empty : "x", out _);
            if (raw.Any(static c => !char.IsWhiteSpace(c)))
                state.CapitalizeAtWordStart = char.IsWhiteSpace(raw[^1]);
            return result;
        }

        /// <summary>
        /// Parses a <c>&lt;textPath&gt;</c> <c>startOffset</c>: a length (user units) or a percentage of
        /// the path's total length. A percentage is stored as its 0..1 fraction plus the percent flag,
        /// so the render side can resolve it against the (build-time-unknown) total path length.
        /// </summary>
        private (double Offset, bool IsPercent) ParseStartOffset(string? raw)
        {
            raw = raw?.Trim();
            if (string.IsNullOrEmpty(raw))
                return (0, false);

            if (raw.EndsWith('%'))
                return ((SvgValueParsers.ParseLength(raw[..^1], null, _lengthBasis) ?? 0) / 100.0, true);

            return (SvgValueParsers.ParseLength(raw, null, _lengthBasis) ?? 0, false);
        }

        /// <summary>
        /// SVG's default (<c>xml:space="default"</c>) whitespace collapsing (SVG 1.1 §10.15), applied
        /// across a whole <c>&lt;text&gt;</c> subtree as one unit rather than per run: one instance is
        /// created per top-level <c>&lt;text&gt;</c> and threaded through every descendant run's build, so
        /// a run of whitespace spanning a run boundary collapses to a single space (kept on the following
        /// run's leading edge) and only the whole subtree's leading/trailing whitespace is trimmed.
        /// </summary>
        private sealed class TextWhitespaceState
        {
            private bool _atStart = true;      // still trimming the whole subtree's leading whitespace
            private bool _pendingSpace;        // a whitespace run has ended; emit one space before the next glyph

            /// <summary>Cross-run <c>text-transform: capitalize</c> word-start tracking (see
            /// <see cref="ApplyTextTransform"/>) - shared across the whole subtree the same way
            /// whitespace-collapsing state is, independent of <see cref="_atStart"/>/<see cref="_pendingSpace"/>
            /// since it must reflect real whitespace seen so far even for a run that doesn't itself use
            /// <c>capitalize</c>.</summary>
            public bool CapitalizeAtWordStart = true;

            /// <summary>
            /// Whether the <c>&lt;text&gt;</c> being built is laid out in auto-wrapped line boxes (<c>inline-size</c>/<c>shape-inside</c>). Only then does a
            /// preserved line break survive as a hard break; in unwrapped text a line break is a space, as SVG text has no line boxes to break.
            /// </summary>
            public bool Wrapped;

            private bool _afterBreak;          // a preserved line break was just emitted (pre-line): spaces after it are removed

            /// <summary>
            /// Collapses one text fragment, advancing the shared cross-run state. <paramref name="keepLineBreaks"/> is set for the <c>white-space</c> values
            /// that keep segment breaks (<c>pre</c>, <c>pre-wrap</c>, <c>pre-line</c>, <c>break-spaces</c>); it has an effect only in wrapped text.
            /// </summary>
            public string Collapse(string raw, int preservedTabSpaces = 0, bool keepLineBreaks = false)
            {
                if (string.IsNullOrEmpty(raw))
                    return "";

                keepLineBreaks &= Wrapped;
                var sb = new StringBuilder(raw.Length);

                if (preservedTabSpaces > 0)
                {
                    // Preserved whitespace: nothing is trimmed or collapsed; a line break is a space (a CRLF one space) and a tab is tab-size spaces.
                    // In wrapped text a line break stays one, as a lone line feed.
                    for (var i = 0; i < raw.Length; i++)
                    {
                        var ch = raw[i];
                        if (ch == '\r' && i + 1 < raw.Length && raw[i + 1] == '\n')
                            continue;

                        if (ch == '\t')
                            sb.Append(' ', preservedTabSpaces);
                        else if (ch is '\n' or '\r')
                            sb.Append(keepLineBreaks ? '\n' : ' ');
                        else
                            sb.Append(ch);
                    }

                    if (sb.Length > 0)
                    {
                        _atStart = false;
                        _pendingSpace = false;
                    }

                    return sb.ToString();
                }

                for (var i = 0; i < raw.Length; i++)
                {
                    var ch = raw[i];

                    if (keepLineBreaks && ch is '\n' or '\r')
                    {
                        // pre-line: spaces collapse, but a segment break is kept, and the spaces around it are removed.
                        if (ch == '\r' && i + 1 < raw.Length && raw[i + 1] == '\n')
                            continue;

                        sb.Append('\n');
                        _pendingSpace = false;
                        _afterBreak = true;
                        _atStart = false;
                        continue;
                    }

                    if (char.IsWhiteSpace(ch))
                    {
                        if (!_atStart && !_afterBreak)
                            _pendingSpace = true;
                        continue;
                    }

                    if (_pendingSpace)
                    {
                        sb.Append(' ');
                        _pendingSpace = false;
                    }

                    sb.Append(ch);
                    _atStart = false;
                    _afterBreak = false;
                }

                return sb.ToString();
            }

            /// <summary>Captures the mutable collapse/capitalize state so a discarded speculative walk
            /// (see the <c>&lt;tref&gt;</c> case in <see cref="BuildTextRun"/>, where any content nodes the
            /// tref element itself carries are invalid per SVG's content model and thrown away) can be
            /// undone rather than leaking into whatever text follows in the same subtree.</summary>
            public (bool AtStart, bool PendingSpace, bool CapitalizeAtWordStart, bool AfterBreak) Snapshot() =>
                (_atStart, _pendingSpace, CapitalizeAtWordStart, _afterBreak);

            public void Restore((bool AtStart, bool PendingSpace, bool CapitalizeAtWordStart, bool AfterBreak) snapshot)
            {
                _atStart = snapshot.AtStart;
                _pendingSpace = snapshot.PendingSpace;
                CapitalizeAtWordStart = snapshot.CapitalizeAtWordStart;
                _afterBreak = snapshot.AfterBreak;
            }
        }

        private SvgMarkerElement BuildMarker(ISvgSourceNode node, InheritedPaint parentPaint, FontContext parentFont)
        {
            var orient = node.GetAttribute("orient");

            var marker = new SvgMarkerElement
            {
                RefX = SvgValueParsers.ParseLength(node.GetAttribute("refX"), null, _lengthBasis) ?? 0,
                RefY = SvgValueParsers.ParseLength(node.GetAttribute("refY"), null, _lengthBasis) ?? 0,
                MarkerWidth = SvgValueParsers.ParseLength(node.GetAttribute("markerWidth"), null, _lengthBasis) ?? 3,
                MarkerHeight = SvgValueParsers.ParseLength(node.GetAttribute("markerHeight"), null, _lengthBasis) ?? 3,
                ViewBox = SvgValueParsers.ParseViewBox(node.GetAttribute("viewBox")),
                PreserveAspectRatio = SvgValueParsers.ParsePreserveAspectRatio(node.GetAttribute("preserveAspectRatio")),
                MarkerUnitsStrokeWidth = !string.Equals(node.GetAttribute("markerUnits"), "userSpaceOnUse", StringComparison.OrdinalIgnoreCase),
                OrientAuto = string.Equals(orient, "auto", StringComparison.OrdinalIgnoreCase),
                OrientAutoStartReverse = string.Equals(orient, "auto-start-reverse", StringComparison.OrdinalIgnoreCase),
                OrientAngle = SvgValueParsers.ParseLength(orient) ?? 0,
            };

            // The context element of a marker's content is the shape the marker is drawn on, which differs for every instance: the keywords stay
            // in the tree and the renderer resolves them when it draws the marker. That holds for the <marker> element's own fill and stroke too.
            var (paint, font) = EnterDefinition(node, parentPaint with { ContextFill = SvgPaint.ContextFill, ContextStroke = SvgPaint.ContextStroke }, parentFont);

            // A shape inside the marker that inherits `marker-end: url(#thisMarker)` from an ancestor would draw the
            // marker inside itself, without end - so drop just the inherited references to this marker. A reference
            // to another marker is ordinary inheritance; a cycle through two markers is cut by the renderer's nesting cap.
            var markerId = node.GetAttribute("id");
            paint = paint with
            {
                MarkerStartRef = paint.MarkerStartRef == markerId ? null : paint.MarkerStartRef,
                MarkerMidRef = paint.MarkerMidRef == markerId ? null : paint.MarkerMidRef,
                MarkerEndRef = paint.MarkerEndRef == markerId ? null : paint.MarkerEndRef,
            };
            marker.Children.AddRange(BuildDefinitionChildren(node, paint, font));

            return marker;
        }

        /// <summary>
        /// <see cref="SvgValueParsers.ParsePaint"/> has no document context, so a <c>url(#id)</c> value
        /// always initially comes back as <see cref="SvgPaintKind.GradientRef"/> regardless of what
        /// <c>#id</c> actually names - reclassify it to <see cref="SvgPaintKind.PatternRef"/> here, now
        /// that the id registry (built by <see cref="CollectDefinitions"/>, which always runs before
        /// any element's own paint is resolved) is available.
        /// </summary>
        private SvgPaint ResolveUrlPaintKind(SvgPaint paint) =>
            paint.Kind == SvgPaintKind.GradientRef && paint.ReferenceId is { } id && _nodesById.TryGetValue(id, out var target) && target.Name == "pattern"
                ? SvgPaint.PatternRef(id)
                : paint;

        private SvgMask BuildMask(ISvgSourceNode node, InheritedPaint parentPaint, FontContext parentFont)
        {
            var isObjectBoundingBox = !string.Equals(node.GetAttribute("maskUnits"), "userSpaceOnUse", StringComparison.OrdinalIgnoreCase);
            var contentUnitsUserSpaceOnUse = !string.Equals(node.GetAttribute("maskContentUnits"), "objectBoundingBox", StringComparison.OrdinalIgnoreCase);

            var (paint, font) = EnterDefinition(node, parentPaint, parentFont);

            var defaultMask = new SvgMask();
            var mask = new SvgMask
            {
                Id = node.GetAttribute("id"),
                X = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("x"), isObjectBoundingBox, _viewportWidth, _lengthBasis) ?? defaultMask.X,
                Y = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("y"), isObjectBoundingBox, _viewportHeight, _lengthBasis) ?? defaultMask.Y,
                Width = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("width"), isObjectBoundingBox, _viewportWidth, _lengthBasis) ?? defaultMask.Width,
                Height = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("height"), isObjectBoundingBox, _viewportHeight, _lengthBasis) ?? defaultMask.Height,
                MaskUnitsUserSpaceOnUse = !isObjectBoundingBox,
                MaskContentUnitsUserSpaceOnUse = contentUnitsUserSpaceOnUse,
                Children = BuildDefinitionChildren(node, paint, font),
            };

            if (IsLinearColorInterpolation(node))
                _linearMasks.Add(mask);

            return mask;
        }

        /// <summary>Masks whose <c>color-interpolation</c> is <c>linearRGB</c>, re-colored once every gradient exists (see <see cref="LinearizeMaskContent"/>).</summary>
        private readonly List<SvgMask> _linearMasks = [];

        /// <summary>
        /// A mask's luminance is read from the content's color values (SVG 1.1 §14.4), and with <c>color-interpolation: linearRGB</c> from
        /// those values converted to linear light first. Both backends take a mask tile's luminosity from the tile's own pixels (a PDF
        /// <c>/Luminosity</c> soft mask, a raster canvas' luma weights), which a vector tile gives no chance to re-encode, so the content's
        /// colors are converted instead: a solid fill/stroke, and the stops of the gradient it references (a copy, since the original
        /// may paint elsewhere). Luminosity of the converted colors is the luminosity of the linear-light ones. A pattern or raster
        /// <c>&lt;image&gt;</c> in mask content keeps its sRGB values.
        /// </summary>
        private void LinearizeMaskContent(IEnumerable<SvgElement> elements, Dictionary<string, string> clonedGradients)
        {
            foreach (var element in elements)
            {
                element.Fill = LinearizePaint(element.Fill, clonedGradients);
                element.Stroke = LinearizePaint(element.Stroke, clonedGradients);

                switch (element)
                {
                    case SvgGroupElement group:
                        LinearizeMaskContent(group.Children, clonedGradients);
                        break;
                    case SvgNestedSvgElement nested:
                        LinearizeMaskContent(nested.Children, clonedGradients);
                        break;
                    case SvgSymbolElement symbol:
                        LinearizeMaskContent(symbol.Children, clonedGradients);
                        break;
                }
            }
        }

        private SvgPaint LinearizePaint(SvgPaint paint, Dictionary<string, string> clonedGradients)
        {
            switch (paint.Kind)
            {
                case SvgPaintKind.Solid:
                    return SvgPaint.Solid(ToLinearLight(paint.PaintColor));

                case SvgPaintKind.GradientRef when paint.ReferenceId is { } id && _document.Gradients.TryGetValue(id, out var gradient):
                    if (!clonedGradients.TryGetValue(id, out var cloneId))
                    {
                        cloneId = id + "linear-mask";
                        clonedGradients[id] = cloneId;
                        _document.Gradients[cloneId] = CloneWithLinearStops(gradient, cloneId);
                    }

                    return SvgPaint.GradientRef(cloneId);

                default:
                    return paint;
            }
        }

        private static PaintColor ToLinearLight(PaintColor color)
        {
            static int Channel(byte value)
            {
                var c = value / 255.0;
                var linear = c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
                return (int)Math.Round(linear * 255.0);
            }

            return PaintColor.FromArgb(color.A, Channel(color.R), Channel(color.G), Channel(color.B));
        }

        private static SvgGradient CloneWithLinearStops(SvgGradient gradient, string id)
        {
            var stops = gradient.Stops.Select(s => new SvgGradientStop { Offset = s.Offset, PaintColor = ToLinearLight(s.PaintColor) }).ToList();

            return gradient switch
            {
                SvgLinearGradient l => new SvgLinearGradient
                {
                    Id = id, GradientUnitsUserSpaceOnUse = l.GradientUnitsUserSpaceOnUse, GradientTransform = l.GradientTransform,
                    SpreadMethod = l.SpreadMethod, Stops = stops, X1 = l.X1, Y1 = l.Y1, X2 = l.X2, Y2 = l.Y2,
                },
                SvgRadialGradient r => new SvgRadialGradient
                {
                    Id = id, GradientUnitsUserSpaceOnUse = r.GradientUnitsUserSpaceOnUse, GradientTransform = r.GradientTransform,
                    SpreadMethod = r.SpreadMethod, Stops = stops, Cx = r.Cx, Cy = r.Cy, R = r.R, Fx = r.Fx, Fy = r.Fy,
                },
                _ => gradient,
            };
        }

        private SvgPattern BuildPattern(ISvgSourceNode node, InheritedPaint parentPaint, FontContext parentFont)
        {
            var isObjectBoundingBox = !string.Equals(node.GetAttribute("patternUnits"), "userSpaceOnUse", StringComparison.OrdinalIgnoreCase);
            var contentUnitsUserSpaceOnUse = !string.Equals(node.GetAttribute("patternContentUnits"), "objectBoundingBox", StringComparison.OrdinalIgnoreCase);

            var (paint, font) = EnterDefinition(node, parentPaint, parentFont);

            var id = node.GetAttribute("id");

            // Inheriting `fill="url(#thisPattern)"` from an ancestor into the pattern's own content would make
            // the pattern paint itself without end (browsers treat the cyclic reference as none).
            if (paint.Fill.Kind == SvgPaintKind.PatternRef && paint.Fill.ReferenceId == id)
                paint = paint with { Fill = SvgPaint.None };
            if (paint.Stroke.Kind == SvgPaintKind.PatternRef && paint.Stroke.ReferenceId == id)
                paint = paint with { Stroke = SvgPaint.None };

            var pattern = new SvgPattern
            {
                Id = id,
                X = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("x"), isObjectBoundingBox, _viewportWidth, _lengthBasis) ?? 0,
                Y = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("y"), isObjectBoundingBox, _viewportHeight, _lengthBasis) ?? 0,
                Width = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("width"), isObjectBoundingBox, _viewportWidth, _lengthBasis) ?? 0,
                Height = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("height"), isObjectBoundingBox, _viewportHeight, _lengthBasis) ?? 0,
                PatternUnitsUserSpaceOnUse = !isObjectBoundingBox,
                PatternContentUnitsUserSpaceOnUse = contentUnitsUserSpaceOnUse,
                PatternTransform = SvgTransformParser.Parse(node.GetAttribute("patternTransform"), null, allowUnits: false),
                ViewBox = SvgValueParsers.ParseViewBox(node.GetAttribute("viewBox")),
                PreserveAspectRatio = SvgValueParsers.ParsePreserveAspectRatio(node.GetAttribute("preserveAspectRatio")),
                Children = BuildDefinitionChildren(node, paint, font),
            };

            return pattern;
        }

        /// <summary>
        /// Builds a <c>&lt;filter&gt;</c> definition, or null when ANY of its primitives (or the values/
        /// operators/types they use) falls outside the supported set - a whole-filter rejection, not a
        /// partial graph, per <see cref="SvgFilter"/>'s remarks: an element referencing a rejected (or
        /// absent) filter id simply paints unfiltered. Rejected: an unknown primitive element; an
        /// feComposite operator, feColorMatrix type, feComponentTransfer type or numeric attribute that
        /// does not parse. Every input keyword (SourceGraphic/SourceAlpha/FillPaint/StrokePaint/
        /// BackgroundImage/BackgroundAlpha), <c>feImage</c> and a primitive subregion are supported, but the
        /// ones PDF has no operator for make <see cref="SvgFilter.RequiresRaster"/> true.
        /// </summary>
        private SvgFilter? BuildFilter(ISvgSourceNode node)
        {
            var isObjectBoundingBox = !string.Equals(node.GetAttribute("filterUnits"), "userSpaceOnUse", StringComparison.OrdinalIgnoreCase);
            var primitiveUnitsUserSpaceOnUse = !string.Equals(node.GetAttribute("primitiveUnits"), "objectBoundingBox", StringComparison.OrdinalIgnoreCase);

            var primitives = BuildFilterPrimitives(node, primitiveUnitsUserSpaceOnUse);
            if (primitives is null)
                return null;

            var defaultFilter = new SvgFilter();
            return new SvgFilter
            {
                Id = node.GetAttribute("id"),
                X = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("x"), isObjectBoundingBox, _viewportWidth) ?? defaultFilter.X,
                Y = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("y"), isObjectBoundingBox, _viewportHeight) ?? defaultFilter.Y,
                Width = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("width"), isObjectBoundingBox, _viewportWidth) ?? defaultFilter.Width,
                Height = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("height"), isObjectBoundingBox, _viewportHeight) ?? defaultFilter.Height,
                FilterUnitsUserSpaceOnUse = !isObjectBoundingBox,
                PrimitiveUnitsUserSpaceOnUse = primitiveUnitsUserSpaceOnUse,
                Primitives = primitives,
            };
        }

        /// <summary>Walks a <c>&lt;filter&gt;</c>'s direct children into a primitive list, or null on the first unsupported one (see <see cref="BuildFilter"/>'s remarks). A non-<c>fe*</c> child (<c>&lt;title&gt;</c>/<c>&lt;desc&gt;</c>/etc.) is skipped, not a rejection.</summary>
        private List<FilterPrimitive>? BuildFilterPrimitives(ISvgSourceNode node, bool primitiveUnitsUserSpaceOnUse)
        {
            var primitives = new List<FilterPrimitive>();
            var filterLinear = ParseColorInterpolationFilters(ResolveStyledAttr(node, "color-interpolation-filters"), true);

            foreach (var child in node.Children)
            {
                if (!child.Name.StartsWith("fe", StringComparison.Ordinal))
                    continue;

                if (BuildFilterPrimitive(child) is not { } primitive)
                    return null;

                primitive.LinearRgb = ParseColorInterpolationFilters(ResolveStyledAttr(child, "color-interpolation-filters"), filterLinear);
                primitive.ReadsReservedInput = ReadsReservedInput(child, out var readsBackdrop);
                if (readsBackdrop)
                    _document.ReadsBackdrop = true;

                primitive.Subregion = ParseSubregion(child, primitiveUnitsUserSpaceOnUse);
                primitives.Add(primitive);
            }

            return primitives;
        }

        private static bool ParseColorInterpolationFilters(string? value, bool inherited) => value?.Trim() switch
        {
            "linearRGB" => true,
            "sRGB" or "auto" => false,
            _ => inherited,
        };

        private FilterSubregion? ParseSubregion(ISvgSourceNode node, bool primitiveUnitsUserSpaceOnUse)
        {
            if (node.GetAttribute("x") is null && node.GetAttribute("y") is null &&
                node.GetAttribute("width") is null && node.GetAttribute("height") is null)
            {
                return null;
            }

            var objectBoundingBox = !primitiveUnitsUserSpaceOnUse;
            return new FilterSubregion(
                SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("x"), objectBoundingBox, _viewportWidth),
                SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("y"), objectBoundingBox, _viewportHeight),
                SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("width"), objectBoundingBox, _viewportWidth),
                SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("height"), objectBoundingBox, _viewportHeight));
        }

        private static bool IsReservedInput(string? value) =>
            value is "BackgroundImage" or "BackgroundAlpha" or "FillPaint" or "StrokePaint";

        private static bool IsBackdropInput(string? value) => value is "BackgroundImage" or "BackgroundAlpha";

        /// <summary>Whether a primitive names <c>FillPaint</c>/<c>StrokePaint</c>/<c>BackgroundImage</c>/<c>BackgroundAlpha</c> as an input, and whether one of them is a backdrop.</summary>
        private static bool ReadsReservedInput(ISvgSourceNode primitive, out bool readsBackdrop)
        {
            var reads = false;
            var backdrop = false;

            void Note(string? value)
            {
                reads |= IsReservedInput(value);
                backdrop |= IsBackdropInput(value);
            }

            Note(primitive.GetAttribute("in"));
            Note(primitive.GetAttribute("in2"));

            if (primitive.Name == "feMerge")
            {
                foreach (var child in primitive.Children)
                {
                    if (child.Name == "feMergeNode")
                        Note(child.GetAttribute("in"));
                }
            }

            readsBackdrop = backdrop;
            return reads;
        }

        private FilterPrimitive? BuildFilterPrimitive(ISvgSourceNode node) => node.Name switch
        {
            "feFlood" => BuildFeFlood(node),
            "feOffset" => BuildFeOffset(node),
            "feMerge" => BuildFeMerge(node),
            "feTile" => BuildFeTile(node),
            "feComposite" => BuildFeComposite(node),
            "feBlend" => BuildFeBlend(node),
            "feColorMatrix" => BuildFeColorMatrix(node),
            "feComponentTransfer" => BuildFeComponentTransfer(node),
            "feGaussianBlur" => BuildFeGaussianBlur(node),
            "feDropShadow" => BuildFeDropShadow(node),
            "feMorphology" => BuildFeMorphology(node),
            "feConvolveMatrix" => BuildFeConvolveMatrix(node),
            "feTurbulence" => BuildFeTurbulence(node),
            "feDisplacementMap" => BuildFeDisplacementMap(node),
            "feDiffuseLighting" => BuildFeLighting(node, specular: false),
            "feSpecularLighting" => BuildFeLighting(node, specular: true),
            "feImage" => BuildFeImage(node),
            _ => null, // anything unknown - unsupported
        };

        /// <summary>
        /// Builds an <c>feImage</c>. A <c>#id</c> href is only recorded here: filters are built while the id registry is still being
        /// collected, so the referenced element is built afterwards by <see cref="ResolveFeImageReferences"/>. Any other href is an image
        /// resolved like an <c>&lt;image&gt;</c>'s (an unresolvable one renders nothing, which leaves the primitive transparent).
        /// </summary>
        private FilterPrimitive BuildFeImage(ISvgSourceNode node)
        {
            var href = node.GetAttribute("href") ?? node.GetAttribute("xlink:href");
            var result = node.GetAttribute("result");

            if (href is { Length: > 1 } && href[0] == '#')
            {
                var feImage = new FeImage { Result = result, ReferenceId = href[1..] };
                _feImageReferences.Add(feImage);
                return feImage;
            }

            var image = new SvgImageElement { PreserveAspectRatio = SvgValueParsers.ParsePreserveAspectRatio(node.GetAttribute("preserveAspectRatio")) };
            ResolveImageHref(image, href);
            return new FeImage { Result = result, Image = image };
        }

        /// <summary>Builds the element each <c>feImage href="#id"</c> names, now that every node of the document is registered.</summary>
        private void ResolveFeImageReferences(InheritedPaint inherited, FontContext fontContext)
        {
            if (_feImageReferences.Count == 0)
                return;

            foreach (var feImage in _feImageReferences)
            {
                if (feImage.ReferenceId is not { } id || !_nodesById.TryGetValue(id, out var target) || _useDepth >= MaxUseDepth)
                    continue;

                _useDepth++;
                feImage.Target = target.Name == "symbol"
                    ? BuildSymbol(target, inherited, fontContext)
                    : BuildElement(target, inherited, fontContext);
                _useDepth--;
            }

            _feImageReferences.Clear();
        }

        private FilterPrimitive? BuildFeFlood(ISvgSourceNode node)
        {
            var inAttr = node.GetAttribute("in");
            var floodColorAttr = ResolveStyledAttr(node, "flood-color");
            var color = string.IsNullOrWhiteSpace(floodColorAttr)
                ? PaintColor.Black
                : floodColorAttr.Trim().Equals("currentColor", StringComparison.OrdinalIgnoreCase)
                    ? _contextColor
                    : new CssValueParser(_renderContext).GetActualColor(ResolveIcc(floodColorAttr)!);

            return new FeFlood
            {
                In = inAttr,
                Result = node.GetAttribute("result"),
                PaintColor = color,
                Opacity = SvgValueParsers.ParseOpacity(ResolveStyledAttr(node, "flood-opacity")),
            };
        }

        private FilterPrimitive? BuildFeOffset(ISvgSourceNode node)
        {
            var inAttr = node.GetAttribute("in");
            return new FeOffset
            {
                In = inAttr,
                Result = node.GetAttribute("result"),
                Dx = ParseFilterNumber(node.GetAttribute("dx")),
                Dy = ParseFilterNumber(node.GetAttribute("dy")),
            };
        }

        private FilterPrimitive? BuildFeMerge(ISvgSourceNode node)
        {
            var inputs = new List<string?>();

            foreach (var child in node.Children)
            {
                if (child.Name != "feMergeNode")
                    continue;

                var inAttr = child.GetAttribute("in");
                inputs.Add(inAttr);
            }

            return new FeMerge { Result = node.GetAttribute("result"), Inputs = inputs };
        }

        private FilterPrimitive? BuildFeTile(ISvgSourceNode node)
        {
            var inAttr = node.GetAttribute("in");
            return new FeTile { In = inAttr, Result = node.GetAttribute("result") };
        }

        private FilterPrimitive? BuildFeComposite(ISvgSourceNode node)
        {
            var inAttr = node.GetAttribute("in");
            var in2Attr = node.GetAttribute("in2");
            // "arithmetic" (k1*i1*i2 + k2*i1 + k3*i2 + k4) needs per-pixel computation, so it makes the whole filter a raster
            // one. Any other/unrecognized operator value is rejected rather than silently falling back to "over" (unlike
            // feBlend's mode, which does default leniently - there is no safe default here since the author's INTENDED
            // operator is unknown).
            var op = (node.GetAttribute("operator") ?? "over").Trim().ToLowerInvariant();
            if (op is not ("over" or "in" or "out" or "atop" or "xor" or "arithmetic"))
                return null;

            return new FeComposite
            {
                In = inAttr,
                In2 = in2Attr,
                Result = node.GetAttribute("result"),
                Operator = op,
                K1 = ParseFilterNumber(node.GetAttribute("k1")),
                K2 = ParseFilterNumber(node.GetAttribute("k2")),
                K3 = ParseFilterNumber(node.GetAttribute("k3")),
                K4 = ParseFilterNumber(node.GetAttribute("k4")),
            };
        }

        private FilterPrimitive? BuildFeBlend(ISvgSourceNode node)
        {
            var inAttr = node.GetAttribute("in");
            var in2Attr = node.GetAttribute("in2");
            return new FeBlend
            {
                In = inAttr,
                In2 = in2Attr,
                Result = node.GetAttribute("result"),
                Mode = ParseFeBlendMode(node.GetAttribute("mode")),
            };
        }

        /// <summary>
        /// <c>mode</c>'s keyword vocabulary is exactly <see cref="PaintBlendMode"/>'s own member set
        /// (separable + non-separable PDF 32000-1 §11.3.5 modes), so this maps 1:1 rather than through
        /// an intermediate enum - unlike CSS <c>mix-blend-mode</c> (<c>FragmentPainter</c>'s own mapping
        /// switch), which goes through the HTML-side <c>PaintBlendMode</c> enum for CSS-OM reasons that don't
        /// apply to this hand-parsed SVG attribute. An unrecognized/absent value defaults to Normal, the
        /// same lenient-fallback shape every other enumerated presentation attribute in this file uses.
        /// </summary>
        private static PaintBlendMode ParseFeBlendMode(string? value) => value?.Trim().ToLowerInvariant() switch
        {
            "multiply" => PaintBlendMode.Multiply,
            "screen" => PaintBlendMode.Screen,
            "overlay" => PaintBlendMode.Overlay,
            "darken" => PaintBlendMode.Darken,
            "lighten" => PaintBlendMode.Lighten,
            "color-dodge" => PaintBlendMode.ColorDodge,
            "color-burn" => PaintBlendMode.ColorBurn,
            "hard-light" => PaintBlendMode.HardLight,
            "soft-light" => PaintBlendMode.SoftLight,
            "difference" => PaintBlendMode.Difference,
            "exclusion" => PaintBlendMode.Exclusion,
            "hue" => PaintBlendMode.Hue,
            "saturation" => PaintBlendMode.Saturation,
            "color" => PaintBlendMode.Color,
            "luminosity" => PaintBlendMode.Luminosity,
            _ => PaintBlendMode.Normal,
        };

        private FilterPrimitive? BuildFeColorMatrix(ISvgSourceNode node)
        {
            var inAttr = node.GetAttribute("in");
            var result = node.GetAttribute("result");
            var type = (node.GetAttribute("type") ?? "matrix").Trim().ToLowerInvariant();

            if (type == "luminancetoalpha")
                return new FeColorMatrix { In = inAttr, Result = result, Matrix = ColorMatrix.Identity, IsLuminanceToAlpha = true };

            // saturate/hueRotate and any matrix with an off-diagonal term mix channels, which PDF's per-channel /TR cannot
            // express; such a matrix is built as normal and FeColorMatrix.RequiresRaster routes the filter to pixels.
            ColorMatrix matrix;
            switch (type)
            {
                case "saturate":
                    matrix = PeachBrackets.Html.Paint.FilterEffectResolver.SaturateMatrix(
                        SvgValueParsers.ParseNumberList(node.GetAttribute("values")) is { Length: > 0 } sat ? sat[0] : 1.0);
                    break;

                case "huerotate":
                    matrix = PeachBrackets.Html.Paint.FilterEffectResolver.HueRotateMatrix(
                        (SvgValueParsers.ParseNumberList(node.GetAttribute("values")) is { Length: > 0 } hue ? hue[0] : 0.0) * Math.PI / 180.0);
                    break;

                case "matrix":
                {
                    var values = SvgValueParsers.ParseNumberList(node.GetAttribute("values")) ?? SvgColorMatrixTable.Identity;
                    if (values.Length != 20)
                        return null;

                    matrix = SvgColorMatrixTable.Build(values);
                    break;
                }

                default:
                    return null;
            }

            return new FeColorMatrix { In = inAttr, Result = result, Matrix = matrix, IsLuminanceToAlpha = false };
        }

        private FilterPrimitive? BuildFeComponentTransfer(ISvgSourceNode node)
        {
            var inAttr = node.GetAttribute("in");
            var functions = new[]
            {
                ReadTransferFunction(node, "feFuncR"),
                ReadTransferFunction(node, "feFuncG"),
                ReadTransferFunction(node, "feFuncB"),
                ReadTransferFunction(node, "feFuncA"),
            };

            // Identity or linear on R/G/B and no alpha function is a per-channel affine map, which a PDF /TR can carry; anything
            // else needs the raster path and keeps the whole function list.
            var vectorRepresentable = functions[3].Kind == TransferKind.Identity;
            for (var i = 0; i < 3 && vectorRepresentable; i++)
                vectorRepresentable = functions[i].Kind is TransferKind.Identity or TransferKind.Linear;

            var linear = new Matrix4x4(
                (float)LinearSlope(functions[0]), 0, 0, 0,
                0, (float)LinearSlope(functions[1]), 0, 0,
                0, 0, (float)LinearSlope(functions[2]), 0,
                0, 0, 0, 1);
            var offset = new Vector4((float)LinearIntercept(functions[0]), (float)LinearIntercept(functions[1]), (float)LinearIntercept(functions[2]), 0f);

            return new FeComponentTransfer
            {
                In = inAttr,
                Result = node.GetAttribute("result"),
                Matrix = new ColorMatrix(linear, offset),
                Functions = vectorRepresentable ? null : functions,
            };
        }

        private static double LinearSlope(TransferFunction f) => f.Kind == TransferKind.Linear ? f.Slope : 1.0;

        private static double LinearIntercept(TransferFunction f) => f.Kind == TransferKind.Linear ? f.Intercept : 0.0;

        /// <summary>Reads one <c>feFuncR</c>/<c>feFuncG</c>/<c>feFuncB</c>/<c>feFuncA</c> child; absent or unrecognised is the identity, as the spec says.</summary>
        private static TransferFunction ReadTransferFunction(ISvgSourceNode node, string childName)
        {
            ISvgSourceNode? func = null;
            foreach (var child in node.Children)
            {
                if (child.Name == childName)
                    func = child;
            }

            if (func is null)
                return TransferFunction.Identity;

            var table = SvgValueParsers.ParseNumberList(func.GetAttribute("tableValues")) ?? [];
            return (func.GetAttribute("type") ?? "identity").Trim().ToLowerInvariant() switch
            {
                "table" when table.Length > 0 => new TransferFunction(TransferKind.Table, table, 1, 0, 1, 1, 0),
                "discrete" when table.Length > 0 => new TransferFunction(TransferKind.Discrete, table, 1, 0, 1, 1, 0),
                "linear" => new TransferFunction(TransferKind.Linear, [], ParseFilterNumber(func.GetAttribute("slope"), 1), ParseFilterNumber(func.GetAttribute("intercept"), 0), 1, 1, 0),
                "gamma" => new TransferFunction(TransferKind.Gamma, [], 1, 0,
                    ParseFilterNumber(func.GetAttribute("amplitude"), 1), ParseFilterNumber(func.GetAttribute("exponent"), 1), ParseFilterNumber(func.GetAttribute("offset"), 0)),
                _ => TransferFunction.Identity,
            };
        }

        /// <summary>The one or two numbers of a <c>number-optional-number</c> attribute; null when the text is not one or two numbers.</summary>
        private static (double First, double Second)? ParseNumberOptionalNumber(string? value, double defaultFirst, double defaultSecond)
        {
            if (string.IsNullOrWhiteSpace(value))
                return (defaultFirst, defaultSecond);

            var numbers = SvgValueParsers.ParseNumberList(value);
            return numbers is { Length: 1 } ? (numbers[0], numbers[0])
                : numbers is { Length: 2 } ? (numbers[0], numbers[1])
                : null;
        }

        private FilterPrimitive? BuildFeGaussianBlur(ISvgSourceNode node)
        {
            var inAttr = node.GetAttribute("in");
            if (ParseNumberOptionalNumber(node.GetAttribute("stdDeviation"), 0, 0) is not { } deviation)
                return null;

            return new FeGaussianBlur { In = inAttr, Result = node.GetAttribute("result"), StdDeviationX = deviation.First, StdDeviationY = deviation.Second };
        }

        private FilterPrimitive? BuildFeDropShadow(ISvgSourceNode node)
        {
            var inAttr = node.GetAttribute("in");
            if (ParseNumberOptionalNumber(node.GetAttribute("stdDeviation"), 2, 2) is not { } deviation)
                return null;

            var colorAttr = ResolveStyledAttr(node, "flood-color");
            var color = string.IsNullOrWhiteSpace(colorAttr)
                ? PaintColor.Black
                : colorAttr.Trim().Equals("currentColor", StringComparison.OrdinalIgnoreCase)
                    ? _contextColor
                    : new CssValueParser(_renderContext).GetActualColor(ResolveIcc(colorAttr)!);

            return new FeDropShadow
            {
                In = inAttr,
                Result = node.GetAttribute("result"),
                Dx = ParseFilterNumber(node.GetAttribute("dx"), 2),
                Dy = ParseFilterNumber(node.GetAttribute("dy"), 2),
                StdDeviationX = deviation.First,
                StdDeviationY = deviation.Second,
                PaintColor = color,
                Opacity = SvgValueParsers.ParseOpacity(ResolveStyledAttr(node, "flood-opacity")),
            };
        }

        private FilterPrimitive? BuildFeMorphology(ISvgSourceNode node)
        {
            var inAttr = node.GetAttribute("in");
            if (ParseNumberOptionalNumber(node.GetAttribute("radius"), 0, 0) is not { } radius)
                return null;

            return new FeMorphology
            {
                In = inAttr,
                Result = node.GetAttribute("result"),
                Dilate = string.Equals(node.GetAttribute("operator")?.Trim(), "dilate", StringComparison.OrdinalIgnoreCase),
                RadiusX = radius.First,
                RadiusY = radius.Second,
            };
        }

        private FilterPrimitive? BuildFeConvolveMatrix(ISvgSourceNode node)
        {
            var inAttr = node.GetAttribute("in");
            if (ParseNumberOptionalNumber(node.GetAttribute("order"), 3, 3) is not { } order)
                return null;

            var orderX = (int)order.First;
            var orderY = (int)order.Second;
            if (orderX < 1 || orderY < 1 || orderX != order.First || orderY != order.Second || (long)orderX * orderY > 10_000)
                return null;

            var kernel = SvgValueParsers.ParseNumberList(node.GetAttribute("kernelMatrix"));
            if (kernel is null || kernel.Length != orderX * orderY)
                return null;

            var divisor = ParseFilterNumber(node.GetAttribute("divisor"), 0);
            if (divisor == 0)
            {
                foreach (var k in kernel)
                    divisor += k;

                if (divisor == 0)
                    divisor = 1;
            }

            var targetX = node.GetAttribute("targetX") is { } tx ? (int)ParseFilterNumber(tx, orderX / 2) : orderX / 2;
            var targetY = node.GetAttribute("targetY") is { } ty ? (int)ParseFilterNumber(ty, orderY / 2) : orderY / 2;
            if (targetX < 0 || targetX >= orderX || targetY < 0 || targetY >= orderY)
                return null;

            return new FeConvolveMatrix
            {
                In = inAttr,
                Result = node.GetAttribute("result"),
                OrderX = orderX,
                OrderY = orderY,
                Kernel = kernel,
                Divisor = divisor,
                Bias = ParseFilterNumber(node.GetAttribute("bias"), 0),
                TargetX = targetX,
                TargetY = targetY,
                EdgeMode = (node.GetAttribute("edgeMode") ?? "duplicate").Trim().ToLowerInvariant() switch
                {
                    "wrap" => FilterEdgeMode.Wrap,
                    "none" => FilterEdgeMode.None,
                    _ => FilterEdgeMode.Duplicate,
                },
                PreserveAlpha = string.Equals(node.GetAttribute("preserveAlpha")?.Trim(), "true", StringComparison.OrdinalIgnoreCase),
            };
        }

        private FilterPrimitive? BuildFeTurbulence(ISvgSourceNode node)
        {
            if (ParseNumberOptionalNumber(node.GetAttribute("baseFrequency"), 0, 0) is not { } frequency ||
                frequency.First < 0 || frequency.Second < 0)
            {
                return null;
            }

            var octaves = (int)ParseFilterNumber(node.GetAttribute("numOctaves"), 1);
            return new FeTurbulence
            {
                Result = node.GetAttribute("result"),
                BaseFrequencyX = frequency.First,
                BaseFrequencyY = frequency.Second,
                NumOctaves = Math.Clamp(octaves, 0, 16),
                Seed = ParseFilterNumber(node.GetAttribute("seed"), 0),
                Stitch = string.Equals(node.GetAttribute("stitchTiles")?.Trim(), "stitch", StringComparison.OrdinalIgnoreCase),
                FractalNoise = string.Equals(node.GetAttribute("type")?.Trim(), "fractalNoise", StringComparison.OrdinalIgnoreCase),
            };
        }

        private static int ParseChannelSelector(string? value) => value?.Trim() switch
        {
            "R" => 0,
            "G" => 1,
            "B" => 2,
            _ => 3,
        };

        private FilterPrimitive? BuildFeDisplacementMap(ISvgSourceNode node)
        {
            var inAttr = node.GetAttribute("in");
            var in2Attr = node.GetAttribute("in2");
            return new FeDisplacementMap
            {
                In = inAttr,
                In2 = in2Attr,
                Result = node.GetAttribute("result"),
                Scale = ParseFilterNumber(node.GetAttribute("scale"), 0),
                XChannel = ParseChannelSelector(node.GetAttribute("xChannelSelector")),
                YChannel = ParseChannelSelector(node.GetAttribute("yChannelSelector")),
            };
        }

        private FilterPrimitive? BuildFeLighting(ISvgSourceNode node, bool specular)
        {
            var inAttr = node.GetAttribute("in");
            LightSource? light = null;
            foreach (var child in node.Children)
            {
                light = child.Name switch
                {
                    "feDistantLight" => new LightSource(LightKind.Distant,
                        ParseFilterNumber(child.GetAttribute("azimuth")), ParseFilterNumber(child.GetAttribute("elevation")),
                        0, 0, 0, 0, 0, 0, 1, null),
                    "fePointLight" => new LightSource(LightKind.Point, 0, 0,
                        ParseFilterNumber(child.GetAttribute("x")), ParseFilterNumber(child.GetAttribute("y")), ParseFilterNumber(child.GetAttribute("z")),
                        0, 0, 0, 1, null),
                    "feSpotLight" => new LightSource(LightKind.Spot, 0, 0,
                        ParseFilterNumber(child.GetAttribute("x")), ParseFilterNumber(child.GetAttribute("y")), ParseFilterNumber(child.GetAttribute("z")),
                        ParseFilterNumber(child.GetAttribute("pointsAtX")), ParseFilterNumber(child.GetAttribute("pointsAtY")), ParseFilterNumber(child.GetAttribute("pointsAtZ")),
                        ParseFilterNumber(child.GetAttribute("specularExponent"), 1),
                        child.GetAttribute("limitingConeAngle") is { } cone ? ParseFilterNumber(cone, 0) : null),
                    _ => null,
                };

                if (light is not null)
                    break;
            }

            if (light is null)
                return null;

            var colorAttr = ResolveStyledAttr(node, "lighting-color");
            var color = string.IsNullOrWhiteSpace(colorAttr)
                ? PaintColor.White
                : colorAttr.Trim().Equals("currentColor", StringComparison.OrdinalIgnoreCase)
                    ? _contextColor
                    : new CssValueParser(_renderContext).GetActualColor(ResolveIcc(colorAttr)!);

            return new FeLighting
            {
                In = inAttr,
                Result = node.GetAttribute("result"),
                Specular = specular,
                SurfaceScale = ParseFilterNumber(node.GetAttribute("surfaceScale"), 1),
                Constant = ParseFilterNumber(node.GetAttribute(specular ? "specularConstant" : "diffuseConstant"), 1),
                SpecularExponent = specular ? Math.Clamp(ParseFilterNumber(node.GetAttribute("specularExponent"), 1), 1, 128) : 1,
                LightingColor = color,
                Light = light,
            };
        }

        private static double ParseFilterNumber(string? value, double fallback = 0)
        {
            if (string.IsNullOrWhiteSpace(value))
                return fallback;

            return double.TryParse(value.AsSpan().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        }

        /// <summary>Builds the renderable children of a pure definition element (<c>&lt;pattern&gt;</c>/<c>&lt;marker&gt;</c>/<c>&lt;mask&gt;</c>/<c>&lt;clipPath&gt;</c>) - same recursion <see cref="BuildGroup"/> uses for an ordinary container, just not itself wrapped in a paintable <see cref="SvgElement"/>. <paramref name="paint"/>/<paramref name="font"/> are what the definition element's own children inherit (see <see cref="EnterDefinition"/>).</summary>
        private List<SvgElement> BuildDefinitionChildren(ISvgSourceNode node, InheritedPaint paint, FontContext font)
        {
            var children = new List<SvgElement>();

            foreach (var child in node.Children)
            {
                var element = BuildElement(child, paint, font);
                if (element is not null)
                    children.Add(element);
            }

            return children;
        }

        private SvgLinearGradient BuildLinearGradient(ISvgSourceNode node)
        {
            var isObjectBoundingBox = !IsUserSpaceOnUse(node);

            return new SvgLinearGradient
            {
                Id = node.GetAttribute("id"),
                GradientUnitsUserSpaceOnUse = !isObjectBoundingBox,
                GradientTransform = SvgTransformParser.Parse(node.GetAttribute("gradientTransform"), null, allowUnits: false),
                SpreadMethod = SvgValueParsers.ParseSpreadMethod(node.GetAttribute("spreadMethod")),
                // Spec defaults: x1/y1/y2 = 0%, x2 = 100% - expressed directly as the objectBoundingBox
                // fraction (0 or 1); the userSpaceOnUse-mode default (100% of the current viewport,
                // rather than a flat 0) is not resolved here, a minor known gap for the less common mode.
                X1 = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("x1"), isObjectBoundingBox, _viewportWidth, _lengthBasis) ?? 0,
                Y1 = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("y1"), isObjectBoundingBox, _viewportHeight, _lengthBasis) ?? 0,
                X2 = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("x2"), isObjectBoundingBox, _viewportWidth, _lengthBasis) ?? (isObjectBoundingBox ? 1.0 : 0.0),
                Y2 = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("y2"), isObjectBoundingBox, _viewportHeight, _lengthBasis) ?? 0,
                Stops = BuildStops(node),
            };
        }

        private SvgRadialGradient BuildRadialGradient(ISvgSourceNode node)
        {
            var isObjectBoundingBox = !IsUserSpaceOnUse(node);

            return new SvgRadialGradient
            {
                Id = node.GetAttribute("id"),
                GradientUnitsUserSpaceOnUse = !isObjectBoundingBox,
                GradientTransform = SvgTransformParser.Parse(node.GetAttribute("gradientTransform"), null, allowUnits: false),
                SpreadMethod = SvgValueParsers.ParseSpreadMethod(node.GetAttribute("spreadMethod")),
                // Spec defaults: cx/cy/r = 50% - expressed directly as the objectBoundingBox fraction
                // (0.5); see BuildLinearGradient's comment re: the userSpaceOnUse-mode default gap.
                Cx = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("cx"), isObjectBoundingBox, _viewportWidth, _lengthBasis) ?? (isObjectBoundingBox ? 0.5 : 0.0),
                Cy = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("cy"), isObjectBoundingBox, _viewportHeight, _lengthBasis) ?? (isObjectBoundingBox ? 0.5 : 0.0),
                R = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("r"), isObjectBoundingBox, ViewportDiagonal, _lengthBasis) ?? (isObjectBoundingBox ? 0.5 : 0.0),
                Fx = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("fx"), isObjectBoundingBox, _viewportWidth, _lengthBasis),
                Fy = SvgValueParsers.ParseGradientCoordinate(node.GetAttribute("fy"), isObjectBoundingBox, _viewportHeight, _lengthBasis),
                Stops = BuildStops(node),
            };
        }

        private static bool IsUserSpaceOnUse(ISvgSourceNode node) =>
            string.Equals(node.GetAttribute("gradientUnits"), "userSpaceOnUse", StringComparison.OrdinalIgnoreCase);

        private static bool IsStopColorValue(CssValueParser parser, string value)
        {
            var trimmed = value.Trim();
            return trimmed.Equals("currentColor", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                || parser.IsColorValid(trimmed);
        }

        private static bool IsOpacityValue(string value)
        {
            var trimmed = value.Trim();
            if (trimmed.Equals("inherit", StringComparison.OrdinalIgnoreCase))
                return true;
            var number = trimmed.EndsWith('%') ? trimmed[..^1] : trimmed;
            return double.TryParse(number, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);
        }

        /// <summary>
        /// The value <c>currentColor</c> stands for on <paramref name="element"/>: the nearest <c>color</c> declared on it, on
        /// <paramref name="container"/> (the gradient it sits in) or on that container's ancestors, else the colour of the host element.
        /// </summary>
        private PaintColor ResolveCurrentColor(ISvgSourceNode element, ISvgSourceNode container)
        {
            var parser = new CssValueParser(_renderContext);

            bool IsColor(string v) => !v.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase) && parser.IsColorValid(v.Trim());

            PaintColor? Declared(ISvgSourceNode n) =>
                ResolveStyledAttr(n, "color", IsColor) is { } value && IsColor(value) ? parser.GetActualColor(value.Trim()) : null;

            if (Declared(element) is { } own) return own;
            if (Declared(container) is { } fromContainer) return fromContainer;
            for (var i = _definitionAncestors.Length - 1; i >= 0; i--)
                if (Declared(_definitionAncestors[i]) is { } inherited)
                    return inherited;
            return _contextColor;
        }

        private List<SvgGradientStop> BuildStops(ISvgSourceNode node)
        {
            var stops = new List<SvgGradientStop>();

            foreach (var child in node.Children)
            {
                if (child.Name != "stop")
                    continue;

                var offsetAttr = child.GetAttribute("offset");
                var offset = string.IsNullOrWhiteSpace(offsetAttr) ? 0.0 : SvgValueParsers.ParseOpacity(offsetAttr);

                // Through ResolveStyledAttr, so a stylesheet rule (`stop { stop-color: ... }`) reaches a stop as it does any other element:
                // inline style="" beats a matching rule beats the presentation attribute.
                // stop-color and stop-opacity are not inherited, so `inherit` takes the gradient's own value (CSS Cascade 4, section 7.3.1).
                string? Styled(string name, Func<string, bool>? isValid = null)
                {
                    var value = ResolveStyledAttr(child, name, isValid);
                    return value is not null && value.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase) ? ResolveStyledAttr(node, name, isValid) : value;
                }

                // An inline declaration that is not a colour (or not a number) is dropped, and the rule or attribute below it answers.
                var colorParser = new CssValueParser(_renderContext);
                var stopColor = Styled("stop-color", v => IsStopColorValue(colorParser, v));
                var stopOpacity = Styled("stop-opacity", v => IsOpacityValue(v));

                // currentColor is the `color` in effect at the stop: its own, else the gradient's and its ancestors', else the host (see _contextColor).
                var color = SvgValueParsers.ParseStopColor(stopColor, stopOpacity, _renderContext, ResolveIcc, ResolveCurrentColor(child, node));

                stops.Add(new SvgGradientStop { Offset = offset, PaintColor = color });
            }

            // Defensive: stop offsets must be monotonically non-decreasing per spec.
            var ordered = stops.OrderBy(s => s.Offset).ToList();
            return IsLinearColorInterpolation(node) ? ExpandLinearLight(ordered) : ordered;
        }
    }
}
