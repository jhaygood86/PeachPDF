# An absolute box in a split table's cell is placed against the row's height (#2598)

**What was wrong.** The #2559 fix places a cell's absolutely positioned boxes again (those placed by `top`/`bottom` against a
`position: relative` cell) in `CssLayoutEngineTable.ApplyRelativePartOffsetsAsync`, which runs only when the table finishes in one pass
(`resume is null && PendingBreakToken is null`). A table takes more than one pass only when a *cell's content* splits across a
fragmentainer (`TableRowCursor.Continuation`, a `TableBreakToken` naming unfinished cells); then every row of every pass kept the box placed
against the cell's content height. A table whose rows merely move to the next page is laid out in one pass and was never affected, which is
why a first test with ten short rows passed with and without the fix.

**The fix.** `LayoutBodyRow` collects the cells it gives their final height (`closedCells`: the rowspan-1 arm after
`ApplyCellVerticalAlignment`, and both `CloseSpanningCell` arms) and, before the row's geometry is handed on, calls
`PlaceBoxesAgainstTheCellAgainAsync` for each, which lays out again (from its own parent) each box `IsPlacedAgainstTheCellsHeight`. The
helpers `AbsolutelyPositionedIn`/`IsPlacedAgainstTheCellsHeight` are shared with the finishing pass, which still runs for a one-pass
table (placing a box twice is idempotent: the same containing block both times).

**Not done.** A box inside the cell whose own content splits (that cell is skipped by the row loop; see `.claude/accepted-gaps/an-absolute-box-in-a-table-cell-that-splits-is-placed-against-its-content-height.md`). A box whose containing block is a positioned *row* or row group, and `position: relative` offsets of table parts, still need
the finishing pass, so a split table still does neither (unchanged by this fix).

**Evidence.** `TableCellAbsoluteChildTests.InATableSplitAcrossPages_...` (3: `bottom:0`, `top:calc(100% - 10pt)`, and a `position:static;contain:paint` cell), a 40-line first cell
splitting over 200pt pages and the target row after it: 501.25 (content height) without the change, 550 (the cell's bottom) with it.
