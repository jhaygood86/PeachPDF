using PeachPDF;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Fragmentation;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PeachBrackets.Html.Dom
{
    internal sealed class CssLayoutEngineFlex
    {
        private readonly CssBox _flexBox;
        private bool _isRow;
        private bool _isReverse;
        private bool _isWrap;
        private bool _isWrapReverse;

        // ─── Writing-mode axis mapping ────────────────────────────────────────────
        //
        // _isRow/_isReverse/_isWrapReverse above are LOGICAL: "row" always means "main axis = inline
        // axis" and "reverse"/"wrap-reverse" always mean "flow-first item/line renders at the far end",
        // regardless of writing-mode (CSS Flexbox 1 §3's own definition) - row-gap/column-gap selection
        // (ParseMainGap/ParseCrossGap) and flow-order reversal (BuildColumnLines/BuildColumnItemGroups)
        // read them directly for exactly that reason. Everything else in this engine reads or writes a
        // PHYSICAL CSS property (Width/Height, margins, Client edges) or a physical coordinate, which
        // needs to know which physical axis is main, not which logical one - that is what these three
        // fields resolve, once, from the container's own resolved WritingMode (matching WritingModeFrame's
        // own "resolve once from this box's own edges" composition model, so nested/orthogonal flex
        // containers need no transform stack here either).
        private bool _mainAxisIsPhysicalX;
        // Whichever physical end (of whichever axis) main-start/cross-start actually lands on, from
        // writing-mode alone - NOT yet combined with _isReverse/_isWrapReverse, matching how
        // MainMarginBefore/MainMarginAfter already ignored _isReverse before this file understood
        // writing-mode at all (row-reverse's "before" margin was always ActualMarginLeft, never
        // ActualMarginRight) - preserved here rather than fixed, since correcting that is a pre-existing,
        // out-of-scope reverse-margin question, not a writing-mode one.
        private bool _mainStartIsAtMax;
        private bool _crossStartIsAtMax;
        // _mainStartIsAtMax combined with _isReverse: true when the item nearest flow-start (offset 0)
        // ends up rendering at its axis's physical-max end. Computed once here (both ComputeMainOffsets'
        // justify-content: left/right handling and AssignLocations' own coordinate formula need exactly
        // this XOR) rather than re-derived at each call site, so the two can't drift out of sync.
        private bool _effectiveMainStartIsAtMax;

        private CssLayoutEngineFlex(CssBox flexBox)
        {
            _flexBox = flexBox;
        }

        /// <summary>
        /// Resolves which physical axis is this container's main axis, and which physical end its
        /// main-start/cross-start land on, from the container's own resolved <c>writing-mode</c> and
        /// <c>direction</c> (CSS Flexbox 1 §5.1: a row's main-start is the inline-start side, the right edge
        /// for <c>rtl</c>; a column's cross-start is too). "Row" means main = inline axis
        /// (CSS Flexbox 1 §3); which physical axis and end that is comes from
        /// <see cref="LogicalPropertyResolver"/>, the same abstract-to-physical table
        /// <see cref="WritingModeFrame"/> reuses, rather than a second independently-derived mapping.
        /// </summary>
        private void ComputeAxisMapping()
        {
            var writingMode = _flexBox.WritingMode.Value;
            var direction = _flexBox.Direction.Value;
            var mainStartSide = _isRow
                ? LogicalPropertyResolver.InlineStart(writingMode, direction)
                : LogicalPropertyResolver.BlockStart(writingMode);
            var crossStartSide = _isRow
                ? LogicalPropertyResolver.BlockStart(writingMode)
                : LogicalPropertyResolver.InlineStart(writingMode, direction);

            _mainAxisIsPhysicalX = mainStartSide is PhysicalSide.Left or PhysicalSide.Right;
            _mainStartIsAtMax = mainStartSide is PhysicalSide.Right or PhysicalSide.Bottom;
            _crossStartIsAtMax = crossStartSide is PhysicalSide.Right or PhysicalSide.Bottom;
            // _isReverse is already resolved (ParseFlexDirection runs before this) - safe to combine here.
            _effectiveMainStartIsAtMax = _mainStartIsAtMax != _isReverse;
        }

        /// <param name="g">the graphics context layout is running against</param>
        /// <param name="flexBox">the flex container to lay out</param>
        /// <param name="resume">
        /// a <see cref="FlexBreakToken"/> or <see cref="FlexColumnBreakToken"/> naming which of this
        /// container's items (or, for column-direction, which lines and where in each) did not finish
        /// their own content on an earlier fragmentainer pass, or null to lay the container out from the
        /// start. A row/row-reverse container publishes the former for any line count; a column/
        /// column-reverse container publishes the latter — see <see cref="CommitLineContent"/>'s and
        /// <see cref="CommitColumnContent"/>'s own remarks.
        /// </param>
        public static async ValueTask PerformLayout(Canvas g, CssBox flexBox, BreakToken? resume = null)
        {
            try
            {
                await new CssLayoutEngineFlex(flexBox).Layout(g, resume);
            }
            catch (Exception ex) when (HtmlContainerInt.IsWrappableFailure(ex))
            {
                if (flexBox.HtmlContainer is { } container)
                    throw container.RenderError(HtmlRenderErrorType.Layout, "Failed flex layout", ex);
            }
        }

        /// <summary>
        /// States the container's own border box for the fragmentainer this pass fills, when that
        /// fragmentainer's measure differs from the one the container started in.
        /// </summary>
        /// <remarks>
        /// <see href="https://www.w3.org/TR/css-break-3/#varying-size-boxes">css-break-3 §5.1</see>: each
        /// fragment of a stretch-fit (auto, percentage, or clamped by min/max) box sizes to its own
        /// fragmentainer. The container's one <see cref="CssBox.ActualRight"/> describes the fragmentainer it
        /// started in, so every other fragmentainer's frame is a per-slot delta from it
        /// (<see cref="HtmlContainerInt.RecordInlineFrame"/>) - the emitter derives the same delta for an
        /// ordinary block (<c>FragmentEmitter.ComputeInlineExtentDelta</c>) but cannot for a flex container,
        /// whose engine sizes it (this file's <c>Layout</c>, from <c>GetBoxWidth</c> exactly as the delta
        /// here is). An explicit width resolves to the same value on every page, so it states nothing, and
        /// an <c>inline-flex</c> container is atomic and shrink-wraps, so it is left alone.
        /// </remarks>
        private async ValueTask StateContainerFrame(Canvas g, bool resumed)
        {
            if (_flexBox.HtmlContainer is not { UseVariableInlineMeasure: true } container) return;
            if (_flexBox.DerivedStyle.ActualDisplay != Keywords.Flex) return;

            if (!resumed)
            {
                // A fresh layout decides every fragmentainer's frame again - the container's, its items',
                // and those of the blocks inside them.
                container.ClearInlineFramesUnder(_flexBox);
                return;
            }

            if (container.CurrentFragmentainer is not { } filling) return;

            var top = filling.ResumeContentTop;
            var slot = container.SlotStartingAt(top);
            container.ClearInlineFrame(_flexBox, slot);

            // Against the frame the container was laid out with - which is what its live geometry still is on
            // a resumed pass - rather than a second measurement of the first page: inside a multi-column
            // container the measure is the column's, which is not a function of the page alone.
            var slotFrameWidth = await CssLayoutEngine.GetBoxWidth(g, _flexBox, top) + _flexBox.ActualBoxSizeIncludedWidth;

            if (Math.Abs(slotFrameWidth - _flexBox.Bounds.Width) > 0.01)
                container.RecordInlineFrame(_flexBox, slot, _flexBox.Bounds.X, slotFrameWidth);
        }

        /// <summary>
        /// A fresh pass lays out every line, including the ones
        /// <see cref="RelocateLinesAcrossFragmentainers"/> pushed onto later fragmentainers - which never
        /// resume through a token, because no item straddled - so the fragmentainers the container spans
        /// beyond its first are stated here, once its extent is known.
        /// </summary>
        private async ValueTask StateSpannedFrames(Canvas g)
        {
            if (_flexBox.HtmlContainer is not { UseVariableInlineMeasure: true } container) return;
            if (_flexBox.DerivedStyle.ActualDisplay != Keywords.Flex) return;

            var startSlot = container.SlotStartingAt(_flexBox.Location.Y);
            var endSlot = container.SlotEndingAt(_flexBox.ActualBottom);
            if (endSlot <= startSlot) return;

            var startWidth = await CssLayoutEngine.GetBoxWidth(g, _flexBox);
            for (var slot = startSlot + 1; slot <= endSlot; slot++)
            {
                var top = container.PageTopOf(slot) + HtmlContainerInt.PageBoundaryEpsilon;
                var delta = await CssLayoutEngine.GetBoxWidth(g, _flexBox, top) - startWidth;

                if (Math.Abs(delta) > 0.01)
                    container.RecordInlineFrame(_flexBox, slot, _flexBox.Bounds.X, _flexBox.Bounds.Width + delta);
            }
        }

        private async ValueTask Layout(Canvas g, BreakToken? resume)
        {
            // A resumed pass never runs LayoutCore's own parsing, and this instance is new: what the
            // container's direction and wrap say is needed to re-fit lines to the page being resumed on.
            if (resume is not null)
            {
                ParseFlexDirection();
                ParseFlexWrap();
                ComputeAxisMapping();
            }

            await StateContainerFrame(g, resume is not null);
            await LayoutCore(g, resume);

            if (resume is null) await StateSpannedFrames(g);
        }

        private async ValueTask LayoutCore(Canvas g, BreakToken? resume)
        {
            // A resumed pass re-enters only the items that did not finish their own content last time -
            // every earlier phase (measurement, sizing, line/main/cross positioning) already ran and its
            // results are still sitting on the live box tree, untouched, because nothing here re-derives
            // them. Re-running any of that would re-measure a container whose free space has already been
            // distributed and whose items have already been translated into place.
            if (resume is FlexBreakToken flexResume)
            {
                await ResumeCommitPass(g, flexResume);
                return;
            }

            if (resume is FlexColumnBreakToken columnResume)
            {
                await ResumeColumnCommitPass(g, columnResume);
                return;
            }

            ParseFlexDirection();
            ParseFlexWrap();
            ComputeAxisMapping();

            // Compute container main-axis size
            var containerWidth = await CssLayoutEngine.GetBoxWidth(g, _flexBox);

            // Under a vertical writing mode the width is the container's block size, which a preferred aspect-ratio makes
            // definite from the definite height (its inline size) - the width-side counterpart of the height fallback
            // below, and so also what makes a column's main size definite, since its main axis is physical X there. An
            // explicit width wins; so does nothing for a horizontal container, whose stretch-fit width beats the ratio.
            if (CssLayoutEngine.TryGetVerticalAspectRatioWidth(_flexBox, out var ratioWidth))
            {
                containerWidth = ratioWidth;
            }

            _flexBox.ActualRight = _flexBox.Location.X + containerWidth + _flexBox.ActualBoxSizeIncludedWidth;
            _flexBox.ActualBottom = _flexBox.Location.Y;

            // Pre-apply a definite height when one exists, so ClientBottom is correct for cross-axis sizing.
            // A definite height comes either from an explicit `height` length or — when the height is auto —
            // from a preferred `aspect-ratio` against the (now-known) definite width (CSS Box Sizing 4 §5).
            // Both make the container's cross size (main axis physical X) / main size (main axis physical Y)
            // definite, which stretch and percentage-height children resolve against — the Charts.css
            // `tbody { aspect-ratio: … }` case. This is unconditionally about the physical Y dimension
            // (Height/ActualBottom) regardless of which role (main or cross) it plays for this container -
            // see ComputeAxisMapping's own remarks for why row/column's roles swap under a vertical writing
            // mode but Width/Height's own physical meaning never does. The width side is settled above: a
            // vertical container's ratio-derived width (its block size) is what a main axis on physical X
            // (a vertical-writing-mode column) is sized from, while a horizontal container's stretch-fit
            // width (a main axis on physical X for a row) is not subject to the ratio at all.
            // "Definite" has to mean the height actually resolved, not merely that one was declared:
            // GetBoxHeight returns null for a *percentage* height whose containing block is not itself
            // height-calculated, which CSS Box Sizing 4 §5 says behaves as automatic. Treating that as
            // definite-with-a-0-fallback gave the container a main size of 0, and a column container then
            // stacked every item at its content origin - all of them drawn on top of each other.
            bool hasExplicitHeight = CssValueParser.IsValidLength(_flexBox.Height);
            double? resolvedHeight =
                hasExplicitHeight || CssLayoutEngine.TryGetAspectRatioHeight(_flexBox, out _)
                    ? CssLayoutEngine.GetBoxHeight(_flexBox)
                    : null;
            bool hasDefiniteHeight = resolvedHeight is not null;
            if (hasDefiniteHeight)
            {
                _flexBox.ActualBottom = _flexBox.Location.Y + resolvedHeight!.Value;
            }

            double mainSize = _mainAxisIsPhysicalX
                ? _flexBox.ClientRight - _flexBox.ClientLeft
                : (_flexBox.ClientBottom - _flexBox.ClientTop);

            // Container cross-axis size (0 when auto/unknown until content lays out)
            double containerCrossSize = _mainAxisIsPhysicalX
                ? (hasDefiniteHeight ? _flexBox.ClientBottom - _flexBox.ClientTop : 0)
                : _flexBox.ClientRight - _flexBox.ClientLeft;

            // Whether the main axis has indefinite size (auto height, with main landing on physical Y = no
            // grow/shrink). A main axis on physical X never is: GetBoxWidth above always resolves Width
            // definitely (explicit, or fill-available), for both horizontal-tb row and a vertical-writing-
            // mode column.
            bool mainSizeIndefinite = !_mainAxisIsPhysicalX && !hasDefiniteHeight;

            // A position: running() child (css-gcpm-3) never becomes a flex item - it is excluded from
            // this container's own algorithm the same way it is excluded from plain block flow
            // (CssBox.LayoutBlockChildren), registered here instead since flex items never reach that
            // loop at all.
            foreach (var runningChild in _flexBox.Boxes.Where(b => b.IsRunningPositioned))
            {
                runningChild.RegisterAsRunningElement(_flexBox);
            }

            // Phase 1: collect and order flex items (which children become items:
            // DomUtils.GeneratesFlexOrGridItem).
            var rawItems = _flexBox.Boxes
                .Where(DomUtils.GeneratesFlexOrGridItem)
                .OrderBy(ParseOrder)
                .ThenBy(b => _flexBox.Boxes.IndexOf(b))
                .ToList();

            if (rawItems.Count == 0)
            {
                if (!hasDefiniteHeight)
                    _flexBox.ActualBottom = _flexBox.Location.Y + _flexBox.ActualBoxSizeIncludedHeight;
                return;
            }

            var container = _flexBox.HtmlContainer;

            // An item pinned by an earlier generation's commit pass must be measured from what the author
            // wrote, not from that pin - see ItemContentCommit.UnpinIfPinned.
            // The size an earlier generation resolved for an item is no more known than the pin: a percentage height inside it would otherwise resolve against it.
            foreach (var rawItem in rawItems)
            {
                ItemContentCommit.UnpinIfPinned(rawItem);
                rawItem.AlgorithmicDefiniteHeight = null;
                rawItem.HeightFromContentInIndefiniteFlex = false;
            }

            // A wrapping row can only know which page a line lands on once it has been laid out, and the
            // page a line lands on decides the measure it should have been laid out against - so the
            // placement below is attempted again, seeded with where each line actually landed, until the
            // two agree. Bounded, like every other measure-then-place loop here: a container that does not
            // settle within it keeps the last attempt.
            var perPage = container is { UseVariableInlineMeasure: true, HasRealPageGrid: true, IsFragmenting: true }
                && _flexBox.DerivedStyle.ActualDisplay == Keywords.Flex
                && _mainAxisIsPhysicalX && _isWrap && !hasDefiniteHeight
                && rawItems.Count > 1;
            List<double>? hints = null;
            var initialBottom = _flexBox.ActualBottom;
            List<FlexLine> lines;
            var growIntoMinHeight = false;

            for (var attempt = 0; ; attempt++)
            {
                // A line that opened with a box asking for a blank page in one attempt may not in the next.
                if (attempt > 0 && container is not null)
                {
                    foreach (var rawItem in rawItems)
                        container.SetBlankSlotReservation(rawItem, null);
                }

                // Phase 2: measure each item; derive hypothetical main size from CSS (not from layout result)
                var items = new List<FlexItem>(rawItems.Count);
                foreach (var box in rawItems)
                    items.Add(await MeasureFlexItem(g, box, mainSize, mainSizeIndefinite));

                // For column with indefinite main size, mainSize = sum of hypothetical sizes (no grow/shrink) + gaps
                if (mainSizeIndefinite)
                {
                    double mainGapCol = ParseMainGap(0);
                    int nc = items.Count;
                    mainSize = items.Sum(i => i.HypotheticalMainSize + i.MarginBefore + i.MarginAfter)
                        + (nc > 1 ? mainGapCol * (nc - 1) : 0);

                    // An auto-height column is as tall as its items - unless its `min-height` is taller (CSS Flexbox 1 section 9.2 step 3 clamps
                    // the container's main size by its min and max). The items then have free space to grow into, so a `flex: 1` item pushes the
                    // footer after it to the bottom of a `min-height: 100dvh` body. A percentage minimum has nothing to resolve against here.
                    growIntoMinHeight = false;
                    if (!_mainAxisIsPhysicalX && CssValueParser.IsValidLength(_flexBox.MinHeight) && !CssValueParser.DependsOnPercentage(_flexBox.MinHeight))
                    {
                        var minContent = CssValueParser.ParseLength(_flexBox.MinHeight, 0, _flexBox) + _flexBox.ActualBoxSizeIncludedHeight
                            - _flexBox.ActualPaddingTop - _flexBox.ActualPaddingBottom
                            - _flexBox.ActualBorderTopWidth - _flexBox.ActualBorderBottomWidth;
                        if (minContent > mainSize + 0.01)
                        {
                            mainSize = minContent;
                            growIntoMinHeight = true;
                        }
                    }
                }

                // Phase 3: collect into flex lines
                //
                // A wrapping row whose lines land on pages of different widths collects, sizes and measures
                // each line against the measure of the page it lands on (css-break-3 5.1) - see
                // BuildLinesPerPage. Every other container keeps the one measure it always had.
                lines = perPage ? await BuildLinesPerPage(g, items, mainSize, hints) : await CollectLines(g, items, mainSize);

                // Phase 4: resolve flex-grow / flex-shrink
                if (perPage)
                {
                    // Already resolved line by line: each line's own measure is what it resolves against.
                }
                else if (!mainSizeIndefinite || growIntoMinHeight)
                {
                    // Growing into a min-height leaves the container's own height auto, so an item's flexed height is not definite (css-flexbox-1 §9.8
                    // needs a definite container) unless it has a length height of its own: see CssBox.HeightFromContentInIndefiniteFlex. Set before
                    // the lengths are resolved, which lays each item out again at its flexed size.
                    if (mainSizeIndefinite && !_mainAxisIsPhysicalX)
                    {
                        foreach (var line in lines)
                            foreach (var item in line.Items)
                                item.Box.HeightFromContentInIndefiniteFlex = !HasALengthHeight(item.Box);
                    }

                    foreach (var line in lines)
                        await ResolveFlexibleLengths(g, line, mainSize);
                }
                else
                {
                    foreach (var line in lines)
                        foreach (var item in line.Items)
                        {
                            double final = ClampMainAxis(item.Box, item.HypotheticalMainSize, mainSize);
                            item.FinalMainSize = final;

                            // Same reasoning as the ResolveFlexibleLengths branch below: a column-direction
                            // item's resolved main size (height) is definite once this algorithm has run,
                            // even when the container's own main size was indefinite going in (auto-height
                            // column flex container). Without this, a percentage-height descendant of this
                            // item incorrectly sees an indefinite height and stays auto (issue #1167 covers
                            // the ResolveFlexibleLengths path; this mirrors it for the mainSizeIndefinite one).
                            if (!_mainAxisIsPhysicalX)
                            {
                                item.Box.AlgorithmicDefiniteHeight = final;
                                item.Box.HeightFromContentInIndefiniteFlex = IsSizedByItsContent(item.Box);
                            }

                            if (Math.Abs(final - item.CurrentMainSize) > 0.5)
                                await ResizeItem(g, item, final);
                        }
                }

                // Phase 4b: shrink non-stretch column items to their fit-content cross (width) size.
                // A column item's cross axis is width, and a blockified auto-width block fills the whole
                // container during layout, so without this every item reports ActualBoxSizingWidth == container
                // width — making align-items/align-self center/flex-end/flex-start have nothing to offset against
                // and stretch a no-op (issue #133). Row items get correct fit-content cross sizing for free
                // because their cross axis is height, which block layout already shrink-wraps. Only non-stretch,
                // auto-width items are shrunk, so the default (stretch) behavior is unchanged.
                if (!_mainAxisIsPhysicalX)
                {
                    foreach (var line in lines)
                        foreach (var item in line.Items)
                            await ShrinkColumnItemToContentWidth(g, item, containerCrossSize, mainSize);
                }

                // Phase 5: line cross sizes; a container with exactly one line stretches it to the
                // container's own cross size regardless of why it has only one (an explicit `nowrap`, or a
                // `wrap`/`wrap-reverse` container whose content just happens to fit on one line) — CSS
                // Flexbox 1 §9.4 step 8.
                foreach (var line in lines)
                {
                    double natural = ComputeLineCrossSize(line);

                    // A single line is clamped to the container's own min and max cross size (CSS Flexbox 1 section 9.4 step 8): an auto-height row with a max-height is as tall
                    // as that, and its stretched items with it, not as tall as the tallest of them.
                    if (lines.Count == 1 && containerCrossSize <= 0)
                        natural = ClampToContainerCrossBounds(natural);

                    line.CrossSize = (lines.Count == 1 && containerCrossSize > 0)
                        // A single-line (nowrap) container is as tall as the line: its inner cross size, whatever the items need (CSS Flexbox 1 section
                        // 9.4 step 8), so an item taller than the container overflows it and is centred on the container, not on a line as tall as it
                        // is (a site header's 40-pixel bar with a 65-pixel logo in it). A wrap container with one line keeps the larger of the two: its
                        // free space is the lines' to share (align-content), and a line that needs more than the container has overflows it.
                        ? (_isWrap ? Math.Max(natural, containerCrossSize) : containerCrossSize)
                        : natural;
                }

                // Phase 6: align-content (multi-line cross-axis distribution)
                double crossGap = ParseCrossGap(mainSize);
                double totalCrossGap = lines.Count > 1 ? crossGap * (lines.Count - 1) : 0;
                double totalCross = lines.Sum(l => l.CrossSize);
                double crossFree = Math.Max(0, containerCrossSize - totalCross - totalCrossGap);
                // A main-axis-physical-Y container's cross axis is physical X, which is resolved before any of this.
                DistributeCrossSpace(lines, crossFree, crossGap, containerCrossSize, !_mainAxisIsPhysicalX || hasDefiniteHeight);

                // Phase 7: justify-content — main-axis positions
                foreach (var line in lines)
                    ComputeMainOffsets(line, line.MainSize ?? mainSize, mainSizeIndefinite && !growIntoMinHeight);

                // Phase 8: align-items / align-self — cross-axis positions
                foreach (var line in lines)
                    await ComputeCrossOffsets(g, line);

                // For an indefinite (auto) main axis landing on physical Y: set ActualBottom now so that
                // containerMainEnd is correct for -reverse positioning in AssignLocations.
                if (!_mainAxisIsPhysicalX && mainSizeIndefinite)
                {
                    _flexBox.ActualBottom = _flexBox.ClientTop + mainSize
                        + _flexBox.ActualPaddingBottom + _flexBox.ActualBorderBottomWidth;
                }

                // Phase 9: assign final locations
                AssignLocations(lines);

                // Phase 10: update container size if auto.
                // Use Max across all lines because wrap-reverse can make the last line have the smallest offset.
                double maxCrossEnd = lines.Count > 0
                    ? lines.Max(l => l.CrossOffset + l.CrossSize)
                    : 0;

                if (!hasDefiniteHeight)
                {
                    if (_mainAxisIsPhysicalX)
                        _flexBox.ActualBottom = _flexBox.ClientTop + maxCrossEnd
                            + _flexBox.ActualPaddingBottom + _flexBox.ActualBorderBottomWidth;
                    // A main-axis-physical-Y container's cross axis is physical X, and `hasDefiniteHeight` says
                    // nothing about it: a container with a `width` has been sized already, and sizing it again
                    // from where its lines happen to end would *discard* that width wherever the lines do not
                    // reach the far edge — which is anywhere align-content has free space to distribute.
                    else if (!CssValueParser.IsValidLength(_flexBox.Width))
                        _flexBox.ActualRight = _flexBox.ClientLeft + maxCrossEnd
                            + _flexBox.ActualPaddingRight + _flexBox.ActualBorderRightWidth;
                }

                // Phase 9b: the break points between lines are real ones now that the items sit where they
                // will finally sit - see RelocateLinesAcrossFragmentainers. Run *after* the container has
                // been sized from its lines, because that sizing reads the line offsets rather than the
                // boxes and so would overwrite the displacement this adds: an auto-height container whose
                // lines were pushed onto the next fragmentainer reported a height a whole displacement short
                // of the content it holds.
                RelocateLinesAcrossFragmentainers(lines);

                if (!perPage || attempt >= MaxPerPageAttempts) break;

                hints = await LandingMeasures(g, lines);
                if (hints is null) break;

                _flexBox.ActualBottom = initialBottom;
            }

            // Phase 9c: fragment each item's own content for real, now that every item sits at the
            // position it will finally hold. A main-axis-physical-X container's lines are parallel flows
            // (their items share one physical-Y band, exactly like a table row's cells - the page always
            // fragments along physical Y, regardless of writing-mode), committed by CommitLineContent;
            // a main-axis-physical-Y container's lines are sequential (their items are stacked along
            // physical Y themselves), committed by CommitColumnContent instead - see each method's own
            // remarks. This is the physical axis, not the row/column keyword: a vertical-writing-mode
            // *column* container's lines sit side by side along physical X exactly like a horizontal-tb
            // *row* container's do, and need the same parallel-flows fragmentation model.
            if (_mainAxisIsPhysicalX)
            {
                var lineOrder = BuildLineOrder(lines);
                if (lineOrder.Count > 0)
                {
                    await CommitLineContent(g, lineOrder, startLineIndex: 0, seedUnfinished: null,
                        seedFinished: null, placementOrigin: _flexBox.Location,
                        lineMeasures: container is { UseVariableInlineMeasure: true }
                            && _flexBox.DerivedStyle.ActualDisplay == Keywords.Flex
                            ? BuildLineMeasures(lines, mainSize)
                            : null,
                        lineBottoms: container is { UseVariableInlineMeasure: true }
                            && _flexBox.DerivedStyle.ActualDisplay == Keywords.Flex
                            ? lineOrder.Select(boxes => boxes.Max(box => box.ActualBottom)).ToList()
                            : null);
                }
            }
            else
            {
                var columnLines = BuildColumnLines(lines);
                if (columnLines.Count > 0)
                {
                    await CommitColumnContent(g, columnLines, seedCursors: null, seedFinishedLines: null,
                        placementOrigin: _flexBox.Location);
                }
            }

            await StateSpannedLineFrames(g, lines, mainSize);

            // Phase 10b: inline-flex shrinks to content in the main axis (like inline-block).
            // For a main-axis-physical-X container with auto width, update ActualRight to the actual
            // content extent. A main-axis-physical-Y container needs no equivalent branch here: its
            // indefinite-main-size case (mainSizeIndefinite above) already sets ActualBottom from the
            // items' own hypothetical sizes regardless of inline-flex-ness, before this point ever runs -
            // the asymmetry is inherent to Width always pre-resolving via GetBoxWidth (needing this later
            // correction) versus Height computing directly from content when indefinite (needing none),
            // and holds for either physical axis, not just for the row/column keyword.
            bool hasExplicitWidth = CssValueParser.IsValidLength(_flexBox.Width);
            if (_flexBox.DerivedStyle.ActualDisplay == Keywords.InlineFlex && _mainAxisIsPhysicalX && !hasExplicitWidth && lines.Count > 0)
            {
                double contentMainEnd = lines.Max(l =>
                    l.Items.Count > 0
                        ? l.Items.Last().MainOffset + l.Items.Last().FinalMainSize + l.Items.Last().MarginAfter
                        : 0.0);
                _flexBox.ActualRight = _flexBox.ClientLeft + contentMainEnd
                    + _flexBox.ActualPaddingRight + _flexBox.ActualBorderRightWidth;
            }
        }

        // ─── Phase 2: measurement ────────────────────────────────────────────────

        /// <summary>
        /// Measures <paramref name="box"/> as a flex item against <paramref name="mainSize"/> and resolves
        /// its main-axis margins.
        /// </summary>
        private async ValueTask<FlexItem> MeasureFlexItem(Canvas g, CssBox box, double mainSize, bool mainSizeIndefinite)
        {
            var item = await MeasureItem(g, box, mainSize, mainSizeIndefinite);

            // Resolve main-axis margins up front: 0 for "auto" until Phase 7 distributes
            // free space into it, otherwise the item's actual parsed margin.
            item.MarginBeforeAuto = IsMainMarginBeforeAuto(box);
            item.MarginAfterAuto  = IsMainMarginAfterAuto(box);
            item.MarginBefore = item.MarginBeforeAuto ? 0 : MainMarginBefore(box);
            item.MarginAfter  = item.MarginAfterAuto  ? 0 : MainMarginAfter(box);
            item.MeasuredMainSize = mainSize;

            return item;
        }

        private const int MaxPerPageAttempts = 3;

        /// <summary>
        /// The measure - the content width a container starting at <paramref name="top"/> would have -
        /// of the fragmentainer that top falls in.
        /// </summary>
        private ValueTask<double> MeasureAt(Canvas g, double top) =>
            CssLayoutEngine.GetBoxWidth(g, _flexBox, top + HtmlContainerInt.PageBoundaryEpsilon);

        /// <summary>
        /// Phases 3 to 5 for a wrapping row, one line at a time, each against the measure of the page it
        /// is expected to land on.
        /// </summary>
        /// <remarks>
        /// <see href="https://www.w3.org/TR/css-break-3/#varying-size-boxes">css-break-3 5.1</see>, and the
        /// sample algorithm of
        /// <see href="https://www.w3.org/TR/css-flexbox-1/#pagination-algo">css-flexbox-1 10.1</see>: layout
        /// continues on the next page with that page's size. A line is the unit that does not straddle in
        /// the common case, so it is sized in full against its own page's measure - which decides how many
        /// of the remaining items fit on it, how flex-grow and flex-shrink distribute, and how tall it
        /// therefore is. Where the line would land is estimated from the lines above it and corrected by
        /// <see cref="LandingMeasures"/> once relocation has moved them.
        /// </remarks>
        private async ValueTask<List<FlexLine>> BuildLinesPerPage(
            Canvas g, List<FlexItem> items, double mainSize, IReadOnlyList<double>? hints)
        {
            var lines = new List<FlexLine>();
            var crossGap = ParseCrossGap(mainSize);
            var top = _flexBox.ClientTop;
            var next = 0;

            while (next < items.Count)
            {
                // A wrap-reverse container puts its first line last, so where a line lands cannot be
                // estimated from the lines before it in flow order - only from where the previous attempt
                // left it (LandingMeasures); until there is one, every line has the container's own measure.
                var measure = hints is not null && lines.Count < hints.Count
                    ? hints[lines.Count]
                    : _isWrapReverse ? mainSize : await MeasureAt(g, top);

                // Everything not yet placed was measured against the measure of the line before it.
                for (var index = next; index < items.Count; index++)
                {
                    if (Math.Abs(items[index].MeasuredMainSize - measure) > 0.01)
                        items[index] = await MeasureFlexItem(g, items[index].Box, measure, mainSizeIndefinite: false);
                }

                var mainGap = ParseMainGap(measure);
                var current = new List<FlexItem>();
                double used = 0;

                while (next < items.Count)
                {
                    var item = items[next];
                    var itemMain = await LineBreakingSize(g, item) + item.MarginBefore + item.MarginAfter;

                    if (current.Count > 0 && used + mainGap + itemMain > measure + FitSlack(current.Count)) break;

                    if (current.Count > 0) used += mainGap;
                    current.Add(item);
                    used += itemMain;
                    next++;
                }

                var line = new FlexLine(current) { MainSize = measure };
                await ResolveFlexibleLengths(g, line, measure);
                line.CrossSize = ComputeLineCrossSize(line);
                lines.Add(line);

                top += line.CrossSize + crossGap;
            }

            return lines;
        }

        /// <summary>
        /// The measure of the page each of <paramref name="lines"/> actually landed on, or null when every
        /// line already has the measure it was sized against.
        /// </summary>
        private async ValueTask<List<double>?> LandingMeasures(Canvas g, List<FlexLine> lines)
        {
            var container = _flexBox.HtmlContainer!;
            var landing = new List<double>(lines.Count);
            var settled = true;

            foreach (var line in lines)
            {
                var top = line.Items.Min(item => item.Box.Location.Y);
                var slot = container.SlotStartingAt(top);
                var measure = await MeasureAt(g, container.PageTopOf(slot));

                landing.Add(measure);
                if (Math.Abs(measure - (line.MainSize ?? measure)) > 0.01) settled = false;
            }

            return settled ? null : landing;
        }

        private async ValueTask<FlexItem> MeasureItem(Canvas g, CssBox box, double mainSize, bool mainSizeIndefinite)
        {
            box.ResolveStretchSizes();

            // Derive hypothetical main size from CSS properties (don't rely on PerformLayout result,
            // since auto-width block boxes fill the entire containing block instead of their intrinsic size).
            // A percentage flex-basis against an indefinite main axis resolves to nothing per spec
            // (§4.5), so it must fall through to auto/content-based sizing rather than resolving to 0.
            var flexBasis = box.FlexBasis.Value;
            var isIndefinitePercentageBasis = mainSizeIndefinite &&
                flexBasis.Value is { IsCalc: false, Length: { Type: Length.Unit.Percent } };
            double hypothetical;
            if (flexBasis.Keyword is FlexBasisKeyword.Stretch && !mainSizeIndefinite)
            {
                // flex-basis: stretch fills the container's main size (CSS Sizing 3 stretch-fit): the margin box
                // fits exactly, auto margins counting as zero, so the border box is what remains of the container.
                hypothetical = Math.Max(0, mainSize
                    - (IsMainMarginBeforeAuto(box) ? 0 : MainMarginBefore(box))
                    - (IsMainMarginAfterAuto(box) ? 0 : MainMarginAfter(box)));
            }
            else if (flexBasis.IsValue && !isIndefinitePercentageBasis)
            {
                // flex-basis's <length>/<percentage> resolves the same way width/height would
                // (https://www.w3.org/TR/css-flexbox-1/#flex-basis-property), so it respects box-sizing
                // like they do: hypothetical = outer size = parsed value + MainBoxSizeIncluded(box) -
                // content + padding + border for content-box, the parsed value alone (already the outer
                // size) for border-box, where MainBoxSizeIncluded is 0.
                hypothetical = CssValueParser.ParseLength(flexBasis.Value!.Value, mainSize, box) + MainBoxSizeIncluded(box);
            }
            else if (flexBasis.Keyword is not FlexBasisKeyword.Content && _mainAxisIsPhysicalX && CssValueParser.IsValidLength(box.Width))
            {
                hypothetical = CssValueParser.ParseLength(box.Width, mainSize, box) + MainBoxSizeIncluded(box);
            }
            else if (flexBasis.Keyword is not FlexBasisKeyword.Content && !_mainAxisIsPhysicalX && CssValueParser.IsValidLength(box.Height))
            {
                hypothetical = CssValueParser.ParseLength(box.Height, mainSize, box) + MainBoxSizeIncluded(box);
            }
            else
            {
                // Auto width/basis: run PerformLayout to get cross-axis size and word positions.
                box.Location = new PaintPoint(_flexBox.ClientLeft, _flexBox.ClientTop);
                box.ActualBottom = box.Location.Y;
                // A first-ever layout of box has nothing to reset, but this item can be measured more
                // than once within one document-layout generation - most directly, a nested flex/grid
                // container re-enters its own Phase 1 (and so this method) every time an ancestor's own
                // commit pass (CommitItemContent) re-lays its content out. box's own prologue only runs
                // once per generation, so nothing else clears its per-line rectangles between those
                // calls; without this, FlowBox measures new word positions on top of the previous call's
                // un-cleared line boxes, corrupting the wrap this item's own hypothetical size depends on.
                box.RectanglesReset();
                await PerformLayoutBlockified(g, box);

                // naturalMain = layout result; for a physical-X main axis this is the block-fill width
                // (container width).
                double naturalMain = _mainAxisIsPhysicalX ? box.ActualBoxSizingWidth : box.ActualBoxSizingHeight;

                // An item that grows starts from its content size too (css-flexbox-1 §9.2: an `auto` flex-basis is the
                // item's content size), and the free space is shared on top of it. `flex: 1` is `1 1 0%`, a
                // basis of its own, so it never gets here.
                if (_mainAxisIsPhysicalX)
                {
                    // Main axis physical X, no flex-grow: derive max-content width from inline word measurements.
                    // Block items fill the container on layout, so naturalMain = container width.
                    // For inline-only boxes the actual content width is the sum of word widths per line.
                    double maxContent;
                    // The line's words are the whole of its width only when nothing on it is an atomic inline box (an inline-flex or inline-grid button,
                    // say): such a box is on the line as a box, not as words, so an item holding only one measured 0 here, and a nav item
                    // `<li><a class=btn>Connect With Us</a></li>` collapsed and let its button overlap the item before it. Those items are measured
                    // from their content, as a block child is below.
                    // Nor are the words the whole of it when an inline box on the line carries horizontal margin, border or padding (css-sizing-3 §5.2,
                    // CSS 2.1 §8.3): those sit on the line without being part of any word, so `<img style="margin-right: 8pt">Invoice request` measured
                    // 8pt short of what it lays out and its last word wrapped. The intrinsic walk below counts them.
                    if (DomUtils.ContainsInlinesOnly(box) && box.LineBoxes.Count > 0 && !box.Boxes.Any(IsAtomicInlineBox)
                        && !HasInlineHorizontalDecoration(box))
                    {
                        // Trailing white space at the end of a line does not contribute to
                        // max-content (css-text-3 §4.1.2 -- it hangs). Counted, an item measures wider
                        // than it draws, the line's items over-subscribe their container and flex-shrink
                        // takes the difference out of the item that can least afford it. A header with a
                        // logo beside an address block, a newline between the two in the source,
                        // wrapped the address on that one space.
                        double lineWidth = box.LineBoxes.Max(lb => LineContentWidth(lb));
                        // Add a sub-pixel epsilon so that when this width is used as the explicit
                        // content size in ResizeItem, the same words don't spuriously wrap due to
                        // IEEE 754 rounding differences between (a+b)+c and (a+c)+b.
                        maxContent = lineWidth + 0.01
                            + box.ActualPaddingLeft + box.ActualPaddingRight
                            + box.ActualBorderLeftWidth + box.ActualBorderRightWidth;
                    }
                    else if (box.Boxes.Count == 0
                             || (box.DerivedStyle.ActualDisplay is Keywords.Grid or Keywords.InlineGrid
                                 && !CssLayoutEngineGrid.TryMeasureIntrinsicWidth(g, box, out _, out _)))
                    {
                        // Two cases the intrinsic measurement below cannot answer, both falling back
                        // to the laid-out width as this always did.
                        //
                        // A leaf with no line boxes has no content to measure -- a replaced element,
                        // where the laid-out width IS the intrinsic width.
                        //
                        // A nested GRID container whose column axis needs layout to resolve (a subgrid,
                        // an auto-fill/auto-fit repeat, named areas, column auto-flow) is not something
                        // the intrinsic walk can sum, see CssLayoutEngineGrid.TryMeasureIntrinsicWidth.
                        // Every other grid is measured from its tracks below. A nested flex row is
                        // handled: CssBox.IsFlexRowItem
                        // stops its items each starting a new line, so their widths add up the way
                        // the row lays them out.
                        maxContent = naturalMain;
                    }
                    else
                    {
                        // Block children get the same intrinsic measurement everything else
                        // does, rather than the container-fill width. An auto-width block child fills
                        // its container on layout, so naturalMain is the CONTAINER's width, not the
                        // item's content -- every item measured the full container and
                        // justify-content then had no free space to distribute, which reads as an
                        // equal split. A document with two address blocks in a
                        // space-between row had each one land on half the page instead of hugging
                        // its own edge.
                        //
                        // CSS 2.1 §10.3.5's shrink-to-fit: min(max(min-content, available),
                        // max-content) -- min-content is the LOWER bound, so an item whose own
                        // min-content is wider than the row keeps its min-content and overflows,
                        // rather than being sized below what it can draw. Clamping the other way
                        // round (max first, then min against the available width) collapses to
                        // min(max-content, available) and silently under-sizes exactly that case.
                        //
                        // Not CssLayoutEngine.GetFitContentWidth: that is
                        // min(GetLargestChildWidth(max-content), available), which has no
                        // min-content floor either. Both of these return outer widths, which is
                        // what `hypothetical` is.
                        var minContent = await CssLayoutEngine.GetMinContentWidth(g, box);
                        // Add the same sub-pixel epsilon the inline-only branch above uses (see its
                        // comment) and for the same reason: this max-content value is computed by
                        // CssBox.GetMinMaxWidth/GetMinMaxSumWords, a recursive per-descendant walk that
                        // resets and re-accumulates its running sum at every block boundary in the
                        // subtree - a different floating-point addition order/grouping than
                        // LineContentWidth's flat per-line loop, even though both sum the same cached
                        // per-word widths. That sum is written back as this item's real CSS width a few
                        // lines below and re-laid-out for real; the real line-wrap fit-check (FlowBox,
                        // CssLayoutEngine.cs) uses a strict `>` with zero tolerance, so a shortfall of
                        // even a few ULPs wraps text that fits (#1154).
                        var maxIntrinsicWidth = await CssLayoutEngine.GetMaxContentWidth(g, box) + 0.01;
                        maxContent = Math.Max(
                            minContent,
                            Math.Min(maxIntrinsicWidth, naturalMain));
                    }
                    // min-width constrains content width; outer minimum = min-width + padding + border. An item that grows keeps
                    // its content size as the flex base size, however small: the minimum is applied to the size it ends up
                    // with (ClampMainAxis in DistributeFlex), not to what the free space is shared on top of (§9.2 and §9.7).
                    if (box.MinWidth != "0" && CssValueParser.IsValidLength(box.MinWidth) && ParseFloat(box.FlexGrow) <= 0)
                    {
                        double minOuter = CssValueParser.ParseLength(box.MinWidth, mainSize, box) + MainBoxSizeIncluded(box);
                        maxContent = Math.Max(maxContent, minOuter);
                    }
                    // A growing item whose content is wider than its max-width is that wide (its hypothetical size, §9.2), which is what
                    // decides that the line grows rather than shrinks; the loop in GrowAgainstAutoMinimums then holds it there.
                    if (ParseFloat(box.FlexGrow) > 0 && CssValueParser.IsValidLength(box.MaxWidth))
                        maxContent = Math.Min(maxContent, CssValueParser.ParseLength(box.MaxWidth, mainSize, box) + MainBoxSizeIncluded(box));
                    hypothetical = maxContent;
                }
                else
                {
                    // Main axis physical Y: ActualBoxSizingHeight is the natural content height (not container-fill).
                    hypothetical = naturalMain;
                }

                return new FlexItem(box, naturalMain, hypothetical);
            }

            // Layout at hypothetical size so we get an accurate cross-axis dimension. hypothetical is
            // always an outer size (see each branch above); box.Width/Height must hold whatever
            // MainBoxSizeIncluded's own box-sizing contract expects - content size (outer - padding -
            // border) for content-box, the outer size directly for border-box.
            string? savedDim = null;
            if (hypothetical > 0)
            {
                double cssContentSize = Math.Max(0, hypothetical - MainBoxSizeIncluded(box));
                if (_mainAxisIsPhysicalX) { savedDim = box.Width;  box.Width  = FormatLayoutUnits(cssContentSize, box); }
                else                      { savedDim = box.Height; box.Height = FormatLayoutUnits(cssContentSize, box); }
            }

            box.Location = new PaintPoint(_flexBox.ClientLeft, _flexBox.ClientTop);
            box.ActualBottom = box.Location.Y;
            // See the identical reset above: this item can be measured more than once per generation.
            box.RectanglesReset();
            await PerformLayoutBlockified(g, box);

            if (savedDim != null)
            {
                if (_mainAxisIsPhysicalX) box.Width  = savedDim;
                else                      box.Height = savedDim;
            }

            // NaturalMainSize = what PerformLayout actually produced (used to detect resize need)
            double naturalMain2 = _mainAxisIsPhysicalX ? box.ActualBoxSizingWidth : box.ActualBoxSizingHeight;

            // An item that grows and was given a zero basis (`flex: 1 1 0px`) in a column of auto height is still floored at its content height by
            // `min-height: auto` (CSS Flexbox 1 section 4.5): the container is as tall as its items, so nothing else would size it.
            if (mainSizeIndefinite && !_mainAxisIsPhysicalX && hypothetical < naturalMain2 && ParseFloat(box.FlexGrow) > 0
                && string.Equals(box.MinHeight, Keywords.Auto, StringComparison.OrdinalIgnoreCase)
                && box.Overflow.Value == Css.Overflow.Visible && !box.IsImage)
                hypothetical = naturalMain2;

            return new FlexItem(box, naturalMain2, hypothetical);
        }

        // ─── Phase 3: line collection ─────────────────────────────────────────────

        /// <summary>
        /// The room an item may overrun a line by and still count as fitting. An item's hypothetical size carries a sub-pixel epsilon of its own
        /// (see <see cref="MeasureItem"/>), so a row that is itself an item of another flex container, sized from the sum of its items, is
        /// short of them by one epsilon per item and wrapped its last item for nothing - the page's footer, `© ... Reserved.` over `Privacy Policy`.
        /// </summary>
        private static double FitSlack(int itemsOnLine) => 0.01 * (itemsOnLine + 1);

        private async ValueTask<List<FlexLine>> CollectLines(Canvas g, List<FlexItem> items, double mainSize)
        {
            if (!_isWrap)
                return [new FlexLine(items)];

            double mainGap = ParseMainGap(mainSize);
            var lines = new List<FlexLine>();
            var current = new List<FlexItem>();
            double used = 0;

            foreach (var item in items)
            {
                double itemMain = await LineBreakingSize(g, item)
                    + item.MarginBefore + item.MarginAfter;
                if (current.Count > 0 && used + mainGap + itemMain > mainSize + FitSlack(current.Count))
                {
                    lines.Add(new FlexLine(current));
                    current = [];
                    used = 0;
                }
                if (current.Count > 0) used += mainGap;
                current.Add(item);
                used += itemMain;
            }

            if (current.Count > 0)
                lines.Add(new FlexLine(current));

            return lines;
        }

        /// <summary>
        /// The size an item counts for when a wrapping container decides where its lines break: its hypothetical main size,
        /// which CSS Flexbox 1 §9.3 step 5 defines as the flex base size clamped by the item's minimum and maximum. For a row
        /// the minimum is the automatic one (§4.5), so an item with a basis of 0 still takes the room of its longest word and
        /// a line it would not fit on breaks before it; sizing the line afterwards cannot undo a break that was never made.
        /// A column container keeps the hypothetical size (its automatic minimum needs a layout of its own to learn).
        /// </summary>
        private async ValueTask<double> LineBreakingSize(Canvas g, FlexItem item)
        {
            if (!_mainAxisIsPhysicalX) return item.HypotheticalMainSize;
            var minimum = await AutomaticMinimumWidth(g, item.Box, item.MeasuredMainSize);
            return minimum is { } floor ? Math.Max(item.HypotheticalMainSize, floor) : item.HypotheticalMainSize;
        }

        // ─── Phase 4: flexible length resolution ──────────────────────────────────

        /// <summary>Whether <paramref name="box"/> has a definite maximum size on the main axis (<c>max-width</c> or <c>max-height</c>).</summary>
        private bool HasMainMaximum(CssBox box) => CssValueParser.IsValidLength(_mainAxisIsPhysicalX ? box.MaxWidth : box.MaxHeight);

        /// <summary>
        /// Whether <paramref name="item"/>'s automatic minimum size lies above its hypothetical size: on a line that has free
        /// space on the flex base sizes this is the item the minimum raises, which §9.7 treats as frozen at its minimum.
        /// </summary>
        private static bool IsRaisedByMinimum(FlexItem item) => item.AutoMinMainSize > item.HypotheticalMainSize + RaisedTolerance;

        /// <summary>Layout-unit noise below which a minimum is not counted as raising an item.</summary>
        private const double RaisedTolerance = 0.01;

        private async ValueTask ResolveFlexibleLengths(Canvas g, FlexLine line, double mainSize)
        {
            await ResolveAutoMinimums(g, line, mainSize);
            DistributeFlex(line, mainSize);

            foreach (var item in line.Items)
            {
                // Re-layout only when the final size differs from what was used during measurement
                if (Math.Abs(item.FinalMainSize - item.CurrentMainSize) > 0.5)
                    await ResizeItem(g, item, item.FinalMainSize);
            }
        }

        /// <summary>
        /// Resolves each of <paramref name="line"/>'s items' final main size from its hypothetical one -
        /// the arithmetic of CSS Flexbox 1 §9.7, with nothing laid out - so a line that is only being
        /// re-fitted, because its content is already partly on an earlier page, can answer without touching
        /// a box.
        /// </summary>
        private void DistributeFlex(FlexLine line, double mainSize)
        {
            double mainGap = ParseMainGap(mainSize);
            double totalGapSpace = line.Items.Count > 1 ? mainGap * (line.Items.Count - 1) : 0;
            double usedSpace = line.Items.Sum(i =>
                i.HypotheticalMainSize + i.MarginBefore + i.MarginAfter);
            double freeSpace = mainSize - usedSpace - totalGapSpace;

            // An item whose automatic minimum size (§4.5) is what stops it shrinking is frozen at that size
            // and the line's remaining items take up the rest of the shrink (§9.7), so the one pass below
            // is replaced by the freezing loop. A line with no such item keeps the single pass.
            var hasAutoMinimum = freeSpace < 0 && line.Items.Any(i => i.AutoMinMainSize > 0);

            // A line that has free space on the flex base sizes but whose items, once each is raised to its automatic
            // minimum, no longer fit shrinks instead (§9.7 step 1 sums the hypothetical sizes, which the minimum has
            // already clamped): the raised items are frozen at their minimum and the others give up the overflow.
            var flooredSpace = line.Items.Sum(i =>
                Math.Max(i.HypotheticalMainSize, i.AutoMinMainSize) + i.MarginBefore + i.MarginAfter);
            if (freeSpace >= 0 && flooredSpace > mainSize - totalGapSpace + 1e-9 && line.Items.Any(IsRaisedByMinimum))
                hasAutoMinimum = true;
            if (hasAutoMinimum) ShrinkAgainstAutoMinimums(line, mainSize, mainSize - totalGapSpace);

            // The same for a line that grows: an item whose share of the free space leaves it under its automatic minimum
            // is frozen at that minimum and the others take the rest (§9.7). Only items that would violate are marked.
            // An explicit min-width above an item's flex base size can leave it under that minimum too, and an item whose share would
            // take it past its max-width is held there and the rest is shared by the others, so either one sends the line through the
            // same loop; a line with neither keeps the plain arithmetic.
            var growsAgainstMinimum = freeSpace > 0 && !hasAutoMinimum && line.Items.Any(i => IsRaisedByMinimum(i)
                || ClampMainAxis(i.Box, 0, mainSize) > i.HypotheticalMainSize + RaisedTolerance
                || HasMainMaximum(i.Box));
            if (growsAgainstMinimum) GrowAgainstAutoMinimums(line, mainSize, mainSize - totalGapSpace);

            foreach (var item in line.Items)
            {
                double final;
                if (growsAgainstMinimum)
                {
                    final = item.FinalMainSize;
                }
                else if (freeSpace > 0 && !hasAutoMinimum)
                {
                    double totalGrow = line.Items.Sum(i => ParseFloat(i.Box.FlexGrow));
                    var grow = ParseFloat(item.Box.FlexGrow);
                    final = totalGrow > 0
                        ? item.HypotheticalMainSize + ScaleByFactorSum(freeSpace, freeSpace, totalGrow) * (grow / totalGrow)
                        : item.HypotheticalMainSize;
                }
                else if (hasAutoMinimum)
                {
                    final = item.FinalMainSize;
                }
                else if (freeSpace < 0)
                {
                    double totalShrink = line.Items.Sum(i =>
                        ParseFloat(i.Box.FlexShrink) * i.HypotheticalMainSize);
                    var totalShrinkFactor = line.Items.Sum(i => ParseFloat(i.Box.FlexShrink));
                    var shrinkFactor = ParseFloat(item.Box.FlexShrink) * item.HypotheticalMainSize;
                    final = totalShrink > 0
                        ? Math.Max(0, item.HypotheticalMainSize + ScaleByFactorSum(freeSpace, freeSpace, totalShrinkFactor) * (shrinkFactor / totalShrink))
                        : item.HypotheticalMainSize;
                }
                else
                {
                    final = item.HypotheticalMainSize;
                }

                // An item raised to its automatic minimum that still fits with the rest of its line is held there (§4.5, §9.7 step 2 freezes
                // an item that cannot flex at its hypothetical size, which the minimum has clamped).
                if (!growsAgainstMinimum && !hasAutoMinimum) final = Math.Max(final, item.AutoMinMainSize);

                final = ClampMainAxis(item.Box, final, mainSize);
                item.FinalMainSize = final;

                // For a column-direction container the main axis is height, and a flex item's used main
                // size is always definite once resolved (CSS Flexbox 1 SS9.7) - there is no "auto main
                // size" once this algorithm has run. Durably record it so a percentage-height descendant
                // can resolve against it (CssLayoutEngine.IsHeightDefinite/ResolveDefiniteHeightValue,
                // issue #1167) - Height's own CSS string only ever reflects this transiently, inside
                // ResizeItem's own temporary set/relayout/revert below.
                if (!_mainAxisIsPhysicalX)
                {
                    item.Box.AlgorithmicDefiniteHeight = final;
                    item.Box.ShrunkByFlexBelowContent = final < item.NaturalMainSize - 0.5;
                }
            }
        }

        /// <summary>
        /// CSS Flexbox 1 §9.7 step 4c: when the unfrozen items' flex factors (the raw <c>flex-grow</c> or <c>flex-shrink</c> values, not the
        /// shrink weights scaled by the base size) add up to less than one, only that fraction of the initial free space is shared out,
        /// provided it is smaller in magnitude than what remains.
        /// </summary>
        /// <param name="initialFreeSpace">The free space of the line before any item was resolved.</param>
        /// <param name="remainingFreeSpace">The free space left with the frozen items at their target sizes.</param>
        /// <param name="factorSum">The sum of the unfrozen items' flex factors.</param>
        /// <returns>The free space to distribute.</returns>
        private static double ScaleByFactorSum(double initialFreeSpace, double remainingFreeSpace, double factorSum)
        {
            if (factorSum <= 0 || factorSum >= 1) return remainingFreeSpace;

            var fraction = initialFreeSpace * factorSum;
            return Math.Abs(fraction) < Math.Abs(remainingFreeSpace) ? fraction : remainingFreeSpace;
        }

        /// <summary>
        /// CSS Flexbox 1 §9.7's resolution of a line that shrinks, for a line holding an item with a
        /// non-zero automatic minimum size: an item that would shrink below its minimum is frozen at it
        /// (a min violation) and the shrink it cannot take is shared by the items still free to shrink. A line that
        /// starts with free space but ends up too wide once its items are raised to their minimums is resolved here
        /// too, with the raised items frozen at their minimum from the start.
        /// </summary>
        /// <param name="line">The line; each item's <see cref="FlexItem.FinalMainSize"/> receives its size.</param>
        /// <param name="mainSize">The container's main size, the basis percentage minimums resolve against.</param>
        /// <param name="availableForItems">The main size less the gaps between the items.</param>
        private void ShrinkAgainstAutoMinimums(FlexLine line, double mainSize, double availableForItems)
        {
            var items = line.Items;
            var frozen = new bool[items.Count];
            var violated = new bool[items.Count];
            var sizes = new double[items.Count];
            var minimums = new double[items.Count];

            for (var i = 0; i < items.Count; i++)
            {
                sizes[i] = items[i].HypotheticalMainSize;
                minimums[i] = Math.Max(ClampMainAxis(items[i].Box, 0, mainSize), items[i].AutoMinMainSize);

                // A minimum above the hypothetical size only exists on a line that had free space before the minimums
                // were applied: that item's hypothetical size is its minimum, so it starts out frozen there (§9.7
                // step 3, flex base size < hypothetical main size).
                if (IsRaisedByMinimum(items[i]))
                {
                    frozen[i] = true;
                    sizes[i] = minimums[i];
                }
            }

            double initialFreeSpace = 0;
            for (var pass = 0; pass <= items.Count; pass++)
            {
                double frozenSpace = 0, unfrozenHypothetical = 0, totalShrink = 0, totalShrinkFactor = 0;
                for (var i = 0; i < items.Count; i++)
                {
                    var margins = items[i].MarginBefore + items[i].MarginAfter;
                    if (frozen[i]) { frozenSpace += sizes[i] + margins; continue; }
                    unfrozenHypothetical += items[i].HypotheticalMainSize + margins;
                    totalShrink += ParseFloat(items[i].Box.FlexShrink) * items[i].HypotheticalMainSize;
                    totalShrinkFactor += ParseFloat(items[i].Box.FlexShrink);
                }

                var remaining = availableForItems - frozenSpace - unfrozenHypothetical;
                if (pass == 0) initialFreeSpace = remaining;
                remaining = ScaleByFactorSum(initialFreeSpace, remaining, totalShrinkFactor);
                double totalViolation = 0;
                for (var i = 0; i < items.Count; i++)
                {
                    violated[i] = false;
                    if (frozen[i]) continue;

                    var factor = ParseFloat(items[i].Box.FlexShrink) * items[i].HypotheticalMainSize;
                    var tentative = totalShrink > 0
                        ? items[i].HypotheticalMainSize + remaining * (factor / totalShrink)
                        : items[i].HypotheticalMainSize;
                    var clamped = Math.Max(minimums[i], Math.Max(0, tentative));
                    sizes[i] = clamped;
                    totalViolation += clamped - tentative;
                    violated[i] = clamped > tentative + 1e-9;
                }

                // Only min violations are possible while shrinking. With none, every size is final.
                if (totalViolation <= 1e-9)
                    break;

                for (var i = 0; i < items.Count; i++)
                    if (violated[i]) frozen[i] = true;
            }

            for (var i = 0; i < items.Count; i++)
                items[i].FinalMainSize = ClampMainAxis(items[i].Box, sizes[i], mainSize);
        }

        /// <summary>
        /// CSS Flexbox 1 §9.7's resolution of a line that has free space, for a line holding an item whose share would leave it
        /// under its minimum size (automatic or <c>min-width</c>) or over its maximum: the violating items are frozen at the limit
        /// they hit and the free space they cannot use, or the room they leave, is shared by the items still free to grow.
        /// </summary>
        private void GrowAgainstAutoMinimums(FlexLine line, double mainSize, double availableForItems)
        {
            var items = line.Items;
            var frozen = new bool[items.Count];
            var sizes = new double[items.Count];
            var minimums = new double[items.Count];
            var maximums = new double[items.Count];

            for (var i = 0; i < items.Count; i++)
            {
                sizes[i] = items[i].HypotheticalMainSize;
                minimums[i] = Math.Max(ClampMainAxis(items[i].Box, 0, mainSize), items[i].AutoMinMainSize);

                // Where min and max conflict, min wins (ClampMainAxis).
                maximums[i] = Math.Max(minimums[i], ClampMainAxis(items[i].Box, double.MaxValue, mainSize));
            }

            var minViolated = new bool[items.Count];
            var maxViolated = new bool[items.Count];

            double initialFreeSpace = 0;
            for (var pass = 0; pass <= items.Count; pass++)
            {
                double frozenSpace = 0, unfrozenHypothetical = 0, totalGrow = 0;
                for (var i = 0; i < items.Count; i++)
                {
                    var margins = items[i].MarginBefore + items[i].MarginAfter;
                    if (frozen[i]) { frozenSpace += sizes[i] + margins; continue; }
                    unfrozenHypothetical += items[i].HypotheticalMainSize + margins;
                    totalGrow += ParseFloat(items[i].Box.FlexGrow);
                }

                var remaining = availableForItems - frozenSpace - unfrozenHypothetical;
                if (pass == 0) initialFreeSpace = remaining;
                remaining = ScaleByFactorSum(initialFreeSpace, remaining, totalGrow);
                double totalViolation = 0;
                for (var i = 0; i < items.Count; i++)
                {
                    minViolated[i] = false;
                    maxViolated[i] = false;
                    if (frozen[i]) continue;

                    var tentative = totalGrow > 0 && remaining > 0
                        ? items[i].HypotheticalMainSize + remaining * (ParseFloat(items[i].Box.FlexGrow) / totalGrow)
                        : items[i].HypotheticalMainSize;
                    sizes[i] = Math.Min(maximums[i], Math.Max(minimums[i], tentative));
                    totalViolation += sizes[i] - tentative;
                    minViolated[i] = sizes[i] > tentative + 1e-9;
                    maxViolated[i] = sizes[i] < tentative - 1e-9;
                }

                // §9.7 step 4: freeze the items that violated their minimum when the total violation is positive, those that violated
                // their maximum when it is negative, and all of them when it is zero.
                var freezeMinViolators = totalViolation > -1e-9;
                var freezeMaxViolators = totalViolation < 1e-9;
                var anyViolation = false;
                for (var i = 0; i < items.Count; i++)
                {
                    if (frozen[i] || !(freezeMinViolators && minViolated[i] || freezeMaxViolators && maxViolated[i])) continue;

                    frozen[i] = true;
                    anyViolation = true;
                }

                if (!anyViolation) break;
            }

            for (var i = 0; i < items.Count; i++)
                items[i].FinalMainSize = ClampMainAxis(items[i].Box, sizes[i], mainSize);
        }

        /// <summary>
        /// Gives each item of an overflowing row its automatic minimum size (CSS Flexbox 1 §4.5), the size
        /// <c>min-width: auto</c> stops it shrinking below.
        /// </summary>
        /// <remarks>
        /// Only a row whose main axis is physical X is covered, and only when the line overflows or has a growing item
        /// (an exactly full line included, where a minimum can still push it past its container), since nothing else
        /// resizes an item. A scroll container's is zero, as is that of any item whose
        /// <c>min-width</c> is not <c>auto</c>. Otherwise it is the smaller of the specified size (when
        /// <c>width</c> is a definite length) and the content size suggestion (the min-content width), less
        /// than the definite <c>max-width</c>; a replaced element with a percentage width is compressible and
        /// has none. The size is an outer size, like <see cref="FlexItem.HypotheticalMainSize"/>.
        /// </remarks>
        private async ValueTask ResolveAutoMinimums(Canvas g, FlexLine line, double mainSize)
        {
            var container = line.MainSize ?? mainSize;
            var used = line.Items.Count > 1 ? ParseMainGap(container) * (line.Items.Count - 1) : 0;
            foreach (var item in line.Items)
                used += item.HypotheticalMainSize + item.MarginBefore + item.MarginAfter;
            var overflows = used > container;

            // A line with room to spare grows its items, and one whose growing items would end under their minimum is
            // resolved like an overflowing one (so is a line that exactly fills its container, once a minimum raises an item).
            // A line that neither overflows nor grows has nothing to floor.
            var grows = !overflows && line.Items.Any(i => ParseFloat(i.Box.FlexGrow) > 0);

            // A wrapping row has already broken its lines on the floored sizes (LineBreakingSize), so an item moved to a line of
            // its own because its minimum did not fit the one before is floored on that line too; left at its basis (0 for
            // `flex: 0`) it would be laid out empty.
            var raisedByWrap = _isWrap && _mainAxisIsPhysicalX;

            // A row whose items fit and none of which grows is floored too: §4.5 clamps each item's hypothetical size by its automatic
            // minimum, and §9.7 compares the sum of those with the container, so an item shrunk to nothing beside a wide one is raised
            // to its minimum and the line then gives that room back. A column is left alone: in an auto-height one every item is already
            // its content height, so the minimum would only cost a second layout of each item.
            var floorsAFittingRow = _mainAxisIsPhysicalX;
            if (!overflows && !grows && !raisedByWrap && !floorsAFittingRow) return;

            if (!_mainAxisIsPhysicalX)
            {
                await ResolveColumnAutoMinimums(g, line, container, overflows);
                return;
            }

            foreach (var item in line.Items)
            {
                // A non-shrinking item is raised to its automatic minimum too (§4.5 clamps the hypothetical size, which §9.7 freezes it at): skipped,
                // `flex: 0 0 80px` beside a growing sibling with a long word was left at 80 and its word ran into the sibling's.
                if (await AutomaticMinimumWidth(g, item.Box, container) is { } minimum)
                    RecordAutoMinimum(item, minimum);
            }
        }

        /// <summary>
        /// The automatic minimum width (CSS Flexbox 1 §4.5) of a row item as an outer size, or null when it has none: its
        /// <c>min-width</c> is not <c>auto</c>, it is a scroll container, or it is a replaced element with a percentage
        /// width (compressible). The smaller of the specified size (a definite <c>width</c>; a percentage one resolves
        /// against <paramref name="container"/>, the line's main size) and the content size suggestion (the min-content
        /// width), less than the definite <c>max-width</c>.
        /// </summary>
        private async ValueTask<double?> AutomaticMinimumWidth(Canvas g, CssBox box, double container)
        {
            if (!string.Equals(box.MinWidth, Keywords.Auto, StringComparison.OrdinalIgnoreCase)
                || box.Overflow.Value != Css.Overflow.Visible)
                return null;
            if (box.IsImage && box.Width.EndsWith('%')) return null;

            var minimum = await CssLayoutEngine.GetMinContentWidth(g, box);
            if (CssValueParser.IsValidLength(box.Width))
                minimum = Math.Min(minimum, CssValueParser.ParseLength(box.Width, container, box) + MainBoxSizeIncluded(box));
            if (CssValueParser.IsValidLength(box.MaxWidth))
                minimum = Math.Min(minimum, CssValueParser.ParseLength(box.MaxWidth, container, box) + MainBoxSizeIncluded(box));
            return minimum;
        }

        /// <summary>
        /// <see cref="ResolveAutoMinimums"/> for a column container: <c>min-height: auto</c> stops an item of an overflowing
        /// line shrinking below its content height (CSS Flexbox 1 §4.5), or below its definite <c>height</c> when that is
        /// smaller. Scroll containers, items with a <c>min-height</c> of their own and items that cannot shrink have none.
        /// </summary>
        /// <remarks>
        /// The content height is the height the item lays out to with <c>height: auto</c> at its cross size. An item whose
        /// hypothetical size came from <c>height</c> or <c>flex-basis</c> is laid out that way once more to learn it, and
        /// then laid out again at its hypothetical size, so the box is left as <see cref="MeasureItem"/> left it.
        /// </remarks>
        private async ValueTask ResolveColumnAutoMinimums(Canvas g, FlexLine line, double container, bool overflows)
        {
            foreach (var item in line.Items)
            {
                var box = item.Box;
                if (!string.Equals(box.MinHeight, Keywords.Auto, StringComparison.OrdinalIgnoreCase)
                    || box.Overflow.Value != Css.Overflow.Visible
                    || (overflows && ParseFloat(box.FlexShrink) <= 0))
                    continue;
                var content = item.NaturalMainSize;
                var heightIsDefinite = CssValueParser.IsValidLength(box.Height);
                // NaturalMainSize is the content height when nothing but auto layout sized the item: no height, and a
                // basis that is auto/content (or zero, where MeasureItem lays the item out at its own height).
                var hypotheticalFromAuto = !heightIsDefinite
                    && ((!box.FlexBasis.Value.IsValue && box.FlexBasis.Value.Keyword is not FlexBasisKeyword.Stretch
                         && ParseFloat(box.FlexGrow) <= 0)
                        || item.HypotheticalMainSize == 0);

                if (box.IsImage)
                {
                    // A replaced item's content size is its natural height, not the height its stretched width gave it, and the
                    // specification gives it a transferred minimum of its own: see ReplacedContentSuggestionAsync.
                    if (await ReplacedContentSuggestionAsync(g, item, container) is not { } suggestion) continue;
                    content = suggestion;
                }
                else if (!hypotheticalFromAuto)
                {
                    var saved = box.Height;
                    box.Height = Keywords.Auto;
                    box.Location = new PaintPoint(_flexBox.ClientLeft, _flexBox.ClientTop);
                    box.ActualBottom = box.Location.Y;
                    box.RectanglesReset();
                    await PerformLayoutBlockified(g, box);
                    content = box.ActualBoxSizingHeight;
                    box.Height = saved;

                    await ResizeItem(g, item, item.HypotheticalMainSize);
                }

                var minimum = content;
                // A percentage height is a specified size only when its basis, the container's height, is definite (css-sizing-3: it
                // behaves as auto otherwise, and an auto-height column has no height before its items are laid out), and then it is
                // resolved against the container's main size like a length is (§4.5; Chromium ResolveMainBlockLength, Gecko IsAutoBSize).
                if (heightIsDefinite && (!box.Height.EndsWith('%') || CssLayoutEngine.IsHeightDefinite(_flexBox)))
                    minimum = Math.Min(minimum, CssValueParser.ParseLength(box.Height, container, box) + MainBoxSizeIncluded(box));
                if (CssValueParser.IsValidLength(box.MaxHeight))
                    minimum = Math.Min(minimum, CssValueParser.ParseLength(box.MaxHeight, container, box) + MainBoxSizeIncluded(box));

                RecordAutoMinimum(item, minimum);
            }
        }

        /// <summary>
        /// The size a replaced column item's <c>min-height: auto</c> starts from (CSS Flexbox 1 §4.5): the smaller of its content size
        /// suggestion, the natural height of the picture, and its transferred size suggestion, the height its aspect ratio gives the
        /// width the author specified. Null when it has neither (no natural height and no definite width), where nothing floors it.
        /// </summary>
        /// <remarks>
        /// The natural height is not <see cref="FlexItem.NaturalMainSize"/>: for a picture stretched across the cross axis that is the
        /// height its stretched width gave it, and flooring at it would stop the picture shrinking at all. A stretched width is not a
        /// definite cross size either, so it gives no transferred suggestion; a percentage width is left out for the same reason the
        /// row rule leaves it out (it is compressible).
        /// </remarks>
        private async ValueTask<double?> ReplacedContentSuggestionAsync(Canvas g, FlexItem item, double container)
        {
            var box = item.Box;
            if (await CssLayoutEngineGrid.GetReplacedNaturalSizeAsync(g, box) is not { } natural) return null;

            var verticalExtras = box.ActualPaddingTop + box.ActualPaddingBottom + box.ActualBorderTopWidth + box.ActualBorderBottomWidth;
            double? suggestion = natural.HeightUnits is { } naturalHeight ? naturalHeight + verticalExtras : null;

            if (CssValueParser.IsValidLength(box.Width) && !box.Width.EndsWith('%') && natural.Ratio is > 0 and var ratio)
            {
                var horizontalExtras = box.ActualPaddingLeft + box.ActualPaddingRight + box.ActualBorderLeftWidth + box.ActualBorderRightWidth;
                var outerWidth = CssValueParser.ParseLength(box.Width, container, box) + CrossBoxSizeIncluded(box);
                var transferred = Math.Max(0, outerWidth - horizontalExtras) / ratio + verticalExtras;
                suggestion = suggestion is { } fromContent ? Math.Min(fromContent, transferred) : transferred;
            }

            return suggestion;
        }

        /// <summary>
        /// Stores <paramref name="minimum"/> as the item's automatic minimum. One above the item's flex base size raises it
        /// (§9.7 step 3 freezes such an item at its minimum), on an overflowing line as on one with room to spare: a basis of 0
        /// next to content that already fills the line still leaves the item its content (see <see cref="DistributeFlex"/>).
        /// </summary>
        private static void RecordAutoMinimum(FlexItem item, double minimum) => item.AutoMinMainSize = minimum;

        /// <summary>
        /// Whether a column item's flex base size comes from its content: no length <c>flex-basis</c> and no length <c>height</c> (a percentage of
        /// either is indefinite in a container whose height is auto, css-flexbox-1 §9.2 step 3).
        /// </summary>
        private static bool IsSizedByItsContent(CssBox box)
        {
            var flexBasis = box.FlexBasis.Value;
            if (flexBasis.Value is { IsCalc: false, Length.Type: not Length.Unit.Percent }) return false;
            if (flexBasis.Value is { IsCalc: true, CalcText: { } calc } && !calc.Contains('%')) return false;
            if (flexBasis.Keyword is FlexBasisKeyword.Content) return true;
            return !HasALengthHeight(box);
        }

        /// <summary>Whether <paramref name="box"/> has a <c>height</c> that is a length (a percentage is indefinite in a container whose height is auto).</summary>
        private static bool HasALengthHeight(CssBox box) => CssValueParser.IsValidLength(box.Height) && !CssValueParser.DependsOnPercentage(box.Height);

        private async ValueTask ResizeItem(Canvas g, FlexItem item, double finalSize)
        {
            // finalSize is the outer size (content + padding + border); the CSS property takes a
            // content-box value for content-box items but the full outer size for border-box items
            // (MainBoxSizeIncluded resolves which, per axis).
            string saved;
            double cssContentSize = Math.Max(0, finalSize - MainBoxSizeIncluded(item.Box));
            if (_mainAxisIsPhysicalX)
            {
                saved = item.Box.Width;
                item.Box.Width = FormatLayoutUnits(cssContentSize, item.Box);
            }
            else
            {
                saved = item.Box.Height;
                item.Box.Height = FormatLayoutUnits(cssContentSize, item.Box);
            }

            item.Box.Location = new PaintPoint(_flexBox.ClientLeft, _flexBox.ClientTop);
            item.Box.ActualBottom = item.Box.Location.Y;
            item.Box.RectanglesReset();
            await PerformLayoutBlockified(g, item.Box);

            if (_mainAxisIsPhysicalX) item.Box.Width  = saved;
            else                      item.Box.Height = saved;

            item.LaidOutMainSize = finalSize;
        }

        // ─── Phase 4b: column cross-axis (width) shrink-to-fit ────────────────────

        /// <summary>
        /// For a column-direction flex item whose resolved alignment is not <c>stretch</c> and whose width is
        /// auto, re-lays the item out at its fit-content (max-content, capped at the container cross size)
        /// width, so <c>ActualBoxSizingWidth</c> reflects the content width instead of the
        /// container-fill width a blockified auto-width block produces. This is what lets the existing
        /// cross-axis positioning (<see cref="ComputeCrossOffsets"/>/<see cref="AssignLocations"/>) actually
        /// center / end-align / start-align the item (CSS Flexbox 1 §7.5 hypothetical cross size, §8.3). A
        /// stretch item (or the default, since <c>align-items</c> defaults to <c>normal</c> ≡ stretch) is left
        /// full-width, and a definite-width item is left at its width.
        /// </summary>
        private async ValueTask ShrinkColumnItemToContentWidth(Canvas g, FlexItem item, double containerCrossSize, double mainSize)
        {
            var box = item.Box;

            // Resolve the item's effective cross-axis alignment (same idiom as ComputeCrossOffsets).
            var align = box.AlignSelf.Value == AlignItem.Auto ? _flexBox.AlignItems.Value : box.AlignSelf.Value;

            // An item with an auto cross margin is never stretched (§8.3: stretch needs "neither of the
            // cross-axis margins" to be auto), so it takes its fit-content width whatever its alignment says -
            // that is what leaves the free space its auto margin will absorb.
            if (align is AlignItem.Stretch or AlignItem.Normal && !HasAutoCrossMargin(box)) return;

            // Only auto-width items shrink; a definite width is already the item's cross size.
            if (CssValueParser.IsValidLength(box.Width)) return;

            // Available cross size: the container's inner width minus the item's own cross margins (0 when
            // the container cross size is unknown → no cap). Subtracting the margins keeps an overflowing item
            // (content wider than the container) at the container-minus-margins width block layout already
            // gave it, rather than re-expanding it to the full container width and pushing the margins into
            // overflow. An auto margin counts as 0 here - it is what will absorb whatever is left.
            double crossMargins = CrossMarginBefore(box) + CrossMarginAfter(box);
            double available = containerCrossSize > 0 ? Math.Max(0, containerCrossSize - crossMargins) : double.MaxValue;
            double fitOuter = await CssLayoutEngine.GetFitContentWidth(g, box, available);

            // Clamp by the cross-axis min/max-width (outer sizes), min winning over max per CSS 2.1 §10.4.
            double crossPaddingBorder = box.ActualPaddingLeft + box.ActualPaddingRight
                                        + box.ActualBorderLeftWidth + box.ActualBorderRightWidth;
            if (CssValueParser.IsValidLength(box.MaxWidth))
                fitOuter = Math.Min(fitOuter, CssValueParser.ParseLength(box.MaxWidth, containerCrossSize, box) + crossPaddingBorder);
            if (box.MinWidth != "0" && CssValueParser.IsValidLength(box.MinWidth))
                fitOuter = Math.Max(fitOuter, CssValueParser.ParseLength(box.MinWidth, containerCrossSize, box) + crossPaddingBorder);

            // Nothing to do if it already matches (e.g. content wider than the container → full width).
            if (Math.Abs(fitOuter - box.ActualBoxSizingWidth) <= 0.5) return;

            // Re-lay out at the fit-content width, locking the main-axis height to its resolved size —
            // mirroring the column stretch re-layout branch in ComputeCrossOffsets. fitOuter and
            // item.FinalMainSize are both outer sizes; box.Width/Height must hold whatever
            // ActualBoxSizeIncludedWidth/Height's own box-sizing contract expects (content-space for
            // content-box, the full outer size for border-box) — not the item's raw padding/border,
            // which a border-box item's own Width/Height must not have subtracted at all.
            var savedWidth = box.Width;
            var savedHeight = box.Height;
            box.Width = FormatLayoutUnits(Math.Max(0, fitOuter - box.ActualBoxSizeIncludedWidth), box);
            box.Height = FormatLayoutUnits(Math.Max(0, item.FinalMainSize - MainBoxSizeIncluded(box)), box);
            box.Location = new PaintPoint(_flexBox.ClientLeft, _flexBox.ClientTop);
            box.ActualBottom = box.Location.Y;
            box.RectanglesReset();
            await PerformLayoutBlockified(g, box);
            box.Width = savedWidth;
            box.Height = savedHeight;
        }

        // ─── Phase 5: cross sizes ─────────────────────────────────────────────────

        /// <summary>
        /// <paramref name="size"/> held between the container's <c>min</c> and <c>max</c> cross size (height for a row, width for a column), as an inner size. A percentage has nothing to
        /// resolve against while the container's own cross size is not known, so it is not applied.
        /// </summary>
        private double ClampToContainerCrossBounds(double size)
        {
            var max = _mainAxisIsPhysicalX ? _flexBox.MaxHeight : _flexBox.MaxWidth;
            var min = _mainAxisIsPhysicalX ? _flexBox.MinHeight : _flexBox.MinWidth;
            var edges = _mainAxisIsPhysicalX
                ? _flexBox.ActualPaddingTop + _flexBox.ActualPaddingBottom + _flexBox.ActualBorderTopWidth + _flexBox.ActualBorderBottomWidth
                : _flexBox.ActualPaddingLeft + _flexBox.ActualPaddingRight + _flexBox.ActualBorderLeftWidth + _flexBox.ActualBorderRightWidth;
            var includedByBoxSizing = _mainAxisIsPhysicalX ? _flexBox.ActualBoxSizeIncludedHeight : _flexBox.ActualBoxSizeIncludedWidth;

            double Inner(string value) => CssValueParser.ParseLength(value, 0, _flexBox) + includedByBoxSizing - edges;

            if (CssValueParser.IsValidLength(max) && !CssValueParser.DependsOnPercentage(max))
                size = Math.Min(size, Inner(max));
            if (CssValueParser.IsValidLength(min) && !CssValueParser.DependsOnPercentage(min))
                size = Math.Max(size, Inner(min));

            return Math.Max(0, size);
        }

        private double ComputeLineCrossSize(FlexLine line)
        {
            if (line.Items.Count == 0) return 0;
            // The item's outer cross size, with an auto cross margin counted as 0 (§9.4 step 8 - the free
            // space it later absorbs is measured against exactly this line size).
            return line.Items.Max(i =>
                (_mainAxisIsPhysicalX ? i.Box.ActualBoxSizingHeight : i.Box.ActualBoxSizingWidth)
                    + CrossMarginBefore(i.Box) + CrossMarginAfter(i.Box));
        }

        // ─── Phase 6: align-content ───────────────────────────────────────────────

        /// <summary>
        /// Places every line on the cross axis: <c>align-content</c> against the container's free cross
        /// space, then <c>flex-wrap: wrap-reverse</c>'s reversal of the stacking direction.
        /// </summary>
        /// <param name="lines">the container's lines, in flow order</param>
        /// <param name="remaining">free cross space left over once every line has its cross size</param>
        /// <param name="crossGap">the used cross-axis gap between two adjacent lines</param>
        /// <param name="containerCrossSize">the container's inner cross size</param>
        /// <param name="crossSizeIsDefinite">
        /// whether <paramref name="containerCrossSize"/> is the container's own definite size, rather
        /// than a placeholder for one the lines themselves decide. Always true in a column direction,
        /// where the cross axis is the (already resolved) inline one
        /// </param>
        private void DistributeCrossSpace(List<FlexLine> lines, double remaining, double crossGap,
            double containerCrossSize, bool crossSizeIsDefinite)
        {
            if (lines.Count == 0) return;

            double offset = 0;
            switch (_flexBox.AlignContent.Value)
            {
                case AlignContent.FlexEnd:
                case AlignContent.End:
                    offset = remaining;
                    foreach (var l in lines) { l.CrossOffset = offset; offset += l.CrossSize + crossGap; }
                    break;
                case AlignContent.Center:
                    offset = remaining / 2;
                    foreach (var l in lines) { l.CrossOffset = offset; offset += l.CrossSize + crossGap; }
                    break;
                case AlignContent.SpaceBetween:
                {
                    double spacing = lines.Count > 1 ? remaining / (lines.Count - 1) : 0;
                    foreach (var l in lines) { l.CrossOffset = offset; offset += l.CrossSize + crossGap + spacing; }
                    break;
                }
                case AlignContent.SpaceAround:
                {
                    double spacing = remaining / lines.Count;
                    offset = spacing / 2;
                    foreach (var l in lines) { l.CrossOffset = offset; offset += l.CrossSize + crossGap + spacing; }
                    break;
                }
                case AlignContent.SpaceEvenly:
                {
                    double spacing = remaining / (lines.Count + 1);
                    offset = spacing;
                    foreach (var l in lines) { l.CrossOffset = offset; offset += l.CrossSize + crossGap + spacing; }
                    break;
                }
                case AlignContent.Stretch:
                case AlignContent.Normal:
                {
                    double extra = lines.Count > 0 ? remaining / lines.Count : 0;
                    foreach (var l in lines)
                    {
                        l.CrossSize += extra;
                        l.CrossOffset = offset;
                        offset += l.CrossSize + crossGap;
                    }
                    break;
                }
                default: // flex-start / start / baseline (its content-distribution fallback is start, CSS Box Alignment 3 §8.3)
                    foreach (var l in lines) { l.CrossOffset = offset; offset += l.CrossSize + crossGap; }
                    break;
            }

            if (!_isWrapReverse) return;

            // `wrap-reverse` swaps the cross-start and cross-end directions
            // (https://www.w3.org/TR/css-flexbox-1/#flex-wrap-property), so the lines are stacked the
            // other way round — each still occupying its own cross size, in sequence, with whatever
            // align-content put between them. Reflecting each line's placed strip about the middle of
            // the container's cross axis is exactly that stack: it reverses the order while every line
            // keeps its own size and every gap keeps its own width, read in the new direction.
            //
            // Permuting the *offsets* instead — giving line[i] the offset computed for line[n-1-i] —
            // is only the same thing when every line has the same cross size. Where they differ, a line
            // lands at an offset computed for a line of another size and the two overlap, and the
            // container is sized from the wrong end of the stack (issue #458).
            //
            // The reflection is about the container's own cross size, so lines that do not fit overflow
            // the cross-end edge, which wrap-reverse has put at the top (row) / left (column). Only an
            // *indefinite* cross size reflects about the lines' own extent instead — there it is the
            // lines that decide the container's size, so nothing can overflow it. A definite size of
            // zero is a real size and belongs to the first case, not the second.
            double crossExtent = crossSizeIsDefinite
                ? Math.Max(0, containerCrossSize)
                : lines.Max(l => l.CrossOffset + l.CrossSize);

            foreach (var l in lines)
                l.CrossOffset = crossExtent - (l.CrossOffset + l.CrossSize);
        }

        // ─── Phase 7: justify-content ─────────────────────────────────────────────

        private void ComputeMainOffsets(FlexLine line, double mainSize, bool indefiniteMainSize)
        {
            double mainGap = ParseMainGap(mainSize);
            double totalGapSpace = line.Items.Count > 1 ? mainGap * (line.Items.Count - 1) : 0;

            double usedSpace = line.Items.Sum(i =>
                i.FinalMainSize + i.MarginBefore + i.MarginAfter);
            double freeSpace = indefiniteMainSize ? 0 : mainSize - usedSpace - totalGapSpace;
            int n = line.Items.Count;

            // Auto margins on the main axis absorb free space before justify-content runs
            // (spec §8.1). A negative freeSpace (overflow) leaves auto margins at zero.
            int autoMarginCount = line.Items.Sum(i => (i.MarginBeforeAuto ? 1 : 0) + (i.MarginAfterAuto ? 1 : 0));
            if (autoMarginCount > 0 && freeSpace > 0)
            {
                double share = freeSpace / autoMarginCount;
                foreach (var i in line.Items)
                {
                    if (i.MarginBeforeAuto) i.MarginBefore = share;
                    if (i.MarginAfterAuto)  i.MarginAfter  = share;
                }
                freeSpace = 0;
            }

            double startOffset, spacing;
            switch (_flexBox.JustifyContent.Value)
            {
                case JustifyContent.FlexEnd:
                case JustifyContent.End:
                    startOffset = freeSpace; spacing = 0; break;
                // `left`/`right` are physical keywords (CSS Box Alignment 3 §8.3): they fall back to
                // `start` when the main axis isn't parallel to the physical left/right axis at all
                // (_mainAxisIsPhysicalX false - flex-direction: column under horizontal-tb, or row under
                // a vertical writing mode - issue #645), and otherwise push toward flow-end exactly when
                // flow-start does NOT already sit at the requested physical side - _effectiveMainStartIsAtMax
                // gives flow-start's effective physical side (writing-mode's own raw mapping, corrected for
                // row-reverse/column-reverse's flow-start/flow-end swap - the same field AssignLocations'
                // own coordinate formula uses), which composes with the requested side as follows: "Right"
                // pushes unless effective-start is already at the physical-max end (Right, since this only
                // fires when the main axis is physical X); "Left" is the mirror image.
                case JustifyContent.Right:
                    startOffset = _mainAxisIsPhysicalX && !_effectiveMainStartIsAtMax ? freeSpace : 0; spacing = 0; break;
                case JustifyContent.Left:
                    startOffset = _mainAxisIsPhysicalX && _effectiveMainStartIsAtMax ? freeSpace : 0; spacing = 0; break;
                case JustifyContent.Center:
                    startOffset = freeSpace / 2; spacing = 0; break;
                case JustifyContent.SpaceBetween:
                    startOffset = 0; spacing = n > 1 ? freeSpace / (n - 1) : 0; break;
                case JustifyContent.SpaceAround:
                    spacing = n > 0 ? freeSpace / n : 0;
                    startOffset = spacing / 2; break;
                case JustifyContent.SpaceEvenly:
                    spacing = n > 0 ? freeSpace / (n + 1) : 0;
                    startOffset = spacing; break;
                default: // flex-start / start / normal / stretch (no main-axis growth effect here)
                    startOffset = 0; spacing = 0; break;
            }

            double cursor = startOffset;
            foreach (var item in line.Items)
            {
                item.MainOffset = cursor + item.MarginBefore;
                cursor += item.FinalMainSize + item.MarginBefore + item.MarginAfter + mainGap + spacing;
            }
        }

        // ─── Phase 8: align-items / align-self ───────────────────────────────────

        private async ValueTask ComputeCrossOffsets(Canvas g, FlexLine line)
        {
            // Pre-compute baseline offsets for items using baseline alignment. Per spec §8.5,
            // baseline alignment only applies when the cross axis is vertical (row-direction
            // flex); column-direction flex has no text-baseline concept on its cross axis and
            // falls through to the flex-start fallback below. An item's offset is omitted when
            // it has no line-box content anywhere (e.g. an empty or image-only item), which
            // also falls back to flex-start.
            double maxBaseline = 0;
            // The same distance measured to the *other* end: from an item's baseline to its cross-end
            // margin edge. §8.3 flushes the baseline-sharing group against the line's cross-start edge,
            // which `wrap-reverse` has moved to the far side, so the item that lands flush there is the
            // one furthest from the baseline in that direction — not the one with the largest ascent.
            double maxBaselineTail = 0;
            Dictionary<FlexItem, double>? baselineOffsets = null;
            if (_mainAxisIsPhysicalX)
            {
                foreach (var item in line.Items)
                {
                    var itemAlign = item.Box.AlignSelf.Value == AlignItem.Auto ? _flexBox.AlignItems.Value : item.Box.AlignSelf.Value;
                    if (itemAlign != AlignItem.Baseline) continue;

                    // An item placed by its auto cross margins is not aligned by its baseline at all (the
                    // margins override align-self), so it must not pull the shared baseline group around.
                    if (HasAutoCrossMargin(item.Box)) continue;

                    var offset = BaselineAlignment.GetItemBaselineOffset(item.Box);
                    if (offset is null) continue;

                    baselineOffsets ??= [];
                    baselineOffsets[item] = offset.Value;
                    maxBaseline = Math.Max(maxBaseline, offset.Value);
                    maxBaselineTail = Math.Max(maxBaselineTail,
                        item.Box.ActualBoxSizingHeight - offset.Value + item.Box.ActualMarginBottom);
                }
            }

            foreach (var item in line.Items)
            {
                var align = item.Box.AlignSelf.Value == AlignItem.Auto ? _flexBox.AlignItems.Value : item.Box.AlignSelf.Value;

                // Reset every pass, before deciding whether this item's cross axis (row-direction only;
                // height is the main axis under column-direction, recorded separately by
                // ResolveFlexibleLengths) actually stretches this time - a stale value from an earlier
                // pass, or from an alignment that no longer resolves to stretch, must not leak through.
                // The Stretch/Normal case below re-sets this when it does apply.
                if (_mainAxisIsPhysicalX) item.Box.AlgorithmicDefiniteHeight = null;

                // Cross-start's own physical side, from writing-mode alone (CrossBefore/CrossAfter,
                // sharing MainBefore/MainAfter's underlying PhysicalBefore rule), deliberately ignoring
                // _isWrapReverse here too: that swap is handled separately by flushCrossStart/flushCrossEnd
                // below, exactly mirroring how _isReverse never touched the original (pre-writing-mode)
                // Left/Top-only version of this pair either.
                // An auto cross margin reads as 0 here (CrossMarginBefore/After) - see the auto-margin arm just
                // below, which is the one place that shares the line's free space into it.
                double crossMarginBefore = CrossMarginBefore(item.Box);
                double crossMarginAfter = CrossMarginAfter(item.Box);
                double itemCrossSize = _mainAxisIsPhysicalX ? item.Box.ActualBoxSizingHeight : item.Box.ActualBoxSizingWidth;

                // CSS Flexbox 1 §9.4 step 11 (§8.1): an item with an auto margin in the cross axis has it
                // absorb the line's free cross space, and that overrides align-self entirely - the item is
                // not stretched, not centred, not flushed to an edge. Positive free space is shared equally
                // among the auto margins; an item that overflows its line ignores its auto margins and sits
                // at the block-start edge (its start margin - auto or not - is that edge's margin).
                //
                // Deliberately independent of _isWrapReverse: an auto margin names a physical side
                // (CrossBefore/CrossAfter, writing-mode only), so `margin-top: auto` puts a row item at the
                // bottom of its line whichever way the container's lines are stacked. The wrap-reverse swap
                // belongs to the flex-start/flex-end arms below, which this branch bypasses on purpose.
                bool crossBeforeAuto = IsCrossMarginBeforeAuto(item.Box);
                bool crossAfterAuto = IsCrossMarginAfterAuto(item.Box);
                if (crossBeforeAuto || crossAfterAuto)
                {
                    double freeCross = line.CrossSize - itemCrossSize - crossMarginBefore - crossMarginAfter;
                    item.CrossOffset = freeCross <= 0 ? crossMarginBefore
                        : crossBeforeAuto && crossAfterAuto ? freeCross / 2
                        : crossBeforeAuto ? freeCross + crossMarginBefore
                        : crossMarginBefore;
                    continue;
                }

                // `flex-wrap: wrap-reverse` swaps the cross-start and cross-end directions
                // (https://www.w3.org/TR/css-flexbox-1/#flex-wrap-property), and that swap applies inside a
                // line as much as it does to the stack of lines: "flush with the line's cross-start edge"
                // (§8.3) names the *bottom* of a row line under wrap-reverse, and cross-end names its top.
                // So the two flush arms exchange places, while everything else here is unaffected — center
                // is symmetric even with unequal cross margins (the margin box is centred either way), and
                // an item that really stretches fills the line and is on both edges at once.
                //
                // This is a different reversal from the one DistributeCrossSpace applies, which stacks the
                // *lines* the other way round. They compose; applying either one twice cancels it.
                double flushCrossStart = _isWrapReverse
                    ? line.CrossSize - itemCrossSize - crossMarginAfter
                    : crossMarginBefore;
                double flushCrossEnd = _isWrapReverse
                    ? crossMarginBefore
                    : line.CrossSize - itemCrossSize - crossMarginAfter;

                switch (align)
                {
                    case AlignItem.FlexEnd:
                    case AlignItem.End:
                    case AlignItem.SelfEnd:
                        item.CrossOffset = flushCrossEnd;
                        break;
                    case AlignItem.Center:
                        item.CrossOffset = (line.CrossSize - itemCrossSize - crossMarginBefore - crossMarginAfter) / 2
                                         + crossMarginBefore;
                        break;
                    case AlignItem.Stretch:
                    case AlignItem.Normal:
                    {
                        bool canStretch = _mainAxisIsPhysicalX
                            ? !CssValueParser.IsValidLength(item.Box.Height)
                            : !CssValueParser.IsValidLength(item.Box.Width);

                        if (canStretch)
                        {
                            double targetCross = line.CrossSize - crossMarginBefore - crossMarginAfter;
                            double currentCross = _mainAxisIsPhysicalX ? item.Box.ActualBoxSizingHeight : item.Box.ActualBoxSizingWidth;

                            // CSS Flexbox 1 SS9.4 step 7 (stretch): a definite value by construction, for
                            // both single-line and multi-line containers - line.CrossSize is already
                            // resolved by this point regardless. Durably recorded here (rather than only
                            // reflected transiently in item.Box.Height's own string below) so a
                            // percentage-height descendant can resolve against it (issue #1167).
                            if (_mainAxisIsPhysicalX) item.Box.AlgorithmicDefiniteHeight = targetCross;
                            if (Math.Abs(targetCross - currentCross) > 0.5)
                            {
                                if (_mainAxisIsPhysicalX)
                                {
                                    var savedHeight = item.Box.Height;
                                    var savedWidth  = item.Box.Width;
                                    // Cross-axis stretch: set explicit Height for the re-layout but also
                                    // lock the main-axis Width (already-final, box-sizing-aware, from
                                    // ResizeItem) so GetBoxWidth can't fall back to container fill - both
                                    // locked axes hold outer size for border-box, content size for
                                    // content-box, per each axis's own BoxSizeIncluded helper.
                                    double crossContent = Math.Max(0, targetCross - CrossBoxSizeIncluded(item.Box));
                                    item.Box.Height = FormatLayoutUnits(crossContent, item.Box);
                                    item.Box.Width  = FormatLayoutUnits(Math.Max(0, item.FinalMainSize - MainBoxSizeIncluded(item.Box)), item.Box);
                                    item.Box.Location = new PaintPoint(_flexBox.ClientLeft, _flexBox.ClientTop);
                                    item.Box.ActualBottom = item.Box.Location.Y;
                                    item.Box.RectanglesReset();
                                    await PerformLayoutBlockified(g, item.Box);
                                    item.Box.Height = savedHeight;
                                    item.Box.Width  = savedWidth;
                                }
                                else
                                {
                                    var savedWidth  = item.Box.Width;
                                    var savedHeight = item.Box.Height;
                                    // Main axis physical Y: lock cross Width for the re-layout and lock the
                                    // main-axis Height (already-final, box-sizing-aware, from ResizeItem) so
                                    // GetBoxHeight can't fall back to shrink-to-content - both locked axes
                                    // hold outer size for border-box, content size for content-box, per each
                                    // axis's own BoxSizeIncluded helper.
                                    double crossContent = Math.Max(0, targetCross - CrossBoxSizeIncluded(item.Box));
                                    item.Box.Width  = FormatLayoutUnits(crossContent, item.Box);
                                    item.Box.Height = FormatLayoutUnits(Math.Max(0, item.FinalMainSize - MainBoxSizeIncluded(item.Box)), item.Box);
                                    item.Box.Location = new PaintPoint(_flexBox.ClientLeft, _flexBox.ClientTop);
                                    item.Box.ActualBottom = item.Box.Location.Y;
                                    item.Box.RectanglesReset();
                                    await PerformLayoutBlockified(g, item.Box);
                                    item.Box.Width  = savedWidth;
                                    item.Box.Height = savedHeight;
                                }
                            }
                        }
                        // An item that could not stretch (it has a definite cross size) falls back to
                        // flex-start, so it takes the swapped edge with it — that fallback, not an explicit
                        // `align-items: flex-start`, is the common way a wrap-reverse container reaches here.
                        // The cross size is re-read rather than reused from above: the branch that just ran
                        // may have re-laid the item out at the line's cross size, and the swapped edge is
                        // measured against the size the item actually ended up with.
                        //
                        // An item that does fill its line is on both edges at once, and its re-laid-out size
                        // goes through a string round-trip on the way (FormatLayoutUnits), so subtracting it
                        // back off the line's own cross size does not land exactly on the margin it started
                        // from. Below the same 0.5 tolerance the re-layout itself uses, take the margin —
                        // otherwise a stretched item moves by ~1e-4 and redraws its whole border.
                        double stretchedCross = _mainAxisIsPhysicalX ? item.Box.ActualBoxSizingHeight : item.Box.ActualBoxSizingWidth;
                        double stretchedCrossStart = line.CrossSize - stretchedCross - crossMarginAfter;
                        item.CrossOffset = _isWrapReverse && stretchedCrossStart - crossMarginBefore > 0.5
                            ? stretchedCrossStart
                            : crossMarginBefore;
                        break;
                    }
                    case AlignItem.Baseline when baselineOffsets != null && baselineOffsets.TryGetValue(item, out var itemBaseline):
                        // The group's baselines align with each other either way; what the swap changes is
                        // which end of the line the group is flushed against.
                        item.CrossOffset = _isWrapReverse
                            ? line.CrossSize - maxBaselineTail - itemBaseline
                            : crossMarginBefore + (maxBaseline - itemBaseline);
                        break;
                    default: // flex-start / start / self-start / baseline fallback (column-direction, or no discoverable baseline)
                        item.CrossOffset = flushCrossStart;
                        break;
                }
            }
        }

        // ─── Phase 9: final locations ─────────────────────────────────────────────

        private void AssignLocations(List<FlexLine> lines)
        {
            // Each axis's own physical-min/-max coordinates, independent of which end main-start/
            // cross-start actually is - that is resolved separately below (_mainStartIsAtMax/
            // _crossStartIsAtMax), the same split ComputeMainOffsets' justify-content: left/right handling
            // already uses, rather than trying to fold "which coordinate is start" and "which physical
            // side that is" into one pair of variables the way this method did before it had to know
            // about more than horizontal-tb's own ltr Left/Top-is-always-start assumption.
            double mainPhysicalMin = _mainAxisIsPhysicalX ? _flexBox.ClientLeft : _flexBox.ClientTop;
            double mainPhysicalMax = _mainAxisIsPhysicalX ? _flexBox.ClientRight : _flexBox.ClientBottom;
            double crossPhysicalMin = _mainAxisIsPhysicalX ? _flexBox.ClientTop : _flexBox.ClientLeft;
            double crossPhysicalMax = _mainAxisIsPhysicalX ? _flexBox.ClientBottom : _flexBox.ClientRight;

            foreach (var line in lines)
            {
                // A line sized against its own page's measure ends at that measure's edge.
                var lineMainPhysicalMax = _mainAxisIsPhysicalX && line.MainSize is { } lineMainSize
                    ? _flexBox.ClientLeft + lineMainSize
                    : mainPhysicalMax;

                foreach (var item in line.Items)
                {
                    // _effectiveMainStartIsAtMax (ComputeAxisMapping): true when the item nearest
                    // flow-start (MainOffset 0) sits at the axis's physical-max end - the same field
                    // ComputeMainOffsets' justify-content: left/right handling uses - so its position must
                    // be measured backward from mainPhysicalMax instead of forward from mainPhysicalMin.
                    double mainPos = _effectiveMainStartIsAtMax
                        ? lineMainPhysicalMax - item.MainOffset - item.FinalMainSize
                        : mainPhysicalMin + item.MainOffset;

                    // line.CrossOffset/item.CrossOffset are already logical distances from cross-start to
                    // the item's own near (cross-start-side) edge (DistributeCrossSpace's own wrap-reverse
                    // reflection happens in that logical scale). Location.X/Y always names the item's
                    // physical-min-corner edge, so when cross-start is at the axis's physical-max end
                    // (_crossStartIsAtMax), that near edge is the item's physical-*far* edge - subtracting
                    // the item's own cross size, the same way mainPos above subtracts FinalMainSize, is
                    // what recovers the min-corner coordinate Location.X/Y actually needs.
                    double itemCrossSize = _mainAxisIsPhysicalX ? item.Box.ActualBoxSizingHeight : item.Box.ActualBoxSizingWidth;
                    double crossPos = _crossStartIsAtMax
                        ? crossPhysicalMax - line.CrossOffset - item.CrossOffset - itemCrossSize
                        : crossPhysicalMin + line.CrossOffset + item.CrossOffset;

                    double targetX = _mainAxisIsPhysicalX ? mainPos : crossPos;
                    double targetY = _mainAxisIsPhysicalX ? crossPos : mainPos;

                    double dx = targetX - item.Box.Location.X;
                    double dy = targetY - item.Box.Location.Y;

                    if (Math.Abs(dx) > 0.01) item.Box.OffsetLeft(dx);
                    if (Math.Abs(dy) > 0.01) item.Box.OffsetTop(dy);
                }
            }
        }

        // ─── Phase 9b: fragmentation ──────────────────────────────────────────────

        /// <summary>
        /// Moves a flex line onto the next fragmentainer where it would otherwise be cut by the boundary,
        /// and honours the break values declared on its items.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>This is the pass this engine did not have.</b> Every earlier phase lays an item out at the
        /// container's content origin purely to <i>measure</i> it, and
        /// <see cref="AssignLocations"/> translates it into place afterwards — so a break decision taken
        /// during any of them names a position the item is about to be moved away from, which is why they
        /// run with breaking suppressed. Only here are the items where they will finally be, and only
        /// here can the question "does this fit in the fragmentainer?" be asked of the right coordinates.
        /// </para>
        /// <para>
        /// For <b>row/row-reverse</b>, a <b>flex line</b> is what moves, not an item. The line is the row
        /// of items laid out together; moving one of them alone would break the alignment the cross-axis
        /// phases just established, and <see href="https://www.w3.org/TR/css-break-3/#break-between">§3.1</see>'s
        /// break points there are between lines rather than between the items sharing one. In a
        /// single-line container that is every item at once, which is the right answer there too: they
        /// are aligned against each other.
        /// </para>
        /// <para>
        /// For <b>column/column-reverse</b>, the items <i>within</i> one line are the ones stacked in the
        /// block axis — real class-A break points genuinely exist between them (css-flexbox-1 §11) — while
        /// two side-by-side lines share no block-axis relationship at all. So each line is relocated by
        /// its own independent call to <see cref="LineRelocation.Relocate"/>, via
        /// <see cref="BuildColumnItemGroups"/>, rather than one call spanning the whole container: moving
        /// an item in one line must not displace another line beside it (issue #455). The container's own
        /// height grows by whichever line ended up displaced furthest, the same "max across lines" shape
        /// <see cref="DistributeCrossSpace"/>'s cross-axis sizing already uses, since the lines run in
        /// parallel rather than accumulating onto one another the way row-direction lines do.
        /// </para>
        /// <para>
        /// The line (or item) is <i>translated</i> rather than laid out again, which is the choice
        /// <see href="https://github.com/jhaygood86/PeachPDF/issues/332">#332</see> made the other way for
        /// block flow. It has to be: an item's position is not derived from its own layout but assigned by
        /// the engine, so re-flowing it at a new position would change the measurement the container's own
        /// size was computed from. The cost is the one #332 documents — an item whose text had already
        /// crossed the boundary carries the gap with it — and it is why an item that does not fit in a
        /// fragmentainer at all is left alone rather than moved forever.
        /// </para>
        /// </remarks>
        private void RelocateLinesAcrossFragmentainers(List<FlexLine> lines)
        {
            var container = _flexBox.HtmlContainer;

            // Only where breaking is actually live. Inside a table cell, or during another engine's
            // measurement, this container's own coordinates are provisional and belong to that engine's
            // grid - shifting a line against the *page* grid from here moves it out from under the row
            // that is placing it, which is the defect the monolithic mover had to be gated for too.
            // An inline-flex is excluded on the same grounds: it is an atomic inline, and where it sits
            // is the line it is on to decide.
            if (container is null || !container.HasRealPageGrid || lines.Count == 0
                || !container.IsFragmenting
                || _flexBox.DerivedStyle.ActualDisplay == Keywords.InlineFlex)
            {
                return;
            }

            var flowLines = new List<IReadOnlyList<CssBox>>(lines.Count);

            foreach (var line in lines)
            {
                if (line.Items.Count == 0) continue;

                flowLines.Add([.. line.Items.Select(item => item.Box)]);
            }

            if (flowLines.Count == 0) return;

            double shift;

            if (_mainAxisIsPhysicalX)
            {
                shift = LineRelocation.Relocate(container, BuildLineGroups(flowLines));
            }
            else
            {
                shift = 0;

                for (var lineIndex = 0; lineIndex < flowLines.Count; lineIndex++)
                {
                    var lineShift = LineRelocation.Relocate(
                        container, BuildColumnItemGroups(flowLines[lineIndex], isFirstLine: lineIndex == 0));

                    shift = Math.Max(shift, lineShift);
                }
            }

            if (shift > 0)
            {
                _flexBox.ActualBottom += shift;
            }
        }

        /// <summary>
        /// Lays each line's items' content out for real, at the position it now finally holds, with
        /// breaking genuinely live — rather than translating an already-measured subtree the way every
        /// earlier phase does. Walks the container's lines forward from <paramref name="startLineIndex"/>,
        /// committing as many whole lines as fit the current fragmentainer before publishing this
        /// container's own <see cref="FlexBreakToken"/> naming the line (and that line's items) which
        /// stopped it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Why this is safe only now.</b> Every phase before <see cref="RelocateLinesAcrossFragmentainers"/>
        /// measures an item at the container's content origin and is about to move it — a break decision
        /// taken there names a position the item is about to leave, which is why <see cref="PerformLayoutBlockified"/>
        /// runs those with the fragmentainer detached. By the time this runs, <see cref="AssignLocations"/>
        /// and the line relocation above have already put every item exactly where it will stay, so asking
        /// "does this content fit here?" finally asks the right coordinates — the same thing an ordinary
        /// page pass, or a table cell's own resumed content pass, already does.
        /// </para>
        /// <para>
        /// <b>Row-direction only.</b> A row line's items sit side by side sharing one block-axis range,
        /// which is exactly css-break-3 §2.1's "parallel flows" — the spec's own example of the concept is
        /// "the contents of each flex item in a flex layout row" — so this is the direct analogue of a
        /// table row's cells (<c>TableRowCursor</c>/<see cref="TableBreakToken"/>), and
        /// <see cref="FlexBreakToken"/> mirrors that shape for the same reason. A column-direction line's
        /// items are sequential rather than parallel — a different unit of work, committed instead by
        /// <c>FlexColumnBreakToken</c>'s own mechanism.
        /// </para>
        /// <para>
        /// <b>Why one pass can commit several lines.</b> A pass fills as much of the current fragmentainer
        /// as fits, not just one line — a line that fully finishes falls through to the next iteration of
        /// this same loop, exactly like the grid engine's own row loop
        /// (<c>CssLayoutEngineGrid.CommitItemContent</c>) and <c>TableRowCursor</c>'s per-row loop.
        /// </para>
        /// <para>
        /// <b>Why every item of a line commits regardless of an earlier item's own outcome.</b> A line's
        /// items are parallel flows (above), so each commits independently; one item stopping does not
        /// stop its line-mates from continuing (or finishing) on their own.
        /// </para>
        /// </remarks>
        /// <remarks>
        /// <b>Does not itself check <see cref="_isRow"/>.</b> A resumed pass never calls
        /// <see cref="ParseFlexDirection"/> (see <see cref="Layout"/>'s short-circuit remarks), so that
        /// field is never initialized on the fresh <see cref="CssLayoutEngineFlex"/> instance a resumed
        /// call runs on — reading it here would always evaluate false and silently no-op every resumed
        /// pass. The fresh call site gates on it instead (only a row/row-reverse container ever publishes
        /// a <see cref="FlexBreakToken"/> to resume in the first place), which is enough: by the time this
        /// runs, either the caller already confirmed row-direction, or it is resuming a token that could
        /// only have been published by that same confirmed path.
        /// </remarks>
        private async ValueTask CommitLineContent(
            Canvas g,
            IReadOnlyList<IReadOnlyList<CssBox>> lines,
            int startLineIndex,
            IReadOnlyList<UnfinishedFlexItem>? seedUnfinished,
            IReadOnlyList<CssBox>? seedFinished,
            PaintPoint placementOrigin,
            IReadOnlyList<double>? lineMeasures = null,
            IReadOnlyList<double>? lineBottoms = null,
            bool refitLine = false)
        {
            var bottoms = lineBottoms?.ToList();
            var measures = lineMeasures?.ToList();

            var container = _flexBox.HtmlContainer;

            // The same liveness gate RelocateLinesAcrossFragmentainers uses, for the same reason: outside
            // it this container's own coordinates are provisional, belonging to whatever is measuring it.
            if (container is null || !container.HasRealPageGrid || !container.IsFragmenting
                || _flexBox.DerivedStyle.ActualDisplay == Keywords.InlineFlex)
            {
                return;
            }

            for (var lineIndex = startLineIndex; lineIndex < lines.Count; lineIndex++)
            {
                var isResumedLine = lineIndex == startLineIndex && seedUnfinished is not null;

                // A line that has not started is still free to be sized for the page it now lands on: an
                // earlier line that grew, or a definite-height container that spread its lines, can have put
                // it on a page of another measure than the one it was sized against.
                if (!isResumedLine && measures is not null && bottoms is not null)
                    await ReflowLineForItsPage(g, lines, lineIndex, measures, bottoms);

                var pending = isResumedLine
                    ? seedUnfinished!.Select(u => (Box: u.Item, Resume: (BreakToken?)u.Token)).ToList()
                    : [.. lines[lineIndex].Select(box => (Box: box, Resume: (BreakToken?)null))];

                var finished = isResumedLine && seedFinished is not null
                    ? new List<CssBox>(seedFinished)
                    : [];
                var unfinished = new List<UnfinishedFlexItem>();

                foreach (var (box, itemResume) in pending)
                {
                    await ItemContentCommit.CommitLayout(g, box, itemResume);

                    if (box.PendingBreakToken is { } token)
                        unfinished.Add(new UnfinishedFlexItem(box, token));
                    else
                        finished.Add(box);
                }

                var lineRefit = isResumedLine && refitLine;

                if (unfinished.Count > 0)
                {
                    var resumeSlot = unfinished.Max(u => u.Token.ResumeSlotIndex);
                    _flexBox.SetPendingBreakToken(new FlexBreakToken(
                        _flexBox, resumeSlot, lineIndex, lines, unfinished, finished, placementOrigin,
                        measures, bottoms, lineRefit));
                    return;
                }

                // A line whose items were re-fitted to another page's measure has finished, and how tall it
                // turned out to be depends on the measures its content flowed through - which the height
                // every earlier phase gave it could not know.
                if (lineRefit && bottoms is not null)
                    GrowRefitLine(lines, lineIndex, bottoms);
            }
        }

        /// <summary>
        /// Re-derives a finished, re-fitted line's bottom edge from what its items actually came to, and
        /// moves everything below it - the lines still to come, and the container's own bottom - by
        /// however far that differs from the height the line was given before its items were re-fitted.
        /// </summary>
        /// <remarks>
        /// Every item that stretches to its line's cross size follows the line, since the line's cross size
        /// is the tallest of its items' (CSS Flexbox 1 §9.4 step 7); an item that does not stretch keeps
        /// the height its own content or <c>height</c> gave it, and still counts towards the line's.
        /// </remarks>
        private void GrowRefitLine(IReadOnlyList<IReadOnlyList<CssBox>> lines, int lineIndex, List<double> bottoms)
        {
            var boxes = lines[lineIndex];
            var oldBottom = bottoms[lineIndex];
            var newBottom = boxes.Max(NaturalBottomOf);
            var delta = newBottom - oldBottom;

            if (Math.Abs(delta) <= 0.01) return;

            foreach (var box in boxes)
            {
                if (StretchesToItsLine(box)) box.ActualBottom = newBottom;
            }

            bottoms[lineIndex] = newBottom;

            ShiftLinesBelow(lines, lineIndex, bottoms, delta);
        }

        /// <summary>
        /// Moves every line below <paramref name="lineIndex"/> by <paramref name="delta"/> and lets the
        /// container's own bottom follow, then puts the lines below back through the fragmentation
        /// relocation the shift may have made a line need.
        /// </summary>
        /// <remarks>
        /// A container with a definite <c>height</c> keeps it: its lines were spread over that height by
        /// <c>align-content</c> and a line that grew does not grow the container.
        /// </remarks>
        private void ShiftLinesBelow(IReadOnlyList<IReadOnlyList<CssBox>> lines, int lineIndex, List<double> bottoms, double delta)
        {
            for (var below = lineIndex + 1; below < lines.Count; below++)
            {
                ItemContentCommit.RepositionForResume(lines[below], new PaintPoint(0, delta));
                bottoms[below] += delta;
            }

            var definiteHeight = CssValueParser.IsValidLength(_flexBox.Height);
            if (!definiteHeight) _flexBox.ActualBottom += delta;

            RelocateLinesFrom(lines, lineIndex + 1, bottoms);
        }

        /// <summary>
        /// Runs the line relocation of <see cref="RelocateLinesAcrossFragmentainers"/> again over the lines
        /// from <paramref name="from"/> down, at the positions they now hold, and brings their recorded
        /// bottoms - and the container's - up to date.
        /// </summary>
        private void RelocateLinesFrom(IReadOnlyList<IReadOnlyList<CssBox>> lines, int from, List<double> bottoms)
        {
            if (from >= lines.Count || _flexBox.HtmlContainer is not { } container) return;

            // `lines` is in block-axis order; the groups' break-point sides are given in flow order.
            var flowLines = lines.ToList();
            if (_isWrapReverse) flowLines.Reverse();

            var groups = BuildLineGroups(flowLines);
            var lastBottom = bottoms[^1];

            LineRelocation.Relocate(container, [.. groups.Skip(from)]);

            for (var line = from; line < lines.Count; line++)
                bottoms[line] = lines[line].Max(box => box.ActualBottom);

            if (!CssValueParser.IsValidLength(_flexBox.Height))
                _flexBox.ActualBottom += bottoms[^1] - lastBottom;
        }

        /// <summary>
        /// Sizes the line at <paramref name="lineIndex"/> - which no pass has started - against the measure
        /// of the page it now lands on, when that is not the measure it was sized for.
        /// </summary>
        /// <remarks>
        /// <see href="https://www.w3.org/TR/css-flexbox-1/#pagination-algo">css-flexbox-1 §10.1</see> reruns
        /// flex layout with the next page's size for what has not been laid out yet. Nothing here is frozen,
        /// so its items may be measured for real; membership of the line is kept (re-collecting it would
        /// change the lines after it, which were sized already). The line stays where its top is, and what
        /// its new height moves - the lines below and the container's bottom - moves with it, through
        /// <see cref="ShiftLinesBelow"/>.
        /// </remarks>
        private async ValueTask ReflowLineForItsPage(
            Canvas g, IReadOnlyList<IReadOnlyList<CssBox>> lines, int lineIndex, List<double> measures, List<double> bottoms)
        {
            if (_flexBox.HtmlContainer is not { UseVariableInlineMeasure: true } container
                || _flexBox.DerivedStyle.ActualDisplay != Keywords.Flex
                || !_mainAxisIsPhysicalX
                || lineIndex >= measures.Count)
            {
                return;
            }

            var boxes = lines[lineIndex];
            var top = boxes.Min(box => box.Location.Y);
            var measure = await MeasureAt(g, container.PageTopOf(container.SlotStartingAt(top)));

            if (Math.Abs(measure - measures[lineIndex]) <= 0.01) return;

            var items = new List<FlexItem>(boxes.Count);
            foreach (var box in boxes)
                items.Add(await MeasureFlexItem(g, box, measure, mainSizeIndefinite: false));

            var line = new FlexLine(items) { MainSize = measure };
            await ResolveFlexibleLengths(g, line, measure);
            line.CrossSize = ComputeLineCrossSize(line);
            ComputeMainOffsets(line, measure, indefiniteMainSize: false);
            await ComputeCrossOffsets(g, line);

            foreach (var item in items)
            {
                var x = _effectiveMainStartIsAtMax
                    ? _flexBox.ClientLeft + measure - item.MainOffset - item.FinalMainSize
                    : _flexBox.ClientLeft + item.MainOffset;
                var crossSize = item.Box.ActualBoxSizingHeight;
                var y = _crossStartIsAtMax
                    ? top + line.CrossSize - item.CrossOffset - crossSize
                    : top + item.CrossOffset;

                var dx = x - item.Box.Location.X;
                var dy = y - item.Box.Location.Y;

                if (Math.Abs(dx) > 0.01) item.Box.OffsetLeft(dx);
                if (Math.Abs(dy) > 0.01) item.Box.OffsetTop(dy);
            }

            measures[lineIndex] = measure;

            var newBottom = top + line.CrossSize;
            var delta = newBottom - bottoms[lineIndex];
            bottoms[lineIndex] = newBottom;

            if (Math.Abs(delta) > 0.01) ShiftLinesBelow(lines, lineIndex, bottoms, delta);
        }

        /// <summary>
        /// Whether <paramref name="box"/> is stretched to its flex line's cross size: <c>stretch</c>
        /// alignment, an auto cross size, and no auto cross margin (CSS Flexbox 1 §9.4 step 11).
        /// </summary>
        private bool StretchesToItsLine(CssBox box)
        {
            var align = box.AlignSelf.Value == AlignItem.Auto ? _flexBox.AlignItems.Value : box.AlignSelf.Value;

            return align is AlignItem.Stretch or AlignItem.Normal
                && !HasAutoCrossMargin(box)
                && !CssValueParser.IsValidLength((_mainAxisIsPhysicalX
                    ? (box.ItemContentSizeEverPinned ? box.HeightBeforeItemPin : box.Height)
                    : box.Width) ?? string.Empty);
        }

        /// <summary>
        /// Where <paramref name="box"/>'s bottom edge would sit if nothing stretched it: an explicit
        /// <c>height</c> where the author gave one, otherwise the bottom of its own content.
        /// </summary>
        private static double NaturalBottomOf(CssBox box)
        {
            var authoredHeight = box.ItemContentSizeEverPinned ? box.HeightBeforeItemPin : box.Height;
            if (authoredHeight is not null && CssValueParser.IsValidLength(authoredHeight))
                return box.Location.Y + box.ActualBoxSizingHeight;

            var bottom = box.Location.Y + box.ActualBorderTopWidth + box.ActualPaddingTop;
            bottom = Math.Max(bottom, ContentBottomOf(box));

            return bottom + box.ActualPaddingBottom + box.ActualBorderBottomWidth;
        }

        private static double ContentBottomOf(CssBox box)
        {
            var bottom = double.MinValue;

            foreach (var word in box.Words)
                bottom = Math.Max(bottom, word.Rectangle.Bottom);

            foreach (var child in box.Boxes)
            {
                if (child.IsOutOfFlow) continue;

                var childContent = ContentBottomOf(child);
                if (childContent == double.MinValue)
                {
                    // A childless box (an image, an empty block) is all frame.
                    if (child.Boxes.Count == 0 && child.Words.Count == 0)
                        childContent = child.ActualBottom;
                    else
                        continue;
                }
                else
                {
                    childContent += child.ActualPaddingBottom + child.ActualBorderBottomWidth;
                }

                bottom = Math.Max(bottom, childContent + child.ActualMarginBottom);
            }

            return bottom;
        }

        private List<double> BuildLineMeasures(List<FlexLine> lines, double mainSize)
        {
            var measures = lines
                .Where(line => line.Items.Count > 0)
                .Select(line => line.MainSize ?? mainSize)
                .ToList();

            if (_isWrapReverse) measures.Reverse();

            return measures;
        }

        /// <summary>
        /// The container's lines as an <see cref="ItemContentCommit"/> commit loop walks them: every
        /// non-empty line's item boxes, in <b>block-axis</b> (down-the-page) order.
        /// </summary>
        /// <remarks>
        /// Reuses the exact <c>_isWrapReverse ? flowLines.Count - 1 - index : index</c> transform
        /// <see cref="BuildLineGroups"/> already established, rather than re-deriving block-axis order —
        /// a second independent implementation of "compute block-axis order" is exactly the kind of drift
        /// issue #448 eliminated by splitting <see cref="LineGroup"/>'s flow/block-axis halves apart.
        /// </remarks>
        private List<IReadOnlyList<CssBox>> BuildLineOrder(List<FlexLine> lines)
        {
            var flowLines = lines
                .Where(line => line.Items.Count > 0)
                .Select(line => (IReadOnlyList<CssBox>)[.. line.Items.Select(item => item.Box)])
                .ToList();

            var ordered = new List<IReadOnlyList<CssBox>>(flowLines.Count);
            for (var index = 0; index < flowLines.Count; index++)
            {
                var flowIndex = _isWrapReverse ? flowLines.Count - 1 - index : index;
                ordered.Add(flowLines[flowIndex]);
            }

            return ordered;
        }

        /// <summary>
        /// Re-enters exactly the line an earlier pass's <see cref="FlexBreakToken"/> named as unfinished,
        /// at the position it already holds, and continues from where its items stopped — then, if that
        /// line now finishes on this pass, keeps walking forward through however many further lines fit
        /// the same fragmentainer, exactly like a fresh pass's own loop.
        /// </summary>
        /// <remarks>
        /// Nothing else about the container is touched: every phase that decides sizing, line membership
        /// and position already ran on an earlier pass and its results are sitting on the live box tree
        /// untouched (nothing between passes resets an item's <see cref="CssBox.Location"/> or
        /// its pinned content-box <c>Width</c>/<c>Height</c> — see <see cref="ItemContentCommit.CommitLayout"/>),
        /// which is what a resumed pass is allowed to rely on and a fresh one is not — except for the
        /// container's own position, which <see cref="CssBox.ResumeInTheNextFragmentainer"/> moves when a
        /// resumed pass lands in a new fragmentainer (a multicolumn column boundary, most concretely)
        /// without moving any item to match. <see cref="ItemContentCommit.RepositionForResume"/> reads how
        /// far the container moved since <see cref="FlexBreakToken.PlacementOrigin"/> was recorded and
        /// applies that same correction to every not-yet-committed item — see
        /// <c>CssLayoutEngineGrid.ResumeCommitPass</c>'s identical remarks for the full reasoning.
        /// </remarks>
        private async ValueTask ResumeCommitPass(Canvas g, FlexBreakToken resume)
        {
            var delta = ItemContentCommit.ResumeDelta(resume, resume.PlacementOrigin, _flexBox.Location);

            ItemContentCommit.RepositionForResume(resume.UnfinishedItems.Select(u => u.Item), delta);
            for (var lineIndex = resume.ResumeLineIndex + 1; lineIndex < resume.Lines.Count; lineIndex++)
                ItemContentCommit.RepositionForResume(resume.Lines[lineIndex], delta);

            var lineMeasures = resume.LineMeasures;
            var refitLine = resume.RefitLine;

            if (lineMeasures is not null && await RefitStartedLine(g, resume, lineMeasures) is { } measure)
            {
                var updated = lineMeasures.ToList();
                updated[resume.ResumeLineIndex] = measure;
                lineMeasures = updated;
                refitLine = true;
            }

            await CommitLineContent(
                g, resume.Lines, resume.ResumeLineIndex, resume.UnfinishedItems, resume.FinishedItems,
                _flexBox.Location, lineMeasures, resume.LineBottoms, refitLine);
        }

        /// <summary>
        /// Re-fits the line a resumed pass is about to continue to the measure of the fragmentainer it
        /// continues in, when that differs from the measure the line was last sized against.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <see href="https://www.w3.org/TR/css-break-3/#varying-size-boxes">css-break-3 §5.1</see>: each
        /// fragment "recalculates sizes and positions using its own fragmentainer's size", and
        /// <see href="https://www.w3.org/TR/css-flexbox-1/#pagination-algo">css-flexbox-1 §10.1</see>'s
        /// sample algorithm reruns flex layout "with the next page's size and all the contents (including
        /// those already laid out)". What is already laid out here is frozen in earlier fragmentainers, and
        /// no item may be measured again - <see cref="MeasureItem"/> would discard the rectangles those
        /// fragments were cut from - so the line's sizes are re-derived from CSS alone
        /// (<see cref="RederiveItem"/>, <see cref="DistributeFlex"/>, <see cref="ComputeMainOffsets"/>) and
        /// stated per fragmentainer instead: the frame each item had in every earlier slot is fixed before
        /// its live geometry moves (<see cref="HtmlContainerInt.RecordInlineFrame"/>), and the live
        /// geometry then becomes the frame it has here, which is what its remaining content wraps against.
        /// </para>
        /// <para>
        /// Items that have not finished have their height released again (the pin from
        /// <see cref="ItemContentCommit.CommitLayout"/> was the height the line had at its earlier measure);
        /// <see cref="GrowRefitLine"/> settles the line's height once it is finished.
        /// </para>
        /// </remarks>
        private async ValueTask<double?> RefitStartedLine(Canvas g, FlexBreakToken resume, IReadOnlyList<double> lineMeasures)
        {
            if (_flexBox.HtmlContainer is not { UseVariableInlineMeasure: true, HasRealPageGrid: true, IsFragmenting: true } container
                || _flexBox.DerivedStyle.ActualDisplay != Keywords.Flex
                || !_mainAxisIsPhysicalX
                || container.CurrentFragmentainer is not { } filling
                || resume.ResumeLineIndex >= lineMeasures.Count)
            {
                return null;
            }

            var top = filling.ResumeContentTop;
            var slot = container.SlotStartingAt(top);
            var measure = await MeasureAt(g, top);

            if (Math.Abs(measure - lineMeasures[resume.ResumeLineIndex]) <= 0.01) return null;

            var boxes = resume.Lines[resume.ResumeLineIndex];
            var unfinished = resume.UnfinishedItems.ToDictionary(u => u.Item, u => u.Token);

            foreach (var (box, x, width) in await RefitFrames(g, boxes, measure))
            {
                MoveFrame(container, box, slot, x, box.Location.Y, x + width);

                if (unfinished.TryGetValue(box, out var token))
                {
                    box.Width = FormatLayoutUnits(Math.Max(0, width - box.ActualBoxSizeIncludedWidth), box);
                    box.Height = box.HeightBeforeItemPin ?? Keywords.Auto;

                    await RefitContinuingDescendants(g, container, token, slot);
                }
            }

            return measure;
        }

        /// <summary>
        /// Where each item of a line would sit, along the main axis, if the line were sized against
        /// <paramref name="measure"/>: its border box's left edge and width, derived from CSS alone.
        /// </summary>
        private async ValueTask<List<(CssBox Box, double X, double Width)>> RefitFrames(
            Canvas g, IReadOnlyList<CssBox> boxes, double measure)
        {
            var items = new List<FlexItem>(boxes.Count);
            foreach (var box in boxes)
                items.Add(await RederiveItem(g, box, measure));

            var line = new FlexLine(items) { MainSize = measure };
            await ResolveAutoMinimums(g, line, measure);
            DistributeFlex(line, measure);
            ComputeMainOffsets(line, measure, indefiniteMainSize: false);

            return [.. items
                .Select(item => (
                    item.Box,
                    X: _effectiveMainStartIsAtMax
                        ? _flexBox.ClientLeft + measure - item.MainOffset - item.FinalMainSize
                        : _flexBox.ClientLeft + item.MainOffset,
                    Width: item.FinalMainSize))];
        }

        /// <summary>
        /// States the frame every item of a line has in each fragmentainer the line spans, when the
        /// fragmentainers do not all share one measure.
        /// </summary>
        /// <remarks>
        /// An item whose content has line boxes to break at is resumed by a pass of its own on every page
        /// it continues onto, and is re-fitted there (<see cref="RefitStartedLine"/>). An item that has none
        /// - a box of a fixed height, an image, an empty block - is drawn once from one position and merely
        /// cut by each fragmentainer's edge, so no pass ever visits it on the later pages; its frame there
        /// is stated from what the line would be, sized against that page's measure. Every spanned page is
        /// stated when any of them differs, because a page that happens to share the start measure would
        /// otherwise be read from live geometry that a re-fit on another page may have moved.
        /// </remarks>
        private async ValueTask StateSpannedLineFrames(Canvas g, List<FlexLine> lines, double mainSize)
        {
            if (_flexBox.HtmlContainer is not { UseVariableInlineMeasure: true, HasRealPageGrid: true, IsFragmenting: true } container
                || _flexBox.DerivedStyle.ActualDisplay != Keywords.Flex
                || !_mainAxisIsPhysicalX)
            {
                return;
            }

            foreach (var line in lines)
            {
                if (line.Items.Count == 0) continue;

                var boxes = line.Items.Select(item => item.Box).ToList();
                var startSlot = container.SlotStartingAt(boxes.Min(box => box.Location.Y));
                var endSlot = container.SlotEndingAt(boxes.Max(box => box.ActualBottom));
                if (endSlot <= startSlot) continue;

                var measures = new List<double>(endSlot - startSlot);
                for (var slot = startSlot + 1; slot <= endSlot; slot++)
                    measures.Add(await MeasureAt(g, container.PageTopOf(slot)));

                var lineMeasure = line.MainSize ?? mainSize;
                if (measures.All(measure => Math.Abs(measure - lineMeasure) <= 0.01)) continue;

                for (var slot = startSlot + 1; slot <= endSlot; slot++)
                {
                    var measure = measures[slot - startSlot - 1];

                    if (Math.Abs(measure - lineMeasure) <= 0.01)
                    {
                        foreach (var box in boxes)
                            container.RecordInlineFrame(box, slot, box.Bounds.X, box.Bounds.Width);

                        continue;
                    }

                    foreach (var (box, x, width) in await RefitFrames(g, boxes, measure))
                        container.RecordInlineFrame(box, slot, x, width);
                }
            }
        }

        /// <summary>
        /// Moves <paramref name="box"/>'s live frame to <paramref name="x"/>..<paramref name="right"/> for
        /// the fragmentainer <paramref name="slot"/> and the ones after it, keeping the frame it had in every
        /// earlier fragmentainer it was laid out in.
        /// </summary>
        private static void MoveFrame(HtmlContainerInt container, CssBox box, int slot, double x, double y, double right)
        {
            StateEarlierFrames(container, box, slot);

            box.Location = new PaintPoint(x, y);
            box.ActualRight = right;
        }

        /// <summary>
        /// States the frame <paramref name="box"/> has now for every earlier fragmentainer it was laid out
        /// in, ahead of its live geometry moving to describe <paramref name="slot"/> instead.
        /// </summary>
        /// <remarks>
        /// The fragment tree reads a box's live geometry wherever nothing was stated, so the frame the box
        /// had is stated for each earlier slot (<see cref="HtmlContainerInt.RecordInlineFrame"/>) before the
        /// live geometry that described it moves. Whatever an earlier pass had already stated for
        /// <paramref name="slot"/> is discarded, because this pass decides it again; frames stated for
        /// later slots stay - they were derived from the same CSS and hold for pages no pass will visit.
        /// </remarks>
        private static void StateEarlierFrames(HtmlContainerInt container, CssBox box, int slot)
        {
            var old = box.Bounds;

            for (var earlier = container.SlotStartingAt(box.Location.Y); earlier < slot; earlier++)
            {
                if (container.InlineFrameIn(box, earlier) is null)
                    container.RecordInlineFrame(box, earlier, old.X, old.Width);
            }

            container.ClearInlineFrame(box, slot);
        }

        /// <summary>
        /// Re-fits the boxes an item's unfinished content resumes into - the chain of blocks between the
        /// item and the content being continued - to the frame their containing block now has.
        /// </summary>
        /// <remarks>
        /// A continuing block is not sized again on the pass that resumes it (its line boxes re-wrap
        /// against its containing block's live edge, which is why moving the item is enough for the text),
        /// so its own <see cref="CssBox.ActualRight"/> would keep describing the earlier page's width and
        /// its background and border would be drawn there. Each is resolved again the way placement
        /// resolved it (<see cref="CssBox.RefitInlineFrame"/>), so an explicit, percentage or
        /// <c>max-width</c>-clamped width and an <c>rtl</c> block follow the page too. A nested flex
        /// container is re-fitted the same way and its own resumed pass re-fits its items; a table or grid
        /// decides its own width and is left to its engine.
        /// </remarks>
        private static async ValueTask RefitContinuingDescendants(
            Canvas g, HtmlContainerInt container, BreakToken itemToken, int slot)
        {
            var link = itemToken is BlockBreakToken block ? block.ChildToken : null;

            for (; link is not null; link = (link as BlockBreakToken)?.ChildToken)
            {
                var box = link.Box;

                if (box.IsOutOfFlow || box.IsInline || !ReferenceEquals(box.ParentBox, box.ContainingBlock))
                    continue;

                if (box.DerivedStyle.ActualDisplay is Keywords.Table or Keywords.TableCell
                    or Keywords.Grid or Keywords.InlineGrid or Keywords.InlineFlex)
                {
                    return;
                }

                StateEarlierFrames(container, box, slot);
                await box.RefitInlineFrame(g);

                // A nested flex container's items are its own to re-fit, on its own resumed pass.
                if (box.DerivedStyle.ActualDisplay == Keywords.Flex) return;
            }
        }

        /// <summary>
        /// A started item's sizes for a new measure, derived from CSS alone: its flex basis, and the
        /// margins its main axis resolves.
        /// </summary>
        /// <remarks>
        /// The counterpart of <see cref="MeasureItem"/>'s hypothetical main size that reads no layout
        /// result, because the item has already been laid out and must not be again. Its intrinsic
        /// widths come from <see cref="CssLayoutEngine.GetMinContentWidth"/>/<c>GetMaxContentWidth</c>, the
        /// same measurements <see cref="MeasureItem"/> takes for a block with block children, so an item
        /// sizes the same way on the page it started on and on a later one.
        /// </remarks>
        private async ValueTask<FlexItem> RederiveItem(Canvas g, CssBox box, double mainSize)
        {
            box.ResolveStretchSizes();
            var authoredWidth = box.ItemContentSizeEverPinned ? box.WidthBeforeItemPin : box.Width;
            var flexBasis = box.FlexBasis.Value;
            double hypothetical;

            if (flexBasis.Keyword is FlexBasisKeyword.Stretch)
            {
                hypothetical = Math.Max(0, mainSize
                    - (IsMainMarginBeforeAuto(box) ? 0 : MainMarginBefore(box))
                    - (IsMainMarginAfterAuto(box) ? 0 : MainMarginAfter(box)));
            }
            else if (flexBasis.IsValue)
            {
                hypothetical = CssValueParser.ParseLength(flexBasis.Value!.Value, mainSize, box) + MainBoxSizeIncluded(box);
            }
            else if (flexBasis.Keyword is not FlexBasisKeyword.Content && authoredWidth is not null && CssValueParser.IsValidLength(authoredWidth))
            {
                hypothetical = CssValueParser.ParseLength(authoredWidth!, mainSize, box) + MainBoxSizeIncluded(box);
            }
            else
            {
                var marginBefore = IsMainMarginBeforeAuto(box) ? 0 : MainMarginBefore(box);
                var marginAfter = IsMainMarginAfterAuto(box) ? 0 : MainMarginAfter(box);
                var minContent = await CssLayoutEngine.GetMinContentWidth(g, box);
                var maxIntrinsicWidth = await CssLayoutEngine.GetMaxContentWidth(g, box) + 0.01;

                hypothetical = Math.Max(minContent, Math.Min(maxIntrinsicWidth, mainSize - marginBefore - marginAfter));

                // The same two rules for a growing item as MeasureItem: its base size is not raised by min-width, and is
                // held to max-width.
                var grows = ParseFloat(box.FlexGrow) > 0;
                if (!grows && box.MinWidth != "0" && CssValueParser.IsValidLength(box.MinWidth))
                {
                    var minOuter = CssValueParser.ParseLength(box.MinWidth, mainSize, box) + MainBoxSizeIncluded(box);
                    hypothetical = Math.Max(hypothetical, minOuter);
                }

                if (grows && CssValueParser.IsValidLength(box.MaxWidth))
                    hypothetical = Math.Min(hypothetical, CssValueParser.ParseLength(box.MaxWidth, mainSize, box) + MainBoxSizeIncluded(box));
            }

            var item = new FlexItem(box, hypothetical, hypothetical)
            {
                MarginBeforeAuto = IsMainMarginBeforeAuto(box),
                MarginAfterAuto = IsMainMarginAfterAuto(box),
                MeasuredMainSize = mainSize
            };
            item.MarginBefore = item.MarginBeforeAuto ? 0 : MainMarginBefore(box);
            item.MarginAfter = item.MarginAfterAuto ? 0 : MainMarginAfter(box);

            return item;
        }

        // ─── Phase 9c (column-direction): sequential item commit ──────────────────

        /// <summary>
        /// The container's column-direction lines, each already in <b>block-axis</b> (top-to-bottom)
        /// order — reversed from source order for <c>column-reverse</c>.
        /// </summary>
        /// <remarks>
        /// Item <i>collection</i> (Phase 1) never reorders a line's items for <c>column-reverse</c> — only
        /// <see cref="AssignLocations"/>'s main-axis math reads <see cref="_isReverse"/>, the same way
        /// <see cref="BuildLineOrder"/>'s twin has to correct for <c>wrap-reverse</c> not reordering
        /// <paramref name="lines"/> itself. Reversing here, once, is what lets the sequential walk below
        /// (and its resumption) treat "next index" as "next down the page" unconditionally.
        /// </remarks>
        private List<IReadOnlyList<CssBox>> BuildColumnLines(List<FlexLine> lines) =>
            [.. lines
                .Where(line => line.Items.Count > 0)
                .Select(line =>
                {
                    var boxes = line.Items.Select(item => item.Box);
                    return (IReadOnlyList<CssBox>)(_isReverse ? boxes.Reverse().ToList() : [.. boxes]);
                })];

        /// <summary>
        /// Lays each column-direction line's items' content out for real, in block-axis order, with
        /// breaking genuinely live. Publishes this container's own <see cref="FlexColumnBreakToken"/> when
        /// one or more lines stopped mid-sequence.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Sequential, not parallel.</b> A column-direction line's items are a sequential flow along the
        /// block axis (each is its own potential break point, like ordinary block siblings), not
        /// row/row-reverse's "parallel flows" shape — see <see cref="FlexColumnBreakToken"/>'s own remarks.
        /// So unlike <see cref="CommitLineContent"/>, which commits every item of a line regardless of an
        /// earlier item's own outcome, this stops a line's own walk at the first item that does not finish
        /// — later items in that line have not been reached yet, exactly like <c>LayoutBlockChildren</c>'s
        /// child loop stops at the child that stopped it.
        /// </para>
        /// <para>
        /// <b>Every line commits in the same pass, in parallel with the others.</b> A <c>flex-wrap</c>
        /// column container's lines run side by side, sharing no block-axis range, so one line stalling
        /// does not stop a different line's own sequence from continuing or finishing — mirroring how one
        /// row-direction item stalling does not stop a line-mate beside it.
        /// </para>
        /// <para>
        /// <b>Content fragmentation only.</b> A forced <c>break-before</c>/<c>break-after</c>/
        /// <c>break-inside: avoid</c> between two items in a line (issue #455) is decided earlier, by
        /// <see cref="RelocateLinesAcrossFragmentainers"/>'s column branch — one item is attempted
        /// unconditionally here only because it already sits on the page its own break value put it on by
        /// the time this runs; a line's walk stops only where an item's own content genuinely does not
        /// fit. See <see cref="FlexColumnBreakToken"/>'s own remarks.
        /// </para>
        /// </remarks>
        private async ValueTask CommitColumnContent(
            Canvas g,
            IReadOnlyList<IReadOnlyList<CssBox>> lines,
            IReadOnlyList<ColumnLineCursor>? seedCursors,
            IReadOnlyList<int>? seedFinishedLines,
            PaintPoint placementOrigin)
        {
            var container = _flexBox.HtmlContainer;

            // The same liveness gate RelocateLinesAcrossFragmentainers uses, for the same reason: outside
            // it this container's own coordinates are provisional, belonging to whatever is measuring it.
            if (container is null || !container.HasRealPageGrid || !container.IsFragmenting
                || _flexBox.DerivedStyle.ActualDisplay == Keywords.InlineFlex)
            {
                return;
            }

            var finishedLines = seedFinishedLines is not null ? new List<int>(seedFinishedLines) : [];
            var unfinishedLines = new List<ColumnLineCursor>();

            for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
            {
                if (finishedLines.Contains(lineIndex)) continue;

                var items = lines[lineIndex];
                var seed = seedCursors?.FirstOrDefault(c => c.LineIndex == lineIndex);
                var startItemIndex = seed?.ResumeItemIndex ?? 0;

                ColumnLineCursor? stillUnfinished = null;

                for (var itemIndex = startItemIndex; itemIndex < items.Count; itemIndex++)
                {
                    var box = items[itemIndex];
                    var itemResume = itemIndex == startItemIndex ? seed?.ItemToken : null;

                    await ItemContentCommit.CommitLayout(g, box, itemResume);

                    if (box.PendingBreakToken is { } token)
                    {
                        stillUnfinished = new ColumnLineCursor(lineIndex, itemIndex, token);
                        break;
                    }
                }

                if (stillUnfinished is not null)
                    unfinishedLines.Add(stillUnfinished);
                else
                    finishedLines.Add(lineIndex);
            }

            if (unfinishedLines.Count > 0)
            {
                var resumeSlot = unfinishedLines.Max(c => c.ItemToken.ResumeSlotIndex);
                _flexBox.SetPendingBreakToken(new FlexColumnBreakToken(
                    _flexBox, resumeSlot, lines, unfinishedLines, finishedLines, placementOrigin));
            }
        }

        /// <summary>
        /// Re-enters exactly the lines an earlier pass's <see cref="FlexColumnBreakToken"/> named as
        /// unfinished, each at the item it stopped at, and continues every one of them (in parallel, like
        /// a fresh pass) through however many further items — and, once a line finishes, however many
        /// further lines — fit the same fragmentainer.
        /// </summary>
        /// <remarks>
        /// See <see cref="ResumeCommitPass"/>'s identical remarks for why every not-yet-committed item
        /// needs repositioning by the same delta the container itself moved by since
        /// <see cref="FlexColumnBreakToken.PlacementOrigin"/> was recorded: here that is the stopping item
        /// of each unfinished line, plus every item after it in that same line — the ones the sequential
        /// walk has not reached yet either.
        /// </remarks>
        private async ValueTask ResumeColumnCommitPass(Canvas g, FlexColumnBreakToken resume)
        {
            var delta = ItemContentCommit.ResumeDelta(resume, resume.PlacementOrigin, _flexBox.Location);

            foreach (var cursor in resume.UnfinishedLines)
            {
                var items = resume.Lines[cursor.LineIndex];
                ItemContentCommit.RepositionForResume(items.Skip(cursor.ResumeItemIndex), delta);
            }

            await CommitColumnContent(
                g, resume.Lines, resume.UnfinishedLines, resume.FinishedLineIndexes, _flexBox.Location);
        }

        /// <summary>
        /// A <c>row</c>/<c>row-reverse</c> container's lines as <see cref="LineGroup"/>s in
        /// <b>block-axis</b> order, each carrying the two sides of the break point immediately above it in
        /// <b>flow</b> order.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Neither order is the order <paramref name="flowLines"/> is in. Flex lines are laid out in flow
        /// order, but where they sit is decided by the cross axis, and two ordinary declarations put that
        /// somewhere other than "one below the next".
        /// </para>
        /// <para>
        /// <b><c>flex-wrap: wrap-reverse</c></b> stacks the lines in the opposite cross-axis direction
        /// (<see cref="DistributeCrossSpace"/>), so the first line in flow is the <i>last</i> one down the
        /// page. The walk needs it the other way round — a displacement accumulates onto the lines
        /// <i>below</i> the one that moved, and a fragmentainer boundary leaves a particular line above
        /// it. The break point's two sides stay in flow order regardless, because that is how
        /// <see href="https://www.w3.org/TR/css-break-3/#break-between">§3.1</see> identifies one: the
        /// earlier sibling's <c>break-after</c> and the later one's <c>break-before</c> name the same
        /// point, which here is the boundary <i>above the earlier line</i>, so it is the earlier line
        /// that begins the new fragmentainer.
        /// </para>
        /// <para>
        /// A column direction is not handled here at all — its lines sit side by side sharing one
        /// block-axis range, so there is no line-to-line break point for this shape to build; see
        /// <see cref="BuildColumnItemGroups"/> for the break points a column-direction container actually
        /// has, between the items <i>within</i> one line.
        /// </para>
        /// </remarks>
        /// <param name="flowLines">the container's non-empty lines, in flow order</param>
        private List<LineGroup> BuildLineGroups(List<IReadOnlyList<CssBox>> flowLines)
        {
            var groups = new List<LineGroup>(flowLines.Count);

            // `index` is the position down the page; `flowIndex` is the position in the source. They are
            // the same list read in opposite directions under wrap-reverse, and the same list otherwise.
            for (var index = 0; index < flowLines.Count; index++)
            {
                var flowIndex = _isWrapReverse ? flowLines.Count - 1 - index : index;
                var boxes = flowLines[flowIndex];

                IReadOnlyList<CssBox>? earlier;
                IReadOnlyList<CssBox>? later;

                if (index == 0)
                {
                    // Nothing sits above the first line down the page but the container's own top edge,
                    // and the break point there is §3.1's before the container's first in-flow child —
                    // which is the break point before the *container*. So the first line **in flow**
                    // speaks for it however the lines are stacked: forcing it moves this line, and the
                    // accumulation carries the rest with it, which is the container starting a new page.
                    // Reading this group's own break-before instead would drop the declaration entirely
                    // under wrap-reverse, where the first line in flow is the last one down the page.
                    earlier = null;
                    later = flowLines[0];
                }
                else if (_isWrapReverse)
                {
                    earlier = boxes;
                    later = flowLines[flowIndex + 1];
                }
                else
                {
                    earlier = flowLines[flowIndex - 1];
                    later = boxes;
                }

                groups.Add(new LineGroup(boxes, earlier, later));
            }

            return groups;
        }

        /// <summary>
        /// One column-direction line's items as single-item <see cref="LineGroup"/>s in <b>block-axis</b>
        /// order, each carrying the two sides of the break point immediately above it in <b>flow</b>
        /// order — the item-to-item break points a column-direction line actually has (issue #455).
        /// </summary>
        /// <remarks>
        /// <para>
        /// A column-direction line's items are stacked along the block axis exactly the way
        /// <see cref="BuildLineGroups"/>'s lines are, so this is that method's shape one level down: each
        /// item is its own group, so a break value or <c>break-inside: avoid</c>/monolithic content on one
        /// item is scoped to that item (and whatever follows it in the same line's block-axis order)
        /// rather than the line's other items or any other line. <c>column-reverse</c> gets the exact
        /// <c>_isReverse</c> flow-vs-block-axis transform <see cref="BuildColumnLines"/> already
        /// established for the same reason <see cref="BuildLineGroups"/> reads <c>_isWrapReverse</c> for
        /// rows: block-axis order and flow order disagree, and only the latter identifies a break point.
        /// </para>
        /// <para>
        /// <b>Only <paramref name="isFirstLine"/>'s own first item speaks for the point above the whole
        /// container.</b> That boundary is §3.1's break point before the container's first in-flow child,
        /// and every other line starts at that same block-axis position with nothing genuinely before it
        /// in flow order — the same reasoning that already makes the break point *between* two side-by-side
        /// lines inert. So every other line's own leading item gets <c>Earlier = null, Later = null</c>:
        /// no break point at all, not "no forced value here".
        /// </para>
        /// <para>
        /// Each line is relocated by its own call to <see cref="LineRelocation.Relocate"/> rather than one
        /// call spanning the whole container — two side-by-side lines share no block-axis relationship, so
        /// moving an item in one must not displace the other. See
        /// <see cref="RelocateLinesAcrossFragmentainers"/>'s column branch.
        /// </para>
        /// </remarks>
        /// <param name="flowItems">the line's items, in flow (source) order</param>
        /// <param name="isFirstLine">
        /// whether this is the container's flow-first line — the one holding the item whose break-before
        /// governs the boundary above the container itself
        /// </param>
        private List<LineGroup> BuildColumnItemGroups(IReadOnlyList<CssBox> flowItems, bool isFirstLine)
        {
            var groups = new List<LineGroup>(flowItems.Count);

            for (var index = 0; index < flowItems.Count; index++)
            {
                var flowIndex = _isReverse ? flowItems.Count - 1 - index : index;
                var box = flowItems[flowIndex];

                IReadOnlyList<CssBox>? earlier;
                IReadOnlyList<CssBox>? later;

                if (index == 0)
                {
                    earlier = null;
                    later = isFirstLine ? [flowItems[0]] : null;
                }
                else if (_isReverse)
                {
                    earlier = [box];
                    later = [flowItems[flowIndex + 1]];
                }
                else
                {
                    earlier = [flowItems[flowIndex - 1]];
                    later = [box];
                }

                groups.Add(new LineGroup([box], earlier, later));
            }

            return groups;
        }

        // ─── Direction / wrap parsing ─────────────────────────────────────────────

        private void ParseFlexDirection()
        {
            switch (_flexBox.FlexDirection.Value)
            {
                case FlexDirection.RowReverse:
                    _isRow = true;  _isReverse = true;  break;
                case FlexDirection.Column:
                    _isRow = false; _isReverse = false; break;
                case FlexDirection.ColumnReverse:
                    _isRow = false; _isReverse = true;  break;
                default: // row
                    _isRow = true;  _isReverse = false; break;
            }
        }

        private void ParseFlexWrap()
        {
            switch (_flexBox.FlexWrap.Value)
            {
                case FlexWrap.Wrap:
                    _isWrap = true;  _isWrapReverse = false; break;
                case FlexWrap.WrapReverse:
                    _isWrap = true;  _isWrapReverse = true;  break;
                default: // nowrap
                    _isWrap = false; _isWrapReverse = false; break;
            }
        }

        // ─── Axis helpers ─────────────────────────────────────────────────────────

        // Picks whichever of a box's four physical Left/Right/Top/Bottom values sits at a given axis's
        // "before" side - the one shared 4-way physical-side-selection rule every before/after pair below
        // needs, parameterized over the value type so it serves both the double-valued Actual* margins and
        // the CssProperty-valued raw ones (IsMainMarginBeforeAuto's own keyword check). "After" is just the
        // same rule with the axis's own two pairs swapped, rather than a second, independently-maintained
        // copy - one bug fix here (e.g. future direction: rtl work, explicitly out of scope today) reaches
        // every caller instead of five near-identical siblings.
        private static T PhysicalBefore<T>(bool axisIsPhysicalX, bool beforeIsAtMax, T left, T right, T top, T bottom) =>
            axisIsPhysicalX
                ? (beforeIsAtMax ? right : left)
                : (beforeIsAtMax ? bottom : top);

        // "Before"/"after" here mean whichever physical side main-start/main-end from writing-mode alone
        // (_mainStartIsAtMax, NOT combined with _isReverse) actually land on - matching how this pair
        // ignored _isReverse even before this file understood writing-mode (row-reverse's "before" margin
        // was always ActualMarginLeft, never ActualMarginRight); see ComputeAxisMapping's own remarks.
        private T MainBefore<T>(T left, T right, T top, T bottom) =>
            PhysicalBefore(_mainAxisIsPhysicalX, _mainStartIsAtMax, left, right, top, bottom);

        private T MainAfter<T>(T left, T right, T top, T bottom) =>
            PhysicalBefore(_mainAxisIsPhysicalX, _mainStartIsAtMax, right, left, bottom, top);

        // Same rule, for the cross axis - which is physical X exactly when the main axis is NOT.
        private T CrossBefore<T>(T left, T right, T top, T bottom) =>
            PhysicalBefore(!_mainAxisIsPhysicalX, _crossStartIsAtMax, left, right, top, bottom);

        private T CrossAfter<T>(T left, T right, T top, T bottom) =>
            PhysicalBefore(!_mainAxisIsPhysicalX, _crossStartIsAtMax, right, left, bottom, top);

        private double MainMarginBefore(CssBox box) =>
            MainBefore(box.ActualMarginLeft, box.ActualMarginRight, box.ActualMarginTop, box.ActualMarginBottom);

        private double MainMarginAfter(CssBox box) =>
            MainAfter(box.ActualMarginLeft, box.ActualMarginRight, box.ActualMarginTop, box.ActualMarginBottom);

        private bool IsMainMarginBeforeAuto(CssBox box) =>
            MainBefore(box.MarginLeft, box.MarginRight, box.MarginTop, box.MarginBottom).Value.IsKeyword;

        private bool IsMainMarginAfterAuto(CssBox box) =>
            MainAfter(box.MarginLeft, box.MarginRight, box.MarginTop, box.MarginBottom).Value.IsKeyword;

        // ─── Cross-axis auto margins (CSS Flexbox 1 §8.1, §9.4 step 11) ──────────
        //
        // "Before"/"after" follow CrossBefore/CrossAfter: the physical side the cross axis starts on from
        // writing-mode alone, deliberately NOT swapped by wrap-reverse. An auto margin is a physical
        // (block-start/inline-start) margin, not a flex-start one, so `margin-top: auto` pushes an item to the
        // bottom of its row line under wrap-reverse exactly as it does without it.

        private bool IsCrossMarginBeforeAuto(CssBox box) =>
            CrossBefore(box.MarginLeft, box.MarginRight, box.MarginTop, box.MarginBottom).Value.IsKeyword;

        private bool IsCrossMarginAfterAuto(CssBox box) =>
            CrossAfter(box.MarginLeft, box.MarginRight, box.MarginTop, box.MarginBottom).Value.IsKeyword;

        private bool HasAutoCrossMargin(CssBox box) => IsCrossMarginBeforeAuto(box) || IsCrossMarginAfterAuto(box);

        // The cross-axis margins as the flex algorithm sees them: an auto margin is 0 until step 11 shares
        // out the line's free space (§9.4: "any auto margins are treated as zero" while sizing). This is NOT
        // what CssBox.ActualMarginLeft/Right return for an auto margin - block layout has already resolved
        // those against the containing block by now, so reading them here would size the line, and shrink the
        // item, as though the auto margin were a real, already-filled-in length.
        private double CrossMarginBefore(CssBox box) =>
            IsCrossMarginBeforeAuto(box)
                ? 0
                : CrossBefore(box.ActualMarginLeft, box.ActualMarginRight, box.ActualMarginTop, box.ActualMarginBottom);

        private double CrossMarginAfter(CssBox box) =>
            IsCrossMarginAfterAuto(box)
                ? 0
                : CrossAfter(box.ActualMarginLeft, box.ActualMarginRight, box.ActualMarginTop, box.ActualMarginBottom);

        // box.Width/Height must hold whatever CssBox.ActualBoxSizeIncludedWidth/Height's own box-sizing
        // contract expects: content-space for content-box (subtract the item's own main-axis padding/
        // border back out of the outer size), or the outer size directly for border-box
        // (ActualBoxSizeIncludedWidth/Height is already 0 there, so this is a no-op).
        private double MainBoxSizeIncluded(CssBox box) =>
            _mainAxisIsPhysicalX ? box.ActualBoxSizeIncludedWidth : box.ActualBoxSizeIncludedHeight;

        // Same contract as MainBoxSizeIncluded, but for the cross axis - which lands on the opposite
        // physical axis from whichever one _mainAxisIsPhysicalX names.
        private double CrossBoxSizeIncluded(CssBox box) =>
            _mainAxisIsPhysicalX ? box.ActualBoxSizeIncludedHeight : box.ActualBoxSizeIncludedWidth;

        // Clamps an outer main-axis size against the item's min/max constraints for the main axis
        // (min/max-width when main lands on physical X, min/max-height when it lands on physical Y). Per
        // spec, min wins over max on conflict.
        private double ClampMainAxis(CssBox box, double outerSize, double mainSize)
        {
            var maxRaw = _mainAxisIsPhysicalX ? box.MaxWidth : box.MaxHeight;
            if (CssValueParser.IsValidLength(maxRaw))
                outerSize = Math.Min(outerSize, CssValueParser.ParseLength(maxRaw, mainSize, box) + MainBoxSizeIncluded(box));

            var minRaw = _mainAxisIsPhysicalX ? box.MinWidth : box.MinHeight;
            if (CssValueParser.IsValidLength(minRaw))
                outerSize = Math.Max(outerSize, CssValueParser.ParseLength(minRaw, mainSize, box) + MainBoxSizeIncluded(box));

            return outerSize;
        }

        /// <summary>
        /// A line box's width with its trailing white space removed, per css-text-3 §4.1.2 —
        /// white space at the end of a line hangs and does not contribute to the line's measure.
        ///
        /// Counted, an item measures wider than it draws: the line's items over-subscribe their
        /// container and flex-shrink takes the difference out of the item that can least afford it.
        /// <see cref="CssBox.GetMinMaxSumWords"/> already backs the same space out of ITS total,
        /// which is why the two measurements disagreed by exactly one word space.
        /// </summary>
        private static bool IsAtomicInlineBox(CssBox box) =>
            box.DerivedStyle.ActualDisplay is Keywords.InlineBlock or Keywords.InlineFlex or Keywords.InlineGrid or Keywords.InlineTable;

        /// <summary>Whether any inline descendant of <paramref name="box"/> has a horizontal margin, border or padding, none of which is in a word's width.</summary>
        private static bool HasInlineHorizontalDecoration(CssBox box)
        {
            foreach (var child in box.Boxes)
            {
                if (child.ActualMarginLeft != 0 || child.ActualMarginRight != 0
                    || child.ActualPaddingLeft != 0 || child.ActualPaddingRight != 0
                    || child.ActualBorderLeftWidth != 0 || child.ActualBorderRightWidth != 0
                    || HasInlineHorizontalDecoration(child))
                    return true;
            }

            return false;
        }

        private static double LineContentWidth(CssLineBox line)
        {
            var width = 0d;
            var pending = 0d;
            var trailingSpacing = 0d;
            CssRect? previous = null;
            foreach (var word in line.Words)
            {
                // Held back rather than dropped: a space only hangs when nothing follows it on the
                // line, and spaces BETWEEN words are part of the content.
                if (word.IsSpaces && !word.IsLineBreak) { pending += word.FullWidth; previous = word; continue; }

                // A space no word's FullWidth holds: a white-space-only inline box between two others
                // (`</span> <span>`), or a child's leading space (`<b> bold`, `</b> words`). The flow
                // advances the cursor for it by the separator box's word spacing and marks the next word
                // PrecededByWordSeparator; left out here, the item measured one space short per such gap
                // and its last word wrapped (issue #2557). Not when the previous word's own trailing
                // space (in its FullWidth) is that separator, nor after a preserved-space word, which is
                // the gap itself.
                if (previous is { IsSpaces: false, HasSpaceAfter: false }
                    && word is { PrecededByWordSeparator: true, WordSeparatorStyle: { } separator })
                    pending += separator.ActualWordSpacing;

                width += pending + word.FullWidth;
                pending = 0;
                previous = word;
                // CssRect.FullWidth folds in the word's own trailing space, which on the last word
                // of the line is one nothing follows (css-text-3 §4.1.2) - zero when the line's last
                // word had no source space after it, in which case this subtracts nothing.
                trailingSpacing = word.ActualWordSpacing;
            }
            return Math.Max(0, width - trailingSpacing);
        }

        // ─── Gap helpers ──────────────────────────────────────────────────────────

        // column-gap = between items in a row direction (main axis gap for row flex)
        // row-gap    = between items in a column direction (main axis gap for column flex)
        private double ParseMainGap(double mainSize) =>
            ParseGap(_isRow ? _flexBox.FlexColumnGap : _flexBox.FlexRowGap, mainSize);

        private double ParseCrossGap(double mainSize) =>
            ParseGap(_isRow ? _flexBox.FlexRowGap : _flexBox.FlexColumnGap, mainSize);

        private double ParseGap(CssProperty<CssKeywordOrValue<NormalKeyword, LengthOrCalc>> gap, double contentBase) =>
            gap.Value is { IsValue: true, Value: { } length } ? CssValueParser.ParseLength(length, contentBase, _flexBox) : 0;

        // ─── Layout helpers ───────────────────────────────────────────────────────

        /// <summary>
        /// Runs PerformLayout on a flex item, temporarily blockifying it when its computed
        /// display is inline. CSS spec §9.2 requires flex items to be blockified, so that
        /// block-layout sizing (CreateLineBoxes, explicit width/height) works correctly.
        /// <c>DomParser.NormalizeFlexOrGridItem</c> already blockifies every element item in the
        /// cascade, so the branch below now fires only for a box the cascade never visits - an
        /// anonymous text run - and must stay for those. Every
        /// caller in this class uses this purely to measure/re-measure natural or constrained
        /// content size at a provisional position (<c>(_flexBox.ClientLeft, _flexBox.ClientTop)</c>
        /// - whatever <paramref name="box"/>'s <c>Location</c> currently holds), never as the
        /// item's real final placement (<see cref="AssignLocations"/> always translates it
        /// afterward). Suppresses the per-word page-break-avoidance check for the duration - see
        /// <see cref="HtmlContainerInt.SuppressWordPageBreaks"/> for why a page-break decision made
        /// against this provisional position must never be allowed to stick.
        /// </summary>
        private static async ValueTask PerformLayoutBlockified(Canvas g, CssBox box)
        {
            CssProperty<DisplayMode>? savedDisplay = null;
            if (box.IsInline)
            {
                savedDisplay = box.Display;
                box.Display = CssProperty<DisplayMode>.FromValue(Keywords.Block, DisplayMode.Block);
            }

            var container = box.HtmlContainer;
            var previousSuppress = container?.SuppressWordPageBreaks ?? false;
            if (container is not null)
                container.SuppressWordPageBreaks = true;

            // A break token recorded here would name a position this item is about to be translated away
            // from, so this scope suppresses breaking as well as the legacy word relocation above. The two
            // used to be one flag, which meant breaking could never be enabled for a placed item without
            // also re-enabling the relocation - see FragmentainerContext.IsFragmenting.
            var fragmentainer = container?.DetachFragmentainer();

            try
            {
                await box.PerformLayout(g);
            }
            finally
            {
                container?.RestoreFragmentainer(fragmentainer);

                if (container is not null)
                    container.SuppressWordPageBreaks = previousSuppress;
            }

            if (savedDisplay is not null)
                box.Display = savedDisplay;
        }

        // ─── Value helpers ────────────────────────────────────────────────────────

        private static int ParseOrder(CssBox box) =>
            int.TryParse(box.Order, out var o) ? o : 0;

        private static float ParseFloat(string val) =>
            float.TryParse(val, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : 0f;

        // Format a resolved size back into a length string that ParseLength returns 1:1. The values
        // here are already in the box's own internal layout coordinate space, which CssValueParser's
        // absolute-length resolution now scales by PixelsPerPoint on the way back out (issue #814) -
        // so pre-divide by that same factor here before serializing as "pt" (the identity unit before
        // that scale-back-up), or a re-parsed flex size would land PixelsPerPoint times too large under
        // a non-default PixelsPerInch/ShrinkToFit/ScaleToPageSize. "pt" itself (rather than "px", which
        // resolves at the spec-correct 0.75pt) still matters for the PixelsPerPoint == 1 common case,
        // for the reason this comment always gave: it must round-trip as the identity unit.
        private static string FormatLayoutUnits(double value, CssBox box) =>
            (value / (box.HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0))
                .ToString("F4", System.Globalization.CultureInfo.InvariantCulture) + "pt";

        // ─── Data classes ─────────────────────────────────────────────────────────

        private sealed class FlexItem(CssBox box, double naturalMainSize, double hypotheticalMainSize)
        {
            public CssBox  Box                 { get; } = box;
            public double  NaturalMainSize      { get; } = naturalMainSize;
            public double  HypotheticalMainSize { get; } = hypotheticalMainSize;
            public double  FinalMainSize        { get; set; } = hypotheticalMainSize;

            // The main size the box was last laid out at when something other than the measurement did it (ResizeItem), so a later
            // pass compares the size it resolves to against what the box really holds, not against what it was first measured at.
            public double? LaidOutMainSize      { get; set; }

            // The main size the box is laid out at now: where it was last resized to, else where it was measured.
            public double  CurrentMainSize      => LaidOutMainSize ?? NaturalMainSize;

            // The size min-width: auto stops the item shrinking below (CSS Flexbox 1 §4.5); 0 when it has none.
            public double  AutoMinMainSize      { get; set; }
            public double  MainOffset           { get; set; }
            public double  CrossOffset          { get; set; }

            // Resolved main-axis margins: 0 for an "auto" margin until Phase 7 distributes
            // free space into it (spec §8.1); otherwise the item's actual parsed margin.
            public bool    MarginBeforeAuto     { get; set; }
            public bool    MarginAfterAuto      { get; set; }
            public double  MarginBefore         { get; set; }
            public double  MarginAfter          { get; set; }

            // The main size this item was last measured against (its hypothetical size and cross size
            // depend on it), so a line collected against a different measure knows to measure it again.
            public double  MeasuredMainSize     { get; set; }
        }

        private sealed class FlexLine(List<FlexItem> items)
        {
            public List<FlexItem> Items       { get; } = items;
            public double         CrossSize   { get; set; }
            public double         CrossOffset { get; set; }

            // The main size this line was collected and resolved against, when that differs per line
            // (a wrapping row spanning pages of different widths); null means the container's own.
            public double?        MainSize    { get; set; }
        }
    }
}
