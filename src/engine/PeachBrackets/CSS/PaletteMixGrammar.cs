#nullable enable

using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Css
{
    /// <summary>
    /// One operand of a <c>palette-mix()</c>: a palette reference (<see cref="Palette"/>) or a nested <c>palette-mix()</c> (<see cref="Nested"/>), and an
    /// optional mixing percentage.
    /// </summary>
    internal sealed record PaletteMixOperand(string Palette, double? Percentage, ParsedPaletteMix? Nested = null);

    /// <summary>
    /// A parsed <c>palette-mix()</c> value (CSS Fonts Module Level 4). The operands (one or more) are blended per CPAL
    /// entry in <see cref="ColorSpace"/> (with an optional polar <see cref="HueMethod"/>), weighted by the
    /// operand percentages. An omitted interpolation method is <c>in oklab</c>.
    /// </summary>
    internal sealed record ParsedPaletteMix(string ColorSpace, string? HueMethod, IReadOnlyList<PaletteMixOperand> Operands);

    /// <summary>
    /// The single, shared grammar for the CSS <c>palette-mix()</c> function
    /// (<a href="https://www.w3.org/TR/css-fonts-4/#font-palette-values">CSS Fonts 4</a>):
    /// <code>palette-mix( &lt;color-interpolation-method&gt;? , [ [ normal | light | dark | &lt;palette-identifier&gt; | &lt;palette-mix()&gt; ] &amp;&amp; &lt;percentage [0,100]&gt;? ]# )</code>.
    /// Used by both Layer A (the <c>font-palette</c> value converter, which drops a malformed value at parse
    /// time) and Layer B (<c>ActualFontPalette</c> resolution), so the two layers cannot disagree. Color-space
    /// membership is owned by <see cref="ColorInterpolationMethodGrammar"/> (its predicates classify the space
    /// and hue direction here), keeping a single source of truth for which spaces are valid.
    /// </summary>
    internal static class PaletteMixGrammar
    {
        private const string FunctionName = "palette-mix";
        private const string In = "in";
        private const string Hue = "hue";

        public static ParsedPaletteMix? TryParse(IReadOnlyList<Token> value)
        {
            if (SinglePaletteMixFunction(value) is not { } fn)
                return null;

            var groups = SplitTopLevelComma([with(fn.ArgumentTokens)]);

            var space = DefaultColorSpace;
            string? hue = null;
            var first = 0;
            if (groups[0].Count > 0 && IsIdent(groups[0][0], out var lead) && lead.Isi(In))
            {
                if (!TryParseMethod(groups[0], out var parsedSpace, out hue))
                    return null;
                space = parsedSpace!;
                first = 1;
            }

            var operands = new List<PaletteMixOperand>(groups.Count - first);
            for (var i = first; i < groups.Count; i++)
            {
                if (!TryParseOperand(groups[i], out var operand))
                    return null;
                operands.Add(operand!);
            }

            return operands.Count == 0 ? null : new ParsedPaletteMix(space, hue, operands);
        }

        private const string DefaultColorSpace = "oklab";

        /// <summary>
        /// The canonical serialization (CSS Fonts 4 §font-palette, as the web-platform-tests check it): the default <c>in oklab</c> and the default
        /// <c>shorter hue</c> are left out, <c>xyz</c> is spelled <c>xyz-d65</c>, an omitted percentage is filled in from what the others leave, and
        /// percentages that are all equal shares of the whole (two 50%, one 100%) are left out again.
        /// </summary>
        public static string Serialize(ParsedPaletteMix mix)
        {
            var parts = new List<string>();
            var space = mix.ColorSpace.ToLowerInvariant();
            if (space == "xyz") space = "xyz-d65";
            var hue = mix.HueMethod?.ToLowerInvariant();
            if (hue == "shorter") hue = null;
            if (space != DefaultColorSpace || hue is not null)
                parts.Add(hue is null ? "in " + space : "in " + space + " " + hue + " hue");

            var percentages = NormalizedPercentages(mix.Operands);
            var omitAll = mix.Operands.All(o => o.Percentage is null) || IsEvenShare(percentages);
            for (var i = 0; i < mix.Operands.Count; i++)
            {
                var operand = mix.Operands[i];
                var text = operand.Nested is { } nested ? Serialize(nested) : operand.Palette.StartsWith("--", System.StringComparison.Ordinal) ? operand.Palette : operand.Palette.ToLowerInvariant();
                parts.Add(omitAll ? text : text + " " + percentages[i].ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) + "%");
            }

            return "palette-mix(" + string.Join(", ", parts) + ")";
        }

        /// <summary>
        /// The share of each operand: the percentages given, with each omitted one taking an equal part of what is left of 100% (nothing less than zero),
        /// or an equal share of the whole when none is given.
        /// </summary>
        public static double[] NormalizedPercentages(IReadOnlyList<PaletteMixOperand> operands)
        {
            var result = new double[operands.Count];
            var given = operands.Where(o => o.Percentage is not null).Sum(o => o.Percentage!.Value);
            var omitted = operands.Count(o => o.Percentage is null);
            var share = omitted == 0 ? 0 : operands.Any(o => o.Percentage is not null) ? System.Math.Max(0, 100 - given) / omitted : 100.0 / operands.Count;
            for (var i = 0; i < result.Length; i++)
                result[i] = operands[i].Percentage ?? share;
            return result;
        }

        private static bool IsEvenShare(double[] percentages) =>
            percentages.Length <= 2 && percentages.All(p => System.Math.Abs(p - 100.0 / percentages.Length) < 1e-9);

        private static Token? SinglePaletteMixFunction(IReadOnlyList<Token> value)
        {
            Token? found = null;
            foreach (var token in value)
            {
                if (token.Type == TokenType.Whitespace)
                    continue;
                if (found is not null || token is not { Type: TokenType.Function } fn || !fn.Data.Isi(FunctionName))
                    return null;
                found = fn;
            }

            return found;
        }

        // in <color-space> [ <hue-interpolation-method> hue ]?  (the hue method only after a polar space)
        private static bool TryParseMethod(List<Token> tokens, out string? space, out string? hue)
        {
            space = null;
            hue = null;

            int i = 0;

            if (i >= tokens.Count || !IsIdent(tokens[i], out var inWord) || !inWord.Isi(In))
                return false;
            i++;

            if (i >= tokens.Count || !IsIdent(tokens[i], out var spaceName) ||
                !ColorInterpolationMethodGrammar.IsColorSpace(spaceName))
                return false;
            space = spaceName;
            i++;

            if (i < tokens.Count)
            {
                // A trailing "<dir> hue" is valid only for a polar color space.
                if (!ColorInterpolationMethodGrammar.IsPolarColorSpace(spaceName))
                    return false;
                if (!IsIdent(tokens[i], out var dir) || !ColorInterpolationMethodGrammar.IsHueDirection(dir))
                    return false;
                i++;
                if (i >= tokens.Count || !IsIdent(tokens[i], out var hueWord) || !hueWord.Isi(Hue))
                    return false;
                hue = dir;
                i++;
            }

            return i == tokens.Count;
        }

        // [ normal | light | dark | <dashed-ident> | <palette-mix()> ] with a <percentage [0,100]> before or after it, or neither
        private static bool TryParseOperand(List<Token> tokens, out PaletteMixOperand? operand)
        {
            operand = null;

            if (tokens.Count is 0 or > 2)
                return false;

            double? percentage = null;
            var palette = tokens[0];
            if (tokens.Count == 2)
            {
                if (tokens[1] is { Type: TokenType.Percentage } after)
                    percentage = after.Value;
                else if (tokens[0] is { Type: TokenType.Percentage } before)
                {
                    percentage = before.Value;
                    palette = tokens[1];
                }
                else
                    return false;

                if (percentage is < 0 or > 100)
                    return false;
            }

            if (palette.Type == TokenType.Function)
            {
                if (TryParse([palette]) is not { } nested)
                    return false;
                operand = new PaletteMixOperand(string.Empty, percentage, nested);
                return true;
            }

            if (!IsIdent(palette, out var name) || !IsPaletteIdentifier(name))
                return false;

            operand = new PaletteMixOperand(name, percentage);
            return true;
        }

        private static bool IsPaletteIdentifier(string ident) =>
            ident.Isi(Keywords.Normal) || ident.Isi("light") || ident.Isi("dark") ||
            ident.StartsWith("--", System.StringComparison.Ordinal);

        // Splits the argument tokens on top-level commas, dropping whitespace (insignificant in this grammar).
        private static List<List<Token>> SplitTopLevelComma(List<Token> tokens)
        {
            var groups = new List<List<Token>> { new() };
            foreach (var token in tokens)
            {
                if (token.Type == TokenType.Whitespace)
                    continue;
                if (token.Type == TokenType.Comma)
                    groups.Add([]);
                else
                    groups[^1].Add(token);
            }

            return groups;
        }

        private static bool IsIdent(Token token, out string data)
        {
            if (token.Type == TokenType.Ident)
            {
                data = token.Data.ToString();
                return true;
            }

            data = string.Empty;
            return false;
        }
    }
}
