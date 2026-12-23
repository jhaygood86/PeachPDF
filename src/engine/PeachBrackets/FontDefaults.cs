using System;
using System.Collections.Generic;
using System.Linq;
using PeachDrawing.Text;
using PeachBrackets.Html.Utils;

namespace PeachBrackets
{
    /// <summary>
    /// The font defaults the HTML engine falls back to, and the helpers a host's <c>RenderContext</c> needs to honour CSS font
    /// features: the platform's default family, the CSS generic family keywords and <c>font-variation-settings</c>.
    /// </summary>
    public static class FontDefaults
    {
        /// <summary>
        /// The family used when a document names none, or none that is installed or registered. It starts as the best of the machine's installed families, and
        /// is process-wide: a host that draws with a font set that does not see the installed fonts (<c>new FontSet(includeInstalledFonts: false)</c>) sets it to
        /// one of the families it added, before it loads a document.
        /// </summary>
        /// <exception cref="ArgumentException">The value is null or white space.</exception>
        public static string DefaultFamily
        {
            get => DefaultFontResolver.DefaultFont;
            set
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
                DefaultFontResolver.DefaultFont = value;
            }
        }

        /// <summary>The size, in points, of the root font when a document does not set one (the CSS <c>medium</c> size).</summary>
        public static double DefaultSizePoints => DefaultFontResolver.FontSize;

        /// <summary>
        /// The CSS generic font family keywords (<c>serif</c>, <c>sans-serif</c>, <c>monospace</c>, <c>cursive</c>,
        /// <c>fantasy</c>, <c>math</c>, and the <c>ui-serif</c>, <c>ui-sans-serif</c>, <c>ui-monospace</c> and <c>ui-rounded</c> families)
        /// with the engine's generic family each one stands for. <c>system-ui</c> is not among them.
        /// </summary>
        public static IReadOnlyList<GenericFontKeyword> GenericFamilies { get; } =
            [.. GenericFontFamilyResolver.Generics.Select(g => new GenericFontKeyword(g.Keyword, g.Family))];

        /// <summary>
        /// The names the system user interface font (<c>system-ui</c>) goes by besides that keyword: <c>-apple-system</c> and
        /// <c>BlinkMacSystemFont</c>, which style sheets written for Safari and Chrome on macOS and iOS use. A host maps each to
        /// whatever it maps <c>system-ui</c> to.
        /// </summary>
        public static IReadOnlyList<string> SystemUiAliases { get; } = GenericFontFamilyResolver.SystemUiAliases;

        /// <summary>
        /// Turns an encoded <c>font-variation-settings</c> value, as the engine hands it to a
        /// <c>RenderContext</c>, into the axis settings to request from a font set.
        /// </summary>
        /// <param name="encoded">The encoded settings, or <see langword="null"/> for none.</param>
        /// <param name="sizeInPixels">The font size in CSS pixels, used for the automatic optical size.</param>
        /// <returns>The axis settings to apply, optical size first.</returns>
        public static IReadOnlyList<AxisSetting> ToAxisSettings(string? encoded, double sizeInPixels) =>
            FontVariationSettingsResolver.ToAxes(encoded, sizeInPixels);
    }

    /// <summary>A CSS generic font family keyword and the engine's generic family it stands for.</summary>
    /// <param name="Keyword">The CSS keyword, such as <c>serif</c>.</param>
    /// <param name="Family">The engine's generic family.</param>
    public readonly record struct GenericFontKeyword(string Keyword, GenericFamily Family);
}
