# Table fixes: rowspan placement (#2550, #2551), repeated-header borders (#2554), cell-anchored boxes (#2559), cell alignment (#2558)

**#2550 / #2551, one cause.** `InsertSpacingBoxesForSpan` found where to insert a rowspan's placeholder in each later row by
counting boxes and subtracting colspans from a column index it carried from row to row. Row layout walks a row's boxes in
order and only ever moves right, so a placeholder out of column order pushes every later cell right. It went out of order
when an earlier column's placeholder was not there yet (a rowspan opened in a later row: `B1-3`'s placeholder went after
`C3` because `A2-3`'s was inserted later) and when a colspan in one row of the span lowered the carried index for the rows
after it. The placeholder now goes before the first box whose real column (`_columnPlacements`, the HTML table-forming
algorithm, already correct) is past the spanned column, or at the end of the row. A rowspan+colspan cell still gets one
colspan-1 placeholder; the row loop's column-skip walks the columns it covers, which a test pins.

**#2554.** The body's vertical runs started at `GetGridLineY(grid, headerRowCount)`, the far edge of the header's last
row. A repeated header's rows keep the geometry of whichever page laid them out last, so every run started on the last
page, and the rows before it had none; the stray piece in the bottom margin was the part of a run between that point and
the row break cut. `BodyLineY` reads the header boundary off the first body row's near edge instead (the same point when
the row follows the header on its page). The existing `ARepeatedHeader_KeepsItsOwnBoundaryLine...` test only checked that
no line crossed the gap, which the bug also passed; the new test checks every row before the break has three lines and
that nothing is drawn inside the gap.

**#2559.** `ApplyRelativePartOffsetsAsync` already placed again the absolute children of cells whose containing block is a
row or row group. It now also does so for one whose containing block is the cell, when its `top` or `bottom` is set. One
with both auto is left alone: its static position went with vertical-align, which this pass would not redo. The pass
looked at the cell's direct children only, for rows as well; the review pass found that a box nested in a block or an inline
box of the cell (`<td><div><span style="position:absolute;bottom:0">`) has the same containing block and was missed, so it
now walks the cell's content down to the first box that forms a containing block of its own and lays each found box out
from its own parent (two cases, which failed before). Split tables
are not covered; see `.claude/accepted-gaps/an-absolute-box-in-a-split-tables-cell-is-placed-against-the-cells-content-height.md`.

**#2558.** `CellContentBottom` extended each of the cell's own lines to its lowest word rectangle, "for a fallback font's
glyphs". Word rectangles are as tall as the font's line, so under a smaller `line-height` they reach below the line box,
and a relative offset moves them. Removing the extension outright failed no engine test (20,965 run), so nothing pinned
the fallback case; it is kept for words whose `line-height` is `normal` (where the line box itself comes from the fonts),
and each word is measured with its relative offsets backed out. Under `normal` the text still sits up to ~0.1pt off a block
child's, which the test tolerates.

**Evidence:** the three #2550/#2551 cases, the #2554 row check, four #2559 cases and six #2558 cases all fail on the old
code and pass on the new. 1,070 table tests and the cell-alignment tests pass.
