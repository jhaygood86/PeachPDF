using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Native.Symbol;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using PeachBrackets.ScriptHosting;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PeachBrackets.Scripting.Internal;

/// <summary>An attribute as a script sees it: the face of the DOM's own <c>Attr</c>, which holds the name and the value and knows the element it is on.</summary>
internal sealed class AttrObject : ObjectInstance
{
    public AttrObject(Engine engine, ObjectInstance prototype, PeachBrackets.Dom.Attr core) : base(engine)
    {
        Prototype = prototype;
        Core = core;
    }

    public PeachBrackets.Dom.Attr Core { get; }

    public ElementNamespace Name => new(Core.NamespaceURI, Core.Prefix, Core.LocalName);

    /// <summary>The qualified name: the prefix and the local name.</summary>
    public string QualifiedName => Core.Name;

    public string Value
    {
        get => Core.Value;
        set => Core.Value = value;
    }
}

/// <summary>An element's <c>attributes</c>: its attributes as <c>Attr</c> nodes, in order, with indexed access.</summary>
internal sealed class AttributeMapObject : ObjectInstance
{
    private readonly ScriptRuntime _runtime;

    public AttributeMapObject(ScriptRuntime runtime, ObjectInstance prototype, NodeObject owner) : base(runtime.Engine)
    {
        _runtime = runtime;
        Prototype = prototype;
        Owner = owner;
    }

    public NodeObject Owner { get; }

    public override JsValue Get(JsValue property, JsValue receiver)
    {
        if (property.IsString() && uint.TryParse(property.AsString(), out var index))
        {
            var names = Owner.Node.AttributeNames;
            return index < names.Count ? _runtime.AttrFor(Owner, names[(int)index]) : JsValue.Undefined;
        }

        return base.Get(property, receiver);
    }

    public override List<JsValue> GetOwnPropertyKeys(Types types = Types.String | Types.Symbol)
    {
        var keys = new List<JsValue>();
        if ((types & Types.String) != 0)
        {
            for (var i = 0; i < Owner.Node.AttributeNames.Count; i++)
                keys.Add(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        keys.AddRange(base.GetOwnPropertyKeys(types));
        return keys;
    }

    public override PropertyDescriptor GetOwnProperty(JsValue property)
    {
        if (property.IsString() && uint.TryParse(property.AsString(), out var index) && index < Owner.Node.AttributeNames.Count)
            return new PropertyDescriptor(_runtime.AttrFor(Owner, Owner.Node.AttributeNames[(int)index]), PropertyFlag.Enumerable | PropertyFlag.Configurable);

        return base.GetOwnProperty(property);
    }
}

internal sealed partial class ScriptRuntime
{
    private ObjectInstance AttrPrototype = null!;
    private ObjectInstance AttributeMapPrototype = null!;

    private static bool IsHtmlElement(NodeObject element) =>
        DocumentOf(element.Node).IsHtml && (element.NamespaceInfo is null || element.NamespaceInfo.Namespace == HtmlNamespace);

    private static ElementNamespace AttributeName(NodeObject element, string name) =>
        AttributeNodeOf(element, name) is { } attribute && (attribute.NamespaceURI is not null || attribute.Prefix is not null)
            ? new ElementNamespace(attribute.NamespaceURI, attribute.Prefix, attribute.LocalName)
            : new ElementNamespace(null, null, name);

    // The attribute node with a qualified name, exactly as it is on the element, or null.
    private static PeachBrackets.Dom.Attr? AttributeNodeOf(NodeObject element, string name) => (element.Node as DomElement)?.Attributes.FirstOrDefault(a => a.Name == name);

    // The name an attribute with this name has on the element, or null: HTML elements in HTML documents match a lower-cased name.
    private static string? FindAttribute(NodeObject element, string qualifiedName)
    {
        var wanted = IsHtmlElement(element) ? qualifiedName.ToLowerInvariant() : qualifiedName;
        foreach (var name in element.Node.AttributeNames)
        {
            if (string.Equals(name, wanted, StringComparison.Ordinal))
                return name;
        }

        return null;
    }

    private static string? FindAttributeNs(NodeObject element, string? ns, string local)
    {
        foreach (var name in element.Node.AttributeNames)
        {
            var info = AttributeName(element, name);
            if (info.Namespace == ns && info.LocalName == local)
                return name;
        }

        return null;
    }

    // One object for as long as the DOM's attribute lives, so the same attribute is the same object.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<PeachBrackets.Dom.Attr, AttrObject> _attrFaces = new();

    internal AttrObject AttrFace(PeachBrackets.Dom.Attr core)
    {
        if (!_attrFaces.TryGetValue(core, out var face))
            _attrFaces.Add(core, face = new AttrObject(Engine, AttrPrototype, core));

        return face;
    }

    internal AttrObject AttrFor(NodeObject element, string name) =>
        AttrFace(AttributeNodeOf(element, name) ?? throw DomError("NotFoundError", "There is no such attribute."));

    // The element an attribute is on, as a script sees it.
    private NodeObject? OwnerOf(AttrObject attr) => attr.Core.OwnerElement is { } element && AsNode(element) is { } node ? Wrap(node) : null;

    private void RemoveAttributeNamed(NodeObject element, string name) => element.Node.RemoveAttribute(name);

    private void SetAttributeValue(NodeObject element, ElementNamespace name, string value)
    {
        var qualified = name.Prefix is null ? name.LocalName : name.Prefix + ":" + name.LocalName;
        if (name.Namespace is not null || name.Prefix is not null)
            element.Element.SetAttributeNS(name.Namespace, qualified, value);
        else
            element.Node.SetAttribute(qualified, value);
    }

    private static NodeObject ElementOf(JsValue self, Func<JsValue, NodeObject> node) => node(self);

    private JsValue AttributeNodeOrNull(NodeObject element, string? name) => name is null ? JsValue.Null : AttrFor(element, name);

    private JsValue SetAttributeNode(NodeObject element, JsValue value)
    {
        if (value is not AttrObject attr)
            throw TypeError("The argument is not an Attr.");

        return Dom(() => element.Element.SetAttributeNode(attr.Core)) is { } old ? AttrFace(old) : JsValue.Null;
    }

    private JsValue RemoveAttributeNode(NodeObject element, JsValue value)
    {
        if (value is not AttrObject attr)
            throw TypeError("The argument is not an Attr.");

        Dom(() => element.Element.RemoveAttributeNode(attr.Core));
        return attr;
    }

    private void InstallAttributes()
    {
        var objectPrototype = Engine.Intrinsics.Object.PrototypeObject;

        AttrPrototype = new JsObject(Engine) { Prototype = NodePrototype };
        AttributeMapPrototype = new JsObject(Engine) { Prototype = objectPrototype };

        AttrObject At(JsValue self) => self as AttrObject ?? throw TypeError("Illegal invocation");
        var a = AttrPrototype;
        Js.Accessor(Engine, a, "name", self => Js.Str(At(self).QualifiedName));
        Js.Accessor(Engine, a, "localName", self => Js.Str(At(self).Name.LocalName));
        Js.Accessor(Engine, a, "namespaceURI", self => Js.Str(At(self).Name.Namespace));
        Js.Accessor(Engine, a, "prefix", self => Js.Str(At(self).Name.Prefix));
        Js.Accessor(Engine, a, "value", self => Js.Str(At(self).Value), (self, value) => At(self).Value = Js.AsText(value));
        Js.Accessor(Engine, a, "nodeValue", self => Js.Str(At(self).Value), (self, value) => At(self).Value = value.IsNull() ? string.Empty : Js.AsText(value));
        Js.Accessor(Engine, a, "textContent", self => Js.Str(At(self).Value), (self, value) => At(self).Value = value.IsNull() ? string.Empty : Js.AsText(value));
        Js.Accessor(Engine, a, "nodeType", _ => Js.Num(2));
        Js.Accessor(Engine, a, "nodeName", self => Js.Str(At(self).QualifiedName));
        Js.Accessor(Engine, a, "specified", _ => JsBoolean.True);
        Js.Accessor(Engine, a, "ownerElement", self => OwnerOf(At(self)) is { } owner ? owner : JsValue.Null);
        Js.Accessor(Engine, a, "ownerDocument", self => WrapOrNull(AsNode(At(self).Core.OwnerDocument)));
        Js.Accessor(Engine, a, "parentNode", _ => JsValue.Null);
        Js.Accessor(Engine, a, "parentElement", _ => JsValue.Null);
        Js.Accessor(Engine, a, "childNodes", _ => WrapList([]));
        Js.Accessor(Engine, a, "firstChild", _ => JsValue.Null);
        Js.Accessor(Engine, a, "lastChild", _ => JsValue.Null);
        Js.Accessor(Engine, a, "previousSibling", _ => JsValue.Null);
        Js.Accessor(Engine, a, "nextSibling", _ => JsValue.Null);
        Js.Accessor(Engine, a, "isConnected", self => Js.Bool(OwnerOf(At(self))?.Node.IsConnected ?? false));
        Js.Method(Engine, a, "hasChildNodes", 0, (_, _) => JsBoolean.False);
        Js.Method(Engine, a, "isSameNode", 1, (self, args) => Js.Bool(ReferenceEquals(Js.Arg(args, 0), self)));
        Js.Method(Engine, a, "getRootNode", 0, (self, _) => OwnerOf(At(self)) is { } owner ? Wrap(owner.Node) : self);
        Js.Method(Engine, a, "cloneNode", 0, (self, _) => AttrFace((PeachBrackets.Dom.Attr)At(self).Core.CloneNode()));
        Js.Method(Engine, a, "isEqualNode", 1, (self, args) =>
            Js.Bool(Js.Arg(args, 0) is AttrObject other && other.Name == At(self).Name && other.Value == At(self).Value));
        Tag(AttrPrototype, "Attr");

        var m = AttributeMapPrototype;
        AttributeMapObject Map(JsValue self) => self as AttributeMapObject ?? throw TypeError("Illegal invocation");
        Js.Accessor(Engine, m, "length", self => Js.Num(Map(self).Owner.Node.AttributeNames.Count));
        Js.Method(Engine, m, "item", 1, (self, args) =>
        {
            var owner = Map(self).Owner;
            var index = TypeConverter.ToUint32(Js.Arg(args, 0));
            var names = owner.Node.AttributeNames;
            return index < names.Count ? AttrFor(owner, names[(int)index]) : JsValue.Null;
        });
        Js.Method(Engine, m, "getNamedItem", 1, (self, args) => AttributeNodeOrNull(Map(self).Owner, FindAttribute(Map(self).Owner, Js.AsText(Js.Arg(args, 0)))));
        Js.Method(Engine, m, "getNamedItemNS", 2, (self, args) =>
            AttributeNodeOrNull(Map(self).Owner, FindAttributeNs(Map(self).Owner, NullIfEmpty(Js.Arg(args, 0)), Js.AsText(Js.Arg(args, 1)))));
        Js.Method(Engine, m, "setNamedItem", 1, (self, args) => SetAttributeNode(Map(self).Owner, Js.Arg(args, 0)));
        Js.Method(Engine, m, "setNamedItemNS", 1, (self, args) => SetAttributeNode(Map(self).Owner, Js.Arg(args, 0)));
        Js.Method(Engine, m, "removeNamedItem", 1, (self, args) =>
        {
            var owner = Map(self).Owner;
            var name = FindAttribute(owner, Js.AsText(Js.Arg(args, 0))) ?? throw DomError("NotFoundError", "There is no such attribute.");
            var attr = AttrFor(owner, name);
            RemoveAttributeNamed(owner, name);
            return attr;
        });
        Js.Method(Engine, m, "removeNamedItemNS", 2, (self, args) =>
        {
            var owner = Map(self).Owner;
            var name = FindAttributeNs(owner, NullIfEmpty(Js.Arg(args, 0)), Js.AsText(Js.Arg(args, 1))) ?? throw DomError("NotFoundError", "There is no such attribute.");
            var attr = AttrFor(owner, name);
            RemoveAttributeNamed(owner, name);
            return attr;
        });
        m.FastSetProperty(GlobalSymbolRegistry.Iterator, new PropertyDescriptor(
            Js.Function(Engine, "values", 0, (self, _) =>
            {
                var owner = Map(self).Owner;
                var items = owner.Node.AttributeNames.Select(n => (JsValue)AttrFor(owner, n)).ToList();
                var array = (ObjectInstance)Js.Array(Engine, items);
                return array.Get(GlobalSymbolRegistry.Iterator).Call(array, []);
            }), PropertyFlag.Writable | PropertyFlag.Configurable));
        Tag(AttributeMapPrototype, "NamedNodeMap");

        // The element's own attribute methods, now aware of names, namespaces and Attr nodes.
        var p = ElementPrototype;
        NodeObject El(JsValue self) => Node(self);
        Js.Accessor(Engine, p, "attributes", self => El(self).AttributeMap ??= new AttributeMapObject(this, AttributeMapPrototype, El(self)));
        Js.Method(Engine, p, "getAttribute", 1, (self, args) =>
            FindAttribute(El(self), Js.AsText(Js.Arg(args, 0))) is { } found ? Js.Str(El(self).Node.GetAttribute(found)) : JsValue.Null);
        Js.Method(Engine, p, "getAttributeNames", 0, (self, _) => Js.Array(Engine, [.. El(self).Node.AttributeNames.Select(Js.Str)]));
        Js.Method(Engine, p, "hasAttribute", 1, (self, args) => Js.Bool(FindAttribute(El(self), Js.AsText(Js.Arg(args, 0))) is not null));
        Js.Method(Engine, p, "setAttribute", 2, (self, args) =>
        {
            var element = El(self);
            var name = Js.AsText(Js.Arg(args, 0));
            if (!XmlNames.IsName(name))
                throw DomError("InvalidCharacterError", $"'{name}' is not a valid attribute name.");

            var value = Js.AsText(Js.Arg(args, 1));
            var existing = FindAttribute(element, name);
            if (existing is not null)
                element.Node.SetAttribute(existing, value);
            else
                element.Node.SetAttribute(IsHtmlElement(element) ? name.ToLowerInvariant() : name, value);

            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "removeAttribute", 1, (self, args) =>
        {
            if (FindAttribute(El(self), Js.AsText(Js.Arg(args, 0))) is { } name)
                RemoveAttributeNamed(El(self), name);

            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "toggleAttribute", 1, (self, args) =>
        {
            var element = El(self);
            var name = Js.AsText(Js.Arg(args, 0));
            if (!XmlNames.IsName(name))
                throw DomError("InvalidCharacterError", $"'{name}' is not a valid attribute name.");

            var force = Js.Arg(args, 1);
            var existing = FindAttribute(element, name);
            if (existing is null)
            {
                if (!force.IsUndefined() && !TypeConverter.ToBoolean(force))
                    return JsBoolean.False;

                element.Node.SetAttribute(IsHtmlElement(element) ? name.ToLowerInvariant() : name, string.Empty);
                return JsBoolean.True;
            }

            if (!force.IsUndefined() && TypeConverter.ToBoolean(force))
                return JsBoolean.True;

            RemoveAttributeNamed(element, existing);
            return JsBoolean.False;
        });
        Js.Method(Engine, p, "hasAttributes", 0, (self, _) => Js.Bool(El(self).Node.AttributeNames.Count > 0));

        Js.Method(Engine, p, "getAttributeNS", 2, (self, args) =>
        {
            var element = El(self);
            return FindAttributeNs(element, NullIfEmpty(Js.Arg(args, 0)), Js.AsText(Js.Arg(args, 1))) is { } name ? Js.Str(element.Node.GetAttribute(name)) : JsValue.Null;
        });
        Js.Method(Engine, p, "hasAttributeNS", 2, (self, args) =>
            Js.Bool(FindAttributeNs(El(self), NullIfEmpty(Js.Arg(args, 0)), Js.AsText(Js.Arg(args, 1))) is not null));
        Js.Method(Engine, p, "setAttributeNS", 3, (self, args) =>
        {
            var ns = NullIfEmpty(Js.Arg(args, 0));
            var qualified = Js.AsText(Js.Arg(args, 1));
            var value = Js.AsText(Js.Arg(args, 2));
            Dom(() => { El(self).Element.SetAttributeNS(ns, qualified, value); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "removeAttributeNS", 2, (self, args) =>
        {
            if (FindAttributeNs(El(self), NullIfEmpty(Js.Arg(args, 0)), Js.AsText(Js.Arg(args, 1))) is { } name)
                RemoveAttributeNamed(El(self), name);

            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "getAttributeNode", 1, (self, args) => AttributeNodeOrNull(El(self), FindAttribute(El(self), Js.AsText(Js.Arg(args, 0)))));
        Js.Method(Engine, p, "getAttributeNodeNS", 2, (self, args) =>
            AttributeNodeOrNull(El(self), FindAttributeNs(El(self), NullIfEmpty(Js.Arg(args, 0)), Js.AsText(Js.Arg(args, 1)))));
        Js.Method(Engine, p, "setAttributeNode", 1, (self, args) => SetAttributeNode(El(self), Js.Arg(args, 0)));
        Js.Method(Engine, p, "setAttributeNodeNS", 1, (self, args) => SetAttributeNode(El(self), Js.Arg(args, 0)));
        Js.Method(Engine, p, "removeAttributeNode", 1, (self, args) => RemoveAttributeNode(El(self), Js.Arg(args, 0)));

        Js.Method(Engine, p, "getElementsByTagNameNS", 2, (self, args) =>
        {
            var (ns, local) = (Js.Arg(args, 0), Js.AsText(Js.Arg(args, 1)));
            return WrapLive(DocumentOf(Sn(self)), () => ElementsByNamespace(Sn(self), ns, local), true);
        });
        Js.Method(Engine, DocumentPrototype, "getElementsByTagNameNS", 2, (self, args) =>
        {
            var (ns, local) = (Js.Arg(args, 0), Js.AsText(Js.Arg(args, 1)));
            return WrapLive(DocumentOf(Sn(self)), () => ElementsByNamespace(Sn(self), ns, local), true);
        });

        Js.Method(Engine, DocumentPrototype, "createAttribute", 1, (self, args) =>
            AttrFace(Dom(() => D(self).CreateAttribute(Js.AsText(Js.Arg(args, 0))))));
        Js.Method(Engine, DocumentPrototype, "createAttributeNS", 2, (self, args) =>
        {
            var ns = Js.IsNullish(Js.Arg(args, 0)) ? null : Js.AsText(Js.Arg(args, 0));
            return AttrFace(Dom(() => D(self).CreateAttributeNS(ns, Js.AsText(Js.Arg(args, 1)))));
        });

        foreach (var (name, prototype) in new[] { ("Attr", AttrPrototype), ("NamedNodeMap", AttributeMapPrototype) })
        {
            var captured = name;
            Define(Engine.Global, name, Js.Constructor(Engine, name, prototype, 0, (_, _, _) => throw TypeError($"Illegal constructor: {captured}")));
        }

        InstallFrames();

        // Namespace lookup, which a node answers by walking up to an element that declares it.
        Js.Method(Engine, NodePrototype, "lookupNamespaceURI", 1, (self, args) => Js.Str(LookupStart(self)?.LookupNamespaceUri(NullIfEmpty(Js.Arg(args, 0)))));
        Js.Method(Engine, NodePrototype, "lookupPrefix", 1, (self, args) =>
        {
            var ns = NullIfEmpty(Js.Arg(args, 0));
            return ns is null ? JsValue.Null : Js.Str(LookupStart(self)?.LookupPrefix(ns));
        });
        Js.Method(Engine, NodePrototype, "isDefaultNamespace", 1, (self, args) => Js.Bool(LookupStart(self)?.IsDefaultNamespace(NullIfEmpty(Js.Arg(args, 0))) ?? NullIfEmpty(Js.Arg(args, 0)) is null));
    }

    private readonly Dictionary<NodeObject, (ObjectInstance Window, DomDocument Document)> _frames = [];
    private readonly Dictionary<DomNode, string> _frameNavigations = [];
    private readonly Dictionary<DomNode, (byte[] Body, string ContentType)> _framePosts = [];
    private readonly Dictionary<DomNode, PeachBrackets.Navigation.BrowsingContext> _frameContexts = [];
    private readonly Dictionary<ObjectInstance, NodeObject> _frameElements = [];
    private Action<DomNode, string>? _frameNavigator;

    private void NavigateFrame(NodeObject element, string address) => _frameNavigator?.Invoke(element.Node, address);

    // The element of the page around this runtime that holds its frame, so the frame's own location can send it elsewhere.
    private DomNode? _frameElementNode;

    private Func<JsValue, (ObjectInstance Window, DomDocument Document)?>? _frameLoader;

    private readonly HashSet<DomNode> _framesLoaded = [];

    // An iframe put in the page loads its document and then gets a load event, after the script that inserted it.
    private void HandleFrameMutation(MutationRecord mutation)
    {
        if (mutation.Kind != MutationKind.ChildList)
            return;

        // An iframe taken out of the page says its document is gone (pagehide, unload) and its runtime stops.
        foreach (var removed in mutation.RemovedNodes ?? [])
        {
            if (removed is not DomElement removedElement)
                continue;

            var gone = removedElement.QuerySelectorAll("iframe").ToList();
            if (string.Equals(removedElement.LocalName, "iframe", StringComparison.OrdinalIgnoreCase))
                gone.Insert(0, removedElement);

            foreach (var frame in gone)
                DiscardFrame(frame);
        }

        foreach (var added in mutation.AddedNodes ?? [])
        {
            if (added is not DomElement addedElement)
                continue;

            var frames = addedElement.QuerySelectorAll("iframe").ToList();
            if (string.Equals(addedElement.LocalName, "iframe", StringComparison.OrdinalIgnoreCase))
                frames.Insert(0, addedElement);

            foreach (var frame in frames.Where(f => f.IsConnected))
            {
                var wrapper = Wrap(frame);
                AddTimer(Js.Function(Engine, "frameLoaded", 0, (_, _) =>
                {
                    if (frame.IsConnected && _framesLoaded.Add(frame))
                    {
                        _frameLoader?.Invoke(wrapper);
                        FireEvent(wrapper, "load", bubbles: false, cancelable: false);
                    }

                    return JsValue.Undefined;
                }), 0, [], repeat: false, frame: false);
            }
        }
    }

    private void DiscardFrame(DomNode frame)
    {
        var element = (NodeObject)Wrap(frame);
        if (!_frames.Remove(element, out var old))
            return;

        if (FindFrameRuntimeIn(old.Document) is { } leaving)
        {
            leaving.UnloadPage(navigating: false);
            _frameRuntimes.Remove(leaving);
        }

        _windows.Remove(old.Document);
        _framesLoaded.Remove(frame);
        _windowProxies.Remove(element);
        _frameNavigations.Remove(frame);
        _framePosts.Remove(frame);
        if (_frameContexts.Remove(frame, out var context))
            context.Detach();
    }

    // The frame's document is made again (after a navigation or a change of its src or srcdoc) and the iframe element gets a load event, as a browser queues one for each document it finishes loading.
    private void ReloadFrame(NodeObject element)
    {
        if (_frames.Remove(element, out var old))
        {
            // The document being left says so (pagehide, unload) and is then dropped: its timers and messages are not played any more.
            if (FindFrameRuntimeIn(old.Document) is { } leaving)
            {
                leaving.UnloadPage();
                _frameRuntimes.Remove(leaving);
            }

            _windows.Remove(old.Document);
        }

        _frameLoader?.Invoke(element);
        if (!_framesLoaded.Contains(element.Node))
            return;

        AddTimer(Js.Function(Engine, "frameNavigated", 0, (_, _) =>
        {
            if (element.Node.IsConnected)
                FireEvent(element, "load", bubbles: false, cancelable: false);

            return JsValue.Undefined;
        }), 0, [], repeat: false, frame: false);
    }

    // A change of the src or srcdoc of an iframe whose document loaded navigates it to what the attributes now say.
    private void HandleFrameAttributeMutation(MutationRecord mutation)
    {
        if (mutation.Kind != MutationKind.Attributes || mutation.Target is not DomElement { LocalName: "iframe" } iframe || !iframe.IsConnected
            || mutation.AttributeName is not ("src" or "srcdoc") || !ReferenceEquals(DocumentOf(iframe), Document) || !_framesLoaded.Contains(iframe))
        {
            return;
        }

        _frameNavigations.Remove(iframe);
        _framePosts.Remove(iframe);
        ReloadFrame((NodeObject)Wrap(iframe));
    }

    // The frames a page starts with load before the window's load event, each with its own load event.
    private void LoadInitialFrames()
    {
        foreach (var frame in Document.QuerySelectorAll("iframe").ToList())
        {
            if (!_framesLoaded.Add(frame))
                continue;

            var wrapper = Wrap(frame);
            _frameLoader?.Invoke(wrapper);
            FireEvent(wrapper, "load", bubbles: false, cancelable: false);
        }
    }

    // The size an iframe gives its document: its style or width and height attributes, else the 300 by 150 a frame has by default.
    private static ImageViewport FrameViewport(DomNode frame)
    {
        double Read(string property, string attribute, double fallback)
        {
            var style = frame.GetAttribute("style") ?? string.Empty;
            var match = System.Text.RegularExpressions.Regex.Match(style, @"(?:^|;)\s*" + property + @"\s*:\s*([0-9.]+)px", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var fromStyle))
                return fromStyle;

            return double.TryParse(frame.GetAttribute(attribute), NumberStyles.Float, CultureInfo.InvariantCulture, out var fromAttribute) ? fromAttribute : fallback;
        }

        return new ImageViewport(Read("width", "width", 300), Read("height", "height", 150));
    }

    // What a script finds on an iframe's window besides its document: it is an event target (the ad and consent scripts of a page listen on it for messages), knows its
    // parent and its frame element, and has the clock, the console and the other globals the page's own window has. A window that is not made of the page's own window is
    // as far from one as a document made by a script is from a page: it runs no scripts of its own.
    private const string FrameWindowScript = """
        (function (frame, parent, element, frameOrigin, parentOrigin) {
            var target = new EventTarget();
            ["addEventListener", "removeEventListener", "dispatchEvent"].forEach(function (name) {
                Object.defineProperty(frame, name, { value: function () { return target[name].apply(target, arguments); }, writable: true, configurable: true, enumerable: true });
            });
            function define(name, value) { Object.defineProperty(frame, name, { value: value, writable: true, configurable: true, enumerable: true }); }
            define("self", frame);
            define("frames", frame);
            define("length", 0);
            define("parent", parent);
            define("top", parent.top || parent);
            define("name", element.getAttribute("name") || "");
            define("frameElement", element);
            define("innerWidth", Number(element.getAttribute("width")) || 300);
            define("innerHeight", Number(element.getAttribute("height")) || 150);
            ["navigator", "console", "performance", "setTimeout", "clearTimeout", "setInterval", "clearInterval", "requestAnimationFrame", "cancelAnimationFrame",
             "queueMicrotask", "MessageEvent", "CustomEvent", "URL", "URLSearchParams", "Promise", "JSON", "Math", "Date", "Symbol", "Map", "Set", "WeakMap", "WeakSet", "RegExp",
             "String", "Number", "Boolean", "encodeURIComponent", "decodeURIComponent", "encodeURI", "decodeURI", "parseInt", "parseFloat", "isNaN", "isFinite", "atob", "btoa",
             "TextEncoder", "TextDecoder", "XMLHttpRequest", "fetch", "AbortController", "Uint8Array", "ArrayBuffer", "DataView", "Intl", "Reflect", "Proxy"].forEach(function (name) {
                if (!(name in frame) && name in parent) define(name, typeof parent[name] === "function" && !/^[A-Z]/.test(name) ? parent[name].bind(parent) : parent[name]);
            });
            define("postMessage", function (data, targetOrigin) {
                if (arguments.length > 1 && typeof targetOrigin === "object" && targetOrigin !== null) targetOrigin = targetOrigin.targetOrigin;
                if (targetOrigin !== undefined && targetOrigin !== "*") {
                    var wanted;
                    if (targetOrigin === "/") wanted = parentOrigin;
                    else {
                        try { wanted = new URL(String(targetOrigin)).origin; }
                        catch (e) { throw new DOMException("Invalid target origin '" + targetOrigin + "' in a call to 'postMessage'.", "SyntaxError"); }
                    }
                    // A message to an origin the frame does not have (and none can be named for an opaque one) is dropped, as the specification says.
                    if (!frameOrigin || wanted !== frameOrigin) return;
                }
                parent.setTimeout(function () { target.dispatchEvent(new parent.MessageEvent("message", { data: data, origin: parentOrigin, source: parent })); }, 0);
            });
        })
        """;

    // An iframe's document: loaded from its src the first time a script asks (a blank one without a src, or when it cannot be read).
    private void InstallFrames()
    {
        var iframe = ElementPrototypeFor("iframe");

        (ObjectInstance Window, DomDocument Document)? Frame(JsValue self)
        {
            var element = Node(self);
            if (!element.Node.IsConnected)
                return null;

            if (_frames.TryGetValue(element, out var made))
                return made;

            DomDocument loaded;
            // A frame a script navigated (by its window's location) shows that address, whatever its src or srcdoc say.
            var navigatedTo = _frameNavigations.GetValueOrDefault(element.Node);
            var src = navigatedTo ?? element.Node.GetAttribute("src");
            var srcdoc = navigatedTo is not null ? null : element.Node.GetAttribute("srcdoc");
            Uri? frameAddress = null;
            ScriptNetworkResponse? response = null;
            var blocked = false;
            if (srcdoc is null && !string.IsNullOrEmpty(src) && src != "about:blank" && Services.BaseUri is { } baseUri && Uri.TryCreate(baseUri, src, out var address)
                // A javascript: or about: address makes a document of the embedder's origin that has no address of its own; it is not fetched.
                && address.Scheme is not ("javascript" or "about"))
            {
                frameAddress = address;
                // The embedding page's own policy (frame-src, child-src, default-src) says which addresses it may frame; one it does not allow is never requested.
                if (!Services.MayFrame(address))
                {
                    frameAddress = null;
                    blocked = true;
                }
            }

            if (frameAddress is not null)
            {
                try
                {
                    // The frame's request says where it comes from, as far as the referrer policy (the frame's own attribute, else the document's) lets it.
                    List<KeyValuePair<string, string>> requestHeaders = [];
                    if (Services.ReferrerFor(frameAddress, element.Node.GetAttribute("referrerpolicy")) is { } referrer)
                        requestHeaders.Add(new("Referer", referrer.AbsoluteUri));

                    byte[]? postBody = null;
                    if (navigatedTo is not null && _framePosts.TryGetValue(element.Node, out var post))
                    {
                        requestHeaders.Add(new("Content-Type", post.ContentType));
                        postBody = post.Body;
                    }

                    response = Services.SendAsync(new ScriptNetworkRequest(postBody is null ? "GET" : "POST", frameAddress, requestHeaders, postBody)).AsTask().GetAwaiter().GetResult();
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    response = null;
                }
            }

            // A response that forbids being framed here is not shown: the frame is blank, as in a browser, and its load still fires.
            if (response is { Status: >= 200 and < 300 } && frameAddress is not null && !Services.MayEmbed(frameAddress, response.Headers, FrameAncestorAddresses(), element.Node.HasAttribute("credentialless")))
            {
                response = null;
                frameAddress = null;
                blocked = true;
            }

            if (response is { Status: >= 200 and < 300 })
            {
                var type = response.Headers.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value ?? "text/html";
                var text = System.Text.Encoding.UTF8.GetString(response.Body);
                var mime = type.Split(';')[0].Trim().ToLowerInvariant();
                loaded = mime.EndsWith("xml", StringComparison.Ordinal) || mime.EndsWith("+xml", StringComparison.Ordinal)
                    ? ParseXml(text, mime)
                    : ParseFramePage(text);
            }
            else
            {
                loaded = ParseFramePage(srcdoc ?? string.Empty);
                if (srcdoc is not null)
                    frameAddress = null;

                if (frameAddress is null && srcdoc is null)
                    _blankDocuments.Add(loaded);
            }

            // A frame with no address of its own (blank, or made of srcdoc) has its embedder's origin; a sandbox without allow-same-origin makes it a new, opaque one.
            // The sandbox is the iframe's attribute and the sandbox directive of the response's policy together.
            var sandboxFlags = PeachBrackets.Security.Sandboxing.Parse(element.Node.GetAttribute("sandbox"))
                | (response is null ? PeachBrackets.Security.SandboxingFlags.None : PeachBrackets.Security.ContentSecurityPolicyList.Parse(response.Headers.GroupBy(h => h.Key, StringComparer.OrdinalIgnoreCase).Select(g => new KeyValuePair<string, string[]>(g.Key, [.. g.Select(h => h.Value)]))).Sandbox ?? PeachBrackets.Security.SandboxingFlags.None);
            var origin = blocked || !PeachBrackets.Security.Sandboxing.KeepsOrigin(sandboxFlags) ? ScriptOrigin.CreateOpaque() : frameAddress is null ? PageOrigin : ScriptOrigin.Of(frameAddress);
            _frameOrigins[element.Node] = origin;
            _documentOrigins[loaded] = origin;

            // What the frame may use is what its embedder's policy, its allow attribute and its own header let through.
            var embedderPolicy = PermissionsOf(DocumentOf(element.Node));
            s_permissions.AddOrUpdate(loaded, embedderPolicy.ForFrame(frameAddress ?? Services.SelfAddress,
                response?.Headers.FirstOrDefault(h => h.Key.Equals("Permissions-Policy", StringComparison.OrdinalIgnoreCase)).Value,
                element.Node.GetAttribute("allow"), element.Node.HasAttribute("allowfullscreen"), frameAddress));

            ServicesOf(loaded).DocumentAddress = frameAddress;

            // The page lays out and paints this very document, so what the frame's scripts do to it shows.
            Services.SetFrameDocument((DomElement)element.Node, loaded, frameAddress);
            // The frame is a browsing context nested in the embedder's; it keeps the context across navigations (its own frames are made again).
            if (!_frameContexts.TryGetValue(element.Node, out var context))
            {
                context = Services.BrowsingContext.CreateChild();
                var frameNode = element.Node;
                context.Navigator = target => _frameNavigator?.Invoke(frameNode, target.AbsoluteUri);
                _frameContexts[element.Node] = context;
            }

            foreach (var nested in context.Children.ToList())
                nested.Detach();

            context.Name = element.Node.GetAttribute("name") ?? string.Empty;
            context.Sandboxing = sandboxFlags;
            context.Address = frameAddress;
            ServicesOf(loaded).BrowsingContext = context;

            ScheduleMetaRefresh(element.Node, loaded, frameAddress);
            if (StartFrameRuntime(element.Node, loaded, frameAddress, origin, sandboxFlags) is { } child)
            {
                var bridged = (ObjectInstance)CrossConvert(child.Engine.Global, child, this);
                _windows[loaded] = bridged;
                _frameElements[bridged] = element;
                _frameElements[child.Engine.Global] = element;
                return _frames[element] = (bridged, loaded);
            }

            var window = new JsObject(Engine);
            Js.Value(window, "document", Wrap(loaded));
            foreach (var name in new[] { "DOMException", "Node", "Element", "Document", "Text", "Comment", "DocumentFragment", "Attr", "Event", "EventTarget", "Object", "Array", "Error", "TypeError" })
            {
                if (Engine.Global.Get(name) is { } value && !value.IsUndefined())
                    Js.Value(window, name, value);
            }

            Js.Value(window, "window", window);
            Engine.Evaluate(FrameWindowScript).AsObject().Call(JsValue.Undefined,
                [window, Engine.Global, Wrap(element.Node), origin.Opaque ? JsValue.Null : Js.Str(origin.Serialized), PageOrigin.Opaque ? JsValue.Null : Js.Str(PageOrigin.Serialized)]);
            Js.Method(Engine, window, "getComputedStyle", 1, (_, args) =>
            {
                if (Js.Arg(args, 0) is not NodeObject { Node: DomElement targetElement })
                    throw TypeError("The argument is not an Element.");

                return new StyleObject(Engine, StylePrototype, DocumentOf(targetElement).GetComputedStyle(targetElement));
            });
            _viewports[loaded] = FrameViewport(element.Node);
            var frameDocument = loaded;
            window.FastSetProperty("location", new GetSetPropertyDescriptor(
                Js.Function(Engine, "get location", 0, (_, _) => LocationObject(_blankDocuments.Contains(frameDocument) ? "about:blank" : srcdoc is not null ? "about:srcdoc" : ServicesOf(frameDocument).BaseUri?.AbsoluteUri ?? "about:blank", address => NavigateFrame(element, address))),
                Js.Function(Engine, "set location", 1, (_, args) =>
                {
                    NavigateFrame(element, Js.AsText(Js.Arg(args, 0)));
                    return JsValue.Undefined;
                }), enumerable: true, configurable: true));
            _windows[loaded] = window;
            _frameElements[window] = element;
            return _frames[element] = (window, loaded);
        }

        _frameLoader = element => Frame(element);
        _frameNavigator = (node, address) =>
        {
            var element = (NodeObject)Wrap(node);
            RequireValidUrl(address);
            if (Services.BaseUri is not { } baseUri || !Uri.TryCreate(baseUri, address, out var target) || target.Scheme is "javascript")
                return;

            // The frame shows the new address: its document and window are made again from it, and the page lays out and paints that document.
            _frameNavigations[node] = target.AbsoluteUri;
            if (TopRuntime._pendingPost is { } post)
                _framePosts[node] = post;
            else
                _framePosts.Remove(node);

            ReloadFrame(element);
        };
        // Only a frame of the page's own origin gives a script its document and its whole window; any other gives a stand-in that has what every window has and refuses the rest.
        bool Reachable(JsValue self) => _frameOrigins.TryGetValue(Node(self).Node, out var frameOrigin) && ScriptOrigin.Same(frameOrigin, PageOrigin);
        Js.Accessor(Engine, iframe, "contentDocument", self => Frame(self) is { } frame && Reachable(self) ? Wrap(frame.Document) : JsValue.Null);
        Js.Method(Engine, iframe, "getSVGDocument", 0, (self, _) => Frame(self) is { } svgFrame && Reachable(self) ? Wrap(svgFrame.Document) : JsValue.Null);
        // The window a frame's element gives is one object for as long as the element lives (a WindowProxy): a navigation changes the window behind it, not the object a script holds.
        Js.Accessor(Engine, iframe, "contentWindow", self => Frame(self) is null ? JsValue.Null : WindowProxyOf(Node(self)));
        JsValue WindowProxyOf(NodeObject element)
        {
            if (_windowProxies.TryGetValue(element, out var existing))
                return existing;

            var current = Js.Function(Engine, "currentWindow", 0, (_, _) =>
                element.Node.IsConnected && Frame(element) is { } now ? (Reachable(element) ? now.Window : CrossOriginWindow(now.Window)) : new JsObject(Engine));
            return _windowProxies[element] = Engine.Evaluate("""
                (function (current) {
                    function w() { return current(); }
                    return new Proxy({}, {
                        get: function (t, k) { var o = w(); var v = Reflect.get(o, k, o); return typeof v === "function" && !/^[A-Z]/.test(String(k)) ? v.bind(o) : v; },
                        set: function (t, k, v) { var o = w(); return Reflect.set(o, k, v, o); },
                        has: function (t, k) { return Reflect.has(w(), k); },
                        deleteProperty: function (t, k) { return Reflect.deleteProperty(w(), k); },
                        ownKeys: function () { return Reflect.ownKeys(w()); },
                        getOwnPropertyDescriptor: function (t, k) { var d = Reflect.getOwnPropertyDescriptor(w(), k); if (d) d.configurable = true; return d; },
                        defineProperty: function (t, k, d) { return Reflect.defineProperty(w(), k, d); },
                        getPrototypeOf: function () { return Reflect.getPrototypeOf(w()); }
                    });
                })
                """).AsObject().Call(JsValue.Undefined, [current]);
        }

        // credentialless: the frame loads in an anonymous context, which is how it is embedded under a Cross-Origin-Embedder-Policy without opting in itself.
        Js.Accessor(Engine, iframe, "credentialless", self => Js.Bool(Node(self).Node.HasAttribute("credentialless")), (self, value) =>
        {
            if (Jint.Runtime.TypeConverter.ToBoolean(value))
                Node(self).Node.SetAttribute("credentialless", string.Empty);
            else
                Node(self).Node.RemoveAttribute("credentialless");
        });

        _frameWindowProxy = WindowProxyOf;
    }

    private Func<NodeObject, JsValue>? _frameWindowProxy;

    private readonly Dictionary<NodeObject, JsValue> _windowProxies = [];

    // The addresses of the documents a frame made by this runtime's page is inside, outermost first: the page itself and the frames around it (null for one with an opaque origin).
    private List<Uri?> FrameAncestorAddresses()
    {
        var chain = new List<Uri?>();
        for (var runtime = this; runtime is not null; runtime = runtime._framesParent)
            chain.Insert(0, runtime.PageOrigin.Opaque ? null : runtime.Services.DocumentAddress ?? runtime.Services.BaseUri);

        return chain;
    }

    // A Location a frame's script reads: its parts are those of the address (about: addresses have only an href), and it stringifies as the address.
    private JsValue LocationObject(string address, Action<string>? navigate = null) =>
        Engine.Evaluate("""
            (function (address, navigate) {
                var place = {};
                Object.defineProperty(place, "href", { get: function () { return address; }, set: function (v) { if (navigate) navigate(String(v)); }, enumerable: true });
                place.assign = function assign(v) { if (navigate) navigate(String(v)); };
                place.replace = function replace(v) { if (navigate) navigate(String(v)); };
                place.reload = function reload() { };
                var u = null;
                try { u = new URL(address); } catch (e) { }
                if (u && u.protocol !== "about:") {
                    ["origin", "protocol", "host", "hostname", "port", "pathname", "search", "hash"].forEach(function (k) { place[k] = u[k]; });
                } else {
                    place.origin = "null"; place.protocol = "about:"; place.host = ""; place.hostname = ""; place.port = ""; place.pathname = address.slice(6); place.search = ""; place.hash = "";
                }
                Object.defineProperty(place, "toString", { value: function () { return address; } });
                return place;
            })
            """).AsObject().Call(JsValue.Undefined, [Js.Str(address), navigate is null ? JsValue.Undefined : Js.Function(Engine, "navigate", 1, (_, args) => { navigate(Js.AsText(Js.Arg(args, 0))); return JsValue.Undefined; })]);

    // The origin of the page this runtime runs.
    private ScriptOrigin? _pageOrigin;

    private ScriptOrigin PageOrigin => _pageOrigin ??= Services.BaseUri is { } address ? ScriptOrigin.Of(address) : ScriptOrigin.Unaddressed();

    private readonly Dictionary<DomNode, ScriptOrigin> _frameOrigins = [];

    private readonly Dictionary<ObjectInstance, JsValue> _crossOriginWindows = [];

    // The window of a frame of another origin: postMessage, the windows around it and a few read-only values answer, a location can be set, and the rest throws a SecurityError.
    private JsValue CrossOriginWindow(ObjectInstance window)
    {
        if (_crossOriginWindows.TryGetValue(window, out var made))
            return made;

        var allowed = new HashSet<string>(StringComparer.Ordinal) { "postMessage", "parent", "top", "self", "window", "frames", "length", "closed", "opener", "close", "focus", "blur", "location" };
        var denied = Js.Function(Engine, "denied", 1, (_, args) =>
            throw DomError("SecurityError", $"Blocked a frame from accessing a cross-origin frame ('{Js.AsText(Js.Arg(args, 0))}')."));
        var allow = Js.Function(Engine, "allowed", 1, (_, args) => Js.Bool(allowed.Contains(Js.AsText(Js.Arg(args, 0)))));
        var setLocation = Js.Function(Engine, "setLocation", 1, (_, args) =>
        {
            // A page may send a frame of any origin to another address; it is not told whether the address loaded.
            if (_frameElements.TryGetValue(window, out var holder))
                NavigateFrame(holder, Js.AsText(Js.Arg(args, 0)));
            else
                RequireValidUrl(Js.AsText(Js.Arg(args, 0)));
            return JsValue.Undefined;
        });

        var proxy = Engine.Evaluate("""
            (function (window, allow, denied, setLocation) {
                var handler = {
                    get: function (t, key) {
                        if (typeof key === "symbol") return undefined;
                        if (!allow(key)) denied(key);
                        if (key === "closed") return false;
                        if (key === "length") return 0;
                        if (key === "opener") return null;
                        if (key === "location") {
                            var place = {};
                            Object.defineProperty(place, "href", { get: function () { denied("href"); }, set: function (v) { setLocation(String(v)); } });
                            return place;
                        }
                        if (key === "self" || key === "window" || key === "frames") return proxy;
                        return t[key];
                    },
                    set: function (t, key, value) {
                        if (key !== "location") denied(key);
                        setLocation(String(value));
                        return true;
                    },
                    has: function (t, key) { return typeof key === "symbol" ? false : allow(key); },
                    getOwnPropertyDescriptor: function (t, key) { denied(String(key)); },
                    ownKeys: function () { denied("ownKeys"); },
                    defineProperty: function (t, key) { denied(String(key)); },
                    deleteProperty: function (t, key) { denied(String(key)); },
                    getPrototypeOf: function () { return null; },
                    setPrototypeOf: function () { denied("setPrototypeOf"); }
                };
                var proxy = new Proxy(window, handler);
                return proxy;
            })
            """).AsObject().Call(JsValue.Undefined, [window, allow, denied, setLocation]);
        return _crossOriginWindows[window] = proxy;
    }

    private static string? NullIfEmpty(JsValue value)
    {
        if (Js.IsNullish(value))
            return null;

        var text = Js.AsText(value);
        return text.Length == 0 ? null : text;
    }

    // The DOM's own node a lookup starts from: an Attr answers for its element, which the core does.
    private static DomNode? LookupStart(JsValue self) => self switch { AttrObject attr => attr.Core, NodeObject node => node.Node, _ => null };

    // The descendant elements with a namespace and a local name; "*" matches any.
    private static IEnumerable<DomNode> ElementsByNamespace(DomNode root, JsValue namespaceArg, string local)
    {
        var ns = Js.IsNullish(namespaceArg) ? null : Js.AsText(namespaceArg);
        return root is DomDocument document ? document.GetElementsByTagNameNS(ns, local) : ((DomElement)root).GetElementsByTagNameNS(ns, local);
    }
}
