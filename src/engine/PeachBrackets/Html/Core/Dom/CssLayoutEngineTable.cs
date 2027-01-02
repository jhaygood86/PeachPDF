// "Therefore those skilled at the unorthodox
// are infinite as heaven and earth,
// inexhaustible as the great rivers.
// When they come to anend,
// they begin again,
// like the days and months;
// they die and are reborn,
// like the four seasons."
//
// - Sun Tsu,
// "The Art of War"

using PeachPDF;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Fragmentation;
using PeachBrackets.Html.Fragments;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// Layout engine for tables executing the complex layout of tables with rows/columns/headers/etc.
    /// </summary>
    internal sealed class CssLayoutEngineTable
    {
        /// <summary>
        /// the main box of the table
        /// </summary>
        private readonly CssBox _tableBox;

        /// <summary>The active layout graphics context, used by lazy intrinsic text measurement.</summary>
        private readonly Canvas _graphics;

        // ─── Writing-mode axis mapping ──────────────────────────────────────────
        //
        // Unlike Flexbox's row/column (which flex-direction can point at either logical axis), a
        // table's rows ALWAYS stack along the block axis and its columns ALWAYS run along the inline
        // axis (css-tables-3) - there is no "reverse" keyword that swaps which end either starts at,
        // so this table only ever needs two flags rather than Flex's three. Columns (inline axis,
        // assumed ltr - this engine has no direction: rtl support for either axis, matching Flex's
        // and the vertical-line-flow engine's own scope) always run from physical-min forward, so
        // only the row axis's start side needs a flag at all: LogicalPropertyResolver.InlineStart
        // under ltr is Left (horizontal-tb) or Top (vertical-rl/vertical-lr) - never Right/Bottom.
        //
        // CURRENT STATE: column/row sizing, cell/row/caption/thead-tfoot placement, collapsed-border
        // resolution (topology and paint geometry alike), vertical-align's own content alignment
        // within a cell, and a rowspan cell's own row-axis sizing are all axis-aware now. A
        // vertical-rl table's own row-axis-max-anchored growth (a row's own row-axis thickness isn't
        // knowable until after its cells are laid out, which conflicts with placing it at a
        // physical-max-anchored start before that) is solved by ReflectRowAxisForVerticalRl: every
        // row/caption/header-footer-proxy grows forward as if vertical-lr, then the whole assembly is
        // mirrored once its own final row-axis bounds are known - see that method's own remarks. What
        // remains out of scope: colspan straddling the row axis (reviewed and found already
        // axis-correct by construction - see GetCellWidth's own remarks) is not itself a gap, but real
        // per-row pagination of a vertical table's own content is - it stays monolithic
        // (MonolithicContent.IsUnresumableVerticalTable) because the page-fragmentation system's own
        // primitives (FragmentainerContext, HtmlContainerInt.SlotStartingAt/PageTopOf/PageBottomOf)
        // are physical-Y-only at the type level, the same architectural wall a vertical multi-column container's fragmentation axis would hit
        // for the identical reason. See .claude/accepted-gaps/no-vertical-writing-mode-layout.md.
        private readonly bool _isVertical;
        private readonly bool _rowAxisStartIsAtMax;

        /// <summary>
        /// Whether this table actually runs CSS 2.1 <see href="https://www.w3.org/TR/CSS21/tables.html#fixed-table-layout">§17.5.2.1</see>'s
        /// fixed layout algorithm. Requires both <c>table-layout: fixed</c> AND a specified (non-auto)
        /// table width - per MDN/real browser behavior, <c>table-layout: fixed</c> with <c>width: auto</c>
        /// has no effect and falls back to automatic layout, since resolving an auto width without
        /// measuring content is the whole point of "fixed" and there is nothing content-independent to
        /// distribute otherwise. Cached once, like <see cref="_isVertical"/>, so every step of the width
        /// pipeline (and any resumed/continuation pass) agrees.
        /// </summary>
        private readonly bool _isFixedLayout;

        // The four logical table edges' resolved physical Border sides, computed once from the same
        // writing-mode LogicalPropertyResolver call _isVertical/_rowAxisStartIsAtMax already derive from
        // - reused by ApplyCollapsedUsedBorderWidths and threaded into CollapsedBorderModel so neither
        // hand-rolls a second logical-to-physical mapper (CLAUDE.md's "don't write two independent
        // mappers for the same grammar" convention). No RTL column/inline axis in this engine (see the
        // remarks above), so DirectionMode.Ltr is always the right direction to resolve inline-start/end
        // against, matching every other column-axis site in this file.
        private readonly Border _blockStartBorder;
        private readonly Border _blockEndBorder;
        private readonly Border _inlineStartBorder;
        private readonly Border _inlineEndBorder;

        private static Border ToBorder(PhysicalSide side) => side switch
        {
            PhysicalSide.Top => Border.Top,
            PhysicalSide.Right => Border.Right,
            PhysicalSide.Bottom => Border.Bottom,
            _ => Border.Left,
        };

        /// <summary>A cell's own CSS property that constrains its column-axis (inline) extent.</summary>
        private string CellInlineSize(CssBox cell) => _isVertical ? cell.Height : cell.Width;

        private string CellInlineMaxSize(CssBox cell) => _isVertical ? cell.MaxHeight : cell.MaxWidth;

        /// <summary>
        /// The padding and border a cell's declared inline size does NOT include, along the column
        /// axis. Zero under <c>box-sizing: border-box</c>, where the declared size already covers
        /// them — <see cref="CssBox.ActualBoxSizeIncludedWidth"/> makes that distinction, so this is
        /// only its writing-mode switch, mirroring <see cref="CellInlineSize"/>'s.
        /// </summary>
        private double CellInlineSizeExcludes(CssBox cell) =>
            _isVertical ? cell.ActualBoxSizeIncludedHeight : cell.ActualBoxSizeIncludedWidth;

        private string CellInlineMinSize(CssBox cell) => _isVertical ? cell.MinHeight : cell.MinWidth;

        /// <summary>The table's own border width consumed at the column axis's start/end edge.</summary>
        private double TableInlineBorderStart => _isVertical ? _tableBox.ActualBorderTopWidth : _tableBox.ActualBorderLeftWidth;

        private double TableInlineBorderEnd => _isVertical ? _tableBox.ActualBorderBottomWidth : _tableBox.ActualBorderRightWidth;

        /// <summary>
        /// The table's own padding consumed at the column axis's start/end edge - zero in the
        /// collapsing border model (PerformLayout zeroes the style there), whatever the author
        /// declared in the separated model otherwise. Mirrors <see cref="TableInlineBorderStart"/>'s
        /// writing-mode switch.
        /// </summary>
        private double TableInlinePaddingStart => _isVertical ? _tableBox.ActualPaddingTop : _tableBox.ActualPaddingLeft;

        private double TableInlinePaddingEnd => _isVertical ? _tableBox.ActualPaddingBottom : _tableBox.ActualPaddingRight;

        private CssBox? _headerBox;

        /// <summary>Where <see cref="_headerBox"/> sat among the table's children before it was detached.</summary>
        private int _headerIndex = -1;

        private CssBox? _footerBox;

        /// <summary>Where <see cref="_footerBox"/> sat among the table's children before it was detached.</summary>
        private int _footerIndex = -1;

        /// <summary>
        /// collection of all rows boxes
        /// </summary>
        private readonly List<CssBox> _bodyRows = [];

        /// <summary>
        /// The row grid's own natural (content-driven) row-axis far edge, in the same border-box basis as
        /// <see cref="CssLayoutEngine.GetBoxHeight"/>'s resolved table height for a horizontal-tb table, or
        /// <see cref="CssLayoutEngine.GetBoxWidth(CssBox)"/>'s resolved table width for a vertical one -
        /// set once, at the point <c>LayoutBodyRows</c>' Step 7 computes <c>gridBorderBoxBottom</c> (itself
        /// already row-axis-generic: physical X for a vertical table, physical Y otherwise), and read back
        /// by <see cref="TryComputeRowHeightRedistribution"/> once this pass returns.
        /// </summary>
        private double _naturalGridFarEdge;

        /// <summary>
        /// The row-axis coordinate <b>this pass's own</b> row cursor began placing rows from - <c>startY</c>
        /// for a fresh (non-continuation) pass, or the resumed fragmentainer's own content top
        /// (<see cref="ResumedRowTop"/>) for a pass continuing an earlier one's row loop. Captured
        /// immediately after the cursor is constructed in <see cref="LayoutCells"/>, before
        /// <c>LayoutBodyRows</c> advances it. Together with <see cref="_naturalGridFarEdge"/>, this is what
        /// lets <see cref="PerformLayout"/> measure <i>this pass's own</i> contribution to the row axis -
        /// deliberately excluding the page-boundary gap before it, which is not content - for
        /// <see cref="CssBox.NaturalRowAxisExtentCarry"/> to accumulate across a table whose row loop must
        /// continue into a separate, later top-level pass.
        /// </summary>
        private double _rowAxisPassStart;

        /// <summary>
        /// For each row kept in <see cref="_bodyRows"/>, its ordinal position among the table's rows in
        /// source order - counting <c>visibility: collapse</c> rows that <see cref="AssignBoxKinds"/>
        /// left out of <see cref="_bodyRows"/> (CSS 2.1 §17.6.1) too. A cell's <c>rowspan</c> counts rows
        /// of that original grid, not of the shorter filtered list, so mapping a span onto
        /// <see cref="_bodyRows"/> needs both numbers - see <see cref="GetEffectiveEndRowIndex(int, int)"/>.
        /// </summary>
        private readonly List<int> _bodyRowOriginalIndices = [];

        /// <summary>
        /// collection of all columns boxes
        /// </summary>
        private readonly List<CssBox> _columns = [];

        /// <summary>
        ///
        /// </summary>
        private readonly List<CssBox> _allRows = [];

        /// <summary>
        /// <see cref="_allRows"/>'s own grid-row-space twin of <see cref="_bodyRowOriginalIndices"/>: for
        /// each of the header's rows (real per-row count, not <see cref="_bodyRowOriginalIndices"/>'s own
        /// "the header counts as one unit" numbering) followed by each of <see cref="_bodyRows"/>'s own
        /// rows, the original (collapsed-rows-included) index within its own group - one continuous,
        /// unbroken numbering spanning the header/body boundary. Only the header and body portions are
        /// populated (the footer is provably unreachable from a header-opened span, since <c>_allRows</c>
        /// always places footer rows last regardless of source order) - see
        /// <see cref="ComputeAllRowsOriginalIndices"/>.
        /// </summary>
        private readonly List<int> _allRowsOriginalIndices = [];

        /// <summary>
        /// Every header cell whose <c>rowspan</c> reaches past the header's own last row, into
        /// <see cref="_bodyRows"/> - keyed to the body-local row index (an index into
        /// <see cref="_bodyRows"/>) its span actually ends on. See
        /// <see cref="ComputeHeaderRowSpansCrossingIntoBody"/> (issue #788).
        /// </summary>
        private readonly Dictionary<CssBox, int> _headerRowSpansCrossingIntoBody = [];

        /// <summary>
        /// Every <c>table-caption</c> box among the table's direct children, in source order -
        /// populated by <see cref="AssignBoxKinds"/> and split by each box's own <c>caption-side</c>
        /// into <see cref="_topCaptions"/>/<see cref="_bottomCaptions"/>.
        /// </summary>
        private readonly List<CssBox> _captionBoxes = [];

        /// <summary>Captions with <c>caption-side: top</c> (the initial value) - laid out above the row grid.</summary>
        private readonly List<CssBox> _topCaptions = [];

        /// <summary>Captions with <c>caption-side: bottom</c> - laid out below the row grid.</summary>
        private readonly List<CssBox> _bottomCaptions = [];

        /// <summary>
        /// The combined height <see cref="_topCaptions"/> occupies above the row grid - set once by
        /// <see cref="LayoutCells"/> on the pass that lays them out. Left at 0 on a continuation pass,
        /// which is harmless: every use of it feeds a <c>Math.Max</c> against the resumed page's own
        /// top (<see cref="ResumedRowTop"/>), which always wins over a stale/zero caption height.
        /// </summary>
        private double _topCaptionsHeight;

        /// <summary>
        /// Where a vertical table's first page slice ends along the column axis (physical Y), when
        /// <see cref="PlanCaptionSlices"/> found the table paginates by column and has a caption; null
        /// otherwise. A top caption is laid out against the first slice alone, a bottom caption against the
        /// last, because the caption's inline axis is the very axis the page breaks cut.
        /// </summary>
        private double? _firstSliceEnd;

        /// <summary>Where the last page slice starts (the content top of its page) - see <see cref="_firstSliceEnd"/>.</summary>
        private double _lastSliceStart;

        /// <summary>How far the columns of the last slice moved - see <see cref="_firstSliceEnd"/>.</summary>
        private double _lastSliceDelta;

        /// <summary>
        /// How many page breaks <see cref="PlanCaptionSlices"/> planned, so <see cref="RelocateColumnsAcrossPageBoundaries"/>
        /// can refuse to relocate when its own plan disagrees with the one the captions were sized from.
        /// </summary>
        private int _plannedSliceBreaks;

        /// <summary>The grid's border-box row-axis end, kept so the decoration box can be re-sized after relocation.</summary>
        private double _gridBorderBoxBottom;

        private int _columnCount;

        private bool _widthSpecified;

        private double[]? _columnWidths;

        private double[]? _columnMinWidths;

        // Which columns a cell or <col> gave a width of their own, as CalculateColumnWidths left them: the rest are the ones that give width back first.
        private bool[]? _columnWidthDeclared;

        /// <summary>Cache for <see cref="CollapsedColumnCount"/>.</summary>
        private int? _collapsedColumnCount;

        /// <summary>
        /// The table's logical row×column grid, built (and <see cref="_collapsedBorders"/> resolved from
        /// it) only when <c>border-collapse: collapse</c> is set - null for a <c>separate</c> table,
        /// which needs neither.
        /// </summary>
        private TableGrid? _grid;

        /// <summary>CSS 2.1 §17.6.2's resolution of <see cref="_grid"/> - see <see cref="_grid"/>.</summary>
        private CollapsedBorderModel? _collapsedBorders;

        /// <summary>
        /// Every real cell's grid column - unlike <see cref="_grid"/>, populated for every table
        /// regardless of <c>border-collapse</c>, since <see cref="GetCellRealColumnIndex"/>'s callers are
        /// cell positioning/width distribution, not border resolution. See
        /// <see cref="ComputeColumnPlacements"/> for when this is populated.
        /// </summary>
        private Dictionary<CssBox, CellPlacement>? _columnPlacements;

        /// <summary>
        /// The column count <see cref="_columnPlacements"/> itself needed - every real cell's rowspan-
        /// occupancy-aware placement, not just what any single row's own <c>Boxes</c> list happens to
        /// declare. <see cref="DetermineColumnCount"/> folds this in as a floor.
        /// </summary>
        private int _columnPlacementsColumnCount;

        // Header/Footer repetition fields
        private double _headerHeight;
        private double _footerHeight;

        /// <summary>
        /// Whether the table has a <c>&lt;thead&gt;</c> this engine took out of the child list and stands
        /// proxies in for — which is a different question from whether it <i>repeats</i>
        /// (<see cref="_headerRepeats"/>).
        /// </summary>
        /// <remarks>
        /// A detached group is laid out once to measure it, occupies room at the table's top, and is drawn
        /// there whether or not §6.2 lets it repeat. Three things are keyed to detachment rather than to
        /// repetition and must stay that way: the measurement steps, the orphan pre-check that moves a
        /// table whose header fits but whose first body row does not, and the headerless whole-table
        /// pre-check — which is gated on the *absence* of both groups, so reading repetition here would
        /// send a non-repeating table down a relocation path a table with a <c>&lt;thead&gt;</c> never takes.
        /// </remarks>
        private bool HeaderIsDetached => _headerBox != null && _headerBox.DerivedStyle.ActualDisplay == Keywords.TableHeaderGroup;

        /// <summary>
        /// Whether the table has a <c>&lt;tfoot&gt;</c> this engine took out of the child list. See
        /// <see cref="HeaderIsDetached"/>; <see cref="_footerRepeats"/> is the other question.
        /// </summary>
        private bool FooterIsDetached => _footerBox != null && _footerBox.DerivedStyle.ActualDisplay == Keywords.TableFooterGroup;

        /// <summary>
        /// Whether css-tables-3 §6.2 lets the detached <c>&lt;thead&gt;</c> be repeated on every band the
        /// table spans, rather than laid out once at its top. Settled once per table by
        /// <see cref="SettleWhetherTheGroupsRepeat"/> and inherited by a continuation through
        /// <see cref="TableSetup"/>.
        /// </summary>
        private bool _headerRepeats;

        /// <summary>
        /// Whether css-tables-3 §6.2 lets the detached <c>&lt;tfoot&gt;</c> be repeated at the foot of every
        /// band the table spans. See <see cref="_headerRepeats"/>.
        /// </summary>
        private bool _footerRepeats;

        /// <summary>
        /// The bands a row overflowed <i>through</i> on this pass, which
        /// <see cref="RepeatTheGroupsOnEveryBandTheTableSpans"/> owes the repeated groups to.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Written by <see cref="SliceARowAcrossTheBandsItOverflows"/>, which is the only thing that knows
        /// a band was covered without a break falling on it. Cleared per pass, because a band an abandoned
        /// run overflowed into is not a band this one does.
        /// </para>
        /// <para>
        /// <b>Why this rather than "every band between the table's top and its bottom".</b> A table can
        /// span a boundary without fragmenting at all, and that table is about to be moved whole by §4.3's
        /// epilogue mover — so repeating groups onto those bands draws on pages the table will not occupy,
        /// and writing a slice bottom for them tells
        /// <c>CssBox.PaginatedItsOwnContentWithoutBreaking</c> the table fragmented, which stops the move
        /// from happening at all. Measured directly: a footer-only table that should have moved to page 2
        /// stayed at Y=500. The bands here are the ones no move can help with, which is exactly §4.3's
        /// last rung and exactly the set §6.2 is unserved on.
        /// </para>
        /// </remarks>
        private readonly HashSet<int> _bandsARowOverflowedInto = [];

        /// <summary>
        /// What a band owes the footer this table repeats at its foot — nothing where §6.2 declined the
        /// repetition, since no footer is drawn there to leave room for.
        /// </summary>
        /// <remarks>
        /// The four sites that subtract this were written when <c>_footerHeight</c> was zero for exactly
        /// the tables that draw no repeated footer. That is no longer the same set: a <c>&lt;tfoot&gt;</c>
        /// §6.2 declines is still measured, so subtracting the raw height would keep charging every band
        /// for a footer that is not there — which is the whole cost §6.2's conditions exist to remove.
        /// <para>
        /// Clamped at zero because an empty <c>&lt;tfoot&gt;&lt;/tfoot&gt;</c> measures a negative
        /// <see cref="VerticalSpacingAt"/>, and a negative reservation would <i>add</i> room to a band
        /// rather than take it. The expression this replaced carried the same guard.
        /// </para>
        /// </remarks>
        private double RepeatedFooterHeight => _footerRepeats && _footerHeight > 0 ? _footerHeight : 0;

        /// <summary>
        /// The lowest physical X the column axis may start at. A horizontal table's cells lie inside its box wherever the box is: a negative
        /// margin or offset, a float wider than its container and an over-wide table anchored to an <c>rtl</c> container's right edge all put it
        /// left of the page's edge (CSS 2.1 §8.3, §10.3.3), so only a vertical table, whose column axis is Y, keeps the floor at 0.
        /// </summary>
        private double ColumnAxisFloor => _isVertical ? 0 : double.NegativeInfinity;

        /// <summary>
        /// Whether this table is wider than its <c>rtl</c> containing block with an <c>auto</c> margin
        /// (<see cref="CssLayoutEngine.AnchorsOverWideTableToInlineEnd"/>). The direction is read first so the column
        /// widths are only summed for the tables it can be true of.
        /// </summary>
        private bool AnchorsOverWideToInlineEnd =>
            _tableBox.ContainingBlock is { Direction.Value: DirectionMode.Rtl }
            && CssLayoutEngine.AnchorsOverWideTableToInlineEnd(_tableBox, GetWidthSum());

        /// <summary>
        /// What a repeated <c>&lt;thead&gt;</c> takes from the top of every band the table covers, spacing
        /// included, or zero where nothing repeats.
        /// </summary>
        private double RepeatedHeaderRoom =>
            _headerRepeats && _headerHeight > 0 ? _headerHeight + VerticalSpacingAt(HeaderRowCountInGrid) : 0;

        /// <summary>
        /// Whether this run continues a table layout an earlier fragmentainer pass began, rather than
        /// laying the table out from the start.
        /// </summary>
        /// <remarks>
        /// Every other reason this engine runs again over the same box — the per-page-width reflow loop,
        /// <c>ShrinkToFit</c>, a §4.3 relocation laying the subtree out again at its destination — is a
        /// fresh layout and has to start from the markup, which is why the question is asked of the
        /// resumption record. It is asked of the settled <see cref="TableSetup"/> as well: a record for a
        /// table that has settled nothing names a continuation there is nothing to continue, and starting
        /// from the markup is both the safe reading and the total one.
        /// </remarks>
        private readonly bool _continuesAPreviousPass;

        /// <summary>
        /// What this table settled once: inherited whole on a continuation, and built by this run
        /// otherwise. See <see cref="TableSetup"/> for what re-deciding each part would destroy.
        /// </summary>
        private readonly TableSetup _setup;

        /// <summary>
        /// Where the pass this run continues left its row loop, or null when the row loop starts from the
        /// first body row — which is every run today, and also a continuation whose record does not name a
        /// row (see <see cref="TableBreakToken"/>).
        /// </summary>
        private readonly TableBreakToken? _carried;

        /// <summary>
        /// The grid of the sliced row this table is being laid out inside, or null where it is not inside
        /// one - the page grid of the container then answers every question.
        /// </summary>
        private readonly IPageGrid? _enclosingGrid;

        /// <summary>The grid band questions are asked of: the enclosing sliced row's, else the container's.</summary>
        /// <param name="container">the document's real page grid</param>
        private IPageGrid Grid(HtmlContainerInt container) => EnclosingGrid ?? container;

        /// <summary>
        /// The enclosing sliced row's grid, unless this table repeats a group of its own.
        /// </summary>
        /// <remarks>
        /// A group repeated inside a sliced row is a captured instance the emitter draws at the
        /// coordinates it was laid out at, and nothing displaces it with the row's strips - it would land
        /// on the enclosing table's own repeated header. Such a table keeps breaking at the real page edges,
        /// as before (.claude/accepted-gaps/nested-table-with-repeated-group-in-a-sliced-row.md).
        /// </remarks>
        private IPageGrid? EnclosingGrid =>
            RepeatedHeaderRoom > 0 || RepeatedFooterHeight > 0 ? null : _enclosingGrid;

        /// <summary>
        /// The container whose document-level pass cursor follows this table from band to band, or null
        /// where the table sits in a sliced row: that row is laid out in one go, so the bands the table
        /// breaks at are strips of it and not passes the document steps through.
        /// </summary>
        /// <param name="container">the document container</param>
        private HtmlContainerInt? PassCursorOwner(HtmlContainerInt container) => EnclosingGrid is null ? container : null;

        private static IPageGrid? EnclosingSlicedRowGrid(CssBox tableBox)
        {
            for (var ancestor = tableBox.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if (ancestor.SlicedRowGrid is { } grid) return grid;
            }

            return null;
        }

        /// <summary>
        /// Init.
        /// </summary>
        /// <param name="graphics">The active layout graphics context.</param>
        /// <param name="tableBox"></param>
        /// <param name="resume">
        /// how this table resumes on the current fragmentainer pass, or null when it is being laid out
        /// from the start.
        /// </param>
        private CssLayoutEngineTable(Canvas graphics, CssBox tableBox, BreakToken? resume)
        {
            _graphics = graphics;
            _tableBox = tableBox;
            _enclosingGrid = EnclosingSlicedRowGrid(tableBox);

            var writingMode = tableBox.WritingMode.Value;
            _isVertical = writingMode.IsVertical();
            _rowAxisStartIsAtMax = LogicalPropertyResolver.BlockStart(writingMode) is PhysicalSide.Right or PhysicalSide.Bottom;
            _isFixedLayout = tableBox.TableLayout.Value == TableLayoutMode.Fixed
                && (CssValueParser.IsValidLength(_isVertical ? tableBox.Height : tableBox.Width) || (!_isVertical && tableBox.IsMinContentTable));

            _blockStartBorder = ToBorder(LogicalPropertyResolver.BlockStart(writingMode));
            _blockEndBorder = ToBorder(LogicalPropertyResolver.BlockEnd(writingMode));
            _inlineStartBorder = ToBorder(LogicalPropertyResolver.InlineStart(writingMode, DirectionMode.Ltr));
            _inlineEndBorder = ToBorder(LogicalPropertyResolver.InlineEnd(writingMode, DirectionMode.Ltr));

            // Cleared before anything can throw, for the reason the setup is: a run that dies part-way
            // must leave no answer rather than the previous run's. A record naming a row of a layout that
            // no longer exists is worse than none - it carries CssBox references into a tree that has
            // moved on. Safe on a continuation too, since the record this run continues is _carried.
            tableBox.TableContinuation = null;

            if (resume is not null && tableBox.TableSetup is { } carried)
            {
                _setup = carried;
                _continuesAPreviousPass = true;
                _carried = resume as TableBreakToken;
            }
            else
            {
                // A fresh layout discards whatever the last one settled - the markup is the input again -
                // and does not publish its own until Layout has finished. Publishing here instead would
                // leave a run that threw part-way with a non-null but *empty* setup on a table whose
                // <thead> is already detached, and a later continuation would inherit nothing while
                // skipping the restore, which is the only way back to that group through its proxies.
                // Same shape, and the same reason, as the TableContinuation clear above.
                _setup = new TableSetup();
                tableBox.TableSetup = null;
            }
        }

        /// <summary>
        /// Get the table cells spacing for all the cells in the table.<br/>
        /// Used to calculate the spacing the table has in addition to regular padding and borders.
        /// </summary>
        /// <param name="tableBox">the table box to calculate the spacing for</param>
        /// <returns>the calculated spacing</returns>
        public static double GetTableSpacing(CssBox tableBox)
        {
            var count = 0;
            var columns = 0;

            foreach (var box in tableBox.Boxes)
            {
                switch (box.DerivedStyle.ActualDisplay)
                {
                    case Keywords.TableColumn:
                        columns += GetSpan(box);
                        break;
                    case Keywords.TableRowGroup:
                    case Keywords.TableHeaderGroup:
                    case Keywords.TableFooterGroup:
                        {
                            foreach (var cr in box.Boxes)
                            {
                                count++;
                                if (cr.DerivedStyle.ActualDisplay == Keywords.TableRow)
                                    columns = Math.Max(columns, cr.Boxes.Count);

                                // The cap below bounds the rows read, not only the groups: a table body can hold thousands of rows.
                                if (count > 30)
                                    break;
                            }

                            break;
                        }
                    case Keywords.TableRow:
                        count++;
                        columns = Math.Max(columns, box.Boxes.Count);
                        break;
                }

                // limit the amount of rows to process for performance
                if (count > 30)
                    break;
            }

            // Collapse: no grid exists yet at this pre-layout estimation point (this is a static
            // estimator with no CssLayoutEngineTable instance to build one), so there is nothing to
            // resolve against - 0 is a strictly better estimate than a flat per-boundary guess would be,
            // and every real caller re-derives the true spacing once the engine actually runs.
            if (tableBox.BorderCollapse.Value == BorderCollapseMode.Collapse) return 0;

            // +1 columns because padding is between the cell and table borders
            return (columns + 1) * tableBox.ActualBorderSpacingHorizontal;
        }

        /// <summary>
        /// The table cell nowrap minimum width quirk (Quirks Mode Standard 3.9): in quirks mode a <c>td</c> or <c>th</c> with a <c>nowrap</c> attribute and a
        /// <c>width</c> that is a non-zero length has an outer min-content width of at least that width, so a nowrap cell is not narrower than the width
        /// it asks for when its content could be.
        /// </summary>
        /// <param name="cell">the cell</param>
        /// <param name="minWidth">its min-content width from its content</param>
        /// <param name="percentageBasis">what a percentage in its <c>width</c> resolves against</param>
        /// <returns>the width the column needs for it</returns>
        private static double QuirksNowrapMinimumWidth(CssBox cell, double minWidth, double percentageBasis)
        {
            if (cell.HtmlContainer?.DocumentMode != DocumentMode.Quirks || cell.HtmlTag is not { } tag || !tag.HasAttribute(HtmlConstants.Nowrap)
                || !CssValueParser.IsValidLength(cell.Width) || CssValueParser.DependsOnPercentage(cell.Width))
                return minWidth;

            var width = CssValueParser.ParseLength(cell.Width, percentageBasis, cell);
            return width > 0 ? Math.Max(minWidth, width + cell.ActualBoxSizeIncludedWidth) : minWidth;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="g"></param>
        /// <param name="tableBox"> </param>
        /// <param name="resume">
        /// how <paramref name="tableBox"/> resumes on the current fragmentainer pass, or null when it is
        /// being laid out from the start. A continuation inherits what the table already settled rather
        /// than settling it again — see <see cref="TableSetup"/>.
        /// </param>
        public static async ValueTask PerformLayout(Canvas g, CssBox tableBox, BreakToken? resume)
        {
            ArgumentNullException.ThrowIfNull(g);
            ArgumentNullException.ThrowIfNull(tableBox);

            try
            {
                // A genuinely fresh top-level entry - not a continuation of an earlier top-level pass
                // whose own row loop had not yet finished - starts with no carried extent. Reset here,
                // once, rather than inside the redo below: the redo is not a fresh top-level entry (it is
                // this same invocation's own second call, further down), so it must inherit whatever this
                // invocation is in the middle of accumulating instead of restarting it.
                if (resume is null)
                {
                    tableBox.NaturalRowAxisExtentCarry = null;
                }

                var table = new CssLayoutEngineTable(g, tableBox, resume);
                await table.Layout(g);
                var finished = table;

                if (tableBox.PendingBreakToken is not null)
                {
                    // This pass's own row loop itself did not finish and must continue into a separate,
                    // later top-level pass (issue #1132) - its total natural row-axis extent across every
                    // pass isn't known until the LAST of them completes, so bank this pass's own
                    // contribution (see ThisPassNaturalRowAxisContentLength's own remarks on why it is a
                    // pure content length, not a coordinate) and defer redistribution entirely to
                    // whichever later call actually finishes the table. Gated on RowHeightRedistribution
                    // being null: once a floored redo is under way, ITS OWN row geometry already reflects
                    // the applied floors, and a redo that itself needs to continue further (see the
                    // redo's own remarks below) is a different, already-decided situation the carry has
                    // nothing left to add to.
                    if (tableBox.RowHeightRedistribution is null)
                    {
                        tableBox.NaturalRowAxisExtentCarry =
                            (tableBox.NaturalRowAxisExtentCarry ?? 0) + table.ThisPassNaturalRowAxisContentLength();
                    }
                }
                else
                {
                    // CSS 2.1 §17.5.3's table-height minimum can only be measured against REAL row
                    // geometry (unlike column width, a row's natural height is a genuine result of laying
                    // out content, not something a pre-pass can estimate) - so a table whose explicit
                    // height/min-height exceeds what its rows naturally reached is laid out again, this
                    // time with each row's own proportional share of the shortfall fed back in as a floor
                    // (see RowHeightFloor). This is a fifth reason this engine runs again over the same
                    // table, alongside the four fragmentation.a-table-is-laid-out-again-for-four-reasons
                    // invariant already names - and like the three "fresh" ones there,
                    // RestoreStructureFromAnyPreviousRun (at the top of Layout) undoes what this first
                    // pass just did before the redo starts from the markup again (or, for a genuine
                    // continuation's own final pass, from wherever its own resume point re-enters - see
                    // the redo call itself below). Every downstream computation that already derives
                    // correctly from row geometry (rowspan band-closing, collapsed-border grid lines,
                    // captions, header/footer proxies, per-row page-break decisions) is therefore correct
                    // on the redo for free - it is the same code, now simply seeing taller rows - rather
                    // than needing a second, parallel patch.
                    //
                    // A table whose row loop reaches here (PendingBreakToken null) has genuinely
                    // finished, but that is true in two different shapes: an ordinary table that
                    // completed entirely within its first top-level (natural) pass (resume is null), or
                    // the LAST of several top-level passes a genuine row-loop continuation needed
                    // (resume non-null, but NaturalRowAxisExtentCarry is not null because an earlier pass
                    // of this SAME invocation chain banked its own share above). Either shape may now be
                    // redistributed - the second is exactly issue #1132's fix, reusing this same mechanism
                    // rather than a parallel one. RowHeightRedistribution being null guards against ever
                    // starting a second redo: the redo pass's own floors are exact, so it should already
                    // meet the target on an ordinary table - this is a safety net, not expected to matter
                    // in practice.
                    var isFinalPassOfAGenuineRowLoopContinuation = tableBox.NaturalRowAxisExtentCarry is not null;

                    if ((resume is null || isFinalPassOfAGenuineRowLoopContinuation)
                        && tableBox.RowHeightRedistribution is null
                        && table.TryComputeRowHeightRedistribution(out var rowHeightFloors))
                    {
                        tableBox.RowHeightRedistribution = rowHeightFloors;

                        // Reusing the SAME resume this call itself received - rather than always null -
                        // is what keeps a continuation's redo scoped to only the rows THIS pass placed:
                        // a non-null resume re-enters the row loop at exactly the row index the ORIGINAL
                        // stop named, leaving every earlier, already-committed/painted row's own CssBox
                        // instance completely untouched. The ordinary (resume null) case is unaffected -
                        // passing null through is exactly what always ran here.
                        var redo = new CssLayoutEngineTable(g, tableBox, resume);
                        await redo.Layout(g);
                        finished = redo;
                    }

                    // The parts are all where the table put them; only now can what CSS 2.1 section 9.4.3 does to them (a visual shift that
                    // moves nothing else) be applied without the layout above reading it back as geometry.
                    if (resume is null && tableBox.PendingBreakToken is null)
                        await finished.ApplyRelativePartOffsetsAsync(g);
                }

                // Cleared once the table is genuinely, fully done - PendingBreakToken null after
                // WHICHEVER call actually finished it, not unconditionally after the redo above. The redo
                // pass can itself need a true continuation even though the natural (unredistributed) pass
                // above did not: pushing an earlier row taller can displace a later row's own real content
                // past what now fits in the remaining fragmentainer space, which is a genuine
                // cursor.Stopped case the natural pass never hit. That continuation resumes as a SEPARATE
                // later call to this same method (resume non-null, entered from CssBox.LayoutContents),
                // and its own row loop still needs these floors for whatever rows it places -
                // RowHeightFloor reads RowHeightRedistribution directly, with no dependency on how this
                // call ends. Left set whenever PendingBreakToken is still non-null here, for exactly that
                // reason; a table that never triggered redistribution at all leaves this a harmless
                // null-to-null assignment. NaturalRowAxisExtentCarry is cleared alongside it, for the same
                // reason and on the same condition.
                if (tableBox.PendingBreakToken is null)
                {
                    tableBox.RowHeightRedistribution = null;
                    tableBox.NaturalRowAxisExtentCarry = null;
                }
            }
            catch (Exception ex)
            {
                // Same reasoning as the TableContinuation reset in the constructor above: a run that dies
                // part-way must leave no answer rather than the previous run's. Unlike TableContinuation,
                // these two fields are not cleared unconditionally at the top of every attempt - they are
                // meant to carry forward across the several top-level passes a genuine row-loop
                // continuation needs (see the remarks above on NaturalRowAxisExtentCarry and
                // RowHeightRedistribution) - so a throw here is the only place left to catch a pass that
                // never reached its own normal reset. Left standing, either field could suppress or skew a
                // later, unrelated redistribution attempt if this same CssBox is ever re-entered with a
                // resume token a caller believes still describes an in-progress chain.
                tableBox.RowHeightRedistribution = null;
                tableBox.NaturalRowAxisExtentCarry = null;

                if (tableBox.HtmlContainer is { } container)
                    throw container.RenderError(HtmlRenderErrorType.Layout, "Failed table layout", ex);
            }
        }


        #region Private Methods

        /// <summary>
        /// Moves each <c>position: relative</c> caption, row group, row and cell by its offsets (CSS 2.1 section 9.4.3 applies to every box but a table
        /// column or column group), with everything it holds. The table placed every part by its own rules, so this runs once all are placed, outermost first:
        /// a row's offset has already carried its cells when a cell's own is added on top.
        /// </summary>
        private async ValueTask ApplyRelativePartOffsetsAsync(Canvas g)
        {
            if (!_tableBox.Boxes.Any(HoldsRelativePart))
                return;

            // A box positioned against a row or row group was placed while that part still sat at the origin (a row group is given its rectangle from its rows
            // once they are placed), so it is laid out again now that every part is where it ends up. A box whose containing block is the cell was placed
            // against the cell's content height, and the row has since stretched the cell (css-tables-3 §4.2 makes the containing block the area the cell was
            // assigned), so `bottom: 0` came out against one line of text (issue #2559). Only its block-axis position depends on that height, so it is moved
            // down to where the final height puts it, not laid out again: its horizontal position, static or not, stays, and a table nested in it is not laid
            // out once more for each level. One with top and bottom both auto keeps its static position, which vertical-align has since moved with the cell's
            // content. Such a box need not be a child of the cell: one inside a block or an inline box of the cell has the cell (or the row) as its containing
            // block too, so the cell's content is walked down to the first box that would be the containing block itself.
            foreach (var cell in _allRows.SelectMany(row => row.Boxes).Where(c => c.DerivedStyle.ActualDisplay == Keywords.TableCell))
            {
                foreach (var positioned in AbsolutelyPositionedIn(cell).ToList())
                {
                    var containingBlock = DomUtils.GetNearestPositionedAncestor(positioned);

                    if (containingBlock.DerivedStyle.ActualDisplay is Keywords.TableRow or Keywords.TableRowGroup or Keywords.TableHeaderGroup or Keywords.TableFooterGroup)
                    {
                        if (positioned.ParentBox is { } parent) await parent.LayoutBlockChild(g, positioned);
                    }
                    else if (ReferenceEquals(containingBlock, cell))
                    {
                        positioned.PlaceAgainstFinalContainingBlockHeight(
                            _heightsPastTheirFragment?.TryGetValue(cell, out var height) is true ? height : cell.ActualHeight);
                    }
                }
            }

            foreach (var part in _tableBox.Boxes)
                ApplyRelativeOffsetsTo(part);

            static bool HoldsRelativePart(CssBox part) =>
                part.DerivedStyle.ActualDisplay is Keywords.TableCaption or Keywords.TableRowGroup or Keywords.TableHeaderGroup or Keywords.TableFooterGroup or Keywords.TableRow or Keywords.TableCell
                && (part.Position.Value is PositionMode.Relative || part.Boxes.Any(HoldsRelativePart));

            static void ApplyRelativeOffsetsTo(CssBox part)
            {
                if (part.DerivedStyle.ActualDisplay is not (Keywords.TableCaption or Keywords.TableRowGroup or Keywords.TableHeaderGroup or Keywords.TableFooterGroup or Keywords.TableRow or Keywords.TableCell))
                    return;

                if (part.Position.Value is PositionMode.Relative)
                {
                    var (dx, dy) = CssBox.ComputeRelativeOffset(part);
                    part.RelativeOffsetX = dx;
                    part.RelativeOffsetY = dy;
                    if (dx != 0) part.OffsetLeft(dx);
                    if (dy != 0) part.OffsetTop(dy);
                }

                foreach (var child in part.Boxes)
                    ApplyRelativeOffsetsTo(child);
            }
        }

        /// <summary>
        /// The height of each cell that ends in a later fragmentainer than its own box: one that finished before the row it is in did, or one whose
        /// <c>rowspan</c> crosses a break. Its box closes at the foot of the fragmentainer its content ends in and the rest is stated apart from it
        /// (<see cref="HtmlContainerInt.RecordContinuationShell"/>), so <see cref="CssBox.ActualHeight"/> is only its first part. Null until there is one.
        /// </summary>
        private Dictionary<CssBox, double>? _heightsPastTheirFragment;

        /// <summary>The cells of the row laid out last that <see cref="AlignmentBottomFor"/> gave less than the row's whole height.</summary>
        private readonly List<CssBox> _cellsHeldToTheirFirstBand = [];

        /// <summary>
        /// Moves each absolutely positioned box whose containing block is <paramref name="cell"/> to where the cell's final height puts it, now that its
        /// row has given the cell that height (<see cref="CssBox.PlaceAgainstFinalContainingBlockHeight"/>: only the block axis moves, and nothing is laid
        /// out again).
        /// </summary>
        /// <param name="cell">a cell its row has just given its final height</param>
        /// <param name="rowBottom">
        /// the bottom of the row that ends the cell, in document coordinates, or null to read the cell's own box. The cell's containing block is every
        /// fragment of the cell together, and only the row knows where the last one ends (<see cref="_heightsPastTheirFragment"/>).
        /// </param>
        private void PlaceBoxesAgainstTheCellsFinalHeight(CssBox cell, double? rowBottom)
        {
            // Only a cell that is a containing block (positioned, or with layout or paint containment) has boxes placed against it.
            if (!DomUtils.FormsAbsoluteContainingBlock(cell)) return;

            var height = cell.ActualHeight;
            if (rowBottom - cell.Location.Y is { } wholeHeight && wholeHeight > height + 0.001)
            {
                height = wholeHeight;
                (_heightsPastTheirFragment ??= new(ReferenceEqualityComparer.Instance))[cell] = height;
            }

            foreach (var positioned in AbsolutelyPositionedIn(cell).ToList())
            {
                if (!ReferenceEquals(DomUtils.GetNearestPositionedAncestor(positioned), cell)) continue;

                var top = positioned.OwnGeometryTop();
                positioned.PlaceAgainstFinalContainingBlockHeight(height);

                // The move re-opens the pages that already held the box. One that held none, because it was first placed outside every page, can land
                // on a page that is already emitted too.
                if (Math.Abs(positioned.OwnGeometryTop() - top) > 0.001)
                    _tableBox.HtmlContainer?.InvalidateEmittedFragmentainersReceiving(positioned);
            }

            // A header cell that closes in the body is drawn from the snapshots its proxies took, and those were synced before its boxes moved.
            if (_headerRowSpansCrossingIntoBody.ContainsKey(cell)) ResyncHeaderProxiesFor(cell);
        }

        /// <summary>
        /// The absolutely positioned boxes in <paramref name="box"/> whose containing block is outside its content: those that no box between them and
        /// <paramref name="box"/> is one for.
        /// </summary>
        private static IEnumerable<CssBox> AbsolutelyPositionedIn(CssBox box)
        {
            foreach (var child in box.Boxes)
            {
                if (child.DerivedStyle.ActualDisplay == Keywords.None) continue;

                if (child.IsAbsolutelyPositioned)
                    yield return child;
                else if (!DomUtils.FormsAbsoluteContainingBlock(child))
                    foreach (var nested in AbsolutelyPositionedIn(child))
                        yield return nested;
            }
        }

        /// <summary>
        /// Analyzes the Table and assigns values to this CssTable object.
        /// To be called from the constructor
        /// </summary>
        private async ValueTask Layout(Canvas g)
        {
            await MeasureWords(_tableBox, g);

            // This engine may be run again over the same table - the per-page-width reflow loop,
            // ShrinkToFit, a §4.3 relocation - and it does not start from the markup unless the last run's
            // output is undone first. A resumed pass is the one run that is not starting from the markup:
            // it continues the table this output belongs to, and the proxies it would drop here are the
            // only surviving reference to the detached group every earlier page repeats.
            if (!_continuesAPreviousPass)
            {
                RestoreStructureFromAnyPreviousRun();

                // Dropping the proxies undoes only half of the last run's output. Each one also recorded a
                // repeating-group instance with the emitter (RecordRepeatingGroupFragmentInstance), and it is
                // those records - not the proxies - that paint reads. A table laid out again from the start
                // may span different pages than the run before it, so every instance the last run recorded
                // describes a header or footer that is no longer anywhere, and leaving them behind draws the
                // group once more for each one, on top of the real one. Same case, and the same call, as the
                // multi-column engine's own re-run (CssLayoutEngineColumns). A resumed pass is excluded for
                // the reason it is excluded above: the instances it would drop are the ones every earlier
                // page of this same table repeats.
                _tableBox.HtmlContainer?.ClearCapturedInstances(_tableBox);
            }

            // get the table boxes into the proper fields
            AssignBoxKinds();

            // A header-opened rowspan crossing into the body (issue #788) needs both: the grid-row-space
            // numbering to find such a cell, and which cell(s) those are, before InsertEmptyBoxes below
            // places their continuation placeholders.
            ComputeAllRowsOriginalIndices();
            ComputeHeaderRowSpansCrossingIntoBody();

            // Every real cell's grid column, needed before InsertEmptyBoxes' own first call to
            // GetCellRealColumnIndex - see ComputeColumnPlacements' own remarks.
            ComputeColumnPlacements();

            // Before anything below captures an index into _tableBox.Boxes (RemoveHeaderFooterFromTree's
            // _headerIndex/_footerIndex, baked into a proxy and consumed by a later pass's
            // RestoreStructureFromAnyPreviousRun) - see EnsureGridDecorationBoxStructure's own remarks
            // for why the ordering matters.
            EnsureGridDecorationBoxStructure();

            // Insert EmptyBoxes for vertical cell spanning.
            InsertEmptyBoxes();

            // Determine Row and Column Count
            DetermineColumnCount();

            // CSS 2.1 §17.6.2's border-conflict resolution needs only topology (the grid) and computed
            // border styles, not geometry - so it can run here, before any width/height math, and its
            // output (HorizontalLineWidth/VerticalLineWidth) then feeds that math instead of the old
            // flat border-spacing constant. Table-topology-only cost for a `separate` table: none, since
            // neither field is ever set.
            if (_tableBox.BorderCollapse.Value == BorderCollapseMode.Collapse)
            {
                _grid = BuildTableGrid();
                _collapsedBorders = CollapsedBorderModel.Resolve(
                    _grid, _tableBox, IsColumnCollapsed, IsLeftToRight(),
                    _blockStartBorder, _blockEndBorder, _inlineStartBorder, _inlineEndBorder);
            }
            else
            {
                _grid = null;
                _collapsedBorders = null;
            }

            _tableBox.CollapsedBorderGrid = _grid;
            _tableBox.CollapsedBorders = _collapsedBorders;

            // Each cell paints the backgrounds of the column and column group it starts in (CSS 2.1 §17.5.1), so paint has to
            // know that column; only a table with column boxes has such a background to paint.
            _tableBox.TableGrid = _grid ?? (_columns.Count > 0 ? BuildTableGrid() : null);

            // Must run before any cell is measured/laid out (CalculateColumnWidths/GetAvailableCellWidth
            // read the table's own used border widths; cell content insets read each cell's own).
            ApplyCollapsedUsedBorderWidths();

            // Determine ColumnWidths. CSS 2.1 §17.5.2 defines two algorithms, and they share no steps:
            // the automatic one below measures every cell's intrinsic content
            // (GetColumnsMinMaxWidthByContent) and then negotiates against it, while §17.5.2.1's fixed
            // one is defined to be independent of cell content entirely - "the user agent can begin to
            // lay out the table once the entire first row has been received. Cells in subsequent rows
            // do not affect column widths." So this is a fork, not a flag threaded through the auto
            // steps: EnforceMaximumSize/EnforceMinimumSize and everything they call are content
            // negotiation with nothing to negotiate under fixed layout.
            if (_isFixedLayout)
            {
                CalculateFixedColumnWidths();
            }
            else
            {
                var availCellSpace = CalculateColumnWidths();
                _columnWidthDeclared = Array.ConvertAll(_columnWidths!, width => !double.IsNaN(width));

                DetermineMissingColumnWidths(availCellSpace);

                // Check for minimum sizes (increment widths if necessary)
                EnforceMaximumSize();

                // While table width is larger than it should, and width is reducible
                EnforceMinimumSize();
            }

            EnforceMinimumTableWidth();

            // A collapsed <col>/<colgroup> (CSS 2.1 §17.6.1) must not compete for space with the
            // rest of the table, so this runs last - after every other step that could size a
            // column up from its content has already run - and nothing after it may spread width
            // back into a column this zeroes.
            CollapseColumnWidths();

            // CssBox.PerformLayoutImp's Static/Relative branch already positioned this box at
            // ClientLeft + ActualMarginLeft before dispatching here (ActualMarginLeft calls
            // GetActualMarginLeft with boxWidth: null). For a fixed (non-auto) margin-left that
            // call already returns the final pixel value, so re-adding it below would double-count
            // it - Acid2's own teeth row ("ul { margin: -1em 7em 0; }") landed 63pt too far right
            // because of exactly this. Only 'margin-left: auto' (table centering, e.g.
            // 'margin: 0 auto') genuinely needs a second pass here: GetActualMarginLeft
            // intentionally returns 0 for an auto-margin table when boxWidth is null (the table's
            // own shrink-to-fit width isn't known yet during the earlier pass), deferring the real
            // centering offset - now that GetWidthSum() is known - to this point.
            //
            // Once per table, for the same reason the whole-table pre-checks below are: the offset is
            // derived from the containing block rather than from where the table currently is, so a
            // continuation adding it again would center an already-centered table a second time.
            if (!_continuesAPreviousPass && !_isVertical && _tableBox.IsFloated)
            {
                // A floated table is placed before this engine has run, when its used width is still unknown (a table
                // skips the block width resolution that gives any other float its own), so a float to the right was
                // anchored with no width to subtract and sat at the containing block's right edge, off the page. Place it
                // again now that the columns have settled the width: the scan restarts from the containing block and
                // finds the same blockers, this time with the width a left float needs to know whether it still fits.
                _tableBox.ActualRight = _tableBox.Location.X + GetWidthSum();
                CssLayoutEngine.FloatBox(_tableBox);
            }
            else if (!_continuesAPreviousPass && !_isVertical
                     && (CssLayoutEngine.AnchorsTableToInlineEnd(_tableBox)
                         || AnchorsOverWideToInlineEnd))
            {
                // An over-constrained table in an rtl containing block ignores margin-left (CSS 2.1 §10.3.3),
                // so it hangs from the right edge: end-aligned when narrower, overflowing toward the start
                // edge when wider. The block rule is CssBox.ResolveBlockInlineStart; a table's width is only
                // known here. A table wider than its container with an auto margin is over-constrained too,
                // since the auto margin is then 0.
                _tableBox.Location = _tableBox.Location with
                {
                    X = CssLayoutEngine.ContentRightOf(_tableBox.ContainingBlock, _tableBox.Location.Y)
                        - CssLayoutEngine.GetActualMarginRight(_tableBox, null, _tableBox.Location.Y)
                        - GetWidthSum()
                };
            }
            else if (!_continuesAPreviousPass && _tableBox.MarginLeft.Value.IsKeyword)
            {
                _tableBox.Location = _tableBox.Location with
                {
                    X = _tableBox.Location.X + CssLayoutEngine.GetActualMarginLeft(_tableBox, GetWidthSum())
                };
            }

            PlaceBesideFloats();

            // CSS 2.1 §17.6.2: in the collapsing border model, the table element's own padding is
            // ignored (only cell padding and the half-border each participant keeps from
            // ApplyCollapsedUsedBorderWidths contribute to the grid's geometry). The separated model
            // (the default) keeps whatever padding the author declared - GetWidthSum, CellSpaceFor,
            // GetAvailableTableWidth/GetMaxTableWidth and the row-axis far edge below all fold it in,
            // and ClientLeft/ClientTop (CssBox's own) already include it generically, so startX/startY
            // need no separate adjustment.
            if (_tableBox.BorderCollapse.Value == BorderCollapseMode.Collapse)
                _tableBox.PaddingLeft = _tableBox.PaddingTop = _tableBox.PaddingRight = _tableBox.PaddingBottom = "0";

            //Actually layout cells!
            await LayoutCells(g);

            // Issue #735's actual fix: every collapse participant's own border paint is suppressed here,
            // and CollapsedBorderSegments - built from this pass's real row/cell geometry, after it is
            // final - is what FragmentPainter draws instead, once, after every table-internal background.
            // Boxes paint in tree order, so a later row's opaque cell background otherwise lands on top of
            // (and erases) an earlier row's border - suppressing the independent per-box draws and
            // painting the resolved borders late is what stops that regardless of paint order elsewhere.
            SuppressParticipantBorderPaint();
            EmitCollapsedBorderSegments();
            EmitHeaderFooterBorderSegments();
            CutCollapsedBordersAtColumnBreaks();
            CutCollapsedBordersAtRowBreaks();

            // Published only now that the run has finished - see the constructor for what a half-settled
            // setup would cost a later continuation. A continuation re-publishes the instance it inherited.
            _tableBox.TableSetup = _setup;
        }

        /// <summary>
        /// A table in normal flow establishes a block formatting context, so its border box must not overlap the margin box of a float in the same
        /// context (CSS 2.1 §9.5): it is moved clear of a float on its left when it still fits beside it, and below the floats when it does not fit
        /// beside them, a float on either side. Its width is not narrowed to the room beside the floats.
        /// </summary>
        private void PlaceBesideFloats()
        {
            if (_continuesAPreviousPass || _isVertical || _tableBox.IsFloated || _tableBox.IsOutOfFlow || _tableBox.ContainingBlock is not { } block) return;

            var width = GetWidthSum();

            // Each step down clears at least one more float, so the walk ends; the bound is only a guard.
            for (var step = 0; step < 100; step++)
            {
                var top = _tableBox.Location.Y;
                var beside = CssLayoutEngine.ExtentBesideFloatsWithBottom(_tableBox, top, block.ClientLeft, block.ClientRight);
                var left = beside.Left + _tableBox.ActualMarginLeft;

                if (left + width <= beside.Right + 0.5)
                {
                    if (left > _tableBox.Location.X + 0.5)
                    {
                        _tableBox.Location = _tableBox.Location with { X = left };
                    }

                    return;
                }

                // It does not fit beside the floats: below the lowest of them it has the whole width (CSS 2.1 §9.5).
                if (beside.FloatsBottom is not { } bottom || bottom <= top + 0.5) return;

                _tableBox.Location = _tableBox.Location with { Y = bottom };
            }
        }

        /// <summary>
        /// States every collapse participant's <i>used</i> border widths - half the resolved grid-line
        /// width per cell edge, and the <i>whole</i> resolved width per table edge - via
        /// <see cref="DerivedStyle.SetCollapsedUsedBorderWidths"/>, so
        /// <c>ClientLeft</c>/<c>ClientTop</c>/content insets and the width-sum math all agree with the
        /// spacing model <see cref="HorizontalSpacingAt"/>/<see cref="VerticalSpacingAt"/> implement. A
        /// row/row-group/column/column-group owns no box-model space of its own under this model - the
        /// grid line's room is charged entirely to the cells that actually border it - so those get all
        /// zeros. A cell spanning multiple segments takes the max resolved width across its own span on
        /// each edge, so its inset clears the thickest segment it touches.
        /// </summary>
        /// <remarks>
        /// The table's own four edges take the whole outermost grid line, not
        /// <see href="https://www.w3.org/TR/CSS21/tables.html#collapsing-borders">CSS 2.1 §17.6.2</see>'s
        /// "half of the maximum collapsed top border". Taking half puts the line's centre on the table's
        /// border-box edge and so paints the outer half <i>outside</i> the table - over whatever precedes
        /// it, or clipped away entirely at a page or container edge, which is what made an outer line come
        /// out half the thickness of an interior one (issue #1257). Every browser sizes the table to
        /// contain the whole outermost line instead; measured against Chrome 153, a 2×2 table of 60×40
        /// cells with 20px collapsed borders occupies exactly 180×140 px, i.e. 20 + 60 + 20 + 60 + 20.
        /// This is a deliberate choice of browser behaviour over §17.6.2's letter, not a transcription of
        /// it. The cells are unaffected: they still take half the line on each edge and so still meet at
        /// its centre, which is what <see cref="GetGridLineX"/>/<see cref="GetGridLineY"/> read - all that
        /// moves is the table's own border box, outward by half a line on each side, paid for by
        /// <see cref="StartXSpacing"/>/<see cref="StartYSpacing"/> no longer cancelling the whole width.
        /// </remarks>
        private void ApplyCollapsedUsedBorderWidths()
        {
            if (_grid is not { } grid || _collapsedBorders is not { } model)
            {
                // Not (or no longer) a collapsed table - undo whatever an earlier pass over this same
                // table (ShrinkToFit, a §4.3 relocation, a per-page-width reflow) may have stated.
                _tableBox.DerivedStyle.ClearCollapsedUsedBorderWidths();
                foreach (var box in _tableBox.Boxes)
                {
                    if (box.DerivedStyle.ActualDisplay == Keywords.TableRowGroup)
                        box.DerivedStyle.ClearCollapsedUsedBorderWidths();
                }
                _headerBox?.DerivedStyle.ClearCollapsedUsedBorderWidths();
                _footerBox?.DerivedStyle.ClearCollapsedUsedBorderWidths();
                foreach (var column in _columns) column.DerivedStyle.ClearCollapsedUsedBorderWidths();
                foreach (var box in _tableBox.Boxes)
                {
                    if (box.DerivedStyle.ActualDisplay == Keywords.TableColumnGroup)
                        box.DerivedStyle.ClearCollapsedUsedBorderWidths();
                }
                foreach (var row in _allRows)
                {
                    row.DerivedStyle.ClearCollapsedUsedBorderWidths();
                    foreach (var cell in row.Boxes) cell.DerivedStyle.ClearCollapsedUsedBorderWidths();
                }
                return;
            }

            var rowCount = grid.RowCount;
            var columnCount = grid.ColumnCount;

            {
                // The whole outermost line, not half of it - see this method's own remarks.
                var (top, right, bottom, left) = ResolvePhysicalBorderWidths(
                    blockStartWidth: model.HorizontalLineWidth[0],
                    blockEndWidth: model.HorizontalLineWidth[rowCount],
                    inlineStartWidth: model.VerticalLineWidth[0],
                    inlineEndWidth: model.VerticalLineWidth[columnCount]);
                _tableBox.DerivedStyle.SetCollapsedUsedBorderWidths(top, right, bottom, left);
            }

            foreach (var box in _tableBox.Boxes)
            {
                if (box.DerivedStyle.ActualDisplay == Keywords.TableRowGroup)
                    box.DerivedStyle.SetCollapsedUsedBorderWidths(0, 0, 0, 0);
            }
            _headerBox?.DerivedStyle.SetCollapsedUsedBorderWidths(0, 0, 0, 0);
            _footerBox?.DerivedStyle.SetCollapsedUsedBorderWidths(0, 0, 0, 0);
            foreach (var column in _columns) column.DerivedStyle.SetCollapsedUsedBorderWidths(0, 0, 0, 0);
            foreach (var box in _tableBox.Boxes)
            {
                if (box.DerivedStyle.ActualDisplay == Keywords.TableColumnGroup)
                    box.DerivedStyle.SetCollapsedUsedBorderWidths(0, 0, 0, 0);
            }

            var seen = new HashSet<CssBox>(ReferenceEqualityComparer.Instance);

            foreach (var row in _allRows)
            {
                row.DerivedStyle.SetCollapsedUsedBorderWidths(0, 0, 0, 0);

                foreach (var cell in row.Boxes)
                {
                    if (cell is CssSpacingBox spacer)
                    {
                        spacer.DerivedStyle.SetCollapsedUsedBorderWidths(0, 0, 0, 0);
                        continue;
                    }

                    if (!seen.Add(cell)) continue;
                    if (!grid.TryGetSpan(cell, out var span)) continue;

                    double blockStartWidth = 0, blockEndWidth = 0, inlineStartWidth = 0, inlineEndWidth = 0;

                    for (var c = span.Column; c <= span.LastColumn && c < columnCount; c++)
                    {
                        blockStartWidth = Math.Max(blockStartWidth, model.Horizontal(span.Row, c).UsedWidth / 2);
                        blockEndWidth = Math.Max(blockEndWidth, model.Horizontal(span.LastRow + 1, c).UsedWidth / 2);
                    }
                    for (var r = span.Row; r <= span.LastRow && r < rowCount; r++)
                    {
                        inlineStartWidth = Math.Max(inlineStartWidth, model.Vertical(r, span.Column).UsedWidth / 2);
                        inlineEndWidth = Math.Max(inlineEndWidth, model.Vertical(r, span.LastColumn + 1).UsedWidth / 2);
                    }

                    var (top, right, bottom, left) =
                        ResolvePhysicalBorderWidths(blockStartWidth, blockEndWidth, inlineStartWidth, inlineEndWidth);
                    cell.DerivedStyle.SetCollapsedUsedBorderWidths(top, right, bottom, left);
                }
            }
        }

        /// <summary>
        /// Routes a table participant's own block-start/block-end/inline-start/inline-end used
        /// half-border-widths to the four physical (top/right/bottom/left) slots
        /// <see cref="DerivedStyle.SetCollapsedUsedBorderWidths"/> takes, via <see cref="_blockStartBorder"/>/
        /// <see cref="_blockEndBorder"/>/<see cref="_inlineStartBorder"/>/<see cref="_inlineEndBorder"/> -
        /// the same resolved mapping <see cref="CollapsedBorderModel"/>'s own candidate collection is
        /// given, reused here rather than a second, independently-derived mapper.
        /// </summary>
        private (double Top, double Right, double Bottom, double Left) ResolvePhysicalBorderWidths(
            double blockStartWidth, double blockEndWidth, double inlineStartWidth, double inlineEndWidth)
        {
            double top = 0, right = 0, bottom = 0, left = 0;

            Assign(_blockStartBorder, blockStartWidth);
            Assign(_blockEndBorder, blockEndWidth);
            Assign(_inlineStartBorder, inlineStartWidth);
            Assign(_inlineEndBorder, inlineEndWidth);

            return (top, right, bottom, left);

            void Assign(Border side, double value)
            {
                switch (side)
                {
                    case Border.Top: top = value; break;
                    case Border.Right: right = value; break;
                    case Border.Bottom: bottom = value; break;
                    default: left = value; break;
                }
            }
        }

        /// <summary>
        /// Suppresses every collapse participant's own independent border paint - see the call site's
        /// own remarks. Idempotent and safe to call unconditionally: a <c>separate</c> table (or one that
        /// somehow changed collapse mode since a previous pass) is explicitly cleared back to
        /// <see cref="BorderEdges.None"/> rather than left however an earlier pass set it.
        /// </summary>
        /// <remarks>
        /// Two different edge sets, not one: a cell (and the table box itself) genuinely draws its own
        /// border in the separated model - only the collapsed model replaces it with its own collapsed
        /// border segments, so those two keep the collapse-mode-gated <c>cellAndTableEdges</c> below. A
        /// row, row group, column or column group never draws its own border in EITHER model (CSS 2.1
        /// §17.6: "Rows, columns, row groups, and column groups cannot have borders... user agents must
        /// ignore the 'border' properties for those elements") - wpt css-tables/row-margin-border-padding
        /// and row-group-margin-border-padding, titled "...has no effect in border-collapse:separate
        /// tables", caught this when those boxes were sharing <c>cellAndTableEdges</c> instead and so
        /// painted their own border normally whenever the table was separate.
        /// </remarks>
        private void SuppressParticipantBorderPaint()
        {
            var cellAndTableEdges = _tableBox.BorderCollapse.Value == BorderCollapseMode.Collapse ? BorderEdges.All : BorderEdges.None;
            const BorderEdges structuralEdges = BorderEdges.All;

            _tableBox.SuppressedBorderEdges = cellAndTableEdges;

            foreach (var box in _tableBox.Boxes)
            {
                if (box.DerivedStyle.ActualDisplay == Keywords.TableRowGroup)
                    box.SuppressedBorderEdges = structuralEdges;
            }

            if (_headerBox is not null) _headerBox.SuppressedBorderEdges = structuralEdges;
            if (_footerBox is not null) _footerBox.SuppressedBorderEdges = structuralEdges;

            // <col>/<colgroup> - their own border paint (they are never painted at all otherwise; see
            // SetColumnBoxDimensions) is suppressed the same way once they participate in resolution.
            foreach (var column in _columns) column.SuppressedBorderEdges = structuralEdges;
            foreach (var box in _tableBox.Boxes)
            {
                if (box.DerivedStyle.ActualDisplay == Keywords.TableColumnGroup)
                    box.SuppressedBorderEdges = structuralEdges;
            }

            foreach (var row in _allRows)
            {
                row.SuppressedBorderEdges = structuralEdges;

                // Includes CssSpacingBox - harmless, it paints nothing of its own regardless.
                foreach (var cell in row.Boxes) cell.SuppressedBorderEdges = cellAndTableEdges;
            }
        }

        /// <summary>
        /// Builds <see cref="CssBox.CollapsedBorderSegments"/> from this pass's real, final row/cell
        /// geometry - one merged run per grid line per contiguous stretch of identically-resolved
        /// segments (a colspan/rowspan cell's own differing per-column/per-row resolution, from
        /// <see cref="CollapsedBorderModel"/> resolving on the unit grid, is what makes the runs
        /// naturally split where the resolved border actually changes, with no special-casing here).
        /// </summary>
        /// <remarks>
        /// Excludes every line inside a detached header's/footer's own row range (including its own
        /// outer edge and its boundary to the body) - a repeated group is shown through one
        /// <see cref="CssProxyBox"/> per page, each repositioning the <i>same</i> shared row objects
        /// (<see cref="CssProxyBox.PerformLayoutImp"/>), so by the time this runs those rows' own
        /// <c>Location</c>/<c>ActualBottom</c> reflect only whichever proxy happened to lay out last -
        /// not any particular page. <see cref="EmitHeaderFooterBorderSegments"/> is what emits those
        /// lines instead, once per proxy, from that proxy's own captured
        /// <see cref="CssProxyBox.SourceGeometry"/> snapshot.
        /// </remarks>
        private void EmitCollapsedBorderSegments()
        {
            if (_grid is not { } grid || _collapsedBorders is not { } model)
            {
                _tableBox.CollapsedBorderSegments = null;
                return;
            }

            var segments = new List<CollapsedBorderSegment>();

            var headerRowCount = _headerBox != null ? HeaderRowCountInGrid : 0;
            var footerRowCount = _footerBox != null ? FooterRowCountInGrid : 0;

            var lineStart = _headerBox != null ? headerRowCount + 1 : 0;
            var lineEnd = _footerBox != null ? grid.RowCount - footerRowCount - 1 : grid.RowCount;

            var rowStart = headerRowCount;
            var rowEnd = grid.RowCount - footerRowCount;

            // A detached header's/footer's own boundary-to-body line is resolved fresh per page by
            // EmitHeaderFooterBorderSegments, against whichever row starts or ends THAT page - so the
            // single, DOM-order resolution below can name a border far wider than the one really painted
            // there, and a body divider that retracted by half of it would leave a hole under every
            // repeat (a 40pt first-row border against a 4pt boundary measured an 18pt gap on every page
            // but the first). A body run therefore takes no offset at such a line and stops on its
            // centre, which is where it met the boundary segment before joints had owners at all - the
            // two then split that joint square, exactly as two runs of one line meeting there would.
            // These are the same two lines lineStart/lineEnd already hand to that method.
            var headerBoundaryLine = _headerBox != null ? rowStart : -1;
            var footerBoundaryLine = _footerBox != null ? rowEnd : -1;

            CollapsedBorder BodyJointBorderAt(int blockLine, int column) =>
                blockLine == headerBoundaryLine || blockLine == footerBoundaryLine
                    ? CollapsedBorder.None
                    : model.Horizontal(blockLine, column);

            // The header boundary is read off the first body row rather than the header's last row: a repeated
            // header's rows keep the geometry of whichever page laid them out last, so the body's runs started
            // on that page, and every body row before it had no vertical lines (issue #2554). The two edges are
            // the same point whenever the first body row follows the header on its page.
            double? BodyLineY(int blockLine) =>
                blockLine == headerBoundaryLine && blockLine < rowEnd
                    ? RowAxisNearEdge(grid.RowAt(blockLine))
                    : GetGridLineY(grid, blockLine);

            // Inline-axis lines first, block-axis lines second - see InlineLineOwnsJoint's own remarks
            // for why that order is half of what settles each joint square.
            for (var line = 0; line <= grid.ColumnCount; line++)
            {
                if (model.VerticalLineWidth[line] <= 0) continue;
                var colAxisCenter = GetGridLineX(grid, line);
                if (colAxisCenter is null) continue;

                var jointColumn = JointColumn(grid, line);

                EmitInlineAxisRuns(
                    segments, grid, line, colAxisCenter.Value, rowStart, rowEnd - rowStart,
                    row => model.Vertical(row, line),
                    blockLine => BodyJointBorderAt(blockLine, jointColumn),
                    BodyLineY);
            }

            for (var line = lineStart; line <= lineEnd; line++)
            {
                if (model.HorizontalLineWidth[line] <= 0) continue;

                var jointRow = JointRow(grid, line);

                EmitBlockAxisRuns(
                    segments, grid, line, GetGridLineY(grid, line),
                    column => model.Horizontal(line, column),
                    inlineLine => model.Vertical(jointRow, inlineLine));
            }

            _tableBox.CollapsedBorderSegments = segments;
        }

        /// <summary>
        /// Whether inline-axis grid line <paramref name="inlineLine"/> paints the whole <i>joint square</i>
        /// where it crosses block-axis grid line <paramref name="blockLine"/> - the rectangle the two
        /// lines' widths span - rather than the block-axis line doing so.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <see href="https://www.w3.org/TR/CSS21/tables.html#collapsing-borders">CSS 2.1 §17.6.2</see>
        /// resolves a border per <i>segment</i> and says nothing whatever about the square two crossing
        /// segments share (issue #1263). The winning line is measured browser behaviour, not a
        /// transcription: against Chrome 153 at 1 image px per CSS px, every joint square comes out a
        /// solid rectangle of exactly one line's paint - there is no mitre, no diagonal, and no split,
        /// at any width, style or colour tried - and the line that gets it is decided in §17.6.2's own
        /// order, minus its origin
        /// clause (which compares where two declarations came from, and so has nothing to say about two
        /// already-resolved borders on different lines):
        /// </para>
        /// <list type="number">
        /// <item>the wider border wins (30px inline lines take every joint from 10px block lines, and
        /// 30px block lines take every joint back from 10px inline ones);</item>
        /// <item>at equal width, the higher <see cref="CollapsedBorderResolver.StylePriority"/> wins
        /// (<c>double</c> inline lines take every joint from <c>solid</c> block lines, including the one
        /// the tiebreak below would otherwise give away);</item>
        /// <item>at equal width and style, the later of the logical side order <i>inline-start,
        /// block-start, inline-end, block-end</i> wins. The joint's owning cell is §17.6.2's own tiebreak
        /// winner on both lines at once (<see cref="JointRow"/>/<see cref="JointColumn"/> name it), so
        /// the block-axis line is that cell's block-start side only at line 0 and its block-end side
        /// everywhere else, and the inline-axis line is its inline-start side only at the inline-start-most
        /// line. That collapses to the one-line test below, and it really is <i>logical</i>: under
        /// <c>dir="rtl"</c> Chrome mirrors it onto the other end of the table.</item>
        /// </list>
        /// <para>
        /// Ownership is realized two ways, both in <see cref="EmitBlockAxisRuns"/>/
        /// <see cref="EmitInlineAxisRuns"/>. At a run's own <i>end</i> the run reaches outward over the
        /// square it owns and stops short of one it doesn't, which is what stopped the table's four outer
        /// corners going unpainted (issue #1257). <i>Through</i> a run, where splitting every inline-axis
        /// line at every row it crosses would cost a segment per cell, emission order carries it instead:
        /// inline-axis lines are emitted first and block-axis lines paint over them, so a block-axis line
        /// owns every joint it passes through for free, and only the inline-axis-owned ones (never more
        /// than one block line's worth, by the tiebreak above) have to split a block-axis run.
        /// </para>
        /// </remarks>
        private bool InlineLineOwnsJoint(
            CollapsedBorder blockBorder, CollapsedBorder inlineBorder,
            int inlineLine, int blockLine, int inlineLineCount)
        {
            if (!inlineBorder.IsPainted) return false;
            if (!blockBorder.IsPainted) return true;

            if (inlineBorder.UsedWidth != blockBorder.UsedWidth)
                return inlineBorder.UsedWidth > blockBorder.UsedWidth;

            var inlinePriority = CollapsedBorderResolver.StylePriority(inlineBorder.Style);
            var blockPriority = CollapsedBorderResolver.StylePriority(blockBorder.Style);
            if (inlinePriority != blockPriority) return inlinePriority > blockPriority;

            return blockLine == 0 && inlineLine != (IsLeftToRight() ? 0 : inlineLineCount);
        }

        /// <summary>
        /// Whether a border style covers every point of the rect it is given - <c>solid</c> and the four
        /// bevels do, while <c>double</c> leaves the gap between its two rules and <c>dotted</c>/
        /// <c>dashed</c> leave the gaps in their pattern. A style that does not cannot take a joint
        /// square by being painted <i>over</i> the crossing line, because that line goes on showing
        /// through its gaps; the crossing run is cut back clear of the square instead.
        /// </summary>
        private static bool FillsItsWholeRect(LineStyle style) =>
            style is not (LineStyle.Double or LineStyle.Dotted or LineStyle.Dashed);

        /// <summary>
        /// The row whose own §17.6.2 resolution owns every joint on block-axis grid line
        /// <paramref name="blockLine"/> - the "further to the top" tiebreak's winner, i.e. the row on the
        /// line's block-start side, clamped to a real row at the block-start edge (and on a grid with no
        /// rows at all). See <see cref="InlineLineOwnsJoint"/>'s own remarks.
        /// </summary>
        private static int JointRow(TableGrid grid, int blockLine) =>
            Math.Clamp(blockLine - 1, 0, Math.Max(grid.RowCount - 1, 0));

        /// <summary>
        /// The column whose own §17.6.2 resolution owns every joint on inline-axis grid line
        /// <paramref name="inlineLine"/> - the "further to the left (or right, if the table's
        /// <c>direction</c> is rtl)" tiebreak's winner, the inline-axis twin of <see cref="JointRow"/>.
        /// </summary>
        private int JointColumn(TableGrid grid, int inlineLine) =>
            Math.Clamp(IsLeftToRight() ? inlineLine - 1 : inlineLine, 0, Math.Max(grid.ColumnCount - 1, 0));

        /// <summary>
        /// Emits every run of one block-axis (row) grid line, reaching outward over the joint square at
        /// each of its own ends, plus a square of its own for each joint along it that the crossing
        /// inline-axis line owns. See <see cref="InlineLineOwnsJoint"/>'s own remarks.
        /// </summary>
        /// <remarks>
        /// A lost joint is normally taken by painting a square <i>over</i> this run rather than by
        /// splitting the run around it, and that is the load-bearing part. A split opens a real hole in
        /// the block-axis line, which shows whenever the inline-axis segment meant to fill it does not
        /// reach the page - and a multi-page table's own body dividers currently do not, so a wide
        /// divider crossing a narrow row line notched that line on every page but the last. A run that a
        /// square merely paints over degrades to the right colour in the wrong place instead of to a
        /// gap. It also keeps the segment count proportional to the grid's lines rather than to its
        /// cells: only the joints an inline-axis line actually wins cost an extra rect, and by the
        /// tiebreak those are confined to one block-axis line unless a border width or style says
        /// otherwise. The exception is a winner whose own style does not fill the square it is given
        /// (<see cref="FillsItsWholeRect"/>) - this run would keep showing through its gaps - and that
        /// one really is cut out.
        /// </remarks>
        /// <param name="segments">The list to append to.</param>
        /// <param name="grid">The table's topology, for <see cref="GetGridLineX"/>'s column-axis positions.</param>
        /// <param name="blockLine">Which block-axis grid line this is (0..RowCount).</param>
        /// <param name="rowAxisCenter">That line's own row-axis centre, in document space.</param>
        /// <param name="blockBorderAt">This line's resolved border, by column.</param>
        /// <param name="inlineBorderAt">The crossing inline-axis line's resolved border at this line's own joints, by inline-axis line index.</param>
        private void EmitBlockAxisRuns(
            List<CollapsedBorderSegment> segments,
            TableGrid grid,
            int blockLine,
            double rowAxisCenter,
            Func<int, CollapsedBorder> blockBorderAt,
            Func<int, CollapsedBorder> inlineBorderAt)
        {
            var inlineLineCount = grid.ColumnCount;

            EmitRuns(inlineLineCount, blockBorderAt, (start, end, border) =>
            {
                // A joint whose owner cannot be painted over this run (see FillsItsWholeRect) is cut out
                // of it instead, splitting the run either side of the square; the inline-axis line's own
                // run passes through the square and fills it. Every other joint this run loses is taken
                // by a square painted over it, below.
                var pieceStart = start;

                for (var line = start + 1; line < end; line++)
                {
                    if (!CutsOutJoint(line)) continue;

                    EmitPiece(pieceStart, line);
                    pieceStart = line;
                }

                EmitPiece(pieceStart, end);

                for (var line = start; line <= end; line++)
                {
                    var inlineBorder = inlineBorderAt(line);
                    if (CutsOutJoint(line)) continue;
                    if (!InlineLineOwnsJoint(border, inlineBorder, line, blockLine, inlineLineCount)) continue;

                    // Two identical borders have nothing to argue about unless the style itself says
                    // which line a square belongs to, which only a bevel's two faces do - this run
                    // already paints the square in the very same paint otherwise.
                    if (inlineBorder == border && !BorderBevelColors.IsBeveled(border.Style)) continue;

                    var colAxisCenter = GetGridLineX(grid, line);
                    if (colAxisCenter is null) continue;

                    // The joint square, carrying the inline-axis line's own paint and orientation - so a
                    // bevelled one bands across it the way that line does rather than the way this run
                    // does. ColumnBoundaryRect normalizes its own row-axis pair, so the two ends below
                    // need no vertical-rl direction flip of their own.
                    var half = border.UsedWidth / 2;
                    segments.Add(new CollapsedBorderSegment(_isVertical,
                        ColumnBoundaryRect(
                            colAxisCenter.Value, rowAxisCenter - half, rowAxisCenter + half, inlineBorder.Width),
                        inlineBorder.Style, inlineBorder.Width, inlineBorder.PaintColor));
                }

                void EmitPiece(int from, int to)
                {
                    var colAxisStart = GetGridLineX(grid, from);
                    var colAxisEnd = GetGridLineX(grid, to);
                    if (colAxisStart is null || colAxisEnd is null) return;

                    var runStart = colAxisStart.Value + BoundaryOffset(from, atRunStart: true);
                    var runEnd = colAxisEnd.Value + BoundaryOffset(to, atRunStart: false);

                    // Both ends cut back past each other - a column narrower than the two joint squares
                    // bracketing it, which between them already cover every point of it.
                    if (runEnd <= runStart) return;

                    // !_isVertical: this loop resolves row-axis (block-axis) boundaries, which paint as a
                    // physically horizontal stripe for horizontal-tb but a physically vertical one for a
                    // vertical table (rows stack along physical X there) - see RowBoundaryRect's own remarks.
                    segments.Add(new CollapsedBorderSegment(!_isVertical,
                        RowBoundaryRect(rowAxisCenter, runStart, runEnd, border.Width),
                        border.Style, border.Width, border.PaintColor));
                }

                // Whether this run has to be cut back clear of the joint at inline-axis line
                // <paramref name="line"/> rather than simply being painted over there.
                bool CutsOutJoint(int line)
                {
                    var inlineBorder = inlineBorderAt(line);
                    return !FillsItsWholeRect(inlineBorder.Style)
                        && InlineLineOwnsJoint(border, inlineBorder, line, blockLine, inlineLineCount);
                }

                // How far this run's own end moves along the column axis from the inline-axis line it
                // stops at: inward clear of a joint it has to cut out, outward over the whole square
                // otherwise, and not at all when another run of this same block-axis line continues past
                // the boundary and the two split the square between them. GetGridLineX is always given
                // in increasing physical order, so no direction flip here.
                double BoundaryOffset(int line, bool atRunStart)
                {
                    var half = inlineBorderAt(line).UsedWidth / 2;
                    if (half <= 0) return 0;

                    if (CutsOutJoint(line)) return atRunStart ? half : -half;

                    var continues = atRunStart
                        ? line > 0 && blockBorderAt(line - 1).IsPainted
                        : line < inlineLineCount && blockBorderAt(line).IsPainted;

                    return continues ? 0 : atRunStart ? -half : half;
                }
            });
        }

        /// <summary>
        /// Emits every run of one inline-axis (column) grid line - the inline-axis twin of
        /// <see cref="EmitBlockAxisRuns"/>: a block-axis line owns the joints it passes through by
        /// painting over them, so only a run's own two ends move here, and only outward.
        /// </summary>
        /// <param name="segments">The list to append to.</param>
        /// <param name="grid">The table's topology, for the inline-axis line count the joint tiebreak needs.</param>
        /// <param name="inlineLine">Which inline-axis grid line this is (0..ColumnCount).</param>
        /// <param name="colAxisCenter">That line's own column-axis centre, in document space.</param>
        /// <param name="rowOffset">The grid row this line's runs start at - past a detached header, whose own lines <see cref="EmitHeaderFooterBorderSegments"/> emits instead.</param>
        /// <param name="rowCount">How many rows those runs cover.</param>
        /// <param name="inlineBorderAt">This line's resolved border, by absolute grid row.</param>
        /// <param name="blockBorderAt">The crossing block-axis line's resolved border at this line's own joints, by absolute block-axis line index.</param>
        /// <param name="blockLinePosition">A block-axis line's own row-axis centre, by absolute block-axis line index; null where that line has no geometry to read.</param>
        private void EmitInlineAxisRuns(
            List<CollapsedBorderSegment> segments,
            TableGrid grid,
            int inlineLine,
            double colAxisCenter,
            int rowOffset,
            int rowCount,
            Func<int, CollapsedBorder> inlineBorderAt,
            Func<int, CollapsedBorder> blockBorderAt,
            Func<int, double?> blockLinePosition)
        {
            var inlineLineCount = grid.ColumnCount;

            // GetGridLineY runs *decreasing* with line index for a vertical-rl table (row 0 sits at the
            // physical-max edge there), so "outward past the block-start end" is physically +half there
            // and -half everywhere else - see RowBoundaryRect's own remarks for the same reversal.
            var rowAxisSign = _rowAxisStartIsAtMax ? -1 : 1;

            EmitRuns(rowCount, i => inlineBorderAt(rowOffset + i), (start, end, border) =>
            {
                // The mirror of EmitBlockAxisRuns' own split: a joint won by a block-axis line whose
                // style does not fill the square it is given has to be cut out of this run, or this run
                // goes on showing through that style's gaps. Every other lost joint is left to be
                // painted over, since block-axis lines are emitted second.
                var pieceStart = start;

                for (var i = start + 1; i < end; i++)
                {
                    if (!CutsOutJoint(rowOffset + i)) continue;

                    EmitPiece(pieceStart, i);
                    pieceStart = i;
                }

                EmitPiece(pieceStart, end);

                void EmitPiece(int from, int to)
                {
                    var rowAxisStart = blockLinePosition(rowOffset + from);
                    var rowAxisEnd = blockLinePosition(rowOffset + to);
                    if (rowAxisStart is null || rowAxisEnd is null) return;

                    var runStart = rowAxisStart.Value + BoundaryOffset(rowOffset + from, atRunStart: true);
                    var runEnd = rowAxisEnd.Value + BoundaryOffset(rowOffset + to, atRunStart: false);

                    // Signed, because a vertical-rl run's own end is at the *lower* coordinate - see
                    // EmitBlockAxisRuns' own equivalent guard for what a collapsed run means.
                    if ((runEnd - runStart) * rowAxisSign <= 0) return;

                    segments.Add(new CollapsedBorderSegment(_isVertical,
                        ColumnBoundaryRect(colAxisCenter, runStart, runEnd, border.Width),
                        border.Style, border.Width, border.PaintColor));
                }

                // Whether this run has to be cut back clear of the joint at block-axis line
                // <paramref name="line"/> rather than left to be painted over there.
                bool CutsOutJoint(int line)
                {
                    var blockBorder = blockBorderAt(line);
                    return !FillsItsWholeRect(blockBorder.Style)
                        && !InlineLineOwnsJoint(blockBorder, border, inlineLine, line, inlineLineCount);
                }

                // How far this run's own end moves along the row axis from the block-axis line it stops
                // at: inward clear of a joint it has to cut out, outward over the whole square when it
                // owns that joint, and otherwise nowhere at all - it stays on the line's centre, where
                // it has always met the block-axis line, and lets that line (emitted second, so painted
                // over this one) cover the square. Staying rather than retracting is deliberate: the
                // block-axis run it would be making room for can fail to reach a page, and a gap is the
                // one failure that reads as a defect rather than as the wrong paint. Signed throughout,
                // since a vertical-rl run's own block-start end is at the *greater* coordinate - see
                // this method's own remarks.
                double BoundaryOffset(int line, bool atRunStart)
                {
                    var blockBorder = blockBorderAt(line);
                    var half = blockBorder.UsedWidth / 2;
                    if (half <= 0) return 0;

                    if (CutsOutJoint(line)) return rowAxisSign * (atRunStart ? half : -half);

                    if (!InlineLineOwnsJoint(blockBorder, border, inlineLine, line, inlineLineCount))
                        return 0;

                    var continues = atRunStart
                        ? line > rowOffset && inlineBorderAt(line - 1).IsPainted
                        : line < rowOffset + rowCount && inlineBorderAt(line).IsPainted;

                    return continues ? 0 : rowAxisSign * (atRunStart ? -half : half);
                }
            });
        }

        /// <summary>
        /// The physical rect a row-axis (block-axis) grid-line segment paints as: a wide, thin stripe
        /// spanning <paramref name="colAxisStart"/>..<paramref name="colAxisEnd"/> along the column axis
        /// and centered on <paramref name="rowAxisCenter"/>, <paramref name="width"/> thick, along the row
        /// axis - physical Y for horizontal-tb (a visually horizontal stripe), physical X for a vertical
        /// table (a visually vertical one, since rows stack along physical X there).
        /// </summary>
        /// <remarks>
        /// <paramref name="colAxisStart"/>/<paramref name="colAxisEnd"/> (from <see cref="GetGridLineX"/>,
        /// which has no <c>_rowAxisStartIsAtMax</c> equivalent) are always given in increasing physical
        /// order. <paramref name="rowAxisCenter"/> alone can't invert a single point, but the two-argument
        /// overload below normalizes its own row-axis pair regardless, since <see cref="GetGridLineY"/>
        /// runs <i>decreasing</i> with grid-line index for a <c>vertical-rl</c> table (row 0 sits at the
        /// physical-max edge there) - a bare <c>end - start</c> would otherwise hand a negative
        /// width/height to <see cref="Rect"/>, whose own <c>IsEmpty</c>/painting consumers assume
        /// non-negative extents.
        /// </remarks>
        private Rect RowBoundaryRect(double rowAxisCenter, double colAxisStart, double colAxisEnd, double width) =>
            _isVertical
                ? new Rect(rowAxisCenter - width / 2, colAxisStart, width, colAxisEnd - colAxisStart)
                : new Rect(colAxisStart, rowAxisCenter - width / 2, colAxisEnd - colAxisStart, width);

        /// <summary>
        /// The physical rect a column-axis (inline-axis) grid-line segment paints as: a wide, thin stripe
        /// spanning <paramref name="rowAxisStart"/>..<paramref name="rowAxisEnd"/> along the row axis and
        /// centered on <paramref name="colAxisCenter"/>, <paramref name="width"/> thick, along the column
        /// axis - physical X for horizontal-tb (a visually vertical stripe), physical Y for a vertical
        /// table (a visually horizontal one, since columns run top-to-bottom along physical Y there for
        /// both writing modes). Normalizes <paramref name="rowAxisStart"/>/<paramref name="rowAxisEnd"/>'s
        /// order itself - see <see cref="RowBoundaryRect"/>'s own remarks for why a vertical-rl table can
        /// hand these in decreasing physical order.
        /// </summary>
        private Rect ColumnBoundaryRect(double colAxisCenter, double rowAxisStart, double rowAxisEnd, double width)
        {
            var rowAxisMin = Math.Min(rowAxisStart, rowAxisEnd);
            var rowAxisExtent = Math.Abs(rowAxisEnd - rowAxisStart);

            return _isVertical
                ? new Rect(rowAxisMin, colAxisCenter - width / 2, rowAxisExtent, width)
                : new Rect(colAxisCenter - width / 2, rowAxisMin, width, rowAxisExtent);
        }

        /// <summary>
        /// A box's own row-axis-start-facing (block-start-facing) physical edge - <c>Location.Y</c> for
        /// horizontal-tb, and for a vertical table whichever of <c>Location.X</c>/<c>ActualRight</c>
        /// actually faces block-start, per <see cref="_rowAxisStartIsAtMax"/> (<c>ActualRight</c> for
        /// <c>vertical-rl</c>, since row-axis-start is the physical-max edge there; <c>Location.X</c> for
        /// <c>vertical-lr</c>, matching horizontal-tb's own physical-min-is-near-edge shape). Generalizes
        /// <see cref="GetGridLineY"/>'s own near/far-edge reasoning for
        /// <see cref="EmitHeaderFooterBorderSegments"/>'s own boundary-row geometry, which reads from a
        /// live <see cref="CssBox"/> (the proxy) or a captured <see cref="BoxGeometrySnapshot.BoxGeometry"/>
        /// (a header/footer's own snapshotted rows) - both overloads exist for that reason.
        /// </summary>
        private double RowAxisNearEdge(CssBox box) => RowAxisNearEdge(box.Location.Y, box.Location.X, box.ActualRight);

        /// <summary>The row-axis-end-facing (block-end-facing) physical edge - see <see cref="RowAxisNearEdge(CssBox)"/>.</summary>
        private double RowAxisFarEdge(CssBox box) => RowAxisFarEdge(box.ActualBottom, box.Location.X, box.ActualRight);

        private double RowAxisNearEdge(BoxGeometrySnapshot.BoxGeometry geometry) =>
            RowAxisNearEdge(geometry.Location.Y, geometry.Location.X, geometry.ActualRight);

        private double RowAxisFarEdge(BoxGeometrySnapshot.BoxGeometry geometry) =>
            RowAxisFarEdge(geometry.ActualBottom, geometry.Location.X, geometry.ActualRight);

        // The one core the four overloads above unpack their box/geometry's Location.Y/Location.X/
        // ActualRight into - CssBox and BoxGeometrySnapshot.BoxGeometry expose the same three physical
        // fields this needs but share no common interface, so the overloads exist only to bridge that,
        // not to duplicate the axis-selection rule itself.
        private double RowAxisNearEdge(double locationY, double locationX, double actualRight) =>
            !_isVertical ? locationY : _rowAxisStartIsAtMax ? actualRight : locationX;

        private double RowAxisFarEdge(double actualBottom, double locationX, double actualRight) =>
            !_isVertical ? actualBottom : _rowAxisStartIsAtMax ? locationX : actualRight;

        /// <summary>
        /// Builds each detached header's/footer's own <see cref="CssBox.CollapsedBorderSegments"/> -
        /// once per <see cref="CssProxyBox"/>, i.e. once per page it is shown on (every occurrence goes
        /// through a proxy, including a group's only appearance when it does not repeat - see
        /// <see cref="CreateHeaderProxy"/>/<see cref="CreateFooterProxy"/>'s call sites). Two things a
        /// repeated group needs that a plain body row never does:
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Its own internal grid lines translate per page</b>, read from the proxy's own captured
        /// <see cref="CssProxyBox.SourceGeometry"/> rather than the shared source rows' live geometry -
        /// see <see cref="EmitCollapsedBorderSegments"/>'s remarks for why the live geometry is not
        /// trustworthy here. A group's own topology (which cells/rows exist) is page-invariant, so
        /// <see cref="TableGrid"/>/<see cref="CollapsedBorderModel"/>'s already-resolved values are still
        /// used for style/width/color - only position is re-read per proxy. X does not need the same
        /// treatment: a repeat's <c>startX</c> is always <see cref="_tableBox"/>'s own <c>ClientLeft</c>,
        /// identical on every page, so the existing live-geometry <see cref="GetGridLineX"/> is safe to
        /// reuse for every segment this method emits, including the boundary one below.
        /// </para>
        /// <para>
        /// <b>The line where the group meets the body is genuinely different per page</b> - CSS 2.1
        /// §17.6.2 resolves a border against whichever row is visually adjacent, and a repeat's neighbor
        /// is whatever row starts/ends <i>that page</i>, not the header/footer's original DOM neighbor.
        /// This is why that one line is excluded from the "own outer edge" loop below and resolved fresh
        /// via <see cref="CollapsedBorderModel.ResolveRepeatedGroupBoundary"/> against the real adjacent
        /// row instead of <see cref="_collapsedBorders"/>'s single, DOM-order-based resolution for it.
        /// </para>
        /// </remarks>
        private void EmitHeaderFooterBorderSegments()
        {
            if (_headerBox is not null) _headerBox.CollapsedBorderSegments = null;
            if (_footerBox is not null) _footerBox.CollapsedBorderSegments = null;

            if (_grid is not { } grid || _collapsedBorders is not { } model) return;

            // Accumulated across every proxy of the same source, exactly like _tableBox's own segments
            // span every page it's on: FragmentEmitter gives a repeated group's fragment the *source*
            // box's identity on every page (ChildrenOf yields proxy.SourceBox, not the proxy itself), so
            // paint's box.CollapsedBorderSegments check reads _headerBox/_footerBox - one property, not
            // one per proxy - and relies on each page's own fragment.OriginY/clip to show only the
            // segments actually on that page (see PaintCollapsedTableBorders' IsRectVisible culling).
            var headerSegments = _headerBox is null ? null : new List<CollapsedBorderSegment>();
            var footerSegments = _footerBox is null ? null : new List<CollapsedBorderSegment>();

            foreach (var proxy in _tableBox.Boxes.OfType<CssProxyBox>())
            {
                var isHeader = ReferenceEquals(proxy.SourceBox, _headerBox);
                var isFooter = !isHeader && ReferenceEquals(proxy.SourceBox, _footerBox);
                if (!isHeader && !isFooter) continue;

                var snapshot = proxy.SourceGeometry;
                if (snapshot is null) continue;

                var sourceStart = isHeader ? 0 : grid.RowCount - FooterRowCountInGrid;
                var sourceCount = isHeader ? HeaderRowCountInGrid : FooterRowCountInGrid;
                if (sourceCount <= 0) continue;

                var segments = isHeader ? headerSegments! : footerSegments!;

                // boundaryLine is needed before SnapshotLine is defined, since SnapshotLine's own two
                // "outer" branches also cover the group's boundary-to-body line (whichever of them is
                // reached when line == boundaryLine) - see the remarks below.
                var boundaryLine = isHeader ? sourceStart + sourceCount : sourceStart;

                double? SnapshotLine(int line)
                {
                    if (line <= sourceStart)
                    {
                        if (!snapshot.TryGetGeometry(grid.RowAt(sourceStart), out var top)) return null;
                        return RowAxisNearEdge(top);
                    }
                    if (line >= sourceStart + sourceCount)
                    {
                        if (!snapshot.TryGetGeometry(grid.RowAt(sourceStart + sourceCount - 1), out var bottom)) return null;
                        return RowAxisFarEdge(bottom);
                    }
                    // Interior to the group's own row range - see GetGridLineY's remarks: the block-start-
                    // ward neighbor's own far edge already is the shared line's center, no correction needed.
                    return snapshot.TryGetGeometry(grid.RowAt(line - 1), out var above)
                        ? RowAxisFarEdge(above)
                        : null;
                }

                // The group's own internal lines and whichever of its two outer edges is not the
                // boundary to the body (the other is resolved fresh, below).
                var ownLineStart = isHeader ? sourceStart : sourceStart + 1;
                var ownLineEnd = isHeader ? sourceStart + sourceCount - 1 : sourceStart + sourceCount;

                var proxyNear = RowAxisNearEdge(proxy);
                var proxyFar = RowAxisFarEdge(proxy);
                var groupRow = isHeader ? sourceStart + sourceCount - 1 : sourceStart;

                // The row whose *span* reaches this boundary, not the first one whose own near edge is
                // past it - a row exactly flush with the proxy's own far edge (the ordinary case) still
                // needs to match despite ordinary floating-point accumulation across a deep layout tree,
                // which is all the epsilon below now guards against (issue #1138 removed the
                // border-collapse overlap this used to also have to tolerate). The comparison direction
                // flips with row-axis physical direction: a vertical-rl table's row-axis physical order
                // runs opposite its topological order (row 0 sits at the physical-max edge), so "the first
                // row topologically after the header" is the first row whose own far edge has fallen
                // *below* (not risen above) the header's own far edge.
                var adjacentRowIndex = isHeader
                    ? _bodyRows.FindIndex(r => _rowAxisStartIsAtMax ? RowAxisFarEdge(r) <= proxyFar + 0.5 : RowAxisFarEdge(r) >= proxyFar - 0.5)
                    : _bodyRows.FindLastIndex(r => _rowAxisStartIsAtMax ? RowAxisNearEdge(r) >= proxyNear - 0.5 : RowAxisNearEdge(r) <= proxyNear + 0.5);

                // Resolved before anything is emitted, not at the boundary's own turn below: the
                // inline-axis loop's runs reach this same line, and the joint they compete for there has
                // to be decided against the border that will actually be painted on it. The two arms
                // match the emission arms below - a fresh per-page resolution where a real adjacent row
                // exists, the whole-table static one where none does (see those arms' own remarks).
                var groupRowGroup = isHeader ? _headerBox : _footerBox;

                var boundaryResolved = adjacentRowIndex >= 0
                    ? CollapsedBorderModel.ResolveRepeatedGroupBoundary(
                        grid, groupRow, groupRowGroup, HeaderRowCountInGrid + adjacentRowIndex,
                        groupIsAbove: isHeader, IsLeftToRight(), _blockStartBorder, _blockEndBorder)
                    : null;

                CollapsedBorder BlockBorderAt(int line, int column) =>
                    line == boundaryLine && boundaryResolved is not null
                        ? boundaryResolved[column]
                        : model.Horizontal(line, column);

                // Inline-axis lines first, block-axis lines second - see InlineLineOwnsJoint's own
                // remarks for why that order is half of what settles each joint square.
                for (var line = 0; line <= grid.ColumnCount; line++)
                {
                    if (model.VerticalLineWidth[line] <= 0) continue;
                    var colAxisCenter = GetGridLineX(grid, line);
                    if (colAxisCenter is null) continue;

                    var jointColumn = JointColumn(grid, line);

                    EmitInlineAxisRuns(
                        segments, grid, line, colAxisCenter.Value, sourceStart, sourceCount,
                        row => model.Vertical(row, line),
                        blockLine => BlockBorderAt(blockLine, jointColumn),
                        SnapshotLine);
                }

                for (var line = ownLineStart; line <= ownLineEnd; line++)
                {
                    if (model.HorizontalLineWidth[line] <= 0) continue;
                    var rowAxisCenter = SnapshotLine(line);
                    if (rowAxisCenter is null) continue;

                    var jointRow = JointRow(grid, line);

                    EmitBlockAxisRuns(
                        segments, grid, line, rowAxisCenter.Value,
                        column => model.Horizontal(line, column),
                        inlineLine => model.Vertical(jointRow, inlineLine));
                }

                var boundaryJointRow = JointRow(grid, boundaryLine);

                if (boundaryResolved is not null)
                {
                    // proxyFar/proxyNear already name the shared line's true center - see GetGridLineY's
                    // own remarks - so this has to agree exactly with SnapshotLine(boundaryLine)'s value
                    // (used by the inline-axis loop above for any run spanning the group's full row
                    // range), which reads from the very same proxyFar/bottom-far-edge (equivalently
                    // proxyNear/top-near-edge), so a divider that reaches this line still meets the
                    // boundary segment exactly.
                    var boundaryPos = isHeader ? proxyFar : proxyNear;

                    EmitBlockAxisRuns(
                        segments, grid, boundaryLine, boundaryPos,
                        column => boundaryResolved[column],
                        inlineLine => model.Vertical(boundaryJointRow, inlineLine));
                }
                else if (model.HorizontalLineWidth[boundaryLine] > 0)
                {
                    // No opposing row exists at all on either side of this line (a <thead>-only/<tfoot>-only
                    // table, or a header immediately followed by a footer with no body rows in between) -
                    // this boundary is then either the table's own true outer edge or a fixed header/footer
                    // adjacency that doesn't vary per page either way, both of which the whole-table static
                    // resolution already models correctly (Column/ColumnGroup/Table origins apply exactly
                    // at line 0/RowCount - see CollectHorizontal), unlike the fresh per-page resolution
                    // above, which deliberately excludes those origins because they don't apply to a
                    // genuinely interior line. SnapshotLine(boundaryLine) already names the shared line's
                    // true center (see its own definition above), so its value is used directly.
                    var rowAxisCenter = SnapshotLine(boundaryLine);
                    if (rowAxisCenter is not null)
                    {
                        EmitBlockAxisRuns(
                            segments, grid, boundaryLine, rowAxisCenter.Value,
                            column => model.Horizontal(boundaryLine, column),
                            inlineLine => model.Vertical(boundaryJointRow, inlineLine));
                    }
                }
            }

            if (_headerBox is not null) _headerBox.CollapsedBorderSegments = headerSegments;
            if (_footerBox is not null) _footerBox.CollapsedBorderSegments = footerSegments;
        }

        /// <summary>
        /// Walks <paramref name="count"/> unit segments (columns for a horizontal line, rows for a
        /// vertical one), merging consecutive ones with an identical resolved border into one run and
        /// reporting each run via <paramref name="emit"/> - the [start, end) index range and the shared
        /// <see cref="CollapsedBorder"/>. A segment that doesn't paint (<see cref="CollapsedBorder.IsPainted"/>
        /// false) ends whatever run precedes it without starting a new one.
        /// </summary>
        private static void EmitRuns(int count, Func<int, CollapsedBorder> resolvedAt, Action<int, int, CollapsedBorder> emit)
        {
            var runStart = -1;
            var current = CollapsedBorder.None;

            for (var i = 0; i <= count; i++)
            {
                var resolved = i < count ? resolvedAt(i) : CollapsedBorder.None;
                var continuesRun = runStart >= 0 && resolved.IsPainted &&
                    resolved.Style == current.Style && resolved.Width == current.Width && resolved.PaintColor == current.PaintColor;

                if (continuesRun) continue;

                if (runStart >= 0) emit(runStart, i, current);

                if (i < count && resolved.IsPainted)
                {
                    runStart = i;
                    current = resolved;
                }
                else
                {
                    runStart = -1;
                }
            }
        }

        /// <summary>
        /// The document-space row-axis position (physical Y for a horizontal-tb table, physical X for a
        /// vertical one) of horizontal grid line <paramref name="line"/>'s <i>center</i> (0..RowCount),
        /// read from this pass's real, laid-out row geometry (post-<see cref="ReflectRowAxisForVerticalRl"/>
        /// for <c>vertical-rl</c>, which this method runs after) rather than derived arithmetically. At
        /// every line - outer or interior - a row's own half-border reservation and its neighbor's own
        /// half already meet exactly at the shared line's center (<see cref="VerticalSpacingAt"/>'s own
        /// remarks): the table's own border box supplies the other half at an outer edge, and the
        /// block-start-ward neighbor's own half supplies it at an interior one. Either way, the
        /// block-start-ward neighbor's own row-axis-far edge already <i>is</i> the center - no further
        /// correction is needed to recover it (issue #1138 fixed a stale half-width correction here that
        /// assumed the two neighbors instead overlapped).
        /// </summary>
        private double GetGridLineY(TableGrid grid, int line)
        {
            if (line <= 0) return RowAxisNearEdge(grid.RowAt(0));
            if (line >= grid.RowCount) return RowAxisFarEdge(grid.RowAt(grid.RowCount - 1));

            return RowAxisFarEdge(grid.RowAt(line - 1));
        }

        /// <summary>
        /// The document-space column-axis position (physical X for a horizontal-tb table, physical Y for
        /// a vertical one) of vertical grid line <paramref name="line"/>'s <i>center</i> (0..ColumnCount) -
        /// read off the first real cell anywhere in the grid whose own edge is that line, since a ragged
        /// row can leave some rows with no cell there at all. Null only for a column with no real cell in
        /// any row on either side of it (a fully empty column), which has no geometry to draw a segment at.
        /// </summary>
        /// <remarks>
        /// See <see cref="GetGridLineY"/>'s own remarks for why no adjustment is needed at any line,
        /// outer or interior: a cell's own half-border reservation on each side already meets its
        /// neighbor's own half exactly at the shared line's center, so the first branch (a real cell
        /// starting at this column) and the fallback (a cell ending at this column, found only when no row
        /// starts one here - e.g. a colspan crossing the line from the column-axis-min side) now name the
        /// <i>same</i> point rather than opposite edges of an overlap band.
        /// </remarks>
        private double? GetGridLineX(TableGrid grid, int line)
        {
            for (var r = 0; r < grid.RowCount; r++)
            {
                // CellAt also answers with a colspan reaching across the line from an earlier column,
                // whose near edge is that earlier column's line: a title row spanning the table put every
                // interior column line on the table's left edge (issue #2555). Only a cell whose own
                // edge is this line names its position.
                if (line < grid.ColumnCount && grid.CellAt(r, line) is { } right && StartsAt(right, line))
                    return _isVertical ? right.Location.Y : right.Location.X;
                if (line > 0 && grid.CellAt(r, line - 1) is { } left && EndsAt(left, line))
                    return _isVertical ? left.ActualBottom : left.ActualRight;
            }

            return null;

            bool StartsAt(CssBox cell, int column) => !grid.TryGetSpan(cell, out var span) || span.Column == column;

            bool EndsAt(CssBox cell, int column) => !grid.TryGetSpan(cell, out var span) || span.Column + span.ColSpan == column;
        }

        /// <summary>
        /// Get the table boxes into the proper fields.
        /// </summary>
        private void AssignBoxKinds()
        {
            // A continuation's header/footer are not in the table's child list to be found: an earlier
            // pass detached them, and skipping the restore is what keeps every earlier page's repeated
            // copy alive. They come from what that pass settled instead.
            //
            // Explicitly only on a continuation, though a fresh run's setup is empty anyway: seeding
            // _headerBox from a setup a fresh run had somehow inherited would run *after* the restore put
            // the real <thead> back, and AssignBoxKinds pushes a second header group onto _bodyRows -
            // which is exactly #353's double-count.
            if (_continuesAPreviousPass)
            {
                if (_setup.Header is { } header)
                    (_headerBox, _headerIndex, _headerHeight, _headerRepeats) = header;

                if (_setup.Footer is { } footer)
                    (_footerBox, _footerIndex, _footerHeight, _footerRepeats) = footer;
            }

            // Counts every row of the table's own grid in source order, collapsed ones included - the
            // original-index half of the pair InsertEmptyBoxes/LayoutBodyRow need to map a rowspan onto
            // _bodyRows correctly (see _bodyRowOriginalIndices).
            var originalRowIndex = 0;

            foreach (var box in _tableBox.Boxes)
            {
                // A proxy standing in for a detached group is this engine's own output rather than
                // markup, and it inherits the source's Display - so on a continuation, where the restore
                // that drops proxies is deliberately skipped, the first one would be taken for the header
                // itself and the rest classified as body rows. A proxy has no cells, so positioning one
                // as a row throws on an empty sequence (issue #353, from the other direction).
                if (box is CssProxyBox) continue;

                switch (box.DerivedStyle.ActualDisplay)
                {
                    case Keywords.TableCaption:
                        _captionBoxes.Add(box);
                        break;
                    case Keywords.TableRow:
                        if (!IsRowCollapsed(box))
                        {
                            _bodyRows.Add(box);
                            _bodyRowOriginalIndices.Add(originalRowIndex);
                        }
                        originalRowIndex++;
                        break;
                    case Keywords.TableRowGroup:
                        foreach (CssBox childBox in box.Boxes)
                        {
                            if (childBox.DerivedStyle.ActualDisplay != Keywords.TableRow) continue;

                            if (!IsRowCollapsed(childBox))
                            {
                                _bodyRows.Add(childBox);
                                _bodyRowOriginalIndices.Add(originalRowIndex);
                            }
                            originalRowIndex++;
                        }
                        break;
                    case Keywords.TableHeaderGroup:
                        if (_headerBox != null)
                        {
                            _bodyRows.Add(box);
                            _bodyRowOriginalIndices.Add(originalRowIndex);
                        }
                        else
                            _headerBox = box;
                        originalRowIndex++;
                        break;
                    case Keywords.TableFooterGroup:
                        if (_footerBox != null)
                        {
                            _bodyRows.Add(box);
                            _bodyRowOriginalIndices.Add(originalRowIndex);
                        }
                        else
                            _footerBox = box;
                        originalRowIndex++;
                        break;
                    case Keywords.TableColumn:
                        for (int i = 0; i < GetSpan(box); i++)
                            _columns.Add(box);
                        break;
                    case Keywords.TableColumnGroup:
                        // Anything else in it has no box (CSS 2.1 §17.2.1 rule 1.2).
                        if (!box.Boxes.Exists(static child => child.DerivedStyle.ActualDisplay == Keywords.TableColumn))
                        {
                            int gspan = GetSpan(box);
                            for (int i = 0; i < gspan; i++)
                            {
                                _columns.Add(box);
                            }
                        }
                        else
                        {
                            foreach (CssBox bb in box.Boxes)
                            {
                                if (bb.DerivedStyle.ActualDisplay != Keywords.TableColumn) continue;

                                int bbspan = GetSpan(bb);
                                for (int i = 0; i < bbspan; i++)
                                {
                                    _columns.Add(bb);
                                }
                            }
                        }
                        break;
                }
            }

            if (_headerBox != null)
                _allRows.AddRange(_headerBox.Boxes.Where(r => !IsRowCollapsed(r)));

            _allRows.AddRange(_bodyRows);

            if (_footerBox != null)
                _allRows.AddRange(_footerBox.Boxes.Where(r => !IsRowCollapsed(r)));

            // CSS 2.1 §17.4: caption-side's only two values split the table's caption(s) into a group
            // stacked above the row grid and a group stacked below it - each caption goes by its own
            // computed value, not the table's or the first caption's.
            foreach (var caption in _captionBoxes)
            {
                (caption.CaptionSide.Value == CaptionSideMode.Bottom ? _bottomCaptions : _topCaptions).Add(caption);
            }
        }

        /// <summary>
        /// Populates <see cref="_allRowsOriginalIndices"/>: <see cref="_headerBox"/>'s own real per-row
        /// numbering (<see cref="ComputeRowGroupOriginalIndices"/>), continued by one more unbroken counter
        /// across <see cref="_tableBox"/>'s remaining children - mirroring <see cref="AssignBoxKinds"/>'s
        /// own <c>TableRow</c>/<c>TableRowGroup</c> cases exactly, so the result stays index-aligned with
        /// <see cref="_bodyRows"/>, but never incrementing for <see cref="_footerBox"/> itself.
        /// </summary>
        /// <remarks>
        /// A first cut rebased <see cref="_bodyRowOriginalIndices"/>'s own values (which count the header
        /// as one unit, and may have a footer's own unit mixed in) by a single constant, reasoning that
        /// only each body row's original index *relative to the first body row* is used. That reasoning
        /// holds only when a <c>&lt;tfoot&gt;</c> sits before every body row - real, HTML-table-content-
        /// model-legal markup can place one *between* two <c>&lt;tbody&gt;</c> groups instead, where the
        /// footer's one-unit slot perturbs only the body rows *after* it, not by a constant every body
        /// row shares. A fresh, independent walk has no such position-dependent term to get wrong: the
        /// footer is simply never counted, wherever it sits, which is what "no unit for a box that isn't
        /// part of this numbering" already means for the header's own leading contribution too.
        /// </remarks>
        private void ComputeAllRowsOriginalIndices()
        {
            _allRowsOriginalIndices.Clear();
            _allRowsOriginalIndices.AddRange(ComputeRowGroupOriginalIndices(_headerBox));

            var originalRowIndex = _headerBox?.Boxes.Count(r => r.DerivedStyle.ActualDisplay == Keywords.TableRow) ?? 0;

            foreach (var box in _tableBox.Boxes)
            {
                if (box is CssProxyBox) continue;
                if (ReferenceEquals(box, _headerBox) || ReferenceEquals(box, _footerBox)) continue;

                switch (box.DerivedStyle.ActualDisplay)
                {
                    case Keywords.TableRow:
                        if (!IsRowCollapsed(box)) _allRowsOriginalIndices.Add(originalRowIndex);
                        originalRowIndex++;
                        break;
                    case Keywords.TableRowGroup:
                        foreach (var childBox in box.Boxes)
                        {
                            if (childBox.DerivedStyle.ActualDisplay != Keywords.TableRow) continue;

                            if (!IsRowCollapsed(childBox)) _allRowsOriginalIndices.Add(originalRowIndex);
                            originalRowIndex++;
                        }
                        break;
                    case Keywords.TableHeaderGroup or Keywords.TableFooterGroup:
                        // A second <thead>/<tfoot> - AssignBoxKinds folds it into _bodyRows as one whole
                        // entry, with no collapse check of its own (mirrored here unchanged, not newly
                        // introduced) - needs the same one-unit counting to stay index-aligned with it.
                        _allRowsOriginalIndices.Add(originalRowIndex);
                        originalRowIndex++;
                        break;
                }
            }
        }

        /// <summary>
        /// Populates <see cref="_headerRowSpansCrossingIntoBody"/>: every header cell whose <c>rowspan</c>
        /// reaches past the header's own last row (issue #788). <see cref="TableGrid"/>/column-placement
        /// (<see cref="ComputeColumnPlacements"/>, built over the whole-grid <see cref="_allRows"/>) already
        /// treats such a span as reaching into the body and reserves a column for it there - this is the
        /// other half, finding which cells those are so the rest of this engine can agree.
        /// </summary>
        /// <remarks>
        /// A footer-opened span crossing into the body is not possible to detect the same way and does not
        /// need to be: <see cref="_allRows"/> always places footer rows after every body row, so a footer
        /// row's own grid index is never small enough for <see cref="GetEffectiveEndRowIndex(int, int, IReadOnlyList{int}, int)"/>
        /// to walk past it into anything - there is nothing after the footer in the grid to cross into.
        /// </remarks>
        private void ComputeHeaderRowSpansCrossingIntoBody()
        {
            _headerRowSpansCrossingIntoBody.Clear();

            if (_headerBox is null || _bodyRows.Count == 0) return;

            var headerRowCountInGrid = HeaderRowCountInGrid;
            var headerRowIndex = 0;

            foreach (var row in _headerBox.Boxes)
            {
                if (row.DerivedStyle.ActualDisplay != Keywords.TableRow) continue;
                if (IsRowCollapsed(row)) continue;

                foreach (var cell in row.Boxes)
                {
                    var rowSpan = GetRowSpan(cell);
                    if (rowSpan <= 1) continue;

                    var gridEndRow = GetEffectiveEndRowIndex(
                        headerRowIndex, rowSpan, _allRowsOriginalIndices, _allRowsOriginalIndices.Count);

                    if (gridEndRow < headerRowCountInGrid) continue;

                    _headerRowSpansCrossingIntoBody[cell] =
                        Math.Min(gridEndRow - headerRowCountInGrid, _bodyRows.Count - 1);
                }

                headerRowIndex++;
            }
        }

        /// <summary>
        /// Whether <paramref name="row"/> is a table row (or a row inside a collapsed row group -
        /// <c>visibility</c> is an inherited property, so a <c>&lt;tbody&gt;</c>/<c>&lt;thead&gt;</c>/
        /// <c>&lt;tfoot&gt;</c> marked <c>collapse</c> already gives every row inside it the same
        /// computed value without this engine having to walk up to the group itself) that CSS 2.1
        /// <see href="https://www.w3.org/TR/CSS21/tables.html#dynamic-effects">§17.6.1</see> removes
        /// from the table's rendering entirely - as if it had <c>display: none</c>, so it takes no
        /// layout space and the rows after it shift up to fill the gap. Distinct from
        /// <c>visibility: hidden</c>, which this engine still lays out normally (its space stays
        /// reserved) and only <see cref="PeachBrackets.Html.Paint.FragmentPainter"/> skips painting.
        /// </summary>
        private static bool IsRowCollapsed(CssBox row) => row.Visibility.Value == Visibility.Collapse;

        /// <summary>
        /// Insert EmptyBoxes for vertical cell spanning.
        /// </summary>
        private void InsertEmptyBoxes()
        {
            if (_tableBox._tableFixed) return;

            for (var currentRow = 0; currentRow < _bodyRows.Count; currentRow++)
            {
                var row = _bodyRows[currentRow];

                for (var k = 0; k < row.Boxes.Count; k++)
                {
                    var cell = row.Boxes[k];
                    var rowSpan = GetRowSpan(cell);
                    var realColumnIndex = GetCellRealColumnIndex(cell); //Real column of the cell
                    var endRowIndex = GetEffectiveEndRowIndex(currentRow, rowSpan);

                    InsertSpacingBoxesForSpan(cell, realColumnIndex, currentRow, endRowIndex);
                }
            }

            // A header cell whose rowspan crosses into the body (issue #788) isn't reached by the loop
            // above - it isn't itself a member of any _bodyRows entry's Boxes - so it needs its own
            // placeholder pass, opening at the sentinel row index TableRowCursor.RowIndex already uses
            // for "opened outside the body's own numbering" (-1) rather than any real _bodyRows index.
            foreach (var (cell, endBodyRow) in _headerRowSpansCrossingIntoBody)
            {
                InsertSpacingBoxesForSpan(cell, GetCellRealColumnIndex(cell), -1, endBodyRow);
            }

            _tableBox._tableFixed = true;
        }

        /// <summary>
        /// Places a <see cref="CssSpacingBox"/> continuation placeholder for <paramref name="cell"/>'s own
        /// <c>rowspan</c> into every <see cref="_bodyRows"/> entry between <paramref name="openingBodyRow"/>
        /// (exclusive) and <paramref name="endRowIndex"/> (inclusive), at <paramref name="realColumnIndex"/> -
        /// the shared body of <see cref="InsertEmptyBoxes"/>'s own loop, reused for a header-opened cell
        /// crossing into the body (issue #788), whose own opening row isn't a member of <see cref="_bodyRows"/>
        /// at all.
        /// </summary>
        /// <remarks>
        /// The placeholder goes before the first box of the row whose real column (from
        /// <see cref="_columnPlacements"/>, which follows the HTML Standard's table-forming algorithm) is past
        /// <paramref name="realColumnIndex"/>, or at the end of the row when there is none (a rowspan in the
        /// table's last column, issue #522). Row layout walks a row's boxes in order and only ever moves right,
        /// so a placeholder out of column order shifts every cell after it. Counting boxes and colspans to find
        /// the position instead went wrong when an earlier column's placeholder had not been inserted yet (a
        /// rowspan opened in a later row, issue #2550) and when a colspan in one row of the span changed the
        /// count used for the rows after it (issue #2551).
        /// </remarks>
        private void InsertSpacingBoxesForSpan(CssBox cell, int realColumnIndex, int openingBodyRow, int endRowIndex)
        {
            for (var i = openingBodyRow + 1; i <= endRowIndex; i++)
            {
                var boxes = _bodyRows[i].Boxes;
                var position = boxes.FindIndex(box => GetCellRealColumnIndex(box) > realColumnIndex);
                var spacer = new CssSpacingBox(_tableBox, ref cell, openingBodyRow, endRowIndex);
                if (position < 0)
                    boxes.Add(spacer);
                else
                    boxes.Insert(position, spacer);
                _bodyRows[i].HoldsSpacingBox = true;
            }
        }

        /// <summary>
        /// Maps a cell's <c>rowspan</c> - a count of rows in the table's own row grid, collapsed ones
        /// included - to the index of the last row in <see cref="_bodyRows"/> it actually reaches once
        /// <c>visibility: collapse</c> rows (CSS 2.1 §17.6.1) are excluded from that list. Walking the
        /// same number of steps through the shorter filtered list instead, as a raw
        /// <c>currentRow + rowSpan - 1</c> would, lands a span that opens before a collapsed row and
        /// extends into or past it one row too far for every collapsed row it crosses (issue #665).
        /// </summary>
        /// <param name="startRowIndex">
        /// the cell's own row, as an index into <see cref="_bodyRows"/> - or <c>-1</c>, the
        /// <see cref="TableRowCursor.RowIndex"/> sentinel for a <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c>
        /// group being measured on its own cursor, whose rows are not in <see cref="_bodyRows"/> at all.
        /// </param>
        /// <param name="rowSpan">the cell's raw <c>rowspan</c> value</param>
        private int GetEffectiveEndRowIndex(int startRowIndex, int rowSpan) =>
            GetEffectiveEndRowIndex(startRowIndex, rowSpan, _bodyRowOriginalIndices, _bodyRows.Count);

        /// <summary>
        /// The general form of the mapping above, parameterized over <paramref name="originalIndices"/>/
        /// <paramref name="rowCount"/> rather than reaching for <see cref="_bodyRowOriginalIndices"/>/
        /// <see cref="_bodyRows"/> directly, so <see cref="DetachAndMeasureRepeatedRowGroups"/>'s
        /// header/footer loops can apply the identical collapsed-row remapping against their own
        /// row-group-local numbering (<see cref="ComputeRowGroupOriginalIndices"/>) instead of the body's
        /// - a header/footer rowspan crossing one of the group's own <c>visibility: collapse</c> rows has
        /// exactly the same off-by-one-per-collapsed-row failure mode issue #665 fixed for body rows, and
        /// issue #742's own review is what found it unfixed here.
        /// </summary>
        private static int GetEffectiveEndRowIndex(
            int startRowIndex, int rowSpan, IReadOnlyList<int> originalIndices, int rowCount)
        {
            // Nothing here to map collapsed rows against - fall back to the raw span arithmetic
            // CssSpacingBox used before this mapping existed, which is also correct whenever rowSpan is 1
            // or startRowIndex is otherwise out of range.
            if (startRowIndex < 0 || rowSpan <= 1 || startRowIndex >= originalIndices.Count)
                return startRowIndex + rowSpan - 1;

            var targetOriginalIndex = originalIndices[startRowIndex] + rowSpan - 1;

            var endRowIndex = startRowIndex;
            for (var i = startRowIndex + 1; i < rowCount && originalIndices[i] <= targetOriginalIndex; i++)
                endRowIndex = i;

            return endRowIndex;
        }

        /// <summary>
        /// <paramref name="groupBox"/>'s own row-group-local twin of <see cref="_bodyRowOriginalIndices"/>:
        /// for each of its rows kept after <c>visibility: collapse</c> filtering, in order, the raw index
        /// (collapsed rows counted too) it had among <paramref name="groupBox"/>'s own children alone - a
        /// detached header's/footer's own rows are never part of <see cref="_bodyRows"/>' numbering, so
        /// they need this same mapping computed fresh, against only their own group's rows.
        /// </summary>
        private static List<int> ComputeRowGroupOriginalIndices(CssBox? groupBox)
        {
            var indices = new List<int>();
            if (groupBox is null) return indices;

            var originalRowIndex = 0;
            foreach (var row in groupBox.Boxes)
            {
                if (row.DerivedStyle.ActualDisplay != Keywords.TableRow) continue;

                if (!IsRowCollapsed(row)) indices.Add(originalRowIndex);
                originalRowIndex++;
            }

            return indices;
        }

        /// <summary>How many of <see cref="_allRows"/>'s leading entries are the (filtered) header rows - the offset into it <see cref="_bodyRows"/> starts at.</summary>
        private int HeaderRowCountInGrid => _headerBox?.Boxes.Count(r => !IsRowCollapsed(r)) ?? 0;

        /// <summary>How many of <see cref="_allRows"/>'s trailing entries are the (filtered) footer rows.</summary>
        private int FooterRowCountInGrid => _footerBox?.Boxes.Count(r => !IsRowCollapsed(r)) ?? 0;

        /// <summary>
        /// The last grid row (inclusive, 0-based into <see cref="_allRows"/>) a cell starting at grid row
        /// <paramref name="gridRow"/> with the given <paramref name="rowSpan"/> actually reaches - needs
        /// the same body-row visibility:collapse remapping (<see cref="GetEffectiveEndRowIndex(int, int)"/>,
        /// issue #665) whether the caller wants it for the collapsed-border grid or for
        /// <see cref="GetCellRealColumnIndex"/>'s own cache, so <see cref="ComputeColumnPlacements"/> (the
        /// one caller left - <see cref="BuildTableGrid"/> reuses its output rather than asking again) is
        /// the single place this has to be right. A header row's rowspan needs the identical remapping
        /// too (issue #788: a rowspan crossing a <c>visibility: collapse</c> header row, or reaching past
        /// the header into the body, otherwise lands one row short or long per collapsed row it crosses -
        /// the same failure mode issue #665 already fixed for a body row's own rowspan), via
        /// <see cref="_allRowsOriginalIndices"/> rather than <see cref="_bodyRowOriginalIndices"/>, since a
        /// header-opened span's own start index is in the header's portion of the whole-grid numbering, not
        /// the body's. A footer row's rowspan needs no remapping (<see cref="_allRows"/> always places
        /// footer rows last, so a footer-opened span has nothing after it in the grid to cross into or
        /// reach past - the raw arithmetic fallback below is already correct for it).
        /// A body row's rowspan likewise stops at the last body row: the <c>&lt;tfoot&gt;</c> below is a row group of
        /// its own, and HTML's table model (forming a table, ending a row group) - like every browser engine - does not
        /// let a cell cross into the next group, so the footer's cells keep their own columns.
        /// </summary>
        private int GetLastRowInGrid(int gridRow, CssBox cell, int rowSpan)
        {
            var headerRowCount = HeaderRowCountInGrid;
            var bodyRowCount = _bodyRows.Count;

            if (gridRow >= headerRowCount && gridRow < headerRowCount + bodyRowCount)
            {
                var bodyIndex = gridRow - headerRowCount;
                return GetEffectiveEndRowIndex(bodyIndex, rowSpan) + headerRowCount;
            }

            if (gridRow < headerRowCount)
            {
                return GetEffectiveEndRowIndex(gridRow, rowSpan, _allRowsOriginalIndices, _allRowsOriginalIndices.Count);
            }

            return gridRow + rowSpan - 1;
        }

        /// <summary>
        /// Builds <see cref="_grid"/> from <see cref="_allRows"/>/<see cref="_columns"/> and this table's
        /// own <see cref="_columnPlacements"/>/<see cref="_columnPlacementsColumnCount"/>
        /// (<see cref="ComputeColumnPlacements"/> has already computed both by the time this runs) rather
        /// than asking <see cref="TableGrid.Build(IReadOnlyList{CssBox}, IReadOnlyList{CssBox}, Dictionary{CssBox, CellPlacement}, int)"/>'s
        /// other overload to recompute them - the placement algorithm running twice per layout pass for
        /// every collapsed-border table was real, avoidable work.
        /// </summary>
        private TableGrid BuildTableGrid() =>
            TableGrid.Build(_allRows, _columns, _columnPlacements!, _columnPlacementsColumnCount);

        /// <summary>
        /// Populates <see cref="_columnPlacements"/>/<see cref="_columnPlacementsColumnCount"/> - every
        /// real cell's grid column via <see cref="TableGrid.ComputeColumnPlacements"/> - so
        /// <see cref="GetCellRealColumnIndex"/> no longer has to sum a row's own preceding <c>Boxes</c>,
        /// which - for a detached header's/footer's own row - under-counts past a rowspan gap
        /// <see cref="InsertEmptyBoxes"/> never pads (issue #740). <see cref="BuildTableGrid"/> reuses this
        /// same output for the collapsed-border grid rather than recomputing it. Must run after
        /// <see cref="AssignBoxKinds"/> (needs <see cref="_allRows"/>/
        /// <see cref="_headerBox"/>/<see cref="_bodyRows"/>) and before <see cref="InsertEmptyBoxes"/>,
        /// whose own first call to <see cref="GetCellRealColumnIndex"/> depends on it - computed once
        /// regardless of <c>border-collapse</c>, since cell positioning (unlike <see cref="_grid"/>) isn't
        /// a collapse-only concern.
        /// </summary>
        private void ComputeColumnPlacements()
        {
            var initialColumnCount = 0;
            foreach (var _ in _columns) initialColumnCount++;

            var (placements, columnCount) = TableGrid.ComputeColumnPlacements(
                _allRows, initialColumnCount, GetRowSpan, GetColSpan, GetLastRowInGrid, keepUnstartedColumns: _isFixedLayout);

            _columnPlacements = placements;
            _columnPlacementsColumnCount = columnCount;
        }

        /// <summary>The table's own <c>direction</c> (not any cell's) - CSS 2.1 §17.6.2's position tiebreak reads this, not the writing direction of whatever happens to be adjacent.</summary>
        private bool IsLeftToRight() => _tableBox.Direction.Value == DirectionMode.Ltr;

        /// <summary>
        /// Determines <see cref="_columnCount"/> alone - split out from column-width calculation so the
        /// column count (and so <see cref="_allRows"/>/<see cref="_columns"/>) is known before
        /// <see cref="BuildTableGrid"/> needs it, without the width math running first.
        /// </summary>
        private void DetermineColumnCount()
        {
            if (_columns.Count > 0)
            {
                _columnCount = _columns.Count;
            }
            else
            {
                foreach (var b in _allRows)
                {
                    var rowColumnCount = b.Boxes.Sum(GetColSpan);
                    _columnCount = Math.Max(_columnCount, rowColumnCount);
                }

                // Without <col> elements the columns are those a cell starts in (see TableGrid.ComputeColumnPlacements): a colspan reaching past them adds none.
                if (_columnPlacements is { Count: > 0 })
                    _columnCount = _columnPlacementsColumnCount;
            }

            // Neither branch above can be narrower than every real cell's own rowspan-occupancy-aware
            // column - a header/footer row following a rowspan gap has fewer Boxes entries (so a smaller
            // naive sum) than real columns it needs, and a <col>-declared count can likewise under-declare
            // relative to actual cell content (the same "take the wider of the two" TableGrid.Build's own
            // column-count computation already applies). Without this floor, GetCellRealColumnIndex could
            // return a column _columnWidths (sized off _columnCount) is too short to index - LayoutBodyRow's
            // column-skip loop has no bound check of its own, unlike GetCellWidth's (issue #740).
            _columnCount = Math.Max(_columnCount, _columnPlacementsColumnCount);
        }

        /// <summary>
        /// The width column <paramref name="columnIndex"/>'s own <c>&lt;col&gt;</c>/<c>&lt;colgroup&gt;</c>
        /// box states, if it states one - CSS 2.1 §17.5.2.1's first (and §17.5.2.2's own) column-width
        /// source, identical for both algorithms so it lives in one place rather than two.
        /// </summary>
        /// <remarks>
        /// A percentage resolves against <paramref name="availCellSpace"/>; every other length unit goes
        /// through <see cref="CssValueParser.ParseLength(string, double, StyleCarrier)"/> against the column's
        /// own box, exactly as a cell's <c>width</c> does, so <c>mm</c>/<c>pt</c>/<c>em</c> behave the same
        /// on a <c>&lt;col&gt;</c> as on a <c>&lt;td&gt;</c>.
        /// </remarks>
        private bool TryGetColumnElementWidth(int columnIndex, double availCellSpace, out double width, bool allowZero = false)
        {
            width = 0;
            if (columnIndex >= _columns.Count) return false;

            var columnInlineSize = CellInlineSize(_columns[columnIndex]);
            CssLength len = new(columnInlineSize);

            // Fixed layout takes a zero width as stated; the auto algorithm treats it as no width at all.
            if (allowZero && len is { Number: 0, HasError: false } && CssValueParser.IsValidLength(columnInlineSize)) return true;

            if (!(len.Number > 0)) return false;

            width = len.IsPercentage
                ? CssValueParser.ParseNumber(columnInlineSize, availCellSpace)
                : CssValueParser.ParseLength(columnInlineSize, availCellSpace, _columns[columnIndex]);
            return width > 0;
        }

        /// <summary>
        /// Determine ColumnWidths, once <see cref="_columnCount"/> is already known.
        /// </summary>
        /// <returns></returns>
        private double CalculateColumnWidths()
        {
            //Initialize column widths array with NaNs
            _columnWidths = new double[_columnCount];
            for (var i = 0; i < _columnWidths.Length; i++)
                _columnWidths[i] = double.NaN;

            var availCellSpace = GetAvailableCellWidth();

            if (_columns.Count > 0)
            {
                // Fill ColumnWidths array by scanning column widths
                for (var i = 0; i < _columns.Count; i++)
                    if (TryGetColumnElementWidth(i, availCellSpace, out var columnWidth))
                        _columnWidths[i] = columnWidth;
            }
            else
            {
                // Fill ColumnWidths array by scanning width in table-cell definitions
                // css-tables-3 §3.8.3: columns are measured by increasing span, so cells that span one
                // column state their widths first and a spanning cell only supplies what those columns
                // still lack (a 100% heading over a 30%/70% pair adds nothing). Pass 0 = single-column
                // cells, pass 1 = spanning cells.
                for (var pass = 0; pass < 2; pass++)
                foreach (var row in _allRows)
                {
                    //Check for column width in table-cell definitions
                    for (var i = 0; i < _columnCount; i++)
                    {
                        if (i >= 20 && !double.IsNaN(_columnWidths[i])) continue; // limit column width check

                        if (i >= row.Boxes.Count || row.Boxes[i].DerivedStyle.ActualDisplay != Keywords.TableCell) continue;

                        var cell = row.Boxes[i];
                        if ((ColSpanOf(cell) > 1) != (pass == 1)) continue;

                        var len = CssValueParser.ParseLength(CellInlineSize(cell), availCellSpace, cell);

                        if (!(len > 0)) continue; //If some width specified

                        // A declared size is the CONTENT size under box-sizing: content-box (the
                        // default), so the cell's padding and border sit outside it. _columnWidths
                        // holds OUTER widths -- GetColumnMinWidths fills the same array from
                        // cell.GetMinMaxWidth(), which already includes them -- so storing the bare
                        // content width here made every explicitly sized column narrower than a
                        // browser's by exactly its padding plus border, and handed the difference to
                        // whichever column was auto. Zero under border-box, where the declared size
                        // already covers them.
                        //
                        // A percentage is the exception: a browser takes a percentage cell width as the
                        // cell's whole (border-box) share of the grid, so 50% beside an unsized cell
                        // splits the table evenly whatever padding either has.
                        if (!new CssLength(CellInlineSize(cell)).IsPercentage) len += CellInlineSizeExcludes(cell);

                        var colspan = ColSpanOf(cell);

                        if (colspan > 1)
                        {
                            var last = Math.Min(i + colspan, _columnWidths.Length);
                            double stated = 0;
                            var unset = 0;
                            for (var j = i; j < last; j++)
                            {
                                if (double.IsNaN(_columnWidths[j])) unset++;
                                else stated += _columnWidths[j];
                            }

                            if (stated >= len) continue; // the columns already cover the span

                            if (unset > 0)
                            {
                                var rest = (len - stated) / unset;
                                for (var j = i; j < last; j++)
                                    if (double.IsNaN(_columnWidths[j])) _columnWidths[j] = rest;
                                continue;
                            }
                        }

                        len /= Convert.ToSingle(colspan);

                        for (var j = i; j < i + colspan; j++)
                        {
                            _columnWidths[j] = double.IsNaN(_columnWidths[j]) ? len : Math.Max(_columnWidths[j], len);
                        }
                    }
                }
            }
            return availCellSpace;
        }

        /// <summary>
        /// CSS 2.1 <see href="https://www.w3.org/TR/CSS21/tables.html#fixed-table-layout">§17.5.2.1</see>'s
        /// <i>fixed</i> table layout algorithm - <see cref="CalculateColumnWidths"/>/
        /// <see cref="DetermineMissingColumnWidths"/>/<see cref="EnforceMaximumSize"/>/
        /// <see cref="EnforceMinimumSize"/>'s whole content-negotiating pipeline replaced by three
        /// content-independent steps. The defining property, and the reason none of those may run here,
        /// is the spec's own: "the user agent can begin to lay out the table once the entire first row
        /// has been received. Cells in subsequent rows do not affect column widths." Anything that
        /// consults a cell's own intrinsic content size - i.e. <see cref="GetColumnsMinMaxWidthByContent"/>
        /// and <see cref="GetColumnMinWidths"/>, and so every method built on them - contradicts that by
        /// construction, and is never called from here.
        /// </summary>
        /// <remarks>
        /// Only reached when <see cref="_isFixedLayout"/> is true, which already guarantees the table's
        /// own width is a specified (non-auto) length - <see cref="GetAvailableTableWidth"/> below is
        /// therefore never falling back to the containing block's own width the way it does for an
        /// auto-width table (a percentage width still resolves against the containing block, same as
        /// always, but that's an ordinary percentage resolution, not the auto-width fallback).
        /// </remarks>
        private void CalculateFixedColumnWidths()
        {
            _columnWidths = new double[_columnCount];
            for (var i = 0; i < _columnWidths.Length; i++)
                _columnWidths[i] = double.NaN;

            // CellSpaceFor converts a candidate border-box total (GetAvailableTableWidth's own box-sizing-
            // normalized basis - see its remarks) into the room left for columns, paying for spacing,
            // the table's own two borders, and its own two padding edges (zero under collapse) exactly
            // once, shared with every other caller instead of a second copy of the arithmetic.
            var availCellSpace = CellSpaceFor(GetAvailableTableWidth());

            // The table's own max-width is a cheap, declarative clamp on the space available to
            // divide - no cell is measured, so unlike EnforceMaximumSize's content-based
            // clipping/shrinking it's still valid under fixed layout. It clamps the *division basis*,
            // not a column width a <col>/first-row cell already stated (see step 3's "greater of" note).
            // Same "is max-width actually set" threshold EnforceMaximumSize uses against
            // GetMaxTableWidth's own 9999f "unset" sentinel (line ~2130) - a lower threshold here would
            // silently skip the clamp for any genuinely-specified max-width just below it.
            var maxTableWidth = GetMaxTableWidth();
            if (maxTableWidth < 90999)
                availCellSpace = Math.Min(availCellSpace, CellSpaceFor(maxTableWidth));

            // Which columns got their width from a percentage; the others that state one got a length.
            var isPercentColumn = new bool[_columnWidths.Length];

            // Step 1: "a column element with a value other than 'auto' for the 'width' property sets
            // the width for that column."
            for (var i = 0; i < _columnWidths.Length; i++)
                if (TryGetColumnElementWidth(i, availCellSpace, out var columnWidth, allowZero: true))
                {
                    _columnWidths[i] = columnWidth;
                    isPercentColumn[i] = CssValueParser.DependsOnPercentage(CellInlineSize(_columns[i]));
                }

            // Step 2: "otherwise, a cell in the first row with a value other than 'auto' for the
            // 'width' property determines the width for that column. If the cell spans more than one
            // column, the width is divided over the columns." _allRows is already header rows then
            // body rows then footer rows (AssignBoxKinds), so _allRows[0] is genuinely the table's
            // first rendered row - no other row is ever consulted here, unlike CalculateColumnWidths'
            // own (auto-only) cell-width scan above, which deliberately looks at every row. No entry in
            // _allRows[0].Boxes is ever a CssSpacingBox placeholder - InsertSpacingBoxesForSpan only
            // ever inserts one into a row strictly after the row that opens its span, and never into a
            // header row at all - so the ActualDisplay check alone is enough to skip non-cell boxes.
            if (_allRows.Count > 0)
            {
                foreach (var cell in _allRows[0].Boxes)
                {
                    if (cell.DerivedStyle.ActualDisplay != Keywords.TableCell) continue;

                    var cellInlineSize = CellInlineSize(cell);
                    if (!CssValueParser.IsValidLength(cellInlineSize)) continue;

                    var len = CssValueParser.ParseLength(cellInlineSize, availCellSpace, cell);
                    if (!(len >= 0)) continue; // a zero width is a stated width: the column is as wide as the cell's padding and border

                    var colspan = ColSpanOf(cell);
                    var col = GetCellRealColumnIndex(cell);
                    var isPercent = CssValueParser.DependsOnPercentage(cellInlineSize);

                    // A content-box cell's width is its content: the column is that plus the cell's own padding and border. A
                    // spanning percentage is only divided between its columns, without them.
                    if (!isPercent || colspan == 1) len += CellInlineSizeExcludes(cell);

                    // A spanning length covers the spacing between its columns too.
                    if (!isPercent)
                        for (var line = col + 1; line < col + colspan && line < _columnWidths.Length; line++)
                            len -= HorizontalSpacingAt(line);

                    var share = Math.Max(0, len) / colspan;

                    for (var j = col; j < col + colspan && j < _columnWidths.Length; j++)
                        if (double.IsNaN(_columnWidths[j])) // step 1 (<col>) wins outright
                        {
                            _columnWidths[j] = share;
                            isPercentColumn[j] = isPercent;
                        }
                }
            }

            // css-tables-3 §3.9.3.1: percentages that would overflow are resolved against what the lengths leave, keeping their
            // ratio, so the columns meet the table's width exactly. Lengths are never reduced: when they alone exceed the table,
            // it overflows (§17.5.2.1's "greater of" its own width and the column sum).
            double lengths = 0, percentages = 0;
            var unsetColumns = 0;
            for (var i = 0; i < _columnWidths.Length; i++)
            {
                if (double.IsNaN(_columnWidths[i])) { unsetColumns++; continue; }

                if (isPercentColumn[i]) percentages += _columnWidths[i];
                else lengths += _columnWidths[i];
            }

            if (percentages > 0 && lengths + percentages > availCellSpace)
            {
                var scale = Math.Max(0, availCellSpace - lengths) / percentages;
                for (var i = 0; i < _columnWidths.Length; i++)
                {
                    if (isPercentColumn[i]) _columnWidths[i] *= scale;
                }

                percentages *= scale;
            }

            // Step 3: "any remaining columns equally divide the remaining horizontal table space
            // (minus borders or cell spacing)." No content is measured, in this step or any other.
            var surplus = availCellSpace - lengths - percentages;

            if (unsetColumns > 0)
            {
                // Clamped at zero: a negative share would under-report the table's width and send later cells' positions backwards.
                var share = Math.Max(0, surplus) / unsetColumns;

                for (var i = 0; i < _columnWidths.Length; i++)
                    if (double.IsNaN(_columnWidths[i]))
                        _columnWidths[i] = share;
            }
            else if (surplus > 0)
            {
                // css-tables-3 §3.9.3.2: with no auto column, the extra width goes to the length columns in proportion to their
                // widths, and only when there are none to the percentage columns.
                var toLengths = lengths > 0;
                var basis = toLengths ? lengths : percentages;

                for (var i = 0; i < _columnWidths.Length; i++)
                    if (basis <= 0)
                        _columnWidths[i] += surplus / _columnWidths.Length; // every column is zero wide: share evenly
                    else if (isPercentColumn[i] != toLengths)
                        _columnWidths[i] += surplus * (_columnWidths[i] / basis);
            }
        }

        /// <summary>
        /// Grows every column in <see cref="_columnWidths"/> by a share of <paramref name="availCellSpace"/>
        /// minus <paramref name="occupiedSpace"/> proportional to its own current width - the "every
        /// column already has a width, but they don't fill the table" surplus-distribution rule of the auto
        /// algorithm (<see cref="DetermineMissingColumnWidths"/>; fixed layout has its own order, see
        /// <see cref="CalculateFixedColumnWidths"/>). Caller guarantees <paramref name="occupiedSpace"/>
        /// is positive (every column already has a real width to be proportional to).
        /// </summary>
        private void SpreadSurplusProportionally(double availCellSpace, double occupiedSpace)
        {
            var surplus = availCellSpace - occupiedSpace;
            for (var i = 0; i < _columnWidths!.Length; i++)
                _columnWidths[i] += surplus * (_columnWidths[i] / occupiedSpace);
        }

        /// <summary>
        /// The row-axis counterpart of <see cref="SpreadSurplusProportionally"/>: called once, by
        /// <see cref="PerformLayout"/>, right after this instance's own (natural, unfloored) pass has
        /// returned. Decides whether the table's own explicit CSS 2.1 §17.5.3 <c>height</c>/<c>min-height</c>
        /// exceeded what its rows naturally reached and, if so, computes each row's proportional share of
        /// the shortfall - mirroring the column-width formula exactly, so the two axes agree on what
        /// "distributed proportionally" means. Unlike column width, this cannot run before layout: a row's
        /// natural height is a genuine result of laying out real content, not something knowable ahead of
        /// time the way an auto column's intrinsic width is.
        /// </summary>
        /// <param name="floors">
        /// Populated with each placed row's target row-axis height (natural height plus its own share of
        /// the surplus) when this returns true - fed back into a redo pass via
        /// <see cref="CssBox.RowHeightRedistribution"/>, read by <see cref="RowHeightFloor"/>.
        /// </param>
        /// <returns>
        /// False (with <paramref name="floors"/> null) when the table has no explicit
        /// height/min-height (width/min-width, for a vertical table) or when its rows already meet or
        /// exceed it.
        /// </returns>
        private bool TryComputeRowHeightRedistribution(out IReadOnlyDictionary<CssBox, double>? floors)
        {
            floors = null;

            // height/width's initial value is "auto", but min-height/min-width's is the literal string
            // "0" (unlike height's "auto"), so IsValidLength alone is true for it on every table whether
            // or not an author ever wrote it - see RowHeightFloor's own remarks on the identical trap.
            // Excluded here purely to skip the GetBoxHeight/GetBoxWidth call on the overwhelmingly common
            // table with no explicit size at all; unlike a row, a table safely went through
            // PerformLayoutPrologue, so calling either resolver on _tableBox itself would still resolve
            // correctly either way - the surplus check below is the real gate.
            var sizeProperty = _isVertical ? _tableBox.Width : _tableBox.Height;
            var minSizeProperty = _isVertical ? _tableBox.MinWidth : _tableBox.MinHeight;
            var hasExplicitSize = CssValueParser.IsValidLength(sizeProperty);
            var hasExplicitMinSize = minSizeProperty != "0" && CssValueParser.IsValidLength(minSizeProperty);
            if (!hasExplicitSize && !hasExplicitMinSize) return false;

            // The same number ApplyHeight's own generic epilogue call would already assign to
            // _tableBox.ActualBottom/ActualRight for a non-shrinking table box - see its own remarks on
            // the "maximum of specified and content" carve-out this mirrors, applied here one layer
            // earlier so the extra size actually reaches row/cell/border geometry instead of only this
            // bookkeeping field.
            var resolvedSize =
                (_isVertical ? CssLayoutEngine.GetBoxWidth(_tableBox) : CssLayoutEngine.GetBoxHeight(_tableBox))
                ?? 0;

            double surplus;

            if (_tableBox.NaturalRowAxisExtentCarry is { } carry)
            {
                // This is the final pass of a table whose own row loop needed to continue into one or
                // more separate, later top-level passes (see PerformLayout's own remarks) - comparing
                // resolvedSize against this pass's own _naturalGridFarEdge alone (the ordinary branch
                // below) would silently count every page-boundary gap crossed along the way as if it
                // were more row content, since a continuation's own cursor starts at the resumed page's
                // content top, not at wherever the earlier pass's rows actually ended. Comparing against
                // the pure row-axis CONTENT length banked by every earlier pass plus this pass's own -
                // with the table's own trailing row-axis border AND the single trailing row-axis gap
                // added back exactly once, by whichever pass turns out to be the final one - avoids that.
                // See ThisPassNaturalRowAxisContentLength's own remarks for why no leading-border/caption/
                // spacing term needs adding back here: the chain's own first pass already folds that
                // leading offset into its own contribution.
                var trailingRowAxisGap = VerticalSpacingAt(_grid?.RowCount ?? 0);
                var totalNaturalContentLength =
                    carry + ThisPassNaturalRowAxisContentLength() + TableRowAxisBorderEnd + trailingRowAxisGap;
                surplus = resolvedSize - totalNaturalContentLength;
            }
            else
            {
                var rowAxisStart = _isVertical ? _tableBox.Location.X : _tableBox.Location.Y;
                var desiredFarEdge = rowAxisStart + resolvedSize;
                surplus = desiredFarEdge - _naturalGridFarEdge;
            }

            // Also covers the ordinary case of a min-size smaller than content, and a plain size this
            // pass's own content already exceeded - nothing to redistribute either way.
            if (surplus <= 0) return false;

            // A table with no tbody rows at all (css-tables' own section-no-tbody-*-distribution tests)
            // has nowhere in _bodyRows to put the surplus - but CSS 2.1 §17.5.3's "the height of a table
            // is the maximum of its own specified height and the sum of its row heights" draws no
            // distinction between a body row and a header/footer one, so the surplus belongs to whichever
            // rows the table actually has. _headerBox/_footerBox's own rows are never added to
            // _bodyRows (AssignBoxKinds keeps them in their own group boxes instead), so they need their
            // own list here, built the same way the header/footer measurement pass above builds one.
            var targetRows = _bodyRows.Count > 0 ? _bodyRows : GetHeaderAndFooterRows();
            if (targetRows.Count == 0) return false;

            var naturalHeights = new double[targetRows.Count];
            var totalNatural = 0d;

            for (var i = 0; i < targetRows.Count; i++)
            {
                var row = targetRows[i];
                naturalHeights[i] = Math.Max(0, _isVertical
                    ? row.ActualRight - row.Location.X
                    : row.ActualBottom - row.Location.Y);
                totalNatural += naturalHeights[i];
            }

            var computed = new Dictionary<CssBox, double>(targetRows.Count);

            // css-tables-3 "distribute extra height to the rows": a row holding a percentage-height
            // cell is served its share of the table's height first, capped so the other rows keep their
            // content height; only what is left is spread over the remaining (auto) rows.
            if (!_isVertical && TryDistributeToPercentageRows(targetRows, naturalHeights, resolvedSize, surplus, computed))
            {
                floors = computed;
                return true;
            }

            if (totalNatural > 0)
            {
                for (var i = 0; i < targetRows.Count; i++)
                {
                    computed[targetRows[i]] = naturalHeights[i] + surplus * (naturalHeights[i] / totalNatural);
                }
            }
            else
            {
                // Every row measured zero-height (e.g. every cell empty) - nothing to be proportional to,
                // so split the surplus evenly instead, mirroring DetermineMissingColumnWidths' own
                // equal-share fallback for the analogous all-columns-unset case.
                var share = surplus / targetRows.Count;
                foreach (var row in targetRows)
                {
                    computed[row] = share;
                }
            }

            floors = computed;
            return true;
        }

        /// <summary>
        /// Serves the rows whose cells state a percentage <c>height</c> their share of
        /// <paramref name="tableSize"/> before the surplus is spread over the other rows. Each such row
        /// takes the largest percentage among its single-row cells, capped so the rows after it keep their
        /// natural height (and never below its own). Returns false when no row states a percentage, leaving
        /// the proportional spread to the caller.
        /// </summary>
        private bool TryDistributeToPercentageRows(
            List<CssBox> rows, double[] naturalHeights, double tableSize, double surplus,
            Dictionary<CssBox, double> computed)
        {
            var wanted = new double[rows.Count];
            var anyPercentage = false;

            for (var i = 0; i < rows.Count; i++)
            {
                wanted[i] = double.NaN;
                foreach (var cell in rows[i].Boxes)
                {
                    if (!cell.IsTableCell || cell is CssSpacingBox || GetRowSpan(cell) > 1) continue;
                    if (!CssValueParser.IsValidLength(cell.Height) || !CssValueParser.DependsOnPercentage(cell.Height)) continue;

                    var target = CssValueParser.ParseLength(cell.Height, tableSize, cell);
                    wanted[i] = double.IsNaN(wanted[i]) ? target : Math.Max(wanted[i], target);
                    anyPercentage = true;
                }
            }

            if (!anyPercentage) return false;

            var totalNatural = naturalHeights.Sum();
            var budget = totalNatural + surplus;
            var assigned = new double[rows.Count];
            var remainingNatural = totalNatural;
            var used = 0d;

            for (var i = 0; i < rows.Count; i++)
            {
                if (double.IsNaN(wanted[i])) continue;

                remainingNatural -= naturalHeights[i];
                var cap = budget - used - remainingNatural;
                assigned[i] = Math.Max(naturalHeights[i], Math.Min(wanted[i], cap));
                used += assigned[i];
            }

            // What the percentage rows did not take, shared by the auto rows in proportion to their
            // natural height (evenly when all are empty), or by the percentage rows when there are none.
            var autoRows = Enumerable.Range(0, rows.Count).Where(i => double.IsNaN(wanted[i])).ToList();
            var autoNatural = autoRows.Sum(i => naturalHeights[i]);
            var leftover = budget - used - autoNatural;

            if (autoRows.Count > 0)
            {
                foreach (var i in autoRows)
                {
                    var share = autoNatural > 0 ? naturalHeights[i] / autoNatural : 1d / autoRows.Count;
                    assigned[i] = naturalHeights[i] + Math.Max(0, leftover) * share;
                }
            }
            else if (leftover > 0 && used > 0)
            {
                for (var i = 0; i < rows.Count; i++)
                    assigned[i] += leftover * (assigned[i] / used);
            }

            for (var i = 0; i < rows.Count; i++) computed[rows[i]] = assigned[i];
            return true;
        }

        /// <summary>
        /// Every real (non-collapsed) row of <see cref="_headerBox"/> followed by every one of
        /// <see cref="_footerBox"/>, for <see cref="TryComputeRowHeightRedistribution"/>'s own
        /// no-tbody fallback - the same row filter the header/footer measurement pass in
        /// <see cref="LayoutBodyRows"/> applies, kept separate from it since that pass also lays the
        /// rows out and this one only needs to name them.
        /// </summary>
        private List<CssBox> GetHeaderAndFooterRows()
        {
            var rows = new List<CssBox>();
            if (_headerBox is not null)
            {
                rows.AddRange(_headerBox.Boxes.Where(
                    r => r.DerivedStyle.ActualDisplay == Keywords.TableRow && !IsRowCollapsed(r)));
            }
            if (_footerBox is not null)
            {
                rows.AddRange(_footerBox.Boxes.Where(
                    r => r.DerivedStyle.ActualDisplay == Keywords.TableRow && !IsRowCollapsed(r)));
            }
            return rows;
        }

        /// <summary>
        /// This pass's own contribution to the table's row-axis extent, as a pure row-axis CONTENT
        /// length - deliberately excluding two things <see cref="_naturalGridFarEdge"/> always bakes in
        /// per pass, regardless of whether this pass turns out to be the table's true last one (so every
        /// caller accumulating multiple passes' worth of this value must add both back exactly once
        /// itself, not once per pass): the table's own trailing row-axis border, and the single trailing
        /// row-axis gap <c>LayoutBodyRows</c>' Step 7 adds via <c>VerticalSpacingAt(_grid.RowCount)</c> -
        /// which, for a non-collapsed table, is simply the flat <c>border-spacing</c> value regardless of
        /// how many rows this particular pass actually placed. Also excludes the page-boundary gap before
        /// this pass's own first row (which is not content at all - see <see cref="_rowAxisPassStart"/>'s
        /// own remarks).
        /// </summary>
        /// <remarks>
        /// The subtracted "start" differs by whether this pass is the chain's own first
        /// (<c>!_continuesAPreviousPass</c>) or a later continuation of it. The chain's first pass is the
        /// only one that ever lays out a leading row-axis border, a top caption, or the border-spacing
        /// before the first row - <see cref="_rowAxisPassStart"/> (<c>startY</c> there) already includes
        /// all of that, so subtracting the table's own true row-axis-start coordinate instead (not
        /// <c>_rowAxisPassStart</c>) folds that whole leading offset INTO this pass's own contribution,
        /// exactly matching what the ordinary single-pass formula below implicitly counts as content. A
        /// later continuation's own pass never repeats any of that (no caption, no leading border, no
        /// leading spacing - it resumes mid-grid), so its own <c>_rowAxisPassStart</c> (a resumed
        /// fragmentainer's content top) is exactly its own content's start with nothing to fold in.
        /// Getting this wrong (subtracting <c>_rowAxisPassStart</c> unconditionally, including on the
        /// chain's first pass) systematically over-counts the surplus by the table's own leading
        /// border/caption/spacing whenever a genuinely continued table also has a top caption or
        /// non-default <c>border-spacing</c> - caught in post-change review, not by a test, since neither
        /// fixture this PR added declares either.
        /// </remarks>
        private double ThisPassNaturalRowAxisContentLength()
        {
            var passOwnRowAxisStart = _continuesAPreviousPass
                ? _rowAxisPassStart
                : (_isVertical ? _tableBox.Location.X : _tableBox.Location.Y);
            var trailingRowAxisGap = VerticalSpacingAt(_grid?.RowCount ?? 0);

            return _naturalGridFarEdge - TableRowAxisBorderEnd - trailingRowAxisGap - passOwnRowAxisStart;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="availCellSpace"></param>
        private void DetermineMissingColumnWidths(double availCellSpace)
        {
            double occupiedSpace = 0f;

            if (_widthSpecified) //If a width was specified,
            {
                //Assign NaNs equally with space left after gathering not-NaNs
                var numOfNans = 0;

                //Calculate number of NaNs and occupied space
                foreach (var colWidth in _columnWidths!)
                {
                    if (double.IsNaN(colWidth))
                        numOfNans++;
                    else
                        occupiedSpace += colWidth;
                }
                var orgNumOfNans = numOfNans;

                double[]? orgColWidths = null;
                if (numOfNans < _columnWidths.Length)
                {
                    orgColWidths = new double[_columnWidths.Length];
                    for (var i = 0; i < _columnWidths.Length; i++)
                        orgColWidths[i] = _columnWidths[i];
                }

                if (numOfNans > 0)
                {
                    // Determine the min and max content width for each still-auto (NaN) column.
                    GetColumnsMinMaxWidthByContent(true, out var minFullWidths, out var maxFullWidths);

                    // Issue #1157: the previous algorithm here was a left-to-right greedy pass that
                    // recomputed a running average (availCellSpace - occupiedSpace) / numOfNans on
                    // every column and granted a column its FULL max-content (unwrapped) width the
                    // moment that average happened to exceed it - removing it from the averaging pool
                    // and raising the average for whatever column was processed next. It never checked
                    // the grant against a global budget, so on a wide multi-column header row it could
                    // hand some columns their entire un-wrapped width while squeezing others down near
                    // their bare minimum, with the columns' sum exceeding availCellSpace outright - the
                    // table overflowed even though every column, wrapped, would have fit (matching
                    // Chrome). CSS 2.1 §17.5.2.2 requires each auto column's used width to land between
                    // its own min-content and max-content width; this resolves every NaN column against
                    // the total budget actually available for them, in one order-independent pass.
                    var remaining = availCellSpace - occupiedSpace;

                    double minSum = 0, maxSum = 0;
                    for (var i = 0; i < _columnWidths.Length; i++)
                    {
                        if (!double.IsNaN(_columnWidths[i])) continue;
                        minSum += minFullWidths[i];
                        maxSum += maxFullWidths[i];
                    }

                    if (double.IsPositiveInfinity(maxSum))
                    {
                        // A vertical table reports every column's max-content width as +Infinity here
                        // (GetColumnsMinMaxWidthByContent has no writing-mode-aware content measurement
                        // for a vertical cell's own inline-axis extent, so it skips straight to "no known
                        // upper bound" for every column - see its own remarks). There is no meaningful
                        // min/max interpolation against an infinite bound (it would divide-and-multiply
                        // through Infinity into NaN), so split the available space evenly across the
                        // auto columns instead - the same equal share this method used unconditionally
                        // before this issue's fix, which a vertical table still relies on.
                        var share = remaining / numOfNans;
                        for (var i = 0; i < _columnWidths.Length; i++)
                        {
                            if (!double.IsNaN(_columnWidths[i])) continue;
                            _columnWidths[i] = share;
                            occupiedSpace += share;
                        }
                    }
                    else if (maxSum <= minSum || remaining <= minSum)
                    {
                        // No room to spare beyond content minimums (or every column's own min already
                        // equals its max, so there is nothing to distribute). Give each column its own
                        // minimum - the table may still end up wider than availCellSpace when
                        // remaining < minSum, since CSS 2.1 never shrinks a column below its content
                        // minimum; this mirrors the !_widthSpecified branch below, which does the same
                        // thing for every auto column when there is no specified width to negotiate
                        // against at all.
                        for (var i = 0; i < _columnWidths.Length; i++)
                        {
                            if (!double.IsNaN(_columnWidths[i])) continue;
                            _columnWidths[i] = minFullWidths[i];
                            occupiedSpace += minFullWidths[i];
                        }
                    }
                    else if (remaining >= maxSum)
                    {
                        // A genuine surplus - every column can have its full max-content (unwrapped)
                        // width and they still all fit. Any leftover is handled by the existing
                        // proportional surplus spread a few lines below (occupiedSpace < availCellSpace),
                        // so it is not duplicated here.
                        for (var i = 0; i < _columnWidths.Length; i++)
                        {
                            if (!double.IsNaN(_columnWidths[i])) continue;
                            _columnWidths[i] = maxFullWidths[i];
                            occupiedSpace += maxFullWidths[i];
                        }
                    }
                    else
                    {
                        // The case this issue is actually about: more than every column's combined
                        // minimum, but less than every column's combined max-content width. Interpolate
                        // each column linearly between its own min and max using a single global scale
                        // factor, so every column lands strictly within its own [min, max] content
                        // bounds (as §17.5.2.2 requires) and the columns sum exactly to `remaining` -
                        // no column is singled out to keep its full unwrapped width while its siblings
                        // wrap down to bare minimum, which is the actual symptom reported in #1157.
                        var t = (remaining - minSum) / (maxSum - minSum);
                        for (var i = 0; i < _columnWidths.Length; i++)
                        {
                            if (!double.IsNaN(_columnWidths[i])) continue;
                            var width = minFullWidths[i] + t * (maxFullWidths[i] - minFullWidths[i]);
                            _columnWidths[i] = width;
                            occupiedSpace += width;
                        }
                    }

                    numOfNans = 0;
                }

                if (numOfNans != 0 || !(occupiedSpace < availCellSpace)) return;
                {
                    if (orgNumOfNans > 0)
                    {
                        // Spread extra width between all non width specified columns IN PROPORTION
                        // to what each already measures, never past a column's own explicit CSS
                        // max-width (unset columns are uncapped, matching the normal "auto columns
                        // fill remaining space" behavior).
                        //
                        // An equal absolute share hands the same number of points to a 250pt
                        // description column and a 30pt quantity column, which does not keep a table
                        // widened to its own declared width looking like the same table. CSS 2.1
                        // §17.5.2.2 only says "the extra width should be distributed over the
                        // columns"; browsers scale them. The all-columns-specified clause below
                        // already spreads proportionally via SpreadSurplusProportionally, so this is
                        // also the two clauses agreeing on what "distributed" means.
                        //
                        // Columns that measure nothing at all share equally, there being no
                        // proportion to go on.
                        var explicitMaxWidths = GetColumnExplicitMaxWidths();
                        var surplus = availCellSpace - occupiedSpace;

                        var autoTotal = 0d;
                        for (var i = 0; i < _columnWidths.Length; i++)
                            if (orgColWidths == null || double.IsNaN(orgColWidths[i]))
                                autoTotal += _columnWidths[i];

                        for (var i = 0; i < _columnWidths.Length; i++)
                            if (orgColWidths == null || double.IsNaN(orgColWidths[i]))
                            {
                                var share = autoTotal > 0
                                    ? surplus * (_columnWidths[i] / autoTotal)
                                    : surplus / orgNumOfNans;
                                _columnWidths[i] = Math.Min(_columnWidths[i] + share, explicitMaxWidths[i]);
                            }
                    }
                    else
                    {
                        // spread extra width between all columns with respect to relative sizes
                        SpreadSurplusProportionally(availCellSpace, occupiedSpace);
                    }
                }
            }
            else
            {
                //Get the minimum and maximum full length of NaN boxes
                GetColumnsMinMaxWidthByContent(true, out var minFullWidths, out var maxFullWidths);

                for (var i = 0; i < _columnWidths!.Length; i++)
                {
                    if (double.IsNaN(_columnWidths[i]))
                        _columnWidths[i] = minFullWidths[i];
                    occupiedSpace += _columnWidths[i];
                }

                // spread extra width between all columns - only when there is a genuine surplus
                // (availCellSpace > occupiedSpace) to distribute. Without this guard, an indefinite/zero
                // availCellSpace - most commonly a vertical table with no definite height anywhere up its
                // containing-block chain, since availCellSpace maps to the column axis's available space
                // there (GetAvailableCellWidth) - made (availCellSpace - occupiedSpace) negative, and the
                // loop below silently SHRANK a column already sized to its own content's explicit width
                // toward zero. This loop's only job is to grow a column toward maxFullWidths when there is
                // real spare room; it must never shrink one below the content-based width already computed
                // above it.
                //
                // The surplus is shared equally among the columns that can still grow and what one of them cannot take (it reached its maximum) is shared
                // again among the rest, until it is used or none can grow: a single pass gave each column a share of what was left and never offered
                // what a capped column left behind to the others, so a table with room for every column's maximum came out narrower than its content
                // (a column of 67.5pt beside a 6.7pt one laid out at 45pt in 74pt of room).
                for (var pass = 0; pass < _columnWidths.Length && availCellSpace - occupiedSpace > 0.001; pass++)
                {
                    var growable = 0;
                    for (var i = 0; i < _columnWidths.Length; i++)
                        if (maxFullWidths[i] > _columnWidths[i]) growable++;
                    if (growable == 0) break;

                    var share = (availCellSpace - occupiedSpace) / growable;
                    for (var i = 0; i < _columnWidths.Length; i++)
                    {
                        if (!(maxFullWidths[i] > _columnWidths[i])) continue;

                        var temp = _columnWidths[i];
                        _columnWidths[i] = Math.Min(_columnWidths[i] + share, maxFullWidths[i]);
                        occupiedSpace += _columnWidths[i] - temp;
                    }
                }
            }
        }

        /// <summary>
        /// CSS 2.1 section 17.4: the table wrapper box is as wide as its widest caption, so a caption that declares a width wider than the row grid widens the
        /// table. The widest declared caption width, as a border-box total; 0 when no caption declares one.
        /// </summary>
        private double DeclaredCaptionWidth()
        {
            var widest = 0.0;
            foreach (var caption in _captionBoxes)
            {
                if (CssValueParser.IsValidLength(caption.Width) && !CssValueParser.DependsOnPercentage(caption.Width))
                    widest = Math.Max(widest, CssValueParser.ParseLength(caption.Width, 0, caption) + caption.ActualBoxSizeIncludedWidth + TableInlineBoxSizeIncluded);
            }

            return widest;
        }

        /// <summary>
        /// Grows the columns until the table is as wide as its <c>min-width</c> (CSS 2.1 §10.4: the minimum wins over the maximum), the extra
        /// shared in proportion to the widths the columns already have. A vertical table's minimum is its height, which another step settles.
        /// </summary>
        private void EnforceMinimumTableWidth()
        {
            if (_isVertical) return;

            // Box-sizing-normalized to the same border-box-total basis GetWidthSum (widthSum below)
            // returns - see GetAvailableTableWidth's own remarks.
            var minWidth = _tableBox.MinWidth == "0" || !CssValueParser.IsValidLength(_tableBox.MinWidth)
                ? 0
                : CssValueParser.ParseLength(_tableBox.MinWidth, _tableBox.ParentBox!.AvailableWidth, _tableBox) + TableInlineBoxSizeIncluded;

            minWidth = Math.Max(minWidth, DeclaredCaptionWidth());

            if (minWidth <= 0) return;
            var widthSum = GetWidthSum();
            if (!(minWidth > widthSum + 0.1) || _columnWidths!.Length == 0) return;

            var extra = minWidth - widthSum;
            var columnSum = 0.0;
            foreach (var width in _columnWidths) columnSum += width;

            for (var i = 0; i < _columnWidths.Length; i++)
                _columnWidths[i] += columnSum > 0 ? extra * _columnWidths[i] / columnSum : extra / _columnWidths.Length;
        }

        /// <summary>
        /// While table width is larger than it should, and width is reducible.<br/>
        /// If table max width is limited by we need to lower the columns width even if it will result in clipping<br/>
        /// </summary>
        private void EnforceMaximumSize()
        {
            ShrinkColumnsToFitAvailableWidth();

            // if table max width is limited by we need to lower the columns width even if it will result in clipping
            var maxWidth = GetMaxTableWidth();
            if (!(maxWidth < 90999)) return;

            var widthSum = GetWidthSum();
            if (!(maxWidth < widthSum)) return;

            //Get the minimum and maximum full length of NaN boxes
            GetColumnsMinMaxWidthByContent(false, out var minFullWidths, out var maxFullWidths);

            // lower all the columns to the minimum
            for (var i = 0; i < _columnWidths!.Length; i++)
                _columnWidths[i] = minFullWidths[i];

            // either min for all column is not enought and we need to lower it more resulting in clipping
            // or we now have extra space so we can give it to columns than need it
            widthSum = GetWidthSum();
            if (maxWidth < widthSum)
                ClipColumnsToMaxWidth(maxWidth);
            else
                SpreadExtraWidthToColumns(maxWidth, maxFullWidths);
        }

        /// <summary>
        /// While table width is larger than it should, and width is reducible.
        /// </summary>
        /// <remarks>
        /// The inner search wraps <c>curCol</c> back to 0 instead of walking straight past the end of
        /// <see cref="_columnWidths"/> - the outer condition already guarantees some column is reducible
        /// (<see cref="CanReduceWidth()"/>) before each entry, so wrapping is guaranteed to find it within
        /// one full pass. <c>widthSum</c> is recomputed after every single-point reduction (matching
        /// <see cref="ClipColumnsToMaxWidth"/>'s own pattern), so the loop stops as soon as the table
        /// actually fits rather than shrinking every column down to its minimum regardless of how much
        /// reduction was actually needed. It compares against
        /// <see cref="GetWidthSumExcludingCollapsedColumnWidths"/>, not the raw <see cref="GetWidthSum"/>,
        /// because <see cref="CollapseColumnWidths"/> runs after this (see its own remarks) - a collapsed
        /// column's current width is still whatever content/explicit sizing left it at, not the zero it
        /// is about to become, and letting that phantom width count toward the deficit would shrink
        /// *visible* columns to compensate for width collapse alone is already about to remove in full.
        /// </remarks>
        private void ShrinkColumnsToFitAvailableWidth()
        {
            // A vertical table's column axis is physical Y (height) - see GetAvailableTableWidth's own
            // remarks. CssLayoutEngine.IsHeightDefinite answers whether the containing block's height is
            // definite by declaration alone (recursive, order-independent) - matching
            // GetAvailableTableWidth's own vertical branch, which now resolves that same containing
            // block's height via CssLayoutEngine.ResolveDefiniteHeightValue rather than only its live
            // Size.Height, so the two agree on when a real (not placeholder) constraint is available. When
            // the table itself has no explicit height (GetAvailableTableWidth never set _widthSpecified)
            // and nothing up the containing-block chain is height-definite, there is nothing to shrink
            // toward.
            if (HasNoDefiniteExtentToShrinkToward)
                return;

            var curCol = 0;
            var widthSum = GetWidthSumExcludingCollapsedColumnWidths();
            while (widthSum > GetAvailableTableWidth() && CanReduceWidth())
            {
                while (!CanReduceWidth(curCol))
                {
                    curCol++;
                    if (curCol >= _columnWidths!.Length)
                        curCol = 0;
                }

                _columnWidths![curCol] -= 1f;

                curCol++;
                if (curCol >= _columnWidths.Length)
                    curCol = 0;

                widthSum = GetWidthSumExcludingCollapsedColumnWidths();
            }
        }

        /// <summary>
        /// <see cref="GetWidthSum"/>'s own total, but also excluding every collapsed column's current
        /// (not yet zeroed) width - see <see cref="ShrinkColumnsToFitAvailableWidth"/>'s own remarks.
        /// </summary>
        private double GetWidthSumExcludingCollapsedColumnWidths()
        {
            var sum = GetWidthSum();
            for (var i = 0; i < _columnWidths!.Length; i++)
                if (IsColumnCollapsed(i)) sum -= _columnWidths[i];
            return sum;
        }

        /// <summary>
        /// Lowers the width of columns, starting from the largest one, until the max width is satisfied.
        /// Columns are already at their content minimum, so this results in clipping.
        /// </summary>
        private void ClipColumnsToMaxWidth(double maxWidth)
        {
            var widthSum = GetWidthSum();
            for (var a = 0; a < 15 && maxWidth < widthSum - 0.1; a++) // limit iteration so bug won't create infinite loop
            {
                var nonMaxedColumns = 0;
                double largeWidth = 0f, secLargeWidth = 0f;
                foreach (var columnWidth in _columnWidths!)
                {
                    if (columnWidth > largeWidth + 0.1)
                    {
                        secLargeWidth = largeWidth;
                        largeWidth = columnWidth;
                        nonMaxedColumns = 1;
                    }
                    else if (columnWidth > largeWidth - 0.1)
                    {
                        nonMaxedColumns++;
                    }
                }

                var decrease = secLargeWidth > 0 ? largeWidth - secLargeWidth : (widthSum - maxWidth) / _columnWidths.Length;
                if (decrease * nonMaxedColumns > widthSum - maxWidth)
                    decrease = (widthSum - maxWidth) / nonMaxedColumns;
                for (var i = 0; i < _columnWidths.Length; i++)
                    if (_columnWidths[i] > largeWidth - 0.1)
                        _columnWidths[i] -= decrease;

                widthSum = GetWidthSum();
            }
        }

        /// <summary>
        /// Spreads extra width to columns that haven't reached their content maximum yet, trying to
        /// spread it between all columns.
        /// </summary>
        private void SpreadExtraWidthToColumns(double maxWidth, double[] maxFullWidths)
        {
            var widthSum = GetWidthSum();
            for (var a = 0; a < 15 && maxWidth > widthSum + 0.1; a++) // limit iteration so bug won't create infinite loop
            {
                var nonMaxedColumns = 0;
                for (var i = 0; i < _columnWidths!.Length; i++)
                    if (_columnWidths[i] + 1 < maxFullWidths[i])
                        nonMaxedColumns++;
                if (nonMaxedColumns == 0)
                    nonMaxedColumns = _columnWidths.Length;

                var hit = false;
                var minIncrement = (maxWidth - widthSum) / nonMaxedColumns;
                for (var i = 0; i < _columnWidths.Length; i++)
                {
                    if (!(_columnWidths[i] + 0.1 < maxFullWidths[i])) continue;

                    minIncrement = Math.Min(minIncrement, maxFullWidths[i] - _columnWidths[i]);
                    hit = true;
                }

                for (var i = 0; i < _columnWidths.Length; i++)
                    if (!hit || _columnWidths[i] + 1 < maxFullWidths[i])
                        _columnWidths[i] += minIncrement;

                widthSum = GetWidthSum();
            }
        }

        /// <summary>
        /// Check for minimum sizes (increment widths if necessary)
        /// </summary>
        private void EnforceMinimumSize()
        {
            //Get the minimum length
            GetColumnsMinMaxWidthByContent(false, out var minFullWidths, out _);

            var raised = false;
            for (var i = 0; i < _columnWidths!.Length; i++)
            {
                if (_columnWidths[i] < minFullWidths[i]) raised = true;
                _columnWidths[i] = Math.Max(_columnWidths[i], minFullWidths[i]);
            }

            // A column raised to its minimum took that width from nowhere: the table was already sized to fit without it (a percentage column
            // narrower than its content, say), so the unsized columns give it back, down to the width their own content cannot shrink below,
            // as they would have had the column started at its minimum.
            if (raised)
                TakeExcessFromUndeclaredColumns(minFullWidths);

            foreach (var row in _allRows)
            {
                foreach (var cell in row.Boxes)
                {
                    var colspan = ColSpanOf(cell);
                    var col = GetCellRealColumnIndex(cell);
                    var affectColumn = col + colspan - 1;

                    if (_columnWidths!.Length <= col || !(_columnWidths[col] < GetColumnMinWidths()[col])) continue;
                    var diff = GetColumnMinWidths()[col] - _columnWidths[col];
                    _columnWidths[affectColumn] = GetColumnMinWidths()[affectColumn];

                    if (col < _columnWidths.Length - 1)
                    {
                        _columnWidths[col + 1] -= diff;
                    }

                }
            }
        }

        /// <summary>
        /// Whether a vertical table has no definite height to fit its columns to (see <see cref="ShrinkColumnsToFitAvailableWidth"/>'s remarks), in which
        /// case <see cref="GetAvailableTableWidth"/> is only a placeholder and nothing may be squeezed toward it.
        /// </summary>
        private bool HasNoDefiniteExtentToShrinkToward =>
            _isVertical && !_widthSpecified && !CssLayoutEngine.IsHeightDefinite(_tableBox.ContainingBlock);

        /// <summary>Whether <paramref name="available"/> is the table's own maximum content width, to within two pixels (see <see cref="TakeExcessFromUndeclaredColumns"/>).</summary>
        /// <remarks>
        /// The tolerance is the table's own border+padding along the column axis, unconditionally -
        /// NOT <see cref="CssBox.ActualBoxSizeIncludedWidth"/> (box-sizing-dependent, zero under
        /// <c>border-box</c>). This slack exists to absorb a collapsed border's own half-width that
        /// the widest row doesn't carry (see the caller's remarks), which is real column-axis space
        /// regardless of which box model the table's own <c>width</c> is interpreted against - a
        /// border-box table (the HTML Standard's default for a real &lt;table&gt;) still has exactly
        /// the same collapsed-border slack a content-box one does.
        /// </remarks>
        private bool IsSizedToThisTablesMaximum(double available)
        {
            _tableBox.GetMinMaxWidth(_graphics, out _, out var tableMaximum);
            var tolerance = TableInlineBorderStart + TableInlineBorderEnd + TableInlinePaddingStart + TableInlinePaddingEnd;
            return Math.Abs(available - tableMaximum) <= tolerance + 2 * Length.PointsPerPx;
        }

        /// <summary>
        /// Takes what the table is wider than it may be from the columns no cell or <c>&lt;col&gt;</c> gave a width, in proportion to how much each has
        /// above its own minimum, so a column that asked for a share (<c>width: 20%</c>) keeps it while the unsized ones absorb the squeeze.
        /// </summary>
        /// <param name="minimums">The width each column's content cannot shrink below (<see cref="GetColumnsMinMaxWidthByContent"/>'s minimums); no column is taken below it.</param>
        private void TakeExcessFromUndeclaredColumns(double[] minimums)
        {
            if (_columnWidthDeclared is not { } declared || declared.Length != _columnWidths!.Length || HasNoDefiniteExtentToShrinkToward) return;

            var available = GetAvailableTableWidth();
            var excess = GetWidthSumExcludingCollapsedColumnWidths() - available;
            if (!(excess > 0)) return;

            // An auto-width table whose container was itself sized to this table's maximum width (a float, an inline-block, an absolutely
            // positioned box, a `flex: none` item) was not given a width to squeeze into: what it is "over" is only the difference between the
            // intrinsic measure and the columns' own, a pixel or so (the half of a collapsed border the widest row does not carry). A browser
            // lays such a table out at its content width, so squeezing the columns here wrapped the last word of a row that fits.
            if (!_widthSpecified && IsSizedToThisTablesMaximum(available)) return;

            var spare = new double[_columnWidths.Length];
            var spareTotal = 0d;
            for (var i = 0; i < spare.Length; i++)
            {
                if (declared[i] || i >= minimums.Length || IsColumnCollapsed(i)) continue;
                spare[i] = Math.Max(0, _columnWidths[i] - minimums[i]);
                spareTotal += spare[i];
            }

            if (!(spareTotal > 0)) return;

            var take = Math.Min(excess, spareTotal);
            for (var i = 0; i < spare.Length; i++)
                _columnWidths[i] -= take * (spare[i] / spareTotal);
        }

        /// <summary>
        /// Zeroes the width of every column whose originating <c>&lt;col&gt;</c>/<c>&lt;colgroup&gt;</c>
        /// is <c>visibility: collapse</c> (CSS 2.1 <see href="https://www.w3.org/TR/CSS21/tables.html#dynamic-effects">§17.6.1</see>),
        /// so it takes no width and the table shrinks by that column rather than reserving space for
        /// it. Only a column with an explicit <c>&lt;col&gt;</c>/<c>&lt;colgroup&gt;</c> can be
        /// collapsed this way - a table with no column elements has no box to read the value from,
        /// so <see cref="_columns"/> is empty and this is a no-op.
        /// </summary>
        /// <remarks>
        /// Deliberately last in the width-determination pipeline: every earlier step
        /// (<see cref="DetermineMissingColumnWidths"/>, <see cref="EnforceMaximumSize"/>,
        /// <see cref="EnforceMinimumSize"/>) can size a column up from its own content or spread
        /// spare width into it, and none of them know about collapse - so the only way to guarantee
        /// a collapsed column stays at zero is to zero it after all of them have run. A cell that
        /// spans out of a collapsed column into visible ones still gets the visible columns' full
        /// width via <see cref="GetCellWidth"/>, which simply sums <see cref="_columnWidths"/> across
        /// the span - the collapsed entry contributes zero automatically, with no separate case
        /// needed for the cell itself.
        /// </remarks>
        private void CollapseColumnWidths()
        {
            if (_columnWidths is null) return;

            for (var i = 0; i < _columnWidths.Length; i++)
            {
                if (IsColumnCollapsed(i))
                    _columnWidths[i] = 0;
            }
        }

        /// <summary>
        /// Whether column <paramref name="columnIndex"/>'s originating <c>&lt;col&gt;</c>/
        /// <c>&lt;colgroup&gt;</c> is <c>visibility: collapse</c>. False for an index past
        /// <see cref="_columns"/> - a table with no column elements (the common case) has no box to
        /// read the value from, so no column of it can ever be collapsed this way.
        /// </summary>
        private bool IsColumnCollapsed(int columnIndex) =>
            columnIndex < _columns.Count && _columns[columnIndex].Visibility.Value == Visibility.Collapse;

        /// <summary>
        /// How many columns <see cref="IsColumnCollapsed"/> answers true for, cached because
        /// <see cref="GetWidthSum"/> - which needs this count to leave out the collapsed columns'
        /// own border-spacing slot - runs many times over a single layout (every iteration of
        /// <see cref="ShrinkColumnsToFitAvailableWidth"/>, <see cref="ClipColumnsToMaxWidth"/>, and
        /// <see cref="SpreadExtraWidthToColumns"/>), and <see cref="_columns"/> never changes after
        /// <see cref="AssignBoxKinds"/> has run.
        /// </summary>
        private int CollapsedColumnCount()
        {
            if (_collapsedColumnCount is { } cached) return cached;

            var count = 0;
            for (var i = 0; i < _columnWidths!.Length; i++)
            {
                if (IsColumnCollapsed(i)) count++;
            }

            return (_collapsedColumnCount = count).Value;
        }

        /// <summary>
        /// Whether every column a cell spans, starting at <paramref name="columnIndex"/> for
        /// <paramref name="colspan"/> columns, is collapsed - used to skip a cell's own (invisible)
        /// content from sizing a column it is entirely confined to (<see cref="GetColumnsMinMaxWidthByContent"/>,
        /// <see cref="GetColumnMinWidths"/>). False past the last known column, since
        /// <see cref="IsColumnCollapsed"/> is false there too.
        /// </summary>
        private bool CellOccupiesOnlyCollapsedColumns(int columnIndex, int colspan)
        {
            for (var i = columnIndex; i < columnIndex + colspan; i++)
            {
                if (!IsColumnCollapsed(i)) return false;
            }

            return true;
        }

        /// <summary>
        /// Sums the border-spacing owed strictly between a cell's own spanned columns (not before its
        /// first column or after its last - those are the previous/next cell's own concern). Column
        /// <paramref name="columnIndex"/> + i is skipped when it's collapsed, matching <see cref="GetWidthSum"/>'s
        /// one-slot-per-collapsed-column removal and <see cref="LayoutBodyRow"/>'s trailing-slot check:
        /// the slot immediately after a collapsed column never exists, whether that boundary falls
        /// inside a colspan cell's own span (issue #667: a cell straddling a collapsed and a visible
        /// column) or between two separate cells.
        /// </summary>
        private double GetInteriorSpacing(int columnIndex, int colspan)
        {
            double spacing = 0;

            for (var i = columnIndex; i < columnIndex + colspan - 1; i++)
            {
                if (!IsColumnCollapsed(i)) spacing += HorizontalSpacingAt(i + 1);
            }

            return spacing;
        }

        /// <summary>
        /// Remove header and footer from document tree for proxy-based repetition
        /// </summary>
        private void RemoveHeaderFooterFromTree()
        {
            if (_headerBox != null)
            {
                _headerIndex = _tableBox.Boxes.IndexOf(_headerBox);
                _tableBox.Boxes.Remove(_headerBox);
                _headerBox.ParentBox = null;
                _headerBox.DomParentBox = _tableBox;
            }

            if (_footerBox != null)
            {
                _footerIndex = _tableBox.Boxes.IndexOf(_footerBox);
                _tableBox.Boxes.Remove(_footerBox);
                _footerBox.ParentBox = null;
                _footerBox.DomParentBox = _tableBox;
            }
        }

        /// <summary>
        /// Undoes what a previous run of this engine did to the table's own child list, so this run sees
        /// the markup's structure rather than the last run's output.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <see cref="RemoveHeaderFooterFromTree"/> detaches a repeating <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c>
        /// and puts one <see cref="CssProxyBox"/> per page in its place, and nothing removed the proxies.
        /// A second run therefore found the markup's own group gone — and, because a proxy inherits the
        /// source's style, its <c>Display</c> <i>is</i> <c>table-header-group</c>, so
        /// <see cref="AssignBoxKinds"/> took the first stale proxy as the header and classified the rest as
        /// body rows. A proxy has no cells, so the row-positioning step then threw on an empty sequence.
        /// </para>
        /// <para>
        /// The proxies are the only surviving reference to the detached group — the engine is constructed
        /// afresh per layout and detaching nulls the group's <see cref="CssBox.ParentBox"/> — which is why
        /// the restore goes through them and why each carries the index it was taken from.
        /// </para>
        /// </remarks>
        private void RestoreStructureFromAnyPreviousRun()
        {
            List<CssProxyBox>? proxies = null;

            foreach (var box in _tableBox.Boxes)
            {
                if (box is CssProxyBox proxy) (proxies ??= []).Add(proxy);
            }

            if (proxies is null) return;

            foreach (var proxy in proxies)
            {
                _tableBox.Boxes.Remove(proxy);
            }

            // Lowest index first, so each group lands where it was rather than being displaced by one
            // restored before it. Several proxies share one source (one per page), hence the parent check.
            foreach (var proxy in proxies.OrderBy(p => p.SourceIndex))
            {
                var source = proxy.SourceBox;

                if (source.ParentBox is not null) continue;

                // The ParentBox setter is what re-parents, and it *appends* to the new parent's
                // children - so the index is applied afterwards by moving the box. Inserting first and
                // then setting the parent adds the group twice, which is exactly one header's worth of
                // extra height on the second run and was the whole of this issue's "extra height".
                source.ParentBox = _tableBox;

                // DomParentBox exists only to stand in for a null ParentBox (see its own doc comment) -
                // now that ParentBox is real again, clear it rather than leave it pointing at _tableBox
                // forever. Harmless today (every reader already prefers ParentBox), but a stale non-null
                // DomParentBox on a box that's genuinely back in the live tree is a footgun for whatever
                // reads it next.
                source.DomParentBox = null;

                if (proxy.SourceIndex >= 0 && proxy.SourceIndex < _tableBox.Boxes.Count - 1)
                {
                    _tableBox.Boxes.Remove(source);
                    _tableBox.Boxes.Insert(proxy.SourceIndex, source);
                }
            }
        }

        /// <summary>
        /// Create a proxy box for the header at the specified row-axis position (physical Y for a
        /// horizontal-tb table, physical X - <paramref name="yPosition"/>'s value at every call site
        /// already is one - for a vertical one).
        /// </summary>
        private CssProxyBox? CreateHeaderProxy(double yPosition)
        {
            if (_headerBox == null)
                return null;

            var proxy = new CssProxyBox(_tableBox, _headerBox, _headerIndex);
            var columnAxisStart = Math.Max((_isVertical ? _tableBox.ClientTop : _tableBox.ClientLeft) + StartXSpacing(), ColumnAxisFloor);
            proxy.Location = _isVertical ? new PaintPoint(yPosition, columnAxisStart) : new PaintPoint(columnAxisStart, yPosition);
            return proxy;
        }

        /// <summary>
        /// Create a proxy box for the footer at the specified row-axis position - see
        /// <see cref="CreateHeaderProxy"/>'s own remark.
        /// </summary>
        private CssProxyBox? CreateFooterProxy(double yPosition)
        {
            if (_footerBox == null)
                return null;

            var proxy = new CssProxyBox(_tableBox, _footerBox, _footerIndex);
            var columnAxisStart = Math.Max((_isVertical ? _tableBox.ClientTop : _tableBox.ClientLeft) + StartXSpacing(), ColumnAxisFloor);
            proxy.Location = _isVertical ? new PaintPoint(yPosition, columnAxisStart) : new PaintPoint(columnAxisStart, yPosition);
            return proxy;
        }

        /// <summary>
        /// Hands a repeating group's just-laid-out page instance to the fragment emitter, immediately
        /// after <paramref name="proxy"/>'s own layout captures its <see cref="CssProxyBox.SourceGeometry"/> -
        /// see <see cref="HtmlContainerInt.RecordRepeatingGroupInstance"/>. This is what lets
        /// <see cref="FragmentEmitter"/> visit the repeated group's source content directly, keyed by
        /// <paramref name="slot"/>, instead of discovering it by walking the live tree for a
        /// <see cref="CssProxyBox"/>.
        /// </summary>
        /// <remarks>
        /// A no-op without a container: the unpaginated/measurement pass has no fragment tree to build and
        /// no page grid to name a band against. <paramref name="proxy"/>'s own <c>SourceGeometry</c> is
        /// likewise only ever null before its first layout, which by construction has already happened at
        /// every call site (this always runs right after <c>await proxy.PerformLayout(g)</c>) - the check
        /// exists for robustness, not because a real call reaches it.
        /// </remarks>
        private void RecordRepeatingGroupFragmentInstance(HtmlContainerInt? container, CssProxyBox proxy, int slot)
        {
            if (container is null || proxy.SourceGeometry is not { } geometry) return;

            var band = (container.PageTopOf(slot), container.PageBottomOf(slot));

            // A fresh identity for this one instance - mirrors CssLayoutEngineColumns.FillColumns's own
            // per-column context, so a repeated group's source content could itself hold further nested
            // captures (e.g. a multi-column layout inside a repeating header) without those being
            // confused with a different page's instance of the same header.
            var self = new FragmentainerContext(container, proxy.SourceBox, slot, band, inheritsSuppression: true);

            container.RecordRepeatingGroupInstance(
                _tableBox, slot, band, geometry, proxy.SourceBox, self, container.CurrentFragmentainer);
        }

        /// <summary>
        /// Lays <paramref name="captions"/> out stacked in source order along the table's own row axis
        /// (physical Y for horizontal-tb, physical X for a vertical table), starting at
        /// <paramref name="rowAxisCursor"/> and sized to the table's full column-axis extent
        /// (<paramref name="columnAxisStart"/>/<paramref name="columnAxisExtent"/>) - CSS 2.1 §17.4: a
        /// caption box takes the full width of the table, reinterpreted through css-tables-3's axis
        /// mapping for a vertical writing mode. Each is placed at its own assigned position
        /// (<see cref="CssBox.LayoutContentAtItsAssignedPosition"/>) rather than through the generic
        /// block-flow frame, since this engine - not a block-flow cursor a table box does not otherwise
        /// keep - owns where it goes.
        /// </summary>
        /// <remarks>
        /// Like a row, a caption grows forward from the row-axis-min edge (the <c>vertical-lr</c> shape)
        /// regardless of orientation - its own final row-axis-max edge isn't known until the whole grid is
        /// laid out, so a <c>vertical-rl</c> table mirrors it once, together with the rows, via
        /// <see cref="ReflectRowAxisForVerticalRl"/> rather than here.
        /// </remarks>
        /// <returns><paramref name="rowAxisCursor"/> unchanged when <paramref name="captions"/> is empty,
        /// otherwise the row-axis position after the last caption's own trailing margin.</returns>
        private async ValueTask<double> LayoutCaptionGroup(
            Canvas g, IReadOnlyList<CssBox> captions, double columnAxisStart, double rowAxisCursor, double columnAxisExtent)
        {
            var currentPos = rowAxisCursor;

            foreach (var caption in captions)
            {
                currentPos += _isVertical ? caption.ActualMarginLeft : caption.ActualMarginTop;

                caption.Location = _isVertical
                    ? new PaintPoint(currentPos, columnAxisStart)
                    : new PaintPoint(columnAxisStart, currentPos);

                if (_isVertical)
                {
                    caption.ActualBottom = columnAxisStart + columnAxisExtent;

                    // A caption bypasses the ordinary block-flow frame (this method's own remarks), so
                    // nothing else ever resolves its box model before LayoutContentAtItsAssignedPosition
                    // runs - unlike an ordinary block child, ResolveOwnInlineSize never sees it. For
                    // horizontal-tb that's fine: ActualRight above is exactly what CreateLineBoxes/FlowBox
                    // consult for wrap width. But a caption inherits the table's own writing-mode too, so
                    // for a vertical table its content dispatches to CreateVerticalLineBoxes, which reads
                    // the CSS Height *string* (not ActualBottom) for its own wrap limit - CSS 2.1 §17.4's
                    // "full width of the table" is the caption's own inline axis under this reinterpretation
                    // (physical Y here), so it has to be stated as a real Height value or the caption
                    // silently falls back to an auto one-page-tall wrap limit and then shrinks to content
                    // instead of spanning the column axis. Formatted as "pt" (the identity unit for this
                    // engine's own internal layout units) rather than "px", which resolves at 0.75pt and
                    // would silently shrink this to 75% of the intended extent. columnAxisExtent is
                    // already in caption's own internal layout coordinate space, which
                    // CssValueParser's absolute-length resolution now scales by PixelsPerPoint on the
                    // way back out (issue #814) - pre-divide by that same factor here so the re-parse
                    // round-trips to this exact value instead of PixelsPerPoint times it.
                    var captionPixelsPerPoint = caption.HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0;
                    caption.Height = (columnAxisExtent / captionPixelsPerPoint)
                        .ToString("F4", System.Globalization.CultureInfo.InvariantCulture) + "pt";

                    await caption.LayoutContentAtItsAssignedPosition(g);

                    // CreateVerticalLineBoxes' own auto-width shrink (issue #761) is anchored to whichever
                    // physical edge is THIS caption's own real block-start - ActualRight for vertical-rl
                    // (Location.X, set above, is left free to move instead), Location.X for vertical-lr
                    // (matching the Location assignment above, a no-op delta below). That can disagree with
                    // the Location.X anchor this method itself wants, since - like a row - a caption grows
                    // forward as if vertical-lr regardless of the table's real orientation, deferring the
                    // real vertical-rl direction to the whole-table reflection pass rather than to this
                    // per-caption shrink. Re-anchoring to currentPos here, via a real subtree translation
                    // (OffsetLeft - the shrink already positioned nested word content, a bare field rewrite
                    // would leave it behind exactly the way a bare row/cell rewrite once did), is what keeps
                    // every caption's own near edge at currentPos regardless of which edge the shrink itself
                    // preserved.
                    var forwardGrowthDelta = currentPos - caption.Location.X;
                    if (forwardGrowthDelta != 0) caption.OffsetLeft(forwardGrowthDelta);
                }
                else
                {
                    caption.ActualRight = columnAxisStart + columnAxisExtent;
                    await caption.LayoutContentAtItsAssignedPosition(g);
                }

                currentPos = _isVertical
                    ? caption.ActualRight + caption.ActualMarginRight
                    : caption.ActualBottom + caption.ActualMarginBottom;
            }

            return currentPos;
        }

        /// <summary>
        /// CSS 2.1 §17.4 gives a table with a caption an anonymous "table wrapper box" that owns
        /// margin/position while border/background/padding stay with the row grid alone - PeachPDF has
        /// no such wrapper (see .claude/accepted-gaps entry / issue #721: the practical effect is a
        /// bordered/filled &lt;table&gt; visually enclosing its own caption). Introducing a real wrapper
        /// ancestor is the larger structural change the issue itself scopes out; this instead gives a
        /// captioned table's grid a dedicated leaf decoration box - <see cref="CssBox.TableGridDecorationBox"/>,
        /// the first of <see cref="_tableBox"/>'s own children - that carries a copy of _tableBox's own
        /// border/background (<see cref="CssBox.AdoptBorderAndBackgroundFrom"/>) and is sized, once
        /// layout knows where the grid itself starts and ends, to the grid's own border-box rect by
        /// <see cref="FinalizeGridDecorationBoxGeometry"/>. _tableBox's own border/background paint is
        /// suppressed (<see cref="CssBox.SuppressOwnBorderPaint"/>/<see cref="CssBox.SuppressOwnBackgroundPaint"/>)
        /// so the two don't double-paint; _tableBox's own <see cref="CssBox.Location"/>/
        /// <c>ActualBottom</c> are untouched and keep spanning the combined
        /// grid+caption assembly, exactly as every other consumer of this box (block-flow siblings,
        /// §4.3 page-break relocation, etc.) already expects.
        /// <para>
        /// Called right after <see cref="AssignBoxKinds"/>, before anything in this pass captures an
        /// index into <see cref="_tableBox"/>'s own <c>Boxes</c> list - <see cref="RemoveHeaderFooterFromTree"/>'s
        /// <c>_headerIndex</c>/<c>_footerIndex</c>, baked into a <see cref="CssProxyBox"/>'s own
        /// <c>SourceIndex</c> and consumed by a later pass's <see cref="RestoreStructureFromAnyPreviousRun"/>.
        /// Positioning the decoration box here, ahead of that capture, on every pass (idempotently - a
        /// captioned table keeps exactly one, reused and just repositioned to the front on every later
        /// pass) means the index a header/footer restore later replays against is always relative to a
        /// list that already accounts for this box, on every past and future pass alike. Doing this
        /// later - once real geometry is known, at Step 7 - would insert it after an index an earlier
        /// pass already captured and baked into a proxy, silently shifting every subsequent restore by
        /// one slot.
        /// </para>
        /// A captionless table (the overwhelming majority - most real-world tables put borders on cells
        /// rather than on &lt;table&gt; itself) never creates this box: zero cost, zero behavior change.
        /// </summary>
        private void EnsureGridDecorationBoxStructure()
        {
            if (_captionBoxes.Count == 0) return;

            var decorationBox = _tableBox.TableGridDecorationBox;
            if (decorationBox is null)
            {
                decorationBox = new CssBox(_tableBox, tag: null)
                {
                    Display = CssProperty<DisplayMode>.FromValue(Keywords.Block, DisplayMode.Block),
                    IsTableGridDecorationBox = true
                };
                decorationBox.AdoptBorderAndBackgroundFrom(_tableBox);

                _tableBox.SuppressOwnBorderPaint = true;
                _tableBox.SuppressOwnBackgroundPaint = true;
                _tableBox.TableGridDecorationBox = decorationBox;
            }

            // Kept first in _tableBox.Boxes on every pass rather than trusted to stay there - header/
            // footer detachment and proxy restoration both mutate this same list, and painting the grid's
            // background after real row/cell content would draw over content it should sit behind. Cheap
            // to check first: nothing after this method's own first run ever displaces it (every
            // RemoveHeaderFooterFromTree/RestoreStructureFromAnyPreviousRun index is captured or consumed
            // relative to a list that already has this box at 0), so the common case - every pass after
            // the first, on every table with a caption - is an O(1) reference check rather than an O(n)
            // remove-and-shift on a large table's own child list.
            if (_tableBox.Boxes.Count == 0 || !ReferenceEquals(_tableBox.Boxes[0], decorationBox))
            {
                _tableBox.Boxes.Remove(decorationBox);
                _tableBox.Boxes.Insert(0, decorationBox);
            }
        }

        /// <summary>
        /// Sizes the grid decoration box <see cref="EnsureGridDecorationBoxStructure"/> created to the
        /// row grid's own border-box - see that method's remarks, and the Step 7 call site for
        /// <paramref name="gridBorderBoxBottom"/>. Runs every pass, mirroring how _tableBox's own
        /// ActualRight/ActualBottom are (re)published every pass rather than only once the table
        /// completes. A captionless table never has a decoration box to size; a no-op then.
        /// </summary>
        /// <param name="gridBorderBoxBottom">
        /// the grid's own border-box row-axis-end edge (physical Y for horizontal-tb, physical X for a
        /// vertical table) - already computed by the caller as part of settling _tableBox's own row-axis
        /// dimension.
        /// </param>
        private void FinalizeGridDecorationBoxGeometry(double gridBorderBoxBottom)
        {
            if (_tableBox.TableGridDecorationBox is not { } decorationBox) return;

            // The top caption group's own (persistent, set once by the pass that laid it out and never
            // touched again - and, for vertical-rl, already mirrored by the caller's own reflection pass
            // before this runs) geometry, rather than _topCaptionsHeight - a per-engine-instance field
            // that resets to 0 on a continuation's fresh instance even though the caption above it was
            // laid out by an earlier one. Reading the caption box itself is correct on every pass alike.
            if (_isVertical)
            {
                var gridBorderBoxTop = _topCaptions.Count > 0
                    ? _topCaptions[^1].ActualRight + _topCaptions[^1].ActualMarginRight
                    : _tableBox.Location.X;

                decorationBox.Location = new PaintPoint(gridBorderBoxTop, _tableBox.Location.Y);
                decorationBox.ActualRight = gridBorderBoxBottom;
                decorationBox.ActualBottom = _tableBox.ActualBottom;
            }
            else
            {
                var gridBorderBoxTop = _topCaptions.Count > 0
                    ? _topCaptions[^1].ActualBottom + _topCaptions[^1].ActualMarginBottom
                    : _tableBox.Location.Y;

                decorationBox.Location = new PaintPoint(_tableBox.Location.X, gridBorderBoxTop);
                decorationBox.ActualRight = _tableBox.ActualRight;
                decorationBox.ActualBottom = gridBorderBoxBottom;
            }

            decorationBox.PageBreakBottoms = _tableBox.PageBreakBottoms;
        }

        /// <summary>
        /// Layout the cells by the calculated table layout
        /// </summary>
        /// <param name="g"></param>
        private async ValueTask LayoutCells(Canvas g)
        {
            // Column-axis start: always physical-min-forward (no rtl support - see the axis-mapping
            // fields' own remarks), so ClientTop for a vertical table (columns run along physical Y),
            // ClientLeft otherwise.
            var startX = Math.Max((_isVertical ? _tableBox.ClientTop : _tableBox.ClientLeft) + StartXSpacing(), ColumnAxisFloor);

            // Lay the top caption(s) out above the row grid before anything else claims this
            // coordinate - once, on the pass that starts the row loop from the top. A continuation
            // resumes rows on a later fragmentainer and must not redo this: the caption already sits
            // where the first pass put it, and _topCaptionsHeight staying 0 on that pass is harmless
            // (see its own remarks).
            if (_isVertical && !_continuesAPreviousPass && _captionBoxes.Count > 0) PlanCaptionSlices(startX);

            if (!_continuesAPreviousPass && _topCaptions.Count > 0)
            {
                // CSS 2.1 §17.4: a top caption sits flush above the row grid's own border-box, with
                // nothing (no border, no background) above it - anchored at the table's own row-axis-min
                // edge (Location.Y for horizontal-tb, Location.X for vertical - the combined assembly's
                // true row-axis-start) rather than the client edge (inside the grid's own border), which
                // would otherwise leave a border-width gap of nothing above the caption where the border
                // used to visually sit before this box's own border paint was suppressed (issue #721; see
                // EnsureGridDecorationBoxStructure/FinalizeGridDecorationBoxGeometry). Note startY below
                // stays anchored at the client edge unchanged - the two anchors differ by exactly the
                // table's own row-axis-start border width, which startY's own formula already adds back,
                // so the row grid's own position is unaffected by this. Grows forward from the row-axis-min
                // edge regardless of orientation, like a row - LayoutCaptionGroup's own remarks explain why.
                var topCaptionsBottom = await LayoutCaptionGroup(
                    g,
                    _topCaptions,
                    _isVertical ? _tableBox.Location.Y : _tableBox.Location.X,
                    _isVertical ? _tableBox.Location.X : _tableBox.Location.Y,
                    _firstSliceEnd is { } sliceEnd ? sliceEnd - _tableBox.Location.Y : Math.Max(GetWidthSum(), DeclaredCaptionWidth()));
                _topCaptionsHeight = topCaptionsBottom - (_isVertical ? _tableBox.Location.X : _tableBox.Location.Y);
            }

            // Row-axis start: forward-growing (vertical-lr's own shape) even for vertical-rl, whose rows
            // actually grow from the opposite (physical-max) edge - ReflectRowAxisForVerticalRl applies
            // that correction in one pass once every row's final position is known, rather than solving
            // it here where a row's own row-axis thickness isn't yet knowable (see the axis-mapping
            // fields' own remarks). ClientLeft for a vertical table (rows run along physical X), ClientTop
            // otherwise. _topCaptionsHeight is now a real row-axis-thickness scalar for a vertical table
            // too (LayoutCaptionGroup above is writing-mode-aware), so including it unconditionally here
            // is correct for both orientations, not merely harmless.
            var startY = Math.Max((_isVertical ? _tableBox.ClientLeft : _tableBox.ClientTop) + _topCaptionsHeight + StartYSpacing(), 0);

            var container = _tableBox.HtmlContainer;
            // A vertical table's own rows advance along physical X, not physical Y, so they have no
            // relationship to the page's own (always physical-Y) fragmentation bands - "does this row
            // cross a page boundary" is not a question a vertical table's row loop can answer. Reporting
            // an unbounded page height here routes the whole row loop through its own pre-existing
            // unpaginated fallback path (every page-break decision point below is gated on
            // `pageHeight < double.MaxValue - 1`), the same way a measurement pass with no live
            // fragmentainer already does - not a new bypass, reuse of an already-tested path. The table's
            // own box is separately made monolithic (MonolithicContent) so the *whole* table still moves
            // to a later page as a unit if it doesn't fit; real per-cell pagination of a vertical table's
            // content is tracked as a follow-up (#762).
            var pageHeight = _isVertical ? double.MaxValue : container?.PageSize.Height ?? double.MaxValue;

            // Which fragmentainer the table begins in is a question about the table's own top edge, not
            // about startY: startY is a row cursor, and VerticalSpacingAt(0) is negative (half the
            // table's own resolved top border) for a collapsed-border table, so it sits above the box for
            // exactly the tables whose top lands flush on a page boundary. Reading it there names the
            // page the table just left, and the pre-check below then nudges the table onto the next one -
            // which is what a table relocated by CssBox's own §4.3 mover, and so placed exactly at a page
            // top, does every time.
            //
            // A continuation resumes the cursor the pass before it left; every other run starts one. The
            // two differ in what only the earlier pass knows - which row to re-enter and which of its
            // cells to continue, the rowspan map keyed by absolute row index, and the widest edge the
            // table has reached.
            //
            // Where its rows go is the other half, and it is not startY. A box that spans fragmentainers
            // keeps the one Location it was placed at (CssBox.ResumeInTheNextFragmentainer moves only a
            // box inside a fragmentainer with a band of its own - a column - and does nothing on the page
            // grid), so startY still names the top of the page the table *began* on. The rows this pass
            // places belong to the fragmentainer the break fell in, which is what the record names.
            var cursor = ContinuedRowLoop is { } carried
                ? TableRowCursor.Continuing(carried, ResumedRowTop(container, carried, startY, pageHeight), _isVertical)
                : new TableRowCursor(
                    startY, startX,
                    pageHeight < double.MaxValue - 1 ? container!.SlotStartingAt(_tableBox.ClientTop) : 0,
                    _isVertical);

            // Captured here, before LayoutBodyRows advances the cursor - see this field's own remarks.
            _rowAxisPassStart = cursor.CurrentY;

            // Reset page-break tracking so re-layout doesn't accumulate stale entries. A resumed pass is
            // not a re-layout: where the table's slice ended on the pages earlier passes filled is what
            // clips its borders there, so those entries have to accumulate rather than be thrown away.
            if (!_continuesAPreviousPass)
            {
                _tableBox.PageBreakBottoms = null;
                _tableBox.TableBrokeInsideARow = false;
            }

            // Steps 1-3, once per table: take the repeating groups out of the tree and lay each out once
            // to learn its height. A continuation inherits both from what settled them (AssignBoxKinds
            // reads them back off the setup) - the source subtree is shared by every proxy of it, so
            // laying it out again re-positions a subtree whose earlier snapshots are already frozen in
            // the fragment emitter.
            if (!_continuesAPreviousPass)
            {
                await DetachAndMeasureRepeatedRowGroups(g, cursor, startX);

                // A header-opened rowspan cell crossing into the body (issue #788) is registered here,
                // before the body row loop below ever calls TableRowCursor.BeginRow - the same shape
                // TableRowCursor.Continuing already uses to pre-seed RowSpannedBoxes for a cell an
                // earlier *pass* left open, reused for a cell an earlier *row-group* left open instead.
                // Once seeded, CloseSpanningCell/straddle-correction/Continuation/Continuing all treat it
                // as an indistinguishable, ordinary already-open rowspan cell - no changes needed there.
                SeedCrossBoundaryRowSpans(cursor);
            }

            // Step 4: Layout body rows with page break detection.
            await LayoutBodyRows(g, cursor, startX, startY, container, pageHeight);
        }

        /// <summary>
        /// Where a continuation's first row goes: the content top of the fragmentainer
        /// <paramref name="carried"/> names, never above the table's own content top.
        /// </summary>
        /// <param name="container">the container whose page grid resolves the slot, or null when there is none</param>
        /// <param name="carried">the record this run continues</param>
        /// <param name="startY">
        /// the table's own content top, which is where a run with no page grid to resolve the slot
        /// against puts everything — a document with no pagination has one fragmentainer, so a record
        /// naming any other names nothing.
        /// </param>
        /// <param name="pageHeight">the page band's height, or <see cref="double.MaxValue"/> when unpaged</param>
        private double ResumedRowTop(
            HtmlContainerInt? container, TableBreakToken carried, double startY, double pageHeight) =>
            container is null || pageHeight >= double.MaxValue - 1
                ? startY
                : Math.Max(startY, Grid(container).PageTopOf(carried.ResumeSlotIndex));

        /// <summary>
        /// Lays a row out with its fragmentainer told what the groups this table repeats have already
        /// claimed of it — <paramref name="headerRoom"/> below the band's content edge, and
        /// <paramref name="footerRoom"/> above its foot — so a flow inside the row begins below the one and
        /// stops above the other.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <see href="https://www.w3.org/TR/css-tables-3/#repeated-headers">css-tables-3 §6.2</see> is
        /// explicit that repeating a header means <i>leaving room</i> for it — "the same applies for footer
        /// rows and the table bottom border" — and the row cursor cannot state that on its own. It reserves
        /// the header's height by advancing <c>CurrentY</c>, and the footer's by subtracting it from the
        /// room a row is measured against, which between them position the rows this pass places and the
        /// cells it enters fresh. Neither reaches a flow <i>inside</i> a cell: a cell continuing an earlier
        /// fragmentainer deliberately keeps the one <c>Location</c> its first fragment was built from and
        /// starts its content at <see cref="FragmentainerContext.ResumeContentTop"/>, and any cell's own
        /// lines then run down toward the band's foot regardless of which pass entered it.
        /// </para>
        /// <para>
        /// Both halves were measured as content drawn <i>under</i> the group that repeats over it. The
        /// header's was <see href="https://github.com/jhaygood86/PeachPDF/issues/439">#439</see>: six words
        /// hidden under the header on each of two pages of <c>paged_media_table_row_continuation</c>. The
        /// footer's is its mirror (<see href="https://github.com/jhaygood86/PeachPDF/issues/493">#493</see>),
        /// and in both cases every word is still claimed by exactly one fragmentainer, so no count-based
        /// check can see either.
        /// </para>
        /// <para>
        /// Both insets <b>compose</b> — each is added to whatever is already reserved and restored in a
        /// <c>finally</c> — so a sibling flow elsewhere in the same fragmentainer owes nothing. That is not
        /// the same as nested repeating headers working: an inner table's own proxy is placed at the band
        /// top the outer header occupies, which this does not address.
        /// </para>
        /// <para>
        /// The two reservations do <b>not</b> mirror each other in scope, and the difference is argued at
        /// <see cref="FragmentainerContext.ReserveBandEnd"/>: the header is drawn into one fragmentainer,
        /// the footer into every one the table covers.
        /// </para>
        /// </remarks>
        /// <param name="g">the graphics context layout is running against</param>
        /// <param name="row">the body row to lay out</param>
        /// <param name="startX">the table's own content left, as for <see cref="LayoutBodyRow"/></param>
        /// <param name="cursor">this pass's row cursor</param>
        /// <param name="slot">the band the row is being placed in, which the footer's claim is keyed from</param>
        /// <param name="headerRoom">
        /// the height the repeated header took plus the vertical spacing after it, or zero where this row
        /// owes it nothing
        /// </param>
        /// <param name="footerRoom">the height the repeated footer holds at the band's foot, or zero</param>
        private async ValueTask LayoutBodyRowInsideTheRepeatedGroups(
            Canvas g, CssBox row, double startX, TableRowCursor cursor,
            int slot, double headerRoom, double footerRoom)
        {
            // A table nested in this row's cells breaks where the strips this row would be sliced into end,
            // not at the real page edges - see RunBandGrid. Published for the cells' layout only, and put
            // back for whatever scope owns it (the row can be laid out again after a retraction).
            var previousGrid = _tableBox.SlicedRowGrid;
            _tableBox.SlicedRowGrid = SlicedRowGridFor(cursor.CurrentY);

            try
            {
                await LayoutBodyRowReservingTheRepeatedGroups(g, row, startX, cursor, slot, headerRoom, footerRoom);
            }
            finally
            {
                _tableBox.SlicedRowGrid = previousGrid;
            }
        }

        /// <summary>
        /// The grid a row placed at <paramref name="rowTop"/> is sliced in - the one its cells' own
        /// tables must break against - or null where this table never slices a row.
        /// </summary>
        /// <remarks>
        /// The same guards as <see cref="SliceARowAcrossTheBandsItOverflows"/>: no grid on a measurement
        /// pass or a multi-column band, and no strips where neither group takes any room.
        /// </remarks>
        /// <param name="rowTop">where the row is placed</param>
        private RunBandGrid? SlicedRowGridFor(double rowTop)
        {
            if (_tableBox.HtmlContainer is not { HasRealPageGrid: true } container) return null;
            if (container.CurrentFragmentainer is not { HasOwnBand: false }) return null;
            if (RepeatedHeaderRoom <= 0 && RepeatedFooterHeight <= 0) return null;

            return new RunBandGrid(Grid(container), rowTop, RepeatedHeaderRoom, RepeatedFooterHeight);
        }

        private async ValueTask LayoutBodyRowReservingTheRepeatedGroups(
            Canvas g, CssBox row, double startX, TableRowCursor cursor,
            int slot, double headerRoom, double footerRoom)
        {
            // Null on an unpaginated or measurement pass, where nothing resumes and CreateLineBoxes reads
            // the block's own ClientTop rather than any fragmentainer's content edge.
            var fragmentainer = _tableBox.HtmlContainer?.CurrentFragmentainer;

            if (fragmentainer is null || (headerRoom <= 0 && footerRoom <= 0))
            {
                await LayoutBodyRow(g, row, startX, cursor);
                return;
            }

            // Reserved and restored only where there is something to reserve. Restoring the null a skipped
            // Reserve would have returned clears a reservation an enclosing scope still owns - and
            // reserving zero is not a no-op either, since it re-keys the reservation to this call's slot.
            var previousTop = headerRoom > 0 ? fragmentainer.ReserveResumeContent(headerRoom) : null;
            var previousEnd = footerRoom > 0 ? fragmentainer.ReserveBandEnd(slot, footerRoom) : null;

            try
            {
                await LayoutBodyRow(g, row, startX, cursor);
            }
            finally
            {
                if (footerRoom > 0) fragmentainer.RestoreBandEnd(previousEnd);
                if (headerRoom > 0) fragmentainer.RestoreResumeContent(previousTop);
            }
        }

        /// <summary>
        /// The record whose row loop this run continues, or null when there is none — including a record
        /// naming a row this table does not have, which belongs to a layout that no longer exists and so
        /// has nothing to continue. Reading it as "start from the markup" is both the safe answer and the
        /// total one, and it is the same reading a record for a table with no settled setup gets.
        /// </summary>
        /// <remarks>
        /// Valid only once <see cref="AssignBoxKinds"/> has filled <c>_bodyRows</c>, which is every use.
        /// </remarks>
        private TableBreakToken? ContinuedRowLoop =>
            _carried is { ResumeRowIndex: var row } && row >= 0 && row < _bodyRows.Count ? _carried : null;

        /// <summary>The body row this run's loop starts at.</summary>
        private int ResumeRowIndex => ContinuedRowLoop?.ResumeRowIndex ?? 0;

        /// <summary>
        /// Steps 1 to 3: detaches the repeating <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c> and lays each out
        /// once to measure it, recording both in <see cref="_setup"/> so a resumed pass inherits them
        /// rather than doing either again.
        /// </summary>
        private async ValueTask DetachAndMeasureRepeatedRowGroups(Canvas g, TableRowCursor cursor, double startX)
        {
            // Step 1: Remove header/footer from document tree
            RemoveHeaderFooterFromTree();

            // Steps 2-3 measure the header's/footer's own natural height at a provisional position -
            // whatever cursor.CurrentY happens to be right now, not wherever the group will actually end
            // up once every later page repeats it by proxy. Left running against the container's real,
            // current fragmentainer, CreateLineBoxes' own page-break check
            // (word.WouldStraddleFragmentainer, gated on box.HtmlContainer?.SuppressWordPageBreaks and
            // coordinates.Fragmentainer) can see this provisional position sitting outside whatever real
            // page-content band happens to be live right now (a page short enough that even the group's
            // first line does not fit - reachable with an ordinary page height once #6.2's own quarter-page
            // cap draws the header this close to it) and defer the group's own content to "the next
            // fragmentainer" - which this one-shot measurement never actually asks again, so the group
            // measures zero height, which SettleWhetherTheGroupsRepeat then reads as trivially "inferior to"
            // any cap, letting it repeat with no room reserved for it at all. Detaching the fragmentainer
            // for the duration - so nothing inside can ask a fragmentation question in the first place - is
            // the same fix RunningElementLayout.LayoutRunningElementFor and
            // CssLayoutEngineFlex/Grid's own item-measurement passes already use for the identical
            // measured-at-a-provisional-position problem; see HtmlContainerInt.DetachFragmentainer's own
            // remarks for why an absence rather than a suppressed flag is the correct shape here, and
            // SuppressWordPageBreaks alongside it for parity with those three call sites.
            var container = _tableBox.HtmlContainer;
            var previousSuppress = false;
            FragmentainerContext? previousFragmentainer = null;
            if (container is not null)
            {
                previousSuppress = container.SuppressWordPageBreaks;
                previousFragmentainer = container.DetachFragmentainer();
                container.SuppressWordPageBreaks = true;
            }

            try
            {
                // Step 2: Layout header rows ONCE to calculate height. Proxy creation is deferred
                // until after the header pre-check below (Step 4) has settled the header's final
                // position - CssProxyBox.PerformLayoutImp captures a paint-time snapshot of the
                // header at whatever position it's laid out at, so creating the proxy here (before a
                // possible page-break relocation) would bake in a stale, pre-relocation snapshot.
                if (HeaderIsDetached && _headerBox != null)
                {
                    // Layout header rows directly using table layout logic
                    var headerRowsLayoutY = cursor.CurrentY;
                    var headerCursor = cursor.ForRowGroupMeasurement(headerRowsLayoutY);

                    // Header rows are always _allRows' own leading entries (AssignBoxKinds), so this loop's
                    // own ordinal is that row's grid row index too - line rowIndex+1 is the boundary right
                    // after it.
                    var rowIndex = 0;
                    var headerRows = new List<CssBox>();
                    var headerOriginalRowIndices = ComputeRowGroupOriginalIndices(_headerBox);
                    var headerSpanningCellsEndingOnRow = new Dictionary<int, List<CssBox>>();

                    foreach (var row in _headerBox.Boxes)
                    {
                        if (row.DerivedStyle.ActualDisplay != Keywords.TableRow)
                            continue;
                        if (IsRowCollapsed(row))
                            continue;

                        headerCursor.CurrentY = headerRowsLayoutY;
                        headerCursor.MaxBottom = headerRowsLayoutY;

                        await LayoutBodyRow(g, row, startX, headerCursor);

                        RegisterRowSpanCellsEndingRow(
                            row, rowIndex, headerOriginalRowIndices, headerSpanningCellsEndingOnRow,
                            _headerRowSpansCrossingIntoBody);
                        headerCursor.MaxBottom = GrowForClosingRowSpanCells(
                            rowIndex, headerSpanningCellsEndingOnRow, headerCursor.MaxBottom, _isVertical);

                        headerRowsLayoutY = headerCursor.MaxBottom + VerticalSpacingAt(rowIndex + 1);

                        // Unlike the regular body-row loop below, this never set the row's own
                        // Location/ActualRight/ActualBottom (only each cell's) - left it at a
                        // degenerate (0,0,0,0) Bounds, which the paint-time visibility-culling
                        // optimization (see SetRowGroupBoxDimensions's call-site comment for the same
                        // bug at the row-group level) then silently drops from painting entirely.
                        //
                        // headerCursor.MaxBottom is the row axis - see AssignRowActualBounds for why it (not
                        // Boxes.Max) is the safe source for that field on a vertical table.
                        row.Location = RowOriginFromCells(row);
                        AssignRowActualBounds(row, headerCursor.MaxBottom);

                        CloseRowSpanCellsEndingOnRow(
                            g, rowIndex, headerSpanningCellsEndingOnRow,
                            _isVertical ? row.ActualRight : row.ActualBottom, _isVertical);

                        rowIndex++;
                        headerRows.Add(row);
                    }

                    cursor.MaxRight = headerCursor.MaxRight;

                    // Set header box dimensions
                    _headerBox.Location = _isVertical ? new PaintPoint(cursor.CurrentY, startX) : new PaintPoint(startX, cursor.CurrentY);
                    if (_isVertical)
                    {
                        _headerBox.ActualBottom = cursor.MaxRight;
                        _headerBox.ActualRight = headerRowsLayoutY - VerticalSpacingAt(rowIndex);
                        _headerHeight = _headerBox.ActualRight - _headerBox.Location.X;
                    }
                    else
                    {
                        _headerBox.ActualRight = cursor.MaxRight;
                        _headerBox.ActualBottom = headerRowsLayoutY - VerticalSpacingAt(rowIndex);
                        _headerHeight = _headerBox.ActualBottom - _headerBox.Location.Y;
                    }
                }

                // Step 3: Layout footer rows once to get dimensions (if needed)
                if (FooterIsDetached && _footerBox != null)
                {
                    // Layout footer rows directly
                    var footerRowsLayoutY = 0d;
                    var footerCursor = cursor.ForRowGroupMeasurement(footerRowsLayoutY);

                    // Footer rows are always _allRows' own trailing entries, after every header and body row -
                    // see the header loop above for why the ordinal doubles as the grid row index.
                    var footerRowIndex = HeaderRowCountInGrid + _bodyRows.Count;
                    var footerRows = new List<CssBox>();
                    var footerOriginalRowIndices = ComputeRowGroupOriginalIndices(_footerBox);
                    var footerSpanningCellsEndingOnRow = new Dictionary<int, List<CssBox>>();

                    foreach (var row in _footerBox.Boxes)
                    {
                        if (row.DerivedStyle.ActualDisplay != Keywords.TableRow)
                            continue;
                        if (IsRowCollapsed(row))
                            continue;

                        footerCursor.CurrentY = footerRowsLayoutY;
                        footerCursor.MaxBottom = footerRowsLayoutY;

                        await LayoutBodyRow(g, row, startX, footerCursor);

                        // The row-group-local row index this closing pass keys against restarts at 0 here,
                        // deliberately independent of footerRowIndex (the whole-grid ordinal used for
                        // VerticalSpacingAt just below) - footerSpanningCellsEndingOnRow only ever has to be
                        // internally consistent with itself across this one loop, and never needs to agree
                        // with any other row-numbering scheme.
                        var footerLocalRowIndex = footerRows.Count;
                        RegisterRowSpanCellsEndingRow(row, footerLocalRowIndex, footerOriginalRowIndices, footerSpanningCellsEndingOnRow);
                        footerCursor.MaxBottom = GrowForClosingRowSpanCells(
                            footerLocalRowIndex, footerSpanningCellsEndingOnRow, footerCursor.MaxBottom, _isVertical);

                        footerRowsLayoutY = footerCursor.MaxBottom + VerticalSpacingAt(footerRowIndex + 1);
                        footerRowIndex++;

                        // See the identical fix in the header-rows loop above for why this is needed.
                        row.Location = RowOriginFromCells(row);
                        AssignRowActualBounds(row, footerCursor.MaxBottom);

                        CloseRowSpanCellsEndingOnRow(
                            g, footerLocalRowIndex, footerSpanningCellsEndingOnRow,
                            _isVertical ? row.ActualRight : row.ActualBottom, _isVertical);

                        footerRows.Add(row);
                    }

                    cursor.MaxRight = footerCursor.MaxRight;

                    // Unlike Location/ActualBottom above, ActualRight is a computed property derived
                    // from Size.Width, which is never otherwise set on the footer row-group box itself
                    // (only its row/cell children get real sizes) - leaving it out here left every
                    // CssProxyBox created from _footerBox (see CreateFooterProxy) with a zero-width
                    // Bounds, which CssBox.Paint's visibility-culling check (the Rectangles.Count==0/
                    // Bounds-intersect-clip branch, active whenever the document has no float/absolute/
                    // fixed content anywhere) then silently treated as never visible - the footer never
                    // painted on any page. Mirrors the identical `_headerBox.ActualRight = maxRight`
                    // assignment above. See GitHub issue #124.
                    _footerBox.Location = _isVertical ? new PaintPoint(0, startX) : new PaintPoint(startX, 0);
                    if (_isVertical)
                    {
                        _footerBox.ActualBottom = cursor.MaxRight;
                        _footerBox.ActualRight = footerRowsLayoutY - VerticalSpacingAt(footerRowIndex);
                        _footerHeight = _footerBox.ActualRight - _footerBox.Location.X;
                    }
                    else
                    {
                        _footerBox.ActualRight = cursor.MaxRight;
                        _footerBox.ActualBottom = footerRowsLayoutY - VerticalSpacingAt(footerRowIndex);
                        _footerHeight = _footerBox.ActualBottom - _footerBox.Location.Y;
                    }
                }
            }
            finally
            {
                if (container is not null)
                {
                    container.RestoreFragmentainer(previousFragmentainer);
                    container.SuppressWordPageBreaks = previousSuppress;
                }
            }

            SettleWhetherTheGroupsRepeat();

            _setup.Header = _headerBox is null
                ? null
                : new DetachedRowGroup(_headerBox, _headerIndex, _headerHeight, _headerRepeats);
            _setup.Footer = _footerBox is null
                ? null
                : new DetachedRowGroup(_footerBox, _footerIndex, _footerHeight, _footerRepeats);
        }

        /// <summary>
        /// Registers each of <see cref="_headerRowSpansCrossingIntoBody"/>'s cells into <paramref name="cursor"/>'s
        /// own <see cref="TableRowCursor.RowSpannedBoxes"/>, at the body-local row its span actually ends
        /// on - before the body row loop places its first row, so the cell looks, to every consumer of
        /// that map, exactly like an ordinary rowspan cell some earlier body row opened (issue #788).
        /// </summary>
        private void SeedCrossBoundaryRowSpans(TableRowCursor cursor)
        {
            foreach (var (cell, bodyEndRow) in _headerRowSpansCrossingIntoBody)
            {
                if (!cursor.RowSpannedBoxes.TryGetValue(bodyEndRow, out var boxes))
                    cursor.RowSpannedBoxes[bodyEndRow] = boxes = [];

                boxes.Add(cell);
            }
        }

        /// <summary>
        /// Re-syncs every header proxy created so far against <paramref name="cell"/>'s own now-final
        /// (post-<see cref="CloseSpanningCell"/>) geometry - see <see cref="BoxGeometrySnapshot.Resync"/>
        /// for why this is needed at all for a header cell crossing into the body (issue #788).
        /// </summary>
        private void ResyncHeaderProxiesFor(CssBox cell)
        {
            foreach (var proxy in _tableBox.Boxes.OfType<CssProxyBox>())
            {
                if (proxy.DerivedStyle.ActualDisplay != Keywords.TableHeaderGroup) continue;

                proxy.SourceGeometry?.Resync(cell);
            }
        }

        /// <summary>
        /// Closes every <c>rowSpan &gt; 1</c> cell in a just-measured detached header's/footer's own rows
        /// the same way <see cref="LayoutBodyRow"/>'s own vertical-alignment loop closes an ordinary body
        /// row's rowspan cell (<c>cell.ActualBottom = rowMaxBottom; CssLayoutEngine.ApplyCellVerticalAlignment(g, cell);</c>,
        /// itself reached via a row that grew to fit the cell first) - except that loop keys both the
        /// growth and the close off <see cref="TableRowCursor.RowIndex"/>, which stays pinned at <c>-1</c>
        /// for every row of a row-group measurement pass (<see cref="TableRowCursor.ForRowGroupMeasurement"/>'s
        /// own remarks), so neither ever engages there. Deliberately not reached by giving that cursor real
        /// per-row indices instead: the close also runs through <see cref="CloseSpanningCell"/>, whose own
        /// bookkeeping (straddle correction, fragmentainer band geometry) is a pagination concept a
        /// row-group's own one-shot, never-resumed measurement pass has no analogue for.
        /// <see cref="DetachAndMeasureRepeatedRowGroups"/>'s header/footer loops instead keep this
        /// bookkeeping themselves, in a dictionary scoped to that one loop and keyed by a row-group-local
        /// row index with no meaning outside it, via the three methods below (issue #742). A <c>rowSpan</c>
        /// declared past the group's own last row (e.g. <c>rowspan="99"</c> in a two-row group) needs no
        /// special handling here either: <see cref="GetEffectiveEndRowIndex(int, int, IReadOnlyList{int}, int)"/>
        /// itself never returns past <c>originalRowIndices.Count - 1</c>, so such a cell simply registers
        /// against the group's own actual last row already.
        /// </summary>
        /// <param name="row">the row <see cref="LayoutBodyRow"/> just placed</param>
        /// <param name="rowIndex">that row's own row-group-local index (0-based, the caller's own counter)</param>
        /// <param name="originalRowIndices">
        /// <paramref name="row"/>'s own row-group's <see cref="ComputeRowGroupOriginalIndices"/> - a
        /// rowspan crossing one of the group's own <c>visibility: collapse</c> rows needs the identical
        /// remapping <see cref="GetEffectiveEndRowIndex(int, int, IReadOnlyList{int}, int)"/> already
        /// applies for a body row (issue #665's failure mode, reachable here too).
        /// </param>
        /// <param name="spanningCellsEndingOnRow">
        /// every <c>rowSpan &gt; 1</c> cell seen so far this loop, keyed by the row-group-local row index
        /// its span ends on - shared by every method here and scoped to one header/footer loop
        /// </param>
        /// <param name="crossingCells">
        /// <see cref="_headerRowSpansCrossingIntoBody"/>, when <paramref name="row"/> belongs to the
        /// header - a cell in it closes in the body instead (issue #788), so it must not also be
        /// registered here. Null for the footer loop, which has no equivalent (a footer-opened span has
        /// nothing after it in the grid to cross into).
        /// </param>
        private static void RegisterRowSpanCellsEndingRow(
            CssBox row, int rowIndex, IReadOnlyList<int> originalRowIndices,
            Dictionary<int, List<CssBox>> spanningCellsEndingOnRow,
            IReadOnlyDictionary<CssBox, int>? crossingCells = null)
        {
            foreach (var cell in row.Boxes)
            {
                var rowSpan = GetRowSpan(cell);
                if (rowSpan <= 1) continue;

                // A cell crossing into the body (issue #788) closes there instead - registering it here
                // too would stretch/align it against the header's own last row first, leaving it in a
                // state CloseSpanningCell's later close (from the body row it actually ends on) would
                // incorrectly compose on top of rather than replace.
                if (crossingCells?.ContainsKey(cell) == true) continue;

                var endRow = GetEffectiveEndRowIndex(rowIndex, rowSpan, originalRowIndices, originalRowIndices.Count);
                if (!spanningCellsEndingOnRow.TryGetValue(endRow, out var endingHere))
                    spanningCellsEndingOnRow[endRow] = endingHere = [];
                endingHere.Add(cell);
            }
        }

        /// <summary>
        /// Before <paramref name="rowIndex"/>'s own bottom is finalized, grows <paramref name="rowMaxBottom"/>
        /// to fit every <c>rowSpan &gt; 1</c> cell ending on it, using each one's own natural (pre-stretch)
        /// <c>ActualBottom</c> from the row that opened it - the same fold-back <c>LayoutBodyRow</c>'s own
        /// <c>sb.EndRow == rowIndex</c> branch does for an ordinary body row's <c>CssSpacingBox</c>.
        /// Without this, a cell taller than every row it spans combined left the header's/footer's own
        /// total height too short for its own tallest content - the table body (or the next row-group)
        /// then started overlapping it.
        /// </summary>
        private static double GrowForClosingRowSpanCells(
            int rowIndex, Dictionary<int, List<CssBox>> spanningCellsEndingOnRow, double rowMaxBottom, bool isVertical)
        {
            if (!spanningCellsEndingOnRow.TryGetValue(rowIndex, out var endingHere)) return rowMaxBottom;

            foreach (var cell in endingHere)
                rowMaxBottom = Math.Max(rowMaxBottom, isVertical ? cell.ActualRight : cell.ActualBottom);

            return rowMaxBottom;
        }

        /// <summary>
        /// Stretches every <c>rowSpan &gt; 1</c> cell ending on <paramref name="rowIndex"/> to
        /// <paramref name="rowAxisExtent"/> - that row's own now-final row-axis extent (<c>ActualBottom</c>
        /// for a horizontal-tb table, <c>ActualRight</c> for a vertical one), already grown to fit them by
        /// <see cref="GrowForClosingRowSpanCells"/> if any needed it.
        /// </summary>
        private static void CloseRowSpanCellsEndingOnRow(
            Canvas g, int rowIndex, Dictionary<int, List<CssBox>> spanningCellsEndingOnRow, double rowAxisExtent,
            bool isVertical)
        {
            if (!spanningCellsEndingOnRow.TryGetValue(rowIndex, out var endingHere)) return;

            foreach (var cell in endingHere)
            {
                if (isVertical) cell.ActualRight = rowAxisExtent;
                else cell.ActualBottom = rowAxisExtent;
                CssLayoutEngine.ApplyCellVerticalAlignment(g, cell, isVertical);
            }
        }

        /// <summary>
        /// Answers css-tables-3 §6.2's two conditions on repeating a <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c>
        /// at all, once for the table.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <see href="https://www.w3.org/TR/css-tables-3/#repeated-headers">§6.2</see> repeats a group on
        /// each page a table spans <i>“if the header/footer has avoid <c>break-inside</c> applied to it”</i>
        /// and <i>“if the height required to do so is inferior to two quarters of the page height (up to
        /// one quarter for header rows, and up to one quarter for footer rows)”</i>. So: an avoiding
        /// <c>break-inside</c>, and each group's own quarter, independently. <c>&lt;</c> rather than
        /// <c>&lt;=</c>, because “inferior to” is strict.
        /// </para>
        /// <para>
        /// The <c>break-inside</c> half is a style read, and on its own it would stop every existing
        /// <c>&lt;thead&gt;</c> from repeating — which is not what any print engine does. The UA stylesheet
        /// supplies <c>thead, tfoot { break-inside: avoid }</c> under <c>@media print</c>, so the condition
        /// is behaviour-preserving and reads as what it is: an opt-<i>out</i> an author can take with
        /// <c>break-inside: auto</c>.
        /// </para>
        /// <para>
        /// Called from the measurement step, after both heights are known and before they are published:
        /// the cap needs a measured height, and the measurement is what a repetition flag would have to
        /// gate, so asking the question any earlier is circular. Once per table rather than once per band
        /// — the answer is carried on <see cref="DetachedRowGroup"/> and a continuation inherits it. Both
        /// groups repeat unconditionally with no real page grid to measure a quarter of.
        /// </para>
        /// <para>
        /// The quarter is taken of <see cref="HtmlContainerInt.PageSheetHeight"/> — the page box, margins
        /// included — because §6.2 says "the page height" and means the page rather than the content area.
        /// That is deliberately <i>not</i> the band a repeated group costs its height out of, which is the
        /// smaller of the two: measuring against the band would decline a group between a quarter of the
        /// band and a quarter of the sheet, where §6.2's <c>must</c> requires it to repeat. It is also why
        /// this takes no slot — only the margins vary per page, and the sheet they come out of does not.
        /// </para>
        /// </remarks>
        private void SettleWhetherTheGroupsRepeat()
        {
            var container = _tableBox.HtmlContainer;
            var quarterOfThePage = container is { HasRealPageGrid: true }
                ? container.PageSheetHeight / 4
                : double.MaxValue;

            // A group whose height lands within floating-point noise of the quarter is not meaningfully
            // "inferior to" it either way - which side of the strict `<` it falls on can flip with the
            // font metrics or the platform's floating-point codegen (observed: x64 vs arm64 CI runners),
            // for a table whose content did not change at all. Padding the boundary by this epsilon keeps
            // the decision stable across both without weakening the quarter-page cap for any group that is
            // actually, non-negligibly over it - see TableRepeatedGroupConditionsTests's own remarks on
            // this exact fragility.
            const double epsilon = 1e-6;

            // A vertical table is placed as a monolithic unit rather than paginated per-row (real per-row
            // pagination of a vertical table is out of scope for #762 - tracked as #783), so it never
            // actually spans a page boundary the way this repetition machinery assumes. _headerHeight/
            // _footerHeight are row-axis (physical-X) quantities for a vertical table, not the physical-Y
            // thickness quarterOfThePage measures against - comparing them here would be comparing
            // different axes by coincidence of magnitude, not by any meaningful relationship. Keeping both
            // flags false is what keeps every downstream consumer (RepeatedHeaderRoom/RepeatedFooterHeight,
            // and everything gated on them - SliceARowAcrossTheBandsItOverflows,
            // RepeatTheGroupsOnEveryBandTheTableSpans, RoomForARowIn) a correct no-op for a vertical table,
            // without needing an _isVertical check re-added at each of those separately.
            _headerRepeats = !_isVertical
                             && HeaderIsDetached
                             && _headerBox is { } header
                             && BreakValues.AvoidsBreak(header.BreakInside.Value, FragmentationContext.Page)
                             && _headerHeight < quarterOfThePage - epsilon;

            _footerRepeats = !_isVertical
                             && FooterIsDetached
                             && _footerBox is { } footer
                             && BreakValues.AvoidsBreak(footer.BreakInside.Value, FragmentationContext.Page)
                             && _footerHeight < quarterOfThePage - epsilon;
        }

        /// <summary>
        /// Step 4 onwards: places the body rows, breaking between them as the page runs out, and settles
        /// the table's own dimensions.
        /// </summary>
        private async ValueTask LayoutBodyRows(
            Canvas g, TableRowCursor cursor, double startX, double startY,
            HtmlContainerInt? container, double pageHeight)
        {
            // The two whole-table pre-checks below move the table's own Location, so both are once per
            // table: a continuation's earlier rows are already emitted at coordinates the table's own
            // position is what makes sense of, and moving it now moves only the rows still to come.
            //
            // Pre-check: move the entire table to the next page when the first body row
            // would cross a page boundary AND the full table body fits on one page.
            // The per-row page-break check uses `i > 0` so it never fires for single-row
            // tables; this pre-check handles that case by adjusting the table's location.
            // Restricted to tables without repeating headers/footers to avoid repositioning
            // proxy boxes that were already placed above.
            if (_bodyRows.Count > 0
                && !_continuesAPreviousPass
                && pageHeight < double.MaxValue - 1
                && _tableBox.HtmlContainer != null
                && !HeaderIsDetached
                && !FooterIsDetached)
            {
                var slot = cursor.SlotIndex;
                var firstRowHeight = EstimateRowHeight(_bodyRows[0]);
                // The band height already excludes both margins (PdfGenerator.SetContent) -
                // subtracting them again here double-counted a marginTop+marginBottom-sized band
                // out of every page's real capacity.
                var availableHeight = container!.PageBandHeightOf(slot) - RepeatedFooterHeight;
                var estimatedBodyHeight = _bodyRows.Sum(EstimateRowHeight);

                if (WillCrossPageBoundary(container, cursor.CurrentY + firstRowHeight, availableHeight, slot, pageHeight)
                    && estimatedBodyHeight <= availableHeight)
                {
                    startY = MoveTheTableToTheNextPage(
                        container, cursor, slot, availableHeight, estimatedBodyHeight);
                }
            }

            // Pre-check: a detached <thead> is laid out above (Step 2) before any body row is
            // attempted - if the header itself fits on the current page but no body row does, the
            // per-row break check below can't catch it (it requires `i > 0`, since it exists to
            // detect breaks *between* rows) and the whole header (plus any keep-with-next heading)
            // would strand alone on the current page while every body row starts on the next.
            // Mirrors the headerless pre-check above - "first body row after the header" instead
            // of "first body row after the table's own top" - but deliberately NOT gated on the
            // whole body fitting one page: a long repeating-header table should still start fresh
            // on the next page rather than orphan its header, and fragments normally via the
            // per-row check from there.
            //
            // Keyed to the header being detached, not to it repeating: a group §6.2 declines to repeat
            // is still drawn once, here, and can strand here just the same.
            if (_bodyRows.Count > 0
                && !_continuesAPreviousPass
                && pageHeight < double.MaxValue - 1
                && container != null
                && HeaderIsDetached && _headerBox != null)
            {
                var slot = cursor.SlotIndex;
                var firstRowHeight = EstimateRowHeight(_bodyRows[0]);
                var availableHeight = Grid(container).PageBandHeightOf(slot) - RepeatedFooterHeight;
                var afterHeaderY = startY + _headerHeight + VerticalSpacingAt(HeaderRowCountInGrid);

                if (WillCrossPageBoundary(container, afterHeaderY + firstRowHeight, availableHeight, slot, pageHeight))
                {
                    startY = MoveTheTableToTheNextPage(
                        container, cursor, slot, availableHeight, _headerHeight + firstRowHeight);
                }
            }

            // Create the header proxy that references the already-laid-out header, now that its
            // final (possibly page-break-adjusted) position is settled. CreateHeaderProxy's
            // CssProxyBox constructor already appends itself to _tableBox.Boxes (see the base
            // CssBox(parentBox, tag) constructor) - an explicit second Add here duplicated the
            // same proxy instance in the list, causing every header row to be painted (and, once
            // tagged, MCID-tagged) twice at identical coordinates - invisible on the page (exact
            // overlap) but wasted content-stream bytes and duplicate structure-tree entries.
            //
            // How much of this fragmentainer the header took, which a continuation owes to the one flow
            // the cursor cannot speak for - see ReserveHeaderRoomForResumedCells.
            //
            // This is the one header block a group §6.2 declines to repeat still gets, and only on the
            // pass that starts the table: the group is laid out once, in flow, at the table's own top,
            // which is what "not repeated" means - not "not drawn". Every other header site below is
            // about a *later* band and reads _headerRepeats.
            var resumedHeaderRoom = 0d;

            if (HeaderIsDetached && _headerBox != null && (_headerRepeats || !_continuesAPreviousPass))
            {
                var headerRoom = await PlaceTheTableHeader(g, container, cursor);
                if (_continuesAPreviousPass) resumedHeaderRoom = headerRoom;
            }

            // Set once the first body row has taken the table to the next page, so it does so only once.
            var movedForTheFirstRow = false;

            // The body rows this table has reached, this pass or an earlier one - which is every body
            // row unless the loop below stops. Steps 5 and 6 close the table over them rather than over
            // its markup, because a row no pass has placed has no geometry to close over.
            var placedRows = _bodyRows.Count;

            // What every row owes the footer this table repeats at the foot of the band it is placed in.
            // Every row, not only the one a continuation re-enters as the header's room is: the cursor
            // positions a row's *top*, and any row's cell can be the one whose own flow runs down into the
            // footer's strip - which row that is cannot be known before it is placed, since
            // EstimateRowHeight is one line of text per cell and blind to block content.
            var repeatedFooterRoom = RepeatedFooterHeight;

            // The band the loop was filling when it stopped, or null where it did not. Taken from the row's
            // own iteration rather than re-derived after: cursor.BandReached follows CurrentY past the band
            // it was filling, so a row that overflowed would name the band after the one this pass is
            // leaving, and this is also the band a break between two rows would have keyed its slice bottom
            // to - which keeps the footer sites saying the same thing.
            int? bandTheStopLeaves = null;

            // This run re-decides where every finished cell's box sits, so what an earlier one stated over
            // the same slots goes first. Swept here, once, rather than per cell in the loop below: a cell
            // the loop never reaches - because it stops at a cell that did not finish, or runs out of
            // columns - would otherwise keep a statement no pass still stands behind. A run continuing an
            // earlier pass sweeps only from the slot it resumes in, because the slots before it were
            // settled by the passes that filled them and are still true, which is what lets a row spanning
            // three fragmentainers hold a fragment in each.
            DiscardContinuationShells(container, _continuesAPreviousPass ? cursor.SlotIndex : null);

            // Per pass: step 5b reads it at the end of this one, and a band an abandoned run overflowed
            // into is not a band this one does.
            _bandsARowOverflowedInto.Clear();

            // Where each body row of this pass was finally placed, so an avoided break can pull the rows
            // above it into the next band (css-break-3 §4.4). -1 marks a row this pass has not placed.
            var rowSlots = new int[_bodyRows.Count];
            Array.Fill(rowSlots, -1);
            var rowTops = new double[_bodyRows.Count];
            var rowPlacements = new TableRowCursor.RowPlacement[_bodyRows.Count];

            // A continuation re-enters the row that did not finish, not the one after it: only some of
            // that row's cells stopped, and the cells of a row are §2.1 parallel flows, so the row is
            // where the record points. Every other run starts at the first body row.
            for (var i = ResumeRowIndex; i < _bodyRows.Count; i++)
            {
                var row = _bodyRows[i];
                cursor.RowIndex = i;

                // The band the cursor has actually reached, which is the band every question below is
                // asked of. It is the counter's floor raised to where CurrentY is, so a row that
                // overflowed the band it was placed in does not leave the loop asking about a band the
                // content has already passed - which is what made the break offset come out negative and
                // put the rows after a too-tall row back inside it (issue #432).
                var slot = container is not null && pageHeight < double.MaxValue - 1
                    ? cursor.BandReached(container, Grid(container))
                    : cursor.SlotIndex;
                var estimatedRowHeight = EstimateRowHeight(row);
                // See the identical fix/comment on the pre-check's availableHeight above.
                var availableHeight = (container is null ? pageHeight : Grid(container).PageBandHeightOf(slot)) - RepeatedFooterHeight;

                // Check for page break: either the row does not fit, or a break value says the break
                // falls here regardless (css-break-3 §3.1's class-A break point between two rows).
                // Not at the row a continuation re-enters: that break point was decided by the pass that
                // stopped there, and re-deciding it takes a forced break a second time - pushing the row
                // a further page down, adding a second header and footer proxy, and writing this pass's
                // MaxBottom (the band top it has just started at) over the slice bottom the earlier pass
                // recorded for that page, which is what clips the table's borders there. §4.4's "no
                // empty fragmentainer" says the same thing from the other side: the resumed row begins
                // this fragmentainer, so there is nothing before it here to break from.
                //
                // The prediction is EstimateRowHeight's, which undershoots a row holding block content by
                // roughly 2x - so this arm is the cheap one that catches an ordinary text row before it
                // is ever placed straddling, and the correction below is what makes the answer right.
                // A vertical table's row loop never takes a page break of its own - TakeBreakBeforeRow
                // repositions the cursor against container.PageTopOf, a physical-Y page-top, but this
                // table's own cursor.CurrentY tracks the row axis (physical X - see the pageHeight
                // override's own remarks above), so honoring ForcedBreakFallsBeforeRow here as well
                // (not just the WillCrossPageBoundary estimate) would feed a physical-Y value into a
                // physical-X accumulator. The whole table already moves as a unit if it doesn't fit
                // (MonolithicContent.IsUnresumableVerticalTable); an explicit break-before/-after on a row
                // inside one is deferred along with the rest of real per-row vertical-table pagination
                // (#762) rather than partially honored here.
                if (pageHeight < double.MaxValue - 1
                    && i > ResumeRowIndex && container != null
                    && (ForcedBreakFallsBeforeRow(i)
                        || WillCrossPageBoundary(container, cursor.CurrentY + estimatedRowHeight, availableHeight, slot, pageHeight)))
                {
                    // If this break is a used-name transition (issue #166), the row's own name must be
                    // registered at the target slot's top BEFORE TakeBreakBeforeRow queries that slot's
                    // geometry (cursor.MoveToSlot -> container.PageTopOf/PageBandHeightOf) - mirroring
                    // the block-flow rule (CssBox.CommitBlockChildOffset's own remarks: "register the
                    // used page name BEFORE any child lays out") that a named page's own band must be
                    // resolvable from the moment anything asks about it. The row's own later
                    // prologue/epilogue registration (PerformLayoutImp's tail, the only registration path
                    // a table-engine-positioned row reaches) re-syncs against this rather than
                    // duplicating it, exactly as it already does for CssLayoutEngineTable's whole-table
                    // relocation pre-check (#149).
                    var pulledHead = BreakBeforeRowIsAvoided(i)
                        ? AvoidRunHead(i, slot, container, cursor, rowSlots, rowTops, estimatedRowHeight)
                        : -1;

                    if (pulledHead >= 0)
                    {
                        // §4.4: the break before this row is avoided, so it falls before the run's head.
                        slot = await TakeBreakBeforeRun(g, container, cursor, slot, pulledHead, i, rowPlacements[pulledHead]);
                        i = pulledHead - 1;
                        continue;
                    }

                    PreRegisterPageNameTransition(container, row, slot + 1);
                    slot = await TakeBreakBeforeRow(g, container, cursor, slot);
                }

                // Layout body row. Only the row a continuation re-enters can hold a cell whose own flow
                // resumes, so only that row owes the repeated header the room it took - while every row
                // owes the repeated footer the room it holds at the foot of the band.
                var placement = cursor.BeginRow();
                var rowTop = cursor.CurrentY;

                await LayoutBodyRowInsideTheRepeatedGroups(
                    g, row, startX, cursor, slot,
                    headerRoom: i == ResumeRowIndex ? resumedHeaderRoom : 0,
                    footerRoom: repeatedFooterRoom);

                // The first row has no break point before it that leaves the head behind: where it does not fit
                // under the head, the whole table moves and the head is laid out again.
                if (!movedForTheFirstRow
                    && FirstRowMovesTheTable(i, container, cursor, slot, pageHeight))
                {
                    movedForTheFirstRow = true;
                    var extent = cursor.MaxBottom - _tableBox.Location.Y;

                    RetractTheRow(container!, cursor, row, placement);

                    if (HeaderIsDetached && _headerBox != null)
                    {
                        // The abandoned header: its proxy, and the instance paint reads.
                        foreach (var proxy in _tableBox.Boxes.OfType<CssProxyBox>().ToList())
                            _tableBox.Boxes.Remove(proxy);
                        container!.ClearCapturedInstances(_tableBox, slot);
                    }

                    startY = MoveTheTableToTheNextPage(
                        container!, cursor, slot,
                        Grid(container!).PageBandHeightOf(slot) - RepeatedFooterHeight, extent);
                    cursor.MaxBottom = startY;

                    if (HeaderIsDetached && _headerBox != null)
                        await PlaceTheTableHeader(g, container, cursor);

                    i = -1;
                    continue;
                }

                // The question the estimate could only guess at, now that the row has been placed and its
                // real bottom is readable: did it cross out of the band it began in? Where it did, the
                // break belongs before it (§4.3), so the placement is taken back and the row is placed
                // again on the other side of it. At most one correction per row, so this cannot loop.
                if (StraddleCorrectionAppliesTo(i, container, cursor, rowTop, slot, pageHeight)
                    || AvoidedBreakCorrectionAppliesTo(i, container, cursor, slot, pageHeight))
                {
                    var measuredHeight = cursor.MaxBottom - rowTop;

                    RetractTheRow(container!, cursor, row, placement);

                    var pulledHead = BreakBeforeRowIsAvoided(i)
                        ? AvoidRunHead(i, slot, container!, cursor, rowSlots, rowTops, measuredHeight)
                        : -1;

                    if (pulledHead >= 0)
                    {
                        slot = await TakeBreakBeforeRun(g, container!, cursor, slot, pulledHead, i, rowPlacements[pulledHead]);
                        i = pulledHead - 1;
                        continue;
                    }

                    slot = await TakeBreakBeforeRow(g, container!, cursor, slot);

                    // What a later pull of this row would retract back to: the new band's, not the old one's.
                    placement = cursor.BeginRow();

                    // The slice below measures the row from its top, and a stale one makes a moved row look as if it spans the band it left.
                    rowTop = cursor.CurrentY;

                    // Re-clears FinishedCells, which the retracted placement filled in. The footer's room is
                    // owed again, and against the *new* slot: this row is being placed in the band the
                    // break just opened. The header's is not - this arm never runs at ResumeRowIndex.
                    cursor.RowIndex = i;
                    await LayoutBodyRowInsideTheRepeatedGroups(
                        g, row, startX, cursor, slot, headerRoom: 0, footerRoom: repeatedFooterRoom);
                }

                // A row no band could hold was left where it is (§4.3), so it overflows into bands this
                // table also spans - and §6.2 owes the groups it repeats their room on every one of them.
                // The only way to pay that is to slice the row's own graphical representation, which is
                // §4.3's last rung in as many words. Stated after the correction, because a row the
                // correction moved fits the band it was moved to and has nothing to slice.
                var rowBottom = cursor.MaxBottom;
                var slicedRowBottom = SliceARowAcrossTheBandsItOverflows(container, row, cursor, rowTop);
                StateTheRestOfTheCellsHeldToTheirFirstBand(container, cursor, rowTop, rowBottom, slicedRowBottom);

                rowSlots[i] = slot;
                rowTops[i] = rowTop;
                rowPlacements[i] = placement;

                cursor.CurrentY = cursor.MaxBottom + VerticalSpacingAt(HeaderRowCountInGrid + i + 1);

                row.Location = RowOriginFromCells(row);
                AssignRowActualBounds(row, cursor.MaxBottom, slicedRowBottom);

                // A cell of this row ran out of fragmentainer before it ran out of content, so the rows
                // after it belong to the fragmentainer this table resumes in - laying them out here would
                // place them above content that has not been placed yet. The row itself stays: its
                // finished cells are complete and its unfinished ones continue, which is what
                // css-tables-3 §6.1 asks of a fragmented row.
                //
                // Reachable from markup exactly once in the suite today, and there the row is the last
                // one, so nothing is skipped. What makes the table resumable from outside is publishing
                // the record below as this box's PendingBreakToken, which this step deliberately does not
                // do - see CssBox.TableContinuation.
                if (cursor.Stopped)
                {
                    placedRows = i + 1;
                    bandTheStopLeaves = slot;
                    break;
                }
            }

            // Step 5a: a pass that ran out of fragmentainer *inside a cell* still owes the band it is
            // leaving the footer that band repeats. Neither of the two sites that write one reaches it -
            // the per-row break block only runs where the loop goes on to place another row, and step 5's
            // closing footer belongs under the table's last row, which this pass has not reached.
            // css-tables-3 §6.2 asks for the footer at the foot of every page the table covers, and a page
            // a mid-cell continuation leaves is one of them (#493). A third case rather than a relaxation
            // of either gate: both are load-bearing, and what makes this one different is that its footer
            // closes a *page* rather than the table.
            //
            // The paginated guard is not decorative: CalculateFooterPositionAtPageBottom hands back
            // currentY unchanged for an unpaginated container, which is exactly the mid-table position
            // step 5's gate exists to prevent.
            if (bandTheStopLeaves is { } leaving && container != null
                && pageHeight < double.MaxValue - 1
                && _footerRepeats && _footerHeight > 0)
            {
                var pageFooterProxy = CreateFooterProxy(
                    CalculateFooterPositionAtPageBottom(container, cursor.CurrentY, leaving));

                if (pageFooterProxy != null)
                {
                    await pageFooterProxy.PerformLayout(g);
                    RecordRepeatingGroupFragmentInstance(container, pageFooterProxy, leaving);

                    // Same record, and for the same reason, as TakeBreakBeforeRow's: this is where the
                    // table's slice on that page ends, and FragmentPainter clips the table's bottom border
                    // to it. Without the entry the border is drawn above the footer just placed under it.
                    //
                    // Deliberately inside the footer arm. Writing it for every stopping pass would tell
                    // CssBox.PaginatedItsOwnContentWithoutBreaking that every mid-cell-continuing table
                    // fragmented, which is a far wider change than this one.
                    _tableBox.PageBreakBottoms ??= [];
                    _tableBox.PageBreakBottoms[leaving] = pageFooterProxy.ActualBottom;

                    GrowMaxRightFor(cursor, pageFooterProxy);
                }
            }

            // Step 5b: css-tables-3 §6.2 repeats the groups on every page the table *spans*, and the three
            // sites above are all keyed to a break being *taken* - so a band the table merely covers, with
            // no break falling on it, got neither. That is a row overflowing through a whole band, and the
            // strips SliceARowAcrossTheBandsItOverflows states are what leave the room to put them in.
            await RepeatTheGroupsOnEveryBandTheTableSpans(g, container, cursor);

            // Step 5: Create final footer proxy. Not on a pass that stopped: the closing footer sits
            // under the table's last row, and a pass that has not reached the last row would put it in
            // the middle of the table on the page it is leaving. The footer for that page is step 5a's
            // above - which is a different footer, closing that page rather than the table - or the
            // per-row break block's, and the pass that finishes the table writes this one.
            //
            // Keyed to the footer being detached rather than to it repeating: this footer closes the
            // *table*, so it is drawn under the last row whether or not §6.2 let it repeat - the same way
            // the header block above still draws a non-repeating <thead> once at the table's top.
            if (!cursor.Stopped && FooterIsDetached)
            {
                await MoveTheClosingFooterOffABoundaryItWouldStraddle(g, container, cursor);

                var finalFooterProxy = CreateFooterProxy(cursor.CurrentY);
                if (finalFooterProxy != null)
                {
                    await finalFooterProxy.PerformLayout(g);
                    RecordRepeatingGroupFragmentInstance(container, finalFooterProxy, cursor.SlotIndex);
                    cursor.CurrentY += _footerHeight + VerticalSpacingAt(_grid?.RowCount ?? 0);

                    // cursor.MaxBottom is the row-axis tracker (physical X for a vertical table) - the
                    // proxy's own row-axis far edge is ActualRight there, ActualBottom otherwise. Found
                    // reading ActualBottom unconditionally: a vertical table with a non-empty <tfoot> had
                    // its own final row-axis extent computed without the footer's own extent folded in at
                    // all, leaving the footer positioned entirely outside the table's own settled bounds.
                    cursor.MaxBottom = Math.Max(cursor.MaxBottom, _isVertical ? finalFooterProxy.ActualRight : finalFooterProxy.ActualBottom);
                    GrowMaxRightFor(cursor, finalFooterProxy);
                }
            }

            // Step 6: Set row-group (<tbody>) box dimensions. Unlike <thead>/<tfoot> (always
            // explicitly positioned above via _headerBox/_footerBox, since any <thead>/<tfoot>
            // present is unconditionally treated as repeatable), a <tbody>'s own rows are flattened
            // straight into _bodyRows by AssignBoxKinds and laid out directly - the <tbody> box
            // itself is never otherwise touched, leaving its Location/ActualRight/ActualBottom at
            // their unset defaults (an empty/degenerate Bounds). That's harmless for layout itself
            // (nothing sizes against a row-group's own box), but CssBox.Paint's visibility-culling
            // optimization intersects a Rectangles.Count==0 box's own Bounds against the current
            // clip whenever the document has no floated/absolute/fixed content anywhere - a <tbody>
            // with a never-set (0,0,0,0) Bounds fails that intersection and gets silently culled
            // along with its entire row/cell subtree, even though every row/cell inside it has a
            // perfectly valid, already-computed position. Give every row-group box a real bounding
            // rect spanning its own row children so it participates in that check correctly.
            SetRowGroupBoxDimensions(placedRows);
            SetColumnBoxDimensions();

            // Step 7: Set final table dimensions. cursor.MaxRight tracks the column axis (physical Y for
            // a vertical table, per its own tracking in LayoutBodyRow), so it settles ActualBottom there
            // instead of ActualRight - the column-axis twin of the row-axis settling below.
            //
            //
            // Settled from the cursor alone. This used to be floored at the box's own
            // ActualWidth/ActualHeight, but nothing sets those before this point in a pass, so they
            // only ever held the *previous* layout's settled extent, trailing edge included. Whenever
            // the same tree was laid out again (PdfGenerator's measure pass then its final pass), that
            // stale extent won and had the trailing edge added on top, growing the table by one
            // inline-end border + spacing slot per re-layout (issue #1267). Not GetWidthSum() either:
            // it counts spacing for trailing <col>-only columns no cell reaches, which browsers leave out.
            // cursor.MaxRight only tracks cells, columns and spacing - it never advances past the
            // table's own trailing border or padding (both outside the grid), so this closes the gap
            // with the same two terms GetWidthSum's own trailing edge adds (TableInlinePaddingEnd is
            // zero under collapse, where the style itself is zeroed).
            var trailingInlineEdge = HorizontalSpacingAt(_columnCount) + TableInlineBorderEnd + TableInlinePaddingEnd;
            // A table with no columns at all has no cell for the cursor to have advanced past, so
            // cursor.MaxRight is still exactly where the row loop started - GetWidthSum() is the one
            // exception to the "not GetWidthSum()" rule just above, because _columnCount == 0 is
            // exactly the case its own guard (see GetWidthSum's remarks) excludes the rejected
            // trailing-<col>-only-columns behavior from.
            var columnAxisFarEdge = _columnCount == 0
                ? Math.Max(cursor.MaxRight + trailingInlineEdge,
                    (_isVertical ? _tableBox.Location.Y : _tableBox.Location.X) + GetWidthSum())
                : cursor.MaxRight + trailingInlineEdge;
            if (_isVertical)
            {
                _tableBox.ActualBottom = columnAxisFarEdge;
            }
            else
            {
                _tableBox.ActualRight = columnAxisFarEdge;
            }

            // Computed ahead of ActualBottom rather than only assigned to TableContinuation below,
            // because a bottom caption's placement depends on it: the caption belongs after the
            // table's very last row, never stitched into the middle of a table still spanning
            // fragmentainers, so it may only be laid out on the pass that finishes the row loop.
            var tableContinuation = cursor.Continuation(_tableBox);
            // cursor.MaxBottom/startY are already row-axis (physical X for a vertical table, per their
            // own tracking above) - only the final assignment target and the border-width term below need
            // the axis swap.
            var contentBottom = Math.Max(cursor.MaxBottom, startY) + VerticalSpacingAt(_grid?.RowCount ?? 0);

            // CSS 2.1 §17.4: the row grid's own border-box bottom - where FinalizeGridDecorationBoxGeometry
            // sizes the grid's own paint rect to (issue #721) - sits here, before any bottom caption is
            // added below it. A bottom caption is positioned from this edge (flush beneath the grid's own
            // border, mirroring the top caption's own flush-above positioning in LayoutCells) rather than
            // from the bare contentBottom a caption used to start from, which put the caption where the
            // grid's own border still had to be drawn beneath it. contentBottom's own startY already
            // folded the row-axis-start padding in once (via ClientLeft/ClientTop, generically) - this
            // closes the box with the row-axis-end padding (zero under collapse), the row-axis twin of
            // TableInlinePaddingEnd above.
            var gridBorderBoxBottom = contentBottom + TableRowAxisBorderEnd + TableRowAxisPaddingEnd;

            // The row grid's own natural (content-driven) far edge, captured here rather than re-derived
            // from border/padding/spacing arithmetic a second time - read by TryComputeRowHeightRedistribution
            // once this pass returns, in the same row-axis/border-box basis GetBoxHeight's own resolved
            // table height already uses, so the two compare directly. Deliberately taken BEFORE any bottom
            // caption adjustment below: a caption belongs after the table's real content, not inflated by
            // its own explicit height, so redistribution (which only ever grows rows, never captions) must
            // compare against the grid alone.
            _naturalGridFarEdge = gridBorderBoxBottom;

            if (tableContinuation is null && _bottomCaptions.Count > 0)
            {
                // The caption's own returned position (its own far row-axis edge plus its own trailing
                // margin) already includes the grid's own row-axis-end border width once, via
                // gridBorderBoxBottom above - adding it again below would double-count it, extending
                // _tableBox's combined extent (and so a following sibling's position) past the caption's
                // own visible far edge by one border width. gridBorderBoxBottom is already a row-axis
                // scalar (see its own remark above), so it's exactly LayoutCaptionGroup's rowAxisCursor -
                // no further axis conversion needed for that argument.
                var columnAxisStart = _isVertical ? _tableBox.Location.Y : _tableBox.Location.X;
                var bottomCaptionStart = columnAxisStart;
                var bottomCaptionExtent = GetWidthSum();
                if (_isVertical && _firstSliceEnd is not null)
                {
                    // Cut along the column axis, a bottom caption belongs to the last slice alone.
                    bottomCaptionStart = _lastSliceStart;
                    bottomCaptionExtent = columnAxisStart + bottomCaptionExtent + _lastSliceDelta - _lastSliceStart;
                }

                contentBottom = await LayoutCaptionGroup(g, _bottomCaptions, bottomCaptionStart, gridBorderBoxBottom, bottomCaptionExtent);

                // Row-axis-max edge (see ReflectRowAxisForVerticalRl, which reads _tableBox.ActualRight
                // as exactly that for a vertical table) vs. the ordinary horizontal-tb row axis
                // (ActualBottom). The vertical table's own column-axis extent (ActualBottom there) was
                // already settled above, at Step 7's first dimension arm, and a bottom caption never
                // changes the column axis, so it is deliberately left alone here.
                if (_isVertical) _tableBox.ActualRight = contentBottom;
                else _tableBox.ActualBottom = contentBottom;
            }
            else if (_isVertical)
            {
                _tableBox.ActualRight = gridBorderBoxBottom;
            }
            else
            {
                _tableBox.ActualBottom = gridBorderBoxBottom;
            }

            // vertical-rl's rows actually grow from the physical-max (right) edge, not the physical-min
            // (left) edge every row/cell above was just placed against (see the axis-mapping fields' own
            // remarks on why this pass, rather than solving it during placement, is the correct fix) - now
            // that the table's own final row-axis bounds are settled (_tableBox.ActualRight above), mirror
            // every row's (and its cells', and their content's) row-axis position within them, then
            // recompute each row-group's bounding box from the rows' new positions - SetRowGroupBoxDimensions
            // above ran before the reflection and so captured each row-group's pre-reflection bounds.
            //
            // Captions and header/footer proxies share the exact same "grow forward from the row-axis-min
            // edge, mirror once the table's own final row-axis bounds are known" chicken-and-egg problem
            // rows have, and are laid out the same way (LayoutCaptionGroup; CreateHeaderProxy/
            // CreateFooterProxy), so they join the same sweep rather than getting a second reflection
            // formula. A header/footer's own PAINTED content is reflected through its proxy (OffsetLeft is
            // a real subtree translation, and CssProxyBox.OnTranslated keeps its own captured paint
            // snapshot in sync with exactly this uniform, group-wide shift - see #437) - but
            // _headerBox/_footerBox's own detached row objects join the sweep too, even though nothing
            // paints them directly, because GetGridLineY/GetGridLineX (collapsed-border geometry) read
            // them straight off TableGrid.RowAt/CellAt, not off the proxy's own snapshot. Left unreflected,
            // a border segment whose row-axis span touches the header/footer-adjacent grid line read the
            // detached header's still-forward-grown (pre-mirror) position against the body's
            // already-mirrored one - two coordinate spaces with no relationship to each other, producing a
            // degenerate or wildly wrong span (found by rendering a real header+collapsed-border+rowspan
            // vertical-rl table and looking at the result, not by a token/count assertion - this repo's own
            // stated pitfall for exactly this class of bug).
            //
            // A group with two or more rows needs more than that one uniform shift: ReflectRowAxisForVerticalRl
            // itself now also reverses each such group's own internal row order (issue #784), applying the
            // extra per-row residual to both the detached rows above AND directly into the proxy's own
            // captured snapshot (OnTranslated's uniform shift alone cannot express two rows moving by
            // different amounts) - see that method's own remarks for the full reasoning.
            //
            // FinalizeGridDecorationBoxGeometry (below, not before this block) deliberately runs after the
            // reflection: it reads the top caption's own final ActualRight/ActualMarginRight to place the
            // decoration box's row-axis-start edge, and pre-reflection that value is still the caption's
            // forward-grown (near the table's physical-min edge) position, not its final vertical-rl one.
            if (_isVertical && _rowAxisStartIsAtMax)
            {
                IEnumerable<CssBox> boxesToReflect = _topCaptions
                    .Concat(_bodyRows.Take(placedRows))
                    .Concat(_bottomCaptions)
                    .Concat(_tableBox.Boxes.OfType<CssProxyBox>());
                if (_headerBox is not null) boxesToReflect = boxesToReflect.Append(_headerBox);
                if (_footerBox is not null) boxesToReflect = boxesToReflect.Append(_footerBox);
                ReflectRowAxisForVerticalRl(_tableBox, boxesToReflect);
                SetRowGroupBoxDimensions(placedRows);
            }

            _gridBorderBoxBottom = gridBorderBoxBottom;
            FinalizeGridDecorationBoxGeometry(gridBorderBoxBottom);

            // Publish where the row loop stopped, as a copy of the cursor's own state rather than the
            // cursor: a caller that kept one alive past this point would otherwise mutate what it has
            // already handed out. Null when the loop reached the end of the body rows.
            //
            // Published twice, on purpose. TableContinuation is the engine's own channel and the one a
            // later run of *this* engine reads back. PendingBreakToken is what says "I did not finish" to
            // everything else at once - CssBox.PerformLayoutImp returns early on it,
            // PublishBreakToTheContextRoot hands it to the fragmentation context, and the parent's child
            // loop stops and wraps it into a link naming this table - which is the whole of how a second
            // fragmentainer pass is opened for the rows after the stop (issue #464). The engine cannot use
            // one field for both: BeginLayoutPass clears PendingBreakToken at the top of the table's next
            // layout, and the record has to survive that in order to be handed back to the run that
            // continues it.
            _tableBox.TableContinuation = tableContinuation;

            if (_tableBox.TableContinuation is { } stopped)
            {
                // A break inside a row, which PageBreakBottoms does not say: see CssBox.TableBrokeInsideARow.
                // Not one inside the first body row: nothing of the table is left above it on the page it
                // leaves, so the table did not fragment - it can still be moved whole, as the mover does.
                if (placedRows > 1) _tableBox.TableBrokeInsideARow = true;
                _tableBox.SetPendingBreakToken(stopped);
            }

            // What the pre-checks above decide from EstimateRowHeight - a one-line-of-text heuristic
            // that can grossly undershoot a row whose cells hold tall block content - only real layout
            // can settle. When the estimate misses, the laid-out table straddles a page boundary with no
            // per-row break recorded and would paint sliced across two pages. Correcting that is a
            // question about a box that has finished laying out and knows its own height, which is what
            // CssBox.PerformLayoutEpilogue's §4.3 mover already asks of every other such box: this table
            // recorded no break inside itself, so it did not fragment, and a box that did not fragment
            // is moved whole or left alone. The engine states the fact (PageBreakBottoms) and the
            // epilogue takes the decision - see CssBox.PaginatedItsOwnContentWithoutBreaking.

            // Real per-column pagination (issue #783), for a vertical table only. Run last, once every
            // row's real geometry (including the vertical-rl reflection above) has settled - see the
            // method's own remarks for why this is a relocation pass over already-correct geometry rather
            // than a change to the row loop itself.
            RelocateColumnsAcrossPageBoundaries(placedRows);
        }

        /// <summary>
        /// Relocates whole columns of a vertical table across page boundaries wherever one falls between
        /// them - issue #783's first-cut real per-column pagination, for every vertical table but one that is a
        /// flex/grid item (see <see cref="MonolithicContent.HasColumnPaginationExcludedFeature"/>).
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Why a relocation pass over already-laid-out geometry, not an interleaved column-major layout
        /// loop.</b> A vertical table's own column axis (physical Y) is genuinely paginable - unlike the
        /// row axis, physical Y is the page's own real fragmentation axis - but a *row*'s own row-axis
        /// extent still cannot be known without laying out that row's cells across every column at once
        /// (there is no per-row equivalent of <c>_columnWidths[]</c>'s own CSS-hint-driven precomputation).
        /// Interleaving column-by-column layout with page-by-page pagination would need every row's
        /// content fragmented across the very columns pagination is trying to place independently - a
        /// two-pass architecture (measure every row unpaginated, *then* paginate) genuinely more than this
        /// first cut needs. This method instead runs once, after the table's own ordinary (still-forward-
        /// grown, unpaginated) row loop has already settled every cell's real geometry: a column's own
        /// extent is entirely fixed by <c>_columnWidths[]</c> (<see cref="CellInlineSize"/>'s "cell height
        /// is the column-sizing hint" mechanism) - identical for every row's cell in that column, by
        /// construction (<c>cell.ActualBottom = cell.Location.Y + width</c> in <see cref="LayoutBodyRow"/>,
        /// <c>width</c> read straight from <c>_columnWidths[]</c>, never from that cell's own content) - so
        /// relocating a column onto a later page is a pure subtree translation
        /// (<see cref="CssBox.OffsetTop(double)"/>) of every row's cell in it, the same mover pattern
        /// already used throughout this engine (e.g. <see cref="ReflectRowAxisForVerticalRl"/>), not a new
        /// layout pass with its own continuation/resumption machinery.
        /// </para>
        /// <para>
        /// <b>Plan, then commit - never partially relocate.</b> The loop below first walks every column
        /// computing where it would land (<c>plannedDeltas</c>) and which page breaks that requires
        /// (<c>pageBreaks</c>), mutating nothing. Only if that succeeds for every column does a second loop
        /// apply the planned shifts. A single column whose own fixed extent exceeds even a fresh page's
        /// whole band cannot be helped by any relocation - discovered partway through, that would leave
        /// earlier columns already translated with no undo - so the whole pass bails out, unmodified, the
        /// instant that is found, deferring to <see cref="MonolithicContent.IsUnresumableVerticalTable"/>'s
        /// own existing "move the whole table" fallback for that one remaining sub-case. The same bail-out
        /// covers the table's own first column not fitting where the table currently starts: that is not a
        /// column-relocation question (nothing has been placed on this page yet for a relocation to
        /// preserve), so the ordinary whole-table mover already answers it correctly on its own.
        /// </para>
        /// <para>
        /// <b>No new "did this fragment" fact is needed.</b> Whether this pass found anything to relocate
        /// is answered exactly the way an ordinary <c>horizontal-tb</c> table's own row-break decision
        /// already is - <see cref="CssBox.PaginatedItsOwnContentWithoutBreaking"/> reading
        /// <see cref="CssBox.PageBreakBottoms"/> as a post-layout fact. This method states that same fact:
        /// every entry records the absolute Y the table's own slice on that page ends at, which
        /// <see cref="Paint.FragmentPainter"/> already reads to clip the table's own bottom border there.
        /// Finding nothing to relocate, or bailing out entirely, simply leaves it unset, and the table
        /// falls through to exactly today's monolithic move-whole behavior with no special-casing needed
        /// here for either outcome.
        /// </para>
        /// </remarks>
        /// <param name="placedRows">
        /// how many of <see cref="_bodyRows"/> this pass actually placed - every one of them, since a
        /// vertical table's own row loop never stops mid-table (its <c>pageHeight</c> override routes it
        /// through the unpaginated fallback path), but named to match <see cref="ReflectRowAxisForVerticalRl"/>'s
        /// own caller rather than assumed.
        /// </param>
        private void RelocateColumnsAcrossPageBoundaries(int placedRows)
        {
            if (!_isVertical || _bodyRows.Count == 0 || placedRows == 0) return;

            // A continuation pass resumes only the still-open cell content of a row already placed by an
            // earlier pass - row 0's geometry (this method's own reference for every column's position) is
            // not fresh here, and may already reflect an earlier pass's own relocation. Recomputing deltas
            // from it a second time has no established invariant behind it, so this pass simply defers to
            // whatever the fresh pass that placed row 0 already decided.
            if (_continuesAPreviousPass) return;

            var container = _tableBox.HtmlContainer;
            if (container is not { HasRealPageGrid: true }) return;

            if (MonolithicContent.HasColumnPaginationExcludedFeature(_tableBox)) return;

            if (placedRows != _bodyRows.Count) return;

            if (CollectGridCells() is not { } cells) return;

            var (groupOfColumn, groupRanges) = GroupColumnsThatTravelTogether(cells);

            // Each unit's extent along the column axis is the span of the cells in it.
            var groupTop = Enumerable.Repeat(double.PositiveInfinity, groupRanges.Count).ToArray();
            var groupBottom = Enumerable.Repeat(double.NegativeInfinity, groupRanges.Count).ToArray();
            foreach (var (cell, column, _) in cells)
            {
                var group = groupOfColumn[column];
                groupTop[group] = Math.Min(groupTop[group], cell.Location.Y);
                groupBottom[group] = Math.Max(groupBottom[group], cell.ActualBottom);
            }

            if (PlanColumnSlices(container, groupTop, groupBottom) is not { } plan) return;

            var plannedDeltas = plan.Deltas;
            var pageBreaks = plan.Breaks;
            var currentSlot = plan.LastSlot;

            if (pageBreaks.Count == 0) return;

            // A caption was sized against the slices PlanCaptionSlices planned before any row existed. A
            // table whose real geometry now plans differently would leave it spanning the wrong stretch,
            // so it stays whole instead.
            if (_captionBoxes.Count > 0 && _plannedSliceBreaks != pageBreaks.Count) return;

            // The header and footer are drawn from their proxy's snapshot of the group, taken before this
            // pass ran, so a cell that moves in a header or footer row has to move there as well.
            var groupProxies = _tableBox.Boxes.OfType<CssProxyBox>().ToList();
            var movedGroupRows = new HashSet<CssBox>();

            foreach (var (cell, column, _) in cells)
            {
                var delta = plannedDeltas[groupOfColumn[column]];
                if (delta == 0) continue;

                cell.OffsetTop(delta);

                if (cell.ParentBox is not { } row || row.ParentBox is not { } rowGroup) continue;
                if (!ReferenceEquals(rowGroup, _headerBox) && !ReferenceEquals(rowGroup, _footerBox)) continue;

                movedGroupRows.Add(row);
                foreach (var proxy in groupProxies)
                {
                    if (ReferenceEquals(proxy.SourceBox, rowGroup))
                        proxy.SourceGeometry?.TranslateSubtreeOf(cell, 0, delta);
                }
            }

            // OffsetTop keeps every relocated cell's own ActualBottom in sync (a computed property), but
            // the table's own column-axis extent, and each row's, were both settled by Step 7/
            // SetRowGroupBoxDimensions before this pass ran and are real, stored fields - left alone they
            // still name the pre-relocation extent, understating how far the table's content now actually
            // reaches. That is not just a cosmetic gap: a following sibling is positioned from
            // _tableBox.ActualBottom (CssBox's own in-flow placement), so a stale value lands the next box
            // on top of the relocated column(s) rather than after them. plannedDeltas is monotonically
            // non-decreasing in the unit index (appliedDelta only ever grows), and every unit's own
            // pre-relocation extent ends further along the axis than the one before it - so the last unit
            // always carries both the largest delta and the table's true final column-axis edge, making
            // the delta of the last unit exactly what _tableBox's own trailing border/spacing epilogue
            // (added after the last column's content at Step 7) needs to shift by too. Each row is
            // recomputed from its own (now-relocated) cells instead, the same way AssignRowActualBounds
            // already does for the row loop itself, rather than assumed to share the table's one delta -
            // cheap, and it costs nothing to be exact rather than lean on the same derivation twice.
            var lastDelta = plannedDeltas[Array.FindLastIndex(groupTop, double.IsFinite)];
            _tableBox.ActualBottom += lastDelta;

            foreach (var row in _bodyRows)
            {
                row.ActualBottom = BottomOfCells(row);
            }

            SetRowGroupBoxDimensions(placedRows);
            RefreshRepeatedGroupExtents(movedGroupRows, groupProxies);
            SetColumnBoxDimensions();

            // A header or footer spans the table's whole column axis, so every page the table now covers
            // holds a part of it - the cells of the columns that moved there. It was recorded for the
            // page the table began on only, and the cells it holds on a later page would be emitted
            // outside that page's band, so each later page gets its own instance of the same snapshot.
            var firstSlot = pageBreaks[0].Slot;
            foreach (var proxy in groupProxies)
            {
                for (var slot = firstSlot + 1; slot <= currentSlot; slot++)
                {
                    RecordRepeatingGroupFragmentInstance(container, proxy, slot);
                }
            }

            _tableBox.PageBreakBottoms ??= [];
            foreach (var (slot, bottom, _) in pageBreaks)
            {
                _tableBox.PageBreakBottoms[slot] = bottom;
            }

            // Where the table's columns stop on one page and resume on the next, for the collapsed
            // borders (built after this pass, from the relocated cells) to be cut at.
            _columnBreakGaps = [];
            foreach (var (slot, bottom, _) in pageBreaks)
            {
                _columnBreakGaps.Add((bottom, Grid(container).PageTopOf(slot + 1)));
            }

            // The decoration box of a captioned table was sized before the table grew by the relocation.
            FinalizeGridDecorationBoxGeometry(_gridBorderBoxBottom);
        }

        /// <summary>
        /// Every real cell of the grid - header, body and footer rows alike - with the column it starts
        /// in and the number of columns it spans. A cell is read by that and not by its position among
        /// its row's boxes: a row can hold fewer cells than there are columns (a ragged row, or a rowspan
        /// cell from an earlier row standing in for its slot with a placeholder), and a cell can span
        /// several columns. Null when the grid holds no cell, or holds a row group folded into the body
        /// (a second <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c>) whose rows are not table rows.
        /// </summary>
        private List<(CssBox Cell, int Column, int Span)>? CollectGridCells()
        {
            var cells = new List<(CssBox Cell, int Column, int Span)>();
            foreach (var row in _allRows)
            {
                if (row.DerivedStyle.ActualDisplay != Keywords.TableRow) return null;

                foreach (var cell in row.Boxes)
                {
                    if (cell is CssSpacingBox) continue;

                    cells.Add((cell, GetCellRealColumnIndex(cell), Math.Max(1, ColSpanOf(cell))));
                }
            }

            return cells.Count == 0 ? null : cells;
        }

        /// <summary>
        /// A cell spanning columns is one box: it cannot be cut by a page boundary falling between the
        /// columns it spans, so those columns travel together. Spans that overlap chain into one unit.
        /// </summary>
        private static (int[] GroupOfColumn, List<(int Start, int End)> Ranges) GroupColumnsThatTravelTogether(
            List<(CssBox Cell, int Column, int Span)> cells)
        {
            var columnCount = cells.Max(c => c.Column + c.Span);

            var reach = new int[columnCount];
            foreach (var (_, column, span) in cells)
            {
                reach[column] = Math.Max(reach[column], column + span);
            }

            var groupOfColumn = new int[columnCount];
            var groupRanges = new List<(int Start, int End)>();
            for (var column = 0; column < columnCount;)
            {
                var end = column + 1;
                for (var k = column; k < end; k++)
                {
                    end = Math.Max(end, reach[k]);
                }

                for (var k = column; k < end; k++)
                {
                    groupOfColumn[k] = groupRanges.Count;
                }

                groupRanges.Add((column, end));
                column = end;
            }

            return (groupOfColumn, groupRanges);
        }

        /// <summary>Where the columns go: how far each unit moves, and the page breaks that takes.</summary>
        /// <param name="Deltas">How far each unit moves along the column axis.</param>
        /// <param name="Breaks">One entry per break: the slot it ends, where that slice ends, the first unit after it.</param>
        /// <param name="SliceDeltas">How far the columns of each slice move (one more than there are breaks).</param>
        /// <param name="LastSlot">The slot the last column lands in.</param>
        private sealed record ColumnSlicePlan(
            double[] Deltas, List<(int Slot, double Bottom, int Group)> Breaks, double[] SliceDeltas, int LastSlot);

        /// <summary>
        /// Walks the column units in order, working out where each lands - the planning half of
        /// <see cref="RelocateColumnsAcrossPageBoundaries"/>, mutating nothing. Null when no relocation
        /// can help: the first unit does not fit where the table starts (the whole-table mover answers
        /// that), or a unit is taller than a whole fresh page.
        /// </summary>
        private ColumnSlicePlan? PlanColumnSlices(HtmlContainerInt container, double[] groupTop, double[] groupBottom)
        {
            var plannedDeltas = new double[groupTop.Length];
            List<(int Slot, double Bottom, int Group)> pageBreaks = [];
            List<double> sliceDeltas = [0];

            var appliedDelta = 0d;
            var currentSlot = Grid(container).SlotStartingAt(groupTop.Where(double.IsFinite).Min());
            var previousColumnBottom = 0d;
            var firstUnit = true;

            for (var g = 0; g < groupTop.Length; g++)
            {
                // A unit no cell starts in (a column only a <col> declares) has no extent to place.
                if (!double.IsFinite(groupTop[g])) continue;

                var columnTop = groupTop[g] + appliedDelta;
                var columnHeight = groupBottom[g] - groupTop[g];

                if (HtmlContainerInt.FallsPast(columnTop + columnHeight, Grid(container).BandOfSlot(currentSlot)))
                {
                    // The table's own first column doesn't fit where the table currently starts - nothing
                    // has been placed on this page yet for a relocation to preserve, so this is an
                    // ordinary "does the whole box fit here" question. Leave it to the whole-table mover.
                    if (firstUnit) return null;

                    var nextSlot = currentSlot + 1;

                    // No relocation can help a column taller than a whole fresh page.
                    if (columnHeight > Grid(container).PageBandHeightOf(nextSlot)) return null;

                    pageBreaks.Add((currentSlot, previousColumnBottom, g));

                    appliedDelta += Grid(container).PageTopOf(nextSlot) - columnTop;
                    sliceDeltas.Add(appliedDelta);
                    currentSlot = nextSlot;
                    columnTop = Grid(container).PageTopOf(nextSlot);
                }

                firstUnit = false;
                plannedDeltas[g] = appliedDelta;
                previousColumnBottom = columnTop + columnHeight;
            }

            return new ColumnSlicePlan(plannedDeltas, pageBreaks, [.. sliceDeltas], currentSlot);
        }

        /// <summary>
        /// Plans, before any row exists, where a vertical table's columns will break across pages, so
        /// its captions can be sized for the slice they belong to. A caption is a block whose inline axis
        /// is the table's column axis - the very axis the page breaks cut - so it cannot be laid out
        /// across a break; a top caption goes with the first slice, spanning it, and a bottom caption
        /// with the last. Left unset when the table does not paginate by column.
        /// </summary>
        /// <param name="columnAxisStart">where the first column starts along the column axis</param>
        private void PlanCaptionSlices(double columnAxisStart)
        {
            if (_bodyRows.Count == 0 || _columnWidths is not { } widths) return;
            if (_tableBox.HtmlContainer is not { HasRealPageGrid: true } container) return;
            if (MonolithicContent.HasColumnPaginationExcludedFeature(_tableBox)) return;
            if (CollectGridCells() is not { } cells) return;

            var (groupOfColumn, groupRanges) = GroupColumnsThatTravelTogether(cells);
            if (groupOfColumn.Length > widths.Length) return;

            // Where each column starts, the way LayoutBodyRow advances its cursor from cell to cell.
            var columnStart = new double[groupOfColumn.Length + 1];
            columnStart[0] = columnAxisStart;
            for (var c = 0; c < groupOfColumn.Length; c++)
            {
                columnStart[c + 1] = columnStart[c] + widths[c] + (IsColumnCollapsed(c) ? 0 : HorizontalSpacingAt(c + 1));
            }

            var groupTop = Enumerable.Repeat(double.PositiveInfinity, groupRanges.Count).ToArray();
            var groupBottom = Enumerable.Repeat(double.NegativeInfinity, groupRanges.Count).ToArray();
            foreach (var (cell, column, _) in cells)
            {
                var group = groupOfColumn[column];
                groupTop[group] = Math.Min(groupTop[group], columnStart[column]);
                groupBottom[group] = Math.Max(groupBottom[group], columnStart[column] + GetCellWidth(column, cell));
            }

            if (PlanColumnSlices(container, groupTop, groupBottom) is not { Breaks.Count: > 0 } plan) return;

            _firstSliceEnd = plan.Breaks[0].Bottom;
            _lastSliceStart = Grid(container).PageTopOf(plan.LastSlot);
            _lastSliceDelta = plan.SliceDeltas[^1];
            _plannedSliceBreaks = plan.Breaks.Count;
        }

        /// <summary>
        /// Where a vertical table's relocated columns stop on one page (the first value) and resume on the
        /// next (the second), per page break; null when no column was relocated.
        /// </summary>
        private List<(double End, double Start)>? _columnBreakGaps;

        /// <summary>
        /// Gives the collapsed borders of a table whose columns were relocated a page-aware form. The
        /// segments are built from the cells where they now are, so each runs between two cells' edges as
        /// if the table were continuous. A run that crosses a break is cut at it, and a grid line that
        /// falls on the break - the end of one page's last column and the start of the next page's first -
        /// is drawn at both, each page getting the half of the line on its own side.
        /// </summary>
        private void CutCollapsedBordersAtColumnBreaks()
        {
            if (_columnBreakGaps is not { Count: > 0 } gaps) return;

            _tableBox.CollapsedBorderSegments = CutSegmentsAtBreaks(_tableBox.CollapsedBorderSegments, gaps);
            if (_headerBox is not null)
                _headerBox.CollapsedBorderSegments = CutSegmentsAtBreaks(_headerBox.CollapsedBorderSegments, gaps);
            if (_footerBox is not null)
                _footerBox.CollapsedBorderSegments = CutSegmentsAtBreaks(_footerBox.CollapsedBorderSegments, gaps);
        }

        /// <summary>
        /// Gives a horizontal table's collapsed borders a page-aware form. The segments are built in one
        /// continuous document space, so a vertical line would run through the gap a page break leaves
        /// between two rows, and the line that falls on the break (named by the row above it) would be
        /// drawn at the foot of one page only. Each vertical run is cut at the gap, and the horizontal
        /// line on the break is repeated above the row that continues, so every page's rows are boxed.
        /// </summary>
        private void CutCollapsedBordersAtRowBreaks()
        {
            if (_isVertical || _grid is not { } grid || _tableBox.CollapsedBorderSegments is not { Count: > 0 } segments) return;

            var firstRow = _headerBox != null ? HeaderRowCountInGrid : 0;
            var lastRow = grid.RowCount - (_footerBox != null ? FooterRowCountInGrid : 0);

            const double tolerance = 0.5;
            List<(double End, double Start)>? gaps = null;
            for (var row = firstRow; row + 1 < lastRow; row++)
            {
                var above = grid.RowAt(row);
                var below = grid.RowAt(row + 1);
                if (above is null || below is null) continue;

                var end = RowAxisFarEdge(above);
                var start = RowAxisNearEdge(below);
                if (start - end > tolerance) (gaps ??= []).Add((end, start));
            }

            if (gaps is null) return;

            // The header's own boundary line is emitted per page already, so only a table with no repeated
            // header needs the line on the break repeated.
            var repeatLine = _headerBox == null;
            var result = new List<CollapsedBorderSegment>(segments.Count + gaps.Count);

            foreach (var segment in segments)
            {
                var rect = segment.Rect;

                if (segment.IsHorizontal)
                {
                    result.Add(segment);
                    if (!repeatLine) continue;

                    var center = rect.Y + rect.Height / 2;
                    foreach (var (end, start) in gaps)
                    {
                        if (Math.Abs(center - end) > tolerance) continue;
                        result.Add(segment with { Rect = new Rect(rect.X, rect.Y + (start - end), rect.Width, rect.Height) });
                    }

                    continue;
                }

                var spans = new List<(double Top, double Bottom)> { (rect.Y, rect.Y + rect.Height) };
                foreach (var (end, start) in gaps)
                {
                    var next = new List<(double Top, double Bottom)>(spans.Count + 1);
                    foreach (var (top, bottom) in spans)
                    {
                        if (top < end) next.Add((top, Math.Min(bottom, end)));
                        if (bottom > start) next.Add((Math.Max(top, start), bottom));
                    }

                    spans = next;
                }

                foreach (var (top, bottom) in spans)
                {
                    if (bottom - top <= 0) continue;
                    result.Add(segment with { Rect = new Rect(rect.X, top, rect.Width, bottom - top) });
                }
            }

            _tableBox.CollapsedBorderSegments = result;
        }

        private static List<CollapsedBorderSegment>? CutSegmentsAtBreaks(
            List<CollapsedBorderSegment>? segments, List<(double End, double Start)> gaps)
        {
            if (segments is null) return null;

            const double tolerance = 0.5;
            var result = new List<CollapsedBorderSegment>(segments.Count + gaps.Count);

            foreach (var segment in segments)
            {
                var rect = segment.Rect;
                var pieces = new List<(double Top, double Bottom)> { (rect.Y, rect.Y + rect.Height) };

                // A grid line running across the column axis, sitting on a break: it belongs to both
                // pages' edges, and only one of the two was named by the cell that supplied its position.
                if (segment.IsHorizontal)
                {
                    var center = rect.Y + rect.Height / 2;
                    var half = rect.Height / 2;

                    foreach (var (end, start) in gaps)
                    {
                        if (Math.Abs(center - end) <= tolerance)
                            pieces.Add((start, start + half));
                        else if (Math.Abs(center - start) <= tolerance)
                            pieces.Add((end - half, end));
                    }
                }

                foreach (var (top, bottom) in pieces)
                {
                    var spans = new List<(double Top, double Bottom)> { (top, bottom) };

                    foreach (var (end, start) in gaps)
                    {
                        var next = new List<(double Top, double Bottom)>(spans.Count + 1);
                        foreach (var (spanTop, spanBottom) in spans)
                        {
                            if (spanTop < end) next.Add((spanTop, Math.Min(spanBottom, end)));
                            if (spanBottom > start) next.Add((Math.Max(spanTop, start), spanBottom));
                        }

                        spans = next;
                    }

                    foreach (var (spanTop, spanBottom) in spans)
                    {
                        if (spanBottom - spanTop <= 0) continue;
                        result.Add(segment with { Rect = new Rect(rect.X, spanTop, rect.Width, spanBottom - spanTop) });
                    }
                }
            }

            return result;
        }

        /// <summary>The far column-axis edge of <paramref name="row"/>'s real cells, or its own origin when it has none.</summary>
        private static double BottomOfCells(CssBox row)
        {
            var bottom = row.Location.Y;
            foreach (var cell in row.Boxes)
            {
                if (cell is CssSpacingBox) continue;
                bottom = Math.Max(bottom, cell.ActualBottom);
            }

            return bottom;
        }

        /// <summary>
        /// Re-states the column-axis extent of the detached <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c> and of
        /// their rows after <see cref="RelocateColumnsAcrossPageBoundaries"/> moved some of their cells - in
        /// the live boxes, in each proxy's snapshot of them, and in the proxy itself, whose own bounds are
        /// what paint-time visibility culling tests.
        /// </summary>
        private void RefreshRepeatedGroupExtents(HashSet<CssBox> movedRows, List<CssProxyBox> proxies)
        {
            if (movedRows.Count == 0) return;

            foreach (var group in new[] { _headerBox, _footerBox })
            {
                if (group is null) continue;

                var groupBottom = group.Location.Y;
                foreach (var row in group.Boxes)
                {
                    if (!movedRows.Contains(row)) continue;

                    row.ActualBottom = BottomOfCells(row);
                    groupBottom = Math.Max(groupBottom, row.ActualBottom);
                }

                group.ActualBottom = Math.Max(group.ActualBottom, groupBottom);

                foreach (var proxy in proxies)
                {
                    if (!ReferenceEquals(proxy.SourceBox, group) || proxy.SourceGeometry is not { } snapshot) continue;

                    var snapshotBottom = double.NegativeInfinity;
                    foreach (var row in group.Boxes)
                    {
                        if (!movedRows.Contains(row) || !snapshot.TryGetGeometry(row, out var rowGeometry)) continue;

                        foreach (var cell in row.Boxes)
                        {
                            if (cell is CssSpacingBox || !snapshot.TryGetGeometry(cell, out var cellGeometry)) continue;
                            rowGeometry.ActualBottom = Math.Max(rowGeometry.ActualBottom, cellGeometry.ActualBottom);
                        }

                        snapshotBottom = Math.Max(snapshotBottom, rowGeometry.ActualBottom);
                    }

                    if (snapshot.TryGetGeometry(group, out var groupGeometry) && double.IsFinite(snapshotBottom))
                        groupGeometry.ActualBottom = Math.Max(groupGeometry.ActualBottom, snapshotBottom);

                    proxy.ActualBottom = Math.Max(proxy.ActualBottom, group.ActualBottom);
                }
            }
        }

        /// <summary>
        /// Real document-space X of vertical grid line <paramref name="line"/> (0..ColumnCount), read off
        /// any real cell anywhere in the table whose own edge is that line - independent of
        /// <see cref="_grid"/> (unlike <see cref="GetGridLineX"/>), so this works for a <c>separate</c>
        /// table too, since <see cref="SetColumnBoxDimensions"/> - CSS 2.1 §17.5.1 column/column-group
        /// background layering - is not itself a collapse-only feature. Null only when no row has a real
        /// cell on either side of the line (every row is shorter than it, a legitimately empty column).
        /// </summary>
        /// <param name="line">vertical grid line index, 0..ColumnCount</param>
        private double? GetColumnLineX(int line)
        {
            foreach (var row in _allRows)
            {
                foreach (var cell in row.Boxes)
                {
                    if (cell is CssSpacingBox) continue;

                    var col = GetCellRealColumnIndex(cell);
                    var span = ColSpanOf(cell);

                    if (line == col) return cell.Location.X;
                    if (line == col + span) return cell.ActualRight;
                }
            }

            return null;
        }

        /// <summary>
        /// Gives every <c>&lt;col&gt;</c>/<c>&lt;colgroup&gt;</c> box a real
        /// <c>Location</c>/<c>ActualRight</c>/<c>ActualBottom</c> spanning its own column range's
        /// X-extent and the full row grid's Y-extent - the exact twin of
        /// <see cref="SetRowGroupBoxDimensions"/> for the same reason: these boxes are otherwise never
        /// laid out at all, so <c>CssBox</c>'s paint-time visibility-culling optimization (intersecting a
        /// still-default <c>(0,0,0,0)</c> <c>Bounds</c> against the current clip) silently drops them from
        /// painting - which, since neither box has painted anything at all until now, has hidden the fact
        /// that they never got real geometry in the first place. Their background is not painted over that
        /// geometry, though: CSS 2.1 §17.5.1 has a column's or column group's background cover only the
        /// cells that originate in it, so each such cell paints it over its own area
        /// (<c>FragmentPainter.TableBackgrounds</c>), and the box's rectangle only positions its images.
        /// Their border paint still goes through <see cref="CssBox.CollapsedBorderSegments"/> like every
        /// other collapse participant, gated on <c>border-collapse: collapse</c>. Runs for every table, not
        /// just <c>collapse</c> ones - background positioning is an ordinary CSS 2.1 feature regardless of
        /// <c>border-collapse</c>.
        /// </summary>
        private void SetColumnBoxDimensions()
        {
            if (_columns.Count == 0 || _allRows.Count == 0) return;

            var top = _allRows[0].Location.Y;
            var bottom = _allRows[^1].ActualBottom;

            var i = 0;
            while (i < _columns.Count)
            {
                var box = _columns[i];
                var j = i;
                while (j < _columns.Count && ReferenceEquals(_columns[j], box)) j++;

                var left = GetColumnLineX(i);
                var right = GetColumnLineX(j);
                if (left is { } l && right is { } r)
                {
                    box.Location = new PaintPoint(l, top);
                    box.ActualRight = r;
                    box.ActualBottom = bottom;
                }

                i = j;
            }

            // A <colgroup> with real <col> children never appears in _columns itself (only its children
            // do) - it still needs its own geometry, spanning the union of its children's columns, so its
            // own background paints beneath theirs.
            foreach (var box in _tableBox.Boxes)
            {
                if (box.DerivedStyle.ActualDisplay != Keywords.TableColumnGroup) continue;

                var childCols = box.Boxes.Where(c => c.DerivedStyle.ActualDisplay == Keywords.TableColumn).ToList();
                if (childCols.Count == 0) continue;

                var firstIndex = _columns.IndexOf(childCols[0]);
                var lastIndex = _columns.LastIndexOf(childCols[^1]);
                if (firstIndex < 0 || lastIndex < 0) continue;

                var left = GetColumnLineX(firstIndex);
                var right = GetColumnLineX(lastIndex + 1);
                if (left is { } l && right is { } r)
                {
                    box.Location = new PaintPoint(l, top);
                    box.ActualRight = r;
                    box.ActualBottom = bottom;
                }
            }
        }

        /// <summary>
        /// Sets Location/ActualRight/ActualBottom on every direct <c>&lt;tbody&gt;</c>
        /// (table-row-group) child of the table, spanning the bounding box of its own row
        /// children - see the call site's comment for why this is needed. &lt;thead&gt;/&lt;tfoot&gt;
        /// are unaffected: they're already explicitly positioned above (as _headerBox/_footerBox),
        /// since any present header/footer group is unconditionally treated as repeatable.
        /// </summary>
        /// <param name="placedRows">
        /// how many of <see cref="_bodyRows"/> have been placed, this pass or an earlier one. Rows past
        /// that belong to a fragmentainer no pass has filled yet and still sit at the origin, so spanning
        /// them would give the group a box starting above the table.
        /// </param>
        private void SetRowGroupBoxDimensions(int placedRows)
        {
            var placed = _bodyRows.Take(placedRows).ToHashSet();
            CssBox? before = null;
            List<CssBox>? leading = null;

            foreach (var box in _tableBox.Boxes)
            {
                if (box.DerivedStyle.ActualDisplay != Keywords.TableRowGroup)
                    continue;

                // A group with no row has no size, but it is in the table, where a link to it goes: after the group before it, or where the first one starts.
                if (!box.Boxes.Exists(static b => b.DerivedStyle.ActualDisplay == Keywords.TableRow))
                {
                    if (before is null) (leading ??= []).Add(box);
                    else PlaceEmptyGroup(box, _isVertical ? new PaintPoint(before.ActualRight, before.Location.Y) : new PaintPoint(before.Location.X, before.ActualBottom));
                    continue;
                }

                var rows = box.Boxes.Where(b => b.DerivedStyle.ActualDisplay == Keywords.TableRow && placed.Contains(b))
                    .ToList();
                if (rows.Count == 0)
                    continue;

                box.Location = new PaintPoint(rows.Min(r => r.Location.X), rows.Min(r => r.Location.Y));
                box.ActualRight = rows.Max(r => r.ActualRight);
                box.ActualBottom = rows.Max(r => r.ActualBottom);

                leading?.ForEach(group => PlaceEmptyGroup(group, box.Location));
                leading = null;
                before = box;
            }

            static void PlaceEmptyGroup(CssBox group, PaintPoint location)
            {
                group.Location = location;
                group.ActualRight = location.X;
                group.ActualBottom = location.Y;
            }
        }

        /// <summary>
        /// Grows <paramref name="cursor"/>'s own <see cref="TableRowCursor.MaxRight"/> - the column-axis
        /// tracker (physical Y for a vertical table, physical X otherwise; see the header/footer-repeat
        /// call sites this centralizes) - to include <paramref name="proxy"/>'s own column-axis far edge.
        /// </summary>
        /// <remarks>
        /// Every call site that grows <c>MaxRight</c> from a header/footer proxy's own geometry needs this
        /// same axis swap - reused rather than repeated, after one such site (Step 5's closing-footer arm)
        /// was found reading <c>ActualRight</c> unconditionally, corrupting a vertical table's own final
        /// column-axis extent (and, for a table with a footer, cascading into a row-axis corruption too,
        /// since that same arm also grows <c>MaxBottom</c> from the same proxy - see its own call site).
        /// </remarks>
        private void GrowMaxRightFor(TableRowCursor cursor, CssBox proxy)
        {
            cursor.MaxRight = Math.Max(cursor.MaxRight, _isVertical ? proxy.ActualBottom : proxy.ActualRight);
        }

        // A vertical table's row axis is physical X (ActualRight), the field CloseSpanningCell/
        // CloseRowSpanCellsEndingOnRow mutates later when it closes a rowspan cell opened on this row - so
        // capturing it from Boxes.Max here, before that happens, would freeze a stale value. rowAxisExtent
        // (the tracked cursor accumulator the caller passes in) is never mutated afterward and is exactly
        // what ReflectRowAxisForVerticalRl needs. The column axis (ActualBottom) is the mirror image:
        // stable per-cell from placement (ResolveOwnInlineSize), so Boxes.Max is safe there - the same
        // reasoning horizontal-tb already relies on, just on the other physical pair. slicedColumnAxisBottom
        // only applies to the horizontal-tb column axis: a sliced row (§4.3's last-resort fragmentainer
        // slice) keeps the bottom its own content reaches instead of the cursor's, and slicing is gated off
        // entirely for vertical tables (see LayoutBodyRow's own pagination pre-pass gate), so it never
        // applies on the _isVertical arm.
        /// <summary>
        /// The top-left of the cells a row holds, or the row's own location when it holds none: a
        /// <c>display: table-row</c> element with no children is a row with no cells, and the unguarded
        /// <c>Min</c> this replaces threw on it.
        /// </summary>
        private static PaintPoint RowOriginFromCells(CssBox row) =>
            row.Boxes.Count == 0
                ? row.Location
                : new PaintPoint(row.Boxes.Min(x => x.Location.X), row.Boxes.Min(x => x.Location.Y));

        private void AssignRowActualBounds(CssBox row, double rowAxisExtent, double? slicedColumnAxisBottom = null)
        {
            if (_isVertical)
            {
                row.ActualRight = rowAxisExtent;
                row.ActualBottom = row.Boxes.Count > 0 ? row.Boxes.Max(x => x.ActualBottom) : row.Location.Y;
            }
            else
            {
                row.ActualRight = row.Boxes.Count > 0 ? row.Boxes.Max(x => x.ActualRight) : row.Location.X;
                row.ActualBottom = slicedColumnAxisBottom ?? rowAxisExtent;
            }
        }

        /// <summary>
        /// Mirrors every placed row's row-axis (physical X) position within the table's own now-final
        /// row-axis bounds - the correction every row was placed assuming it would <i>not</i> need,
        /// growing forward from the physical-min edge the way <c>vertical-lr</c> genuinely does. Called
        /// only for <c>vertical-rl</c>, once <paramref name="tableBox"/>'s own <see cref="CssBox.ActualRight"/>
        /// names the true row-axis-max edge every reflection is taken about. See the axis-mapping fields'
        /// own remarks for why a reflection pass, rather than placing rows backward to begin with, is the
        /// tractable fix. The caller must re-run <see cref="SetRowGroupBoxDimensions"/> afterward, since
        /// its bounding box was computed from each row's pre-reflection position.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Column-axis (physical Y) geometry is untouched - reflecting swaps which end of the row axis a
        /// box's own edges face, not its column-axis position, which vertical-rl and vertical-lr already
        /// share (both grow their columns top-to-bottom).
        /// </para>
        /// <para>
        /// Each row is moved through <see cref="CssBox.OffsetLeft(double)"/> - a real subtree translation,
        /// not a bare <c>Location</c>/<c>ActualRight</c> rewrite - because a row-axis reflection is
        /// equivalent, for the row itself, to a plain shift by a fixed delta: the row's own row-axis
        /// <i>extent</i> does not change, only its position within the table does. A non-spanning cell
        /// within a row shares that same row-axis footprint exactly, so letting <c>OffsetLeft</c> cascade
        /// the one delta down through the row's own <c>Boxes</c> moves every such cell, and every cell's
        /// own content (its words, line-box rectangles, and any nested boxes), by the same amount - a bare
        /// <c>Location</c>/<c>ActualRight</c> mutation on the row and cell boxes alone left their
        /// already-laid-out content behind at its pre-reflection position, which is what actually happened
        /// here before this fix: the row/cell rectangles moved but their text did not, so cell text painted
        /// outside the reflected cell's own bounds.
        /// </para>
        /// <para>
        /// A rowspan cell's own row-axis footprint spans multiple rows and does not coincide with any one
        /// row's own footprint, so reflecting it as a side effect of its opening row's cascade (the only
        /// thing that happens to it above) uses the wrong delta except when the span is exactly one row.
        /// The real cell object lives in its opening row's own <c>Boxes</c> (later rows hold only a bare
        /// <see cref="CssSpacingBox"/> placeholder standing in for it), so the row loop's cascade always
        /// reaches it - just with the wrong shift. Since <c>OffsetLeft</c> is a pure additive translation,
        /// composing the row loop's shift with a second, residual shift that corrects for the difference
        /// between the cell's own delta and its opening row's delta reaches the same target position a
        /// (hypothetical) independent reflection of the cell's own footprint would - snapshotting each
        /// spanning cell's pre-reflection footprint up front, before the row loop mutates anything, is what
        /// makes that residual computable afterward.
        /// </para>
        /// <para>
        /// A <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c> with two or more rows is exactly the same shape of
        /// problem one level up: <paramref name="placedRows"/> carries the row-GROUP (<c>_headerBox</c>/
        /// <c>_footerBox</c>) as one entry, not its individual rows, so the main loop above gives the
        /// whole group one shared delta - correct for a single-row group (the row's own delta and the
        /// group's own delta are the same number), but a multi-row group's own rows then keep their
        /// forward-grown relative order instead of reversing the way an ordinary <c>&lt;tbody&gt;</c> row
        /// does (issue <see href="https://github.com/jhaygood86/PeachPDF/issues/784">#784</see>). The fix
        /// composes exactly like the rowspan case above: each internal row gets a residual
        /// (<c>rowDelta - groupDelta</c>) on top of the uniform delta it already received by cascading
        /// down from its group's own <c>OffsetLeft</c> - the row's total received shift becomes
        /// <c>groupDelta + residual == rowDelta</c>, the same delta an independently-reflected row would
        /// get. The same widened net catches a rowspan cell nested inside such a group too - one whose
        /// span is entirely contained within the group's own rows - since the rowspan-fixup scan above
        /// also walks each multi-row group's own rows' cells, not just <paramref name="placedRows"/>'s
        /// immediate entries (a row-GROUP's immediate <c>Boxes</c> are its <c>&lt;tr&gt;</c> children, not
        /// cells, so without this widening <c>GetRowSpan</c> could never find a real rowspan cell nested
        /// inside one).
        /// </para>
        /// <para>
        /// The residual above only fixes the <i>detached</i> row objects - what <c>GetGridLineY</c>/
        /// <c>GetGridLineX</c>/<c>EmitCollapsedBorderSegments</c> read directly off <c>TableGrid.RowAt</c>/
        /// <c>CellAt</c>. A repeating group's actually-painted content instead comes from its own
        /// <see cref="CssProxyBox.SourceGeometry"/> - a frozen <see cref="BoxGeometrySnapshot"/> captured
        /// in <see cref="CssProxyBox.PerformLayoutImp"/>, necessarily before this method's own
        /// <c>min</c>/<c>max</c> (the table's final row-axis bounds) are known - so the same residual is
        /// also applied to it directly, via <see cref="BoxGeometrySnapshot.ReflectSubtree"/>, once per
        /// row, for whichever proxy(s) in <paramref name="placedRows"/> repeat that row's own group
        /// (<c>ReferenceEquals(proxy.SourceBox, group)</c>). This is safe even though a snapshot may have
        /// been captured at a different page position than the group's own current (detached) state: the
        /// residual algebraically reduces to <c>(groupRight0 + groupLoc0) - (rowRight0 + rowLoc0)</c> (the
        /// <c>min</c>/<c>max</c> terms cancel), which is invariant under adding any shared constant to all
        /// four inputs - i.e. under any uniform translation of the whole group, which is exactly what
        /// distinguishes one page's own capture of the same relative row layout from another's, since
        /// <see cref="CssProxyBox.PerformLayoutImp"/> always moves every row of a group by one shared
        /// delta per page. (A vertical table cannot actually repeat its header/footer today -
        /// <c>_headerRepeats</c>/<c>_footerRepeats</c> require <c>!_isVertical</c>, since a vertical table
        /// is monolithic - so only one proxy per group is reachable in practice; the invariance still
        /// matters for the fix to be correct in general, and costs nothing extra to rely on.)
        /// </para>
        /// </remarks>
        private static void ReflectRowAxisForVerticalRl(CssBox tableBox, IEnumerable<CssBox> placedRows)
        {
            var min = tableBox.Location.X;
            var max = tableBox.ActualRight;

            // The one mirror-about-the-table's-midline formula every delta/residual below is built from -
            // shared so a future correction to it can't be applied to one copy and missed in the others.
            double Reflect(double loc0, double right0) => (min + max - right0) - loc0;

            var rows = placedRows as IReadOnlyCollection<CssBox> ?? [.. placedRows];

            var rowGroupFixups = new List<(CssBox Row, CssBox Group, double RowLoc0, double RowRight0, double GroupLoc0, double GroupRight0)>();
            var rowToGroup = new Dictionary<CssBox, CssBox>();
            foreach (var group in rows)
            {
                if (group is CssProxyBox) continue;
                if (group.DerivedStyle.ActualDisplay is not (Keywords.TableHeaderGroup or Keywords.TableFooterGroup)) continue;

                // !IsRowCollapsed only - matches HeaderRowCountInGrid's/_allRows' own filter, i.e. what
                // TableGrid actually indexes (GetGridLineY/GetGridLineX's grid.RowAt reads), not the
                // stricter ActualDisplay == TableRow check Step 5's own row-layout loop uses for a
                // different reason (skipping non-row children while walking .Boxes directly).
                var groupRows = group.Boxes.Where(r => !IsRowCollapsed(r)).ToList();
                if (groupRows.Count < 2) continue;

                foreach (var row in groupRows)
                {
                    rowGroupFixups.Add((row, group, row.Location.X, row.ActualRight, group.Location.X, group.ActualRight));
                    // Which repeated-group each row-group-fixup row belongs to - a rowspan cell opening on
                    // one of these rows needs its own residual (below) propagated into that group's own
                    // proxy snapshot too, on top of the row-level residual, exactly like it needs both
                    // shifts applied to the live cell (see this method's own remarks on why the two compose
                    // rather than replace one another).
                    rowToGroup[row] = group;
                }
            }

            var rowspanFixups = new List<(CssBox Cell, CssBox Row, double CellLoc0, double CellRight0, double RowLoc0, double RowRight0)>();
            foreach (var row in rows.Concat(rowGroupFixups.Select(f => f.Row)))
            {
                foreach (var cell in row.Boxes)
                {
                    if (cell is CssSpacingBox || GetRowSpan(cell) <= 1) continue;
                    rowspanFixups.Add((cell, row, cell.Location.X, cell.ActualRight, row.Location.X, row.ActualRight));
                }
            }

            foreach (var row in rows)
            {
                var delta = Reflect(row.Location.X, row.ActualRight);
                if (delta != 0) row.OffsetLeft(delta);
            }

            var rowResiduals = new List<(CssBox Row, CssBox Group, double Residual)>();
            foreach (var (row, group, rowLoc0, rowRight0, groupLoc0, groupRight0) in rowGroupFixups)
            {
                var residual = Reflect(rowLoc0, rowRight0) - Reflect(groupLoc0, groupRight0);
                rowResiduals.Add((row, group, residual));
                if (residual != 0) row.OffsetLeft(residual);
            }

            var cellResiduals = new List<(CssBox Cell, CssBox? Group, double Residual)>();
            foreach (var (cell, row, cellLoc0, cellRight0, rowLoc0, rowRight0) in rowspanFixups)
            {
                var residual = Reflect(cellLoc0, cellRight0) - Reflect(rowLoc0, rowRight0);
                cellResiduals.Add((cell, rowToGroup.GetValueOrDefault(row), residual));
                if (residual != 0) cell.OffsetLeft(residual);
            }

            if (rowResiduals.Count > 0 || cellResiduals.Any(f => f.Group is not null))
            {
                var proxiesBySource = rows.OfType<CssProxyBox>().ToLookup(p => p.SourceBox);

                foreach (var (row, group, residual) in rowResiduals)
                {
                    if (residual == 0) continue;

                    foreach (var proxy in proxiesBySource[group]) proxy.SourceGeometry?.ReflectSubtree(row, residual);
                }

                // The row-level sync above already carried a rowspan cell's opening row's own residual
                // into the snapshot (ReflectSubtree recurses into the row's own cells) - but a rowspan
                // cell's own footprint differs from its opening row's, so it needs this second, on-top
                // residual applied directly to it too, exactly like the live cell above.
                foreach (var (cell, group, residual) in cellResiduals)
                {
                    if (residual == 0 || group is null) continue;

                    foreach (var proxy in proxiesBySource[group]) proxy.SourceGeometry?.ReflectSubtree(cell, residual);
                }
            }
        }

        /// <summary>
        /// Whether <see href="https://www.w3.org/TR/css-break-3/#break-between">§3.1</see>'s forced break
        /// falls at the class-A break point immediately before body row <paramref name="index"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Both sides of the break point are read, and through the chains they begin and end
        /// (<see cref="BreakPropagation"/>), so a <c>break-before</c> on a <c>&lt;tbody&gt;</c> is seen at
        /// its first row and a <c>break-after</c> on one at its last. The rows themselves are flattened
        /// into <c>_bodyRows</c> by <see cref="AssignBoxKinds"/>, so the row is the only box the engine
        /// places and therefore the only one that can act on the value.
        /// </para>
        /// <para>
        /// Asked in the page context because that is the only vehicle this engine has: it moves a row to
        /// the next page's content top, exactly as it already does when the row does not fit. A
        /// <c>column</c> value names a fragmentation context the table does not establish, and is left to
        /// the multi-column container the table may sit in.
        /// </para>
        /// <para>
        /// <c>break-inside: avoid</c> on a row needs nothing here: the engine never splits a row, so a row
        /// that would cross a boundary is already moved whole by the geometric test beside this one. The
        /// value is satisfied by construction rather than by being read.
        /// </para>
        /// </remarks>
        private bool ForcedBreakFallsBeforeRow(int index)
        {
            if (index <= 0) return false;

            // Read at each side's *anchor*: the value may sit on the row group the row begins or ends
            // rather than on the row itself, and the group is not a box this engine places, so the row is
            // where it has to be acted on. ForcedBreak*At then reads back down the chain, so both the
            // group's own value and the row's are seen.
            var before = BreakPropagation.AnchorForBreakBefore(_bodyRows[index]);
            var after = BreakPropagation.AnchorForBreakAfter(_bodyRows[index - 1]);

            if (BreakPropagation.ForcedBreakBeforeAt(before, FragmentationContext.Page) is not null
                || BreakPropagation.ForcedBreakAfterAt(after, FragmentationContext.Page) is not null)
            {
                return true;
            }

            // Issue #166: a used `page` name transition forces a break here too, mirroring
            // CssBox.PerformLayoutImp's own pageNameChanged check for ordinary block flow
            // (css-page-3 §3's used-value transition rule). The table engine positions rows directly
            // rather than through that block-flow path, so named-page activation/reversion among rows
            // was previously silently ignored - a `page`-carrying row (or one reverting away from an
            // outer one) never actually began a fresh page the way an equivalent block-level sibling
            // would. Once this forces the break, the row's own (unmodified) PerformLayoutPrologue -
            // which every row already goes through regardless of which engine positions it - registers
            // its used name and updates HtmlContainer.ActivePageName exactly as it would for a plain
            // block box; this only supplies the missing relocation decision, not a second registration
            // mechanism.
            if (_tableBox.HtmlContainer is { } container
                && ProspectiveUsedPageNameFor(_bodyRows[index]) != container.ActivePageName)
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// The `page` name row <paramref name="row"/> would use per css-page-3 §3's used-value rule
        /// (its own explicit, non-"auto" <c>PageName</c>, or else the nearest ancestor's), computed
        /// without relying on <c>CssBox.UsedPageName</c> - which for <paramref name="row"/> itself is
        /// not populated yet at the point <see cref="ForcedBreakFallsBeforeRow"/> needs this (a row's
        /// own prologue, where that property is set, only runs once <see cref="LayoutBodyRows"/> lays it
        /// out - after this break decision). Grounds the walk at <see cref="_tableBox"/>'s own
        /// <c>UsedPageName</c> rather than continuing through it, since the table itself is an ordinary
        /// block-flow box whose prologue has already run by this point (unlike an intermediate row
        /// group, e.g. a <c>&lt;tbody&gt;</c>, which - like a row - is positioned directly by this engine
        /// and so cannot be relied on to have one either).
        /// </summary>
        private string ProspectiveUsedPageNameFor(CssBox row)
        {
            var candidate = row;
            while (candidate != null && candidate != _tableBox)
            {
                if (!string.IsNullOrEmpty(candidate.PageName) && candidate.PageName != Keywords.Auto)
                    return candidate.PageName;

                candidate = candidate.ParentBox;
            }

            return _tableBox.UsedPageName;
        }

        /// <summary>
        /// Whether css-break-3 §4.4 forbids the unforced break at the class-A break point between body rows
        /// <paramref name="index"/> − 1 and <paramref name="index"/>: an <c>avoid</c> <c>break-after</c> on
        /// the earlier side or <c>break-before</c> on the later one (read through the chains each side
        /// begins or ends, as <see cref="ForcedBreakFallsBeforeRow"/> does), or a <c>break-inside: avoid</c>
        /// on a row group holding both rows. A forced break at the same point wins over all of them.
        /// </summary>
        private bool BreakBeforeRowIsAvoided(int index)
        {
            if (index <= 0 || ForcedBreakFallsBeforeRow(index)) return false;

            var previous = _bodyRows[index - 1];
            var next = _bodyRows[index];

            // Outward from the earlier row: the row, then each group it ends.
            for (var box = previous; box != _tableBox && box != null; box = box.ParentBox)
            {
                if (BreakValues.AvoidsBreak(box.BreakAfter.Value, FragmentationContext.Page)) return true;
                if (!BreakPropagation.PropagatesBreakAfterOutward(box)) break;
            }

            // Inward from it: what the row's last in-flow content ends.
            for (var child = BreakPropagation.LastInFlowChild(previous);
                 child is not null && BreakPropagation.PropagatesBreakAfterOutward(child);
                 child = BreakPropagation.LastInFlowChild(child))
            {
                if (BreakValues.AvoidsBreak(child.BreakAfter.Value, FragmentationContext.Page)) return true;
            }

            for (var box = next; box != _tableBox && box != null; box = box.ParentBox)
            {
                if (BreakValues.AvoidsBreak(box.BreakBefore.Value, FragmentationContext.Page)) return true;
                if (!BreakPropagation.PropagatesBreakBeforeOutward(box)) break;
            }

            for (var child = BreakPropagation.FirstInFlowChild(next);
                 child is not null && BreakPropagation.PropagatesBreakBeforeOutward(child);
                 child = BreakPropagation.FirstInFlowChild(child))
            {
                if (BreakValues.AvoidsBreak(child.BreakBefore.Value, FragmentationContext.Page)) return true;
            }

            // Rule 2: a row group (never the table itself) holding both rows avoids breaks inside it.
            for (var group = previous.ParentBox; group != null && group != _tableBox; group = group.ParentBox)
            {
                if (!BreakValues.AvoidsBreak(group.BreakInside.Value, FragmentationContext.Page)) continue;

                for (var up = next.ParentBox; up != null; up = up.ParentBox)
                {
                    if (up == group) return true;
                }
            }

            return false;
        }

        /// <summary>
        /// The first row of the run of rows that must travel with row <paramref name="i"/> when the break
        /// falls before it, or -1 where nothing earlier can (css-break-3 §4.4 rule 1/2; the run is pulled
        /// back to the nearest break point those rules allow).
        /// </summary>
        /// <remarks>
        /// Relaxed from the front rather than abandoned (§4.4's ladder): a run head that begins its band
        /// leaves nothing above it to move to, and a run no fresh band holds would only straddle again.
        /// Rows holding or ending a <c>rowspan</c> are pulled like any other: the cursor records each
        /// row's writes to a spanning cell, so <see cref="TableRowCursor.Retract"/> puts them all back.
        /// </remarks>
        private int AvoidRunHead(
            int i, int slot, HtmlContainerInt container, TableRowCursor cursor,
            int[] rowSlots, double[] rowTops, double trailingHeight)
        {
            if (container.CurrentFragmentainer is { HasOwnBand: true }) return -1;

            var k = i;
            while (k - 1 >= ResumeRowIndex && rowSlots[k - 1] == slot
                   && BreakBeforeRowIsAvoided(k))
            {
                k--;
            }

            var room = RoomForARowIn(container, slot + 1);

            while (k < i
                   && (k <= ResumeRowIndex || rowSlots[k - 1] != slot
                       || cursor.MaxBottom - rowTops[k] + trailingHeight > room))
            {
                k++;
            }

            if (k >= i) return -1;

            return k;
        }

        /// <summary>
        /// Takes back rows <paramref name="head"/> to <paramref name="i"/> − 1 and takes the break before
        /// <paramref name="head"/>, so the run re-places in the band the break opens.
        /// </summary>
        private async ValueTask<int> TakeBreakBeforeRun(
            Canvas g, HtmlContainerInt container, TableRowCursor cursor, int slot, int head, int i,
            TableRowCursor.RowPlacement headPlacement)
        {
            foreach (var spanning in cursor.ForeignCellsWrittenSince(headPlacement))
            {
                container.ClearContinuationShells(spanning);
            }

            for (var j = i - 1; j >= head; j--)
            {
                container.ClearFragmentDisplacements(_bodyRows[j]);
                PassRewind.RollBackTo(null, _bodyRows[j].Boxes);
            }

            cursor.Retract(headPlacement);

            return await TakeBreakBeforeRow(g, container, cursor, slot);
        }

        /// <summary>
        /// Registers <paramref name="row"/>'s prospective used page name at <paramref name="targetSlot"/>'s
        /// own top, if it's actually a transition away from the currently active name - a no-op
        /// otherwise (the break instead came from <c>WillCrossPageBoundary</c>'s own space estimate,
        /// not a name change). Withdraws any earlier registration first, the same re-entry guard every
        /// other registration site in this codebase uses. Setting <c>row.RegisteredNamedPageElement</c>
        /// here (rather than only calling <c>RegisterNamedPageElement</c> and discarding the result)
        /// is what makes the row's own later prologue/epilogue registration re-sync against this entry
        /// instead of adding a second one - see <see cref="ForcedBreakFallsBeforeRow"/>'s own remarks
        /// for why this needs to happen before the break is taken at all.
        /// </summary>
        private void PreRegisterPageNameTransition(HtmlContainerInt container, CssBox row, int targetSlot)
        {
            var prospectiveName = ProspectiveUsedPageNameFor(row);
            if (prospectiveName == container.ActivePageName) return;

            if (row.RegisteredNamedPageElement is { } stale)
            {
                container.UnregisterNamedPageElement(stale);
            }

            row.RegisteredNamedPageElement = container.RegisterNamedPageElement(prospectiveName, container.PageTopOf(targetSlot));
        }

        /// <summary>
        /// Takes back the row just placed, so it can be placed again somewhere else.
        /// </summary>
        private static void RetractTheRow(
            HtmlContainerInt container, TableRowCursor cursor, CssBox row, TableRowCursor.RowPlacement placement)
        {
            // A placement that closed a spanning cell also stated the geometry that cell occupies in the
            // bands after its own (CloseSpanningCell), and that is keyed by (box, slot) - so a re-placement
            // stating fewer slots than the abandoned one would leave the difference behind to be painted.
            // Swept before the retraction, which is what still knows which cells the row wrote to.
            foreach (var spanning in cursor.ForeignCellsWritten)
            {
                container.ClearContinuationShells(spanning);
            }

            // And the strips the abandoned placement stated for the row itself: the re-placement decides
            // them again, and a state left behind would displace the row by a gap it no longer opens.
            container.ClearFragmentDisplacements(row);

            cursor.Retract(placement);
            PassRewind.RollBackTo(null, row.Boxes);
        }

        /// <summary>
        /// Moves the whole table (with any keep-with-next run above it) to the
        /// next page and restarts the row cursor at its new content top, which is returned. The distance is
        /// measured from the table's own top, so a top caption and the top border move with it.
        /// </summary>
        /// <param name="container">the container whose page grid the bands come from</param>
        /// <param name="cursor">this pass's row cursor</param>
        /// <param name="slot">the band being left</param>
        /// <param name="availableHeight">the height a band offers the table</param>
        /// <param name="trailingHeight">the height the table needs after the run that travels with it</param>
        private double MoveTheTableToTheNextPage(
            HtmlContainerInt container, TableRowCursor cursor, int slot,
            double availableHeight, double trailingHeight)
        {
            var top = _tableBox.Location.Y;
            var offset = CalculatePageBreakOffset(container, top, slot);
            offset = PullKeepWithNextRun(container, top, offset, slot, availableHeight, trailingHeight);

            // Routes through OffsetTop rather than a direct Location assignment (issue #149) so
            // RegisteredNamedPageElement re-syncs immediately, before the row loop paginates against this
            // table's named-page geometry. Captions are _tableBox's own DOM children, so OffsetTop's
            // recursion into Boxes already moves them. A detached header is not (ParentBox is null), so it
            // keeps its own call.
            _tableBox.OffsetTop(offset);
            if (HeaderIsDetached) _headerBox?.OffsetTop(offset);

            var startY = Math.Max(_tableBox.ClientTop + _topCaptionsHeight + StartYSpacing(), 0);

            // startY is a fresh restart point at the table's own content-top edge on the new page, not an
            // arbitrary interior coordinate - the "top edge flush on a boundary" case
            // HtmlContainerInt.SlotStartingAt exists for (#573).
            cursor.RestartAt(startY, Grid(container).SlotStartingAt(startY), PassCursorOwner(container));

            return startY;
        }

        /// <summary>
        /// Draws the detached header at the cursor and moves the cursor past it, returning the room it took.
        /// </summary>
        private async ValueTask<double> PlaceTheTableHeader(Canvas g, HtmlContainerInt? container, TableRowCursor cursor)
        {
            var headerProxy = CreateHeaderProxy(cursor.CurrentY);
            if (headerProxy == null) return 0;

            await headerProxy.PerformLayout(g);
            RecordRepeatingGroupFragmentInstance(container, headerProxy, cursor.SlotIndex);

            var headerRoom = _headerHeight + VerticalSpacingAt(HeaderRowCountInGrid);
            cursor.CurrentY += headerRoom;
            cursor.MaxBottom = cursor.CurrentY;

            return headerRoom;
        }

        /// <summary>
        /// Whether the first body row, just placed, does not fit under the table's head on this page but
        /// would on the next, so the whole table should move there
        /// (<see href="https://www.w3.org/TR/css-tables-3/#breaking-rules">css-tables-3 §6.1</see>).
        /// </summary>
        /// <remarks>
        /// The counterpart, for the one row with no row before it, of
        /// <see cref="StraddleCorrectionAppliesTo"/> and <see cref="AvoidedBreakCorrectionAppliesTo"/>:
        /// the same two ways of not fitting, asked of the laid-out row because the pre-check's
        /// <see cref="EstimateRowHeight"/> sees neither a declared height nor wrapped text. It declines where
        /// nothing but margins, borders and padding is above the table on this page (§4.4: moving it would
        /// leave an empty fragmentainer) and where a row that did not stop is too tall for the next band with
        /// its head. A stopped row's full height is not known, so one too tall for any page stops again where
        /// it lands.
        /// </remarks>
        private bool FirstRowMovesTheTable(
            int rowIndex, HtmlContainerInt? container, TableRowCursor cursor, int slot, double pageHeight)
        {
            if (rowIndex != 0 || _continuesAPreviousPass) return false;
            if (container is null || pageHeight >= double.MaxValue - 1) return false;
            if (container.CurrentFragmentainer is { HasOwnBand: true }) return false;

            var row = _bodyRows[rowIndex];

            var fits = cursor.Stopped
                ? !RowAvoidsBreakInside(row)
                : !HtmlContainerInt.FallsPast(cursor.MaxBottom + RepeatedFooterHeight, Grid(container).BandOfSlot(slot));

            if (fits || RowHoldsAnInternalForcedBreak(row)) return false;

            if (!ContentPrecedesTheTableOnItsPage(Grid(container).PageTopOf(slot))) return false;

            return cursor.MaxBottom - _tableBox.Location.Y + RepeatedFooterHeight <= Grid(container).PageBandHeightOf(slot + 1);
        }

        /// <summary>
        /// Whether any in-flow box before the table, or before one of its ancestors, reaches into the page
        /// that starts at <paramref name="pageTop"/>.
        /// </summary>
        private bool ContentPrecedesTheTableOnItsPage(double pageTop)
        {
            for (var box = _tableBox; box.ParentBox is not null; box = box.ParentBox)
            {
                // The cells before a cell are beside it, not above it.
                if (box.DerivedStyle.ActualDisplay == Keywords.TableCell) continue;

                for (var sibling = DomUtils.GetPreviousSibling(box); sibling is not null;
                     sibling = DomUtils.GetPreviousSibling(sibling))
                {
                    if (sibling.ActualBottom - sibling.Location.Y > HtmlContainerInt.PageBoundaryEpsilon
                        && sibling.ActualBottom > pageTop + HtmlContainerInt.PageBoundaryEpsilon)
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Closes the table's slice in the band being filled and opens the next one: the footer proxy that
        /// band repeats, where the slice ended, the move onto the band after it, and the header proxy the
        /// new band repeats. Returns the band the cursor is now filling.
        /// </summary>
        /// <remarks>
        /// Shared by the row loop's two arms — the one that predicts the row will not fit and the one that
        /// has seen that it did not — so a break decided either way leaves the same record behind.
        /// </remarks>
        /// <param name="g">the graphics context layout is running against</param>
        /// <param name="container">the container whose page grid the bands come from</param>
        /// <param name="cursor">this pass's row cursor</param>
        /// <param name="slot">the band being filled, which the break closes</param>
        private async ValueTask<int> TakeBreakBeforeRow(
            Canvas g, HtmlContainerInt container, TableRowCursor cursor, int slot)
        {
            // Start with the last body-row bottom; may be extended by the footer below.
            var pageBreakBottomY = cursor.MaxBottom;

            // Create footer proxy for current page
            if (_footerRepeats && _footerHeight > 0)
            {
                var footerY = CalculateFooterPositionAtPageBottom(container, cursor.CurrentY, slot);
                var footerProxy = CreateFooterProxy(footerY);
                if (footerProxy != null)
                {
                    await footerProxy.PerformLayout(g);
                    RecordRepeatingGroupFragmentInstance(container, footerProxy, slot);
                    // Footer is part of this page's table slice — extend clip to cover it.
                    pageBreakBottomY = footerProxy.ActualBottom;
                }
            }

            // Record after footer so the border clip includes the footer area. Keyed by the band being
            // filled, which is where this slice bottom is: FragmentPainter reads the record by the
            // fragment's own fragmentainer index, so a key naming any other band pulls a table's bottom
            // border up on a page whose slice did not end there. That was the second half of #432 - the
            // counter named band 0 while the slice bottom lay five bands below it - and it is right by
            // construction now that the band is the one the cursor reached rather than the one it counted.
            _tableBox.PageBreakBottoms ??= [];
            _tableBox.PageBreakBottoms[slot] = pageBreakBottomY;

            // css-break-3 §4.3: the break moves the row to the *next* fragmentainer, which is the one
            // after the band the content already placed ends in. Named rather than derived from an offset
            // against CurrentY, which is what could come out negative.
            var target = slot + 1;
            cursor.MoveToSlot(target, Grid(container).PageTopOf(target), PassCursorOwner(container));

            // Create new header proxy for new page. It takes no ResumeContentInset, and does not need one:
            // only a cell whose flow continues from an earlier fragmentainer owes the header its room, only
            // the row a continuation re-enters can hold one, and this arm never runs at that row.
            if (_headerRepeats && _headerHeight > 0)
            {
                var headerProxy = CreateHeaderProxy(cursor.CurrentY);
                if (headerProxy != null)
                {
                    await headerProxy.PerformLayout(g);
                    RecordRepeatingGroupFragmentInstance(container, headerProxy, target);
                    cursor.CurrentY += _headerHeight + VerticalSpacingAt(HeaderRowCountInGrid);
                    GrowMaxRightFor(cursor, headerProxy);
                }
            }

            cursor.MaxBottom = cursor.CurrentY;

            return target;
        }

        /// <summary>
        /// Takes the break before the table's closing footer where the band it would be drawn in has no
        /// room left for it, and opens the next one with the header this table repeats.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Only a footer <see href="https://www.w3.org/TR/css-tables-3/#repeated-headers">§6.2</see>
        /// declined to repeat can get here, and the reason is the declining: the room a repeating footer
        /// needs is reserved out of every band the table spans, so its last row stops clear of the foot,
        /// while a declined one is placed straight after a last row that may have run all the way down.
        /// Measured before this existed as <b>1.2pt past the band</b> on four consecutive word counts of a
        /// 21-document sweep, and independently by Windows CI on an ordinary 40-row table, where the
        /// footer came out claimed by two fragmentainers at once
        /// (<see href="https://github.com/jhaygood86/PeachPDF/issues/518">#518</see>).
        /// </para>
        /// <para>
        /// Moving it whole is the only alternative to drawing it across the boundary: the group carries
        /// the UA stylesheet's <c>break-inside: avoid</c>, and even where an author has set that back to
        /// <c>auto</c> this engine cannot split a row group. Deliberately scoped to the declined case —
        /// a repeating footer's room is reserved by construction, and widening this to it would put a
        /// second decision on top of #493's placement rather than beside it.
        /// </para>
        /// <para>
        /// The three declines are the row loop's, for the same three reasons. A footer taller than the
        /// next band would only straddle again there (§4.3's ladder ends in leaving content where it is);
        /// a footer already at its band's top would leave that band empty (§4.4); and inside a
        /// multi-column column the page grid does not describe the fragmentainer being filled, so its
        /// bands answer nothing.
        /// </para>
        /// </remarks>
        /// <param name="g">the graphics context layout is running against</param>
        /// <param name="container">the container whose page grid the bands come from, or null</param>
        /// <param name="cursor">this pass's row cursor, sitting under the table's last row</param>
        private async ValueTask MoveTheClosingFooterOffABoundaryItWouldStraddle(
            Canvas g, HtmlContainerInt? container, TableRowCursor cursor)
        {
            if (_footerRepeats) return;
            if (container is null || !container.HasRealPageGrid) return;
            if (container.CurrentFragmentainer is { HasOwnBand: true }) return;

            var slot = cursor.BandReached(container, Grid(container));
            var room = _footerHeight + VerticalSpacingAt(_grid?.RowCount ?? 0);

            if (!HtmlContainerInt.FallsPast(cursor.CurrentY + room, Grid(container).BandOfSlot(slot))) return;
            if (room > Grid(container).PageBandHeightOf(slot + 1)) return;
            if (cursor.CurrentY - HtmlContainerInt.PageBoundaryEpsilon <= Grid(container).PageTopOf(slot)) return;

            // Where the table's slice on the band being left ends, which is under its last row - the same
            // record TakeBreakBeforeRow writes, and for the same reason: FragmentPainter clips the table's
            // bottom border to it, and without the entry that border is drawn across the rows below it.
            _tableBox.PageBreakBottoms ??= [];
            _tableBox.PageBreakBottoms[slot] = cursor.MaxBottom;

            var target = slot + 1;
            cursor.MoveToSlot(target, Grid(container).PageTopOf(target), PassCursorOwner(container));

            // §6.2 repeats the header on every page the table spans, and the page this break opens is one
            // of them - so the band the footer lands in gets a header too, exactly as one opened by a
            // break between two rows does.
            if (_headerRepeats && _headerHeight > 0)
            {
                var headerProxy = CreateHeaderProxy(cursor.CurrentY);

                if (headerProxy != null)
                {
                    await headerProxy.PerformLayout(g);
                    RecordRepeatingGroupFragmentInstance(container, headerProxy, target);
                    cursor.CurrentY += _headerHeight + VerticalSpacingAt(HeaderRowCountInGrid);
                    GrowMaxRightFor(cursor, headerProxy);
                }
            }

            cursor.MaxBottom = cursor.CurrentY;
        }

        /// <summary>
        /// Whether the row just placed crossed out of the band it began in and should be taken back and
        /// placed in the next one instead.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The row loop's other break arm predicts from <see cref="EstimateRowHeight"/>, one line of text
        /// per cell and blind to block content, so it misses any row whose height comes from a block. This
        /// asks the same question of what the row actually measured, which is only knowable here.
        /// </para>
        /// <para>
        /// Five things make it decline, and each is a case where moving the row would be worse than
        /// leaving it:
        /// <list type="bullet">
        /// <item><description>
        /// <b>A cell stopped.</b> The row is fragmenting rather than overflowing — it took its break where
        /// its own flow put it (css-tables-3 §6.1). The one exception is a row that avoids breaks inside it,
        /// which <see cref="AvoidedBreakCorrectionAppliesTo"/> moves instead; <see cref="TableRowCursor.Retract"/>
        /// takes back the unfinished cells that row recorded.
        /// </description></item>
        /// <item><description>
        /// <b>The row begins the band.</b> Moving it would leave the fragmentainer empty, which
        /// §4.4 forbids — cited bare because <c>#break-between</c> is the property section this file
        /// links elsewhere as §3.1, and the rule is not there — and the next
        /// band would only cut it in the same place. A row taller than a whole band lands here, which is
        /// exactly the case <see href="https://github.com/jhaygood86/PeachPDF/issues/432">#432</see> is
        /// about: it stays, overflows, and the rows after it are placed below it rather than inside it.
        /// </description></item>
        /// <item><description>
        /// <b>The next band could not hold it either.</b> §4.3's relaxation ladder ends in leaving content
        /// where it is; moving a row that will straddle again walks it down the document one band per row.
        /// </description></item>
        /// <item><description>
        /// <b>The fragmentainer has a band of its own.</b> Inside a multi-column column the page grid does
        /// not describe the fragmentainer being filled, so its bands answer nothing here.
        /// </description></item>
        /// <item><description>
        /// <b>A cell already took a forced break of its own.</b> A block inside a <c>&lt;td&gt;</c> is
        /// ordinary block-flow content — <see cref="MonolithicContent.PaginatesItsOwnContent"/> does not
        /// name a table cell — so its <c>break-before</c>/<c>break-after</c> already placed it at the real
        /// next fragmentainer's top the first time the cell laid it out; the row is laid out at its true
        /// row-top coordinate, not a provisional one a later translation corrects, so that placement is
        /// already right. Retracting and re-placing the row asks
        /// <see cref="CssBox.ForcedBreakTopFor"/> the same question again from the new top and takes the
        /// same break a second time, walking the content one fragmentainer further than the value asked
        /// for (<see href="https://github.com/jhaygood86/PeachPDF/issues/512">issue #512</see>). Declining
        /// leaves the row's already-correct geometry alone — the interior gap this leaves between the two
        /// halves is the break's own page skip, not room a later band could still use.
        /// </description></item>
        /// </list>
        /// </para>
        /// <para>
        /// A row that <i>ends</i> a <c>rowspan</c> used to be a fifth decline, because moving it meant
        /// taking back geometry belonging to a cell of an earlier row
        /// (<see href="https://github.com/jhaygood86/PeachPDF/issues/511">issue #511</see>). It is now
        /// moved like any other: <see cref="CloseSpanningCell"/> records what the row wrote to that cell so
        /// <see cref="TableRowCursor.Retract"/> can put it back, and fragments the cell rather than
        /// stretching it across the boundary the moved row opens.
        /// </para>
        /// </remarks>
        /// <param name="rowIndex">the body row just placed</param>
        /// <param name="container">the container whose page grid the bands come from, or null</param>
        /// <param name="cursor">this pass's row cursor, holding the row's real bottom</param>
        /// <param name="rowTop">where the row was placed</param>
        /// <param name="slot">the band it was placed in</param>
        /// <param name="pageHeight">
        /// this table's own effective page height - see <see cref="WillCrossPageBoundary"/>'s own remarks
        /// on why this, not <c>container.PageSize.Height</c>, is the check that actually says whether this
        /// table's row loop paginates at all.
        /// </param>
        private bool StraddleCorrectionAppliesTo(
            int rowIndex, HtmlContainerInt? container, TableRowCursor cursor, double rowTop, int slot, double pageHeight)
        {
            if (rowIndex <= ResumeRowIndex || cursor.Stopped) return false;
            if (container is null || pageHeight >= double.MaxValue - 1) return false;
            if (container.CurrentFragmentainer is { HasOwnBand: true }) return false;

            if (!HtmlContainerInt.FallsPast(cursor.MaxBottom, Grid(container).BandOfSlot(slot))) return false;

            if (rowTop - HtmlContainerInt.PageBoundaryEpsilon <= Grid(container).PageTopOf(slot)) return false;

            if (RowHoldsAnInternalForcedBreak(_bodyRows[rowIndex])) return false;

            return cursor.MaxBottom - rowTop <= RoomForARowIn(container, slot + 1);
        }

        /// <summary>
        /// Whether a row that avoids breaks inside it (<c>break-inside: avoid</c> on the row or one of its
        /// cells, css-break-3 §3.2) but had a cell stop at the band's foot is moved whole into the next band
        /// instead (#1835).
        /// </summary>
        /// <remarks>
        /// <see cref="StraddleCorrectionAppliesTo"/> declines every stopped row, so without this a row whose
        /// cells fragment between their lines is cut there whatever it declares. Moved at most once, like the
        /// straddle correction: a row no fresh band holds stops again where it lands, which is §4.4's relaxation
        /// of the avoid rather than a loop. The first body row in its band is never moved: above it is only the
        /// band's top, a repeated header or the table's own head, and moving it would leave those behind alone.
        /// That includes the row a continuation re-enters, which begins its band by construction. The column
        /// decline is the straddle correction's. A table inside another table's cell is moved like any other:
        /// inside a row the enclosing table slices, its rows are laid out in that row's own coordinates
        /// (<see cref="RunBandGrid"/>), so a moved row begins below the enclosing repeated header (#1795, #1862).
        /// </remarks>
        private bool AvoidedBreakCorrectionAppliesTo(
            int rowIndex, HtmlContainerInt? container, TableRowCursor cursor, int slot, double pageHeight)
        {
            if (!cursor.Stopped) return false;
            if (container is null || pageHeight >= double.MaxValue - 1) return false;
            if (container.CurrentFragmentainer is { HasOwnBand: true }) return false;
            if (rowIndex == 0 || Grid(container).SlotStartingAt(_bodyRows[rowIndex - 1].Location.Y) != slot) return false;

            var row = _bodyRows[rowIndex];
            if (RowHoldsAnInternalForcedBreak(row)) return false;

            return RowAvoidsBreakInside(row);
        }

        private static bool RowAvoidsBreakInside(CssBox row)
        {
            if (BreakValues.AvoidsBreak(row.BreakInside.Value, FragmentationContext.Page)) return true;

            foreach (var cell in row.Boxes)
            {
                if (cell is not CssSpacingBox && BreakValues.AvoidsBreak(cell.BreakInside.Value, FragmentationContext.Page))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Whether something inside <paramref name="row"/>'s own cells took a forced break of its own —
        /// see the fifth decline on <see cref="StraddleCorrectionAppliesTo"/> for why that rules out
        /// moving the row.
        /// </summary>
        /// <remarks>
        /// Not the row-level break <see cref="ForcedBreakFallsBeforeRow"/> reads: that is a value on the
        /// row (or a row group it begins) read <i>before</i> the row is placed. This is read <i>after</i>,
        /// off <see cref="CssBox.PlacedByForcedBreak"/>, which only a box block flow actually placed can
        /// have set — a cell itself never does, since the table engine positions cells directly rather
        /// than through <c>CssBox.PlaceBlockChild</c>.
        /// </remarks>
        private static bool RowHoldsAnInternalForcedBreak(CssBox row)
        {
            foreach (var cell in row.Boxes)
            {
                if (cell is not CssSpacingBox && BoxOrDescendantPlacedByForcedBreak(cell)) return true;
            }

            return false;
        }

        private static bool BoxOrDescendantPlacedByForcedBreak(CssBox box)
        {
            if (box.PlacedByForcedBreak) return true;

            foreach (var child in box.Boxes)
            {
                if (BoxOrDescendantPlacedByForcedBreak(child)) return true;
            }

            return false;
        }

        /// <summary>
        /// What a band leaves a body row once the groups this table repeats on every page have taken
        /// theirs.
        /// </summary>
        /// <param name="container">the container whose page grid the band comes from</param>
        /// <param name="slot">the band to measure</param>
        private double RoomForARowIn(HtmlContainerInt container, int slot) =>
            Grid(container).PageBandHeightOf(slot) - RepeatedFooterHeight - RepeatedHeaderRoom;

        /// <summary>
        /// One band of a run of content that crosses more than one: which band, where in it the content
        /// resumes, how much of the content that band holds, and how far the content's own box has to be
        /// displaced to draw that strip there.
        /// </summary>
        /// <param name="Slot">the band</param>
        /// <param name="ContentTop">where this band's strip begins, below the room a repeated header takes</param>
        /// <param name="Depth">how much of the run this band holds</param>
        /// <param name="DrawShift">
        /// what the run's own box is displaced by on this band — the accumulated depth of the gaps the
        /// repeated groups have opened above it. Zero on the band the content began in.
        /// </param>
        private readonly record struct SpannedBand(int Slot, double ContentTop, double Depth, double DrawShift);

        /// <summary>
        /// How a run of content <paramref name="depth"/> tall, starting at <paramref name="top"/>, falls
        /// across the bands below it once each of them has given the groups this table repeats their room.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The one place that answers "which bands does this cover, and where does it resume in each" —
        /// <see cref="StateSpanningCellContinuation"/> and the too-tall row's own bottom are two readings of
        /// the same question, and they may not disagree about what a repeated group costs. Every band after
        /// the first opens at <c>PageTopOf(slot) + RepeatedHeaderRoom</c> and closes at
        /// <c>PageBottomOf(slot) - RepeatedFooterHeight</c>, which is <see cref="RoomForARowIn"/> read as a
        /// pair of edges rather than a length.
        /// </para>
        /// <para>
        /// <b>A band must always take some of the run</b>
        /// (<see href="https://www.w3.org/TR/css-break-3/#possible-breaks">css-break-3 §4.3</see>: "it must
        /// place at least some content on each fragmentainer … in order to guarantee progress through the
        /// content"). §6.2's two quarter caps keep the groups under half a uniform band between them, so a
        /// band that leaves nothing is not reachable from that route — but per-<c>@page</c> geometry can
        /// make one band far shorter than the page the caps were measured against, and a band that took
        /// nothing would not terminate. Such a band gives the run its whole height and no room to the
        /// groups, which is the same trade §4.3 makes everywhere else: the drawn result loses to the
        /// alternative of never finishing.
        /// </para>
        /// </remarks>
        /// <param name="container">the container whose page grid the bands come from</param>
        /// <param name="top">where the run begins, in document space</param>
        /// <param name="depth">how tall the run is</param>
        private List<SpannedBand> BandsSpannedBy(HtmlContainerInt container, double top, double depth)
        {
            var remaining = Math.Max(depth, 0);

            List<SpannedBand> bands = [];

            // The strips are RunBandGrid's, so a table nested in the row breaks where these end.
            foreach (var strip in RunBandGrid.Strips(Grid(container), top, RepeatedHeaderRoom, RepeatedFooterHeight))
            {
                // §4.3's progress guard (in Strips): a band that leaves this run nothing took it whole.
                if (remaining <= strip.Room || strip.Room <= 0)
                {
                    bands.Add(new SpannedBand(strip.Slot, strip.ContentTop, remaining, strip.Shift));
                    return bands;
                }

                bands.Add(new SpannedBand(strip.Slot, strip.ContentTop, strip.Room, strip.Shift));

                remaining -= strip.Room;
            }

            return bands;
        }

        /// <summary>
        /// Draws the groups this table repeats on every band its slice covers that has not already got
        /// them — the bands no break opened, which the three per-break sites cannot reach.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <see href="https://www.w3.org/TR/css-tables-3/#repeated-headers">css-tables-3 §6.2</see> repeats
        /// the groups "on each page spanned by a table", and "a break was taken here" is a different
        /// question from "does this table's slice cover this band". They agree everywhere except a band a
        /// row overflows *through*, which is the one case no pass either fills or leaves — so the set is
        /// taken from <see cref="_bandsARowOverflowedInto"/> rather than from the table's own top and
        /// bottom, for the reason recorded there.
        /// </para>
        /// <para>
        /// <b>Which bands already have theirs is read off the proxies, not counted.</b> A counter would be
        /// wrong across passes for the reason <c>TableRowCursor.SlotIndex</c> was: a continuation inherits
        /// the proxies earlier passes placed (<c>TableOncePerTableTests.AContinuation_LeavesTheProxiesAnEarlierPassPlaced</c>)
        /// but not their bookkeeping, so anything it re-derived would draw a second header on a band that
        /// already had one. The proxies are the record, and asking them by
        /// <see cref="HtmlContainerInt.SlotStartingAt"/> is asking the same question
        /// <c>FragmentRegion.Contains</c> will ask of the same rectangle later.
        /// </para>
        /// <para>
        /// <b>The room is not reserved here, because it has already been given.</b> The bands this reaches
        /// are exactly the ones whose strips <see cref="SliceARowAcrossTheBandsItOverflows"/> stated, and
        /// those strips already begin below <see cref="RepeatedHeaderRoom"/> and end above
        /// <see cref="RepeatedFooterHeight"/>. Charging the band a second time here would open a gap the
        /// width of the group with nothing in it — the failure the "a repeated group's cost is charged to
        /// every band" invariant describes, in its other direction.
        /// </para>
        /// </remarks>
        /// <param name="g">the graphics context layout is running against</param>
        /// <param name="container">the container whose page grid the bands come from, null on a measurement run</param>
        /// <param name="cursor">this pass's row cursor; only its widest edge is advanced</param>
        private async ValueTask RepeatTheGroupsOnEveryBandTheTableSpans(
            Canvas g, HtmlContainerInt? container, TableRowCursor cursor)
        {
            if (container is not { HasRealPageGrid: true }) return;
            if (container.CurrentFragmentainer is not { HasOwnBand: false }) return;

            // Not on a pass that stopped. The bands past where a mid-cell continuation gave up are not
            // bands this table *spans* yet - they are the ones it will be resumed into, and the pass that
            // resumes opens each of them with its own groups (#493, step 5a and the first header block).
            // Drawing them here closes pages this pass never reached: measured as an eighth footer on a
            // seven-page table, on a band with no slice bottom recorded to put it at.
            if (cursor.Stopped) return;

            var drawsAHeader = _headerRepeats && _headerHeight > 0;
            var drawsAFooter = _footerRepeats && _footerHeight > 0;

            if (!drawsAHeader && !drawsAFooter) return;

            if (_bandsARowOverflowedInto.Count == 0) return;

            var last = Grid(container).SlotEndingAt(cursor.MaxBottom);

            var headerBands = new HashSet<int>();
            var footerBands = new HashSet<int>();

            foreach (var proxy in _tableBox.Boxes.OfType<CssProxyBox>())
            {
                var slot = Grid(container).SlotStartingAt(proxy.Location.Y);

                if (proxy.DerivedStyle.ActualDisplay == Keywords.TableHeaderGroup) headerBands.Add(slot);
                else if (proxy.DerivedStyle.ActualDisplay == Keywords.TableFooterGroup) footerBands.Add(slot);
            }

            foreach (var slot in _bandsARowOverflowedInto.Order())
            {
                if (drawsAHeader && headerBands.Add(slot))
                {
                    var headerProxy = CreateHeaderProxy(Grid(container).PageTopOf(slot));

                    if (headerProxy != null)
                    {
                        await headerProxy.PerformLayout(g);
                        RecordRepeatingGroupFragmentInstance(container, headerProxy, slot);
                        GrowMaxRightFor(cursor, headerProxy);
                    }
                }

                // Every band but the one the table ends in. That last one is closed by step 5's footer,
                // which is drawn under the final row rather than at the page foot and runs *after* this -
                // so a footer written here would be the second on that page. The header has no such twin:
                // a band the table's last row overflows into still opens with one.
                if (drawsAFooter && slot < last && footerBands.Add(slot))
                {
                    var footerProxy = CreateFooterProxy(
                        CalculateFooterPositionAtPageBottom(container, cursor.CurrentY, slot));

                    if (footerProxy != null)
                    {
                        await footerProxy.PerformLayout(g);
                        RecordRepeatingGroupFragmentInstance(container, footerProxy, slot);

                        // Where this band's slice ends, for the same reason and in the same place as the
                        // other footer sites: FragmentPainter clips the table's bottom border to this
                        // record, and without it the border is drawn above the footer just placed under it.
                        //
                        // Deliberately inside the footer arm, as step 5a's is. A header-only table writes
                        // nothing here, so a band it merely spans does not turn
                        // CssBox.PaginatedItsOwnContentWithoutBreaking into "this table fragmented" - which
                        // would send it down a relocation path it has never taken.
                        _tableBox.PageBreakBottoms ??= [];
                        _tableBox.PageBreakBottoms[slot] = footerProxy.ActualBottom;

                        GrowMaxRightFor(cursor, footerProxy);
                    }
                }
            }
        }

        /// <summary>
        /// Slices <paramref name="row"/> across the bands it overflows, so each of them resumes it below
        /// the room the groups this table repeats take there, and grows the cursor's bottom by the gaps
        /// that opens.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The row is not resized and not moved. Content taller than a band is drawn once, from one
        /// <see cref="CssBox.Location"/>, and each fragmentainer already shows the strip of it
        /// that falls in that band — which is why a block taller than three pages slices correctly today
        /// with no machinery at all. What it cannot do unaided is <i>resume below</i> a repeated
        /// <c>&lt;thead&gt;</c>, because that makes the strips non-contiguous in document space. Each band
        /// is therefore given a displacement (<see cref="HtmlContainerInt.RecordFragmentDisplacement"/>)
        /// that puts its strip exactly where the previous one stopped.
        /// </para>
        /// <para>
        /// <b>The cursor's bottom has to grow with it.</b> The gaps are real depth on the page, so a row
        /// sliced across three bands ends lower than its own height says — and that bottom is what places
        /// every row after it, what <c>PageBreakBottoms</c> records, and what decides how many pages the
        /// document has. Leaving it at the un-sliced value put the rows after a tall row back inside its
        /// last strip.
        /// </para>
        /// <para>
        /// <b>Only where a group actually repeats.</b> With neither group repeating there is no room to
        /// leave, every band's strip is the whole band, and the displacements would all be zero — so the
        /// early return is what keeps this change confined to tables that repeat something, and is what
        /// makes it invisible to every fixture that does not.
        /// </para>
        /// </remarks>
        /// <param name="container">the container whose page grid the bands come from, null on a measurement run</param>
        /// <param name="row">the row being sliced</param>
        /// <param name="cursor">this pass's row cursor; its bottom is grown by the gaps</param>
        /// <param name="rowTop">where the row was placed</param>
        /// <returns>
        /// the bottom the row's own content reaches, where it was sliced — which is <b>not</b> the bottom
        /// it reaches on the page, since the gaps the repeated groups open lie between its strips. The
        /// cursor carries the latter, because that is what places the next row; the row's own box keeps
        /// the former, because a <c>background-image</c> or a <c>box-shadow</c> on a <c>&lt;tr&gt;</c>
        /// resolves against its unfragmented border box, and a box grown by the gaps renders stretched —
        /// the very failure this change is otherwise built to avoid. Null where nothing was sliced.
        /// </returns>
        private double? SliceARowAcrossTheBandsItOverflows(
            HtmlContainerInt? container, CssBox row, TableRowCursor cursor, double rowTop)
        {
            // The same two guards CloseSpanningCell states page-grid geometry behind: a measurement pass
            // has no grid to name, and a multi-column column is a fragmentainer the page grid cannot
            // describe.
            if (container is not { HasRealPageGrid: true }) return null;
            if (container.CurrentFragmentainer is not { HasOwnBand: false }) return null;

            if (RepeatedHeaderRoom <= 0 && RepeatedFooterHeight <= 0) return null;

            // A pass that stopped hands the rest of the table to a continuation, which places what is left
            // and opens each band with its own groups. Stating strips here would leave room on bands step
            // 5b then declines to draw anything on - the "gate both" rule, in the direction that leaves a
            // blank strip.
            if (cursor.Stopped) return null;

            // The row's *own* cells, not cursor.MaxBottom. MaxBottom is the lowest edge any cell placed so
            // far reached, and a rowspan cell reaches it only on the row that *ends* the span - a row that
            // does not contain it. Measured with a three-row span holding a 700pt block: the depth came out
            // as the spanning cell's, so the ending row (13pt of text) was the one displaced, the rows
            // actually holding the tall cell got no strips at all, and the table finished 26.4pt taller
            // than its content. A CssSpacingBox stands in for a cell an earlier row owns, so it is skipped
            // for the same reason.
            var ownBottom = double.MinValue;

            foreach (var cell in row.Boxes)
            {
                if (cell is CssSpacingBox) continue;

                ownBottom = Math.Max(ownBottom, cell.ActualBottom);
            }

            if (ownBottom <= double.MinValue) return null;

            // Where every cell is shorter than the first band they are all held to it (AlignmentBottomFor), and then the row's own height is the
            // only thing that says it goes on.
            ownBottom = Math.Max(ownBottom, rowTop + RowHeightFloor(row));

            var depth = ownBottom - rowTop;
            if (depth <= 0) return null;

            var bands = BandsSpannedBy(container, rowTop, depth);
            if (bands.Count < 2) return null;

            // Only a row §4.3 has run out of moves for - one taller than a whole band, so no page could
            // hold it and leaving it where it is was the last rung. A row that would fit the next band is
            // moved there by the straddle correction, and a table whose *first* row straddles is moved
            // whole by the epilogue's mover; slicing either draws it across pages it is about to vacate,
            // and the slice bottom recorded below then tells CssBox.PaginatedItsOwnContentWithoutBreaking
            // the table fragmented, which stops the move happening at all. Measured as a footer-only
            // table that should have moved to page 2 staying at Y=500.
            //
            // The same quantity the correction fits a row against, so the two cannot disagree about which
            // rows are movable.
            if (depth <= RoomForARowIn(container, bands[0].Slot + 1)) return null;

            // The bands step 5b owes the repeated groups to, recorded here because this is the only thing
            // that knows a row crossed one without a break falling on it. Including the band the row
            // *began* in: no break was taken there either, so while its header came from the table's own
            // top, nothing has closed it with the footer §6.2 repeats at the foot of every page the table
            // spans. Step 5b skips whatever is already drawn, so listing it costs nothing and leaving it
            // out measured as a footer on bands 1 and 2 of three.
            foreach (var band in bands)
            {
                _bandsARowOverflowedInto.Add(band.Slot);
            }

            // This run decides the row's strips again, so what an earlier one stated over the same slots
            // goes first - the same sweep, for the same reason, as DiscardContinuationShells'.
            container.ClearFragmentDisplacements(row);

            // The confinement is a block-axis question - it stops a displaced rectangle redrawing, under
            // the repeated header, the strip an earlier band already showed. So the inline axis is opened
            // a page's width either side of the row, which is wider than anything that can be drawn on the
            // page and therefore cannot cut a cell's horizontally-overflowing content. Taking the row's
            // own width instead would, and PageSize.Width is the *content* width, so it is narrower than
            // the row's own right edge and clipped the cell short.
            var margin = Math.Max(container.PageSize.Width, 1);
            var left = row.Boxes.Count > 0 ? row.Boxes.Min(b => b.Location.X) : _tableBox.Location.X;
            var right = row.Boxes.Count > 0 ? row.Boxes.Max(b => b.ActualRight) : _tableBox.ActualRight;

            foreach (var band in bands)
            {
                container.RecordFragmentDisplacement(
                    row, band.Slot, band.DrawShift,
                    new Rect(left - margin, band.ContentTop, right - left + 2 * margin, band.Depth));
            }

            // The cursor carries where the row really ends on the page - gaps included - because that is
            // what places the next row, records the slice bottom, and decides how many pages there are.
            // The row's own box does not: see the returns doc above.
            var last = bands[^1];
            cursor.MaxBottom = last.ContentTop + last.Depth;

            return ownBottom;
        }

        /// <summary>
        /// The bottom a cell is vertically aligned against: the row's own, unless the row runs past the foot of the
        /// band it begins in, and the cell's content fits above that foot.
        /// </summary>
        /// <remarks>
        /// A row taller than the band it starts in is laid out continuously and each fragmentainer shows the strip
        /// that falls in it. Centring (or bottom-aligning) a short cell in that whole height puts its content
        /// wherever the middle of the row happens to land, which can be exactly the page edge: one line straddling
        /// it, cut by the page, while the sibling cell's fragment carries on elsewhere. A cell whose content fits
        /// the band's remainder is aligned within it instead, so its content stays whole beside the first
        /// fragment of the row (css-tables-3 §6.1: the cells of a fragmented row break together). A cell whose
        /// content does not fit is aligned against the row as before, and keeps its lines' own page relocation.
        /// </remarks>
        /// <param name="cell">the cell being aligned</param>
        /// <param name="rowMaxBottom">the row's settled bottom</param>
        /// <param name="cursor">this pass's row cursor, naming the band being filled</param>
        private double AlignmentBottomFor(CssBox cell, double rowMaxBottom, TableRowCursor cursor)
        {
            if (_isVertical) return rowMaxBottom;
            if (_tableBox.HtmlContainer is not { HasRealPageGrid: true } container) return rowMaxBottom;
            if (container.CurrentFragmentainer is not { HasOwnBand: false }) return rowMaxBottom;

            var bandBottom = Grid(container).PageBottomOf(cursor.SlotIndex) - RepeatedFooterHeight;

            return rowMaxBottom > bandBottom && cell.ActualBottom <= bandBottom
                ? bandBottom
                : rowMaxBottom;
        }

        /// <summary>
        /// States the part of each cell <see cref="AlignmentBottomFor"/> held to the row's first band in every later band the row overflows into, so
        /// that its background and borders run to the end of the row (css-tables-3 §6.1) and its overflow is clipped there.
        /// </summary>
        /// <remarks>
        /// Stated once the row is placed for good, and only for one too tall for any band: a row that would fit the next one may still be moved
        /// there, with its table, and what was stated for it would stay behind.
        /// </remarks>
        /// <param name="container">the container holding this layout's emitter, null on a measurement run</param>
        /// <param name="cursor">this pass's row cursor</param>
        /// <param name="rowTop">where the row was placed</param>
        /// <param name="rowBottom">the bottom it reached before it was sliced</param>
        /// <param name="slicedRowBottom">what <see cref="SliceARowAcrossTheBandsItOverflows"/> returned for it</param>
        private void StateTheRestOfTheCellsHeldToTheirFirstBand(
            HtmlContainerInt? container, TableRowCursor cursor, double rowTop, double rowBottom, double? slicedRowBottom)
        {
            if (container is null || cursor.Stopped || _cellsHeldToTheirFirstBand.Count == 0) return;
            if ((slicedRowBottom ?? rowBottom) - rowTop <= RoomForARowIn(container, cursor.SlotIndex + 1)) return;

            foreach (var cell in _cellsHeldToTheirFirstBand)
            {
                if (slicedRowBottom is not { } ownBottom)
                {
                    StateSpanningCellContinuation(container, cell, cursor.SlotIndex, Grid(container).SlotEndingAt(rowBottom), rowBottom);
                    continue;
                }

                // A sliced row is laid out in one piece and each strip of it drawn displaced, so the part is stated where the piece has it.
                foreach (var band in BandsSpannedBy(container, rowTop, ownBottom - rowTop))
                {
                    if (band.Slot <= cursor.SlotIndex || band.Depth <= 0) continue;

                    container.RecordContinuationShell(
                        cell, band.Slot,
                        new Rect(cell.Location.X, band.ContentTop - band.DrawShift, cell.ActualRight - cell.Location.X, band.Depth));
                }
            }
        }

        /// <summary>
        /// Discards the continuation geometry an earlier run of this table's row loop stated, from
        /// <paramref name="fromSlot"/> on or — with no slot — in every slot.
        /// </summary>
        /// <param name="container">the container holding this layout's emitter, null on a measurement run</param>
        /// <param name="fromSlot">the first slot this run decides again, or null for all of them</param>
        private void DiscardContinuationShells(HtmlContainerInt? container, int? fromSlot)
        {
            if (container is null) return;

            foreach (var row in _bodyRows)
            {
                // A row's own strips are stated per band exactly as a finished cell's shell is, and are
                // re-decided by the same runs, so they are swept by the same walk rather than a parallel
                // one - see SliceARowAcrossTheBandsItOverflows.
                container.ClearFragmentDisplacements(row, fromSlot);

                foreach (var cell in row.Boxes)
                {
                    container.ClearContinuationShells(cell, fromSlot);
                }
            }
        }

        /// <summary>
        /// The left edge of a cell that starts <paramref name="x"/> along the columns and is <paramref name="width"/> wide: where the columns run left to right
        /// it is <paramref name="x"/>, and in a <c>direction: rtl</c> table (CSS Tables 3: the columns run from the right) the cell is placed the same
        /// distance from the right edge of the columns instead. The leading and trailing spacing are outside the columns, so the mirror is about them alone.
        /// </summary>
        /// <param name="x">where the cell starts if the columns run left to right</param>
        /// <param name="width">the cell's width over the columns it spans</param>
        /// <param name="startX">where the columns begin, after the table's leading border and spacing</param>
        private double MirrorColumnAxis(double x, double width, double startX)
        {
            if (_isVertical || _tableBox.Direction.Value != DirectionMode.Rtl) return x;

            var span = 0.0;

            for (var column = 0; column < _columnWidths!.Length; column++)
            {
                span += _columnWidths[column];
                if (column < _columnWidths.Length - 1 && !IsColumnCollapsed(column)) span += HorizontalSpacingAt(column + 1);
            }

            return startX + span - (x - startX) - width;
        }

        /// <summary>
        /// Lays one row's cells out at <paramref name="cursor"/>'s current position, advancing the
        /// cursor's <see cref="TableRowCursor.MaxRight"/>/<see cref="TableRowCursor.MaxBottom"/> over them.
        /// </summary>
        /// <param name="g">the graphics device to measure with</param>
        /// <param name="row">the row whose cells are being placed</param>
        /// <param name="startX">the table's own content left edge, where each row's first cell starts</param>
        /// <param name="cursor">where the row loop has got to; read and advanced</param>
        private async ValueTask LayoutBodyRow(Canvas g, CssBox row, double startX, TableRowCursor cursor)
        {
            _cellsHeldToTheirFirstBand.Clear();

            // Issue #166's "leaks past the table's own subtree" symptom: a <tr> is never itself given a
            // PerformLayout/PerformLayoutPrologue call (only its cells are, in the loop below) - only
            // this engine ever positions a row, so nothing else ever sets its UsedPageName either, and
            // it stays at CssBox's own compile-time default (empty) forever. A cell then inherits from
            // its row (ParentBox?.UsedPageName) exactly as PerformLayoutPrologue's own inheritance rule
            // says it should, correctly per that rule but WRONGLY in outcome: it inherits the row's
            // never-set empty name instead of the table's real one, computes a spurious pageNameChanged,
            // and registers a bogus reversion mid-table - which is what corrupted ActivePageName for
            // whatever ordinary block-flow content came after the table. Setting it here, from the same
            // ancestor-chain walk ForcedBreakFallsBeforeRow's own break decision already uses, gives
            // every cell the correct value to inherit before any of them lay out.
            row.UsedPageName = ProspectiveUsedPageNameFor(row);

            var currentY = cursor.CurrentY;
            var rowIndex = cursor.RowIndex;
            var rowSpannedBoxes = cursor.RowSpannedBoxes;

            var currentX = startX;
            var rowMaxBottom = cursor.MaxBottom;

            // A row with no cells has no height, but it is a row: it ends where it starts, with a border-spacing on either side. Without this, the row after an
            // empty first one was placed from the top of the page, and the empty one reached from there.
            if (row.Boxes.Count == 0 && _columnCount > 0)
            {
                row.Location = _isVertical ? new PaintPoint(currentY, startX) : new PaintPoint(startX, currentY);
                rowMaxBottom = Math.Max(rowMaxBottom, currentY);
            }

            var rowMaxRight = cursor.MaxRight;

            // Whether a cell can have a part in more than one fragmentainer that one coordinate space describes: not a vertical table, whose row loop
            // never fragments, nor one in a multi-column column, where the next part of a cell is beside the first rather than below it.
            var onThePageGrid = !_isVertical && _tableBox.HtmlContainer is { HasRealPageGrid: true, CurrentFragmentainer: { HasOwnBand: false } };

            // The next grid column this row's own Boxes list is expected to reach, absent any gap - see
            // the skip-forward below for why this can fall behind columnIndex.
            var expectedColumn = 0;

            // The cells of this row that ran out of fragmentainer, which the two steps below have to leave
            // alone: a cell whose content continues elsewhere has no leftover room in this fragment to
            // distribute, and its box does not describe its content.
            var stoppedCells = new List<CssBox>();

            // The cells of this row that an earlier fragmentainer finished. css-tables-3 §6.1 has their
            // boxes continue with the row's, so this row states the geometry they occupy here - nothing
            // can read it off them, because a continuation deliberately leaves their one Location naming
            // the fragmentainer that placed them, and a cell that finished is indistinguishable from one
            // no pass entered by geometry alone.
            var finishedCells = new List<(CssBox Cell, double Left, double Width)>();

            foreach (var cell in row.Boxes)
            {
                var rowSpan = GetRowSpan(cell);
                var columnIndex = GetCellRealColumnIndex(cell);

                if (columnIndex >= _columnWidths!.Length)
                    break;

                var colSpan = ColSpanOf(cell);
                var width = GetCellWidth(columnIndex, cell);
                // A column with `visibility: collapse` is removed from the table (CSS 2.1 §17.5.5): its cells take no room, and they
                // paint nothing either. A cell does not inherit from its column, so without this the text of a cell that has been
                // given no width was still drawn, over the cell that closed the gap.
                if (IsColumnCollapsed(columnIndex) && cell.Visibility.Value != Visibility.Collapse)
                    cell.Visibility = CssProperty<Visibility>.FromValue("collapse", Visibility.Collapse);


                // A rowspan cell opened by an earlier row of this same row-group can occupy a column this
                // row's own Boxes list has no entry for at all - no CssSpacingBox placeholder stands in
                // for it, since InsertEmptyBoxes never pads a detached header's/footer's own rows (see
                // GetCellRealColumnIndex's own remarks, issue #740). currentX otherwise only ever advances
                // one Boxes-list entry at a time and would never account for that column's width, so any
                // gap between where the row loop expected to be and this cell's real column is walked here
                // first - the same width-plus-trailing-spacing a real cell in that column would have
                // advanced by, one column at a time.
                for (var skipped = expectedColumn; skipped < columnIndex; skipped++)
                {
                    currentX += _columnWidths![skipped];
                    currentX += IsColumnCollapsed(skipped) ? 0 : HorizontalSpacingAt(skipped + 1);
                }
                expectedColumn = columnIndex + colSpan;
                var logicalStartX = currentX;

                // A cell contributes no border-spacing slot of its own when the last column it spans
                // is collapsed - GetWidthSum leaves that same slot out of the table's own width. This
                // is keyed on the span's last column rather than CellOccupiesOnlyCollapsedColumns so a
                // colspan cell straddling a collapsed and a visible column (issue #667) is handled too:
                // the slot is owed only when the cell's own trailing edge lands on a visible column.
                var spacingAfterCell = IsColumnCollapsed(columnIndex + colSpan - 1)
                    ? 0
                    : HorizontalSpacingAt(columnIndex + colSpan);

                // A cell an earlier pass finished has its whole content in the fragment that pass emitted,
                // so this one places nothing for it: not its position, not its content, not its alignment.
                // Only the column cursor moves on, which is what keeps the cells beside it in their
                // columns. The distinction this rests on is the record's - see TableRowCursor.FinishedCells
                // for why a finished cell and one no pass entered cannot be told apart without it.
                if (cursor.FinishedOnAnEarlierPass(cell))
                {
                    // Still finished, and this pass's own record has to say so - see CarryForwardFinished
                    // for what a record that forgets costs.
                    cursor.CarryForwardFinished(cell);

                    // Its content is done, but its own height can run on past the page it was placed on (a cell with a `height` beside one whose
                    // text splits), and then the row is still that tall (CSS 2.1 §17.5.3), or the rows after it are drawn over the cell.
                    if (onThePageGrid && GetRowSpan(cell) == 1 && cell is not CssSpacingBox && cell.ActualBottom > currentY)
                        rowMaxBottom = Math.Max(rowMaxBottom, cell.ActualBottom);

                    // A rowspan placeholder reaches this arm too - LayoutBodyRow records every cell it
                    // enters as finished or not, spacers included - and states nothing here. It is
                    // constructed with a bare tag and never inherits style, so it has no border or
                    // background for a continuation to draw; the geometry §6.1 wants belongs to the cell
                    // it stands in for, which lives in an earlier row and continues on its own terms.
                    if (cell is not CssSpacingBox)
                        finishedCells.Add((cell, MirrorColumnAxis(currentX, width, startX), width));

                    rowMaxRight = Math.Max(rowMaxRight, currentX + width);
                    currentX += width + spacingAfterCell;
                    continue;
                }

                // Where a cell that continues an earlier fragment goes is the same question
                // CssBox.ResumeInTheNextFragmentainer answers for every other box, and it has the same two
                // answers. On the page grid the cell keeps the one Location its first fragment was built
                // from: a box has exactly one, so writing this pass's row top into it retracts that
                // fragment's geometry - and the emitter, told the box moved, rebuilds the fragmentainer
                // from where the box is now and finds nothing of it there. Measured as a whole table
                // disappearing from the page it began on. Where this pass's own content goes is the flow's
                // question, which CssLayoutEngine.CreateLineBoxes already answers from the fragmentainer's
                // own content top.
                //
                // Inside a fragmentainer with a band of its own - a multi-column column - the cell does
                // move, for the reason that method gives: columns differ in exactly the axis the page grid
                // holds constant, so a continuation left where it was would be laid out over the fragment
                // it just left. The row cursor is already in the column's own space there, so the ordinary
                // placement below is the right one.
                if (!cursor.ResumedFromAnEarlierPass(cell)
                    || _tableBox.HtmlContainer?.CurrentFragmentainer is { HasOwnBand: true })
                {
                    // currentX is always the column axis (physical Y for a vertical table), currentY
                    // always the row axis (physical X) - swapped into the correct PaintPoint slot here, the
                    // one place logical and physical coordinates actually meet. See the axis-mapping
                    // fields' own remarks for why this assumes forward growth even for vertical-rl.
                    cell.Location = _isVertical ? new PaintPoint(currentY, currentX) : new PaintPoint(MirrorColumnAxis(currentX, width, startX), currentY);
                    // A row laid out again over cells an earlier run placed - a §4.3 relocation of the whole table after a
                    // cell's own break - starts from no height of its own: ActualBottom is the location plus a stored height,
                    // so moving the location alone leaves the cell as tall as it was where it first broke, and the row, the
                    // table and everything after it carry the gap that run's break left inside the cell.
                    if (!_isVertical) cell.ActualBottom = cell.Location.Y;
                }

                // width is the cell's column-axis extent (from _columnWidths[], physical Y for a vertical
                // table) - ActualBottom for a vertical table, ActualRight otherwise.
                if (_isVertical) cell.ActualBottom = cell.Location.Y + width;
                else cell.ActualRight = cell.Location.X + width;

                // A cell an earlier pass stopped part-way through continues from its own record rather
                // than from the start - the cells of one row are §2.1 parallel flows, so each has its own
                // stopping point and the ones that finished are simply not in the carried list.
                if (cursor.CarriedTokenFor(cell) is { } carried) cell.ResumeAt(carried, null);

                // This cell's position is this engine's own decision, not block flow's - the same #166
                // boundary that stops a break value travelling out of a cell (BreakPropagation.CanTravelOutOf)
                // - so the flag says the same thing to its epilogue that CssLayoutEngineFlex/Grid's own
                // commit pass already says to a flex/grid item's (ItemContentCommit.CommitLayout): the §4.3
                // movers (avoid/monolithic, widows/orphans, the keep-with-next retry) all answer "this box
                // does not fit, so lay it out again somewhere else" by re-running its own content layout in
                // place - CssBox.ResolveBlockChildOffset never actually moves a table-cell-display box, so
                // the retry cannot honour what it decided, only repeat the layout at the same top. Every
                // <td>'s UA-default overflow:hidden (CssDefaults) already makes MonolithicContent.IsMonolithic
                // true for it, so without this every cell whose content reaches a page boundary took that
                // retry - silently dropping a forced break inside it the second time through, since the
                // break's own one-shot latch (CssBox.PlacedByForcedBreak) was already spent by the first run
                // (issue #512).
                cell.PositionAssignedByEngine = true;
                try
                {
                    await cell.PerformLayout(g);
                }
                finally
                {
                    cell.PositionAssignedByEngine = false;
                }

                // A cell's own auto-height content-flow resolution (CssLayoutEngine.CreateLineBoxes, which
                // runs as part of PerformLayout above, well before ApplyHeight) discards whatever this loop
                // pre-set above for ActualBottom along the column axis (physical Y for a vertical table) and
                // replaces it with the cell's own content-driven bottom - correct per CSS 2.1 §10.6.3 for an
                // ordinary block box, but CSS 2.1 §17.5.3 makes a table cell's own height the *larger* of its
                // content height and its column's assigned extent, not its content height alone (issue
                // #836). Re-asserting the floor here recovers it, mirroring exactly what ApplyHeight already
                // does for a cell's own *explicit* height (Math.Max against content) - this is that same
                // floor, sourced from the table algorithm's column-width decision instead of the cell's own
                // `height` property, for the auto-height case ApplyHeight has no explicit value to float
                // against.
                //
                // A CssSpacingBox needs this floor unconditionally, not just when its own height is auto: it
                // is built with a bare "none" tag and never inherits style (its own doc comment), so its own
                // WritingMode stays at the CSS initial value (horizontal-tb) even inside a vertical table -
                // its ActualBottom is the one PerformLayout's ordinary auto-height-from-empty-content
                // resolution always collapses back to Location.Y, since for a horizontal-tb box that field is
                // the content-auto-resolved one, not the engine-controlled row-axis extent it is here.
                // Harmless for horizontal-tb, where the same resolution instead targets ActualRight - a field
                // this loop never pre-sets before layout in the first place, so there is nothing for it to
                // clobber. Re-asserting is safe there regardless of Math.Max: a spacer has no content of its
                // own to lay out, so ActualBottom can only have collapsed to Location.Y, never grown past it.
                // Found by rendering a real vertical-rl table with a rowspan cell and looking at the result -
                // a row-axis-degenerate spacer put the row after the spanned one back at the spanned column's
                // own position instead of after it, corrupting every collapsed-border segment whose span
                // depended on that row's own geometry (GetGridLineY reads grid.RowAt/CellAt directly).
                // This floor runs before the PendingBreakToken correction below on purpose: a vertical
                // table's own pageHeight is forced to double.MaxValue (see this class's pagination-cursor
                // setup), so no cell reached from this loop ever stops mid-fragment - PendingBreakToken is
                // always null here, and the two Math.Max calls never actually compete over the same cell.
                if (_isVertical) cell.ActualBottom = Math.Max(cell.ActualBottom, cell.Location.Y + width);

                // Did this cell finish? Asked here because here is the only place the answer exists: a
                // box's record is cleared at the start of its next layout, and the engine's whole-table
                // pre-checks can restart this loop over the same cells. Recorded, not acted on - the loop
                // still places every remaining row, which is what keeps this step behaviour-neutral while
                // the engine runs with the fragmentainer detached and no cell can answer yes.
                cursor.RecordIfUnfinished(cell);

                // A cell that stopped never reached the line that would have set its own ActualBottom
                // (CssLayoutEngine.CreateLineBoxes returns on the break before it), so the box still holds
                // the pre-flow value its placement gave it - its own top. Two steps below read that as the
                // cell's height: the row's own MaxBottom, and the vertical alignment, which distributes
                // (box bottom - content bottom) and so pushes a whole fragment's worth of lines *up* out
                // of the fragmentainer being filled. Measured with the monolithic gate lifted: a 244-word
                // <td> put its first line 104pt above the document origin and emitted 121 of its words.
                //
                // What the cell's fragment is worth here is where its content actually reached, and there
                // is no leftover room to distribute at all - a cell that continues elsewhere overfills its
                // fragment by definition, which is why the alignment is skipped rather than re-based.
                if (cell.PendingBreakToken is not null)
                {
                    stoppedCells.Add(cell);
                    cell.ActualBottom = Math.Max(cell.ActualBottom, CssBox.GetMaximumBottom(cell, 0d));
                }

                // Track max bottom
                if (cell is CssSpacingBox sb)
                {
                    if (sb.EndRow == rowIndex)
                    {
                        // rowMaxBottom is the row's own row-axis extent (physical X for a vertical
                        // table, matching the non-spanning case's own _isVertical branch right below) -
                        // ActualRight, not ActualBottom, is that extent there too.
                        rowMaxBottom = Math.Max(rowMaxBottom, _isVertical ? sb.ExtendedBox.ActualRight : sb.ExtendedBox.ActualBottom);
                    }
                }
                else
                {
                    switch (rowSpan)
                    {
                        case 1:
                            // rowMaxBottom tracks the row's own row-axis extent (physical X for a
                            // vertical table, since rows run along physical X) - ActualRight, not
                            // ActualBottom, is that extent there.
                            rowMaxBottom = Math.Max(rowMaxBottom, _isVertical ? cell.ActualRight : cell.ActualBottom);
                            break;
                        case > 1:
                            {
                                // Same mapping InsertEmptyBoxes' placeholders use (GetEffectiveEndRowIndex),
                                // so a span crossing a collapsed row closes on the same row here as the
                                // CssSpacingBox that stands in for it there (issue #665).
                                var endRow = GetEffectiveEndRowIndex(rowIndex, rowSpan);
                                if (!rowSpannedBoxes.TryGetValue(endRow, out var rowSpannedBoxesForRow))
                                {
                                    rowSpannedBoxesForRow = [];
                                    rowSpannedBoxes[endRow] = rowSpannedBoxesForRow;
                                }
                                // Once: a pass that resumes this row has the list carried over from the pass before (the cursor
                                // re-seeds it from the token), so a cell re-placed on every pass would be listed once more each
                                // time, and the token's content equality - the driver's no-progress test - would never see two
                                // passes as the same.
                                if (!rowSpannedBoxesForRow.Contains(cell)) rowSpannedBoxesForRow.Add(cell);
                                break;
                            }
                    }
                }

                // rowMaxRight/currentX track the column-axis extent within this row (physical Y for a
                // vertical table) - ActualBottom, not ActualRight, is that extent there.
                var cellColumnAxisEdge = _isVertical ? cell.ActualBottom : cell.ActualRight;
                rowMaxRight = Math.Max(rowMaxRight, cellColumnAxisEdge);
                // In an rtl table the cell sits mirrored, but the cursor runs along the columns from where they begin.
                currentX = !_isVertical && _tableBox.Direction.Value == DirectionMode.Rtl
                    ? logicalStartX + width + spacingAfterCell
                    : cellColumnAxisEdge + spacingAfterCell;
            }

            // CSS 2.1 §17.5.3: a row's own explicit height/min-height, and any per-row floor a prior
            // measurement pass computed when the table's own explicit height exceeded its rows' natural
            // total (see PerformLayout), only ever RAISE rowMaxBottom - never shrink it below what the
            // row's real cell content above already requires. Applied before both the spanning-cell band
            // check and the vertical-alignment loop below, so every cell this row aligns (and any cell
            // whose own content might still straddle a page boundary here) sees the final, floor-applied
            // value - mirroring the identical "raise, never shrink" carve-out ApplyHeight already gives a
            // table cell.
            //
            // A row that continues here from an earlier page has had part of its height there, so the height counts from where the row began, not
            // from this page's top. Counted again from here, a 380pt row whose text split at 300pt came out 580pt tall.
            var rowHeightFloor = RowHeightFloor(row);
            if (rowHeightFloor > 0)
            {
                var beganAt = currentY;
                if (onThePageGrid)
                {
                    foreach (var cell in row.Boxes)
                    {
                        if (cell is CssSpacingBox || !(cursor.ResumedFromAnEarlierPass(cell) || cursor.FinishedOnAnEarlierPass(cell))) continue;

                        beganAt = cell.Location.Y;
                        break;
                    }
                }

                rowMaxBottom = Math.Max(rowMaxBottom, beganAt + rowHeightFloor);
            }

            // Row baselines (CSS 2.1 §17.5.3 / css-tables-3 §7.8): a `vertical-align: baseline` cell
            // aligns its own baseline with the row's, rather than its top or bottom - the row's baseline
            // being the largest top-to-baseline distance (the "ascent") among the row's own baseline
            // cells. Scoped to rowSpan == 1 cells only, matching the ordinary (non-spanning) alignment
            // loop below (`GetRowSpan(cell) == 1`) - a spanning cell's height crosses rows this one row's
            // baseline cannot answer for, and CloseSpanningCell closes it on its own terms instead. Also
            // excludes exactly what that loop excludes before it ever reaches the rowSpan == 1 branch: a
            // cell finished on an earlier fragmentainer pass, one that stopped mid-fragment, and one
            // resuming a fragment an earlier pass opened - none of those has settled, natural geometry of
            // its own for this pass to measure.
            //
            // This is the only place a baseline cell's natural height is still readable: the main
            // alignment loop below is about to overwrite every rowSpan == 1 cell's ActualBottom with the
            // row's own (possibly just-grown-for-this) extent.
            double? rowBaselineAscent = null;
            if (!_isVertical)
            {
                // Only a cell with real in-flow content to shift can ever need the row to grow for it -
                // one with none (CssLayoutEngine.CellBaselineInfo's HasInFlowContent false) contributes
                // its virtual ascent to the row's own baseline below, same as any other, but is never
                // actually moved (ApplyCellVerticalAlignment's own guard), so it needs no entry here.
                var shiftableCells = new List<(CssBox Cell, double Ascent)>();

                foreach (var cell in row.Boxes)
                {
                    if (cell is CssSpacingBox) continue;
                    if (GetRowSpan(cell) != 1) continue;
                    if (cell.VerticalAlign.Value.Keyword != VerticalAlignment.Baseline) continue;
                    if (cursor.FinishedOnAnEarlierPass(cell)) continue;
                    if (stoppedCells.Contains(cell) || cursor.ResumedFromAnEarlierPass(cell)) continue;

                    var (ascent, hasInFlowContent) = CssLayoutEngine.CellBaselineInfo(cell);
                    rowBaselineAscent = rowBaselineAscent is { } current ? Math.Max(current, ascent) : ascent;

                    if (hasInFlowContent) shiftableCells.Add((cell, ascent));
                }

                // The row's own cell-content tracking above (rowMaxBottom) already covers every cell's
                // natural height, baseline cells included - but shifting a baseline cell's content down
                // to line it up with the row's tallest ascent can push its own bottom past that natural
                // height, and the row has to grow to still hold it (css-tables-3 §7.8's own example: a
                // short-padding cell's content, pushed down to match a tall-padding sibling's baseline,
                // needs the room that push costs). Measured as this cell's own already-settled
                // ActualBottom plus exactly the shift it is about to receive - not as a row-wide
                // ascent-plus-descent sum, which double-counts whenever two baseline cells split their
                // own natural height between ascent and descent differently (same total, different
                // split): the sum of one cell's largest ascent and a different cell's largest descent
                // can overstate what either cell alone actually needs.
                if (rowBaselineAscent is { } maxAscent)
                {
                    foreach (var (cell, ascent) in shiftableCells)
                    {
                        var shift = maxAscent - ascent;
                        if (shift > 0d) rowMaxBottom = Math.Max(rowMaxBottom, cell.ActualBottom + shift);
                    }
                }
            }

            // Vertical alignment
            IEnumerable<CssBox> boxesToVerticallyAlign = row.Boxes;
            if (rowSpannedBoxes.TryGetValue(rowIndex, out var boxesThatEndOnRow))
            {
                boxesToVerticallyAlign = boxesToVerticallyAlign.Union(boxesThatEndOnRow);
            }

            // A spanning cell whose own content overflows into this row's own band has to raise the
            // row for every cell in it, not just itself - ordinary (unpaginated) table layout grows
            // every row a tall rowspan cell spans, and the loop below would otherwise give this row's
            // other cells only rowMaxBottom, the smaller value TableRowCursor.MaxBottom tracking
            // deliberately settled for without the spanning cell (needed so the straddle correction can
            // still move this row - see RecordForeignWrite). Asked before that loop runs, and before
            // CloseSpanningCell answers the same question for the spanning cell itself, so every cell
            // this row aligns sees the one, final rowMaxBottom.
            //
            // !_isVertical: SpanningCellBandGeometry reads cell.Location.Y/GetMaximumBottom, both the
            // physical-Y page-band axis - meaningless for a vertical table, whose own row axis is
            // physical X and has no relationship to the page grid's physical-Y bands. Same scope boundary
            // CloseSpanningCell's own pagination arm below already draws for the identical reason (#762).
            if (!_isVertical
                && boxesThatEndOnRow is { Count: > 0 }
                && _tableBox.HtmlContainer is { HasRealPageGrid: true } alignmentContainer
                && alignmentContainer.CurrentFragmentainer is { HasOwnBand: false })
            {
                var slot = cursor.SlotIndex;

                foreach (var spanningCell in boxesThatEndOnRow)
                {
                    if (cursor.FinishedOnAnEarlierPass(spanningCell)) continue;

                    var (cellSlot, contentBottom, contentSlot) =
                        SpanningCellBandGeometry(spanningCell, alignmentContainer);

                    if (cellSlot < slot && contentSlot >= slot)
                    {
                        rowMaxBottom = Math.Max(rowMaxBottom, contentBottom);
                    }
                }
            }

            // The cells this row gives their final height, whose absolutely positioned boxes are placed again below.
            List<CssBox>? closedCells = null;

            foreach (var cell in boxesToVerticallyAlign)
            {
                // Nothing of this cell belongs to this fragmentainer, so neither does its geometry: giving
                // it this fragment's bottom and re-aligning against that would drag the content an earlier
                // pass emitted down onto this page. Exempted when the cell is ending its span on *this*
                // row (boxesThatEndOnRow): TableRowCursor._carriedFinished is seeded once, when a resumed
                // pass re-enters this cell's *opening* row, and is never cleared for the rest of that
                // pass - so a cell finished trivially (by its own content, or by an unrelated sibling
                // whose own resumption re-ran the whole row) on that earlier row still reads as finished
                // here, several rows later, on the one row that actually has to close it. Without the
                // exemption CloseSpanningCell is never entered for it at all (issue #593).
                if (cursor.FinishedOnAnEarlierPass(cell) && !(boxesThatEndOnRow?.Contains(cell) ?? false)) continue;

                if (cell is CssSpacingBox spacer)
                {
                    if (spacer.EndRow == rowIndex)
                    {
                        CloseSpanningCell(g, spacer.ExtendedBox, cursor, rowMaxBottom);
                        (closedCells ??= []).Add(spacer.ExtendedBox);
                    }
                }
                else if (boxesThatEndOnRow?.Contains(cell) ?? false)
                {
                    // Asked before the resumed/stopped arm below, and that order is load-bearing rather
                    // than incidental: a cell reaching here belongs to an *earlier* row, so
                    // TableRowCursor.ResumedFromAnEarlierPass can still answer true for it - matched by
                    // reference against a carried record this pass's own resumption seeded while placing
                    // that earlier, opening row, several rows before this one. The record is never cleared
                    // once that row consumes it, so asking the resumed/stopped question first read that
                    // stale match and skipped closing the cell's box entirely for the rest of the pass -
                    // measured as CloseSpanningCell never once entered for a cell whose own content took
                    // more than one resumption pass to finish (issue #521's exact shape).
                    //
                    // skipFinishedGuard: true - the guard above already exempted this cell from the same
                    // stale FinishedOnAnEarlierPass question for the same reason (issue #593); asking it
                    // again inside CloseSpanningCell would just re-apply the stale answer and silently
                    // no-op the close instead of skipping it, which is worse.
                    CloseSpanningCell(g, cell, cursor, rowMaxBottom, skipFinishedGuard: true);
                    (closedCells ??= []).Add(cell);
                }
                else if (stoppedCells.Contains(cell) || cursor.ResumedFromAnEarlierPass(cell))
                {
                    // Only a cell whose fragment both opens and closes in this fragmentainer has leftover
                    // room of its own to distribute. One that continues elsewhere overfills its fragment by
                    // definition, and one that *continues an earlier* fragment had where its content sits
                    // settled by the pass that opened it - re-aligning that drags content an earlier
                    // fragmentainer has already emitted onto this page, which is a whole line drawn on two
                    // pages rather than a cosmetic shift. Asked after the CssSpacingBox and boxesThatEndOnRow
                    // arms rather than beside the FinishedCells guard above, because a spacer that stopped
                    // still has to align the cell it stands in for, and a spanning cell ending this row must
                    // reach CloseSpanningCell even where it also - falsely, for this row - answers resumed.
                    //
                    // One that ends here still runs to the bottom of the row's fragment, as every other cell of the row does (css-tables-3 §6.1), so its
                    // background and borders do not stop at its last line.
                    if (onThePageGrid && !stoppedCells.Contains(cell) && GetRowSpan(cell) == 1)
                    {
                        cell.ActualBottom = Math.Max(cell.ActualBottom, rowMaxBottom);
                        (closedCells ??= []).Add(cell);
                    }

                    continue;
                }
                else if (GetRowSpan(cell) == 1)
                {
                    // rowMaxBottom is the row's own settled row-axis extent (physical X for a vertical
                    // table - see its own tracking above), so growing the cell to match is ActualRight
                    // there, not ActualBottom.
                    if (_isVertical) cell.ActualRight = rowMaxBottom;
                    else cell.ActualBottom = AlignmentBottomFor(cell, rowMaxBottom, cursor);
                    if (!_isVertical && cell.ActualBottom < rowMaxBottom) _cellsHeldToTheirFirstBand.Add(cell);
                    CssLayoutEngine.ApplyCellVerticalAlignment(g, cell, _isVertical, rowBaselineAscent);
                    (closedCells ??= []).Add(cell);
                }
            }

            // A box placed by its top or bottom against a cell was placed when the cell had only its content height. The row has given the cell its
            // height now, so the box is placed again against it (css-tables-3 §4.2). A table that finishes where it starts does this again once it is
            // done (ApplyRelativePartOffsetsAsync); a split one never reaches that pass, and its rows are emitted page by page, so it is done here,
            // before this row is emitted (issue #2598).
            //
            // A row that stops in this fragmentainer has not ended, and neither has any cell of it: the containing block is all of a cell's fragments
            // together (issue #2626). The pass that ends the row places the boxes of every cell in it, those an earlier pass finished among them.
            if (!onThePageGrid)
            {
                foreach (var cell in closedCells ?? [])
                    PlaceBoxesAgainstTheCellsFinalHeight(cell, rowBottom: null);
            }
            else if (stoppedCells.Count == 0)
            {
                foreach (var cell in closedCells ?? [])
                    PlaceBoxesAgainstTheCellsFinalHeight(cell, rowMaxBottom);

                // A row can be re-entered only because a cell spanning past it split, and then nothing of the row itself is here: it ended on the
                // page its own cells did, and so did they.
                double? continuedBottom = rowMaxBottom > currentY + 0.001 ? rowMaxBottom : null;
                foreach (var (cell, _, _) in finishedCells)
                {
                    if (GetRowSpan(cell) == 1) PlaceBoxesAgainstTheCellsFinalHeight(cell, continuedBottom);
                }
            }

            cursor.MaxRight = rowMaxRight;
            cursor.MaxBottom = rowMaxBottom;

            // css-tables-3 §6.1: the row's box continues into this fragmentainer and every cell's box
            // continues with it, so a cell that finished earlier is its borders and background running the
            // full depth of the row's fragment here, with no content in it. Stated only once the row's own
            // bottom is settled, which is the line above - a finished cell adds no height of its own, so
            // the depth is the one the cells that do continue decided.
            //
            // The column comes from the cursor rather than from the cell's stale ActualRight: on the page
            // grid the two agree, and inside a multi-column column they do not - the cell's Location.X
            // names the column its first fragment was in, while currentX names the one this pass is
            // filling, which is where a continuation with a band of its own belongs.
            //
            // cursor.SlotIndex rather than the row loop's own derived band, and they are the same thing:
            // TableRowCursor.BandReached writes the field before the loop asks anything of it. Nothing
            // here has to be undone when a placement is retracted, either - a shell is stated only for a
            // cell an *earlier pass* finished, those cells are named by the carried record, and a record
            // names only the row a continuation re-enters, which is the one row never retracted.
            //
            // A cell whose own height already brings its box into this fragmentainer needs no statement: the box itself is
            // here, and it runs to the bottom of the row's fragment.
            if (finishedCells.Count > 0 && rowMaxBottom > currentY
                && _tableBox.HtmlContainer is { } htmlContainer)
            {
                foreach (var (cell, left, cellWidth) in finishedCells)
                {
                    if (onThePageGrid && GetRowSpan(cell) == 1 && cell.ActualBottom > currentY)
                    {
                        cell.ActualBottom = Math.Max(cell.ActualBottom, rowMaxBottom);
                        continue;
                    }

                    htmlContainer.RecordContinuationShell(
                        cell, cursor.SlotIndex, new Rect(left, currentY, cellWidth, rowMaxBottom - currentY));
                }
            }
        }

        /// <summary>
        /// The minimum row-axis extent (physical Y for a horizontal-tb table, physical X for a vertical
        /// one - see the writing-mode remarks at the top of this file) <paramref name="row"/> must reach:
        /// its own explicit CSS 2.1 §17.5.3 <c>height</c>/<c>min-height</c> (<c>width</c>/<c>min-width</c>
        /// for a vertical table), and/or the per-row share <see cref="PerformLayout"/>'s own measurement
        /// pass computed when the table's explicit size exceeded the rows' natural total. Zero when
        /// neither applies.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <c>row</c> is never itself given a <c>PerformLayoutPrologue</c> call (see <see
        /// cref="LayoutBodyRow"/>'s own remarks), so this calls <see cref="CssLayoutEngine.GetBoxHeight"/>
        /// directly rather than through <see cref="CssLayoutEngine.ApplyHeight"/> the way a cell's height
        /// is resolved — every field <c>GetBoxHeight</c> reads for a row (<c>ContainingBlock</c>, the CSS
        /// height/min-height properties themselves, border/padding) is either a pure style read or a
        /// computed property that walks the DOM chain up to the table box (already laid out by the time
        /// this runs), not a field <c>PerformLayoutPrologue</c> would otherwise have to seed first -
        /// <b>except</b> its own auto-height fallback baseline, <c>ActualBoxSizingHeight</c>
        /// (<c>Size.Height + ActualBoxSizeIncludedHeight</c>), which is exactly the field a row never gets
        /// a chance to resolve, and can hold a stale value this same <c>CssBox</c> picked up from an
        /// unrelated earlier layout of some other box kind (a table's own child <c>CssBox</c> instances
        /// persist and get relaid-out across the reflow loop, <c>ShrinkToFit</c>, and this engine's own
        /// redo pass - see the "table is laid out again" invariant).
        /// </para>
        /// <para>
        /// <c>min-height</c>'s initial value is the literal string <c>"0"</c> (CSS 2.1, unlike
        /// <c>height</c>'s <c>"auto"</c>), so <c>CssValueParser.IsValidLength</c> is true for it on
        /// <i>every</i> row whether or not an author ever wrote it - calling <c>GetBoxHeight</c> whenever
        /// that alone holds true would fall through to the unsafe baseline above on every ordinary,
        /// unconstrained row (found the hard way: it grew rowMaxBottom by a few points on rows that had no
        /// explicit height at all, shifting page-break decisions in tests calibrated to exact geometry).
        /// <c>row.Height</c> is safe on its own - a genuine <c>IsValidLength</c> there always takes
        /// <c>GetBoxHeight</c>'s direct-parse branch, which never reads <c>ActualBoxSizingHeight</c> - so
        /// only <c>MinHeight</c> needs the extra "not just the default" check. The same trap exists for
        /// <c>min-width</c> on a vertical table's row (also initial-valued <c>"0"</c>), guarded the same
        /// way below - though <see cref="CssLayoutEngine.GetBoxWidth(CssBox)"/> itself has no unsafe
        /// baseline to fall through to in the first place (it returns null rather than reading any
        /// stale/reused field), so that guard is purely for symmetry and to skip the unneeded call, not a
        /// correctness requirement the way the height side's is.
        /// </para>
        /// <para>
        /// Not airtight against a redundant zero-valued <c>calc()</c> (<c>min-height: calc(0px + 0px)</c>):
        /// <c>CssValueParser.IsValidLength</c> accepts any <c>calc(...)</c> expression without evaluating
        /// it, so such a value would not literally equal the string <c>"0"</c> and would slip past this
        /// guard into the same unsafe-baseline path above. Deliberately not closed here - it is an
        /// exotic, redundant authoring pattern, not a realistic regression risk, and closing it would mean
        /// evaluating <c>calc()</c> just to decide whether to skip evaluating it.
        /// </para>
        /// </remarks>
        private double RowHeightFloor(CssBox row)
        {
            var sizeProperty = _isVertical ? row.Width : row.Height;
            var minSizeProperty = _isVertical ? row.MinWidth : row.MinHeight;

            var hasExplicitSize = CssValueParser.IsValidLength(sizeProperty);
            var hasExplicitMinSize = minSizeProperty != "0" && CssValueParser.IsValidLength(minSizeProperty);

            var floor = hasExplicitSize || hasExplicitMinSize
                ? (_isVertical ? CssLayoutEngine.GetBoxWidth(row) : CssLayoutEngine.GetBoxHeight(row)) ?? 0
                : 0;

            if (_tableBox.RowHeightRedistribution is { } redistribution
                && redistribution.TryGetValue(row, out var computed))
            {
                floor = Math.Max(floor, computed);
            }

            return floor;
        }

        /// <summary>
        /// Closes a cell whose <c>rowspan</c> ends on the row now being placed — a cell belonging to an
        /// <b>earlier</b> row — over the depth that row reached.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Where the span stays inside one band this gives the cell the row's bottom, which is what a
        /// <c>rowspan</c> means. Where it does not, the cell's box is closed at the foot of the band it was
        /// placed in and <b>fragmented</b> instead, its remaining depth stated as continuation geometry in
        /// each later band (<see cref="StateSpanningCellContinuation"/>). Stretching one box across the
        /// boundary drew its borders and background straight through the page edge, which is what
        /// <see href="https://github.com/jhaygood86/PeachPDF/issues/511">issue #511</see> is about — and it
        /// reached that state by three different routes (the straddle correction declining, the row loop's
        /// prediction breaking before a row in the middle of a span, and a forced break declared on one),
        /// which is why the question is asked of the <i>bands</i> here rather than of whichever arm broke.
        /// </para>
        /// <para>
        /// <see href="https://www.w3.org/TR/css-tables-3/#breaking-rules">css-tables-3 §6.1</see> names
        /// both halves of this. A row is to be preserved unfragmented only "if the cells spanning the row
        /// do not span any subsequent row" — so the row that <i>ends</i> a span is moved whole, which is
        /// what the straddle correction now does, while a row in the middle of one is
        /// <i>freely fragmentable</i> and the remaining height goes to its cells. Either way the spanning
        /// cell itself continues rather than travelling, and both other engines agree: Gecko re-reflows it
        /// against the remaining block-size in <c>nsTableRowGroupFrame::SplitSpanningCells</c>, and Blink
        /// treats each cell as its own §2.1 parallel flow. Neither keeps the spanned rows together, which
        /// is why the run is not relocated with the row that opened it.
        /// </para>
        /// <para>
        /// The cell's <i>content</i> needs no separate continuation of its own here: a spanning cell whose
        /// content did not fit the band it was placed in stopped and resumed there like any other box,
        /// through the table's ordinary per-cell continuation
        /// (<see cref="TableRowCursor.UnfinishedCells"/>/<see cref="TableRowCursor.Continuation"/>), so its
        /// real fragments already exist in every band it actually occupies by the time its ending row is
        /// placed. What this method closes is only the cosmetic question of where the cell's <i>box</i> —
        /// its background and border — is treated as ending, which used to be declined wherever the cell's
        /// own content also reached past the band it opened in, out of a since-resolved concern that
        /// stating continuation geometry there would displace that real content
        /// (<see href="https://github.com/jhaygood86/PeachPDF/issues/521">issue #521</see>): a stated
        /// shell is consulted only for a band where nothing real was found at all
        /// (<c>FragmentEmitter.ShellIn</c>), so it can never stand in for a band the cell's content already
        /// occupies. The anchor band for both the close and the table's own slice-bottom record is
        /// therefore wherever the content itself ends (<see cref="SpanningCellBandGeometry"/>'s
        /// <c>ContentSlot</c>), not always <c>cellSlot</c> — the two coincide exactly when the content
        /// fits the band it opened in, which is #511's original, narrower case.
        /// </para>
        /// <para>
        /// Where the content's own band reaches the row ending the span (or, in principle, past it),
        /// there is no later, empty band left to state a shell over — and no <c>PageBreakBottoms</c> entry
        /// may be created for that band either, unlike every other slice-bottom write here: <c>slot</c> is
        /// the band the row loop is still <i>filling</i>, and content the loop places there after this row
        /// would then read as below a slice bottom recorded before the band actually closed. This
        /// asymmetry cost a real regression to find: an earlier draft of this fix wrote one anyway, and a
        /// table with further rows in the same band had its bottom border clipped through the middle of
        /// itself, with those later rows rendered outside it entirely.
        /// </para>
        /// <para>
        /// Every write here is recorded on the cursor
        /// (<see cref="TableRowCursor.RecordForeignWrite"/>), because this is geometry the row does not
        /// own: <see cref="TableRowCursor.Retract"/> takes back what the row added to the cursor and
        /// <c>PassRewind.RollBackTo</c> resets the row's own boxes, and the spanning cell is neither.
        /// Without it the straddle correction could not move this row at all.
        /// </para>
        /// </remarks>
        /// <param name="g">the graphics context layout is running against</param>
        /// <param name="cell">the spanning cell, a child of the row that opened the span</param>
        /// <param name="cursor">
        /// this pass's row cursor, which names the band the row is in and records the write
        /// </param>
        /// <param name="rowMaxBottom">
        /// the bottom the row being placed reached — already raised, before this is called, to the
        /// content-based bottom <see cref="LayoutBodyRow"/>'s own pre-pass computed for this same cell, if
        /// its content reaches into this same band
        /// </param>
        /// <param name="skipFinishedGuard">
        /// true when the caller already asked (and answered) the same <c>FinishedOnAnEarlierPass</c>
        /// question for this exact call - the <c>boxesThatEndOnRow</c> dispatch arm, whose own outer guard
        /// exempts a cell ending its span on this row from that stale check (issue #593). The
        /// <c>CssSpacingBox</c> arm never sets this: its outer guard tests the spacer box, not the cell it
        /// stands in for, so this internal check is the only thing protecting that route from a genuinely
        /// finished cell's geometry.
        /// </param>
        private void CloseSpanningCell(Canvas g, CssBox cell, TableRowCursor cursor, double rowMaxBottom,
            bool skipFinishedGuard = false)
        {
            // The same cell arrives twice on a row that reaches it both as a CssSpacingBox's ExtendedBox
            // and through RowSpannedBoxes, and the alignment below composes rather than settling, so it may
            // only run once. Asked of the cursor's own record rather than of a set kept beside it: the
            // record is written for every cell closed here and cleared per row, so it already is the
            // answer. A rowspan cell ends on exactly one row, so the row-group measurement cursors - which
            // place rows without ever calling BeginRow - cannot dedupe one row's cell against another's.
            if (cursor.AlreadyWroteTo(cell)) return;

            // Nothing of a cell an earlier pass finished belongs to this fragmentainer, so neither does
            // its geometry. The loop's own guard above tests the CssSpacingBox, not the cell it stands in
            // for, so that route reaches here with a finished cell - unless skipFinishedGuard says the
            // caller already settled this question for a cell ending its span on the current row.
            if (!skipFinishedGuard && cursor.FinishedOnAnEarlierPass(cell)) return;

            var previousBottom = _isVertical ? cell.ActualRight : cell.ActualBottom;
            var bottom = rowMaxBottom;
            var container = _tableBox.HtmlContainer;
            var slot = cursor.SlotIndex;

            // Two fragmentainers answer nothing about where this cell has to close, and the difference
            // between them matters. One with a band of its own - a multi-column column - is not described
            // by the page grid. And a *detached* one names no fragmentainer at all: that is the
            // measurement pass a flex or grid item's layout runs behind, at a provisional position it is
            // about to be translated away from, so a close decided there would state continuation
            // geometry at coordinates nothing ends up at and no later run sweeps.
            //
            // A vertical table's row loop never fragments internally - its constructor forces pageHeight
            // to double.MaxValue for exactly this (see the axis-mapping fields' own remarks) - so this
            // whole block's band/slot reasoning has nothing to apply to: rowMaxBottom here is the row
            // axis (physical X), which has no analog in the page grid's physical-Y bands this block
            // walks. Skipping it, rather than axis-converting logic that fundamentally describes a
            // physical-Y pagination question, is the correct scope boundary - real per-cell pagination of
            // a vertical table's rowspan cells is tracked with the rest of Table's remaining
            // writing-mode gaps (#762).
            if (!_isVertical
                && container is { HasRealPageGrid: true }
                && container.CurrentFragmentainer is { HasOwnBand: false })
            {
                var (cellSlot, contentBottom, contentSlot) = SpanningCellBandGeometry(cell, container);
                var band = cellSlot < slot ? Grid(container).BandOfSlot(cellSlot) : default;

                if (cellSlot < slot
                    && HtmlContainerInt.FallsPast(rowMaxBottom, band))
                {
                    if (contentSlot >= slot)
                    {
                        // The content reaches into the very band the row ending the span is in (or, in
                        // principle, past it), so there is no later, empty band left to state a shell
                        // over - this band's own content-bearing fragment already carries the box's real
                        // bounds, and the close is simply however far the row - or the content, wherever
                        // it reaches lower - actually goes (rowMaxBottom already carries the content's own
                        // bottom where LayoutBodyRow's pre-pass found it reaching further, so this Math.Max
                        // is mostly belt: it still matters when this is the only spanning cell the row
                        // loop has not yet accounted for). No PageBreakBottoms write here - see this
                        // method's own remarks for why slot may not take one.
                        bottom = Math.Max(rowMaxBottom, contentBottom);
                    }
                    else
                    {
                        // Where the table's own slice on the band the content itself ends in stops, which
                        // is what the cell has to close level with: FragmentPainter clips the table's
                        // bottom border to the same record, so a cell closing below it is a tint drawn
                        // past the table's own edge. Bounded by the foot of the band less the room a
                        // repeated <tfoot> holds there, since that record includes the footer, and never
                        // taken above the cell's own content.
                        bottom = Grid(container).PageBottomOf(contentSlot) - RepeatedFooterHeight;

                        if (_tableBox.PageBreakBottoms?.TryGetValue(contentSlot, out var sliceBottom) is true)
                            bottom = Math.Min(bottom, sliceBottom);

                        bottom = Math.Max(bottom, contentBottom);

                        // And the slice follows the cell where the cell's own content is what reaches
                        // lowest in that band. MaxBottom never counts a spanning cell before the row that
                        // ends it, so a tall cell opened by a short row closes below the record its own
                        // table wrote - and the bottom border clipped to that record would then be drawn
                        // across the cell. contentSlot, not cellSlot: the content may now reach several
                        // bands past the one the span opened in, and cellSlot's own record has nothing to
                        // do with a close that belongs there instead.
                        if (_tableBox.PageBreakBottoms is { } bottoms
                            && bottoms.TryGetValue(contentSlot, out var recorded) && bottom > recorded)
                        {
                            bottoms[contentSlot] = bottom;
                        }

                        StateSpanningCellContinuation(container, cell, contentSlot, slot, rowMaxBottom);
                    }
                }
            }

            // bottom is the row-axis extent this cell's span closes at (physical X for a vertical
            // table, matching every other row-axis-tracking site in this file) - ActualRight, not
            // ActualBottom, is that extent there.
            if (_isVertical) cell.ActualRight = bottom;
            else cell.ActualBottom = bottom;

            // The span closes on the row that ends it, which can be several fragmentainers after the ones already
            // emitted with the cell at its opening height. Where a page lies strictly between the one its old bottom was
            // on and the one being filled, that page was emitted without the cell reaching it, and it is re-opened from
            // where the cell (and the content the alignment below moves down) changes: otherwise a page in the middle
            // of the span keeps a cell that reached no further than its first row. A span crossing one break leaves no
            // such page, and re-walking for it measured twice main's time on a long table of two-row spans. Not only up
            // to the page the span closes on: under a repeated group, a sliced row's bottom is in its own coordinates,
            // which leave out the groups' room, so that page is not known here. A vertical table's row loop never
            // fragments (see above), so it has no such page.
            if (!_isVertical && Math.Abs(bottom - previousBottom) > 0.001
                && container is { HasRealPageGrid: true }
                && Grid(container).SlotEndingAt(Math.Min(previousBottom, bottom)) < slot - 1)
            {
                container.InvalidateEmittedFragmentsFor(cell, Math.Min(previousBottom, bottom));
            }

            var applied = CssLayoutEngine.ApplyCellVerticalAlignment(g, cell, _isVertical);

            cursor.RecordForeignWrite(cell, previousBottom, applied);

            // A header-opened cell crossing into the body (issue #788) closes here, for the first time,
            // strictly after any header proxy already created for this table captured its own snapshot at
            // the cell's natural, not-yet-closed height (LayoutBodyRows creates the header proxy before
            // its own row loop runs) - resync every such proxy now, or its painted output shows the cell
            // cut short at the header's own bottom despite the live box (this method's own work above)
            // already being correct. A proxy created after this point (a later page's repeat) needs no
            // resync of its own: it captures the already-closed live geometry directly.
            if (_headerRowSpansCrossingIntoBody.ContainsKey(cell))
            {
                ResyncHeaderProxiesFor(cell);
            }
        }

        /// <summary>
        /// A spanning cell's own band geometry: the band its box opened in, how far its own content
        /// actually reaches (<see cref="CssBox.GetMaximumBottom"/>), and which band that content itself
        /// ends in.
        /// </summary>
        /// <remarks>
        /// Shared between <see cref="LayoutBodyRow"/>'s own pre-pass - which asks whether a spanning
        /// cell's content reaches into the row's own band <i>before</i> any of that row's other cells are
        /// given their height, so the row is raised for everyone rather than only for the spanning cell
        /// itself - and <see cref="CloseSpanningCell"/>, which asks the same two questions again to decide
        /// how its own box closes and where the table's own slice-bottom record belongs. One shared
        /// computation, so the two can never disagree about what a cell's content reaches.
        /// </remarks>
        private (int CellSlot, double ContentBottom, int ContentSlot) SpanningCellBandGeometry(
            CssBox cell, HtmlContainerInt container)
        {
            var cellSlot = Grid(container).SlotStartingAt(cell.Location.Y);
            var contentBottom = CssBox.GetMaximumBottom(cell, 0d);
            var contentSlot = Grid(container).SlotEndingAt(contentBottom);

            return (cellSlot, contentBottom, contentSlot);
        }

        /// <summary>
        /// States the geometry a fragmented <c>rowspan</c> cell occupies in every band after the one its
        /// box closes in, down to the bottom the row ending the span reached.
        /// </summary>
        /// <remarks>
        /// One rectangle per band, because a span can cross more than one: a whole band for each it passes
        /// through, and the row's own bottom for the one it ends in. Each starts below the room that band
        /// leaves a repeated <c>&lt;thead&gt;</c>, and a whole band's worth is
        /// <see cref="RoomForARowIn"/> — the same quantity the straddle correction fits a row against, so
        /// the two cannot disagree about what a repeated group costs.
        /// </remarks>
        /// <param name="container">the container holding this layout's emitter</param>
        /// <param name="cell">the spanning cell whose box was closed in <paramref name="fromSlot"/></param>
        /// <param name="fromSlot">the band the cell's own box ends in</param>
        /// <param name="toSlot">the band the row ending the span is in</param>
        /// <param name="rowMaxBottom">the bottom that row reached</param>
        private void StateSpanningCellContinuation(
            HtmlContainerInt container, CssBox cell, int fromSlot, int toSlot, double rowMaxBottom)
        {
            var left = cell.Location.X;
            var width = cell.ActualRight - left;

            if (width <= 0) return;

            for (var s = fromSlot + 1; s <= toSlot; s++)
            {
                var top = Grid(container).PageTopOf(s) + RepeatedHeaderRoom;
                var height = s == toSlot ? rowMaxBottom - top : RoomForARowIn(container, s);

                if (height > 0)
                {
                    container.RecordContinuationShell(cell, s, new Rect(left, top, width, height));
                }
            }
        }

        /// <summary>
        /// Gets the spanned width of a cell (With of all columns it spans minus one).
        /// </summary>
        private double GetSpannedMinWidth(CssBox row, int realColumnIndex, int colspan)
        {
            double w = 0f;
            for (var i = realColumnIndex; i < row.Boxes.Count || i < realColumnIndex + colspan - 1; i++)
            {
                if (i < GetColumnMinWidths().Length)
                    w += GetColumnMinWidths()[i];
            }
            return w;
        }

        /// <summary>
        /// The real column <paramref name="cell"/> occupies - <see cref="_columnPlacements"/>'s
        /// rowspan-occupancy-aware placement (see <see cref="ComputeColumnPlacements"/>'s own remarks for
        /// why summing a row's own preceding <c>Boxes</c> isn't enough for a detached header/footer row -
        /// issue #740). A <see cref="CssSpacingBox"/> has no placement of its own -
        /// <see cref="InsertEmptyBoxes"/> only ever creates one after <see cref="_columnPlacements"/> is
        /// built - so it stands in for <see cref="CssSpacingBox.ExtendedBox"/>, whose column it shares.
        /// </summary>
        private int GetCellRealColumnIndex(CssBox cell)
        {
            var target = cell is CssSpacingBox spacer ? spacer.ExtendedBox : cell;
            return _columnPlacements![target].Column;
        }

        /// <summary>
        /// Gets the cells width, taking colspan and being in the specified column
        /// </summary>
        /// <remarks>
        /// Already axis-correct for a vertical table with no fix needed: <c>_columnWidths</c> is indexed
        /// by the column axis regardless of orientation (see <see cref="CellInlineSize"/>'s own
        /// height-not-width convention), colspan is inherently a column/inline-axis concept in
        /// css-tables-3, and <see cref="ReflectRowAxisForVerticalRl"/> never touches the column axis - so
        /// this sum has no row-axis interaction to straddle in the first place. Reviewed as part of #762.
        /// </remarks>
        /// <param name="column"></param>
        /// <param name="b"></param>
        /// <returns></returns>
        private double GetCellWidth(int column, CssBox b)
        {
            var colspanInt = ColSpanOf(b);
            double colspan = Convert.ToSingle(colspanInt);
            double sum = 0f;

            for (int i = column; i < column + colspan; i++)
            {
                if (column >= _columnWidths!.Length)
                    break;
                if (_columnWidths.Length <= i)
                    break;
                sum += _columnWidths[i];
            }

            // Border-spacing strictly between the spanned columns - not the blanket (colspan - 1) *
            // spacing, since a boundary immediately after a collapsed column never exists (issue #667:
            // a colspan cell straddling a collapsed and a visible column). See GetInteriorSpacing.
            sum += GetInteriorSpacing(column, colspanInt);

            return sum;
        }

        /// <summary>
        /// A cell's <c>colspan</c> as the table lays it out: the placement's, which stops at the last column a cell starts in (a colspan reaching past it adds no column, so no spacing and no width -
        /// <see cref="TableGrid.ComputeColumnPlacements"/>), else the attribute's.
        /// </summary>
        private int ColSpanOf(CssBox cell) =>
            _columnPlacements is not null && _columnPlacements.TryGetValue(cell, out var placement) ? placement.ColSpan : GetColSpan(cell);

        /// <summary>
        /// Gets the colspan of the specified box
        /// </summary>
        /// <param name="b"></param>
        internal static int GetColSpan(CssBox b)
        {
            var att = b.GetAttribute("colspan", "1");

            return !int.TryParse(att, out var colspan) ? 1 : colspan;
        }

        /// <summary>
        /// Gets the rowspan of the specified box
        /// </summary>
        /// <param name="b"></param>
        internal static int GetRowSpan(CssBox b)
        {
            var att = b.GetAttribute("rowspan", "1");

            if (!int.TryParse(att, out var rowSpan)) return 1;

            // HTML Standard, processing model for tables: rowspan="0" means "span to the last row in
            // the row group" - the opposite of an over-long span (ClampToRowGroup's own case), but the
            // same walk to the row group's own last row answers both.
            if (rowSpan == 0) return SpanToEndOfRowGroup(b);

            return rowSpan > 1 ? ClampToRowGroup(b, rowSpan) : rowSpan;
        }

        /// <summary>
        /// The rowspan a <c>rowspan="0"</c> cell actually covers: every row from its own to the last one
        /// in its row group (HTML Standard). Falls back to 1 - an ordinary, unspanned cell - for a cell
        /// with no row group to span to (not a real table cell, or not inside a <c>thead</c>/<c>tbody</c>/
        /// <c>tfoot</c>), the same fallback an invalid/missing <c>rowspan</c> gets above.
        /// </summary>
        private static int SpanToEndOfRowGroup(CssBox cell)
        {
            if (cell is CssSpacingBox || cell.ParentBox is not { } row || row.DerivedStyle.ActualDisplay != Keywords.TableRow) return 1;
            if (row.ParentBox is not { } group
                || group.DerivedStyle.ActualDisplay is not (Keywords.TableRowGroup or Keywords.TableHeaderGroup or Keywords.TableFooterGroup))
                return 1;

            var remaining = 0;
            var seenRow = false;
            foreach (var sibling in group.Boxes)
            {
                if (ReferenceEquals(sibling, row)) seenRow = true;
                if (seenRow && sibling.DerivedStyle.ActualDisplay == Keywords.TableRow) remaining++;
            }

            return remaining > 0 ? remaining : 1;
        }

        /// <summary>
        /// A <c>rowspan</c> that reaches past the last row of its body or footer row group is cut to the rows that exist (HTML Standard, processing
        /// model for tables: "if the slot goes past the end of the row group, it is clamped"). Left as written, no row ever closed the cell, so its
        /// content was never aligned or given its height and was drawn above the table. A header's span is left alone: one that crosses into the
        /// body is laid out as that (<see cref="ComputeHeaderRowSpansCrossingIntoBody"/>).
        /// </summary>
        private static int ClampToRowGroup(CssBox cell, int rowSpan)
        {
            if (cell is CssSpacingBox || cell.ParentBox is not { } row || row.DerivedStyle.ActualDisplay != Keywords.TableRow) return rowSpan;
            if (row.ParentBox is not { } group || group.DerivedStyle.ActualDisplay is not (Keywords.TableRowGroup or Keywords.TableFooterGroup)) return rowSpan;

            var remaining = 0;
            var seenRow = false;
            foreach (var sibling in group.Boxes)
            {
                if (ReferenceEquals(sibling, row)) seenRow = true;
                if (seenRow && sibling.DerivedStyle.ActualDisplay == Keywords.TableRow) remaining++;
            }

            return remaining > 0 ? Math.Min(rowSpan, remaining) : rowSpan;
        }

        /// <summary>
        /// Recursively measures words inside the box
        /// </summary>
        /// <param name="box">the box to measure</param>
        /// <param name="g">Device to use</param>
        private static async ValueTask MeasureWords(CssBox box, Canvas g)
        {
            foreach (var childBox in box.Boxes)
            {
                if (childBox.DerivedStyle.ActualDisplay == Keywords.None) continue;

                await childBox.MeasureWordsSize(g);
                await MeasureWords(childBox, g);
            }
        }

        /// <summary>
        /// Tells if the columns widths can be reduced,
        /// by checking the minimum widths of all cells
        /// </summary>
        /// <returns></returns>
        private bool CanReduceWidth()
        {
            for (var i = 0; i < _columnWidths!.Length; i++)
            {
                if (CanReduceWidth(i))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Tells if the specified column can be reduced,
        /// by checking its minimum width
        /// </summary>
        /// <param name="columnIndex"></param>
        /// <returns></returns>
        /// <remarks>
        /// A collapsed column is never reducible here - it is already headed to zero width via
        /// <see cref="CollapseColumnWidths"/> regardless of anything this method decides, and reducing
        /// it 1 point at a time would just waste iterations without affecting
        /// <see cref="GetWidthSumExcludingCollapsedColumnWidths"/>, the total <see cref="ShrinkColumnsToFitAvailableWidth"/>
        /// actually compares against.
        /// </remarks>
        private bool CanReduceWidth(int columnIndex)
        {
            if (columnIndex >= _columnWidths!.Length || columnIndex >= GetColumnMinWidths().Length || IsColumnCollapsed(columnIndex))
                return false;
            return _columnWidths[columnIndex] > GetColumnMinWidths()[columnIndex];
        }

        /// <summary>
        /// Gets the available width for the whole table.
        /// It also sets the value of WidthSpecified
        /// </summary>
        /// <returns></returns>
        /// <remarks>
        /// The table's width can be larger than the result of this method, because of the minimum
        /// size that individual boxes.
        /// </remarks>
        private double GetAvailableTableWidth()
        {
            // "Available table width" here means the table's own extent along its column axis - the
            // inline axis, physical Y under a vertical writing mode - which reads the table's Height
            // property (still physically Y, per CSS: writing-mode never changes what Width/Height mean)
            // rather than Width. See ComputeAxisMapping's own remarks for why this is the same pattern
            // Flexbox's _mainAxisIsPhysicalX-gated Width/Height reads use, just for a table's column
            // (always-inline) axis rather than a flex container's main axis (which flex-direction can
            // point at either logical axis).
            var inlineSizeCss = _isVertical ? _tableBox.Height : _tableBox.Width;
            // The vertical (physical-Y) axis has no relationship to per-page horizontal reflow - a
            // vertical table's own pagination is deferred whole (#762), same as GetAvailableTableWidth's
            // own remarks above. The horizontal axis resolves through the same page-aware basis an
            // ordinary block's percentage/auto width already does (CssLayoutEngine.PageAwareWidthBasis),
            // keyed to the table's own starting position (_tableBox.ClientTop) rather than the
            // containing block's single, page-0-cached Size.Width (issue #197) - deliberately NOT
            // re-keyed per continuation the way CssLayoutEngineColumns re-derives containerWidth per
            // page (#198): a table's columns are ONE shared grid spanning every row, unlike multicol's
            // genuinely independent per-page column runs, and _tableBox.ClientTop already names the
            // table's fixed starting page on every invocation, resumed or not (see ResumedRowTop's own
            // remarks on why the table's own Location never moves once a continuation begins) - so
            // resolving against it here already gives one consistent width for the table's whole
            // lifetime, correctly reflecting whichever page the table itself starts on.
            // The vertical branch resolves the containing block's height deterministically
            // (CssLayoutEngine.ResolveDefiniteHeightValue) rather than only reading its live Size.Height,
            // which - for an auto-height containing block - only reaches its own real value in that box's
            // own post-order height epilogue (CssLayoutEngine.ApplyHeight), strictly after this table, one
            // of its children, has already laid out. Falling back to Size.Height keeps prior behavior for
            // a containing block whose height genuinely can't be resolved this way (a table cell stretched
            // by its own row, or a float-containing box with a ratio-derived height - see
            // ResolveDefiniteHeightValue's own remarks).
            //
            // An absolutely positioned table's own percentage/auto width resolves against the padding
            // box of its nearest positioned ancestor (CSS 2.1 §10.1), not _tableBox.ContainingBlock
            // (the nearest in-flow block container, which differs from it whenever the parent chain
            // isn't itself positioned) - the same basis CssLayoutEngine.GetBoxWidth's own abspos branch
            // uses via AbsolutePaddingBoxWidth. This method bypasses GetBoxWidth entirely (a table's
            // width has its own column-width-driven resolution), so it needs that basis directly.
            var containingBlockInlineSize = _isVertical
                ? CssLayoutEngine.ResolveDefiniteHeightValue(_tableBox.ContainingBlock) ?? _tableBox.ContainingBlock.Size.Height
                : _tableBox.Position.Value is PositionMode.Absolute
                    ? CssBox.AbsoluteContainingBlockWidth(DomUtils.GetNearestPositionedAncestor(_tableBox))
                    : CssLayoutEngine.PageAwareWidthBasis(_tableBox.ContainingBlock, _tableBox.ClientTop);

            if (!_isVertical && _tableBox.IsMinContentTable)
            {
                _widthSpecified = true;
                return 0;
            }

            if (!CssValueParser.IsValidLength(inlineSizeCss)) return containingBlockInlineSize;

            _widthSpecified = true;

            // A specified width/height is interpreted per the table's own box-sizing (CSS Sizing 3):
            // border-box (the HTML Standard's default for a real <table>, via the user-agent sheet)
            // means the author's value already IS the grid's own border-box total that GetWidthSum
            // returns, so TableInlineBoxSizeIncluded is 0 and this is a no-op; content-box (a
            // `display: table` element with no author box-sizing) means the value is content-only, so
            // the table's own padding+border is added back here, once, so every caller that compares
            // this against GetWidthSum (CalculateFixedColumnWidths, ShrinkColumnsToFitAvailableWidth,
            // EnforceMinimumTableWidth) - and CellSpaceFor, which subtracts that same padding+border
            // straight back out - all agree on what the returned number represents.
            return CssValueParser.ParseLength(inlineSizeCss, containingBlockInlineSize, _tableBox) + TableInlineBoxSizeIncluded;
        }

        /// <summary>
        /// Gets the available width for the whole table.
        /// It also sets the value of WidthSpecified
        /// </summary>
        /// <returns></returns>
        /// <remarks>
        /// The table's width can be larger than the result of this method, because of the minimum
        /// size that individual boxes.
        /// </remarks>
        private double GetMaxTableWidth()
        {
            // See GetAvailableTableWidth's own remarks - MaxWidth/MaxHeight are still physical
            // properties; only which one plays the "column axis" role changes with writing-mode.
            var maxInlineSizeCss = _isVertical ? _tableBox.MaxHeight : _tableBox.MaxWidth;
            var parentAvailableInlineSize = _isVertical
                ? _tableBox.ParentBox!.ActualBoxSizingHeight - _tableBox.ParentBox.ActualBorderTopWidth
                    - _tableBox.ParentBox.ActualPaddingTop - _tableBox.ParentBox.ActualPaddingBottom - _tableBox.ParentBox.ActualBorderBottomWidth
                : _tableBox.ParentBox!.AvailableWidth;

            if (CssValueParser.IsValidLength(maxInlineSizeCss))
            {
                _widthSpecified = true;

                // Box-sizing-normalized to the same border-box-total basis as GetAvailableTableWidth -
                // see its remarks.
                return CssValueParser.ParseLength(maxInlineSizeCss, parentAvailableInlineSize, _tableBox) + TableInlineBoxSizeIncluded;
            }
            else
            {
                return 9999f;
            }
        }

        /// <summary>
        /// Calculate the min and max width for each column of the table by the content in all rows.<br/>
        /// the min width possible without clipping content<br/>
        /// the max width the cell content can take without wrapping<br/>
        /// </summary>
        /// <param name="onlyNans">if to measure only columns that have no calculated width</param>
        /// <param name="minFullWidths">return the min width for each column - the min width possible without clipping content</param>
        /// <param name="maxFullWidths">return the max width for each column - the max width the cell content can take without wrapping</param>
        private void GetColumnsMinMaxWidthByContent(bool onlyNans, out double[] minFullWidths, out double[] maxFullWidths)
        {
            maxFullWidths = new double[_columnWidths!.Length];
            minFullWidths = new double[_columnWidths.Length];

            // CssBox.GetMinMaxWidth/GetMinimumWidth measure a box's own content-intrinsic size by
            // walking its (horizontal) word wrapping - there is no writing-mode-aware equivalent that
            // measures a vertical-writing-mode cell's own inline-axis (physical Y) content extent the
            // way CreateVerticalLineBoxes lays it out. Building one is real, separate feature work
            // (tracked as a follow-up), not a mechanical remap, so a vertical table's auto (unspecified-
            // width) columns fall back to splitting the available inline space evenly instead: min=0,
            // max=+Infinity for every applicable column skips this method's whole content-measurement
            // loop and lets DetermineMissingColumnWidths' own "spread extra width between all columns"
            // step (which needs no content-based bound to work) do the actual distribution.
            if (_isVertical)
            {
                for (var i = 0; i < maxFullWidths.Length; i++) maxFullWidths[i] = double.PositiveInfinity;
                return;
            }

            var availCellWidth = GetAvailableCellWidth();
            List<(int Col, int Span, double Min, double Max)>? spanning = null;

            foreach (var row in _allRows)
            {
                for (var i = 0; i < row.Boxes.Count; i++)
                {
                    var cell = row.Boxes[i];
                    var realCol = GetCellRealColumnIndex(cell);
                    var colSpan = ColSpanOf(cell);

                    // A cell that lands entirely inside collapsed column(s) is itself invisible (CSS 2.1
                    // §17.6.1), so its content must not push those columns' width up before
                    // CollapseColumnWidths zeroes them - left in, EnforceMinimumSize's colspan-neighbor
                    // adjustment would narrow the *next* column to compensate for a width the collapsed
                    // column never actually needs (issue #665). A cell straddling a collapsed and a
                    // visible column still contributes normally.
                    if (CellOccupiesOnlyCollapsedColumns(realCol, colSpan)) continue;

                    var col = _columnWidths.Length > realCol ? realCol : _columnWidths.Length - 1;

                    if ((onlyNans && !double.IsNaN(_columnWidths[col])) || i >= row.Boxes.Count) continue;
                    cell.GetMinMaxWidth(_graphics, out var minWidth, out var maxWidth);
                    minWidth = QuirksNowrapMinimumWidth(cell, minWidth, availCellWidth);

                    // Clamp by the cell's own CSS min-width/max-width, if explicitly set, so a cell
                    // can cap or raise the column's content-driven bounds independent of its content.
                    if (CssValueParser.IsValidLength(cell.MaxWidth))
                    {
                        maxWidth = Math.Min(maxWidth, CssValueParser.ParseLength(cell.MaxWidth, availCellWidth, cell));
                    }
                    if (cell.MinWidth != "0" && CssValueParser.IsValidLength(cell.MinWidth))
                    {
                        minWidth = Math.Max(minWidth, CssValueParser.ParseLength(cell.MinWidth, availCellWidth, cell));
                    }
                    maxWidth = Math.Max(maxWidth, minWidth);

                    // Divide across the span's *visible* columns only (issue #667) - a straddling cell
                    // is guaranteed at least one by the CellOccupiesOnlyCollapsedColumns skip above, and
                    // dividing by the raw colSpan would understate the one visible column's fair share
                    // of content the collapsed column(s) it also spans will never carry.
                    var visibleSpanColumns = 0;
                    for (var j = 0; j < colSpan; j++)
                    {
                        if (!IsColumnCollapsed(col + j)) visibleSpanColumns++;
                    }

                    // A cell spanning one visible column bounds it directly. A cell
                    // spanning several is DEFERRED to the pass below -- see SpreadSpannedWidth.
                    if (visibleSpanColumns == 1)
                    {
                        for (var j = 0; j < colSpan; j++)
                        {
                            if (IsColumnCollapsed(col + j)) continue;
                            minFullWidths[col + j] = Math.Max(minFullWidths[col + j], minWidth);
                            maxFullWidths[col + j] = Math.Max(maxFullWidths[col + j], maxWidth);
                        }
                        continue;
                    }

                    (spanning ??= []).Add((col, colSpan, minWidth, maxWidth));
                }
            }

            if (spanning is null) return;

            // CSS 2.1 §17.5.2.2: a spanning cell constrains the columns it spans TOGETHER, so it
            // only widens them when their sum falls short of what it needs. Every spanning cell is
            // applied after every single-column one, so the sums it is measured against are final.
            foreach (var (col, colSpan, minWidth, maxWidth) in spanning)
            {
                SpreadSpannedWidth(minFullWidths, col, colSpan, minWidth);
                SpreadSpannedWidth(maxFullWidths, col, colSpan, maxWidth);
            }
        }

        /// <summary>
        /// Raises the columns a cell spans so they can hold it, and only then.
        ///
        /// The previous rule -- divide the cell's width by its span and <c>Math.Max</c> it into every
        /// spanned column -- forces each one to at least that share whatever its own content needs,
        /// so a wide cell straddling a narrow column and a wide one drags the narrow one up and, once
        /// the surplus is redistributed, drags every other column in the table down with it. A browser
        /// leaves the columns alone when they already sum to enough.
        ///
        /// Measured against Chrome on a three-column table whose spanned pair is a one-character
        /// column beside a long one, with a <c>colspan="2"</c> row that fits inside their sum
        /// (column boundaries in points, page margin subtracted):
        /// <code>
        /// Chrome 152        col1 ~7.0   col2 197.3
        /// this change       col1  7.2   col2 195.1
        /// dividing by span  col1 23.3   col2 211.2
        /// </code>
        /// The residual ~2pt against Chrome is border/padding modelling, present in both rows and
        /// unrelated to this rule.
        ///
        /// <b>The distribution itself is a deliberate approximation.</b> CSS 2.1 §17.5.2.2 says to
        /// widen the spanned columns by "approximately the same amount"; this shares the shortfall in
        /// proportion to what the columns already measure, so a column carrying more of the table's
        /// content takes more of the extra, and columns that measure nothing share it equally, there
        /// being no proportion to go on. Proportional was chosen because it avoids re-inflating a
        /// column already sized correctly by its own content, and because no browser implements
        /// §17.5.2.2's automatic algorithm literally. Where the two differ is only in how a genuine
        /// shortfall is split, never in whether one exists.
        ///
        /// <b>Overlapping spans are order-dependent.</b> Spans are applied in document order and each
        /// mutates the widths the next measures against, so a <c>colspan="3"</c> over columns 0-2 and
        /// a <c>colspan="2"</c> over columns 1-2 reach a different split than the reverse order would.
        /// What holds either way is §17.5.2.2's own requirement as a postcondition -- every spanning
        /// cell's columns together are at least as wide as that cell -- because these updates only
        /// ever grow a column. Pinned by
        /// <c>TableColspanColumnSizingTests.OverlappingSpans_LeaveEveryCellWithEnoughRoom</c>.
        /// </summary>
        private void SpreadSpannedWidth(double[] widths, int col, int colSpan, double required)
        {
            var spanned = new List<int>(colSpan);
            var total = 0d;
            for (var j = 0; j < colSpan; j++)
            {
                var index = col + j;
                if (index >= widths.Length || IsColumnCollapsed(index)) continue;
                spanned.Add(index);
                total += widths[index];
            }

            if (spanned.Count == 0) return;

            // The cell's width is the spanned columns plus the border-spacing between them (a cell with
            // colspan 2 fills the gap too), so that spacing is room the cell already has: only what is
            // left of its need after both is a shortfall.
            var shortfall = required - total - GetInteriorSpacing(col, colSpan);
            if (shortfall <= 0) return;

            foreach (var index in spanned)
            {
                widths[index] += total > 0
                    ? shortfall * (widths[index] / total)
                    : shortfall / spanned.Count;
            }
        }

        /// <summary>
        /// Gets each column's explicit CSS max-width, if any cell in that column has one set.
        /// Columns with no explicit max-width are uncapped (<see cref="double.PositiveInfinity"/>),
        /// distinct from <see cref="GetColumnsMinMaxWidthByContent"/>'s intrinsic content-based max,
        /// so that columns without an explicit max-width still fill available table width normally.
        /// </summary>
        private double[] GetColumnExplicitMaxWidths()
        {
            var explicitMaxWidths = new double[_columnWidths!.Length];
            for (var i = 0; i < explicitMaxWidths.Length; i++)
                explicitMaxWidths[i] = double.PositiveInfinity;

            var availCellWidth = GetAvailableCellWidth();

            foreach (var row in _allRows)
            {
                foreach (var cell in row.Boxes)
                {
                    var cellInlineMaxSize = CellInlineMaxSize(cell);
                    if (!CssValueParser.IsValidLength(cellInlineMaxSize)) continue;

                    var col = GetCellRealColumnIndex(cell);
                    col = explicitMaxWidths.Length > col ? col : explicitMaxWidths.Length - 1;
                    var colSpan = ColSpanOf(cell);
                    var cellMaxWidth = CssValueParser.ParseLength(cellInlineMaxSize, availCellWidth, cell) / colSpan;

                    for (var j = 0; j < colSpan && col + j < explicitMaxWidths.Length; j++)
                        explicitMaxWidths[col + j] = Math.Min(explicitMaxWidths[col + j], cellMaxWidth);
                }
            }

            return explicitMaxWidths;
        }

        /// <summary>
        /// Gets the width available for cells
        /// </summary>
        /// <returns></returns>
        /// <remarks>
        /// It takes away the cell-spacing from <see cref="GetAvailableTableWidth"/>
        /// </remarks>
        private double GetAvailableCellWidth() => CellSpaceFor(GetAvailableTableWidth());

        /// <summary>
        /// The room left for column content once <paramref name="tableInlineSize"/> has paid for the
        /// table's own border-spacing slots, its own two column-axis borders, and its own two
        /// column-axis padding edges (separated model only - zero under <c>collapse</c>, where the
        /// style itself is zeroed). Split out of <see cref="GetAvailableCellWidth"/> so a candidate
        /// table width other than <see cref="GetAvailableTableWidth"/>'s own (<see
        /// cref="CalculateFixedColumnWidths"/>'s <c>max-width</c> clamp) converts through the same
        /// arithmetic instead of a second copy of it. <paramref name="tableInlineSize"/> is expected on
        /// the same basis <see cref="GetWidthSum"/> returns - the grid's full border-box total -
        /// which is exactly what <see cref="GetAvailableTableWidth"/>/<see cref="GetMaxTableWidth"/>
        /// now also return, box-sizing already folded in.
        /// </summary>
        private double CellSpaceFor(double tableInlineSize) =>
            tableInlineSize - SumHorizontalSpacing() - TableInlineBorderStart - TableInlineBorderEnd
            - TableInlinePaddingStart - TableInlinePaddingEnd;

        /// <summary>
        /// Gets the current sum of column widths
        /// </summary>
        /// <returns></returns>
        private double GetWidthSum()
        {
            double f = 0f;

            foreach (var t in _columnWidths!)
            {
                if (double.IsNaN(t))
                    throw new Exception("CssTable Algorithm error: There's a NaN in column widths");
                else
                    f += t;
            }

            // Take cell-spacing - one border-spacing slot per column boundary (columnCount + 1 of
            // them), minus one slot for every collapsed column: a collapsed column contributes
            // neither its own width (already zeroed by CollapseColumnWidths) nor a border-spacing
            // slot of its own, matching LayoutBodyRow's cursor advance not spacing past it either.
            // Without this a table with a collapsed column measured one border-spacing unit wider
            // than a table genuinely built with one fewer column.
            f += SumHorizontalSpacingExcludingCollapsedColumns();

            //Take table borders
            f += TableInlineBorderStart + TableInlineBorderEnd;

            // Take the table's own padding (separated model only - zero under collapse, where the
            // style itself is zeroed in PerformLayout) - the grid's own border-box total, which this
            // whole method returns, includes it the same way it already includes the table's own
            // border.
            f += TableInlinePaddingStart + TableInlinePaddingEnd;

            // A table with no columns at all - no cell anywhere, so _columnWidths is empty - has
            // nothing here to size from: every term above is 0 or a border/spacing constant that
            // doesn't depend on content. CSS 2.1 §17.4 still gives such a table its own specified
            // width, same as a non-empty one, so floor at GetAvailableTableWidth()'s resolved value
            // when the author wrote one. (A non-empty table's trailing col-only columns are NOT this
            // case - _columnWidths is non-empty there, and GetWidthSum must NOT be bumped up to the
            // specified width in that case; see the ActualRight/ActualBottom comment in PerformLayout
            // for why - issue #1267.)
            if (_columnWidths!.Length == 0 && _widthSpecified)
            {
                f = Math.Max(f, GetAvailableTableWidth());
            }

            return f;
        }

        /// <summary>
        /// Gets the span attribute of the tag of the specified box
        /// </summary>
        /// <param name="b"></param>
        private static int GetSpan(CssBox b)
        {
            var f = CssValueParser.ParseNumber(b.GetAttribute("span"), 1);

            return Math.Max(1, Convert.ToInt32(f));
        }

        /// <summary>
        /// Gets the minimum width of each column
        /// </summary>
        private double[] GetColumnMinWidths()
        {
            if (_columnMinWidths != null) return _columnMinWidths;
            _columnMinWidths = new double[_columnWidths!.Length];

            var availCellWidth = GetAvailableCellWidth();

            foreach (var row in _allRows)
            {
                foreach (var cell in row.Boxes)
                {
                    var colspan = ColSpanOf(cell);
                    var col = GetCellRealColumnIndex(cell);

                    // See the matching skip in GetColumnsMinMaxWidthByContent (issue #665): a cell
                    // confined to collapsed column(s) must not size those columns up from its own
                    // (invisible) content.
                    if (CellOccupiesOnlyCollapsedColumns(col, colspan)) continue;

                    // A straddling cell's own leftover min-width belongs to the last *visible* column
                    // it spans (issue #667) - walking back off a trailing collapsed column, since that
                    // column is about to be zeroed by CollapseColumnWidths regardless of what's assigned
                    // to it here. CellOccupiesOnlyCollapsedColumns above guarantees at least one visible
                    // column exists in the span, so this always finds one at or before col.
                    var affectColumn = Math.Min(col + colspan, _columnMinWidths.Length) - 1;
                    while (affectColumn > col && IsColumnCollapsed(affectColumn)) affectColumn--;

                    var spannedWidth = GetSpannedMinWidth(row, col, colspan) + GetInteriorSpacing(col, colspan);

                    // CssBox.GetMinMaxWidth has no vertical-writing-mode-aware equivalent - see
                    // GetColumnsMinMaxWidthByContent's own remarks - so a vertical table's content-
                    // driven minimum falls back to 0 (only an explicit min-width/min-height still
                    // constrains the column) rather than measuring horizontal word-wrap content that
                    // does not describe this cell's own (vertical) flow.
                    var cellMinWidth = 0d;
                    if (!_isVertical)
                    {
                        cell.GetMinMaxWidth(_graphics, out cellMinWidth, out _);
                        cellMinWidth = QuirksNowrapMinimumWidth(cell, cellMinWidth, availCellWidth);
                    }

                    // A vertical table's column-sizing hint IS a cell's own explicit `height`
                    // (CellInlineSize - see CalculateColumnWidths), and CSS 2.1 17.5.3 makes a table
                    // cell's own specified size an unshrinkable floor at the cell's own layout time
                    // (CssLayoutEngine.ApplyHeight's Math.Max against IsTableCell - never actually
                    // shrunk by anything the table algorithm does). Folding that same floor in here
                    // keeps ShrinkColumnsToFitAvailableWidth from thinking it can reduce a column below
                    // a value a cell's own layout is going to reassert regardless, which would leave the
                    // column's bookkeeping (interior spacing, the next column's start position, the
                    // table's own reported width) inconsistent with what the cell actually paints.
                    if (_isVertical)
                    {
                        var cellInlineSize = CellInlineSize(cell);
                        if (CssValueParser.IsValidLength(cellInlineSize))
                            cellMinWidth = Math.Max(cellMinWidth, CssValueParser.ParseLength(cellInlineSize, availCellWidth, cell));
                    }

                    var cellInlineMinSize = CellInlineMinSize(cell);
                    if (cellInlineMinSize != "0" && CssValueParser.IsValidLength(cellInlineMinSize))
                    {
                        cellMinWidth = Math.Max(cellMinWidth, CssValueParser.ParseLength(cellInlineMinSize, availCellWidth, cell));
                    }

                    _columnMinWidths[affectColumn] = Math.Max(_columnMinWidths[affectColumn], cellMinWidth - spannedWidth);
                }
            }

            return _columnMinWidths;
        }

        /// <summary>
        /// The gap between <c>ClientLeft</c> and the first column's own start (<c>startX</c>) - zero
        /// under <c>collapse</c>, unlike every other use of <see cref="HorizontalSpacingAt"/> at line 0:
        /// <c>ClientLeft</c> already reserves the table's own half of the outer edge via
        /// <see cref="DerivedStyle.SetCollapsedUsedBorderWidths"/>, so adding
        /// <c>HorizontalSpacingAt(0)</c> (also half that same width, negative) here would double-count
        /// it. Every other line-0/line-ColumnCount use pairs the spacing term with a matching border-width
        /// term that cancels it the same way (<c>_tableBox.ActualRight</c>'s
        /// <c>tableRight + HorizontalSpacingAt(columnCount) + ActualBorderRightWidth</c>, and
        /// <c>contentBottom</c>/<c>gridBorderBoxBottom</c>'s two-statement equivalent on the row axis) -
        /// <c>startX</c>/<c>startY</c> are the one case with no such partner, because <c>ClientLeft</c>/
        /// <c>ClientTop</c> already folded the border term in directly.
        /// </summary>
        /// <remarks>
        /// Under <c>collapse</c> this is <c>-ActualBorderLeftWidth / 2</c>, not 0: <c>ClientLeft</c>
        /// already added the whole <c>VW[0]</c> once (it is <c>Location.X + ActualBorderLeftWidth</c> here,
        /// since the table's own padding is always zero in THIS model - PerformLayout zeroes the style;
        /// the separated model, the other branch below, keeps whatever padding the author declared, and
        /// ClientLeft folds that in too), and the first cell's own border box starts at that line's
        /// <i>centre</i>, one half-width inside the table's border box - so this gives back the half the
        /// cell itself reserves. That is deliberate, not a double-count: the table's border box holds the
        /// whole outermost line (see <see cref="ApplyCollapsedUsedBorderWidths"/>'s own remarks) while the
        /// cell holds its inner half, so the two edges are exactly <c>VW[0]/2</c> apart. Verified by hand
        /// against <c>GetWidthSum</c>'s own (independently-derived) total, which sums
        /// <c>SumHorizontalSpacing()</c>'s two <c>-VW/2</c> outer terms against the table's own two whole
        /// widths and so lands on <c>columns + VW[0]/2 + VW[n]/2</c> - the same border box this places the
        /// first cell inside of.
        /// </remarks>
        private double StartXSpacing() =>
            _tableBox.BorderCollapse.Value == BorderCollapseMode.Collapse ? -TableInlineBorderStart / 2 : ColumnAxisBorderSpacing;

        /// <summary>The row-axis twin of <see cref="StartXSpacing"/> - see its own remarks.</summary>
        private double StartYSpacing() =>
            _tableBox.BorderCollapse.Value == BorderCollapseMode.Collapse ? -TableRowAxisBorderStart / 2 : RowAxisBorderSpacing;

        /// <summary>
        /// CSS <c>border-spacing</c>'s two values are physical (horizontal = X gaps, vertical = Y gaps),
        /// unaffected by writing-mode - so which one is the *column*-axis spacing (the role
        /// <see cref="HorizontalSpacingAt"/>/<see cref="StartXSpacing"/> need) swaps with
        /// <see cref="_isVertical"/> the same way <see cref="TableInlineBorderStart"/> does for border
        /// width.
        /// </summary>
        private double ColumnAxisBorderSpacing => _isVertical ? _tableBox.ActualBorderSpacingVertical : _tableBox.ActualBorderSpacingHorizontal;

        private double RowAxisBorderSpacing => _isVertical ? _tableBox.ActualBorderSpacingHorizontal : _tableBox.ActualBorderSpacingVertical;

        /// <summary>The table's own border width consumed at the row axis's start edge - see <see cref="TableInlineBorderStart"/>.</summary>
        private double TableRowAxisBorderStart => _isVertical ? _tableBox.ActualBorderLeftWidth : _tableBox.ActualBorderTopWidth;

        private double TableRowAxisBorderEnd => _isVertical ? _tableBox.ActualBorderRightWidth : _tableBox.ActualBorderBottomWidth;

        /// <summary>The table's own padding consumed at the row axis's end edge - see <see cref="TableInlinePaddingStart"/>.</summary>
        private double TableRowAxisPaddingEnd => _isVertical ? _tableBox.ActualPaddingRight : _tableBox.ActualPaddingBottom;

        /// <summary>
        /// The box-sizing-dependent padding+border a specified <c>width</c>/<c>height</c> on the table
        /// element itself does NOT already cover, along the column axis - zero under
        /// <c>box-sizing: border-box</c> (the HTML Standard's default for a real <c>&lt;table&gt;</c>,
        /// via the user-agent sheet), the table's own padding+border under <c>content-box</c> (a
        /// <c>display: table</c> element with no author box-sizing, per CSS Sizing 3). Added to a raw
        /// parsed <c>width</c>/<c>height</c> in <see cref="GetAvailableTableWidth"/>/<see
        /// cref="GetMaxTableWidth"/> so both read on the same basis <see cref="GetWidthSum"/> already
        /// does - the grid's own full border-box total - regardless of which box model the author
        /// specified against.
        /// </summary>
        private double TableInlineBoxSizeIncluded => _isVertical ? _tableBox.ActualBoxSizeIncludedHeight : _tableBox.ActualBoxSizeIncludedWidth;

        /// <summary>
        /// The gap a row/column cursor advances by when it crosses vertical grid line
        /// <paramref name="line"/> (0..ColumnCount) under <c>collapse</c>. <see
        /// cref="ApplyCollapsedUsedBorderWidths"/> already gives every participant on either side of a
        /// grid line <b>half</b> the resolved width as its own used border, baked into its
        /// <c>Location</c>/<c>ActualRight</c> - so at an <b>interior</b> line the two neighbors' own
        /// halves already sum to the whole resolved width between them, and the cursor needs no
        /// additional gap at all (<c>0</c>): moving it by the resolved width on top of that would
        /// double-count the one shared border (issue #1138). Only the table's own two <b>outer</b> edges
        /// (line 0 and <see cref="_columnCount"/>) still pull back by half the width - the table's own
        /// border box holds the <i>whole</i> line there (issue #1257) and the cell holds its inner half,
        /// so pulling back by half is exactly what leaves the two meeting at the line's centre (see
        /// <see cref="StartXSpacing"/>/<see cref="StartYSpacing"/> for how the two are reconciled without
        /// double-counting that edge either).
        /// </summary>
        private double HorizontalSpacingAt(int line)
        {
            if (_tableBox.BorderCollapse.Value != BorderCollapseMode.Collapse) return ColumnAxisBorderSpacing;
            if (_collapsedBorders is not { } model || model.VerticalLineWidth.Length == 0) return 0;

            if (line <= 0 || line >= _columnCount)
            {
                var width = model.VerticalLineWidth[Math.Clamp(line, 0, model.VerticalLineWidth.Length - 1)];
                return -width / 2;
            }

            return 0;
        }

        /// <summary>The gap a row cursor advances by when it crosses horizontal grid line <paramref name="line"/> (0..RowCount) - see <see cref="HorizontalSpacingAt"/>'s own remarks, which apply identically on this axis.</summary>
        private double VerticalSpacingAt(int line)
        {
            if (_tableBox.BorderCollapse.Value != BorderCollapseMode.Collapse) return RowAxisBorderSpacing;
            if (_collapsedBorders is not { } model || model.HorizontalLineWidth.Length == 0) return 0;

            var rowCount = _grid?.RowCount ?? 0;
            if (line <= 0 || line >= rowCount)
            {
                var width = model.HorizontalLineWidth[Math.Clamp(line, 0, model.HorizontalLineWidth.Length - 1)];
                return -width / 2;
            }

            return 0;
        }

        /// <summary>
        /// Sums <see cref="HorizontalSpacingAt"/> over every vertical grid line - what
        /// <see cref="GetAvailableCellWidth"/>'s own pre-existing flat-spacing formula summed without
        /// ever excluding a collapsed column's own boundary (only <see cref="GetWidthSum"/> did that);
        /// preserved here rather than reconciling the two, since fixing that asymmetry is unrelated to
        /// replacing the flat spacing constant with resolved widths.
        /// </summary>
        private double SumHorizontalSpacing()
        {
            double total = 0;
            for (var line = 0; line <= _columnCount; line++) total += HorizontalSpacingAt(line);
            return total;
        }

        /// <summary>
        /// <see cref="SumHorizontalSpacing"/>, minus one boundary per collapsed column - the per-line
        /// translation of <see cref="GetWidthSum"/>'s own pre-existing
        /// <c>(columnCount + 1 - CollapsedColumnCount())</c> removal: a collapsed column contributes
        /// neither its own width (already zeroed by <see cref="CollapseColumnWidths"/>) nor a
        /// border-spacing slot of its own, matching <see cref="LayoutBodyRow"/>'s cursor advance not
        /// spacing past it either. The boundary immediately after each collapsed column is the one
        /// skipped, mirroring <see cref="GetInteriorSpacing"/>'s and <c>LayoutBodyRow</c>'s own choice of
        /// which side of a collapsed column carries no spacing.
        /// </summary>
        private double SumHorizontalSpacingExcludingCollapsedColumns()
        {
            double total = 0;
            for (var line = 0; line <= _columnCount; line++)
            {
                if (line > 0 && IsColumnCollapsed(line - 1)) continue;
                total += HorizontalSpacingAt(line);
            }
            return total;
        }

        /// <summary>
        /// Determines if a row would cross a page boundary.
        /// </summary>
        /// <param name="container">the container whose page grid <paramref name="estimatedBottom"/> is checked against, or null</param>
        /// <param name="estimatedBottom">the row's estimated far edge along this table's row axis</param>
        /// <param name="availableHeight">the current band's usable height, net of any repeated footer</param>
        /// <param name="currentPageNumber">the band <paramref name="estimatedBottom"/> is measured from</param>
        /// <param name="pageHeight">
        /// This table's own effective page height - <see cref="double.MaxValue"/> when this table's row
        /// loop doesn't paginate (a measurement pass, or a vertical table's forced-unpaged row loop - see
        /// its own call site's remarks). Checked instead of <c>container.PageSize.Height</c> directly:
        /// the container's real page size stays finite for a vertical table in an ordinary multi-page
        /// document even though this table's own <paramref name="estimatedBottom"/> is a row-axis
        /// (physical-X) quantity that has no relationship to the container's physical-Y page bands - so
        /// checking the container's page size here compared a row-axis coordinate against a column-axis
        /// boundary and could fire a spurious mid-table break, contradicting the whole-table monolithic
        /// treatment <see cref="MonolithicContent.IsUnresumableVerticalTable"/> gives a vertical table.
        /// </param>
        private bool WillCrossPageBoundary(HtmlContainerInt? container, double estimatedBottom, double availableHeight, int currentPageNumber, double pageHeight)
        {
            if (container is null || pageHeight >= double.MaxValue - 1)
                return false;

            var currentPageBottom = Grid(container).PageTopOf(currentPageNumber) + availableHeight;

            return estimatedBottom > currentPageBottom;
        }

        /// <summary>
        /// Phase 3: Calculates the Y position for footer at the bottom of current page
        /// </summary>
        private double CalculateFooterPositionAtPageBottom(HtmlContainerInt container, double currentY, int currentPageNumber)
        {
            if (container.PageSize.Height >= double.MaxValue - 1)
                return currentY;

            // PageBottomOf is already the margin-free content band's bottom (the band height
            // itself excludes both margins - see the availableHeight fix above) - subtracting
            // marginBottom again pulled the footer up an extra marginBottom short of the real
            // page bottom.
            return Grid(container).PageBottomOf(currentPageNumber) - _footerHeight;
        }

        /// <summary>
        /// Phase 3: Estimates the height a row will need (for page break detection)
        /// </summary>
        /// <remarks>
        /// A heuristic, not exact geometry - already known to undershoot a row holding block content by
        /// roughly 2x (see the pre-check callers' own remarks), with real layout correcting the answer
        /// afterward. Passed as a method group in one caller (<c>_bodyRows.Sum(EstimateRowHeight)</c>), so
        /// this deliberately does not take a grid-row index the way the real (non-estimated) row-advance
        /// call sites do; <see cref="VerticalSpacingAt"/> at an arbitrary interior line (1) stands in for
        /// "whatever this row's own boundary resolves to", which is exact for the overwhelmingly common
        /// case of uniform border widths across a table and only approximate otherwise - acceptable for an
        /// estimate real layout supersedes.
        /// </remarks>
        private double EstimateRowHeight(CssBox row)
        {
            double maxHeight = 0;

            foreach (var cell in row.Boxes)
            {
                // Include padding and border widths — these are computable from CSS properties
                // before the cell is laid out, making the estimate more accurate and preventing
                // page break detection from firing too late.
                var estimatedHeight = (cell.ActualFont?.Height ?? 12)
                    + cell.ActualPaddingTop + cell.ActualPaddingBottom
                    + cell.ActualBorderTopWidth + cell.ActualBorderBottomWidth;
                maxHeight = Math.Max(maxHeight, estimatedHeight);
            }

            return maxHeight + VerticalSpacingAt(1);
        }

        /// <summary>
        /// Phase 3: Calculates offset needed to move to the next page
        /// </summary>
        private double CalculatePageBreakOffset(HtmlContainerInt container, double currentY, int currentPageNumber)
        {
            if (container.PageSize.Height >= double.MaxValue - 1)
                return 0;

            return Grid(container).PageTopOf(currentPageNumber + 1) - currentY;
        }

        /// <summary>
        /// css-break §3.1 keep-with-next: break-after/break-before: avoid on the sibling(s) immediately
        /// preceding the table (e.g. the UA default <c>h1-h6 { break-after: avoid }</c> under
        /// @media print) forbids the break a whole-table relocation would otherwise introduce between
        /// them and the table. Extends <paramref name="pageBreakOffset"/> so the run lands at the next
        /// page's content top with the table positioned right after it, when the run starts on the same
        /// page as <paramref name="currentY"/> and, together with <paramref name="trailingHeight"/> (the
        /// content the table itself still needs room for - the whole body, or just the header plus its
        /// first row, depending on the caller), it fits within <paramref name="availableHeight"/>. An
        /// unsatisfiable avoid is relaxed per spec and the returned offset is unchanged, moving the table
        /// alone exactly as before. Used by <see cref="MoveTheTableToTheNextPage"/>.
        /// </summary>
        private double PullKeepWithNextRun(HtmlContainerInt container, double currentY, double pageBreakOffset,
            int currentPageNumber, double availableHeight, double trailingHeight)
        {
            // The ladder itself belongs to EarlyBreak, which owns it for every other mover; the pre-check
            // supplies what only it knows - an *estimate* of the room the table still needs, since its rows
            // are not placed yet - and carries the move out itself, because there is no laid-out box here
            // for a stated decision to re-place.
            var (run, extraAbove, _) = EarlyBreak.TravellingRun(
                _tableBox, currentY, Grid(container).PageTopOf(currentPageNumber), trailingHeight, availableHeight);

            if (run.Count == 0) return pageBreakOffset;

            // One common offset lands the retained run's top at the next page's content top and keeps the
            // run→table spacing intact.
            var groupOffset = pageBreakOffset + extraAbove;

            foreach (var member in run)
            {
                member.OffsetTop(groupOffset);
            }

            return groupOffset;
        }

        #endregion
    }
}
