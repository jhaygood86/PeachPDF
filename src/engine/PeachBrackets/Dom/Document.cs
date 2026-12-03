using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>A document type declaration (<c>&lt;!DOCTYPE html&gt;</c>), the standard's <see href="https://developer.mozilla.org/docs/Web/API/DocumentType">DocumentType</see>.</summary>
public sealed partial class DocumentType : Node
{
    internal DocumentType(Document? ownerDocument, string name, string publicId, string systemId) : base(ownerDocument)
    {
        Name = name;
        PublicId = publicId;
        SystemId = systemId;
    }

    /// <summary>The name after <c>&lt;!DOCTYPE</c> (<c>html</c>).</summary>
    public string Name { get; }

    /// <summary>The public identifier, or "".</summary>
    public string PublicId { get; }

    /// <summary>The system identifier, or "".</summary>
    public string SystemId { get; }

    /// <inheritdoc/>
    public override NodeType NodeType => NodeType.DocumentType;

    /// <inheritdoc/>
    public override string NodeName => Name;

    /// <inheritdoc/>
    public override string? TextContent
    {
        get => null;
        set { }
    }

    internal override Node CloneSelf() => new DocumentType(OwnerDocument, Name, PublicId, SystemId);
}

/// <summary>A minimal tree of nodes that is not part of a document, the standard's <see href="https://developer.mozilla.org/docs/Web/API/DocumentFragment">DocumentFragment</see>.</summary>
public partial class DocumentFragment : Node
{
    /// <summary>Makes an empty fragment that belongs to no document yet.</summary>
    public DocumentFragment() : base(null) { }

    internal DocumentFragment(Document? ownerDocument) : base(ownerDocument) { }

    /// <inheritdoc/>
    public override NodeType NodeType => NodeType.DocumentFragment;

    /// <inheritdoc/>
    public override string NodeName => "#document-fragment";

    internal override bool AllowsChildren => true;

    /// <summary>The first descendant element with the given <c>id</c>, or null.</summary>
    /// <param name="elementId">the id to look for</param>
    /// <returns>the element, or null</returns>
    public Element? GetElementById(string elementId) => FindById(this, elementId);

    internal static Element? FindById(Node root, string id)
    {
        if (id.Length == 0)
        {
            return null;
        }

        foreach (var child in root.ChildNodes)
        {
            if (child is Element element)
            {
                if (element.GetAttribute("id") == id)
                {
                    return element;
                }

                if (FindById(element, id) is { } inner)
                {
                    return inner;
                }
            }
        }

        return null;
    }

    internal override Node CloneSelf() => new DocumentFragment(OwnerDocument);
}

/// <summary>
/// The root of a shadow tree, the standard's <see href="https://developer.mozilla.org/docs/Web/API/ShadowRoot">ShadowRoot</see>: a fragment
/// attached to an element (its <see cref="Host"/>) whose content that element shows in place of its own children.
/// </summary>
public sealed partial class ShadowRoot : DocumentFragment
{
    /// <summary>The shadow tree the layout made for this root, which its style sheet rules are scoped to; null when no layout has been made of it.</summary>
    internal PeachBrackets.Html.Dom.ShadowRootInfo? LayoutScope { get; set; }

    internal ShadowRoot(Document? ownerDocument, Element host, ShadowRootInit init) : base(ownerDocument)
    {
        Host = host;
        Mode = init.Mode;
        DelegatesFocus = init.DelegatesFocus;
        Clonable = init.Clonable;
        Serializable = init.Serializable;
        SlotAssignment = init.SlotAssignment;
    }

    /// <summary>The element the tree is attached to.</summary>
    public Element Host { get; }

    /// <summary>Whether the host's <see cref="Element.ShadowRoot"/> returns this tree.</summary>
    public ShadowRootMode Mode { get; }

    /// <summary>Whether focusing the inside of the host moves the focus to the first focusable part instead of the host.</summary>
    public bool DelegatesFocus { get; internal set; }

    /// <summary>Whether cloning the host clones this tree as well.</summary>
    public bool Clonable { get; internal set; }

    /// <summary>Whether the serialization that includes shadow roots writes this tree.</summary>
    public bool Serializable { get; internal set; }

    /// <summary>How the children of the host are assigned to slots.</summary>
    public SlotAssignmentMode SlotAssignment { get; internal set; }

    /// <summary>
    /// For a root of manual slot assignment, the nodes given to each slot (<c>slot.assign()</c>): kept as the host's children each came to be given.
    /// </summary>
    internal Dictionary<Element, List<Node>> ManualAssignments { get; } = [];

    /// <summary>Whether any node has been assigned to a slot by hand in this process: until one has, a box tree has no use for a map of the box of each node.</summary>
    internal static volatile bool AnyManualAssignment;

    /// <summary>Whether the tree was made by a declarative shadow root that no script has taken over yet.</summary>
    internal bool Declarative { get; set; }

    internal override Node CloneSelf() => throw new DomException(DomException.NotSupportedError, "A shadow root cannot be cloned.");
}

/// <summary>
/// A document, the standard's <see href="https://developer.mozilla.org/docs/Web/API/Document">Document</see>: the root of a tree, and the factory
/// of the nodes in it. Every change made to a tree under it is reported by <see cref="Mutated"/>.
/// </summary>
public sealed partial class Document : Node
{
    /// <summary>Makes an empty document.</summary>
    /// <param name="isHtml">true for an HTML document (element names are lower case and matched without regard to case), false for an XML one</param>
    public Document(bool isHtml = true) : base(null)
    {
        IsHtml = isHtml;
        ContentType = isHtml ? "text/html" : "application/xml";
    }

    /// <summary>Whether this is an HTML document.</summary>
    public bool IsHtml { get; }

    /// <summary>The MIME type of the document: <c>text/html</c> unless it was made otherwise.</summary>
    public string ContentType { get; set; }

    /// <summary>The rendering mode: set by the parser from the document type declaration.</summary>
    public DocumentMode Mode { get; set; } = DocumentMode.NoQuirks;

    /// <summary>The standard's <c>compatMode</c>: <c>BackCompat</c> in quirks mode, else <c>CSS1Compat</c>.</summary>
    public string CompatMode => Mode == DocumentMode.Quirks ? "BackCompat" : "CSS1Compat";

    /// <summary>How many changes have been made to the trees of this document. A host compares it to find out whether anything changed.</summary>
    public int Version { get; private set; }

    /// <summary>Raised for every change to a tree of this document: attributes, text and child lists (the standard's mutation records), as it happens.</summary>
    public event Action<MutationRecord>? Mutated;

    /// <inheritdoc/>
    public override NodeType NodeType => NodeType.Document;

    /// <inheritdoc/>
    public override string NodeName => "#document";

    /// <inheritdoc/>
    public override string? TextContent
    {
        get => null;
        set { }
    }

    internal override bool AllowsChildren => true;

    /// <summary>The element that is the document's one element child (<c>html</c> in an HTML document), or null.</summary>
    public Element? DocumentElement => ChildNodes.OfType<Element>().FirstOrDefault();

    /// <summary>The document type declaration, or null.</summary>
    public DocumentType? Doctype => ChildNodes.OfType<DocumentType>().FirstOrDefault();

    /// <summary>The <c>head</c> element of an HTML document, or null.</summary>
    public Element? Head => DocumentElement is { IsHtmlElement: true, LocalName: "html" } html ? html.ChildNodes.OfType<Element>().FirstOrDefault(e => e.IsHtmlElement && e.LocalName == "head") : null;

    /// <summary>The <c>body</c> (or <c>frameset</c>) element of an HTML document, or null.</summary>
    public Element? Body => DocumentElement is { IsHtmlElement: true, LocalName: "html" } html ? html.ChildNodes.OfType<Element>().FirstOrDefault(e => e.IsHtmlElement && e.LocalName is "body" or "frameset") : null;

    /// <summary>Makes an element. In an HTML document the name is made lower case and the element is in the HTML namespace.</summary>
    /// <param name="localName">the element's name</param>
    /// <returns>the new element, which has no parent</returns>
    /// <exception cref="DomException">the name is not a valid XML name</exception>
    public Element CreateElement(string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        if (!DomNames.IsElementLocalName(localName))
        {
            throw new DomException(DomException.InvalidCharacterError, "The tag name provided is not a valid name.");
        }

        return NewElement(IsHtml || ContentType == "application/xhtml+xml" ? Namespaces.Html : null, null, IsHtml ? Ascii.ToLower(localName) : localName);
    }

    /// <summary>Makes an element in a namespace.</summary>
    /// <param name="namespaceUri">the namespace, or null</param>
    /// <param name="qualifiedName">the name, with its prefix if it has one</param>
    /// <returns>the new element, which has no parent</returns>
    /// <exception cref="DomException">the name is not valid, or the prefix does not agree with the namespace</exception>
    public Element CreateElementNS(string? namespaceUri, string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        var (prefix, local) = ValidateAndExtract(namespaceUri, qualifiedName);
        return NewElement(string.IsNullOrEmpty(namespaceUri) ? null : namespaceUri, prefix, local);
    }

    /// <summary>Makes an attribute that is on no element (the standard's <c>createAttribute</c>); its name is made lower case in an HTML document.</summary>
    /// <param name="localName">the name</param>
    /// <returns>the attribute, whose value is empty</returns>
    /// <exception cref="DomException">the name is not a valid XML name</exception>
    public Attr CreateAttribute(string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        if (!DomNames.IsName(localName))
        {
            throw new DomException(DomException.InvalidCharacterError, $"'{localName}' is not a valid attribute name.");
        }

        return new Attr(this, null, null, IsHtml ? Ascii.ToLower(localName) : localName, string.Empty);
    }

    /// <summary>Makes an attribute in a namespace that is on no element (the standard's <c>createAttributeNS</c>).</summary>
    /// <param name="namespaceUri">the namespace, or null</param>
    /// <param name="qualifiedName">the name, with its prefix if it has one</param>
    /// <returns>the attribute, whose value is empty</returns>
    /// <exception cref="DomException">the name is not valid, or the prefix does not agree with the namespace</exception>
    public Attr CreateAttributeNS(string? namespaceUri, string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        var (prefix, local) = ValidateAndExtract(namespaceUri, qualifiedName);
        return new Attr(this, string.IsNullOrEmpty(namespaceUri) ? null : namespaceUri, prefix, local, string.Empty);
    }

    /// <summary>Makes a text node.</summary>
    /// <param name="data">the text</param>
    /// <returns>the new node, which has no parent</returns>
    public Text CreateTextNode(string data) => new(this, data);

    /// <summary>Makes a CDATA section (an XML document only).</summary>
    /// <param name="data">the text</param>
    /// <returns>the new node, which has no parent</returns>
    /// <exception cref="DomException">the document is an HTML document, or the text contains <c>]]&gt;</c></exception>
    public CDataSection CreateCDataSection(string data)
    {
        if (IsHtml)
        {
            throw new DomException(DomException.NotSupportedError, "This operation is not supported for HTML documents.");
        }

        if (data.Contains("]]>", StringComparison.Ordinal))
        {
            throw new DomException(DomException.InvalidCharacterError, "String contains an invalid character.");
        }

        return new CDataSection(this, data);
    }

    /// <summary>Makes a comment.</summary>
    /// <param name="data">the text</param>
    /// <returns>the new node, which has no parent</returns>
    public Comment CreateComment(string data) => new(this, data);

    /// <summary>Makes a processing instruction.</summary>
    /// <param name="target">the target</param>
    /// <param name="data">the data</param>
    /// <returns>the new node, which has no parent</returns>
    /// <exception cref="DomException">the target is not a valid name, or the data contains <c>?&gt;</c></exception>
    public ProcessingInstruction CreateProcessingInstruction(string target, string data)
    {
        if (!IsValidName(target) || data.Contains("?>", StringComparison.Ordinal))
        {
            throw new DomException(DomException.InvalidCharacterError, "The string contains invalid characters.");
        }

        return new ProcessingInstruction(this, target, data);
    }

    /// <summary>Makes a document type declaration.</summary>
    /// <param name="name">the name</param>
    /// <param name="publicId">the public identifier</param>
    /// <param name="systemId">the system identifier</param>
    /// <returns>the new node, which has no parent</returns>
    public DocumentType CreateDocumentType(string name, string publicId = "", string systemId = "") => new(this, name, publicId, systemId);

    /// <summary>Makes an empty fragment of this document.</summary>
    /// <returns>the new fragment</returns>
    public DocumentFragment CreateDocumentFragment() => new(this);

    /// <summary>Copies a node of another document into this one: the copy belongs to this document and has no parent.</summary>
    /// <param name="node">the node to copy</param>
    /// <param name="deep">whether to copy its descendants too</param>
    /// <returns>the copy</returns>
    /// <exception cref="DomException">the node is a document or a shadow root</exception>
    public Node ImportNode(Node node, bool deep = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is Document or ShadowRoot)
        {
            throw new DomException(DomException.NotSupportedError, "The node provided is of a type that cannot be imported.");
        }

        var copy = node.CloneNode(deep);
        copy.SetOwner(this);
        return copy;
    }

    /// <summary>Moves a node (and its descendants) of another document into this one, removing it from where it was.</summary>
    /// <param name="node">the node to move</param>
    /// <returns><paramref name="node"/></returns>
    /// <exception cref="DomException">the node is a document or a shadow root</exception>
    public Node AdoptNode(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is Document or ShadowRoot)
        {
            throw new DomException(DomException.NotSupportedError, "The node provided is of a type that cannot be adopted.");
        }

        node.Remove();
        node.SetOwner(this);
        return node;
    }

    /// <summary>The first element in tree order with the given <c>id</c>, or null.</summary>
    /// <param name="elementId">the id to look for</param>
    /// <returns>the element, or null</returns>
    public Element? GetElementById(string elementId) => DocumentFragment.FindById(this, elementId);

    /// <summary>The elements in tree order that have the given tag name (<c>*</c> for all of them).</summary>
    /// <param name="qualifiedName">the qualified name to match</param>
    /// <returns>the matching elements</returns>
    public IReadOnlyList<Element> GetElementsByTagName(string qualifiedName) =>
        DocumentElement is { } root ? [.. new[] { root }.Concat(root.DescendantElements()).Where(e => qualifiedName == "*" || e.QualifiedName == qualifiedName || (IsHtml && e.IsHtmlElement && e.QualifiedName == Ascii.ToLower(qualifiedName)))] : [];

    /// <summary>The elements in tree order with the given namespace and local name (<c>*</c> matches any namespace or any name).</summary>
    /// <param name="namespaceUri">the namespace, <c>*</c> for any, or null for none</param>
    /// <param name="localName">the name without the prefix, or <c>*</c></param>
    /// <returns>the matching elements</returns>
    public IReadOnlyList<Element> GetElementsByTagNameNS(string? namespaceUri, string localName) =>
        DocumentElement is { } root ? [.. new[] { root }.Concat(root.DescendantElements()).Where(e => e.MatchesNamespaceName(namespaceUri, localName))] : [];

    internal void RaiseMutation(MutationRecord record, bool observable = true)
    {
        Version++;

        // The live ranges follow what happened to the children of a node (what happened to the text of a node moved them already).
        if (record.Kind == MutationKind.ChildList)
        {
            AdjustRangesForChildList(record);
        }

        NoteSlotMutation(record);

        // What happens to a node that is in no document (a script builds a subtree before it inserts it) changes nothing that is laid out.
        if (record.Target.IsConnected)
        {
            LayoutVersion++;
            LayoutChanged?.Invoke(record.Target, record);
        }

        Mutated?.Invoke(record);
        if (observable)
        {
            QueueMutationRecord(record);
        }
    }

    internal void NoteChanged()
    {
        Version++;
        LayoutVersion++;
        LayoutChanged?.Invoke(null, null);
    }

    internal void NoteLayoutChanged(Node target)
    {
        LayoutVersion++;
        LayoutChanged?.Invoke(target, null);
    }

    /// <summary>
    /// Raised for each change that moves <see cref="LayoutVersion"/>: with the node it happened to and, when the change was announced, its record; with neither for a change
    /// no node can be named for. A node taken out of its parent without a record of its own (see <see cref="Node.DetachQuietly"/>) names the parent.
    /// </summary>
    internal event Action<Node?, MutationRecord?>? LayoutChanged;

    /// <summary>
    /// Counts the changes that can change how the document is laid out: those to nodes in the document (a shadow tree counts through its host), and the ones
    /// <see cref="NoteChanged"/> was told of. <see cref="Version"/> counts every change, including those to subtrees that are not in the document yet.
    /// </summary>
    internal int LayoutVersion { get; private set; }

    internal override Node CloneSelf()
    {
        var copy = new Document(IsHtml) { ContentType = ContentType, Mode = Mode };
        return copy;
    }

    // The XML Name production: what a processing instruction target and an attribute name are checked against.
    internal static bool IsValidName(string name) => DomNames.IsName(name);

    // The standard's "validate and extract": the prefix and local name of a qualified name, checked against the namespace.
    internal static (string? Prefix, string LocalName) ValidateAndExtract(string? namespaceUri, string qualifiedName)
    {
        var ns = string.IsNullOrEmpty(namespaceUri) ? null : namespaceUri;
        string? prefix = null;
        var local = qualifiedName;
        if (qualifiedName.IndexOf(':') is var colon and >= 0)
        {
            prefix = qualifiedName[..colon];
            local = qualifiedName[(colon + 1)..];
            if (!DomNames.IsNamespacePrefix(prefix))
            {
                throw new DomException(DomException.InvalidCharacterError, $"'{qualifiedName}' is not a valid qualified name.");
            }
        }

        if (!DomNames.IsElementLocalName(local))
        {
            throw new DomException(DomException.InvalidCharacterError, $"'{qualifiedName}' is not a valid qualified name.");
        }

        if (prefix is not null && ns is null)
        {
            throw new DomException(DomException.NamespaceError, "A prefix needs a namespace.");
        }

        if (prefix == "xml" && ns != Namespaces.Xml)
        {
            throw new DomException(DomException.NamespaceError, "The xml prefix belongs to the XML namespace.");
        }

        if ((qualifiedName == "xmlns" || prefix == "xmlns") && ns != Namespaces.Xmlns)
        {
            throw new DomException(DomException.NamespaceError, "The xmlns name belongs to the XMLNS namespace.");
        }

        if (ns == Namespaces.Xmlns && qualifiedName != "xmlns" && prefix != "xmlns")
        {
            throw new DomException(DomException.NamespaceError, "The XMLNS namespace is for the xmlns name.");
        }

        return (prefix, local);
    }

    // The element a parser makes for a tag: no name validation, as the standard's "create an element for a token" has none.
    internal Element CreateParsedElement(string? namespaceUri, string localName) => NewElement(namespaceUri, null, localName);

    private Element NewElement(string? namespaceUri, string? prefix, string localName)
    {
        var element = new Element(this, namespaceUri, prefix, localName);
        if (namespaceUri == Namespaces.Html && localName == "template")
        {
            element.Content = new DocumentFragment(this);
        }

        return element;
    }
}
