using System;
using System.Collections.Generic;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// A box with no element (the root of the boxes, a block layout wrapped around inline content) as the selector engine sees it: a node with no name and no attributes, in the place the box has among the
    /// elements. A rule whose subject names no element (a bare <c>::first-line</c> or <c>::selection</c>) reaches it, and the rules that name an ancestor find the element or pseudo-element above it.
    /// </summary>
    internal sealed class AnonymousBoxNode(ICssDomNode? parent, ShadowRootInfo? treeScope, bool isRoot) : ICssDomNode
    {
        /// <summary>The nearest of the boxes above <paramref name="box"/> that is an element's or a pseudo-element's, as the node the selector engine matches it as; null when there is none.</summary>
        internal static ICssDomNode? SelectorParentOf(CssBox box)
        {
            for (var ancestor = box.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if (ancestor.IsPseudoElement && ancestor.PseudoSource is { } pseudo)
                    return pseudo;

                if (ancestor.HtmlTag?.Node is { } element)
                    return element;
            }

            return null;
        }

        /// <summary>The node that stands for <paramref name="box"/>, which has no element.</summary>
        internal static AnonymousBoxNode For(CssBox box) => new(SelectorParentOf(box), box.TreeScope, box.IsRoot);

        /// <summary>The shadow tree the box is in, whose style sheet matches it.</summary>
        internal ShadowRootInfo? TreeScope { get; } = treeScope;

        string? ICssDomNode.TagName => null;

        string? ICssDomNode.GetAttribute(string name) => null;

        StringComparison ICssDomNode.NameComparison => StringComparison.OrdinalIgnoreCase;

        ICssDomNode? ICssDomNode.Parent => parent;

        IReadOnlyList<ICssDomNode> ICssDomNode.Children => [];

        bool ICssDomNode.IsRoot => isRoot;

        bool ICssDomNode.IsEmpty => false;

        uint ICssDomNode.TagHash => 0;

        uint ICssDomNode.IdHash => 0;

        bool ICssDomNode.HasClassHash(uint hash) => false;

        uint[] ICssDomNode.ClassHashes => [];

        bool ICssDomNode.TryAddAttributeNameHashes(List<uint> hashes) => true;

        Dictionary<string, string>? ICssDomNode.CustomProperties { get; set; }
    }
}
