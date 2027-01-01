#nullable disable

using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Css
{
    /// <summary>
    /// Validates a <c>font-palette</c> value (CSS Fonts Module Level 4): the keywords <c>normal</c>/
    /// <c>light</c>/<c>dark</c>, a <c>&lt;dashed-ident&gt;</c> naming an <c>@font-palette-values</c> rule, or a
    /// <c>palette-mix()</c> function (validated through the shared <see cref="PaletteMixGrammar"/>). Anything
    /// else is dropped at parse time. The authored value text is preserved verbatim (Layer B re-tokenizes and
    /// resolves it in <c>ActualFontPalette</c>), mirroring <see cref="ClipPathValueConverter"/>.
    /// </summary>
    internal sealed class FontPaletteValueConverter : IValueConverter
    {
        // Exposed for css-properties.json's "cssom-grammar" validator (ValidatorExpressionBuilder),
        // which calls this same real grammar directly instead of the full cssom PropertyFactory/
        // StylesheetParser round trip - see CLAUDE.md's "one parser" rule.
        internal static readonly IValueConverter Instance = new FontPaletteValueConverter();

        public IPropertyValue Convert(IReadOnlyList<Token> value)
        {
            var tokens = value.Where(t => t.Type != TokenType.Whitespace).ToArray();

            if (tokens is [{ Type: TokenType.Ident } ident])
                return IsKeywordOrDashedIdent(ident.Data) ? new FontPaletteValue(value, null) : null;

            // A palette-mix() is kept in its canonical spelling, which is what the value reads back as.
            return PaletteMixGrammar.TryParse(tokens) is { } mix ? new FontPaletteValue(value, PaletteMixGrammar.Serialize(mix)) : null;
        }

        public IPropertyValue Construct(Property[] properties)
        {
            return properties.Guard<FontPaletteValue>();
        }

        private static bool IsKeywordOrDashedIdent(System.ReadOnlySpan<char> ident) =>
            ident.Isi(Keywords.Normal) || ident.Isi("light") || ident.Isi("dark") ||
            (ident.Length >= 2 && ident[0] == '-' && ident[1] == '-');

        private sealed class FontPaletteValue : IPropertyValue
        {
            private readonly string _canonical;

            public FontPaletteValue(IEnumerable<Token> tokens, string canonical)
            {
                Original = new TokenValue(tokens);
                _canonical = canonical;
            }

            public string CssText => _canonical ?? Original.Text;

            public TokenValue Original { get; }

            public TokenValue ExtractFor(string name) => Original;
        }
    }
}
