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

## After the maintainer's review

The maintainer measured four regressions against `main` and Chrome; each now has a test that fails on the reviewed head.

- **Tall inline boxes left their cell.** The #2558 change measured a cell's own lines to their word rectangles only, so
  an inline-block, inline-table, image or svg reaching below the baseline was dropped and a middle-aligned cell's content
  moved down over the next row (12pt in their example). Every rectangle on the line counts again; only an inline's text
  under a declared `line-height` is left to the line box. A block child is not a usable reference for a line holding an
  inline-block whose text is flowed into it (its rectangles are not moved with its words when the cell aligns, which
  `main` does too), so the test asserts that a row sized by one cell is not moved by `vertical-align: middle`: the
  baseline matches `top` within half a point (under `line-height: 1.2` the text's rectangles start 0.68pt above the
  content box the row was sized by, which `main` measures the same way).
- **Absolute boxes lost their static x, and nesting was exponential.** The #2559 pass laid each box out again from its
  parent, which replaced its static position and re-laid a nested table once per level (depth 16: 30s). Only the block
  axis depends on the cell's final height, so `CssBox.PlaceAgainstFinalContainingBlockHeight` moves the box there with
  the existing idempotent `PlaceAbsoluteBottomEdge`/`RevisePercentageInsets` (depth 16: 36ms). Boxes positioned against a
  row or row group are still laid out again, as on `main`.
- **A header cell's text was painted twice.** A header or footer cell whose rowspan reaches the body (#788) leaves a
  placeholder there, and `FragmentEmitter.ChildrenOf` showed the cell again through it, although its fragment under its
  own row holds the whole cell. On `main` this happened whenever the body row held a cell; the new placeholder insertion
  made it happen for an empty row too. The emitter no longer yields such a cell through its placeholder.
- **#2554's stray piece was still drawn.** The detached header holds the segments of every page it repeats on, and each
  page's proxy drew the whole list, so page 1 drew page 2's header lines in its bottom margin. `PaintCollapsedTableBorders`
  now draws only the segments that meet the fragment being painted. This was on `main` too.

Not reproduced: the extra page break they saw in 4 of 400 random tables with a one-row `thead` and a final `rowspan="2"`
cell near the page foot. 4,976 layouts sweeping such a table down a page (separate and collapsed borders, 2 to 8 body rows)
gave the same page count on `main` and here.
