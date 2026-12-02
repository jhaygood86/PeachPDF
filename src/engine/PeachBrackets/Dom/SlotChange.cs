using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

public sealed partial class Document
{
    // slotchange: a slot whose assigned nodes changed gets the event (bubbling, not composed) on a microtask after the change that made it so (DOM Standard "signal a slot change").
    // The document keeps what each slot had when it was last looked at, and looks again after a change that can move a node from one slot to another.
    private Dictionary<Element, List<Node>>? _slotSnapshots;
    private bool _slotSignalQueued;

    /// <summary>Remembers what each slot has now, so that a later change is noticed and told (<c>slotchange</c>). A document is armed when a shadow root is attached with <see cref="Element.AttachShadow"/>, or a subtree that has one is inserted; a host calls this for a page it parsed.</summary>
    public void TrackSlotChanges()
    {
        if (_slotSnapshots is not null)
        {
            return;
        }

        _slotSnapshots = [];
        if (!AnyShadowRoot(this))
        {
            return;
        }

        foreach (var slot in AllSlots(this))
        {
            _slotSnapshots[slot] = slot.AssignedNodes().ToList();
        }
    }

    private static bool AnyShadowRoot(Node node)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child is Element { AttachedShadowRoot: not null } || (child is Element element && AnyShadowRoot(element)))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<Element> AllSlots(Node node)
    {
        foreach (var child in node.ChildNodes.ToArray())
        {
            if (child is not Element element)
            {
                continue;
            }

            if (element.IsHtmlElement && element.LocalName == "slot" && element.GetRootNode() is ShadowRoot)
            {
                yield return element;
            }

            foreach (var inner in AllSlots(element))
            {
                yield return inner;
            }

            if (element.AttachedShadowRoot is { } shadow)
            {
                foreach (var inner in AllSlots(shadow))
                {
                    yield return inner;
                }
            }
        }
    }

    // A change was made: look again at the slots after it, unless nothing in the document can be assigned to one.
    internal void NoteSlotMutation(MutationRecord record)
    {
        if (_slotSnapshots is null)
        {
            // A subtree with a shadow root arms the document (what a script that makes shadow trees expects slotchange for).
            if (record.AddedNodes.Any(added => added is Element element && (element.AttachedShadowRoot is not null || AnyShadowRoot(element))))
            {
                TrackSlotChanges();
            }

            return;
        }

        if (record.Kind == MutationKind.CharacterData || _slotSignalQueued)
        {
            return;
        }

        if (record.Kind == MutationKind.Attributes && record.AttributeName is not ("slot" or "name" or "slot-assignment"))
        {
            return;
        }

        _slotSignalQueued = true;
        Microtasks.Enqueue(SignalSlotChanges);
    }

    private void SignalSlotChanges()
    {
        _slotSignalQueued = false;
        var snapshots = _slotSnapshots;
        if (snapshots is null)
        {
            return;
        }

        var changed = new List<Element>();
        foreach (var slot in AllSlots(this))
        {
            var now = slot.AssignedNodes();
            snapshots.TryGetValue(slot, out var before);
            if (!now.SequenceEqual(before ?? []))
            {
                snapshots[slot] = [.. now];
                changed.Add(slot);
            }
        }

        foreach (var slot in changed)
        {
            slot.DispatchTrustedEvent(new Event("slotchange", new EventInit { Bubbles = true }));
        }
    }
}
