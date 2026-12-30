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
- *A row's own `height` was counted again on each page.* `RowHeightFloor` was added to the top of the page being filled, so a 380pt row whose text
  split at 300pt ended at 580. Main hid most of it, because a split cell ignored the row's bottom. It now counts from where the row began.
- *A clipping cell drew the box on no page.* The `overflow` clip was read off the cell's live box, which ends on its first page. It now reaches
  to the end of the continuation stated on the page being drawn, the whole cell rather than that part, so borders and corners stay at its real ends.
- *A row taller than a page has no split cell at all.* A cell that fits its first page is held to it (`AlignmentBottomFor`), and nothing said
  the rest: its background stopped there, on main too, and a clip did, so a box moved to the row's end was drawn on no page. The rest is stated
  now, after the row is placed for good (`StateTheRestOfTheCellsHeldToTheirFirstBand`). A row whose cells are all short is sliced below a repeated
  header by its own height; it was not sliced at all.
- *A sliced row is laid out in one piece and drawn displaced*, so `ShellIn` compares the displaced rectangle, and only with the strip's part of
  the page. The first page's part, displaced, lies behind the header of the second, and was taken for what the cell has there.
- *In columns a positioned box stays where the cell is*, so the part stated in the next column is not its clip.
- *The part stated for one page was used on the next.* Text that ends a fraction of a point past a page makes the part stated there reach into the
  next one, and `ShellIn` took the first that touched. The clip, and on main the background, was then 0.3pt tall on the third page.
- *A row can be re-entered with nothing of its own left*, only because a cell spanning past it split. Its bottom is then the page's top, and a box
  placed against that leaves its cell: a row that adds nothing here places boxes against the cell's own box.
- *A header cell that spans into the body* is drawn from its proxies' snapshots, which were synced before its boxes moved. They are synced again after.
- *A spanning cell with no text in it was drawn on its first and last pages only* (on main too, unless an absolute box in it happened to give it a
  fragment). It has no height until the row that ends it. The page it begins on is re-opened then, but emitted again only after the page being filled, and
  a stated part continues a fragment but never invents one. `HasAnEarlierFragment` counts the one it is about to have.
- A box first placed above the page (`bottom: 0` before any text gave y = -10) holds no fragment, so moving it re-opens nothing by itself:
  `InvalidateEmittedFragmentainersReceiving` is called for a box that moved.

**Not done.** Multi-column containers: see [the accepted gap](../accepted-gaps/an-absolute-box-in-a-table-cell-that-continues-in-another-column-is-placed-against-part-of-it.md). With a repeated header or footer, a percentage `top` counts the
group's room on each later page: see [the other gap](../accepted-gaps/a-percentage-top-in-a-split-table-cell-counts-the-repeated-header-or-footer.md) (#2650).

**Evidence.** About 90 table shapes printed with Edge and compared page by page. `TableCellAbsoluteChildTests`: 13 of the new cases fail without the
engine change, and more were added for the clip, row-height, spanning-sibling and header cases, which came from two reviews: the first
two versions passed every suite with those wrong.

The PR review found four pieces that could be removed with every test still passing. Three now have a test that fails without them, found by comparing 700
generated tables with and without each piece. The fourth, forgetting a recorded height when a row is laid out again, never changed anything and is gone.
**Take each piece out and run the tests before saying a test covers it.**
