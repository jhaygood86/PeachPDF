using PeachPDF;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Fragmentation;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using PeachBrackets.Svg;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// The parent-grid track geometry threaded into a <c>subgrid</c> grid item so it lays its own items out
    /// against the parent's tracks (CSS Grid Level 2 §9). Set transiently on <see cref="CssBox.SubgridContext"/>
    /// by the parent engine immediately before laying the child out, then cleared. Sizes (not absolute
    /// positions) are adopted so the parent's cell translation lands the child's tracks on the parent lines.
    /// </summary>
    internal sealed class GridSubgridContext
    {
        /// <summary>The parent's spanned column-track sizes the child adopts; null ⇒ columns are not
        /// subgridded (the child sizes its own columns).</summary>
        public IReadOnlyList<double>? ColumnSizes { get; set; }

        /// <summary>Each adopted column track's start position <b>relative to the first spanned track</b>, so the
        /// child reproduces the parent's exact line positions (including any <c>justify-content</c> space
        /// distribution) once the parent translates its cell into place.</summary>
        public IReadOnlyList<double>? ColumnOffsets { get; set; }

        /// <summary>The number of subgridded row tracks (= the item's row span in the parent).</summary>
        public int RowCount { get; set; }

        /// <summary>The parent's spanned row-track sizes the child adopts; null ⇒ <b>report mode</b> — the child
        /// self-sizes its rows and writes them to <see cref="ReportedRowSizes"/> for the parent to consume.</summary>
        public IReadOnlyList<double>? RowSizes { get; set; }

        /// <summary>Each adopted row track's start position relative to the first spanned row (see
        /// <see cref="ColumnOffsets"/>).</summary>
        public IReadOnlyList<double>? RowOffsets { get; set; }

        /// <summary>Report-mode output: the child's self-sized per-subrow heights (one per adopted row).</summary>
        public double[]? ReportedRowSizes { get; set; }

        /// <summary>The names of the parent's lines the subgrid spans, one entry per subgrid line (a span of <i>n</i> tracks has <i>n</i> + 1), which
        /// the subgrid inherits in addition to its own (CSS Grid Level 2 §9.2). Null for an axis that is not subgridded.</summary>
        public IReadOnlyList<IReadOnlyList<string>>? ColumnLineNames { get; set; }

        /// <summary>The row-axis twin of <see cref="ColumnLineNames"/>.</summary>
        public IReadOnlyList<IReadOnlyList<string>>? RowLineNames { get; set; }

        /// <summary>The parent's column and row gaps. A subgrid whose own gap differs from them puts half the difference on each side of a line as margin on the
        /// items there (css-grid-2 9.4).</summary>
        public double ParentColumnGap { get; set; }

        public double ParentRowGap { get; set; }
    }

    /// <summary>
    /// Lays out a CSS Grid container (<c>display: grid</c> / <c>inline-grid</c>,
    /// <see href="https://www.w3.org/TR/css-grid-2/">CSS Grid Layout Module Level 1/2</see>).
    ///
    /// Scope: explicit and auto track sizing (lengths, %, <c>fr</c>, <c>auto</c>,
    /// <c>min-content</c>/<c>max-content</c>, <c>minmax()</c>, <c>fit-content()</c>, <c>repeat()</c>
    /// including <c>auto-fill</c>/<c>auto-fit</c>), line-based placement with spans, named lines and
    /// <c>grid-template-areas</c>, auto-placement (<c>grid-auto-flow</c>), implicit tracks, gaps,
    /// box/content alignment (including block-axis <c>baseline</c> item alignment), and subgrid (Level 2 §9,
    /// on either or both axes, via <see cref="GridSubgridContext"/>). Masonry and inline-axis (justify)
    /// baseline alignment are out of scope — see docs/html-css-support.md.
    ///
    /// The engine mirrors <see cref="CssLayoutEngineFlex"/>: it resolves the container's content width via
    /// <see cref="CssLayoutEngine.GetBoxWidth(Canvas, CssBox, double?)"/>, lays each item out at a provisional origin, then translates
    /// it into its final cell with <see cref="CssBox.OffsetLeft(double)"/>/<see cref="CssBox.OffsetTop(double)"/>.
    /// </summary>
    internal sealed partial class CssLayoutEngineGrid
    {
        private readonly CssBox _gridBox;

        /// <summary>Whether the grid's inline axis (its columns) runs along physical Y - any vertical writing mode.</summary>
        private bool _vertical;

        /// <summary>Whether this is a <c>horizontal-tb</c> grid with <c>direction: rtl</c>, whose columns are numbered from the right.</summary>
        private bool _rtl;

        /// <summary>
        /// The margin, border and padding a subgrid has at each end of an adopted axis (CSS Grid Level 2 §9.2). The adopted tracks sit on the parent's
        /// lines, at the subgrid's margin edge, so the items in the first and last track are inset by these instead of the tracks being moved. Zero for
        /// an axis that is not subgridded (and in a vertical or <c>rtl</c> grid, whose axes this does not yet map).
        /// </summary>
        private double _colStartInset, _colEndInset, _rowStartInset, _rowEndInset;

        /// <summary>The right edge of the content box <c>direction: rtl</c> reflects about (narrower than the box for an inline-grid that shrinks to its tracks).</summary>
        private double _mirrorRight;

        /// <summary>The container's frame for converting logical track geometry to physical boxes, built once its inline size is known (vertical writing modes only).</summary>
        private WritingModeFrame _frame;

        private CssLayoutEngineGrid(CssBox gridBox)
        {
            _gridBox = gridBox;
        }

        /// <param name="g">the graphics context layout is running against</param>
        /// <param name="gridBox">the grid container to lay out</param>
        /// <param name="resume">
        /// a <see cref="GridBreakToken"/> naming which row this container's commit pass stopped in and
        /// which of that row's items did not finish their own content on an earlier fragmentainer pass,
        /// or null to lay the container out from the start.
        /// </param>
        public static async ValueTask PerformLayout(Canvas g, CssBox gridBox, BreakToken? resume = null)
        {
            try
            {
                await new CssLayoutEngineGrid(gridBox).Layout(g, resume);
            }
            catch (Exception ex) when (ex is not SynchronousOnlyViolationException)
            {
                if (gridBox.HtmlContainer is { } container)
                    throw container.RenderError(HtmlRenderErrorType.Layout, "Failed grid layout", ex);
            }
        }

        /// <summary>A resolved grid track: its authored definition, its used size, and its start position.</summary>
        private sealed class Track
        {
            public required GridTrackSize Def { get; init; }
            public double Size { get; set; }
            public double Position { get; set; }

            /// <summary>An empty <c>auto-fit</c> track: it has no size and the gap beside it collapses (css-grid-1 section 7.2.3.2). Any other
            /// track keeps its gaps, however small it ends up.</summary>
            public bool Collapsed { get; set; }
        }

        private async ValueTask Layout(Canvas g, BreakToken? resume)
        {
            // A resumed pass re-enters only the row its commit pass stopped in, and only that row's
            // unfinished items - every earlier phase (placement, track sizing, row relocation) already
            // ran on the fresh pass and its results are still sitting on the live box tree, untouched.
            // Mirrors CssLayoutEngineFlex.Layout's identical short-circuit.
            if (resume is GridBreakToken gridResume)
            {
                _vertical = _gridBox.WritingMode.Value.IsVertical();
                await StateContainerFrame(g, resumed: true);
                await ResumeCommitPass(g, gridResume);
                return;
            }

            _vertical = _gridBox.WritingMode.Value.IsVertical();
            await StateContainerFrame(g, resumed: false);
            if (IsLanes)
                await LayoutLanes(g);
            else
                await LayoutFresh(g);
            await StateSpannedFrames(g);
        }

        private async ValueTask LayoutFresh(Canvas g)
        {

            _vertical = _gridBox.WritingMode.Value.IsVertical();
            _rtl = !_vertical && _gridBox.Direction.Value == DirectionMode.Rtl;

            // Container inline size — resolved exactly like any other block box's width (this also carries
            // the per-page reflow seam via GetBoxWidth).
            var containerWidth = await CssLayoutEngine.GetBoxWidth(g, _gridBox);
            _gridBox.ActualRight = _gridBox.Location.X + containerWidth + _gridBox.ActualBoxSizeIncludedWidth;
            _gridBox.ActualBottom = _gridBox.Location.Y;

            // Pre-apply a definite height so ClientBottom is valid for percentage row tracks / alignment.
            // Definite means the height resolved, not merely that one was declared - see
            // CssLayoutEngineFlex's own copy of this for the percentage-against-an-indefinite-basis case
            // (CSS Box Sizing 4 §5) that a `?? 0` fallback silently turned into a zero-height container.
            var resolvedHeight = CssValueParser.IsValidLength(_gridBox.Height)
                                 || CssLayoutEngine.TryGetAspectRatioHeight(_gridBox, out _)
                ? CssLayoutEngine.GetBoxHeight(_gridBox)
                : null;
            var hasDefiniteHeight = resolvedHeight is not null;

            // The block axis is the height of a horizontal grid and the width of a vertical one, and what
            // makes it definite is the property on that axis: the percentage rows, the stretch of auto rows
            // and align-content all hang on this one fact. A vertical grid's inline size is its height
            // instead, which the column tracks are sized against (an auto height is content-sized below).
            var hasDefiniteBlock = _vertical ? CssValueParser.IsValidLength(_gridBox.Width) : hasDefiniteHeight;
            if (hasDefiniteHeight)
            {
                _gridBox.ActualBottom = _gridBox.Location.Y + resolvedHeight!.Value;
            }

            // A position: running() child (css-gcpm-3) never becomes a grid item - it is excluded from
            // this container's own algorithm the same way it is excluded from plain block flow
            // (CssBox.LayoutBlockChildren), registered here instead since grid items never reach that
            // loop at all.
            foreach (var runningChild in _gridBox.Boxes.Where(b => b.IsRunningPositioned))
            {
                runningChild.RegisterAsRunningElement(_gridBox);
            }

            var items = _gridBox.Boxes
                .Where(DomUtils.GeneratesFlexOrGridItem)
                .ToList();

            // A grid whose only children are absolutely positioned still has its tracks: they are the grid areas those children are placed against
            // (css-grid-1 section 9), so it is laid out like any other rather than stopping here.
            if (items.Count == 0 && !_gridBox.Boxes.Any(static b => b.Position.Value is PositionMode.Absolute && !b.IsRunningPositioned))
            {
                if (!hasDefiniteHeight)
                    _gridBox.ActualBottom = _gridBox.Location.Y + _gridBox.ActualBoxSizeIncludedHeight;
                return;
            }

            // An item pinned by an earlier generation's commit pass must be measured from what the author wrote, not from that pin: a generation that
            // measures it against another page's width would otherwise read its own earlier answer back as authored (see ItemContentCommit.UnpinIfPinned).
            foreach (var item in items)
                ItemContentCommit.UnpinIfPinned(item);

            var inlineIsIndefinite = _vertical && !hasDefiniteHeight;
            var contentWidth = _vertical
                ? hasDefiniteHeight ? _gridBox.ClientBottom - _gridBox.ClientTop : 0
                : _gridBox.ClientRight - _gridBox.ClientLeft;
            var columnGap = ParseGap(_gridBox.FlexColumnGap, contentWidth);

            // A percentage row gap resolves against the container's height, and against an indefinite one the percentage counts as 0 while the rows are sized
            // (css-grid-1 11.1, css-align-3 8.1: `calc(20px + 5%)` is 20px); it takes its final value from the height the rows then give the container.
            var rowGapIsPercentage = _gridBox.FlexRowGap.Value is { IsValue: true, Value: { } rowGapLength } && (rowGapLength.IsCalc ? rowGapLength.CalcText!.Contains('%') : rowGapLength.Length!.Value.Type == Length.Unit.Percent);
            var sizingRowGap = _vertical || !rowGapIsPercentage || hasDefiniteHeight
                ? ParseGap(_gridBox.FlexRowGap, !_vertical && hasDefiniteHeight ? _gridBox.ClientBottom - _gridBox.ClientTop : contentWidth)
                : ParseGap(_gridBox.FlexRowGap, 0);
            var rowGap = sizingRowGap;

            // The templates were parsed once at cascade time (CssProperty<GridTemplate>); read them directly.
            var colTemplate = _gridBox.GridTemplateColumns.Value;
            var rowTemplate = _gridBox.GridTemplateRows.Value;

            // ── Subgrid (CSS Grid Level 2 §9): a grid item whose column/row template is `subgrid` adopts the
            // parent grid's tracks along that axis. The parent threads the spanned track geometry in through
            // _gridBox.SubgridContext; with no parent grid (context null / no column sizes) `subgrid` behaves
            // as `none` (falls through to the normal implicit-auto-grid path).
            var subgrid = _gridBox.SubgridContext;
            var colSubgrid = colTemplate?.IsSubgrid == true && subgrid?.ColumnSizes is not null;
            var rowSubgrid = rowTemplate?.IsSubgrid == true && subgrid is not null;

            // The gap a subgrid's own subgrids measure their margins against is the one actually between the lines, which is the root grid's: a
            // subgrid's own `gap` is only the spacing it asks its items to look as if they had.
            double LineColumnGap() => colSubgrid && subgrid is not null ? subgrid.ParentColumnGap : columnGap;
            double LineRowGap() => rowSubgrid && subgrid is not null ? subgrid.ParentRowGap : rowGap;

            if (!_vertical && !_rtl)
            {
                if (colSubgrid && subgrid is not null) _colGapHalf = SubgridGapHalf(_gridBox.FlexColumnGap, subgrid.ParentColumnGap, contentWidth);
                if (rowSubgrid && subgrid is not null) _rowGapHalf = SubgridGapHalf(_gridBox.FlexRowGap, subgrid.ParentRowGap, contentWidth);
                if (colSubgrid)
                {
                    _colStartInset = _gridBox.ActualMarginLeft + _gridBox.ActualBorderLeftWidth + _gridBox.ActualPaddingLeft;
                    _colEndInset = _gridBox.ActualMarginRight + _gridBox.ActualBorderRightWidth + _gridBox.ActualPaddingRight;
                }
                if (rowSubgrid)
                {
                    _rowStartInset = _gridBox.ActualMarginTop + _gridBox.ActualBorderTopWidth + _gridBox.ActualPaddingTop;
                    _rowEndInset = _gridBox.ActualMarginBottom + _gridBox.ActualBorderBottomWidth + _gridBox.ActualPaddingBottom;
                }
            }

            // ── Explicit tracks + grid-auto-flow. Row flow (default) fixes the column count and grows rows;
            // column flow fixes the row count and grows columns. Implicit tracks cycle grid-auto-columns/rows.
            // A column template's repeat(auto-fill|auto-fit, …) is resolved to a concrete count here. A
            // subgridded axis uses one auto placeholder per adopted track so the count/placement logic is
            // unchanged; the real (adopted) sizes replace the tracks after placement.
            List<GridTrackSize> explicitColDefs;
            (int Start, int Length)? autoFitRange;
            if (colSubgrid && subgrid?.ColumnSizes is { } adoptedColumns)
            {
                explicitColDefs = [.. Enumerable.Repeat(GridTrackSize.Auto, adoptedColumns.Count)];
                autoFitRange = null;
            }
            else
            {
                (explicitColDefs, autoFitRange) = ResolveColumnTemplate(colTemplate, contentWidth, columnGap);
            }

            // A row template's repeat(auto-fill|auto-fit, ...) repeats as often as fits the container's definite block size, and once without one.
            (int Start, int Length)? rowAutoFitRange = null;
            List<GridTrackSize> explicitRowDefs;
            if (rowSubgrid && subgrid is not null)
            {
                explicitRowDefs = [.. Enumerable.Repeat(GridTrackSize.Auto, subgrid.RowCount)];
            }
            else if (rowTemplate is { AutoRepeat: not GridAutoRepeatKind.None } && !_vertical)
            {
                (explicitRowDefs, rowAutoFitRange) = ResolveColumnTemplate(rowTemplate, hasDefiniteBlock ? BlockContentSize : 0, rowGap);
            }
            else
            {
                explicitRowDefs = ExpandTemplate(rowTemplate);
            }
            var autoColDefs = ExpandTrackSizes(_gridBox.GridAutoColumns);
            var autoRowDefs = ExpandTrackSizes(_gridBox.GridAutoRows);

            var flow = _gridBox.GridAutoFlow ?? Keywords.Row;
            var isColumnFlow = flow.IndexOf(Keywords.Column, StringComparison.OrdinalIgnoreCase) >= 0;
            var isDense = flow.IndexOf(Keywords.Dense, StringComparison.OrdinalIgnoreCase) >= 0;

            // Per-axis named-line tables: [name] from the templates, plus name-start/name-end lines each
            // grid-template-areas area contributes.
            var colLineNames = BuildLineNames(colTemplate, explicitColDefs.Count);
            var rowLineNames = BuildLineNames(rowTemplate, explicitRowDefs.Count);

            // A subgrid also has the parent's names for the lines it spans (§9.2), alongside the ones its own template declares.
            if (colSubgrid && subgrid?.ColumnLineNames is { } inheritedColumnNames) AddInheritedNames(colLineNames, inheritedColumnNames);
            if (rowSubgrid && subgrid?.RowLineNames is { } inheritedRowNames) AddInheritedNames(rowLineNames, inheritedRowNames);

            GridAreas? areas = null;
            if (!string.IsNullOrEmpty(_gridBox.GridTemplateAreas) && !_gridBox.GridTemplateAreas.Isi(Keywords.None))
            {
                // Scoped to this block: the pooled ref-struct token list must not live across an await.
                using var pooledTokens = CssValueParser.GetCssTokensPooled(_gridBox.GridTemplateAreas);
                List<Token> tokens = pooledTokens;
                areas = GridTemplateAreasGrammar.TryParse(tokens);
            }
            if (areas is not null)
            {
                foreach (var (name, b) in areas.Areas)
                {
                    AddLine(colLineNames, name + "-start", b.C1 + 1);
                    AddLine(colLineNames, name + "-end", b.C2 + 2);
                    AddLine(rowLineNames, name + "-start", b.R1 + 1);
                    AddLine(rowLineNames, name + "-end", b.R2 + 2);
                }
                // The area grid establishes the explicit grid size; pad with auto tracks (areas never
                // resize authored tracks). This drives fixedCount/colCount/rowCount below.
                while (explicitColDefs.Count < areas.ColCount) explicitColDefs.Add(GridTrackSize.Auto);
                while (explicitRowDefs.Count < areas.RowCount) explicitRowDefs.Add(GridTrackSize.Auto);
            }

            // The fixed-axis (explicit) track count: columns for row flow, rows for column flow.
            var fixedCount = Math.Max(1, isColumnFlow ? explicitRowDefs.Count : explicitColDefs.Count);

            var placements = PlaceItems(items, isColumnFlow, isDense, fixedCount, colLineNames, rowLineNames,
                isColumnFlow ? explicitColDefs.Count : explicitRowDefs.Count);
            var colCount = Math.Max(1, Math.Max(explicitColDefs.Count,
                placements.Count == 0 ? 0 : placements.Max(p => p.ColStart + p.ColSpan)));
            var rowCount = Math.Max(1, Math.Max(explicitRowDefs.Count,
                placements.Count == 0 ? 0 : placements.Max(p => p.RowStart + p.RowSpan)));

            // ── Column tracks. A subgridded column axis adopts the parent's spanned track sizes directly
            // (positioned from this grid's own client origin so the parent's cell translation lands them on the
            // parent lines); otherwise size them normally. What the sizing reads - the definitions, the collapsed
            // auto-fit columns and the items' intrinsic contributions - does not depend on the width the columns are
            // sized against, so it is gathered once and `SizeColumnsAt` can size them again for another page's measure.
            Track[] columns;
            Track[] rows;

            // The height an item's area has while the columns are being sized, when its rows are all fixed: an orthogonal item's width is the block
            // size its content takes at that inline size.
            double? FixedAreaHeightOf(Placement p)
            {
                var defs = BuildTrackDefs(explicitRowDefs, autoRowDefs, rowCount);
                var total = 0.0;
                for (var r = p.RowStart; r < p.RowStart + p.RowSpan && r < defs.Count; r++)
                {
                    if (!IsFixed(defs[r])) return null;
                    total += ResolveFixedRow(defs[r], false);
                }

                return total + ParseGap(_gridBox.FlexRowGap, 0) * (p.RowSpan - 1);
            }

            IReadOnlyList<GridTrackSize> colDefs = [];
            var collapsed = new bool[colCount];
            double[] colMinContent = [], colMaxContent = [];
            var stretchColumns = false;
            var columnsAdopted = colSubgrid && subgrid is { ColumnSizes: not null, ColumnOffsets: not null };
            if (!columnsAdopted)
            {
                colDefs = BuildTrackDefs(explicitColDefs, autoColDefs, colCount);

                // auto-fit collapses any repeated column that ended up with no items in it.
                if (autoFitRange is var (rangeStart, rangeLen) && rangeLen > 0)
                {
                    var usedCol = new bool[colCount];
                    foreach (var p in placements)
                        for (var c = p.ColStart; c < p.ColStart + p.ColSpan && c < colCount; c++)
                            usedCol[c] = true;
                    for (var c = rangeStart; c < rangeStart + rangeLen && c < colCount; c++)
                        if (!usedCol[c]) collapsed[c] = true;
                }

                // Intrinsic (min/max-content) contributions for auto/min-content/max-content/fit-content columns.
                (colMinContent, colMaxContent) =
                    await MeasureColumnIntrinsics(g, placements, colDefs, colCount, contentWidth, columnGap, colLineNames, FixedAreaHeightOf);

                // A vertical grid with an auto height has no inline space to fill: it is as long as its
                // columns' max-content sizes (css-grid-2 section 11.1 with an indefinite available space).
                if (inlineIsIndefinite)
                    contentWidth = MaxContentInlineSize(colDefs, colMaxContent, collapsed, columnGap);

                stretchColumns = IsStretch(_gridBox.JustifyContent.ToString());
            }

            Track[] SizeColumnsAt(double width, double gap)
            {
                var sized = SizeColumnTracks(colDefs, width, gap, collapsed, colMinContent, colMaxContent, stretchColumns);
                PositionTracks(sized, InlineOrigin, width, gap, LogicalizePhysicalKeyword(_gridBox.JustifyContent.ToString()));
                return sized;
            }

            // A block-level grid whose rows land on pages of different widths sizes each row's columns against the page the row lands on
            // (css-break-3 section 5.1: each fragment uses its own fragmentainer's size). Only for columns that depend on the width and were not
            // adopted or repeated to fit it, and for a grid with no subgrid in it, whose tracks the parent's lines fix.
            var perPage = !_vertical && !columnsAdopted && !rowSubgrid
                && _gridBox.HtmlContainer is { UseVariableInlineMeasure: true }
                && _gridBox.DerivedStyle.ActualDisplay == Keywords.Grid
                && (colTemplate is null || colTemplate.AutoRepeat == GridAutoRepeatKind.None)
                && !placements.Any(p => IsSubgridItem(p.Box));
            List<double>? rowMeasures = null;
            var columnsByMeasure = new Dictionary<double, (Track[] Columns, double Gap)>();
            var firstPassBottom = _gridBox.ActualBottom;

            (Track[] Columns, double Gap) ColumnsOf(Placement placement)
            {
                if (rowMeasures is not { } measures || placement.RowStart >= measures.Count
                    || Math.Abs(measures[placement.RowStart] - contentWidth) <= 0.01)
                    return (columns, columnGap);

                var measure = measures[placement.RowStart];
                if (!columnsByMeasure.TryGetValue(measure, out var cached))
                {
                    var gap = ParseGap(_gridBox.FlexColumnGap, measure);
                    columnsByMeasure[measure] = cached = (SizeColumnsAt(measure, gap), gap);
                }
                return cached;
            }

            double SpanWidthOf(Placement placement)
            {
                var (cols, gap) = ColumnsOf(placement);
                return ColumnSpanWidth(cols, placement.ColStart, placement.ColSpan, gap)
                    - (placement.ColStart == 0 ? _colStartInset : _colGapHalf)
                    - (placement.ColStart + placement.ColSpan >= cols.Length ? _colEndInset : _colGapHalf);
            }

            for (var attempt = 0; ; attempt++)
            {
                columnsByMeasure.Clear();
                columns = columnsAdopted && subgrid is { ColumnSizes: { } adoptedColumnSizes, ColumnOffsets: { } adoptedColumnOffsets }
                    ? BuildAdoptedTracks(adoptedColumnSizes, adoptedColumnOffsets, InlineOrigin - _colStartInset, colCount)
                    : SizeColumnsAt(contentWidth, columnGap);

                // The reflection `direction: rtl` applies is about the content box the tracks end up in: an
                // inline-grid that shrinks to its tracks is narrower than the box laid out so far.
                _mirrorRight = _gridBox.ClientRight;
                if (_rtl && _gridBox.DerivedStyle.ActualDisplay == Keywords.InlineGrid
                    && !CssValueParser.IsValidLength(_gridBox.Width) && columns.Length > 0)
                {
                    _mirrorRight = columns[^1].Position + columns[^1].Size;
                }

                // A vertical grid whose height was auto is exactly as long as its columns.
                if (inlineIsIndefinite)
                {
                    var gridInline = columns.Sum(t => t.Size) + (colCount > 1 ? columnGap * (colCount - 1) : 0);
                    _gridBox.ActualBottom = _gridBox.ClientTop + gridInline
                        + _gridBox.ActualPaddingBottom + _gridBox.ActualBorderBottomWidth;
                }

                if (_vertical) _frame = WritingModeFrame.For(_gridBox);

                // ── Row tracks. A subgridded row axis adopts the parent's spanned row sizes; otherwise size the
                // explicit/implicit rows to their tallest item (measured at the item's column-span width).
                if (rowSubgrid && subgrid is { RowSizes: { } adoptedRowSizes, RowOffsets: { } adoptedRowOffsets })
                {
                    rows = BuildAdoptedTracks(adoptedRowSizes, adoptedRowOffsets, BlockOrigin - _rowStartInset, rowCount);
                }
                else
                {
                    // A percentage row track resolves only against a definite container height; against an
                    // indefinite height it behaves as `auto` (content-sized) per §7.2.1 — so demote percentage
                    // rows to auto here rather than seeding them to 0 and leaving them fixed (which collapsed
                    // them). Definite height keeps percentage rows resolving normally.
                    var effectiveRowDefs = hasDefiniteBlock ? explicitRowDefs : [.. explicitRowDefs.Select(PercentToAuto)];
                    var effectiveAutoRowDefs = hasDefiniteBlock ? autoRowDefs : [.. autoRowDefs.Select(PercentToAuto)];
                    var rowDefs = BuildTrackDefs(effectiveRowDefs, effectiveAutoRowDefs, rowCount);
                    rows = new Track[rowCount];
                    for (var r = 0; r < rowCount; r++)
                        rows[r] = new Track { Def = rowDefs[r], Size = ResolveFixedRow(rowDefs[r], hasDefiniteBlock) };

                    // auto-fit collapses any repeated row that ended up with no items in it (its size and the gap beside it go).
                    if (rowAutoFitRange is var (rowRangeStart, rowRangeLength) && rowRangeLength > 0)
                    {
                        var usedRow = new bool[rowCount];
                        foreach (var p in placements)
                            for (var r = p.RowStart; r < p.RowStart + p.RowSpan && r < rowCount; r++)
                                usedRow[r] = true;
                        for (var r = rowRangeStart; r < rowRangeStart + rowRangeLength && r < rowCount; r++)
                            if (!usedRow[r]) { rows[r].Size = 0; rows[r].Collapsed = true; }
                    }

                    // Subgrid children are measured separately (below) since their per-row content must feed the
                    // parent tracks; skip them in the normal item-height passes.
                    var normalItems = placements.Where(p => !IsSubgridItem(p.Box)).ToList();

                    // Single-row items size their auto row directly. A baseline-aligned item also contributes its
                    // ascent/descent to the row's baseline group extent (CSS Box Alignment 3 §9.3) — grown here,
                    // before PositionTracks fixes every row's final Position below, so AlignRowBaselines' later
                    // within-row shift never needs a second, cascading re-position pass (issue #280).
                    var baselineGroups = new Dictionary<(int Row, bool Last), List<CssBox>>();
                    // With a definite container height the flexible rows are resolved by §12.7 further down, from their base sizes: for a bare
                    // `fr` (minmax(auto, fr)) that is the items' automatic minimum (§6.6), for minmax(<length>, fr) the length. Until then such a row
                    // holds its base, not its content, so the content cannot hold it open past its share. Without a definite height a flexible row
                    // is content-sized as it always was.
                    var expandsFlexRows = !_vertical && hasDefiniteBlock && rows.Any(t => IsFlexTrack(t.Def));
                    if (expandsFlexRows)
                    {
                        foreach (var row in rows.Where(t => IsFlexTrack(t.Def)))
                            row.Size = row.Def.Kind == GridTrackKind.Minmax && IsFixed(row.Def.Min)
                                ? ResolveFixedLength(row.Def.Min, BlockContentSize)
                                : 0;
                    }

                    foreach (var p in normalItems.Where(p => p.RowSpan == 1 && !IsFixed(rows[p.RowStart].Def)))
                    {
                        var natural = await MeasureItemHeight(g, p.Box, SpanWidthOf(p))
                            + (p.RowStart > 0 ? _rowGapHalf : 0) + (p.RowStart + p.RowSpan < rowCount ? _rowGapHalf : 0);
                        natural = ClampToSpecifiedPercentage(p.Box, natural, rows[p.RowStart].Def);
                        var rowBase = expandsFlexRows && IsFlexTrack(rows[p.RowStart].Def)
                            ? FlexRowBaseContribution(rows[p.RowStart].Def, p.Box, natural)
                            : natural;
                        rows[p.RowStart].Size = Math.Max(rows[p.RowStart].Size, rowBase);

                        if (!_vertical && BaselineKind(ResolveSelfAlignment(p.Box.AlignSelf.ToString(), _gridBox.AlignItems.ToString())) is { } groupLast)
                        {
                            if (!baselineGroups.TryGetValue((p.RowStart, groupLast), out var members)) baselineGroups[(p.RowStart, groupLast)] = members = [];
                            members.Add(p.Box);
                        }
                    }
                    foreach (var ((rowIndex, groupLast), members) in baselineGroups)
                        rows[rowIndex].Size = Math.Max(rows[rowIndex].Size, BaselineGroupSize(members, groupLast));

                    // Subgrid children: a col-only subgrid is measured as one item (with adopted columns); a
                    // row-subgrid child reports its own per-subrow heights, which grow the parent's spanned auto rows
                    // so the shared tracks size to fit every subgrid. Those that sit in one row go first, like every single-row item, so the
                    // spanning items below only grow rows by what the others left short.
                    var spanningSubgrid = placements.Where(p => IsSubgridItem(p.Box) && !ChildRowSubgrid(p.Box) && p.RowSpan > 1).ToHashSet();
                    foreach (var p in placements.Where(p => IsSubgridItem(p.Box) && !spanningSubgrid.Contains(p)))
                        await MeasureSubgridItem(g, p, columns, rows, LineColumnGap(), LineRowGap(), colLineNames, rowLineNames);

                    // Row-spanning items grow the last auto row they cover if their content exceeds the spanned rows.
                    var spanningNaturals = new List<(Placement Item, double Natural)>();
                    var ratioSizesFlexRows = !_vertical && !hasDefiniteBlock && !rowSubgrid && rows.Any(t => IsFlexTrack(t.Def));
                    foreach (var p in placements.Where(p => p.RowSpan > 1 && (spanningSubgrid.Contains(p) || !IsSubgridItem(p.Box))))
                    {
                        if (spanningSubgrid.Contains(p))
                        {
                            await MeasureSubgridItem(g, p, columns, rows, LineColumnGap(), LineRowGap(), colLineNames, rowLineNames);
                            continue;
                        }

                        var natural = await MeasureItemHeight(g, p.Box, SpanWidthOf(p));
                        // An item crossing a flexible row does not grow the rows it spans: css-grid-1 section 12.5 leaves it to the flexible
                        // rows' own sizing (section 12.7.1, below), where it sets the flex fraction.
                        if (ratioSizesFlexRows && Enumerable.Range(p.RowStart, Math.Min(p.RowSpan, rows.Length - p.RowStart)).Any(r => IsFlexTrack(rows[r].Def)))
                        {
                            spanningNaturals.Add((p, natural));
                            continue;
                        }

                        GrowSpannedAutoRows(rows, p, natural, rowGap);
                    }

                if (expandsFlexRows)
                    ExpandFlexibleRows(rows, BlockContentSize, rowGap);
                else if (!_vertical && !hasDefiniteBlock && !rowSubgrid && rows.Any(t => IsFlexTrack(t.Def)))
                {
                    // Without a definite height the flexible rows are sized by the ratio their content asks for (css-grid-1 section 12.7.1).
                    ExpandFlexibleRowsIndefinite(rows, spanningNaturals, rowGap);

                    if (CssValueParser.IsValidLength(_gridBox.MinHeight) && !CssValueParser.DependsOnPercentage(_gridBox.MinHeight))
                    {
                        // An auto-height grid is as tall as its rows - unless its `min-height` is taller, in which case that minimum is the space
                        // the flexible rows share (CSS Grid 1 section 12.1: use the minimum as the available space when it would grow the grid).
                        // The rows hold their content size as the base, so a short minimum leaves them alone.
                        var minBlock = CssValueParser.ParseLength(_gridBox.MinHeight, 0, _gridBox) + _gridBox.ActualBoxSizeIncludedHeight
                            - _gridBox.ActualPaddingTop - _gridBox.ActualPaddingBottom
                            - _gridBox.ActualBorderTopWidth - _gridBox.ActualBorderBottomWidth;
                        ExpandFlexibleRows(rows, minBlock, rowGap);
                    }
                }

                    if (!_vertical && rowGapIsPercentage && !hasDefiniteHeight)
                        rowGap = ParseGap(_gridBox.FlexRowGap, rows.Sum(t => t.Size) + (rowCount > 1 ? sizingRowGap * (rowCount - 1) : 0));

                    var rowContainerSize = hasDefiniteBlock ? BlockContentSize
                        : rows.Sum(t => t.Size) + (rowCount > 1 ? sizingRowGap * (rowCount - 1) : 0);

                    // An auto-height grid whose min-height is taller than its rows shares that minimum among its auto rows (css-grid-1 12.1, 12.8).
                    if (!_vertical && !hasDefiniteHeight && !rowSubgrid && CssValueParser.IsValidLength(_gridBox.MinHeight)
                        && !CssValueParser.DependsOnPercentage(_gridBox.MinHeight) && IsStretch(_gridBox.AlignContent.ToString()))
                    {
                        var minContent = CssValueParser.ParseLength(_gridBox.MinHeight, 0, _gridBox) + _gridBox.ActualBoxSizeIncludedHeight
                            - _gridBox.ActualPaddingTop - _gridBox.ActualPaddingBottom - _gridBox.ActualBorderTopWidth - _gridBox.ActualBorderBottomWidth;
                        if (minContent > rowContainerSize + 0.01)
                        {
                            StretchAutoRows(rows, minContent, rowGap);
                            rowContainerSize = Math.Max(rowContainerSize, rows.Sum(t => t.Size) + (rowCount > 1 ? sizingRowGap * (rowCount - 1) : 0));
                        }
                    }

                    if (hasDefiniteBlock && !rowSubgrid && IsStretch(_gridBox.AlignContent.ToString()))
                        StretchAutoRows(rows, rowContainerSize, rowGap);
                    PositionTracks(rows, BlockOrigin, rowContainerSize, rowGap, _gridBox.AlignContent.ToString());

                    // Report mode: this grid is itself a row-subgrid being measured by its parent — hand back the
                    // per-subrow sizes it just computed (one per adopted row) so the parent can grow its tracks.
                    if (rowSubgrid && subgrid is not null)
                        {
                            var reportedRows = rows.Take(subgrid.RowCount).Select(t => t.Size).ToArray();

                            // The rows the parent adopts must leave room for the padding and border at the subgrid's ends (§9.2 treats them as extra margin on the
                            // items there, which grows an intrinsic track), or the items in the first and last row would be squeezed by it.
                            if (reportedRows.Length > 0)
                            {
                                reportedRows[0] += _rowStartInset;
                                reportedRows[^1] += _rowEndInset;
                            }

                            subgrid.ReportedRowSizes = reportedRows;
                        }
                }

                if (!colSubgrid && !rowSubgrid)
                    StateAbsolutelyPositionedAreas(columns, rows, explicitColDefs.Count, explicitRowDefs.Count, colLineNames, rowLineNames);

                // ── Place each item into its (possibly spanned) cell, aligned per justify-self/align-self
                // (defaulting to justify-items/align-items, then to stretch). A subgrid child is given the adopted
                // track geometry for its subgridded axes so its own items snap to the parent lines.
                var inlineBaselineItems = new List<(Placement Placement, bool Last)>();
                foreach (var p in placements)
                {
                    var cellX = ColumnsOf(p).Columns[p.ColStart].Position + (p.ColStart == 0 ? _colStartInset : _colGapHalf);
                    var cellWidth = SpanWidthOf(p);
                    var cellY = rows[p.RowStart].Position + (p.RowStart == 0 ? _rowStartInset : _rowGapHalf);
                    var cellHeight = RowSpanHeight(rows, p.RowStart, p.RowSpan, rowGap)
                        - (p.RowStart == 0 ? _rowStartInset : _rowGapHalf) - (p.RowStart + p.RowSpan >= rows.Length ? _rowEndInset : _rowGapHalf);
                    var justify = LogicalizePhysicalKeyword(
                        ResolveSelfAlignment(p.Box.JustifySelf.ToString(), _gridBox.JustifyItems.ToString()));
                    var align = ResolveSelfAlignment(p.Box.AlignSelf.ToString(), _gridBox.AlignItems.ToString());

                    // The fallback alignment of a last baseline is the end edge (css-align-3 section 9.3); AlignRowBaselines then lines the group up.
                    if (!_vertical && p.RowSpan == 1 && BaselineKind(align) is true) align = Keywords.End;

                    // Inline-axis baseline (css-align-3 §9.3): in a horizontal writing mode an item's baseline is
                    // synthesized from its border box, so a first baseline is the start edge and a last baseline the
                    // end edge. The item is placed at that edge here; AlignColumnBaselines then lines up the group
                    // sharing its column.
                    if (!_vertical && p.ColSpan == 1 && IsBaselineAlign(justify))
                    {
                        var last = justify.IndexOf("last", StringComparison.OrdinalIgnoreCase) >= 0;
                        inlineBaselineItems.Add((p, last));
                        justify = ColumnBaselineFallback(p.Box, last);
                    }

                    var context = BuildChildSubgridContext(p, columns, rows, adoptRows: true, colLineNames, rowLineNames, LineColumnGap(), LineRowGap());
                    p.Box.SubgridContext = context;
                    try
                    {
                        await PlaceItemInCell(g, p.Box, cellX, cellY, cellWidth, cellHeight, justify, align);
                    }
                    finally
                    {
                        p.Box.SubgridContext = null;
                    }
                }

                // ── Baseline row alignment (CSS Box Alignment §9.3): items in the same row whose used
                // block-axis alignment is `baseline` were placed start-aligned above; shift each down so all
                // baseline items in the row share a common first baseline.
                if (!_vertical)
                {
                    AlignRowBaselines(placements);
                    AlignColumnBaselines(inlineBaselineItems);
                }

                // ── Container size when auto.
                var gridHeight = rows.Sum(t => t.Size) + (rowCount > 1 ? sizingRowGap * (rowCount - 1) : 0);
                if (_vertical)
                {
                    // The rows are stacked along the width: an auto width shrinks to them from the block-end
                    // edge, keeping the block-start one where the rows were laid against it.
                    if (!hasDefiniteBlock) CssLayoutEngine.ShrinkAutoWidthTo(_gridBox, _frame, gridHeight);
                }
                else if (!hasDefiniteHeight)
                {
                    _gridBox.ActualBottom = _gridBox.ClientTop + gridHeight
                        + _gridBox.ActualPaddingBottom + _gridBox.ActualBorderBottomWidth;
                }

                // ── The break points between rows are real ones now that the items sit where they will
                // finally sit - see RelocateRowsAcrossFragmentainers. Run *after* the container has been
                // sized from its tracks, because that sizing reads the track sizes rather than the boxes and
                // so would overwrite the displacement this adds.
                //
                // A vertical grid is not fragmented along its rows (they run across the page, not down it) and
                // is kept whole instead - see MonolithicContent.IsUnresumableVerticalGrid.
                if (!_vertical) RelocateRowsAcrossFragmentainers(placements);

                if (!perPage || attempt >= MaxPerPageAttempts) break;

                rowMeasures = await LandingMeasures(g, placements, rowCount, rowMeasures, contentWidth);
                if (rowMeasures is null) break;

                _gridBox.ActualBottom = firstPassBottom;
            }

            // ── Item content commit pass: once every item sits at its truly final position (after
            // relocation, not merely after cell placement), lay each row's items' content out for real,
            // attached to a live fragmentainer, so it can genuinely continue into a later page/column
            // instead of being lost or duplicated at a straddling boundary - see CommitItemContent's own
            // remarks. Grid rows are already in block-axis order (RowStart ascending), so - unlike
            // flex's line ordering - no wrap-reverse-style reordering is needed here.
            var rowGroups = BuildRowGroups(placements);
            var subgridContexts = BuildSubgridContextMap(placements, columns, rows, colLineNames, rowLineNames, LineColumnGap(), LineRowGap());
            if (!_vertical)
            await CommitItemContent(g, rowGroups, startRowIndex: 0, seedUnfinished: null, seedFinished: null,
                subgridContexts, placementOrigin: _gridBox.Location);

            // Inline-grid shrinks to the content extent in the inline axis (like inline-block).
            if (!_vertical && _gridBox.DerivedStyle.ActualDisplay == Keywords.InlineGrid && !CssValueParser.IsValidLength(_gridBox.Width) && columns.Length > 0)
            {
                var contentRight = columns[^1].Position + columns[^1].Size;
                _gridBox.ActualRight = contentRight + _gridBox.ActualPaddingRight + _gridBox.ActualBorderRightWidth;
            }
        }

        private const int MaxPerPageAttempts = 3;

        /// <summary>Half of how much more (or less) gap this subgrid asks for than its parent has on that axis: the margin each item beside a line inside the
        /// subgrid takes on its side of it. A gap of <c>normal</c> is the parent's (css-grid-2 9.4).</summary>
        private double SubgridGapHalf(CssProperty<CssKeywordOrValue<NormalKeyword, LengthOrCalc>> own, double parentGap, double basis) =>
            own.Value is { IsValue: true } ? (ParseGap(own, basis) - parentGap) / 2 : 0;

        /// <summary>The extra margin the items of a subgridded column / row axis take beside the lines inside it; see <see cref="SubgridGapHalf"/>.</summary>
        private double _colGapHalf, _rowGapHalf;

        /// <summary>
        /// The measure - the content width a container starting at <paramref name="top"/> would have - of the fragmentainer that top falls in.
        /// </summary>
        private ValueTask<double> MeasureAt(Canvas g, double top) =>
            CssLayoutEngine.GetBoxWidth(g, _gridBox, top + HtmlContainerInt.PageBoundaryEpsilon);

        /// <summary>
        /// The measure of the page each row actually landed on, or null when every row already has the measure it was sized against.
        /// </summary>
        private async ValueTask<List<double>?> LandingMeasures(
            Canvas g, List<Placement> placements, int rowCount, List<double>? used, double startMeasure)
        {
            var container = _gridBox.HtmlContainer!;
            var landing = new List<double>(rowCount);
            var settled = true;

            for (var row = 0; row < rowCount; row++)
            {
                var inRow = placements.Where(p => p.RowStart == row).ToList();
                var measure = startMeasure;
                if (inRow.Count > 0)
                {
                    var top = inRow.Min(p => p.Box.Location.Y);
                    measure = await MeasureAt(g, container.PageTopOf(container.SlotStartingAt(top)));
                }

                landing.Add(measure);
                var sizedAgainst = used is not null && row < used.Count ? used[row] : startMeasure;
                if (Math.Abs(measure - sizedAgainst) > 0.01) settled = false;
            }

            return settled ? null : landing;
        }

        /// <summary>
        /// States the container's own border box for each fragmentainer it spans beyond the first, when that fragmentainer's measure differs
        /// (css-break-3 section 5.1). The container has one <see cref="CssBox.ActualRight"/>, so a later fragment's frame is a per-slot delta from it
        /// (<see cref="HtmlContainerInt.RecordInlineFrame"/>), looked up when the fragment is materialized.
        /// </summary>
        private async ValueTask StateSpannedFrames(Canvas g)
        {
            if (_gridBox.HtmlContainer is not { UseVariableInlineMeasure: true } container) return;
            if (_gridBox.DerivedStyle.ActualDisplay != Keywords.Grid || _vertical) return;

            var startSlot = container.SlotStartingAt(_gridBox.Location.Y);
            var endSlot = container.SlotEndingAt(_gridBox.ActualBottom);
            if (endSlot <= startSlot) return;

            var startWidth = await CssLayoutEngine.GetBoxWidth(g, _gridBox);
            for (var slot = startSlot + 1; slot <= endSlot; slot++)
            {
                var top = container.PageTopOf(slot) + HtmlContainerInt.PageBoundaryEpsilon;
                var delta = await CssLayoutEngine.GetBoxWidth(g, _gridBox, top) - startWidth;

                if (Math.Abs(delta) > 0.01)
                    container.RecordInlineFrame(_gridBox, slot, _gridBox.Bounds.X, _gridBox.Bounds.Width + delta);
            }
        }

        /// <summary>
        /// A fresh pass decides every fragmentainer's frame again, so what an earlier layout stated for this container is dropped; a resumed one
        /// states the frame of the fragmentainer it resumes into against the frame the container was laid out with.
        /// </summary>
        private async ValueTask StateContainerFrame(Canvas g, bool resumed)
        {
            if (_gridBox.HtmlContainer is not { UseVariableInlineMeasure: true } container) return;
            if (_gridBox.DerivedStyle.ActualDisplay != Keywords.Grid) return;

            if (!resumed)
            {
                container.ClearInlineFramesUnder(_gridBox);
                return;
            }

            if (container.CurrentFragmentainer is not { } filling) return;

            var top = filling.ResumeContentTop;
            var slot = container.SlotStartingAt(top);
            container.ClearInlineFrame(_gridBox, slot);

            var slotFrameWidth = await CssLayoutEngine.GetBoxWidth(g, _gridBox, top) + _gridBox.ActualBoxSizeIncludedWidth;
            if (Math.Abs(slotFrameWidth - _gridBox.Bounds.Width) > 0.01)
                container.RecordInlineFrame(_gridBox, slot, _gridBox.Bounds.X, slotFrameWidth);
        }

        // ─── Placement ──────────────────────────────────────────────────────────────

        /// <summary>A resolved grid item placement in 0-based track coordinates (end exclusive via span).</summary>
        /// <summary>
        /// Moves a grid row onto the next fragmentainer where it would otherwise be cut by the boundary,
        /// and honours the break values declared on its items.
        /// </summary>
        /// <remarks>
        /// The grid twin of <c>CssLayoutEngineFlex.RelocateLinesAcrossFragmentainers</c>, and for the
        /// same reasons — see its remarks for why this pass has to run here rather than during placement,
        /// why a whole <b>row</b> moves rather than the item that asked, and why the row is translated
        /// rather than laid out again. An item spanning several rows travels with the first of them, so
        /// the rows it spans are not pulled apart.
        /// </remarks>
        private void RelocateRowsAcrossFragmentainers(List<Placement> placements)
        {
            var container = _gridBox.HtmlContainer;

            if (container is null || !container.HasRealPageGrid || placements.Count == 0
                || !container.IsFragmenting
                || _gridBox.DerivedStyle.ActualDisplay == Keywords.InlineGrid)
            {
                return;
            }

            var rows = placements
                .GroupBy(p => p.RowStart)
                .OrderBy(group => group.Key)
                .ToList();

            var endingAt = BoxesByEndRow(placements);
            var endRows = endingAt.Keys.Order().ToList();

            var groups = new List<LineGroup>(rows.Count);

            // How many entries of endRows lie above the row being placed. Both lists ascend, so this only
            // moves forward — the "nearest end row above" question costs one step per row rather than a
            // scan of every placement.
            var above = 0;

            foreach (var row in rows)
            {
                while (above < endRows.Count && endRows[above] < row.Key) above++;

                // Grid rows are stacked in the block axis in row order, so flow order and block-axis
                // order are the same list - the later-in-flow side of the break point above a row is
                // always the row itself.
                var boxes = row.Select(p => p.Box).ToList();

                groups.Add(new LineGroup(boxes, above > 0 ? endingAt[endRows[above - 1]] : null, boxes));
            }

            var shift = LineRelocation.Relocate(container, groups);

            if (shift > 0)
            {
                _gridBox.ActualBottom += shift;
            }
        }

        // ─── Item content commit pass ──────────────────────────────────────────────

        /// <summary>The grid's rows, in block-axis order, as the item-box lists a commit pass walks.</summary>
        /// <remarks>
        /// Unlike flex lines under <c>wrap-reverse</c>, grid rows need no reordering trick: <c>RowStart</c>
        /// ascending <b>is</b> block-axis order regardless of <c>grid-auto-flow</c> — even under
        /// <c>grid-auto-flow: column</c> the rows are still the block-axis unit (the same fact
        /// <see cref="RelocateRowsAcrossFragmentainers"/> already relies on). A row-spanning item is
        /// grouped at the row it <i>starts</i>, matching that method's own "an item spanning several rows
        /// travels with the first of them" choice, so the two mechanisms agree on which row an item
        /// belongs to.
        /// </remarks>
        private static IReadOnlyList<IReadOnlyList<CssBox>> BuildRowGroups(List<Placement> placements) =>
            [.. placements
                .GroupBy(p => p.RowStart)
                .OrderBy(group => group.Key)
                .Select(group => (IReadOnlyList<CssBox>)[.. group.Select(p => p.Box)])];

        /// <summary>
        /// Captures each subgrid item's <see cref="GridSubgridContext"/> once, up front, while the live
        /// <paramref name="columns"/>/<paramref name="rows"/> track geometry this pass just built is still
        /// available. A resumed pass has no <c>placements</c>/track arrays to recompute this from (the
        /// short-circuit at the top of <see cref="Layout"/> returns before track sizing runs again), so
        /// the map travels on the <see cref="GridBreakToken"/> instead — the same reason that token also
        /// carries the row grouping rather than letting a resumed pass regroup it.
        /// </summary>
        private static IReadOnlyDictionary<CssBox, GridSubgridContext> BuildSubgridContextMap(
            List<Placement> placements, Track[] columns, Track[] rows,
            Dictionary<string, List<int>> colLineNames, Dictionary<string, List<int>> rowLineNames, double columnGap = 0, double rowGap = 0)
            {
            var map = new Dictionary<CssBox, GridSubgridContext>();
            foreach (var p in placements)
            {
                if (BuildChildSubgridContext(p, columns, rows, adoptRows: true, colLineNames, rowLineNames, columnGap, rowGap) is { } context)
                    map[p.Box] = context;
            }
            return map;
        }

        /// <summary>
        /// Lays each row's items' content out for real, at the position it now finally holds, with
        /// breaking genuinely live — rather than translating an already-measured subtree the way every
        /// earlier phase does. Walks <paramref name="rowGroups"/> forward from <paramref name="startRowIndex"/>,
        /// committing as many whole rows as fit the current fragmentainer before publishing this
        /// container's own <see cref="GridBreakToken"/> naming the row (and that row's items) which
        /// stopped it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Why one pass can commit several rows.</b> A pass fills as much of the current fragmentainer
        /// as fits, not just one row — a row that fully finishes falls through to the next iteration of
        /// this same loop, exactly like <c>TableRowCursor</c>'s per-row loop and unlike
        /// <c>CssLayoutEngineFlex.CommitItemContent</c>'s flat single-line body (flex never has more than
        /// one line to commit in the first place, so it never needed this loop shape).
        /// </para>
        /// <para>
        /// <b>Why every item of a row commits regardless of an earlier item's own outcome.</b> A row's
        /// items sit side by side (different columns) sharing one block-axis range — the same
        /// <see href="https://www.w3.org/TR/css-break-3/#parallel-flows">§2.1 parallel flows</see> shape
        /// a flex row's items are — so each commits independently; one item stopping does not stop its
        /// row-mates from continuing (or finishing) on their own.
        /// </para>
        /// </remarks>
        private async ValueTask CommitItemContent(
            Canvas g,
            IReadOnlyList<IReadOnlyList<CssBox>> rowGroups,
            int startRowIndex,
            IReadOnlyList<UnfinishedGridItem>? seedUnfinished,
            IReadOnlyList<CssBox>? seedFinished,
            IReadOnlyDictionary<CssBox, GridSubgridContext> subgridContexts,
            PaintPoint placementOrigin,
            Action<IReadOnlyList<IReadOnlyList<CssBox>>, int>? settle = null)
        {
            var container = _gridBox.HtmlContainer;

            // The same liveness gate RelocateRowsAcrossFragmentainers uses, for the same reason: outside
            // it this container's own coordinates are provisional, belonging to whatever is measuring it.
            if (container is null || !container.HasRealPageGrid || !container.IsFragmenting
                || _gridBox.DerivedStyle.ActualDisplay == Keywords.InlineGrid)
            {
                return;
            }

            for (var rowIndex = startRowIndex; rowIndex < rowGroups.Count; rowIndex++)
            {
                var isResumedRow = rowIndex == startRowIndex && seedUnfinished is not null;

                var pending = isResumedRow
                    ? seedUnfinished!.Select(u => (Box: u.Item, Resume: (BreakToken?)u.Token)).ToList()
                    : [.. rowGroups[rowIndex].Select(box => (Box: box, Resume: (BreakToken?)null))];

                var finished = isResumedRow && seedFinished is not null
                    ? new List<CssBox>(seedFinished)
                    : [];
                var unfinished = new List<UnfinishedGridItem>();

                foreach (var (box, itemResume) in pending)
                {
                    var hasContext = subgridContexts.TryGetValue(box, out var context);
                    if (hasContext) box.SubgridContext = context;
                    try
                    {
                        await ItemContentCommit.CommitLayout(g, box, itemResume);
                    }
                    finally
                    {
                        if (hasContext) box.SubgridContext = null;
                    }

                    if (box.PendingBreakToken is { } token)
                        unfinished.Add(new UnfinishedGridItem(box, token));
                    else
                        finished.Add(box);
                }

                if (unfinished.Count > 0)
                {
                    var resumeSlot = unfinished.Max(u => u.Token.ResumeSlotIndex);
                    _gridBox.SetPendingBreakToken(new GridBreakToken(
                        _gridBox, resumeSlot, rowIndex, rowGroups, unfinished, finished, subgridContexts,
                        placementOrigin));
                    return;
                }

                // Every item of this row has its true extent now; what was placed below a cut one on an estimate is settled against it.
                settle?.Invoke(rowGroups, rowIndex);
            }
        }

        /// <summary>
        /// Re-enters exactly the row an earlier pass's <see cref="GridBreakToken"/> named as unfinished,
        /// at the position it already holds, and continues from where its items stopped — then, if that
        /// row now finishes on this pass, keeps walking forward through however many further rows fit the
        /// same fragmentainer, exactly like a fresh pass's own loop.
        /// </summary>
        /// <remarks>
        /// <see cref="CssBox.ResumeInTheNextFragmentainer"/> moves the grid container itself when a
        /// resumed pass lands in a new fragmentainer (a multicolumn column boundary, most concretely),
        /// but — by its own doc comment — moves <i>only</i> that box, not its subtree: correct for
        /// already-placed descendants, which belong to the fragmentainer being left, but every
        /// not-yet-committed item here is not one of those. Nothing else re-derives their position the
        /// way an ordinary block child's <c>PlaceBlockChild</c> would, so this reads how far the
        /// container itself moved since <see cref="GridBreakToken.PlacementOrigin"/> was recorded and
        /// applies that same correction — the same reasoning <c>ResumeInTheNextFragmentainer</c> gives
        /// for translating rather than re-measuring a column: every fragmentainer here is the same
        /// width, so the delta that repositions the container also repositions its items correctly.
        /// <see cref="ItemContentCommit.RepositionForResume"/> is used rather than
        /// <see cref="CssBox.OffsetLeft(double)"/>/<see cref="CssBox.OffsetTop(double)"/> deliberately: those translate a
        /// box's already-placed content along with it, which is right for a subtree that has not been
        /// frozen anywhere yet (the earlier placement/relocation phases) but wrong here, where an item
        /// resuming mid-content may already have fragments frozen in the fragmentainer being left —
        /// those must stay exactly where they are, and only the origin new content flows from should move
        /// (mirroring <c>ResumeInTheNextFragmentainer</c>'s own choice for the same reason).
        /// </remarks>
        private async ValueTask ResumeCommitPass(Canvas g, GridBreakToken resume)
        {
            var delta = ItemContentCommit.ResumeDelta(resume, resume.PlacementOrigin, _gridBox.Location);

            ItemContentCommit.RepositionForResume(resume.UnfinishedItems.Select(u => u.Item), delta);
            for (var rowIndex = resume.ResumeRowIndex + 1; rowIndex < resume.Rows.Count; rowIndex++)
                ItemContentCommit.RepositionForResume(resume.Rows[rowIndex], delta);

            await CommitItemContent(
                g, resume.Rows, resume.ResumeRowIndex, resume.UnfinishedItems, resume.FinishedItems,
                resume.SubgridContexts, _gridBox.Location, IsLanes ? SettleLanes : null);
        }

        /// <summary>
        /// The items of the grid, grouped by the <i>last</i> row each of them covers.
        /// </summary>
        /// <remarks>
        /// Which items are above a break point is a question about where they <b>end</b>, not where they
        /// start, because that is what makes one the earlier sibling there. An item spanning rows 1–2 is
        /// not above the break point before row 2 at all — that boundary runs through the middle of it —
        /// so its <c>break-after</c> belongs to the break point after row 2. A row every item above it
        /// merely spans through therefore has nothing ending above it in this map, and the nearest row
        /// that does is the one the caller wants.
        /// </remarks>
        private static Dictionary<int, List<CssBox>> BoxesByEndRow(List<Placement> placements)
        {
            var byEndRow = new Dictionary<int, List<CssBox>>();

            foreach (var placement in placements)
            {
                var end = placement.RowStart + placement.RowSpan - 1;

                if (!byEndRow.TryGetValue(end, out var boxes))
                {
                    byEndRow[end] = boxes = [];
                }

                boxes.Add(placement.Box);
            }

            return byEndRow;
        }

        private sealed class Placement
        {
            public required CssBox Box { get; init; }
            public int ColStart { get; set; }
            public int ColSpan { get; set; } = 1;
            public int RowStart { get; set; }
            public int RowSpan { get; set; } = 1;
        }

        /// <summary>
        /// Resolves every item's grid position (CSS Grid §8): explicit line-based placement and spans first,
        /// then auto-placement of the remaining items into the first free cell. The <b>minor</b> axis is
        /// columns for row flow and rows for column flow; the <b>major</b> axis grows implicitly. The minor
        /// axis starts at the explicit track count (<paramref name="fixedCount"/>) but grows implicit tracks
        /// to fit an item explicitly placed past it or whose span exceeds it (§8.3/§8.5); auto-placement then
        /// flows within that grid. <c>dense</c> restarts the search from the origin for each auto item;
        /// sparse advances a forward cursor.
        /// </summary>
        private List<Placement> PlaceItems(List<CssBox> items, bool isColumnFlow, bool dense, int fixedCount,
            IReadOnlyDictionary<string, List<int>> colLineNames, IReadOnlyDictionary<string, List<int>> rowLineNames, int majorExplicitCount = -1)
        {
            var placements = new List<Placement>(items.Count);

            // Map each item to (minorStart, minorSpan, majorStart, majorSpan). Line numbers (incl. negatives)
            // resolve against the explicit track count (fixedCount); spans are kept unclamped so the implicit
            // grid can grow to hold them.
            // Items are placed in order-modified document order (CSS Grid 1 section 8, CSS Display 3 section 3.2): stably sorted by `order`, so a sidebar written first
            // in the source but given `order: 2` is placed after the content that has `order: 1`. The result is put back in source order at the end.
            var resolved = items.OrderBy(box => int.TryParse(box.Order, out var order) ? order : 0).Select(box =>
            {
                // Negative lines count from the end of that axis's own explicit grid.
                var (colStart, colSpan) = ResolveAxis(box.GridColumnStart, box.GridColumnEnd, isColumnFlow && majorExplicitCount >= 0 ? majorExplicitCount : fixedCount, colLineNames);
                var (rowStart, rowSpan) = ResolveAxis(box.GridRowStart, box.GridRowEnd, !isColumnFlow && majorExplicitCount >= 0 ? majorExplicitCount : fixedCount, rowLineNames);
                return isColumnFlow
                    ? new { box, MinorStart = rowStart, MinorSpan = Math.Max(1, rowSpan), MajorStart = colStart, MajorSpan = colSpan }
                    : new { box, MinorStart = colStart, MinorSpan = Math.Max(1, colSpan), MajorStart = rowStart, MajorSpan = rowSpan };
            }).ToList();

            // The minor track count grows beyond the explicit count for an item explicitly placed past the
            // grid (e.g. grid-column: 5 in a 3-column grid) or whose span alone is wider than the grid — both
            // generate implicit minor tracks rather than being clamped into range (which would overlap
            // another item). colCount/rowCount in Layout already grow from the placement extent to match.
            var minorCount = fixedCount;
            foreach (var r in resolved)
            {
                minorCount = Math.Max(minorCount, r.MinorSpan);
                if (r.MinorStart >= 0) minorCount = Math.Max(minorCount, r.MinorStart + r.MinorSpan);
            }

            var occupancy = new List<bool[]>(); // [major][minor]

            bool Occupied(int major, int minor)
            {
                if (minor < 0 || minor >= minorCount) return true;
                return major < occupancy.Count && occupancy[major][minor];
            }

            bool Fits(int major, int minor, int majorSpan, int minorSpan)
            {
                if (minor < 0 || minor + minorSpan > minorCount) return false;
                for (var m = major; m < major + majorSpan; m++)
                    for (var n = minor; n < minor + minorSpan; n++)
                        if (Occupied(m, n)) return false;
                return true;
            }

            void Mark(int major, int minor, int majorSpan, int minorSpan)
            {
                for (var m = major; m < major + majorSpan; m++)
                {
                    while (occupancy.Count <= m) occupancy.Add(new bool[minorCount]);
                    for (var n = minor; n < minor + minorSpan && n < minorCount; n++)
                        occupancy[m][n] = true;
                }
            }

            void GrowMinor(int count)
            {
                minorCount = count;
                for (var i = 0; i < occupancy.Count; i++)
                {
                    var row = occupancy[i];
                    if (row.Length < count)
                    {
                        Array.Resize(ref row, count);
                        occupancy[i] = row;
                    }
                }
            }

            void Commit(CssBox box, int major, int minor, int majorSpan, int minorSpan)
            {
                Mark(major, minor, majorSpan, minorSpan);
                var p = isColumnFlow
                    ? new Placement { Box = box, ColStart = major, ColSpan = majorSpan, RowStart = minor, RowSpan = minorSpan }
                    : new Placement { Box = box, ColStart = minor, ColSpan = minorSpan, RowStart = major, RowSpan = majorSpan };
                placements.Add(p);
            }

            // Pass 1: items definite on both axes.
            foreach (var r in resolved.Where(x => x.MinorStart >= 0 && x.MajorStart >= 0))
                Commit(r.box, r.MajorStart, ClampMinor(r.MinorStart, r.MinorSpan, minorCount), r.MajorSpan, r.MinorSpan);

            // Pass 2: the rest, in DOM order.
            var lockedEnd = new Dictionary<int, int>();
            var cursorMajor = 0;
            var cursorMinor = 0;
            foreach (var r in resolved.Where(x => x.MinorStart < 0 || x.MajorStart < 0))
            {
                if (r.MinorStart >= 0)
                {
                    // Definite minor, auto major: first major line (from the top) where it fits.
                    var minor = ClampMinor(r.MinorStart, r.MinorSpan, minorCount);
                    var major = 0;
                    while (!Fits(major, minor, r.MajorSpan, r.MinorSpan)) major++;
                    Commit(r.box, major, minor, r.MajorSpan, r.MinorSpan);
                }
                else if (r.MajorStart >= 0)
                {
                    // Definite major, auto minor: first free minor position on that major line. If the line
                    // is already full (no in-range position fits), place at the start (overflow) rather than
                    // looping forever — the minor axis cannot grow to hold an auto-placed item here.
                    // An item locked to a line takes the first position past the items already placed on that line by this step that does not overlap
                    // (css-grid-1 8.5), growing the implicit grid when the explicit one has no room left.
                    var minor = lockedEnd.GetValueOrDefault(r.MajorStart);
                    while (true)
                    {
                        if (minor + r.MinorSpan > minorCount) { GrowMinor(minor + r.MinorSpan); continue; }
                        if (Fits(r.MajorStart, minor, r.MajorSpan, r.MinorSpan)) break;
                        minor++;
                    }
                    lockedEnd[r.MajorStart] = minor + r.MinorSpan;
                    Commit(r.box, r.MajorStart, minor, r.MajorSpan, r.MinorSpan);
                }
                else
                {
                    // Fully auto. dense restarts from origin each time; sparse keeps a forward cursor.
                    var startMajor = dense ? 0 : cursorMajor;
                    var startMinor = dense ? 0 : cursorMinor;
                    var (major, minor) = FindFreeCell(Fits, startMajor, startMinor, r.MajorSpan, r.MinorSpan, minorCount);
                    Commit(r.box, major, minor, r.MajorSpan, r.MinorSpan);
                    if (!dense) { cursorMajor = major; cursorMinor = minor + r.MinorSpan; }
                }
            }

            // Restore DOM order so callers/tests see items in source order.
            return [.. placements.OrderBy(p => items.IndexOf(p.Box))];
        }

        private static (int Major, int Minor) FindFreeCell(
            Func<int, int, int, int, bool> fits, int startMajor, int startMinor, int majorSpan, int minorSpan, int minorCount)
        {
            var major = startMajor;
            var minor = startMinor;
            while (true)
            {
                if (minor + minorSpan > minorCount) { minor = 0; major++; continue; }
                if (fits(major, minor, majorSpan, minorSpan)) return (major, minor);
                minor++;
            }
        }

        private static int ClampMinor(int minorStart, int minorSpan, int fixedCount) =>
            Math.Max(0, Math.Min(minorStart, Math.Max(0, fixedCount - minorSpan)));

        /// <summary>
        /// Resolves one axis (<c>grid-column</c> or <c>grid-row</c>) into a 0-based start line and span.
        /// A start of -1 means "auto — assign during placement". Line numbers are 1-based in CSS; negative
        /// numbers count from the explicit end edge.
        /// </summary>
        private static (int Start, int Span) ResolveAxis(string startValue, string endValue, int explicitCount,
            IReadOnlyDictionary<string, List<int>> lineNames)
        {
            GridLine start;
            using (var pooledTokens = CssValueParser.GetCssTokensPooled(startValue))
            {
                List<Token> tokens = pooledTokens;
                start = GridLineGrammar.TryParse(tokens) ?? GridLine.Auto;
            }

            GridLine end;
            using (var pooledTokens = CssValueParser.GetCssTokensPooled(endValue))
            {
                List<Token> tokens = pooledTokens;
                end = GridLineGrammar.TryParse(tokens) ?? GridLine.Auto;
            }

            // A named-line reference resolves to a concrete line number against this axis's name table
            // (honoring the §8.3.1 -start/-end suffix rule for area names) before numeric handling.
            int? startLine = start.IsSpan ? null : ResolveNamedEdge(start, lineNames, isStart: true, explicitCount) ?? LineNumber(start, explicitCount);
            int? endLine = end.IsSpan ? null : ResolveNamedEdge(end, lineNames, isStart: false, explicitCount) ?? LineNumber(end, explicitCount);

            var span = 1;
            if (start.IsSpan) span = Math.Max(1, start.Value);
            else if (end.IsSpan) span = Math.Max(1, end.Value);

            // `span <name>` runs to the Nth line with that name, counted from the definite edge on the other side (css-grid-2 8.3.1); implicit lines
            // beyond the explicit grid all count as having the name.
            if (start.IsSpan && start.Name is not null && endLine is { } fixedEnd && !end.IsSpan)
            {
                var from = NamedLineFrom(lineNames, start.Name, fixedEnd, start.Value, forward: false, explicitCount);
                return (Math.Max(0, from - 1), Math.Max(1, fixedEnd - from));
            }

            if (end.IsSpan && end.Name is not null && startLine is { } fixedStart && !start.IsSpan)
            {
                var to = NamedLineFrom(lineNames, end.Name, fixedStart, end.Value, forward: true, explicitCount);
                return (fixedStart - 1, Math.Max(1, to - fixedStart));
            }

            if (startLine.HasValue && endLine.HasValue)
            {
                var a = Math.Min(startLine.Value, endLine.Value);
                var b = Math.Max(startLine.Value, endLine.Value);
                if (b == a) b = a + 1;
                return (a - 1, b - a);
            }

            if (startLine.HasValue)
                return (startLine.Value - 1, span);

            if (endLine.HasValue)
            {
                var s = endLine.Value - 1 - span;
                return s < 0 ? (-1, span) : (s, span);
            }

            return (-1, span); // auto position
        }

        /// <summary>The 1-based line number for a non-span, non-auto grid-line, resolving negatives from the
        /// explicit end edge; null for <c>auto</c> or a <c>span</c>.</summary>
        private static int? LineNumber(GridLine line, int explicitCount)
        {
            if (line.IsAuto || line.IsSpan || line.Name != null) return null;
            if (line.Value < 0) return explicitCount + 1 + line.Value + 1; // -1 == last edge
            return line.Value;
        }

        /// <summary>
        /// Resolves a named-line reference (CSS Grid §8.3): the Nth (1-based, clamped) line labeled
        /// <see cref="GridLine.Name"/>, or — when no such explicit line exists — the implicit
        /// <c>name-start</c>/<c>name-end</c> line an <c>grid-template-areas</c> area produced, chosen by the
        /// edge side (<paramref name="isStart"/>). Returns null when the line isn't named or the name is
        /// unknown (falls through to auto).
        /// </summary>
        private static int? ResolveNamedEdge(GridLine line, IReadOnlyDictionary<string, List<int>> lineNames, bool isStart, int explicitCount = int.MaxValue)
        {
            if (line.Name is null) return null;

            if (lineNames.TryGetValue(line.Name, out var direct) && direct.Count > 0)
            {
                // A positive index past the last line with the name lands on an implicit line, which all count as having it.
                if (line.Value > direct.Count && explicitCount != int.MaxValue)
                    return Math.Max(direct[^1], explicitCount + 1) + (line.Value - direct.Count);

                return NthClamp(direct, line.Value);
            }

            var suffixed = line.Name + (isStart ? "-start" : "-end");
            if (lineNames.TryGetValue(suffixed, out var edge) && edge.Count > 0)
                return NthClamp(edge, line.Value);

            return null;
        }

        /// <summary>The line number <paramref name="n"/> lines with <paramref name="name"/> away from <paramref name="from"/>, in the given direction; the implicit
        /// lines past either end of the explicit grid count as having every name.</summary>
        private static int NamedLineFrom(IReadOnlyDictionary<string, List<int>> lineNames, string name, int from, int n, bool forward, int explicitCount)
        {
            lineNames.TryGetValue(name, out var lines);
            lines ??= [];
            var candidates = forward ? lines.Where(l => l > from).OrderBy(l => l).ToList() : lines.Where(l => l < from).OrderByDescending(l => l).ToList();
            if (candidates.Count >= n) return candidates[n - 1];

            var missing = n - candidates.Count;
            return forward
                ? Math.Max(candidates.Count > 0 ? candidates[^1] : from, explicitCount == int.MaxValue ? from : explicitCount + 1) + missing
                : Math.Max(1, (candidates.Count > 0 ? candidates[^1] : Math.Min(from, 1)) - missing);
        }

        /// <summary>The Nth line number among a sorted list of same-named lines: 1-based from the start for a
        /// positive index, or counting back from the end for a negative one (<c>-1</c> = the last), clamped to
        /// the list (v1: no synthesis of implicit lines beyond the named ones).</summary>
        private static int NthClamp(List<int> lines, int nth)
        {
            var index = nth < 0 ? lines.Count + nth : nth - 1;   // -1 → last; 1 → first
            return lines[Math.Min(Math.Max(0, index), lines.Count - 1)];
        }

        /// <summary>
        /// <see href="https://www.w3.org/TR/css-grid-2/#algo-stretch">CSS Grid §12.8 "Stretch auto Tracks"</see>
        /// for the row axis: with a definite container height and <c>align-content: normal | stretch</c>, the
        /// positive free space is shared equally among the rows whose max track sizing function is
        /// <c>auto</c> (<c>auto</c>, <c>minmax(*, auto)</c>). Rows are never <c>fr</c>-expanded here, so a grid
        /// holding a flexible row is left as it was rather than stretching rows the flexible one should
        /// have absorbed the space ahead of (§12.7 runs before §12.8).
        /// </summary>
        private static void StretchAutoRows(Track[] rows, double containerHeight, double rowGap)
        {
            if (rows.Any(t => IsFlexTrack(t.Def)))
                return;

            // A collapsed track (an empty auto-fit one) is not stretched and has no gutter beside it.
            var stretchable = rows.Where(t => !t.Collapsed && (t.Def.Kind == GridTrackKind.Auto
                                              || (t.Def.Kind == GridTrackKind.Minmax && t.Def.Max.Kind == GridTrackKind.Auto)))
                .ToArray();
            if (stretchable.Length == 0)
                return;

            var used = rows.Sum(t => t.Size) + Math.Max(0, rows.Count(t => !t.Collapsed) - 1) * rowGap;
            var free = containerHeight - used;
            if (free <= 0.01)
                return;

            var share = free / stretchable.Length;
            foreach (var row in stretchable)
                row.Size += share;
        }

        /// <summary>
        /// A single-row item's contribution to the base size of a flexible row (CSS Grid §12.5): its automatic minimum size when the row's
        /// minimum sizing function is <c>auto</c> (a bare <c>fr</c> or <c>minmax(auto, fr)</c>), its content when that function is
        /// <c>min-content</c> or <c>max-content</c>, and nothing when it is a length (the length is the base).
        /// </summary>
        private double FlexRowBaseContribution(GridTrackSize def, CssBox box, double naturalOuter)
        {
            var min = def.Kind == GridTrackKind.Minmax ? def.Min : def;
            if (IsFixed(min)) return 0;
            return min.Kind is GridTrackKind.MinContent or GridTrackKind.MaxContent
                ? naturalOuter
                : AutoMinimumHeightOf(box, naturalOuter, BlockContentSize);
        }

        /// <summary>
        /// A grid item's automatic minimum size in the block axis (CSS Grid §6.6): zero content for a scroll container, the item's own
        /// <c>min-height</c> when it has one, and otherwise its content height (a definite <c>height</c> is already what it measures to).
        /// </summary>
        private static double AutoMinimumHeightOf(CssBox box, double naturalOuter, double basis)
        {
            var outerExtra = box.ActualMarginTop + box.ActualMarginBottom
                + box.ActualPaddingTop + box.ActualPaddingBottom
                + box.ActualBorderTopWidth + box.ActualBorderBottomWidth;

            if (box.Overflow.Value != Css.Overflow.Visible) return outerExtra;

            if (!string.Equals(box.MinHeight, Keywords.Auto, StringComparison.OrdinalIgnoreCase))
                return CssValueParser.IsValidLength(box.MinHeight)
                    ? CssValueParser.ParseLength(box.MinHeight, basis, box) + outerExtra
                    : naturalOuter;

            return naturalOuter;
        }

        /// <summary>
        /// <see href="https://www.w3.org/TR/css-grid-1/#algo-flex-tracks">CSS Grid §12.7 "Expand Flexible Tracks"</see> for the row axis with
        /// a definite container height: the space left once the other rows and the gaps are taken out is shared among the flexible rows by
        /// their flex factors, a row whose share is under its base size being held at its base and the rest shared by the others.
        /// </summary>
        private static void ExpandFlexibleRows(Track[] rows, double containerHeight, double rowGap)
        {
            var bases = new double[rows.Length];
            var flexes = new double[rows.Length];
            double nonFlexSize = 0;
            for (var i = 0; i < rows.Length; i++)
            {
                bases[i] = rows[i].Size;
                flexes[i] = !IsFlexTrack(rows[i].Def) ? 0
                    : rows[i].Def.Kind == GridTrackKind.Flex ? rows[i].Def.Flex : rows[i].Def.Max.Flex;
                if (flexes[i] <= 0) nonFlexSize += rows[i].Size;
            }

            var gaps = rows.Length > 1 ? rowGap * (rows.Length - 1) : 0;
            var frSize = FindFlexFraction(bases, flexes, Math.Max(0, containerHeight - nonFlexSize - gaps));
            for (var i = 0; i < rows.Length; i++)
                if (flexes[i] > 0)
                    rows[i].Size = Math.Max(bases[i], flexes[i] * frSize);
        }

        /// <summary>
        /// <see href="https://www.w3.org/TR/css-grid-1/#algo-flex-tracks">CSS Grid §12.7.1</see>, the case of a container with no definite height:
        /// there is no space to share, so the flex fraction is the largest ratio any flexible row's content asks for, the row's size over its
        /// flex factor (a factor under one counting as one), or, for an item spanning flexible rows, the fraction its content needs across the rows
        /// it crosses. Every flexible row is then that fraction times its own factor, and never less than its content: <c>1fr 2fr</c> over equal
        /// content is 10 and 20, not 10 and 10.
        /// </summary>
        private static void ExpandFlexibleRowsIndefinite(Track[] rows, List<(Placement Item, double Natural)> spanning, double rowGap)
        {
            static double FlexOf(Track row) => !IsFlexTrack(row.Def) ? 0
                : row.Def.Kind == GridTrackKind.Flex ? row.Def.Flex : row.Def.Max.Flex;

            double fraction = 0;
            foreach (var row in rows)
            {
                var flex = FlexOf(row);
                if (flex > 0) fraction = Math.Max(fraction, row.Size / Math.Max(flex, 1));
            }

            foreach (var (item, natural) in spanning)
            {
                var first = Math.Max(0, item.RowStart);
                var last = Math.Min(rows.Length, item.RowStart + item.RowSpan);
                if (last - first < 2 || !Enumerable.Range(first, last - first).Any(r => FlexOf(rows[r]) > 0)) continue;

                var bases = new double[last - first];
                var flexes = new double[last - first];
                double nonFlexSize = 0;
                for (var r = first; r < last; r++)
                {
                    bases[r - first] = rows[r].Size;
                    flexes[r - first] = FlexOf(rows[r]);
                    if (flexes[r - first] <= 0) nonFlexSize += rows[r].Size;
                }

                var spanned = natural - nonFlexSize - rowGap * (last - first - 1);
                fraction = Math.Max(fraction, FindFlexFraction(bases, flexes, Math.Max(0, spanned)));
            }

            foreach (var row in rows)
            {
                var flex = FlexOf(row);
                if (flex > 0) row.Size = Math.Max(row.Size, flex * fraction);
            }
        }

        private static bool IsFlexTrack(GridTrackSize def) =>
            def.Kind == GridTrackKind.Flex || (def.Kind == GridTrackKind.Minmax && def.Max.Kind == GridTrackKind.Flex);

        /// <summary>
        /// The length a vertical grid with an auto height takes: each fixed column at its length, every other
        /// one at its max-content contribution, and the gaps between the columns that remain.
        /// </summary>
        private double MaxContentInlineSize(IReadOnlyList<GridTrackSize> defs, double[] maxContent, bool[] collapsed, double gap)
        {
            double total = 0;
            var live = 0;
            for (var i = 0; i < defs.Count; i++)
            {
                if (collapsed[i]) continue;
                live++;
                total += defs[i].Kind == GridTrackKind.Length ? ResolveFixedLength(defs[i], 0) : maxContent[i];
            }

            return total + (live > 1 ? gap * (live - 1) : 0);
        }

        /// <summary>
        /// The width an item has in its columns: the span, less the margin, border and padding this grid has at its own start or end when the item
        /// sits in the first or last column of a subgridded axis (see <see cref="_colStartInset"/>).
        /// </summary>
        private double ItemColumnWidth(Track[] columns, Placement p, double gap) =>
            ColumnSpanWidth(columns, p.ColStart, p.ColSpan, gap)
            - (p.ColStart == 0 ? _colStartInset : 0)
            - (p.ColStart + p.ColSpan >= columns.Length ? _colEndInset : 0);

        private static double ColumnSpanWidth(Track[] columns, int start, int span, double gap)
        {
            var last = Math.Min(start + span - 1, columns.Length - 1);
            return columns[last].Position + columns[last].Size - columns[start].Position;
        }

        private static double RowSpanHeight(Track[] rows, int start, int span, double gap)
        {
            var last = Math.Min(start + span - 1, rows.Length - 1);
            return rows[last].Position + rows[last].Size - rows[start].Position;
        }

        // ─── Track sizing ─────────────────────────────────────────────────────────

        /// <summary>
        /// Sizes the column tracks against the container's definite content width (CSS Grid §11): resolve
        /// each track's base and growth-limit (auto/min-content/max-content/fit-content taking their base
        /// from the measured item content in <paramref name="minContent"/>/<paramref name="maxContent"/>),
        /// then either distribute the free
        /// space to <c>fr</c> tracks (§11.7) or, when there is no flex, grow the intrinsic tracks to share
        /// the remainder. Collapsed (empty <c>auto-fit</c>) tracks are forced to zero and drop their gap.
        /// </summary>
        private Track[] SizeColumnTracks(IReadOnlyList<GridTrackSize> defs, double contentWidth, double gap,
            bool[] collapsed, double[] minContent, double[] maxContent, bool stretchTracks)
        {
            var n = defs.Count;
            var tracks = defs.Select((d, i) => new Track { Def = d, Collapsed = collapsed[i] }).ToArray();
            var bases = new double[n];
            var limits = new double[n];    // double.PositiveInfinity for an unbounded growth limit
            var flexes = new double[n];
            var stretches = new bool[n];   // the track's max sizing function is `auto`, so §12.8 stretches it

            for (var i = 0; i < n; i++)
            {
                if (collapsed[i]) { bases[i] = 0; limits[i] = 0; flexes[i] = 0; stretches[i] = false; continue; }
                InitTrack(defs[i], contentWidth, minContent[i], maxContent[i],
                    out bases[i], out limits[i], out flexes[i], out stretches[i]);
            }

            var nonCollapsed = collapsed.Count(c => !c);
            var totalGap = nonCollapsed > 1 ? gap * (nonCollapsed - 1) : 0;
            var totalFlex = flexes.Sum();

            // Every track starts at its base, and §12.6 "Maximize Tracks" grows it toward its growth limit
            // with the space that is actually available. Splitting that from the base is what stops a track
            // overflowing its container: seeding an `auto` track's base at max-content and calling its limit
            // unbounded is the same answer whenever the space is there and an overflowing track when it is
            // not, and the difference is a grid narrower than its own content, which then painted outside
            // itself. This runs before either branch below, because §12.7's flex resolution and §12.8's
            // stretch both distribute what *remains* after it.
            double baseTotal = 0;
            for (var i = 0; i < n; i++) { tracks[i].Size = bases[i]; baseTotal += bases[i]; }

            var free = GrowTowardLimits(
                tracks, limits, collapsed, flexes, Math.Max(0, contentWidth - baseTotal - totalGap));

            if (totalFlex > 0)
            {
                // §12.7: fr tracks absorb the leftover after the non-flex tracks - at their *maximized*
                // sizes, not their bases - and the gaps.
                double nonFlexSize = 0;
                for (var i = 0; i < n; i++)
                    if (flexes[i] <= 0)
                        nonFlexSize += tracks[i].Size;

                var spaceToFill = Math.Max(0, contentWidth - nonFlexSize - totalGap);
                var frSize = FindFlexFraction(bases, flexes, spaceToFill);

                for (var i = 0; i < n; i++)
                    if (flexes[i] > 0)
                        tracks[i].Size = Math.Max(bases[i], flexes[i] * frSize);
            }
            else
            {
                // §12.8: what is still free goes to the tracks whose max sizing function is `auto`, under a
                // normal/stretch content distribution; an explicit justify-content leaves it for
                // PositionTracks to distribute instead.
                var growable = stretchTracks
                    ? Enumerable.Range(0, n).Where(i => !collapsed[i] && stretches[i]).ToArray()
                    : [];
                if (growable.Length > 0 && free > 0)
                {
                    var share = free / growable.Length;
                    foreach (var i in growable)
                        tracks[i].Size += share;
                }
            }

            return tracks;
        }

        /// <summary>Resolves a track's base size, growth limit, and flex factor (CSS Grid §11.4).
        /// <paramref name="minContent"/>/<paramref name="maxContent"/> are the measured min-content and
        /// max-content contributions for an intrinsic track — a min-content/<c>fit-content</c> track and the
        /// intrinsic sides of a <c>minmax()</c> now size to the appropriate one, so a min-content track is no
        /// longer over-sized to its max-content width (§11.5).</summary>
        private void InitTrack(GridTrackSize def, double contentBase, double minContent, double maxContent,
            out double baseSize, out double limit, out double flex, out bool stretches)
        {
            baseSize = 0;
            limit = double.PositiveInfinity;
            flex = 0;
            stretches = false;

            switch (def.Kind)
            {
                case GridTrackKind.Length:
                case GridTrackKind.Percent:
                    baseSize = limit = ResolveFixedLength(def, contentBase);
                    break;
                case GridTrackKind.Flex:
                    // `<flex>` alone is minmax(auto, <flex>): the base is the items' automatic minimum contribution, which
                    // keeps a track from shrinking below its content. minmax(0, <flex>) is the way to opt out.
                    flex = def.Flex;
                    baseSize = minContent;
                    break;
                case GridTrackKind.Minmax:
                    // The min track-sizing function feeds the base; the max function feeds the growth limit.
                    // An intrinsic min uses min-content (auto/min-content) or max-content (max-content);
                    // an intrinsic max uses max-content (auto/max-content) or min-content (min-content).
                    baseSize = IsFixed(def.Min)
                        ? ResolveFixedLength(def.Min, contentBase)
                        : IntrinsicMin(def.Min, minContent, maxContent);
                    if (def.Max.Kind == GridTrackKind.Flex)
                        flex = def.Max.Flex;
                    else
                        limit = IsFixed(def.Max)
                            ? ResolveFixedLength(def.Max, contentBase)
                            : IntrinsicMax(def.Max, minContent, maxContent);
                    if (!double.IsPositiveInfinity(limit) && limit < baseSize) limit = baseSize;

                    // A track whose max function is `auto` takes its share of what is left over (css-grid-1 12.8).
                    stretches = def.Max.Kind == GridTrackKind.Auto;
                    break;
                case GridTrackKind.FitContent:
                    // fit-content(L): the measured max-content, capped at L (def.Value holds the L argument);
                    // content wider than L overflows the track, matching browser cap behavior.
                    baseSize = limit = Math.Min(maxContent, CssValueParser.ParseLength(def.Value, contentBase, _gridBox));
                    break;
                case GridTrackKind.Auto:
                    // §12.4: `auto` is minmax(auto, auto) - the base comes from the *min* function (the
                    // items' minimum contributions) and the growth limit from the *max* one (their
                    // max-content contributions), with §12.6 growing the base toward that limit using the
                    // space that is actually there. Seeding the base at max-content instead is the same
                    // answer whenever the space is available and an overflowing track when it is not.
                    baseSize = minContent;
                    limit = maxContent;
                    stretches = true;
                    break;
                case GridTrackKind.MaxContent:
                    baseSize = limit = maxContent;   // content-sized, does not stretch
                    break;
                case GridTrackKind.MinContent:
                    baseSize = limit = minContent;   // narrowest unbreakable content, does not stretch
                    break;
            }
        }

        /// <summary>
        /// <see href="https://www.w3.org/TR/css-grid-1/#algo-grow-tracks">CSS Grid §12.6 "Maximize
        /// Tracks"</see>: grows every track from its base toward its growth limit, sharing
        /// <paramref name="free"/> equally and freezing each track as it reaches its limit. Returns what is
        /// left over, which <see href="https://www.w3.org/TR/css-grid-1/#algo-stretch">§12.8</see> then
        /// stretches the <c>auto</c>-max tracks with.
        /// </summary>
        /// <remarks>
        /// The redistribution loop matters rather than one equal share: a track that reaches its limit
        /// early leaves room the others can still use, which is the difference between a two-track grid
        /// filling its container and leaving a gap in the middle of it.
        /// </remarks>
        /// <remarks>
        /// A flexible track takes none of this: its growth limit is its base, and what it gets is decided
        /// by <see href="https://www.w3.org/TR/css-grid-1/#algo-flex-tracks">§12.7</see> out of what is
        /// left. Its <paramref name="limits"/> entry is unbounded, so it would otherwise absorb everything
        /// here and leave the flex resolution nothing to distribute.
        /// </remarks>
        private static double GrowTowardLimits(
            Track[] tracks, double[] limits, bool[] collapsed, double[] flexes, double free)
        {
            if (free <= 0) return 0;

            List<int> growing = [];

            for (var i = 0; i < tracks.Length; i++)
            {
                if (!collapsed[i] && flexes[i] <= 0 && limits[i] > tracks[i].Size) growing.Add(i);
            }

            while (growing.Count > 0 && free > 0)
            {
                var share = free / growing.Count;
                var froze = false;

                for (var k = growing.Count - 1; k >= 0; k--)
                {
                    var i = growing[k];
                    var room = limits[i] - tracks[i].Size;

                    if (room > share) continue;

                    tracks[i].Size = limits[i];
                    free -= room;
                    growing.RemoveAt(k);
                    froze = true;
                }

                if (froze) continue;

                foreach (var i in growing)
                {
                    tracks[i].Size += share;
                }

                return 0;
            }

            return free;
        }

        /// <summary>The base-side intrinsic size of a <c>minmax()</c> min breadth: min-content for
        /// <c>auto</c>/<c>min-content</c>, max-content for <c>max-content</c>.</summary>
        private static double IntrinsicMin(GridTrackSize min, double minContent, double maxContent) =>
            min.Kind == GridTrackKind.MaxContent ? maxContent : minContent;

        /// <summary>The limit-side intrinsic size of a <c>minmax()</c> max breadth: max-content for
        /// <c>auto</c>/<c>max-content</c>, min-content for <c>min-content</c>.</summary>
        private static double IntrinsicMax(GridTrackSize max, double minContent, double maxContent) =>
            max.Kind == GridTrackKind.MinContent ? minContent : maxContent;

        /// <summary>Measures each intrinsic (auto/min-content/max-content/fit-content) column's min-content and
        /// max-content contributions (outer, incl. margin/border/padding). Single-column items contribute
        /// directly; a multi-column item distributes the part of its contribution the spanned tracks don't
        /// already cover across the intrinsic tracks it spans (CSS Grid §11.5, simplified), so a spanned
        /// intrinsic column no longer collapses to zero.</summary>
        private async ValueTask<(double[] MinContent, double[] MaxContent)> MeasureColumnIntrinsics(
            Canvas g, List<Placement> placements, IReadOnlyList<GridTrackSize> colDefs, int colCount,
            double contentWidth, double gap, Dictionary<string, List<int>> colLineNames, Func<Placement, double?>? areaHeight = null)
            {
            var min = new double[colCount];
            var max = new double[colCount];
            if (!colDefs.Any(d => IsIntrinsic(d) || d.Kind == GridTrackKind.Flex)) return (min, max);
            var columnBaselineGroups = new Dictionary<(int Column, bool Last, bool Left), List<(CssBox Box, double Width)>>();

            // Single-column items contribute directly to their column.
            // A subgrid item is skipped: measuring it here (with no SubgridContext) would lay it out as an
            // ordinary grid and feed a bogus contribution into an auto parent column. Its contribution to the
            // parent's column sizing is the (accepted) column-axis gap, #276.
            // A bare <c>fr</c> track is <c>minmax(auto, fr)</c>, so its base is its items' automatic minimum (§6.6, §12.5),
            // measured here beside the intrinsic tracks'. A spanning item is not (see below), as the simplified span
            // distribution has no flexible-track step.
            foreach (var p in placements.Where(p => p.ColSpan == 1 && !(IsSubgridItem(p.Box) && ChildColSubgrid(p.Box))
                         && (IsIntrinsic(colDefs[p.ColStart]) || colDefs[p.ColStart].Kind == GridTrackKind.Flex)))
            {
                var (mn, mx) = _vertical
                    ? await MeasureInlineContributionVertical(g, p.Box)
                    : IsOrthogonalAutoWidth(p.Box)
                        ? await MeasureOrthogonalContribution(g, p.Box, areaHeight?.Invoke(p))
                        : await MeasureItemContribution(g, p.Box);
                if (!_vertical && !IsOrthogonalAutoWidth(p.Box) && await TransferredFromFixedRows(g, p) is { } transferred) (mn, mx) = (transferred, transferred);
                // The items of a row subgrid sit in this grid's rows, so what a percentage height of theirs transfers through a ratio is a
                // contribution to the column too (css-grid-2 section 9.5).
                if (!_vertical && IsSubgridItem(p.Box) && ChildRowSubgrid(p.Box) && !ChildColSubgrid(p.Box))
                {
                    var viaSubgrid = await TransferredThroughRowSubgrid(g, p.Box, p.ColStart, p.RowStart);
                    mn = Math.Max(mn, viaSubgrid);
                    mx = Math.Max(mx, viaSubgrid);
                }
                if (HasAutoMinimum(colDefs[p.ColStart]))
                    mn = _vertical ? AutoMinimumOfVertical(p.Box, mn, contentWidth) : AutoMinimumOf(p.Box, mn, contentWidth);
                min[p.ColStart] = Math.Max(min[p.ColStart], mn);
                max[p.ColStart] = Math.Max(max[p.ColStart], mx);

                // A baseline-aligned item shares its column with the rest of its group, which the column has to be wide enough to hold
                // (css-grid-1 section 6.6): the furthest baseline from one edge plus the furthest from the other.
                if (!_vertical && BaselineKind(LogicalizePhysicalKeyword(ResolveSelfAlignment(p.Box.JustifySelf.ToString(), _gridBox.JustifyItems.ToString()))) is { } columnLast)
                {
                    var key = (p.ColStart, columnLast, ColumnBaselineEdgeIsLeft(p.Box, columnLast));
                    (columnBaselineGroups.TryGetValue(key, out var group) ? group : columnBaselineGroups[key] = []).Add((p.Box, mx));
                }
            }

            foreach (var ((column, groupLast, _), members) in columnBaselineGroups)
            {
                var needed = ColumnBaselineGroupSize(members, groupLast);
                min[column] = Math.Max(min[column], needed);
                max[column] = Math.Max(max[column], needed);
            }

            // Spanning items: distribute the contribution the spanned tracks don't already cover across the
            // intrinsic columns they span. Single-column contributions are settled first (loop above) so the
            // "already covered" term reflects them.
            foreach (var p in placements.Where(p => p.ColSpan > 1 && !(IsSubgridItem(p.Box) && ChildColSubgrid(p.Box))))
            {
                var lastCol = Math.Min(p.ColStart + p.ColSpan, colCount);
                var intrinsicCols = new List<int>();
                for (var c = p.ColStart; c < lastCol; c++)
                    if (IsIntrinsic(colDefs[c])) intrinsicCols.Add(c);
                if (intrinsicCols.Count == 0) continue;

                var (mn, mx) = _vertical
                    ? await MeasureInlineContributionVertical(g, p.Box)
                    : await MeasureItemContribution(g, p.Box);
                DistributeSpanContribution(min, colDefs, p, lastCol, intrinsicCols, mn, contentWidth, gap);
                DistributeSpanContribution(max, colDefs, p, lastCol, intrinsicCols, mx, contentWidth, gap);
                }

                // A column subgrid's own items take part in this grid's sizing of the columns it spans (§9.3), not the subgrid as one box: each item
                // contributes to the parent column it sits over, with the subgrid's own edge added at its first and last column.
                if (!_vertical && !_rtl)
                {
                    foreach (var p in placements.Where(p => IsSubgridItem(p.Box) && ChildColSubgrid(p.Box)))
                    {
                        var contributions = new List<SubgridContribution>();
                        var child = new CssLayoutEngineGrid(p.Box);
                        if (!await child.CollectSubgridColumnContributions(
                                g, p.ColSpan, SpannedLineNames(colLineNames, p.ColStart, p.ColSpan), p.ColStart, contributions, gap))
                            continue;

                        foreach (var c in contributions)
                        {
                            var lastCol = Math.Min(c.Start + c.Span, colCount);
                            if (c.Start >= colCount) continue;

                            var spanned = new Placement { Box = c.Box, ColStart = c.Start, ColSpan = c.Span };
                            if (c.Span == 1)
                            {
                                if (!IsIntrinsic(colDefs[c.Start]) && colDefs[c.Start].Kind != GridTrackKind.Flex) continue;

                                var mn = colDefs[c.Start].Kind == GridTrackKind.Flex ? AutoMinimumOf(c.Box, c.Min, contentWidth) + c.Edge : c.Min + c.Edge;
                                min[c.Start] = Math.Max(min[c.Start], mn);
                                max[c.Start] = Math.Max(max[c.Start], c.Max + c.Edge);
                                continue;
                            }

                            var intrinsicCols = Enumerable.Range(c.Start, lastCol - c.Start).Where(i => IsIntrinsic(colDefs[i])).ToList();
                            if (intrinsicCols.Count == 0) continue;
                            DistributeSpanContribution(min, colDefs, spanned, lastCol, intrinsicCols, c.Min + c.Edge, contentWidth, gap);
                            DistributeSpanContribution(max, colDefs, spanned, lastCol, intrinsicCols, c.Max + c.Edge, contentWidth, gap);
                        }
                    }
                }

                return (min, max);
                }

                /// <summary>
        /// The outer width an item with an <c>aspect-ratio</c>, an auto width and a percentage height takes when its rows are fixed tracks: the height is the
        /// percentage of the area those tracks make (a definite size), and the ratio transfers it to the width (css-sizing-4 5.1). Null when any of that does not hold.
        /// </summary>
        private async ValueTask<double?> TransferredFromFixedRows(Canvas g, Placement p)
        {
            var box = p.Box;
            if (!box.Width.Equals(Keywords.Auto, StringComparison.OrdinalIgnoreCase)) return null;
            if (!CssValueParser.IsValidLength(box.Height) || !CssValueParser.DependsOnPercentage(box.Height)) return null;

            // The ratio is the declared one, or a replaced item's own.
            var ratio = DeclaredRatioOf(box) ?? (await GetReplacedNaturalSizeAsync(g, box))?.Ratio;
            return ratio is > 0 ? TransferThroughRatio(p, ratio.Value) : null;
        }

        /// <summary>The same as <see cref="TransferredFromFixedRows"/> for an item whose ratio is the declared <c>aspect-ratio</c>, which needs no canvas.</summary>
        private double? TransferredFromFixedRowsSync(Placement p)
        {
            var box = p.Box;
            if (!box.Width.Equals(Keywords.Auto, StringComparison.OrdinalIgnoreCase)) return null;
            if (!CssValueParser.IsValidLength(box.Height) || !CssValueParser.DependsOnPercentage(box.Height)) return null;
            return DeclaredRatioOf(box) is > 0 and var ratio ? TransferThroughRatio(p, ratio) : null;
        }

        private static double? DeclaredRatioOf(CssBox box)
        {
            if (string.IsNullOrEmpty(box.AspectRatio) || box.AspectRatio == Keywords.Auto) return null;

            using var pooledTokens = CssValueParser.GetCssTokensPooled(box.AspectRatio);
            List<Token> tokens = pooledTokens;
            return AspectRatioGrammar.TryParse(tokens, out var declared) && declared is > 0 ? declared : null;
        }

        private double? TransferThroughRatio(Placement p, double ratioValue)
        {
            var box = p.Box;
            double? ratio = ratioValue;
            double area;
            if (_gridBox.GridTemplateRows.Value?.IsSubgrid == true)
            {
                // A row subgrid's rows are its parent's, whose sizes it was told (only when they are fixed) and whose gap sits between them.
                if (_gridBox.SubgridContext is not { RowSizes: { } sizes } context || p.RowStart + p.RowSpan > sizes.Count) return null;
                area = 0;
                for (var r = p.RowStart; r < p.RowStart + p.RowSpan; r++) area += sizes[r];
                area += context.ParentRowGap * (p.RowSpan - 1);
            }
            else
            {
                var rows = ExpandTemplate(_gridBox.GridTemplateRows.Value);
                if (p.RowStart + p.RowSpan > rows.Count) return null;

                area = 0.0;
                for (var r = p.RowStart; r < p.RowStart + p.RowSpan; r++)
                {
                    if (rows[r].Kind != GridTrackKind.Length) return null;
                    area += ResolveFixedLength(rows[r], 0);
                }

                area += ParseGap(_gridBox.FlexRowGap, 0) * (p.RowSpan - 1);
            }

            var height = CssValueParser.ParseLength(box.Height, area, box);
            return Math.Max(0, height - box.ActualBoxSizeIncludedHeight) * ratio.Value + box.ActualBoxSizeIncludedWidth
                + box.ActualMarginLeft + box.ActualMarginRight;
        }

        /// <summary>One item of a column subgrid's contribution to the parent's columns: the parent column it starts in, how many it spans, its outer
                /// min-content and max-content widths, and the subgrid's own margin, border and padding when the item sits at its first or last column.</summary>
                private readonly record struct SubgridContribution(CssBox Box, int Start, int Span, double Min, double Max, double Edge);

                /// <summary>
                /// Called on the engine of a column subgrid: places the subgrid's items over its <paramref name="span"/> columns (with the line names it inherits
                /// from its parent) and reports each one's contribution to the parent column <paramref name="offset"/> + its own start, flattening a nested column
                /// subgrid the same way. Returns false for a subgrid whose items cannot be placed without a layout pass (named areas, column auto-flow), which then
                /// contributes nothing, as before.
                /// </summary>
                private async ValueTask<bool> CollectSubgridColumnContributions(
                    Canvas g, int span, IReadOnlyList<IReadOnlyList<string>> inheritedNames, int offset, List<SubgridContribution> into, double parentGap = 0)
                {
                    if (!string.IsNullOrEmpty(_gridBox.GridTemplateAreas) && !_gridBox.GridTemplateAreas.Isi(Keywords.None)) return false;

                    var flow = _gridBox.GridAutoFlow ?? Keywords.Row;
                    if (flow.IndexOf(Keywords.Column, StringComparison.OrdinalIgnoreCase) >= 0) return false;

                    var items = _gridBox.Boxes.Where(DomUtils.GeneratesFlexOrGridItem).ToList();
                    var colNames = BuildLineNames(_gridBox.GridTemplateColumns.Value);
                    AddInheritedNames(colNames, inheritedNames);
                    var placements = PlaceItems(items, false, flow.IndexOf(Keywords.Dense, StringComparison.OrdinalIgnoreCase) >= 0, span,
                        colNames, BuildLineNames(_gridBox.GridTemplateRows.Value));

                    var half = SubgridGapHalf(_gridBox.FlexColumnGap, parentGap, 0);
                    var startInset = _gridBox.ActualMarginLeft + _gridBox.ActualBorderLeftWidth + _gridBox.ActualPaddingLeft;
                    var endInset = _gridBox.ActualMarginRight + _gridBox.ActualBorderRightWidth + _gridBox.ActualPaddingRight;

                    var firstOfThis = into.Count;
                    foreach (var q in placements)
                    {
                        if (q.ColStart >= span) continue;
                        var qSpan = Math.Min(q.ColSpan, span - q.ColStart);

                        if (IsSubgridItem(q.Box) && ChildColSubgrid(q.Box))
                        {
                            var nested = new CssLayoutEngineGrid(q.Box);
                            var beforeNested = into.Count;
                            if (await nested.CollectSubgridColumnContributions(
                                    g, qSpan, SpannedLineNames(colNames, q.ColStart, qSpan), offset + q.ColStart, into, parentGap))
                            {
                                // The edges of this subgrid sit beyond the nested one's: they count for what the nested one puts on its own first and last lanes.
                                for (var k = beforeNested; k < into.Count; k++)
                                {
                                    var held = into[k];
                                    var extra = (q.ColStart == 0 && held.Start == offset ? startInset : 0)
                                        + (q.ColStart + qSpan >= span && held.Start + held.Span == offset + span ? endInset : 0);
                                    if (extra != 0) into[k] = held with { Edge = held.Edge + extra };
                                }

                                continue;
                            }
                        }

                        var (mn, mx) = IsOrthogonalAutoWidth(q.Box)
                            ? await MeasureOrthogonalContribution(g, q.Box, DefiniteRowAreaHeight(q))
                            : await MeasureItemContribution(g, q.Box);
                        var edge = (q.ColStart == 0 ? startInset : half) + (q.ColStart + qSpan >= span ? endInset : half);
                        into.Add(new SubgridContribution(q.Box, offset + q.ColStart, qSpan, mn, mx, edge));
                    }

                    // A subgrid with nothing on an edge still has its own margin, border and padding there (css-grid-2 9.5, subgrid edge placeholders).
                    var coversStart = false;
                    var coversEnd = false;
                    for (var k = firstOfThis; k < into.Count; k++)
                    {
                        coversStart |= into[k].Start == offset;
                        coversEnd |= into[k].Start + into[k].Span == offset + span;
                    }

                    if (!coversStart && !coversEnd && span == 1)
                        into.Add(new SubgridContribution(_gridBox, offset, 1, 0, 0, startInset + endInset));
                    else
                    {
                        if (!coversStart) into.Add(new SubgridContribution(_gridBox, offset, 1, 0, 0, startInset));
                        if (!coversEnd) into.Add(new SubgridContribution(_gridBox, offset + span - 1, 1, 0, 0, endInset));
                    }

                    return true;
                }

        /// <summary>The synchronous twin of <see cref="CollectSubgridColumnContributions"/> for the intrinsic walk.</summary>
                private bool CollectSubgridColumnContributionsSync(
                    Canvas g, int span, IReadOnlyList<IReadOnlyList<string>> inheritedNames, int offset, List<SubgridContribution> into, double parentGap = 0)
                {
                    if (!string.IsNullOrEmpty(_gridBox.GridTemplateAreas) && !_gridBox.GridTemplateAreas.Isi(Keywords.None)) return false;

                    var flow = _gridBox.GridAutoFlow ?? Keywords.Row;
                    if (flow.IndexOf(Keywords.Column, StringComparison.OrdinalIgnoreCase) >= 0) return false;

                    var items = _gridBox.Boxes.Where(DomUtils.GeneratesFlexOrGridItem).ToList();
                    var colNames = BuildLineNames(_gridBox.GridTemplateColumns.Value);
                    AddInheritedNames(colNames, inheritedNames);
                    var placements = PlaceItems(items, false, flow.IndexOf(Keywords.Dense, StringComparison.OrdinalIgnoreCase) >= 0, span,
                        colNames, BuildLineNames(_gridBox.GridTemplateRows.Value));

                    var half = SubgridGapHalf(_gridBox.FlexColumnGap, parentGap, 0);
                    var startInset = _gridBox.ActualMarginLeft + _gridBox.ActualBorderLeftWidth + _gridBox.ActualPaddingLeft;
                    var endInset = _gridBox.ActualMarginRight + _gridBox.ActualBorderRightWidth + _gridBox.ActualPaddingRight;

                    var firstOfThis = into.Count;
                    foreach (var q in placements)
                    {
                        if (q.ColStart >= span) continue;
                        var qSpan = Math.Min(q.ColSpan, span - q.ColStart);

                        if (IsSubgridItem(q.Box) && ChildColSubgrid(q.Box))
                        {
                            var nested = new CssLayoutEngineGrid(q.Box);
                            var beforeNested = into.Count;
                            if (nested.CollectSubgridColumnContributionsSync(
                                    g, qSpan, SpannedLineNames(colNames, q.ColStart, qSpan), offset + q.ColStart, into, parentGap))
                            {
                                // The edges of this subgrid sit beyond the nested one's: they count for what the nested one puts on its own first and last lanes.
                                for (var k = beforeNested; k < into.Count; k++)
                                {
                                    var held = into[k];
                                    var extra = (q.ColStart == 0 && held.Start == offset ? startInset : 0)
                                        + (q.ColStart + qSpan >= span && held.Start + held.Span == offset + span ? endInset : 0);
                                    if (extra != 0) into[k] = held with { Edge = held.Edge + extra };
                                }

                                continue;
                            }
                        }

                        var (mn, mx) = MeasureItemContributionSync(g, q.Box);
                        var edge = (q.ColStart == 0 ? startInset : half) + (q.ColStart + qSpan >= span ? endInset : half);
                        into.Add(new SubgridContribution(q.Box, offset + q.ColStart, qSpan, mn, mx, edge));
                    }

                    // A subgrid with nothing on an edge still has its own margin, border and padding there (css-grid-2 9.5, subgrid edge placeholders).
                    var coversStart = false;
                    var coversEnd = false;
                    for (var k = firstOfThis; k < into.Count; k++)
                    {
                        coversStart |= into[k].Start == offset;
                        coversEnd |= into[k].Start + into[k].Span == offset + span;
                    }

                    if (!coversStart && !coversEnd && span == 1)
                        into.Add(new SubgridContribution(_gridBox, offset, 1, 0, 0, startInset + endInset));
                    else
                    {
                        if (!coversStart) into.Add(new SubgridContribution(_gridBox, offset, 1, 0, 0, startInset));
                        if (!coversEnd) into.Add(new SubgridContribution(_gridBox, offset + span - 1, 1, 0, 0, endInset));
                    }

                    return true;
                }


        /// <summary>
        /// A grid container's min-content and max-content widths: the sum of its column track sizes plus
        /// gutters when sized under a min-/max-content constraint (css-grid-2 §5.2). Tracks are sized with no
        /// definite space: <c>auto</c> and the intrinsic keywords take their measured contributions, a
        /// <c>fr</c> track takes its items' contribution divided by its flex factor (§7.2.4, indefinite
        /// space), and a percentage track behaves as <c>auto</c> (§7.2.1). Returns false, so the caller keeps
        /// its generic walk, for a grid whose column axis needs layout to resolve: a subgrid, an
        /// <c>auto-fill</c>/<c>auto-fit</c> repeat, <c>grid-template-areas</c>, or column auto-flow.
        /// </summary>
        internal static bool TryMeasureIntrinsicWidth(Canvas g, CssBox gridBox, out double minWidth, out double maxWidth) =>
            new CssLayoutEngineGrid(gridBox).MeasureIntrinsicWidth(g, out minWidth, out maxWidth);

        private bool MeasureIntrinsicWidth(Canvas g, out double minWidth, out double maxWidth)
        {
            minWidth = maxWidth = 0;
            var colTemplate = _gridBox.GridTemplateColumns.Value;
            var rowTemplate = _gridBox.GridTemplateRows.Value;
            // A column subgrid takes its width from its parent's tracks; a row subgrid does not touch the columns this measures.
            if (colTemplate is { IsSubgrid: true } || colTemplate is { AutoRepeat: not GridAutoRepeatKind.None })
                return false;
            if (!string.IsNullOrEmpty(_gridBox.GridTemplateAreas) && !_gridBox.GridTemplateAreas.Isi(Keywords.None))
                return false;

            var flow = _gridBox.GridAutoFlow ?? Keywords.Row;
            var isColumnFlow = flow.IndexOf(Keywords.Column, StringComparison.OrdinalIgnoreCase) >= 0;

            var items = _gridBox.Boxes.Where(DomUtils.GeneratesFlexOrGridItem).ToList();
            if (items.Count == 0)
                return false;

            // An item an earlier layout pinned to the size it gave it is measured from what the author wrote (see ItemContentCommit.UnpinIfPinned), as this grid's own layout will.
            foreach (var item in items)
                ItemContentCommit.UnpinIfPinned(item);

            // Under `grid-auto-flow: column' the rows are the fixed axis and the columns grow with the items.
            var explicitColDefs = colTemplate?.Tracks.ToList() ?? [];
            // A row subgrid has as many rows as the parent rows it spans.
            var rowCount = rowTemplate is { IsSubgrid: true }
                ? Math.Max(1, ResolveAxis(_gridBox.GridRowStart, _gridBox.GridRowEnd, 1, new Dictionary<string, List<int>>()).Span)
                : Math.Max(1, rowTemplate?.Tracks.Count ?? 0);
            var fixedCount = isColumnFlow ? rowCount : Math.Max(1, explicitColDefs.Count);
            var placements = PlaceItems(items, isColumnFlow, flow.IndexOf(Keywords.Dense, StringComparison.OrdinalIgnoreCase) >= 0,
                fixedCount, BuildLineNames(colTemplate), BuildLineNames(rowTemplate));
            var colCount = Math.Max(1, Math.Max(explicitColDefs.Count,
                placements.Count == 0 ? 0 : placements.Max(p => p.ColStart + p.ColSpan)));
            var colDefs = BuildTrackDefs(explicitColDefs, ExpandTrackSizes(_gridBox.GridAutoColumns), colCount)
                .Select(PercentToAuto).ToList();
            var gap = ParseGap(_gridBox.FlexColumnGap, 0);

            var min = new double[colCount];
            var max = new double[colCount];
            // The items of a row subgrid sit in this grid's rows, so what a percentage height of theirs transfers through a ratio is a contribution too.
            foreach (var p in placements.Where(p => p.ColSpan == 1 && !IsFixed(colDefs[p.ColStart]) && IsSubgridItem(p.Box) && ChildRowSubgrid(p.Box) && !ChildColSubgrid(p.Box)))
            {
                var via = TransferredThroughRowSubgridSync(p.Box, p.ColStart, p.RowStart);
                min[p.ColStart] = Math.Max(min[p.ColStart], via);
                max[p.ColStart] = Math.Max(max[p.ColStart], via);
            }

            foreach (var p in placements.Where(p => p.ColSpan == 1 && !IsFixed(colDefs[p.ColStart]) && !IsSubgridItem(p.Box)))
            {
                var (mn, mx) = MeasureItemContributionSync(g, p.Box);
                if (TransferredFromFixedRowsSync(p) is { } transferred) (mn, mx) = (transferred, transferred);
                if (HasAutoMinimum(colDefs[p.ColStart])) mn = AutoMinimumOf(p.Box, mn, 0);
                min[p.ColStart] = Math.Max(min[p.ColStart], mn);
                max[p.ColStart] = Math.Max(max[p.ColStart], mx);
            }

            // A column subgrid's own items size the columns it spans (css-grid-2 section 9.5).
            foreach (var p in placements.Where(p => IsSubgridItem(p.Box) && ChildColSubgrid(p.Box)))
            {
                var contributions = new List<SubgridContribution>();
                if (!new CssLayoutEngineGrid(p.Box).CollectSubgridColumnContributionsSync(
                        g, p.ColSpan, SpannedLineNames(BuildLineNames(colTemplate), p.ColStart, p.ColSpan), p.ColStart, contributions, gap))
                    continue;

                foreach (var c in contributions)
                {
                    if (c.Start >= colCount || c.Span != 1 || IsFixed(colDefs[c.Start])) continue;

                    min[c.Start] = Math.Max(min[c.Start], c.Min + c.Edge);
                    max[c.Start] = Math.Max(max[c.Start], c.Max + c.Edge);
                }
            }

            foreach (var p in placements.Where(p => p.ColSpan > 1 && !IsSubgridItem(p.Box)))
            {
                var lastCol = Math.Min(p.ColStart + p.ColSpan, colCount);
                var spanned = Enumerable.Range(p.ColStart, lastCol - p.ColStart).Where(c => !IsFixed(colDefs[c])).ToList();
                if (spanned.Count == 0) continue;

                var (mn, mx) = MeasureItemContributionSync(g, p.Box);
                DistributeSpanContribution(min, colDefs, p, lastCol, spanned, mn, 0, gap);
                DistributeSpanContribution(max, colDefs, p, lastCol, spanned, mx, 0, gap);
            }

            double minSum = 0, maxSum = 0, minFr = 0, maxFr = 0;
            var flexTracks = new List<(int Index, double Flex, double Base)>();
            for (var i = 0; i < colCount; i++)
            {
                InitTrack(colDefs[i], 0, min[i], max[i], out var baseSize, out var limit, out var flex, out _);
                if (flex > 0)
                {
                    // §7.2.4: the hypothetical fr size divides by the flex factor only when it exceeds one.
                    var divisor = Math.Max(flex, 1);
                    minFr = Math.Max(minFr, Math.Max(min[i], baseSize) / divisor);
                    maxFr = Math.Max(maxFr, Math.Max(max[i], baseSize) / divisor);
                    flexTracks.Add((i, flex, baseSize));
                    continue;
                }

                minSum += baseSize;
                maxSum += double.IsPositiveInfinity(limit) ? baseSize : limit;
            }

            foreach (var (_, flex, baseSize) in flexTracks)
            {
                minSum += Math.Max(baseSize, minFr * flex);
                maxSum += Math.Max(baseSize, maxFr * flex);
            }

            var gaps = colCount > 1 ? gap * (colCount - 1) : 0;
            minWidth = minSum + gaps;
            maxWidth = maxSum + gaps;
            return true;
        }

        /// <summary>The synchronous twin of <see cref="MeasureItemContribution"/> for the intrinsic walk, which
        /// has measured every word already.</summary>
        private static (double Min, double Max) MeasureItemContributionSync(Canvas g, CssBox box)
        {
            var outerExtra = box.ActualMarginLeft + box.ActualMarginRight;
            double minContent, maxContent;

            // A percentage width is of the track the item is yet to be placed in, so it counts as `auto` for sizing that track (css-sizing-3 5.2.1).
            if (CssValueParser.IsValidLength(box.Width) && !box.Width.Contains('%'))
            {
                // A declared width is the content box's (or, for border-box, already the border box's).
                minContent = maxContent = CssValueParser.ParseLength(box.Width, 0, box);
                outerExtra += box.ActualPaddingLeft + box.ActualPaddingRight + box.ActualBorderLeftWidth + box.ActualBorderRightWidth;
            }
            else
            {
                // The measured width already holds the box's own padding and border.
                box.GetMinMaxWidth(g, out minContent, out maxContent);
            }

            return (minContent + outerExtra, maxContent + outerExtra);
        }

        /// <summary>The same as <see cref="TransferredThroughRowSubgrid"/> without a canvas (declared aspect ratios only), counting the margin, border and
        /// padding of each subgrid on the way to the item.</summary>
        private double TransferredThroughRowSubgridSync(CssBox subgrid, int column, int rowOffset)
        {
            var inner = new CssLayoutEngineGrid(subgrid);
            var innerItems = subgrid.Boxes.Where(DomUtils.GeneratesFlexOrGridItem).ToList();
            var innerColumns = Math.Max(1, subgrid.GridTemplateColumns.Value?.Tracks.Count ?? 1);
            var widest = 0.0;
            foreach (var q in inner.PlaceItems(innerItems, false, false, innerColumns, new Dictionary<string, List<int>>(), new Dictionary<string, List<int>>()))
            {
                if (IsSubgridItem(q.Box) && ChildRowSubgrid(q.Box) && !ChildColSubgrid(q.Box))
                {
                    widest = Math.Max(widest, TransferredThroughRowSubgridSync(q.Box, column, rowOffset + q.RowStart));
                    continue;
                }

                var lifted = new Placement { Box = q.Box, ColStart = column, ColSpan = 1, RowStart = rowOffset + q.RowStart, RowSpan = q.RowSpan };
                if (TransferredFromFixedRowsSync(lifted) is { } transferred) widest = Math.Max(widest, transferred);
            }

            return widest > 0 ? widest + HorizontalMarginBorderPadding(subgrid) : 0;
        }

        /// <summary>The largest width a percentage height transfers (through an aspect ratio) for the items of a row subgrid and of the row subgrids nested
        /// in it, whose rows are this grid's rows from <paramref name="rowOffset"/> on.</summary>
        private async ValueTask<double> TransferredThroughRowSubgrid(Canvas g, CssBox subgrid, int column, int rowOffset)
        {
            var inner = new CssLayoutEngineGrid(subgrid);
            var innerItems = subgrid.Boxes.Where(DomUtils.GeneratesFlexOrGridItem).ToList();
            var innerColumns = Math.Max(1, subgrid.GridTemplateColumns.Value?.Tracks.Count ?? 1);
            var widest = 0.0;
            foreach (var q in inner.PlaceItems(innerItems, false, false, innerColumns, new Dictionary<string, List<int>>(), new Dictionary<string, List<int>>()))
            {
                if (IsSubgridItem(q.Box) && ChildRowSubgrid(q.Box) && !ChildColSubgrid(q.Box))
                {
                    widest = Math.Max(widest, await TransferredThroughRowSubgrid(g, q.Box, column, rowOffset + q.RowStart));
                    continue;
                }

                var lifted = new Placement { Box = q.Box, ColStart = column, ColSpan = 1, RowStart = rowOffset + q.RowStart, RowSpan = q.RowSpan };
                if (await TransferredFromFixedRows(g, lifted) is { } transferred) widest = Math.Max(widest, transferred);
            }

            return widest;
        }

        /// <summary>The height of an item's area in this grid when the grid's own height is definite and its rows are fixed lengths and <c>fr</c> tracks
        /// (the flexible ones share what the fixed ones and the gaps leave), or null when the rows need the items to be sized.</summary>
        private double? DefiniteRowAreaHeight(Placement q)
        {
            if (_vertical || !CssValueParser.IsValidLength(_gridBox.Height) || CssValueParser.DependsOnPercentage(_gridBox.Height)) return null;

            var defs = ExpandTemplate(_gridBox.GridTemplateRows.Value);
            if (defs.Count == 0 || q.RowStart + q.RowSpan > defs.Count) return null;

            var gap = ParseGap(_gridBox.FlexRowGap, 0);
            double fixedTotal = 0, flexTotal = 0;
            foreach (var def in defs)
            {
                if (IsFixed(def)) fixedTotal += ResolveFixedLength(def, 0);
                else if (def.Kind == GridTrackKind.Flex) flexTotal += def.Flex;
                else return null;
            }

            var height = CssValueParser.ParseLength(_gridBox.Height, 0, _gridBox) + _gridBox.ActualBoxSizeIncludedHeight
                - _gridBox.ActualPaddingTop - _gridBox.ActualPaddingBottom - _gridBox.ActualBorderTopWidth - _gridBox.ActualBorderBottomWidth;
            var perFlex = flexTotal > 0 ? Math.Max(0, height - fixedTotal - gap * (defs.Count - 1)) / Math.Max(flexTotal, 1) : 0;

            var total = gap * (q.RowSpan - 1);
            for (var r = q.RowStart; r < q.RowStart + q.RowSpan; r++)
                total += IsFixed(defs[r]) ? ResolveFixedLength(defs[r], 0) : defs[r].Flex * perFlex;
            return total;
        }

        /// <summary>Whether an item of a horizontal grid is in a vertical writing mode (an orthogonal flow) with an auto width: its width in the
        /// column axis is the block size its content takes, not a horizontal text measure (css-writing-modes-4 section 7.3).</summary>
        private bool IsOrthogonalAutoWidth(CssBox box) =>
            !_vertical && box.WritingMode.Value.IsVertical() && box.Width == Keywords.Auto;

        /// <summary>The margin-box width of an orthogonal item laid out at the inline size (physical height) its area gives it: its lines stack across,
        /// so this is its content's block size.</summary>
        private async ValueTask<(double Min, double Max)> MeasureOrthogonalContribution(Canvas g, CssBox box, double? areaHeight)
        {
            var savedHeight = box.Height;
            if (areaHeight is { } h && box.Height == Keywords.Auto)
                box.Height = FormatLayoutUnits(Math.Max(0, h - box.ActualMarginTop - box.ActualMarginBottom - box.ActualBoxSizeIncludedHeight), box);

            box.Location = new PaintPoint(_gridBox.ClientLeft, _gridBox.ClientTop);
            box.ActualBottom = box.Location.Y;
            box.RectanglesReset();
            await PerformLayoutBlockified(g, box);
            var width = box.ActualBoxSizingWidth + box.ActualMarginLeft + box.ActualMarginRight;
            box.Height = savedHeight;
            return (width, width);
        }

        /// <summary>An item's outer min-content and max-content width contributions (content width, plus its
        /// own margin/border/padding). An explicit width supplies both.</summary>
        private static async ValueTask<(double Min, double Max)> MeasureItemContribution(Canvas g, CssBox box, bool percentageIsAuto = false)
        {
            var outerExtra = box.ActualMarginLeft + box.ActualMarginRight;
            double minContent, maxContent;

            // A lane's percentage width is of the lane the item is yet to be placed in, so it counts as `auto` for sizing that lane (css-sizing-3 5.2.1).
            if (CssValueParser.IsValidLength(box.Width) && !(percentageIsAuto && box.Width.Contains('%')))
            {
                minContent = maxContent = CssValueParser.ParseLength(box.Width, 0, box);
                outerExtra += box.ActualPaddingLeft + box.ActualPaddingRight + box.ActualBorderLeftWidth + box.ActualBorderRightWidth;
            }
            else
            {
                // The measured widths already hold the box's own padding and border.
                minContent = await CssLayoutEngine.GetMinContentWidth(g, box);
                maxContent = await CssLayoutEngine.GetMaxContentWidth(g, box);

                // An image or inline svg whose height is declared has the width that height transfers through its ratio as both contributions (css-grid-2
                // 6.6: the transferred size is its automatic minimum); its own measure holds nothing until the image is loaded, which measuring the word does.
                if (box is CssBoxImage or CssBoxSvg && minContent <= 0 && maxContent <= 0 && CssValueParser.IsValidLength(box.Height))
                {
                    await box.MeasureWordsSize(g);
                    var replacedWidth = box.Words.Count > 0 ? box.Words[0].Width : 0;
                    minContent = maxContent = replacedWidth + box.ActualPaddingLeft + box.ActualPaddingRight + box.ActualBorderLeftWidth + box.ActualBorderRightWidth;
                }
            }

            return (minContent + outerExtra, maxContent + outerExtra);
        }

        /// <summary>Adds a spanning item's uncovered contribution equally to the intrinsic columns it spans:
        /// the part of <paramref name="contribution"/> not already met by the span's fixed-track sizes, its
        /// interior gaps, and the spanned columns' current contributions is shared across
        /// <paramref name="intrinsicCols"/> (§11.5.1, simplified — no per-span-count ordering or growth-limit
        /// distinction).</summary>
        private void DistributeSpanContribution(double[] arr, IReadOnlyList<GridTrackSize> colDefs, Placement p,
            int lastCol, List<int> intrinsicCols, double contribution, double contentWidth, double gap)
        {
            double covered = gap * (p.ColSpan - 1);
            for (var c = p.ColStart; c < lastCol; c++)
                covered += IsFixed(colDefs[c]) ? ResolveFixedLength(colDefs[c], contentWidth) : arr[c];

            var extra = contribution - covered;
            if (extra <= 0) return;

            var share = extra / intrinsicCols.Count;
            foreach (var c in intrinsicCols) arr[c] += share;
        }

        /// <summary>
        /// A grid item's minimum contribution to a track whose minimum sizing function is <c>auto</c> (CSS Grid §6.6, §12.5):
        /// zero content for a scroll container, the item's own <c>min-width</c> when it has one, and otherwise its automatic
        /// minimum size - the smaller of its min-content size and its definite <c>width</c>.
        /// </summary>
        /// <param name="box">the item</param>
        /// <param name="minContentOuter">its outer min-content contribution (an explicit <c>width</c> supplies it)</param>
        /// <param name="basis">what a percentage <c>min-width</c> resolves against</param>
        private static double AutoMinimumOf(CssBox box, double minContentOuter, double basis)
        {
            var outerExtra = box.ActualMarginLeft + box.ActualMarginRight
                + box.ActualPaddingLeft + box.ActualPaddingRight
                + box.ActualBorderLeftWidth + box.ActualBorderRightWidth;

            if (box.Overflow.Value != Css.Overflow.Visible) return outerExtra;

            if (!string.Equals(box.MinWidth, Keywords.Auto, StringComparison.OrdinalIgnoreCase))
                return CssValueParser.IsValidLength(box.MinWidth)
                    ? CssValueParser.ParseLength(box.MinWidth, basis, box) + outerExtra
                    : minContentOuter;

            return minContentOuter;
        }

        /// <summary>
        /// Whether the track's minimum sizing function is <c>auto</c> (CSS Grid §12.4: <c>auto</c> is <c>minmax(auto, auto)</c> and a bare
        /// <c>&lt;flex&gt;</c> is <c>minmax(auto, &lt;flex&gt;)</c>), so the items' minimum contribution is their automatic minimum size (§6.6,
        /// §12.5) with its exemptions, not their min-content. A <c>min-content</c>/<c>max-content</c> minimum takes the content contribution itself.
        /// </summary>
        /// <summary>
        /// An item's automatic minimum size in a row is the smaller of its content size and its specified size (css-grid-1 section 6.6). A percentage height
        /// is definite for that when the row has a fixed growth limit, which it resolves against: <c>minmax(auto, 100px)</c> holds a <c>height: 100%</c>
        /// item to 100px however tall its content is.
        /// </summary>
        private double ClampToSpecifiedPercentage(CssBox box, double natural, GridTrackSize rowDef)
        {
            if (rowDef.Kind != GridTrackKind.Minmax || rowDef.Min.Kind != GridTrackKind.Auto || !IsFixed(rowDef.Max)
                || !box.Height.TrimEnd().EndsWith('%'))
                return natural;

            var limit = ResolveFixedLength(rowDef.Max, BlockContentSize);
            var specified = CssValueParser.ParseLength(box.Height, limit, box) + box.ActualBoxSizeIncludedHeight + box.ActualMarginTop + box.ActualMarginBottom;
            return Math.Min(natural, specified);
        }

        private static bool HasAutoMinimum(GridTrackSize def) =>
            def.Kind is GridTrackKind.Flex or GridTrackKind.Auto
            || (def.Kind == GridTrackKind.Minmax && def.Min.Kind == GridTrackKind.Auto);

        private static bool IsIntrinsic(GridTrackSize def) =>
            def.Kind is GridTrackKind.Auto or GridTrackKind.MinContent or GridTrackKind.MaxContent
                or GridTrackKind.FitContent
            || (def.Kind == GridTrackKind.Minmax && (IsIntrinsic(def.Min) || IsIntrinsic(def.Max)));

        /// <summary>
        /// The CSS Grid §11.7 "find the size of an fr" loop: distributes <paramref name="spaceToFill"/>
        /// across the flex tracks in proportion to their flex factors, freezing any flex track whose base
        /// floor (e.g. the min of <c>minmax(100px, 1fr)</c>) exceeds its proportional share.
        /// </summary>
        private static double FindFlexFraction(double[] bases, double[] flexes, double spaceToFill)
        {
            var n = bases.Length;
            var frozen = new bool[n];

            while (true)
            {
                double remainingSpace = spaceToFill;
                double remainingFlex = 0;
                for (var i = 0; i < n; i++)
                {
                    if (flexes[i] <= 0) continue;
                    if (frozen[i]) remainingSpace -= bases[i];
                    else remainingFlex += flexes[i];
                }

                if (remainingFlex <= 0) return 0;

                // §12.7.1: a flex factor sum under one counts as one, so `0.5fr` takes half the space rather than all of it.
                var frSize = Math.Max(0, remainingSpace) / Math.Max(remainingFlex, 1);

                var anyNewlyFrozen = false;
                for (var i = 0; i < n; i++)
                {
                    if (flexes[i] <= 0 || frozen[i]) continue;
                    if (bases[i] > flexes[i] * frSize)
                    {
                        frozen[i] = true;
                        anyNewlyFrozen = true;
                    }
                }

                if (!anyNewlyFrozen) return frSize;
            }
        }


        private double ResolveFixedLength(GridTrackSize def, double contentBase) =>
            def.Kind switch
            {
                GridTrackKind.Length => CssValueParser.ParseLength(def.Value, contentBase, _gridBox),
                GridTrackKind.Percent => CssValueParser.ParseLength(def.Value, contentBase, _gridBox),
                _ => 0
            };

        private double ResolveFixedRow(GridTrackSize def, bool hasDefiniteHeight)
        {
            // A length row resolves directly; a percentage row resolves against a definite container height,
            // else it is treated as auto (indefinite — content-sized).
            if (def.Kind == GridTrackKind.Length)
                return CssValueParser.ParseLength(def.Value, 0, _gridBox);
            if (def.Kind == GridTrackKind.Percent && hasDefiniteHeight)
                return CssValueParser.ParseLength(def.Value, BlockContentSize, _gridBox);

            // A minmax() track starts at its minimum when that is a length: its base size (css-grid-1 section 12.4), which the items then only raise.
            if (def.Kind == GridTrackKind.Minmax && (def.Min.Kind == GridTrackKind.Length || def.Min.Kind == GridTrackKind.Percent && hasDefiniteHeight))
                return ResolveFixedRow(def.Min, hasDefiniteHeight);
            return 0;
        }

        /// <summary>Maps a top-level <c>&lt;percentage&gt;</c> row track to <c>auto</c> (used when the container
        /// height is indefinite, so the percentage behaves as auto per §7.2.1); every other track is returned
        /// unchanged.</summary>
        private static GridTrackSize PercentToAuto(GridTrackSize def) =>
            def.Kind == GridTrackKind.Percent ? GridTrackSize.Auto : def;

        /// <summary>Whether a track has a fixed used size known before content measurement (a length, or a
        /// percentage against a definite base).</summary>
        private static bool IsFixed(GridTrackSize def) =>
            def.Kind is GridTrackKind.Length or GridTrackKind.Percent;

        // ─── Item measurement / placement (mirrors CssLayoutEngineFlex) ─────────────

        /// <summary>Measures an item's natural border-box height at a given content width, without leaving it
        /// placed (the caller translates it later). Mirrors the flex ResizeItem "poke Width → layout →
        /// restore" idiom.</summary>
        private ValueTask<double> MeasureItemHeight(Canvas g, CssBox box, double columnWidth) =>
            _vertical ? MeasureItemBlockSizeVertical(g, box, columnWidth) : MeasureItemHeightHorizontal(g, box, columnWidth);

        private async ValueTask<double> MeasureItemHeightHorizontal(Canvas g, CssBox box, double columnWidth)
        {
            // box.Width must end up holding whatever CssBox.ActualBoxSizeIncludedWidth's own box-sizing
            // contract expects it to: content-space for content-box (subtract the item's own padding/
            // border along with its margin), or its full outer footprint for border-box (subtract only
            // its margin - ActualBoxSizeIncludedWidth is already 0 there).
            var cssWidth = Math.Max(0, columnWidth - box.ActualMarginLeft - box.ActualMarginRight - box.ActualBoxSizeIncludedWidth);
            var restorePercentages = ResolveAreaPercentages(box, Math.Max(0, columnWidth - box.ActualMarginLeft - box.ActualMarginRight - box.ActualBoxSizeIncludedWidth));
            var savedWidth = box.Width;

            // A replaced item that keeps its natural width (see PlaceItemInCell) is measured at that size, not
            // at the track's: pinning it would scale it by its aspect ratio. It keeps it under anything but
            // an explicit `stretch` - `normal` per css-grid-2 §6.2, and `start`/`center`/`end` because those
            // size the item to its content.
            var natural = box.Width == Keywords.Auto ? await GetReplacedNaturalSizeAsync(g, box) : null;
            var measuredAtNaturalSize = natural is { } naturalSize
                && !ReplacedStretchesWidth(naturalSize,
                    ResolveSelfAlignment(box.JustifySelf.ToString(), _gridBox.JustifyItems.ToString()));
            // A declared width is the item's own whatever the track is; only an auto width takes the track's.
            if (!measuredAtNaturalSize && savedWidth == Keywords.Auto)
                box.Width = FormatLayoutUnits(cssWidth, box);
            else if (natural is { DefaultSize: { } pinned })
                box.Width = FormatLayoutUnits(pinned.Width, box);

            // A box with only a default size (a video with no poster) has no height of its own to measure.
            var savedHeight = box.Height;
            if (natural is { DefaultSize: { } pinnedSize } && box.Height == Keywords.Auto)
                box.Height = FormatLayoutUnits(pinnedSize.Height, box);

            box.Location = new PaintPoint(_gridBox.ClientLeft, _gridBox.ClientTop);
            box.ActualBottom = box.Location.Y;
            box.RectanglesReset();
            await PerformLayoutBlockified(g, box);

            box.Width = savedWidth;
            box.Height = savedHeight;
            restorePercentages();
            return box.ActualBoxSizingHeight + box.ActualMarginTop + box.ActualMarginBottom;
        }

        /// <summary>Sizes an item into its cell and translates it there, honoring the resolved
        /// <paramref name="justify"/> (inline axis) and <paramref name="align"/> (block axis) — <c>stretch</c>
        /// fills the cell (when the dimension is auto); <c>start</c>/<c>end</c>/<c>center</c> position the
        /// intrinsically-sized item within the cell.</summary>
        private ValueTask PlaceItemInCell(Canvas g, CssBox box, double cellX, double cellY,
            double cellWidth, double cellHeight, string justify, string align) =>
            _vertical
                ? PlaceItemInCellVertical(g, box, cellX, cellY, cellWidth, cellHeight, justify, align)
                : PlaceItemInCellHorizontal(g, box, cellX, cellY, cellWidth, cellHeight, justify, align);

        private async ValueTask PlaceItemInCellHorizontal(Canvas g, CssBox box, double cellX, double cellY,
            double cellWidth, double cellHeight, string justify, string align)
        {
            // A percentage size of an item resolves against its grid area (css-grid-2 §6.2), not the container.
            var cellContentWidth0 = Math.Max(0, cellWidth - HorizontalMarginBorderPadding(box));
            var autoWidth = box.Width == Keywords.Auto;
            var autoHeight = box.Height == Keywords.Auto;

            // css-grid-2 §6.2: `normal` stretches an item only if it has no preferred aspect ratio and no
            // natural size in that axis; an image or svg with a natural size in an axis behaves as `start`
            // there. It is measured here, at `auto` width, because nothing guarantees the item's own word
            // was measured at all (rows with an explicit height never run MeasureItemHeight) or was not
            // left at the track width by it. An explicit `stretch` still stretches it, and so does an item
            // with only an aspect ratio (a viewBox-only svg) under any alignment, which is how browsers
            // treat it.
            var natural = autoWidth || autoHeight ? await GetReplacedNaturalSizeAsync(g, box) : null;
            // A replaced item with a ratio and no natural width whose height is declared gets its width through the ratio (css 2.1 10.3.2), not the area's.
            var transfersHeight = autoWidth && !autoHeight && natural is { Width: false, Ratio: > 0 } && CssValueParser.IsValidLength(box.Height);
            var stretchWidth = autoWidth
                && (natural is { } replacedSize ? ReplacedStretchesWidth(replacedSize, justify) && !(transfersHeight && !justify.Isi(Keywords.Stretch)) : IsStretch(justify));
            var stretchHeight = autoHeight && IsStretch(align) && !box.HasParkedBlockSize
                && !(align.Isi(Keywords.Normal) && natural is { Height: true });
            var restorePercentages = ResolveAreaPercentages(box, cellContentWidth0);
            var restoreHeights = ResolveAreaHeights(box, cellHeight);
            var savedWidth = box.Width;
            var savedHeight = box.Height;

            // Reset every pass, before deciding whether this item actually stretches this time - a stale
            // value from an earlier layout pass, or from an align-self that no longer resolves to
            // stretch, must not leak through. Set below when stretchHeight applies.
            box.AlgorithmicDefiniteHeight = null;

            var cellContentWidth = Math.Max(0, cellWidth - HorizontalMarginBorderPadding(box));
            if (autoWidth && !(IsOrthogonalAutoWidth(box) && !stretchWidth))
            {
                // An auto-width block would fill its containing block, so a grid item's width must be pinned:
                // stretch → the cell's content width; otherwise its fit-content size clamped to the cell.
                // Either way, `used` is in content-space (stretch) or already folds the item's own
                // padding/border in (GetFitContentWidth) - box.Width must end up holding whatever
                // ActualBoxSizeIncludedWidth's own box-sizing contract expects (content-space for
                // content-box, the full outer footprint for border-box), so its own padding/border is
                // added back for border-box (where ActualBoxSizeIncludedWidth is 0) and left alone for
                // content-box (where it already equals that padding/border, cancelling to a no-op).
                var ownPaddingBorder = HorizontalMarginBorderPadding(box) - box.ActualMarginLeft - box.ActualMarginRight;

                // An item with a natural size whose height is explicitly stretched takes its width from that
                // height through its aspect ratio: a 2:1 image stretched to 80pt is 160pt wide, not left at its
                // natural width with a distorted height.
                var ratioWidth = stretchHeight && natural is { Width: true, Ratio: > 0 } naturalSize
                    ? Math.Max(0, cellHeight - box.ActualMarginTop - box.ActualMarginBottom - box.ActualBoxSizeIncludedHeight) * naturalSize.Ratio!.Value
                    : (double?)null;

                // Not clamped to the area: a browser lets it overflow unless the page sets a max-width, which
                // (resolved against the area, see ResolveAreaPercentages) layout applies to the pinned width.
                var used = stretchWidth
                    ? cellContentWidth
                    : ratioWidth is { } fromHeight
                        ? fromHeight
                        : transfersHeight
                            ? CssValueParser.ParseLength(box.Height, 0, box) * natural!.Value.Ratio!.Value
                        : natural is { DefaultSize: { } defaultSize }
                            ? defaultSize.Width
                            : await CssLayoutEngine.GetFitContentWidth(g, box,
                                // A replaced item keeps its natural width even where that overflows its area.
                                natural is { Width: true } ? double.MaxValue / 4 : cellContentWidth)
                                // The intrinsic width of a replaced item already counts its own padding and
                                // border, which the content-space `used` must not.
                                - (natural is { Width: true } ? ownPaddingBorder : 0);
                box.Width = FormatLayoutUnits(Math.Max(0, used + ownPaddingBorder - box.ActualBoxSizeIncludedWidth), box);
            }
            // A box with only a default size (a video with no poster) is given it where it does not stretch.
            var pinHeight = autoHeight && !stretchHeight && natural is { DefaultSize: not null };
            if (pinHeight) box.Height = FormatLayoutUnits(natural!.Value.DefaultSize!.Value.Height, box);
            if (stretchHeight)
            {
                var usedHeight = Math.Max(0, cellHeight - box.ActualMarginTop - box.ActualMarginBottom - box.ActualBoxSizeIncludedHeight);
                box.Height = FormatLayoutUnits(usedHeight, box);

                // CSS Grid Layout Module Level 1 SS11.4 stretch alignment (the default align-self): fills
                // the (by-then-resolved, definite) grid area. Durably recorded as a border-box height -
                // usedHeight above is content-space (ActualBoxSizeIncludedHeight already subtracted) - so
                // a percentage-height descendant can resolve against it (issue #1167); Height's own CSS
                // string only ever reflects this transiently, reverted right below.
                box.AlgorithmicDefiniteHeight = Math.Max(0, cellHeight - box.ActualMarginTop - box.ActualMarginBottom);
            }

            box.Location = new PaintPoint(_gridBox.ClientLeft, _gridBox.ClientTop);
            box.ActualBottom = box.Location.Y;
            box.RectanglesReset();
            await PerformLayoutBlockified(g, box);

            if (autoWidth) box.Width = savedWidth;
            if (stretchHeight || pinHeight) box.Height = savedHeight;
            restorePercentages();
            restoreHeights();

            // Position the item's margin box within the cell along each axis per the alignment keyword.
            var outerWidth = box.ActualBoxSizingWidth + box.ActualMarginLeft + box.ActualMarginRight;
            var outerHeight = box.ActualBoxSizingHeight + box.ActualMarginTop + box.ActualMarginBottom;
            var marginBoxX = cellX + AlignmentOffset(justify, cellWidth, outerWidth);
            if (_rtl) marginBoxX = MirrorMarginBoxX(marginBoxX, outerWidth);
            var targetX = marginBoxX + box.ActualMarginLeft;
            var targetY = cellY + AlignmentOffset(align, cellHeight, outerHeight) + box.ActualMarginTop;

            var dx = targetX - box.Location.X;
            var dy = targetY - box.Location.Y;
            if (Math.Abs(dx) > 0.01) box.OffsetLeft(dx);
            if (Math.Abs(dy) > 0.01) box.OffsetTop(dy);
        }

        /// <summary>Resolves a grid item's used self-alignment: <c>auto</c>/<c>normal</c> defer to the
        /// container's <c>*-items</c> value, which itself defaults to <c>normal</c> (or <c>legacy</c>, which lays out the same). <c>normal</c> is kept
        /// distinct from an explicit <c>stretch</c>, because it stretches a non-replaced item but lets a
        /// replaced item with a natural size keep it (see <see cref="PlaceItemInCell"/>).</summary>
        internal static string ResolveSelfAlignment(string self, string items)
        {
            var value = self;
            if (string.IsNullOrEmpty(value) || value.Isi(Keywords.Auto) || value.Isi(Keywords.Normal))
                value = items;
            // `legacy [left|right|center]` (justify-items' initial value) only differs from `normal` in a block
            // container, where it is passed on to children; in grid layout it behaves as `normal` (Box Alignment 3 §6.1).
            if (string.IsNullOrEmpty(value) || value.Isi(Keywords.Normal) || value.Isi(Keywords.Auto)
                || value.StartsWith(Keywords.Legacy, StringComparison.OrdinalIgnoreCase)
                || value.EndsWith(Keywords.Legacy, StringComparison.OrdinalIgnoreCase))
                value = Keywords.Normal;
            return value;
        }

        /// <summary>Whether a replaced item's width is stretched to its area under the resolved
        /// <paramref name="justify"/>: an explicit <c>stretch</c>, or no natural width to keep (an item with only
        /// an aspect ratio fills its area under any alignment, as browsers do). Anything else - <c>normal</c>
        /// per css-grid-2 §6.2, or <c>start</c>/<c>center</c>/<c>end</c> - keeps the natural width. One rule for
        /// both the row-height measurement and the placement, so they cannot disagree about the width.</summary>
        private static bool ReplacedStretchesWidth(ReplacedNaturalSize natural, string justify) =>
            justify.Isi(Keywords.Stretch) || !natural.Width;

        /// <summary>A replaced item's natural size: whether it has one in each axis (an aspect ratio alone is
        /// not one), and its aspect ratio.</summary>
        internal readonly record struct ReplacedNaturalSize(bool Width, bool Height, double? Ratio,
            (double Width, double Height)? DefaultSize = null, double? HeightUnits = null);

        /// <summary>The natural size of an image or inline svg, or null for any other box. The item's words
        /// are measured first, which is what loads an image and builds an inline svg - until then neither
        /// knows its size - and that leaves the word at the size its own <c>width</c>/<c>height</c> give it,
        /// so callers ask while the box is still <c>auto</c> sized and before they pin anything.</summary>
        internal static async ValueTask<ReplacedNaturalSize?> GetReplacedNaturalSizeAsync(Canvas g, CssBox box)
        {
            if (box is CssBoxFrame frame)
            {
                // An iframe has the default object size when it has no still image of its own (its word was
                // measured at that size by CssBoxFrame), and a ratio from that word.
                await box.MeasureWordsSize(g);
                var word = frame.ImageWord;
                return new ReplacedNaturalSize(true, true, word.Image is null ? null : word.Height > 0 ? word.Width / word.Height : null,
                    HeightUnits: word.Image is null ? CssLayoutEngine.DefaultObjectHeight * NaturalUnit(box) : null);
            }

            if (box is CssBoxVideo)
            {
                // A video with no poster is not replaced here (it is a container for its fallback content),
                // but a browser sizes it as 300x150 CSS px all the same.
                await box.MeasureWordsSize(g);
                if (((CssBoxVideo)box).IsReplaced) return null;
                var ppp = box.HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0;
                var unit = Length.PointsPerPx * ppp;
                return new ReplacedNaturalSize(true, true,
                    CssLayoutEngine.DefaultObjectWidth / CssLayoutEngine.DefaultObjectHeight,
                    (CssLayoutEngine.DefaultObjectWidth * unit, CssLayoutEngine.DefaultObjectHeight * unit));
            }

            return await GetImageNaturalSizeAsync(g, box);
        }

        private static async ValueTask<ReplacedNaturalSize?> GetImageNaturalSizeAsync(Canvas g, CssBox box)
        {
            if (box is not (CssBoxImage or CssBoxSvg)) return null;

            await box.MeasureWordsSize(g);

            if (box is CssBoxImage { SvgDocument: null } raster)
            {
                var image = raster.Image;
                return new ReplacedNaturalSize(image is not null, image is not null,
                    image is { Height: > 0 } ? image.Width / image.Height : null,
                    HeightUnits: image is null ? null : ImageResolutionResolver.NaturalSize(raster, image).Height / raster.SrcsetDensity * NaturalUnit(box));
            }

            var document = box is CssBoxImage svgImage ? svgImage.SvgDocument : ((CssBoxSvg)box).Document;
            var (width, height, hasRatio) = SvgIntrinsicSize.ResolveForBox(document);
            var hasNaturalHeight = SvgIntrinsicSize.HasNaturalSize(document, horizontal: false);
            return new ReplacedNaturalSize(
                SvgIntrinsicSize.HasNaturalSize(document, horizontal: true),
                hasNaturalHeight,
                hasRatio && width is > 0 && height is > 0 ? width / height : SvgIntrinsicSize.RatioOnly(document),
                HeightUnits: hasNaturalHeight && height is { } naturalHeight ? naturalHeight * NaturalUnit(box) : null);
        }

        /// <summary>The layout units one CSS pixel of a picture's natural size is.</summary>
        private static double NaturalUnit(CssBox box) => Length.PointsPerPx * (box.HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0);

        /// <summary>Replaces an item's percentage <c>width</c>, <c>min-width</c> and <c>max-width</c> with the
        /// lengths they resolve to against its grid area's content width (css-grid-2 §6.2: an item's
        /// containing block is its grid area; the box tree would resolve them against the grid container).
        /// Returns the action that puts the declared values back.</summary>
        private static Action ResolveAreaPercentages(CssBox box, double areaContentWidth)
        {
            var width = box.Width;
            var minWidth = box.MinWidth;
            var maxWidth = box.MaxWidth;

            string Resolve(string value) =>
                value.Contains('%') && CssValueParser.IsValidLength(value)
                    ? FormatLayoutUnits(CssValueParser.ParseLength(value, areaContentWidth, box), box)
                    : value;

            box.Width = Resolve(width);
            box.MinWidth = Resolve(minWidth);
            box.MaxWidth = Resolve(maxWidth);

            return () =>
            {
                box.Width = width;
                box.MinWidth = minWidth;
                box.MaxWidth = maxWidth;
            };
        }

        /// <summary>The block-axis twin of <see cref="ResolveAreaPercentages"/>: a percentage <c>height</c>, <c>min-height</c> or <c>max-height</c> of an
        /// item resolves against its grid area's height once the rows are sized (css-grid-1 section 6.2).</summary>
        private static Action ResolveAreaHeights(CssBox box, double areaHeight)
        {
            var height = box.Height;
            var minHeight = box.MinHeight;
            var maxHeight = box.MaxHeight;

            string Resolve(string value) =>
                value.Contains('%') && CssValueParser.IsValidLength(value)
                    ? FormatLayoutUnits(CssValueParser.ParseLength(value, areaHeight, box), box)
                    : value;

            box.Height = Resolve(height);
            box.MinHeight = Resolve(minHeight);
            box.MaxHeight = Resolve(maxHeight);

            return () =>
            {
                box.Height = height;
                box.MinHeight = minHeight;
                box.MaxHeight = maxHeight;
            };
        }

        private static bool IsStretch(string value) =>
            value.Isi(Keywords.Stretch) || value.Isi(Keywords.Normal);

        /// <summary>Whether a used alignment value is a baseline alignment (<c>baseline</c> /
        /// <c>first baseline</c> / <c>last baseline</c> — all treated as first-baseline here).</summary>
        private static bool IsBaselineAlign(string value) =>
            !string.IsNullOrEmpty(value)
            && value.IndexOf(Keywords.Baseline, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>The start offset of an item within its cell for a start/end/center alignment (a stretched
        /// or start-aligned item is at 0). Baseline is placed at start here, then <see cref="AlignRowBaselines"/>
        /// applies the block-axis baseline shift as a post-pass; inline-axis (justify) baseline stays start.</summary>
        private static double AlignmentOffset(string value, double cellSize, double itemSize)
        {
            var free = cellSize - itemSize;
            if (free <= 0) return 0;
            if (value.Isi(Keywords.Center)) return free / 2;
            if (value.Isi(Keywords.End) || value.Isi(Keywords.FlexEnd) || value.Isi("self-end") || value.Isi("right"))
                return free;
            return 0; // start / flex-start / self-start / left / stretch / baseline
        }

        /// <summary>
        /// Assigns each track's position, distributing any leftover container space per a content-alignment
        /// value (<c>justify-content</c> for columns, <c>align-content</c> for rows): start/end/center and
        /// the space-* distributions. <c>normal</c>/<c>stretch</c> pack at the start (auto-track stretch is a
        /// v1 gap).
        /// </summary>
        /// <summary>
        /// States, for each absolutely positioned child of this grid container, the grid area its <c>grid-column</c>/<c>grid-row</c> lines name
        /// (css-grid-1 section 9): the containing block that child's offsets and size resolve against when this grid is its containing block. A line
        /// that does not exist (auto, or beyond the explicit grid) is the grid container's padding edge on that side. A horizontal, left-to-right grid only.
        /// </summary>
        private void StateAbsolutelyPositionedAreas(Track[] columns, Track[] rows, int explicitColumns, int explicitRows,
            IReadOnlyDictionary<string, List<int>> colLineNames, IReadOnlyDictionary<string, List<int>> rowLineNames)
        {
            var paddingLeft = _gridBox.ClientLeft - _gridBox.ActualPaddingLeft;
            var paddingRight = _gridBox.ClientRight + _gridBox.ActualPaddingRight;
            var paddingTop = _gridBox.ClientTop - _gridBox.ActualPaddingTop;
            var rowsEnd = rows.Length > 0 ? rows[^1].Position + rows[^1].Size : BlockOrigin;
            var paddingBottom = Math.Max(rowsEnd, _gridBox.ClientBottom) + _gridBox.ActualPaddingBottom;
            var mirror = _gridBox.ClientLeft + _mirrorRight;

            foreach (var child in _gridBox.Boxes)
            {
                if (child.Position.Value is not PositionMode.Absolute) continue;

                var (colStart, colSpan) = ResolveAxis(child.GridColumnStart, child.GridColumnEnd, explicitColumns, colLineNames);
                var (rowStart, rowSpan) = ResolveAxis(child.GridRowStart, child.GridRowEnd, explicitRows, rowLineNames);

                // The position of a line, or null where it does not exist (auto, or beyond the explicit grid) and the container's edge stands in for it.
                static double? Edge(Track[] tracks, int start, int span, bool atStart)
                {
                    if (start < 0) return null;
                    var line = atStart ? start : start + span;
                    if (line < 0 || line > tracks.Length) return null;
                    if (atStart) return line >= tracks.Length ? null : tracks[line].Position;
                    return tracks[line - 1].Position + tracks[line - 1].Size;
                }

                // The columns are numbered from the right under `direction: rtl`, so the line that starts the area is its right edge.
                var colStartLine = Edge(columns, colStart, colSpan, atStart: true);
                var colEndLine = Edge(columns, colStart, colSpan, atStart: false);
                double? leftLine = _rtl ? colEndLine is { } e ? mirror - e : null : colStartLine;
                double? rightLine = _rtl ? colStartLine is { } s0 ? mirror - s0 : null : colEndLine;
                var topLine = Edge(rows, rowStart, rowSpan, atStart: true);
                var bottomLine = Edge(rows, rowStart, rowSpan, atStart: false);

                Rect AreaWith(double left, double right, double top, double bottom)
                {
                    if (_vertical)
                    {
                        // The lines are logical offsets in the content box: the columns run down the page and the rows across it. A line that does not
                        // exist is the padding edge on the physical side it would have been.
                        var inlineStart = colStartLine ?? 0;
                        var inlineEnd = colEndLine ?? _frame.LogicalContentWidth;
                        var blockStart = topLine ?? 0;
                        var blockEnd = bottomLine ?? Math.Max(_frame.LogicalContentHeight, rows.Length > 0 ? rows[^1].Position + rows[^1].Size : 0);
                        var area = _frame.ToPhysical(new Rect(inlineStart, blockStart, Math.Max(0, inlineEnd - inlineStart), Math.Max(0, blockEnd - blockStart)));

                        var inlineStartPadding = _frame.InlineStartIsBottom ? _gridBox.ActualPaddingBottom : _gridBox.ActualPaddingTop;
                        var inlineEndPadding = _frame.InlineStartIsBottom ? _gridBox.ActualPaddingTop : _gridBox.ActualPaddingBottom;
                        var blockStartPadding = _frame.BlockStartIsRight ? _gridBox.ActualPaddingRight : _gridBox.ActualPaddingLeft;
                        var blockEndPadding = _frame.BlockStartIsRight ? _gridBox.ActualPaddingLeft : _gridBox.ActualPaddingRight;
                        var physLeft = area.X;
                        var physRight = area.X + area.Width;
                        var physTop = area.Y;
                        var physBottom = area.Y + area.Height;
                        if (colStartLine is null) { if (_frame.InlineStartIsBottom) physBottom += inlineStartPadding; else physTop -= inlineStartPadding; }
                        if (colEndLine is null) { if (_frame.InlineStartIsBottom) physTop -= inlineEndPadding; else physBottom += inlineEndPadding; }
                        if (topLine is null) { if (_frame.BlockStartIsRight) physRight += blockStartPadding; else physLeft -= blockStartPadding; }
                        if (bottomLine is null) { if (_frame.BlockStartIsRight) physLeft -= blockEndPadding; else physRight += blockEndPadding; }
                        return new Rect(physLeft, physTop, Math.Max(0, physRight - physLeft), Math.Max(0, physBottom - physTop));
                    }


                    var l = leftLine ?? left;
                    var r = rightLine ?? right;
                    var t = topLine ?? top;
                    var b = bottomLine ?? bottom;
                    return new Rect(l, t, Math.Max(0, r - l), Math.Max(0, b - t));
                }

                // The containing block takes the lines the child names, a line that does not exist being the padding edge. Its static position is not
                // here: it is as if it were the only item of a grid area at the container's content edges (css-grid-1 section 9.2).
                child.GridContainingArea = AreaWith(paddingLeft, paddingRight, paddingTop, paddingBottom);

                // The child may already have been placed against the padding box by its own pass: put it where its area says (the area's corner,
                // moved by any inset it declares). A pass that places it later reads the area itself, and finds it already there.
                var area = child.GridContainingArea.Value;
                var wantedLeft = area.X + child.ActualMarginLeft + CssBox.ResolveOffsetOrZero(child.Left, area.Width, child);
                var wantedTop = area.Y + child.ActualMarginTop + CssBox.ResolveOffsetOrZero(child.Top, area.Height, child);
                if (Math.Abs(wantedLeft - child.Location.X) > 0.01) child.OffsetLeft(wantedLeft - child.Location.X);
                if (Math.Abs(wantedTop - child.Location.Y) > 0.01) child.OffsetTop(wantedTop - child.Location.Y);
            }
        }

        private static void PositionTracks(Track[] tracks, double start, double containerSize, double gap, string value)
        {
            var n = tracks.Length;
            if (n == 0) return;

            // A collapsed auto-fit track drops its adjoining gap; an empty or zero-size track of any other kind keeps both.
            var gapCount = Math.Max(0, tracks.Count(t => !t.Collapsed) - 1);
            var used = tracks.Sum(t => t.Size) + gap * gapCount;
            var free = containerSize - used;

            double offset = 0;
            double between = gap;

            if (free > 0.01 && gapCount >= 0)
            {
                if (value.Isi(Keywords.Center)) offset = free / 2;
                else if (value.Isi(Keywords.End) || value.Isi(Keywords.FlexEnd) || value.Isi("right")) offset = free;
                else if (value.Isi(Keywords.SpaceBetween) && gapCount > 0) between = gap + free / gapCount;
                else if (value.Isi(Keywords.SpaceAround)) { between = gap + free / (gapCount + 1); offset = free / (gapCount + 1) / 2; }
                else if (value.Isi(Keywords.SpaceEvenly)) { between = gap + free / (gapCount + 2); offset = free / (gapCount + 2); }
            }

            var pos = start + offset;
            foreach (var t in tracks)
            {
                t.Position = pos;
                pos += t.Size;
                if (!t.Collapsed) pos += between;
            }
        }

        private static double HorizontalMarginBorderPadding(CssBox box) =>
            box.ActualMarginLeft + box.ActualMarginRight
            + box.ActualPaddingLeft + box.ActualPaddingRight
            + box.ActualBorderLeftWidth + box.ActualBorderRightWidth;

        // ─── Subgrid (CSS Grid Level 2 §9) ─────────────────────────────────────────

        /// <summary>Whether a grid item is a subgrid on at least one axis — a nested grid whose
        /// <c>grid-template-columns</c> and/or <c>grid-template-rows</c> is <c>subgrid</c>.</summary>
        private static bool IsSubgridItem(CssBox box) =>
            (box.DerivedStyle.ActualDisplay == Keywords.Grid || box.DerivedStyle.ActualDisplay == Keywords.InlineGrid)
            && (ChildColSubgrid(box) || ChildRowSubgrid(box));

        private static bool ChildColSubgrid(CssBox box) => box.GridTemplateColumns.Value?.IsSubgrid == true;
        private static bool ChildRowSubgrid(CssBox box) => box.GridTemplateRows.Value?.IsSubgrid == true;

        /// <summary>The used sizes of the tracks a placement spans (clamped to the built track array).</summary>
        private static List<double> SpannedSizes(Track[] tracks, int start, int span)
        {
            var sizes = new List<double>(span);
            for (var i = start; i < start + span && i < tracks.Length; i++)
                sizes.Add(tracks[i].Size);
            return sizes;
        }

        /// <summary>Each spanned track's start position relative to the first spanned track — this captures the
        /// parent's exact line positions (uniform gaps, or the wider spacing a <c>space-*</c> content-alignment
        /// produces) so the adopted tracks reproduce them, not just a raw-gap reconstruction.</summary>
        private static List<double> SpannedOffsets(Track[] tracks, int start, int span)
        {
            var offsets = new List<double>(span);
            var origin = start < tracks.Length ? tracks[start].Position : 0;
            for (var i = start; i < start + span && i < tracks.Length; i++)
                offsets.Add(tracks[i].Position - origin);
            return offsets;
        }

        /// <summary>Builds <paramref name="totalCount"/> tracks: the first <paramref name="sizes"/>.Count use the
        /// adopted parent sizes at their adopted relative <paramref name="offsets"/> (measured from
        /// <paramref name="start"/>), reproducing the parent's line positions exactly once the parent translates
        /// the child's cell into place; any extra tracks beyond the adopted count are zero-width and abut the
        /// last adopted track (overflow).</summary>
        private static Track[] BuildAdoptedTracks(IReadOnlyList<double> sizes, IReadOnlyList<double> offsets, double start, int totalCount)
        {
            var tracks = new Track[totalCount];
            // A track past the adopted ones shares the last one's place and size: an item in it sits where the last track's items do.
            var overflowPos = start + (sizes.Count > 0 ? offsets[^1] : 0);
            var overflowSize = sizes.Count > 0 ? sizes[^1] : 0;
            for (var i = 0; i < totalCount; i++)
            {
                if (i < sizes.Count)
                    tracks[i] = new Track { Def = GridTrackSize.Auto, Size = sizes[i], Position = start + offsets[i] };
                else
                    tracks[i] = new Track { Def = GridTrackSize.Auto, Size = overflowSize, Position = overflowPos };
            }
            return tracks;
        }

        /// <summary>Builds the <see cref="GridSubgridContext"/> handed to a subgrid child — the parent track
        /// geometry it adopts for each subgridded axis. Returns null for a non-subgrid item (no-op). When
        /// <paramref name="adoptRows"/> is false the row sizes are omitted (report/measure mode: the child
        /// self-sizes its rows and reports them back).</summary>
        private static GridSubgridContext? BuildChildSubgridContext(
        Placement p, Track[] columns, Track[] rows, bool adoptRows,
        Dictionary<string, List<int>> colLineNames, Dictionary<string, List<int>> rowLineNames, double columnGap = 0, double rowGap = 0)
        {
            if (!IsSubgridItem(p.Box)) return null;

            var context = new GridSubgridContext { ParentColumnGap = columnGap, ParentRowGap = rowGap };
            if (ChildColSubgrid(p.Box))
            {
                context.ColumnSizes = SpannedSizes(columns, p.ColStart, p.ColSpan);
                context.ColumnOffsets = SpannedOffsets(columns, p.ColStart, p.ColSpan);
                context.ColumnLineNames = SpannedLineNames(colLineNames, p.ColStart, p.ColSpan);
                }
                if (ChildRowSubgrid(p.Box))
                {
                context.RowCount = p.RowSpan;
                context.RowLineNames = SpannedLineNames(rowLineNames, p.RowStart, p.RowSpan);
                if (adoptRows)
                {
                    context.RowSizes = SpannedSizes(rows, p.RowStart, p.RowSpan);
                    context.RowOffsets = SpannedOffsets(rows, p.RowStart, p.RowSpan);
                }
            }
            return context;
        }

        /// <summary>Grows the last auto row a placement spans by the amount its content exceeds the spanned
        /// rows + gaps (a no-op if it already fits, or if every spanned row is fixed).</summary>
        private static void GrowSpannedAutoRows(Track[] rows, Placement p, double natural, double rowGap)
        {
            var spanned = 0.0;
            for (var r = p.RowStart; r < p.RowStart + p.RowSpan && r < rows.Length; r++) spanned += rows[r].Size;
            spanned += rowGap * (p.RowSpan - 1);
            if (natural <= spanned) return;

            var lastAuto = -1;
            for (var r = p.RowStart; r < p.RowStart + p.RowSpan && r < rows.Length; r++)
                if (!IsFixed(rows[r].Def)) lastAuto = r;
            if (lastAuto >= 0) rows[lastAuto].Size += natural - spanned;
        }

        /// <summary>
        /// Measures a subgrid item's contribution to this (parent) grid's row tracks. A row-subgrid child is laid
        /// out in <b>report mode</b> (adopted columns, self-sized rows) so its per-subrow heights can grow the
        /// parent's spanned auto rows one-for-one — this is what makes every subgrid's rows share a common,
        /// content-fitting size. A column-only subgrid is measured as an ordinary item (with adopted columns).
        /// </summary>
        private async ValueTask MeasureSubgridItem(Canvas g, Placement p, Track[] columns, Track[] rows,
        double columnGap, double rowGap, Dictionary<string, List<int>> colLineNames, Dictionary<string, List<int>> rowLineNames)
        {
            var box = p.Box;
            var columnWidth = ItemColumnWidth(columns, p, columnGap);

            if (ChildRowSubgrid(box))
            {
                var context = new GridSubgridContext
                {
                    RowCount = p.RowSpan, RowLineNames = SpannedLineNames(rowLineNames, p.RowStart, p.RowSpan),
                    ParentColumnGap = columnGap, ParentRowGap = rowGap
                };
                if (ChildColSubgrid(box))
                {
                    context.ColumnSizes = SpannedSizes(columns, p.ColStart, p.ColSpan);
                    context.ColumnOffsets = SpannedOffsets(columns, p.ColStart, p.ColSpan);
                    context.ColumnLineNames = SpannedLineNames(colLineNames, p.ColStart, p.ColSpan);
                }

                box.SubgridContext = context;
                try { await MeasureItemHeight(g, box, columnWidth); }
                finally { box.SubgridContext = null; }

                var reported = context.ReportedRowSizes;
                if (reported is null) return;
                for (var k = 0; k < p.RowSpan && p.RowStart + k < rows.Length && k < reported.Length; k++)
                {
                    var r = p.RowStart + k;
                    if (!IsFixed(rows[r].Def))
                        rows[r].Size = Math.Max(rows[r].Size, reported[k]);
                }
            }
            else
            {
                // Column-only subgrid: adopt columns while measuring so the reported height is correct.
                var context = new GridSubgridContext
                {
                    ColumnSizes = SpannedSizes(columns, p.ColStart, p.ColSpan),
                    ColumnOffsets = SpannedOffsets(columns, p.ColStart, p.ColSpan),
                    ColumnLineNames = SpannedLineNames(colLineNames, p.ColStart, p.ColSpan)
                };
                box.SubgridContext = context;
                double natural;
                try { natural = await MeasureItemHeight(g, box, columnWidth); }
                finally { box.SubgridContext = null; }

                if (p.RowSpan == 1)
                {
                    if (!IsFixed(rows[p.RowStart].Def))
                        rows[p.RowStart].Size = Math.Max(rows[p.RowStart].Size, ClampToSpecifiedPercentage(box, natural, rows[p.RowStart].Def));
                }
                else
                {
                    GrowSpannedAutoRows(rows, p, natural, rowGap);
                }
            }
        }

        // ─── Value helpers ──────────────────────────────────────────────────────────

        /// <summary>Extracts the <c>[name]</c> named lines declared in a track template into a mutable
        /// name → sorted 1-based line-number table (into which <c>grid-template-areas</c> merges its implicit
        /// area lines).</summary>
        private static Dictionary<string, List<int>> BuildLineNames(GridTemplate? template, int resolvedTrackCount = -1)
        {
            var table = new Dictionary<string, List<int>>();
            if (template?.LineNames is { Count: > 0 } names)
                foreach (var (name, lines) in names)
                    table[name] = [.. lines];

            if (template is { AutoRepeat: not GridAutoRepeatKind.None, AutoRepeatTracks: { Count: > 0 } body })
            {
                // The section's resolved length is what the template's own tracks leave of the explicit ones (one repetition when that is not known).
                var repetitions = resolvedTrackCount >= 0 ? Math.Max(0, (resolvedTrackCount - template.Tracks.Count) / body.Count) : 1;
                var start = template.AutoRepeatInsertIndex;

                if (template.AutoRepeatLineNames is { } repeated)
                    for (var r = 0; r < repetitions; r++)
                        for (var boundary = 0; boundary < repeated.Count; boundary++)
                            foreach (var name in repeated[boundary])
                                AddLine(table, name, start + 1 + r * body.Count + boundary);

                foreach (var (name, lines) in template.LineNamesAfterAutoRepeat)
                    foreach (var line in lines)
                        AddLine(table, name, start + repetitions * body.Count + line);
            }

            return table;
        }

        /// <summary>
        /// The names of the parent lines a subgrid spans: for <paramref name="span"/> tracks from the 0-based <paramref name="start"/> track, the
        /// <paramref name="span"/> + 1 lines <paramref name="start"/> + 1 to <paramref name="start"/> + <paramref name="span"/> + 1 (1-based), each
        /// with every name the parent's table gives it. The subgrid's own 0-based line <i>i</i> is the parent's line <paramref name="start"/> + <i>i</i> + 1.
        /// </summary>
        private static IReadOnlyList<IReadOnlyList<string>> SpannedLineNames(Dictionary<string, List<int>> table, int start, int span)
        {
            var lines = new List<string>[span + 1];
            for (var i = 0; i <= span; i++) lines[i] = [];
            foreach (var (name, parentLines) in table)
                foreach (var line in parentLines)
                {
                    var local = line - 1 - start;
                    if (local >= 0 && local <= span) lines[local].Add(name);
                }
            return lines;
        }

        /// <summary>Adds the names a subgrid inherits (see <see cref="SpannedLineNames"/>) to its own table, entry <i>i</i> being the 1-based line <i>i</i> + 1.</summary>
        private static void AddInheritedNames(Dictionary<string, List<int>> table, IReadOnlyList<IReadOnlyList<string>> inherited)
        {
            for (var i = 0; i < inherited.Count; i++)
                foreach (var name in inherited[i])
                    AddLine(table, name, i + 1);
        }

        /// <summary>Adds a 1-based line number to a name's entry, keeping the list sorted and deduped.</summary>
        private static void AddLine(Dictionary<string, List<int>> table, string name, int line)
        {
            if (!table.TryGetValue(name, out var lines))
                table[name] = lines = [];
            var idx = lines.BinarySearch(line);
            if (idx < 0) lines.Insert(~idx, line);
        }

        private static List<GridTrackSize> ExpandTemplate(GridTemplate? template)
        {
            // The auto-repeat (auto-fill/auto-fit) section is resolved in Stage 7.
            return template?.Tracks.ToList() ?? [];
        }

        /// <summary>
        /// Resolves a <c>grid-template-columns</c> template into concrete track definitions, expanding a
        /// <c>repeat(auto-fill|auto-fit, …)</c> section to the number of repetitions that fit the container
        /// width (CSS Grid §7.2.3.2). Returns the tracks and, for <c>auto-fit</c>, the [start, length) index
        /// range of the repeated tracks so empty ones can be collapsed after placement.
        /// </summary>
        private (List<GridTrackSize> Defs, (int Start, int Length)? AutoFitRange) ResolveColumnTemplate(
            GridTemplate? template, double contentWidth, double gap, int? repeatCount = null)
        {
            if (template is null)
                return ([], null);
            if (template.AutoRepeat == GridAutoRepeatKind.None)
                return ([.. template.Tracks], null);

            var fixedDefs = template.Tracks;
            var repeated = template.AutoRepeatTracks;

            double FloorSum(IEnumerable<GridTrackSize> ts) => ts.Sum(FloorSize);

            var repFloor = FloorSum(repeated) + (repeated.Count > 1 ? gap * (repeated.Count - 1) : 0);
            int count;
            if (repeatCount is { } resolvedCount)
            {
                count = Math.Max(1, resolvedCount);
            }
            else if (repFloor <= 0)
            {
                count = 1; // no definite repeated size → a single repetition (spec's fallback)
            }
            else
            {
                var available = contentWidth - FloorSum(fixedDefs);
                // repFloor already includes the group's internal gaps, so one more repetition costs the
                // group's floor plus a single separating gap (not one gap per repeated track).
                var perRepetition = repFloor + gap;
                count = Math.Max(1, (int)Math.Floor((available + gap) / perRepetition));
            }

            var defs = new List<GridTrackSize>();
            defs.AddRange(fixedDefs.Take(template.AutoRepeatInsertIndex));
            var rangeStart = defs.Count;
            for (var r = 0; r < count; r++) defs.AddRange(repeated);
            var rangeLen = count * repeated.Count;
            defs.AddRange(fixedDefs.Skip(template.AutoRepeatInsertIndex));

            var autoFitRange = template.AutoRepeat == GridAutoRepeatKind.AutoFit
                ? ((int, int)?)(rangeStart, rangeLen)
                : null;
            return (defs, autoFitRange);
        }

        /// <summary>The definite floor size of a track for auto-fill/auto-fit repetition counting: a length/
        /// percentage resolves directly, a minmax() uses its min, and flex/intrinsic tracks contribute 0.</summary>
        private double FloorSize(GridTrackSize def) => def.Kind switch
        {
            GridTrackKind.Length or GridTrackKind.Percent => ResolveFixedLength(def, 0),
            GridTrackKind.Minmax => FloorSize(def.Min),
            _ => 0
        };

        /// <summary>Parses a <c>grid-auto-columns</c>/<c>grid-auto-rows</c> value into its track-size list
        /// (default a single <c>auto</c> track), used to size implicit tracks.</summary>
        private static List<GridTrackSize> ExpandTrackSizes(string value)
        {
            if (string.IsNullOrEmpty(value)) return [GridTrackSize.Auto];
            using var pooledTokens = CssValueParser.GetCssTokensPooled(value);
            List<Token> tokens = pooledTokens;
            var list = GridTrackListGrammar.TryParseTrackSizeList(tokens);
            return list is { Count: > 0 } ? [.. list] : [GridTrackSize.Auto];
        }

        /// <summary>Builds <paramref name="count"/> track definitions: the explicit tracks, then implicit
        /// tracks cycling through <paramref name="autoDefs"/> (CSS Grid §7.5).</summary>
        private static IReadOnlyList<GridTrackSize> BuildTrackDefs(
            IReadOnlyList<GridTrackSize> explicitDefs, IReadOnlyList<GridTrackSize> autoDefs, int count)
        {
            var defs = new List<GridTrackSize>(count);
            for (var i = 0; i < count; i++)
            {
                if (i < explicitDefs.Count) defs.Add(explicitDefs[i]);
                else defs.Add(autoDefs[(i - explicitDefs.Count) % autoDefs.Count]);
            }
            return defs;
        }

        private double ParseGap(CssProperty<CssKeywordOrValue<NormalKeyword, LengthOrCalc>> gap, double contentBase) =>
            gap.Value is { IsValue: true, Value: { } length } ? CssValueParser.ParseLength(length, contentBase, _gridBox) : 0;

        // See CssLayoutEngineFlex.FormatLayoutUnits's identical comment: pre-divide by PixelsPerPoint
        // so a re-parse through CssValueParser's now-PixelsPerPoint-aware absolute-length resolution
        // (issue #814) lands back on this same internal-space value instead of PixelsPerPoint times it.
        private static string FormatLayoutUnits(double value, CssBox box) =>
            (value / (box.HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0))
                .ToString("F4", CultureInfo.InvariantCulture) + "pt";

        // Mirrors the flex engine's twin: the cascade (DomParser.NormalizeFlexOrGridItem) blockifies every
        // element item, so this temporary display swap now only fires for an anonymous text run.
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

            // Same reasoning as the flex engine's twin of this method: a break recorded here would name a
            // provisional position, so the scope suppresses breaking as well as the word relocation.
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
    }
}
