using PeachBrackets.Dom;
using PeachBrackets.Html.Dom;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Html.Parse;

/// <summary>
/// Gives the boxes a parser made of its own (the XML parser of an XHTML document, the HTML parser a scripted page falls back to) the elements of a DOM: each box that
/// stands for an element of the source holds one in <see cref="HtmlTag.Node"/>, as the boxes made from a DOM do. The same markup parsed again makes the same boxes in
/// the same order, so a load that follows binds them to the elements the first one made, and an element is the same one across loads.
/// </summary>
internal sealed class ElementBinder
{
    private const string XhtmlNamespace = "http://www.w3.org/1999/xhtml";
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string MathNamespace = "http://www.w3.org/1998/Math/MathML";

    private readonly List<(Element Element, string Name)> _elements = [];

    /// <summary>Makes a binder that binds to the elements of a DOM that exists already (the one a page's scripts ran over) if the boxes are of the same shape, and makes its own otherwise.</summary>
    /// <param name="seed">the DOM the boxes are bound to when they match it, or null</param>
    public ElementBinder(Document? seed = null)
    {
        if (seed is not null)
        {
            foreach (var element in InOrder(seed))
                _elements.Add((element, element.LocalName));
        }
    }

    // An element, then the elements of its shadow tree, then its light children: the order the boxes of a parse are in.
    private static IEnumerable<Element> InOrder(Node node)
    {
        var children = node is Element { AttachedShadowRoot: { } shadow } ? [.. shadow.ChildNodes, .. node.ChildNodes] : node.ChildNodes.ToArray();
        foreach (var child in children)
        {
            if (child is not Element element)
                continue;

            yield return element;
            foreach (var inner in InOrder(element))
                yield return inner;
        }
    }

    /// <summary>The document the elements are in.</summary>
    public Document Document { get; } = new();

    /// <summary>Binds the boxes of a tree the parser has just made, in document order, to the elements this binder holds; makes the elements the first time.</summary>
    /// <param name="root">the root box the parser returned</param>
    public void Bind(CssBox root)
    {
        if (_elements.Count == 0)
        {
            Make(root, Document);
            return;
        }

        var index = 0;
        if (!Rebind(root, ref index) || index != _elements.Count)
        {
            // Not the tree the elements were made of (the parser is not deterministic for this source): start again, so no element is bound to another one's box.
            _elements.Clear();
            while (Document.FirstChild is { } child)
                Document.RemoveChild(child);
            Make(root, Document);
        }
    }

    private bool Rebind(CssBox box, ref int index)
    {
        if (box.HtmlTag is { } tag)
        {
            if (index >= _elements.Count || !string.Equals(_elements[index].Name, tag.Name, StringComparison.Ordinal))
                return false;

            tag.Node = _elements[index++].Element;
        }

        foreach (var child in box.Boxes)
        {
            if (!Rebind(child, ref index))
                return false;
        }

        return true;
    }

    private void Make(CssBox box, Node parent)
    {
        var next = parent;
        if (box.HtmlTag is { } tag)
        {
            var element = Create(tag, parent);
            tag.Node = element;
            _elements.Add((element, tag.Name));
            parent.AppendChild(element);
            next = element;
        }

        foreach (var child in box.Boxes)
            Make(child, next);
    }

    private Element Create(HtmlTag tag, Node parent)
    {
        var parentNamespace = (parent as Element)?.NamespaceURI;
        var ns = tag.Name switch
        {
            "svg" => SvgNamespace,
            "math" => MathNamespace,
            _ when parentNamespace is SvgNamespace or MathNamespace && (parent as Element)?.LocalName != "foreignObject" => parentNamespace,
            _ => XhtmlNamespace,
        };

        Element element;
        try
        {
            element = Document.CreateElementNS(ns, tag.Name);
        }
        catch (DomException)
        {
            // A name the DOM does not accept (the box parser takes more than the DOM does) stands for the element as an unknown one.
            element = Document.CreateElementNS(ns, "x-unknown");
        }

        if (tag.Attributes is { } attributes)
        {
            foreach (var (name, value) in attributes)
            {
                try
                {
                    element.SetAttribute(name, value);
                }
                catch (DomException)
                {
                    // An attribute name the DOM does not accept is left out of it; the box still holds it.
                }
            }
        }

        return element;
    }
}
