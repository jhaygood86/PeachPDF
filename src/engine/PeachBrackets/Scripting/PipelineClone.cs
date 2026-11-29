using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;

namespace PeachBrackets.ScriptHosting;

/// <summary>
/// Copies the tree a script changed into the tree the style and layout pipeline works on. The pipeline rebuilds the tree it is given (anonymous and
/// generated boxes, <c>display: contents</c> splicing, resolved state written back onto tags), so what a script holds is never handed to it: the
/// document is the live tree, and this makes the throwaway tree each load is styled from. It is what writing the tree out as HTML and parsing it
/// again used to produce, without the markup: the elements and their attributes, the text with adjacent runs joined, and nothing that is not
/// rendered (comments, processing instructions, the document type).
/// </summary>
internal static class PipelineClone
{
    /// <summary>The document mode the tree's document type gives, as a parser reading it as markup would work it out.</summary>
    public static DocumentMode ModeOf(CssBox root)
    {
        foreach (var child in root.Boxes)
        {
            if (SpecialNode.Of(child) is { } special)
            {
                if (special.Kind == ScriptNodeKind.DocumentType)
                {
                    return HtmlParser.ModeOfDocumentType(
                        special.Name,
                        special.PublicId.Length > 0 ? special.PublicId : null,
                        special.SystemId.Length > 0 ? special.SystemId : null);
                }

                continue;
            }

            if (child.HtmlTag is not null || (child.Text is { } text && !HtmlUtils.IsNullOrCollapsibleWhitespace(text)))
                break;
        }

        return DocumentMode.Quirks;
    }

    /// <summary>Copies the document's tree under a new block root.</summary>
    public static CssBox Clone(CssBox liveRoot, bool canvasSubtrees, Func<CssBox, (double Width, double Height)?>? placeholderSizeOf = null)
    {
        var root = CssBox.CreateBlock();
        root.AdoptedCss = liveRoot.AdoptedCss is { } adopted ? [.. adopted] : null;

        // The boxes are made here, before they belong to a container, so what they need of it is said as the parser says it.
        CssBox.CanvasSubtreesWanted = canvasSubtrees;
        try
        {
            CopyChildren(liveRoot, root, placeholderSizeOf);
        }
        finally
        {
            CssBox.CanvasSubtreesWanted = false;
        }

        return root;
    }

    // Which copy of a node a slot of the copy was given: the one at the same place among the host's children.
    private static void CopyManualAssignments(ShadowRootInfo from, ShadowRootInfo to, CssBox sourceHost, CssBox copyHost)
    {
        if (!from.ManualSlotAssignment || from.ManualAssignments.Count == 0)
            return;

        var slotsFrom = new List<CssBox>();
        var slotsTo = new List<CssBox>();
        ShadowTrees.CollectSlotsOf(from.Root, slotsFrom);
        ShadowTrees.CollectSlotsOf(to.Root, slotsTo);
        foreach (var (slot, nodes) in from.ManualAssignments)
        {
            var slotAt = slotsFrom.IndexOf(slot);
            if (slotAt < 0 || slotAt >= slotsTo.Count)
                continue;

            var copies = new List<CssBox>();
            foreach (var node in nodes)
            {
                var at = sourceHost.Boxes.IndexOf(node);
                if (at >= 0 && at < copyHost.Boxes.Count)
                    copies.Add(copyHost.Boxes[at]);
            }

            to.ManualAssignments[slotsTo[slotAt]] = copies;
        }
    }

    private static void CopyChildren(CssBox source, CssBox target, Func<CssBox, (double Width, double Height)?>? placeholderSizeOf)
    {
        PeachBrackets.Utilities.StackGuard.Ensure();

        CssBox? previousText = null;
        foreach (var child in source.Boxes)
        {
            if (child.HtmlTag is { } tag)
            {
                var attributes = tag.Attributes is null ? null : new Dictionary<string, string>(tag.Attributes, StringComparer.OrdinalIgnoreCase);
                var copy = CssBox.CreateBox(new HtmlTag(tag.Name, tag.IsSingle || (!target.IsWithinForeignContent && HtmlUtils.IsSingleTag(tag.Name.ToLowerInvariant())), attributes), target);
                // Whether it is foreign content follows from where it is put, as it does for a parser: the element a script made says nothing of it (it was
                // made on its own and appended later).
                // A canvas that stands in for an OffscreenCanvas is laid out at the size of its bitmap, whatever its attributes say.
                if (placeholderSizeOf is not null && attributes is not null && string.Equals(tag.Name, "canvas", StringComparison.OrdinalIgnoreCase) && placeholderSizeOf(child) is { } size)
                {
                    attributes["width"] = size.Width.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                    attributes["height"] = size.Height.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                }

                CopyChildren(child, copy, placeholderSizeOf);

                // A shadow tree is not among the host's children; the copy of the host has its own copy of it.
                if (child.ShadowRoot is { } shadow)
                {
                    var shadowCopy = copy.AttachShadowRoot(shadow.Mode);
                    shadowCopy.DelegatesFocus = shadow.DelegatesFocus;
                    shadowCopy.Clonable = shadow.Clonable;
                    shadowCopy.Serializable = shadow.Serializable;
                    shadowCopy.ManualSlotAssignment = shadow.ManualSlotAssignment;
                    shadowCopy.Root.AdoptedCss = shadow.Root.AdoptedCss is { } shadowAdopted ? [.. shadowAdopted] : null;
                    CopyChildren(shadow.Root, shadowCopy.Root, placeholderSizeOf);
                    CopyManualAssignments(shadow, shadowCopy, child, copy);
                }

                previousText = null;
            }
            else if (SpecialNode.Of(child) is not null)
            {
                // Not rendered, and not in the tree a parser would make of the markup it was written as.
            }
            else if (child.Text is { Length: > 0 } text)
            {
                if (previousText is not null)
                {
                    previousText.Text += text;
                }
                else
                {
                    previousText = CssBox.CreateBox(target);
                    previousText.Text = text;
                }
            }
            else if (child.Text is null)
            {
                // A fragment-like box with no tag and no text: its children belong where it is.
                CopyChildren(child, target, placeholderSizeOf);
            }
        }
    }
}
