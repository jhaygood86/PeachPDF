using System;

namespace PeachBrackets.Dom;

/// <summary>The part of a document the user has selected: one live <see cref="Range"/> and the side of it the selection grew from (the Selection API's <c>Selection</c>).</summary>
public sealed class Selection
{
    private readonly Document _document;
    private Range? _range;
    private bool _backward;

    internal Selection(Document document) => _document = document;

    /// <summary>The range the selection is, or null when nothing is selected.</summary>
    public Range? Range => _range;

    /// <summary>0 or 1: a selection holds at most one range.</summary>
    public int RangeCount => _range is null ? 0 : 1;

    /// <summary>Whether nothing is selected, or the selection is a single point.</summary>
    public bool IsCollapsed => _range?.Collapsed ?? true;

    /// <summary><c>None</c>, <c>Caret</c> or <c>Range</c>.</summary>
    public string Type => _range is null ? "None" : _range.Collapsed ? "Caret" : "Range";

    /// <summary><c>none</c> for a point or nothing, else <c>forward</c> or <c>backward</c>: whether the focus is after the anchor or before it.</summary>
    public string Direction => _range is null || _range.Collapsed ? "none" : _backward ? "backward" : "forward";

    /// <summary>The node the selection started in, or null.</summary>
    public Node? AnchorNode => _range is null ? null : _backward ? _range.EndContainer : _range.StartContainer;

    /// <summary>The offset in <see cref="AnchorNode"/>.</summary>
    public int AnchorOffset => _range is null ? 0 : _backward ? _range.EndOffset : _range.StartOffset;

    /// <summary>The node the selection ends in (where it was last extended to), or null.</summary>
    public Node? FocusNode => _range is null ? null : _backward ? _range.StartContainer : _range.EndContainer;

    /// <summary>The offset in <see cref="FocusNode"/>.</summary>
    public int FocusOffset => _range is null ? 0 : _backward ? _range.StartOffset : _range.EndOffset;

    private bool InDocument(Node node) => RangeMath.IsInclusiveAncestor(_document, node) && ReferenceEquals(Root(node), _document);

    private static Node Root(Node node)
    {
        while (node.ParentNode is { } parent)
        {
            node = parent;
        }

        return node;
    }

    private static void CheckPoint(Node node, int offset)
    {
        if (node.NodeType == NodeType.DocumentType)
        {
            throw new DomException(DomException.InvalidNodeTypeError, "A document type cannot be a boundary.");
        }

        if (offset < 0 || offset > RangeMath.LengthOf(node))
        {
            throw new DomException(DomException.IndexSizeError, "The offset is larger than the node's length.");
        }
    }

    // The selection becomes a new range between the two points, backward when the focus is before the anchor.
    private void SetPoints(Node anchor, int anchorOffset, Node focus, int focusOffset)
    {
        var backward = RangeMath.ComparePoints(anchor, anchorOffset, focus, focusOffset) > 0;
        var range = new Range(_document);
        if (backward)
        {
            range.SetStart(focus, focusOffset);
            range.SetEnd(anchor, anchorOffset);
        }
        else
        {
            range.SetStart(anchor, anchorOffset);
            range.SetEnd(focus, focusOffset);
        }

        _range = range;
        _backward = backward;
    }

    /// <summary>The range at an index (only 0 has one).</summary>
    /// <param name="index">the index</param>
    /// <exception cref="DomException">there is no range there (<see cref="DomException.IndexSizeError"/>)</exception>
    public Range GetRangeAt(int index) =>
        index == 0 && _range is not null ? _range : throw new DomException(DomException.IndexSizeError, "The index is out of range.");

    /// <summary>Selects a range, when nothing is selected and the range is in this document; the selection then follows the range as it changes.</summary>
    /// <param name="range">the range</param>
    public void AddRange(Range range)
    {
        ArgumentNullException.ThrowIfNull(range);
        if (_range is null && InDocument(range.StartContainer))
        {
            _range = range;
            _backward = false;
        }
    }

    /// <summary>Selects nothing, when the range is the selected one.</summary>
    /// <param name="range">the range</param>
    /// <exception cref="DomException">it is not (<see cref="DomException.NotFoundError"/>)</exception>
    public void RemoveRange(Range range)
    {
        if (!ReferenceEquals(_range, range))
        {
            throw new DomException(DomException.NotFoundError, "The range is not in the selection.");
        }

        _range = null;
    }

    /// <summary>Selects nothing.</summary>
    public void RemoveAllRanges() => _range = null;

    /// <summary>Selects nothing (the same as <see cref="RemoveAllRanges"/>).</summary>
    public void Empty() => _range = null;

    /// <summary>Makes the selection a point, or nothing when the node is null; a node of another tree is left alone.</summary>
    /// <param name="node">the node the point is in</param>
    /// <param name="offset">the offset in it</param>
    public void Collapse(Node? node, int offset = 0)
    {
        if (node is null)
        {
            _range = null;
            return;
        }

        CheckPoint(node, offset);
        if (InDocument(node))
        {
            SetPoints(node, offset, node, offset);
        }
    }

    /// <summary>The same as <see cref="Collapse"/>.</summary>
    /// <param name="node">the node the point is in</param>
    /// <param name="offset">the offset in it</param>
    public void SetPosition(Node? node, int offset = 0) => Collapse(node, offset);

    /// <summary>Makes the selection the point it starts at.</summary>
    /// <exception cref="DomException">nothing is selected (<see cref="DomException.InvalidStateError"/>)</exception>
    public void CollapseToStart()
    {
        var range = _range ?? throw new DomException(DomException.InvalidStateError, "There is no range.");
        SetPoints(range.StartContainer, range.StartOffset, range.StartContainer, range.StartOffset);
    }

    /// <summary>Makes the selection the point it ends at.</summary>
    /// <exception cref="DomException">nothing is selected (<see cref="DomException.InvalidStateError"/>)</exception>
    public void CollapseToEnd()
    {
        var range = _range ?? throw new DomException(DomException.InvalidStateError, "There is no range.");
        SetPoints(range.EndContainer, range.EndOffset, range.EndContainer, range.EndOffset);
    }

    /// <summary>Moves the focus to a point, keeping the anchor.</summary>
    /// <param name="node">the node the point is in</param>
    /// <param name="offset">the offset in it</param>
    /// <exception cref="DomException">nothing is selected (<see cref="DomException.InvalidStateError"/>)</exception>
    public void Extend(Node node, int offset = 0)
    {
        ArgumentNullException.ThrowIfNull(node);
        CheckPoint(node, offset);
        var range = _range ?? throw new DomException(DomException.InvalidStateError, "There is no range.");
        if (!InDocument(node))
        {
            return;
        }

        var (anchor, anchorOffset) = _backward ? (range.EndContainer, range.EndOffset) : (range.StartContainer, range.StartOffset);
        SetPoints(anchor, anchorOffset, node, offset);
    }

    /// <summary>Selects everything in a node.</summary>
    /// <param name="node">the node</param>
    public void SelectAllChildren(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.NodeType == NodeType.DocumentType)
        {
            throw new DomException(DomException.InvalidNodeTypeError, "A document type cannot be a boundary.");
        }

        if (InDocument(node))
        {
            SetPoints(node, 0, node, RangeMath.LengthOf(node));
        }
    }

    /// <summary>Selects from one point to another, the first being the anchor.</summary>
    /// <param name="anchorNode">the node the anchor is in</param>
    /// <param name="anchorOffset">the offset in it</param>
    /// <param name="focusNode">the node the focus is in</param>
    /// <param name="focusOffset">the offset in it</param>
    public void SetBaseAndExtent(Node anchorNode, int anchorOffset, Node focusNode, int focusOffset)
    {
        ArgumentNullException.ThrowIfNull(anchorNode);
        ArgumentNullException.ThrowIfNull(focusNode);
        CheckPoint(anchorNode, anchorOffset);
        CheckPoint(focusNode, focusOffset);
        if (InDocument(anchorNode) && InDocument(focusNode))
        {
            SetPoints(anchorNode, anchorOffset, focusNode, focusOffset);
        }
    }

    /// <summary>Whether the selection holds a node: all of it, or (with <paramref name="allowPartialContainment"/>) any of it.</summary>
    /// <param name="node">the node</param>
    /// <param name="allowPartialContainment">whether a node that is only partly selected counts</param>
    public bool ContainsNode(Node node, bool allowPartialContainment = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (_range is not { } range || !ReferenceEquals(Root(node), Root(range.StartContainer)))
        {
            return false;
        }

        if (allowPartialContainment)
        {
            return RangeMath.ComparePoints(node, 0, range.EndContainer, range.EndOffset) < 0
                && RangeMath.ComparePoints(node, RangeMath.LengthOf(node), range.StartContainer, range.StartOffset) > 0;
        }

        return range.IsContained(node);
    }

    /// <summary>Removes what is selected from the document.</summary>
    public void DeleteFromDocument() => _range?.DeleteContents();

    /// <summary>The text of the selected range.</summary>
    public override string ToString() => _range?.ToString() ?? string.Empty;
}

public sealed partial class Document
{
    private Selection? _selection;

    /// <summary>The selection of the document: one object for as long as the document lives (the standard's <c>getSelection</c>).</summary>
    public Selection GetSelection() => _selection ??= new Selection(this);
}
