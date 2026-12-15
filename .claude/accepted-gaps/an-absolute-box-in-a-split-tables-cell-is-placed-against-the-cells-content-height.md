# An absolute box in a split table's cell is placed against the cell's content height

**Gap:** in a table that is split across pages, an absolutely positioned box whose containing block is a
`position: relative` cell, placed by `bottom` or a percentage `top`, is still placed against the cell's content height
rather than the height its row stretched the cell to. css-tables-3 §4.2 makes the containing block the area the cell
was assigned, which is the row's height.

**Why it was left:** issue #2559 was fixed by placing such boxes again in `CssLayoutEngineTable.ApplyRelativePartOffsetsAsync`,
which runs once every part of the table is placed. That pass only runs when the table finishes in one fragmentainer
(`resume is null && PendingBreakToken is null`), because a split table's earlier rows are already emitted by the time
it could run. Doing it for a split table means placing the boxes per row, after that row's cells are aligned and
before the row is emitted, inside the row loop; that is a change to the fragmentation path and was kept out of the
small table batch.

**Tracking issue:** not yet filed.
