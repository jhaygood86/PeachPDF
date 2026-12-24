using PeachDrawing.Text.Internal.Fonts;
using PeachDrawing.Text.Unicode;
using System;
using System.Threading;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PeachDrawing.Text
{
    /// <summary>
    /// The fonts a piece of text can be set in: the fonts installed on the machine, plus the ones added to this set.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A set starts out able to see the installed fonts. A font added under the name of an installed family joins that
    /// family for this set only: it takes the place of the face with the same weight, slant, width and code point
    /// ranges, and the family's other faces stay. Two sets never share the fonts added to them, so two callers can
    /// register different data under the same family name without one seeing the other's.
    /// </para>
    /// <para>
    /// A set is not safe for concurrent use: matching and searching fill caches that are private to it, so give each
    /// thread its own set or serialize the calls. What the machine has installed is scanned once per process and is safe
    /// to share.
    /// </para>
    /// <para>
    /// Add the fonts before the set is used to match. An answer the set has already given, a match or the family found
    /// for a character, is remembered and does not change when a font is added afterwards. That keeps the measuring and
    /// the drawing of one piece of text from disagreeing about which face it is set in; a set made after the fonts are
    /// added sees them all.
    /// </para>
    /// </remarks>
    public sealed class FontSet
    {
        private static readonly Lazy<IReadOnlyList<string>> InstalledNames = new(() =>
            [.. FontResolver.SystemFamilyDisplayNames.Where(name => !string.IsNullOrEmpty(name))]);

        // One lock for the set: the resolver and its caches are plain dictionaries that a lookup also writes to, so a set shared by several render
        // contexts - on different threads, when a host adds its fonts from a worker - has to be entered one thread at a time.
        private readonly Lock _gate = new();
        private readonly Dictionary<string, string> _added = [with(StringComparer.Ordinal)];
        private readonly List<string> _addedFamilies = [];
        private int _version;

        /// <summary>Creates a set that sees the installed fonts and nothing else yet.</summary>
        public FontSet()
            : this(includeInstalledFonts: true)
        {
        }

        /// <summary>Creates a set, optionally one that does not see the fonts installed on the machine, so that what it draws with is only what is added to it.</summary>
        /// <param name="includeInstalledFonts"><see langword="true"/> for the fonts of the operating system as well as the added ones; <see langword="false"/> for the added ones alone, which draws the same on every machine.</param>
        public FontSet(bool includeInstalledFonts)
        {
            IncludesInstalledFonts = includeInstalledFonts;
            Resolver = new FontResolver(includeInstalledFonts);
        }

        /// <summary>Whether the set sees the fonts installed on the machine (<see langword="false"/> for one made with <c>includeInstalledFonts: false</c>).</summary>
        public bool IncludesInstalledFonts { get; }

        /// <summary>The lock every use of <see cref="Resolver"/> is made under.</summary>
        internal Lock Gate => _gate;

        /// <summary>
        /// A number that changes whenever a font is added to the set. A render context that shares the set with others reads it to learn that a family has
        /// appeared since it last looked.
        /// </summary>
        public int Version => System.Threading.Volatile.Read(ref _version);

        /// <summary>
        /// The families that fonts have been added to, not the installed ones, in the order they first appeared. A snapshot: families added later are not
        /// in it, and <see cref="Version"/> says when to take another.
        /// </summary>
        public IReadOnlyList<string> AddedFamilyNames
        {
            get
            {
                lock (_gate)
                {
                    return [.. _addedFamilies];
                }
            }
        }

        /// <summary>The engine's resolver behind this set.</summary>
        internal FontResolver Resolver { get; }

        /// <summary>
        /// The names of the font families installed on this machine, one for each family the operating system's fonts
        /// declare. The list is empty where fonts cannot be discovered, such as a browser or iOS.
        /// </summary>
        public static IReadOnlyList<string> InstalledFamilyNames => InstalledNames.Value;

        /// <summary>
        /// Adds a font to the set.
        /// </summary>
        /// <remarks>
        /// TrueType, OpenType (<c>glyf</c> and CFF), WOFF and WOFF2 data are recognised by their content, whatever
        /// the caller believes the format is. Of a TrueType or OpenType collection one face is added: the face whose family
        /// or full name is the family named in <paramref name="options"/>, ignoring case, or the first face when no face has
        /// that name or no family is named.
        /// </remarks>
        /// <param name="data">The bytes of the font file.</param>
        /// <param name="options">What to say about the font in place of what it says about itself, or <see langword="null"/> for nothing.</param>
        /// <returns>
        /// The family the font was added to: the one named in <paramref name="options"/>, or otherwise the family the font
        /// declares. It is spelled as the set spells that family, which is the spelling it was first registered under
        /// when the set already had one of that name.
        /// </returns>
        /// <exception cref="TypefaceFormatException">The data is not a font this library can read.</exception>
        public TypefaceFamily AddData(ReadOnlyMemory<byte> data, AddOptions? options = null) => AddOwned(data.ToArray(), options);

        /// <summary>Adds the font in <paramref name="input"/>, which the set keeps: nothing else may write to it.</summary>
        private TypefaceFamily AddOwned(byte[] input, AddOptions? options)
        {
            try
            {
                // The same font added again - as every document that declares the same @font-face does - is already parsed and registered: this
                // answers with its family and does not read it a second time.
                var identity = IdentityOf(input, options);
                lock (_gate)
                {
                    if (_added.TryGetValue(identity, out var known) && Resolver.TryGetFamilyName(known, out var knownName))
                        return new TypefaceFamily(this, knownName);
                }

                byte[] fontBytes = FontFormatConverter.ToOpenType(input);

                using var stream = new MemoryStream(fontBytes);
                var familyName = options?.FamilyName ?? TtfFontDescription.LoadDescription(stream).FontFamilyInvariantCulture;

                lock (_gate)
                {
                    Resolver.AddFont(fontBytes, familyName, DeclaredFaceOf(options), options?.UnicodeRanges);

                    Resolver.TryGetFamilyName(familyName, out var registered);
                    _added[identity] = registered;
                    if (!_addedFamilies.Contains(registered, StringComparer.OrdinalIgnoreCase))
                        _addedFamilies.Add(registered);

                    System.Threading.Interlocked.Increment(ref _version);
                    return new TypefaceFamily(this, registered);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new TypefaceFormatException("The data is not a font this library can read.", ex);
            }
        }

        /// <summary>Adds a font that is read from a stream, which is read to its end and left open.</summary>
        /// <param name="stream">A stream positioned at the start of the font file.</param>
        /// <param name="options">What to say about the font in place of what it says about itself, or <see langword="null"/> for nothing.</param>
        /// <returns>The family the font was added to.</returns>
        /// <exception cref="TypefaceFormatException">The data is not a font this library can read.</exception>
        public TypefaceFamily AddStream(Stream stream, AddOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(stream);

            return AddOwned(FontResolver.ReadToEnd(stream), options);
        }

        /// <summary>Adds a font that is read from a file.</summary>
        /// <param name="path">The path of the font file.</param>
        /// <param name="options">What to say about the font in place of what it says about itself, or <see langword="null"/> for nothing.</param>
        /// <returns>The family the font was added to.</returns>
        /// <exception cref="TypefaceFormatException">The file is not a font this library can read.</exception>
        public TypefaceFamily AddFile(string path, AddOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(path);
            return AddOwned(File.ReadAllBytes(path), options);
        }

        /// <summary>Looks a family up by name, ignoring case.</summary>
        /// <param name="name">The family name.</param>
        /// <param name="family">The family, when the set has one of that name.</param>
        /// <returns><see langword="false"/> when the set has no family of that name.</returns>
        public bool TryFindFamily(string name, out TypefaceFamily family)
        {
            ArgumentNullException.ThrowIfNull(name);

            lock (_gate)
            {
                if (Resolver.TryGetFamilyName(name, out var registered))
                {
                    family = new TypefaceFamily(this, registered);
                    return true;
                }
            }

            family = null!;
            return false;
        }

        /// <summary>
        /// Finds a family that can draw a character, for when none of the families a caller asked for can: the
        /// last-resort search of CSS Fonts 4 section 5.
        /// </summary>
        /// <remarks>
        /// Every family of the set is considered, the installed ones included. Where several qualify, the one whose
        /// coverage mostly lies in the character's own script wins, so a font made for Arabic is preferred to one that
        /// happens to include a single Arabic glyph. The answer is remembered per character and presentation.
        /// </remarks>
        /// <param name="rune">The character to draw.</param>
        /// <param name="presentation">
        /// The presentation wanted, for a character that has a text and an emoji form. With a preference, only faces
        /// that support that form qualify, so the answer can be <see langword="false"/> although some face covers the
        /// character; a caller then asks again with <see cref="EmojiPresentation.NoPreference"/>.
        /// </param>
        /// <param name="family">The family that covers the character.</param>
        /// <returns><see langword="false"/> when no family covers the character.</returns>
        public bool TryFindCoveringFamily(Rune rune, EmojiPresentation presentation, out TypefaceFamily family)
        {
            lock (_gate)
            {
                var key = Resolver.FindFamilyCoveringCodepoint(rune, presentation);
                if (key is null || !Resolver.TryGetFamilyName(key, out var name))
                {
                    family = null!;
                    return false;
                }

                family = new TypefaceFamily(this, name);
                return true;
            }
        }

        /// <summary>
        /// Whether any face of a family declares the code points it is used for (a <c>unicode-range</c>), which means
        /// text set in the family has to be resolved character by character rather than as a whole.
        /// </summary>
        /// <param name="familyName">The family name.</param>
        public bool HasExplicitRanges(string familyName)
        {
            ArgumentNullException.ThrowIfNull(familyName);
            lock (_gate)
            {
                return Resolver.HasExplicitRanges(familyName);
            }
        }

        /// <summary>
        /// Finds the best face of a family for a query, with a last resort for a family the set does not have.
        /// </summary>
        /// <remarks>
        /// This never fails for a set that holds a font: a family name the set does not know is answered with a face
        /// of the set's first family, which is what a renderer needs when even its default font is missing. To learn
        /// that a family is missing, or to require a character to be covered, use <see cref="TryFindFamily"/> and
        /// <see cref="TypefaceFamily.TryMatch"/>.
        /// </remarks>
        /// <param name="familyName">The family name.</param>
        /// <param name="query">What is wanted; its <see cref="TypefaceQuery.MustCover"/> has to be <see langword="null"/>.</param>
        /// <exception cref="ArgumentException">
        /// The query names a character to cover, or its weight, width percentage or oblique angle is not a finite number.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// The set holds no font at all, installed or added, or the face that matched is not a font this library can parse: a
        /// font is read in full when it is first matched and not when it is added.
        /// </exception>
        public TypefaceMatch MatchOrFallback(string familyName, in TypefaceQuery query)
        {
            ArgumentNullException.ThrowIfNull(familyName);
            ValidateQuery(query);

            if (query.MustCover is not null)
            {
                throw new ArgumentException("A query with a character to cover has no last resort; use TypefaceFamily.TryMatch.", nameof(query));
            }

            lock (_gate)
            {
                if (!Resolver.HasFamilies)
                {
                    throw new InvalidOperationException("No fonts are installed on this device, and none has been added to the font set.");
                }

                return MatchCore(familyName, query);
            }
        }

        /// <summary>
        /// Reads the data of an installed or added font by the font's own name.
        /// </summary>
        /// <remarks>
        /// This is how a CSS <c>src: local(...)</c> reference is served: the name is the one the font file gives itself,
        /// the full name of a face rather than the name of its family.
        /// </remarks>
        /// <param name="fontName">The name of the font.</param>
        /// <param name="data">
        /// The bytes of the font, as a standalone font file. They are the set's own, shared with every reader of that
        /// font, and are handed out read-only.
        /// </param>
        /// <returns><see langword="false"/> when the set has no font of that name.</returns>
        public bool TryGetFontData(string fontName, out ReadOnlyMemory<byte> data)
        {
            ArgumentNullException.ThrowIfNull(fontName);

            lock (_gate)
            {
                if (Resolver.HasFont(fontName))
                {
                    data = Resolver.GetFont(fontName);
                    return true;
                }
            }

            data = ReadOnlyMemory<byte>.Empty;
            return false;
        }

        /// <summary>
        /// Names a family for a generic family on this platform, as Chromium does.
        /// </summary>
        /// <remarks>
        /// Windows, macOS and Android each have a fixed answer, and Linux asks fontconfig. The exception is
        /// <see cref="GenericFamily.Math"/>, which is the first family of a platform's list of math fonts that is
        /// available. An answer is only returned when it is available, so a caller can move on to its own default.
        /// </remarks>
        /// <param name="generic">The generic family.</param>
        /// <param name="isAvailable">
        /// Whether a family name is one the caller can use, or <see langword="null"/> to mean that the set has a family of
        /// that name. A caller that keeps its own list of usable names, aliases included, passes it here.
        /// </param>
        /// <returns>The family name, or <see langword="null"/> when the platform's answer is not available.</returns>
        public string? ResolveGeneric(GenericFamily generic, Func<string, bool>? isAvailable = null)
        {
            isAvailable ??= name =>
            {
                lock (_gate)
                {
                    return Resolver.TryGetFamilyName(name, out _);
                }
            };

            var isAndroid = OperatingSystem.IsAndroid();
            // Android is Linux-kernel-based and may also report as Linux; it has its own table and no fontconfig.
            var isLinux = OperatingSystem.IsLinux() && !isAndroid;
            var isMac = OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst();
            var isApple = isMac || OperatingSystem.IsIOS() || OperatingSystem.IsTvOS();

            // The interface typefaces of an Apple platform are asked of the system itself (CoreText), which is the only
            // one that knows what San Francisco is called on the OS version it runs.
            string? operatingSystemAnswer = null;
            if (isApple && GenericFamilyTable.AppleUiDesignOf(generic) is { } design)
            {
                operatingSystemAnswer = FontResolver.AppleUiFamilyName(design);
            }
            else if (isLinux && generic != GenericFamily.Math)
            {
                // fontconfig knows no ui-* names; it is asked for the generic they stand for.
                operatingSystemAnswer = LinuxSystemFontResolver.ResolveGenericFamily(GenericFamilyTable.CssName(GenericFamilyTable.Equivalent(generic)));
            }

            return GenericFamilyTable.Resolve(generic, operatingSystemAnswer, OperatingSystem.IsWindows(), isMac, isAndroid, isAvailable, isIOS: isApple && !isMac);
        }

        /// <summary>
        /// Makes the fallback a paragraph asks for when the typeface of a run has no glyph for a character: the face, in the family of this set
        /// that covers the character, that best matches <paramref name="query"/>.
        /// </summary>
        /// <remarks>
        /// The family is chosen the way <see cref="TryFindCoveringFamily"/> does (among the added and the installed families, the one whose
        /// coverage best fits the character's script), and the answer for a character does not change once it has been given. A caller that
        /// wants a particular face for a script writes its own function instead.
        /// </remarks>
        /// <param name="query">What the fallback face should be like: its weight, width and slant (a variable face is set to them), usually the run's own.</param>
        /// <returns>A function from a character to a typeface, <see langword="null"/> where no family covers it.</returns>
        public Func<Rune, Typeface?> CreateFallback(in TypefaceQuery query)
        {
            var wanted = query;
            return rune =>
            {
                if (TryFindCoveringFamily(rune, EmojiPresentation.NoPreference, out var family)
                    && family.TryMatch(wanted with { MustCover = rune }, out var match))
                {
                    return match.Typeface;
                }

                return null;
            };
        }

        /// <summary>What makes two additions the same: the font's bytes and everything the caller said about it.</summary>
        private static string IdentityOf(byte[] bytes, AddOptions? options)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
            if (options is not null)
            {
                sb.Append('|').Append(options.FamilyName).Append('|').Append(options.Weight).Append('|').Append(options.IsItalic).Append('|').Append(options.Width)
                  .Append('|').Append(options.WeightRange).Append('|').Append(options.WidthRange).Append('|').Append(options.ObliqueRange);
                if (options.UnicodeRanges is { } ranges)
                {
                    foreach (var range in ranges)
                        sb.Append('|').Append(range);
                }
            }

            return sb.ToString();
        }

        /// <summary>What an <see cref="AddOptions"/> declares about a face; a range takes the place of the single value it extends.</summary>
        private static FontResolver.DeclaredFace DeclaredFaceOf(AddOptions? options)
        {
            if (options is null)
                return default;

            return new FontResolver.DeclaredFace(
                options.WeightRange ?? (options.Weight is { } weight ? new AxisRange(weight) : null),
                options.IsItalic,
                options.WidthRange ?? (options.Width is { } width ? new AxisRange(WidthClasses.ToPercent(width)) : null),
                options.ObliqueRange);
        }

        /// <summary>Refuses the numbers of a query that no face can be matched against: a weight, width or angle that is NaN or infinite.</summary>
        internal static void ValidateQuery(in TypefaceQuery query)
        {
            if (!double.IsFinite(query.Weight))
                throw new ArgumentException("The weight of a query has to be a finite number.", nameof(query));

            if (query.WidthPercent is { } width && !double.IsFinite(width))
                throw new ArgumentException("The width percentage of a query has to be a finite number.", nameof(query));

            if (query.ObliqueAngle is { } angle && !double.IsFinite(angle))
                throw new ArgumentException("The oblique angle of a query has to be a finite number.", nameof(query));
        }

        internal TypefaceMatch MatchCore(string familyName, in TypefaceQuery query)
        {
            var options = query.WidthPercent is { } percent
                ? FontResolvingOptions.ForWidthPercent(query.IsItalic ? FaceStyle.Italic : FaceStyle.Regular, query.Weight, percent)
                : new FontResolvingOptions(query.IsItalic ? FaceStyle.Italic : FaceStyle.Regular, query.Weight, query.Width);
            options.Codepoint = query.MustCover;
            options.ObliqueAngle = query.ObliqueAngle;

            LoadedTypeface face;
            lock (_gate)
            {
                face = LoadedTypeface.GetOrCreateFrom(familyName, options, Resolver);
            }

            var typeface = face.Public;
            var synthesis = face.StyleSimulations;
            if (typeface.IsVariable)
            {
                (typeface, synthesis) = VariableMatching.Apply(typeface, synthesis, query, face.DeclaredRanges);
            }

            return new TypefaceMatch(typeface, synthesis);
        }
    }
}
