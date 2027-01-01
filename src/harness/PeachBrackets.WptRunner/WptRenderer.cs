using System.Text.RegularExpressions;
using PeachBrackets;
using PeachDrawing;
using PeachBrackets.WptRunner.Server;
using PeachDrawing.Core;
using PeachDrawing.Text;

namespace PeachBrackets.WptRunner;

/// <summary>
/// The render seam: one WPT file in, the pixels of an 800x600 screen viewport out, through PeachBrackets' public API only.
/// One CSS pixel is one device pixel (layout runs in CSS pixels).
/// </summary>
internal sealed partial class WptRenderer(string wptRoot) : IReftestRenderer
{
    public const int ViewportWidth = 800;
    public const int ViewportHeight = 600;
    private const string Origin = WptServer.Origin;

    [GeneratedRegex(@"<head\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeadTag();

    [GeneratedRegex(@"<html\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"^\s*(<!--.*?-->\s*)*<!DOCTYPE[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Doctype();

    /// <summary>
    /// The fonts a page is drawn with whatever the machine has: each generic family resolved as a browser's platform would, the serif, sans-serif and monospace families pinned
    /// to the bundled Liberation faces (so the floors do not depend on the fonts of the runner image: they differed between Windows and Linux by dozens of reftests), and the
    /// WPT harness's own Ahem (every glyph an em square, metrics known exactly), which a test that sets <c>font-family: Ahem</c> without an @font-face rule relies on.
    /// </summary>
    private static readonly object s_mediaGate = new();
    private static bool s_mediaReported;

    /// <summary>
    /// The decoder the pages' audio and video play through: the platform's (GStreamer here), on the document's clock so that a page behaves the same on
    /// a slow machine as on a fast one. Null, with one line saying so, when the machine has none: the media tests then fail as they do with no provider.
    /// </summary>
    internal static PeachBrackets.Media.IMediaProvider? CreateMediaProvider()
    {
        // PEACHBRACKETS_WPT_NO_MEDIA=1 runs without a decoder, to measure what the media tests gain from one.
        var provider = Environment.GetEnvironmentVariable("PEACHBRACKETS_WPT_NO_MEDIA") == "1" ? null : PeachBrackets.Media.Platform.PlatformMediaProvider.Create(new PeachBrackets.Media.MediaProviderOptions { DeterministicClock = true });
        lock (s_mediaGate)
        {
            if (!s_mediaReported)
            {
                s_mediaReported = true;
                Console.Error.WriteLine(provider is null
                    ? "No media decoder is installed (GStreamer): the audio and video tests will fail."
                    : "Media decoder: " + provider.GetType().Name + " (webm: '" + provider.CanPlayType("video/webm; codecs=\"vp9, opus\"") + "', mp4: '" + provider.CanPlayType("video/mp4; codecs=\"avc1.42E01E\"") + "').");
            }
        }

        return provider;
    }

    internal static async Task InstallFontsAsync(RasterRenderContext context, string wptRoot)
    {
        await PinGenericFontsAsync(context);
        await AddFallbackFontsAsync(context);

        // Every other generic keyword (cursive, fantasy, system-ui, ...) is drawn in the sans-serif face too: the machine's fonts are not visible to the runner.
        foreach (var (keyword, _) in FontDefaults.GenericFamilies)
            if (!PinnedGenerics.Contains(keyword))
                context.AddFontFamilyMapping(keyword, "Liberation Sans");

        var ahem = Path.Combine(wptRoot, "fonts", "Ahem.ttf");
        if (File.Exists(ahem))
        {
            await using var stream = File.OpenRead(ahem);
            await context.AddFont(stream, "Ahem");
        }
    }

    /// <summary>Adds the bundled script and emoji faces, each under the family it declares, so a character the Liberation faces lack finds a face on every machine.</summary>
    private static async Task AddFallbackFontsAsync(RasterRenderContext context)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "fonts", "fallback");
        if (!Directory.Exists(directory))
            return;

        foreach (var path in Directory.EnumerateFiles(directory, "*.ttf").Order(StringComparer.Ordinal))
        {
            await using var stream = File.OpenRead(path);
            await context.AddFont(stream, null);
        }
    }

    private static readonly HashSet<string> PinnedGenerics = ["sans-serif", "serif", "monospace", "ui-sans-serif", "ui-serif", "ui-monospace", "math"];

    /// <summary>
    /// A render context that sees none of the machine's fonts, only the ones the runner adds (the bundled Liberation faces, Ahem, the math font): what a test is
    /// drawn in is then the same on every machine, which is what makes a floor measured on one machine hold on another.
    /// </summary>
    internal static RasterRenderContext CreateContext()
    {
        // The default family is picked once from the machine's own fonts; it is the bundled face on every machine.
        FontDefaults.DefaultFamily = "Liberation Sans";
        return new(new FontSet(includeInstalledFonts: false));
    }

    private static readonly string[] LiberationFaces =
    [
        "LiberationSans-Regular", "LiberationSans-Bold", "LiberationSans-Italic", "LiberationSans-BoldItalic",
        "LiberationSerif-Regular", "LiberationSerif-Bold", "LiberationSerif-Italic", "LiberationSerif-BoldItalic",
        "LiberationMono-Regular", "LiberationMono-Bold", "LiberationMono-Italic", "LiberationMono-BoldItalic",
    ];

    /// <summary>
    /// Pins the <c>math</c> generic family to STIX Two Math, under the family the engine resolves it to first (Chromium's own choice, Latin Modern Math), so a
    /// formula in the default font is set in the same face on every machine.
    /// </summary>
    public static async Task PinMathFontAsync(RasterRenderContext context)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fonts", "StixTwoMath-Regular.ttf");
        if (!File.Exists(path))
            return;

        await using var stream = File.OpenRead(path);
        await context.AddFont(stream, "Latin Modern Math");
        context.AddFontFamilyMapping("math", "Latin Modern Math");
    }

    private static async Task PinGenericFontsAsync(RasterRenderContext context)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "fonts");
        foreach (var face in LiberationFaces)
        {
            var path = Path.Combine(directory, face + ".woff");
            if (!File.Exists(path))
                return;

            var family = face.StartsWith("LiberationSans", StringComparison.Ordinal) ? "Liberation Sans"
                : face.StartsWith("LiberationSerif", StringComparison.Ordinal) ? "Liberation Serif" : "Liberation Mono";
            // The same faces again under the names of the fonts they are metric-compatible with. A font added under a name takes precedence over an
            // installed family of that name, so a page that says Arial or Times New Roman is drawn with Liberation on every machine.
            var aliases = family switch
            {
                "Liberation Sans" => new[] { family, "Arial", "Helvetica", "Helvetica Neue", "Segoe UI" },
                "Liberation Serif" => new[] { family, "Times New Roman", "Times" },
                _ => new[] { family, "Courier New", "Courier" },
            };
            foreach (var name in aliases)
            {
                await using var stream = File.OpenRead(path);
                await context.AddFont(stream, name);
            }
        }

        context.AddFontFamilyMapping("sans-serif", "Liberation Sans");
        context.AddFontFamilyMapping("serif", "Liberation Serif");
        context.AddFontFamilyMapping("monospace", "Liberation Mono");
        context.AddFontFamilyMapping("ui-sans-serif", "Liberation Sans");
        context.AddFontFamilyMapping("ui-serif", "Liberation Serif");
        context.AddFontFamilyMapping("ui-monospace", "Liberation Mono");
    }

    public string FullPath(string wptPath) => Path.Combine(wptRoot, wptPath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The address of the empty page a reftest names as its reference (<c>&lt;link rel=match href=about:blank&gt;</c>).</summary>
    public const string BlankPage = "about:blank";

    public Task<RgbaImage> RenderAsync(string wptPath) => RenderCoreAsync(wptPath, paged: false, pages: null);

    /// <summary>The default page of a print reftest, 5in by 3in as a browser's print reftest harness uses; an <c>@page</c> rule overrides it.</summary>
    private const double PrintPageWidthPoints = 360;
    private const double PrintPageHeightPoints = 216;

    public Task<RgbaImage> RenderPagesAsync(string wptPath, IReadOnlyList<int>? pages) => RenderCoreAsync(wptPath, paged: true, pages);

    private async Task<RgbaImage> RenderCoreAsync(string wptPath, bool paged, IReadOnlyList<int>? pages)
    {
        // The page as the server serves it: .sub. files substituted, and the headers of its .headers file (an XHTML content type among them) known.
        var server = new WptServer(wptRoot);
        var served = server.Handle(new ServerRequest("GET", new Uri(Origin + "/" + wptPath)));
        var text = wptPath == BlankPage ? "<!DOCTYPE html>" : served.Status == 200 ? served.Text : await File.ReadAllTextAsync(FullPath(wptPath));
        var source = Prepare(wptPath, text);

        var context = CreateContext();
        context.ResourceLoader = uri => LoadAsync(server, uri);
        context.PixelsPerPoint = 96.0 / 72.0;
        await PinMathFontAsync(context);

        // A browser resolves each generic family (`monospace`...) to its platform's real family; without this the raster context falls back to
        // whatever the font set finds first, and a reftest written with `font: 24px monospace` measures a different font than the browser's.
        await InstallFontsAsync(context, wptRoot);

        var options = new HtmlDocumentOptions
        {
            MediaType = paged ? MediaType.Print : MediaType.Screen,
            PageWidthPoints = paged ? PrintPageWidthPoints : ViewportWidth * 0.75,
            ViewportHeightPoints = paged ? null : ViewportHeight * 0.75,

            // Browsers snap boxes and borders to whole CSS pixels, and the reference pages are written against that.
            SnapBoxDecorationsToCssPixels = true,
            SnapBorderWidthsToCssPixels = true,

            // An .xht or .xhtml file is served as application/xhtml+xml, so a browser parses it as XML (and never in quirks mode).
            Syntax = IsXmlDocument(wptPath) || IsXmlContentType(server.ContentTypeFor(wptPath)) ? DocumentSyntax.Xml : DocumentSyntax.Html,
        };
        options.SetMargins(0);
        if (paged)
            options.PageHeightPoints = PrintPageHeightPoints;

        if (ReftestParser.ScriptingEnabled)
        {
            options.ScriptHost = new PeachBrackets.Scripting.JintScriptHost(new PeachBrackets.Scripting.JintScriptOptions
            {
                ScriptTimeout = TimeSpan.FromSeconds(10),
                MaxVirtualTime = TimeSpan.FromSeconds(10),
                KeepAliveForInput = source.Contains("TestRendered", StringComparison.Ordinal),
            });
            options.MeasuringCanvasFactory = () => context.CreateCanvas(1, 1);
            options.ScriptNetwork = new ServerNetwork(server);
            options.MediaProvider = CreateMediaProvider();
        }

        using var document = await HtmlDocument.LoadAsync(source, context, options);
        using (var measuring = context.CreateCanvas(1, 1))
        {
            await document.LayoutAsync(measuring);
        }

        // The reftest harness tells the page it has been rendered once, and a test that changes itself then is shown as it ends up.
        if (document.AcceptsScriptInput)
        {
            using var scripting = context.CreateCanvas(1, 1);
            await document.DispatchScriptInputAsync(null, new PeachBrackets.ScriptHosting.ScriptInput("TestRendered"), scripting);
        }

        if (paged)
            return await PaintPagesAsync(document, context, pages);

        // A browser shows the page through a viewport at scroll position 0, which is what makes `position: sticky` boxes stick; without one
        // the engine computes no sticky displacement at all.
        // A script that scrolled the page (window.scrollTo) moved the viewport: the host reports its corner and draws the page moved by it.
        var viewport = document.Viewport;
        // A browser paints a scrolled page at a whole number of pixels, and never past the end of it: rounded down, not to the nearest.
        var scroll = document.RequestedScroll is { } requested ? (X: Math.Floor((requested.X / 0.75) + 1e-6) * 0.75, Y: Math.Floor((requested.Y / 0.75) + 1e-6) * 0.75) : ((double X, double Y)?)null;
        if (scroll is { } corner)
            viewport = new Rect(corner.X, corner.Y, viewport.Width, viewport.Height);
        document.SetViewport(viewport);

        // The layout unit is the point, so the canvas is scaled by 4/3 to make one CSS pixel one device pixel. (A surface declared as
        // 4/3 pixels per point instead was measured: it passes about a third fewer tests, with larger edge differences.)
        // Layout runs in CSS pixels (PixelsPerPoint below), so the canvas shows one CSS pixel per device pixel with no transform in between,
        // and the engine's snapping of boxes and borders to whole CSS pixels lands on whole device pixels, as a browser's does.
        using var canvas = context.CreateCanvas(ViewportWidth, ViewportHeight);
        canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, ViewportWidth, ViewportHeight);
        // One CSS pixel is 0.75 point, and the canvas is in CSS pixels.
        if (scroll is { } scrolled)
            canvas.PushTransform(System.Numerics.Matrix3x2.CreateTranslation((float)(-scrolled.X / 0.75), (float)(-scrolled.Y / 0.75)));

        await document.PaintPageAsync(0, canvas);

        var buffer = canvas.ToPixelBuffer();
        var pixels = new byte[buffer.Width * buffer.Height * 4];
        PixelMath.Unpremultiply(buffer.PremultipliedRgba.Span, pixels);
        return new RgbaImage(buffer.Width, buffer.Height, pixels);
    }

    /// <summary>The pages of a print reftest (the ones <paramref name="pages"/> selects, 1-based, or all), each at one device pixel per CSS pixel, one under the other.</summary>
    private static async Task<RgbaImage> PaintPagesAsync(HtmlDocument document, RasterRenderContext context, IReadOnlyList<int>? pages)
    {
        var selected = new List<DocumentPage>();
        foreach (var page in document.Pages)
        {
            if (pages is null || pages.Contains(page.Index + 1))
                selected.Add(page);
        }

        if (selected.Count == 0)
            return new RgbaImage(1, 1, [255, 255, 255, 255]);

        var width = Math.Max(1, (int)Math.Round(selected.Max(p => p.WidthPoints) / 0.75));
        var height = selected.Sum(p => Math.Max(1, (int)Math.Round(p.HeightPoints / 0.75)));
        var pixels = new byte[width * height * 4];
        Array.Fill(pixels, (byte)255);

        var top = 0;
        foreach (var page in selected)
        {
            var pageWidth = Math.Max(1, (int)Math.Round(page.WidthPoints / 0.75));
            var pageHeight = Math.Max(1, (int)Math.Round(page.HeightPoints / 0.75));

            using var canvas = context.CreateCanvas(pageWidth, pageHeight);
            canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, pageWidth, pageHeight);
            await document.PaintPageAsync(page.Index, canvas);

            var buffer = canvas.ToPixelBuffer();
            var rgba = new byte[buffer.Width * buffer.Height * 4];
            PixelMath.Unpremultiply(buffer.PremultipliedRgba.Span, rgba);
            for (var row = 0; row < buffer.Height; row++)
                Buffer.BlockCopy(rgba, row * buffer.Width * 4, pixels, ((top + row) * width) * 4, buffer.Width * 4);

            top += pageHeight;
        }

        return new RgbaImage(width, height, pixels);
    }

    /// <summary>Makes the source loadable as the WPT server would serve it: a base URL is set so relative references (stylesheets, images, fonts) resolve. An XML document is left as it is, apart from the base element, which is closed so the document stays well-formed.</summary>
    internal static string Prepare(string wptPath, string source)
    {
        var directory = ReftestParser.DirectoryOf(wptPath);
        var baseUri = new Uri($"{Origin}/{directory}/");
        var baseTag = IsXmlDocument(wptPath) ? $"<base href=\"{baseUri}\"/>" : $"<base href=\"{baseUri}\">";

        if (HeadTag().Match(source) is { Success: true } head)
            return source.Insert(head.Index + head.Length, baseTag);
        if (HtmlTag().Match(source) is { Success: true } html)
            return source.Insert(html.Index + html.Length, "<head>" + baseTag + "</head>");

        // A document with neither tag gets its head in front, but after the DOCTYPE: a document is in quirks mode unless its first token is
        // one, and a tag in front of it would put every such test in the wrong mode.
        var doctype = Doctype().Match(source);
        var at = doctype.Success ? doctype.Index + doctype.Length : 0;
        return source.Insert(at, "<head>" + baseTag + "</head>");
    }

    /// <summary>
    /// Whether the test is an XML document (<c>.xht</c>, <c>.xhtml</c>): the WPT server serves it as <c>application/xhtml+xml</c>, which a browser parses with its XML parser.
    /// </summary>
    internal static bool IsXmlDocument(string wptPath) =>
        wptPath.EndsWith(".xht", StringComparison.OrdinalIgnoreCase) || wptPath.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase);

    // The server answers; a data: address carries its own content.
    private static async ValueTask<RNetworkResponse?> LoadAsync(WptServer server, Uri uri)
    {
        if (uri.IsAbsoluteUri && uri.Scheme is "data" or "blob")
            return await HostResourceLoader.LoadAsync(uri);

        return await server.LoadAsync(uri);
    }

    /// <summary>Whether a Content-Type makes the document XML (<c>application/xhtml+xml</c>), which a browser then parses with its XML parser.</summary>
    internal static bool IsXmlContentType(string contentType) =>
        contentType.StartsWith("application/xhtml+xml", StringComparison.OrdinalIgnoreCase);

    internal static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".css" => "text/css",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".svg" => "image/svg+xml",
        ".webp" => "image/webp",
        ".ttf" => "font/ttf",
        ".otf" => "font/otf",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".html" or ".htm" => "text/html",
        ".xht" or ".xhtml" => "application/xhtml+xml",
        _ => "application/octet-stream",
    };
}
