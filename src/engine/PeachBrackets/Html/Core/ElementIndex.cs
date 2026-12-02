using PeachBrackets.Html.Dom;
using System.Collections.Generic;

namespace PeachBrackets.Html;

/// <summary>
/// Where the boxes of a document are by the element each was made of: the one table a document asks for a box by element. It is made when asked, for one box tree, and dropped when the tree changes: a script that measures many elements
/// asks for each, and walking the tree to find each costs the size of the page.
/// </summary>
internal sealed class ElementIndex
{
    private CssBox? _root;
    private Dictionary<PeachBrackets.Dom.Element, CssBox>? _byElement;

    /// <summary>Forgets what was indexed; the next question walks the tree again.</summary>
    public void Invalidate()
    {
        _root = null;
        _byElement = null;
    }

    /// <summary>The box that was made of an element, the first when it has several (a split inline, a repeated group); null when the tree has none.</summary>
    /// <param name="root">the box tree the document has now</param>
    /// <param name="element">the element</param>
    public CssBox? BoxOf(CssBox? root, PeachBrackets.Dom.Element element)
    {
        if (root is null)
            return null;

        Retarget(root);
        if (_byElement is null)
        {
            var map = new Dictionary<PeachBrackets.Dom.Element, CssBox>(ReferenceEqualityComparer.Instance);
            IndexElements(root, map);
            _byElement = map;
        }

        return _byElement.TryGetValue(element, out var box) ? box : null;
    }

    // A table belongs to the tree it was made of: another tree (a reload) starts again.
    private void Retarget(CssBox root)
    {
        if (!ReferenceEquals(_root, root))
        {
            _byElement = null;
                _root = root;
        }
    }

    private static void IndexElements(CssBox box, Dictionary<PeachBrackets.Dom.Element, CssBox> map)
    {
        if (box.HtmlTag is { Node: { } element })
            map.TryAdd(element, box);

        if (box.ShadowRoot is { } shadow)
        {
            foreach (var child in shadow.Root.Boxes)
                IndexElements(child, map);
        }

        foreach (var child in box.Boxes)
            IndexElements(child, map);

        if (box is CssBoxMath math)
        {
            foreach (var child in math.ElementBoxes)
                IndexElements(child, map);
        }
    }
}
