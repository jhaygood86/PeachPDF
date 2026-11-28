using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using PeachBrackets.ScriptHosting;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Scripting.Internal;

// Shadow DOM (DOM Standard §4.8, HTML Standard "HTMLSlotElement"): attachShadow, the ShadowRoot interface, slots and what is assigned to them. Scripts work on
// the live DOM, where a host's children are its light children and its shadow tree hangs off it; the flat tree is made when the document is styled.
internal sealed partial class ScriptRuntime
{
    private ObjectInstance ShadowRootPrototype = null!;

    private void InstallShadowDom()
    {
        ShadowRootPrototype = new JsObject(Engine) { Prototype = FragmentPrototype };
        var p = ShadowRootPrototype;

        Js.Accessor(Engine, p, "mode", self => Js.Str(Sn(self).ShadowRootOptions is { Closed: true } ? "closed" : "open"));
        Js.Accessor(Engine, p, "host", self => WrapOrNull(Sn(self).Host));
        Js.Accessor(Engine, p, "delegatesFocus", self => Js.Bool(Sn(self).ShadowRootOptions is { DelegatesFocus: true }));
        Js.Accessor(Engine, p, "slotAssignment", self => Js.Str(Sn(self).ShadowRootOptions is { ManualSlotAssignment: true } ? "manual" : "named"));
        Js.Accessor(Engine, p, "clonable", self => Js.Bool(Sn(self).ShadowRootOptions is { Clonable: true }));
        Js.Accessor(Engine, p, "serializable", self => Js.Bool(Sn(self).ShadowRootOptions is { Serializable: true }));
        Js.Accessor(Engine, p, "innerHTML", self => Js.Str(Sn(self).InnerHtml), (self, value) => Sn(self).InnerHtml = value.IsNull() ? string.Empty : Js.AsText(value));
        Js.Method(Engine, p, "setHTMLUnsafe", 1, (self, args) =>
        {
            Sn(self).SetHtmlUnsafe(Js.AsText(Js.Arg(args, 0)));
            return JsValue.Undefined;
        });
        Js.Accessor(Engine, p, "activeElement", _ => JsValue.Null);
        Js.Method(Engine, p, "getHTML", 0, (self, args) => Js.Str(GetHtmlOf(Sn(self), Js.Arg(args, 0))));

        // NonElementParentNode: a fragment and a shadow root find an element by id among their descendants.
        Js.Method(Engine, FragmentPrototype, "getElementById", 1, (self, args) =>
        {
            var id = Js.AsText(Js.Arg(args, 0));
            return id.Length == 0 ? JsValue.Null : WrapOrNull(DescendantElements(Sn(self)).FirstOrDefault(e => e.GetAttribute("id") == id));
        });

        // Element
        var element = ElementPrototype;
        Js.Method(Engine, element, "getHTML", 0, (self, args) => Js.Str(GetHtmlOf(Sn(self), Js.Arg(args, 0))));
        Js.Method(Engine, element, "attachShadow", 1, (self, args) => AttachShadow(Node(self), Js.Arg(args, 0)));
        Js.Accessor(Engine, element, "shadowRoot", self => Sn(self).ShadowRoot is { ShadowRootOptions: { Closed: false } } root ? Wrap(root) : JsValue.Null);
        Js.Accessor(Engine, element, "slot", self => Js.Str(Sn(self).GetAttribute("slot") ?? string.Empty), (self, value) => Sn(self).SetAttribute("slot", Js.AsText(value)));

        // Slottable: an element or text node a host has as a child.
        JsValue AssignedSlot(JsValue self) =>
            Sn(self).AssignedSlot is { } slot && slot.GetRootNode(composed: false).ShadowRootOptions is { Closed: false } ? Wrap(slot) : JsValue.Null;
        Js.Accessor(Engine, element, "assignedSlot", AssignedSlot);
        Js.Accessor(Engine, TextPrototype, "assignedSlot", AssignedSlot);

        Js.Method(Engine, NodePrototype, "getRootNode", 0, (self, args) =>
        {
            var composed = Js.Arg(args, 0) is ObjectInstance options && TypeConverter.ToBoolean(options.Get("composed"));
            return Wrap(Sn(self).GetRootNode(composed));
        });
    }

    // getHTML({ serializableShadowRoots, shadowRoots }): the node's inner HTML with shadow trees written as declarative templates.
    private static string GetHtmlOf(ScriptNode node, JsValue options)
    {
        var serializable = false;
        List<ScriptNode>? roots = null;
        if (options is ObjectInstance dictionary)
        {
            serializable = TypeConverter.ToBoolean(dictionary.Get("serializableShadowRoots"));
            if (dictionary.Get("shadowRoots") is ObjectInstance list && list.Get("length") is { } length)
            {
                roots = [];
                var count = (int)TypeConverter.ToNumber(length);
                for (var i = 0; i < count; i++)
                {
                    if (list.Get(i.ToString(System.Globalization.CultureInfo.InvariantCulture)) is NodeObject root && root.Node.Kind == ScriptNodeKind.ShadowRoot)
                        roots.Add(root.Node);
                }
            }
        }

        return node.GetHtml(serializable, roots);
    }

    private static IEnumerable<ScriptNode> DescendantElements(ScriptNode node)
    {
        foreach (var child in node.ChildElements)
        {
            yield return child;
            foreach (var inner in DescendantElements(child))
                yield return inner;
        }
    }

    private JsValue AttachShadow(NodeObject hostObject, JsValue init)
    {
        var host = hostObject.Node;

        // Only an element in the HTML namespace can have a shadow root.
        if (hostObject.NamespaceInfo is { Namespace: { } ns } && ns != HtmlNamespace || host.ForeignNamespace is not null)
            throw DomError("NotSupportedError", "Only an HTML element can have a shadow root.");

        if (init is not ObjectInstance options)
            throw TypeError("Failed to execute 'attachShadow' on 'Element': The provided value is not of type 'ShadowRootInit'.");

        var mode = TypeConverter.ToString(options.Get("mode"));
        if (mode is not ("open" or "closed"))
            throw TypeError($"Failed to execute 'attachShadow' on 'Element': The provided value '{mode}' is not a valid enum value of type ShadowRootMode.");

        var slotAssignment = options.Get("slotAssignment") is { } assignment && !assignment.IsUndefined() ? TypeConverter.ToString(assignment) : "named";
        if (slotAssignment is not ("named" or "manual"))
            throw TypeError($"Failed to execute 'attachShadow' on 'Element': The provided value '{slotAssignment}' is not a valid enum value of type SlotAssignmentMode.");

        try
        {
            _anyShadow = true;
            return Wrap(host.AttachShadow(new ScriptShadowRootOptions(
                Closed: mode == "closed",
                DelegatesFocus: TypeConverter.ToBoolean(options.Get("delegatesFocus")),
                Clonable: TypeConverter.ToBoolean(options.Get("clonable")),
                Serializable: TypeConverter.ToBoolean(options.Get("serializable")),
                ManualSlotAssignment: slotAssignment == "manual")));
        }
        catch (System.NotSupportedException error)
        {
            throw DomError("NotSupportedError", error.Message);
        }
        catch (System.InvalidOperationException error)
        {
            throw DomError("NotSupportedError", error.Message);
        }
    }

    // slotchange: a slot whose assigned nodes changed gets the event (bubbling, not composed) on a microtask after the change that made it so (DOM Standard "signal a slot change").
    private readonly Dictionary<ScriptNode, List<ScriptNode>> _slotSnapshots = [];
    private bool _slotSignalQueued;
    private bool _anyShadow;

    private IEnumerable<ScriptNode> AllSlots(ScriptNode node)
    {
        foreach (var child in node.ChildElements)
        {
            if (string.Equals(child.TagName, "slot", System.StringComparison.OrdinalIgnoreCase) && child.GetRootNode(composed: false).Kind == ScriptNodeKind.ShadowRoot)
                yield return child;

            foreach (var inner in AllSlots(child))
                yield return inner;
            if (child.ShadowRoot is { } shadow)
            {
                foreach (var inner in AllSlots(shadow))
                    yield return inner;
            }
        }
    }

    /// <summary>Remembers what each slot has now, so a later change is noticed; called before the scripts run.</summary>
    private void SnapshotSlots()
    {
        _slotSnapshots.Clear();
        _anyShadow = HasShadowRoot(Document.Root);
        foreach (var slot in AllSlots(Document.Root))
            _slotSnapshots[slot] = [.. slot.AssignedNodes];
    }

    private static bool HasShadowRoot(ScriptNode node) => node.ChildElements.Any(child => child.ShadowRoot is not null || HasShadowRoot(child));

    private void NoteSlotMutation(ScriptMutation mutation)
    {
        // Nothing to signal in a document with no shadow tree (the common case), so it pays nothing.
        if (!_anyShadow && mutation.Added?.Any(added => added.Kind == ScriptNodeKind.Element && (added.ShadowRoot is not null || HasShadowRoot(added))) == true)
            _anyShadow = true;
        if (!_anyShadow || mutation.Kind == ScriptMutationKind.CharacterData || _slotSignalQueued)
            return;
        if (mutation.Kind == ScriptMutationKind.Attributes && mutation.AttributeName is not ("slot" or "name" or "slot-assignment"))
            return;

        _slotSignalQueued = true;
        Engine.Evaluate("(function (f) { Promise.resolve().then(f); })").Call(JsValue.Undefined, [Js.Function(Engine, "signalSlots", 0, (_, _) =>
        {
            _slotSignalQueued = false;
            var changed = new List<ScriptNode>();
            foreach (var slot in AllSlots(Document.Root))
            {
                var now = slot.AssignedNodes;
                _slotSnapshots.TryGetValue(slot, out var before);
                if (!now.SequenceEqual(before ?? []))
                {
                    _slotSnapshots[slot] = [.. now];
                    changed.Add(slot);
                }
            }

            foreach (var slot in changed)
                FireEvent(Wrap(slot), "slotchange", bubbles: true, cancelable: false);

            return JsValue.Undefined;
        })]);
    }

    // HTMLSlotElement: the nodes of the host that are assigned to the slot.
    private void InstallSlotElement(ObjectInstance p)
    {
        Js.Accessor(Engine, p, "name", self => Js.Str(Sn(self).GetAttribute("name") ?? string.Empty), (self, value) => Sn(self).SetAttribute("name", Js.AsText(value)));
        Js.Method(Engine, p, "assign", 0, (self, args) =>
        {
            Sn(self).AssignSlottables([.. args.OfType<NodeObject>().Select(n => n.Node)]);
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "assignedNodes", 0, (self, args) =>
            WrapList(AssignedNodesOf(Sn(self), Js.Arg(args, 0) is ObjectInstance options && TypeConverter.ToBoolean(options.Get("flatten")))));
        Js.Method(Engine, p, "assignedElements", 0, (self, args) =>
            WrapList(AssignedNodesOf(Sn(self), Js.Arg(args, 0) is ObjectInstance options && TypeConverter.ToBoolean(options.Get("flatten"))).Where(node => node.Kind == ScriptNodeKind.Element)));
    }

    // "Find flattened slottables" (DOM Standard): a slot assigned to another slot is replaced by what that slot has, and an empty slot by its fallback content.
    private static List<ScriptNode> AssignedNodesOf(ScriptNode slot, bool flatten)
    {
        var assigned = slot.AssignedNodes;
        if (!flatten)
            return [.. assigned];

        var result = new List<ScriptNode>();
        if (assigned.Count == 0)
            assigned = slot.Children;

        foreach (var node in assigned)
        {
            if (node.Kind == ScriptNodeKind.Element && node.TagName is { } tag && tag.Equals("slot", System.StringComparison.OrdinalIgnoreCase) && node.GetRootNode(composed: false).Kind == ScriptNodeKind.ShadowRoot)
                result.AddRange(AssignedNodesOf(node, flatten: true));
            else
                result.Add(node);
        }

        return result;
    }
}
