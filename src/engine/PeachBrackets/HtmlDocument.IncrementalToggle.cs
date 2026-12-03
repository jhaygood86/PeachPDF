using PeachBrackets.Html.Dom;
using PeachBrackets.Updates;
using PeachDrawing.Core;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PeachBrackets;

public sealed partial class HtmlDocument
{
    // The box whose contents are made again for a change to the open state of a details: the details itself when no rule reads the state (its contents are all the state
    // changes), the block around it when a rule reaches an element from a details by a sibling or ancestor step (so everything such a rule can reach is made again with
    // its styles), and the <html> element's when a rule uses :has() (the element that has it can be anywhere above).
    private static CssBox ScopeOwnerOfOpenChange(CssBox details, PeachBrackets.Html.CssData cssData)
    {
        if ((!cssData.ReadsOpenState || !cssData.OpenStateReachesBeyondSubtree) && !cssData.ReadsStyleAttributeOrHas && cssData.HasSubjectTags is null && cssData.HasCompounds.Count == 0)
            return details;

        var widest = cssData.ReadsStyleAttributeOrHas || cssData.HasSubjectTags is not null || cssData.HasCompounds.Count > 0;
        CssBox? owner = null;
        for (var box = details.ParentBox; box is not null; box = box.ParentBox)
        {
            if (box.HtmlTag?.Node is not null && box.GetType() == typeof(CssBox) && !box.IsInline && !box.IsPseudoElement && !box.IsDisplayContentsShell)
            {
                owner = box;
                if (!widest)
                    return box;
            }
        }

        return owner ?? details;
    }

    // Makes the boxes under a block again from the DOM with the host's changes on them.
    private async ValueTask RebuildBlockAsync(CssBox owner)
    {
        _container.AttributeOverrides = AttributeOverridesForReload();

        // The shells of what was under the owner are no longer in the tree.
        var shells = new HashSet<CssBox>();
        CollectShells(owner, shells);
        _container.DisplayContentsShells.RemoveAll(shells.Contains);

        PeachBrackets.Dom.Element.MatchingOverrides = _container.AttributeOverrides;
        try
        {
            await new PeachBrackets.Html.Parse.DomParser(_container.CssParser).RebuildContentsAsync(_container, owner);
        }
        finally
        {
            PeachBrackets.Dom.Element.MatchingOverrides = null;
        }

        _index.Invalidate();
        _container.ClipReport.Words.Clear();
        _container.SelectionModel = null;
        _container.HighlightLayers = [];
        _textRuns = null;
        _container.ResetSemanticTree();
        _annotations = null;

        static void CollectShells(CssBox owner, HashSet<CssBox> into)
        {
            foreach (var child in owner.Boxes)
            {
                if (child.IsDisplayContentsShell)
                    into.Add(child);

                CollectShells(child, into);
            }
        }
    }

    /// <summary>The document with some details in the other state, laid out as far as the last of them reaches; <see cref="EndScratchToggleAsync"/> puts it back.</summary>
    internal sealed class ScratchToggle
    {
        internal required IReadOnlyList<(DocumentElement Element, bool WasOpen, Dictionary<string, string?>? FormChanges)> Changes { get; init; }

        internal required IReadOnlyList<CssBox> Owners { get; init; }

        /// <summary>What the layout kept to be put back; null for a document whose whole layout is run again (its layout depends on more than the passes before the change).</summary>
        internal required PeachBrackets.Html.HtmlContainerInt.ScratchLayoutState? Layout { get; init; }

        internal required IReadOnlyList<PageDisclosure>? Disclosures { get; init; }
    }

    // The place of a box in document order, as the index of each box on the way down from the root.
    private static List<int> OrderPath(CssBox box)
    {
        var path = new List<int>();
        for (var each = box; each.ParentBox is { } parent; each = parent)
            path.Insert(0, parent.Boxes.IndexOf(each));

        return path;
    }

    private static int CompareOrder(CssBox a, CssBox b)
    {
        var (left, right) = (OrderPath(a), OrderPath(b));
        for (var i = 0; i < Math.Min(left.Count, right.Count); i++)
        {
            if (left[i] != right[i])
                return left[i].CompareTo(right[i]);
        }

        return left.Count.CompareTo(right.Count);
    }

    /// <summary>
    /// Puts the details in the other state and lays the document out again from the pass before the first of them, only as far as the last of them reaches: the pages up to there are
    /// the pages of the document with them in that state, and the ones after are not laid out (they are as they were, and not to be read). A document whose layout depends on more than
    /// the passes before the change (footnotes, page floats, <c>target-counter(page)</c>, a screen layout) is laid out whole. <see cref="EndScratchToggleAsync"/> puts it back.
    /// </summary>
    internal async ValueTask<ScratchToggle> BeginScratchToggleAsync(IReadOnlyList<(DocumentElement Element, bool Open)> toggles, Canvas measuringCanvas)
    {
        if (toggles.Count == 0 || _container.CssData is not { } cssData || _container.Root is null)
            throw new InvalidOperationException("The document has no details to put in another state.");

        var changes = new List<(DocumentElement, bool, Dictionary<string, string?>?)>();
        foreach (var (element, _) in toggles)
        {
            if (element.Box.HtmlTag is not { Node: { } node } tag)
                throw new InvalidOperationException("The element is not of this document.");

            changes.Add((element, tag.HasAttribute("open"), _formChanges.TryGetValue(node, out var held) ? new Dictionary<string, string?>(held, StringComparer.OrdinalIgnoreCase) : null));
        }

        // The block each change is made again under: what is in the block of another change is made again with it.
        var owners = new List<CssBox>();
        foreach (var (element, _) in toggles)
        {
            var owner = ScopeOwnerOfOpenChange(element.Box, cssData);
            if (!owners.Contains(owner))
                owners.Add(owner);
        }

        owners.RemoveAll(owner =>
        {
            for (var ancestor = owner.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if (owners.Contains(ancestor))
                    return true;
            }

            return false;
        });
        owners.Sort(CompareOrder);

        var disclosures = _disclosures;
        foreach (var (element, open) in toggles)
            SetControlAttribute(element.Box, "open", open ? string.Empty : null);

        await RebuildOwnersAsync(owners);

        // The layout has done what it is for once the next pass begins after the last block that changed.
        var last = owners[^1];
        var layout = await _container.BeginScratchLayoutAsync(owners[0], measuringCanvas, (_, next) => PeachBrackets.Html.HtmlContainerInt.BeginsAfter(next, last, betweenBlocks: true));
        if (layout is null)
        {
            // A layout that depends on more than the passes before the change (footnotes and page floats reserve room on the pages they are on, target-counter(page) reads where
            // the targets ended up) is laid out whole: the same layout the document had when it was loaded, over the boxes with the change in them.
            await _container.PerformLayout(measuringCanvas);
        }
        else
        {
            // The styles were made with the sizes of the size containers the layout before had, which the toggle can change (a container that was hidden, one that is now laid out): as the
            // load does, they are made again with the sizes found and the layout is run again until the sizes stop changing.
            for (var attempt = 0; attempt < 3 && !_container.ScratchContainerSizesConverged(adopt: true); attempt++)
            {
                await RebuildOwnersAsync(owners);
                await _container.RelayoutScratchAsync(layout, measuringCanvas);
            }
        }

        RefreshPagesAfterLayout();
        _disclosures = disclosures;
        return new ScratchToggle { Changes = changes, Owners = owners, Layout = layout, Disclosures = disclosures };
    }

    private void RestoreOpenState(IReadOnlyList<(DocumentElement Element, bool WasOpen, Dictionary<string, string?>? FormChanges)> changes)
    {
        foreach (var (element, wasOpen, formChanges) in changes)
        {
            var tag = element.Box.HtmlTag!;
            if (wasOpen) tag.SetAttribute("open", string.Empty);
            else tag.RemoveAttribute("open");

            if (tag.Node is { } node)
            {
                if (formChanges is null) _formChanges.Remove(node);
                else _formChanges[node] = formChanges;
            }
        }

        _container.AttributeOverrides = AttributeOverridesForReload();
    }

    /// <summary>Puts the document back as it was before <see cref="BeginScratchToggleAsync"/>.</summary>
    internal async ValueTask EndScratchToggleAsync(ScratchToggle toggle, Canvas measuringCanvas)
    {
        RestoreOpenState(toggle.Changes);
        if (toggle.Layout is { } layout)
        {
            _container.RestoreScratchContainerSizes(layout);
            await RebuildOwnersAsync(toggle.Owners);
            await _container.RestoreScratchLayoutAsync(layout, measuringCanvas);
        }
        else
        {
            await RebuildOwnersAsync(toggle.Owners);
            await _container.PerformLayout(measuringCanvas);
        }

        RefreshPagesAfterLayout();
        _disclosures = toggle.Disclosures;
    }

    private async ValueTask RebuildOwnersAsync(IReadOnlyList<CssBox> owners)
    {
        foreach (var owner in owners)
            await RebuildBlockAsync(owner);
    }
}
