# The first body row is checked after layout (#2610)

**Load-bearing idea.** `EstimateRowHeight` is one line of text per cell, and the after-layout correction declined row 0
(no row before it to break from). Row 0 now has its own correction, `FirstRowMovesTheTable`: retract the row, drop the
header proxy **and** its recorded instance (`ClearCapturedInstances(table, slot)`; the proxy alone is not what paint
reads), move the whole table, draw the head again, lay the row again. Once only, since a keep-with-next run can leave
the moved table below the band top. Adding the declared height to the estimate would not have covered wrapped text.

**Found by running it.** Both whole-table pre-checks measured the move from the content top *below* a top caption, so
the caption (and the top border) stayed behind; `MoveTheTableToTheNextPage` now measures from the table's own top.
The straddle test also ignores the room a repeating footer needs, so row 0 adds `RepeatedFooterHeight`; later rows
already stop short of the footer.

**Trap caught in review.** "The table already begins the band" cannot be a comparison with the page top: a body margin puts a first
table below it, and the move then left page 1 blank. `ContentPrecedesTheTableOnItsPage` asks whether any box is above it.

**Not done.** A row without `break-inside: avoid` whose text stops at the foot still splits:
[#2618](https://github.com/jhaygood86/PeachPDF/issues/2618).

**WPT.** No test covers the page case with a header. `css/css-break/table` was added to the gate as `css-break-table`.

**Evidence.** `TableFirstRowPageEdgeTests` (in `PeachBrackets.Tests`; 15 of the first 23 failed before the change).
They started in `PeachBrackets.Engine.Tests`, where the coverage run did not instrument the `PeachBrackets` assembly at
the time (fixed on 2026-12-29, see [the invariant](../invariants/testing-a-module-initializer-that-names-an-engine-type-drops-it-from-coverage.md)),
so CI's diff gate read 51% for code that was tested.
