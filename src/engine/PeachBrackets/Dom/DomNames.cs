namespace PeachBrackets.Dom;

/// <summary>The name productions the DOM standard validates element, attribute and prefix names against.</summary>
internal static class DomNames
{
    private static bool IsStart(int c) =>
        c == ':' || c == '_' || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= 0xC0 && c <= 0xD6) || (c >= 0xD8 && c <= 0xF6)
        || (c >= 0xF8 && c <= 0x2FF) || (c >= 0x370 && c <= 0x37D) || (c >= 0x37F && c <= 0x1FFF) || (c >= 0x200C && c <= 0x200D)
        || (c >= 0x2070 && c <= 0x218F) || (c >= 0x2C00 && c <= 0x2FEF) || (c >= 0x3001 && c <= 0xD7FF) || (c >= 0xF900 && c <= 0xFDCF)
        || (c >= 0xFDF0 && c <= 0xFFFD) || (c >= 0x10000 && c <= 0xEFFFF);

    private static bool IsPart(int c) =>
        IsStart(c) || c == '-' || c == '.' || (c >= '0' && c <= '9') || c == 0xB7 || (c >= 0x300 && c <= 0x36F) || (c >= 0x203F && c <= 0x2040);

    /// <summary>Whether the text matches the XML <c>Name</c> production.</summary>
    internal static bool IsName(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        var first = true;
        for (var i = 0; i < text.Length; i++)
        {
            int c = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                c = char.ConvertToUtf32(text[i], text[++i]);
            }
            else if (char.IsSurrogate(text[i]))
            {
                return false;
            }

            if (!(first ? IsStart(c) : IsPart(c)))
            {
                return false;
            }

            first = false;
        }

        return true;
    }

    private static bool HasForbiddenCharacter(string text)
    {
        foreach (var c in text)
        {
            if (c is ' ' or '\t' or '\n' or '\f' or '\r' or '\0' or '>' or '/')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the text is a valid element local name: not empty, starting with a letter, a colon, an underscore or a non-ASCII character, without white space, NUL, / or &gt;.</summary>
    internal static bool IsElementLocalName(string text) =>
        text.Length > 0 && (text[0] is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or ':' or '_' or >= '\u0080') && !HasForbiddenCharacter(text);

    /// <summary>Whether the text is a valid namespace prefix: not empty, without white space, NUL, / or &gt;.</summary>
    internal static bool IsNamespacePrefix(string text) => text.Length > 0 && !HasForbiddenCharacter(text);
}
