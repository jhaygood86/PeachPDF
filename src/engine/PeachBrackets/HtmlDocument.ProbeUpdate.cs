using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Updates;
using System;
using System.Collections.Generic;
using System.Linq;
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
    /// Applies what a script changed to the boxes that are here, and lays the document out again, instead of loading it again from the tree. What is changed in an
    /// element's <c>style</c>, <c>class</c> or one of a few other attributes is applied to the style of its boxes (see <see cref="TryRestyleAttributes"/>); when that
    /// cannot be (a change that builds boxes, an attribute the boxes read when they are made), and for a change to the children of an element, the boxes of the block
    /// that holds it are made again from the DOM (see <see cref="RebuildContentsAsync"/>). What neither can follow makes the caller load the document again.
    /// </summary>
    /// <param name="attributes">the elements an attribute of changed, by name; the value is read from the DOM</param>
    /// <param name="contentOwners">the elements whose children changed</param>
    /// <param name="sheetsChanged">whether a <c>style</c> or <c>link</c> element was added, taken out or changed: the style sheets are collected again</param>
    /// <param name="canvasFactory">makes the canvas the layout measures text on</param>
    /// <param name="layOut">whether to lay the document out now; when false the boxes are as the DOM says and the layout is that of before (see <see cref="ProbeLayoutStale"/>)</param>
    /// <returns>whether it was applied; when it was not, the boxes may have been changed and the document is to be loaded again</returns>
    internal async ValueTask<bool> TryApplyChangesAsync(IReadOnlyList<(PeachBrackets.Dom.Element Element, string Name)> attributes, IReadOnlyList<PeachBrackets.Dom.Element> contentOwners,
        bool sheetsChanged, Func<PeachDrawing.Core.Canvas> canvasFactory, bool layOut = true)
    {
        ProbeRefusal = null;
        _sheetsChanged = sheetsChanged;
        if (_pages is null || _container.CssData is not { } cssData)
            return Refuse("the copy has not been laid out");

        _hasMatchable = !ProbeHasOutcomesUnchanged && HasMatchable(cssData, contentOwners.Concat(attributes.Select(each => each.Element)).ToList());
        var remade = new List<PeachBrackets.Dom.Element>();
        if (contentOwners.Count > 0 && !await ApplyContentsAsync(contentOwners, remade, cssData))
            return false;

        // The attributes of the elements that hold the style sheets are what the sheets are collected by.
        foreach (var (element, name) in attributes)
        {
            if (element.IsHtmlElement && element.LocalName is "style" or "link" && BoxOfElement(element) is { HtmlTag: { } sheetTag })
            {
                if (element.GetAttribute(name) is { } sheetValue)
                    sheetTag.SetAttribute(name, sheetValue);
                else
                    sheetTag.RemoveAttribute(name);
            }
        }

        if (sheetsChanged && !await ReloadStyleSheetsAsync())
            return false;

        // What is inside a block that was made again is already as the DOM has it; the block's own box is the one that was kept, and its attributes are still to be applied.
        var live = attributes.Where(each => !remade.Any(block => !ReferenceEquals(block, each.Element) && block.Contains(each.Element)) && !(each.Element.IsHtmlElement && each.Element.LocalName is "style" or "link")).ToList();
        if (live.Count > 0 && !(!cssData.ReadsStyleAttributeOrHas && !_hasMatchable && TryRestyleAttributes(live, cssData)))
        {
            // Not a change the style of the boxes can take: the block around each element is made again from the DOM, which has the attribute.
            var around = new List<PeachBrackets.Dom.Element>();
            foreach (var (element, _) in live)
            {
                if (element.ParentNode is not PeachBrackets.Dom.Element parent)
                    return Refuse($"an attribute of <{element.LocalName}> changed and it has no parent element to remake");

                if (!around.Contains(parent))
                    around.Add(parent);
            }

            if (!await ApplyContentsAsync(around, remade, cssData))
                return false;
        }

        return await FinishAsync(canvasFactory, layOut);
    }

    // The attributes applied to the style of the boxes: the cascade is repeated for the element and what is under it (or under its parent, when a rule uses a sibling
    // combinator), and what comes out different must only paint or only move and resize boxes. Returns false, with the boxes possibly changed, when it cannot.
    private bool TryRestyleAttributes(IReadOnlyList<(PeachBrackets.Dom.Element Element, string Name)> changes, PeachBrackets.Html.CssData cssData)
    {
        var scopes = new List<CssBox>();
        var edits = new List<(HtmlTag Tag, string Name, string? Value)>();
        foreach (var (element, name) in changes)
        {
            var value = element.GetAttribute(name);
            if (BoxOfElement(element) is not { HtmlTag: { } tag } box || box.TreeScope is not null || tag.Node is null || box.IsWithinForeignContent)
                return false;

            var scope = box;
            if (!string.Equals(name, "style", StringComparison.OrdinalIgnoreCase))
            {
                // A class, or an attribute the boxes do not read when they are made (an id, a data or aria attribute, the presentational ones...) on a plain element: the
                // rules that name it are what it changes, and they are the ones the cascade is repeated for.
                if (!string.Equals(name, "class", StringComparison.OrdinalIgnoreCase)
                    && (!IsProbeAttribute(name) || !ProbeContentElements.Contains(tag.Name)))
                    return false;

                if (cssData.ClassChangeReachesBoxes)
                    return false;

                if (cssData.HasSiblingCombinator && (scope = box.ParentBox) is null)
                    return false;
            }

            if (!scopes.Contains(scope))
                scopes.Add(scope);

            edits.Add((tag, name, value));
        }

        // A scope under another one is restyled with it.
        scopes.RemoveAll(scope =>
        {
            for (var ancestor = scope.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if (scopes.Contains(ancestor))
                    return true;
            }

            return false;
        });

        var kept = new Dictionary<CssBox, PeachBrackets.Html.Dom.ComputedStyle>();
        foreach (var scope in scopes)
        {
            if (!CollectStyles(scope, kept))
                return false;
        }

        // Cascading a box again does not redo what the load did to it after the cascade (an inline that holds blocks is made a block, a flex item is blockified), so the
        // cascade is run with the attributes as they were first, and only what differs from that run is the change's doing: a box keeps what it has everywhere else.
        // The old state is the attributes the tags have now: where an edit changes one, the element is matched under the value the tag has (or without it).
        var oldByElement = new Dictionary<PeachBrackets.Dom.Element, Dictionary<string, string?>>();
        foreach (var (tag, name, _) in edits)
        {
            if (!oldByElement.TryGetValue(tag.Node!, out var oldForElement))
                oldByElement[tag.Node!] = oldForElement = [];

            oldForElement[name] = tag.TryGetAttribute(name);
        }

        var baseline = PeachBrackets.Html.Updates.InteractionRestyler.BaselineOf(kept.Keys, () =>
        {
            foreach (var scope in scopes)
                PeachBrackets.Html.Parse.DomParser.RecascadeForState(_container, scope, onElements: true, attributes: oldByElement);
        });

        foreach (var (tag, name, value) in edits)
        {
            if (value is null)
                tag.RemoveAttribute(name);
            else
                tag.SetAttribute(name, value);
        }

        // The new state: the elements are matched under the edits, which are about to be written to the tags (the DOM has them already when a script made them, but not when a host did).
        var editsByElement = new Dictionary<PeachBrackets.Dom.Element, Dictionary<string, string?>>();
        foreach (var (tag, name, value) in edits)
        {
            if (!editsByElement.TryGetValue(tag.Node!, out var forElement))
                editsByElement[tag.Node!] = forElement = [];

            forElement[name] = value;
        }

        foreach (var scope in scopes)
            PeachBrackets.Html.Parse.DomParser.RecascadeForState(_container, scope, onElements: true, attributes: editsByElement);

        return AdoptStyleDelta(kept, baseline);
    }

    // What the cascade made of each box now, against what it made of it under what was before: a box keeps what it has in every area the two runs agree on, and takes the
    // new where they differ. What changed must only paint or only move and resize boxes; the boxes that have it are painted again.
    private bool AdoptStyleDelta(Dictionary<CssBox, PeachBrackets.Html.Dom.ComputedStyle> kept, Dictionary<CssBox, PeachBrackets.Html.Dom.ComputedStyle> baseline)
    {
        var parser = new PeachBrackets.Html.Parse.CssValueParser(_container.RenderContext);
        foreach (var (each, old) in kept)
        {
            var (underOld, underNew) = (baseline[each], each.ComputedStyle);
            var text = !EqualityComparer<PeachBrackets.Html.Dom.TextArea>.Default.Equals(underOld.Text, underNew.Text)
                || !EqualityComparer<PeachBrackets.Html.Dom.TextDecorationArea>.Default.Equals(underOld.TextDecoration, underNew.TextDecoration)
                ? InteractionRestyler.ChangedProperties(each, underOld, underNew)
                : null;

            // A flex or grid item whose content size was pinned by an earlier layout is put back to what the author wrote before the next one: when the change is to what
            // the author wrote, that is the new value, not the one the pin saved.
            var pinned = each.ItemContentSizeEverPinned;
            string? widthUnderOld = null, heightUnderOld = null, widthUnderNew = null, heightUnderNew = null;
            if (pinned)
            {
                each.AdoptComputedStyle(underOld);
                (widthUnderOld, heightUnderOld) = (each.Width, each.Height);
                each.AdoptComputedStyle(underNew);
                (widthUnderNew, heightUnderNew) = (each.Width, each.Height);
            }

            each.AdoptComputedStyle(InteractionRestyler.StateDelta(old, underOld, underNew));
            if (pinned)
            {
                if (!string.Equals(widthUnderOld, widthUnderNew, StringComparison.Ordinal))
                    each.WidthBeforeItemPin = widthUnderNew;

                if (!string.Equals(heightUnderOld, heightUnderNew, StringComparison.Ordinal))
                    each.HeightBeforeItemPin = heightUnderNew;
            }

            if (text is not null)
            {
                foreach (var (name, value) in text)
                {
                    if (value is not null)
                        PeachBrackets.Html.Utils.CssUtils.SetPropertyValue(parser, each, name, value);
                }
            }
        }

        foreach (var (each, old) in kept)
        {
            if (ReferenceEquals(old, each.ComputedStyle))
                continue;

            foreach (var (property, _, _) in InteractionRestyler.DiffStyles(each, old))
            {
                if (!InteractionRestyler.IsPaintOnly(property) && !ProbeLayoutOnly.Contains(property))
                    return Refuse($"'{property}' changed on <{each.HtmlTag?.Name ?? "a box"}>, which builds boxes or changes what they hold");
            }

            each.ResetDerivedStyle();
            InteractionRestyler.InvalidatePaintCaches(each);
        }

        return true;
    }


    // The style sheets are collected again from the tree and every box is styled by them: the cascade is run with the old sheets and with the new, and the boxes take
    // what differs. Refused when the new sheets add other boxes (rules on pseudo-elements that differ) or when what comes out different builds boxes.
    private async ValueTask<bool> ReloadStyleSheetsAsync()
    {
        if (_container.Root is not { } root || _container.CssData is not { } oldData)
            return Refuse("the copy has no style sheets to collect again");

        if (_container.IgnoreAuthorStyleSheets)
            return true;

        if (PeachBrackets.Html.Parse.ShadowTrees.Contains(root))
            return Refuse("the style sheets changed in a document with shadow trees");

        var kept = new Dictionary<CssBox, PeachBrackets.Html.Dom.ComputedStyle>();
        if (!CollectStyles(root, kept, 200_000))
            return Refuse("the style sheets changed and the document has boxes the cascade cannot be repeated for");

        var newData = await new PeachBrackets.Html.Parse.DomParser(_container.CssParser).RecollectStyleSheetsAsync(_container);
        if (!string.Equals(oldData.PseudoElementRulesFingerprint(), newData.PseudoElementRulesFingerprint(), StringComparison.Ordinal))
            return Refuse("the style sheets changed the rules on pseudo-elements");

        var baseline = PeachBrackets.Html.Updates.InteractionRestyler.BaselineOf(kept.Keys, () => PeachBrackets.Html.Parse.DomParser.RecascadeForState(_container, root, onElements: true));

        _container.ReplaceCssData(newData);
        PeachBrackets.Html.Parse.DomParser.RecascadeForState(_container, root, onElements: true);
        return AdoptStyleDelta(kept, baseline);
    }

    /// <summary>Whether the boxes were brought up to date without laying the document out (the read asked only for style): the geometry is that of an earlier layout until <see cref="LayOutProbeAsync"/>.</summary>
    internal bool ProbeLayoutStale { get; private set; }

    /// <summary>Lays the document out when an update left that for later; one layout covers every update since.</summary>
    internal async ValueTask LayOutProbeAsync(Func<PeachDrawing.Core.Canvas> canvasFactory)
    {
        if (!ProbeLayoutStale)
            return;

        using var canvas = canvasFactory();
        await LayOutAsync(canvas);
        ProbeLayoutStale = false;
    }

    private async ValueTask<bool> FinishAsync(Func<PeachDrawing.Core.Canvas> canvasFactory, bool layOut)
    {
        _container.ClipReport.Words.Clear();
        _container.SelectionModel = null;
        _textRuns = null;
        _container.ResetSemanticTree();
        _annotations = null;
        if (!layOut)
        {
            ProbeLayoutStale = true;
            return true;
        }

        using var canvas = canvasFactory();
        await LayOutAsync(canvas);
        ProbeLayoutStale = false;
        return true;
    }

    // The box and what is under it, with the style each has now. A box that is not a plain element box (a split inline, a shell, a pseudo-element with no tag of its
    // own) makes the in-place restyle give up: it holds a copy of the element's style that the cascade here would not reach.
    private static bool CollectStyles(CssBox box, Dictionary<CssBox, PeachBrackets.Html.Dom.ComputedStyle> into, int cap = 2000)
    {
        // A formula holds its elements as source, which the cascade over its boxes does not reach: what is inside it, or under it, is made again from the tree.
        if (into.Count >= cap || box.IsInlineBoxSplitByBlock || box.IsDisplayContentsShell || box is CssBoxMath || box.IsPseudoElement && box.HtmlTag is not null)
            return false;

        into[box] = box.ComputedStyle;
        foreach (var child in box.Boxes)
        {
            if (!CollectStyles(child, into, cap))
                return false;
        }

        return true;
    }
}
