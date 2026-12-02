using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using System.Collections.Generic;
using System.Text;

namespace PeachBrackets.Engine.Tests.TestSupport
{
    /// <summary>What a tree of boxes holds that the cascade and layout read, one line per box: the class, the tag and its attributes, the text, and whether it is foreign content.</summary>
    internal static class BoxTreeDump
    {
        /// <param name="root">the root box</param>
        /// <param name="mode">the document's mode</param>
        /// <param name="relaxed">whether to leave out what the two parsers of the same page legitimately say differently: runs of text boxes side by side are one line (the box parser cuts a
        /// run of raw text, a script's, where the tokenizer did; a DOM has one node), attribute names are lowercase (the box parser kept the case an HTML attribute was written in; the DOM has the
        /// standard's), and what a template holds is not listed (it is not displayed, and only the box parser attaches a declarative shadow root inside it)</param>
        public static string Of(CssBox root, DocumentMode mode, bool relaxed = false)
        {
            var sb = new StringBuilder().Append("mode=").Append(mode).Append('\n');
            Append(root, sb, 0, relaxed);
            return sb.ToString();
        }

        private static void AppendChildren(IReadOnlyList<CssBox> children, StringBuilder sb, int depth, bool relaxed)
        {
            for (var i = 0; i < children.Count; i++)
            {
                if (relaxed && IsPlainText(children[i]))
                {
                    var text = new StringBuilder(children[i].Text);
                    while (i + 1 < children.Count && IsPlainText(children[i + 1])) text.Append(children[++i].Text);

                    sb.Append(' ', depth * 2).Append("CssBox text=\"").Append(text).Append("\" foreign=").Append(children[i].IsWithinForeignContent).Append(" shadow=False\n");
                    continue;
                }

                Append(children[i], sb, depth, relaxed);
            }
        }

        private static bool IsPlainText(CssBox box) =>
            box is { HtmlTag: null, Text: not null, ForeignText: null, ShadowRoot: null } && box.GetType() == typeof(CssBox) && box.Boxes.Count == 0;

        private static void Append(CssBox box, StringBuilder sb, int depth, bool relaxed)
        {
            sb.Append(' ', depth * 2).Append(box.GetType().Name);
            if (box.HtmlTag is { } tag)
            {
                sb.Append(" <").Append(tag.Name);
                if (tag.Attributes is { } attributes)
                {
                    foreach (var (name, value) in attributes)
                        sb.Append(' ').Append(relaxed ? name.ToLowerInvariant() : name).Append("=\"").Append(value).Append('"');
                }

                sb.Append('>');
            }

            if (box.Text is not null) sb.Append(" text=\"").Append(box.Text).Append('"');
            if (box.ForeignText is not null) sb.Append(" foreignText=\"").Append(box.ForeignText).Append('"');
            sb.Append(" foreign=").Append(box.IsWithinForeignContent);
            sb.Append(" shadow=").Append(box.ShadowRoot is not null).Append('\n');

            if (relaxed && box.HtmlTag is { Name: "template" }) return;

            AppendChildren(box.Boxes, sb, depth + 1, relaxed);

            if (box.ShadowRoot is { } shadow)
            {
                sb.Append(' ', depth * 2).Append("#shadow-root\n");
                AppendChildren(shadow.Root.Boxes, sb, depth + 1, relaxed);
            }
        }
    }
}
