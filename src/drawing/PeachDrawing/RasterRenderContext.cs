using PeachDrawing.Core;
using PeachDrawing.Text;
using PeachDrawing.Text.Unicode;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace PeachDrawing;

/// <summary>
/// A <see cref="RenderContext"/> for drawing directly onto a <see cref="RasterCanvas"/> canvas with no
/// HTML, CSS, layout, or PDF document involved. <see cref="CreateCanvas(int, int, double)"/> is the entry point:
/// <code>
/// using var ctx = new RasterRenderContext();
/// using var canvas = ctx.CreateCanvas(width: 800, height: 600);
/// canvas.DrawRectangle(ctx.GetSolidBrush(PaintColor.FromArgb(255, 30, 144, 255)), 50, 50, 200, 100);
/// canvas.Save(stream, "png", new PngEncoderOptions());
/// </code>
/// </summary>
/// <remarks>
/// Font creation goes through <see cref="TypefaceFont"/> and image decoding through
/// <c>DecodedImage</c> - both PeachDrawing.Core/PeachDrawing's own types, no PDF backend
/// involved anywhere in the chain.
/// </remarks>
public sealed class RasterRenderContext : RenderContext
{
    private readonly FontSet _fontSet;

    /// <summary>Creates a render context with every font installed on the machine already registered by name.</summary>
    public RasterRenderContext()
        : this(new FontSet())
    {
    }

    /// <summary>
    /// Creates a render context that draws with the fonts of <paramref name="fontSet"/> alone: those installed on the machine if it sees them (<c>new FontSet()</c>), only
    /// the ones added to it if it does not (<c>new FontSet(includeInstalledFonts: false)</c>, which draws the same on every machine).
    /// </summary>
    /// <param name="fontSet">the fonts to draw with; fonts added to the context later are added to it</param>
    public RasterRenderContext(FontSet fontSet)
    {
        ArgumentNullException.ThrowIfNull(fontSet);
        _fontSet = fontSet;
        foreach (var familyName in fontSet.AddedFamilyNames)
            AddFontFamily(new NamedFontFamily(familyName));

        // Unlike PdfRenderContext's constructor, this deliberately skips CSS generic-family aliasing
        // (Helvetica->Arial, system-ui, math, etc.) - a standalone canvas author names a real family
        // directly, not a CSS generic keyword, so there is no CSS cascade here to resolve one against.
        if (fontSet.IncludesInstalledFonts)
        {
            foreach (var familyName in FontSet.InstalledFamilyNames)
            {
                AddFontFamily(new NamedFontFamily(familyName));
            }
        }
    }

    /// <summary>
    /// Creates a standalone <see cref="RasterCanvas"/> canvas of exactly <paramref name="widthPx"/> by
    /// <paramref name="heightPx"/> device pixels. This canvas's own coordinate convention is plain: one
    /// user-space unit is one device pixel, regardless of <paramref name="dpi"/> - a <c>Rect(0, 0, 100, 50)</c>
    /// and a font <c>size</c> of <c>24</c> both mean exactly that many pixels. <paramref name="dpi"/> is
    /// accepted for forward compatibility (a future encoder that tags physical resolution on save) but does
    /// not otherwise affect drawing today.
    /// </summary>
    public RasterCanvas CreateCanvas(int widthPx, int heightPx, double dpi = 96) => CreateCanvas(widthPx, heightPx, dpi, wide: false);

    /// <summary>
    /// <see cref="CreateCanvas(int, int, double)"/> for a canvas whose surface also keeps its pixels as floating point (<paramref name="wide"/>): a color given to a
    /// <see cref="SolidBrush"/> as a <see cref="WideColor"/>, and the pixels of an image made by <see cref="Canvas.CreateWideImage"/>, are kept as they are, outside 0 to 1 too, and the
    /// canvas's <see cref="RasterCanvas.Surface"/> gives them back through <see cref="RasterSurface.WidePixels"/>.
    /// </summary>
    /// <param name="widthPx">the width, in device pixels</param>
    /// <param name="heightPx">the height, in device pixels</param>
    /// <param name="dpi">accepted for forward compatibility</param>
    /// <param name="wide">whether the surface keeps floating-point pixels</param>
    public RasterCanvas CreateCanvas(int widthPx, int heightPx, double dpi, bool wide)
    {
        _ = dpi;
        var surface = new RasterSurface(widthPx, heightPx, gridX: 0, gridY: 0, pixelsPerUnitX: 1, pixelsPerUnitY: 1, wide);
        return new RasterCanvas(this, surface, pixelsPerPoint: PixelsPerPoint);
    }

    /// <summary>
    /// Layout units per point, as <see cref="RenderContext.LayoutUnitsPerPoint"/> reports it: <c>1</c> (the default) means a layout unit is a point, which
    /// a canvas from <see cref="CreateCanvas(int, int, double)"/> then draws as one device pixel. A document laid out against this context at <c>96.0 / 72.0</c> has CSS
    /// pixels as its layout unit, so a canvas from <see cref="CreateCanvas(int, int, double)"/> shows it at one CSS pixel per device pixel with no transform in between, and
    /// the engine's snapping of boxes and borders to whole CSS pixels lands on whole device pixels. Set it before the document is loaded.
    /// </summary>
    public double PixelsPerPoint { get; set; } = 1.0;

    /// <inheritdoc/>
    public override double LayoutUnitsPerPoint => PixelsPerPoint;

    /// <inheritdoc/>
    public override string GetCssMediaType(IEnumerable<string> mediaTypesAvailable) => "screen";

    /// <summary>
    /// Answers a document's requests for what it refers to (an image, a style sheet, a font) by address, or <see langword="null"/> (the default) to
    /// load nothing: a surface has no resource loading of its own.
    /// </summary>
    public Func<Uri, ValueTask<RNetworkResponse?>>? ResourceLoader { get; set; }

    /// <summary>
    /// The address a document's relative references resolve against when it declares no <c>&lt;base href&gt;</c> of its own: the document's own address.
    /// <see langword="null"/> (the default) leaves relative references unresolved.
    /// </summary>
    public Uri? DocumentAddress { get; set; }

    /// <inheritdoc/>
    public override Uri? BaseUri => DocumentAddress;

    /// <inheritdoc/>
    public override ValueTask<RNetworkResponse?> GetResourceStream(Uri uri) => ResourceLoader is { } loader ? loader(uri) : default;

    /// <summary>Registers a font directly under <paramref name="fontFamilyName"/>, bypassing CSS <c>@font-face</c> entirely.</summary>
    public async ValueTask AddFont(Stream stream, string? fontFamilyName)
    {
        using var memoryStream = new MemoryStream();
        // In memory or on a local disk the copy does not need to wait, which lets a document that must not wait (SynchronousOnly) register the font.
        if (stream is MemoryStream or FileStream)
            stream.CopyTo(memoryStream);
        else
            await stream.CopyToAsync(memoryStream);
        AddFontData(memoryStream.ToArray(), fontFamilyName, default, null);
    }

    /// <inheritdoc/>
    protected override PaintColor GetColorInt(string colorName)
    {
        if (!Enum.TryParse<System.Drawing.KnownColor>(colorName, true, out var knownColor))
            return PaintColor.Empty;

        var c = System.Drawing.Color.FromKnownColor(knownColor);
        return PaintColor.FromArgb(c.A, c.R, c.G, c.B);
    }

    /// <inheritdoc/>
    protected override Image ImageFromStreamInt(Stream memoryStream) =>
        DecodedImage.TryDecode(memoryStream) ?? throw new InvalidDataException("The stream is not a recognised image format.");

    /// <inheritdoc/>
    protected override Font CreateFontInt(string family, double size, PaintFontStyle style, double weight = 400, double stretch = 100, double? obliqueSkewSinus = null, string? variations = null) =>
        MatchAndCreateFont(family, size, style, weight, stretch, obliqueSkewSinus);

    /// <inheritdoc/>
    protected override Font CreateFontInt(FontFamily family, double size, PaintFontStyle style, double weight = 400, double stretch = 100, double? obliqueSkewSinus = null, string? variations = null) =>
        MatchAndCreateFont(family.Name, size, style, weight, stretch, obliqueSkewSinus);

    /// <summary>Drops the synthesis <c>font-synthesis-weight</c>/<c>-style: none</c> forbade.</summary>
    private static SyntheticStyle Restrict(SyntheticStyle synthesis, PaintFontStyle style)
    {
        if ((style & PaintFontStyle.NoSyntheticBold) != 0) synthesis &= ~SyntheticStyle.Bold;
        if ((style & PaintFontStyle.NoSyntheticItalic) != 0) synthesis &= ~SyntheticStyle.Italic;
        return synthesis;
    }

    private static bool IsItalic(PaintFontStyle style) => (style & PaintFontStyle.Italic) == PaintFontStyle.Italic;

    /// <summary>A plain <see cref="TypefaceFont"/> where a layout unit is a point; otherwise a <see cref="RasterFont"/> over one built in points, which reports its metrics in layout units.</summary>
    private Font NewFont(PeachDrawing.Text.Typeface typeface, double size, SyntheticStyle synthesis, double? obliqueSkewSinus) =>
        PixelsPerPoint == 1.0
            ? new TypefaceFont(typeface, size, synthesis, obliqueSkewSinus)
            : new RasterFont(new TypefaceFont(typeface, size / PixelsPerPoint, synthesis, obliqueSkewSinus), PixelsPerPoint);

    private Font MatchAndCreateFont(string family, double size, PaintFontStyle style, double weight, double stretch, double? obliqueSkewSinus)
    {
        var query = TypefaceQuery.From(weight, stretch, IsItalic(style), null, null, obliqueSkewSinus);
        var match = _fontSet.MatchOrFallback(family, query);
        return NewFont(match.Typeface, size, Restrict(match.Synthesis, style), obliqueSkewSinus);
    }

    /// <inheritdoc/>
    protected override Font? CreateFontForCodepointInt(string family, double size, PaintFontStyle style, double weight, double stretch, double? obliqueSkewSinus, System.Text.Rune codepoint, string? variations)
    {
        // A null here tells the caller to try the next family in the stack: never build a font for a family
        // that can't render this codepoint.
        if (!_fontSet.TryFindFamily(family, out var typefaceFamily)
            || !typefaceFamily.TryMatch(TypefaceQuery.From(weight, stretch, IsItalic(style), codepoint, null, obliqueSkewSinus), out var match))
        {
            return null;
        }

        return NewFont(match.Typeface, size, Restrict(match.Synthesis, style), obliqueSkewSinus);
    }

    /// <inheritdoc/>
    protected override Font? CreateSystemFallbackFontForCodepointInt(double size, PaintFontStyle style, double weight, double stretch, double? obliqueSkewSinus, System.Text.Rune codepoint, EmojiPresentation presentation, string? variations)
    {
        if (!_fontSet.TryFindCoveringFamily(codepoint, presentation, out var fallbackFamily))
            return null;

        try
        {
            if (!fallbackFamily.TryMatch(TypefaceQuery.From(weight, stretch, IsItalic(style), codepoint, null, obliqueSkewSinus), out var match))
                return null;

            return NewFont(match.Typeface, size, Restrict(match.Synthesis, style), obliqueSkewSinus);
        }
        catch
        {
            // Mirrors PdfRenderContext's own catch here: a candidate that passed the cmap-coverage
            // pre-check can still fail to actually load.
            return null;
        }
    }

    /// <inheritdoc/>
    protected override bool FamilyHasExplicitUnicodeRangesInt(string family) => _fontSet.HasExplicitRanges(family);

    /// <inheritdoc/>
    protected override async ValueTask<bool> AddFontFromStream(string fontFamilyName, Stream stream, string? format, FontFaceDescriptors descriptors = default, IReadOnlyList<RuneInterval>? unicodeRanges = null)
    {
        if (format is null or "truetype" or "woff" or "woff2" or "opentype")
        {
            using var memoryStream = new MemoryStream();
            // In memory or on a local disk the copy does not need to wait, which lets a document that must not wait (SynchronousOnly) register the font.
            if (stream is MemoryStream or FileStream)
                stream.CopyTo(memoryStream);
            else
                await stream.CopyToAsync(memoryStream);
            AddFontData(memoryStream.ToArray(), fontFamilyName, descriptors, unicodeRanges);
            return true;
        }

        return false;
    }

    /// <inheritdoc/>
    protected override ValueTask<bool> AddLocalFont(string fontFamilyName, string localFontFaceName, FontFaceDescriptors descriptors = default, IReadOnlyList<RuneInterval>? unicodeRanges = null)
    {
        if (!_fontSet.TryGetFontData(localFontFaceName, out var data))
            return new ValueTask<bool>(false);

        AddFontData(data, fontFamilyName, descriptors, unicodeRanges);
        return new ValueTask<bool>(true);
    }

    private void AddFontData(ReadOnlyMemory<byte> data, string? fontFamilyName, FontFaceDescriptors descriptors, IReadOnlyList<RuneInterval>? unicodeRanges)
    {
        var family = _fontSet.AddData(data, new AddOptions
        {
            FamilyName = fontFamilyName,
            WeightRange = descriptors.Weight,
            IsItalic = descriptors.IsItalic,
            WidthRange = descriptors.Width,
            ObliqueRange = descriptors.Oblique,
            UnicodeRanges = unicodeRanges
        });

        AddFontFamily(new NamedFontFamily(family.Name));
    }
}
