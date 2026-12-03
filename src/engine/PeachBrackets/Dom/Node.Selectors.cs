using PeachBrackets.Html;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

// A node as the selector engine sees it: the one engine that matches the boxes of a page, an SVG's nodes and (here) the DOM, so that a query the DOM
// answers (querySelector, matches, closest) is answered by the rules the cascade uses.
public abstract partial class Node : ICssDomNode
{
    string? ICssDomNode.TagName => this is Element element ? element.LocalName : null;

    string? ICssDomNode.GetAttribute(string name) => this is Element element ? element.SelectorAttribute(name) : null;

    StringComparison ICssDomNode.NameComparison =>
        this is Element { IsHtmlElement: false } ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    ICssDomNode? ICssDomNode.Parent => ParentNode;

    IReadOnlyList<ICssDomNode> ICssDomNode.Children => ChildNodes;

    // An element answers the index's probes from hashes it keeps (Element.Idents); any other node has no names.
    uint ICssDomNode.TagHash => this is Element element ? element.Idents.TagHash : 0;

    uint ICssDomNode.IdHash => this is Element element ? element.Idents.IdHash : 0;

    uint[] ICssDomNode.ClassHashes => this is Element element ? element.Idents.ClassHashes : [];

    bool ICssDomNode.HasClassHash(uint hash) => this is Element element && element.Idents.HasClass(hash);

    bool ICssDomNode.TryAddAttributeNameHashes(List<uint> hashes)
    {
        if (this is Element element)
            hashes.AddRange(element.Idents.AttributeNameHashes);
        return true;
    }

    bool ICssDomNode.IsRoot => this is Document;

    bool ICssDomNode.IsEmpty => this is Element && IsEmptyForSelectors();

    Dictionary<string, string>? ICssDomNode.CustomProperties
    {
        get => (this as Element)?.CustomProperties;
        set
        {
            if (this is Element element)
            {
                element.CustomProperties = value;
            }
        }
    }

    // Selectors 4 §9.5: an element child, or text that is not white space only, makes an element not empty (comments do not count).
    private bool IsEmptyForSelectors()
    {
        foreach (var child in ChildNodes)
        {
            if (child is Element)
            {
                return false;
            }

            if (child is Text { NodeType: NodeType.Text } text && !PeachBrackets.Html.Utils.HtmlUtils.IsNullOrCollapsibleWhitespace(text.Data))
            {
                return false;
            }
        }

        return true;
    }
}
