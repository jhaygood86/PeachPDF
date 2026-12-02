using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PeachBrackets.Dom;

/// <summary>How <see cref="Range.CompareBoundaryPoints(RangeBoundaryComparison, Range)"/> picks the two points to compare.</summary>
public enum RangeBoundaryComparison
{
    /// <summary>The start of this range with the start of the other.</summary>
    StartToStart = 0,

    /// <summary>The end of this range with the start of the other.</summary>
    StartToEnd = 1,

    /// <summary>The end of this range with the end of the other.</summary>
    EndToEnd = 2,

    /// <summary>The start of this range with the end of the other.</summary>
    EndToStart = 3,
}

/// <summary>Two boundary points, each a node and an offset into it (the standard's <c>AbstractRange</c>).</summary>
public abstract class AbstractRange
{
    internal AbstractRange(Node startContainer, int startOffset, Node endContainer, int endOffset)
    {
        StartContainer = startContainer;
        StartOffset = startOffset;
        EndContainer = endContainer;
        EndOffset = endOffset;
    }

    /// <summary>The node the start point is in.</summary>
    public Node StartContainer { get; internal set; }

    /// <summary>How far into <see cref="StartContainer"/> the start point is: a number of children, or of code units for text.</summary>
    public int StartOffset { get; internal set; }

    /// <summary>The node the end point is in.</summary>
    public Node EndContainer { get; internal set; }

    /// <summary>How far into <see cref="EndContainer"/> the end point is.</summary>
    public int EndOffset { get; internal set; }

    /// <summary>Whether the start and end points are the same point.</summary>
    public bool Collapsed => ReferenceEquals(StartContainer, EndContainer) && StartOffset == EndOffset;
}

/// <summary>A range that does not change when the tree does (the standard's <c>StaticRange</c>).</summary>
public sealed class StaticRange : AbstractRange
{
    /// <summary>Makes a static range.</summary>
    /// <param name="startContainer">the node of the start point</param>
    /// <param name="startOffset">the offset of the start point</param>
    /// <param name="endContainer">the node of the end point</param>
    /// <param name="endOffset">the offset of the end point</param>
    /// <exception cref="DomException">a boundary is a document type (<see cref="DomException.InvalidNodeTypeError"/>)</exception>
    public StaticRange(Node startContainer, int startOffset, Node endContainer, int endOffset) : base(startContainer, startOffset, endContainer, endOffset)
    {
        ArgumentNullException.ThrowIfNull(startContainer);
        ArgumentNullException.ThrowIfNull(endContainer);
        if (startContainer is DocumentType || endContainer is DocumentType)
        {
            throw new DomException(DomException.InvalidNodeTypeError, "A document type cannot be a boundary.");
        }
    }
}

/// <summary>
/// A range of a document (the DOM Standard's <c>Range</c>): the content between two boundary points. It is live: when nodes are inserted, removed or changed the points move as the
/// standard says, so the range keeps covering what it covered. A range follows the changes of the document it was made for.
/// </summary>
public sealed class Range : AbstractRange
{
    /// <summary>Makes a range that is collapsed at the start of the document.</summary>
    /// <param name="document">the document</param>
    public Range(Document document) : base(document ?? throw new ArgumentNullException(nameof(document)), 0, document, 0) => document.TrackRange(this);

    /// <summary>The innermost node that holds both points.</summary>
    public Node CommonAncestorContainer
    {
        get
        {
            var common = StartContainer;
            while (!RangeMath.IsInclusiveAncestor(common, EndContainer))
            {
                common = common.ParentNode!;
            }

            return common;
        }
    }

    /// <summary>Sets the start point; the end point moves to it when it would come before it or is in another tree.</summary>
    /// <param name="node">the node</param>
    /// <param name="offset">the offset in it</param>
    /// <exception cref="DomException">the node is a document type, or the offset is past its end</exception>
    public void SetStart(Node node, int offset) => SetBoundary(node, offset, start: true);

    /// <summary>Sets the end point; the start point moves to it when it would come after it or is in another tree.</summary>
    /// <param name="node">the node</param>
    /// <param name="offset">the offset in it</param>
    /// <exception cref="DomException">the node is a document type, or the offset is past its end</exception>
    public void SetEnd(Node node, int offset) => SetBoundary(node, offset, start: false);

    /// <summary>Sets the start point just before the node, in its parent.</summary>
    /// <param name="node">the node</param>
    public void SetStartBefore(Node node) => SetBoundary(ParentOf(node), RangeMath.IndexOf(node), start: true);

    /// <summary>Sets the start point just after the node, in its parent.</summary>
    /// <param name="node">the node</param>
    public void SetStartAfter(Node node) => SetBoundary(ParentOf(node), RangeMath.IndexOf(node) + 1, start: true);

    /// <summary>Sets the end point just before the node, in its parent.</summary>
    /// <param name="node">the node</param>
    public void SetEndBefore(Node node) => SetBoundary(ParentOf(node), RangeMath.IndexOf(node), start: false);

    /// <summary>Sets the end point just after the node, in its parent.</summary>
    /// <param name="node">the node</param>
    public void SetEndAfter(Node node) => SetBoundary(ParentOf(node), RangeMath.IndexOf(node) + 1, start: false);

    private static Node ParentOf(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.ParentNode ?? throw new DomException(DomException.InvalidNodeTypeError, "The node has no parent.");
    }

    private void SetBoundary(Node node, int offset, bool start)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is DocumentType)
        {
            throw new DomException(DomException.InvalidNodeTypeError, "A document type cannot be a boundary.");
        }

        if (offset < 0 || offset > RangeMath.LengthOf(node))
        {
            throw new DomException(DomException.IndexSizeError, "The offset is larger than the node's length.");
        }

        if (start)
        {
            if (!ReferenceEquals(node.GetRootNode(), StartContainer.GetRootNode()) || RangeMath.ComparePoints(node, offset, EndContainer, EndOffset) > 0)
            {
                EndContainer = node;
                EndOffset = offset;
            }

            StartContainer = node;
            StartOffset = offset;
        }
        else
        {
            if (!ReferenceEquals(node.GetRootNode(), StartContainer.GetRootNode()) || RangeMath.ComparePoints(node, offset, StartContainer, StartOffset) < 0)
            {
                StartContainer = node;
                StartOffset = offset;
            }

            EndContainer = node;
            EndOffset = offset;
        }
    }

    /// <summary>Makes the range one point, at its start or its end.</summary>
    /// <param name="toStart">whether to collapse to the start</param>
    public void Collapse(bool toStart = false)
    {
        if (toStart)
        {
            EndContainer = StartContainer;
            EndOffset = StartOffset;
        }
        else
        {
            StartContainer = EndContainer;
            StartOffset = EndOffset;
        }
    }

    /// <summary>Makes the range cover the node: from just before it to just after it, in its parent.</summary>
    /// <param name="node">the node</param>
    /// <exception cref="DomException">the node has no parent (<see cref="DomException.InvalidNodeTypeError"/>)</exception>
    public void SelectNode(Node node)
    {
        var parent = ParentOf(node);
        var index = RangeMath.IndexOf(node);
        StartContainer = EndContainer = parent;
        StartOffset = index;
        EndOffset = index + 1;
    }

    /// <summary>Makes the range cover what is in the node.</summary>
    /// <param name="node">the node</param>
    /// <exception cref="DomException">the node is a document type (<see cref="DomException.InvalidNodeTypeError"/>)</exception>
    public void SelectNodeContents(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is DocumentType)
        {
            throw new DomException(DomException.InvalidNodeTypeError, "A document type cannot be a boundary.");
        }

        StartContainer = EndContainer = node;
        StartOffset = 0;
        EndOffset = RangeMath.LengthOf(node);
    }

    /// <summary>Compares a boundary point of this range with one of the other: -1, 0 or 1 for before, the same, after.</summary>
    /// <param name="how">which points</param>
    /// <param name="other">the other range</param>
    /// <exception cref="DomException">the ranges are in different trees (<see cref="DomException.WrongDocumentError"/>)</exception>
    public int CompareBoundaryPoints(RangeBoundaryComparison how, Range other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (!Enum.IsDefined(how))
        {
            throw new DomException(DomException.NotSupportedError, "The comparison type is not supported.");
        }

        if (!ReferenceEquals(StartContainer.GetRootNode(), other.StartContainer.GetRootNode()))
        {
            throw new DomException(DomException.WrongDocumentError, "The ranges are in different trees.");
        }

        var (thisNode, thisOffset, otherNode, otherOffset) = how switch
        {
            RangeBoundaryComparison.StartToStart => (StartContainer, StartOffset, other.StartContainer, other.StartOffset),
            RangeBoundaryComparison.StartToEnd => (EndContainer, EndOffset, other.StartContainer, other.StartOffset),
            RangeBoundaryComparison.EndToEnd => (EndContainer, EndOffset, other.EndContainer, other.EndOffset),
            _ => (StartContainer, StartOffset, other.EndContainer, other.EndOffset),
        };

        return RangeMath.ComparePoints(thisNode, thisOffset, otherNode, otherOffset);
    }

    /// <summary>Whether the point is between the start and end points (or at one of them).</summary>
    /// <param name="node">the node of the point</param>
    /// <param name="offset">the offset in it</param>
    public bool IsPointInRange(Node node, int offset)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!ReferenceEquals(node.GetRootNode(), StartContainer.GetRootNode()))
        {
            return false;
        }

        CheckPoint(node, offset);
        return RangeMath.ComparePoints(node, offset, StartContainer, StartOffset) >= 0 && RangeMath.ComparePoints(node, offset, EndContainer, EndOffset) <= 0;
    }

    /// <summary>Where the point is: -1 before the range, 0 in it, 1 after it.</summary>
    /// <param name="node">the node of the point</param>
    /// <param name="offset">the offset in it</param>
    /// <exception cref="DomException">the node is in another tree (<see cref="DomException.WrongDocumentError"/>)</exception>
    public int ComparePoint(Node node, int offset)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!ReferenceEquals(node.GetRootNode(), StartContainer.GetRootNode()))
        {
            throw new DomException(DomException.WrongDocumentError, "The node is in another tree.");
        }

        CheckPoint(node, offset);
        if (RangeMath.ComparePoints(node, offset, StartContainer, StartOffset) < 0)
        {
            return -1;
        }

        return RangeMath.ComparePoints(node, offset, EndContainer, EndOffset) > 0 ? 1 : 0;
    }

    private static void CheckPoint(Node node, int offset)
    {
        if (node is DocumentType)
        {
            throw new DomException(DomException.InvalidNodeTypeError, "A document type cannot be a boundary.");
        }

        if (offset < 0 || offset > RangeMath.LengthOf(node))
        {
            throw new DomException(DomException.IndexSizeError, "The offset is larger than the node's length.");
        }
    }

    /// <summary>Whether the range has some of the node: whether its start is before the end of the node and its end after the start of it.</summary>
    /// <param name="node">the node</param>
    public bool IntersectsNode(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!ReferenceEquals(node.GetRootNode(), StartContainer.GetRootNode()))
        {
            return false;
        }

        if (node.ParentNode is not { } parent)
        {
            return true;
        }

        var offset = RangeMath.IndexOf(node);
        return RangeMath.ComparePoints(parent, offset, EndContainer, EndOffset) < 0 && RangeMath.ComparePoints(parent, offset + 1, StartContainer, StartOffset) > 0;
    }

    /// <summary>Makes another range with the same points.</summary>
    public Range CloneRange()
    {
        var document = StartContainer as Document ?? StartContainer.OwnerDocument ?? throw new InvalidOperationException("The range has no document.");
        var clone = new Range(document);
        clone.StartContainer = StartContainer;
        clone.StartOffset = StartOffset;
        clone.EndContainer = EndContainer;
        clone.EndOffset = EndOffset;
        return clone;
    }

    /// <summary>Does nothing (the standard's <c>detach</c>, kept for old code).</summary>
    public void Detach()
    {
    }

    /// <summary>The text the range covers: the data of the text nodes between the points, cut at the points.</summary>
    public override string ToString()
    {
        var text = new StringBuilder();
        if (ReferenceEquals(StartContainer, EndContainer) && StartContainer is Text { NodeType: NodeType.Text } only)
        {
            return only.Data[StartOffset..EndOffset];
        }

        if (StartContainer is Text { NodeType: NodeType.Text } first)
        {
            text.Append(first.Data[StartOffset..]);
        }

        void Walk(Node node)
        {
            foreach (var child in node.ChildNodes)
            {
                if (child is Text { NodeType: NodeType.Text } textChild)
                {
                    if (IsContained(child))
                    {
                        text.Append(textChild.Data);
                    }
                }
                else
                {
                    Walk(child);
                }
            }
        }

        Walk(CommonAncestorContainer);
        if (EndContainer is Text { NodeType: NodeType.Text } last && !ReferenceEquals(StartContainer, EndContainer))
        {
            text.Append(last.Data[..EndOffset]);
        }

        return text.ToString();
    }

    internal bool IsContained(Node node) =>
        ReferenceEquals(node.GetRootNode(), StartContainer.GetRootNode())
        && RangeMath.ComparePoints(node, 0, StartContainer, StartOffset) > 0
        && RangeMath.ComparePoints(node, RangeMath.LengthOf(node), EndContainer, EndOffset) < 0;

    internal bool IsPartiallyContained(Node node) =>
        RangeMath.IsInclusiveAncestor(node, StartContainer) != RangeMath.IsInclusiveAncestor(node, EndContainer);

    /// <summary>Takes out of the tree what the range covers, and collapses the range to where it was.</summary>
    public void DeleteContents() => ExtractOrClone(extract: true);

    /// <summary>Takes out of the tree what the range covers and gives it in a fragment, collapsing the range to where it was.</summary>
    public DocumentFragment ExtractContents() => ExtractOrClone(extract: true);

    /// <summary>Copies what the range covers into a fragment.</summary>
    public DocumentFragment CloneContents() => ExtractOrClone(extract: false);

    // The extract and clone algorithm, which delete shares: the fragment holds what the range covers.
    private DocumentFragment ExtractOrClone(bool extract)
    {
        var document = StartContainer as Document ?? StartContainer.OwnerDocument ?? throw new InvalidOperationException("The range has no document.");
        var fragment = document.CreateDocumentFragment();
        if (Collapsed)
        {
            return fragment;
        }

        var (sn, so, en, eo) = (StartContainer, StartOffset, EndContainer, EndOffset);
        if (ReferenceEquals(sn, en) && sn is CharacterData sameData)
        {
            var clone = (CharacterData)sameData.CloneNode(deep: false);
            clone.Data = sameData.Data[so..eo];
            fragment.AppendChild(clone);
            if (extract)
            {
                sameData.ReplaceData(so, eo - so, string.Empty);
            }

            return fragment;
        }

        var common = sn;
        while (!RangeMath.IsInclusiveAncestor(common, en))
        {
            common = common.ParentNode!;
        }

        Node? firstPartial = RangeMath.IsInclusiveAncestor(sn, en) ? null : common.ChildNodes.First(IsPartiallyContained);
        Node? lastPartial = RangeMath.IsInclusiveAncestor(en, sn) ? null : common.ChildNodes.Last(IsPartiallyContained);
        var contained = common.ChildNodes.Where(IsContained).ToList();
        if (contained.Any(node => node is DocumentType))
        {
            throw new DomException(DomException.HierarchyRequestError, "The range contains a document type.");
        }

        Node newNode;
        int newOffset;
        if (RangeMath.IsInclusiveAncestor(sn, en))
        {
            (newNode, newOffset) = (sn, so);
        }
        else
        {
            var reference = sn;
            while (!RangeMath.IsInclusiveAncestor(reference.ParentNode!, en))
            {
                reference = reference.ParentNode!;
            }

            newNode = reference.ParentNode!;
            newOffset = RangeMath.IndexOf(reference) + 1;
        }

        if (firstPartial is CharacterData)
        {
            var data = (CharacterData)sn;
            var clone = (CharacterData)data.CloneNode(deep: false);
            clone.Data = data.Data[so..];
            fragment.AppendChild(clone);
            if (extract)
            {
                data.ReplaceData(so, data.Length - so, string.Empty);
            }
        }
        else if (firstPartial is not null)
        {
            var clone = firstPartial.CloneNode(deep: false);
            fragment.AppendChild(clone);
            var sub = new Range(document);
            sub.StartContainer = sn;
            sub.StartOffset = so;
            sub.EndContainer = firstPartial;
            sub.EndOffset = RangeMath.LengthOf(firstPartial);
            clone.AppendChild(sub.ExtractOrClone(extract));
        }

        foreach (var child in contained)
        {
            fragment.AppendChild(extract ? child : child.CloneNode(deep: true));
        }

        if (lastPartial is CharacterData)
        {
            var data = (CharacterData)en;
            var clone = (CharacterData)data.CloneNode(deep: false);
            clone.Data = data.Data[..eo];
            fragment.AppendChild(clone);
            if (extract)
            {
                data.ReplaceData(0, eo, string.Empty);
            }
        }
        else if (lastPartial is not null)
        {
            var clone = lastPartial.CloneNode(deep: false);
            fragment.AppendChild(clone);
            var sub = new Range(document);
            sub.StartContainer = lastPartial;
            sub.StartOffset = 0;
            sub.EndContainer = en;
            sub.EndOffset = eo;
            clone.AppendChild(sub.ExtractOrClone(extract));
        }

        if (extract)
        {
            StartContainer = EndContainer = newNode;
            StartOffset = EndOffset = newOffset;
        }

        return fragment;
    }

    /// <summary>Puts the node in at the start point (splitting text there) and, when the range was collapsed, makes the range cover it.</summary>
    /// <param name="node">the node, moved from where it is</param>
    /// <exception cref="DomException">the node cannot go there (<see cref="DomException.HierarchyRequestError"/>)</exception>
    public void InsertNode(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var start = StartContainer;
        if (start is ProcessingInstruction or Comment || (start is Text && start.ParentNode is null) || ReferenceEquals(node, start))
        {
            throw new DomException(DomException.HierarchyRequestError, "The node cannot be inserted here.");
        }

        var reference = start is Text ? start : start.ChildNodes.ElementAtOrDefault(StartOffset);
        var parent = reference is null ? start : reference.ParentNode!;
        if (start is Text startText)
        {
            reference = startText.SplitText(StartOffset);
        }

        if (ReferenceEquals(node, reference))
        {
            reference = reference!.NextSibling;
        }

        node.ParentNode?.RemoveChild(node);
        var newOffset = reference is null ? RangeMath.LengthOf(parent) : RangeMath.IndexOf(reference);
        newOffset += node is DocumentFragment ? RangeMath.LengthOf(node) : 1;
        parent.InsertBefore(node, reference);
        if (Collapsed)
        {
            EndContainer = parent;
            EndOffset = newOffset;
        }
    }

    /// <summary>Moves what the range covers into the new parent, which goes where the range was.</summary>
    /// <param name="newParent">the node that is to hold the content; its children are taken out first</param>
    /// <exception cref="DomException">the range partially covers a node that is not text (<see cref="DomException.InvalidStateError"/>)</exception>
    public void SurroundContents(Node newParent)
    {
        ArgumentNullException.ThrowIfNull(newParent);
        var common = CommonAncestorContainer;
        if ((StartContainer is not Text && IsPartiallyContained(StartContainer) && !ReferenceEquals(StartContainer, common))
            || (EndContainer is not Text && IsPartiallyContained(EndContainer) && !ReferenceEquals(EndContainer, common))
            || common.ChildNodes.Any(child => child is not Text && IsPartiallyContained(child)))
        {
            throw new DomException(DomException.InvalidStateError, "The range partially contains a node that is not text.");
        }

        if (newParent is Document or DocumentType or DocumentFragment)
        {
            throw new DomException(DomException.InvalidNodeTypeError, "The node cannot be a parent.");
        }

        var fragment = ExtractOrClone(extract: true);
        foreach (var child in newParent.ChildNodes.ToArray())
        {
            newParent.RemoveChild(child);
        }

        InsertNode(newParent);
        newParent.AppendChild(fragment);
        SelectNode(newParent);
    }

    /// <summary>Parses markup as for the node the range starts in and gives what it makes in a fragment (the standard's <c>createContextualFragment</c>).</summary>
    /// <param name="markup">the markup</param>
    public DocumentFragment CreateContextualFragment(string markup)
    {
        ArgumentNullException.ThrowIfNull(markup);
        var context = StartContainer is Element or Document or DocumentFragment ? StartContainer : StartContainer.ParentNode ?? StartContainer;
        var document = StartContainer as Document ?? StartContainer.OwnerDocument ?? throw new InvalidOperationException("The range has no document.");
        var fragment = document.CreateDocumentFragment();
        foreach (var child in Markup.ParseInContext(context is Document ? document : context, markup, declarativeShadowRoots: false).ChildNodes.ToArray())
        {
            fragment.AppendChild(child);
        }

        return fragment;
    }
}

// The arithmetic of boundary points (DOM Standard, "Range"): lengths, indexes, positions in tree order.
internal static class RangeMath
{
    internal static int LengthOf(Node node) => node switch
    {
        CharacterData data => data.Length,
        DocumentType => 0,
        _ => node.ChildNodes.Count,
    };

    internal static int IndexOf(Node node) => node.ParentNode is { } parent ? IndexIn(parent, node) : 0;

    private static int IndexIn(Node parent, Node node)
    {
        var children = parent.ChildNodes;
        for (var index = 0; index < children.Count; index++)
        {
            if (ReferenceEquals(children[index], node))
            {
                return index;
            }
        }

        return 0;
    }

    internal static bool IsInclusiveAncestor(Node ancestor, Node node)
    {
        for (Node? current = node; current is not null; current = current.ParentNode)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    // Whether a comes before b in tree order (both in the same tree).
    private static bool Precedes(Node a, Node b)
    {
        if (ReferenceEquals(a, b))
        {
            return false;
        }

        var chainA = new List<Node>();
        for (Node? n = a; n is not null; n = n.ParentNode)
        {
            chainA.Insert(0, n);
        }

        var chainB = new List<Node>();
        for (Node? n = b; n is not null; n = n.ParentNode)
        {
            chainB.Insert(0, n);
        }

        var i = 0;
        while (i < chainA.Count && i < chainB.Count && ReferenceEquals(chainA[i], chainB[i]))
        {
            i++;
        }

        if (i == chainA.Count)
        {
            return true;
        }

        if (i == chainB.Count)
        {
            return false;
        }

        return IndexOf(chainA[i]) < IndexOf(chainB[i]);
    }

    /// <summary>-1 when the first point is before the second, 0 when they are the same, 1 when it is after.</summary>
    internal static int ComparePoints(Node nodeA, int offsetA, Node nodeB, int offsetB)
    {
        if (ReferenceEquals(nodeA, nodeB))
        {
            return offsetA.CompareTo(offsetB);
        }

        if (Precedes(nodeB, nodeA) && !IsInclusiveAncestor(nodeB, nodeA))
        {
            return -ComparePoints(nodeB, offsetB, nodeA, offsetA);
        }

        if (IsInclusiveAncestor(nodeA, nodeB))
        {
            var child = nodeB;
            while (!ReferenceEquals(child.ParentNode, nodeA))
            {
                child = child.ParentNode!;
            }

            return IndexOf(child) < offsetA ? 1 : -1;
        }

        if (IsInclusiveAncestor(nodeB, nodeA))
        {
            return -ComparePoints(nodeB, offsetB, nodeA, offsetA);
        }

        return -1;
    }
}

public sealed partial class Document
{
    private List<WeakReference<Range>>? _ranges;

    internal void TrackRange(Range range)
    {
        _ranges ??= [];
        _ranges.RemoveAll(each => !each.TryGetTarget(out _));
        _ranges.Add(new WeakReference<Range>(range));
    }

    private IEnumerable<Range> LiveRanges()
    {
        if (_ranges is null)
        {
            yield break;
        }

        foreach (var reference in _ranges.ToArray())
        {
            if (reference.TryGetTarget(out var range))
            {
                yield return range;
            }
        }
    }

    /// <summary>Moves the live ranges that point into text whose data was replaced (the standard's "replace data" steps for ranges).</summary>
    internal void AdjustRangesForData(Node node, int offset, int count, int replacementLength)
    {
        foreach (var range in LiveRanges())
        {
            if (ReferenceEquals(range.StartContainer, node) && range.StartOffset > offset && range.StartOffset <= offset + count)
            {
                range.StartOffset = offset;
            }
            else if (ReferenceEquals(range.StartContainer, node) && range.StartOffset > offset + count)
            {
                range.StartOffset += replacementLength - count;
            }

            if (ReferenceEquals(range.EndContainer, node) && range.EndOffset > offset && range.EndOffset <= offset + count)
            {
                range.EndOffset = offset;
            }
            else if (ReferenceEquals(range.EndContainer, node) && range.EndOffset > offset + count)
            {
                range.EndOffset += replacementLength - count;
            }
        }
    }

    /// <summary>The live ranges follow what happened to the children of a node: points inside removed nodes move to where they were, and offsets after a change shift.</summary>
    internal void AdjustRangesForChildList(MutationRecord record)
    {
        if (_ranges is null)
        {
            return;
        }

        var parent = record.Target;
        var siblings = parent.ChildNodes.ToList();
        var at = record.PreviousSibling is null ? 0 : siblings.IndexOf(record.PreviousSibling) + 1;
        foreach (var removed in record.RemovedNodes)
        {
            foreach (var range in LiveRanges())
            {
                if (RangeMath.IsInclusiveAncestor(removed, range.StartContainer))
                {
                    range.StartContainer = parent;
                    range.StartOffset = at;
                }
                else if (ReferenceEquals(range.StartContainer, parent) && range.StartOffset > at)
                {
                    range.StartOffset--;
                }

                if (RangeMath.IsInclusiveAncestor(removed, range.EndContainer))
                {
                    range.EndContainer = parent;
                    range.EndOffset = at;
                }
                else if (ReferenceEquals(range.EndContainer, parent) && range.EndOffset > at)
                {
                    range.EndOffset--;
                }
            }
        }

        if (record.AddedNodes.Count > 0)
        {
            var index = siblings.IndexOf(record.AddedNodes[0]);
            if (index >= 0)
            {
                foreach (var range in LiveRanges())
                {
                    if (ReferenceEquals(range.StartContainer, parent) && range.StartOffset > index)
                    {
                        range.StartOffset += record.AddedNodes.Count;
                    }

                    if (ReferenceEquals(range.EndContainer, parent) && range.EndOffset > index)
                    {
                        range.EndOffset += record.AddedNodes.Count;
                    }
                }
            }
        }
    }

    /// <summary>The live ranges after a text node was split: points past the split move to the new node, and a point in the parent just after the old node moves past the new one.</summary>
    internal void AdjustRangesForSplit(Text node, Text tail, Node parent, int offset, int index)
    {
        foreach (var range in LiveRanges())
        {
            if (ReferenceEquals(range.StartContainer, node) && range.StartOffset > offset)
            {
                range.StartContainer = tail;
                range.StartOffset -= offset;
            }

            if (ReferenceEquals(range.EndContainer, node) && range.EndOffset > offset)
            {
                range.EndContainer = tail;
                range.EndOffset -= offset;
            }

            if (ReferenceEquals(range.StartContainer, parent) && range.StartOffset == index + 1)
            {
                range.StartOffset++;
            }

            if (ReferenceEquals(range.EndContainer, parent) && range.EndOffset == index + 1)
            {
                range.EndOffset++;
            }
        }
    }

    /// <summary>Makes a range that is collapsed at the start of the document (the standard's <c>createRange</c>).</summary>
    public Range CreateRange() => new(this);
}
