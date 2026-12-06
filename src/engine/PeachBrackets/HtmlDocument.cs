using PeachBrackets.Accessibility;
using PeachBrackets.Annotations;
using PeachBrackets.Building;
using PeachBrackets.Css;
using PeachBrackets.Html;
using PeachBrackets.Html.Annotations;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Fragments;
using PeachBrackets.Html.Utils;
using PeachBrackets.Html.Pages;
using PeachBrackets.Html.Semantics;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.TextGeometry;
using PeachBrackets.Html.Updates;
using PeachBrackets.Selection;
using PeachBrackets.Tagging;
using PeachBrackets.Text;
using PeachBrackets.Updates;
using PeachBrackets.Utilities;
using PeachDrawing.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using TextPosition = PeachBrackets.Text.TextPosition;
using TextRange = PeachBrackets.Text.TextRange;

namespace PeachBrackets;

/// <summary>
/// An HTML document, laid out into pages and painted onto any <see cref="Canvas"/>: a PDF page, a bitmap, or one you implement.
/// </summary>
/// <remarks>
/// <para>
/// A document goes through three steps. <see cref="LoadAsync"/> parses the HTML and cascades its style sheets; <see cref="LayoutAsync"/>
/// breaks the content into pages; <see cref="PaintPageAsync"/> draws one page - its <c>@page</c> background and border, the content, footnotes
/// and margin boxes - onto a canvas you give it. What the pages contain besides pixels (links, outline entries, form controls) is available
/// from <see cref="Annotations"/>, so a consumer that writes a format with those concepts can carry them over.
/// </para>
/// <para>
/// Everything is measured in points (1/72 inch) except the canvases: a canvas is in the layout units of the <see cref="RenderContext"/> the
/// document was loaded with, <see cref="RenderContext.LayoutUnitsPerPoint"/> units to the point, with its origin at the top-left corner of
/// the sheet and y growing downward. A document is not thread safe.
/// </para>
/// </remarks>
public sealed partial class HtmlDocument : IDisposable
{
    private readonly HtmlContainerInt _container;

    /// <summary>The laid-out document the public surface wraps; reached by the test projects that assert on the box tree itself.</summary>
    internal HtmlContainerInt Container => _container;

    /// <summary>
    /// The images of a <c>srcset</c> or <c>&lt;picture&gt;</c> that could not be loaded, in the order they failed. The document then tries the
    /// next-best candidate (up to three), then the <c>src</c>, so a failure listed here is not necessarily a blank image.
    /// </summary>
    public IReadOnlyList<ImageLoadFailure> ImageLoadFailures => _container.ImageLoadFailures;
    private readonly RenderContext _renderContext;
    private readonly double _unitsPerPoint;
    private PagePainter? _painter;
    private DocumentAnnotations? _annotations;
    private IReadOnlyList<DocumentPage>? _pages;
    private IReadOnlyList<TextRun>? _textRuns;
    private bool _recordTextRuns;
    private bool _selectionStyling;
    private bool _incrementalUpdates;
    private DocumentSelection? _selection;
    private IReadOnlyList<TextRange> _selectedRanges = [];
    private bool _disposed;

    private HtmlDocument(HtmlContainerInt container, RenderContext renderContext)
    {
        _container = container;
        _renderContext = renderContext;
        _unitsPerPoint = renderContext.LayoutUnitsPerPoint;
    }

    /// <summary>
    /// Parses <paramref name="html"/> and cascades its style sheets, ready to be laid out.
    /// </summary>
    /// <param name="html">the HTML source</param>
    /// <param name="renderContext">the fonts, images and resource loading the document uses; set its <see cref="RenderContext.LayoutUnitsPerPoint"/> before loading</param>
    /// <param name="options">the page size, margins and style environment, or null for the defaults of <see cref="HtmlDocumentOptions"/></param>
    /// <returns>the loaded document</returns>
    /// <exception cref="ArgumentNullException"><paramref name="html"/> or <paramref name="renderContext"/> is null</exception>
    public static ValueTask<HtmlDocument> LoadAsync(string html, RenderContext renderContext, HtmlDocumentOptions? options = null) =>
        LoadWithOverridesAsync(html, renderContext, options, overridesFor: null);

    // A DOM is the document when one is given (its boxes are made from it; see HtmlContainerInt.SetDocument): html is then not read. A markup copy is the DOM the markup
    // would be parsed into (a copy of the page's own, for the twin of a disclosure): the load then does not parse, and overridesFor names what the host changed by its elements.
    // Without one the markup is parsed and overridesFor is asked once that has made a DOM.
    private static async ValueTask<HtmlDocument> LoadWithOverridesAsync(
        string html, RenderContext renderContext, HtmlDocumentOptions? options, Func<PeachBrackets.Dom.Document, IReadOnlyDictionary<PeachBrackets.Dom.Element, Dictionary<string, string?>>>? overridesFor,
        PeachBrackets.Dom.Document? tree = null, Func<PeachBrackets.Dom.Element, (double Width, double Height)?>? placeholderSizeOf = null, PeachBrackets.Dom.Document? markupCopy = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(renderContext);

        options ??= new HtmlDocumentOptions();
        var unitsPerPoint = renderContext.LayoutUnitsPerPoint;

        // One for each document made: a scripted page is one, whatever its scripts read of the layout or change.
        using var loading = EngineTelemetry.Source.StartActivity("document.load");
        loading?.SetTag("source", tree is not null ? "(tree)" : html.Length > 400 ? html[..400] : html);
        loading?.SetTag("context", System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(renderContext));

        var container = new HtmlContainerInt(renderContext);
        var document = new HtmlDocument(container, renderContext);
        container.AnimationWakeRequested = () => document.AnimationsWoke?.Invoke(document, EventArgs.Empty);

        try
        {
            var pageScale = PageScaleOf(options);
            container.MarginTop = options.MarginTopPoints * unitsPerPoint * pageScale;
            container.MarginRight = options.MarginRightPoints * unitsPerPoint * pageScale;
            container.MarginBottom = options.MarginBottomPoints * unitsPerPoint * pageScale;
            container.MarginLeft = options.MarginLeftPoints * unitsPerPoint * pageScale;
            container.PageScale = pageScale;

            container.MediaType = options.MediaType;
            container.ViewportHeight = options.MediaType == MediaType.Screen && options.ViewportHeightPoints is > 0 and var viewportHeight
                ? viewportHeight * unitsPerPoint
                : null;
            container.SkipOffscreenContent = options.MediaType == MediaType.Screen && options.SkipOffscreenContent;
            container.PreferredColorScheme = options.ColorScheme;
            container.DevicePixelRatio = options.DevicePixelRatio;
            container.ImageSelection = options.ImageSelection
                ?? (options.MediaType == MediaType.Screen ? ImageSelectionOptions.ScreenDefault : ImageSelectionOptions.HighestDensityPolicy);
            container.Input = options.Input ?? InputCapabilities.None;
            container.Preferences = options.Preferences ?? UserPreferences.Default;
            container.IgnoreAuthorStyleSheets = options.IgnoreAuthorStyleSheets;
            container.EnableTexMath = options.EnableTexMath;
            container.SnapBoxDecorationsToCssPixels = options.SnapBoxDecorationsToCssPixels;
            container.SnapBorderWidthsToCssPixels = options.SnapBorderWidthsToCssPixels;
            container.PageNumberOffset = options.PageNumberOffset;
            container.TotalPagesOverride = options.TotalPagesOverride;
            container.AnimationProgress = options.AnimationProgress;
            container.AnimationsEnabled = options.AnimationsEnabled && options.AnimationProgress is null;
            container.InteractiveForms = options.CollectFormFields;
            container.PaintFormControls = options.PaintFormControls;
            container.DocumentModeOverride = options.DocumentMode;
            container.DocumentSyntax = options.Syntax;
            container.ScriptHost = options.ScriptHost;
            container.MediaProvider = options.MediaProvider;
            container.ScriptApis = [.. options.ScriptApis];
            container.ScriptNetwork = options.ScriptNetwork;
            if (options.CookieJar is { } cookieJar)
                container.CookieJar = cookieJar;
            container.MeasuringCanvasFactory = options.MeasuringCanvasFactory;
            container.CanvasSurfaces = options.CanvasSurfaces;
            container.LayoutCanvasSubtrees = options.LayoutCanvasSubtrees;
            container.HideCrossOriginImages = options.HideCrossOriginImages;
            container.DocumentAddress = options.DocumentAddress;
            if (options.BrowsingContext is { } hostContext)
                container.AdoptBrowsingContext(hostContext);

            if (options.InheritedHistory is { } inheritedHistory)
                container.AdoptHistory(inheritedHistory);
            container.ResponseHeaders = options.ResponseHeaders;
            container.FrameContentOf = document.ContentOfFrame;
            container.FrameScrollOf = document.ScrollOfFrame;
            container.MaxLayoutPasses = options.MaxLayoutPasses;
            if (options.ScriptHost is not null && options.MeasuringCanvasFactory is { } canvasFactory)
            {
                // What a script's layout reads are answered from: the document as it is then, loaded and laid out once more without the scripts.
                var probeOptions = options.CloneWithoutScripts();
                container.HostDocument = document;
                container.ScriptHostProbe = (tree, focused, placeholderSizeOf) => document.ProbeHostAsync(tree, focused, placeholderSizeOf, canvasFactory);
                container.ScriptProbe = async (tree, focused, placeholderSizeOf) =>
                {
                    var probe = await LoadWithOverridesAsync(string.Empty, renderContext, probeOptions, overridesFor: null, tree, placeholderSizeOf);
                    using var canvas = canvasFactory();
                    await probe.LayoutAsync(canvas);

                    // The element a script gave the focus matches :focus in the style a script reads.
                    if (focused is not null)
                        await probe.ApplyProbeFocusAsync(focused, canvas);
                    return probe;
                };
            }

            document.ApplyTextOptions(options);

            // Read while the DOM tree is generated, when every text box is cut into words: hyphens: auto and the language-dependent
            // line-break tailorings need the language then, not after loading returns.
            container.DefaultLanguage = string.IsNullOrEmpty(options.DefaultLanguage) ? null : options.DefaultLanguage;

            // Parse-time @page relative units resolve against the page size as it stands during parsing, so the physical sheet goes in first.
            var sheet = SheetOf(options);
            container.PageSize = Utils.ToPixels(sheet, unitsPerPoint);

            var userCss = options.TextSpacing is { } spacing ? options.UserStyleSheet + "\n" + spacing.ToCss() : options.UserStyleSheet;
            if (options.FontScale is > 0 and not 1 && double.IsFinite(options.FontScale))
                userCss += $"\nhtml {{ font-size: {(options.FontScale * 100).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)}% }}\n";
            var userStyles = options.StyleSheet?.Data
                ?? (string.IsNullOrWhiteSpace(userCss)
                    ? null
                    : await PeachBrackets.Html.CssData.Parse(renderContext, userCss, combineWithDefault: true));

            document._source = tree is null ? html : null;
            document._hasReloadSource = true;
            document._options = options;
            if (markupCopy is not null && tree is null)
            {
                container.RetainMarkupDocument(html, markupCopy);
                if (overridesFor is not null)
                    container.AttributeOverrides = overridesFor(markupCopy);
            }
            else
            {
                container.AttributeOverridesResolver = overridesFor;
            }

            if (tree is not null)
                await container.SetDocument(tree, userStyles, placeholderSizeOf: placeholderSizeOf);
            else
                await container.SetHtml(html, userStyles);

            // An @page { size } rule in the document replaces the configured sheet; the content area is what is left inside the margins.
            // The margins are read back from the container, since an @page margin rule corrects them in place while the document is parsed.
            var resolvedSheet = ResolveSheet(container, sheet);
            var content = new Size(
                resolvedSheet.Width - ((container.MarginLeft + container.MarginRight) / unitsPerPoint),
                resolvedSheet.Height - ((container.MarginTop + container.MarginBottom) / unitsPerPoint));
            container.PageSize = Utils.ToPixels(content, unitsPerPoint);
            container.Location = new PaintPoint(container.MarginLeft, container.MarginTop);

            // An element with a @starting-style runs from it as the document first appears.
            document.StartEntryTransitions();

            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Parses <paramref name="html"/> and cascades its style sheets without waiting for anything: the synchronous form of <see cref="LoadAsync"/>, for a
    /// host that cannot wait. <see cref="HtmlDocumentOptions.SynchronousOnly"/> must be set.
    /// </summary>
    /// <param name="html">the HTML source</param>
    /// <param name="renderContext">the fonts, images and resource loading the document uses</param>
    /// <param name="options">the page size, margins and style environment, with <see cref="HtmlDocumentOptions.SynchronousOnly"/> set</param>
    /// <returns>the loaded document</returns>
    /// <exception cref="ArgumentNullException"><paramref name="html"/>, <paramref name="renderContext"/> or <paramref name="options"/> is null</exception>
    /// <exception cref="InvalidOperationException"><see cref="HtmlDocumentOptions.SynchronousOnly"/> is not set, or the document tried to do something asynchronous</exception>
    public static HtmlDocument Load(string html, RenderContext renderContext, HtmlDocumentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        RequireSynchronousOption(options.SynchronousOnly);
        return CompleteSynchronously(LoadAsync(html, renderContext, options));
    }

        /// <summary>
    /// Makes a document from a page built in code instead of parsed from HTML, ready to be laid out.
    /// </summary>
    /// <param name="page">the page, made by <see cref="DocumentBuildContext.CreatePage"/> and filled with nodes</param>
    /// <param name="options">the page size, margins and style environment, or null for the defaults of <see cref="HtmlDocumentOptions"/></param>
    /// <param name="styleSheet">rules applied to the tree, including an <c>@page</c> rule for geometry the page did not set itself, or null for none</param>
    /// <returns>the document</returns>
    /// <exception cref="ArgumentNullException"><paramref name="page"/> is null</exception>
    public static async ValueTask<HtmlDocument> CreateAsync(DeclarativePage page, HtmlDocumentOptions? options = null, StyleSheet? styleSheet = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        options ??= new HtmlDocumentOptions();
        var renderContext = page.Context.RenderContext;
        var unitsPerPoint = renderContext.LayoutUnitsPerPoint;
        var properties = page.Context.Properties;
        var overrides = page.Overrides;


        var container = new HtmlContainerInt(renderContext);
        var document = new HtmlDocument(container, renderContext);

        try
        {
            var pageScale = PageScaleOf(options);
            container.MarginTop = options.MarginTopPoints * unitsPerPoint * pageScale;
            container.MarginRight = options.MarginRightPoints * unitsPerPoint * pageScale;
            container.MarginBottom = options.MarginBottomPoints * unitsPerPoint * pageScale;
            container.MarginLeft = options.MarginLeftPoints * unitsPerPoint * pageScale;
            container.PageScale = pageScale;

            container.PageRules = DomParser.BuildDeclarativePageRules(
                page.BuildPageRules(), styleSheet?.Data,
                marginLeftIsExplicit: overrides.HasFlag(PageGeometryOverrides.MarginLeft),
                marginTopIsExplicit: overrides.HasFlag(PageGeometryOverrides.MarginTop),
                marginRightIsExplicit: overrides.HasFlag(PageGeometryOverrides.MarginRight),
                marginBottomIsExplicit: overrides.HasFlag(PageGeometryOverrides.MarginBottom),
                sizeIsExplicit: overrides.HasFlag(PageGeometryOverrides.Size));

            var sheet = new Size(options.PageWidthPoints * pageScale, options.PageHeightPoints * pageScale);
            container.PageSize = Utils.ToPixels(sheet, unitsPerPoint);
            container.SnapBoxDecorationsToCssPixels = options.SnapBoxDecorationsToCssPixels;
            container.SnapBorderWidthsToCssPixels = options.SnapBorderWidthsToCssPixels;
            container.PageNumberOffset = options.PageNumberOffset;
            container.TotalPagesOverride = options.TotalPagesOverride;
            document.ApplyTextOptions(options);
            await container.SetDeclarativeRoot(page.Root.Box, options.DefaultLanguage, styleSheet?.Data, page.Dom);

            if (styleSheet is not null)
            {
                // A document-level style sheet's own base @page rule may still adjust whole-page geometry, but only for an edge or size the page
                // itself left unset. Run after the root is set (it needs the container for em/rem-relative margin resolution).
                DomParser.CascadeApplyPageStyles(container, container.Root!, styleSheet.Data,
                    allowMarginLeft: !overrides.HasFlag(PageGeometryOverrides.MarginLeft),
                    allowMarginTop: !overrides.HasFlag(PageGeometryOverrides.MarginTop),
                    allowMarginRight: !overrides.HasFlag(PageGeometryOverrides.MarginRight),
                    allowMarginBottom: !overrides.HasFlag(PageGeometryOverrides.MarginBottom),
                    allowSize: !overrides.HasFlag(PageGeometryOverrides.Size));

            }

            sheet = ResolveSheet(container, sheet, readRuleSize: styleSheet is not null);

            // The content page size is the sheet less its margins, and the document origin sits at the top-left of that band.
            var content = new Size(
                sheet.Width - ((container.MarginLeft + container.MarginRight) / unitsPerPoint),
                sheet.Height - ((container.MarginTop + container.MarginBottom) / unitsPerPoint));
            container.PageSize = Utils.ToPixels(content, unitsPerPoint);
            container.Location = new PaintPoint(container.MarginLeft, container.MarginTop);

            // An element with a @starting-style runs from it as the document first appears.
            document.StartEntryTransitions();

            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The size of the area the content flows into: the sheet less its margins, in points. Known as soon as the document is loaded.
    /// </summary>
    public Size ContentArea => Utils.ToPoints(_container.PageSize, _unitsPerPoint);

    /// <summary>
    /// How far down a page's content reaches, in points from the top of the page's content area: where the lowest box on that page ends, margin
    /// included. Unlike <see cref="ContentExtent"/>, which fills the page, this is the height a viewer that sizes itself to the document needs - the
    /// document's height as a web page reports it. For a document that runs over several pages, the last page's is how much of it is used.
    /// </summary>
    /// <param name="pageIndex">the zero-based index of the page</param>
    /// <returns>the height in points</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public double GetContentHeight(int pageIndex)
    {
        ThrowIfNotAPage(pageIndex);
        return _container.PageContentHeight(pageIndex) / _unitsPerPoint;
    }

    /// <summary>
    /// The extent the laid-out content actually occupies, in points. Wider than <see cref="ContentArea"/> when something does not fit across,
    /// which is how a consumer that wants to shrink the content to fit finds out by how much.
    /// </summary>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public Size ContentExtent
    {
        get
        {
            _ = Pages;
            return Utils.ToPoints(_container.ActualSize, _unitsPerPoint);
        }
    }

    /// <summary>The language the document declares (<c>&lt;html lang&gt;</c>) or was given as the default, or null if there is none.</summary>
    public string? Language => _container.DocumentLanguage;

    /// <summary>
    /// The mode the document is laid out in: <see cref="HtmlDocumentOptions.DocumentMode"/> when it was set, otherwise the one the DOCTYPE gives.
    /// A document built with <see cref="CreateAsync"/> is always <see cref="PeachBrackets.DocumentMode.NoQuirks"/>.
    /// </summary>
    public DocumentMode DocumentMode => _container.DocumentMode;

    /// <summary>The syntax the source was parsed with: <see cref="HtmlDocumentOptions.Syntax"/>.</summary>
    public DocumentSyntax Syntax => _container.DocumentSyntax;

    /// <summary>What the document says about itself - its title and <c>&lt;meta&gt;</c> elements - or null if it says nothing.</summary>
    public HtmlDocumentMetadata? Metadata => _container.DocumentMetadata;

    /// <summary>
    /// Receives the logical structure of the content as it is painted, or null (the default) to record none. Set it before
    /// <see cref="PaintPageAsync"/>; a consumer that writes a tagged format implements <see cref="IStructureTagSink"/> to build its structure tree.
    /// </summary>
    public IStructureTagSink? StructureTagSink
    {
        get => _container.StructureTagBuilder;
        set => _container.StructureTagBuilder = value;
    }

    /// <summary>
    /// Breaks the document into pages. Call it once, after <see cref="LoadAsync"/> and before anything that needs the pages.
    /// </summary>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text; nothing is drawn on it</param>
    /// <returns>a task that completes when the pages are known</returns>
    /// <exception cref="ArgumentNullException"><paramref name="measuringCanvas"/> is null</exception>
    /// <exception cref="InvalidOperationException">the document was already laid out</exception>
    public async ValueTask LayoutAsync(Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(measuringCanvas);
        ThrowIfDisposed();
        if (_pages is not null)
            throw new InvalidOperationException("The document is already laid out.");

        await LayOutAsync(measuringCanvas);
        await RunScriptLayoutPassesAsync(measuringCanvas);
    }

    // What a script host is told about a layout; the boxes are described only if it asks.
    private PeachBrackets.ScriptHosting.ScriptLayout MakeScriptLayout(PeachBrackets.ScriptHosting.ScriptHostServices live, int pass)
    {
        var fragmentainers = _container.FragmentTree?.Fragmentainers ?? [];
        return new PeachBrackets.ScriptHosting.ScriptLayout(_pages!.Count, pass, () => Html.Boxes.BoxReportCollector.Collect(_container, fragmentainers));
    }

    // A script host that kept the document live is told it has been laid out. When it changes the document the markup is taken from its tree and the
    // document is laid out again, until the host is done or the pass limit is reached; then it is told the layout is final.
    private async ValueTask RunScriptLayoutPassesAsync(Canvas measuringCanvas)
    {
        if (_container.ScriptHost is not { } host || _container.LiveScriptDocument is not { } live || _options is null)
            return;

        var token = _container.ScriptCancellation;
        var limit = _container.MaxLayoutPasses;
        for (var pass = 1; ; pass++)
        {
            var version = live.Version;
            var layout = MakeScriptLayout(live, pass);
            BeginLiveScriptPhase(live);
            bool more;
            try
            {
                more = await host.LayoutCompletedAsync(live, layout, token);
                foreach (var api in live.Apis)
                    api.NoteLayoutCompleted(layout);
            }
            catch
            {
                await EndLiveScriptPhaseAsync(live, live.Version != version, measuringCanvas);
                throw;
            }

            var changed = live.Version != version;
            if ((!changed && !more) || (limit > 0 && pass >= limit))
            {
                // Not laid out again, as it never was: what the scripts changed in the last pass stays in the tree for the next one.
                await EndLiveScriptPhaseAsync(live, false, measuringCanvas);
                break;
            }

            await EndLiveScriptPhaseAsync(live, changed, measuringCanvas);
        }

        var final = MakeScriptLayout(live, 0);
        live.BeginFrozenPhase();
        try
        {
            await host.LayoutFinishedAsync(live, final, token);
            foreach (var api in live.Apis)
                api.NoteLayoutFinished(final);
        }
        finally
        {
            live.EndLivePhase();
        }

        await SyncScriptFocusAsync(live, measuringCanvas);
    }

    /// <summary>Whether the document's scripts are live, so <see cref="DispatchScriptInputAsync"/> can deliver a click or a key to them (a script host that keeps the document alive was set).</summary>
    public bool AcceptsScriptInput => _container.ScriptHost is not null && _container.LiveScriptDocument is not null;

    // The element a script focused has the focus of the document, so the rules of the :focus family paint on it.
    private async ValueTask SyncScriptFocusAsync(PeachBrackets.ScriptHosting.ScriptHostServices live, Canvas measuringCanvas)
    {
        // The boxes are made of the DOM the scripts hold, so the element a script focused is the one the document focuses.
        var focused = live.FocusedElement is { IsConnected: true } element ? element : null;
        if (!ReferenceEquals(focused, _focused))
            await ApplyStateAsync(_pointerChain, _pressed, focused, _focusVisible, measuringCanvas);
    }

    /// <summary>
    /// Delivers input a user made (a click, a key) to the scripts of the document as the event it is, then, when a script changed the document, loads and lays it
    /// out again. Needs a document loaded with a script host that keeps it live (<c>JintScriptOptions.KeepAliveForInput</c>).
    /// </summary>
    /// <param name="target">the element the input is for, or null for the document</param>
    /// <param name="input">the input</param>
    /// <param name="measuringCanvas">a canvas to measure text on</param>
    /// <returns>whether a script cancelled the event, and whether the document changed</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or has no live script host</exception>
    public async ValueTask<PeachBrackets.ScriptHosting.ScriptInputResult> DispatchScriptInputAsync(DocumentElement? target, PeachBrackets.ScriptHosting.ScriptInput input, Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(measuringCanvas);
        _ = Pages;
        if (_container.ScriptHost is not { } host || _container.LiveScriptDocument is not { } live || _options is null)
            throw new InvalidOperationException("The document has no live script host. Load it with a script host that keeps the document alive.");

        var node = target?.Box.HtmlTag?.Node is { } targetNode && ReferenceEquals(targetNode.OwnerDocument, live.Dom) ? targetNode : null;
        var version = live.Version;
        var navigations = new List<PeachBrackets.ScriptHosting.ScriptNavigation>();
        live.NavigationRequested += navigations.Add;
        bool allowed;
        BeginLiveScriptPhase(live);
        try
        {
            allowed = await host.DispatchInputAsync(live, node, input, _container.ScriptCancellation);
        }
        finally
        {
            live.NavigationRequested -= navigations.Add;
        }

        var changed = live.Version != version;
        await EndLiveScriptPhaseAsync(live, changed, measuringCanvas);

        await SyncScriptFocusAsync(live, measuringCanvas);
        return new PeachBrackets.ScriptHosting.ScriptInputResult(allowed, changed, navigations);
    }

    /// <summary>
    /// Breaks the document into pages without waiting for anything: the synchronous form of <see cref="LayoutAsync"/>. The document must have been
    /// loaded with <see cref="HtmlDocumentOptions.SynchronousOnly"/>.
    /// </summary>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text; nothing is drawn on it</param>
    /// <exception cref="ArgumentNullException"><paramref name="measuringCanvas"/> is null</exception>
    /// <exception cref="InvalidOperationException">the document was already laid out, was not loaded with <see cref="HtmlDocumentOptions.SynchronousOnly"/>, or tried to do something asynchronous</exception>
    public void Layout(Canvas measuringCanvas)
    {
        RequireSynchronousDocument();
        CompleteSynchronously(LayoutAsync(measuringCanvas));
    }

    /// <summary>
    /// Paints one page onto <paramref name="canvas"/> without waiting for anything: the synchronous form of <see cref="PaintPageAsync"/>.
    /// </summary>
    /// <param name="pageIndex">the zero-based index of the page, from 0 to <c>Pages.Count - 1</c></param>
    /// <param name="canvas">the canvas to draw on</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out, was not loaded with <see cref="HtmlDocumentOptions.SynchronousOnly"/>, or tried to do something asynchronous</exception>
    /// <param name="layer">which part to draw; see <see cref="PaintPageAsync"/></param>
    public void PaintPage(int pageIndex, Canvas canvas, DocumentPaintLayer layer = DocumentPaintLayer.All)
    {
        RequireSynchronousDocument();
        CompleteSynchronously(PaintPageAsync(pageIndex, canvas, layer));
    }

    private void RequireSynchronousDocument() => RequireSynchronousOption(_container.SynchronousOnly);

    private static void RequireSynchronousOption(bool synchronousOnly)
    {
        if (!synchronousOnly)
            throw new InvalidOperationException("Set HtmlDocumentOptions.SynchronousOnly before loading the document to use the synchronous Load, Layout and PaintPage.");
    }

    // The operation was started by a document that guarantees it has nothing to wait for, so it has finished by now; if something outside the guarded
    // places did suspend, say so instead of blocking the caller on work that may need the caller's own thread to finish.
    private static void CompleteSynchronously(ValueTask task)
    {
        if (!task.IsCompleted)
            throw new InvalidOperationException("The document did something asynchronous although HtmlDocumentOptions.SynchronousOnly was set.");

        task.GetAwaiter().GetResult();
    }

    private static T CompleteSynchronously<T>(ValueTask<T> task)
    {
        if (!task.IsCompleted)
            throw new InvalidOperationException("The document did something asynchronous although HtmlDocumentOptions.SynchronousOnly was set.");

        return task.GetAwaiter().GetResult();
    }

    // The layout itself, which an edit of the text runs again over the same tree.
    // With a changed box, the layout is picked up from the pass before the one that placed it when it can be (the slot it resumed in).
    private async ValueTask<int?> LayOutAsync(Canvas measuringCanvas, CssBox? changed = null)
    {
        var pageSize = Utils.ToPoints(_container.PageSize, _unitsPerPoint);
        _container.MaxSize = Utils.ToPixels(new Size(pageSize.Width, 0), _unitsPerPoint);

        _disclosures = null;
        int? resumedSlot = null;
        if (changed is not null)
            resumedSlot = await _container.TryResumeLayoutAt(changed, measuringCanvas);

        if (resumedSlot is null)
            await _container.PerformLayout(measuringCanvas);

        RefreshPagesAfterLayout();

        // An iframe's page is loaded once its box has the size it will be shown at; painting then only draws what is loaded.
        await LoadFramesAsync(measuringCanvas);

        // Which content-visibility: auto elements are relevant depends on where the boxes ended up, so it is settled once they have.
        if (!_settlingContentVisibility)
            await SettleContentVisibilityAsync(measuringCanvas, allowRemoval: false);

        return resumedSlot;
    }

    // The painter and the pages of the layout the container has now.
    private void RefreshPagesAfterLayout()
    {
        var fragmentainers = _container.FragmentTree?.Fragmentainers ?? [];
        _painter?.Dispose();
        _painter = new PagePainter(_container, _renderContext);
        _pages = [.. fragmentainers
            .Select((fragmentainer, index) =>
            {
                var extras = _painter.ResolvePrintExtras(fragmentainer, index + 1);
                return new DocumentPage(index, fragmentainer.Geometry.SheetWidthPt, fragmentainer.Geometry.SheetHeightPt, extras.BleedPt, extras.OutsidePt);
            })];

        // A new layout puts fixed and sticky boxes back at the top; they are moved to where the host is showing the document.
        if (_viewport is not null)
            ApplyViewport();
    }

    private bool _settlingContentVisibility;
    private const int MaxContentVisibilityPasses = 4;

    /// <summary>
    /// Whether the viewport has moved to where a <c>content-visibility: auto</c> element that is skipped is now relevant, or one that is shown is no
    /// longer, so <see cref="UpdateContentVisibilityAsync"/> would change the document. Always false unless
    /// <see cref="HtmlDocumentOptions.SkipOffscreenContent"/> is set on a <see cref="MediaType.Screen"/> document. Cheap enough to ask after every
    /// <see cref="SetViewport"/>: it looks at the elements that have the value, and nothing else.
    /// </summary>
    public bool ContentVisibilityNeedsUpdate =>
        _container.SkipOffscreenContent && _pages is not null && !_container.RelevantAutoElements.SetEquals(DesiredRelevantAutoElements());

    /// <summary>
    /// Skips the contents of the <c>content-visibility: auto</c> elements that are no longer relevant to the user and shows those that have become so
    /// (css-contain-2 §4), laying the document out again when anything changed. Relevant means the element's box, with half a viewport's height around it,
    /// meets the viewport, or it holds focus. Call it when <see cref="ContentVisibilityNeedsUpdate"/> says the viewport has moved to where it matters, and
    /// as the host's own scroll position is kept by it, the document's height can change under it: read <see cref="DocumentPage.HeightPoints"/> again.
    /// </summary>
    /// <param name="measuringCanvas">a canvas to measure text with, as <see cref="LayoutAsync"/> takes</param>
    /// <returns>whether the document changed, and the regions to paint again (every page when it did)</returns>
    public async ValueTask<UpdateResult> UpdateContentVisibilityAsync(Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(measuringCanvas);

        if (!_container.SkipOffscreenContent || _pages is null)
            return new UpdateResult(false, "Skipping content that is off screen is not turned on for this document.", []);

        var changed = await SettleContentVisibilityAsync(measuringCanvas, allowRemoval: true);
        if (!changed)
            return new UpdateResult(false, "Every element is as relevant as it was.", []);

        var regions = new List<DirtyRegion>();
        for (var page = 0; page < _pages.Count; page++)
            regions.Add(new DirtyRegion(page, new Rect(0, 0, _pages[page].WidthPoints, _pages[page].HeightPoints)));

        return new UpdateResult(true, null, regions);
    }

    // Lays the document out again, over a reparse that leaves the skipped elements out, until the relevant set stops changing: showing one moves what
    // follows it, which can bring the next into view. Only what comes into view is added on a pass after the first, so it cannot swing back and forth.
    private async ValueTask<bool> SettleContentVisibilityAsync(Canvas measuringCanvas, bool allowRemoval)
    {
        if (!_container.SkipOffscreenContent || _settlingContentVisibility) return false;

        _settlingContentVisibility = true;
        try
        {
            var changed = false;

            // What was relevant when this began stays so unless the host moved the viewport; what this makes relevant on the way, by showing the contents of
            // those that were near, may turn out not to be after the sizes settle, and goes again.
            var initial = new HashSet<PeachBrackets.Dom.Element>(_container.RelevantAutoElements);

            // What the viewport top was over, so that content above it growing or shrinking leaves the host looking at the same thing.
            var anchor = _viewport is not null ? ScrollAnchorAt(_viewport.Value.Y * _unitsPerPoint) : null;

            for (var pass = 0; pass < MaxContentVisibilityPasses; pass++)
            {
                var desired = DesiredRelevantAutoElements();
                if (!allowRemoval)
                    desired.UnionWith(initial);

                if (_container.RelevantAutoElements.SetEquals(desired)) break;

                RememberAutoSizes();
                _container.RelevantAutoElements = desired;

                // The text runs are different afterwards (skipped text has none), so a selection and the highlights are carried over by the element
                // each run belongs to rather than by its index.
                var carried = CaptureTextState();
                await ReloadAsync(measuringCanvas);
                RestoreTextState(carried);
                changed = true;

                // At once, not at the end: the next pass judges what is near by where the viewport is, and with what lies above it grown or shrunk it would
                // be looking at something else, and chase it.
                if (anchor is { } a)
                    KeepViewportOver(a);
            }

            if (changed)
                RememberAutoSizes();

            return changed;
        }
        finally
        {
            _settlingContentVisibility = false;
        }
    }

    // The deepest element under the line `top` (layout units), not inside the contents of an auto element (an auto element itself counts, as it keeps its
    // size when its contents are skipped), with how far below its top the line is.
    private (PeachBrackets.Dom.Element Element, double Offset)? ScrollAnchorAt(double top)
    {
        (PeachBrackets.Dom.Element Element, double Offset)? found = null;
        var box = _container.Root;

        while (box is not null)
        {
            if (box.HtmlTag is { Node: { } node } && box.Bounds.Y <= top && top < box.Bounds.Bottom)
            {
                found = (node, top - box.Bounds.Y);

                if (box.ContentVisibility is { Length: > 0 } visibility && visibility.Equals(Keywords.Auto, StringComparison.OrdinalIgnoreCase))
                    break;
            }

            CssBox? next = null;
            foreach (var child in box.Boxes)
            {
                if (child.Bounds.Y <= top && top < child.Bounds.Bottom)
                {
                    next = child;
                    break;
                }
            }

            box = next;
        }

        return found;
    }

    // Moves the viewport so the line it had over `anchor` is over the same place in that element again.
    private void KeepViewportOver((PeachBrackets.Dom.Element Element, double Offset) anchor)
    {
        if (_viewport is not { } viewport || BoxOfElement(anchor.Element) is not { } box) return;

        var newTop = (box.Bounds.Y + anchor.Offset) / _unitsPerPoint;
        if (Math.Abs(newTop - viewport.Y) < 0.001) return;

        _viewport = new Rect(viewport.X, newTop, viewport.Width, viewport.Height);
        ApplyViewport();
    }

    // The element each text run belongs to and which of that element's runs it is, which stays the same when other parts of the document gain or lose
    // runs; null for a run with no element to name (it cannot be carried).
    private static (PeachBrackets.Dom.Element Element, int Occurrence)?[] RunKeys(IReadOnlyList<TextRun> runs)
    {
        var keys = new (PeachBrackets.Dom.Element, int)?[runs.Count];
        var counts = new Dictionary<PeachBrackets.Dom.Element, int>();

        for (var i = 0; i < runs.Count; i++)
        {
            var owner = runs[i].Owner;
            while (owner is not null && owner.HtmlTag is null)
                owner = owner.ParentBox;

            if (owner?.HtmlTag is not { Node: { } node }) continue;

            counts.TryGetValue(node, out var seen);
            counts[node] = seen + 1;
            keys[i] = (node, seen);
        }

        return keys;
    }

    private sealed record CarriedTextState(
        (PeachBrackets.Dom.Element Element, int Occurrence)?[] Keys, TextRange[] Selected, List<(string Name, int Priority, int Order, TextRange[] Ranges)> Highlights,
        TextPosition? Anchor, TextPosition? Focus);

    // What the selection, the highlights and the document's own selection are over, if there is any; null when there is none to carry.
    private CarriedTextState? CaptureTextState()
    {
        if (!_recordTextRuns) return null;
        if (_selectedRanges.Count == 0 && _highlights.Count == 0 && !(_selection?.HasSelection ?? false)) return null;

        return new CarriedTextState(RunKeys(TextRuns), [.. _selectedRanges], [.. _highlights], _selection?.Anchor, _selection?.Focus);
    }

    private void RestoreTextState(CarriedTextState? carried)
    {
        if (carried is null) return;

        var newRuns = TextRuns;
        var index = new Dictionary<(PeachBrackets.Dom.Element, int), int>();
        var newKeys = RunKeys(newRuns);
        for (var i = 0; i < newKeys.Length; i++)
        {
            if (newKeys[i] is { } key) index[key] = i;
        }

        TextPosition? Map(TextPosition position)
        {
            if (position.RunIndex < 0 || position.RunIndex >= carried.Keys.Length || carried.Keys[position.RunIndex] is not { } key
                || !index.TryGetValue(key, out var run))
            {
                return null;
            }

            return new TextPosition(run, Math.Min(position.CharIndex, newRuns[run].Text.Length));
        }

        TextRange[] MapAll(IEnumerable<TextRange> ranges) =>
            [.. ranges.Select(r => Map(r.Start) is { } start && Map(r.End) is { } end ? new TextRange(start, end) : (TextRange?)null).OfType<TextRange>()];

        _selectedRanges = MapAll(carried.Selected);
        if (_selectionStyling && _selectedRanges.Count > 0)
            SetSelectedRanges(_selectedRanges);

        _highlights.Clear();
        foreach (var (name, priority, order, ranges) in carried.Highlights)
        {
            var mapped = MapAll(ranges);
            if (mapped.Length > 0) _highlights.Add((name, priority, order, mapped));
        }

        if (_highlights.Count > 0)
            RebuildHighlights();

        if (_selection is { } selection)
        {
            var anchor = carried.Anchor is { } a ? Map(a) : null;
            var focus = carried.Focus is { } f ? Map(f) : null;
            selection.Rebase(anchor is not null && focus is not null ? anchor : null, anchor is not null && focus is not null ? focus : null);
        }
    }

    // The elements with content-visibility: auto whose boxes meet the viewport grown by half its height each way, or that hold the focus. Without a
    // viewport (the host has not said, and gave no height) nothing can be told to be away from it, so every one is relevant.
    private HashSet<PeachBrackets.Dom.Element> DesiredRelevantAutoElements()
    {
        var desired = new HashSet<PeachBrackets.Dom.Element>();
        var viewport = ViewportForContentVisibility();

        var selected = SelectedAncestorElements();

        foreach (var box in AutoBoxes(_container.Root))
        {
            if (box.HtmlTag is not { Node: { } node } tag) continue;

            var focused = _container.Interaction is { } interaction && (interaction.IsFocused(tag.Node) || (tag.Node is { } focusNode && interaction.FocusWithin.Contains(focusNode)));
            if (viewport is null || focused || selected.Contains(node) || box.Bounds.IntersectsWith(viewport.Value))
                desired.Add(node);
        }

        return desired;
    }

    // The elements that contain selected text (the selection, or the document's own selection): the contents of an element that holds
    // what the user selected are relevant to them. Empty unless runs are recorded.
    private HashSet<PeachBrackets.Dom.Element> SelectedAncestorElements()
    {
        var elements = new HashSet<PeachBrackets.Dom.Element>();
        if (!_recordTextRuns || (_selectedRanges.Count == 0 && !(_selection?.HasSelection ?? false))) return elements;

        var runs = TextRuns;
        var ranges = _selectedRanges.ToList();
        if (_selection?.GetRange() is { } own) ranges.Add(own);

        foreach (var range in ranges)
        {
            var first = Math.Max(0, range.Start.RunIndex);
            var last = Math.Min(runs.Count - 1, range.End.RunIndex);

            for (var i = first; i <= last; i++)
            {
                for (var box = runs[i].Owner; box is not null; box = box.ParentBox)
                {
                    if (box.HtmlTag is { Node: { } node } && !elements.Add(node)) break;
                }
            }
        }

        return elements;
    }

    private Rect? ViewportForContentVisibility()
    {
        var view = _viewport is { } v
            ? new Rect(v.X * _unitsPerPoint, v.Y * _unitsPerPoint, v.Width * _unitsPerPoint, v.Height * _unitsPerPoint)
            : _container.ViewportHeight is > 0 and var height
                ? new Rect(0, 0, _container.PageSize.Width, height)
                : (Rect?)null;

        if (view is not { } rect) return null;

        var margin = rect.Height / 2;

        return new Rect(rect.X - margin, rect.Y - margin, rect.Width + (2 * margin), rect.Height + (2 * margin));
    }

    // Every box of an element with content-visibility: auto that the value applies to, whether its contents are shown or skipped.
    private static IEnumerable<CssBox> AutoBoxes(CssBox? root)
    {
        if (root is null) yield break;

        var stack = new Stack<CssBox>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var box = stack.Pop();

            if (box.ContentVisibility is { Length: > 0 } visibility && visibility.Equals(Keywords.Auto, StringComparison.OrdinalIgnoreCase)
                && Html.Utils.DomUtils.AppliesLayoutContainment(box))
            {
                yield return box;
            }

            // What a skipped box holds is not in the tree to look at, and an auto box in another's contents is inside it.
            if (!box.AutoSkipped)
            {
                foreach (var child in box.Boxes)
                    stack.Push(child);
            }
        }
    }

    // What a shown element's content box measures, to stand in for the size of its skipped contents later (contain-intrinsic-size: auto).
    private void RememberAutoSizes()
    {
        foreach (var box in AutoBoxes(_container.Root))
        {
            if (box.AutoSkipped || box.HtmlTag is not { Node: { } node }) continue;

            var width = box.ActualRight - box.Location.X - box.ActualPaddingLeft - box.ActualPaddingRight - box.ActualBorderLeftWidth - box.ActualBorderRightWidth;
            var height = box.ActualBottom - box.Location.Y - box.ActualPaddingTop - box.ActualPaddingBottom - box.ActualBorderTopWidth - box.ActualBorderBottomWidth;

            _container.RememberedAutoSizes[node] = (Math.Max(0, width), Math.Max(0, height));
        }
    }

    private Rect? _viewport;

    /// <summary>
    /// The part of a <see cref="MediaType.Screen"/> document the host is showing, in points from the top-left of the surface: its origin is how far the
    /// document is scrolled. It is what a <c>position: fixed</c> box stays fixed to, a <c>position: sticky</c> box sticks within, and a
    /// <c>background-attachment: fixed</c> image is positioned against. Starts at the top of the document, as tall as
    /// <see cref="HtmlDocumentOptions.ViewportHeightPoints"/>; a paged document has no viewport that moves.
    /// </summary>
    public Rect Viewport => _viewport ?? new Rect(0, 0, ContentArea.Width, _options?.ViewportHeightPoints ?? 0);

    /// <summary>
    /// Where a script asked the page to be scrolled to (<c>window.scrollTo(x, y)</c>, <c>scrollBy</c>), as a corner of the viewport in points from the top left of the page, kept within the content; null when none has.
    /// The page is scrolled by the host, which shows it through <see cref="Viewport"/>: it reports the corner with <see cref="SetViewport"/> and draws the page moved by it.
    /// </summary>
    public (double X, double Y)? RequestedScroll
    {
        get
        {
            if (_container.ScriptScroll is not { } scroll)
                return null;

            // A page cannot be scrolled past its end: the corner is kept within the content, as a browser keeps it.
            var farthest = Math.Max(0, GetContentHeight(0) - Viewport.Height);
            return (scroll.X * 0.75, Math.Min(scroll.Y * 0.75, farthest));
        }
    }

    /// <summary>
    /// Tells a <see cref="MediaType.Screen"/> document where the host is showing it, so fixed and sticky boxes and fixed background images are
    /// where that puts them when it is next painted and queried (text, links, form controls, accessibility bounds).
    /// </summary>
    /// <param name="viewport">the visible part of the surface, in points from its top-left</param>
    /// <returns>the regions that look different now and have to be painted again; empty for a paged document or when nothing moved</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public IReadOnlyList<DirtyRegion> SetViewport(Rect viewport)
    {
        _ = Pages;
        _viewport = viewport;

        // What runs on a scroll or view timeline is due a step, though no time passes.
        _container.AnimationClock?.NotifyViewportChanged();
        return ApplyViewport();
    }

    /// <summary>
    /// Whether the laid-out <see cref="MediaType.Screen"/> document has a <c>background-attachment: fixed</c> image. That image sits under its box's
    /// content and over the backgrounds behind it, so it cannot be drawn as a separate layer the way <see cref="DocumentPaintLayer.ViewportAttached"/>
    /// boxes are: a host that scrolls a painted surface natively would show it moving with the content until it is painted again. Such a host paints
    /// the visible part of the page afresh on every scroll step instead. Always <see langword="false"/> for a paged document.
    /// </summary>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public bool HasViewportBackgrounds
    {
        get
        {
            _ = Pages;
            return _container.View.HasFixedBackground(_container);
        }
    }

    /// <summary>
    /// Whether the last <see cref="SetViewport"/> moved a box between the layer a host paints under its scroller (<see cref="DocumentPaintLayer.Content"/>) and the
    /// one over it (<see cref="DocumentPaintLayer.ViewportAttached"/>): a sticky box began to stick or was released. The regions it returned then have to be painted
    /// again in the content layer too, where the box was; when it is <see langword="false"/> only the attached layer changed, and a box that merely moves while held
    /// needs no repaint of the content layer.
    /// </summary>
    public bool ViewportLayersChanged { get; private set; }

    private IReadOnlyList<DirtyRegion> ApplyViewport()
    {
        ViewportLayersChanged = false;
        if (!_container.Continuous || _container.FragmentTree is not { Fragmentainers.Count: > 0 } tree)
            return [];

        // A continuous document has no page box, so a fragment's layout position is its position on the surface scaled to layout units.
        var ppp = _unitsPerPoint;
        var visible = Viewport;
        var layoutViewport = new Rect(visible.X * ppp, visible.Y * ppp, visible.Width * ppp, visible.Height * ppp);
        var dirty = _container.View.Apply(_container, layoutViewport);
        ViewportLayersChanged = _container.View.LayersChanged;

        if (dirty.Count == 0)
            return [];

        // What was recorded for the old places is stale.
        _textRuns = null;
        _annotations = null;

        const double bleed = 24; // a shadow, an outline or a descendant that overflows the box
        var regions = new List<DirtyRegion>(dirty.Count);
        foreach (var rect in dirty)
        {
            var x = rect.X / ppp;
            var y = rect.Y / ppp;
            regions.Add(new DirtyRegion(0, new Rect(x - bleed, y - bleed, (rect.Width / ppp) + (2 * bleed), (rect.Height / ppp) + (2 * bleed))));
        }

        return regions;
    }

    /// <summary>The pages of the laid-out document, in order.</summary>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public IReadOnlyList<DocumentPage> Pages
    {
        get
        {
            ThrowIfDisposed();
            return _pages ?? throw new InvalidOperationException("Call LayoutAsync before reading the pages.");
        }
    }

    /// <summary>
    /// Paints one page onto <paramref name="canvas"/>.
    /// </summary>
    /// <param name="pageIndex">the zero-based index of the page, from 0 to <c>Pages.Count - 1</c></param>
    /// <param name="canvas">the canvas to draw on: the size of the page's sheet in layout units, origin at its top-left corner</param>
    /// <returns>a task that completes when the page is drawn</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    /// <param name="layer">which part to draw: everything (the default), or one of the two layers a host that scrolls natively draws separately</param>
    public async ValueTask PaintPageAsync(int pageIndex, Canvas canvas, DocumentPaintLayer layer = DocumentPaintLayer.All)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        var pages = Pages;
        if ((uint)pageIndex >= (uint)pages.Count)
            throw new ArgumentOutOfRangeException(nameof(pageIndex), pageIndex, $"The document has {pages.Count} page(s).");

        // A restyle that is still loading the source again has dropped the fragments the cached pages describe (a host that keeps handling input
        // while it awaits one can ask for a paint in between); there is nothing to draw until the new layout is in, and the result of the restyle
        // names the regions to paint again.
        if (_painter is not { } painter || (uint)pageIndex >= (uint)painter.Fragmentainers.Count)
            return;

        var fragmentainer = painter.Fragmentainers[pageIndex];
        if (layer == DocumentPaintLayer.ViewportAttached)
        {
            if (_container.Continuous)
                _painter.PaintAttached(fragmentainer, () => new CanvasLease(canvas));

            return;
        }

        if (layer == DocumentPaintLayer.Animated)
        {
            if (_container.Continuous && _container.AnimationClock?.OverlayFor(painter.Fragmentainers) is { } plan)
            {
                _container.View.Layer = layer;
                try
                {
                    painter.PaintAnimated(fragmentainer, plan.Roots, () => new CanvasLease(canvas));
                }
                finally
                {
                    _container.View.Layer = DocumentPaintLayer.All;
                }
            }

            return;
        }

        _container.View.Layer = layer;
        if (layer == DocumentPaintLayer.Content && _container.Continuous)
            _container.OverlayBoxes = _container.AnimationClock?.OverlayFor(painter.Fragmentainers)?.Boxes;

        try
        {
            await _painter.PaintPageAsync(
                fragmentainer,
                pageIndex + 1,
                () => new CanvasLease(canvas),
                (x, y) =>
                {
                    canvas.PushTransform(Matrix3x2.CreateTranslation((float)(x * _unitsPerPoint), (float)(y * _unitsPerPoint)));
                    return new TransformScope(canvas);
                });
        }
        finally
        {
            _container.View.Layer = DocumentPaintLayer.All;
            _container.OverlayBoxes = null;
        }
    }

    /// <summary>
    /// Puts the links of one page on <paramref name="canvas"/> - <see cref="Canvas.AddLink"/> for a link to an address,
    /// <see cref="Canvas.AddDestinationLink"/> for a link to a place in the document - and names on it the places on this page that links
    /// lead to (<see cref="Canvas.AddDestination"/>), so a canvas for a format with hyperlinks writes them. Call it for each page <b>after every
    /// page has been painted</b>: where a link is, if a transform moved what it covers, is only known once its page has been painted, and a link
    /// can lead to a page that comes later. A canvas with no hyperlinks ignores it.
    /// </summary>
    /// <param name="pageIndex">the zero-based index of the page <paramref name="canvas"/> draws</param>
    /// <param name="canvas">the canvas of that page</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public void PaintLinks(int pageIndex, Canvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        var pages = Pages;
        if ((uint)pageIndex >= (uint)pages.Count)
            throw new ArgumentOutOfRangeException(nameof(pageIndex), pageIndex, $"The document has {pages.Count} page(s).");

        var units = _unitsPerPoint;
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in Annotations.Links)
        {
            // The place this link leads to, when it is on this page.
            if (link.Anchor is { } anchorId && link.Destination is { } destination && destination.PageIndex == pageIndex && named.Add(anchorId))
                canvas.AddDestination(anchorId, destination.Top * units);

            if (link.PageIndex != pageIndex)
                continue;

            var bounds = new Rect(link.Bounds.X * units, link.Bounds.Y * units, link.Bounds.Width * units, link.Bounds.Height * units);
            var quad = link.Quad is { } corners ? corners.Select(c => new PaintPoint(c.X * units, c.Y * units)).ToArray() : null;
            var handle = link.Anchor is { } anchor && link.Destination is not null
                ? canvas.AddDestinationLink(bounds, anchor, quad)
                : canvas.AddLink(bounds, link.Uri ?? string.Empty, quad);

            if (handle is not null && link.Source is { } source && StructureTagSink is { } sink)
            {
                var name = GetAccessibilityTree().NodeFor(source.Box)?.Name;
                sink.LinkAdded(source, handle, string.IsNullOrWhiteSpace(name) ? link.Uri ?? link.Anchor : name, link.Destination?.Target);
            }
        }
    }

    /// <summary>
    /// The pointer the document asks for at a point of a page: the <c>cursor</c> of the innermost element under it that receives pointer
    /// events (<c>pointer-events: none</c> lets the point fall through to what is beneath), with <c>auto</c> resolved to the pointer for
    /// a link, the text pointer over text, or the default one.
    /// </summary>
    /// <param name="pageIndex">the zero-based index of the page</param>
    /// <param name="x">the distance from the left edge of the sheet, in points</param>
    /// <param name="y">the distance from the top edge of the sheet, in points</param>
    /// <returns>the cursor; the default one when nothing is under the point</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public DocumentCursor GetCursorAt(int pageIndex, double x, double y)
    {
        ThrowIfNotAPage(pageIndex);
        var fragmentainers = _container.FragmentTree?.Fragmentainers ?? [];
        // A page whose fragments are not there (the layout is being replaced) has nothing at the point.
        if ((uint)pageIndex >= (uint)fragmentainers.Count)
            return new DocumentCursor(CursorShape.Default, []);
        if (FrameHit(pageIndex, x, y) is { } inFrame)
            return inFrame.Child.GetCursorAt(0, x - inFrame.X, y - inFrame.Y);
        // A scrollbar is the system's arrow, whatever the box under it asks for.
        if (pageIndex == 0 && _container.View.HasScrollContainers(_container) && _container.View.ScrollbarAt(_container, x * _unitsPerPoint, y * _unitsPerPoint) is not null)
            return new DocumentCursor(CursorShape.Default, []);

        return CursorQueries.At(_container, fragmentainers[pageIndex], x, y);
    }

    /// <summary>
    /// What the document says about a point for a host that handles pointer and touch input: whether the element there is inert, which
    /// gestures a touch starting there may begin (<c>touch-action</c>), and whether its text may be selected (<c>user-select</c>). A host
    /// that scrolls and zooms the page itself consults it at touch-down to decide whether to pan or to hand the gesture to the page.
    /// </summary>
    /// <param name="pageIndex">the zero-based index of the page</param>
    /// <param name="x">the distance from the left edge of the sheet, in points</param>
    /// <param name="y">the distance from the top edge of the sheet, in points</param>
    /// <returns>the interaction at the point; everything allowed where there is no element</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public DocumentInteraction GetInteractionAt(int pageIndex, double x, double y)
    {
        ThrowIfNotAPage(pageIndex);
        var fragmentainers = _container.FragmentTree?.Fragmentainers ?? [];
        // A page whose fragments are not there (the layout is being replaced) has nothing at the point.
        if ((uint)pageIndex >= (uint)fragmentainers.Count)
            return new DocumentInteraction(false, TouchActions.All, true);
        if (FrameHit(pageIndex, x, y) is { } inFrame)
            return inFrame.Child.GetInteractionAt(0, x - inFrame.X, y - inFrame.Y);
        return CursorQueries.InteractionAt(_container, fragmentainers[pageIndex], x, y);
    }

    /// <summary>
    /// Puts the areas of one page that ask for a pointer of their own on <paramref name="canvas"/> (<see cref="Canvas.AddCursor"/>), in paint
    /// order, so a canvas for a surface that is pointed at records them for the host to hit-test. An element whose <c>cursor</c> is <c>auto</c>
    /// is listed only when it is a link, and one with <c>pointer-events: none</c> is not listed at all. A canvas for a format with no pointer
    /// ignores the calls.
    /// </summary>
    /// <param name="pageIndex">the zero-based index of the page <paramref name="canvas"/> draws</param>
    /// <param name="canvas">the canvas of that page</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public void PaintCursors(int pageIndex, Canvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ThrowIfNotAPage(pageIndex);
        var fragmentainers = _container.FragmentTree?.Fragmentainers ?? [];
        if ((uint)pageIndex >= (uint)fragmentainers.Count)
            return;

        var units = _unitsPerPoint;
        foreach (var (bounds, cursor) in CursorQueries.Regions(_container, fragmentainers[pageIndex]))
            canvas.AddCursor(new Rect(bounds.X * units, bounds.Y * units, bounds.Width * units, bounds.Height * units), cursor.Shape, cursor.Images.Count == 0 ? null : cursor.Images);
    }

    /// <summary>
    /// Puts what each part of one page is - the roles, names and states of the <see cref="GetAccessibilityTree">accessibility tree</see> - on
    /// <paramref name="canvas"/> as <see cref="Canvas.AddSemanticRegion"/> calls, in reading order, so a canvas for a format that carries them (SVG)
    /// writes a drawing that assistive technology can read. A part that a reader gets nothing from (a container, a run of text) is left out. A
    /// canvas that ignores them is unaffected.
    /// </summary>
    /// <param name="pageIndex">the zero-based index of the page <paramref name="canvas"/> draws</param>
    /// <param name="canvas">the canvas of that page</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public void PaintAccessibility(int pageIndex, Canvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ThrowIfNotAPage(pageIndex);
        var units = _unitsPerPoint;
        foreach (var node in GetAccessibilityTree().Nodes)
        {
            if (RoleResolver.AriaName(node.Role) is not { } role || node.Role is AccessibilityRole.Document or AccessibilityRole.Presentation)
                continue;

            foreach (var part in node.Bounds)
            {
                if (part.PageIndex != pageIndex)
                    continue;

                var bounds = new Rect(part.Bounds.X * units, part.Bounds.Y * units, part.Bounds.Width * units, part.Bounds.Height * units);
                canvas.AddSemanticRegion(bounds, SemanticInfoOf(node, role));
            }
        }
    }

    private static SemanticInfo SemanticInfoOf(AccessibilityNode node, string role)
    {
        var properties = new Dictionary<string, string>();

        static string State(ToggleState state) => state == ToggleState.Mixed ? "mixed" : state == ToggleState.True ? "true" : "false";

        if (node.Checked != ToggleState.None)
            properties["aria-checked"] = State(node.Checked);
        if (node.Pressed != ToggleState.None)
            properties["aria-pressed"] = State(node.Pressed);
        if (node.Expanded is { } expanded)
            properties["aria-expanded"] = expanded ? "true" : "false";
        if (node.Selected is { } selected)
            properties["aria-selected"] = selected ? "true" : "false";
        if (node.Disabled)
            properties["aria-disabled"] = "true";
        if (node.Required)
            properties["aria-required"] = "true";
        if (node.ReadOnly)
            properties["aria-readonly"] = "true";
        if (node.Invalid)
            properties["aria-invalid"] = "true";
        if (node.Busy)
            properties["aria-busy"] = "true";
        if (node.Modal)
            properties["aria-modal"] = "true";
        if (node.Current is { Length: > 0 } current)
            properties["aria-current"] = current;
        if (node.Live != LiveSetting.Off)
            properties["aria-live"] = node.Live == LiveSetting.Assertive ? "assertive" : "polite";
        if (node.PositionInSet > 0 && node.SetSize > 0)
        {
            properties["aria-posinset"] = node.PositionInSet.ToString(System.Globalization.CultureInfo.InvariantCulture);
            properties["aria-setsize"] = node.SetSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return new SemanticInfo(role)
        {
            Name = node.Name,
            Description = node.Description,
            Language = node.Language,
            Level = node.Level,
            Id = node.Id,
            Properties = properties.Count > 0 ? properties : null,
        };
    }

    /// <summary>The document's cookies (<see cref="HtmlDocumentOptions.CookieJar"/>, or the jar the document made), shared with its frames; <see cref="PeachBrackets.Cookies.CookieJar.CreateStore"/> is the Cookie Store API of an address.</summary>
    public PeachBrackets.Cookies.CookieJar CookieJar => _container.CookieJar;

    /// <summary>
    /// What the pages hold besides pixels: the links, the outline and the form controls, positioned on their pages in points.
    /// </summary>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public DocumentAnnotations Annotations
    {
        get
        {
            _ = Pages;
            return _annotations ??= WithFrameLinks(DocumentAnnotationCollector.Collect(_container, _container.FragmentTree?.Fragmentainers ?? [], GetAccessibilityTree));
        }
    }

    /// <summary>
    /// The text of the document as it was laid out, one run per line of a block, in reading order, positioned on its page in points (the space
    /// <see cref="Annotations"/> uses) with the x position of every character: what a consumer needs to build text selection, copy and find.
    /// Needs <see cref="HtmlDocumentOptions.RecordTextRuns"/>. Text drawn vertically, in a margin box or in a footnote is not included, and
    /// text moved by a transform is reported where layout put it.
    /// </summary>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> was not set</exception>
    public IReadOnlyList<TextRun> TextRuns
    {
        get
        {
            _ = Pages;
            if (!_recordTextRuns)
                throw new InvalidOperationException("Set HtmlDocumentOptions.RecordTextRuns before loading the document to read its text runs.");

            return _textRuns ??= TextRunCollector.Collect(_container, _container.FragmentTree?.Fragmentainers ?? []);
        }
    }

    /// <summary>The text runs on one page, in reading order.</summary>
    /// <param name="pageIndex">the zero-based index of the page</param>
    /// <returns>the runs of that page</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> was not set</exception>
    public IReadOnlyList<TextRun> GetTextRuns(int pageIndex)
    {
        ThrowIfNotAPage(pageIndex);
        return [.. TextRuns.Where(run => run.PageIndex == pageIndex)];
    }

    /// <summary>
    /// The character at a point of a page: the position of the start of the character the point is over, in <see cref="TextRuns"/>. A point
    /// in a gap or margin is taken to the nearest line, and one beyond a line's end to its nearest character.
    /// </summary>
    /// <param name="pageIndex">the zero-based index of the page</param>
    /// <param name="x">the distance from the left edge of the sheet, in points</param>
    /// <param name="y">the distance from the top edge of the sheet, in points</param>
    /// <returns>the position, or null if the page has no text</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> was not set</exception>
    public TextPosition? HitTest(int pageIndex, double x, double y)
    {
        ThrowIfNotAPage(pageIndex);
        return Selectable(TextRunQueries.HitTest(TextRuns, pageIndex, x, y, caret: false));
    }

    /// <summary>
    /// The place between two characters nearest a point of a page, where a text cursor or the end of a drag selection goes. See
    /// <see cref="HitTest"/>, which gives the character itself.
    /// </summary>
    /// <param name="pageIndex">the zero-based index of the page</param>
    /// <param name="x">the distance from the left edge of the sheet, in points</param>
    /// <param name="y">the distance from the top edge of the sheet, in points</param>
    /// <returns>the position, or null if the page has no text</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> was not set</exception>
    public TextPosition? GetCaretPosition(int pageIndex, double x, double y)
    {
        ThrowIfNotAPage(pageIndex);
        return Selectable(TextRunQueries.HitTest(TextRuns, pageIndex, x, y, caret: true));
    }

    /// <summary>The rectangles, one per line and in points, that cover the text between two positions: what to fill to show a selection.</summary>
    /// <param name="from">where the selection starts (either end may come first)</param>
    /// <param name="to">where it ends, not included</param>
    /// <returns>the rectangles, each as tall as its line's font</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> was not set</exception>
    public IReadOnlyList<Rect> GetSelectionRects(TextPosition from, TextPosition to) => TextRunQueries.SelectionRects(TextRuns, from, to);

    /// <summary>
    /// The plain text between two positions as it would be copied: a line break between blocks and at a forced break (a <c>pre</c> line, a
    /// <c>&lt;br&gt;</c>), a single space where a paragraph wrapped, and no space that was not in the text.
    /// </summary>
    /// <param name="from">where the text starts (either end may come first)</param>
    /// <param name="to">where it ends, not included</param>
    /// <returns>the text</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> was not set</exception>
    public string GetText(TextPosition from, TextPosition to) =>
        TextRunQueries.GetText(TextRuns, from, to, slice => slice.Word.OwnerBox.EffectiveUserSelect == Css.UserSelect.None || slice.Word.OwnerBox.IsInert);

    /// <summary>
    /// A position the reader may start a selection at: <see langword="null"/> over text whose <c>user-select</c> is <c>none</c>, so a host that
    /// begins a selection from <see cref="HitTest"/> or <see cref="GetCaretPosition"/> never starts one there. <see cref="GetText"/> likewise
    /// leaves such text out of what it returns.
    /// </summary>
    private TextPosition? Selectable(TextPosition? position)
    {
        if (position is not { } p || (uint)p.RunIndex >= (uint)TextRuns.Count)
            return position;

        var run = TextRuns[p.RunIndex];
        if (run.Slices.Count == 0)
            return position;

        var slice = run.Slices[0];
        foreach (var candidate in run.Slices)
        {
            if (candidate.TextStart <= p.CharIndex)
                slice = candidate;
        }

        return slice.Word.OwnerBox.EffectiveUserSelect == Css.UserSelect.None || slice.Word.OwnerBox.IsInert ? null : position;
    }

    /// <summary>The colour of the text caret at a position (<c>caret-color</c>; <c>auto</c> is the text colour), for a host that draws one.</summary>
    /// <param name="position">a position in <see cref="TextRuns"/></param>
    /// <returns>the colour, or <see langword="null"/> when the position is not in the text</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> was not set</exception>
    public PaintColor? GetCaretColor(TextPosition position)
    {
        var runs = TextRuns;
        if ((uint)position.RunIndex >= (uint)runs.Count || runs[position.RunIndex].Slices.Count == 0)
            return null;

        var run = runs[position.RunIndex];
        var slice = run.Slices[0];
        foreach (var candidate in run.Slices)
        {
            if (candidate.TextStart <= position.CharIndex)
                slice = candidate;
        }

        return slice.Word.OwnerBox.ActualCaretColor;
    }

    /// <summary>
    /// What the document is to an assistive technology: a tree of the parts of the page that mean something to a reader, each with its role
    /// (heading, link, list, table cell, landmark, button...), the name it is called by, its state, the language of its content and where it is on
    /// its pages. An element has the role HTML gives it, or the one its <c>role</c> attribute names; its name comes from <c>aria-labelledby</c>,
    /// <c>aria-label</c>, its label, its content or its <c>title</c>. A host that has an accessibility tree (UI Automation on Windows, an
    /// accessibility node provider on Android) builds it from this one. The tree is built when it is first asked for and kept until the
    /// document is laid out again.
    /// </summary>
    /// <returns>the tree</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public AccessibilityTree GetAccessibilityTree()
    {
        _ = Pages;
        return _container.SemanticTree;
    }

    /// <summary>The innermost part of the page at a point, as the accessibility tree describes it: what a reader that is pointed at the page, as by touch, lands on.</summary>
    /// <param name="pageIndex">the zero-based index of the page</param>
    /// <param name="x">the distance from the left edge of the sheet, in points</param>
    /// <param name="y">the distance from the top edge of the sheet, in points</param>
    /// <returns>the node, or null if the point is over nothing in the tree</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    public AccessibilityNode? GetAccessibilityNodeAt(int pageIndex, double x, double y)
    {
        ThrowIfNotAPage(pageIndex);
        return GetAccessibilityTree().NodeAt(pageIndex, x, y);
    }

    /// <summary>Finds every place a string occurs in the text of the document, as <see cref="GetText"/> reads it.</summary>
    /// <param name="query">the text to look for</param>
    /// <param name="ignoreCase">whether to ignore the case of letters (ordinal, not culture aware)</param>
    /// <returns>where each occurrence starts and ends, in order; empty if there is none</returns>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> is null</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> was not set</exception>
    public IReadOnlyList<TextRange> FindText(string query, bool ignoreCase = false)
    {
        ArgumentNullException.ThrowIfNull(query);
        return TextRunQueries.Find(TextRuns, query, ignoreCase);
    }

    /// <summary>The word at a position, as a double click selects it, or null if the position is not in any text.</summary>
    /// <param name="position">a position in <see cref="TextRuns"/></param>
    /// <returns>the range of the word</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> was not set</exception>
    public TextRange? GetWordAt(TextPosition position) => TextRunQueries.WordAt(TextRuns, position);

    /// <summary>The whole block (paragraph, list item, <c>pre</c>) at a position, as a triple click selects it, or null if the position is not in any text.</summary>
    /// <param name="position">a position in <see cref="TextRuns"/></param>
    /// <returns>the range of the block</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> was not set</exception>
    public TextRange? GetBlockAt(TextPosition position) => TextRunQueries.BlockAt(TextRuns, position);

    /// <summary>
    /// Selects the text between pairs of positions of <see cref="TextRuns"/>, painted by <see cref="PaintPageAsync"/> in the document's
    /// <c>::selection</c> style: the background fills the selected characters (and the spaces between selected words), and a <c>color</c> the
    /// rules set replaces the text colour. Pass null or no ranges to clear the selection. Repaint the pages to show a change.
    /// </summary>
    /// <param name="ranges">the selected ranges, as <see cref="FindText"/>, <see cref="GetWordAt"/> and <see cref="GetBlockAt"/> return them</param>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> or <see cref="HtmlDocumentOptions.EnableSelectionStyling"/> was not set</exception>
    public void SetSelectedRanges(IEnumerable<TextRange>? ranges)
    {
        var runs = TextRuns;
        if (!_selectionStyling)
            throw new InvalidOperationException("Set HtmlDocumentOptions.EnableSelectionStyling before loading the document to paint a selection.");

        _selectedRanges = ranges?.ToArray() ?? [];
        _container.SelectionModel = _selectedRanges.Count == 0 ? null : SelectionModel.Build(runs, _selectedRanges);
    }

    // The document can be loaded again from what it was loaded from: markup, or the tree a script host left (which a layout probe is loaded from).
    private string? _source;
    private bool _hasReloadSource;
    private HtmlDocumentOptions? _options;
    private bool _textEdited;
    private HashSet<PeachBrackets.Dom.Element> _pointerChain = [];
    private bool _pressed;
    private PeachBrackets.Dom.Element? _focused;
    private bool _focusVisible;
    private InteractionState _interaction = new();

    private readonly List<(string Name, int Priority, int Order, TextRange[] Ranges)> _highlights = [];
    private int _highlightOrder;

    /// <summary>
    /// Paints the text between pairs of positions of <see cref="TextRuns"/> in a named highlight: the rules of <c>::highlight(<i>name</i>)</c> style
    /// it, as the CSS Custom Highlight API does for ranges a page registers. The names <c>spelling-error</c>, <c>grammar-error</c> and
    /// <c>target-text</c> are the built-in highlights (<c>::spelling-error</c> and so on), which an embedder applies to what its checker or find
    /// finds. A highlight with no rule matching paints nothing. Highlights are painted lowest <paramref name="priority"/> first, equal priorities in
    /// the order they were first set, the built-in ones below the custom ones, and the selection over all of them; where several change the text
    /// colour the one painted last wins. Setting a name again replaces its ranges. Repaint the pages to show a change; a text edit removes every
    /// highlight, since the positions they hold no longer mean the same text.
    /// </summary>
    /// <param name="name">the highlight's name: a CSS identifier, without the <c>::highlight()</c> around it</param>
    /// <param name="ranges">the highlighted ranges; null or none removes the highlight</param>
    /// <param name="priority">where it is painted among the custom highlights; higher is painted later, over the others</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or is not a CSS identifier</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> or <see cref="HtmlDocumentOptions.EnableSelectionStyling"/> was not set</exception>
    public void SetHighlight(string name, IEnumerable<TextRange>? ranges, int priority = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!IsCssIdentifier(name))
            throw new ArgumentException("A highlight name is a CSS identifier.", nameof(name));

        _ = TextRuns;
        if (!_selectionStyling)
            throw new InvalidOperationException("Set HtmlDocumentOptions.EnableSelectionStyling before loading the document to paint highlights.");

        var existing = _highlights.FindIndex(h => h.Name == name);
        var order = existing >= 0 ? _highlights[existing].Order : _highlightOrder++;
        var array = ranges?.ToArray() ?? [];
        if (existing >= 0) _highlights.RemoveAt(existing);
        if (array.Length > 0) _highlights.Add((name, priority, order, array));

        RebuildHighlights();
    }

    /// <summary>
    /// Finds the text a URL text fragment directive names (the <c>text=[prefix-,]start[,end][,-suffix]</c> after <c>#:~:</c>) and paints it in the
    /// <c>::target-text</c> style - what a browser does when a link carries one. The match is case-insensitive over the document's text, the first
    /// one whose prefix and suffix are around it; an <c>end</c> extends it to the next occurrence of that text. A directive that matches nothing
    /// removes the <c>target-text</c> highlight. Several <c>text=</c> terms joined by <c>&amp;</c> are tried in order. Repaint the pages to show it.
    /// </summary>
    /// <param name="directive">the directive, such as <c>text=quick%20brown,fox</c>; percent-encoding is decoded</param>
    /// <returns>the range it matched, or null</returns>
    /// <exception cref="ArgumentNullException"><paramref name="directive"/> is null</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> or <see cref="HtmlDocumentOptions.EnableSelectionStyling"/> was not set</exception>
    public TextRange? ApplyTextFragmentDirective(string directive)
    {
        ArgumentNullException.ThrowIfNull(directive);
        var runs = TextRuns;

        TextRange? match = null;
        foreach (var term in directive.Split('&'))
        {
            if (!term.StartsWith("text=", StringComparison.Ordinal)) continue;

            match = MatchTextDirective(runs, term.Substring(5));
            if (match is not null) break;
        }

        SetHighlight("target-text", match is { } found ? [found] : null);
        return match;
    }

    private TextRange? MatchTextDirective(IReadOnlyList<TextRun> runs, string term)
    {
        if (runs.Count == 0) return null;

        var parts = term.Split(',').Select(Uri.UnescapeDataString).ToList();
        string? prefix = null;
        string? suffix = null;
        if (parts.Count > 1 && parts[0].EndsWith('-')) { prefix = parts[0][..^1]; parts.RemoveAt(0); }
        if (parts.Count > 1 && parts[^1].StartsWith('-')) { suffix = parts[^1][1..]; parts.RemoveAt(parts.Count - 1); }
        if (parts.Count is < 1 or > 2 || parts[0].Length == 0) return null;

        var start = parts[0];
        var end = parts.Count == 2 ? parts[1] : null;
        var origin = new TextPosition(0, 0);
        var last = new TextPosition(runs.Count - 1, runs[^1].Text.Length);

        foreach (var candidate in FindText(start, ignoreCase: true))
        {
            if (prefix is not null && !GetText(origin, candidate.Start).TrimEnd().EndsWith(prefix.Trim(), StringComparison.OrdinalIgnoreCase)) continue;

            var range = candidate;
            if (end is not null)
            {
                var tail = FindText(end, ignoreCase: true).Where(e => e.Start.CompareTo(candidate.End) >= 0).Cast<TextRange?>().FirstOrDefault();
                if (tail is null) continue;
                range = new TextRange(candidate.Start, tail.Value.End);
            }

            if (suffix is not null && !GetText(range.End, last).TrimStart().StartsWith(suffix.Trim(), StringComparison.OrdinalIgnoreCase)) continue;

            return range;
        }

        return null;
    }

    /// <summary>Removes a named highlight (<see cref="SetHighlight"/> with no ranges).</summary>
    /// <param name="name">the highlight's name</param>
    /// <returns>whether there was one</returns>
    public bool RemoveHighlight(string name)
    {
        var removed = _highlights.RemoveAll(h => h.Name == name) > 0;
        if (removed) RebuildHighlights();
        return removed;
    }

    /// <summary>Removes every named highlight; the selection is not one.</summary>
    public void ClearHighlights()
    {
        _highlights.Clear();
        RebuildHighlights();
    }

    /// <summary>The names of the highlights set, in the order they are painted.</summary>
    public IReadOnlyList<string> HighlightNames => [.. OrderedHighlights().Select(h => h.Name)];

    private IEnumerable<(string Name, int Priority, int Order, TextRange[] Ranges)> OrderedHighlights() => _highlights
        .OrderBy(h => BuiltInHighlightRank(h.Name) is { } rank ? rank : int.MaxValue / 2)
        .ThenBy(h => h.Priority)
        .ThenBy(h => h.Order);

    // The built-in highlights sit below every custom one, in the order CSS Pseudo-Elements 4 lists them.
    private static int? BuiltInHighlightRank(string name) => name switch
    {
        "spelling-error" => 0,
        "grammar-error" => 1,
        "target-text" => 2,
        _ => null
    };

    private static string HighlightPseudoName(string name) => BuiltInHighlightRank(name) is not null ? name : $"highlight({name})";

    private void RebuildHighlights()
    {
        var runs = TextRuns;
        _container.HighlightLayers = _highlights.Count == 0
            ? []
            : OrderedHighlights().Select(h => new HtmlContainerInt.HighlightLayer(HighlightPseudoName(h.Name), SelectionModel.Build(runs, h.Ranges))).ToArray();
    }

    private static bool IsCssIdentifier(string name)
    {
        if (name.Length == 0 || char.IsDigit(name[0]) || (name[0] == '-' && name.Length > 1 && char.IsDigit(name[1])) || name == "-") return false;
        foreach (var c in name)
        {
            if (!(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c > 0x7F)) return false;
        }

        return true;
    }

    /// <summary>
    /// The document's selection: an anchor and a focus, movement by character, word, line and block, and the text and rectangles of what is
    /// selected, for a consumer to drive from its pointer and keyboard events. With <see cref="HtmlDocumentOptions.EnableSelectionStyling"/> it paints
    /// itself through <see cref="SetSelectedRanges"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> was not set</exception>
    public DocumentSelection Selection
    {
        get
        {
            _ = TextRuns;
            return _selection ??= new DocumentSelection(this);
        }
    }

    internal bool SelectionStylingEnabled => _selectionStyling;

    /// <summary>
    /// The innermost element the text at a position belongs to - the element a character of <see cref="TextRuns"/> was written in - or null if
    /// the position is not in the text.
    /// </summary>
    /// <param name="position">a position in <see cref="TextRuns"/></param>
    /// <returns>the element, or null</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> was not set</exception>
    public DocumentElement? GetElementAt(TextPosition position)
    {
        var runs = TextRuns;
        if ((uint)position.RunIndex >= (uint)runs.Count)
            return null;

        var run = runs[position.RunIndex];
        if (run.Slices.Count == 0)
            return null;

        // The word the character is in (the one before it at an edge between two).
        var slice = run.Slices[0];
        foreach (var candidate in run.Slices)
        {
            if (candidate.TextStart <= position.CharIndex)
                slice = candidate;
        }

        var box = slice.Word.OwnerBox;
        while (box.HtmlTag is null && box.ParentBox is { } parent)
            box = parent;

        return box.HtmlTag is null ? null : Wrap(box);
    }

    /// <summary>
    /// Tells the document where the pointer is and whether its button is down, so the rules that use <c>:hover</c> and <c>:active</c> apply to
    /// the element under it and to its ancestors. The point is resolved like <see cref="GetElementAt(int, double, double)"/> (an element with
    /// <c>pointer-events: none</c> lets it through). When no style rule uses the state, or the state is the one already in force, nothing is
    /// done. Otherwise the document is cascaded and laid out again with the new state - so a rule may change anything, including the size of
    /// an element - and the result names what to repaint: the elements whose state changed when nothing moved, or every page from the first
    /// one that did. <see cref="DocumentElement"/> handles taken before the call no longer refer to the document and must be taken again.
    /// Selection and highlights are kept when the text is unchanged.
    /// </summary>
    /// <param name="pageIndex">the zero-based index of the page the pointer is over</param>
    /// <param name="x">the distance from the left edge of the sheet, in points</param>
    /// <param name="y">the distance from the top edge of the sheet, in points</param>
    /// <param name="pressed">whether the primary button is down</param>
    /// <param name="measuringCanvas">a canvas to measure text on, as <see cref="LayoutAsync"/> takes</param>
    /// <returns>whether the state was applied and the regions to repaint</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public ValueTask<UpdateResult> SetPointerStateAsync(int pageIndex, double x, double y, bool pressed, Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(measuringCanvas);
        ThrowIfNotAPage(pageIndex);
        return _frames.Count > 0 || _pointerFrame is not null ? SetPointerStateInFramesAsync(pageIndex, x, y, pressed, measuringCanvas) : SetPointerStateCoreAsync(pageIndex, x, y, pressed, measuringCanvas);
    }

    private ValueTask<UpdateResult> SetPointerStateCoreAsync(int pageIndex, double x, double y, bool pressed, Canvas measuringCanvas)
    {
        var fragmentainers = _container.FragmentTree?.Fragmentainers ?? [];
        var chain = (uint)pageIndex < (uint)fragmentainers.Count && StyleUpdater.ElementAt(_container, fragmentainers[pageIndex], x, y) is { } box ? ChainOf(box) : [];
        return ApplyStateAsync(chain, pressed, _focused, _focusVisible, measuringCanvas);
    }

    /// <summary>Tells the document the pointer left it, which ends <c>:hover</c> and <c>:active</c>. See <see cref="SetPointerStateAsync"/>.</summary>
    /// <param name="measuringCanvas">a canvas to measure text on</param>
    /// <returns>whether the state was applied and the regions to repaint</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public ValueTask<UpdateResult> ClearPointerStateAsync(Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(measuringCanvas);
        _ = Pages;
        return _pointerFrame is not null ? ClearPointerStateInFramesAsync(measuringCanvas) : ClearPointerStateCoreAsync(measuringCanvas);
    }

    private ValueTask<UpdateResult> ClearPointerStateCoreAsync(Canvas measuringCanvas)
    {
        return ApplyStateAsync([], false, _focused, _focusVisible, measuringCanvas);
    }

    // Gives the probe the focus a script gave an element, so the style a script reads has :focus applied.
    internal ValueTask<UpdateResult> ApplyProbeFocusAsync(PeachBrackets.Dom.Element element, Canvas measuringCanvas) =>
        ApplyStateAsync(_pointerChain, _pressed, element, false, measuringCanvas, reloadInFull: true);

    /// <summary>
    /// Moves focus to an element (<c>null</c> takes it away), so the rules that use <c>:focus</c>, <c>:focus-visible</c> and <c>:focus-within</c>
    /// apply. See <see cref="SetPointerStateAsync"/> for what that costs and returns.
    /// </summary>
    /// <param name="element">the element to focus, or <see langword="null"/></param>
    /// <param name="focusVisible">whether focus came from the keyboard, which is when <c>:focus-visible</c> matches</param>
    /// <param name="measuringCanvas">a canvas to measure text on</param>
    /// <returns>whether the state was applied and the regions to repaint</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public ValueTask<UpdateResult> SetFocusAsync(DocumentElement? element, bool focusVisible, Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(measuringCanvas);
        _ = Pages;
        if (_frames.Count > 0 || _focusFrame is not null)
            return SetFocusInFramesAsync(element, focusVisible, measuringCanvas);

        return SetFocusCoreAsync(element, focusVisible, measuringCanvas);
    }

    private ValueTask<UpdateResult> SetFocusCoreAsync(DocumentElement? element, bool focusVisible, Canvas measuringCanvas)
    {
        // An inert element cannot take focus.
        var node = element is { Box.IsInert: false } ? element.Box.HtmlTag?.Node : null;
        return ApplyStateAsync(_pointerChain, _pressed, node, node is not null && focusVisible, measuringCanvas);
    }

    /// <summary>
    /// The node of the accessibility tree that has the focus (see <see cref="SetFocusAsync(DocumentElement?, bool, Canvas)"/>, <see cref="FocusAsync"/>
    /// and <see cref="MoveFocusAsync"/>), or null if none does or the element is not in the tree.
    /// </summary>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public AccessibilityNode? FocusedNode => _focusFrame?.FocusedNode ?? (_focused is not null && BoxOfElement(_focused) is not null ? GetAccessibilityTree().FindById(_container.AccessibilityIdOf(_focused)) : null);

    /// <summary>
    /// Gives the focus to a node of the accessibility tree, as <see cref="SetFocusAsync(DocumentElement?, bool, Canvas)"/> does for an element, so
    /// the document's <c>:focus</c> and <c>:focus-visible</c> rules apply to it.
    /// </summary>
    /// <param name="node">the node to focus; one that cannot be focused, or is not an element, is not applied</param>
    /// <param name="focusVisible">whether the focus came from the keyboard, so <c>:focus-visible</c> matches</param>
    /// <param name="measuringCanvas">a canvas to measure text on</param>
    /// <returns>whether the state was applied and the regions to repaint</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public ValueTask<UpdateResult> FocusAsync(AccessibilityNode node, bool focusVisible, Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(measuringCanvas);
        _ = Pages;
        if (!node.IsFocusable || _container.ElementOfAccessibilityId(node.Id) is not { } element || BoxOfElement(element) is not { } box)
        {
            return ValueTask.FromResult(UpdateResult.NotApplied("The node is not an element that can take the focus."));
        }

        return SetFocusAsync(Wrap(box), focusVisible, measuringCanvas);
    }

    /// <summary>
    /// Moves the focus to the next (or previous) tab stop, as the Tab (or Shift+Tab) key does: the nodes of <see cref="AccessibilityTree.FocusOrder"/> in
    /// turn. Past the last (or before the first) the document gives up the focus, so a host can hand it to the next control.
    /// </summary>
    /// <param name="forward">true for Tab, false for Shift+Tab</param>
    /// <param name="measuringCanvas">a canvas to measure text on</param>
    /// <returns>where the focus is now</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public async ValueTask<FocusMoveResult> MoveFocusAsync(bool forward, Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(measuringCanvas);
        if (_frames.Count > 0 || _focusFrame is not null)
            return await MoveFocusInFramesAsync(forward, measuringCanvas);

        var tree = GetAccessibilityTree();
        var next = tree.NextFocus(FocusedNode, forward);
        if (next is null)
        {
            var left = await SetFocusAsync(null, focusVisible: false, measuringCanvas);
            return new FocusMoveResult(null, true, left);
        }

        return new FocusMoveResult(next, false, await FocusAsync(next, focusVisible: true, measuringCanvas));
    }

    // The source positions of an element and of the elements that contain it.
    private static HashSet<PeachBrackets.Dom.Element> ChainOf(CssBox box)
    {
        var chain = new HashSet<PeachBrackets.Dom.Element>();
        for (var current = box; current is not null; current = current.ParentBox)
        {
            if (current.HtmlTag is { Node: { } node })
                chain.Add(node);
        }

        return chain;
    }

    private async ValueTask<UpdateResult> ApplyStateAsync(HashSet<PeachBrackets.Dom.Element> pointerChain, bool pressed, PeachBrackets.Dom.Element? focused, bool focusVisible, Canvas measuringCanvas, bool reloadInFull = false)
    {
        ThrowIfDisposed();
        var focusWithin = new HashSet<PeachBrackets.Dom.Element>();
        if (focused is not null && BoxOfElement(focused) is { } focusedBox)
            focusWithin = ChainOf(focusedBox);

        var next = new InteractionState
        {
            Hover = pointerChain,
            Active = pressed ? pointerChain : [],
            FocusWithin = focusWithin,
            Focused = focused,
            FocusVisible = focusVisible,
        };

        if (next.SameAs(_interaction))
            return UpdateResult.NotApplied("The state is already in force.");

        if (!_hasReloadSource || _options is null)
            return UpdateResult.NotApplied("Only a document loaded from HTML can be restyled for a change of state.");

        // Only a kind of state some rule reads is worth a reload: pointer state for :hover/:active, focus for the :focus family.
        var pointerChanged = !_interaction.Hover.SetEquals(next.Hover) || !_interaction.Active.SetEquals(next.Active);
        var focusChanged = !ReferenceEquals(_interaction.Focused, next.Focused) || _interaction.FocusVisible != next.FocusVisible || !_interaction.FocusWithin.SetEquals(next.FocusWithin);
        var affectsStyle = (pointerChanged && _container.PointerPseudoClassesInUse) || (focusChanged && _container.FocusPseudoClassesInUse);

        if (affectsStyle && _textEdited)
            return UpdateResult.NotApplied("The text was edited in place, which loading the document again would undo.");

        var changed = InteractionState.Difference(_interaction, next);
        var previous = _interaction;
        _pointerChain = pointerChain;
        _pressed = pressed;
        _focused = focused;
        _focusVisible = focusVisible;
        _interaction = next;
        _container.Interaction = next;

        if (!affectsStyle)
            return new UpdateResult(true, null, []);

        // A form change waiting for its restyle is not in the tags the cascade would read until the source is loaded again.
        if (!reloadInFull && _options.IncrementalRestyle && !FullRestyleForced && _restyleElements.Count == 0 && _container.FragmentTree is { } tree)
        {
            // The attempt restyles boxes in place before it finds out it cannot keep the change (a property that moves something), which is then loaded again:
            // what the elements looked like is taken before, for the transitions that load starts.
            _styleSnapshot = _container.AnimationsEnabled ? SnapshotStyles(_container.Root) : null;
            // A document that checks its restyles in place against a load also checks that the cascade results it keeps are what running the cascade again under the old state gives.
            InteractionRestyler.VerifyStoredBaselines.Value = VerifyIncrementalRestyle;
            var outcome = InteractionRestyler.TryApply(_container, previous, next, changed, tree.Fragmentainers);
            InteractionRestyler.VerifyStoredBaselines.Value = false;
            LastRestyleFallbackReason = outcome.Reason;
            if (!outcome.Applied)
                PeachBrackets.Html.Paint.PaintStatistics.Note($"restyle not applied in place: {outcome.Reason}");

            if (outcome.Applied)
            {
                _styleSnapshot = null;

                // Nothing was loaded again: whatever form change was waiting for a restyle has its answer, as it has after a reload.
                _restyleElements.Clear();
                if (VerifyIncrementalRestyle)
                    await VerifyAgainstFullRestyleAsync(measuringCanvas);

                return new UpdateResult(true, null, outcome.DirtyRegions) { Incremental = true };
            }

        }

        return await RestyleAsync(changed, measuringCanvas);
    }

    // The environment switch for the old behaviour, read once.
    private static readonly bool FullRestyleForced = Environment.GetEnvironmentVariable("PEACHPDF_FULL_RESTYLE") == "1";

    /// <summary>Why the last change of state was not applied in place, or null when it was (or none has been made). For tests and diagnostics.</summary>
    internal string? LastRestyleFallbackReason { get; private set; }

    /// <summary>When set, a restyle applied in place is checked against loading the document again: the computed style of every box and the page geometry must be the same.</summary>
    internal bool VerifyIncrementalRestyle { get; set; }

    private async ValueTask VerifyAgainstFullRestyleAsync(Canvas measuringCanvas)
    {
        var geometryBefore = GeometrySignature();
        var styleBefore = StyleDump();
        await ReloadAsync(measuringCanvas);
        var styleAfter = StyleDump();
        var geometryAfter = GeometrySignature();

        if (FirstGeometryChange(geometryBefore, geometryAfter) is { } page)
            throw new InvalidOperationException($"The restyle in place left the geometry of page {page} different from loading the document again.");

        if (styleBefore.Count != styleAfter.Count)
            throw new InvalidOperationException($"The restyle in place left {styleBefore.Count} boxes; loading the document again makes {styleAfter.Count}.");

        for (var i = 0; i < styleBefore.Count; i++)
        {
            if (styleBefore[i] != styleAfter[i])
                throw new InvalidOperationException($"The restyle in place and loading the document again style a box differently:{Environment.NewLine}{styleBefore[i]}{Environment.NewLine}{styleAfter[i]}");
        }
    }

    // Every box's computed style, in tree order, as text.
    private List<string> StyleDump()
    {
        var dump = new List<string>();
        void Walk(CssBox box)
        {
            var values = CssUtils.SnapshotProperties(box);
            var text = new System.Text.StringBuilder();
            text.Append(box.HtmlTag?.Name ?? (box.IsPseudoElement ? "::pseudo" : "#box")).Append(':');
            foreach (var name in values.Keys.OrderBy(n => n, StringComparer.Ordinal))
                text.Append(name).Append('=').Append(values[name]).Append(';');

            // What the element computes to is kept on it, and every way of restyling in place has to leave that as a load would: it is the baseline of the next restyle.
            if (box.HtmlTag?.Node is { CascadedStyle: { } cascaded } element && ReferenceEquals(element.PrimaryBox, box))
            {
                var own = box.ComputedStyle;
                box.AdoptComputedStyle(cascaded);
                var computed = CssUtils.SnapshotProperties(box);
                box.AdoptComputedStyle(own);
                text.Append("|cascaded:");
                foreach (var name in computed.Keys.OrderBy(n => n, StringComparer.Ordinal))
                    text.Append(name).Append('=').Append(computed[name]).Append(';');
            }

            dump.Add(text.ToString());
            foreach (var child in box.Boxes)
                Walk(child);
        }

        if (_container.Root is { } root)
            Walk(root);

        return dump;
    }

    // Loads the source again with the document's current state and reports what to repaint: every page from the first whose geometry moved, or
    // else the regions of the elements that changed.
    private async ValueTask<UpdateResult> RestyleAsync(HashSet<PeachBrackets.Dom.Element> changed, Canvas measuringCanvas)
    {
        // Whatever form changes were waiting for a restyle are in this one.
        _restyleElements.Clear();
        var geometryBefore = GeometrySignature();
        // The text the selection and highlights were built over (the runs are computed on demand, so they may not be there yet).
        var textBefore = _recordTextRuns && (_selectedRanges.Count > 0 || _highlights.Count > 0 || (_selection?.HasSelection ?? false)) ? TextSignature(TextRuns) : null;

        await ReloadAsync(measuringCanvas);

        var geometryAfter = GeometrySignature();
        var fragmentainers = _container.FragmentTree?.Fragmentainers ?? [];
        var regions = new List<DirtyRegion>();
        if (FirstGeometryChange(geometryBefore, geometryAfter) is { } firstPage)
        {
            for (var page = firstPage; page < _pages!.Count; page++)
                regions.Add(new DirtyRegion(page, new Rect(0, 0, _pages[page].WidthPoints, _pages[page].HeightPoints)));
        }
        else
        {
            regions.AddRange(StyleUpdater.DirtyRegionsFor(_container, changed, fragmentainers));
        }

        // The selection and highlights were built over the old runs; they carry over when the text did not change.
        if (textBefore is null)
        {
            // Nothing was selected or highlighted, so there is nothing to carry.
        }
        else if (TextSignature(TextRuns) == textBefore)
        {
            if (_selectionStyling && _selectedRanges.Count > 0)
                SetSelectedRanges(_selectedRanges);

            if (_highlights.Count > 0)
                RebuildHighlights();
        }
        else
        {
            _selectedRanges = [];
            _highlights.Clear();
            _selection?.RemoveAllRanges();
        }

        return new UpdateResult(true, null, regions);
    }

    // A paged document is as tall as the configured page. A screen document has no pages: it is laid out against a band nothing can
    // overflow, and given its real height when layout has finished.
    private static Size SheetOf(HtmlDocumentOptions options)
    {
        var scale = PageScaleOf(options);
        return new(options.PageWidthPoints * scale, options.MediaType == MediaType.Screen ? HtmlContainerInt.ContinuousBandPoints : options.PageHeightPoints * scale);
    }

    /// <summary><see cref="HtmlDocumentOptions.PageScale"/> as it applies: 1 for a screen document or a value that is not a positive finite number.</summary>
    private static double PageScaleOf(HtmlDocumentOptions options) =>
        options.MediaType != MediaType.Screen && options.PageScale > 0 && double.IsFinite(options.PageScale) ? options.PageScale : 1;

    /// <summary>
    /// The sheet once the document's own <c>@page</c> rule has been read: the configured sheet, or the rule's <c>size</c>. Both are already multiplied by
    /// the page scale (the configured sheet by <see cref="SheetOf"/>, the rule's by the parser that read it).
    /// </summary>
    private static Size ResolveSheet(HtmlContainerInt container, Size scaledSheet, bool readRuleSize = true) =>
        readRuleSize && container.CssPageSize is { } cssSheet ? cssSheet : scaledSheet;

    // Whether this document is answering a script's layout reads while the scripts first run (see ProbeHostAsync); its boxes are then the scripts', not yet the document's.
    private bool _hostPhase;

    internal bool InHostPhase => _hostPhase;

    /// <summary>Whether the document has been laid out.</summary>
    internal bool IsLaidOut => _pages is not null;

    // Whether the scripts of a document that is shown are running (an input, a hook after a layout): its layout reads are answered from its own boxes, which they change in place.
    private bool _livePhase;
    private Dictionary<PeachBrackets.Dom.Element, StyleSnapshot>? _liveBefore;

    private void BeginLiveScriptPhase(PeachBrackets.ScriptHosting.ScriptHostServices live)
    {
        if (_container.MeasuringCanvasFactory is null)
            return;

        _livePhase = true;
        _liveBefore = _container.AnimationsEnabled ? SnapshotStyles(_container.Root) : null;
        live.BeginLivePhase();
    }

    // What the scripts of a live document changed is in the document's own boxes when they answered the layout reads (and now is); otherwise the boxes are made again from the tree
    // the scripts left. Either way the document is laid out once, and a change is reported as the caller has always seen one.
    private async ValueTask EndLiveScriptPhaseAsync(PeachBrackets.ScriptHosting.ScriptHostServices live, bool changed, Canvas measuringCanvas)
    {
        var started = _livePhase;
        _livePhase = false;
        try
        {
            if (!changed)
                return;

            if (started && live.SyncHostTree())
            {
                live.EndLivePhase();

                // The new styles are in; the boxes have not been laid out, so a property that starts at its old value is laid out at it.
                if (_liveBefore is not null)
                    StartTransitionsFrom(_liveBefore);

                ResetAfterTreeChange();
                await LayOutAsync(measuringCanvas);
                ProbeLayoutStale = false;
                return;
            }

            // What the boxes hold was made for the scripts (or they could not be kept up to date): they are made again from the tree, which the document is made from.
            if (started)
                live.EndLivePhase();

            _container.AdoptScriptedTree(live);
            await ReloadAsync(measuringCanvas);
        }
        finally
        {
            _liveBefore = null;
            _recordTextRuns = _options?.RecordTextRuns ?? false;
            _textRuns = null;
            if (started)
                live.EndLivePhase();
        }
    }

    // What a document holds of the boxes it was laid out with, which a change to them makes wrong.
    private void ResetAfterTreeChange()
    {
        _container.ClipReport.Words.Clear();
        _container.SelectionModel = null;
        _container.HighlightLayers = [];
        _textRuns = null;
        _container.ResetSemanticTree();
        _annotations = null;
        _index.Invalidate();
    }

    /// <summary>
    /// Makes the boxes of this document itself from the DOM the scripts are running over, and lays them out, for the layout a script reads while they first run: the document is
    /// then loaded once, from the tree they leave, and not again when they are done (see <c>ScriptHostServices.EndHostProbe</c>). It records the text runs a reader of text needs and
    /// starts no transitions between the boxes made one after the other.
    /// </summary>
    internal async ValueTask<HtmlDocument> ProbeHostAsync(PeachBrackets.Dom.Document tree, PeachBrackets.Dom.Element? focused, Func<PeachBrackets.Dom.Element, (double Width, double Height)?>? placeholderSizeOf, Func<Canvas> canvasFactory)
    {
        _hostPhase = !_livePhase;
        _recordTextRuns = true;

        // A reload keeps the state of the document; what the scripts have focused is applied below, so none is kept from an earlier answer. What the pointer is over is the
        // user's and stays for a document that is shown.
        _focused = null;
        _focusVisible = false;
        _interaction = new InteractionState { Hover = _interaction.Hover, Active = _interaction.Active };
        _container.Interaction = _interaction;
        _container.AdoptHostTree(tree, placeholderSizeOf);
        ProbeLayoutStale = false;
        using var canvas = canvasFactory();
        await ReloadAsync(canvas, startTransitions: false);

        // The element a script gave the focus matches :focus in the style a script reads.
        if (focused is not null)
            await ApplyProbeFocusAsync(focused, canvas);

        return this;
    }

    /// <summary>
    /// Hands the document back as one that has been loaded and not laid out, which the boxes the scripts' layout reads were answered from are made to be: what the document holds
    /// of them (the pages, the text runs, a selection) is dropped, and the boxes are laid out when the caller lays the document out.
    /// </summary>
    internal void FinishHostPhase()
    {
        if (!_hostPhase)
            return;

        _hostPhase = false;
        _recordTextRuns = _options?.RecordTextRuns ?? false;
        ProbeLayoutStale = false;
        _pages = null;
        _painter?.Dispose();
        _painter = null;
        _disclosures = null;
        _container.ClipReport.Words.Clear();
        _container.SelectionModel = null;
        _container.HighlightLayers = [];
        _textRuns = null;
        _container.ResetSemanticTree();
        _annotations = null;
        _index.Invalidate();
    }

    private async ValueTask ReloadAsync(Canvas measuringCanvas, bool startTransitions = true)
    {
        var options = _options!;
        var units = _unitsPerPoint;

        // As LoadAsync does before it parses: the physical sheet and the configured margins, which an @page rule then corrects in place.
        var pageScale = PageScaleOf(options);
        _container.MarginTop = options.MarginTopPoints * units * pageScale;
        _container.MarginRight = options.MarginRightPoints * units * pageScale;
        _container.MarginBottom = options.MarginBottomPoints * units * pageScale;
        _container.MarginLeft = options.MarginLeftPoints * units * pageScale;
        _container.PageScale = pageScale;
        var sheet = SheetOf(options);
        _container.PageSize = Utils.ToPixels(sheet, units);
        _container.CssPageSize = null;

        // What each element looked like, so that a property whose value is different afterwards can run to it (CSS Transitions 1 §3: a style change event).
        var before = !startTransitions ? null : _styleSnapshot ?? (_container.AnimationsEnabled ? SnapshotStyles(_container.Root) : null);
        _styleSnapshot = null;

        // A reload makes new boxes; a scroll container is found again by its place in the source, so it stays where it was scrolled to.
        var scrolled = _container.View.TakeScrollByElement();

        _container.AttributeOverrides = AttributeOverridesForReload();
        await _container.ReparseAsync();

        // The new styles are in; the boxes have not been laid out, so a property that starts at its old value is laid out at it.
        if (before is not null)
            StartTransitionsFrom(before);

        var resolvedSheet = ResolveSheet(_container, sheet);
        var content = new Size(
            resolvedSheet.Width - ((_container.MarginLeft + _container.MarginRight) / units),
            resolvedSheet.Height - ((_container.MarginTop + _container.MarginBottom) / units));
        _container.PageSize = Utils.ToPixels(content, units);
        _container.Location = new PaintPoint(_container.MarginLeft, _container.MarginTop);

        _container.ClipReport.Words.Clear();
        _container.SelectionModel = null;
        _container.HighlightLayers = [];
        _textRuns = null;
        _container.ResetSemanticTree();
        _annotations = null;
        await LayOutAsync(measuringCanvas);
        _container.View.RestoreScrollByElement(_container, scrolled);
    }

    private readonly ElementIndex _index = new();

    // A handle to an element of this document: it stays the element's when the document is made again.
    private DocumentElement Wrap(CssBox box) => new(box, this);

    private static HashSet<PeachBrackets.Dom.Element> ElementsOf(HtmlTag tag) => tag.Node is { } node ? [node] : [];

    internal CssBox? BoxTreeRoot => _container.Root;

    internal CssBox? BoxOf(PeachBrackets.Dom.Element element) => BoxOfElement(element);

    private static string TextSignature(IReadOnlyList<TextRun> runs) => string.Join('\n', runs.Select(run => run.Text));

    // The rectangle of every fragment of every page, rounded: what changes when a rule moves or resizes something.
    private List<string>[] GeometrySignature()
    {
        var fragmentainers = _container.FragmentTree?.Fragmentainers ?? [];
        var signature = new List<string>[fragmentainers.Count];
        for (var page = 0; page < signature.Length; page++)
        {
            signature[page] = [];
            AppendGeometry(fragmentainers[page].Root, signature[page]);
        }

        return signature;
    }

    private static void AppendGeometry(BoxFragment fragment, List<string> into)
    {
        var rect = fragment.Rect;
        into.Add($"{Math.Round(rect.X, 1)},{Math.Round(rect.Y, 1)},{Math.Round(rect.Width, 1)},{Math.Round(rect.Height, 1)}");
        foreach (var child in fragment.Children)
            AppendGeometry(child, into);
    }

    private static int? FirstGeometryChange(List<string>[] before, List<string>[] after)
    {
        for (var page = 0; page < Math.Max(before.Length, after.Length); page++)
        {
            if (page >= before.Length || page >= after.Length || !before[page].SequenceEqual(after[page]))
                return page;
        }

        return null;
    }

    /// <summary>The ranges last given to <see cref="SetSelectedRanges"/>; empty when nothing is selected.</summary>
    public IReadOnlyList<TextRange> SelectedRanges => _selectedRanges;

    /// <summary>The element with the given <c>id</c>, as a handle for <see cref="SetStyle"/>, or null if there is none.</summary>
    /// <param name="elementId">the element's <c>id</c></param>
    /// <returns>the element, or null</returns>
    public DocumentElement? GetElement(string elementId)
    {
        ArgumentNullException.ThrowIfNull(elementId);
        return DomUtils.GetBoxById(_container.Root, elementId) is { } box ? Wrap(box) : null;
    }

    /// <summary>
    /// The innermost element drawn at a point of a page - the one whose text, line or box is under it - or null if there is none. A pointer
    /// handler uses it to find what was clicked.
    /// </summary>
    /// <param name="pageIndex">the zero-based index of the page</param>
    /// <param name="x">the distance from the left edge of the sheet, in points</param>
    /// <param name="y">the distance from the top edge of the sheet, in points</param>
    /// <returns>the element, or null</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public DocumentElement? GetElementAt(int pageIndex, double x, double y)
    {
        ThrowIfNotAPage(pageIndex);
        if (FrameHit(pageIndex, x, y) is { } inFrame && inFrame.Child.GetElementAt(0, x - inFrame.X, y - inFrame.Y) is { } inside)
            return inside;

        var fragmentainers = _container.FragmentTree?.Fragmentainers ?? [];
        return (uint)pageIndex < (uint)fragmentainers.Count && StyleUpdater.ElementAt(_container, fragmentainers[pageIndex], x, y) is { } box ? Wrap(box) : null;
    }

    /// <summary>
    /// Tells a <see cref="MediaType.Screen"/> document how large the host shows it, so the images of a <c>srcset</c> are chosen for it: a document zoomed
    /// to 2 wants images twice as dense as at 1. Nothing is loaded or repainted by this call; <see cref="UpgradeImagesAsync"/> does that. The scale only
    /// grows - zooming back out keeps the sharper images - and has no effect when <see cref="ImageSelectionOptions.UpgradeOnZoom"/> is off or the
    /// document's <see cref="HtmlDocumentOptions.ImageSelection"/> is <see cref="ImageSelectionPolicy.HighestDensity"/>.
    /// </summary>
    /// <param name="zoom">the factor the host scales the document by on top of its device pixel ratio, 1 for none</param>
    /// <param name="devicePixelRatio">the device pixel ratio the document is now shown at when it changed (the window moved to another display), or null to leave it</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="zoom"/> or <paramref name="devicePixelRatio"/> is not a positive finite number</exception>
    public void SetRenderScale(double zoom, double? devicePixelRatio = null)
    {
        if (!double.IsFinite(zoom) || zoom <= 0)
            throw new ArgumentOutOfRangeException(nameof(zoom), zoom, "The zoom must be a positive number.");
        if (devicePixelRatio is { } ratio && (!double.IsFinite(ratio) || ratio <= 0))
            throw new ArgumentOutOfRangeException(nameof(devicePixelRatio), devicePixelRatio, "The device pixel ratio must be a positive number.");

        _container.RenderScale = Math.Max(_container.RenderScale, zoom);
        if (devicePixelRatio is { } value)
            _container.DevicePixelRatio = value;
    }

    /// <summary>
    /// Chooses the images of a <c>srcset</c>, <c>&lt;picture&gt;</c> or CSS <c>image-set()</c> again for the device pixel ratio and render scale set since
    /// (<see cref="SetRenderScale"/>) and loads the sharper ones, without parsing or laying the document out again: the boxes keep their size and
    /// every <see cref="DocumentElement"/> stays valid. It never goes to a less dense image. Repaint the regions it returns
    /// (<see cref="PaintPageRegionAsync"/>).
    /// </summary>
    /// <returns>the parts of the pages whose images changed; empty when none did, as it always is for a document that takes the highest density</returns>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public async ValueTask<UpdateResult> UpgradeImagesAsync()
    {
        _ = Pages;
        var changed = await _container.ReselectImagesAsync();
        if (changed.Count == 0)
            return new UpdateResult(true, null, []);

        var elements = new HashSet<PeachBrackets.Dom.Element>();
        foreach (var image in changed)
        {
            if (image.HtmlTag is { Node: { } node }) elements.Add(node);
        }

        return new UpdateResult(true, null, StyleUpdater.DirtyRegionsFor(_container, elements, _container.FragmentTree?.Fragmentainers ?? []));
    }

    /// <summary>
    /// Changes one CSS property of an element of the laid-out document, in place, and reports what has to be repainted - no layout pass runs, and
    /// the document is not loaded again. Applied for the properties that only change how something is painted: <c>color</c> (which the
    /// element's descendants that inherited it follow), <c>background-color</c>, <c>text-decoration-line</c>, <c>-style</c> and <c>-color</c>, and
    /// <c>outline-color</c>. Anything else, a value that does not parse, or the background of <c>html</c> or <c>body</c> is not applied
    /// and leaves the document untouched; the result says why. Repaint the regions it returns (<see cref="PaintPageRegionAsync"/>).
    /// </summary>
    /// <param name="element">the element, from <see cref="GetElement"/> or <see cref="GetElementAt(int, double, double)"/></param>
    /// <param name="property">the CSS property name</param>
    /// <param name="value">the CSS value, as it would be written in a style sheet</param>
    /// <returns>whether it was applied and the regions that changed</returns>
    /// <exception cref="ArgumentNullException">an argument is null</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.EnableIncrementalUpdates"/> was not set</exception>
    public UpdateResult SetStyle(DocumentElement element, string property, string value)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(value);
        _ = Pages;
        if (!_incrementalUpdates)
            throw new InvalidOperationException("Set HtmlDocumentOptions.EnableIncrementalUpdates before loading the document to restyle it in place.");

        return StyleUpdater.Apply(_container, element.Box, property, value, _container.FragmentTree?.Fragmentainers ?? []);
    }

    /// <summary>
    /// Replaces the text between two positions of <see cref="TextRuns"/> with <paramref name="text"/>, in the document itself, and lays it
    /// out again: the way to type, delete or paste into a document an embedder shows. Text boxes the replacement empties are removed, and a range
    /// across several text boxes (inline elements, paragraphs) is deleted between its ends, without joining the blocks. Nothing is changed, and the
    /// result says why, for a document whose layout depends on every page (footnotes, page floats, <c>target-counter</c>, named pages, running
    /// elements, <c>@page</c> rules, multiple columns, container queries), while a structure tag sink is attached, and for a position in generated
    /// content, <c>svg</c> or <c>math</c>, or on a line break. The caret in the result is just after the inserted text; the document's
    /// <see cref="Selection"/> is collapsed to it.
    /// </summary>
    /// <param name="from">where the replaced text starts (either end may come first)</param>
    /// <param name="to">where it ends, not included; the same as <paramref name="from"/> to insert</param>
    /// <param name="text">the new text, which may be empty</param>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text; nothing is drawn on it</param>
    /// <returns>whether it was applied, the page count before and after, and what to repaint</returns>
    /// <exception cref="ArgumentNullException">an argument is null</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out, or <see cref="HtmlDocumentOptions.RecordTextRuns"/> or <see cref="HtmlDocumentOptions.EnableIncrementalUpdates"/> was not set</exception>
    public ValueTask<TextEditResult> ReplaceTextAsync(TextPosition from, TextPosition to, string text, Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(text);
        return EditAsync(measuringCanvas, () =>
        {
            var runs = TextRuns;
            var (start, startReason) = TextEditor.ToSource(runs, from, isRangeStart: from.CompareTo(to) <= 0 && from != to);
            if (start is not { } a) return (null, startReason);

            var (end, endReason) = TextEditor.ToSource(runs, to, isRangeStart: from.CompareTo(to) > 0);
            if (end is not { } b) return (null, endReason);

            _editAnchor = CssBidiParagraphResolver.ParagraphRootOf((from.CompareTo(to) <= 0 ? a : b).Box);
            return (TextEditor.Replace(_container, a, b, text, out var reason), reason);
        });
    }

    /// <summary>Inserts text at a position: <see cref="ReplaceTextAsync"/> over an empty range.</summary>
    /// <param name="at">where to insert</param>
    /// <param name="text">the text</param>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text</param>
    /// <returns>see <see cref="ReplaceTextAsync"/></returns>
    public ValueTask<TextEditResult> InsertTextAsync(TextPosition at, string text, Canvas measuringCanvas) => ReplaceTextAsync(at, at, text, measuringCanvas);

    /// <summary>Deletes the text between two positions: <see cref="ReplaceTextAsync"/> with no new text.</summary>
    /// <param name="from">where the deleted text starts</param>
    /// <param name="to">where it ends, not included</param>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text</param>
    /// <returns>see <see cref="ReplaceTextAsync"/></returns>
    public ValueTask<TextEditResult> DeleteTextAsync(TextPosition from, TextPosition to, Canvas measuringCanvas) => ReplaceTextAsync(from, to, string.Empty, measuringCanvas);

    /// <summary>
    /// Appends text to an element's own text - into its last text, or as a new text when it has none - so an element with no text, which
    /// has no position to <see cref="InsertTextAsync(TextPosition, string, Canvas)"/> at, can be given some. An element that holds blocks, or is
    /// <c>svg</c>, <c>math</c>, an image or a form control, is refused.
    /// </summary>
    /// <param name="element">the element, from <see cref="GetElement"/> or <see cref="GetElementAt(int, double, double)"/></param>
    /// <param name="text">the text</param>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text</param>
    /// <returns>see <see cref="ReplaceTextAsync"/></returns>
    public ValueTask<TextEditResult> InsertTextAsync(DocumentElement element, string text, Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(text);
        return EditAsync(measuringCanvas, () =>
        {
            _editAnchor = CssBidiParagraphResolver.ParagraphRootOf(element.Box);
            return (TextEditor.InsertInto(element.Box, text, out var reason), reason);
        });
    }

    /// <summary>
    /// Splits the paragraph at a position into two, as Enter does: the text after it (and the inline elements it is inside) moves to a new
    /// paragraph of the same element and style after this one. Only a plain paragraph - a block in a block, with only inline content and no
    /// generated content - is split; anything else is refused. The caret is the start of the new paragraph's text, or null when it has none
    /// (the split was at the end), in which case <see cref="TextEditResult.Block"/> is the new, empty paragraph.
    /// Structural selectors (<c>:nth-child</c>, <c>:last-child</c>) are not re-evaluated; the new paragraph copies the style of the old one.
    /// </summary>
    /// <param name="at">where to split</param>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text</param>
    /// <returns>see <see cref="ReplaceTextAsync"/></returns>
    public ValueTask<TextEditResult> SplitParagraphAsync(TextPosition at, Canvas measuringCanvas)
    {
        CssBox? created = null;
        return EditAsync(measuringCanvas, () =>
        {
            var (point, reason) = TextEditor.ToSource(TextRuns, at, isRangeStart: true);
            if (point is not { } source) return (null, reason);

            _editAnchor = CssBidiParagraphResolver.ParagraphRootOf(source.Box);
            if (TextEditor.Split(_container, source, out reason) is not var (caret, block)) return (null, reason);

            created = block;
            return (caret ?? new TextEditor.SourcePoint(block!, 0), null);
        }, () => created);
    }

    /// <summary>
    /// Joins the paragraph holding a position with the one after it, as Delete at the end of a paragraph does: the next paragraph's content
    /// moves to the end of this one and the next paragraph is removed. Both must be plain paragraphs (see <see cref="SplitParagraphAsync"/>) of the
    /// same element, adjacent in their parent. The caret is where the two met.
    /// </summary>
    /// <param name="at">a position in the first of the two paragraphs</param>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text</param>
    /// <returns>see <see cref="ReplaceTextAsync"/></returns>
    public ValueTask<TextEditResult> JoinWithNextParagraphAsync(TextPosition at, Canvas measuringCanvas) =>
        EditAsync(measuringCanvas, () =>
        {
            var (point, reason) = TextEditor.ToSource(TextRuns, at, isRangeStart: true);
            if (point is not { } source) return (null, reason);

            _editAnchor = CssBidiParagraphResolver.ParagraphRootOf(source.Box);
            return TextEditor.Join(_container, source, out reason) is { } joined ? (joined.Caret ?? source, null) : (null, reason);
        });

    // The paragraph the edit being made starts in, found before it changes anything: layout is picked up from the pass that placed it.
    private CssBox? _editAnchor;

    /// <summary>
    /// Wraps the text between two positions in a new inline element - <c>strong</c>, <c>em</c>, <c>a</c>, <c>span</c> and the like - the way a rich
    /// text editor applies bold, italic or a link. The text boxes at the ends are cut where the range ends and the element is cascaded as if it had
    /// been in the markup. The range must lie in one run of text with the same parent (not across inline elements or paragraphs); anything else, an
    /// element that is not one of those phrasing elements, or an attribute that is not a plain name (or starts with <c>on</c>) is refused.
    /// <see cref="TextEditResult.Block"/> is the new element and the caret is at the end of the wrapped text.
    /// </summary>
    /// <param name="from">where the wrapped text starts (either end may come first)</param>
    /// <param name="to">where it ends, not included</param>
    /// <param name="tagName">the element's name, such as <c>strong</c></param>
    /// <param name="attributes">its attributes, such as <c>href</c> for <c>a</c>; null for none</param>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text</param>
    /// <returns>see <see cref="ReplaceTextAsync"/></returns>
    public ValueTask<TextEditResult> WrapRangeAsync(TextPosition from, TextPosition to, string tagName, IReadOnlyDictionary<string, string>? attributes, Canvas measuringCanvas)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tagName);
        CssBox? created = null;
        return EditAsync(measuringCanvas, () =>
        {
            var runs = TextRuns;
            var (start, startReason) = TextEditor.ToSource(runs, from, isRangeStart: from.CompareTo(to) <= 0 && from != to);
            if (start is not { } a) return (null, startReason);

            var (end, endReason) = TextEditor.ToSource(runs, to, isRangeStart: from.CompareTo(to) > 0);
            if (end is not { } b) return (null, endReason);

            _editAnchor = CssBidiParagraphResolver.ParagraphRootOf((from.CompareTo(to) <= 0 ? a : b).Box);
            if (TextEditor.Wrap(_container, a, b, tagName, attributes, out var reason) is not var (caret, element)) return (null, reason);

            created = element;
            return (caret, null);
        }, () => created);
    }

    /// <summary>
    /// Removes an inline element - <c>strong</c>, <c>em</c>, <c>a</c>, <c>span</c> and the like - leaving what was inside it, as a rich text editor does
    /// to turn bold or a link off. Text that then touches text is joined. An element that holds blocks, generated content, or is not one of those phrasing
    /// elements is refused.
    /// </summary>
    /// <param name="element">the element, from <see cref="GetElement"/>, <see cref="GetElementAt(int, double, double)"/> or <see cref="TextEditResult.Block"/></param>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text</param>
    /// <returns>see <see cref="ReplaceTextAsync"/>; the caret is the start of what was inside the element</returns>
    public ValueTask<TextEditResult> UnwrapElementAsync(DocumentElement element, Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(element);
        return EditAsync(measuringCanvas, () =>
        {
            _editAnchor = CssBidiParagraphResolver.ParagraphRootOf(element.Box);
            return TextEditor.Unwrap(_container, element.Box, out var reason) is { } done ? (done.Caret ?? new TextEditor.SourcePoint(element.Box, 0), null) : (null, reason);
        });
    }

    private async ValueTask<TextEditResult> EditAsync(Canvas measuringCanvas, Func<(TextEditor.SourcePoint? Caret, string? Reason)> change, Func<CssBox?>? createdBlock = null)
    {
        ArgumentNullException.ThrowIfNull(measuringCanvas);
        var before = TextRuns;
        if (!_incrementalUpdates)
            throw new InvalidOperationException("Set HtmlDocumentOptions.EnableIncrementalUpdates before loading the document to edit its text.");

        var pagesBefore = Pages.Count;
        if (TextEditor.DocumentRefusal(_container) is { } refusal)
            return TextEditResult.NotApplied(refusal, pagesBefore);

        _editAnchor = null;
        var (caretPoint, reason) = change();
        if (caretPoint is null)
            return TextEditResult.NotApplied(reason ?? "The text could not be changed.", pagesBefore);

        _textEdited = true;

        // The edit may have made or removed boxes of elements, which the index of boxes by element would not know.
        _index.Invalidate();

        // What the old layout looked like, to say where the new one differs.
        var signature = Signature(before, pagesBefore);

        _container.ClipReport.Words.Clear();
        _container.SelectionModel = null;
        _selectedRanges = [];
        _highlights.Clear();
        _container.HighlightLayers = [];
        _textRuns = null;
        _container.ResetSemanticTree();
        _annotations = null;
        var resumedSlot = await LayOutAsync(measuringCanvas, _editAnchor);
        _editAnchor = null;

        var runs = TextRuns;
        var first = FirstDifferentPage(signature, Signature(runs, _pages!.Count));
        var regions = new List<DirtyRegion>();
        if (first is { } firstPage)
        {
            for (var page = firstPage; page < _pages.Count; page++)
                regions.Add(new DirtyRegion(page, new Rect(0, 0, _pages[page].WidthPoints, _pages[page].HeightPoints)));
        }

        var caret = TextEditor.ToPosition(runs, caretPoint.Value);
        var selection = Selection;
        if (caret is { } position) selection.Collapse(position);
        else selection.RemoveAllRanges();

        var block = createdBlock?.Invoke() is { } box ? Wrap(box) : null;
        int? resumedPage = null;
        if (resumedSlot is { } slot)
        {
            var fragmentainers = _container.FragmentTree?.Fragmentainers ?? [];
            for (var i = 0; i < fragmentainers.Count && resumedPage is null; i++)
            {
                if (fragmentainers[i].SlotIndex >= slot) resumedPage = i;
            }
        }

        return new TextEditResult(true, null, pagesBefore, _pages.Count, first, regions, caret, block, resumedPage);
    }

    private static List<(string Text, double X, double Y, double Width)>[] Signature(IReadOnlyList<TextRun> runs, int pages)
    {
        var signature = new List<(string, double, double, double)>[pages];
        for (var i = 0; i < pages; i++) signature[i] = [];

        foreach (var run in runs)
        {
            if (run.PageIndex < pages)
                signature[run.PageIndex].Add((run.Text, Math.Round(run.Bounds.X, 2), Math.Round(run.Bounds.Y, 2), Math.Round(run.Bounds.Width, 2)));
        }

        return signature;
    }

    private static int? FirstDifferentPage(List<(string Text, double X, double Y, double Width)>[] before, List<(string Text, double X, double Y, double Width)>[] after)
    {
        for (var page = 0; page < Math.Max(before.Length, after.Length); page++)
        {
            if (page >= before.Length || page >= after.Length || !before[page].SequenceEqual(after[page]))
                return page;
        }

        return null;
    }

    /// <summary>
    /// Paints the part of one page that lies inside <paramref name="region"/>, onto a canvas that already holds the page as it was: the
    /// way to show an <see cref="UpdateResult"/> without painting the whole page again. The canvas is the same one <see cref="PaintPageAsync"/>
    /// takes; the region is cleared by the caller (paint the page's background first if it is not opaque).
    /// </summary>
    /// <param name="pageIndex">the zero-based index of the page</param>
    /// <param name="canvas">the canvas of that page</param>
    /// <param name="region">the area to paint, in points from the top-left of the sheet</param>
    /// <returns>a task that completes when the region is drawn</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageIndex"/> is not a page of the document</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    /// <param name="layer">which part to draw; see <see cref="PaintPageAsync"/></param>
    public async ValueTask PaintPageRegionAsync(int pageIndex, Canvas canvas, Rect region, DocumentPaintLayer layer = DocumentPaintLayer.All)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ThrowIfNotAPage(pageIndex);

        var layoutRegion = new Rect(region.X * _unitsPerPoint, region.Y * _unitsPerPoint, region.Width * _unitsPerPoint, region.Height * _unitsPerPoint);
        canvas.PushClip(layoutRegion);
        _container.PaintRegion = layoutRegion;
        try
        {
            await PaintPageAsync(pageIndex, canvas, layer);
        }
        finally
        {
            _container.PaintRegion = null;
            canvas.PopClip();
        }
    }

    private void ApplyTextOptions(HtmlDocumentOptions options)
    {
        _incrementalUpdates = options.EnableIncrementalUpdates;
        _recordTextRuns = options.RecordTextRuns;
        _selectionStyling = options.EnableSelectionStyling;
        _container.SynchronousOnly = options.SynchronousOnly;
        _container.SelectionBackground = options.SelectionBackground;
        _container.SelectionForeground = options.SelectionForeground;
    }

    private void ThrowIfNotAPage(int pageIndex)
    {
        var pages = Pages;
        if ((uint)pageIndex >= (uint)pages.Count)
            throw new ArgumentOutOfRangeException(nameof(pageIndex), pageIndex, $"The document has {pages.Count} page(s).");
    }

    /// <summary>
    /// The words that were painted but cut off by an ancestor's <c>overflow</c> clip, with how much of each showed. Read it after painting
    /// the pages to find out whether content was silently lost.
    /// </summary>
    public IReadOnlyList<ClippedTextEntry> ClippedText => _container.ClipReport.Words;

    /// <summary>
    /// The bounds of the element with the given <c>id</c> on its page, in points from the top-left of the content area, or null if there is
    /// no such element.
    /// </summary>
    /// <param name="elementId">the element's <c>id</c></param>
    /// <returns>the element's rectangle, or null</returns>
    public Rect? GetElementBounds(string elementId)
    {
        ArgumentNullException.ThrowIfNull(elementId);
        var rect = _container.GetElementRectangle(elementId);
        return rect.HasValue ? Utils.ToPoints(rect.Value, _unitsPerPoint) : null;
    }

    /// <summary>
    /// How far down the surface a host that scrolls it should go to show the element with the given <c>id</c> - the target of an in-page link: where the
    /// element starts, less its <c>scroll-margin-top</c> and the <c>scroll-padding-top</c> of the root element, so a bar stuck to the top of the viewport does
    /// not cover it. Never negative. The same place whether or not the viewport has moved the element.
    /// </summary>
    /// <param name="elementId">the element's <c>id</c></param>
    /// <returns>the distance from the top of the surface, in points, or null if there is no such element</returns>
    public double? GetScrollOffset(string elementId)
    {
        ArgumentNullException.ThrowIfNull(elementId);
        if (_container.Root is not { } root)
            return null;

        // An element of a formula is not a box of the tree: it is where the formula that laid it out says, and has no scroll margin of its own.
        if (DomUtils.GetBoxById(root, elementId.ToLower()) is not { } box)
            return GetElementBounds(elementId) is { } formulaBounds ? Math.Max(0, formulaBounds.Y) : null;

        var bounds = GetElementBounds(elementId);
        if (bounds is null)
            return null;

        // Where the element is in the flow: GetElementBounds says where it is drawn, which is somewhere else for a stuck or fixed box.
        var top = bounds.Value.Y - (_container.View.DisplacementOf(box).Dy / _unitsPerPoint);
        var margin = CssValueParser.ParseLength(box.ScrollMarginTop ?? "0", 0, box) / _unitsPerPoint;

        var padding = 0d;
        for (var element = root; element is not null; element = element.Boxes.Count > 0 ? element.Boxes[0] : null)
        {
            if (element.HtmlTag is { } tag && string.Equals(tag.Name, "html", StringComparison.OrdinalIgnoreCase))
            {
                padding = CssValueParser.ParseLength(element.ScrollPaddingTop ?? "0", 0, element) / _unitsPerPoint;
                break;
            }
        }

        return Math.Max(0, top - margin - padding);
    }

    /// <summary>
    /// Moves the document's animations, transitions and animated images to <paramref name="now"/> and says what looks different. Call it once per
    /// frame while <see cref="HasRunningAnimations"/> is true (the first call starts the clock) and repaint <see cref="AnimationFrame.DirtyRegions"/>.
    /// Needs <see cref="HtmlDocumentOptions.AnimationsEnabled"/>; without it nothing is ever running.
    /// </summary>
    /// <param name="now">a time that only increases, such as the host's frame timestamp; only the differences between calls matter</param>
    /// <returns>whether anything is still playing, and the regions to repaint</returns>
    public AnimationFrame AdvanceAnimations(TimeSpan now)
    {
        ThrowIfDisposed();
        if (!_container.AnimationsEnabled)
            return WithScrollTweens(new AnimationFrame(false, []), now);

        var clock = _container.AnimationClock ??= new PeachBrackets.Html.Animation.AnimationClock(_container);
        FeedScroll(clock);
        return WithScrollTweens(clock.Advance(now.TotalSeconds, _container.FragmentTree?.Fragmentainers ?? []), now);
    }

    /// <summary>
    /// Moves the document's animations, transitions and animated images to <paramref name="now"/> like <see cref="AdvanceAnimations(TimeSpan)"/>, and also
    /// plays the properties that move or resize boxes (<c>width</c>, <c>margin</c>, <c>top</c>, <c>font-size</c>, flex and grid sizing, ...): when a step changes one
    /// the document is laid out again on <paramref name="measuringCanvas"/>, for as long as it runs, so the layout of a frame is exactly what a document with
    /// those values would have. The result then has <see cref="AnimationFrame.LayoutChanged"/> set and every page to repaint.
    /// </summary>
    /// <remarks>
    /// Only a <see cref="MediaType.Screen"/> document without container queries follows layout properties; any other plays the properties that do not change
    /// layout, as <see cref="AdvanceAnimations(TimeSpan)"/> does. The cost of a layout step is the cost of laying out the whole document.
    /// </remarks>
    /// <param name="now">a time that only increases, such as the host's frame timestamp</param>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text; nothing is drawn on it</param>
    /// <exception cref="ArgumentNullException"><paramref name="measuringCanvas"/> is null</exception>
    public ValueTask<AnimationFrame> AdvanceAnimationsAsync(TimeSpan now, Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(measuringCanvas);
        return AdvanceAnimationsCoreAsync(now, measuringCanvas);
    }

    /// <summary>
    /// The synchronous form of <see cref="AdvanceAnimationsAsync"/>. The document must have been loaded with <see cref="HtmlDocumentOptions.SynchronousOnly"/>.
    /// </summary>
    /// <param name="now">a time that only increases, such as the host's frame timestamp</param>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text; nothing is drawn on it</param>
    /// <exception cref="ArgumentNullException"><paramref name="measuringCanvas"/> is null</exception>
    /// <exception cref="InvalidOperationException">the document was not loaded with <see cref="HtmlDocumentOptions.SynchronousOnly"/>, or tried to do something asynchronous</exception>
    public AnimationFrame AdvanceAnimations(TimeSpan now, Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(measuringCanvas);
        RequireSynchronousDocument();
        return CompleteSynchronously(AdvanceAnimationsCoreAsync(now, measuringCanvas));
    }

    private async ValueTask<AnimationFrame> AdvanceAnimationsCoreAsync(TimeSpan now, Canvas measuringCanvas) =>
        WithScrollTweens(await AdvanceClockAsync(now, measuringCanvas), now);

    private async ValueTask<AnimationFrame> AdvanceClockAsync(TimeSpan now, Canvas measuringCanvas)
    {
        ThrowIfDisposed();
        if (!_container.AnimationsEnabled)
            return new AnimationFrame(false, []);

        var clock = _container.AnimationClock ??= new PeachBrackets.Html.Animation.AnimationClock(_container);
        FeedScroll(clock);
        var frame = clock.Advance(now.TotalSeconds, _container.FragmentTree?.Fragmentainers ?? [], allowLayout: _pages is not null);
        if (!frame.LayoutChanged)
            return frame;

        // What was worked out from the old layout is not true of the new one; the text itself is the same, so the selection stands.
        _container.ClipReport.Words.Clear();
        _textRuns = null;
        _container.ResetSemanticTree();
        _annotations = null;

        var before = _container.FragmentTree?.Fragmentainers ?? [];
        var overlayBefore = clock.CurrentOverlay?.Boxes;
        await LayOutAsync(measuringCanvas);

        // What moved is repainted; when the pages cannot be compared they are repainted whole.
        List<DirtyRegion>? regions = null;
        if (_container.FragmentTree is { } after)
            regions = PeachBrackets.Html.Animation.AnimationClock.DirtyRegionsForLayout(_container, before, after.Fragmentainers);

        if (regions is null)
        {
            regions = [with(_pages!.Count)];
            for (var page = 0; page < _pages.Count; page++)
                regions.Add(new DirtyRegion(page, new Rect(0, 0, _pages[page].WidthPoints, _pages[page].HeightPoints)));
        }

        // What painted differently without moving (a fade, an animated image, an svg) is not in the layout diff: the frame's own regions are added to it.
        regions.AddRange(frame.DirtyRegions);

        // A box the animated layer drew before the layout and the content layer now draws (or the other way round) is repainted where it is.
        if (_container.FragmentTree is { } laidOut)
            regions.AddRange(clock.OverlayFlipRegions(overlayBefore, laidOut.Fragmentainers));

        return frame with { DirtyRegions = regions, OverlayChanged = true };
    }

    // Tells the clock how the document is scrolled, for the animations that run on a scroll or view timeline.
    private void FeedScroll(PeachBrackets.Html.Animation.AnimationClock clock)
    {
        var viewport = Viewport;
        if (_pages is { Count: > 0 } pages)
            clock.SetScroll(viewport, pages[0].WidthPoints, pages[0].HeightPoints);
        else
            clock.SetScroll(viewport, viewport.Width, viewport.Height);
    }

    /// <summary>How many retained layers the painter has recorded for animated boxes so far. For tests.</summary>
    internal int RetainedLayersRecorded => _container.AnimationClock?.RecordedLayers ?? 0;

    /// <summary>
    /// Raised when the animation control API (<see cref="DocumentAnimation"/>: play, seek, finish, cancel, reverse) makes a clock that had stopped run again, so a host that
    /// stopped stepping the document when <see cref="HasRunningAnimations"/> went false knows to start again. Not raised while the clock is running, or from a step.
    /// It may be raised on whichever thread made the call.
    /// </summary>
    public event EventHandler? AnimationsWoke;

    /// <summary>
    /// Whether an animation, a transition or an animated image is playing, so <see cref="AdvanceAnimations(TimeSpan)"/> should be called on the next frame.
    /// True before the first step of a document that has animations to start.
    /// </summary>
    public bool HasRunningAnimations =>
        (_container.AnimationsEnabled && (_container.AnimationClock is null || _container.AnimationClock.NeedsStep)) || _container.View.HasTweens;

    /// <summary>
    /// The CSS animations and transitions that are running on the document, as <see cref="DocumentAnimation"/> objects to look at and control (Web Animations
    /// 1 §6, <c>document.getAnimations()</c>): play, pause, seek, change the speed, finish, reverse or cancel one. Empty without <see cref="HtmlDocumentOptions.AnimationsEnabled"/>.
    /// </summary>
    /// <returns>the animations, in the order of the elements they are on</returns>
    public IReadOnlyList<DocumentAnimation> GetAnimations()
    {
        ThrowIfDisposed();
        if (!_container.AnimationsEnabled)
            return [];

        _container.AnimationClock ??= new PeachBrackets.Html.Animation.AnimationClock(_container);
        return _container.AnimationClock.GetAnimations(null);
    }

    /// <summary>The animations and transitions running on one element (<c>element.getAnimations()</c>); see <see cref="GetAnimations()"/>.</summary>
    /// <param name="element">the element, from <see cref="GetElement"/> or <see cref="GetElementAt(int, double, double)"/></param>
    /// <returns>the animations on it</returns>
    /// <exception cref="ArgumentNullException"><paramref name="element"/> is null</exception>
    public IReadOnlyList<DocumentAnimation> GetAnimations(DocumentElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        ThrowIfDisposed();
        if (!_container.AnimationsEnabled || element.Box.HtmlTag is not { Node: { } node })
            return [];

        _container.AnimationClock ??= new PeachBrackets.Html.Animation.AnimationClock(_container);
        return _container.AnimationClock.GetAnimations(node);
    }

    /// <summary>Releases the document's cached images and layout state.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        DisposeFrames();
        _painter?.Dispose();
        _container.Dispose();
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private sealed class TransformScope(Canvas canvas) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            canvas.PopTransform();
        }
    }
}
