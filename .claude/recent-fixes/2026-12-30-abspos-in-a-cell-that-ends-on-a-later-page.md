# An absolute box in a cell that ends on a later page is placed against the whole cell (#2626)

**What was wrong.** [The #2598 fix](2026-12-16-abspos-in-a-split-tables-cell.md) places a cell's absolutely positioned boxes again when the
row gives the cell its height, against `cell.ActualHeight`. That is not the cell's height when the cell ends in a later fragmentainer than its
box: a cell whose own text splits was skipped, a cell that finished before a splitting sibling closes at the foot of its first page (the rest is
a continuation shell), and so does a `rowspan` cell crossing a break. A `bottom: 0` box then sat in the middle of the cell, or at the foot of
the first page.

**The fix.** The containing block is all of the cell's fragments together, and only the row that ends the cell knows where the last one ends. So
`LayoutBodyRow` places boxes only on the pass where the row ends (`stoppedCells` is empty), against `rowMaxBottom - cell.Location.Y`, for every
cell of the row, those an earlier pass finished (`finishedCells`) included. Only on the page grid: a multi-column column's next part is beside
the first, not below, so there it still reads the cell's own box. `_heightsPastTheirFragment` hands the same height to
`ApplyRelativePartOffsetsAsync`, which would otherwise put the boxes back against `ActualHeight` when the table finishes in one pass (a spanning
cell whose second row moves to the next page).

**Found by running it, not by reading it:**

- *The cell's background vanished on the page the box moved to.* The emitter used a stated continuation only for a box with no children on the
  page, and the positioned box is a child. It now uses the statement when the cell has no lines or words there and its own box does not reach.
- *A tall sibling did not hold the row.* A cell with `height: 380pt` beside one whose text splits at 300pt finished on the first pass and was
  left out of the row's height on the second, so the next row was drawn over it. Its bottom now counts where it passes the fragmentainer's top.
- *A split cell stopped at its last line* when a sibling was longer; it now runs to the row's bottom, as §6.1 has every cell of the row do.
- A box first placed above the page (`bottom: 0` before any text gave y = -10) holds no fragment, so moving it re-opens nothing by itself:
  `InvalidateEmittedFragmentainersReceiving` is called for a box that moved.

**Not done.** With a repeated header or footer, a percentage `top` counts the room the group takes on each later page as part of the cell, so the
box is up to that much lower than in Edge; `bottom` is exact. The background of a cell in a row that is taller than a page without
any cell splitting is missing after the first page, on main too and with no positioned box involved.

**Evidence.** 33 table shapes printed with Edge and compared page by page. `TableCellAbsoluteChildTests`: 13 of the new cases fail without the
engine change.
