using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>Which slot of a shadow tree a child of its host is assigned to (DOM Standard, "find a slot").</summary>
internal static class Slots
{
    /// <summary>The slot elements of a tree in tree order, not going into the shadow trees inside it (those have slots of their own).</summary>
    public static List<Element> CollectSlots(Node root)
    {
        var slots = new List<Element>();
        Collect(root, slots);
        return slots;

        static void Collect(Node node, List<Element> slots)
        {
            foreach (var child in node.ChildNodes)
            {
                if (child is Element element)
                {
                    if (element is { IsHtmlElement: true, LocalName: "slot" })
                    {
                        slots.Add(element);
                    }

                    Collect(element, slots);
                }
            }
        }
    }

    /// <summary>The slot <paramref name="node"/>, a child of the root's host, is assigned to, or null.</summary>
    public static Element? SlotFor(ShadowRoot root, Node node)
    {
        if (node is not (Element or Text))
        {
            return null;
        }

        var slots = CollectSlots(root);
        if (root.SlotAssignment == SlotAssignmentMode.Manual)
        {
            foreach (var (slot, given) in root.ManualAssignments)
            {
                if (given.Contains(node) && slots.Contains(slot))
                {
                    return slot;
                }
            }

            return null;
        }

        // By name: an element goes to the first slot named by its slot attribute (the unnamed slot takes the ones with none), and text to the unnamed one.
        var wanted = node is Element element ? element.GetAttribute("slot") ?? string.Empty : string.Empty;
        return slots.FirstOrDefault(slot => (slot.GetAttribute("name") ?? string.Empty) == wanted);
    }
}
