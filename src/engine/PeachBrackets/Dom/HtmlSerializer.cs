using System;
using System.Collections.Frozen;
using System.Text;

namespace PeachBrackets.Dom;

/// <summary>
/// Writes a node or the children of a node as HTML (the HTML Standard's "serialize a node"): what <c>innerHTML</c> and <c>outerHTML</c> answer. Shadow
/// trees are written only when <c>shadowRoots</c> asks for them, as a <c>template</c> in front of the host's children.
/// </summary>
internal static class HtmlSerializer
{
    // Elements whose text is not markup: it is written as it is, not escaped (<noscript> too, for a document that runs scripts).
    private static readonly FrozenSet<string> RawText = new[] { "script", "style", "xmp", "iframe", "noembed", "noframes", "plaintext", "noscript" }
        .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> Void = new[]
    {
        "area", "base", "basefont", "bgsound", "br", "col", "embed", "frame", "hr", "img", "input", "keygen", "link", "meta", "param", "source", "track", "wbr",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The markup of the children of <paramref name="node"/> (the shadow root before them, when asked for).</summary>
    /// <param name="node">the node whose content is written</param>
    /// <param name="shadowRoots">whether a shadow root of an element is written, as a template</param>
    /// <returns>the HTML</returns>
    public static string SerializeChildren(Node node, bool shadowRoots = false)
    {
        var text = new StringBuilder();
        WriteContent(node, text, shadowRoots);
        return text.ToString();
    }

    /// <summary>The markup of <paramref name="node"/> itself and what is in it.</summary>
    /// <param name="node">the node to write</param>
    /// <param name="shadowRoots">whether a shadow root of an element is written, as a template</param>
    /// <returns>the HTML</returns>
    public static string SerializeNode(Node node, bool shadowRoots = false)
    {
        var text = new StringBuilder();
        Write(node, text, shadowRoots);
        return text.ToString();
    }

    private static void WriteContent(Node node, StringBuilder text, bool shadowRoots)
    {
        if (shadowRoots && node is Element { AttachedShadowRoot: { } shadow })
        {
            text.Append("<template shadowrootmode=\"").Append(shadow.Mode == ShadowRootMode.Open ? "open" : "closed").Append('"');
            if (shadow.DelegatesFocus)
            {
                text.Append(" shadowrootdelegatesfocus=\"\"");
            }

            if (shadow.Serializable)
            {
                text.Append(" shadowrootserializable=\"\"");
            }

            if (shadow.Clonable)
            {
                text.Append(" shadowrootclonable=\"\"");
            }

            if (shadow.SlotAssignment == SlotAssignmentMode.Manual)
            {
                text.Append(" shadowrootslotassignment=\"manual\"");
            }

            text.Append('>');
            WriteChildren(shadow, text, shadowRoots);
            text.Append("</template>");
        }

        WriteChildren(node is Element { Content: { } content } ? content : node, text, shadowRoots);
    }

    private static void WriteChildren(Node node, StringBuilder text, bool shadowRoots)
    {
        foreach (var child in node.ChildNodes)
        {
            Write(child, text, shadowRoots);
        }
    }

    private static void Write(Node node, StringBuilder text, bool shadowRoots)
    {
        switch (node)
        {
            case Element element:
                WriteElement(element, text, shadowRoots);
                break;
            case Text data:
                if (data.ParentNode is Element { IsHtmlElement: true } owner && RawText.Contains(owner.LocalName))
                {
                    text.Append(data.Data);
                }
                else
                {
                    Escape(data.Data, text, attribute: false);
                }

                break;
            case Comment comment:
                text.Append("<!--").Append(comment.Data).Append("-->");
                break;
            case ProcessingInstruction instruction:
                text.Append("<?").Append(instruction.Target).Append(' ').Append(instruction.Data).Append('>');
                break;
            case DocumentType type:
                text.Append("<!DOCTYPE ").Append(type.Name);
                if (type.PublicId.Length > 0)
                {
                    text.Append(" PUBLIC \"").Append(type.PublicId).Append("\" \"").Append(type.SystemId).Append('"');
                }
                else if (type.SystemId.Length > 0)
                {
                    text.Append(" SYSTEM \"").Append(type.SystemId).Append('"');
                }

                text.Append('>');
                break;
            case DocumentFragment or Document:
                WriteChildren(node, text, shadowRoots);
                break;
        }
    }

    private static void WriteElement(Element element, StringBuilder text, bool shadowRoots)
    {
        text.Append('<').Append(element.LocalName);
        foreach (var attribute in element.Attributes)
        {
            text.Append(' ').Append(attribute.Name).Append("=\"");
            Escape(attribute.Value, text, attribute: true);
            text.Append('"');
        }

        text.Append('>');

        // Only an HTML element can be void: a foreign element (<mspace/>, <path/>) still gets its end tag, or the markup read back would nest what follows.
        if (element.IsHtmlElement && Void.Contains(element.LocalName))
        {
            return;
        }

        // A line break straight after <pre>, <textarea> and <listing> is dropped by the parser, so one the text starts with has to be doubled.
        if (element.IsHtmlElement && element.LocalName is "pre" or "textarea" or "listing"
            && (element.Content ?? (Node)element).FirstChild is Text { Data: [ '\n', ..] })
        {
            text.Append('\n');
        }

        WriteContent(element, text, shadowRoots);
        text.Append("</").Append(element.LocalName).Append('>');
    }

    private static void Escape(string value, StringBuilder text, bool attribute)
    {
        foreach (var c in value)
        {
            switch (c)
            {
                case '&': text.Append("&amp;"); break;
                case ' ': text.Append("&nbsp;"); break;
                case '<' when !attribute: text.Append("&lt;"); break;
                case '>' when !attribute: text.Append("&gt;"); break;
                case '"' when attribute: text.Append("&quot;"); break;
                default: text.Append(c); break;
            }
        }
    }
}
