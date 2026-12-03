using PeachBrackets.Dom;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Html.Parse;

/// <summary>
/// The elements of a document in the order the boxes of a load are in.
/// </summary>
internal static class ElementPairing
{
    /// <summary>The elements under a node in the order the boxes of a load are in: an element, the elements of its shadow tree, then its light children.</summary>
    /// <param name="node">the node whose elements are listed</param>
    /// <param name="includeTemplateContent">whether the elements of a template's content follow the template (as a page that is not scripted lays them out)</param>
    /// <returns>the elements, in document order</returns>
    public static IEnumerable<Element> InOrder(Node node, bool includeTemplateContent = false)
    {
        var light = includeTemplateContent && node is Element { Content: { } content } ? content.ChildNodes : node.ChildNodes;
        var children = node is Element { AttachedShadowRoot: { } shadow } ? [.. shadow.ChildNodes, .. light] : light.ToArray();
        foreach (var child in children)
        {
            if (child is not Element element)
                continue;

            yield return element;
            foreach (var inner in InOrder(element, includeTemplateContent))
                yield return inner;
        }
    }
}
