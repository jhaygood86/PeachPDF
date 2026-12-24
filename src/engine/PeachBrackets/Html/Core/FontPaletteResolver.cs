#nullable enable

using System;
using System.Collections.Generic;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Parse;

namespace PeachBrackets.Html
{
    /// <summary>
    /// Resolves a computed <c>font-palette</c> value against the used font (CSS Fonts Module Level 4): the
    /// <c>light</c>/<c>dark</c> keywords (via the font's CPAL type flags), an <c>@font-palette-values</c> rule
    /// (its <c>base-palette</c> + <c>override-colors</c>), and <c>palette-mix()</c> (blended per CPAL entry) are
    /// all reduced to a concrete <see cref="FontPalette"/> — a palette index plus per-entry overrides — so the
    /// PDF backend only looks up an index and applies overrides. Returns <c>null</c> for the default (palette 0,
    /// no overrides), keeping the unchanged paint path for the common case and any non-color font.
    /// </summary>
    internal static class FontPaletteResolver
    {
        private static readonly IReadOnlyList<KeyValuePair<int, PaintColor>> NoOverrides = [];

        public static FontPalette? Resolve(string? fontPalette, Font font, string? usedFamily,
            IReadOnlyDictionary<(string Name, string Family), RegisteredFontPalette>? registry)
        {
            // Only a COLR/CPAL color font has palettes to select among; nothing to do otherwise.
            if (font.PaletteCount == 0)
                return null;

            var value = string.IsNullOrWhiteSpace(fontPalette) ? Keywords.Normal : fontPalette!.Trim();
            var family = usedFamily ?? string.Empty;

            using var pooledTokens = CssValueParser.GetCssTokensPooled(value);
            List<Token> tokens = pooledTokens;
            if (PaletteMixGrammar.TryParse(tokens) is { } mix)
                return ResolvePaletteMix(mix, font, family, registry);

            var (index, overrides) = ResolveSimple(value, font, family, registry);
            // Collapse the default selection to null so the byte-identical legacy path is used.
            return index == 0 && overrides.Count == 0 ? null : new FontPalette(index, overrides);
        }

        // Resolves a non-mix palette reference to a concrete (palette index, overrides).
        private static (int Index, IReadOnlyList<KeyValuePair<int, PaintColor>> Overrides) ResolveSimple(
            string value, Font font, string family,
            IReadOnlyDictionary<(string, string), RegisteredFontPalette>? registry)
        {
            if (value.Equals(Keywords.Normal, StringComparison.OrdinalIgnoreCase))
                return (0, NoOverrides);
            if (value.Equals("light", StringComparison.OrdinalIgnoreCase))
                return (font.FirstLightPalette() ?? 0, NoOverrides);
            if (value.Equals("dark", StringComparison.OrdinalIgnoreCase))
                return (font.FirstDarkPalette() ?? 0, NoOverrides);

            if (value.StartsWith("--", StringComparison.Ordinal) && registry is not null &&
                registry.TryGetValue(RegisteredFontPalette.MakeKey(value, family), out var registered))
            {
                return (ResolveBaseIndex(registered.BaseKind, registered.BaseIndex, font), registered.Overrides);
            }

            // An unknown/unmatched name resolves as `normal` (CSS Fonts 4).
            return (0, NoOverrides);
        }

        private static int ResolveBaseIndex(FontPaletteBaseKind kind, int index, Font font) => kind switch
        {
            FontPaletteBaseKind.Light => font.FirstLightPalette() ?? 0,
            FontPaletteBaseKind.Dark => font.FirstDarkPalette() ?? 0,
            // An out-of-range base-palette index falls back to 0 (CSS Fonts 4).
            _ => index >= 0 && index < font.PaletteCount ? index : 0
        };

        private static FontPalette? ResolvePaletteMix(ParsedPaletteMix mix, Font font, string family,
            IReadOnlyDictionary<(string, string), RegisteredFontPalette>? registry)
        {
            int entryCount = font.PaletteEntryCount;
            if (entryCount == 0)
                return null;

            var colors = MixedColors(mix, font, family, registry, entryCount);
            if (colors is null)
                return null;

            var overrides = new List<KeyValuePair<int, PaintColor>>(entryCount);
            for (int entry = 0; entry < entryCount; entry++)
                overrides.Add(new KeyValuePair<int, PaintColor>(entry, colors[entry]));

            return new FontPalette(0, overrides);
        }

        // The colors of every CPAL entry of a mix: its operands taken one after the other, each blended into what the ones before it came to,
        // weighted by the share it has against theirs. An operand is a palette or a mix of its own. Null when the shares add up to nothing.
        private static PaintColor[]? MixedColors(ParsedPaletteMix mix, Font font, string family,
            IReadOnlyDictionary<(string, string), RegisteredFontPalette>? registry, int entryCount)
        {
            var shares = PaletteMixGrammar.NormalizedPercentages(mix.Operands);
            if (System.Linq.Enumerable.Sum(shares) <= 0)
                return null;

            PaintColor[]? accumulated = null;
            double accumulatedShare = 0;
            for (var i = 0; i < mix.Operands.Count; i++)
            {
                var operand = mix.Operands[i];
                PaintColor[]? colors;
                if (operand.Nested is { } nested)
                    colors = MixedColors(nested, font, family, registry, entryCount);
                else
                {
                    var (index, over) = ResolveSimple(operand.Palette, font, family, registry);
                    var dict = ToDictionary(over);
                    colors = new PaintColor[entryCount];
                    for (int entry = 0; entry < entryCount; entry++)
                        colors[entry] = EntryColor(font, index, entry, dict);
                }

                if (colors is null)
                    return null;

                if (accumulated is null)
                {
                    accumulated = colors;
                    accumulatedShare = shares[i];
                    continue;
                }

                for (int entry = 0; entry < entryCount; entry++)
                {
                    var mixed = ColorFunctionExtensions.MixPaletteColors(ToColor(accumulated[entry]), ToColor(colors[entry]),
                        mix.ColorSpace, mix.HueMethod ?? string.Empty, accumulatedShare, shares[i]);
                    accumulated[entry] = ToRColor(mixed);
                }

                accumulatedShare += shares[i];
            }

            return accumulated;
        }

        private static PaintColor EntryColor(Font font, int paletteIndex, int entry, Dictionary<int, PaintColor> overrides)
        {
            if (overrides.TryGetValue(entry, out var color))
                return color;
            return font.TryGetPaletteColor(paletteIndex, entry, out var cpal) ? cpal : PaintColor.Black;
        }

        private static Dictionary<int, PaintColor> ToDictionary(IReadOnlyList<KeyValuePair<int, PaintColor>> overrides)
        {
            var dict = new Dictionary<int, PaintColor>(overrides.Count);
            foreach (var (entry, color) in overrides)
                dict[entry] = color;
            return dict;
        }

        private static Color ToColor(PaintColor c) => new(c.R, c.G, c.B, c.A);

        private static PaintColor ToRColor(Color c) => PaintColor.FromArgb(c.A, c.R, c.G, c.B);
    }
}
