using System;
using System.Collections.Generic;
using System.Linq;

using System.Collections.Frozen;

namespace PeachBrackets.Dom;

/// <summary>The namespace names of the DOM standard that documents use.</summary>
public static class Namespaces
{
    /// <summary>The HTML namespace.</summary>
    public const string Html = "http://www.w3.org/1999/xhtml";

    /// <summary>The SVG namespace.</summary>
    public const string Svg = "http://www.w3.org/2000/svg";

    /// <summary>The MathML namespace.</summary>
    public const string MathMl = "http://www.w3.org/1998/Math/MathML";

    /// <summary>The XML namespace (<c>xml:</c> attributes).</summary>
    public const string Xml = "http://www.w3.org/XML/1998/namespace";

    /// <summary>The namespace of <c>xmlns</c> attributes.</summary>
    public const string Xmlns = "http://www.w3.org/2000/xmlns/";

    /// <summary>The XLink namespace (<c>xlink:href</c>).</summary>
    public const string XLink = "http://www.w3.org/1999/xlink";
}

/// <summary>What <see cref="Element.AttachShadow"/> is told about the shadow root it makes.</summary>
/// <param name="Mode">whether the host's <see cref="Element.ShadowRoot"/> returns the root</param>
public readonly record struct ShadowRootInit(ShadowRootMode Mode)
{
    /// <summary>Whether focusing the inside of the host moves the focus to the first focusable part instead of the host.</summary>
    public bool DelegatesFocus { get; init; }

    /// <summary>Whether cloning the host clones its shadow tree as well.</summary>
    public bool Clonable { get; init; }

    /// <summary>Whether the tree is written out by the serialization that includes shadow roots.</summary>
    public bool Serializable { get; init; }

    /// <summary>How the children of the host are assigned to slots.</summary>
    public SlotAssignmentMode SlotAssignment { get; init; }
}

/// <summary>Whether a shadow root's host can be asked for the tree.</summary>
public enum ShadowRootMode
{
    /// <summary>The host's <see cref="Element.ShadowRoot"/> returns the tree.</summary>
    Open,

    /// <summary>The host's <see cref="Element.ShadowRoot"/> is null.</summary>
    Closed,
}

/// <summary>How the children of a shadow host are assigned to the slots of its shadow tree.</summary>
public enum SlotAssignmentMode
{
    /// <summary>By the <c>slot</c> attribute of each child and the <c>name</c> of each slot.</summary>
    Named,

    /// <summary>By script, with <c>slot.assign()</c>.</summary>
    Manual,
}

/// <summary>
/// An element, the standard's <see href="https://developer.mozilla.org/docs/Web/API/Element">Element</see>: a name in a namespace, a list of
/// attributes, and children.
/// </summary>
public partial class Element : Node
{
    // The elements a shadow root can be attached to (DOM Standard, "valid shadow host name"); a valid custom element name is the other kind.
    private static readonly FrozenSet<string> ShadowHostNames = new[]
    {
        "article", "aside", "blockquote", "body", "div", "footer", "h1", "h2", "h3", "h4", "h5", "h6", "header", "main", "nav", "p", "section", "span",
    }.ToFrozenSet(StringComparer.Ordinal);

    private readonly List<Attr> _attributes = [];

    internal Element(Document? ownerDocument, string? namespaceUri, string? prefix, string localName) : base(ownerDocument)
    {
        NamespaceURI = namespaceUri;
        Prefix = prefix;
        LocalName = localName;
    }

    /// <summary>The namespace of the element, or null.</summary>
    public string? NamespaceURI { get; }

    /// <summary>The prefix of the element's name, or null.</summary>
    public string? Prefix { get; }

    /// <summary>The name without the prefix, as it was made (an HTML element's is lower case).</summary>
    public string LocalName { get; }

    /// <summary>The qualified name: <c>prefix:localName</c>.</summary>
    public string QualifiedName => Prefix is null ? LocalName : Prefix + ":" + LocalName;

    /// <summary>The standard's <c>tagName</c>: the qualified name, in upper case for an HTML element in an HTML document.</summary>
    public string TagName => IsHtmlInHtmlDocument ? Ascii.ToUpper(QualifiedName) : QualifiedName;

    /// <inheritdoc/>
    public override string NodeName => TagName;

    /// <inheritdoc/>
    public override NodeType NodeType => NodeType.Element;

    /// <summary>Whether the element is in the HTML namespace.</summary>
    public bool IsHtmlElement => NamespaceURI == Namespaces.Html;

    internal override bool AllowsChildren => true;

    private bool IsHtmlInHtmlDocument => IsHtmlElement && OwnerDocument is { IsHtml: true };

    private NamedNodeMap? _attributeMap;

    /// <summary>The attributes, in the order they were added: the standard's <c>attributes</c>, which is live.</summary>
    public NamedNodeMap Attributes => _attributeMap ??= new NamedNodeMap(this);

    internal List<Attr> AttributeList => _attributes;

    /// <summary>Whether the element has any attributes.</summary>
    public bool HasAttributes => _attributes.Count > 0;

    /// <summary>The <c>id</c> attribute ("" when it has none).</summary>
    public string Id
    {
        get => GetAttribute("id") ?? string.Empty;
        set => SetAttribute("id", value);
    }

    /// <summary>The <c>class</c> attribute ("" when it has none).</summary>
    public string ClassName
    {
        get => GetAttribute("class") ?? string.Empty;
        set => SetAttribute("class", value);
    }

    /// <summary>The child elements, without the other kinds of child.</summary>
    public IReadOnlyList<Element> Children => [.. ChildNodes.OfType<Element>()];

    /// <summary>The number of child elements.</summary>
    public int ChildElementCount => ChildNodes.Count(c => c is Element);

    /// <summary>The first child that is an element, or null.</summary>
    public Element? FirstElementChild => ChildNodes.OfType<Element>().FirstOrDefault();

    /// <summary>The last child that is an element, or null.</summary>
    public Element? LastElementChild => ChildNodes.OfType<Element>().LastOrDefault();

    /// <summary>The closest earlier sibling that is an element, or null.</summary>
    public Element? PreviousElementSibling
    {
        get
        {
            for (var node = PreviousSibling; node is not null; node = node.PreviousSibling)
            {
                if (node is Element element)
                {
                    return element;
                }
            }

            return null;
        }
    }

    /// <summary>The closest later sibling that is an element, or null.</summary>
    public Element? NextElementSibling
    {
        get
        {
            for (var node = NextSibling; node is not null; node = node.NextSibling)
            {
                if (node is Element element)
                {
                    return element;
                }
            }

            return null;
        }
    }

    /// <summary>The shadow root attached to this element when it is open, else null (a closed root is not reachable this way).</summary>
    public ShadowRoot? ShadowRoot => AttachedShadowRoot is { Mode: ShadowRootMode.Open } open ? open : null;

    // The shadow root attached to this element, whatever its mode: the engine follows a closed tree too (a page, and a C# caller, only reach an open one through ShadowRoot).
    internal ShadowRoot? AttachedShadowRoot { get; private set; }

    /// <summary>The content of a <c>template</c> element in the HTML namespace (the fragment its children were parsed into); null for any other element.</summary>
    public DocumentFragment? Content { get; internal set; }

    /// <summary>The value of an attribute, found by its qualified name, or null when there is none.</summary>
    /// <param name="name">the name (matched without regard to case for an HTML element in an HTML document)</param>
    /// <returns>the value, or null</returns>
    public string? GetAttribute(string name) => FindAttribute(name)?.Value;

    /// <summary>The value of an attribute, found by its namespace and local name, or null when there is none.</summary>
    /// <param name="namespaceUri">the attribute's namespace, or null for none</param>
    /// <param name="localName">the name without the prefix</param>
    /// <returns>the value, or null</returns>
    public string? GetAttributeNS(string? namespaceUri, string localName) =>
        _attributes.FirstOrDefault(a => a.NamespaceURI == NullIfEmpty(namespaceUri) && a.LocalName == localName)?.Value;

    /// <summary>Whether the element has an attribute of that qualified name.</summary>
    /// <param name="name">the name</param>
    /// <returns>true when it has</returns>
    public bool HasAttribute(string name) => FindAttribute(name) is not null;

    /// <summary>The qualified names of the attributes, in order.</summary>
    /// <returns>the names</returns>
    public IReadOnlyList<string> GetAttributeNames() => [.. _attributes.Select(a => a.Name)];

    /// <summary>The attribute node of that qualified name, or null.</summary>
    /// <param name="name">the name</param>
    /// <returns>the attribute, or null</returns>
    public Attr? GetAttributeNode(string name) => FindAttribute(name);

    /// <summary>The attribute node of that namespace and local name, or null.</summary>
    /// <param name="namespaceUri">the attribute's namespace, or null</param>
    /// <param name="localName">the name without the prefix</param>
    /// <returns>the attribute, or null</returns>
    public Attr? GetAttributeNodeNS(string? namespaceUri, string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        var ns = NullIfEmpty(namespaceUri);
        return _attributes.FirstOrDefault(a => a.NamespaceURI == ns && a.LocalName == localName);
    }

    /// <summary>Puts an attribute node on the element, in place of the one with its namespace and local name when there is one (the standard's <c>setAttributeNode</c>).</summary>
    /// <param name="attribute">the attribute, which belongs to no element or to this one</param>
    /// <returns>the attribute it replaced, or null</returns>
    /// <exception cref="DomException">the attribute is on another element (<see cref="DomException.InUseAttributeError"/>)</exception>
    public Attr? SetAttributeNode(Attr attribute)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        if (attribute.OwnerElement is { } owner && !ReferenceEquals(owner, this))
        {
            throw new DomException(DomException.InUseAttributeError, "The attribute is in use by another element.");
        }

        var old = _attributes.FirstOrDefault(a => a.NamespaceURI == attribute.NamespaceURI && a.LocalName == attribute.LocalName);
        if (ReferenceEquals(old, attribute))
        {
            return attribute;
        }

        if (OwnerDocument is { } document)
        {
            attribute.SetOwner(document);
        }

        if (old is not null)
        {
            _idents = null;
            _attributes[_attributes.IndexOf(old)] = attribute;
            old.OwnerElement = null;
            attribute.OwnerElement = this;
            AttributeChanged(attribute, old.Value);
        }
        else
        {
            _attributes.Add(attribute);
            attribute.OwnerElement = this;
            AttributeChanged(attribute, null);
        }

        return old;
    }

    /// <summary>The same as <see cref="SetAttributeNode"/> (the standard's <c>setAttributeNodeNS</c>).</summary>
    /// <param name="attribute">the attribute</param>
    /// <returns>the attribute it replaced, or null</returns>
    public Attr? SetAttributeNodeNS(Attr attribute) => SetAttributeNode(attribute);

    /// <summary>Takes an attribute node off the element; it keeps its value.</summary>
    /// <param name="attribute">the attribute</param>
    /// <returns>the attribute</returns>
    /// <exception cref="DomException">the attribute is not on this element (<see cref="DomException.NotFoundError"/>)</exception>
    public Attr RemoveAttributeNode(Attr attribute)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        if (!ReferenceEquals(attribute.OwnerElement, this))
        {
            throw new DomException(DomException.NotFoundError, "The attribute is not on this element.");
        }

        Remove(attribute);
        return attribute;
    }

    /// <summary>Sets an attribute by its qualified name, adding it when the element has none of that name.</summary>
    /// <param name="name">the name (made lower case for an HTML element in an HTML document)</param>
    /// <param name="value">the value</param>
    /// <exception cref="DomException">the name is not a valid XML name</exception>
    public void SetAttribute(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        CheckName(name);
        value ??= string.Empty;
        if (FindAttribute(name) is { } existing)
        {
            existing.Value = value;
            return;
        }

        AddAttribute(null, null, IsHtmlInHtmlDocument ? Ascii.ToLower(name) : name, value);
    }

    /// <summary>Sets an attribute by its namespace and qualified name.</summary>
    /// <param name="namespaceUri">the attribute's namespace, or null</param>
    /// <param name="qualifiedName">the name, with its prefix if it has one</param>
    /// <param name="value">the value</param>
    /// <exception cref="DomException">the name is not valid, or the prefix does not agree with the namespace</exception>
    public void SetAttributeNS(string? namespaceUri, string qualifiedName, string value)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        var (prefix, local) = Document.ValidateAndExtract(namespaceUri, qualifiedName);
        value ??= string.Empty;
        var ns = NullIfEmpty(namespaceUri);
        if (_attributes.FirstOrDefault(a => a.NamespaceURI == ns && a.LocalName == local) is { } existing)
        {
            existing.Value = value;
            return;
        }

        AddAttribute(ns, prefix, local, value);
    }

    /// <summary>Removes the attribute of that qualified name, if the element has it.</summary>
    /// <param name="name">the name</param>
    public void RemoveAttribute(string name)
    {
        if (FindAttribute(name) is { } attribute)
        {
            Remove(attribute);
        }
    }

    /// <summary>Removes the attribute of that namespace and local name, if the element has it.</summary>
    /// <param name="namespaceUri">the attribute's namespace, or null</param>
    /// <param name="localName">the name without the prefix</param>
    public void RemoveAttributeNS(string? namespaceUri, string localName)
    {
        var ns = NullIfEmpty(namespaceUri);
        if (_attributes.FirstOrDefault(a => a.NamespaceURI == ns && a.LocalName == localName) is { } attribute)
        {
            Remove(attribute);
        }
    }

    /// <summary>Adds the attribute when it is absent and removes it when it is present, or as <paramref name="force"/> says.</summary>
    /// <param name="name">the name</param>
    /// <param name="force">true to make sure it is there, false to make sure it is not; null to flip it</param>
    /// <returns>whether the element has the attribute afterwards</returns>
    public bool ToggleAttribute(string name, bool? force = null)
    {
        var has = HasAttribute(name);
        if (has && force != true)
        {
            RemoveAttribute(name);
            return false;
        }

        if (!has && force != false)
        {
            SetAttribute(name, string.Empty);
            return true;
        }

        return has;
    }

    /// <summary>Attaches a shadow root to this element.</summary>
    /// <param name="init">the options of the root</param>
    /// <returns>the new root</returns>
    /// <exception cref="DomException">the element cannot be a shadow host, or already is one</exception>
    public ShadowRoot AttachShadow(ShadowRootInit init)
    {
        if (!CanBeShadowHost)
        {
            throw new DomException(DomException.NotSupportedError, "This element does not support attachShadow.");
        }

        if (AttachedShadowRoot is { } existing)
        {
            // A declarative shadow root that nothing has taken yet is given to the first attachShadow of the same mode, emptied (the standard's "attach a shadow root").
            if (!existing.Declarative || existing.Mode != init.Mode)
            {
                throw new DomException(DomException.NotSupportedError, "Shadow root cannot be created on a host which already hosts a shadow tree.");
            }

            existing.ReplaceAllChildren([]);
            existing.Declarative = false;
            existing.DelegatesFocus = init.DelegatesFocus;
            existing.Clonable = init.Clonable;
            existing.Serializable = init.Serializable;
            existing.SlotAssignment = init.SlotAssignment;
            OwnerDocument?.NoteChanged();
            return existing;
        }

        AttachedShadowRoot = new ShadowRoot(OwnerDocument, this, init);
        OwnerDocument?.NoteChanged();
        OwnerDocument?.TrackSlotChanges();
        return AttachedShadowRoot;
    }

    /// <summary>The elements below this one, in tree order, that have the given tag name (<c>*</c> for all of them).</summary>
    /// <param name="qualifiedName">the qualified name to match</param>
    /// <returns>the matching descendants</returns>
    public IReadOnlyList<Element> GetElementsByTagName(string qualifiedName) =>
        [.. DescendantElements().Where(e => qualifiedName == "*" || e.QualifiedName == qualifiedName || (e.IsHtmlInHtmlDocument && e.QualifiedName == Ascii.ToLower(qualifiedName)))];

    /// <summary>The elements below this one, in tree order, with the given namespace and local name (<c>*</c> matches any namespace or any name).</summary>
    /// <param name="namespaceUri">the namespace, <c>*</c> for any, or null for none</param>
    /// <param name="localName">the name without the prefix, or <c>*</c></param>
    /// <returns>the matching descendants</returns>
    public IReadOnlyList<Element> GetElementsByTagNameNS(string? namespaceUri, string localName) =>
        [.. DescendantElements().Where(e => e.MatchesNamespaceName(namespaceUri, localName))];

    internal bool MatchesNamespaceName(string? namespaceUri, string localName) =>
        (namespaceUri == "*" || NamespaceURI == NullIfEmpty(namespaceUri)) && (localName == "*" || LocalName == localName);

    /// <summary>Whether the element has an attribute of that namespace and local name.</summary>
    /// <param name="namespaceUri">the attribute's namespace, or null for none</param>
    /// <param name="localName">the name without the prefix</param>
    /// <returns>true when it has</returns>
    public bool HasAttributeNS(string? namespaceUri, string localName) => GetAttributeNodeNS(namespaceUri, localName) is not null;

    /// <summary>The elements below this one, in tree order, that have all of the given classes.</summary>
    /// <param name="classNames">the class names, separated by white space</param>
    /// <returns>the matching descendants</returns>
    public IReadOnlyList<Element> GetElementsByClassName(string classNames)
    {
        var wanted = classNames.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (wanted.Length == 0)
        {
            return [];
        }

        return [.. DescendantElements().Where(e => wanted.All(w => e.ClassName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(w, StringComparer.Ordinal)))];
    }

    /// <summary>The first box made for this element in the layout tree (an element can have more: a block inside an inline splits it), or null before one was made.</summary>
    internal PeachBrackets.Html.Dom.CssBox? PrimaryBox { get; set; }

    /// <summary>Whether a <c>script</c> element has run or was made by the fragment parser, so that it does not run (again): the HTML standard's "already started" slot, which a cloned element copies.</summary>
    internal bool ScriptAlreadyStarted { get; set; }

    // The script host reads and writes attributes by name without regard to case, whatever the element's namespace (a name keeps the case it was first given).
    internal Attr? FindAttributeIgnoreCase(string name)
    {
        foreach (var attribute in _attributes)
        {
            if (string.Equals(attribute.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return attribute;
            }
        }

        return null;
    }

    internal void SetAttributeIgnoreCase(string name, string value)
    {
        if (FindAttributeIgnoreCase(name) is { } existing)
        {
            existing.Value = value;
        }
        else
        {
            AddAttribute(null, null, name, value);
        }
    }

    internal bool RemoveAttributeIgnoreCase(string name)
    {
        if (FindAttributeIgnoreCase(name) is not { } attribute)
        {
            return false;
        }

        Remove(attribute);
        return true;
    }

    /// <summary>The custom properties the cascade gave this element, read by <c>var()</c> (see <c>ICssDomNode</c>).</summary>
    internal Dictionary<string, string>? CustomProperties { get; set; }

    /// <summary>What an element in the "auto" directionality state (<c>dir="auto"</c>, a <c>bdi</c> with no valid <c>dir</c>) resolves to by its first strong character (<c>ltr</c> or <c>rtl</c>); null for any other, and until the cascade has resolved it.</summary>
    internal string? ResolvedDirection { get; set; }

    /// <summary>Whether selector matching reads <see cref="ResolvedDirection"/> as the element's <c>dir</c> attribute: on while the cascade matches the elements of a page, off for a script's query.</summary>
    [ThreadStatic]
    internal static bool ResolveDirectionForMatching;

    /// <summary>The attributes a host changed on elements, which selector matching reads in place of the elements' own while the cascade runs over them; null for a script's query.</summary>
    [ThreadStatic]
    internal static IReadOnlyDictionary<Element, Dictionary<string, string?>>? MatchingOverrides;

    // The value of an attribute for a selector: HTML names match without regard to case, and an SVG or MathML element's names are exact.
    // An HTML element's attribute names are ASCII case-insensitive, and only ASCII ("Ø" is not "ø"); those of an SVG or MathML element are exact.
    private bool NamesMatch(string a, string b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        var exact = !IsHtmlElement;
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] == b[i])
            {
                continue;
            }

            if (exact || !char.IsAsciiLetter(a[i]) || !char.IsAsciiLetter(b[i]) || (a[i] | 0x20) != (b[i] | 0x20))
            {
                return false;
            }
        }

        return true;
    }

    internal string? SelectorAttribute(string name)
    {
        // What a host changed on the element since the source was loaded stands for the attribute while the cascade matches (the box tree has it written onto the tags before anything reads them).
        if (MatchingOverrides is { } overrides && overrides.TryGetValue(this, out var changes))
        {
            foreach (var (changed, value) in changes)
            {
                if (NamesMatch(changed, name))
                {
                    return value;
                }
            }
        }

        // The directionality an element in the auto state resolved to stands for its dir attribute in the cascade's matching (the user-agent sheet's [dir] rules and :dir() read it there), as the
        // box tree's tag has it written back; a query a script makes sees the attribute it has.
        if (ResolvedDirection is not null && ResolveDirectionForMatching && name.Equals("dir", StringComparison.OrdinalIgnoreCase))
        {
            return ResolvedDirection;
        }

        foreach (var attribute in _attributes)
        {
            if (NamesMatch(attribute.Name, name))
            {
                return attribute.Value;
            }
        }

        // An XHTML document says the language with xml:lang as well as, or instead of, lang.
        if (name == "lang" && OwnerDocument is { ContentType: "application/xhtml+xml" })
        {
            foreach (var attribute in _attributes)
            {
                if (attribute.Name == "xml:lang")
                {
                    return attribute.Value;
                }
            }
        }

        return null;
    }

    internal bool CanBeShadowHost =>
        IsHtmlElement && (ShadowHostNames.Contains(LocalName) || IsValidCustomElementName(LocalName));

    internal IEnumerable<Element> DescendantElements()
    {
        foreach (var child in ChildNodes)
        {
            if (child is Element element)
            {
                yield return element;
                foreach (var inner in element.DescendantElements())
                {
                    yield return inner;
                }
            }
        }
    }

    internal void AttributeChanged(Attr attribute, string? oldValue)
    {
        _idents = null;
        FormAttributeChanged(attribute, oldValue);
        RaiseAttributeMutation(attribute, oldValue);
        PopoverAttributeChanged(attribute, oldValue);
    }

    private void RaiseAttributeMutation(Attr attribute, string? oldValue) =>
        OwnerDocument?.RaiseMutation(new MutationRecord(MutationKind.Attributes, this, [], [], AttributeName: attribute.LocalName, AttributeNamespace: attribute.NamespaceURI, OldValue: oldValue));

    internal override Node CloneSelf()
    {
        var copy = new Element(OwnerDocument, NamespaceURI, Prefix, LocalName);
        CopyStateTo(copy);
        return copy;
    }

    internal void CopyStateTo(Element copy)
    {
        copy.ScriptAlreadyStarted = ScriptAlreadyStarted;
        CopyFormStateTo(copy);

        foreach (var attribute in _attributes)
        {
            copy._attributes.Add(new Attr(copy.OwnerDocument, attribute.NamespaceURI, attribute.Prefix, attribute.LocalName, attribute.Value) { OwnerElement = copy });
        }

        if (Content is { } content)
        {
            copy.Content = (DocumentFragment)content.CloneNode(deep: true);
        }

        if (AttachedShadowRoot is { Clonable: true } shadow)
        {
            var init = new ShadowRootInit(shadow.Mode)
            {
                DelegatesFocus = shadow.DelegatesFocus,
                Clonable = true,
                Serializable = shadow.Serializable,
                SlotAssignment = shadow.SlotAssignment,
            };
            var clone = copy.AttachShadow(init);
            foreach (var child in shadow.ChildNodes)
            {
                clone.AppendChildQuietly(child.CloneNode(deep: true));
            }
        }
    }

    internal Attr AddAttribute(string? namespaceUri, string? prefix, string localName, string value)
    {
        var attribute = AddAttributeQuietly(namespaceUri, prefix, localName, value);
        AttributeChanged(attribute, null);
        return attribute;
    }

    /// <summary>Adds an attribute without saying so: what a parser does while it builds a tree nobody observes yet.</summary>
    internal Attr AddAttributeQuietly(string? namespaceUri, string? prefix, string localName, string value)
    {
        var attribute = new Attr(OwnerDocument, namespaceUri, prefix, localName, value) { OwnerElement = this };
        _attributes.Add(attribute);
        _idents = null;
        return attribute;
    }

    internal void Remove(Attr attribute)
    {
        _idents = null;
        _attributes.Remove(attribute);
        attribute.OwnerElement = null;
        AttributeChanged(attribute, attribute.Value);
    }

    private Attr? FindAttribute(string name)
    {
        var key = IsHtmlInHtmlDocument ? Ascii.ToLower(name) : name;
        foreach (var attribute in _attributes)
        {
            if (attribute.Name == key)
            {
                return attribute;
            }
        }

        return null;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static void CheckName(string name)
    {
        if (!Document.IsValidName(name))
        {
            throw new DomException(DomException.InvalidCharacterError, "The string contains invalid characters.");
        }
    }

    // A valid custom element name (HTML Standard): a lower-case letter first, a hyphen somewhere, and not one of the reserved names.
    private static bool IsValidCustomElementName(string name) =>
        name.Length > 0 && name[0] is >= 'a' and <= 'z' && name.Contains('-')
        && name.All(c => c is '-' or '.' or '_' or (>= '0' and <= '9') or (>= 'a' and <= 'z') || c > 0xB6)
        && name is not ("annotation-xml" or "color-profile" or "font-face" or "font-face-src" or "font-face-uri" or "font-face-format" or "font-face-name" or "missing-glyph");
}
