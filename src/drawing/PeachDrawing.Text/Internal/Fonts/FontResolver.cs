#nullable disable warnings


using PeachDrawing.Text.Unicode;
using PeachDrawing.Text.Internal.Fonts;
using PeachDrawing.Text.Internal.Fonts.OpenType;
using PeachDrawing.Text.Internal.Text;
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;


namespace PeachDrawing.Text.Internal.Fonts
{


    internal class FontResolver : IFontResolver
    {
        /// <summary>The angle CSS Fonts 4 §5.2 maps <c>font-style: italic</c> to when it is compared with faces that declare oblique angles.</summary>
        private const double ItalicAsObliqueAngle = 11;

        private static readonly FrozenDictionary<string, (string Path, int FaceIndex)> _systemFontPaths;
        private static readonly FrozenDictionary<string, FontFamilyModel> _systemFamilies;

        /// <summary>
        /// The display names of <see cref="_systemFamilies"/> in <see cref="PreferredFamilyOrder"/>, with the first that covers Latin moved to
        /// the front (<see cref="LatinStandInFirst"/>). Lazy, because finding that family reads a cmap or two.
        /// </summary>
        private static readonly Lazy<IReadOnlyList<string>> _systemFamilyOrder;

        // A system font file never changes during the process's lifetime (same rationale as
        // _systemFontPaths/_systemFamilies above), so caching its bytes by path here - once, process-wide -
        // means every FontResolver instance after the first to need a given face (e.g. a per-codepoint
        // fallback face like an emoji/CJK font, resolved fresh by every test's own short-lived instance)
        // reuses the same byte[] instead of re-reading a potentially multi-megabyte file from disk. This
        // also makes FontFileData.GetOrCreateFrom's own buffer-identity hash memo (see FontFileData.cs)
        // actually hit for system fonts, not just custom ones - see .claude/recent-fixes for the measured
        // effect.
        private static readonly ConcurrentDictionary<(string Path, int FaceIndex), byte[]> _systemFontBytesCache = new();

        private readonly Dictionary<string, byte[]> _CustomFonts = [];
        private readonly Dictionary<string, FontFamilyModel> InstalledFonts;

        /// <summary>Per-family answer of <see cref="HasExplicitRanges"/> (the layout fast path asks it for every word); an entry is dropped when its family is re-registered.</summary>
        private readonly Dictionary<string, bool> _hasExplicitRangesCache = [with(StringComparer.OrdinalIgnoreCase)];

        /// <summary>
        /// Family names (lowercased, matching <see cref="InstalledFonts"/>'s own key convention)
        /// registered via <see cref="AddFont(Stream, string)"/> on THIS instance - i.e. not just
        /// inherited read-only from the shared static <see cref="_systemFamilies"/> snapshot. Used by
        /// <c>XGlyphTypeface.GetOrCreateFrom</c> to decide whether a request for this family must
        /// be routed through this instance's own <see cref="InstanceFontResolverInfosByTypefaceKey"/> cache (and the PDF layer's per-instance glyph typeface cache) instead of the global,
        /// process-wide ones - two different <see cref="FontResolver"/> instances (i.e. two different
        /// <c>PdfGenerator</c>s) can register DIFFERENT bytes under the SAME custom family name (e.g. two
        /// requests each with their own <c>@font-face</c> for the same CSS family), and must never share
        /// a cache slot for it.
        /// </summary>
        private readonly HashSet<string> _customFamilyNames = [with(StringComparer.OrdinalIgnoreCase)];

        /// <summary>
        /// Per-face cmap-coverage cache (face name → covered codepoint ranges), populated lazily the
        /// first time a face with no explicit <c>unicode-range</c> is coverage-tested during
        /// per-codepoint matching. Instance-scoped (like <see cref="_CustomFonts"/>) so it is collected
        /// with this resolver and never shared across <c>PdfGenerator</c> instances.
        /// </summary>
        private readonly Dictionary<string, IReadOnlyList<RuneInterval>> _coverageCache = [with(StringComparer.Ordinal)];

        /// <summary>
        /// Last-resort system-fallback cache (codepoint value → winning family key, or null when no
        /// registered family covers it at all) populated by <see cref="FindFamilyCoveringCodepoint"/>.
        /// Instance-scoped for the same reason as <see cref="_coverageCache"/> - never shared across
        /// <c>PdfGenerator</c> instances/threads.
        /// </summary>
        private readonly Dictionary<(int Codepoint, EmojiPresentation Presentation), string?> _systemFallbackCache = [];

        /// <summary>
        /// This instance's own typeface-key-keyed resolver-info cache - the per-instance counterpart to
        /// <see cref="FontFactory"/>'s global <c>FontResolverInfosByName</c>, used only for custom
        /// families. See <see cref="InstanceFontResolverInfosByTypefaceKey"/>.
        /// </summary>
        internal Dictionary<string, FontResolverInfo> InstanceFontResolverInfosByTypefaceKey { get; } = [];

        /// <summary>
        /// Whether <paramref name="familyName"/> was registered via <see cref="AddFont(Stream, string)"/>
        /// on this specific instance (as opposed to being resolvable purely from the shared, immutable,
        /// safe-to-share-globally system-font snapshot).
        /// </summary>
        internal bool IsCustomFamily(string familyName) => _customFamilyNames.Contains(familyName);

        /// <summary>Whether this instance can see any family at all, installed or added.</summary>
        internal bool HasFamilies => InstalledFonts.Count > 0;

        /// <summary>
        /// Looks a family up by name, ignoring case, and reports its display name (the spelling it was registered
        /// or discovered under).
        /// </summary>
        internal bool TryGetFamilyName(string familyName, out string displayName)
        {
            if (InstalledFonts.TryGetValue(familyName, out var family))
            {
                displayName = family.Name;
                return true;
            }

            displayName = string.Empty;
            return false;
        }

        public static string[] SupportedFonts { get; }

        /// <summary>
        /// The display name (<see cref="FontFamilyModel.Name"/>) of every system font family already
        /// discovered and parsed once into <see cref="_systemFamilies"/> at process start. Lets a caller
        /// that only needs the family names (e.g. <c>PdfRenderContext</c>
        /// registering them with <c>RAdapter.AddFontFamily</c>) avoid re-opening and re-parsing every
        /// font file on disk purely to recompute a name this static constructor already produced.
        /// In <see cref="PreferredFamilyOrder"/>, with the first family that covers Latin at the front, so a caller that takes the first
        /// name as a stand-in (the engine's default font when no Arial substitute is installed) gets the same family on every run, one
        /// that draws Latin text and is proportional when a proportional family does.
        /// </summary>
        internal static IEnumerable<string> SystemFamilyDisplayNames => _systemFamilyOrder.Value;

        // Collections (.ttc/.otc) come last so a machine's first discovered font is still an ordinary one. A
        // collection is where a platform ships some of its own fonts - Windows' Cambria Math and MS Gothic,
        // macOS's Helvetica, Times and Menlo, the Noto CJK fonts on Linux - so leaving them out left those
        // families invisible.
        private static readonly string[] FontExtensions = ["*.ttf", "*.otf", "*.ttc", "*.otc"];

        internal static string[] GetFontFiles(string dir)
        {
            if (!Directory.Exists(dir))
                return [];

            try
            {
                return [.. FontExtensions.SelectMany(pattern => Directory.GetFiles(dir, pattern, SearchOption.AllDirectories))];
            }
            catch (UnauthorizedAccessException)
            {
                // Some directories (e.g. Android's /data/fonts, /product/fonts) may exist
                // but be unreadable depending on OEM/OS-version SELinux policy. Treat that
                // the same as "no fonts here" rather than failing font discovery entirely.
                return [];
            }
        }

        static FontResolver()
        {
            var isAndroid = System.OperatingSystem.IsAndroid();
            var isIOS = System.OperatingSystem.IsIOS();
            var isOSX = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX);
            var isMacCatalyst = System.OperatingSystem.IsMacCatalyst();
            var isTvOS = System.OperatingSystem.IsTvOS();
            var isLinux = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux);
            var isWindows = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows);

            SupportedFonts = DiscoverSupportedFonts(isOSX, isLinux, isWindows, isAndroid, isIOS, isMacCatalyst, isTvOS);

            (_systemFontPaths, _systemFamilies) = ParseSystemFonts(SupportedFonts, out var familyOrder);
            _systemFamilyOrder = new Lazy<IReadOnlyList<string>>(() => LatinStandInFirst(familyOrder, SystemFamilyCoversLatin));
        }

        /// <summary>
        /// The installed fonts of the platform, each named by the "path" the rest of this class reads it from (see
        /// <see cref="SystemFontStorage"/>). The platform is given as flags so every branch can be run on any host.
        /// </summary>
        /// <param name="isOSX">macOS.</param>
        /// <param name="isLinux">Linux (fontconfig).</param>
        /// <param name="isWindows">Windows.</param>
        /// <param name="isAndroid">Android, checked before Linux because it can report as both.</param>
        /// <param name="isIOS">iOS and iPadOS.</param>
        /// <param name="isMacCatalyst">Mac Catalyst.</param>
        /// <param name="isTvOS">tvOS.</param>
        /// <param name="appleSource">
        /// Stands in for the CoreText source on the Apple platforms (its argument says whether a font CoreText
        /// backs with a readable file is named by that file); null uses CoreText itself.
        /// </param>
        internal static string[] DiscoverSupportedFonts(bool isOSX, bool isLinux, bool isWindows, bool isAndroid, bool isIOS, bool isMacCatalyst = false, bool isTvOS = false, Func<bool, string[]>? appleSource = null)
        {
            // Checked first: RuntimeInformation.IsOSPlatform(OSPlatform.Linux) is not
            // guaranteed to exclude Android (Linux-kernel-based), so Android/iOS must be
            // routed to their own branches before isLinux/isOSX are consulted.
            if (isAndroid)
            {
                var candidateDirs = new[] { "/system/fonts", "/product/fonts", "/data/fonts" };

                return [.. candidateDirs
                    .SelectMany(GetFontFiles)
                    .Distinct(StringComparer.OrdinalIgnoreCase)];
            }

            // The Apple platforms have one source: CoreText, which knows every installed font. Their font
            // directories are not scanned. Where the system hands out font files (macOS, Mac Catalyst) CoreText
            // names them; where it does not (iOS, tvOS) the fonts are read table by table through CoreText.
            if (isIOS || isTvOS || isMacCatalyst || isOSX)
            {
                var preferFiles = isOSX || isMacCatalyst;
                if (appleSource is not null)
                    return appleSource(preferFiles);

                return DiscoverApple(preferFiles);
            }

            if (isLinux)
            {
                return LinuxSystemFontResolver.Resolve();
            }

            if (isWindows)
            {
                var fontDir = System.Environment.ExpandEnvironmentVariables(@"%SystemRoot%\Fonts");
                var fontPaths = new List<string>(GetFontFiles(fontDir));

                var appdataFontDir = System.Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Microsoft\Windows\Fonts");
                fontPaths.AddRange(GetFontFiles(appdataFontDir));

                return [.. fontPaths];
            }

            // Other platforms without system font discovery (tvOS, watchOS, browser/WASM,
            // ...): start with no system fonts and rely on fonts registered via
            // PdfGenerator.AddFontFromStream.
            return [];
        }


        /// <summary>
        /// The family the system user interface font in <paramref name="design"/> is installed under (San Francisco for
        /// <see cref="Apple.AppleUiDesign.System"/>, whatever its name table calls it), or null off the Apple platforms and
        /// when the system has no such font. Its name is not a name anyone could guess: the fonts are private to the system
        /// and named ".SF NS" and the like, so the family is found through the font itself.
        /// </summary>
        internal static string? AppleUiFamilyName(Apple.AppleUiDesign design)
        {
            if (!(System.OperatingSystem.IsMacOS() || System.OperatingSystem.IsIOS() || System.OperatingSystem.IsMacCatalyst() || System.OperatingSystem.IsTvOS()))
                return null;

            return _appleUiPaths.TryGetValue(design, out var path) ? FamilyOfPath(_systemFontPaths, _systemFamilies.Values, path) : null;
        }

        /// <summary>
        /// The family the face read from <paramref name="path"/> is registered under: the family of the first face (by face index) of that
        /// path, or <see langword="null"/> when no face came from it.
        /// </summary>
        internal static string? FamilyOfPath(IEnumerable<KeyValuePair<string, (string Path, int FaceIndex)>> faces, IEnumerable<FontFamilyModel> families, string path)
        {
            var faceName = faces
                .Where(face => string.Equals(face.Value.Path, path, StringComparison.Ordinal))
                .OrderBy(face => face.Value.FaceIndex)
                .Select(face => face.Key)
                .FirstOrDefault();

            return faceName is null
                ? null
                : families.FirstOrDefault(family => family.Faces.Any(face => string.Equals(face.Description.FontNameInvariantCulture, faceName, StringComparison.Ordinal)))?.Name;
        }

        /// <summary>Where the system interface font of each design is, by the "path" the font list names it by; set by the one discovery the process makes.</summary>
        private static IReadOnlyDictionary<Apple.AppleUiDesign, string> _appleUiPaths = new Dictionary<Apple.AppleUiDesign, string>();

        private static string[] DiscoverApple(bool preferFiles)
        {
            if (System.OperatingSystem.IsMacOS() || System.OperatingSystem.IsIOS() || System.OperatingSystem.IsMacCatalyst() || System.OperatingSystem.IsTvOS())
            {
                var paths = Apple.AppleSystemFonts.Discover(preferFiles, out var uiPaths);
                _appleUiPaths = uiPaths;
                return paths;
            }

            return [];
        }

        // Whether the fonts installed on the machine are visible to this resolver. When they are not, only fonts added to it are.
        private readonly bool _includeSystemFonts;

        public FontResolver(bool includeSystemFonts = true)
        {
            _includeSystemFonts = includeSystemFonts;
            InstalledFonts = includeSystemFonts
                ? new Dictionary<string, FontFamilyModel>(_systemFamilies, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, FontFamilyModel>(StringComparer.OrdinalIgnoreCase);
        }

        private readonly struct FontFileInfo
        {
            private FontFileInfo(TtfFontDescription fontDescription)
            {
                this.FontDescription = fontDescription;
            }

            public TtfFontDescription FontDescription { get; }

            public string FamilyName => this.FontDescription.FontFamilyInvariantCulture;


            public static FontFileInfo From(TtfFontDescription fontDescription) => new(fontDescription);
        }

        public void AddFont(Stream stream, string fontFamilyName)
        {
            AddFont(stream, fontFamilyName, weightOverride: null, isItalicOverride: null, stretchOverride: null);
        }

        /// <summary>
        /// Registers a font under <paramref name="fontFamilyName"/>, optionally overriding the face's own
        /// sniffed weight/style with the values an <c>@font-face</c> rule declared for it (its
        /// <c>font-weight</c>/<c>font-style</c> descriptors are authoritative for how that specific
        /// resource participates in matching, independent of what the file's own internal tables say -
        /// see <c>DomParser.CascadeApplyStyleFonts</c>). Null means "use the value sniffed from the file
        /// itself" (the previous, only, behavior).
        /// <para><paramref name="unicodeRanges"/> restricts which codepoints this face is used for (an
        /// <c>@font-face</c> <c>unicode-range</c> descriptor, or an explicit registration list); null
        /// means "no restriction - use this face for whatever its font's cmap actually covers".</para>
        /// </summary>
        public void AddFont(Stream stream, string fontFamilyName, int? weightOverride, bool? isItalicOverride, int? stretchOverride = null, IReadOnlyList<RuneInterval>? unicodeRanges = null)
        {
            AddFont(stream, fontFamilyName, new DeclaredFace(
                weightOverride is { } weightValue ? new AxisRange(weightValue) : null,
                isItalicOverride,
                stretchOverride is { } stretchValue ? new AxisRange(WidthClasses.ToPercent(stretchValue)) : null,
                null), unicodeRanges);
        }

        /// <summary>
        /// What an <c>@font-face</c> rule declares about a face in place of what the file says about itself. A null member says nothing:
        /// the file is asked, and a variable font that is asked for its range answers with the range of its own axes.
        /// </summary>
        /// <param name="Weight">The weights the face covers.</param>
        /// <param name="IsItalic">Whether the face is italic or oblique.</param>
        /// <param name="Width">The widths the face covers, as percentages of the normal width.</param>
        /// <param name="Oblique">The oblique angles the face covers, in degrees leaning to the right.</param>
        internal readonly record struct DeclaredFace(AxisRange? Weight, bool? IsItalic, AxisRange? Width, AxisRange? Oblique);

        /// <summary>
        /// The index of the face in the collection <paramref name="collectionBytes"/> whose family name (name ID 1) or full name
        /// (name ID 4) is <paramref name="name"/>, ignoring case; 0 when no face has that name. A face that cannot be read is
        /// skipped, as <see cref="TtfFontDescription.LoadDescriptions"/> skips it.
        /// </summary>
        internal static int CollectionFaceNamed(byte[] collectionBytes, string name)
        {
            using var stream = new MemoryStream(collectionBytes, writable: false);
            var count = SfntCollection.FaceCount(stream);
            for (var faceIndex = 0; faceIndex < count; faceIndex++)
            {
                TtfFontDescription description;
                try
                {
                    description = TtfFontDescription.LoadDescription(stream, faceIndex);
                }
                catch (Exception e) when (TtfFontDescription.IsUnreadableFace(e))
                {
                    continue;
                }

                if (string.Equals(description.FontFamilyInvariantCulture, name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(description.FontNameInvariantCulture, name, StringComparison.OrdinalIgnoreCase))
                    return faceIndex;
            }

            return 0;
        }

        internal void AddFont(Stream stream, string fontFamilyName, DeclaredFace declared, IReadOnlyList<RuneInterval>? unicodeRanges)
        {
            AddFont(ReadToEnd(stream), fontFamilyName, declared, unicodeRanges);
        }

        /// <summary>
        /// What is left of <paramref name="stream"/>, in an array made once at its final size when the stream can say what that is. A
        /// stream that says it wrongly is still read to its end.
        /// </summary>
        internal static byte[] ReadToEnd(Stream stream)
        {
            if (stream.CanSeek && stream.Length - stream.Position is >= 0 and var left && left <= Array.MaxLength)
            {
                var bytes = new byte[left];
                var read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                if (read < bytes.Length)
                    return bytes[..read];

                var next = stream.ReadByte();
                if (next < 0)
                    return bytes;

                using var longer = new MemoryStream();
                longer.Write(bytes);
                longer.WriteByte((byte)next);
                stream.CopyTo(longer);
                return longer.ToArray();
            }

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        /// <summary>
        /// <see cref="AddFont(Stream, string, DeclaredFace, IReadOnlyList{RuneInterval}?)"/> over bytes already in memory, which the
        /// resolver keeps rather than copies: nothing else may write to them.
        /// </summary>
        internal void AddFont(byte[] fontBytes, string fontFamilyName, DeclaredFace declared, IReadOnlyList<RuneInterval>? unicodeRanges)
        {
            // A .ttc/.otc collection registers one face, rebuilt as a standalone font because the rest of the pipeline reads one
            // font per registration: the face whose family or full name is the name it is registered under ("Noto Sans CJK KR"
            // from NotoSansCJK-Regular.ttc), or the first face when none is.
            if (SfntCollection.IsCollection(fontBytes))
                fontBytes = SfntCollection.ExtractFace(fontBytes, CollectionFaceNamed(fontBytes, fontFamilyName));

            var fontFileInfo = FontFileInfo.From(TtfFontDescription.LoadDescription(new MemoryStream(fontBytes, writable: false)));
            var key = fontFamilyName.ToLowerInvariant();
            _customFamilyNames.Add(key);

            // What a descriptor leaves out (CSS Fonts 4: "auto") a variable font answers with the range of its own axes, so a file
            // registered with no descriptors covers every weight, width and slant it can draw.
            var description = fontFileInfo.FontDescription;
            var weightRange = declared.Weight ?? description.WeightRange;
            var widthRange = declared.Width ?? description.WidthRange;
            var obliqueRange = declared.Oblique ?? (declared.IsItalic is null ? description.ObliqueRange : null);

            // The nominal weight and width are the ones nearest to normal that the face covers: what the face is when a caller
            // asks for no more than it, and what the rest of the pipeline reads off its description.
            var weight = weightRange is { } coveredWeights
                ? (int)Math.Round(coveredWeights.Clamp(TtfFontDescription.DefaultWeight))
                : fontFileInfo.FontDescription.Weight;
            var stretch = widthRange is { } coveredWidths
                ? WidthClasses.FromPercent(coveredWidths.Clamp(WidthClasses.Normal))
                : fontFileInfo.FontDescription.Stretch;
            var isItalic = declared.IsItalic
                           ?? (declared.Oblique is not null || fontFileInfo.FontDescription.Style is FaceStyle.Italic or FaceStyle.BoldItalic);

            // The face name is the identity under which the bytes are stored and later fetched
            // (GetFont) for embedding. It is normally the font's own internal name, which keeps every
            // existing test asserting FaceName == the file's internal name valid. But two DIFFERENT fonts
            // can share one internal name (a common webfont-subset pattern - e.g. every "Roboto" subset
            // file reports "Roboto"); those must not collide in _CustomFonts (the second would overwrite
            // the first's bytes). So when a *different* byte set is already registered under this internal
            // name, disambiguate with a content hash (collision-resistant: a font made to share another's checksum would
            // otherwise take its slot). Browsers identify a font resource by its bytes,
            // never by the file's self-reported name - this makes the byte store do the same.
            var internalName = fontFileInfo.FontDescription.FontNameInvariantCulture;
            var faceName = internalName;
            if (_CustomFonts.TryGetValue(internalName, out var existingBytes) && !existingBytes.AsSpan().SequenceEqual(fontBytes))
            {
                faceName = $"{internalName}#{FontFileData.GetOrComputeHash(fontBytes)}";
            }

            // The STORED description's own Weight/Style/Stretch must reflect the override too, not just
            // the matching axes it's filed under - FontResolver.ResolveTypeface's synthesis decision
            // (and any other future consumer) reads these fields directly off the returned face. The face
            // name is likewise stored on it, so ResolveTypeface hands back the (possibly disambiguated)
            // name GetFont expects.
            var effectiveStyle = (isItalic, weight >= 700) switch
            {
                (true, true) => FaceStyle.BoldItalic,
                (true, false) => FaceStyle.Italic,
                (false, true) => FaceStyle.Bold,
                (false, false) => FaceStyle.Regular
            };
            var overridden = declared.Weight is not null || declared.IsItalic is not null || declared.Width is not null || declared.Oblique is not null;
            var baseDescription = overridden
                ? fontFileInfo.FontDescription with { Weight = weight, Style = effectiveStyle, Stretch = stretch }
                : fontFileInfo.FontDescription;
            var faceDescription = baseDescription with { FontNameInvariantCulture = faceName };

            var declaredRanges = weightRange is null && widthRange is null && obliqueRange is null
                ? null
                : new FaceRanges(
                    weightRange ?? new AxisRange(weight),
                    widthRange ?? new AxisRange(WidthClasses.ToPercent(stretch)),
                    obliqueRange);

            var entry = new FontFaceEntry(weight, isItalic, stretch, unicodeRanges, faceDescription) { Declared = declaredRanges };

            // family may be a shared static FontFamilyModel from _systemFamilies (or an already-private
            // clone from a prior AddFont call on this instance). Clone before mutating so we never write
            // into state shared with other FontResolver instances/threads. Replace any existing face
            // occupying the same slot (same axes AND same range set) - a re-registration - while letting a
            // same-axes face with a *different* range set coexist (that is exactly the unicode-range
            // subset case).
            var clonedFamily = new FontFamilyModel { Name = InstalledFonts.TryGetValue(key, out var family) ? family.Name : fontFamilyName };
            if (family is not null)
            {
                foreach (var face in family.Faces)
                {
                    if (!IsSameFaceSlot(face, entry))
                        clonedFamily.Faces.Add(face);
                }
            }
            clonedFamily.Faces.Add(entry);
            InstalledFonts[key] = clonedFamily;
            _hasExplicitRangesCache.Remove(key);

            _CustomFonts[faceName] = fontBytes;
        }

        private static bool IsSameFaceSlot(FontFaceEntry existing, FontFaceEntry added)
        {
            return existing.Italic == added.Italic
                   && existing.Ranges.Weight == added.Ranges.Weight
                   && existing.Ranges.Width == added.Ranges.Width
                   && existing.Ranges.Oblique == added.Ranges.Oblique
                   && RangesEqual(existing.ExplicitRanges, added.ExplicitRanges);
        }

        private static bool RangesEqual(IReadOnlyList<RuneInterval>? a, IReadOnlyList<RuneInterval>? b)
        {
            if (a is null || b is null)
                return a is null && b is null;
            if (a.Count != b.Count)
                return false;
            for (var i = 0; i < a.Count; i++)
            {
                if (!a[i].Equals(b[i]))
                    return false;
            }
            return true;
        }

        internal static (FrozenDictionary<string, (string Path, int FaceIndex)> Paths, FrozenDictionary<string, FontFamilyModel> Families) ParseSystemFonts(string[] sSupportedFonts) =>
            ParseSystemFonts(sSupportedFonts, out _);

        /// <inheritdoc cref="ParseSystemFonts(string[])"/>
        /// <param name="sSupportedFonts">the font files</param>
        /// <param name="familyOrder">the families found, in <see cref="PreferredFamilyOrder"/></param>
        internal static (FrozenDictionary<string, (string Path, int FaceIndex)> Paths, FrozenDictionary<string, FontFamilyModel> Families) ParseSystemFonts(string[] sSupportedFonts, out IReadOnlyList<string> familyOrder)
        {
            var fontPaths = new Dictionary<string, (string Path, int FaceIndex)>();
            var tempFontInfoList = new List<FontFileInfo>();
            var faces = new List<(string Path, int FaceIndex, TtfFontDescription Description)>();

            foreach (var fontPathFile in sSupportedFonts)
            {
                try
                {
                    Debug.WriteLine(fontPathFile);

                    // One entry per face: an ordinary font file has one, a .ttc/.otc collection several,
                    // each its own family/weight/style (and so its own place in the family model).
                    foreach (var (faceIndex, description) in TtfFontDescription.LoadDescriptions(fontPathFile))
                    {
                        var fontInfo = FontFileInfo.From(description);
                        tempFontInfoList.Add(fontInfo);
                        faces.Add((fontPathFile, faceIndex, description));

                        if (!fontPaths.ContainsKey(description.FontNameInvariantCulture))
                        {
                            fontPaths.Add(description.FontNameInvariantCulture, (fontPathFile, faceIndex));
                        }
                    }
                }
                catch (System.Exception e)
                {
                    Debug.WriteLine(e);
                }
            }

            var families = new Dictionary<string, FontFamilyModel>(StringComparer.OrdinalIgnoreCase);

            // Deserialize all font families
            foreach (var familyGroup in tempFontInfoList.GroupBy(info => info.FamilyName))
                try
                {
                    var familyName = familyGroup.Key;
                    var family = DeserializeFontFamily(familyName, familyGroup);
                    families.Add(familyName.ToLowerInvariant(), family);
                }
                catch (System.Exception e)
                {
                    Debug.WriteLine(e);
                }

            familyOrder = [.. PreferredFamilyOrder(faces).Where(families.ContainsKey).Select(name => families[name].Name)];
            return (fontPaths.ToFrozenDictionary(), families.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase));
        }


        /// <summary>
        /// The installed families in the order a stand-in is taken from when nothing names one (the default font when no Arial
        /// substitute is installed, the last resort for a family nobody has): families with a proportional face before
        /// monospaced-only ones, then by the first face's file path (ordinal) and face index. Discovery order (fontconfig's list,
        /// a directory walk) and hash order are not stable, and taking the first of them put a monospaced face such as
        /// "Noto Sans Mono CJK HK" - the last face of the Noto CJK collection - behind every unnamed family.
        /// </summary>
        internal static IReadOnlyList<string> PreferredFamilyOrder(IEnumerable<(string Path, int FaceIndex, TtfFontDescription Description)> faces)
        {
            return [.. faces
                .Where(face => !string.IsNullOrEmpty(face.Description.FontFamilyInvariantCulture))
                .GroupBy(face => face.Description.FontFamilyInvariantCulture, StringComparer.OrdinalIgnoreCase)
                .Select(family =>
                {
                    var first = family.OrderBy(face => face.Path, StringComparer.Ordinal).ThenBy(face => face.FaceIndex).First();
                    return (first.Description.FontFamilyInvariantCulture, first.Path, first.FaceIndex, Proportional: family.Any(face => !face.Description.IsFixedPitch));
                })
                .OrderBy(family => family.Proportional ? 0 : 1)
                .ThenBy(family => family.Path, StringComparer.Ordinal)
                .ThenBy(family => family.FaceIndex)
                .Select(family => family.FontFamilyInvariantCulture)];
        }

        /// <summary>
        /// <paramref name="order"/> with its first family that covers Latin moved to the front, so the stand-in taken from the front
        /// (the default font, the last resort for an unknown family) can draw the text nobody gave a font. A family that sorts first
        /// but covers no Latin (Noto Sans Arabic beside Noto Sans) would otherwise leave every Latin letter to per-character fallback.
        /// Families are asked about in order and only until one covers Latin, so a coverage read of every installed font is avoided.
        /// The order is unchanged when the first family covers Latin or none does.
        /// </summary>
        /// <param name="order">The installed families in <see cref="PreferredFamilyOrder"/>.</param>
        /// <param name="coversLatin">Whether a family covers Latin.</param>
        internal static IReadOnlyList<string> LatinStandInFirst(IReadOnlyList<string> order, Func<string, bool> coversLatin)
        {
            for (var i = 0; i < order.Count; i++)
            {
                if (!coversLatin(order[i]))
                    continue;

                if (i == 0)
                    return order;

                return [order[i], .. order.Take(i), .. order.Skip(i + 1)];
            }

            return order;
        }

        /// <summary>Whether <paramref name="coverage"/> includes every ASCII letter, A to Z and a to z.</summary>
        /// <param name="coverage">What a face's <c>cmap</c> covers.</param>
        internal static bool CoversBasicLatinLetters(IReadOnlyList<RuneInterval> coverage)
        {
            static bool Covers(IReadOnlyList<RuneInterval> coverage, int first, int last)
            {
                for (var c = first; c <= last; c++)
                {
                    var rune = new Rune(c);
                    if (!coverage.Any(interval => interval.Contains(rune)))
                        return false;
                }

                return true;
            }

            return Covers(coverage, 'A', 'Z') && Covers(coverage, 'a', 'z');
        }

        private static FontFamilyModel DeserializeFontFamily(string fontFamilyName, IEnumerable<FontFileInfo> fontList)
        {
            var font = new FontFamilyModel { Name = fontFamilyName };

            foreach (var info in fontList)
            {
                var isItalic = info.FontDescription.Style is FaceStyle.Italic or FaceStyle.BoldItalic;
                // System fonts declare no explicit unicode-range; their effective coverage is whatever
                // their cmap supports (resolved lazily). Keep the first face seen per (weight, italic,
                // stretch) - the same de-dup the previous dictionary key provided.
                if (!font.Faces.Any(f => f.Weight == info.FontDescription.Weight && f.Italic == isItalic && f.Stretch == info.FontDescription.Stretch))
                    font.Faces.Add(new FontFaceEntry(info.FontDescription.Weight, isItalic, info.FontDescription.Stretch, null, info.FontDescription)
                    {
                        Declared = AxisRangesOf(info.FontDescription)
                    });
            }

            return font;
        }

        /// <summary>
        /// What an installed variable font covers: the ranges of its own axes, with the face's own weight and width standing in for an axis
        /// it lacks. <see langword="null"/> for a font that has none of the three axes, which covers exactly its own weight and width.
        /// </summary>
        private static FaceRanges? AxisRangesOf(TtfFontDescription description)
        {
            if (description.WeightRange is null && description.WidthRange is null && description.ObliqueRange is null)
                return null;

            return new FaceRanges(
                description.WeightRange ?? new AxisRange(description.Weight),
                description.WidthRange ?? new AxisRange(WidthClasses.ToPercent(description.Stretch)),
                description.ObliqueRange);
        }

        public virtual byte[] GetFont(string fontFaceName)
        {
            if (_CustomFonts.TryGetValue(fontFaceName, out var fontBytes))
            {
                return fontBytes;
            }

            if (_includeSystemFonts && _systemFontPaths.TryGetValue(fontFaceName, out var systemFont))
            {
                return _systemFontBytesCache.GetOrAdd(systemFont, static face => LoadSystemFontBytes(face.Path, face.FaceIndex));
            }

            throw new ArgumentOutOfRangeException(nameof(fontFaceName), "Unknown Font Face Name");
        }

        /// <summary>
        /// The parsed source of a font. The faces of an installed collection that share most of their tables are read out of one copy
        /// of the file; every other font has the bytes <see cref="GetFont"/> gives.
        /// </summary>
        internal FontFileData GetFontSource(string fontFaceName)
        {
            return !_CustomFonts.ContainsKey(fontFaceName)
                && _includeSystemFonts && _systemFontPaths.TryGetValue(fontFaceName, out var systemFont)
                && TryGetSharedFontSource(systemFont.Path, systemFont.FaceIndex, out var shared)
                ? shared
                : FontFileData.GetOrCreateFrom(GetFont(fontFaceName));
        }

        /// <summary>The source of a face that is read out of its whole collection, when the collection is one to share (<see cref="LoadCollectionToShare"/>).</summary>
        internal static bool TryGetSharedFontSource(string path, int faceIndex, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out FontFileData? source)
        {
            source = _sharedFontSources.GetOrAdd((path, faceIndex), static face =>
                _sharedCollections.GetOrAdd(face.Path, LoadCollectionToShare, face.FaceIndex) is { } collection
                    ? FontFileData.GetOrCreateFromCollection(collection, face.FaceIndex)
                    : null);
            return source is not null;
        }

        /// <summary>
        /// The bytes of the collection at <paramref name="path"/> when its faces are to share them, or null when each is to have a copy
        /// of its own tables, as the face of an ordinary font file always does.
        /// </summary>
        private static byte[]? LoadCollectionToShare(string path, int faceIndex)
        {
            if (SystemFontStorage.IsVirtual(path))
                return null;

            using var stream = File.OpenRead(path);
            if (!SfntCollection.FacesShareMostOf(stream, faceIndex))
                return null;

            // Padded as a table is, because a table is copied with its padding and the last one in the file may have none
            var bytes = new byte[(stream.Length + 3) & ~3L];
            stream.Seek(0, SeekOrigin.Begin);
            stream.ReadExactly(bytes.AsSpan(0, (int)stream.Length));
            return bytes;
        }

        // Per collection file, the one copy of it its faces are read out of; null for a file that is not shared
        private static readonly ConcurrentDictionary<string, byte[]?> _sharedCollections = new();

        // The source of each face asked for; null for a face of a file that is not shared
        private static readonly ConcurrentDictionary<(string Path, int FaceIndex), FontFileData?> _sharedFontSources = new();

        /// <summary>
        /// The bytes of one font face as the rest of the pipeline expects them: the file itself for an
        /// ordinary font, and for a face of a <c>.ttc</c>/<c>.otc</c> collection a standalone font rebuilt
        /// from just that face's tables (see <see cref="SfntCollection.ExtractFace(Stream, int)"/>).
        /// </summary>
        internal static byte[] LoadSystemFontBytes(string path, int faceIndex)
        {
            // A font with no file behind it is made whole from the platform's tables - already a standalone font.
            if (SystemFontStorage.IsVirtual(path))
                return SystemFontStorage.ReadVirtual(path);

            using var stream = File.OpenRead(path);

            Span<byte> tag = stackalloc byte[4];
            stream.ReadExactly(tag);
            if (SfntCollection.IsCollection(tag))
                return SfntCollection.ExtractFace(stream, faceIndex);

            stream.Seek(0, SeekOrigin.Begin);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }

        public bool HasFont(string fontFaceName)
        {
            return _CustomFonts.ContainsKey(fontFaceName) || (_includeSystemFonts && _systemFontPaths.ContainsKey(fontFaceName));
        }

        /// <summary>
        /// Whether any face of <paramref name="familyName"/> declares an explicit <c>unicode-range</c>.
        /// The layout fast path uses this to decide whether a word must be resolved per-codepoint (to
        /// honor a ranged face) even when the family's default face already covers every character.
        /// </summary>
        public bool HasExplicitRanges(string familyName)
        {
            if (_hasExplicitRangesCache.TryGetValue(familyName, out var cached))
                return cached;

            var has = false;
            if (InstalledFonts.TryGetValue(familyName, out var family))
            {
                foreach (var face in family.Faces)
                {
                    if (face.ExplicitRanges is not null)
                    {
                        has = true;
                        break;
                    }
                }
            }

            _hasExplicitRangesCache[familyName] = has;
            return has;
        }

        public bool NullIfFontNotFound { get; set; } = false;

        public virtual FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
            ResolveTypeface(familyName, isBold ? 700 : 400, isItalic);

        public virtual FontResolverInfo ResolveTypeface(string familyName, int weight, bool isItalic) =>
            ResolveTypeface(familyName, weight, isItalic, TtfFontDescription.DefaultStretch);

        public virtual FontResolverInfo ResolveTypeface(string familyName, int weight, bool isItalic, int stretch) =>
            ResolveTypeface(familyName, weight, isItalic, stretch, codepoint: null);

        public virtual FontResolverInfo ResolveTypeface(string familyName, int weight, bool isItalic, int stretch, Rune? codepoint) =>
            ResolveFace(familyName, new FaceRequest(weight, isItalic, WidthClasses.ToPercent(stretch), codepoint));

        /// <summary>
        /// Resolves a face for <paramref name="familyName"/> at the requested axes, optionally restricted
        /// to faces that actually cover the request's codepoint (its <c>unicode-range</c> or, absent
        /// that, its cmap coverage). A codepoint-scoped request that finds no covering face returns null,
        /// so per-codepoint font matching can move on to the next family in the stack instead of
        /// substituting a face that cannot render the character. A codepoint-less request keeps the
        /// previous behavior exactly (no coverage filter, plus the "give the caller something" last
        /// resort), so ordinary box/metrics resolution is unchanged.
        /// <para>The width is a percentage of the normal width, and a face that declares a range of weights or widths (an
        /// <c>@font-face</c> descriptor range, or the axes of a variable font) covers every value inside it.</para>
        /// </summary>
        public virtual FontResolverInfo ResolveFace(string familyName, FaceRequest request)
        {
            if (InstalledFonts.Count == 0)
                throw new System.IO.FileNotFoundException("No Fonts installed on this device!");

            if (InstalledFonts.TryGetValue(familyName, out var family))
            {
                if (TryFindNearestFace(family, request, out var face))
                {
                    // The chosen face may be a compromise (nearest-weight/slant match, not exact) -
                    // decide whether the gap is large enough that faux-bold/italic synthesis should
                    // kick in, so e.g. "font-weight: bold" against a Regular-only family doesn't render
                    // with zero visual distinction. Threshold mirrors the common UA convention that
                    // weights >=600 read as "bold" and <600 don't; a request in the bold range that
                    // only found a lighter-than-600 face needs synthesis, but a request that found ANY
                    // face already at/above 600 (e.g. asked for 600, only 700 registered) does not. A face
                    // that covers a range of weights is as bold as the request, kept inside the range.
                    var mustSimulateBold = request.Weight >= 600 && face.Ranges.Weight.Clamp(request.Weight) < 600;
                    var mustSimulateItalic = request.IsItalic && !face.Italic && face.Ranges.Oblique is null;

                    return new FontResolverInfo(face.Description.FontNameInvariantCulture, mustSimulateBold, mustSimulateItalic)
                    {
                        DeclaredRanges = face.Declared
                    };
                }

                // Family is registered but has no face covering the request. For a codepoint-scoped
                // request that is a real "this family can't render this character" signal (fall through
                // to null below); for a codepoint-less request it should not happen (every family has at
                // least one face) and falls through to the same last resort as an unknown family.
            }

            // A codepoint-scoped miss must not substitute an arbitrary non-covering face - report it so
            // the caller tries the next family (and ultimately the box default).
            if (request.Codepoint is not null)
                return null;

            if (NullIfFontNotFound)
                return null;

            // The stand-in is the first installed family in the preferred order (a family that covers Latin, then proportional before
            // monospaced, by file and face index), at the face nearest the request; dictionary order would make it whatever family
            // happened to hash first.
            foreach (var name in _systemFamilyOrder.Value)
            {
                if (InstalledFonts.TryGetValue(name, out var standIn) && TryFindNearestFace(standIn, request, out var standInFace))
                    return new FontResolverInfo(standInFace.Description.FontNameInvariantCulture);
            }

            var description = InstalledFonts.First().Value.Faces[0].Description;
            return new FontResolverInfo(description.FontNameInvariantCulture);
        }

        /// <summary>
        /// Of faces that all match the slant of a request, the ones that are of the requested slant themselves: a face that is oblique over a
        /// range only serves upright text because the range includes 0, so an upright face beats it however the two were declared. The faces
        /// unchanged when none is of the requested slant.
        /// </summary>
        private static List<FontFaceEntry> PreferStrictSlant(List<FontFaceEntry> matching, bool isItalic)
        {
            var strict = matching.Where(f => f.Italic == isItalic).ToList();
            return strict.Count > 0 ? strict : matching;
        }

        /// <summary>Whether a face matches the slant of a request: an oblique face also serves upright text when its range includes 0.</summary>
        private static bool SlantMatches(FontFaceEntry face, bool isItalic) =>
            face.Ranges.Oblique is { } oblique ? isItalic || oblique.Contains(0) : face.Italic == isItalic;

        /// <summary>
        /// CSS Fonts Level 4 §5.2 face matching. When the request names a codepoint, only faces
        /// whose effective coverage (explicit <c>unicode-range</c>, else lazily-computed cmap coverage)
        /// includes it are candidates; among equally-good matches the last-declared wins (CSS cascade
        /// order for overlapping ranges). Otherwise every face is a candidate. Within the candidates it
        /// narrows by width first, then style (<see cref="NarrowByStyle"/>), then weight, each step
        /// keeping only the faces that cover the value it settled on. A face that declares a range covers
        /// every value in it, and a value outside it is measured from the nearest end of the range.
        /// Returns false when no candidate face qualifies.
        /// </summary>
        private bool TryFindNearestFace(FontFamilyModel family, FaceRequest request, out FontFaceEntry face)
        {
            face = null;

            List<FontFaceEntry> covering = request.Codepoint is Rune rune
                ? [.. family.Faces.Where(f => FaceCovers(f, rune))]
                : family.Faces;

            if (covering.Count == 0)
                return false;

            // A face is measured at the value of its range nearest to the request, which is the request itself when the range holds it.
            var availableWidths = covering.Select(f => f.Ranges.Width.Clamp(request.WidthPercent)).Distinct().ToList();
            var chosenWidth = PickNearestStretch(availableWidths, request.WidthPercent);
            var widthCandidates = covering.Where(f => f.Ranges.Width.Clamp(request.WidthPercent) == chosenWidth).ToList();

            var styleCandidates = NarrowByStyle(widthCandidates, request);

            var availableWeights = styleCandidates.Select(f => f.Ranges.Weight.Clamp(request.Weight)).Distinct().ToList();
            var chosenWeight = PickNearestWeight(availableWeights, request.Weight);

            face = styleCandidates.Last(f => f.Ranges.Weight.Clamp(request.Weight) == chosenWeight);
            return true;
        }

        /// <summary>
        /// The style step of CSS Fonts 4 §5.2 over the faces that survived the width step. A request for upright text takes the faces that
        /// are upright (<see cref="PreferStrictSlant"/>), and when there are none the oblique range nearest to upright. An explicit
        /// <c>oblique 0deg</c> request is upright's equivalent on the specification's scale and is matched the same way, ahead of every other
        /// step below. A request for <c>italic</c> takes the faces declared italic and, when there are none, the oblique range nearest to 11
        /// degrees; a request for <c>oblique &lt;angle&gt;</c> of 0 degrees or more is the other way round and tries, in order: the oblique
        /// ranges on the same side of upright as the angle (<see cref="LeaningOblique"/>), then the italic faces, then
        /// <see cref="NearestOblique"/>'s wider search (which also reaches ranges on the other side of upright). A negative angle keeps the
        /// simpler oblique-only search, since this engine has no notion of a "negative italic" face to fall back to. Where the family has no
        /// face of the kind that was asked for, the faces are returned as they were and the caller fakes the slant.
        /// </summary>
        private static List<FontFaceEntry> NarrowByStyle(List<FontFaceEntry> faces, FaceRequest request)
        {
            var oblique = faces.Where(f => f.Ranges.Oblique is not null).ToList();

            if (!request.IsItalic)
            {
                var upright = UprightCandidates(faces);
                if (upright.Count > 0)
                    return upright;

                return oblique.Count > 0 ? NearestOblique(oblique, 0) : faces;
            }

            if (request.ObliqueAngle == 0)
            {
                var upright = UprightCandidates(faces);
                if (upright.Count > 0)
                    return upright;
            }

            var italic = faces.Where(f => f.Italic && f.Ranges.Oblique is null).ToList();

            List<FontFaceEntry> preferred;
            if (oblique.Count == 0)
            {
                preferred = italic;
            }
            else if (request.ObliqueAngle is { } angle)
            {
                if (angle >= 0)
                {
                    var leaning = LeaningOblique(oblique, angle);
                    preferred = leaning.Count > 0 ? leaning
                        : italic.Count > 0 ? italic
                        : CrossZeroOblique(oblique, angle);
                }
                else
                {
                    preferred = NearestOblique(oblique, angle);
                }
            }
            else
            {
                preferred = italic.Count > 0 ? italic : NearestOblique(oblique, ItalicAsObliqueAngle);
            }

            return preferred.Count > 0 ? preferred : faces;
        }

        /// <summary>
        /// Of faces that all match the slant of an upright request (<see cref="SlantMatches"/>), the ones that are genuinely upright
        /// themselves (<see cref="PreferStrictSlant"/>) - shared by the plain-upright style step and the equivalent check an explicit
        /// <c>oblique 0deg</c> request makes before trying anything else.
        /// </summary>
        private static List<FontFaceEntry> UprightCandidates(List<FontFaceEntry> faces) =>
            PreferStrictSlant([.. faces.Where(f => SlantMatches(f, false))], false);

        /// <summary>
        /// Of faces that all declare an oblique range, the ones that hold <paramref name="angle"/> or, when none does, the ones at the end of
        /// a range that the specification's search order reaches first, without ever crossing over to the other side of upright: for an
        /// angle of 11 degrees or more the angles above it in ascending order and then the ones below it (but still above 0) in descending
        /// order, for a smaller one the other way round. Empty when every declared range is on the other side of upright, which is the cue
        /// <see cref="NarrowByStyle"/> uses to try italic faces before <see cref="CrossZeroOblique"/> crosses over.
        /// </summary>
        private static List<FontFaceEntry> LeaningOblique(List<FontFaceEntry> faces, double angle)
        {
            var containing = faces.Where(f => f.Ranges.Oblique.Value.Contains(angle)).ToList();
            if (containing.Count > 0)
                return containing;

            // With no range holding the angle a face is measured at the end of its range nearest to it. A negative angle is turned into
            // its positive twin by flipping every value.
            var mirror = angle < 0 ? -1.0 : 1.0;
            var target = Math.Abs(angle);
            double Measure(FontFaceEntry f) => mirror * f.Ranges.Oblique.Value.Clamp(angle);

            var values = faces.Select(Measure).Distinct().ToList();
            var above = values.Where(v => v > target).Order();
            var below = values.Where(v => v > 0 && v < target).OrderDescending();
            var leaning = (target >= ItalicAsObliqueAngle ? above.Concat(below) : below.Concat(above)).ToList();
            if (leaning.Count == 0)
                return [];

            var chosen = leaning[0];
            return [.. faces.Where(f => Measure(f) == chosen)];
        }

        /// <summary>
        /// Of faces that all declare an oblique range and none of which lean the same way as <paramref name="angle"/> (<see
        /// cref="LeaningOblique"/> found nothing), the ones at or below 0 nearest to it, descending. A lean to the left (a negative angle)
        /// is the mirror image.
        /// </summary>
        private static List<FontFaceEntry> CrossZeroOblique(List<FontFaceEntry> faces, double angle)
        {
            var mirror = angle < 0 ? -1.0 : 1.0;
            double Measure(FontFaceEntry f) => mirror * f.Ranges.Oblique.Value.Clamp(angle);
            var chosen = faces.Select(Measure).Where(v => v <= 0).OrderDescending().First();

            return [.. faces.Where(f => Measure(f) == chosen)];
        }

        /// <summary>
        /// <see cref="LeaningOblique"/>, and when that finds nothing (every declared range is on the other side of upright from
        /// <paramref name="angle"/>) <see cref="CrossZeroOblique"/>. A lean to the left (a negative angle) is the mirror image.
        /// </summary>
        private static List<FontFaceEntry> NearestOblique(List<FontFaceEntry> faces, double angle)
        {
            var leaning = LeaningOblique(faces, angle);
            return leaning.Count > 0 ? leaning : CrossZeroOblique(faces, angle);
        }

        /// <summary>
        /// Whether <paramref name="entry"/> is used for <paramref name="rune"/>: inside its declared
        /// <c>unicode-range</c> if it has one, else inside what its font's cmap actually covers (computed
        /// lazily and cached per face, so only faces of an actually-requested family are ever scanned).
        /// </summary>
        private bool FaceCovers(FontFaceEntry entry, Rune rune) => CMapCoverage.Contains(EffectiveCoverage(entry), rune);

        /// <summary>
        /// A face's effective coverage for matching purposes: its explicit <c>unicode-range</c> when it
        /// has one, else whatever its font's <c>cmap</c> actually covers - the same definition
        /// <see cref="FaceCovers"/> uses for a single codepoint, exposed separately so
        /// <see cref="PickScriptAwareWinner"/> can score a whole face's coverage rather than test one rune.
        /// </summary>
        private IReadOnlyList<RuneInterval> EffectiveCoverage(FontFaceEntry entry) =>
            entry.ExplicitRanges ?? GetOrComputeCoverage(entry.Description.FontNameInvariantCulture);

        /// <summary>
        /// Whether <paramref name="entry"/> is a face to prefer for <paramref name="rune"/> drawn in
        /// <paramref name="presentation"/> - see <see cref="EmojiProperties.FaceMatches"/>. Reads the face's
        /// tables through the same shared font-source cache <see cref="GetOrComputeCoverage"/> uses.
        /// </summary>
        private bool FacePresentationMatches(FontFaceEntry entry, Rune rune, EmojiPresentation presentation)
        {
            if (presentation == EmojiPresentation.NoPreference)
                return true;

            var faceName = entry.Description.FontNameInvariantCulture;
            try
            {
                var fontFace = GetFontSource(faceName).Fontface;
                return fontFace is null || EmojiProperties.FaceMatches(fontFace, rune.Value, presentation);
            }
            catch
            {
                // A face this reader cannot parse could not be drawn in either presentation.
                return false;
            }
        }

        private IReadOnlyList<RuneInterval> GetOrComputeCoverage(string faceName)
        {
            if (_coverageCache.TryGetValue(faceName, out var cached))
                return cached;

            IReadOnlyList<RuneInterval> coverage;
            try
            {
                if (!_CustomFonts.ContainsKey(faceName) && _includeSystemFonts && _systemFontPaths.TryGetValue(faceName, out var systemFont))
                {
                    // Scanning every installed face for coverage must not load (and so keep) every font: read the cmap alone.
                    coverage = _systemCoverageCache.GetOrAdd(systemFont, static face => ReadSystemCoverage(face.Path, face.FaceIndex));
                }
                else
                {
                    var fontSource = GetFontSource(faceName);
                    coverage = CMapCoverage.Extract(fontSource.Fontface?.cmap);
                }
            }
            catch
            {
                coverage = [];
            }

            _coverageCache[faceName] = coverage;
            return coverage;
        }

        /// <summary>
        /// What one face of an installed font file covers, read from its <c>cmap</c> table alone - the rest of
        /// the file is never read into memory. A file that cannot be read covers nothing.
        /// </summary>
        internal static IReadOnlyList<RuneInterval> ReadSystemCoverage(string path, int faceIndex)
        {
            try
            {
                using var stream = SystemFontStorage.OpenForCoverage(path);
                var directory = SfntCollection.FaceOffset(stream, faceIndex);

                stream.Seek(directory + 4, SeekOrigin.Begin);
                Span<byte> count = stackalloc byte[2];
                stream.ReadExactly(count);
                int numTables = BinaryPrimitives.ReadUInt16BigEndian(count);

                stream.Seek(directory + 12, SeekOrigin.Begin);
                Span<byte> record = stackalloc byte[16];
                for (var i = 0; i < numTables; i++)
                {
                    stream.ReadExactly(record);
                    if (BinaryPrimitives.ReadUInt32BigEndian(record) != CMapTableTag)
                        continue;

                    var offset = BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
                    var length = BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
                    if ((long)offset + length > stream.Length)
                        return [];

                    var table = new byte[length];
                    stream.Seek(offset, SeekOrigin.Begin);
                    stream.ReadExactly(table);
                    return CMapCoverage.ExtractFromTable(table);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentOutOfRangeException or UnauthorizedAccessException)
            {
            }

            return [];
        }

        /// <summary>
        /// Whether the system family <paramref name="family"/> covers Latin: the <c>cmap</c> of its first face has every ASCII letter,
        /// read alone and shared through <see cref="_systemCoverageCache"/>.
        /// </summary>
        private static bool SystemFamilyCoversLatin(string family) =>
            _systemFamilies.TryGetValue(family, out var model)
            && model.Faces.Count > 0
            && _systemFontPaths.TryGetValue(model.Faces[0].Description.FontNameInvariantCulture, out var face)
            && CoverageCoversLatin(() => _systemCoverageCache.GetOrAdd(face, static f => ReadSystemCoverage(f.Path, f.FaceIndex)));

        /// <summary>
        /// Whether the coverage <paramref name="read"/> returns has every basic Latin letter, and false when reading it throws, as a face
        /// whose coverage cannot be read covers nothing. The family order that asks is built once and kept, so an exception here would
        /// fail every later request for it.
        /// </summary>
        internal static bool CoverageCoversLatin(Func<IReadOnlyList<RuneInterval>> read)
        {
            try
            {
                return CoversBasicLatinLetters(read());
            }
            catch
            {
                return false;
            }
        }

        private const uint CMapTableTag = 0x636D6170; // 'cmap'

        /// <summary>Coverage of installed font files, shared like <see cref="_systemFontBytesCache"/> since the files never change.</summary>
        private static readonly ConcurrentDictionary<(string Path, int FaceIndex), IReadOnlyList<RuneInterval>> _systemCoverageCache = new();

        /// <summary>
        /// The last-resort system-fallback step of CSS Fonts 4 §5's font matching algorithm: when no
        /// family declared in a box's own <c>font-family</c> stack covers a codepoint,
        /// <c>FontFamilyResolver</c> calls here to search every OTHER family this
        /// resolver knows about (system-discovered fonts plus anything added via
        /// <see cref="AddFont(Stream, string)"/>) for one that does. Returns the winning family's
        /// <see cref="InstalledFonts"/> key, or null when nothing registered covers this codepoint either
        /// (the caller then keeps today's <c>.notdef</c>/tofu-box behavior). Cached per codepoint - see
        /// <see cref="_systemFallbackCache"/> - since a document missing coverage for one character often
        /// repeats it many times.
        /// </summary>
        /// <param name="codepoint">the character no declared family covers</param>
        /// <param name="presentation">
        /// the emoji/text presentation the caller wants (CSS <c>font-variant-emoji</c>): with a request, only
        /// faces that <see cref="EmojiProperties.FaceMatches">match it</see> count, so the answer can be
        /// null even though a face covers the codepoint - the caller then retries without a preference.
        /// </param>
        internal string? FindFamilyCoveringCodepoint(Rune codepoint, EmojiPresentation presentation = EmojiPresentation.NoPreference)
        {
            if (_systemFallbackCache.TryGetValue((codepoint.Value, presentation), out var cached))
                return cached;

            bool Usable(FontFaceEntry face) => FaceCovers(face, codepoint) && FacePresentationMatches(face, codepoint, presentation);

            var candidates = new List<string>();
            foreach (var (key, family) in InstalledFonts)
            {
                if (family.Faces.Any(Usable))
                    candidates.Add(key);
            }

            string? winner;
            if (candidates.Count == 0)
            {
                winner = null;
            }
            else if (candidates.Count == 1)
            {
                winner = candidates[0];
            }
            else
            {
                // Apple names the fonts it keeps for its own interface with a leading dot (".Apple Color Emoji UI",
                // ".SF NS", ".PingFang SC"): they are not meant to be picked from a list of families, and some are
                // not even complete fonts (the emoji UI face has no ascent). A public family that covers the character
                // always beats them; they stand in only when nothing else covers it.
                PreferPublicFamilies(candidates);

                candidates.Sort(StringComparer.Ordinal);
                winner = candidates.Count == 1 ? candidates[0] : PickScriptAwareWinner(candidates, codepoint, Usable);
            }

            _systemFallbackCache[(codepoint.Value, presentation)] = winner;
            return winner;
        }

        /// <summary>
        /// Drops the families whose names start with a dot (the ones Apple keeps for its own interface) from
        /// <paramref name="candidates"/> when at least one family does not; leaves the list alone otherwise.
        /// </summary>
        internal static void PreferPublicFamilies(List<string> candidates)
        {
            if (candidates.Exists(static key => key[0] != '.') && candidates.Exists(static key => key[0] == '.'))
                candidates.RemoveAll(static key => key[0] == '.');
        }

        /// <summary>
        /// Among several families that all cover <paramref name="codepoint"/>, prefers the one whose own
        /// coverage most overlaps the codepoint's Unicode <c>Script</c> property (UAX #24) - a font whose
        /// coverage is mostly "the Arabic block" is a better fallback for an Arabic character than one
        /// that merely happens to include a single incidental glyph inside it. <paramref name="candidates"/>
        /// must already be sorted (ordinally) - that order is both the tie-break and the result for a
        /// codepoint with no real script of its own (punctuation, digits, unassigned codepoints), since
        /// there is nothing meaningful to score against.
        /// </summary>
        private string PickScriptAwareWinner(List<string> candidates, Rune codepoint, Func<FontFaceEntry, bool> usable)
        {
            var script = ScriptTable.Of(codepoint);
            if (script is ScriptTable.Common or ScriptTable.Inherited or ScriptTable.Unknown)
                return candidates[0];

            // Non-empty by construction: Of only ever returns a script name that came from a real Run in
            // the same table RangesForScript reads, so that name always has at least that one range.
            var scriptRanges = ScriptTable.RangesForScript(script);

            var best = candidates[0];
            var bestOverlap = -1L;

            foreach (var key in candidates)
            {
                var family = InstalledFonts[key];
                var coveringFace = family.Faces.First(usable);
                var overlap = OverlapLength(EffectiveCoverage(coveringFace), scriptRanges);

                if (overlap > bestOverlap)
                {
                    bestOverlap = overlap;
                    best = key;
                }
            }

            return best;
        }

        /// <summary>
        /// Counts codepoints common to two <see cref="RuneInterval"/> lists via a linear two-pointer sweep
        /// over each sorted ascending by start. <see cref="ScriptTable.RangesForScript"/>'s own
        /// script-partitioned runs already are, but <c>ExplicitRanges</c> is not guaranteed to be - it can
        /// be a caller-supplied list from the public <see cref="AddFont(Stream, string, int?, bool?, int?, IReadOnlyList{RuneInterval}?)"/>
        /// API, or <c>UnicodeRangeParser.Parse</c> output, which preserves the
        /// <c>unicode-range</c> descriptor's own declaration order (e.g. <c>U+61-7A, U+41-5A</c> stays in
        /// that order, not ascending) - so both inputs are sorted defensively here rather than trusted.
        /// </summary>
        private static long OverlapLength(IReadOnlyList<RuneInterval> a, IReadOnlyList<RuneInterval> b)
        {
            // The common case, a list already in order, is walked where it is; only one that is not is sorted (stably) into a copy.
            var sortedA = InStartOrder(a);
            var sortedB = InStartOrder(b);

            long total = 0;
            var i = 0;
            var j = 0;

            while (i < sortedA.Count && j < sortedB.Count)
            {
                var start = Math.Max(sortedA[i].Start.Value, sortedB[j].Start.Value);
                var end = Math.Min(sortedA[i].End.Value, sortedB[j].End.Value);

                if (start <= end)
                    total += end - start + 1;

                if (sortedA[i].End.Value < sortedB[j].End.Value)
                    i++;
                else
                    j++;
            }

            return total;
        }

        // The intervals by ascending start: the list itself when it already is, else a sorted copy.
        private static IReadOnlyList<RuneInterval> InStartOrder(IReadOnlyList<RuneInterval> intervals)
        {
            for (var k = 1; k < intervals.Count; k++)
                if (intervals[k].Start.Value < intervals[k - 1].Start.Value)
                    return intervals.OrderBy(r => r.Start.Value).ToList();

            return intervals;
        }

        /// <summary>
        /// CSS Fonts Level 4 §5.2's nearest-width search order: a target at or narrower than normal (100%)
        /// searches narrower first, then wider; a target wider than normal searches wider
        /// first, then narrower. <paramref name="availableWidths"/> must be non-empty.
        /// </summary>
        private static double PickNearestStretch(List<double> availableWidths, double target)
        {
            if (availableWidths.Contains(target))
                return target;

            IEnumerable<double> Search()
            {
                if (target <= WidthClasses.Normal)
                {
                    return availableWidths.Where(s => s < target).OrderDescending()
                        .Concat(availableWidths.Where(s => s > target).Order());
                }

                return availableWidths.Where(s => s > target).Order()
                    .Concat(availableWidths.Where(s => s < target).OrderDescending());
            }

            return Search().First();
        }

        /// <summary>
        /// CSS Fonts Level 4 §5.2's nearest-weight search order (the standard browser algorithm, not a
        /// novel design here): a target in [400,500] searches upward to 500 first, then below the
        /// target, then above 500; a target below 400 searches downward first, then upward; a target
        /// above 500 searches upward first, then downward. <paramref name="availableWeights"/> must be
        /// non-empty. A weight equal to the target is the answer when there is one (with ranges, a face
        /// can hold the target while another aspect of it did not match exactly).
        /// </summary>
        private static double PickNearestWeight(List<double> availableWeights, double target)
        {
            if (availableWeights.Contains(target))
                return target;

            IEnumerable<double> Search()
            {
                if (target is >= 400 and <= 500)
                {
                    return availableWeights.Where(w => w >= target && w <= 500).Order()
                        .Concat(availableWeights.Where(w => w < target).OrderDescending())
                        .Concat(availableWeights.Where(w => w > 500).Order());
                }

                if (target < 400)
                {
                    return availableWeights.Where(w => w < target).OrderDescending()
                        .Concat(availableWeights.Where(w => w > target).Order());
                }

                return availableWeights.Where(w => w > target).Order()
                    .Concat(availableWeights.Where(w => w < target).OrderDescending());
            }

            return Search().First();
        }
    }
}
