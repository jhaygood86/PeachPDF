using System;

namespace PeachBrackets.Dom;

/// <summary>What a <see cref="NodeFilter"/> says about a node (the standard's filter constants).</summary>
public enum NodeFilterResult
{
    /// <summary>The node is shown.</summary>
    Accept = 1,

    /// <summary>The node is not shown, and neither is anything below it.</summary>
    Reject = 2,

    /// <summary>The node is not shown, but what is below it is looked at.</summary>
    Skip = 3,
}

/// <summary>Which kinds of node a <see cref="TreeWalker"/> or <see cref="NodeIterator"/> shows (the standard's <c>SHOW_*</c> bits; the bit of a kind is 1 shifted by its node type minus one).</summary>
[Flags]
public enum NodeFilterShow : uint
{
    /// <summary>Every kind.</summary>
    All = 0xFFFFFFFF,

    /// <summary>Elements.</summary>
    Element = 0x1,

    /// <summary>Attributes.</summary>
    Attribute = 0x2,

    /// <summary>Text nodes.</summary>
    Text = 0x4,

    /// <summary>CDATA sections.</summary>
    CDataSection = 0x8,

    /// <summary>Processing instructions.</summary>
    ProcessingInstruction = 0x40,

    /// <summary>Comments.</summary>
    Comment = 0x80,

    /// <summary>Documents.</summary>
    Document = 0x100,

    /// <summary>Document types.</summary>
    DocumentType = 0x200,

    /// <summary>Document fragments.</summary>
    DocumentFragment = 0x400,
}

/// <summary>A function that decides whether a node is shown (the standard's <c>NodeFilter</c> callback).</summary>
/// <param name="node">the node, of a kind that is shown</param>
public delegate NodeFilterResult NodeFilter(Node node);

// What a walker or an iterator shares: the root, which kinds are shown, the filter, and the rule that a filter is not run inside itself.
internal sealed class TraversalState(Node root, NodeFilterShow whatToShow, NodeFilter? filter)
{
    private bool _active;

    internal Node Root { get; } = root;

    internal NodeFilterShow WhatToShow { get; } = whatToShow;

    internal NodeFilter? Filter { get; } = filter;

    // The standard's "filter": the kind is checked against the bits, then the filter runs (a filter that makes a traversal of its own is an error).
    internal NodeFilterResult Accept(Node node)
    {
        if (_active)
        {
            throw new DomException(DomException.InvalidStateError, "The filter is already running.");
        }

        var bit = 1u << ((int)node.NodeType - 1);
        if (((uint)WhatToShow & bit) == 0)
        {
            return NodeFilterResult.Skip;
        }

        if (Filter is null)
        {
            return NodeFilterResult.Accept;
        }

        _active = true;
        try
        {
            return Filter(node);
        }
        finally
        {
            _active = false;
        }
    }
}

/// <summary>Moves over the nodes below a root that a filter shows, in the directions of the tree (the DOM Standard's <c>TreeWalker</c>).</summary>
public sealed class TreeWalker
{
    private readonly TraversalState _state;
    private Node _current;

    internal TreeWalker(Node root, NodeFilterShow whatToShow, NodeFilter? filter)
    {
        _state = new TraversalState(root, whatToShow, filter);
        _current = root;
    }

    /// <summary>The node the walk is of.</summary>
    public Node Root => _state.Root;

    /// <summary>Which kinds of node are shown.</summary>
    public NodeFilterShow WhatToShow => _state.WhatToShow;

    /// <summary>The filter, or null.</summary>
    public NodeFilter? Filter => _state.Filter;

    /// <summary>The node the walk is at. Setting it moves the walk there, wherever that is.</summary>
    public Node CurrentNode
    {
        get => _current;
        set => _current = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Moves to the closest ancestor that is shown, not going above the root; null (and no move) when there is none.</summary>
    public Node? ParentNode()
    {
        var node = _current;
        while (node is not null && !ReferenceEquals(node, _state.Root))
        {
            node = node.ParentNode;
            if (node is not null && _state.Accept(node) == NodeFilterResult.Accept)
            {
                return _current = node;
            }
        }

        return null;
    }

    /// <summary>Moves to the first child that is shown (looking below those that are skipped); null when there is none.</summary>
    public Node? FirstChild() => Child(first: true);

    /// <summary>Moves to the last child that is shown (looking below those that are skipped); null when there is none.</summary>
    public Node? LastChild() => Child(first: false);

    private Node? Child(bool first)
    {
        var node = first ? _current.FirstChild : _current.LastChild;
        while (node is not null)
        {
            var result = _state.Accept(node);
            if (result == NodeFilterResult.Accept)
            {
                return _current = node;
            }

            if (result == NodeFilterResult.Skip)
            {
                var child = first ? node.FirstChild : node.LastChild;
                if (child is not null)
                {
                    node = child;
                    continue;
                }
            }

            while (node is not null)
            {
                var sibling = first ? node.NextSibling : node.PreviousSibling;
                if (sibling is not null)
                {
                    node = sibling;
                    break;
                }

                var parent = node.ParentNode;
                if (parent is null || ReferenceEquals(parent, _state.Root) || ReferenceEquals(parent, _current))
                {
                    return null;
                }

                node = parent;
            }
        }

        return null;
    }

    /// <summary>Moves to the next sibling that is shown (looking in those that are skipped); null when there is none.</summary>
    public Node? NextSibling() => Sibling(next: true);

    /// <summary>Moves to the previous sibling that is shown (looking in those that are skipped); null when there is none.</summary>
    public Node? PreviousSibling() => Sibling(next: false);

    private Node? Sibling(bool next)
    {
        var node = _current;
        if (ReferenceEquals(node, _state.Root))
        {
            return null;
        }

        while (true)
        {
            var sibling = next ? node.NextSibling : node.PreviousSibling;
            while (sibling is not null)
            {
                node = sibling;
                var result = _state.Accept(node);
                if (result == NodeFilterResult.Accept)
                {
                    return _current = node;
                }

                sibling = next ? node.FirstChild : node.LastChild;
                if (result == NodeFilterResult.Reject || sibling is null)
                {
                    sibling = next ? node.NextSibling : node.PreviousSibling;
                }
            }

            node = node.ParentNode!;
            if (node is null || ReferenceEquals(node, _state.Root))
            {
                return null;
            }

            if (_state.Accept(node) == NodeFilterResult.Accept)
            {
                return null;
            }
        }
    }

    /// <summary>Moves to the next node that is shown, in tree order; null (and no move) at the end.</summary>
    public Node? NextNode()
    {
        var node = _current;
        var result = NodeFilterResult.Accept;
        while (true)
        {
            while (result != NodeFilterResult.Reject && node.FirstChild is not null)
            {
                node = node.FirstChild;
                result = _state.Accept(node);
                if (result == NodeFilterResult.Accept)
                {
                    return _current = node;
                }
            }

            Node? sibling = null;
            Node? temporary = node;
            while (temporary is not null)
            {
                if (ReferenceEquals(temporary, _state.Root))
                {
                    return null;
                }

                sibling = temporary.NextSibling;
                if (sibling is not null)
                {
                    node = sibling;
                    break;
                }

                temporary = temporary.ParentNode;
            }

            if (sibling is null)
            {
                return null;
            }

            result = _state.Accept(node);
            if (result == NodeFilterResult.Accept)
            {
                return _current = node;
            }
        }
    }

    /// <summary>Moves to the previous node that is shown, in tree order; null (and no move) at the start.</summary>
    public Node? PreviousNode()
    {
        var node = _current;
        while (!ReferenceEquals(node, _state.Root))
        {
            var sibling = node.PreviousSibling;
            while (sibling is not null)
            {
                node = sibling;
                var result = _state.Accept(node);
                while (result != NodeFilterResult.Reject && node.LastChild is not null)
                {
                    node = node.LastChild;
                    result = _state.Accept(node);
                }

                if (result == NodeFilterResult.Accept)
                {
                    return _current = node;
                }

                sibling = node.PreviousSibling;
            }

            if (ReferenceEquals(node, _state.Root) || node.ParentNode is null)
            {
                return null;
            }

            node = node.ParentNode;
            if (_state.Accept(node) == NodeFilterResult.Accept)
            {
                return _current = node;
            }
        }

        return null;
    }
}

/// <summary>Goes over the nodes below a root that a filter shows, one at a time, in tree order (the DOM Standard's <c>NodeIterator</c>).</summary>
public sealed class NodeIterator
{
    private readonly TraversalState _state;

    internal NodeIterator(Node root, NodeFilterShow whatToShow, NodeFilter? filter)
    {
        _state = new TraversalState(root, whatToShow, filter);
        ReferenceNode = root;
        PointerBeforeReferenceNode = true;
    }

    /// <summary>The node the iteration is of.</summary>
    public Node Root => _state.Root;

    /// <summary>Which kinds of node are shown.</summary>
    public NodeFilterShow WhatToShow => _state.WhatToShow;

    /// <summary>The filter, or null.</summary>
    public NodeFilter? Filter => _state.Filter;

    /// <summary>The node the iterator last gave (the root before the first).</summary>
    public Node ReferenceNode { get; private set; }

    /// <summary>Whether the iterator is before <see cref="ReferenceNode"/> (it was not given yet) and not after it.</summary>
    public bool PointerBeforeReferenceNode { get; private set; }

    private static Node? Following(Node node, Node root)
    {
        if (node.FirstChild is { } first)
        {
            return first;
        }

        for (Node? n = node; n is not null; n = n.ParentNode)
        {
            if (ReferenceEquals(n, root))
            {
                return null;
            }

            if (n.NextSibling is { } next)
            {
                return next;
            }
        }

        return null;
    }

    private static Node? Preceding(Node node, Node root)
    {
        if (ReferenceEquals(node, root))
        {
            return null;
        }

        if (node.PreviousSibling is { } sibling)
        {
            while (sibling.LastChild is { } last)
            {
                sibling = last;
            }

            return sibling;
        }

        return node.ParentNode;
    }

    private Node? Iterate(bool next)
    {
        var node = ReferenceNode;
        var before = PointerBeforeReferenceNode;
        while (true)
        {
            if (next)
            {
                if (!before)
                {
                    node = Following(node, _state.Root)!;
                    if (node is null)
                    {
                        return null;
                    }
                }
                else
                {
                    before = false;
                }
            }
            else if (before)
            {
                node = Preceding(node, _state.Root)!;
                if (node is null)
                {
                    return null;
                }
            }
            else
            {
                before = true;
            }

            if (_state.Accept(node) == NodeFilterResult.Accept)
            {
                break;
            }
        }

        ReferenceNode = node;
        PointerBeforeReferenceNode = before;
        return node;
    }

    /// <summary>The next node that is shown, or null at the end.</summary>
    public Node? NextNode() => Iterate(next: true);

    /// <summary>The previous node that is shown, or null at the start.</summary>
    public Node? PreviousNode() => Iterate(next: false);

    /// <summary>Does nothing (the standard's <c>detach</c>, kept for old code).</summary>
    public void Detach()
    {
    }
}

public sealed partial class Document
{
    /// <summary>Makes a walker over the nodes below a root.</summary>
    /// <param name="root">where the walk is</param>
    /// <param name="whatToShow">which kinds of node are shown</param>
    /// <param name="filter">decides whether a node of those kinds is shown, or null to show them all</param>
    public TreeWalker CreateTreeWalker(Node root, NodeFilterShow whatToShow = NodeFilterShow.All, NodeFilter? filter = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        return new TreeWalker(root, whatToShow, filter);
    }

    /// <summary>Makes an iterator over the nodes below a root.</summary>
    /// <param name="root">where the iteration is</param>
    /// <param name="whatToShow">which kinds of node are shown</param>
    /// <param name="filter">decides whether a node of those kinds is shown, or null to show them all</param>
    public NodeIterator CreateNodeIterator(Node root, NodeFilterShow whatToShow = NodeFilterShow.All, NodeFilter? filter = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        return new NodeIterator(root, whatToShow, filter);
    }
}
