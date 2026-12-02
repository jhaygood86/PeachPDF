using PeachBrackets.Dom;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Html.Parse;

/// <summary>
/// Two documents made from the same source have the same elements in the same order, so an element of one is found in the other by walking both together: the
/// way a document that is a copy of another (the twin of a disclosure) names the element a host changed in the first.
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

    /// <summary>Pairs each element of <paramref name="from"/> with the one of <paramref name="to"/> in the same place.</summary>
    /// <param name="from">the document whose elements are named</param>
    /// <param name="to">the other document</param>
    /// <returns>the element of <paramref name="to"/> for each element of <paramref name="from"/>; empty when the two are not of the same shape (a different count, or another name in some place)</returns>
    public static Dictionary<Element, Element> Pair(Node from, Node to)
    {
        var paired = new Dictionary<Element, Element>();
        using var other = InOrder(to).GetEnumerator();
        foreach (var element in InOrder(from))
        {
            if (!other.MoveNext() || !string.Equals(other.Current.LocalName, element.LocalName, StringComparison.Ordinal))
                return [];

            paired[element] = other.Current;
        }

        return other.MoveNext() ? [] : paired;
    }
}
