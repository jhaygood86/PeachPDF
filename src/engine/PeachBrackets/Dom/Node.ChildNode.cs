using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

// ParentNode (append, prepend, replaceChildren) and ChildNode (before, after, replaceWith) of the DOM Standard, taking nodes. (A string is a text node the caller makes with
// Document.CreateTextNode.)
internal static class ParentAndChildNode
{
    /// <summary>"Convert nodes into a node": the one node, or a fragment that holds them all.</summary>
    internal static Node Convert(Document document, IReadOnlyList<Node> nodes)
    {
        if (nodes.Count == 1)
        {
            return nodes[0];
        }

        var fragment = document.CreateDocumentFragment();
        foreach (var node in nodes)
        {
            fragment.AppendChild(node);
        }

        return fragment;
    }

    internal static Document DocumentOf(Node node) => node as Document ?? node.OwnerDocument ?? throw new InvalidOperationException("The node has no document.");

    internal static void Append(Node parent, Node[] nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (nodes.Length > 0)
        {
            parent.AppendChild(Convert(DocumentOf(parent), nodes));
        }
    }

    internal static void Prepend(Node parent, Node[] nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (nodes.Length > 0)
        {
            parent.InsertBefore(Convert(DocumentOf(parent), nodes), parent.FirstChild);
        }
    }

    /// <summary>"Replace all": takes out the children and puts the nodes (what a fragment holds, for a fragment) in their place as one change.</summary>
    internal static void ReplaceChildren(Node parent, Node[] nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var added = new List<Node>();
        foreach (var node in nodes)
        {
            if (node is Document or DocumentType && parent is not Document || node is Document)
            {
                throw new DomException(DomException.HierarchyRequestError, "The node cannot be a child of this one.");
            }

            if (node.Contains(parent))
            {
                throw new DomException(DomException.HierarchyRequestError, "The new child contains the parent.");
            }

            if (node is DocumentFragment fragment)
            {
                added.AddRange(fragment.ChildNodes);
            }
            else
            {
                added.Add(node);
            }
        }

        if (parent is Document)
        {
            var elements = added.Count(node => node is Element);
            var doctype = added.FindIndex(node => node is DocumentType);
            if (elements > 1 || added.Any(node => node is Text { NodeType: NodeType.Text }) || (doctype >= 0 && added.FindIndex(node => node is Element) is var first and >= 0 && first < doctype))
            {
                throw new DomException(DomException.HierarchyRequestError, "A document holds at most one element, no text, and its document type before the element.");
            }
        }

        foreach (var node in nodes.OfType<DocumentFragment>())
        {
            foreach (var child in node.ChildNodes.ToArray())
            {
                node.DetachQuietly(child);
            }
        }

        parent.ReplaceAllChildren(added);
    }

    // The first sibling in the direction that is not one of the nodes being inserted: where the nodes go, so that inserting a node next to itself is a move.
    private static Node? Viable(Node start, Func<Node, Node?> step, Node[] nodes)
    {
        for (var sibling = step(start); sibling is not null; sibling = step(sibling))
        {
            if (!nodes.Contains(sibling))
            {
                return sibling;
            }
        }

        return null;
    }

    internal static void Before(Node self, Node[] nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (self.ParentNode is not { } parent || nodes.Length == 0)
        {
            return;
        }

        var previous = Viable(self, node => node.PreviousSibling, nodes);
        var node = Convert(DocumentOf(parent), nodes);
        parent.InsertBefore(node, previous is null ? parent.FirstChild : previous.NextSibling);
    }

    internal static void After(Node self, Node[] nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (self.ParentNode is not { } parent || nodes.Length == 0)
        {
            return;
        }

        var next = Viable(self, node => node.NextSibling, nodes);
        parent.InsertBefore(Convert(DocumentOf(parent), nodes), next);
    }

    internal static void ReplaceWith(Node self, Node[] nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (self.ParentNode is not { } parent)
        {
            return;
        }

        var next = Viable(self, node => node.NextSibling, nodes);
        var node = nodes.Length == 0 ? null : Convert(DocumentOf(parent), nodes);
        if (node is null)
        {
            parent.RemoveChild(self);
        }
        else if (ReferenceEquals(self.ParentNode, parent))
        {
            parent.ReplaceChild(node, self);
        }
        else
        {
            parent.InsertBefore(node, next);
        }
    }
}

public partial class Element
{
    /// <summary>Inserts the nodes after the last child (a node in the tree is moved).</summary>
    /// <param name="nodes">the nodes</param>
    public void Append(params Node[] nodes) => ParentAndChildNode.Append(this, nodes);

    /// <summary>Inserts the nodes before the first child.</summary>
    /// <param name="nodes">the nodes</param>
    public void Prepend(params Node[] nodes) => ParentAndChildNode.Prepend(this, nodes);

    /// <summary>Replaces every child with the nodes, as one change.</summary>
    /// <param name="nodes">the nodes</param>
    public void ReplaceChildren(params Node[] nodes) => ParentAndChildNode.ReplaceChildren(this, nodes);

    /// <summary>Inserts the nodes before this element in its parent; nothing happens for an element with no parent.</summary>
    /// <param name="nodes">the nodes</param>
    public void Before(params Node[] nodes) => ParentAndChildNode.Before(this, nodes);

    /// <summary>Inserts the nodes after this element in its parent; nothing happens for an element with no parent.</summary>
    /// <param name="nodes">the nodes</param>
    public void After(params Node[] nodes) => ParentAndChildNode.After(this, nodes);

    /// <summary>Replaces this element in its parent with the nodes (with none, takes it out); nothing happens for an element with no parent.</summary>
    /// <param name="nodes">the nodes</param>
    public void ReplaceWith(params Node[] nodes) => ParentAndChildNode.ReplaceWith(this, nodes);
}

public partial class DocumentFragment
{
    /// <summary>Inserts the nodes after the last child (a node in the tree is moved).</summary>
    /// <param name="nodes">the nodes</param>
    public void Append(params Node[] nodes) => ParentAndChildNode.Append(this, nodes);

    /// <summary>Inserts the nodes before the first child.</summary>
    /// <param name="nodes">the nodes</param>
    public void Prepend(params Node[] nodes) => ParentAndChildNode.Prepend(this, nodes);

    /// <summary>Replaces every child with the nodes, as one change.</summary>
    /// <param name="nodes">the nodes</param>
    public void ReplaceChildren(params Node[] nodes) => ParentAndChildNode.ReplaceChildren(this, nodes);
}

public sealed partial class Document
{
    /// <summary>Inserts the nodes after the last child (a node in the tree is moved).</summary>
    /// <param name="nodes">the nodes</param>
    public void Append(params Node[] nodes) => ParentAndChildNode.Append(this, nodes);

    /// <summary>Inserts the nodes before the first child.</summary>
    /// <param name="nodes">the nodes</param>
    public void Prepend(params Node[] nodes) => ParentAndChildNode.Prepend(this, nodes);

    /// <summary>Replaces every child with the nodes, as one change; a document holds at most one element, no text, and its document type before the element.</summary>
    /// <param name="nodes">the nodes</param>
    public void ReplaceChildren(params Node[] nodes) => ParentAndChildNode.ReplaceChildren(this, nodes);

    /// <summary>The elements of the document, in tree order, that have all of the given classes.</summary>
    /// <param name="classNames">the class names, separated by white space</param>
    public IReadOnlyList<Element> GetElementsByClassName(string classNames)
    {
        ArgumentNullException.ThrowIfNull(classNames);
        if (DocumentElement is not { } root)
        {
            return [];
        }

        var wanted = classNames.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (wanted.Length == 0)
        {
            return [];
        }

        bool Has(Element element) => wanted.All(name => element.ClassName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(name, StringComparer.Ordinal));
        return [.. new[] { root }.Concat(root.DescendantElements()).Where(Has)];
    }

    /// <summary>
    /// The text of the first <c>title</c> element, with white space stripped and collapsed. Setting it changes that element's text, or, when the document has none, puts a new one
    /// in the <c>head</c> (nothing happens when there is no <c>head</c> either).
    /// </summary>
    public string Title
    {
        get
        {
            var title = TitleElement();
            return title is null ? string.Empty : string.Join(' ', (title.TextContent ?? string.Empty).Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries));
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var title = TitleElement();
            if (title is null)
            {
                if (Head is not { } head)
                {
                    return;
                }

                title = CreateElement("title");
                head.AppendChild(title);
            }

            title.TextContent = value;
        }
    }

    private Element? TitleElement() =>
        DocumentElement is { } root ? new[] { root }.Concat(root.DescendantElements()).FirstOrDefault(element => element.LocalName == "title") : null;
}

public abstract partial class CharacterData
{
    /// <summary>Inserts the nodes before this node in its parent; nothing happens for a node with no parent.</summary>
    /// <param name="nodes">the nodes</param>
    public void Before(params Node[] nodes) => ParentAndChildNode.Before(this, nodes);

    /// <summary>Inserts the nodes after this node in its parent; nothing happens for a node with no parent.</summary>
    /// <param name="nodes">the nodes</param>
    public void After(params Node[] nodes) => ParentAndChildNode.After(this, nodes);

    /// <summary>Replaces this node in its parent with the nodes (with none, takes it out); nothing happens for a node with no parent.</summary>
    /// <param name="nodes">the nodes</param>
    public void ReplaceWith(params Node[] nodes) => ParentAndChildNode.ReplaceWith(this, nodes);
}

public sealed partial class DocumentType
{
    /// <summary>Inserts the nodes before this node in its parent; nothing happens for a node with no parent.</summary>
    /// <param name="nodes">the nodes</param>
    public void Before(params Node[] nodes) => ParentAndChildNode.Before(this, nodes);

    /// <summary>Inserts the nodes after this node in its parent; nothing happens for a node with no parent.</summary>
    /// <param name="nodes">the nodes</param>
    public void After(params Node[] nodes) => ParentAndChildNode.After(this, nodes);

    /// <summary>Replaces this node in its parent with the nodes (with none, takes it out); nothing happens for a node with no parent.</summary>
    /// <param name="nodes">the nodes</param>
    public void ReplaceWith(params Node[] nodes) => ParentAndChildNode.ReplaceWith(this, nodes);
}
