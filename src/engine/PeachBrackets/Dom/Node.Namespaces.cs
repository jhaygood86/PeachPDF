namespace PeachBrackets.Dom;

// Namespace lookup (DOM Standard, "locate a namespace" and "locate a namespace prefix"): a node answers by walking up to the element that declares the name.
public abstract partial class Node
{
    /// <summary>The namespace bound to a prefix at this node, found on the node's element or the nearest ancestor that declares it, or null (the standard's <c>lookupNamespaceURI</c>).</summary>
    /// <param name="prefix">the prefix, or null (or empty) for the default namespace</param>
    /// <returns>the namespace, or null when the prefix is not bound</returns>
    public string? LookupNamespaceUri(string? prefix) => LocateNamespace(string.IsNullOrEmpty(prefix) ? null : prefix);

    /// <summary>The prefix bound to a namespace at this node, found on the node's element or the nearest ancestor that declares it, or null (the standard's <c>lookupPrefix</c>).</summary>
    /// <param name="namespaceUri">the namespace; null or empty finds nothing</param>
    /// <returns>the prefix, or null</returns>
    public string? LookupPrefix(string? namespaceUri) => string.IsNullOrEmpty(namespaceUri) ? null : LocatePrefix(namespaceUri);

    /// <summary>Whether a namespace is the default namespace at this node (the standard's <c>isDefaultNamespace</c>).</summary>
    /// <param name="namespaceUri">the namespace; null or empty asks whether there is no default namespace</param>
    /// <returns>true when it is the default</returns>
    public bool IsDefaultNamespace(string? namespaceUri) => LocateNamespace(null) == (string.IsNullOrEmpty(namespaceUri) ? null : namespaceUri);

    private string? LocateNamespace(string? prefix)
    {
        switch (this)
        {
            case Element element:
                if (element.NamespaceURI is { } own && element.Prefix == prefix)
                    return own;

                foreach (var attribute in element.Attributes)
                {
                    if (attribute.NamespaceURI != Namespaces.Xmlns)
                        continue;

                    if ((attribute.Prefix == "xmlns" && attribute.LocalName == prefix) || (prefix is null && attribute.Prefix is null && attribute.LocalName == "xmlns"))
                        return string.IsNullOrEmpty(attribute.Value) ? null : attribute.Value;
                }

                return (ParentNode as Element)?.LocateNamespace(prefix);
            case Document document:
                return document.DocumentElement?.LocateNamespace(prefix);
            case DocumentType or DocumentFragment:
                return null;
            case Attr attribute:
                return attribute.OwnerElement?.LocateNamespace(prefix);
            default:
                return (ParentNode as Element)?.LocateNamespace(prefix);
        }
    }

    private string? LocatePrefix(string namespaceUri)
    {
        switch (this)
        {
            case Element element:
                if (element.NamespaceURI == namespaceUri && element.Prefix is { } own)
                    return own;

                foreach (var attribute in element.Attributes)
                {
                    if (attribute.Prefix == "xmlns" && attribute.Value == namespaceUri)
                        return attribute.LocalName;
                }

                return (ParentNode as Element)?.LocatePrefix(namespaceUri);
            case Document document:
                return document.DocumentElement?.LocatePrefix(namespaceUri);
            case DocumentType or DocumentFragment:
                return null;
            case Attr attribute:
                return attribute.OwnerElement?.LocatePrefix(namespaceUri);
            default:
                return (ParentNode as Element)?.LocatePrefix(namespaceUri);
        }
    }
}
