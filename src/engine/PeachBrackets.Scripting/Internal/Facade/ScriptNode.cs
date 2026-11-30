using PeachBrackets.Css;
using PeachBrackets.Dom;
using DomComment = PeachBrackets.Dom.Comment;
using DomShadowRoot = PeachBrackets.Dom.ShadowRoot;
using DomText = PeachBrackets.Dom.Text;
using PeachBrackets.Html;
using PeachBrackets.Html.Parse;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.ScriptHosting;

/// <summary>What a <see cref="ScriptNode"/> stands for.</summary>
internal enum ScriptNodeKind
{
    /// <summary>The document itself: the parent of the <c>html</c> element.</summary>
    Document,

    /// <summary>An element.</summary>
    Element,

    /// <summary>A run of text.</summary>
    Text,

    /// <summary>A holder of nodes that is not in the tree: when it is inserted, its children are inserted in its place.</summary>
    Fragment,

    /// <summary>A comment.</summary>
    Comment,

    /// <summary>A processing instruction.</summary>
    ProcessingInstruction,

    /// <summary>A document type declaration.</summary>
    DocumentType,

    /// <summary>The root of a shadow tree: a holder of nodes like a fragment, attached to an element (its host) and not a child of it.</summary>
    ShadowRoot,
}

/// <summary>How a shadow root is made (<see cref="ScriptNode.AttachShadow"/>).</summary>
/// <param name="Closed">whether script outside the tree cannot reach it through the host</param>
/// <param name="DelegatesFocus">whether focusing the host's inside moves the focus to the first focusable part</param>
/// <param name="Clonable">whether cloning the host clones the tree</param>
/// <param name="Serializable">whether the tree is written out by <c>getHTML</c></param>
/// <param name="ManualSlotAssignment">whether slottables are assigned by script instead of by their <c>slot</c> attribute</param>
internal readonly record struct ScriptShadowRootOptions(bool Closed = false, bool DelegatesFocus = false, bool Clonable = false, bool Serializable = false, bool ManualSlotAssignment = false);

/// <summary>
/// One node of a document a <see cref="IScriptHost"/> is running scripts for: the document, an element or a run of text. It is the view of the tree a
/// script changes, with the operations the DOM gives a script (navigation, attributes, structure, text and markup, selectors).
/// </summary>
/// <remarks>
/// A node belongs to the <see cref="ScriptDocument"/> that made it, and there is one object for each node: two references to the same node are the same object.
/// The node is a <see cref="PeachBrackets.Dom.Node"/> of the document's DOM; this is the host's handle on it.
/// </remarks>
internal sealed class ScriptNode
{
    internal ScriptNode(ScriptDocument document, Node node)
    {
        OwnerDocument = document;
        DomNode = node;
    }

    /// <summary>The node of the document's DOM this is the handle on.</summary>
    internal Node DomNode { get; }

    private Element? Self => DomNode as Element;

    /// <summary>The document the node belongs to.</summary>
    public ScriptDocument OwnerDocument { get; internal set; }

    /// <summary>What the node is.</summary>
    public ScriptNodeKind Kind => DomNode switch
    {
        Element => ScriptNodeKind.Element,
        Document => ScriptNodeKind.Document,
        DomShadowRoot => ScriptNodeKind.ShadowRoot,
        DocumentFragment => ScriptNodeKind.Fragment,
        DomComment => ScriptNodeKind.Comment,
        ProcessingInstruction => ScriptNodeKind.ProcessingInstruction,
        DocumentType => ScriptNodeKind.DocumentType,
        _ => ScriptNodeKind.Text,
    };

    /// <summary>The element's name as the document spells it (<c>div</c>, <c>td</c>, <c>linearGradient</c>), or null for a node that is not an element.</summary>
    public string? TagName => Self?.LocalName;

    /// <summary>The namespace of an element the parser made inside <c>math</c> or <c>svg</c> (foreign content): the MathML or SVG one. Null for an element in the HTML namespace.</summary>
    public string? ForeignNamespace => Self is { IsHtmlElement: false } foreign ? foreign.NamespaceURI : null;

    /// <summary>The text of a text node, or null for any other node. Setting it changes the node's text.</summary>
    public string? Data
    {
        get => (DomNode as CharacterData)?.Data;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (DomNode is not CharacterData data)
                throw new InvalidOperationException("Only a text, comment or processing instruction node has data.");

            data.Data = value;
        }
    }

    /// <summary>The name of a document type, or the target of a processing instruction; null for any other node.</summary>
    public string? Name => DomNode switch { DocumentType type => type.Name, ProcessingInstruction instruction => instruction.Target, _ => null };

    /// <summary>The public identifier of a document type, or null.</summary>
    public string? PublicId => (DomNode as DocumentType)?.PublicId;

    /// <summary>The system identifier of a document type, or null.</summary>
    public string? SystemId => (DomNode as DocumentType)?.SystemId;

    /// <summary>Whether the node is a CDATA section: a text node an XML document marks as such.</summary>
    public bool IsCDataSection => DomNode is CDataSection;

    /// <summary>The node as an event target: where listeners are added and events dispatched.</summary>
    public EventTarget Events => DomNode;

    /// <summary>The node of the DOM this one stands for.</summary>
    public Node AsDomNode => DomNode;

    /// <summary>Whether the node cannot have children: text, a comment, a processing instruction or a document type.</summary>
    public bool IsLeaf => Kind is ScriptNodeKind.Text or ScriptNodeKind.Comment or ScriptNodeKind.ProcessingInstruction or ScriptNodeKind.DocumentType;

    /// <summary>The parent node, or null for the document and for a node that is not in the tree.</summary>
    public ScriptNode? Parent => DomNode.ParentNode is { } parent ? OwnerDocument.Wrap(parent) : null;

    /// <summary>The node's children, in order. Text a node holds directly is a child like any other.</summary>
    public IReadOnlyList<ScriptNode> Children => [.. DomNode.ChildNodes.Select(OwnerDocument.Wrap)];

    /// <summary>The element children of the node, in order.</summary>
    public IReadOnlyList<ScriptNode> ChildElements => [.. DomNode.ChildNodes.OfType<Element>().Select(OwnerDocument.Wrap)];

    /// <summary>The first child, or null.</summary>
    public ScriptNode? FirstChild => DomNode.FirstChild is { } first ? OwnerDocument.Wrap(first) : null;

    /// <summary>The last child, or null.</summary>
    public ScriptNode? LastChild => DomNode.LastChild is { } last ? OwnerDocument.Wrap(last) : null;

    /// <summary>The sibling before this node, or null.</summary>
    public ScriptNode? PreviousSibling => DomNode.PreviousSibling is { } previous ? OwnerDocument.Wrap(previous) : null;

    /// <summary>The sibling after this node, or null.</summary>
    public ScriptNode? NextSibling => DomNode.NextSibling is { } next ? OwnerDocument.Wrap(next) : null;

    /// <summary>Whether the node is in the document's tree, or in a shadow tree whose host is (the DOM Standard's "connected": its shadow-including root is the document).</summary>
    public bool IsConnected => ReferenceEquals(DomNode.GetRootNode(composed: true), OwnerDocument.Dom);

    /// <summary>The shadow tree attached to an element, whatever its mode, or null.</summary>
    public ScriptNode? ShadowRoot => Self?.AttachedShadowRoot is { } shadow ? OwnerDocument.Wrap(shadow) : null;

    /// <summary>How a shadow root was made, or null for a node that is not one.</summary>
    public ScriptShadowRootOptions? ShadowRootOptions => DomNode is DomShadowRoot shadow
        ? new ScriptShadowRootOptions(shadow.Mode == Dom.ShadowRootMode.Closed, shadow.DelegatesFocus, shadow.Clonable, shadow.Serializable, shadow.SlotAssignment == SlotAssignmentMode.Manual)
        : null;

    /// <summary>The element a shadow root is attached to, or null for a node that is not a shadow root.</summary>
    public ScriptNode? Host => DomNode is DomShadowRoot shadow ? OwnerDocument.Wrap(shadow.Host) : null;

    /// <summary>The root of the tree the node is in, which is the document, a shadow root or the topmost node of a tree that is not in the document; with <paramref name="composed"/> a shadow root gives its host's root.</summary>
    /// <param name="composed">whether to continue from a shadow root to its host</param>
    /// <returns>the root</returns>
    public ScriptNode GetRootNode(bool composed) => OwnerDocument.Wrap(DomNode.GetRootNode(composed));

    /// <summary>Attaches a shadow tree to this element and gives its root (DOM Standard "attach a shadow root").</summary>
    /// <param name="options">how the shadow root is made</param>
    /// <returns>the shadow root</returns>
    /// <exception cref="NotSupportedException">the element cannot have a shadow root</exception>
    /// <exception cref="InvalidOperationException">the element has one</exception>
    public ScriptNode AttachShadow(ScriptShadowRootOptions options)
    {
        if (Self is not { } host)
            throw new NotSupportedException("This element cannot have a shadow root.");

        try
        {
            return OwnerDocument.Wrap(host.AttachShadow(new ShadowRootInit(options.Closed ? Dom.ShadowRootMode.Closed : Dom.ShadowRootMode.Open)
            {
                DelegatesFocus = options.DelegatesFocus,
                Clonable = options.Clonable,
                Serializable = options.Serializable,
                SlotAssignment = options.ManualSlotAssignment ? SlotAssignmentMode.Manual : SlotAssignmentMode.Named,
            }));
        }
        catch (DomException error) when (error.Name == DomException.NotSupportedError)
        {
            throw new NotSupportedException(error.Message, error);
        }
    }

    /// <summary>The slot an element or text node a host has as a child is assigned to, or null (DOM Standard "assigned slot").</summary>
    public ScriptNode? AssignedSlot => DomNode.FindSlot() is { } slot ? OwnerDocument.Wrap(slot) : null;

    /// <summary>Assigns nodes to this slot (<c>slot.assign()</c>) when its shadow root has manual slot assignment; a node that is not a child of the host is ignored, and one given before goes to this slot.</summary>
    /// <param name="nodes">the nodes</param>
    public void AssignSlottables(IReadOnlyList<ScriptNode> nodes)
    {
        if (Self is { } slot)
            slot.Assign([.. nodes.Select(node => node.DomNode)]);
    }


    /// <summary>The nodes assigned to a slot (the nodes of its host that name it), in tree order; empty for a node that is not a slot of a shadow tree.</summary>
    public IReadOnlyList<ScriptNode> AssignedNodes => Self is { } slot ? [.. slot.AssignedNodes().Select(OwnerDocument.Wrap)] : [];

    private void RequireElement()
    {
        if (Kind != ScriptNodeKind.Element)
            throw new InvalidOperationException("Only an element has attributes.");
    }

    /// <summary>The names of the element's attributes, in the order they were set.</summary>
    public IReadOnlyList<string> AttributeNames => Self is { } element ? [.. element.Attributes.Select(a => a.Name)] : [];

    /// <summary>Whether the element is a popover that is showing, which <c>:popover-open</c> matches. A script host keeps it up to date.</summary>
    public bool IsPopoverOpen
    {
        get => Self?.PopoverOpen ?? false;
        set
        {
            if (Self is { } element)
                element.PopoverOpen = value;
        }
    }

    /// <summary>The attribute node with a qualified name, exactly as it is on the element, or null.</summary>
    /// <param name="qualifiedName">the attribute's name</param>
    /// <returns>the attribute</returns>
    public PeachBrackets.Dom.Attr? AttributeNode(string qualifiedName) => Self?.Attributes.FirstOrDefault(a => a.Name == qualifiedName);

    /// <summary>Puts an attribute node on the element (the standard's <c>setAttributeNode</c>).</summary>
    /// <param name="attribute">the attribute</param>
    /// <returns>the attribute it replaced, or null</returns>
    public PeachBrackets.Dom.Attr? SetAttributeNode(PeachBrackets.Dom.Attr attribute)
    {
        RequireElement();
        return Self!.SetAttributeNode(attribute);
    }

    /// <summary>Takes an attribute node off the element (the standard's <c>removeAttributeNode</c>).</summary>
    /// <param name="attribute">the attribute</param>
    /// <returns>the attribute</returns>
    public PeachBrackets.Dom.Attr RemoveAttributeNode(PeachBrackets.Dom.Attr attribute)
    {
        RequireElement();
        return Self!.RemoveAttributeNode(attribute);
    }

    /// <summary>The tokens of an attribute (<c>classList</c> and the other token lists of the standard): one live list for as long as the element lives.</summary>
    /// <param name="attribute">the attribute's name</param>
    /// <returns>the list</returns>
    public PeachBrackets.Dom.DomTokenList TokenList(string attribute)
    {
        RequireElement();
        return Self!.GetTokenList(attribute);
    }

    /// <summary>The element's inline style (the standard's <c>style</c>): live, reading and writing the <c>style</c> attribute.</summary>
    public PeachBrackets.Dom.CssStyleDeclaration Style
    {
        get
        {
            RequireElement();
            return Self!.Style;
        }
    }

    /// <summary>The element's computed style (the standard's <c>getComputedStyle</c>): read only.</summary>
    public PeachBrackets.Dom.CssStyleDeclaration ComputedStyle()
    {
        RequireElement();
        return Self!.OwnerDocument!.GetComputedStyle(Self!);
    }

    /// <summary>The style sheet of a <c>style</c> element (the standard's <c>sheet</c>), or null.</summary>
    public PeachBrackets.Dom.CssStyleSheet? Sheet => Self?.Sheet;

    /// <summary>The style sheets of a document or shadow root's own <c>style</c> elements (the standard's <c>styleSheets</c>).</summary>
    public IReadOnlyList<PeachBrackets.Dom.CssStyleSheet> Sheets => DomNode switch
    {
        PeachBrackets.Dom.Document document => document.StyleSheets.ToList(),
        PeachBrackets.Dom.ShadowRoot shadow => shadow.StyleSheets.ToList(),
        _ => [],
    };

    /// <summary>The constructed style sheets adopted onto a document or shadow root (the standard's <c>adoptedStyleSheets</c>).</summary>
    public IReadOnlyList<PeachBrackets.Dom.CssStyleSheet> AdoptedSheets
    {
        get => DomNode switch
        {
            PeachBrackets.Dom.Document document => document.AdoptedStyleSheets,
            PeachBrackets.Dom.ShadowRoot shadow => shadow.AdoptedStyleSheets,
            _ => [],
        };
        set
        {
            if (DomNode is PeachBrackets.Dom.Document document)
                document.AdoptedStyleSheets = value;
            else if (DomNode is PeachBrackets.Dom.ShadowRoot shadow)
                shadow.AdoptedStyleSheets = value;
        }
    }

    /// <summary>The namespace of an element, or null.</summary>
    public string? NamespaceUri => Self?.NamespaceURI;

    /// <summary>The prefix of an element's name, or null.</summary>
    public string? Prefix => Self?.Prefix;

    /// <summary>The standard's <c>tagName</c> of an element: the qualified name, in upper case for an HTML element in an HTML document.</summary>
    public string? QualifiedTagName => Self?.TagName;

    /// <summary>The namespace, prefix and local name of the attribute with a qualified name.</summary>
    /// <param name="qualifiedName">the attribute's name, exactly as it is on the element</param>
    /// <param name="namespaceUri">its namespace, or null</param>
    /// <param name="prefix">its prefix, or null</param>
    /// <param name="localName">its name without the prefix</param>
    /// <returns>whether the element has such an attribute</returns>
    public bool TryGetAttributeName(string qualifiedName, out string? namespaceUri, out string? prefix, out string localName)
    {
        var attribute = Self?.Attributes.FirstOrDefault(a => a.Name == qualifiedName);
        namespaceUri = attribute?.NamespaceURI;
        prefix = attribute?.Prefix;
        localName = attribute?.LocalName ?? qualifiedName;
        return attribute is not null;
    }

    /// <summary>Sets an attribute with a namespace (the standard's <c>setAttributeNS</c>).</summary>
    /// <param name="namespaceUri">its namespace, or null</param>
    /// <param name="qualifiedName">its name, with the prefix</param>
    /// <param name="value">the value</param>
    public void SetAttributeNs(string? namespaceUri, string qualifiedName, string value)
    {
        RequireElement();
        Self!.SetAttributeNS(namespaceUri, qualifiedName, value);
    }

    /// <summary>The value of an attribute, or null when the element has none by that name. The name is matched without regard to case.</summary>
    /// <param name="name">the attribute name</param>
    /// <returns>the value, or null</returns>
    public string? GetAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return FindAttributeIgnoreCase(name)?.Value;
    }

    /// <summary>Whether the element has an attribute by that name.</summary>
    /// <param name="name">the attribute name</param>
    /// <returns>whether it has</returns>
    public bool HasAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return FindAttributeIgnoreCase(name) is not null;
    }

    /// <summary>Sets an attribute of the element.</summary>
    /// <param name="name">the attribute name</param>
    /// <param name="value">the value</param>
    /// <exception cref="InvalidOperationException">the node is not an element</exception>
    public void SetAttribute(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);
        RequireElement();
        if (FindAttributeIgnoreCase(name) is { } existing)
            existing.Value = value;
        else
            Self!.SetAttributeNS(null, name, value);
    }

    /// <summary>Removes an attribute of the element, if it has it.</summary>
    /// <param name="name">the attribute name</param>
    /// <returns>whether the element had it</returns>
    public bool RemoveAttribute(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (FindAttributeIgnoreCase(name) is not { } attribute)
            return false;

        Self!.RemoveAttributeNode(attribute);
        return true;
    }

    // The script host reads and writes attributes by name without regard to case, whatever the element's namespace (a name keeps the case it was first given).
    private PeachBrackets.Dom.Attr? FindAttributeIgnoreCase(string name) =>
        Self?.Attributes.FirstOrDefault(attribute => string.Equals(attribute.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The element's <c>id</c> attribute, or the empty string.</summary>
    public string Id => GetAttribute("id") ?? string.Empty;

    /// <summary>The element's classes, in order.</summary>
    public IReadOnlyList<string> ClassNames =>
        GetAttribute("class")?.Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>Appends <paramref name="child"/> to this node's children, moving it from where it is.</summary>
    /// <param name="child">the node to add</param>
    /// <returns>the node added</returns>
    /// <exception cref="InvalidOperationException">the child is this node or one of its ancestors, or this node cannot have children</exception>
    public ScriptNode AppendChild(ScriptNode child) => InsertBefore(child, null);

    /// <summary>Inserts <paramref name="child"/> before <paramref name="reference"/>, moving it from where it is.</summary>
    /// <param name="child">the node to insert</param>
    /// <param name="reference">the child to insert before, or null to append</param>
    /// <returns>the node inserted</returns>
    /// <exception cref="InvalidOperationException">the child is this node or one of its ancestors, the reference is not a child of this node, or this node cannot have children</exception>
    public ScriptNode InsertBefore(ScriptNode child, ScriptNode? reference)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (IsLeaf)
            throw new InvalidOperationException("A node of this kind has no children.");
        if (child.Kind == ScriptNodeKind.Document)
            throw new InvalidOperationException("The document cannot be a child.");
        if (child.Kind == ScriptNodeKind.ShadowRoot)
            throw new InvalidOperationException("A shadow root cannot be a child.");
        if (child.Kind == ScriptNodeKind.Fragment && DomNode.GetRootNode() == child.DomNode)
            throw new InvalidOperationException("A node cannot be put inside itself.");
        if (reference is not null && !ReferenceEquals(reference.DomNode.ParentNode, DomNode))
            throw new InvalidOperationException("The reference node is not a child of this node.");

        // A host-including ancestor: a node cannot go inside a shadow tree of itself either.
        for (Node? ancestor = DomNode; ancestor is not null; ancestor = ancestor.ParentNode ?? (ancestor as DomShadowRoot)?.Host)
        {
            if (ReferenceEquals(ancestor, child.DomNode))
                throw new InvalidOperationException("A node cannot be put inside itself.");
        }

        if (ReferenceEquals(reference?.DomNode, child.DomNode))
            return child;

        if (!ReferenceEquals(child.OwnerDocument, OwnerDocument))
            OwnerDocument.Adopt(child);

        DomNode.InsertBefore(child.DomNode, reference?.DomNode);
        return child;
    }

    /// <summary>Takes a child out of this node.</summary>
    /// <param name="child">the child</param>
    /// <returns>the child removed</returns>
    /// <exception cref="InvalidOperationException">the node is not a child of this node</exception>
    public ScriptNode RemoveChild(ScriptNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (!ReferenceEquals(child.DomNode.ParentNode, DomNode))
            throw new InvalidOperationException("The node is not a child of this node.");

        DomNode.RemoveChild(child.DomNode);
        return child;
    }

    /// <summary>Puts <paramref name="child"/> where <paramref name="existing"/> is, and takes <paramref name="existing"/> out.</summary>
    /// <param name="child">the new node</param>
    /// <param name="existing">the child to replace</param>
    /// <returns>the child replaced</returns>
    /// <exception cref="InvalidOperationException">the node is not a child of this node</exception>
    public ScriptNode ReplaceChild(ScriptNode child, ScriptNode existing)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(existing);
        if (ReferenceEquals(child, existing))
            return existing;

        if (!ReferenceEquals(existing.DomNode.ParentNode, DomNode))
            throw new InvalidOperationException("The node is not a child of this node.");

        // The same checks an insertion makes, before anything changes.
        if (child.Kind is ScriptNodeKind.Document or ScriptNodeKind.ShadowRoot)
            throw new InvalidOperationException("This node cannot be a child.");
        for (Node? ancestor = DomNode; ancestor is not null; ancestor = ancestor.ParentNode ?? (ancestor as DomShadowRoot)?.Host)
        {
            if (ReferenceEquals(ancestor, child.DomNode))
                throw new InvalidOperationException("A node cannot be put inside itself.");
        }

        if (!ReferenceEquals(child.OwnerDocument, OwnerDocument))
            OwnerDocument.Adopt(child);

        // One change: the new node(s) in, the old one out.
        DomNode.ReplaceChild(child.DomNode, existing.DomNode);
        return existing;
    }

    /// <summary>Takes the node out of its parent, if it has one.</summary>
    public void Remove() => Parent?.RemoveChild(this);

    /// <summary>Makes a copy of the node that is not in the tree.</summary>
    /// <param name="deep">whether to copy the node's descendants too</param>
    /// <returns>the copy</returns>
    /// <exception cref="NotSupportedException">the node is a shadow root</exception>
    public ScriptNode CloneNode(bool deep)
    {
        if (Kind == ScriptNodeKind.ShadowRoot)
            throw new NotSupportedException("A shadow root cannot be cloned.");
        // A copy of a document is a holder of copies of what it holds (what the host has always given a script for it).
        if (DomNode is Document document)
        {
            var holder = document.CreateDocumentFragment();
            if (deep)
            {
                foreach (var child in document.ChildNodes)
                    holder.AppendChild(child.CloneNode(deep: true));
            }

            return OwnerDocument.Wrap(holder);
        }

        var copy = DomNode.CloneNode(deep);
        return OwnerDocument.Wrap(copy);
    }

    /// <summary>Whether the other node is equal to this one: the same kind, name, data, attributes and children (DOM Standard, <c>isEqualNode</c>).</summary>
    /// <param name="other">the node to compare with</param>
    /// <returns>whether they are equal</returns>
    public bool IsEqualNode(ScriptNode? other) => DomNode.IsEqualNode(other?.DomNode);

    /// <summary>The contents of a <c>template</c> element as a fragment (the element has no children of its own); null for any other node.</summary>
    public ScriptNode? TemplateContent => Self?.Content is { } content ? OwnerDocument.Wrap(content) : null;

    /// <summary>The text of the node and everything inside it. Setting it replaces the node's children with one text node (an element) or changes the text (a text node).</summary>
    public string TextContent
    {
        get => IsLeaf ? Data ?? string.Empty : DomNode.TextContent ?? string.Empty;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (IsLeaf)
            {
                if (Kind != ScriptNodeKind.DocumentType)
                    Data = value;

                return;
            }

            DomNode.TextContent = value;
        }
    }

    /// <summary>The HTML of the node's children. Setting it parses the markup and replaces the children with what it makes.</summary>
    public string InnerHtml
    {
        get => InnerMarkup(default);
        set => SetInnerHtml(value, declarativeShadowRoots: false);
    }

    /// <summary>
    /// Replaces the children with what the markup makes, as <see cref="InnerHtml"/> does, except that a <c>template</c> with a <c>shadowrootmode</c> attribute makes
    /// a shadow root of its parent (what <c>setHTMLUnsafe</c> does; <see cref="InnerHtml"/> leaves such a template a template).
    /// </summary>
    /// <param name="markup">the markup</param>
    public void SetHtmlUnsafe(string markup) => SetInnerHtml(markup, declarativeShadowRoots: true);

    private void SetInnerHtml(string value, bool declarativeShadowRoots)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (IsLeaf)
            throw new InvalidOperationException("A node of this kind has no markup.");

        switch (DomNode)
        {
            case Element element when declarativeShadowRoots:
                element.SetHtmlUnsafe(value);
                break;
            case Element element:
                element.InnerHtml = value;
                break;
            case DomShadowRoot shadow when declarativeShadowRoots:
                shadow.SetHtmlUnsafe(value);
                break;
            case DomShadowRoot shadow:
                shadow.InnerHtml = value;
                break;
            default:
                throw new InvalidOperationException("A node of this kind has no markup.");
        }
    }

    /// <summary>Whether this node is a <c>math</c> element or inside one: markup parsed for it is MathML, where an element may close itself (<c>&lt;mspace/&gt;</c>).</summary>
    internal bool InMathMl
    {
        get
        {
            for (var node = DomNode; node is not null; node = node.ParentNode)
            {
                if (node is Element element && element.LocalName.Equals("math", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }

    /// <summary>Parses markup that goes into this node (as <see cref="InnerHtml"/> does) and holds the nodes in a holder that is not in the tree.</summary>
    /// <param name="markup">the markup</param>
    /// <param name="declarativeShadowRoots">whether a <c>template</c> with a <c>shadowrootmode</c> attribute makes a shadow root of its parent</param>
    /// <returns>the holder</returns>
    internal Node ParseFragmentInContext(string markup, bool declarativeShadowRoots = false) => OwnerDocument.Dom.ParseFragment(markup, DomNode, declarativeShadowRoots);

    private string InnerMarkup(GetHtmlOptions options) => DomNode switch
    {
        Element element => element.GetHtml(options),
        DomShadowRoot shadow => shadow.GetHtml(options),
        _ => string.Empty,
    };

    /// <summary>Whether a <c>script</c> element has run or was made by the fragment parser, so that it does not run (again).</summary>
    public bool ScriptAlreadyStarted
    {
        get => Self?.ScriptAlreadyStarted ?? false;
        set
        {
            if (Self is { } element)
                element.ScriptAlreadyStarted = value;
        }
    }

    /// <summary>The HTML of the node itself and its children.</summary>
    public string OuterHtml => DomNode is Element element ? element.OuterHtml : DomNode.TextContent ?? string.Empty;

    /// <summary>
    /// The HTML of the node's children, with the shadow trees of its descendants written as declarative shadow roots (<c>&lt;template shadowrootmode&gt;</c>):
    /// those that are serializable when <paramref name="serializableShadowRoots"/> is set, and those <paramref name="shadowRoots"/> lists whatever they are.
    /// </summary>
    /// <param name="serializableShadowRoots">whether the shadow trees that say they are serializable are written</param>
    /// <param name="shadowRoots">shadow roots to write whether or not they are serializable</param>
    /// <returns>the markup</returns>
    public string GetHtml(bool serializableShadowRoots, IReadOnlyList<ScriptNode>? shadowRoots = null) =>
        InnerMarkup(new GetHtmlOptions
        {
            SerializableShadowRoots = serializableShadowRoots,
            ShadowRoots = shadowRoots is { Count: > 0 } ? [.. shadowRoots.Select(root => root.DomNode).OfType<DomShadowRoot>()] : null,
        });

    /// <summary>The first element at or below this node that the CSS selector matches, or null.</summary>
    /// <param name="selector">a selector list</param>
    /// <returns>the element, or null</returns>
    /// <exception cref="ArgumentException">the selector is not valid</exception>
    public ScriptNode? QuerySelector(string selector) => Query(selector, scope => First(scope, selector) is { } found ? OwnerDocument.Wrap(found) : null);

    /// <summary>The elements below this node that the CSS selector matches, in document order.</summary>
    /// <param name="selector">a selector list</param>
    /// <returns>the elements</returns>
    /// <exception cref="ArgumentException">the selector is not valid</exception>
    public IReadOnlyList<ScriptNode> QuerySelectorAll(string selector) => Query(selector, scope => (IReadOnlyList<ScriptNode>)[.. All(scope, selector).Select(OwnerDocument.Wrap)])!;

    /// <summary>Whether the element matches the CSS selector.</summary>
    /// <param name="selector">a selector list</param>
    /// <returns>whether it matches</returns>
    /// <exception cref="ArgumentException">the selector is not valid</exception>
    public bool Matches(string selector) => Self is { } element && Query(selector, _ => element.Matches(selector));

    /// <summary>The closest element at or above this one that the CSS selector matches, or null.</summary>
    /// <param name="selector">a selector list</param>
    /// <returns>the element, or null</returns>
    /// <exception cref="ArgumentException">the selector is not valid</exception>
    public ScriptNode? Closest(string selector) =>
        Self is { } element && Query(selector, _ => element.Closest(selector)) is { } closest ? OwnerDocument.Wrap(closest) : null;

    private static Element? First(Node scope, string selector) => scope switch
    {
        Element element => element.QuerySelector(selector),
        Document document => document.QuerySelector(selector),
        DocumentFragment fragment => fragment.QuerySelector(selector),
        _ => null,
    };

    private static IReadOnlyList<Element> All(Node scope, string selector) => scope switch
    {
        Element element => element.QuerySelectorAll(selector),
        Document document => document.QuerySelectorAll(selector),
        DocumentFragment fragment => fragment.QuerySelectorAll(selector),
        _ => [],
    };

    // The DOM reports a selector that does not parse as the standard's SyntaxError; the facade reports it as an ArgumentException, as it always has.
    private T Query<T>(string selector, Func<Node, T> query)
    {
        ArgumentNullException.ThrowIfNull(selector);
        try
        {
            return query(DomNode);
        }
        catch (DomException error) when (error.Name == DomException.SyntaxError)
        {
            throw new ArgumentException($"'{selector}' is not a valid selector.", nameof(selector), error);
        }
    }

    /// <inheritdoc />
    public override string ToString() => Kind switch
    {
        ScriptNodeKind.Element => $"<{TagName}>",
        ScriptNodeKind.Text => "#text",
        ScriptNodeKind.Comment => "#comment",
        ScriptNodeKind.ProcessingInstruction => "#processing-instruction",
        ScriptNodeKind.DocumentType => "#doctype",
        ScriptNodeKind.Fragment => "#fragment",
        _ => "#document",
    };
}
