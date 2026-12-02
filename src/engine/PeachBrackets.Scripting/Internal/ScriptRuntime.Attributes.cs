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
        Js.Method(Engine, NodePrototype, "lookupNamespaceURI", 1, (self, args) => Js.Str(LocateNamespace(self, NullIfEmpty(Js.Arg(args, 0)))));
        Js.Method(Engine, NodePrototype, "lookupPrefix", 1, (self, args) =>
        {
            var ns = NullIfEmpty(Js.Arg(args, 0));
            return ns is null ? JsValue.Null : Js.Str(LocatePrefix(self, ns));
        });
        Js.Method(Engine, NodePrototype, "isDefaultNamespace", 1, (self, args) => Js.Bool(LocateNamespace(self, null) == NullIfEmpty(Js.Arg(args, 0))));
    }

    private readonly Dictionary<NodeObject, (ObjectInstance Window, DomDocument Document)> _frames = [];

    private Func<JsValue, (ObjectInstance Window, DomDocument Document)?>? _frameLoader;

    private readonly HashSet<DomNode> _framesLoaded = [];

    // An iframe put in the page loads its document and then gets a load event, after the script that inserted it.
    private void HandleFrameMutation(MutationRecord mutation)
    {
        if (mutation.Kind != MutationKind.ChildList)
            return;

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
        (function (frame, parent, element) {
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
            define("postMessage", function (data) {
                parent.setTimeout(function () { target.dispatchEvent(new parent.MessageEvent("message", { data: data, origin: parent.location.origin, source: parent })); }, 0);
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
            var src = element.Node.GetAttribute("src");
            ScriptNetworkResponse? response = null;
            if (!string.IsNullOrEmpty(src) && src != "about:blank" && Services.BaseUri is { } baseUri && Uri.TryCreate(baseUri, src, out var address))
            {
                try
                {
                    response = Services.SendAsync(new ScriptNetworkRequest("GET", address, [], null)).AsTask().GetAwaiter().GetResult();
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    response = null;
                }
            }

            if (response is { Status: >= 200 and < 300 })
            {
                var type = response.Headers.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value ?? "text/html";
                var text = System.Text.Encoding.UTF8.GetString(response.Body);
                var mime = type.Split(';')[0].Trim().ToLowerInvariant();
                loaded = mime.EndsWith("xml", StringComparison.Ordinal) || mime.EndsWith("+xml", StringComparison.Ordinal)
                    ? ParseXml(text, mime)
                    : ParseDocument(text);
            }
            else
            {
                loaded = ParseDocument(string.Empty);
            }

            var window = new JsObject(Engine);
            Js.Value(window, "document", Wrap(loaded));
            foreach (var name in new[] { "DOMException", "Node", "Element", "Document", "Text", "Comment", "DocumentFragment", "Attr", "Event", "EventTarget", "Object", "Array", "Error", "TypeError" })
            {
                if (Engine.Global.Get(name) is { } value && !value.IsUndefined())
                    Js.Value(window, name, value);
            }

            Js.Value(window, "window", window);
            Engine.Evaluate(FrameWindowScript).AsObject().Call(JsValue.Undefined, [window, Engine.Global, Wrap(element.Node)]);
            Js.Method(Engine, window, "getComputedStyle", 1, (_, args) =>
            {
                if (Js.Arg(args, 0) is not NodeObject { Node: DomElement targetElement })
                    throw TypeError("The argument is not an Element.");

                return new StyleObject(Engine, StylePrototype, DocumentOf(targetElement).GetComputedStyle(targetElement));
            });
            _viewports[loaded] = FrameViewport(element.Node);
            var frameDocument = loaded;
            window.FastSetProperty("location", new GetSetPropertyDescriptor(
                Js.Function(Engine, "get location", 0, (_, _) => Js.Str(ServicesOf(frameDocument).BaseUri?.AbsoluteUri ?? "about:blank")),
                Js.Function(Engine, "set location", 1, (_, args) =>
                {
                    // Navigating is not done; an address that is not a URL is refused as a browser refuses it.
                    RequireValidUrl(Js.AsText(Js.Arg(args, 0)));
                    return JsValue.Undefined;
                }), enumerable: true, configurable: true));
            _windows[loaded] = window;
            return _frames[element] = (window, loaded);
        }

        _frameLoader = element => Frame(element);
        Js.Accessor(Engine, iframe, "contentDocument", self => Frame(self) is { } frame ? Wrap(frame.Document) : JsValue.Null);
        Js.Accessor(Engine, iframe, "contentWindow", self => Frame(self) is { } frame ? frame.Window : JsValue.Null);
    }

    private static string? NullIfEmpty(JsValue value)
    {
        if (Js.IsNullish(value))
            return null;

        var text = Js.AsText(value);
        return text.Length == 0 ? null : text;
    }

    private string? ElementNamespaceOf(NodeObject element) => element.NamespaceInfo is { } info ? info.Namespace : element.Node.ForeignNamespace ?? HtmlNamespace;

    private string? LocateNamespace(JsValue self, string? prefix)
    {
        switch (self)
        {
            case AttrObject attr:
                return OwnerOf(attr) is { } owner ? LocateNamespace(owner, prefix) : null;
            case NodeObject node when node.Node is DomElement:
            {
                if (ElementNamespaceOf(node) is { } own && (node.NamespaceInfo?.Prefix) == prefix)
                    return own;

                foreach (var name in node.Node.AttributeNames)
                {
                    var info = AttributeName(node, name);
                    if (info.Namespace != XmlnsNamespace)
                        continue;
                    if ((info.Prefix == "xmlns" && info.LocalName == prefix) || (prefix is null && info.Prefix is null && info.LocalName == "xmlns"))
                    {
                        var value = node.Node.GetAttribute(name);
                        return string.IsNullOrEmpty(value) ? null : value;
                    }
                }

                return node.Node.ParentNode is DomElement parent ? LocateNamespace(Wrap(parent), prefix) : null;
            }

            case NodeObject { Node: DomDocument } document:
                return ((DomDocument)document.Node).DocumentElement is { } root ? LocateNamespace(Wrap(root), prefix) : null;
            case NodeObject { Node: DomDocumentType or DomFragment }:
                return null;
            case NodeObject other:
                return other.Node.ParentNode is DomElement owner2 ? LocateNamespace(Wrap(owner2), prefix) : null;
            default:
                return null;
        }
    }

    private string? LocatePrefix(JsValue self, string ns)
    {
        switch (self)
        {
            case AttrObject attr:
                return OwnerOf(attr) is { } owner ? LocatePrefix(owner, ns) : null;
            case NodeObject node when node.Node is DomElement:
            {
                if (ElementNamespaceOf(node) == ns && node.NamespaceInfo?.Prefix is { } prefix)
                    return prefix;

                foreach (var name in node.Node.AttributeNames)
                {
                    var info = AttributeName(node, name);
                    if (info.Prefix == "xmlns" && node.Node.GetAttribute(name) == ns)
                        return info.LocalName;
                }

                return node.Node.ParentNode is DomElement parent ? LocatePrefix(Wrap(parent), ns) : null;
            }

            case NodeObject { Node: DomDocument } document:
                return ((DomDocument)document.Node).DocumentElement is { } root ? LocatePrefix(Wrap(root), ns) : null;
            case NodeObject { Node: DomDocumentType or DomFragment }:
                return null;
            case NodeObject other:
                return other.Node.ParentNode is DomElement owner2 ? LocatePrefix(Wrap(owner2), ns) : null;
            default:
                return null;
        }
    }

    // The descendant elements with a namespace and a local name; "*" matches any.
    private IEnumerable<DomNode> ElementsByNamespace(DomNode root, JsValue namespaceArg, string local)
    {
        var any = Js.AsText(Js.IsNullish(namespaceArg) ? Js.Str(string.Empty) : namespaceArg) == "*" && !Js.IsNullish(namespaceArg);
        var ns = NullIfEmpty(namespaceArg);
        return root.QuerySelectorAll("*").Where(element =>
        {
            var wrapper = Wrap(element);
            var elementNs = ElementNamespaceOf(wrapper);
            var elementLocal = wrapper.NamespaceInfo?.LocalName ?? (DocumentOf(element).IsHtml ? element.LocalName!.ToLowerInvariant() : element.LocalName!);
            return (any || elementNs == ns) && (local == "*" || elementLocal == local);
        });
    }
}
