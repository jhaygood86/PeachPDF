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

        DomShadowRoot Root(JsValue self) => Sn(self) as DomShadowRoot ?? throw TypeError("Illegal invocation");
        Js.Accessor(Engine, p, "mode", self => Js.Str(Root(self).Mode == PeachBrackets.Dom.ShadowRootMode.Closed ? "closed" : "open"));
        Js.Accessor(Engine, p, "host", self => WrapOrNull(Root(self).Host));
        Js.Accessor(Engine, p, "delegatesFocus", self => Js.Bool(Root(self).DelegatesFocus));
        Js.Accessor(Engine, p, "slotAssignment", self => Js.Str(Root(self).SlotAssignment == PeachBrackets.Dom.SlotAssignmentMode.Manual ? "manual" : "named"));
        Js.Accessor(Engine, p, "clonable", self => Js.Bool(Root(self).Clonable));
        Js.Accessor(Engine, p, "serializable", self => Js.Bool(Root(self).Serializable));
        Js.Accessor(Engine, p, "innerHTML", self => Js.Str(Root(self).InnerHtml), (self, value) => Root(self).InnerHtml = value.IsNull() ? string.Empty : Js.AsText(value));
        Js.Method(Engine, p, "setHTMLUnsafe", 1, (self, args) =>
        {
            Root(self).SetHtmlUnsafe(Js.AsText(Js.Arg(args, 0)));
            return JsValue.Undefined;
        });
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
        Js.Accessor(Engine, element, "shadowRoot", self => En(self).ShadowRoot is { } root ? Wrap(root) : JsValue.Null);
        Js.Accessor(Engine, element, "slot", self => Js.Str(Sn(self).GetAttribute("slot") ?? string.Empty), (self, value) => Sn(self).SetAttribute("slot", Js.AsText(value)));

        // Slottable: an element or text node a host has as a child.
        JsValue AssignedSlot(JsValue self) =>
            ((Sn(self) as DomElement)?.AssignedSlot ?? (Sn(self) as DomText)?.AssignedSlot) is { } slot
                && slot.GetRootNode(composed: false) is DomShadowRoot { Mode: PeachBrackets.Dom.ShadowRootMode.Open } ? Wrap(slot) : JsValue.Null;
        Js.Accessor(Engine, element, "assignedSlot", AssignedSlot);
        Js.Accessor(Engine, TextPrototype, "assignedSlot", AssignedSlot);

        Js.Method(Engine, NodePrototype, "getRootNode", 0, (self, args) =>
        {
            var composed = Js.Arg(args, 0) is ObjectInstance options && TypeConverter.ToBoolean(options.Get("composed"));
            return Wrap(Sn(self).GetRootNode(composed));
        });
    }

    // getHTML({ serializableShadowRoots, shadowRoots }): the node's inner HTML with shadow trees written as declarative templates.
    private static string GetHtmlOf(DomNode node, JsValue options)
    {
        var serializable = false;
        List<DomNode>? roots = null;
        if (options is ObjectInstance dictionary)
        {
            serializable = TypeConverter.ToBoolean(dictionary.Get("serializableShadowRoots"));
            if (dictionary.Get("shadowRoots") is ObjectInstance list && list.Get("length") is { } length)
            {
                roots = [];
                var count = (int)TypeConverter.ToNumber(length);
                for (var i = 0; i < count; i++)
                {
                    if (list.Get(i.ToString(System.Globalization.CultureInfo.InvariantCulture)) is NodeObject root && root.Node is DomShadowRoot)
                        roots.Add(root.Node);
                }
            }
        }

        var markup = new PeachBrackets.Dom.GetHtmlOptions
        {
            SerializableShadowRoots = serializable,
            ShadowRoots = roots is { Count: > 0 } ? [.. roots.OfType<DomShadowRoot>()] : null,
        };
        return node switch
        {
            DomElement element => element.GetHtml(markup),
            DomShadowRoot shadow => shadow.GetHtml(markup),
            _ => string.Empty,
        };
    }

    private static IEnumerable<DomNode> DescendantElements(DomNode node)
    {
        foreach (var child in node.ChildElementList())
        {
            yield return child;
            foreach (var inner in DescendantElements(child))
                yield return inner;
        }
    }

    private JsValue AttachShadow(NodeObject hostObject, JsValue init)
    {
        var host = hostObject.Element;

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

        return Wrap(Dom(() => host.AttachShadow(new PeachBrackets.Dom.ShadowRootInit(mode == "closed" ? PeachBrackets.Dom.ShadowRootMode.Closed : PeachBrackets.Dom.ShadowRootMode.Open)
        {
            DelegatesFocus = TypeConverter.ToBoolean(options.Get("delegatesFocus")),
            Clonable = TypeConverter.ToBoolean(options.Get("clonable")),
            Serializable = TypeConverter.ToBoolean(options.Get("serializable")),
            SlotAssignment = slotAssignment == "manual" ? PeachBrackets.Dom.SlotAssignmentMode.Manual : PeachBrackets.Dom.SlotAssignmentMode.Named,
        })));
    }

    // HTMLSlotElement: the nodes of the host that are assigned to the slot.
    private void InstallSlotElement(ObjectInstance p)
    {
        Js.Accessor(Engine, p, "name", self => Js.Str(Sn(self).GetAttribute("name") ?? string.Empty), (self, value) => Sn(self).SetAttribute("name", Js.AsText(value)));
        Js.Method(Engine, p, "assign", 0, (self, args) =>
        {
            En(self).Assign([.. args.OfType<NodeObject>().Select(n => n.Node)]);
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "assignedNodes", 0, (self, args) =>
            WrapList(AssignedNodesOf(Sn(self), Js.Arg(args, 0) is ObjectInstance options && TypeConverter.ToBoolean(options.Get("flatten")))));
        Js.Method(Engine, p, "assignedElements", 0, (self, args) =>
            WrapList(AssignedNodesOf(Sn(self), Js.Arg(args, 0) is ObjectInstance options && TypeConverter.ToBoolean(options.Get("flatten"))).Where(node => node is DomElement)));
    }

    // "Find flattened slottables" (DOM Standard): a slot assigned to another slot is replaced by what that slot has, and an empty slot by its fallback content.
    private static List<DomNode> AssignedNodesOf(DomNode slot, bool flatten)
    {
        IReadOnlyList<DomNode> assigned = (slot as DomElement)?.AssignedNodes() ?? [];
        if (!flatten)
            return [.. assigned];

        var result = new List<DomNode>();
        if (assigned.Count == 0)
            assigned = slot.ChildNodes;

        foreach (var node in assigned)
        {
            if (node is DomElement && node.LocalName is { } tag && tag.Equals("slot", System.StringComparison.OrdinalIgnoreCase) && node.GetRootNode(composed: false) is DomShadowRoot)
                result.AddRange(AssignedNodesOf(node, flatten: true));
            else
                result.Add(node);
        }

        return result;
    }
}
