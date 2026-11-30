using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>What <see cref="Element.AssignedNodes(AssignedNodesOptions)"/> answers.</summary>
public readonly record struct AssignedNodesOptions
{
    /// <summary>Whether a slot that is assigned to another slot is replaced by what that slot has, and an empty slot by its fallback content (the standard's "find flattened slottables").</summary>
    public bool Flatten { get; init; }
}

// The slot algorithms of the DOM Standard (Slottable and HTMLSlotElement), over the elements of a shadow tree.
internal static class SlotAlgorithms
{
    /// <summary>The slot the node, a child of a shadow host, is assigned to whatever the root's mode is (a host of the engine sees closed roots; the public <c>assignedSlot</c> does not).</summary>
    internal static Element? AssignedSlotAnyMode(Node node) =>
        node.ParentNode is Element { AttachedShadowRoot: { } shadow } && Slots.SlotFor(shadow, node) is { } slot ? slot : null;

    /// <summary>The nodes of the host assigned to <paramref name="slot"/>, in order; empty for an element that is not a slot of a shadow tree.</summary>
    internal static List<Node> AssignedNodesOf(Element slot)
    {
        if (!slot.IsHtmlElement || slot.LocalName != "slot" || slot.GetRootNode() is not ShadowRoot shadow)
        {
            return [];
        }

        var assigned = shadow.Host.ChildNodes.Where(node => ReferenceEquals(Slots.SlotFor(shadow, node), slot)).ToList();
        if (shadow.SlotAssignment == SlotAssignmentMode.Manual && shadow.ManualAssignments.TryGetValue(slot, out var order))
        {
            assigned = [.. order.Where(assigned.Contains)];
        }

        return assigned;
    }

    /// <summary>"Find flattened slottables": a slot assigned to another slot is replaced by what that slot has, and an empty slot by its fallback content.</summary>
    internal static List<Node> FlattenedNodesOf(Element slot)
    {
        var assigned = AssignedNodesOf(slot);
        var result = new List<Node>();
        if (assigned.Count == 0)
        {
            assigned = [.. slot.ChildNodes];
        }

        foreach (var node in assigned)
        {
            if (node is Element { IsHtmlElement: true, LocalName: "slot" } inner && inner.GetRootNode() is ShadowRoot)
            {
                result.AddRange(FlattenedNodesOf(inner));
            }
            else
            {
                result.Add(node);
            }
        }

        return result;
    }

    /// <summary>Assigns <paramref name="nodes"/> to the slot when its shadow root has manual slot assignment: a node that is not a child of the host is ignored, and one given before goes to this slot.</summary>
    internal static void Assign(Element slot, IReadOnlyList<Node> nodes)
    {
        if (!slot.IsHtmlElement || slot.LocalName != "slot" || slot.GetRootNode() is not ShadowRoot { SlotAssignment: SlotAssignmentMode.Manual } shadow)
        {
            return;
        }

        var given = new List<Node>();
        foreach (var node in nodes)
        {
            if (!ReferenceEquals(node.ParentNode, shadow.Host) || node is not (Element or Text))
            {
                continue;
            }

            foreach (var list in shadow.ManualAssignments.Values)
            {
                list.Remove(node);
            }

            given.Add(node);
        }

        shadow.ManualAssignments[slot] = given;
        shadow.OwnerDocument?.RaiseMutation(new MutationRecord(MutationKind.Attributes, slot, [], [], AttributeName: "slot-assignment"), observable: false);
    }
}

public partial class Element
{
    /// <summary>The <c>slot</c> attribute: the name of the slot of the parent's shadow tree that this element is assigned to (the standard's <c>Slottable.slot</c>).</summary>
    public string Slot
    {
        get => GetAttribute("slot") ?? string.Empty;
        set => SetAttribute("slot", value);
    }

    /// <summary>The slot of an <b>open</b> shadow tree that this element, a child of its host, is assigned to, or null (the standard's <c>assignedSlot</c>).</summary>
    public Element? AssignedSlot => SlotAlgorithms.AssignedSlotAnyMode(this) is { } slot && slot.GetRootNode() is ShadowRoot { Mode: ShadowRootMode.Open } ? slot : null;

    /// <summary>For a <c>slot</c> element of a shadow tree, the nodes of the host assigned to it (the standard's <c>assignedNodes</c>); empty for any other element.</summary>
    /// <param name="options">whether to flatten nested slots and fallback content</param>
    public IReadOnlyList<Node> AssignedNodes(AssignedNodesOptions options = default) =>
        options.Flatten ? [.. SlotAlgorithms.FlattenedNodesOf(this)] : [.. SlotAlgorithms.AssignedNodesOf(this)];

    /// <summary>As <see cref="AssignedNodes(AssignedNodesOptions)"/>, only the elements (the standard's <c>assignedElements</c>).</summary>
    /// <param name="options">whether to flatten nested slots and fallback content</param>
    public IReadOnlyList<Element> AssignedElements(AssignedNodesOptions options = default) => [.. AssignedNodes(options).OfType<Element>()];

    /// <summary>For a <c>slot</c> of a shadow tree with manual slot assignment, assigns the nodes to it (the standard's <c>assign</c>); a node that is not a child of the host is ignored.</summary>
    /// <param name="nodes">the elements and text nodes to assign</param>
    public void Assign(params Node[] nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        SlotAlgorithms.Assign(this, nodes);
    }
}

public partial class Text
{
    /// <summary>The slot of an <b>open</b> shadow tree that this text node, a child of its host, is assigned to, or null (the standard's <c>assignedSlot</c>).</summary>
    public Element? AssignedSlot => SlotAlgorithms.AssignedSlotAnyMode(this) is { } slot && slot.GetRootNode() is ShadowRoot { Mode: ShadowRootMode.Open } ? slot : null;
}

public abstract partial class Node
{
    /// <summary>The slot an element or text node that a shadow host has as a child is assigned to (the standard's "find a slot"); with <paramref name="openOnly"/> only a slot in an open shadow tree, which is what <c>assignedSlot</c> gives. Null for any other node.</summary>
    /// <param name="openOnly">whether a slot in a closed tree is left out</param>
    /// <returns>the slot, or null</returns>
    public Element? FindSlot(bool openOnly = false) =>
        SlotAlgorithms.AssignedSlotAnyMode(this) is { } slot && (!openOnly || slot.GetRootNode() is ShadowRoot { Mode: ShadowRootMode.Open }) ? slot : null;
}
