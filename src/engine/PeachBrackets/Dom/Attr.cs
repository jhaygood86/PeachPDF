using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>An attribute, the standard's <see href="https://developer.mozilla.org/docs/Web/API/Attr">Attr</see>: a name in a namespace and a value. It is on an element, or on none (made by <see cref="Document.CreateAttribute"/> or taken off an element).</summary>
public sealed class Attr : Node
{
    private string _value;

    internal Attr(Document? ownerDocument, string? namespaceUri, string? prefix, string localName, string value) : base(ownerDocument)
    {
        NamespaceURI = namespaceUri;
        Prefix = prefix;
        LocalName = localName;
        _value = value;
    }

    /// <summary>The element the attribute is on, or null.</summary>
    public Element? OwnerElement { get; internal set; }

    /// <summary>The namespace of the attribute, or null.</summary>
    public string? NamespaceURI { get; }

    /// <summary>The prefix of the attribute's name, or null.</summary>
    public string? Prefix { get; }

    /// <summary>The name without the prefix.</summary>
    public string LocalName { get; }

    /// <summary>The qualified name: <c>prefix:localName</c>, or the local name when there is no prefix.</summary>
    public string Name => Prefix is null ? LocalName : Prefix + ":" + LocalName;

    /// <summary>Always true (the standard keeps it for old code).</summary>
    public bool Specified => true;

    /// <summary>The value. Setting it on an attribute that is on an element raises a <see cref="MutationKind.Attributes"/> record.</summary>
    public string Value
    {
        get => _value;
        set
        {
            value ??= string.Empty;
            if (value == _value)
            {
                return;
            }

            var old = _value;
            _value = value;
            OwnerElement?.AttributeChanged(this, old);
        }
    }

    /// <inheritdoc/>
    public override NodeType NodeType => NodeType.Attribute;

    /// <inheritdoc/>
    public override string NodeName => Name;

    /// <inheritdoc/>
    public override string? TextContent
    {
        get => _value;
        set => Value = value ?? string.Empty;
    }

    internal override Node CloneSelf() => new Attr(OwnerDocument, NamespaceURI, Prefix, LocalName, _value);
}

/// <summary>The attributes of an element in the order they were added, the standard's <see href="https://developer.mozilla.org/docs/Web/API/NamedNodeMap">NamedNodeMap</see>. It is live: it shows the element as it is.</summary>
public sealed class NamedNodeMap : IReadOnlyList<Attr>
{
    private readonly Element _owner;

    internal NamedNodeMap(Element owner) => _owner = owner;

    /// <summary>How many attributes there are.</summary>
    public int Length => _owner.AttributeList.Count;

    /// <inheritdoc/>
    public int Count => Length;

    /// <inheritdoc/>
    [System.Runtime.CompilerServices.IndexerName("AttributeAt")]
    public Attr this[int index] => _owner.AttributeList[index];

    /// <summary>The attribute at an index, or null when there is none.</summary>
    /// <param name="index">the index</param>
    /// <returns>the attribute, or null</returns>
    public Attr? Item(int index) => index >= 0 && index < Length ? _owner.AttributeList[index] : null;

    /// <summary>The attribute with a qualified name (matched without regard to case for an HTML element in an HTML document), or null.</summary>
    /// <param name="name">the name</param>
    /// <returns>the attribute, or null</returns>
    public Attr? GetNamedItem(string name) => _owner.GetAttributeNode(name);

    /// <summary>The attribute with a namespace and local name, or null.</summary>
    /// <param name="namespaceUri">the namespace, or null</param>
    /// <param name="localName">the name without the prefix</param>
    /// <returns>the attribute, or null</returns>
    public Attr? GetNamedItemNS(string? namespaceUri, string localName) => _owner.GetAttributeNodeNS(namespaceUri, localName);

    /// <summary>The same as <see cref="Element.SetAttributeNode"/>.</summary>
    /// <param name="attribute">the attribute</param>
    /// <returns>the attribute it replaced, or null</returns>
    public Attr? SetNamedItem(Attr attribute) => _owner.SetAttributeNode(attribute);

    /// <summary>The same as <see cref="Element.SetAttributeNode"/>.</summary>
    /// <param name="attribute">the attribute</param>
    /// <returns>the attribute it replaced, or null</returns>
    public Attr? SetNamedItemNS(Attr attribute) => _owner.SetAttributeNode(attribute);

    /// <summary>Takes off the attribute with a qualified name.</summary>
    /// <param name="name">the name</param>
    /// <returns>the attribute</returns>
    /// <exception cref="DomException">there is none (<see cref="DomException.NotFoundError"/>)</exception>
    public Attr RemoveNamedItem(string name) =>
        _owner.RemoveAttributeNode(_owner.GetAttributeNode(name) ?? throw new DomException(DomException.NotFoundError, "There is no such attribute."));

    /// <summary>Takes off the attribute with a namespace and local name.</summary>
    /// <param name="namespaceUri">the namespace, or null</param>
    /// <param name="localName">the name without the prefix</param>
    /// <returns>the attribute</returns>
    /// <exception cref="DomException">there is none (<see cref="DomException.NotFoundError"/>)</exception>
    public Attr RemoveNamedItemNS(string? namespaceUri, string localName) =>
        _owner.RemoveAttributeNode(_owner.GetAttributeNodeNS(namespaceUri, localName) ?? throw new DomException(DomException.NotFoundError, "There is no such attribute."));

    /// <inheritdoc/>
    public IEnumerator<Attr> GetEnumerator() => _owner.AttributeList.ToList().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
