using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PeachBrackets.MathML.Tex;

/// <summary>
/// Turns LaTeX math into MathML markup (what a browser's MathJax-like converters and KaTeX's MathML output give): a core subset of TeX math - scripts, fractions, roots,
/// delimiters, Greek and symbol commands, large operators and their limits, font commands, accents, spacing, text, and the matrix, cases and aligned environments.
/// What it does not know becomes an <c>merror</c> naming the command, so a document shows where a formula went wrong instead of dropping it.
/// </summary>
internal static class TexToMathMl
{
    /// <summary>Converts the math between the delimiters to a <c>math</c> element, with the source kept in an <c>application/x-tex</c> annotation.</summary>
    /// <param name="tex">the LaTeX, without its delimiters</param>
    /// <param name="display">whether it is a display formula (<c>display="block"</c>)</param>
    /// <returns>the markup</returns>
    public static string Convert(string tex, bool display)
    {
        ArgumentNullException.ThrowIfNull(tex);

        var parser = new Parser(tex);
        var body = parser.ParseAll();
        return "<math display=\"" + (display ? "block" : "inline") + "\"><semantics>" + Row(body)
            + "<annotation encoding=\"application/x-tex\">" + Escape(tex) + "</annotation></semantics></math>";
    }

    private static string Row(List<string> items) => items.Count switch
    {
        0 => "<mrow></mrow>",
        1 => items[0],
        _ => "<mrow>" + string.Concat(items) + "</mrow>",
    };

    private static string Escape(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            switch (c)
            {
                case '&': builder.Append("&amp;"); break;
                case '<': builder.Append("&lt;"); break;
                case '>': builder.Append("&gt;"); break;
                case '"': builder.Append("&quot;"); break;
                default: builder.Append(c); break;
            }
        }

        return builder.ToString();
    }

    private enum Stop { End, Brace, Ampersand, Row, EndEnvironment, Right }

    // One thing the parser read: its markup, and what a following ^ or _ should do with it.
    // Suffix is written after the scripts (the function application mark of \sin comes after \sin^2, not between).
    private readonly record struct Atom(string Markup, bool TakesLimits = false, bool IsOperator = false, string Suffix = "");

    private sealed class Parser(string source)
    {
        private int _at;
        private string _variant = string.Empty;

        public List<string> ParseAll()
        {
            var items = new List<string>();
            while (true)
            {
                var stop = ParseList(items);
                if (stop == Stop.End)
                    return items;

                // A stray }, &, \\ or \end outside anything: shown as the error it is.
                items.Add(Error(stop switch { Stop.Brace => "}", Stop.Ampersand => "&", Stop.Row => "\\\\", Stop.Right => "\\right", _ => "\\end" }));
            }
        }

        private static string Error(string text) => "<merror><mtext>" + Escape(text) + "</mtext></merror>";

        private bool More => _at < source.Length;

        private char Peek => source[_at];

        private void SkipSpaces()
        {
            while (More && char.IsWhiteSpace(Peek))
                _at++;
        }

        // Reads atoms (with their scripts) into the list until something that ends it.
        private Stop ParseList(List<string> items)
        {
            while (true)
            {
                SkipSpaces();
                if (!More)
                    return Stop.End;

                switch (Peek)
                {
                    case '}':
                        _at++;
                        return Stop.Brace;
                    case '&':
                        _at++;
                        return Stop.Ampersand;
                    case '%':
                        while (More && Peek != '\n') _at++;
                        continue;
                }

                if (Peek == '\\')
                {
                    var save = _at;
                    var name = ReadCommandName();
                    if (name == "\\")
                        return Stop.Row;
                    if (name == "end")
                        return Stop.EndEnvironment;
                    if (name == "right")
                        return Stop.Right;
                    if (name is "displaystyle" or "textstyle" or "scriptstyle" or "scriptscriptstyle")
                    {
                        var inner = new List<string>();
                        var stop = ParseList(inner);
                        var level = name == "displaystyle" ? "displaystyle=\"true\"" : name == "textstyle" ? "displaystyle=\"false\"" : name == "scriptstyle" ? "displaystyle=\"false\" scriptlevel=\"1\"" : "displaystyle=\"false\" scriptlevel=\"2\"";
                        items.Add("<mstyle " + level + ">" + Row(inner) + "</mstyle>");
                        return stop;
                    }

                    _at = save;
                }

                items.Add(ParseScripted());
            }
        }

        private string ReadCommandName()
        {
            _at++; // the backslash
            if (!More)
                return string.Empty;

            if (!char.IsAsciiLetter(Peek))
                return source[_at++].ToString();

            var start = _at;
            while (More && char.IsAsciiLetter(Peek))
                _at++;

            var name = source[start.._at];
            // A trailing * on a command (\operatorname*) is part of it.
            if (More && Peek == '*' && name is "operatorname")
            {
                _at++;
                name += "*";
            }

            return name;
        }

        // What follows a function name (TeX puts a thin space there); the invisible function application mark would be a glyph some fonts draw.
        private const string FunctionSpace = "<mspace width=\"0.1667em\"></mspace>";

        // One list item: an atom with what goes after its scripts is more than one element, so it is a row.
        private static string WithSuffix(string markup, string suffix) => suffix.Length == 0 ? markup : "<mrow>" + markup + suffix + "</mrow>";

        // An atom and the ^, _ and ' that follow it.
        private string ParseScripted()
        {
            var atom = ParseAtom();
            string? sub = null, sup = null;
            while (true)
            {
                SkipSpaces();
                if (!More)
                    break;

                if (Peek == '^')
                {
                    _at++;
                    sup = (sup is null ? string.Empty : sup) + ScriptArgument();
                }
                else if (Peek == '_')
                {
                    _at++;
                    sub = ScriptArgument();
                }
                else if (Peek == '\'')
                {
                    _at++;
                    sup = (sup ?? string.Empty) + "<mo>′</mo>";
                }
                else if (Peek == '\\' && (source.AsSpan(_at).StartsWith("\\limits") || source.AsSpan(_at).StartsWith("\\nolimits")))
                {
                    var limits = source.AsSpan(_at).StartsWith("\\limits");
                    _at += limits ? 7 : 9;
                    atom = atom with { TakesLimits = limits };
                }
                else
                {
                    break;
                }
            }

            if (sub is null && sup is null)
                return WithSuffix(atom.Markup, atom.Suffix);

            var scripts = sub is not null && sup is not null;
            if (atom.TakesLimits)
                return WithSuffix(scripts ? "<munderover>" + atom.Markup + sub + sup + "</munderover>" : sub is not null ? "<munder>" + atom.Markup + sub + "</munder>" : "<mover>" + atom.Markup + sup + "</mover>", atom.Suffix);

            var baseMarkup = atom.Markup.Length == 0 ? "<mrow></mrow>" : atom.Markup;
            return WithSuffix(scripts ? "<msubsup>" + baseMarkup + sub + sup + "</msubsup>" : sub is not null ? "<msub>" + baseMarkup + sub + "</msub>" : "<msup>" + baseMarkup + sup + "</msup>", atom.Suffix);
        }

        // The argument of ^ or _: one atom, or a group.
        private string ScriptArgument()
        {
            SkipSpaces();
            if (!More)
                return "<mrow></mrow>";

            return ParseArgument();
        }

        // One argument of a command: a group, a command, or a single character.
        private string ParseArgument()
        {
            SkipSpaces();
            if (!More)
                return "<mrow></mrow>";

            if (Peek == '{')
            {
                _at++;
                var items = new List<string>();
                var stop = ParseList(items);
                if (stop != Stop.Brace)
                    items.Add(Error("{"));
                return Row(items);
            }

            if (Peek == '\\')
                return ParseAtom().Markup;

            return SingleCharacter();
        }

        private string SingleCharacter()
        {
            var c = source[_at++];
            if (char.IsAsciiDigit(c))
                return Number(c.ToString());

            return CharacterAtom(c).Markup;
        }

        private static string Number(string digits) => "<mn>" + digits + "</mn>";

        private Atom ParseAtom()
        {
            SkipSpaces();
            var c = Peek;
            if (c == '{')
                return new Atom(ParseArgument());

            if (c == '\\')
                return ParseCommand();

            if (char.IsAsciiDigit(c) || (c == '.' && _at + 1 < source.Length && char.IsAsciiDigit(source[_at + 1])))
            {
                var start = _at;
                var dot = false;
                while (More && (char.IsAsciiDigit(Peek) || (Peek == '.' && !dot && _at + 1 < source.Length && char.IsAsciiDigit(source[_at + 1]))))
                {
                    dot |= Peek == '.';
                    _at++;
                }

                var digits = source[start.._at];
                if (_variant.Length > 0)
                {
                    var styled = new StringBuilder();
                    foreach (var d in digits)
                        styled.Append(TexSymbols.Styled(_variant, d) ?? d.ToString());
                    return new Atom("<mn>" + styled + "</mn>");
                }

                return new Atom(Number(digits));
            }

            _at++;
            return CharacterAtom(c);
        }

        private Atom CharacterAtom(char c)
        {
            if (char.IsAsciiLetter(c))
            {
                if (_variant == "rm")
                {
                    // Upright letters: a run of them is one identifier (a unit, a name).
                    var run = new StringBuilder().Append(c);
                    while (More && char.IsAsciiLetter(Peek))
                        run.Append(source[_at++]);
                    return new Atom("<mi mathvariant=\"normal\">" + run + "</mi>");
                }

                var styled = _variant.Length > 0 ? TexSymbols.Styled(_variant, c) : null;
                return new Atom("<mi>" + (styled ?? c.ToString()) + "</mi>");
            }

            switch (c)
            {
                case '~':
                    return new Atom("<mspace width=\"0.25em\"></mspace>");
                case '-':
                    return new Atom("<mo>−</mo>", IsOperator: true);
                case '*':
                    return new Atom("<mo>∗</mo>", IsOperator: true);
                case '<' or '>' or '&' or '"':
                    return new Atom("<mo>" + Escape(c.ToString()) + "</mo>", IsOperator: true);
                case '|':
                    return new Atom("<mo stretchy=\"false\">|</mo>", IsOperator: true);
                case '(' or ')' or '[' or ']':
                    return new Atom("<mo stretchy=\"false\">" + c + "</mo>", IsOperator: true);
                case '+' or '=' or '/' or ',' or ';' or ':' or '!' or '?' or '.':
                    return new Atom("<mo>" + c + "</mo>", IsOperator: true);
                default:
                    return new Atom(char.IsLetter(c) ? "<mi>" + c + "</mi>" : "<mo>" + Escape(c.ToString()) + "</mo>");
            }
        }

        private Atom ParseCommand()
        {
            var name = ReadCommandName();

            if (TexSymbols.Spaces.TryGetValue(name, out var em))
                return new Atom("<mspace width=\"" + em.ToString("0.####", CultureInfo.InvariantCulture) + "em\"></mspace>");

            if (TexSymbols.TryGet(name, out var symbol))
            {
                return symbol.Kind switch
                {
                    TexSymbolKind.Identifier => new Atom("<mi>" + symbol.Text + "</mi>"),
                    TexSymbolKind.LimitsOperator => new Atom("<mo>" + symbol.Text + "</mo>", TakesLimits: true, IsOperator: true),
                    TexSymbolKind.SideOperator => new Atom("<mo>" + symbol.Text + "</mo>", IsOperator: true),
                    TexSymbolKind.Fixed => new Atom("<mo stretchy=\"false\">" + symbol.Text + "</mo>", IsOperator: true),
                    _ => new Atom("<mo" + (name is "langle" or "rangle" or "lbrace" or "rbrace" or "lceil" or "rceil" or "lfloor" or "rfloor" or "lvert" or "rvert" or "lVert" or "rVert" or "vert" or "Vert" or "lbrack" or "rbrack" ? " stretchy=\"false\"" : string.Empty) + ">" + Escape(symbol.Text) + "</mo>", IsOperator: true),
                };
            }

            if (TexSymbols.Functions.Contains(name))
                return new Atom("<mi>" + name + "</mi>", TakesLimits: TexSymbols.LimitFunctions.Contains(name), Suffix: FunctionSpace);

            if (TexSymbols.Accents.TryGetValue(name, out var accent))
            {
                var baseMarkup = ParseArgument();
                var mark = "<mo" + (accent.Wide ? string.Empty : " stretchy=\"false\"") + ">" + Escape(accent.Mark) + "</mo>";
                return new Atom(accent.Over
                    ? "<mover accent=\"true\">" + baseMarkup + mark + "</mover>"
                    : "<munder accentunder=\"true\">" + baseMarkup + mark + "</munder>");
            }

            switch (name)
            {
                case "{" or "}" or "%" or "$" or "#" or "_" or "&":
                    return new Atom("<mo" + (name is "{" or "}" ? " stretchy=\"false\"" : string.Empty) + ">" + name + "</mo>", IsOperator: true);
                case "|":
                    return new Atom("<mo>‖</mo>", IsOperator: true);
                case "\\":
                    return new Atom(Error("\\\\"));
                case "frac" or "dfrac" or "tfrac" or "cfrac":
                    {
                        var numerator = ParseArgument();
                        var denominator = ParseArgument();
                        var fraction = "<mfrac>" + numerator + denominator + "</mfrac>";
                        return new Atom(name == "dfrac" ? "<mstyle displaystyle=\"true\">" + fraction + "</mstyle>" : name == "tfrac" ? "<mstyle displaystyle=\"false\">" + fraction + "</mstyle>" : fraction);
                    }
                case "binom" or "dbinom" or "tbinom":
                    {
                        var top = ParseArgument();
                        var bottom = ParseArgument();
                        return new Atom("<mrow><mo>(</mo><mfrac linethickness=\"0\">" + top + bottom + "</mfrac><mo>)</mo></mrow>");
                    }
                case "sqrt":
                    {
                        SkipSpaces();
                        string? index = null;
                        if (More && Peek == '[')
                        {
                            _at++;
                            var start = _at;
                            var depth = 0;
                            while (More && !(Peek == ']' && depth == 0))
                            {
                                if (Peek == '{') depth++;
                                else if (Peek == '}') depth--;
                                _at++;
                            }

                            var inner = new Parser(source[start.._at]) { _variant = _variant };
                            index = Row(inner.ParseAll());
                            if (More) _at++;
                        }

                        var radicand = ParseArgument();
                        return new Atom(index is null ? "<msqrt>" + radicand + "</msqrt>" : "<mroot>" + radicand + index + "</mroot>");
                    }
                case "text" or "textrm" or "textnormal" or "mbox" or "hbox" or "textbf" or "textit" or "textsf" or "texttt":
                    return new Atom(TextArgument(name));
                case "operatorname" or "operatorname*":
                    {
                        var text = RawGroup();
                        return new Atom("<mi mathvariant=\"normal\">" + Escape(text) + "</mi>", TakesLimits: name.EndsWith('*'), Suffix: FunctionSpace);
                    }
                case "mathrm" or "rm" or "mathbf" or "boldsymbol" or "bm" or "mathbb" or "mathcal" or "mathscr" or "mathfrak" or "mathsf" or "mathtt" or "mathit":
                    {
                        var variant = name switch
                        {
                            "mathrm" or "rm" => "rm",
                            "mathbf" or "boldsymbol" or "bm" => "bold",
                            "mathbb" => "bb",
                            "mathcal" or "mathscr" => "cal",
                            "mathfrak" => "frak",
                            "mathsf" => "sans",
                            "mathtt" => "mono",
                            _ => "it",
                        };
                        var saved = _variant;
                        _variant = variant;
                        var argument = ParseArgument();
                        _variant = saved;
                        return new Atom(argument);
                    }
                case "left":
                    return ParseDelimited();
                case "begin":
                    return ParseEnvironment();
                case "phantom" or "hphantom" or "vphantom":
                    return new Atom("<mphantom>" + ParseArgument() + "</mphantom>");
                case "boxed":
                    return new Atom("<menclose notation=\"box\">" + ParseArgument() + "</menclose>");
                case "cancel":
                    return new Atom("<menclose notation=\"updiagonalstrike\">" + ParseArgument() + "</menclose>");
                case "overset" or "stackrel":
                    {
                        var over = ParseArgument();
                        var baseMarkup = ParseArgument();
                        return new Atom("<mover>" + baseMarkup + over + "</mover>");
                    }
                case "underset":
                    {
                        var under = ParseArgument();
                        var baseMarkup = ParseArgument();
                        return new Atom("<munder>" + baseMarkup + under + "</munder>");
                    }
                case "mathbin" or "mathrel" or "mathop" or "mathord" or "mathpunct" or "mathopen" or "mathclose":
                    return new Atom(ParseArgument());
                case "limits" or "nolimits" or "big" or "Big" or "bigg" or "Bigg" or "displaystyle":
                    return new Atom(string.Empty);
                case "pmod":
                    return new Atom("<mrow><mspace width=\"0.5em\"></mspace><mo stretchy=\"false\">(</mo><mi>mod</mi><mspace width=\"0.25em\"></mspace>" + ParseArgument() + "<mo stretchy=\"false\">)</mo></mrow>");
                case "bmod" or "mod":
                    return new Atom("<mrow><mspace width=\"0.25em\"></mspace><mi>mod</mi><mspace width=\"0.25em\"></mspace></mrow>");
                case "textdollar":
                    return new Atom("<mo>$</mo>");
                default:
                    return new Atom(Error("\\" + name));
            }
        }

        // The text of a group, as written: for \text{...} and \operatorname{...}.
        private string RawGroup()
        {
            SkipSpaces();
            if (!More || Peek != '{')
                return More ? source[_at++].ToString() : string.Empty;

            _at++;
            var depth = 1;
            var start = _at;
            while (More && depth > 0)
            {
                if (Peek == '{') depth++;
                else if (Peek == '}') depth--;
                _at++;
            }

            return source[start..(depth == 0 ? _at - 1 : _at)];
        }

        private string TextArgument(string command)
        {
            var text = RawGroup();
            // Spaces in text are kept (a no-break space survives MathML's whitespace collapsing); a \text{$x$} formula inside is not read.
            var spaced = text.Replace(' ', ' ');
            var variant = command switch { "textbf" => " mathvariant=\"bold\"", "textit" => " mathvariant=\"italic\"", "textsf" => " mathvariant=\"sans-serif\"", "texttt" => " mathvariant=\"monospace\"", _ => string.Empty };
            return "<mtext" + variant + ">" + Escape(spaced) + "</mtext>";
        }

        private string ReadDelimiter()
        {
            SkipSpaces();
            if (!More)
                return string.Empty;

            if (Peek == '\\')
            {
                var name = ReadCommandName();
                if (TexSymbols.TryGet(name, out var symbol))
                    return symbol.Text;
                return name switch { "{" => "{", "}" => "}", "|" => "‖", "backslash" => "\\", _ => string.Empty };
            }

            var c = source[_at++];
            return c == '.' ? string.Empty : c.ToString();
        }

        private Atom ParseDelimited()
        {
            var open = ReadDelimiter();
            var items = new List<string>();
            var stop = ParseList(items);
            var close = string.Empty;
            if (stop == Stop.Right)
                close = ReadDelimiter();
            else
                items.Add(Error("\\left"));

            var fence = (string mark) => mark.Length == 0 ? string.Empty : "<mo fence=\"true\" stretchy=\"true\" symmetric=\"true\">" + Escape(mark) + "</mo>";
            return new Atom("<mrow>" + fence(open) + Row(items) + fence(close) + "</mrow>");
        }

        private Atom ParseEnvironment()
        {
            var name = RawGroup().Trim();
            string columnSpec = string.Empty;
            if (name == "array")
            {
                SkipSpaces();
                columnSpec = RawGroup();
            }

            var rows = new List<List<string>>();
            var row = new List<string>();
            var cell = new List<string>();
            var finished = false;
            while (!finished)
            {
                var stop = ParseList(cell);
                switch (stop)
                {
                    case Stop.Ampersand:
                        row.Add(Row(cell));
                        cell = [];
                        break;
                    case Stop.Row:
                        row.Add(Row(cell));
                        cell = [];
                        rows.Add(row);
                        row = [];
                        break;
                    case Stop.EndEnvironment:
                        _ = RawGroup();
                        if (cell.Count > 0 || row.Count > 0)
                        {
                            row.Add(Row(cell));
                            rows.Add(row);
                        }

                        finished = true;
                        break;
                    default:
                        // The source ended (or something else stopped the list) before \end.
                        row.Add(Row(cell));
                        rows.Add(row);
                        finished = true;
                        break;
                }
            }

            var alignment = name switch
            {
                "cases" or "dcases" => "left left",
                "aligned" or "align" or "align*" or "split" or "alignedat" => "right left",
                "array" => string.Join(' ', columnSpec.Replace("|", string.Empty).Select(letter => letter switch { 'l' => "left", 'r' => "right", _ => "center" })),
                _ => string.Empty,
            };

            var table = new StringBuilder("<mtable");
            if (alignment.Length > 0) table.Append(" columnalign=\"").Append(alignment).Append('"');
            if (name is "aligned" or "align" or "align*" or "split" or "alignedat") table.Append(" columnspacing=\"0em\"");
            if (name is "cases" or "dcases") table.Append(" columnspacing=\"1em\"");
            table.Append('>');
            foreach (var cells in rows)
            {
                table.Append("<mtr>");
                foreach (var markup in cells)
                    table.Append("<mtd>").Append(markup).Append("</mtd>");
                table.Append("</mtr>");
            }

            table.Append("</mtable>");

            var (left, right) = name switch
            {
                "pmatrix" => ("(", ")"),
                "bmatrix" => ("[", "]"),
                "Bmatrix" => ("{", "}"),
                "vmatrix" => ("|", "|"),
                "Vmatrix" => ("‖", "‖"),
                "cases" or "dcases" => ("{", string.Empty),
                _ => (string.Empty, string.Empty),
            };

            if (name is not ("matrix" or "pmatrix" or "bmatrix" or "Bmatrix" or "vmatrix" or "Vmatrix" or "cases" or "dcases" or "aligned" or "align" or "align*" or "split" or "alignedat" or "array" or "smallmatrix" or "gathered" or "gather"))
                return new Atom(Error("\\begin{" + name + "}"));

            if (left.Length == 0 && right.Length == 0)
                return new Atom(table.ToString());

            string Fence(string mark) => mark.Length == 0 ? string.Empty : "<mo fence=\"true\" stretchy=\"true\" symmetric=\"true\">" + mark + "</mo>";
            return new Atom("<mrow>" + Fence(left) + table + Fence(right) + "</mrow>");
        }
    }
}
