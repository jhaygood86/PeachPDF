using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using PeachBrackets.ScriptHosting;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Scripting.Internal;

internal sealed partial class ScriptRuntime
{
    private ObjectInstance NodePrototype = null!;
    private ObjectInstance ElementPrototype = null!;
    private ObjectInstance TextPrototype = null!;
    private ObjectInstance CharacterDataPrototype = null!;
    private ObjectInstance CommentPrototype = null!;
    private ObjectInstance CDataPrototype = null!;
    private ObjectInstance ProcessingInstructionPrototype = null!;
    private ObjectInstance DocumentTypePrototype = null!;
    private ObjectInstance DocumentPrototype = null!;
    private ObjectInstance XmlDocumentPrototype = null!;
    private ObjectInstance FragmentPrototype = null!;
    private ObjectInstance StylePrototype = null!;
    private ObjectInstance TokenListPrototype = null!;

    // Attributes a script reads and writes as properties of the element: the property name and the attribute it stands for.
    private static readonly (string Property, string Attribute)[] TextAttributes =
    [
        ("title", "title"), ("lang", "lang"), ("dir", "dir"), ("type", "type"), ("value", "value"), ("href", "href"), ("src", "src"),
        ("alt", "alt"), ("placeholder", "placeholder"), ("rel", "rel"), ("target", "target"), ("role", "role"), ("htmlFor", "for"), ("action", "action"),
        ("method", "method"), ("media", "media"), ("charset", "charset"), ("srcset", "srcset"), ("sizes", "sizes"), ("min", "min"), ("max", "max"),
        ("step", "step"), ("content", "content"), ("accept", "accept"), ("pattern", "pattern"), ("label", "label"), ("scope", "scope"), ("headers", "headers"),
        ("span", "span"), ("start", "start"), ("size", "size"), ("rows", "rows"), ("cols", "cols"), ("maxLength", "maxlength"), ("tabIndex", "tabindex"),
        ("colSpan", "colspan"), ("rowSpan", "rowspan"), ("width", "width"), ("height", "height"), ("accessKey", "accesskey"), ("autocomplete", "autocomplete"),
    ];

    private static readonly (string Property, string Attribute)[] BooleanAttributes =
    [
        ("hidden", "hidden"), ("disabled", "disabled"), ("checked", "checked"), ("selected", "selected"), ("open", "open"), ("readOnly", "readonly"),
        ("required", "required"), ("multiple", "multiple"), ("autofocus", "autofocus"), ("controls", "controls"), ("loop", "loop"), ("muted", "muted"),
        ("defer", "defer"), ("async", "async"), ("draggable", "draggable"), ("noValidate", "novalidate"), ("reversed", "reversed"),
    ];

    // The element interfaces a page checks with instanceof, by element name.
    private static readonly Dictionary<string, string> ElementInterfaces = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a"] = "HTMLAnchorElement", ["area"] = "HTMLAreaElement", ["audio"] = "HTMLAudioElement", ["base"] = "HTMLBaseElement",
        ["body"] = "HTMLBodyElement", ["br"] = "HTMLBRElement", ["button"] = "HTMLButtonElement", ["canvas"] = "HTMLCanvasElement",
        ["data"] = "HTMLDataElement", ["datalist"] = "HTMLDataListElement", ["details"] = "HTMLDetailsElement", ["dialog"] = "HTMLDialogElement",
        ["dir"] = "HTMLDirectoryElement", ["div"] = "HTMLDivElement", ["dl"] = "HTMLDListElement", ["embed"] = "HTMLEmbedElement",
        ["fieldset"] = "HTMLFieldSetElement", ["font"] = "HTMLFontElement", ["form"] = "HTMLFormElement", ["frame"] = "HTMLFrameElement",
        ["frameset"] = "HTMLFrameSetElement", ["head"] = "HTMLHeadElement", ["hr"] = "HTMLHRElement", ["html"] = "HTMLHtmlElement",
        ["iframe"] = "HTMLIFrameElement", ["img"] = "HTMLImageElement", ["input"] = "HTMLInputElement", ["label"] = "HTMLLabelElement",
        ["legend"] = "HTMLLegendElement", ["li"] = "HTMLLIElement", ["link"] = "HTMLLinkElement", ["map"] = "HTMLMapElement",
        ["marquee"] = "HTMLMarqueeElement", ["menu"] = "HTMLMenuElement", ["meta"] = "HTMLMetaElement", ["meter"] = "HTMLMeterElement",
        ["ins"] = "HTMLModElement", ["del"] = "HTMLModElement", ["object"] = "HTMLObjectElement", ["ol"] = "HTMLOListElement",
        ["optgroup"] = "HTMLOptGroupElement", ["option"] = "HTMLOptionElement", ["output"] = "HTMLOutputElement", ["p"] = "HTMLParagraphElement",
        ["param"] = "HTMLParamElement", ["picture"] = "HTMLPictureElement", ["pre"] = "HTMLPreElement", ["listing"] = "HTMLPreElement",
        ["xmp"] = "HTMLPreElement", ["progress"] = "HTMLProgressElement", ["q"] = "HTMLQuoteElement", ["blockquote"] = "HTMLQuoteElement",
        ["script"] = "HTMLScriptElement", ["select"] = "HTMLSelectElement", ["slot"] = "HTMLSlotElement", ["source"] = "HTMLSourceElement",
        ["span"] = "HTMLSpanElement", ["style"] = "HTMLStyleElement", ["caption"] = "HTMLTableCaptionElement", ["td"] = "HTMLTableCellElement",
        ["th"] = "HTMLTableCellElement", ["col"] = "HTMLTableColElement", ["colgroup"] = "HTMLTableColElement", ["table"] = "HTMLTableElement",
        ["tr"] = "HTMLTableRowElement", ["tbody"] = "HTMLTableSectionElement", ["thead"] = "HTMLTableSectionElement", ["tfoot"] = "HTMLTableSectionElement",
        ["template"] = "HTMLTemplateElement", ["textarea"] = "HTMLTextAreaElement", ["time"] = "HTMLTimeElement", ["title"] = "HTMLTitleElement",
        ["track"] = "HTMLTrackElement", ["ul"] = "HTMLUListElement", ["video"] = "HTMLVideoElement", ["h1"] = "HTMLHeadingElement",
        ["h2"] = "HTMLHeadingElement", ["h3"] = "HTMLHeadingElement", ["h4"] = "HTMLHeadingElement", ["h5"] = "HTMLHeadingElement",
        ["h6"] = "HTMLHeadingElement",
    };

    private readonly Dictionary<string, ObjectInstance> _interfacePrototypes = [];

    private ObjectInstance ElementPrototypeFor(string? tag)
    {
        if (tag is null || !ElementInterfaces.TryGetValue(tag, out var name))
            return ElementPrototype;

        if (!_interfacePrototypes.TryGetValue(name, out var prototype))
        {
            prototype = new JsObject(Engine) { Prototype = ElementPrototype };
            _interfacePrototypes[name] = prototype;
            InstallReflected(prototype, ReflectedFor(name));
            if (name == "HTMLSlotElement")
                InstallSlotElement(prototype);
            if (name == "HTMLDialogElement")
                InstallDialog(prototype);
            if (name == "HTMLStyleElement")
                Js.Accessor(Engine, prototype, "sheet", self => CssFaceOf(En(self).Sheet));
            if (name == "HTMLTemplateElement")
                Js.Accessor(Engine, prototype, "content", self => WrapOrNull(En(self).Content));
        }

        return prototype;
    }

    // The window an iframe's document has: its document and the interfaces a page reaches through it.
    private readonly Dictionary<DomDocument, ObjectInstance> _windows = [];

    // The window of the document of a frame of this page is the one object the frame's element gives (a WindowProxy), so defaultView and contentWindow agree.
    private JsValue? FrameWindowOf(DomDocument document)
    {
        foreach (var (element, frame) in _frames)
        {
            if (ReferenceEquals(frame.Document, document) && _frameWindowProxy is { } proxyOf)
                return proxyOf(element);
        }

        return null;
    }

    // The address a document's relative references resolve against: its first base element's href resolved against the document's address, else the address.
    private string BaseOf(DomDocument document)
    {
        var address = ServicesOf(document).BaseUri?.AbsoluteUri ?? "about:blank";
        var element = document.QuerySelector("base[href]");
        if (element?.GetAttribute("href") is { } href)
        {
            // An address with a scheme of its own stands as it is (about:blank has no authority, which a relative resolution would not keep).
            if (System.Text.RegularExpressions.Regex.IsMatch(href, "^[A-Za-z][A-Za-z0-9+.-]*:"))
                return href.Trim();

            if (Uri.TryCreate(ServicesOf(document).BaseUri ?? new Uri("about:blank"), href, out var resolved))
                return resolved.AbsoluteUri;
        }

        return address;
    }

    // The document a document object stands for.
    private DomDocument D(JsValue self) => DocumentOf(Sn(self));

    private JsValue ImportNode(DomDocument into, DomNode node, bool deep)
    {
        if (node is DomDocument or DomShadowRoot)
            throw DomError("NotSupportedError", "This node cannot be imported.");

        var copy = node.CloneNode(deep);
        into.AdoptNode(copy);
        return Wrap(copy);
    }

    private JsValue AdoptNode(DomDocument into, DomNode node)
    {
        if (node is DomDocument)
            throw DomError("NotSupportedError", "A document cannot be adopted.");
        if (node is DomShadowRoot)
            throw DomError("HierarchyRequestError", "A shadow root cannot be adopted.");

        into.AdoptNode(node);
        return Wrap(node);
    }

    private NodeObject Node(JsValue self) => self as NodeObject ?? throw TypeError("Illegal invocation");

    private DomNode Sn(JsValue self) => Node(self).Node;

    private DomElement En(JsValue self) => Node(self).Node as DomElement ?? throw TypeError("Illegal invocation");

    private DomNode NodeArg(JsValue[] args, int index) =>
        Js.Arg(args, index) is NodeObject node ? node.Node : throw TypeError("The argument is not a Node.");

    private void InstallPrototypes()
    {
        var objectPrototype = Engine.Intrinsics.Object.PrototypeObject;
        InstallEventPrototypes(objectPrototype);

        NodePrototype = new JsObject(Engine);
        NodePrototype.Prototype = EventTargetPrototype;
        InstallNode();

        ElementPrototype = new JsObject(Engine);
        ElementPrototype.Prototype = NodePrototype;
        InstallElement();

        CharacterDataPrototype = new JsObject(Engine);
        CharacterDataPrototype.Prototype = NodePrototype;
        Js.Accessor(Engine, CharacterDataPrototype, "data", self => Js.Str(Sn(self).Data), (self, value) => Sn(self).Data = value.IsNull() ? string.Empty : Js.AsText(value));
        Js.Accessor(Engine, CharacterDataPrototype, "length", self => Js.Num((Sn(self).Data ?? string.Empty).Length));

        TextPrototype = new JsObject(Engine);
        TextPrototype.Prototype = CharacterDataPrototype;
        Js.Accessor(Engine, TextPrototype, "wholeText", self => Js.Str(Sn(self).Data));

        CDataPrototype = new JsObject(Engine);
        CDataPrototype.Prototype = TextPrototype;

        CommentPrototype = new JsObject(Engine);
        CommentPrototype.Prototype = CharacterDataPrototype;

        ProcessingInstructionPrototype = new JsObject(Engine);
        ProcessingInstructionPrototype.Prototype = CharacterDataPrototype;
        Js.Accessor(Engine, ProcessingInstructionPrototype, "target", self => Js.Str(Sn(self).Name));

        DocumentTypePrototype = new JsObject(Engine);
        DocumentTypePrototype.Prototype = NodePrototype;
        Js.Accessor(Engine, DocumentTypePrototype, "name", self => Js.Str(Sn(self).Name));
        Js.Accessor(Engine, DocumentTypePrototype, "publicId", self => Js.Str((Sn(self) as DomDocumentType)?.PublicId));
        Js.Accessor(Engine, DocumentTypePrototype, "systemId", self => Js.Str((Sn(self) as DomDocumentType)?.SystemId));

        FragmentPrototype = new JsObject(Engine);
        FragmentPrototype.Prototype = NodePrototype;
        InstallParentOperations(FragmentPrototype);

        DocumentPrototype = new JsObject(Engine);
        DocumentPrototype.Prototype = NodePrototype;
        InstallDocument();
        InstallParentOperations(DocumentPrototype);

        XmlDocumentPrototype = new JsObject(Engine);
        XmlDocumentPrototype.Prototype = DocumentPrototype;

        StylePrototype = new JsObject(Engine);
        StylePrototype.Prototype = objectPrototype;
        InstallStyle();

        TokenListPrototype = new JsObject(Engine);
        TokenListPrototype.Prototype = objectPrototype;
        InstallTokenList();

        InstallShadowDom();

        InstallEventConstructors();
    }

    private void InstallNode()
    {
        var p = NodePrototype;
        foreach (var (name, value) in new[] { ("ELEMENT_NODE", 1), ("ATTRIBUTE_NODE", 2), ("TEXT_NODE", 3), ("CDATA_SECTION_NODE", 4), ("ENTITY_REFERENCE_NODE", 5), ("ENTITY_NODE", 6), ("PROCESSING_INSTRUCTION_NODE", 7), ("COMMENT_NODE", 8), ("DOCUMENT_NODE", 9), ("DOCUMENT_TYPE_NODE", 10), ("DOCUMENT_FRAGMENT_NODE", 11), ("NOTATION_NODE", 12) })
            p.FastSetProperty(name, new PropertyDescriptor(Js.Num(value), PropertyFlag.AllForbidden));

        Js.Accessor(Engine, p, "nodeType", self => Js.Num((int)Sn(self).NodeType));
        Js.Accessor(Engine, p, "nodeName", self => Js.Str(Sn(self) switch
        {
            DomElement => QualifiedName(Node(self)),
            DomText text => text is PeachBrackets.Dom.CDataSection ? "#cdata-section" : "#text",
            DomComment => "#comment",
            DomProcessingInstruction or DomDocumentType => Sn(self).Name ?? string.Empty,
            DomDocument => "#document",
            _ => "#document-fragment",
        }));
        Js.Accessor(Engine, p, "nodeValue", self => Sn(self).Data is { } data ? Js.Str(data) : JsValue.Null,
            (self, value) => { if (Sn(self).Data is not null) Sn(self).Data = Js.IsNullish(value) ? string.Empty : Js.AsText(value); });
        Js.Accessor(Engine, p, "parentNode", self => WrapOrNull(Sn(self).ParentNode));
        Js.Accessor(Engine, p, "parentElement", self => Sn(self).ParentNode is DomElement parent ? Wrap(parent) : JsValue.Null);
        Js.Accessor(Engine, p, "childNodes", self => Node(self).ChildNodesList ??= WrapLive(DocumentOf(Sn(self)), () => Sn(self).ChildNodes, false));
        Js.Accessor(Engine, p, "firstChild", self => WrapOrNull(Sn(self).FirstChild));
        Js.Accessor(Engine, p, "lastChild", self => WrapOrNull(Sn(self).LastChild));
        Js.Accessor(Engine, p, "previousSibling", self => WrapOrNull(Sn(self).PreviousSibling));
        Js.Accessor(Engine, p, "nextSibling", self => WrapOrNull(Sn(self).NextSibling));
        Js.Accessor(Engine, p, "isConnected", self => Js.Bool(Sn(self).IsConnected));
        Js.Accessor(Engine, p, "baseURI", self => Js.Str(BaseOf(DocumentOf(Sn(self)))));
        Js.Accessor(Engine, p, "ownerDocument", self => Sn(self) is DomDocument ? JsValue.Null : Wrap(DocumentOf(Sn(self))));
        Js.Accessor(Engine, p, "textContent",
            self => Sn(self) is DomDocument or DomDocumentType ? JsValue.Null : Js.Str(Sn(self).TextContent),
            (self, value) =>
            {
                if (Sn(self) is not (DomDocument or DomDocumentType)) Sn(self).TextContent = Js.IsNullish(value) ? string.Empty : Js.AsText(value);
            });

        Js.Method(Engine, p, "hasChildNodes", 0, (self, _) => Js.Bool(Sn(self).ChildNodes.Count > 0));
        Js.Method(Engine, p, "appendChild", 1, (self, args) => Wrap(Guard(() => Sn(self).AppendChild(NodeArg(args, 0)))));
        Js.Method(Engine, p, "insertBefore", 2, (self, args) =>
            Wrap(Guard(() => Sn(self).InsertBefore(NodeArg(args, 0), Js.IsNullish(Js.Arg(args, 1)) ? null : NodeArg(args, 1)))));
        Js.Method(Engine, p, "removeChild", 1, (self, args) => Wrap(Guard(() => Sn(self).RemoveChild(NodeArg(args, 0)))));
        Js.Method(Engine, p, "replaceChild", 2, (self, args) => Wrap(Guard(() => Sn(self).ReplaceChild(NodeArg(args, 0), NodeArg(args, 1)))));
        Js.Method(Engine, p, "cloneNode", 0, (self, args) =>
        {
            if (Sn(self) is DomShadowRoot)
                throw DomError("NotSupportedError", "A shadow root cannot be cloned.");
            var deep = TypeConverter.ToBoolean(Js.Arg(args, 0));
            if (Sn(self) is DomDocument document)
            {
                var holder = document.CreateDocumentFragment();
                if (deep)
                {
                    foreach (var child in document.ChildNodes)
                        holder.AppendChild(child.CloneNode(deep: true));
                }

                return Wrap(holder);
            }

            return Wrap(Sn(self).CloneNode(deep));
        });
        Js.Method(Engine, p, "contains", 1, (self, args) =>
        {
            if (Js.Arg(args, 0) is not NodeObject other) return JsBoolean.False;
            return Js.Bool(Sn(self).Contains(other.Node));
        });
        Js.Method(Engine, p, "normalize", 0, (_, _) => JsValue.Undefined);
        Js.Method(Engine, p, "isEqualNode", 1, (self, args) =>
            Js.Bool(Js.Arg(args, 0) is NodeObject other && Sn(self).IsEqualNode(other.Node)));
        Js.Method(Engine, p, "isSameNode", 1, (self, args) => Js.Bool(ReferenceEquals(Js.Arg(args, 0), self)));
        Js.Method(Engine, p, "getRootNode", 0, (self, _) =>
        {
            var node = Sn(self);
            while (node.ParentNode is { } parent) node = parent;
            return Wrap(node);
        });
    }

    // Wraps a tree operation so the exceptions it throws are the page's to catch.
    private T Guard<T>(Func<T> operation)
    {
        try
        {
            return operation();
        }
        catch (PeachBrackets.Dom.DomException error)
        {
            throw DomError(error.Name, error.Message);
        }
        catch (InvalidOperationException error)
        {
            throw DomError(error.Message.Contains("not a child", StringComparison.Ordinal) ? "NotFoundError" : "HierarchyRequestError", error.Message);
        }
    }

    // The operations that document, fragments and elements share: children, queries, append and prepend.
    private void InstallParentOperations(ObjectInstance p)
    {
        Js.Accessor(Engine, p, "children", self => Node(self).ChildrenList ??= WrapLive(DocumentOf(Sn(self)), () => Sn(self).ChildElementList(), true));
        Js.Accessor(Engine, p, "childElementCount", self => Js.Num(Sn(self).ChildElementList().Count));
        Js.Accessor(Engine, p, "firstElementChild", self => WrapOrNull(Sn(self).ChildElementList().FirstOrDefault()));
        Js.Accessor(Engine, p, "lastElementChild", self => WrapOrNull(Sn(self).ChildElementList().LastOrDefault()));
        Js.Method(Engine, p, "querySelector", 1, (self, args) =>
            WrapOrNull(QueryGuard(() => Sn(self).QuerySelector(Js.AsText(Js.Arg(args, 0))))));
        Js.Method(Engine, p, "querySelectorAll", 1, (self, args) =>
            WrapList(QueryGuard(() => Sn(self).QuerySelectorAll(Js.AsText(Js.Arg(args, 0))))!));
        Js.Method(Engine, p, "append", 1, (self, args) =>
        {
            Sn(self).AppendChild(ToNode(DocumentOf(Sn(self)), args));
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "prepend", 1, (self, args) =>
        {
            Sn(self).InsertBefore(ToNode(DocumentOf(Sn(self)), args), Sn(self).FirstChild);
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "replaceChildren", 0, (self, args) =>
        {
            foreach (var child in Sn(self).ChildNodes.ToArray()) Sn(self).RemoveChild(child);
            if (args.Length > 0) Sn(self).AppendChild(ToNode(DocumentOf(Sn(self)), args));
            return JsValue.Undefined;
        });
    }

    private T? QueryGuard<T>(Func<T> query)
    {
        try
        {
            return query();
        }
        catch (PeachBrackets.Dom.DomException error)
        {
            throw DomError(error.Name, error.Message);
        }
        catch (ArgumentException error)
        {
            throw DomError("SyntaxError", error.Message);
        }
    }

    // The nodes and strings of an append(...) call as one node: strings become text nodes.
    private DomNode ToNode(DomDocument document, JsValue[] args)
    {
        var fragment = document.CreateDocumentFragment();
        foreach (var arg in args)
            fragment.AppendChild(arg is NodeObject node ? node.Node : document.CreateTextNode(Js.AsText(arg)));

        return fragment;
    }

    private void InstallElement()
    {
        var p = ElementPrototype;
        InstallParentOperations(p);

        Js.Accessor(Engine, p, "tagName", self => Js.Str(QualifiedName(Node(self))));
        Js.Accessor(Engine, p, "localName", self => Js.Str(Node(self).NamespaceInfo?.LocalName ?? (DocumentOf(En(self)).IsHtml && En(self).ForeignNamespace is null ? En(self).LocalName!.ToLowerInvariant() : En(self).LocalName)));
        Js.Accessor(Engine, p, "namespaceURI", self => Js.Str(Node(self).NamespaceInfo is { } ns ? ns.Namespace : En(self).ForeignNamespace ?? HtmlNamespace));
        Js.Accessor(Engine, p, "prefix", self => Js.Str(Node(self).NamespaceInfo?.Prefix));
        Js.Accessor(Engine, p, "id", self => Js.Str(En(self).Id), (self, value) => En(self).SetAttribute("id", Js.AsText(value)));
        Js.Accessor(Engine, p, "className", self => Js.Str(En(self).GetAttribute("class") ?? string.Empty),
            (self, value) => En(self).SetAttribute("class", Js.AsText(value)));
        Js.Accessor(Engine, p, "classList", self =>
        {
            var node = Node(self);
            return node.ClassList ??= new TokenListObject(this, node.Node);
        }, (self, value) => En(self).SetAttribute("class", Js.AsText(value)));
        Js.Accessor(Engine, p, "style", self =>
        {
            var node = Node(self);
            return node.Style ??= new StyleObject(Engine, StylePrototype, node.Element.Style);
        }, (self, value) => En(self).Style.CssText = Js.AsText(value));

        Js.Accessor(Engine, p, "innerHTML", self => Js.Str(En(self).InnerHtml), (self, value) => En(self).InnerHtml = value.IsNull() ? string.Empty : Js.AsText(value));
        Js.Accessor(Engine, p, "attributeStyleMap", self => TypedOm().Get("mapOf").Call(JsValue.Undefined, [self]));
        Js.Accessor(Engine, p, "outerHTML", self => Js.Str(En(self).OuterHtml), (self, value) =>
        {
            var element = En(self);
            var parent = element.ParentNode;
            if (parent is null)
                return;
            if (parent is DomDocument)
                throw DomError("NoModificationAllowedError", "The element's parent is a document.");
            parent.ReplaceChild(CreateFragment(DocumentOf(element), value.IsNull() ? string.Empty : Js.AsText(value)), element);
        });
        Js.Accessor(Engine, p, "innerText", self => Js.Str(En(self).TextContent), (self, value) => En(self).TextContent = Js.AsText(value));
        Js.Accessor(Engine, p, "previousElementSibling", self => WrapOrNull(ElementSibling(Sn(self), -1)));
        Js.Accessor(Engine, p, "nextElementSibling", self => WrapOrNull(ElementSibling(Sn(self), 1)));
        Js.Accessor(Engine, p, "attributes", self => Js.Array(Engine, [.. En(self).AttributeNames.Select(name => (JsValue)AttributeObject(En(self), name))]));

        Js.Method(Engine, p, "getAttribute", 1, (self, args) => Js.Str(En(self).GetAttribute(Js.AsText(Js.Arg(args, 0)))));
        Js.Method(Engine, p, "setAttribute", 2, (self, args) =>
        {
            En(self).SetAttribute(Js.AsText(Js.Arg(args, 0)), Js.AsText(Js.Arg(args, 1)));
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "removeAttribute", 1, (self, args) =>
        {
            En(self).RemoveAttribute(Js.AsText(Js.Arg(args, 0)));
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "hasAttribute", 1, (self, args) => Js.Bool(En(self).HasAttribute(Js.AsText(Js.Arg(args, 0)))));
        Js.Method(Engine, p, "hasAttributes", 0, (self, _) => Js.Bool(En(self).AttributeNames.Count > 0));
        Js.Method(Engine, p, "getAttributeNames", 0, (self, _) => Js.Array(Engine, [.. En(self).AttributeNames.Select(Js.Str)]));
        Js.Method(Engine, p, "toggleAttribute", 1, (self, args) =>
        {
            var name = Js.AsText(Js.Arg(args, 0));
            var force = Js.Arg(args, 1);
            var has = En(self).HasAttribute(name);
            var want = force.IsUndefined() ? !has : TypeConverter.ToBoolean(force);
            if (want && !has) En(self).SetAttribute(name, string.Empty);
            else if (!want && has) En(self).RemoveAttribute(name);
            return Js.Bool(want);
        });
        Js.Method(Engine, p, "matches", 1, (self, args) => Js.Bool(QueryGuard(() => En(self).Matches(Js.AsText(Js.Arg(args, 0))))));
        Js.Method(Engine, p, "webkitMatchesSelector", 1, (self, args) => Js.Bool(QueryGuard(() => En(self).Matches(Js.AsText(Js.Arg(args, 0))))));
        Js.Method(Engine, p, "closest", 1, (self, args) => WrapOrNull(QueryGuard(() => En(self).Closest(Js.AsText(Js.Arg(args, 0))))));
        Js.Method(Engine, p, "getElementsByTagName", 1, (self, args) =>
        {
            var name = Js.AsText(Js.Arg(args, 0));
            return WrapLive(DocumentOf(En(self)), () => ElementsByTagName(En(self), name), true);
        });
        Js.Method(Engine, p, "getElementsByClassName", 1, (self, args) =>
        {
            var names = Js.AsText(Js.Arg(args, 0));
            return WrapLive(DocumentOf(En(self)), () => ElementsByClassName(En(self), names), true);
        });
        Js.Method(Engine, p, "remove", 0, (self, _) =>
        {
            Sn(self).Remove();
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "before", 1, (self, args) =>
        {
            Sn(self).ParentNode?.InsertBefore(ToNode(DocumentOf(Sn(self)), args), Sn(self));
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "after", 1, (self, args) =>
        {
            Sn(self).ParentNode?.InsertBefore(ToNode(DocumentOf(Sn(self)), args), Sn(self).NextSibling);
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "replaceWith", 1, (self, args) =>
        {
            Sn(self).ParentNode?.ReplaceChild(ToNode(DocumentOf(Sn(self)), args), Sn(self));
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "insertAdjacentHTML", 2, (self, args) =>
        {
            // The markup is parsed for the element it goes into: the element itself, or its parent when it goes before or after it.
            var element = En(self);
            var where = Js.AsText(Js.Arg(args, 0));
            var markup = Js.AsText(Js.Arg(args, 1));
            var context = where.Equals("beforebegin", StringComparison.OrdinalIgnoreCase) || where.Equals("afterend", StringComparison.OrdinalIgnoreCase) ? element.ParentNode : element;
            var fragment = context is DomElement enclosing
                ? CreateFragment(DocumentOf(element), markup, enclosing)
                : CreateFragment(DocumentOf(element), markup);
            return InsertAdjacent(element, where, fragment, JsValue.Undefined, markup: true);
        });
        Js.Method(Engine, p, "insertAdjacentElement", 2, (self, args) => InsertAdjacent(En(self), Js.AsText(Js.Arg(args, 0)), NodeArg(args, 1), Js.Arg(args, 1)));
        Js.Method(Engine, p, "insertAdjacentText", 2, (self, args) => InsertAdjacent(En(self), Js.AsText(Js.Arg(args, 0)), DocumentOf(En(self)).CreateTextNode(Js.AsText(Js.Arg(args, 1))), JsValue.Undefined));
        // click() sends the click a user would: a bubbling, cancelable mouse event, unless the element is a disabled control.
        Js.Method(Engine, p, "click", 0, (self, _) =>
        {
            var node = En(self);
            if (node.HasAttribute("disabled") && node.LocalName?.ToLowerInvariant() is "button" or "input" or "select" or "textarea")
                return JsValue.Undefined;

            var click = (EventObject)Engine.Evaluate("(function () { return new MouseEvent('click', { bubbles: true, cancelable: true, composed: true }); })").Call(JsValue.Undefined, []);
            DispatchEvent(Node(self), click);
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "submit", 0, (self, _) =>
        {
            if (En(self).LocalName == "form")
                En(self).Submit();

            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "requestSubmit", 0, (self, args) =>
        {
            if (En(self).LocalName == "form")
                En(self).RequestSubmit(Js.Arg(args, 0) is NodeObject { Node: DomElement submitter } ? submitter : null);

            return JsValue.Undefined;
        });
        foreach (var focus in new[] { "scrollIntoView", "scrollTo", "scroll", "select" })
            Js.Method(Engine, p, focus, 0, (_, _) => JsValue.Undefined);

        foreach (var (property, attribute) in TextAttributes)
        {
            var (prop, attr) = (property, attribute);
            Js.Accessor(Engine, p, prop, self => Js.Str(En(self).GetAttribute(attr) ?? string.Empty), (self, value) => En(self).SetAttribute(attr, Js.AsText(value)));
        }

        foreach (var (property, attribute) in BooleanAttributes)
        {
            var (prop, attr) = (property, attribute);
            Js.Accessor(Engine, p, prop, self => Js.Bool(En(self).HasAttribute(attr)), (self, value) =>
            {
                if (TypeConverter.ToBoolean(value)) En(self).SetAttribute(attr, string.Empty);
                else En(self).RemoveAttribute(attr);
            });
        }

        InstallReflected(p, GlobalReflected());

        // A form control's value is the attribute here: there is no user to change it.
        Js.Accessor(Engine, p, "dataset", self =>
        {
            var data = Js.NewObject(Engine);
            foreach (var name in En(self).AttributeNames.Where(n => n.StartsWith("data-", StringComparison.OrdinalIgnoreCase)))
                data.FastSetProperty(DataKey(name), new PropertyDescriptor(Js.Str(En(self).GetAttribute(name)), PropertyFlag.ConfigurableEnumerableWritable));

            return data;
        });

        Js.Method(Engine, p, "getBoundingClientRect", 0, (self, _) => RectObject(PageRectOf(En(self))));
        Js.Method(Engine, p, "getClientRects", 0, (self, _) => Js.Array(Engine, [RectObject(PageRectOf(En(self)))]));
        Js.Accessor(Engine, p, "offsetWidth", self => Js.Num(Math.Round(LayoutOf(En(self)).Width)));
        Js.Accessor(Engine, p, "offsetHeight", self => Js.Num(Math.Round(LayoutOf(En(self)).Height)));
        Js.Accessor(Engine, p, "offsetLeft", self => Js.Num(Math.Round(LayoutOf(En(self)).X)));
        Js.Accessor(Engine, p, "offsetTop", self => Js.Num(Math.Round(LayoutOf(En(self)).Y)));
        Js.Accessor(Engine, p, "clientWidth", self => Js.Num(Math.Round(LayoutOf(En(self)).Width)));
        Js.Accessor(Engine, p, "clientHeight", self => Js.Num(Math.Round(LayoutOf(En(self)).Height)));
        Js.Accessor(Engine, p, "scrollWidth", self => Js.Num(Math.Round(LayoutOf(En(self)).Width)));
        Js.Accessor(Engine, p, "scrollHeight", self => Js.Num(Math.Round(LayoutOf(En(self)).Height)));
        Js.Accessor(Engine, p, "scrollTop", _ => Js.Num(0), (_, _) => { });
        Js.Accessor(Engine, p, "scrollLeft", _ => Js.Num(0), (_, _) => { });
        Js.Accessor(Engine, p, "offsetParent", self => WrapOrNull(Document.Body is { } body && !ReferenceEquals(body, En(self)) ? body : null));
    }

    private static string DataKey(string attribute)
    {
        var parts = attribute["data-".Length..].Split('-');
        return parts[0] + string.Concat(parts.Skip(1).Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..]));
    }

    private ObjectInstance AttributeObject(DomNode node, string name)
    {
        var attribute = Js.NewObject(Engine);
        Js.Value(attribute, "name", Js.Str(name));
        Js.Value(attribute, "localName", Js.Str(name));
        Js.Value(attribute, "value", Js.Str(node.GetAttribute(name)));
        Js.Value(attribute, "nodeValue", Js.Str(node.GetAttribute(name)));
        return attribute;
    }

    private static DomNode? ElementSibling(DomNode node, int step)
    {
        if (node.ParentNode is not { } parent)
            return null;

        return node is DomElement element ? (step < 0 ? element.PreviousElementSibling : element.NextElementSibling) : null;
    }

    private JsValue InsertAdjacent(DomNode element, string where, DomNode node, JsValue result, bool markup = false)
    {
        if (markup && where.ToLowerInvariant() is "beforebegin" or "afterend" && (element.ParentNode is null || element.ParentNode is DomDocument))
            throw DomError("NoModificationAllowedError", "The element has no parent that can take the markup.");

        switch (where.ToLowerInvariant())
        {
            case "beforebegin": element.ParentNode?.InsertBefore(node, element); break;
            case "afterbegin": element.InsertBefore(node, element.FirstChild); break;
            case "beforeend": element.AppendChild(node); break;
            case "afterend": element.ParentNode?.InsertBefore(node, element.NextSibling); break;
            default: throw DomError("SyntaxError", "The position '" + where + "' is not valid.");
        }

        return result;
    }

    // The encoding a document declares in a meta element (charset, or a Content-Type http-equiv), by its Encoding Standard name; the UTF-16 labels mean UTF-8 there.
    private static string CharacterSetOf(DomDocument document)
    {
        if (!document.IsHtml)
            return "UTF-8";

        string? label = document.QuerySelector("meta[charset]")?.GetAttribute("charset");
        if (label is null)
        {
            foreach (var meta in document.QuerySelectorAll("meta[http-equiv]"))
            {
                if (string.Equals(meta.GetAttribute("http-equiv")?.Trim(), "content-type", StringComparison.OrdinalIgnoreCase)
                    && System.Text.RegularExpressions.Regex.Match(meta.GetAttribute("content") ?? string.Empty, @"charset\s*=\s*[""']?([^\s;""']+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } found)
                {
                    label = found.Groups[1].Value;
                    break;
                }
            }
        }

        var name = label is null ? null : EncodingLabels.NameOf(label);
        return name is null or "replacement" || name.StartsWith("UTF-16", StringComparison.Ordinal) ? "UTF-8" : name;
    }

    private void InstallDocument()
    {
        var p = DocumentPrototype;
        Js.Accessor(Engine, p, "documentElement", self => WrapOrNull(D(self).DocumentElement));
        Js.Accessor(Engine, p, "head", self => WrapOrNull(D(self).Head));
        Js.Accessor(Engine, p, "body", self => WrapOrNull(D(self).Body));
        Js.Accessor(Engine, p, "scrollingElement", self => WrapOrNull(D(self).DocumentElement));
        Js.Accessor(Engine, p, "title", self => Js.Str(D(self).Title), (self, value) =>
        {
            var title = D(self).GetElementsByTagName("title").FirstOrDefault();
            if (title is null && D(self).Head is { } head)
                head.AppendChild(title = D(self).CreateElement("title"));

            if (title is not null) title.TextContent = Js.AsText(value);
        });
        Js.Accessor(Engine, p, "readyState", self => Js.Str(ReadyState));
        Js.Accessor(Engine, p, "compatMode", self => Js.Str(D(self).IsHtml ? D(self).CompatMode : "CSS1Compat"));
        Js.Accessor(Engine, p, "characterSet", self => Js.Str(CharacterSetOf(D(self))));
        Js.Accessor(Engine, p, "charset", self => Js.Str(CharacterSetOf(D(self))));
        Js.Accessor(Engine, p, "inputEncoding", self => Js.Str(CharacterSetOf(D(self))));
        Js.Accessor(Engine, p, "contentType", self => Js.Str(D(self).ContentType));
        Js.Accessor(Engine, p, "URL", self => Js.Str(_blankDocuments.Contains(D(self)) ? "about:blank" : ServicesOf(D(self)).BaseUri?.AbsoluteUri ?? "about:blank"));
        Js.Accessor(Engine, p, "documentURI", self => Js.Str(_blankDocuments.Contains(D(self)) ? "about:blank" : ServicesOf(D(self)).BaseUri?.AbsoluteUri ?? "about:blank"));
        Js.Accessor(Engine, p, "baseURI", self => Js.Str(BaseOf(DocumentOf(Sn(self)))));
        Js.Accessor(Engine, p, "location", self => ReferenceEquals(D(self), Document) ? Engine.Global.Get("location") : _windows.TryGetValue(D(self), out var frame) && frame is ObjectInstance frameWindow ? frameWindow.Get("location") : JsValue.Null);
        Js.Accessor(Engine, p, "defaultView", self => ReferenceEquals(D(self), Document) ? Engine.Global : FrameWindowOf(D(self)) is { } held ? held : _windows.TryGetValue(D(self), out var window) ? window : JsValue.Null);
        Js.Accessor(Engine, p, "currentScript", self => WrapOrNull(CurrentScript));
        Js.Accessor(Engine, p, "permissionsPolicy", self => PermissionsPolicyObject(D(self)));
        Js.Accessor(Engine, p, "featurePolicy", self => PermissionsPolicyObject(D(self)));
        Js.Accessor(Engine, p, "visibilityState", self => Js.Str("visible"));
        Js.Accessor(Engine, p, "hidden", self => JsBoolean.False);
        Js.Accessor(Engine, p, "cookie", self => Js.Str(ReadCookies(D(self))), (self, value) => WriteCookie(D(self), Js.AsText(value)));
        Js.Accessor(Engine, p, "domain", self => GetDocumentDomain(D(self)), (self, value) => SetDocumentDomain(D(self), Js.AsText(value)));
        Js.Accessor(Engine, p, "referrer", self => Js.Str(string.Empty));
        Js.Accessor(Engine, p, "scripts", self => WrapLive(D(self), () => D(self).GetElementsByTagName("script"), true));
        Js.Accessor(Engine, p, "forms", self => WrapLive(D(self), () => ElementsByTagName(D(self), "form"), true));
        Js.Accessor(Engine, p, "images", self => WrapLive(D(self), () => ElementsByTagName(D(self), "img"), true));
        Js.Accessor(Engine, p, "links", self => WrapLive(D(self), () => D(self).QuerySelectorAll("a[href], area[href]"), true));
        Js.Accessor(Engine, p, "fonts", self => FontFaceSet());
        Js.Method(Engine, p, "createElement", 1, (self, args) =>
        {
            var name = Js.AsText(Js.Arg(args, 0));
            if (!XmlNames.IsElementLocalName(name))
                throw DomError("InvalidCharacterError", $"'{name}' is not a valid element name.");
            var created = Wrap(D(self).CreateElement(name));
            // In an XML document that is not XHTML an element made by createElement has no namespace.
            if (!D(self).IsHtml && D(self).ContentType != "application/xhtml+xml")
            {
                created.Prototype = ElementPrototype;
            }

            return created;
        });
        Js.Method(Engine, p, "createElementNS", 2, (self, args) => CreateElementNs(D(self), Js.Arg(args, 0), Js.AsText(Js.Arg(args, 1))));
        Js.Method(Engine, p, "createTextNode", 1, (self, args) => Wrap(D(self).CreateTextNode(Js.AsText(Js.Arg(args, 0)))));
        Js.Method(Engine, p, "createComment", 1, (self, args) => Wrap(D(self).CreateComment(Js.AsText(Js.Arg(args, 0)))));
        Js.Method(Engine, p, "createProcessingInstruction", 2, (self, args) =>
        {
            var target = Js.AsText(Js.Arg(args, 0));
            var data = Js.AsText(Js.Arg(args, 1));
            if (!XmlNames.IsName(target))
                throw DomError("InvalidCharacterError", $"'{target}' is not a valid processing instruction target.");
            if (data.Contains("?>", StringComparison.Ordinal))
                throw DomError("InvalidCharacterError", "The data contains '?>'.");
            return Wrap(D(self).CreateProcessingInstruction(target, data));
        });
        Js.Accessor(Engine, p, "doctype", self => WrapOrNull(D(self).Doctype));
        Js.Method(Engine, p, "createCDATASection", 1, (self, args) =>
        {
            if (D(self).IsHtml)
                throw DomError("NotSupportedError", "An HTML document has no CDATA sections.");

            var data = Js.AsText(Js.Arg(args, 0));
            if (data.Contains("]]>", StringComparison.Ordinal))
                throw DomError("InvalidCharacterError", "The data contains ']]>'.");

            return Wrap(D(self).CreateCDataSection(data));
        });
        Js.Method(Engine, p, "createDocumentFragment", 0, (self, _) => Wrap(D(self).CreateDocumentFragment()));
        Js.Method(Engine, p, "getElementById", 1, (self, args) => WrapOrNull(D(self).GetElementById(Js.AsText(Js.Arg(args, 0)))));
        Js.Method(Engine, p, "getElementsByTagName", 1, (self, args) =>
        {
            var name = Js.AsText(Js.Arg(args, 0));
            return WrapLive(D(self), () => ElementsByTagName(D(self), name), true);
        });
        Js.Method(Engine, p, "getElementsByClassName", 1, (self, args) =>
        {
            var names = Js.AsText(Js.Arg(args, 0));
            return WrapLive(D(self), () => ElementsByClassName(D(self), names), true);
        });
        Js.Method(Engine, p, "getElementsByName", 1, (self, args) =>
        {
            var name = Js.AsText(Js.Arg(args, 0));
            return WrapLive(D(self), () => D(self).QuerySelectorAll("*").Where(e => e.GetAttribute("name") == name), false);
        });
        Js.Method(Engine, p, "importNode", 1, (self, args) => ImportNode(D(self), NodeArg(args, 0), TypeConverter.ToBoolean(Js.Arg(args, 1))));
        Js.Method(Engine, p, "adoptNode", 1, (self, args) => AdoptNode(D(self), NodeArg(args, 0)));
        Js.Method(Engine, p, "hasFocus", 0, (self, _) => JsBoolean.True);
        Js.Method(Engine, p, "elementFromPoint", 2, (self, args) =>
            Services.CanMeasure ? WrapOrNull(ElementsAtPoint(Num(args, 0), Num(args, 1)).FirstOrDefault()) : WrapOrNull(D(self).Body));
        Js.Method(Engine, p, "elementsFromPoint", 2, (self, args) => Js.Array(Engine, ElementsAtPoint(Num(args, 0), Num(args, 1)).Select(e => (JsValue)Wrap(e)).ToArray()));
        Js.Method(Engine, p, "createEvent", 1, (self, args) => CreateLegacyEvent(Js.AsText(Js.Arg(args, 0))));
        Js.Method(Engine, p, "write", 1, (self, args) => WriteToDocument(D(self), string.Concat(args.Select(Js.AsText))));
        Js.Method(Engine, p, "writeln", 1, (self, args) => WriteToDocument(D(self), string.Concat(args.Select(Js.AsText)) + '\n'));
        Js.Method(Engine, p, "open", 0, (self, _) =>
        {
            // document.open() empties the document and starts collecting what is written until close().
            var document = D(self);
            foreach (var child in document.ChildNodes.ToArray())
                document.RemoveChild(child);

            // The standard erases the event handlers of the document and its window too; without that a frame whose onload opens and closes its own document runs
            // that handler again when close() loads it, for ever.
            if (FrameRuntimeOf(document) is { } opened)
            {
                (opened.Window as TargetObject)?.Handlers.Clear();
                (opened.DocumentObject as TargetObject)?.Handlers.Clear();
            }

            _openWrites[document] = new System.Text.StringBuilder();
            return self;
        });
        Js.Method(Engine, p, "close", 0, (self, _) =>
        {
            var document = D(self);
            if (_openWrites.Remove(document, out var written))
            {
                // What was written is parsed as a whole document, whose nodes become this document's. The scripts of a frame's document are kept, and run when it is complete.
                var frame = FrameRuntimeOf(document);
                var parsed = frame is null ? ParseDocument(written.ToString()) : ParseFramePage(written.ToString());
                foreach (var child in parsed.ChildNodes.ToArray())
                    document.AppendChild(document.AdoptNode(child));

                frame?.RunWrittenScripts();
            }

            return JsValue.Undefined;
        });
    }

    private readonly Dictionary<DomDocument, System.Text.StringBuilder> _openWrites = [];

    private JsValue WriteToDocument(DomDocument document, string text)
    {
        // After document.open() the text is collected until close(); otherwise, during a script, it adds to the body, which is the common intent.
        if (_openWrites.TryGetValue(document, out var written))
            written.Append(text);
        else if (FrameRuntimeOf(document) is { } frame && _blankDocuments.Contains(document) is false)
        {
            // Written into a frame's document after it loaded (no document.open() before it): the standard opens the document, which empties it, and what is written replaces it.
            foreach (var child in document.ChildNodes.ToArray())
                document.RemoveChild(child);

            var parsed = ParseFramePage(text);
            foreach (var child in parsed.ChildNodes.ToArray())
                document.AppendChild(document.AdoptNode(child));

            frame.RunWrittenScripts();
        }
        else if (document.Body is { } body)
            body.AppendChild(CreateFragment(document, text));

        return JsValue.Undefined;
    }

    private ObjectInstance? _typedOm;

    /// <summary>The CSS Typed OM (see <see cref="TypedOmScripts"/>), made the first time a script names part of it.</summary>
    private ObjectInstance TypedOm() => _typedOm ??= Engine.Evaluate(TypedOmScripts.Source).AsObject();

    private void InstallTypedOmGlobals()
    {
        foreach (var name in new[] { "CSSStyleValue", "CSSKeywordValue", "CSSUnitValue", "CSSNumericValue", "StylePropertyMap" })
        {
            var captured = name;
            var getter = Js.Function(Engine, "get " + captured, 0, (_, _) => TypedOm().Get(captured));
            var setter = Js.Function(Engine, "set " + captured, 1, (_, args) =>
            {
                Engine.Global.FastSetProperty(captured, new PropertyDescriptor(Js.Arg(args, 0), PropertyFlag.Writable | PropertyFlag.Configurable));
                return JsValue.Undefined;
            });
            Engine.Global.FastSetProperty(captured, new GetSetPropertyDescriptor(getter, setter, enumerable: false, configurable: true));
        }
    }

    private JsValue FontFaceSet() => FontsObject();

    private void InstallStyle()
    {
        var p = StylePrototype;
        Js.Accessor(Engine, p, "cssText", self => Js.Str(Style(self).CssText), (self, value) => Style(self).CssText = Js.AsText(value));
        Js.Accessor(Engine, p, "length", self => Js.Num(Style(self).Length));
        Js.Method(Engine, p, "item", 1, (self, args) => Js.Str(Style(self).NameAt((int)TypeConverter.ToNumber(Js.Arg(args, 0)))));
        Js.Method(Engine, p, "getPropertyValue", 1, (self, args) => Js.Str(Style(self).GetValue(Js.AsText(Js.Arg(args, 0)))));
        Js.Method(Engine, p, "getPropertyPriority", 1, (self, args) => Js.Str(Style(self).GetPriority(Js.AsText(Js.Arg(args, 0)))));
        Js.Method(Engine, p, "setProperty", 2, (self, args) =>
        {
            Style(self).SetValue(Js.AsText(Js.Arg(args, 0)), Js.IsNullish(Js.Arg(args, 1)) ? string.Empty : Js.AsText(Js.Arg(args, 1)),
                Js.IsNullish(Js.Arg(args, 2)) ? string.Empty : Js.AsText(Js.Arg(args, 2)));
            return JsValue.Undefined;
        });
        Js.Method(Engine, p, "removeProperty", 1, (self, args) => Js.Str(Style(self).RemoveValue(Js.AsText(Js.Arg(args, 0)))));

        // One attribute for each property the DOM's declaration has an accessor for (its table is generated from css-properties.json): the camel-cased name, the CSS name
        // as written, and for a vendor property the capitalized one too (`webkitFoo`, `WebkitFoo`, `-webkit-foo`).
        foreach (var property in PeachBrackets.Dom.CssPropertyNames.All)
        {
            var cssName = property.CssName;
            var names = new HashSet<string>(StringComparer.Ordinal) { property.ScriptName, cssName };
            if (cssName.StartsWith('-') && char.IsLower(property.ScriptName[0]))
                names.Add(char.ToUpperInvariant(property.ScriptName[0]) + property.ScriptName[1..]);

            foreach (var name in names)
            {
                Js.Accessor(Engine, p, name, self => Js.Str(Style(self).GetValue(cssName)),
                    (self, value) => Style(self).SetValue(cssName, Js.IsNullish(value) ? string.Empty : Js.AsText(value), string.Empty));
            }
        }
    }

    private StyleObject Style(JsValue self) => self as StyleObject ?? throw TypeError("Illegal invocation");

    /// <summary>A <c>DOMTokenList</c> over an element's classes, with indexed access.</summary>
    private sealed class TokenListObject : ObjectInstance
    {
        public TokenListObject(ScriptRuntime runtime, DomNode node, string attribute = "class") : base(runtime.Engine)
        {
            Prototype = runtime.TokenListPrototype;
            Node = node;
            Attribute = attribute;
            Core = ((DomElement)node).GetTokenList(attribute);
        }

        public DomNode Node { get; }

        public string Attribute { get; }

        /// <summary>The DOM's own list, which holds the tokens.</summary>
        public PeachBrackets.Dom.DomTokenList Core { get; }

        public override JsValue Get(JsValue property, JsValue receiver)
        {
            if (property.IsString() && int.TryParse(property.AsString(), out var index))
            {
                return Core.Item(index) is { } token ? Js.Str(token) : JsValue.Undefined;
            }

            return base.Get(property, receiver);
        }
    }

    // The place an element has on the page: filled from a layout when the host has one, otherwise empty.
    private (double X, double Y, double Width, double Height) LayoutOf(DomNode node) =>
        Services.GetLayoutBox(node) is { } box ? (box.X, box.Y, box.Width, box.Height) : (0, 0, 0, 0);

    private JsValue RectObject((double X, double Y, double Width, double Height) rect) =>
        Engine.Evaluate("(function (x, y, w, h) { return new DOMRect(x, y, w, h); })").Call(JsValue.Undefined, [Js.Num(rect.X), Js.Num(rect.Y), Js.Num(rect.Width), Js.Num(rect.Height)]);
}
