#nullable disable

using System.IO;
using System.Linq;

namespace PeachBrackets.Css
{
    /// <summary>Which nested block inside a <see cref="FontFeatureValuesRule"/> a name was declared in
    /// (CSS Fonts Module Level 4 §6.8) - part of <c>PeachBrackets.Html.RegisteredFontFeatureValues</c>'s
    /// registry key, since the same name can be declared independently in more than one block kind.</summary>
    internal enum FontFeatureValueBlockKind
    {
        Styleset,
        CharacterVariant,
        Swash,
        Ornaments,
        Annotation,
        Stylistic
    }

    /// <summary>
    /// One nested block inside a <see cref="FontFeatureValuesRule"/> - <c>@styleset</c>,
    /// <c>@character-variant</c>, <c>@swash</c>, <c>@ornaments</c>, <c>@annotation</c>, or
    /// <c>@stylistic</c> (CSS Fonts Module Level 4). All six share the identical grammar
    /// (<c>&lt;custom-ident&gt;: &lt;integer&gt;+;</c> declarations - not real CSS properties, so this
    /// is a single class parameterized by its block name rather than six near-identical subclasses,
    /// the same way <see cref="DeclarationRule"/>'s own <c>name</c> parameter is already per-instance).
    /// </summary>
    internal sealed class FontFeatureValueSetRule : DeclarationRule
    {
        internal FontFeatureValueSetRule(StylesheetParser parser, string blockName)
            : base(RuleType.FontFeatureValueSet, blockName, parser)
        {
            BlockName = blockName;
        }

        /// <summary>The block's own at-rule name (<c>styleset</c>, <c>character-variant</c>, etc.).</summary>
        public string BlockName { get; }

        protected override Property CreateNewProperty(string name)
        {
            return PropertyFactory.Instance.CreateFontFeatureValueDescriptor(name);
        }

        public override void ToCss(TextWriter writer, IStyleFormatter formatter)
        {
            // A declaration that is not <integer [0,inf]>+ for this block's arity, or whose name is a CSS-wide keyword, is invalid and has no
            // place in the serialization (the same checks the registry makes, so what is shown is what registers). Each one ends with ";".
            TryGetBlockKind(BlockName, out var kind);
            var declarations = Declarations
                .Where(d => d.HasValue && IsIdentifier(d.Name) && PeachBrackets.Html.RegisteredFontFeatureValues.IsValidFeatureValueName(d.Name)
                    && PeachBrackets.Html.RegisteredFontFeatureValues.ParseIntegerList(d.Value, kind).Count > 0)
                .Select(d => SerializeIdentifier(d.Name) + ": " + d.Value + ";");
            var body = string.Join(" ", declarations);
            writer.Write(body.Length == 0 ? string.Concat("@", BlockName, " {  }") : string.Concat("@", BlockName, " { ", body, " }"));
        }

        // A name is a <custom-ident>: it cannot start with a digit, or with a hyphen followed by a digit.
        private static bool IsIdentifier(string name) =>
            name.Length > 0 && !char.IsAsciiDigit(name[0]) && !(name[0] == '-' && (name.Length == 1 || char.IsAsciiDigit(name[1])));

        // CSSOM "serialize an identifier": what the tokenizer unescaped is escaped again, so the text parses back to the same name.
        private static string SerializeIdentifier(string name)
        {
            var result = new System.Text.StringBuilder(name.Length);
            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (c == '\0') result.Append('\uFFFD');
                else if (c < ' ' || c == '\u007F') result.Append('\\').Append(((int)c).ToString("x")).Append(' ');
                else if (c is >= '\u0080' or '-' or '_' || char.IsAsciiLetterOrDigit(c)) result.Append(c);
                else result.Append('\\').Append(c);
            }

            return result.ToString();
        }

        /// <summary>
        /// The single source of truth for the six recognized block names, shared by
        /// <see cref="StylesheetComposer"/> (deciding whether to descend into a nested block at all) and
        /// <c>PeachBrackets.Html.RegisteredFontFeatureValues</c> (deciding which <see cref="FontFeatureValueBlockKind"/>
        /// a parsed block is) - CLAUDE.md's "don't write two independent parsers for the same CSS value
        /// grammar across layers" rule applies here even though both call sites are string-name checks,
        /// not full grammars: a name added to one and not the other silently desyncs which blocks parse
        /// from which blocks actually register.
        /// </summary>
        public static bool TryGetBlockKind(string blockName, out FontFeatureValueBlockKind kind)
        {
            if (blockName.Is(RuleNames.Styleset)) { kind = FontFeatureValueBlockKind.Styleset; return true; }
            if (blockName.Is(RuleNames.CharacterVariant)) { kind = FontFeatureValueBlockKind.CharacterVariant; return true; }
            if (blockName.Is(RuleNames.Swash)) { kind = FontFeatureValueBlockKind.Swash; return true; }
            if (blockName.Is(RuleNames.Ornaments)) { kind = FontFeatureValueBlockKind.Ornaments; return true; }
            if (blockName.Is(RuleNames.Annotation)) { kind = FontFeatureValueBlockKind.Annotation; return true; }
            if (blockName.Is(RuleNames.Stylistic)) { kind = FontFeatureValueBlockKind.Stylistic; return true; }

            kind = default;
            return false;
        }
    }
}
