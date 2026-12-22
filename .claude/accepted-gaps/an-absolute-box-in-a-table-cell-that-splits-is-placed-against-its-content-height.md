# An absolute box in a table cell whose own content splits is placed against its content height

**Gap:** css-tables-3 §4.2 makes the containing block of a positioned table cell's absolutely positioned descendants the area the cell
was assigned: its row's full height. When a table is laid out in more than one pass, each row places those boxes again as it gives its
cells their height (#2598). A cell whose *own content* crosses a page break is never given its height that way: the row loop skips a cell
that stopped in this fragmentainer or continues one an earlier pass opened (`stoppedCells`/`ResumedFromAnEarlierPass` in
`CssLayoutEngineTable.LayoutBodyRow`), and the pass that places boxes again once a table is done does not run for a split table. So a
`bottom: 0` box inside the cell that splits is still placed against that cell's content height as the pass that placed it saw it. The same goes
for a `rowspan` cell that spans the row that splits: it is not stretched to its last row either (a `rowspan="2"` cell over a split row and
a 60pt row stays as tall as the page let it be), so its boxes are placed against that height.

**Why it was left:** that cell's box spans several fragmentainers, and its boxes were placed (and possibly emitted) by an earlier pass. Placing
them again means placing them in the fragment where the cell ends, after that pass, and re-opening an emitted slot when the box moves
across one; the other cells of a split table (the common case of a badge or corner mark in an ordinary row) needed none of that.

**Tracking issue:** #2626.
