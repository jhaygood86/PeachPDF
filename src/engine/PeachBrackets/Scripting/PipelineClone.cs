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
    public static CssBox Clone(CssBox liveRoot)
    {
        var root = CssBox.CreateBlock();
        CopyChildren(liveRoot, root);
        return root;
    }

    private static void CopyChildren(CssBox source, CssBox target)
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
                CopyChildren(child, copy);

                // A shadow tree is not among the host's children; the copy of the host has its own copy of it.
                if (child.ShadowRoot is { } shadow)
                {
                    var shadowCopy = copy.AttachShadowRoot(shadow.Mode);
                    shadowCopy.DelegatesFocus = shadow.DelegatesFocus;
                    shadowCopy.Clonable = shadow.Clonable;
                    shadowCopy.Serializable = shadow.Serializable;
                    shadowCopy.ManualSlotAssignment = shadow.ManualSlotAssignment;
                    CopyChildren(shadow.Root, shadowCopy.Root);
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
                CopyChildren(child, target);
            }
        }
    }
}
