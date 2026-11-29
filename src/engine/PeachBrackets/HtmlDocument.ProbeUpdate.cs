using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Updates;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PeachBrackets;

public sealed partial class HtmlDocument
{
    // What a script's change to the style attribute of an element may change and still be followed by a layout pass over the boxes that are there: the size, the
    // margins, the padding, where the box is offset to, the border widths and what orders and weighs a flex item. Anything that builds boxes (display, position,
    // float, content...), changes the text a box holds (white-space, text-transform...) or the font is not on the list: the document is loaded again for those.
    private static readonly HashSet<string> ProbeLayoutOnly = [with(StringComparer.OrdinalIgnoreCase),
        "width", "height", "min-width", "min-height", "max-width", "max-height",
        "margin-top", "margin-right", "margin-bottom", "margin-left",
        "padding-top", "padding-right", "padding-bottom", "padding-left",
        "top", "right", "bottom", "left", "z-index",
        "border-top-width", "border-right-width", "border-bottom-width", "border-left-width",
        "flex-grow", "flex-shrink", "flex-basis", "order",
    ];

    /// <summary>
    /// Applies a script's changes to the <c>style</c> attribute of elements to the boxes that are here, and lays the document out again, instead of loading it again
    /// from the tree. It is applied when the rules cannot read the attribute (no selector names <c>style</c> or uses <c>:has()</c>) and every property that comes out
    /// different, in the element and in what inherits from it, is one that only paints or only moves or resizes boxes (see <see cref="ProbeLayoutOnly"/>).
    /// </summary>
    /// <param name="changes">the source ordinal of each element and its new <c>style</c> attribute, null for none</param>
    /// <param name="canvasFactory">makes the canvas the layout measures text on</param>
    /// <returns>whether it was applied; when it was not, the boxes may have been changed and the document is to be loaded again</returns>
    internal async ValueTask<bool> TryApplyStyleAttributeChangesAsync(IReadOnlyList<(int Ordinal, string? Style)> changes, Func<PeachDrawing.Core.Canvas> canvasFactory)
    {
        if (_pages is null || _container.CssData is not { ReadsStyleAttributeOrHas: false })
            return false;

        var restyled = new List<(CssBox Box, Dictionary<CssBox, PeachBrackets.Html.Dom.ComputedStyle> Before)>();
        foreach (var (ordinal, style) in changes)
        {
            if (BoxOfOrdinal(ordinal) is not { HtmlTag: { } tag } box || box.TreeScope is not null || box.HtmlTag.Node is null)
                return false;

            var before = new Dictionary<CssBox, PeachBrackets.Html.Dom.ComputedStyle>();
            if (!CollectStyles(box, before))
                return false;

            if (style is null)
                tag.RemoveAttribute("style");
            else
                tag.SetAttribute("style", style);

            restyled.Add((box, before));
        }

        foreach (var (box, before) in restyled)
        {
            PeachBrackets.Html.Parse.DomParser.RecascadeForState(_container, box);
            foreach (var (each, old) in before)
            {
                foreach (var (property, _, _) in InteractionRestyler.DiffStyles(each, old))
                {
                    if (!InteractionRestyler.IsPaintOnly(property) && !ProbeLayoutOnly.Contains(property))
                        return false;
                }

                each.ResetDerivedStyle();
                InteractionRestyler.InvalidatePaintCaches(each);
            }
        }

        _container.ClipReport.Words.Clear();
        _container.SelectionModel = null;
        _textRuns = null;
        _container.ResetSemanticTree();
        _annotations = null;
        using var canvas = canvasFactory();
        await LayOutAsync(canvas);
        return true;
    }

    // The box and what is under it, with the style each has now. A box that is not a plain element box (a split inline, a shell, a pseudo-element with no tag of its
    // own) makes the in-place restyle give up: it holds a copy of the element's style that the cascade here would not reach.
    private static bool CollectStyles(CssBox box, Dictionary<CssBox, PeachBrackets.Html.Dom.ComputedStyle> into)
    {
        if (into.Count >= 2000 || box.IsInlineBoxSplitByBlock || box.IsDisplayContentsShell || box.IsPseudoElement && box.HtmlTag is not null)
            return false;

        into[box] = box.ComputedStyle;
        foreach (var child in box.Boxes)
        {
            if (!CollectStyles(child, into))
                return false;
        }

        return true;
    }
}
