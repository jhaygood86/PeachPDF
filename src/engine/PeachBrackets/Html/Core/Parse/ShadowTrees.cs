using PeachBrackets.Html.Dom;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Html.Parse
{
    /// <summary>
    /// Makes the tree the cascade, layout and paint work on - the flat tree - out of a document tree that has shadow trees in it (DOM Standard §4.2.2.4,
    /// "flat tree"). Until then a shadow host's boxes are its light children, the way a script sees it, and its shadow tree hangs off the host without being
    /// among its boxes; afterwards the host's boxes are its shadow tree's, a <c>slot</c> holds the nodes assigned to it (or its fallback content when none
    /// are), and a light child that no slot takes is in no box's list, so it is not styled or laid out.
    /// <para>
    /// What a selector or a script asks of the tree is still answered by the DOM: the light children a host kept are its <see cref="CssBox.DomChildren"/>,
    /// and a box that moved has the parent it had in <see cref="CssBox.DomParentOverride"/>.
    /// </para>
    /// </summary>
    internal static class ShadowTrees
    {
        /// <summary>Whether any element of the tree (or of a shadow tree in it) has a shadow root.</summary>
        internal static bool Contains(CssBox box)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            if (box.ShadowRoot is not null)
                return true;

            foreach (var child in box.Boxes)
            {
                if (Contains(child))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Moves what each <c>template</c> element holds into a holder of its own, as the DOM keeps template contents: a template has no children, and its
        /// <c>content</c> is a fragment. Done for the tree a script host works on; the style and layout of a document never look inside a template.
        /// </summary>
        internal static void DetachTemplateContents(CssBox box)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            if (box.HtmlTag is { } tag && !box.IsWithinForeignContent && tag.Name.Equals("template", StringComparison.OrdinalIgnoreCase) && box.TemplateContent is null)
            {
                var content = new CssBox(null, null);
                content.SetAllBoxes(box);
                box.TemplateContent = content;
                DetachTemplateContents(content);
                return;
            }

            foreach (var child in box.Boxes.ToArray())
                DetachTemplateContents(child);

            if (box.ShadowRoot is { } shadow)
                DetachTemplateContents(shadow.Root);
        }

        /// <summary>Every shadow root in the tree, hosts before the hosts inside their trees, in document order.</summary>
        internal static List<ShadowRootInfo> Roots(CssBox root)
        {
            var roots = new List<ShadowRootInfo>();
            Collect(root, roots);
            return roots;

            static void Collect(CssBox box, List<ShadowRootInfo> roots)
            {
                PeachBrackets.Utilities.StackGuard.Ensure();

                if (box.ShadowRoot is { } shadow)
                {
                    roots.Add(shadow);
                    foreach (var child in shadow.Root.Boxes)
                        Collect(child, roots);
                }

                foreach (var child in box.DomChildrenOrBoxes)
                    Collect(child, roots);
            }
        }

        /// <summary>
        /// Makes the document tree the flat tree. Does nothing when no element has a shadow root. A tree that was made flat must not be made flat again.
        /// </summary>
        /// <param name="root">the root of the document tree</param>
        internal static void Flatten(CssBox root)
        {
            if (!Contains(root))
                return;

            Walk(root, scope: null);
        }

        // Post-order over the DOM, shadow trees included: what is inside a host (its shadow tree, and the light children that go into its slots) is flat
        // before the host is, so a slot that is itself a light child of a host further in is already holding what was assigned to it.
        private static void Walk(CssBox box, ShadowRootInfo? scope)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            box.TreeScope = scope;

            if (box.ShadowRoot is { } shadow)
            {
                shadow.Root.TreeScope = shadow;
                foreach (var child in shadow.Root.Boxes.ToArray())
                    Walk(child, shadow);
            }

            foreach (var child in box.DomChildrenOrBoxes.ToArray())
                Walk(child, scope);

            if (box.ShadowRoot is { Flattened: false } host)
                Attach(box, host);
        }

        private static void Attach(CssBox host, ShadowRootInfo shadow)
        {
            var light = new List<CssBox>(host.Boxes);
            host.DomChildren = light;

            // The slots of this shadow tree, in tree order: a slot of the tree of a host inside it is that host's light child, and counts here.
            var slots = new List<CssBox>();
            CollectSlots(shadow.Root, slots);

            Dictionary<CssBox, List<CssBox>> assigned = new(ReferenceEqualityComparer.Instance);
            foreach (var node in light)
            {
                if (SlotIn(shadow, node, slots) is not { } slot)
                    continue;

                if (!assigned.TryGetValue(slot, out var nodes))
                    assigned[slot] = nodes = [];

                nodes.Add(node);
                node.AssignedSlot = slot;
            }

            foreach (var slot in slots)
                slot.IsShadowSlot = true;

            foreach (var (slot, nodes) in assigned)
            {
                // The fallback content stays the slot's in the DOM but is not shown while anything is assigned.
                var fallback = new List<CssBox>(slot.Boxes);
                slot.DomChildren = fallback;
                foreach (var child in fallback)
                {
                    child.DomParentOverride = slot;
                    child.DetachFromFlatTree();
                }

                slot.ReplaceBoxesWithFlatChildren(nodes);
            }

            foreach (var node in light)
            {
                node.DomParentOverride = host;
                if (node.AssignedSlot is null)
                    node.DetachFromFlatTree();
            }

            foreach (var child in shadow.Root.Boxes)
                child.DomParentOverride = shadow.Root;

            host.ReplaceBoxesWithFlatChildren(shadow.Root.Boxes);
            shadow.Flattened = true;
        }

        /// <summary>
        /// The slot a node the host has as a child is assigned to, as the DOM has it: the first slot of the shadow tree, in tree order, whose name is the node's
        /// <c>slot</c> attribute (a text node has none, so it goes to the unnamed slot). Null for a node nothing takes, and always when slots are assigned by script.
        /// </summary>
        internal static CssBox? SlotFor(ShadowRootInfo shadow, CssBox node)
        {
            var slots = new List<CssBox>();
            CollectSlots(shadow.Root, slots);
            return SlotIn(shadow, node, slots);
        }

        private static CssBox? SlotIn(ShadowRootInfo shadow, CssBox node, List<CssBox> slots)
        {
            if (node.HtmlTag is null && node.Text is null)
                return null;

            if (shadow.ManualSlotAssignment)
            {
                foreach (var (slot, given) in shadow.ManualAssignments)
                {
                    if (given.Contains(node) && slots.Contains(slot))
                        return slot;
                }

                return null;
            }

            var name = node.HtmlTag?.TryGetAttribute("slot") ?? string.Empty;
            return slots.FirstOrDefault(slot => string.Equals(SlotName(slot), name, StringComparison.Ordinal));
        }

        /// <summary>The slot elements of a tree, in tree order (not crossing into shadow trees inside it).</summary>
        internal static void CollectSlotsOf(CssBox root, List<CssBox> slots) => CollectSlots(root, slots);

        private static string SlotName(CssBox slot) => slot.HtmlTag?.TryGetAttribute("name") ?? string.Empty;

        // The slot elements of a tree, which does not extend into the shadow trees inside it: those have slots of their own.
        private static void CollectSlots(CssBox box, List<CssBox> slots)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            foreach (var child in box.DomChildrenOrBoxes)
            {
                if (child.HtmlTag is { } tag && !child.IsWithinForeignContent && tag.Name.Equals("slot", StringComparison.OrdinalIgnoreCase))
                    slots.Add(child);

                CollectSlots(child, slots);
            }
        }
    }
}
