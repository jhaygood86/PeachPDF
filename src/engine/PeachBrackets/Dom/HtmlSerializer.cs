using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PeachBrackets.Dom;

/// <summary>What an <see cref="HtmlSerializer"/> writes besides the nodes themselves.</summary>
internal sealed class HtmlSerializeOptions
{
    /// <summary>Whether every shadow root is written, as a <c>template</c> in front of its host's children.</summary>
    public bool AllShadowRoots { get; init; }

    /// <summary>Whether the shadow roots that say they are serializable are written.</summary>
    public bool SerializableShadowRoots { get; init; }

    /// <summary>Shadow roots to write whether or not they are serializable.</summary>
    public HashSet<ShadowRoot>? ExplicitShadowRoots { get; init; }

    /// <summary>Where the player of a media element is, for the elements that are playing: their <c>src</c> gets a media fragment (<c>#t=seconds</c>).</summary>
    public Func<Element, TimeSpan?>? PositionOf { get; init; }

    /// <summary>The size of a <c>canvas</c> that stands in for an OffscreenCanvas, whatever its <c>width</c> and <c>height</c> attributes say.</summary>
    public Func<Element, (double Width, double Height)?>? SizeOf { get; init; }

    /// <summary>Whether <paramref name="root"/> is written.</summary>
    public bool Writes(ShadowRoot root) => AllShadowRoots || (SerializableShadowRoots && root.Serializable) || ExplicitShadowRoots?.Contains(root) == true;

    internal bool WritesAnyShadowRoot => AllShadowRoots || SerializableShadowRoots || ExplicitShadowRoots is { Count: > 0 };
}

/// <summary>
/// Writes a node or the children of a node as HTML (the HTML Standard's "serialize a node"): what <c>innerHTML</c> and <c>outerHTML</c> answer.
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

    private static readonly HtmlSerializeOptions Plain = new();

    private static readonly HtmlSerializeOptions Shadowed = new() { AllShadowRoots = true };

    /// <summary>The markup of the children of <paramref name="node"/> (the shadow root before them, when asked for).</summary>
    /// <param name="node">the node whose content is written</param>
    /// <param name="shadowRoots">whether a shadow root of an element is written, as a template</param>
    /// <returns>the HTML</returns>
    public static string SerializeChildren(Node node, bool shadowRoots = false) => SerializeChildren(node, shadowRoots ? Shadowed : Plain);

    /// <summary>The markup of the children of <paramref name="node"/>, with what <paramref name="options"/> asks for.</summary>
    /// <param name="node">the node whose content is written</param>
    /// <param name="options">what else to write</param>
    /// <returns>the HTML</returns>
    public static string SerializeChildren(Node node, HtmlSerializeOptions options)
    {
        var text = new StringBuilder();
        WriteContent(node, text, options);
        return text.ToString();
    }

    /// <summary>The markup of <paramref name="node"/> itself and what is in it.</summary>
    /// <param name="node">the node to write</param>
    /// <param name="shadowRoots">whether a shadow root of an element is written, as a template</param>
    /// <returns>the HTML</returns>
    public static string SerializeNode(Node node, bool shadowRoots = false) => SerializeNode(node, shadowRoots ? Shadowed : Plain);

    /// <summary>The markup of <paramref name="node"/> itself and what is in it, with what <paramref name="options"/> asks for.</summary>
    /// <param name="node">the node to write</param>
    /// <param name="options">what else to write</param>
    /// <returns>the HTML</returns>
    public static string SerializeNode(Node node, HtmlSerializeOptions options)
    {
        var text = new StringBuilder();
        Write(node, text, options);
        return text.ToString();
    }

    private static void WriteContent(Node node, StringBuilder text, HtmlSerializeOptions options)
    {
        if (options.WritesAnyShadowRoot && node is Element { AttachedShadowRoot: { } shadow } && options.Writes(shadow))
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
            WriteChildren(shadow, text, options);
            text.Append("</template>");
        }

        WriteChildren(node is Element { Content: { } content } ? content : node, text, options);
    }

    private static void WriteChildren(Node node, StringBuilder text, HtmlSerializeOptions options)
    {
        foreach (var child in node.ChildNodes)
        {
            Write(child, text, options);
        }
    }

    private static void Write(Node node, StringBuilder text, HtmlSerializeOptions options)
    {
        switch (node)
        {
            case Element element:
                WriteElement(element, text, options);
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
                WriteChildren(node, text, options);
                break;
        }
    }

    private static void WriteElement(Element element, StringBuilder text, HtmlSerializeOptions options)
    {
        text.Append('<').Append(element.LocalName);
        var isCanvas = options.SizeOf is not null && element is { IsHtmlElement: true, LocalName: "canvas" };
        var canvasSize = isCanvas ? options.SizeOf!(element) : null;
        foreach (var attribute in element.Attributes)
        {
            text.Append(' ').Append(attribute.Name).Append("=\"");
            if (canvasSize is { } size && attribute.Name.Equals("width", StringComparison.OrdinalIgnoreCase))
            {
                text.Append(size.Width.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
            }
            else if (canvasSize is { } sized && attribute.Name.Equals("height", StringComparison.OrdinalIgnoreCase))
            {
                text.Append(sized.Height.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
            }
            else if (MediaFragment(element, attribute.Name, options) is { } fragment)
            {
                var hash = attribute.Value.IndexOf('#', StringComparison.Ordinal);
                Escape(hash >= 0 ? attribute.Value[..hash] : attribute.Value, text, attribute: true);
                text.Append(fragment);
            }
            else
            {
                Escape(attribute.Value, text, attribute: true);
            }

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

        WriteContent(element, text, options);
        text.Append("</").Append(element.LocalName).Append('>');
    }

    // The fragment a media resource of this element is given, or null.
    private static string? MediaFragment(Element element, string attribute, HtmlSerializeOptions options)
    {
        if (options.PositionOf is not { } positionOf || !string.Equals(attribute, "src", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var media = element is { IsHtmlElement: true, LocalName: "video" } ? element
            : element is { IsHtmlElement: true, LocalName: "source" } && element.ParentNode is Element { IsHtmlElement: true, LocalName: "video" } owner ? owner
            : null;
        return media is not null && positionOf(media) is { } position
            ? "#t=" + position.TotalSeconds.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)
            : null;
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
