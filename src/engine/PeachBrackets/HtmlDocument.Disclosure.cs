using PeachBrackets.Updates;
﻿using PeachBrackets.Annotations;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Fragments;
using PeachBrackets.Html.Handlers;
using PeachBrackets.Html.Utils;
using PeachDrawing.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace PeachBrackets;

public sealed partial class HtmlDocument
{
    // What the page would look like if a reader changed some <details>, for a format that can show that when the reader does: the document itself is put in that state
    // (HtmlDocument.IncrementalToggle.cs), laid out as far as it needs to be, drawn from, and put back. There is no second document.
    private List<PeachBrackets.Dom.Element> _closedDetails = [];
    private IReadOnlyList<PageDisclosure>? _disclosures;

    // What a state is for: every closed details opened at once (this key), or one open leaf (its element) closed.
    private static readonly object AllClosedOpened = new();

    // Each open details offered for collapsing costs a layout of the part of the document it changes.
    private const int MaxCollapsibleDetails = 16;

    /// <summary>
    /// The <c>&lt;details&gt;</c> elements of the laid-out pages that a reader of the pages can open or close, each with where its summary is on
    /// its page and the content to show over the page when the reader changes it (<see cref="PaintDisclosureAsync"/>), so a format with a reader
    /// that can do that (a PDF with interactive forms) can offer to. Nothing moves: the content lies over what follows the summary.
    /// </summary>
    /// <remarks>
    /// A closed <c>details</c> is offered to be opened. An open one is offered to be collapsed when it sits on one page and holds no other
    /// <c>details</c>, up to a small number per document. A <c>details</c> inside a closed one is not listed (it is not there to click), nor is one
    /// with no content, one the layout gave no room, or one in a document built from a <see cref="PeachBrackets.Building.DeclarativePage"/>.
    /// </remarks>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text; nothing is drawn on it</param>
    /// <returns>the <c>details</c> that can be toggled: the open ones, then the closed ones, each in document order</returns>
    /// <exception cref="ArgumentNullException"><paramref name="measuringCanvas"/> is null</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public ValueTask<IReadOnlyList<PageDisclosure>> GetDisclosuresAsync(Canvas measuringCanvas)
    {
        ArgumentNullException.ThrowIfNull(measuringCanvas);
        return ListDisclosuresAsync(measuringCanvas, null);
    }

    /// <summary>
    /// <see cref="GetDisclosuresAsync"/> that hands each disclosure to <paramref name="visit"/> as soon as it is known, in the order of the list, with the document in the state the
    /// disclosure's content is of: <see cref="PaintDisclosureAsync"/> and <see cref="PaintDisclosureHeadingAsync"/> called from <paramref name="visit"/> lay nothing out, and the
    /// disclosures of one state share the one layout. A caller that lists the disclosures and then draws each (a PDF writer) does the work once, not twice.
    /// </summary>
    /// <remarks>While <paramref name="visit"/> runs the document is in a state it is not in otherwise: it must only draw the disclosure it is given.</remarks>
    /// <param name="measuringCanvas">a canvas made by the same render context, used to measure text; nothing is drawn on it</param>
    /// <param name="visit">called for each disclosure of the list</param>
    /// <returns>the list <see cref="GetDisclosuresAsync"/> returns, once <paramref name="visit"/> has been called for each and the document is as it was</returns>
    /// <exception cref="ArgumentNullException">an argument is null</exception>
    /// <exception cref="InvalidOperationException">the document has not been laid out</exception>
    public ValueTask<IReadOnlyList<PageDisclosure>> VisitDisclosuresAsync(Canvas measuringCanvas, Func<PageDisclosure, ValueTask> visit)
    {
        ArgumentNullException.ThrowIfNull(measuringCanvas);
        ArgumentNullException.ThrowIfNull(visit);
        return ListDisclosuresAsync(measuringCanvas, visit);
    }

    private async ValueTask<IReadOnlyList<PageDisclosure>> ListDisclosuresAsync(Canvas measuringCanvas, Func<PageDisclosure, ValueTask>? visit)
    {
        _ = Pages;
        if (_disclosures is not null)
        {
            if (visit is not null)
                await VisitListedAsync(_disclosures, measuringCanvas, visit);

            return _disclosures;
        }

        if (_source is null || _options is null || _container.Root is not { } root || _container.FragmentTree?.Fragmentainers is not { } baseFragmentainers)
            return _disclosures = [];

        var closed = new List<CssBox>();
        CollectClosedDetails(root, closed);
        var open = new List<CssBox>();
        CollectOpenLeafDetails(root, open);
        if (closed.Count == 0 && open.Count == 0)
            return _disclosures = [];

        // Everything read of the page as it is now, before the document is put in another state: where each details is, how tall each page is, what each is called.
        var here = PlaceBoxes(this);
        var baseSheetHeights = Pages.Select(page => page.HeightPoints).ToArray();
        var names = new Dictionary<CssBox, string?>();
        foreach (var box in closed.Concat(open.Take(MaxCollapsibleDetails)))
            names[box] = NameOf(box);

        var found = new List<PageDisclosure>();
        var collapsible = new List<PageDisclosure>();
        var wasHolding = _holding;
        _holding = true;
        try
        {
            // An open details collapses to what the page is with it closed: its heading, and the rest of the page as the closed layout has it. The collapsed ones come first in the
            // list: widgets later in it are drawn over the earlier ones and the content a reader opens must cover the page the collapsed ones show.
            foreach (var box in open.Take(MaxCollapsibleDetails))
            {
                var element = box.HtmlTag!.Node!;
                if (!here.TryGetValue(element, out var openOn) || !openOn.OnePage)
                    continue;

                var closedState = await PlaceInStateAsync([(Wrap(box), false)], element, measuringCanvas);
                try
                {
                    if (!closedState.Placed.TryGetValue(element, out var closedOn) || closedOn.PageIndex != openOn.PageIndex)
                        continue;

                    var geometry = baseFragmentainers[openOn.PageIndex].Geometry;
                    var left = geometry.ContentLeftPt;
                    var right = geometry.SheetWidthPt - (geometry.MarginRightPt + geometry.BorderRightPt + geometry.PaddingRightPt);
                    var bottom = geometry.SheetHeightPt - (geometry.MarginBottomPt + geometry.BorderBottomPt + geometry.PaddingBottomPt);
                    var toggle = new Rect(openOn.Bounds.X, openOn.Bounds.Y, openOn.Bounds.Width, closedOn.Bounds.Height);
                    var bodyHeight = bottom - toggle.Bottom;
                    if (toggle.Width <= 0 || toggle.Height <= 0 || bodyHeight <= 1 || right <= left)
                        continue;

                    var disclosure = new PageDisclosure
                    {
                        PageIndex = openOn.PageIndex,
                        InitiallyOpen = true,
                        ToggleBounds = toggle,
                        ContentBounds = new Rect(left, toggle.Bottom, right - left, bodyHeight),
                        AccessibleName = names[box],
                        StateKey = element,
                        StatePageIndex = closedOn.PageIndex,
                        Source = new Rect(left, closedOn.Bounds.Bottom, right - left, bodyHeight),
                        HeadingSource = closedOn.Bounds,
                    };

                    collapsible.Add(disclosure);
                    await VisitHeldAsync(disclosure, visit);
                }
                finally
                {
                    await ReleaseHeldStateAsync(measuringCanvas);
                }
            }

            if (closed.Count > 0)
            {
                _closedDetails = [.. closed.Select(box => box.HtmlTag!.Node!)];
                var opened = await PlaceInStateAsync([.. closed.Select(box => (Wrap(box), true))], AllClosedOpened, measuringCanvas);
                try
                {
                    var there = opened.Placed;
                    foreach (var box in closed)
                    {
                        var element = box.HtmlTag!.Node!;
                        if (!here.TryGetValue(element, out var summaryOn) || !there.TryGetValue(element, out var openOn))
                            continue;

                        // The details box itself is where a reader clicks and where the content goes; the other state's is how far down it would reach.
                        var toggle = summaryOn.Bounds;
                        var sheetHeight = baseSheetHeights[summaryOn.PageIndex];
                        var openSheetHeight = opened.SheetHeights[openOn.PageIndex];
                        var height = Math.Min(Math.Min(openOn.Bounds.Height, sheetHeight - toggle.Y), openSheetHeight - openOn.Bounds.Y);
                        if (toggle.Width <= 0 || toggle.Height <= 0 || height <= toggle.Height + 0.5)
                            continue;

                        var disclosure = new PageDisclosure
                        {
                            PageIndex = summaryOn.PageIndex,
                            ToggleBounds = toggle,
                            ContentBounds = new Rect(toggle.X, toggle.Y, toggle.Width, height),
                            AccessibleName = names[box],
                            StateKey = AllClosedOpened,
                            StatePageIndex = openOn.PageIndex,
                            Source = new Rect(openOn.Bounds.X, openOn.Bounds.Y, toggle.Width, height),
                        };

                        found.Add(disclosure);
                        await VisitHeldAsync(disclosure, visit);
                    }
                }
                finally
                {
                    await ReleaseHeldStateAsync(measuringCanvas);
                }
            }
        }
        finally
        {
            _holding = wasHolding;
            _visiting = null;
        }

        return _disclosures = [.. collapsible, .. found];
    }

    // The disclosure is handed to the visitor while the document is in its state (held by PlaceInStateAsync), which is what draws it.
    private async ValueTask VisitHeldAsync(PageDisclosure disclosure, Func<PageDisclosure, ValueTask>? visit)
    {
        if (visit is null)
            return;

        _visiting = disclosure;
        await visit(disclosure);
    }

    // Visits disclosures that were listed before: each state is laid out once for all the disclosures of it.
    private async ValueTask VisitListedAsync(IReadOnlyList<PageDisclosure> listed, Canvas measuringCanvas, Func<PageDisclosure, ValueTask> visit)
    {
        var wasHolding = _holding;
        _holding = true;
        try
        {
            foreach (var disclosure in listed)
                await visit(disclosure);
        }
        finally
        {
            _holding = wasHolding;
            if (!wasHolding)
                await ReleaseHeldStateAsync(measuringCanvas);
        }
    }

    private PageDisclosure? _visiting;

    private string? NameOf(CssBox box) => GetAccessibilityTree().NodeFor(box)?.Name is { Length: > 0 } name ? name : null;

    /// <summary>
    /// Draws the content of a <see cref="PageDisclosure"/> that a reader shows over the page: for a closed <c>details</c> its opened state (the
    /// element, its summary and what it holds, with the page's background behind them); for one that starts open
    /// (<see cref="PageDisclosure.InitiallyOpen"/>) the rest of the page as it is with the <c>details</c> closed.
    /// </summary>
    /// <param name="disclosure">a value from <see cref="GetDisclosuresAsync"/> of this document</param>
    /// <param name="canvas">a canvas the size of <see cref="PageDisclosure.ContentBounds"/> in layout units, origin at its top-left corner</param>
    /// <returns>a task that completes when it is drawn</returns>
    /// <exception cref="ArgumentNullException">an argument is null</exception>
    /// <exception cref="InvalidOperationException"><paramref name="disclosure"/> is not from this document</exception>
    public ValueTask PaintDisclosureAsync(PageDisclosure disclosure, Canvas canvas)
    {
        ArgumentNullException.ThrowIfNull(disclosure);
        return PaintInStateAsync(disclosure, disclosure.Source, canvas);
    }

    /// <summary>
    /// Draws the heading of a <see cref="PageDisclosure"/> that starts open as it looks once it is closed (the <c>details</c> element with only its
    /// summary), to cover the open one.
    /// </summary>
    /// <param name="disclosure">a value from <see cref="GetDisclosuresAsync"/> of this document with <see cref="PageDisclosure.InitiallyOpen"/> set</param>
    /// <param name="canvas">a canvas the size of <see cref="PageDisclosure.ToggleBounds"/> in layout units, origin at its top-left corner</param>
    /// <returns>a task that completes when it is drawn</returns>
    /// <exception cref="ArgumentNullException">an argument is null</exception>
    /// <exception cref="InvalidOperationException"><paramref name="disclosure"/> is not from this document or does not start open</exception>
    public ValueTask PaintDisclosureHeadingAsync(PageDisclosure disclosure, Canvas canvas)
    {
        ArgumentNullException.ThrowIfNull(disclosure);
        if (!disclosure.InitiallyOpen)
            throw new InvalidOperationException("Only a disclosure that starts open has a heading to draw.");

        return PaintInStateAsync(disclosure, disclosure.HeadingSource, canvas);
    }

    private async ValueTask PaintInStateAsync(PageDisclosure disclosure, Rect source, Canvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (!ReferenceEquals(disclosure, _visiting) && (_disclosures is null || !_disclosures.Contains(disclosure)))
            throw new InvalidOperationException("The disclosure is not one of this document's.");

        // The document is put in the state the content is of, laid out as far as the details reach, painted, and put back. Inside VisitDisclosuresAsync it is put back
        // when a paint of another state comes, or when the scope ends, so the paints of one state share the layout.
        if (_held is not null && !ReferenceEquals(_heldKey, disclosure.StateKey))
            await ReleaseHeldStateAsync(canvas);

        if (_held is null)
        {
            var toggles = ReferenceEquals(disclosure.StateKey, AllClosedOpened)
                ? _closedDetails.Select(element => (Wrap(BoxOfElement(element)!), true)).ToList()
                : [(Wrap(BoxOfElement((PeachBrackets.Dom.Element)disclosure.StateKey)!), false)];
            _held = await BeginScratchToggleAsync(toggles, canvas);
            _heldKey = disclosure.StateKey;
        }

        var scale = _unitsPerPoint;

        // Paper is white; the page's own background, if it has one, is drawn over it.
        canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.White), 0, 0, source.Width * scale, source.Height * scale);
        canvas.PushTransform(Matrix3x2.CreateTranslation((float)(-source.X * scale), (float)(-source.Y * scale)));
        try
        {
            await PaintPageRegionAsync(disclosure.StatePageIndex, canvas, source);
        }
        finally
        {
            canvas.PopTransform();
            if (!_holding)
                await ReleaseHeldStateAsync(canvas);
        }
    }

    private ScratchToggle? _held;
    private object? _heldKey;

    private bool _holding;

    private async ValueTask ReleaseHeldStateAsync(Canvas measuringCanvas)
    {
        if (_held is not { } held)
            return;

        _held = null;
        _heldKey = null;
        await EndScratchToggleAsync(held, measuringCanvas);
    }

    // Puts the document in a state, held until ReleaseHeldStateAsync, and says where each details box is and how tall each page is.
    private async ValueTask<(Dictionary<PeachBrackets.Dom.Element, Placed> Placed, double[] SheetHeights)> PlaceInStateAsync(IReadOnlyList<(DocumentElement Element, bool Open)> toggles, object key, Canvas measuringCanvas)
    {
        _held = await BeginScratchToggleAsync(toggles, measuringCanvas);
        _heldKey = key;
        return (PlaceBoxes(this), [.. Pages.Select(page => page.HeightPoints)]);
    }

    // The closed details that are on a page: not inside the content of another closed one, which is not laid out.
    private static void CollectClosedDetails(CssBox box, List<CssBox> into)
    {
        if (box.HtmlTag is { Node: not null } tag && tag.Name.Equals("details", StringComparison.OrdinalIgnoreCase) && !tag.HasAttribute("open"))
        {
            into.Add(box);
            return;
        }

        foreach (var child in box.Boxes)
            CollectClosedDetails(child, into);
    }

    // The open details that hold no other details and are not inside one: the ones whose collapsed page is simple.
    private static void CollectOpenLeafDetails(CssBox box, List<CssBox> into)
    {
        if (box.HtmlTag is { Node: not null } tag && tag.Name.Equals("details", StringComparison.OrdinalIgnoreCase))
        {
            if (tag.HasAttribute("open") && !ContainsDetails(box))
                into.Add(box);

            return;
        }

        foreach (var child in box.Boxes)
            CollectOpenLeafDetails(child, into);
    }

    private static bool ContainsDetails(CssBox box)
    {
        foreach (var child in box.Boxes)
        {
            if ((child.HtmlTag is { } tag && tag.Name.Equals("details", StringComparison.OrdinalIgnoreCase)) || ContainsDetails(child))
                return true;
        }

        return false;
    }

    private readonly record struct Placed(int PageIndex, Rect Bounds, bool OnePage);

    // Where each details element is: the page of its first box and the box in points from that page's top-left corner.
    private static Dictionary<PeachBrackets.Dom.Element, Placed> PlaceBoxes(HtmlDocument document)
    {
        var placed = new Dictionary<PeachBrackets.Dom.Element, Placed>();
        var container = document._container;
        if (container.Root is not { } root || container.FragmentTree?.Fragmentainers is not { } fragmentainers)
            return placed;

        var ppp = document._unitsPerPoint;
        var (slotToPage, _) = PageAnchorResolver.BuildSlotToPageMap(fragmentainers);

        void Walk(CssBox box)
        {
            if (box.HtmlTag is { Node: { } element } tag && tag.Name.Equals("details", StringComparison.OrdinalIgnoreCase)
                && box.DerivedStyle.ActualDisplay != PeachBrackets.Css.Keywords.None)
            {
                var pixelRect = CommonUtils.GetFirstValueOrDefault(box.Rectangles, box.Bounds);
                var slot = Math.Max(container.PageIndexOf(pixelRect.Top), 0);
                if (slotToPage.TryGetValue(slot, out var pageIndex) && pixelRect.Width > 0 && pixelRect.Height > 0)
                {
                    // Read off the fragmentainer itself, as the links and the form controls are, so this cannot disagree with what was painted.
                    var geometry = fragmentainers[pageIndex].Geometry;
                    var top = geometry.ContentTopPt + ((pixelRect.Top - container.PageTopOf(slot)) / ppp);
                    var left = geometry.ContentLeftPt + ((pixelRect.Left - container.MarginLeft) / ppp);
                    var onePage = container.PageIndexOf(pixelRect.Bottom - 1) == slot;
                    placed.TryAdd(element, new Placed(pageIndex, new Rect(left, top, pixelRect.Width / ppp, pixelRect.Height / ppp), onePage));
                }
            }

            foreach (var child in box.Boxes)
                Walk(child);
        }

        Walk(root);
        return placed;
    }
}

/// <summary>
/// A <c>&lt;details&gt;</c> of a laid-out page that a reader of the pages can open or close (<see cref="HtmlDocument.GetDisclosuresAsync"/>).
/// Geometry is in points from the page's top-left corner with y down, as <see cref="PageLink"/>'s is.
/// </summary>
public sealed class PageDisclosure
{
    /// <summary>The zero-based index of the page the <c>details</c> is on.</summary>
    public required int PageIndex { get; init; }

    /// <summary>
    /// What a reader clicks to change it: for a closed <c>details</c>, the element's box; for one that starts open, its box as it is when closed
    /// (the summary and what is around it), at the top of the open one.
    /// </summary>
    public required Rect ToggleBounds { get; init; }

    /// <summary>
    /// Where the content a reader shows covers the page. For a closed <c>details</c>: the same corner as <see cref="ToggleBounds"/>, as wide, and as
    /// tall as the opened <c>details</c> is (down to the bottom of the page). For one that starts open: the rest of the page's content area below
    /// <see cref="ToggleBounds"/>.
    /// </summary>
    public required Rect ContentBounds { get; init; }

    /// <summary>What the <c>details</c> is called to someone who cannot see it, or null when it has no name.</summary>
    public string? AccessibleName { get; init; }

    /// <summary>
    /// Whether the <c>details</c> starts open: it is drawn open on the page, and <see cref="ContentBounds"/> and the heading
    /// (<see cref="HtmlDocument.PaintDisclosureHeadingAsync"/>) are what a reader shows over it to collapse it, the page as the closed layout has it.
    /// </summary>
    public bool InitiallyOpen { get; init; }

    internal object StateKey { get; init; } = null!;

    internal int StatePageIndex { get; init; }

    internal Rect Source { get; init; }

    internal Rect HeadingSource { get; init; }
}
