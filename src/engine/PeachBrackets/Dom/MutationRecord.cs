using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>What kind of change a <see cref="MutationRecord"/> describes.</summary>
public enum MutationKind
{
    /// <summary>An attribute was set, changed or removed.</summary>
    Attributes,

    /// <summary>The data of a text, comment or processing instruction node changed.</summary>
    CharacterData,

    /// <summary>Nodes were added to or removed from the children of a node.</summary>
    ChildList,
}

/// <summary>
/// One change to a tree, as the standard's <see href="https://developer.mozilla.org/docs/Web/API/MutationRecord">MutationRecord</see> describes it, raised
/// by <see cref="Document.Mutated"/> as it happens.
/// </summary>
/// <param name="Kind">what changed</param>
/// <param name="Target">the node that changed: the one whose attribute, data or children were changed</param>
/// <param name="AddedNodes">the nodes a child-list change added (empty otherwise)</param>
/// <param name="RemovedNodes">the nodes a child-list change removed (empty otherwise)</param>
/// <param name="PreviousSibling">for a child-list change, the sibling before the added or removed nodes</param>
/// <param name="NextSibling">for a child-list change, the sibling after the added or removed nodes</param>
/// <param name="AttributeName">the local name of the attribute an attribute change is about</param>
/// <param name="AttributeNamespace">the namespace of that attribute, or null</param>
/// <param name="OldValue">the attribute value or data before the change (null when there was none)</param>
public sealed record MutationRecord(
    MutationKind Kind,
    Node Target,
    IReadOnlyList<Node> AddedNodes,
    IReadOnlyList<Node> RemovedNodes,
    Node? PreviousSibling = null,
    Node? NextSibling = null,
    string? AttributeName = null,
    string? AttributeNamespace = null,
    string? OldValue = null);
