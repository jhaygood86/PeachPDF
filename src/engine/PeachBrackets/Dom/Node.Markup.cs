using PeachBrackets.Html.Parse;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>What <see cref="Element.GetHtml(GetHtmlOptions)"/> writes besides the children: the shadow trees of descendants.</summary>
public readonly record struct GetHtmlOptions
{
    /// <summary>Whether the shadow trees that say they are serializable (<see cref="ShadowRoot.Serializable"/>) are written, as declarative shadow roots (<c>&lt;template shadowrootmode&gt;</c>).</summary>
    public bool SerializableShadowRoots { get; init; }

    /// <summary>Shadow roots to write whether or not they are serializable.</summary>
    public IReadOnlyList<ShadowRoot>? ShadowRoots { get; init; }
}

// The HTML Standard's DOM parsing and serialization (innerHTML, outerHTML, setHTMLUnsafe, getHTML, insertAdjacentHTML), on the DOM.
internal static class Markup
{
    internal static string Inner(Node node, GetHtmlOptions options = default)
    {
        var explicitRoots = options.ShadowRoots is { Count: > 0 } roots ? new HashSet<ShadowRoot>(roots) : null;
        if (!options.SerializableShadowRoots && explicitRoots is null)
        {
            return HtmlSerializer.SerializeChildren(node);
        }

        return HtmlSerializer.SerializeChildren(node, new HtmlSerializeOptions { SerializableShadowRoots = options.SerializableShadowRoots, ExplicitShadowRoots = explicitRoots });
    }

    /// <summary>Replaces the children of <paramref name="target"/> (the contents of a <c>template</c>) with what the markup makes.</summary>
    internal static void SetInner(Node target, string markup, bool declarativeShadowRoots)
    {
        ArgumentNullException.ThrowIfNull(markup);
        var holder = ParseInContext(target, markup, declarativeShadowRoots);

        // A template at the top of the markup that declares a shadow root is one of the element the markup is set on (the fragment parsing algorithm's context element).
        if (declarativeShadowRoots && target is Element host)
        {
            foreach (var template in holder.ChildNodes.OfType<Element>().Where(each => each.LocalName == "template").ToArray())
            {
                HtmlDomParser.TryAttachDeclarativeShadowRoot(host, template, holder);
            }
        }

        ((target as Element)?.Content ?? target).ReplaceAllChildren([.. holder.ChildNodes]);
    }

    /// <summary>Replaces <paramref name="element"/> with what the markup makes (<c>outerHTML</c>).</summary>
    internal static void SetOuter(Element element, string markup)
    {
        ArgumentNullException.ThrowIfNull(markup);
        if (element.ParentNode is not { } parent)
        {
            return;
        }

        if (parent is Document)
        {
            throw new DomException(DomException.NoModificationAllowedError, "The element's parent is a document.");
        }

        var fragment = (element.OwnerDocument ?? throw new InvalidOperationException("The element has no document.")).CreateDocumentFragment();
        foreach (var child in ParseInContext(parent, markup, declarativeShadowRoots: false).ChildNodes.ToArray())
        {
            fragment.AppendChild(child);
        }

        parent.ReplaceChild(fragment, element);
    }

    /// <summary>A holder, not in the tree, of the nodes that markup makes when it goes into <paramref name="context"/>.</summary>
    internal static Node ParseInContext(Node context, string markup, bool declarativeShadowRoots)
    {
        var name = (context as Element)?.LocalName.ToLowerInvariant();
        var chain = InMathMl(context)
            ? (name is "mi" or "mo" or "mn" or "ms" or "mtext" ? new[] { "math", name } : ["math"])
            : name switch
            {
                "tr" => new[] { "table", "tbody", "tr" },
                "tbody" or "thead" or "tfoot" => new[] { "table", name },
                "table" => new[] { "table" },
                "colgroup" => new[] { "table", "colgroup" },
                "select" => new[] { "select" },
                "optgroup" => new[] { "select", "optgroup" },
                _ => [],
            };

        var owner = (context as Document) ?? context.OwnerDocument ?? throw new InvalidOperationException("The node has no document.");
        return MarkScriptsStarted(HtmlDomParser.ParseFragment(markup, owner, chain, declarativeShadowRoots));
    }

    // Markup parsed for a math element, or one inside it, is MathML, where an element may close itself (<mspace/>).
    private static bool InMathMl(Node node)
    {
        for (var current = node; current is not null; current = current.ParentNode)
        {
            if (current is Element element && element.LocalName.Equals("math", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // The fragment parsing algorithm sets "already started" on the scripts it makes, so markup given to innerHTML never runs a script.
    private static Node MarkScriptsStarted(Node root)
    {
        foreach (var child in root.ChildNodes)
        {
            if (child is Element element)
            {
                if (element.LocalName.Equals("script", StringComparison.OrdinalIgnoreCase))
                {
                    element.ScriptAlreadyStarted = true;
                }

                MarkScriptsStarted(element);
            }
        }

        return root;
    }

    /// <summary>Puts the markup at <paramref name="position"/> (<c>beforebegin</c>, <c>afterbegin</c>, <c>beforeend</c>, <c>afterend</c>) of <paramref name="element"/>.</summary>
    internal static void InsertAdjacent(Element element, string position, string markup)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(markup);
        var outside = position.Equals("beforebegin", StringComparison.OrdinalIgnoreCase) || position.Equals("afterend", StringComparison.OrdinalIgnoreCase);
        var context = outside ? element.ParentNode : element;
        if (context is null or Document && outside)
        {
            throw new DomException(context is null ? DomException.NoModificationAllowedError : DomException.NoModificationAllowedError, "The element has no parent element to put the markup in.");
        }

        var fragment = element.OwnerDocument!.CreateDocumentFragment();
        foreach (var child in ParseInContext(context!, markup, declarativeShadowRoots: false).ChildNodes.ToArray())
        {
            fragment.AppendChild(child);
        }

        if (position.Equals("beforebegin", StringComparison.OrdinalIgnoreCase))
        {
            element.ParentNode!.InsertBefore(fragment, element);
        }
        else if (position.Equals("afterbegin", StringComparison.OrdinalIgnoreCase))
        {
            element.InsertBefore(fragment, element.FirstChild);
        }
        else if (position.Equals("beforeend", StringComparison.OrdinalIgnoreCase))
        {
            element.AppendChild(fragment);
        }
        else if (position.Equals("afterend", StringComparison.OrdinalIgnoreCase))
        {
            element.ParentNode!.InsertBefore(fragment, element.NextSibling);
        }
        else
        {
            throw new DomException(DomException.SyntaxError, $"'{position}' is not one of beforebegin, afterbegin, beforeend and afterend.");
        }
    }
}

public partial class Element
{
    /// <summary>The markup of the element's children. Setting it parses the markup (as for this element) and replaces the children (the contents of a <c>template</c>) with what it makes.</summary>
    public string InnerHtml
    {
        get => Markup.Inner(this);
        set => Markup.SetInner(this, value, declarativeShadowRoots: false);
    }

    /// <summary>The markup of the element and its children. Setting it replaces the element with what the markup makes.</summary>
    /// <exception cref="DomException">the parent is a document (<see cref="DomException.NoModificationAllowedError"/>)</exception>
    public string OuterHtml
    {
        get => HtmlSerializer.SerializeNode(this);
        set => Markup.SetOuter(this, value);
    }

    /// <summary>
    /// Replaces the children with what the markup makes, as <see cref="InnerHtml"/> does, except that a <c>template</c> with a <c>shadowrootmode</c> attribute makes a shadow
    /// root of its parent (the standard's <c>setHTMLUnsafe</c>).
    /// </summary>
    /// <param name="markup">the markup</param>
    public void SetHtmlUnsafe(string markup) => Markup.SetInner(this, markup, declarativeShadowRoots: true);

    /// <summary>The markup of the element's children, with the shadow trees of descendants written as declarative shadow roots as <paramref name="options"/> says.</summary>
    /// <param name="options">which shadow trees are written</param>
    public string GetHtml(GetHtmlOptions options = default) => Markup.Inner(this, options);

    /// <summary>Parses the markup (as for this element, or its parent for the outer positions) and puts what it makes at the position.</summary>
    /// <param name="position"><c>beforebegin</c>, <c>afterbegin</c>, <c>beforeend</c> or <c>afterend</c></param>
    /// <param name="markup">the markup</param>
    /// <exception cref="DomException">the position is not one of those (<see cref="DomException.SyntaxError"/>), or an outer position has no parent element (<see cref="DomException.NoModificationAllowedError"/>)</exception>
    public void InsertAdjacentHtml(string position, string markup) => Markup.InsertAdjacent(this, position, markup);
}

public sealed partial class ShadowRoot
{
    /// <summary>The markup of the shadow tree. Setting it parses the markup and replaces the tree's children with what it makes.</summary>
    public string InnerHtml
    {
        get => Markup.Inner(this);
        set => Markup.SetInner(this, value, declarativeShadowRoots: false);
    }

    /// <summary>As <see cref="Element.SetHtmlUnsafe(string)"/>, for the shadow tree.</summary>
    /// <param name="markup">the markup</param>
    public void SetHtmlUnsafe(string markup) => Markup.SetInner(this, markup, declarativeShadowRoots: true);

    /// <summary>As <see cref="Element.GetHtml(GetHtmlOptions)"/>, for the shadow tree.</summary>
    /// <param name="options">which shadow trees are written</param>
    public string GetHtml(GetHtmlOptions options = default) => Markup.Inner(this, options);
}

public sealed partial class Document
{
    /// <summary>Parses markup as a document (the standard's <c>Document.parseHTMLUnsafe</c>): a <c>template</c> with a <c>shadowrootmode</c> attribute makes a shadow root of its parent.</summary>
    /// <param name="markup">the markup</param>
    /// <returns>the document</returns>
    public static Document ParseHtmlUnsafe(string markup)
    {
        ArgumentNullException.ThrowIfNull(markup);
        return HtmlDomParser.ParseDocument(markup, scripting: false, allowDeclarativeShadowRoots: true);
    }

    /// <summary>
    /// Parses markup into a holder that is in no tree, as the parser parses what goes into <paramref name="context"/> (the markup of <c>innerHTML</c> and <c>insertAdjacentHTML</c>): a <c>td</c> is kept
    /// in a <c>tr</c>, and in MathML an element that closes itself is closed. With no context the markup is parsed as the body of a page.
    /// </summary>
    /// <param name="markup">the markup</param>
    /// <param name="context">the node the nodes are to go into or next to, or null</param>
    /// <param name="declarativeShadowRoots">whether a <c>template</c> with a <c>shadowrootmode</c> attribute makes a shadow root of its parent</param>
    /// <returns>the holder</returns>
    public DocumentFragment ParseFragment(string markup, Node? context = null, bool declarativeShadowRoots = false)
    {
        ArgumentNullException.ThrowIfNull(markup);
        var holder = context is null ? HtmlDomParser.ParseFragment(markup, this, [], declarativeShadowRoots) : Markup.ParseInContext(context, markup, declarativeShadowRoots);
        if (holder is DocumentFragment fragment)
        {
            return fragment;
        }

        var wrapped = CreateDocumentFragment();
        foreach (var child in holder.ChildNodes.ToArray())
        {
            wrapped.AppendChild(child);
        }

        return wrapped;
    }
}
