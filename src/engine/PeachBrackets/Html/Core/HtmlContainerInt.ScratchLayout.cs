using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Fragmentation;
using PeachBrackets.Html.Utils;
using PeachDrawing.Core;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PeachBrackets.Html
{
    // A layout that is resumed from the pass before a changed box, runs only as far as what it is for needs, and is later put back by laying the same boxes out again from
    // the same place until it arrives at a pass the layout before also entered (and so at a place where nothing after it has changed). What follows is only the layout of the
    // passes in between: every box after them keeps the geometry it has, and the passes recorded for them are the ones the layout before recorded.
    internal sealed partial class HtmlContainerInt
    {
        private Func<int, BreakToken, bool>? _stopAfterPass;
        private bool _layoutTruncated;
        private BreakToken? _truncatedAt;

        /// <summary>What a scratch layout keeps of the layout it replaced, to put back.</summary>
        internal sealed class ScratchLayoutState
        {
            internal required List<(int Slot, BreakToken? Token)> Entries { get; init; }

            internal required int EntryIndex { get; init; }

            internal required int Slot { get; init; }

            internal required BreakToken? Token { get; init; }

            internal required CssBox Changed { get; init; }

            internal required List<(CssBox Box, double ActualBottom)> AncestorBottoms { get; init; }

            internal required Size ActualSize { get; init; }

            internal required object Frozen { get; init; }

            /// <summary>Where the scratch layout stopped: every box before it was laid out again, and has to be again to be put back.</summary>
            internal BreakToken? StoppedAt { get; set; }

            internal required Func<int, BreakToken, bool> StopAfter { get; init; }

            internal required ContainerQuerySizes? ContainerSizes { get; init; }

            internal required bool HadSizeContainers { get; init; }

            /// <summary>The <c>page</c> registrations of the boxes the layout had not reached, which the scratch layout took out of the document and the restore gives back.</summary>
            internal List<(CssBox Box, NamedPageElement Element)> NamedPages { get; set; } = [];

            /// <summary>The slots the boxes after the record had reserved as blank (a directional break that stepped over them), and the one after the last box.</summary>
            internal List<(CssBox Owner, int Slot)> BlankSlots { get; set; } = [];

            internal int? TrailingBlankSlot { get; set; }
        }

        /// <summary>Where the last scratch layout stopped: the record the first pass it did not run would have been entered with, or null when it ran to the end.</summary>
        internal BreakToken? ScratchStoppedAt => _layoutTruncated ? _truncatedAt : null;

        /// <summary>
        /// <see cref="TryResumeLayoutAt"/> that stops after the pass for which <paramref name="stopAfter"/> says so, and keeps what it needs to put the layout back
        /// (<see cref="RestoreScratchLayoutAsync"/>). Null, with nothing changed, when the layout cannot be resumed (the same cases that method declines).
        /// </summary>
        internal async ValueTask<ScratchLayoutState?> BeginScratchLayoutAsync(CssBox changed, Canvas g, Func<int, BreakToken, bool> stopAfter)
        {
            if (!CanResumeLayout(scratch: true)) return null;

            var placedIn = PassEntryFor(changed);
            if (placedIn < 0 || _passEntries.Count == 0) return null;

            var placedSlot = _passEntries[placedIn].Slot;

            // The last pass before the one that placed the box that was entered at a block boundary; the first pass of all (no record) when there is none.
            var entry = 0;
            for (var i = placedIn - 1; i >= 1; i--)
            {
                if (_passEntries[i].Slot < placedSlot && _passEntries[i].Token is { } candidate && IsCleanBoundary(candidate))
                {
                    entry = i;
                    break;
                }
            }

            var (slot, token) = _passEntries[entry];

            var bottoms = new List<(CssBox, double)>();
            for (var ancestor = changed.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
                bottoms.Add((ancestor, ancestor.ActualBottom));

            var state = new ScratchLayoutState
            {
                Entries = [.. _passEntries],
                EntryIndex = entry,
                Slot = slot,
                Token = token,
                Changed = changed,
                AncestorBottoms = bottoms,
                ActualSize = ActualSize,
                Frozen = _emitter!.SnapshotFrozen(),
                StopAfter = stopAfter,
                ContainerSizes = PreviousPassContainerSizes,
                HadSizeContainers = HasSizeContainers,
            };

            // A pass whose record is not at a block boundary can still be revised by the pass after it (widows, orphans and keeps look across the break), so the layout runs on to one that is.
            await ResumeAsync(changed, g, slot, token, entry, (stopped, next) => IsCleanBoundary(next) && stopAfter(stopped, next), state: state);
            state.StoppedAt = ScratchStoppedAt;
            return state;
        }

        /// <summary>
        /// Whether the sizes of the size containers the layout has now are the ones the styles were made with (the load repeats until they are): when not, the styles are made again
        /// with these and the layout is run again (<see cref="RelayoutScratchAsync"/>). True for a document with no size container.
        /// </summary>
        internal bool ScratchContainerSizesConverged(bool adopt)
        {
            if (Root is null) return true;

            HasSizeContainers = DomUtils.AnyBoxEstablishesSizeContainer(Root);
            if (!HasSizeContainers) return true;

            var current = BuildContainerQuerySizes();
            if (PreviousPassContainerSizes is { } previous && previous.SizesEqual(current)) return true;

            if (adopt) PreviousPassContainerSizes = current;
            return false;
        }

        /// <summary>Puts the container sizes the styles of the layout before were made with back.</summary>
        internal void RestoreScratchContainerSizes(ScratchLayoutState state)
        {
            PreviousPassContainerSizes = state.ContainerSizes;
            HasSizeContainers = state.HadSizeContainers;
        }

        /// <summary>Runs the scratch layout again over the same boxes from the same place, for styles that were made again.</summary>
        internal async ValueTask RelayoutScratchAsync(ScratchLayoutState state, Canvas g)
        {
            await ResumeAsync(state.Changed, g, state.Slot, state.Token, state.EntryIndex, (stopped, next) => IsCleanBoundary(next) && state.StopAfter(stopped, next));
            state.StoppedAt = ScratchStoppedAt;
        }

        /// <summary>
        /// Lays the boxes out again from where the scratch layout began, until a pass is entered with a record the layout before entered too: everything after it is as it
        /// was, and the passes of that layout are the ones recorded again.
        /// </summary>
        internal async ValueTask RestoreScratchLayoutAsync(ScratchLayoutState state, Canvas g)
        {
            var later = new HashSet<(int Slot, BreakToken Token)>();
            for (var i = state.EntryIndex + 1; i < state.Entries.Count; i++)
            {
                if (state.Entries[i].Token is { } entered)
                    later.Add((state.Entries[i].Slot, entered));
            }

            await ResumeAsync(state.Changed, g, state.Slot, state.Token, state.EntryIndex,
                (_, next) => BeginsAfter(next, state.Changed) && (state.StoppedAt is null || Compare(next, state.StoppedAt) >= 0) && IsCleanBoundary(next) && later.Contains((next.ResumeSlotIndex, next)),
                () =>
                {
                    // The layout stopped where it met the one before, and nothing after that was laid out: the slots after it are the ones the layout before froze, what is recorded
                    // of the passes is that layout's, and so are the bottoms of the boxes around the one that changed (a block's bottom is the lowest its content reaches, which the
                    // content after the stop still does).
                    // The words after the stop were marked as awaiting a fragmentainer when the boxes were rolled back, and are not laid out again: they are where the layout before put them.
                    ClearAwaitingFrom(_truncatedAt);
                    _emitter!.RestoreFrozen(state.Frozen, state.Slot);
                    GiveBackNamedPages(state);
                    GiveBackBlankSlots(state);

                    _passEntries.Clear();
                    _passEntries.AddRange(state.Entries);
                    _passEntrySet.Clear();
                    foreach (var (slot, token) in _passEntries)
                    {
                        if (token is not null) _passEntrySet.Add((slot, token));
                    }

                    foreach (var (box, bottom) in state.AncestorBottoms)
                        box.ActualBottom = bottom;

                    ActualSize = state.ActualSize;
                });
        }

        /// <summary>Whether the pass that a record resumes begins after <paramref name="changed"/> in document order: nothing of it is laid out by that pass or after it.</summary>
        internal static bool BeginsAfter(BreakToken token, CssBox changed, bool betweenBlocks = false)
        {
            var path = new List<CssBox>();
            for (var each = changed; each is not null; each = each.ParentBox)
                path.Insert(0, each);

            var level = 0;
            for (var current = token; current is BlockBreakToken block; current = block.ChildToken)
            {
                if (level >= path.Count || !ReferenceEquals(block.Box, path[level]) || level + 1 >= path.Count)
                    return false;

                var index = path[level].Boxes.IndexOf(path[level + 1]);
                // The pass must end between two blocks: a box that is open across the end has had only the part on the pages so far laid out, and what is painted of it (its borders
                // and background run the whole of its height) is not what a document laid out whole shows until the rest of it is laid out.
                if (block.ResumeChildIndex > index)
                    return !betweenBlocks || block.ChildToken is null;

                if (block.ResumeChildIndex < index)
                    return false;

                level++;
            }

            return false;
        }

        // Where two records are in document order: negative when the first resumes before the second, zero when at the same place, positive after. Records that name other boxes
        // than each other at a level are not comparable and read as before.
        private static int Compare(BreakToken first, BreakToken second)
        {
            while (first is BlockBreakToken a && second is BlockBreakToken b)
            {
                if (!ReferenceEquals(a.Box, b.Box))
                    return -1;

                if (a.ResumeChildIndex != b.ResumeChildIndex)
                    return a.ResumeChildIndex.CompareTo(b.ResumeChildIndex);

                if (a.ChildToken is null || b.ChildToken is null)
                    return (a.ChildToken is null ? 0 : 1) - (b.ChildToken is null ? 0 : 1);

                first = a.ChildToken;
                second = b.ChildToken;
            }

            return 0;
        }

        // The layout reads the registrations of the boxes it has laid out to know which named page is in effect where, so the ones of boxes it is about to lay out again (or never
        // reaches) must not be there for the pages in between: they are the position of a layout that no longer holds, and answer with a name that is not in effect. The list is
        // made of what the boxes in the tree hold, which leaves out the boxes a rebuilt block replaced too.
        private List<(CssBox Box, NamedPageElement Element)> TakeNamedPagesOfTail(BreakToken? token)
        {
            var taken = new List<(CssBox, NamedPageElement)>();
            if (_namedPageElements.Count == 0 && !PageGeometry.HasSizeOverrides) return taken;

            var tail = new List<CssBox>();
            CollectTail(token, Root!.Boxes, tail);
            foreach (var root in tail)
                TakeNamedPages(root, taken);

            _namedPageElements.Clear();
            RegisterNamedPagesOf(Root!);
            PageGeometry.Reset();
            return taken;

            static void TakeNamedPages(CssBox box, List<(CssBox, NamedPageElement)> into)
            {
                if (box.RegisteredNamedPageElement is { } element)
                {
                    into.Add((box, element));
                    box.RegisteredNamedPageElement = null;
                }

                foreach (var child in box.Boxes)
                    TakeNamedPages(child, into);
            }
        }

        private void RegisterNamedPagesOf(CssBox box)
        {
            if (box.RegisteredNamedPageElement is { } element) _namedPageElements.Add(element);

            foreach (var child in box.Boxes)
                RegisterNamedPagesOf(child);
        }

        private void GiveBackNamedPages(ScratchLayoutState state)
        {
            foreach (var (box, element) in state.NamedPages)
            {
                if (box.RegisteredNamedPageElement is null) box.RegisteredNamedPageElement = element;
            }

            _namedPageElements.Clear();
            RegisterNamedPagesOf(Root!);
            PageGeometry.Reset();
        }

        // The blank slots a directional break reserved are slots of the layout they were made in: from the slot the layout resumes at on, the passes decide them again.
        private void TakeBlankSlotsFrom(int slot, ScratchLayoutState? state)
        {
            if (_reservedBlankSlots.Count == 0 && _trailingBlankSlot is null) return;

            var taken = new List<(CssBox, int)>();
            foreach (var (owner, reserved) in _reservedBlankSlots)
            {
                if (reserved >= slot || !IsAttached(owner)) taken.Add((owner, reserved));
            }

            foreach (var (owner, _) in taken)
                _reservedBlankSlots.Remove(owner);

            if (state is not null)
            {
                state.BlankSlots = taken;
                state.TrailingBlankSlot = _trailingBlankSlot;
            }

            _trailingBlankSlot = null;
        }

        private bool IsAttached(CssBox box)
        {
            for (var each = box; each is not null; each = each.ParentBox)
            {
                if (ReferenceEquals(each, Root)) return true;
            }

            return false;
        }

        private void GiveBackBlankSlots(ScratchLayoutState state)
        {
            foreach (var (owner, reserved) in state.BlankSlots)
            {
                if (IsAttached(owner) && !_reservedBlankSlots.ContainsKey(owner)) _reservedBlankSlots[owner] = reserved;
            }

            _trailingBlankSlot ??= state.TrailingBlankSlot;
        }

        private async ValueTask ResumeAsync(CssBox changed, Canvas g, int slot, BreakToken? token, int entry, Func<int, BreakToken, bool> stopAfter, Action? whenStopped = null, ScratchLayoutState? state = null)
        {
            var namedPages = TakeNamedPagesOfTail(token);
            if (state is not null) state.NamedPages = namedPages;
            TakeBlankSlotsFrom(slot, state);

            _emitter!.ForgetFrozenFrom(slot);
            _emitter.InvalidateFrom(slot, changed);
            _emitter.DropStaleFrom(slot);
            _emitter.RewindFrontierTo(slot);
            foreach (var child in Root!.Boxes)
                child.ForgetRefillState();

            PassRewind.RollBackTo(token, Root!.Boxes);
            ForgetPlacementFrom(token, Root.Boxes);
            TruncatePassEntries(entry);

            for (var ancestor = changed.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
                ancestor.ActualBottom = ancestor.Location.Y;

            _passesRewoundFor.Clear();
            Root.RearmBreakDecisions();
            _widowsRewind = null;
            _runPullRewind = null;

            _stopAfterPass = stopAfter;
            _layoutTruncated = false;
            _truncatedAt = null;
            try
            {
                await LayoutDocument(g, _emitter, slot, token);
            }
            finally
            {
                _stopAfterPass = null;
            }

            if (!_layoutTruncated)
                ActualSize = new Size(ActualSize.Width, FlowBottom(Root));
            else
            {
                _emitter.DropStaleFrom(_truncatedAt!.ResumeSlotIndex);

                // The last pass placed some of what follows the record it stopped at to see where the break falls (an orphans or widows decision, a keep), and the pass that
                // would have laid it out again did not run: it is given back to the fragmentainer that is next, and the slot the pass filled is built again without it.
                if (whenStopped is null)
                {
                    AwaitPlacementFrom(_truncatedAt);
                    _emitter.InvalidateFrom(Math.Max(0, _truncatedAt.ResumeSlotIndex - 1), changed, _truncatedAt.ResumeSlotIndex - 1);
                }

                whenStopped?.Invoke();
            }

            ReapplyPseudoElementContent(Root);
            await FinishLayout(g);
        }

        // Rolling the boxes back to the pass the layout resumes at marks every word after it as awaiting a fragmentainer, which the passes that lay them out clear. The ones the layout
        // did not run are left marked, and a fragment built from them would not hold the words: they keep the position they have, and are given back to the fragmentainer that holds them.
        private static void ClearAwaitingFrom(BreakToken? token)
        {
            if (token is BlockBreakToken block)
            {
                for (var i = block.ResumeChildIndex; i < block.Box.Boxes.Count; i++)
                {
                    var child = block.Box.Boxes[i];
                    if (i == block.ResumeChildIndex && block.ChildToken is { } inner && ReferenceEquals(child, inner.Box))
                        ClearAwaitingFrom(inner);
                    else
                        ClearAwaiting(child);
                }
            }
            else if (token is not null)
            {
                ClearAwaiting(token.Box);
            }
        }

        // The boxes the layout has not reached when it resumes at the record: the ones PassRewind rolls back, but for good.
        private static void ForgetPlacementFrom(BreakToken? token, IReadOnlyList<CssBox> fromTheStart)
        {
            var tail = new List<CssBox>();
            CollectTail(token, fromTheStart, tail);
            foreach (var box in tail) box.ForgetPlacement();
        }

        // The roots of what the layout has not reached at the record, in document order.
        private static void CollectTail(BreakToken? token, IReadOnlyList<CssBox> fromTheStart, List<CssBox> into)
        {
            if (token is null)
            {
                into.AddRange(fromTheStart);
            }
            else if (token is BlockBreakToken block)
            {
                for (var i = block.ResumeChildIndex; i < block.Box.Boxes.Count; i++)
                {
                    var child = block.Box.Boxes[i];
                    if (block.ChildToken is { } inner && ReferenceEquals(child, inner.Box))
                        CollectTail(inner, fromTheStart, into);
                    else
                        into.Add(child);
                }
            }
        }

        private static void AwaitPlacementFrom(BreakToken? token)
        {
            if (token is BlockBreakToken block)
            {
                for (var i = block.ResumeChildIndex; i < block.Box.Boxes.Count; i++)
                {
                    var child = block.Box.Boxes[i];
                    if (i == block.ResumeChildIndex && block.ChildToken is { } inner && ReferenceEquals(child, inner.Box))
                        AwaitPlacementFrom(inner);
                    else
                        child.AwaitPlacement();
                }
            }
            else if (token is not null)
            {
                token.Box.AwaitPlacement();
            }
        }

        private static void ClearAwaiting(CssBox box)
        {
            foreach (var word in box.Words)
                word.AwaitsTheNextFragmentainer = false;

            foreach (var child in box.Boxes)
                ClearAwaiting(child);
        }
    }
}
