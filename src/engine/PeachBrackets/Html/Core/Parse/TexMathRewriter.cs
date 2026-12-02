using PeachBrackets.Html.Dom;
using PeachBrackets.MathML.Tex;
using System;
using System.Collections.Frozen;
using System.Linq;

namespace PeachBrackets.Html.Parse
{
    /// <summary>
    /// Turns the LaTeX in a document into MathML (see <see cref="TexToMathMl"/>) before it is styled: the <c>span</c> and <c>div</c> elements with class <c>math</c> that Markdown
    /// processors write (<c>&lt;span class="math"&gt;\(x^2\)&lt;/span&gt;</c>), and the <c>\(…\)</c>, <c>\[…\]</c>, <c>$$…$$</c> and <c>$…$</c> in running text.
    /// </summary>
    internal static class TexMathRewriter
    {
        // Text of these is never math: code, markup that is not text, and form values.
        private static readonly FrozenSet<string> Skipped = new[]
        {
            "script", "style", "textarea", "pre", "code", "kbd", "samp", "noscript", "title", "option", "template", "svg", "math", "annotation", "tt",
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        /// <summary>Rewrites a DOM in place: the formulas become MathML elements of the document, which the boxes are made from.</summary>
        /// <param name="document">the parsed document</param>
        public static void Rewrite(PeachBrackets.Dom.Document document) => VisitNode(document);

        private static void VisitNode(PeachBrackets.Dom.Node node)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            if (node is PeachBrackets.Dom.Element element)
            {
                if (Skipped.Contains(element.LocalName) || !element.IsHtmlElement)
                    return;

                if (IsMathClassOf(element) && element.LocalName is "span" or "div" && ReplaceContentsOf(element))
                    return;
            }

            foreach (var child in node.ChildNodes.ToArray())
            {
                if (child is PeachBrackets.Dom.Text { NodeType: PeachBrackets.Dom.NodeType.Text } text)
                    RewriteTextNode(text);
                else if (child is PeachBrackets.Dom.Element)
                    VisitNode(child);
            }
        }

        private static bool IsMathClassOf(PeachBrackets.Dom.Element element) =>
            element.GetAttribute("class") is { Length: > 0 } classes && classes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(c => c.Equals("math", StringComparison.OrdinalIgnoreCase));

        private static bool ReplaceContentsOf(PeachBrackets.Dom.Element element)
        {
            if (element.ChildNodes.Any(child => child is PeachBrackets.Dom.Element))
                return false;

            var text = string.Concat(element.ChildNodes.OfType<PeachBrackets.Dom.Text>().Select(child => child.Data)).Trim();
            var display = element.LocalName.Equals("div", StringComparison.OrdinalIgnoreCase);
            if (text.StartsWith("\\(") && text.EndsWith("\\)") && text.Length >= 4)
                text = text[2..^2];
            else if (text.StartsWith("\\[") && text.EndsWith("\\]") && text.Length >= 4)
            {
                text = text[2..^2];
                display = true;
            }
            else if (text.StartsWith("$$") && text.EndsWith("$$") && text.Length >= 4)
            {
                text = text[2..^2];
                display = true;
            }
            else if (text.StartsWith('$') && text.EndsWith('$') && text.Length >= 2)
                text = text[1..^1];

            if (text.Trim().Length == 0)
                return false;

            element.ReplaceAllChildren([MathElementFor(element.OwnerDocument!, text, display)]);
            return true;
        }

        private static PeachBrackets.Dom.Element MathElementFor(PeachBrackets.Dom.Document document, string tex, bool display)
        {
            var holder = HtmlDomParser.ParseFragment(TexToMathMl.Convert(tex.Trim(), display), document, [], declarativeShadowRoots: false);
            var math = holder.ChildNodes.OfType<PeachBrackets.Dom.Element>().First();
            math.ParentNode!.RemoveChild(math);
            return math;
        }

        private static void RewriteTextNode(PeachBrackets.Dom.Text textNode)
        {
            var text = textNode.Data;
            if (textNode.ParentNode is not { } parent || text.IndexOfAny(['\\', '$']) < 0)
                return;

            var position = 0;
            var consumed = 0;
            while (position < text.Length)
            {
                if (!TryFindFormula(text, position, out var start, out var end, out var tex, out var display))
                    break;

                if (start > consumed)
                    parent.InsertBefore(new PeachBrackets.Dom.Text(text[consumed..start]), textNode);

                parent.InsertBefore(MathElementFor(textNode.OwnerDocument!, tex, display), textNode);
                consumed = end;
                position = end;
            }

            if (consumed == 0)
                return;

            if (consumed >= text.Length)
                parent.RemoveChild(textNode);
            else
                textNode.Data = text[consumed..];
        }

        // "$5 or" - an amount of money: digits (with separators) and then white space or the end.
        private static bool StartsPrice(string text, int at)
        {
            if (!char.IsAsciiDigit(text[at]))
                return false;

            while (at < text.Length && (char.IsAsciiDigit(text[at]) || text[at] is '.' or ','))
                at++;

            return at >= text.Length || char.IsWhiteSpace(text[at]);
        }

        // The next formula at or after the position: its bounds in the text, the LaTeX inside, and whether it is a display formula.
        private static bool TryFindFormula(string text, int from, out int start, out int end, out string tex, out bool display)
        {
            start = end = 0;
            tex = string.Empty;
            display = false;
            for (var i = from; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length)
                {
                    if (text[i + 1] is '(' or '[')
                    {
                        var close = text[i + 1] == '(' ? "\\)" : "\\]";
                        var stop = text.IndexOf(close, i + 2, StringComparison.Ordinal);
                        if (stop > i + 2)
                        {
                            start = i;
                            end = stop + 2;
                            tex = text[(i + 2)..stop];
                            display = text[i + 1] == '[';
                            return true;
                        }
                    }

                    i++; // an escaped character (including \$) is not a delimiter
                    continue;
                }

                if (text[i] != '$')
                    continue;

                if (i + 1 < text.Length && text[i + 1] == '$')
                {
                    var stop = text.IndexOf("$$", i + 2, StringComparison.Ordinal);
                    if (stop > i + 2)
                    {
                        start = i;
                        end = stop + 2;
                        tex = text[(i + 2)..stop];
                        display = true;
                        return true;
                    }

                    i++;
                    continue;
                }

                // $x$: the opening one is followed by something that is not a space, the closing one is not preceded by a space and not followed by a digit (a price).
                if (i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && !StartsPrice(text, i + 1))
                {
                    for (var j = i + 1; j < text.Length; j++)
                    {
                        if (text[j] == '\\')
                        {
                            j++;
                            continue;
                        }

                        if (text[j] == '$' && j > i + 1 && !char.IsWhiteSpace(text[j - 1]) && !(j + 1 < text.Length && char.IsAsciiDigit(text[j + 1])))
                        {
                            start = i;
                            end = j + 1;
                            tex = text[(i + 1)..j];
                            return true;
                        }
                    }
                }
            }

            return false;
        }
    }
}
