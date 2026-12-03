using System;
using System.Collections.Generic;

namespace PeachBrackets.Css
{
    /// <summary>
    /// The functions whose value is substituted as text when a declaration's computed value is formed
    /// rather than parsed as a typed value: <c>var()</c>, <c>env()</c>, <c>sibling-index()</c> and
    /// <c>sibling-count()</c>. A declaration holding one cannot be validated (or split from a shorthand)
    /// until the cascade has the element in hand, so the parse layer defers it as it does <c>var()</c>.
    /// </summary>
    internal static class SubstitutionFunctions
    {
        /// <summary>Whether declaration text contains one of the substituted functions.</summary>
        public static bool InText(string value) =>
            value.Contains("var(", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("env(", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("sibling-", StringComparison.OrdinalIgnoreCase) ||
            HasTypedAttr(value);

        /// <summary>
        /// Whether declaration text holds an <c>attr()</c> that names a type (<c>attr(data-n px)</c>, <c>attr(data-c type(&lt;color&gt;), red)</c>,
        /// <c>attr(x raw-string)</c>) or gives a fallback (<c>attr(x, "none")</c>). Those are substituted as text; the bare <c>attr(name)</c> stays what it
        /// was, a string the <c>content</c> family reads from the originating element as it lays its text out.
        /// </summary>
        public static bool HasTypedAttr(string value)
        {
            var from = 0;
            while (value.IndexOf("attr(", from, StringComparison.OrdinalIgnoreCase) is var at and >= 0)
            {
                from = at + 5;
                if (at > 0 && (char.IsLetterOrDigit(value[at - 1]) || value[at - 1] is '-' or '_'))
                    continue;

                var depth = 1;
                var i = at + 5;
                var headEnd = -1;
                for (; i < value.Length && depth > 0; i++)
                {
                    var c = value[i];
                    if (c is '"' or '\'')
                    {
                        for (i++; i < value.Length && value[i] != c; i++)
                            if (value[i] == '\\') i++;
                    }
                    else if (c == '(') depth++;
                    else if (c == ')') depth--;
                    else if (c == ',' && depth == 1 && headEnd < 0) headEnd = i;
                }

                var end = headEnd >= 0 ? headEnd : i - 1;
                if (headEnd >= 0 || (end > at + 5 && IsTypedAttrHead(value.AsSpan(at + 5, end - (at + 5)))))
                    return true;
            }

            return false;
        }

        /// <summary>Whether what an <c>attr()</c> holds before its fallback, <c>name</c> or <c>name type</c>, names a type.</summary>
        public static bool IsTypedAttrHead(ReadOnlySpan<char> head)
        {
            head = head.Trim();
            foreach (var c in head)
                if (char.IsWhiteSpace(c) || c == '%')
                    return true;

            return false;
        }

        private static bool IsTypedAttrArguments(IReadOnlyList<Token> arguments)
        {
            var words = 0;
            foreach (var token in arguments)
            {
                if (token.Type == TokenType.Comma)
                    return true;
                if (token.Type != TokenType.Whitespace && token.Type != TokenType.Comment)
                    words++;
            }

            return words > 1;
        }

        private static bool HasTypedAttr(IReadOnlyList<Token> tokens)
        {
            for (var i = 0; i < tokens.Count; i++)
            {
                if (tokens[i] is not { Type: TokenType.Function } function)
                    continue;

                if (function.Data.Isi(FunctionNames.Attr) && IsTypedAttrArguments(function.ArgumentTokens))
                    return true;

                if (HasTypedAttr(function.ArgumentTokens))
                    return true;
            }

            return false;
        }

        /// <summary>Whether a token list contains (at any depth) one of the substituted functions.</summary>
        public static bool InTokens(IReadOnlyList<Token> tokens) =>
            tokens.ContainsFunction(FunctionNames.Var) ||
            tokens.ContainsFunction(FunctionNames.Env) ||
            tokens.ContainsFunction(FunctionNames.SiblingIndex) ||
            tokens.ContainsFunction(FunctionNames.SiblingCount) ||
            HasTypedAttr(tokens);
    }
}
