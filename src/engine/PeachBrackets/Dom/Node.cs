using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PeachBrackets.Dom;

/// <summary>
/// A node of a document tree, as the DOM standard's <see href="https://developer.mozilla.org/docs/Web/API/Node">Node</see> defines it: the
/// members every kind of node has (its place in the tree, how to change that, its text, how to copy it). The kinds are <see cref="Element"/>,
/// <see cref="Text"/>, <see cref="CDataSection"/>, <see cref="Comment"/>, <see cref="ProcessingInstruction"/>, <see cref="DocumentType"/>,
/// <see cref="DocumentFragment"/> (and its <see cref="ShadowRoot"/>) and <see cref="Document"/>.
/// </summary>
/// <remarks>
/// The members keep the standard's names and meanings, in C# form: properties for the accessors, <c>null</c> for an absent node, an
/// <see cref="IReadOnlyList{T}"/> for the children, and a <see cref="DomException"/> where the standard throws a <c>DOMException</c>. A tree is
/// not thread-safe.
/// </remarks>
public abstract partial class Node
{
    private List<Node>? _children;

    internal Node(Document? ownerDocument) => OwnerDocument = ownerDocument;

    /// <summary>What a host keeps for this node (the script host's one object for it), so it need not look it up by node.</summary>
    internal object? Handle { get; set; }

    /// <summary>The text of the constructed style sheets adopted onto a document or shadow root, which style it after its own sheets; null for none.</summary>
    internal IReadOnlyList<string>? AdoptedStyleSheets { get; set; }

    /// <summary>The kind of this node (the standard's <c>nodeType</c>).</summary>
    public abstract NodeType NodeType { get; }

    /// <summary>The standard's <c>nodeName</c>: the tag name of an element, <c>#text</c>, <c>#comment</c>, <c>#document</c> and so on.</summary>
    public abstract string NodeName { get; }

    /// <summary>The document this node belongs to; null for a <see cref="Document"/> itself.</summary>
    public Document? OwnerDocument { get; private set; }

    /// <summary>The node this one is a child of, or null.</summary>
    public Node? ParentNode { get; private set; }

    /// <summary>The parent when it is an element, else null.</summary>
    public Element? ParentElement => ParentNode as Element;

    /// <summary>The children of this node, in order. The list is a live view: it changes as the tree does.</summary>
    public IReadOnlyList<Node> ChildNodes => _children is null ? [] : _children;

    /// <summary>Whether this node has any children.</summary>
    public bool HasChildNodes => _children is { Count: > 0 };

    /// <summary>The first child, or null.</summary>
    public Node? FirstChild => _children is { Count: > 0 } ? _children[0] : null;

    /// <summary>The last child, or null.</summary>
    public Node? LastChild => _children is { Count: > 0 } ? _children[^1] : null;

    /// <summary>The sibling before this node, or null.</summary>
    public Node? PreviousSibling
    {
        get
        {
            var index = IndexInParent;
            return index > 0 ? ParentNode!._children![index - 1] : null;
        }
    }

    /// <summary>The sibling after this node, or null.</summary>
    public Node? NextSibling
    {
        get
        {
            var index = IndexInParent;
            return index >= 0 && index + 1 < ParentNode!._children!.Count ? ParentNode._children[index + 1] : null;
        }
    }

    /// <summary>Whether this node is in a document: its root is a <see cref="Document"/> (a shadow root counts through its host).</summary>
    public bool IsConnected => GetRootNode(composed: true) is Document;

    /// <summary>The standard's <c>textContent</c>: the text of the descendants of an element or fragment, the data of a character node, null for a document.</summary>
    public virtual string? TextContent
    {
        get
        {
            var builder = new StringBuilder();
            AppendDescendantText(this, builder);
            return builder.ToString();
        }
        set
        {
            ReplaceAllChildren(string.IsNullOrEmpty(value) ? null : new Text(OwnerDocument, value));
        }
    }

    internal int IndexInParent => ParentNode?._children?.IndexOf(this) ?? -1;

    /// <summary>The root of the tree this node is in: the node itself when it has no parent.</summary>
    /// <param name="composed">whether to continue from a shadow root to its host</param>
    /// <returns>the root node</returns>
    public Node GetRootNode(bool composed = false)
    {
        var node = this;
        while (true)
        {
            if (node.ParentNode is { } parent)
                node = parent;
            else if (composed && node is ShadowRoot { Host: { } host })
                node = host;
            else
                return node;
        }
    }

    /// <summary>Whether <paramref name="other"/> is this node or one of its descendants (not crossing into a shadow tree).</summary>
    /// <param name="other">the node to look for</param>
    /// <returns>true when it is this node or inside it</returns>
    public bool Contains(Node? other)
    {
        for (var node = other; node is not null; node = node.ParentNode)
        {
            if (ReferenceEquals(node, this))
                return true;
        }

        return false;
    }

    /// <summary>Adds <paramref name="node"/> as the last child (moving it from where it is). A fragment adds its children.</summary>
    /// <param name="node">the node to add</param>
    /// <returns><paramref name="node"/></returns>
    /// <exception cref="DomException">the node may not go here</exception>
    public Node AppendChild(Node node) => InsertBefore(node, null);

    /// <summary>Adds <paramref name="node"/> before <paramref name="child"/>, or last when that is null. A fragment adds its children.</summary>
    /// <param name="node">the node to add (moved from where it is)</param>
    /// <param name="child">the child to put it before, or null</param>
    /// <returns><paramref name="node"/></returns>
    /// <exception cref="DomException">the node may not go here, or <paramref name="child"/> is not a child of this node</exception>
    public Node InsertBefore(Node node, Node? child)
    {
        ArgumentNullException.ThrowIfNull(node);
        EnsureInsertable(node, child, replacing: null);

        if (node is DocumentFragment fragment)
        {
            var moved = fragment.ChildNodes.ToArray();
            var previous = child is null ? LastChild : child.PreviousSibling;
            foreach (var each in moved)
                fragment.DetachQuietly(each);

            InsertNodes(moved, child);
            if (moved.Length > 0)
                RaiseChildList(added: moved, removed: [], previous, child);

            return node;
        }

        if (node.ParentNode is { } oldParent)
            oldParent.RemoveChild(node);

        // Removing the node may have moved the reference, so the sibling it follows is read after.
        var before = child is null ? LastChild : child.PreviousSibling;
        InsertNodes([node], child);
        RaiseChildList(added: [node], removed: [], before, child);
        return node;
    }

    /// <summary>Removes <paramref name="child"/> from this node.</summary>
    /// <param name="child">the child to remove</param>
    /// <returns><paramref name="child"/></returns>
    /// <exception cref="DomException"><paramref name="child"/> is not a child of this node</exception>
    public Node RemoveChild(Node child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (!ReferenceEquals(child.ParentNode, this))
            throw new DomException(DomException.NotFoundError, "The node to be removed is not a child of this node.");

        var previous = child.PreviousSibling;
        var next = child.NextSibling;
        DetachQuietly(child);
        RaiseChildList(added: [], removed: [child], previous, next);
        return child;
    }

    /// <summary>Replaces <paramref name="oldChild"/> with <paramref name="node"/>.</summary>
    /// <param name="node">the new node (moved from where it is; a fragment adds its children)</param>
    /// <param name="oldChild">the child to replace</param>
    /// <returns><paramref name="oldChild"/></returns>
    /// <exception cref="DomException">the node may not go here, or <paramref name="oldChild"/> is not a child of this node</exception>
    public Node ReplaceChild(Node node, Node oldChild)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(oldChild);
        if (!ReferenceEquals(oldChild.ParentNode, this))
            throw new DomException(DomException.NotFoundError, "The node to be replaced is not a child of this node.");

        EnsureInsertable(node, oldChild, replacing: oldChild);
        var reference = oldChild.NextSibling;
        if (ReferenceEquals(reference, node))
            reference = node.NextSibling;

        var previous = oldChild.PreviousSibling;
        Node[] added;
        if (node is DocumentFragment fragment)
        {
            added = fragment.ChildNodes.ToArray();
            foreach (var each in added)
                fragment.DetachQuietly(each);
        }
        else
        {
            if (node.ParentNode is { } oldParent)
                oldParent.RemoveChild(node);
            added = [node];
        }

        DetachQuietly(oldChild);
        InsertNodes(added, reference);
        RaiseChildList(added, removed: [oldChild], previous, reference);
        return oldChild;
    }

    /// <summary>Whether <paramref name="other"/> is a node of the same kind with the same name, data, attributes and children, as the standard's <c>isEqualNode</c> compares them.</summary>
    /// <param name="other">the node to compare with</param>
    /// <returns>true when they are equal</returns>
    public bool IsEqualNode(Node? other)
    {
        if (other is null || other.NodeType != NodeType)
        {
            return false;
        }

        switch (this)
        {
            case DocumentType type when other is DocumentType otherType:
                if (type.Name != otherType.Name || type.PublicId != otherType.PublicId || type.SystemId != otherType.SystemId)
                    return false;
                break;
            case Element element when other is Element otherElement:
                if (element.NamespaceURI != otherElement.NamespaceURI || element.Prefix != otherElement.Prefix || element.LocalName != otherElement.LocalName
                    || element.Attributes.Count != otherElement.Attributes.Count)
                {
                    return false;
                }

                foreach (var attribute in element.Attributes)
                {
                    if (otherElement.GetAttributeNS(attribute.NamespaceURI, attribute.LocalName) != attribute.Value)
                        return false;
                }

                break;
            case ProcessingInstruction instruction when other is ProcessingInstruction otherInstruction:
                if (instruction.Target != otherInstruction.Target || instruction.Data != otherInstruction.Data)
                    return false;
                break;
            case CharacterData data when other is CharacterData otherData:
                if (data.Data != otherData.Data)
                    return false;
                break;
        }

        if (ChildNodes.Count != other.ChildNodes.Count)
        {
            return false;
        }

        for (var i = 0; i < ChildNodes.Count; i++)
        {
            if (!ChildNodes[i].IsEqualNode(other.ChildNodes[i]))
                return false;
        }

        return true;
    }

    /// <summary>Removes this node from its parent, if it has one.</summary>
    public void Remove() => ParentNode?.RemoveChild(this);

    /// <summary>Makes a copy of this node (and, when <paramref name="deep"/>, of its descendants), which has no parent.</summary>
    /// <param name="deep">whether to copy the descendants too</param>
    /// <returns>the copy</returns>
    public Node CloneNode(bool deep = false)
    {
        var copy = CloneSelf();

        // A template's content is its children for a deep copy only.
        if (!deep && copy is Element { Content: not null } template)
        {
            template.Content = new DocumentFragment(OwnerDocument);
        }

        if (deep)
        {
            foreach (var child in ChildNodes)
                copy.AppendChildQuietly(child.CloneNode(deep: true));
        }

        return copy;
    }

    /// <summary>
    /// How <paramref name="other"/> is placed against this node: a combination of the standard's <c>DOCUMENT_POSITION_*</c> bits
    /// (1 disconnected, 2 preceding, 4 following, 8 contains, 16 contained by).
    /// </summary>
    /// <param name="other">the node to compare with</param>
    /// <returns>the bit set the standard defines</returns>
    public int CompareDocumentPosition(Node other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (ReferenceEquals(this, other))
            return 0;

        var mine = PathFromRoot(this);
        var theirs = PathFromRoot(other);
        if (!ReferenceEquals(mine[0], theirs[0]))
            return 1 | 32 | (RootOrder(mine[0], theirs[0]) ? 4 : 2);

        var depth = 0;
        while (depth < mine.Count && depth < theirs.Count && ReferenceEquals(mine[depth], theirs[depth]))
            depth++;

        if (depth == mine.Count)
            return 16 | 4;
        if (depth == theirs.Count)
            return 8 | 2;

        return mine[depth].IndexInParent < theirs[depth].IndexInParent ? 4 : 2;
    }

    internal abstract Node CloneSelf();

    /// <summary>Called after a node was put into or taken out of a tree, to let a kind react (a document's cache of ids, say).</summary>
    internal virtual void ConnectedChanged() { }

    internal void SetOwner(Document? owner)
    {
        if (ReferenceEquals(OwnerDocument, owner))
            return;

        OwnerDocument = owner;
        foreach (var child in ChildNodes)
            child.SetOwner(owner);
        if (this is Element { ShadowRoot: { } shadow })
            shadow.SetOwner(owner);
    }

    internal void AppendChildQuietly(Node child)
    {
        _children ??= [];
        child.ParentNode = this;
        child.SetOwner(this as Document ?? OwnerDocument);
        _children.Add(child);
    }

    /// <summary>Takes out every child and puts <paramref name="nodes"/> in their place as one change (the standard's "replace all").</summary>
    internal void ReplaceAllChildren(IReadOnlyList<Node> nodes)
    {
        var removed = ChildNodes.ToArray();
        foreach (var child in removed)
        {
            DetachQuietly(child);
        }

        foreach (var node in nodes)
        {
            node.ParentNode?.DetachQuietly(node);
        }

        InsertNodes([.. nodes], null);
        if (removed.Length > 0 || nodes.Count > 0)
        {
            RaiseChildList(nodes, removed, null, null);
        }
    }

    internal void InsertQuietly(Node child, Node? before)
    {
        InsertNodes([child], before);
    }

    internal void DetachQuietly(Node child)
    {
        // Taking a node out of the document changes what is laid out even when the change is not announced (a node moved by replaceChildren).
        if ((this as Document ?? OwnerDocument) is { } owner && IsConnected)
            owner.NoteLayoutChanged(this);

        _children!.Remove(child);
        child.ParentNode = null;
    }

    internal virtual bool AllowsChildren => false;

    private void ReplaceAllChildren(Node? replacement)
    {
        if (!AllowsChildren)
            return;

        var removed = ChildNodes.ToArray();
        foreach (var child in removed)
            DetachQuietly(child);

        if (replacement is not null)
            InsertNodes([replacement], null);

        if (removed.Length > 0 || replacement is not null)
            RaiseChildList(replacement is null ? [] : [replacement], removed, null, null);
    }

    private void InsertNodes(Node[] nodes, Node? child)
    {
        _children ??= [];
        var index = child is null ? _children.Count : _children.IndexOf(child);
        foreach (var node in nodes)
        {
            node.ParentNode = this;
            node.SetOwner(this as Document ?? OwnerDocument);
            _children.Insert(index++, node);
        }
    }

    private void RaiseChildList(IReadOnlyList<Node> added, IReadOnlyList<Node> removed, Node? previous, Node? next) =>
        (this as Document ?? OwnerDocument)?.RaiseMutation(new MutationRecord(MutationKind.ChildList, this, added, removed, previous, next));

    // Pre-insertion validity (the standard's "ensure pre-insertion validity" and, for a replace, the same checks with the replaced child set aside).
    private void EnsureInsertable(Node node, Node? child, Node? replacing)
    {
        if (!AllowsChildren)
            throw new DomException(DomException.HierarchyRequestError, "The new child node cannot be inserted into a node of this type.");

        if (node.Contains(this))
            throw new DomException(DomException.HierarchyRequestError, "The new child node contains the parent.");

        if (child is not null && !ReferenceEquals(child.ParentNode, this))
            throw new DomException(DomException.NotFoundError, "The node before which the new node is to be inserted is not a child of this node.");

        if (node is Document || node is ShadowRoot)
            throw new DomException(DomException.HierarchyRequestError, "A document or shadow root cannot be a child.");

        if (node is Text and not CDataSection && this is Document)
            throw new DomException(DomException.HierarchyRequestError, "Text cannot be a child of a document.");

        if (node is DocumentType && this is not Document)
            throw new DomException(DomException.HierarchyRequestError, "A document type can only be a child of a document.");

        if (this is not Document)
            return;

        // The children a document may hold: at most one element, at most one doctype, the doctype before the element.
        var elements = ChildNodes.Count(c => c is Element && !ReferenceEquals(c, replacing));
        var doctypes = ChildNodes.Count(c => c is DocumentType && !ReferenceEquals(c, replacing));
        var addingElements = node is DocumentFragment f ? f.ChildNodes.Count(c => c is Element) : node is Element ? 1 : 0;
        var addingDoctypes = node is DocumentType ? 1 : 0;
        if (node is DocumentFragment fragment && fragment.ChildNodes.Any(c => c is Text and not CDataSection))
            throw new DomException(DomException.HierarchyRequestError, "Text cannot be a child of a document.");

        if (elements + addingElements > 1)
            throw new DomException(DomException.HierarchyRequestError, "A document can only have one element child.");

        if (doctypes + addingDoctypes > 1)
            throw new DomException(DomException.HierarchyRequestError, "A document can only have one document type child.");

        var reference = child is null ? ChildNodes.Count : child.IndexInParent;

        // A document type goes before the element: nothing that is an element may precede its place (and, at the end, no element may exist).
        if (addingDoctypes > 0 && ChildNodes.Take(reference).Any(c => c is Element && !ReferenceEquals(c, replacing)))
            throw new DomException(DomException.HierarchyRequestError, "A document type must come before the element.");

        if (addingElements > 0 && ChildNodes.Skip(reference).Any(c => c is DocumentType && !ReferenceEquals(c, replacing)))
            throw new DomException(DomException.HierarchyRequestError, "An element cannot come before the document type.");
    }

    private static void AppendDescendantText(Node node, StringBuilder builder)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child is Text text)
                builder.Append(text.Data);
            else if (child is Element or DocumentFragment)
                AppendDescendantText(child, builder);
        }
    }

    private static List<Node> PathFromRoot(Node node)
    {
        var path = new List<Node>();
        for (var current = node; current is not null; current = current.ParentNode)
            path.Add(current);

        path.Reverse();
        return path;
    }

    // Disconnected nodes are ordered by something stable but arbitrary, as the standard allows.
    private static bool RootOrder(Node a, Node b) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(a) < System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(b);
}
